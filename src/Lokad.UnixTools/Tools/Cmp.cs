using System;
using System.Buffers.Text;
using System.Linq;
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

[Arguments("Compares two files byte by byte.", AllowSingleDashLongOptions = false)]
public partial record CmpArgs
{
    [Argument("Suppress all normal output.", Short = 's', LongNames = new[] { "silent", "quiet" }, AllowRepeated = true)]
    public bool Silent { get; init; }

    [Argument("List differing byte positions and octal values.", Short = 'l', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Compares VFS-backed inputs and optionally lists their byte differences.</summary>
public sealed class Cmp : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: cmp [OPTION]... FILE1 FILE2
        Compare two files byte by byte.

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

    private Cmp(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        bool silent,
        bool verbose)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _silent = silent;
        _verbose = verbose;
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
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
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

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("cmp: expected exactly two file operands\n"), invocation, 2);
        }

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Cmp(
            operands,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            args.Silent,
            args.Verbose);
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
                _silent ? TextInputErrorMode.Suppress : TextInputErrorMode.Report,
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
            var comparison = _verbose
                ? await CompareAndListAsync().ConfigureAwait(false)
                : await TextToolIO.CompareBytesAsync(inputs[0], inputs[1], host.MemoryBudget).ConfigureAwait(false);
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

                    var message =
                        $"{Utf8Text.Decode(inputs[0].DisplayName)} {Utf8Text.Decode(inputs[1].DisplayName)} " +
                        $"differ: byte {comparison.ByteOffset + 1}, line {comparison.LineNumber}\n";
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
                    var lineSuffix = _verbose ? string.Empty : $", in line {comparison.LineNumber}";
                    var message = $"cmp: EOF on {Utf8Text.Decode(endOfFileInput.DisplayName)} " +
                                  $"after byte {comparison.ByteOffset}{lineSuffix}\n";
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
            // A positive Int64 position (19 digits), two space-prefixed octal bytes (4 each), and LF.
            var row = new byte[19 + 4 + 4 + 1];
            return await TextToolIO.CompareAllBytesAsync(inputs[0], inputs[1], host.MemoryBudget, WriteDifferencesAsync)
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

                    if (!Utf8Formatter.TryFormat(byteOffset + index + 1, row, out var length))
                        throw new InvalidOperationException("The cmp output row could not format a byte position.");
                    WriteOctalByte(leftByte, row.AsSpan(length, 4));
                    WriteOctalByte(rightByte, row.AsSpan(length + 4, 4));
                    row[length + 8] = (byte)'\n';
                    await output.WriteAsync(row.AsMemory(0, length + 9)).ConfigureAwait(false);
                }

                // Publish differences before another read, so a closed consumer stops input work.
                await output.FlushAsync().ConfigureAwait(false);
                return output.Result;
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
}
