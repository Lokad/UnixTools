using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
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
    [Argument("Select blank-separated fields, using a space between results.", Short = 'F', ConsumeNextValueVerbatim = true)]
    public string? BlankFields { get; init; }
    [Argument("Use runs of blanks as field delimiters.", Short = 'w', AllowRepeated = true)]
    public bool Whitespace { get; init; }
    [Argument("Use runs of blanks, optionally trimming the record.", Long = "whitespace-delimited")]
    public IReadOnlyList<OptionalValue<string>> WhitespaceDelimited { get; init; } = [];
    [Argument("Emit only whole characters with byte selections.", Short = 'n', Long = "no-partial", AllowRepeated = true)] public bool NoSplit { get; init; }
    [Argument("Suppress lines without field delimiters.", Short = 's', Long = "only-delimited", AllowRepeated = true)] public bool OnlyDelimited { get; init; }
    [Argument("Select the complement of the range list.", Long = "complement", AllowRepeated = true)] public bool Complement { get; init; }
    [Argument("Use STRING as output delimiter.", Short = 'O', Long = "output-delimiter", ConsumeNextValueVerbatim = true)] public string? OutputDelimiter { get; init; }
    [Argument("Use NUL as the record delimiter.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)] public bool ZeroTerminated { get; init; }
    [Argument("Display help.", Long = "help", AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Display version.", Long = "version", AllowRepeated = true)] public bool Version { get; init; }
    [Argument("Input files (use - for stdin).", Name = "file")] public RawShellPath[] Files { get; init; } = [];
}

/// <summary> Selects byte, character, or field ranges from text records. </summary>
public sealed partial class Cut : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<CutArgs>();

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
          -F LIST                      select fields, defaulting to -w and -O ' '
          -w, --whitespace-delimited[=trimmed]
                                       split on blank runs, optionally ignoring outer blanks
          -n, --no-partial             select a character by its last byte with -b
          -s, --only-delimited         suppress lines without delimiters
              --complement             select the complement of LIST
          -O, --output-delimiter=TEXT   use TEXT between selected spans or fields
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
    private readonly CutSpan[] _spans;
    private readonly bool _emptyLiteralFields;
    private readonly FieldSyntax _fieldSyntax;
    private readonly ReadOnlyMemory<byte> _fieldDelimiter;
    private readonly ReadOnlyMemory<byte>? _outputDelimiter;
    private readonly bool _onlyDelimited;
    private readonly byte _recordTerminator;

    private Cut(
        IReadOnlyList<TextInputOperand> inputs,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CutMode mode,
        CutRangeList ranges,
        FieldSyntax fieldSyntax,
        ReadOnlyMemory<byte> fieldDelimiter,
        ReadOnlyMemory<byte>? outputDelimiter,
        bool onlyDelimited,
        bool complement,
        byte recordTerminator)
    {
        _inputs = inputs;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _mode = mode;
        // Merge and complement once. Each record only needs to clip the selected spans.
        _spans = ranges.GetSpans(complement).ToArray();
        // An explicit int.MaxValue bound is still a finite range in GNU cut.
        _emptyLiteralFields = mode == CutMode.Fields && fieldSyntax == FieldSyntax.Literal
            && ranges.HasOpenEnd && _spans.Length == 0;
        _fieldSyntax = fieldSyntax;
        _fieldDelimiter = fieldDelimiter;
        _outputDelimiter = outputDelimiter;
        _onlyDelimited = onlyDelimited;
        _recordTerminator = recordTerminator;
    }

    public static IShellTool Parse(CommandInvocation invocation)
    {
        if (!IsName(invocation.CommandName))
            throw new ArgumentException("Invocation command is not cut.", nameof(invocation));

        CutArgs args;
        CutMode? selected = null;
        var fieldSyntax = FieldSyntax.Literal;
        ReadOnlyMemory<byte> fieldDelimiter = TabDelimiter;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('b', "bytes"), ('c', "characters"), ('d', "delimiter"), ('f', "fields"), ('F', null),
                 ('O', "output-delimiter")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<CutArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is LongArg { Name: "help" or "version" } special)
                    return new TextToolHelp(special.Name == "help" ? HelpMessage : VersionMessage,
                        invocation.StdOut, failureExitCode: 1);

                if (token is ShortArgSet flags && flags.Options.Contains('w')
                    || token is LongArg { Name: "whitespace-delimited" })
                    fieldSyntax = FieldSyntax.Blanks;
                if (token is LongArgWithValue { Name: "whitespace-delimited" } blanks)
                {
                    if (!"trimmed".StartsWith(blanks.Value, StringComparison.Ordinal))
                        return Invalid("invalid whitespace delimiter mode");
                    fieldSyntax = FieldSyntax.Trimmed;
                }

                // Count occurrences before scalar parsing collapses repeated options.
                CutMode? selection = token switch
                {
                    ShortArgWithValue { Name: 'b' } or LongArgWithValue { Name: "bytes" } => CutMode.Bytes,
                    ShortArgWithValue { Name: 'c' } or LongArgWithValue { Name: "characters" } => CutMode.Characters,
                    ShortArgWithValue { Name: 'f' or 'F' } or LongArgWithValue { Name: "fields" } => CutMode.Fields,
                    _ => null
                };
                if (selection != null)
                {
                    if (selected != null)
                        return Invalid("only one type of list may be specified");
                    selected = selection;
                }
                var delimiter = token switch
                {
                    ShortArgWithValue { Name: 'd' } value => value.Value,
                    LongArgWithValue { Name: "delimiter" } value => value.Value,
                    _ => null
                };
                if (delimiter != null)
                {
                    if (delimiter.Length > 0 && (Rune.DecodeFromUtf16(delimiter, out _, out var consumed) != OperationStatus.Done
                        || consumed != delimiter.Length))
                        return Invalid("the delimiter must be a single character");
                    fieldDelimiter = EncodeDelimiter(delimiter);
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<CutArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(ex.Message);
        }

        if (selected is not { } mode || (args.Bytes ?? args.Characters ?? args.Fields ?? args.BlankFields) is not { } rangeSpec)
            return Invalid("you must specify a list of bytes, characters, or fields");
        if (!CutRangeList.TryParse(rangeSpec, out var ranges))
            return Invalid($"invalid {GetRangeKind(mode)} list '{rangeSpec}'");
        if (fieldSyntax != FieldSyntax.Literal && args.Delimiter != null)
            return Invalid("-d and -w are mutually exclusive");
        if ((args.Delimiter != null || fieldSyntax != FieldSyntax.Literal) && mode != CutMode.Fields)
            return Invalid("an input delimiter may be specified only when operating on fields");
        if (args.OnlyDelimited && mode != CutMode.Fields)
            return Invalid("suppressing non-delimited lines makes sense only when operating on fields");

        // -F supplies defaults. An explicit separator on either side of
        // -F takes precedence, including an explicit trimmed input mode.
        if (args.BlankFields != null && args.Delimiter == null && fieldSyntax == FieldSyntax.Literal)
            fieldSyntax = FieldSyntax.Blanks;
        ReadOnlyMemory<byte>? outputDelimiter = null;
        if (args.OutputDelimiter != null)
            outputDelimiter = EncodeDelimiter(args.OutputDelimiter);
        else if (args.BlankFields != null)
            outputDelimiter = " "u8.ToArray();
        IReadOnlyList<TextInputOperand> inputs = args.Files.Length == 0
            ? [TextInputOperand.StandardInput]
            : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        return new Cut(
            inputs,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            mode == CutMode.Bytes && args.NoSplit ? CutMode.CompleteBytes : mode,
            ranges,
            fieldSyntax,
            fieldDelimiter,
            outputDelimiter,
            args.OnlyDelimited,
            args.Complement,
            args.ZeroTerminated ? (byte)'\0' : (byte)'\n');

        Error Invalid(string message) => new(Utf8Text.Encode($"cut: {message}\n"), invocation, 1);

        static ReadOnlyMemory<byte> EncodeDelimiter(string value) =>
            value.Length == 0 ? "\0"u8.ToArray() : Utf8Text.Encode(value);

        static string GetRangeKind(CutMode mode) =>
            mode switch
            {
                CutMode.Bytes => "byte",
                CutMode.Characters => "character",
                CutMode.Fields => "field",
                _ => "range"
            };
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        return IsName(invocation.CommandName) ? Parse(invocation) : null;
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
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
            long? readSize = null;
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
                readSize = opened.ReadSize;
                shouldClose = true;
            }

            var failed = false;
            try
            {
                var read = _emptyLiteralFields
                    ? await EmptyFieldsAsync(inputDescriptor, readSize).ConfigureAwait(false)
                    : await ProcessInputDescriptorAsync(inputDescriptor).ConfigureAwait(false);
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

        return hadError ? 1 : ShellToolErrors.ProducerStatus(output.Result, 1);

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, output, cancellationToken);

        // With no fields left GNU cut classifies a block at a time. A block with a
        // literal delimiter retains only actual record separators. A delimiter-free
        // block passes through when it contains at least one complete record.
        async ValueTask<ByteReadResult> EmptyFieldsAsync(FileDescriptor input, long? size)
        {
            const int blockSize = 256 * 1024;
            var capacity = (int)Math.Clamp(size ?? blockSize, 1, blockSize);
            memory.Resize(fixedMemoryBytes + capacity);
            var buffer = new byte[capacity];
            var sameSeparator = _fieldDelimiter.Span is [var value] && value == _recordTerminator;
            var finishRecord = false;
            ByteReadResult read;
            do
            {
                var length = 0;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    read = await host.ReadBytesAsync(input, buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                    length += read.BytesRead;
                    // Live producers can require output before supplying another window.
                } while (size.HasValue && length < capacity && !read.ReachedEoF && !read.IsError);
                if (length == 0 || _onlyDelimited)
                    continue;
                if (sameSeparator)
                {
                    finishRecord = true;
                    continue;
                }

                var content = buffer.AsMemory(0, length);
                var records = content.Span.Count(_recordTerminator);
                var passthrough = records != 0 && content.Span.IndexOf(_fieldDelimiter.Span) < 0;
                if (passthrough)
                    await output.WriteAsync(content).ConfigureAwait(false);
                else
                    await output.WriteRepeatedByteAsync(_recordTerminator, records).ConfigureAwait(false);
                finishRecord = passthrough && buffer[length - 1] != _recordTerminator;
            } while (output.IsOpen && !read.ReachedEoF && !read.IsError);
            if (finishRecord && output.IsOpen && !read.IsError)
                await output.WriteByteAsync(_recordTerminator).ConfigureAwait(false);
            return read;
        }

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
                if (memory.Bytes != fixedMemoryBytes)
                    memory.Resize(fixedMemoryBytes);
                if (!reader.TryReadBufferedRecord(out var record))
                {
                    if (await reader.ReadNextAsync().ConfigureAwait(false) is not { } next)
                        break;
                    record = next;
                }

                var emitRecord = true;
                if (_mode == CutMode.Fields)
                    emitRecord = await WriteFieldRecordAsync(record.Content).ConfigureAwait(false);
                else
                {
                    var wroteSpan = false;
                    var offset = 0;
                    var characters = 0;
                    for (var i = 0; i < _spans.Length && output.IsOpen; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var span = _spans[i];
                        if (span.Start >= record.Content.Length)
                            break;

                        var start = span.Start;
                        var end = Math.Min(span.EndExclusive, record.Content.Length);
                        var separate = wroteSpan;
                        if (_mode == CutMode.Characters)
                        {
                            start = AdvanceTo(record.Content.Span, start, ref offset, ref characters);
                            end = AdvanceTo(record.Content.Span, end, ref offset, ref characters);
                        }
                        else if (_mode == CutMode.CompleteBytes)
                        {
                            // A selection may begin inside a scalar. From its first
                            // selected byte through the end, coverage must be continuous.
                            if (start < offset)
                            {
                                start = offset;
                                separate = false;
                            }
                            if (start >= end)
                                continue;
                            start = ScalarStart(record.Content.Span, start, out _);
                            while (true)
                            {
                                var boundary = ScalarStart(record.Content.Span, end, out var after);
                                if (boundary == end)
                                    break;
                                if (i + 1 == _spans.Length || _spans[i + 1].Start != end)
                                {
                                    // A gap discards this scalar even if another
                                    // range resumes before its last byte.
                                    offset = after;
                                    end = boundary;
                                    break;
                                }
                                cancellationToken.ThrowIfCancellationRequested();
                                end = Math.Min(_spans[++i].EndExclusive, record.Content.Length);
                            }
                        }
                        if (start >= end)
                            continue;
                        if (separate && _outputDelimiter is { } delimiter)
                            await output.WriteAsync(delimiter).ConfigureAwait(false);
                        await output.WriteAsync(record.Content[start..end]).ConfigureAwait(false);
                        wroteSpan = true;
                    }
                }

                // Normal EOF completes a final unterminated record. A failed
                // read preserves only the data and terminators actually received.
                if (emitRecord && (record.HasTerminator || !reader.ReadFailure.IsError))
                    await output.WriteByteAsync(_recordTerminator).ConfigureAwait(false);
            }

            return reader.ReadFailure;

            int AdvanceTo(ReadOnlySpan<byte> content, int position, ref int offset, ref int characters)
            {
                while (characters < position && offset < content.Length)
                {
                    if (characters % CancellationCheckInterval == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    var status = Rune.DecodeFromUtf8(content[offset..], out _, out var consumed);
                    offset += status == OperationStatus.Done ? consumed : 1;
                    characters++;
                }
                return offset;
            }

            // Only a valid continuation byte can move a byte boundary.
            // Malformed input keeps its original one-byte positions.
            static int ScalarStart(ReadOnlySpan<byte> content, int position, out int after)
            {
                after = position;
                if (position == content.Length || (content[position] & 0xc0) != 0x80)
                    return position;
                var start = position;
                while (start > 0 && position - start < 3 && (content[start] & 0xc0) == 0x80)
                    start--;
                if (Rune.DecodeFromUtf8(content[start..], out _, out var size) != OperationStatus.Done ||
                    start + size <= position)
                    return position;
                after = start + size;
                return start;
            }

            async ValueTask<bool> WriteFieldRecordAsync(ReadOnlyMemory<byte> content)
            {
                if (_fieldSyntax == FieldSyntax.Trimmed)
                {
                    var first = Scan(content.Span, 0, blanks: true);
                    var last = content.Length;
                    var trimmed = 0;
                    while (last > first && Rune.DecodeLastFromUtf8(content.Span[first..last], out var rune, out var size)
                            == OperationStatus.Done && TextDisplayWidth.IsBlank(rune))
                    {
                        if (++trimmed % CancellationCheckInterval == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        last -= size;
                    }
                    content = content[first..last];
                }

                var nextDelimiter = FindDelimiter(content.Span, 0);
                if (nextDelimiter < 0)
                {
                    if (!_onlyDelimited)
                        await output.WriteAsync(content).ConfigureAwait(false);
                    return !_onlyDelimited;
                }

                var selected = 0;
                if (_spans.Length == 0)
                    return true;

                var delimiter = _outputDelimiter ?? _fieldDelimiter;
                var wroteField = false;
                var start = 0;
                for (var fieldIndex = 0; output.IsOpen; fieldIndex++)
                {
                    if (fieldIndex % CancellationCheckInterval == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (fieldIndex >= _spans[selected].EndExclusive && ++selected == _spans.Length)
                        break;

                    var end = nextDelimiter < 0 ? content.Length : nextDelimiter;
                    if (fieldIndex >= _spans[selected].Start)
                    {
                        if (wroteField)
                            await output.WriteAsync(delimiter).ConfigureAwait(false);
                        await output.WriteAsync(content.Slice(start, end - start)).ConfigureAwait(false);
                        wroteField = true;
                    }

                    if (nextDelimiter < 0)
                        break;
                    start = _fieldSyntax == FieldSyntax.Literal ? nextDelimiter + _fieldDelimiter.Length
                        : Scan(content.Span, nextDelimiter, blanks: true);
                    nextDelimiter = FindDelimiter(content.Span, start);
                }

                return true;
            }

            int FindDelimiter(ReadOnlySpan<byte> content, int start)
            {
                if (_fieldSyntax == FieldSyntax.Literal)
                {
                    var relative = _fieldDelimiter.Length == 1
                        ? content[start..].IndexOf(_fieldDelimiter.Span[0])
                        : content[start..].IndexOf(_fieldDelimiter.Span);
                    return relative < 0 ? -1 : start + relative;
                }
                var end = Scan(content, start, blanks: false);
                return end == content.Length ? -1 : end;
            }

            int Scan(ReadOnlySpan<byte> content, int offset, bool blanks)
            {
                var scanned = 0;
                while (offset < content.Length)
                {
                    if (++scanned % CancellationCheckInterval == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    var valid = Rune.DecodeFromUtf8(content[offset..], out var rune, out var size) == OperationStatus.Done;
                    if ((valid && TextDisplayWidth.IsBlank(rune)) != blanks)
                        break;
                    offset += valid ? size : 1;
                }
                return offset;
            }
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }
    }

    public static bool IsName(string name) => name is "cut" || name.EndsWith("/cut");

    private enum FieldSyntax { Literal, Blanks, Trimmed }
    private enum CutMode { Bytes, CompleteBytes, Characters, Fields }


}
