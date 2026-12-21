using System;
using System.Linq;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Prints selected parts of input records.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record CutArgs
{
    [Argument("Select byte positions.", Short = 'b', Long = "bytes", ConsumeNextValueVerbatim = true)] public string? Bytes { get; init; }
    [Argument("Select character positions.", Short = 'c', Long = "characters", ConsumeNextValueVerbatim = true)] public string? Characters { get; init; }
    [Argument("Use DELIM instead of tab for field mode.", Short = 'd', Long = "delimiter", ConsumeNextValueVerbatim = true)] public string? Delimiter { get; init; }
    [Argument("Select fields.", Short = 'f', Long = "fields", ConsumeNextValueVerbatim = true)] public string? Fields { get; init; }
    [Argument("Ignore byte splitting hints.", Short = 'n', AllowRepeated = true)] public bool NoSplit { get; init; }
    [Argument("Suppress lines without field delimiters.", Short = 's', Long = "only-delimited", AllowRepeated = true)] public bool OnlyDelimited { get; init; }
    [Argument("Select the complement of the range list.", Long = "complement", AllowRepeated = true)] public bool Complement { get; init; }
    [Argument("Use STRING as output delimiter.", Long = "output-delimiter", ConsumeNextValueVerbatim = true)] public string? OutputDelimiter { get; init; }
    [Argument("Use NUL as the record delimiter.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)] public bool ZeroTerminated { get; init; }
    [Argument("Display help.", Long = "help", AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Display version.", Long = "version", AllowRepeated = true)] public bool Version { get; init; }
    [Argument("Input files (use - for stdin).", Name = "file")] public RawShellPath[] Files { get; init; } = [];
}

/// <summary> Selects byte, character, or field ranges from text records. </summary>
public sealed partial class Cut : IShellTool
{
    // The reusable reader, output buffer, enumerators and fixed execution state.
    private const long FixedWorkspaceBytes = 256 * 1024;
    private const int CancellationCheckInterval = 4096;

    private static readonly ReadOnlyMemory<byte> HelpMessage = """
        Usage: cut OPTION... [FILE]...
        Print selected parts of lines from each FILE to standard output.

          -b, --bytes=LIST             select byte positions
          -c, --characters=LIST        select character positions
          -d, --delimiter=DELIM        use DELIM instead of TAB for fields
          -f, --fields=LIST            select fields
          -n                           accepted with byte mode
          -s, --only-delimited         suppress lines without delimiters
              --complement             select the complement of LIST
              --output-delimiter=TEXT   use TEXT between selected spans or fields
          -z, --zero-terminated        use NUL instead of newline as record delimiter
              --help                   display this help and exit
              --version                output version information and exit
        """u8.ToArray();

    private static readonly ReadOnlyMemory<byte> VersionMessage = "cut (Lokad.UnixTools)\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> TabDelimiter = "\t"u8.ToArray();

    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly CutMode _mode;
    private readonly CutRangeList _ranges;
    private readonly ReadOnlyMemory<byte> _fieldDelimiter;
    private readonly ReadOnlyMemory<byte>? _outputDelimiter;
    private readonly bool _onlyDelimited;
    private readonly bool _complement;
    private readonly byte _recordTerminator;
    private readonly CutSpecialOutput _specialOutput;

    private Cut(
        IReadOnlyList<TextInputOperand> inputs,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CutMode mode,
        CutRangeList ranges,
        ReadOnlyMemory<byte> fieldDelimiter,
        ReadOnlyMemory<byte>? outputDelimiter,
        bool onlyDelimited,
        bool complement,
        byte recordTerminator,
        CutSpecialOutput specialOutput)
    {
        _inputs = inputs;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _mode = mode;
        _ranges = ranges;
        _fieldDelimiter = fieldDelimiter;
        _outputDelimiter = outputDelimiter;
        _onlyDelimited = onlyDelimited;
        _complement = complement;
        _recordTerminator = recordTerminator;
        _specialOutput = specialOutput;
    }

    public static IShellTool Parse(CommandInvocation invocation)
    {
        if (!IsName(invocation.CommandName))
            throw new ArgumentException("Invocation command is not cut.", nameof(invocation));

        CutArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<CutArgs>(textArguments);
            args = Parser.ParseTokenized<CutArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"cut: {ex.Message}\n"), invocation, 2);
        }

        if (args.Help)
            return BuildSpecialTool(invocation, CutSpecialOutput.Help);
        if (args.Version)
            return BuildSpecialTool(invocation, CutSpecialOutput.Version);
        if (!TryGetMode(args, out var mode, out var rangeSpec, out var modeError))
            return new Error(Utf8Text.Encode($"cut: {modeError}\n"), invocation, 2);
        if (!CutRangeList.TryParse(rangeSpec, out var ranges))
            return new Error(Utf8Text.Encode($"cut: invalid {GetRangeKind(mode)} list '{rangeSpec}'\n"), invocation, 2);
        if (args.Delimiter != null && mode != CutMode.Fields)
            return new Error(Utf8Text.Encode("cut: an input delimiter may be specified only when operating on fields\n"), invocation, 2);
        if (args.OnlyDelimited && mode != CutMode.Fields)
            return new Error(Utf8Text.Encode("cut: suppressing non-delimited lines makes sense only when operating on fields\n"), invocation, 2);
        if (!TryEncodeDelimiter(args.Delimiter, out var fieldDelimiter))
            return new Error(Utf8Text.Encode("cut: the delimiter must be a single character\n"), invocation, 2);

        var outputDelimiter = args.OutputDelimiter != null ? Utf8Text.Encode(args.OutputDelimiter) : (ReadOnlyMemory<byte>?)null;
        IReadOnlyList<TextInputOperand> inputs = args.Files.Length == 0
            ? [TextInputOperand.StandardInput]
            : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        return new Cut(
            inputs,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            mode,
            ranges,
            fieldDelimiter,
            outputDelimiter,
            args.OnlyDelimited,
            args.Complement,
            args.ZeroTerminated ? (byte)'\0' : (byte)'\n',
            CutSpecialOutput.None);

        static bool TryGetMode(CutArgs args, out CutMode mode, out string rangeSpec, out string error)
        {
            var count = 0;
            var selectedMode = CutMode.Bytes;
            var selectedRange = string.Empty;

            if (args.Bytes is { } bytes) Add(CutMode.Bytes, bytes);
            if (args.Characters is { } characters) Add(CutMode.Characters, characters);
            if (args.Fields is { } fields) Add(CutMode.Fields, fields);

            if (count == 0)
            {
                mode = CutMode.Bytes;
                rangeSpec = string.Empty;
                error = "you must specify a list of bytes, characters, or fields";
                return false;
            }

            if (count > 1)
            {
                mode = CutMode.Bytes;
                rangeSpec = string.Empty;
                error = "only one type of list may be specified";
                return false;
            }

            mode = selectedMode;
            rangeSpec = selectedRange;
            error = string.Empty;
            return true;

            void Add(CutMode candidateMode, string candidateRange)
            {
                count++;
                selectedMode = candidateMode;
                selectedRange = candidateRange;
            }
        }

        static bool TryEncodeDelimiter(string? delimiterText, out ReadOnlyMemory<byte> delimiter)
        {
            if (delimiterText == null)
            {
                delimiter = TabDelimiter;
                return true;
            }

            var status = Rune.DecodeFromUtf16(delimiterText.AsSpan(), out _, out var charsConsumed);
            if (delimiterText.Length == 0 || status != OperationStatus.Done || charsConsumed != delimiterText.Length)
            {
                delimiter = ReadOnlyMemory<byte>.Empty;
                return false;
            }

            delimiter = Utf8Text.Encode(delimiterText);
            return true;
        }

        static string GetRangeKind(CutMode mode) =>
            mode switch
            {
                CutMode.Bytes => "byte",
                CutMode.Characters => "character",
                CutMode.Fields => "field",
                _ => "range"
            };

        static Cut BuildSpecialTool(CommandInvocation invocation, CutSpecialOutput output) =>
            new(
                [],
                invocation.StdIn,
                invocation.StdOut,
                invocation.StdErr,
                CutMode.Bytes,
                CutRangeList.Empty,
                TabDelimiter,
                null,
                onlyDelimited: false,
                complement: false,
                (byte)'\n',
                output);
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        return IsName(invocation.CommandName) ? Parse(invocation) : null;
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        switch (_specialOutput)
        {
            case CutSpecialOutput.Help:
                await host.WriteAsync(_stdOut, HelpMessage, cancellationToken).ConfigureAwait(false);
                return 0;
            case CutSpecialOutput.Version:
                await host.WriteAsync(_stdOut, VersionMessage, cancellationToken).ConfigureAwait(false);
                return 0;
        }

        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var fixedMemoryBytes = FixedWorkspaceBytes + _fieldDelimiter.Length + (_outputDelimiter?.Length ?? 0);
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        foreach (var input in _inputs)
        {
            if (!output.IsOpen || !diagnostics.CanWriteTo(_stdOut))
                break;

            var inputDescriptor = _stdIn;
            var shouldClose = false;
            if (input.Path is { } inputPath)
            {
                var opened = await host.OpenFileAsync(inputPath.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportErrorAsync(ShellToolErrors.FormatPathError("cut", inputPath.Display, opened.Error))
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }

                inputDescriptor = openedDescriptor;
                shouldClose = true;
            }

            var failed = false;
            try
            {
                var read = await ProcessInputDescriptorAsync(inputDescriptor).ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
                failed = read.IsError || output.Result.IsError;
                if (read.Error is { } error)
                {
                    hadError = true;
                    await ReportErrorAsync(ShellToolErrors.FormatReadError(
                        "cut", input.Path?.Display ?? ReadOnlyMemory<byte>.Empty, error)).ConfigureAwait(false);
                }
            }
            catch (MemoryBudgetExceededException exception)
            {
                failed = true;
                await output.FlushAsync().ConfigureAwait(false);
                await ReportErrorAsync(Utf8Text.Encode(exception.Message)).ConfigureAwait(false);
                return 1;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (shouldClose)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(inputDescriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatReadError("cut", input.Path?.Display ?? ReadOnlyMemory<byte>.Empty, error)).ConfigureAwait(false);
                    }
                }
            }
        }

        return output.Result.IsError || hadError ? 1 : 0;

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, output, cancellationToken);

        async ValueTask<ByteReadResult> ProcessInputDescriptorAsync(FileDescriptor inputDescriptor)
        {
            using var reader = new DelimitedRecordReader(
                host,
                inputDescriptor,
                _recordTerminator,
                DelimitedRecordStorage.Reusable,
                ReserveMemory,
                keepBorrow: inputDescriptor != _stdOut && inputDescriptor != _stdErr,
                cancellationToken);
            while (output.IsOpen)
            {
                await output.FlushIfFullAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    break;

                // The previous record has been released. Keep the raw reader and
                // output buffers charged, and reserve split-record growth before allocation.
                cancellationToken.ThrowIfCancellationRequested();
                memory.Resize(fixedMemoryBytes);
                var record = await reader.ReadNextAsync().ConfigureAwait(false);
                if (!record.HasValue)
                    break;

                var emitRecord = true;
                if (_mode == CutMode.Fields)
                    emitRecord = await WriteFieldRecordAsync(record.Value.Content).ConfigureAwait(false);
                else
                {
                    var wroteSpan = false;
                    foreach (var span in _mode == CutMode.Characters
                                 ? GetCharacterSpans(record.Value.Content)
                                 : _ranges.GetSpans(record.Value.Content.Length, _complement))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!output.IsOpen)
                            break;
                        if (wroteSpan && _outputDelimiter is { } delimiter)
                            await output.WriteAsync(delimiter).ConfigureAwait(false);
                        await output.WriteAsync(record.Value.Content.Slice(span.Start, span.Length)).ConfigureAwait(false);
                        wroteSpan = true;
                    }
                }

                if (emitRecord && record.Value.HasTerminator)
                    await output.WriteByteAsync(_recordTerminator).ConfigureAwait(false);
                record = null;
            }

            return reader.ReadFailure;

            IEnumerable<CutSpan> GetCharacterSpans(ReadOnlyMemory<byte> content)
            {
                var offset = 0;
                var characterIndex = 0;
                // The byte length bounds the character count, avoiding a counting pass.
                foreach (var span in _ranges.GetSpans(content.Length, _complement))
                {
                    if (!output.IsOpen)
                        yield break;
                    AdvanceTo(span.Start);
                    if (offset == content.Length)
                        yield break;

                    var start = offset;
                    AdvanceTo(span.EndExclusive);
                    yield return new CutSpan(start, offset - start);
                }

                void AdvanceTo(int position)
                {
                    while (characterIndex < position && offset < content.Length)
                    {
                        if (characterIndex % CancellationCheckInterval == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        var status = Rune.DecodeFromUtf8(content.Span[offset..], out _, out var consumed);
                        offset += status == OperationStatus.Done ? consumed : 1;
                        characterIndex++;
                    }
                }
            }

            async ValueTask<bool> WriteFieldRecordAsync(ReadOnlyMemory<byte> content)
            {
                var nextDelimiter = content.Span.IndexOf(_fieldDelimiter.Span);
                if (nextDelimiter < 0)
                {
                    if (!_onlyDelimited)
                        await output.WriteAsync(content).ConfigureAwait(false);
                    return !_onlyDelimited;
                }

                // A record has at most one more field than bytes (all fields empty).
                using var selected = _ranges.GetSpans(content.Length + 1, _complement).GetEnumerator();
                if (!selected.MoveNext())
                    return true;

                var delimiter = _outputDelimiter ?? _fieldDelimiter;
                var wroteField = false;
                var start = 0;
                for (var fieldIndex = 0; output.IsOpen; fieldIndex++)
                {
                    if (fieldIndex % CancellationCheckInterval == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (fieldIndex >= selected.Current.EndExclusive && !selected.MoveNext())
                        break;

                    var end = nextDelimiter < 0 ? content.Length : nextDelimiter;
                    if (fieldIndex >= selected.Current.Start)
                    {
                        if (wroteField)
                            await output.WriteAsync(delimiter).ConfigureAwait(false);
                        await output.WriteAsync(content.Slice(start, end - start)).ConfigureAwait(false);
                        wroteField = true;
                    }

                    if (nextDelimiter < 0)
                        break;
                    start = nextDelimiter + _fieldDelimiter.Length;
                    var relativeDelimiter = content.Span[start..].IndexOf(_fieldDelimiter.Span);
                    nextDelimiter = relativeDelimiter < 0 ? -1 : start + relativeDelimiter;
                }

                return true;
            }
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }
    }

    public static bool IsName(string name) => name is "cut" || name.EndsWith("/cut");

    private enum CutMode { Bytes, Characters, Fields }

    private enum CutSpecialOutput { None, Help, Version }

}
