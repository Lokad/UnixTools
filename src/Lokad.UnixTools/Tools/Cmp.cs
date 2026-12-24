using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Compares two files byte by byte.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record CmpArgs
{
    [Argument("Suppress all normal output.", Short = 's', LongNames = new[] { "silent", "quiet" }, AllowRepeated = true)]
    public bool Silent { get; init; }

    [Argument("List differing byte positions and octal values.", Short = 'l', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }

    [Argument("Print differing byte values.", ShortNames = new[] { 'b', 'c' }, LongNames = new[] { "print-bytes", "print-chars" }, AllowRepeated = true)]
    public bool PrintBytes { get; init; }

    [Argument("Compare at most this many bytes.", Short = 'n', Long = "bytes", ConsumeNextValueVerbatim = true)]
    public string[] Limits { get; init; } = [];

    [Argument("Skip N or LEFT:RIGHT bytes before comparison.", Short = 'i', Long = "ignore-initial", ConsumeNextValueVerbatim = true)]
    public string[] Skips { get; init; } = [];

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Compares VFS-backed inputs and optionally lists their byte differences.</summary>
public sealed class Cmp : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<CmpArgs>();

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: cmp [OPTION]... FILE1 [FILE2 [SKIP1 [SKIP2]]]
        Compare two files byte by byte.

          -b, -c, --print-bytes, --print-chars  show the differing bytes
          -i, --ignore-initial=N skip N bytes in both files, or use LEFT:RIGHT
          -n, --bytes=N          compare at most N bytes
          -s, --silent, --quiet  suppress all normal output
          -l, --verbose          list differing byte positions (starting at 1) and octal values
              --help             display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly bool _silent;
    private readonly bool _verbose;
    private readonly bool _printBytes;
    private readonly ByteComparisonRange _range;

    private Cmp(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CmpArgs options,
        ByteComparisonRange range)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _silent = options.Silent;
        _verbose = options.Verbose;
        _printBytes = options.PrintBytes;
        _range = range;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "cmp" && !invocation.CommandName.EndsWith("/cmp"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 2);
        }

        CmpArgs args;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [('i', "ignore-initial"), ('n', "bytes")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<CmpArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"cmp: {ex.Message}\n"), invocation, 2);
        }

        if (args.Silent && args.Verbose)
        {
            return new Error(Utf8Text.Encode("cmp: options -l and -s are incompatible\n"), invocation, 2);
        }

        if (args.Files.Length is < 1 or > 4)
            return new Error("cmp: expected one or two file operands and up to two offsets\n"u8.ToArray(), invocation, 2);

        var limit = long.MaxValue;
        var left = 0L;
        var right = 0L;
        foreach (var value in args.Limits)
        {
            if (!ScaledCount.TryParseComparisonSize(value, out var length))
                return Invalid("--bytes", value);
            limit = Math.Min(limit, length);
        }
        foreach (var value in args.Skips)
        {
            var separator = value.IndexOf(':');
            var first = separator < 0 ? value.AsSpan() : value.AsSpan(0, separator);
            if (!ScaledCount.TryParseComparisonSize(first, out var skipLeft))
                return Invalid("--ignore-initial", value);
            left = Math.Max(left, skipLeft);
            // A scalar applies the accumulated left skip to the right as well.
            var skipRight = left;
            if (separator >= 0 && !ScaledCount.TryParseComparisonSize(value.AsSpan(separator + 1), out skipRight))
                return Invalid("--ignore-initial", value);
            right = Math.Max(right, skipRight);
        }
        for (var index = 2; index < args.Files.Length; index++)
        {
            var value = args.Files[index].Raw;
            if (!ScaledCount.TryParseComparisonSize(value, out var skip))
                return Invalid("skip", value);
            if (index == 2)
                left = Math.Max(left, skip);
            else
                right = Math.Max(right, skip);
        }

        var operands = TextToolIO.ResolveOperands(
            [args.Files[0], args.Files.Length == 1 ? RawShellPath.Parse("-") : args.Files[1]], invocation.CurrentDirectory);
        return new Cmp(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, args,
            new ByteComparisonRange(left, right, limit));

        Error Invalid(string option, string value) =>
            new(Utf8Text.Encode($"cmp: invalid {option} value '{value}'\n"), invocation, 2);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (TextToolIO.ReferToSameStandardInput(_operands))
            return 0;

        var inputs = await TextToolIO.OpenInputsAsync(
                host,
                _operands,
                _stdIn,
                _stdOut,
                _stdErr,
                "cmp",
                TextInputErrorMode.DeferDirectory | (_silent ? TextInputErrorMode.Suppress : TextInputErrorMode.Report),
                static _ => { },
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 2;
        }

        var failed = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs, operationFailed: failed).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            if (!_silent)
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cmp", closed.Input.DisplayName, closed.Error), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            if (inputs[0].RecordReadFailure.IsError || inputs[1].RecordReadFailure.IsError)
            {
                // Both traversals succeeded. A parent segment can cross a symlink,
                // so only discard dot and slash spelling differences here.
                if (inputs[0].RecordReadFailure.IsError && inputs[1].RecordReadFailure.IsError &&
                    _range.SkipLeft == _range.SkipRight && _operands[0].Path is { } left && _operands[1].Path is { } right &&
                    (left.Lookup == right.Lookup || left.Absolute.Equals(right.Absolute) &&
                        !HasParent(left.Lookup.Path) && !HasParent(right.Lookup.Path)))
                    return 0;
                var directory = inputs[0].RecordReadFailure.IsError ? inputs[0] : inputs[1];
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cmp", directory.DisplayName,
                    directory.RecordReadFailure.Error), cancellationToken).ConfigureAwait(false);
                return 2;

                static bool HasParent(string name) =>
                    name.Contains("/../", StringComparison.Ordinal) || name.EndsWith("/..", StringComparison.Ordinal);
            }

            var comparison = _verbose
                ? await CompareAndListAsync().ConfigureAwait(false)
                : await TextToolIO.CompareBytesAsync(inputs[0], inputs[1], host.MemoryBudget, _range).ConfigureAwait(false);
            failed = comparison.ReadError != null || comparison.Output.IsError;
            diagnostics.Observe(_stdOut, comparison.Output);
            if (comparison.ReadError is { } failure)
            {
                if (!_silent)
                {
                    await ShellToolErrors.WritePathErrorAsync(
                            host, _stdErr, "cmp", failure.Input.DisplayName, failure.Error, cancellationToken)
                        .ConfigureAwait(false);
                }
                return 2;
            }
            if (comparison.Output.IsError)
                return 2;
            if (comparison.Kind == ByteComparisonKind.Equal)
                return 0;

            if (!_silent)
            {
                if (comparison.Kind == ByteComparisonKind.Different)
                {
                    if (_verbose)
                        return 1;

                    var detail = "";
                    if (_printBytes && comparison.FirstDifference is { } pair)
                    {
                        var bytes = new byte[18];
                        var length = WritePair(bytes, pair.Left, pair.Right);
                        detail = " is" + Utf8Text.Decode(bytes.AsMemory(0, length));
                    }
                    var message =
                        $"{Utf8Text.Decode(inputs[0].DisplayName)} {Utf8Text.Decode(inputs[1].DisplayName)} " +
                        $"differ: byte {comparison.ByteOffset + 1}, line {comparison.LineNumber}{detail}\n";
                    var appended = await host.WriteAsync(
                            _stdOut,
                            Utf8Text.Encode(message),
                            cancellationToken)
                        .ConfigureAwait(false);
                    diagnostics.Observe(_stdOut, appended);
                    if (appended.IsError)
                    {
                        failed = true;
                        return 2;
                    }
                }
                else
                {
                    var endOfFileInput = comparison.Kind == ByteComparisonKind.LeftEndOfFile
                        ? inputs[0]
                        : inputs[1];
                    var suffix = comparison.ByteOffset == 0 ? "which is empty"
                        : _verbose ? $"after byte {comparison.ByteOffset}"
                        : comparison.EndsWithNewline ? $"after byte {comparison.ByteOffset}, line {comparison.LineNumber - 1}"
                        : $"after byte {comparison.ByteOffset}, in line {comparison.LineNumber}";
                    var message = $"cmp: EOF on {Utf8Text.Decode(endOfFileInput.DisplayName)} {suffix}\n";
                    var appended = await host.WriteAsync(
                            _stdErr,
                            Utf8Text.Encode(message),
                            cancellationToken)
                        .ConfigureAwait(false);
                    diagnostics.Observe(_stdErr, appended);
                    if (appended.IsError)
                    {
                        failed = true;
                        return 2;
                    }
                }
            }

            return 1;
        }

        async ValueTask<ByteComparisonResult> CompareAndListAsync()
        {
            using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
            // The shorter known remainder bounds the largest printable position.
            var last = _range.Limit;
            if (inputs[0].ReadSize is { } left)
                last = Math.Min(last, left - _range.SkipLeft);
            if (inputs[1].ReadSize is { } right)
                last = Math.Min(last, right - _range.SkipRight);
            var width = last == long.MaxValue ? 1 : NumberFormatting.FormatNumber(Math.Max(0, last)).Length;
            var row = new byte[19 + 2 * 9 + 1]; // position, two octal/visible bytes and LF
            return await TextToolIO.CompareAllBytesAsync(inputs[0], inputs[1], host.MemoryBudget, _range, WriteDifferencesAsync)
                .ConfigureAwait(false);

            async ValueTask<DescriptorWriteResult> WriteDifferencesAsync(
                long byteOffset, ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
            {
                for (var index = 0; index < left.Length && output.IsOpen; index++)
                {
                    var leftByte = left.Span[index];
                    var rightByte = right.Span[index];
                    if (leftByte == rightByte)
                        continue;

                    var length = NumberFormatting.WritePaddedNumber(byteOffset + index + 1, width, row);
                    length += WritePair(row.AsSpan(length), leftByte, rightByte);
                    row[length++] = (byte)'\n';
                    await output.WriteAsync(row.AsMemory(0, length)).ConfigureAwait(false);
                }

                // Publish differences before another read, so a closed consumer stops input work.
                await output.FlushAsync().ConfigureAwait(false);
                return output.Result;
            }

        }

        int WritePair(Span<byte> destination, byte left, byte right)
        {
            WriteOctalByte(left, destination);
            var offset = 4;
            if (_printBytes)
            {
                destination[offset++] = (byte)' ';
                offset += ByteDisplay.WriteVisible(left, destination[offset..]);
                if (_verbose)
                {
                    destination[offset..9].Fill((byte)' ');
                    offset = 9;
                }
            }
            WriteOctalByte(right, destination[offset..]);
            offset += 4;
            if (_printBytes)
            {
                destination[offset++] = (byte)' ';
                offset += ByteDisplay.WriteVisible(right, destination[offset..]);
            }
            return offset;
        }

        static void WriteOctalByte(byte value, Span<byte> destination)
        {
            destination[0] = (byte)' ';
            destination[1] = value >= 64 ? (byte)('0' + (value >> 6)) : (byte)' ';
            destination[2] = value >= 8 ? (byte)('0' + ((value >> 3) & 7)) : (byte)' ';
            destination[3] = (byte)('0' + (value & 7));
        }
    }
}
