using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Filters or counts adjacent duplicate lines.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record UniqArgs
{
    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }


    [Argument("Prefix each line with its count.", Short = 'c', Long = "count", AllowRepeated = true)]
    public bool Count { get; init; }
    [Argument("Print only duplicate lines.", Short = 'd', Long = "repeated", AllowRepeated = true)]
    public bool OnlyDuplicates { get; init; }
    [Argument("Print only unique lines.", Short = 'u', Long = "unique", AllowRepeated = true)]
    public bool OnlyUnique { get; init; }
    [Argument("Ignore ASCII case.", Short = 'i', Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }
    [Argument("Historical -N spelling for the number of fields to skip.",
        ShortNames = new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' }, AllowRepeated = true)]
    public bool NumericSkipFields { get; init; }
    [Argument("Skip this many fields before comparing.", Short = 'f', Long = "skip-fields", ConsumeNextValueVerbatim = true)]
    public string[] SkipFields { get; init; } = [];
    [Argument("Skip this many characters after the fields (also +N).", Short = 's', Long = "skip-chars", ConsumeNextValueVerbatim = true)]
    public string[] SkipCharacters { get; init; } = [];
    [Argument("Compare at most this many characters.", Short = 'w', Long = "check-chars", ConsumeNextValueVerbatim = true)]
    public string[] CheckCharacters { get; init; } = [];
    [Argument("Print every repeated record.", Short = 'D', AllowRepeated = true)]
    public bool PrintDuplicates { get; init; }
    [Argument("Print every repeated record (none, prepend, separate).", Long = "all-repeated")]
    public IReadOnlyList<OptionalValue<string>> AllRepeated { get; init; } = [];
    [Argument("Show all records in groups (separate, prepend, append, both).", Long = "group")]
    public IReadOnlyList<OptionalValue<string>> Groups { get; init; } = [];
    [Argument("Use NUL instead of LF to delimit records.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)]
    public bool ZeroTerminated { get; init; }
    [Argument("Optional input and output files, or - for the standard streams.", Name = "file")]
    public IReadOnlyList<RawShellPath> Files { get; init; } = [];
}

/// <summary>Filters or counts adjacent duplicate lines.</summary>
public sealed class Uniq : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<UniqArgs>();

    private readonly TextInputOperand _input;
    private readonly ResolvedPath? _output;
    private readonly CommandInvocation _invocation;
    private readonly UniqArgs _args;
    private readonly byte _terminator;
    private readonly Comparison _comparison;
    private readonly Separation _separation;
    private enum Separation { None, Prepend, Separate, Append, Both }
    private readonly record struct Comparison(int Fields, int Skip, int Width);

    private Uniq(TextInputOperand input, ResolvedPath? output, CommandInvocation invocation, UniqArgs args,
        Comparison comparison, Separation separation)
    {
        _input = input;
        _output = output;
        _invocation = invocation;
        _args = args;
        _comparison = comparison;
        _separation = separation;
        _terminator = args.ZeroTerminated ? (byte)0 : (byte)'\n';
    }

    /// <summary>
    ///     If the provided command invocation is a 'uniq' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'uniq' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 1.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsUniqName(invocation.CommandName))
        {
            return null;
        }

        try
        {
            if (!invocation.TryGetTextArguments(out var words, out var error)
                || !TextToolIO.TryNormalizeOptions(invocation, words,
                    [('f', "skip-fields"), ('s', "skip-chars"), ('w', "check-chars")],
                    plusCountOption: 's', LongNames, out var text, out error, out _))
                return new Error(error, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<UniqArgs>(text);
            var arguments = new List<ITokenizedArguments>(text.Count);
            var separation = Separation.None;
            int? historicalFields = null;
            while (tokens.Shift() is { } token)
            {
                // GNU uniq accumulates the historical digits across groups
                // until an explicit field count resets that accumulator.
                if (token is ShortArgWithValue { Name: 'f' } or LongArgWithValue { Name: "skip-fields" })
                    historicalFields = null;
                if (token is ShortArgSet group)
                    foreach (var flag in group.Options)
                        if (char.IsAsciiDigit(flag))
                            historicalFields = AppendDigit(historicalFields ?? 0, flag);

                if (token is ShortArgSet flags && flags.Options.Contains('D')
                    || token is LongArg { Name: "all-repeated" })
                    separation = Separation.None;
                else if (token is LongArg { Name: "group" })
                    separation = Separation.Separate;
                else if (token is LongArgWithValue { Name: "group" or "all-repeated" } option)
                {
                    ReadOnlySpan<string> choices = option.Name == "all-repeated"
                        ? ["none", "prepend", "separate"] : ["prepend", "append", "separate", "both"];
                    switch (OptionValue.Resolve(option.Value, choices, out var issue))
                    {
                        case "none": separation = Separation.None; break;
                        case "prepend": separation = Separation.Prepend; break;
                        case "separate": separation = Separation.Separate; break;
                        case "append": separation = Separation.Append; break;
                        case "both": separation = Separation.Both; break;
                        default: return Invalid($"{issue} argument '{option.Value}' for '--{option.Name}'");
                    }
                }
                arguments.Add(token);
            }
            var args = Parser.ParseTokenized<UniqArgs>(new TokenizedArguments(arguments));
            if (args.Files.Count > 2)
                return Invalid($"extra operand '{args.Files[2].Raw}'");
            var allRepeated = args.PrintDuplicates || args.AllRepeated.Count != 0;
            if (args.Count && allRepeated)
                return Invalid("printing all duplicated lines and repeat counts is meaningless");
            if (args.Groups.Count != 0 && (args.Count || args.OnlyDuplicates || args.OnlyUnique || allRepeated))
                return Invalid("--group is mutually exclusive with -c/-d/-D/-u");
            if (!TryCount(args.SkipFields, 0, out var fields))
                return Invalid("invalid number of fields to skip");
            if (!TryCount(args.SkipCharacters, 0, out var skip))
                return Invalid("invalid number of characters to skip");
            if (!TryCount(args.CheckCharacters, int.MaxValue, out var width))
                return Invalid("invalid number of characters to compare");

            if (args.Help)
                return TextToolHelp.FromArguments<UniqArgs>("uniq", invocation.StdOut, failureExitCode: 1);
            var paths = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
            return new Uniq(paths.Count == 0 ? TextInputOperand.StandardInput : paths[0],
                paths.Count < 2 ? null : paths[1].Path, invocation, args with { PrintDuplicates = allRepeated },
                new Comparison(historicalFields ?? fields, skip, width), separation);

            Error Invalid(string message) => new(Utf8Text.Encode($"uniq: {message}\n"), invocation, 1);

            // Larger counts are equivalent for any representable record.
            static int AppendDigit(int count, char digit) =>
                (int)Math.Min(int.MaxValue, count * 10L + digit - '0');

            static bool TryCount(string[] options, int initial, out int count)
            {
                count = initial;
                foreach (var option in options)
                {
                    var value = option.AsSpan();
                    if (value.StartsWith('+'))
                        value = value[1..];
                    if (value.IsEmpty)
                        return false;
                    count = 0;
                    foreach (var digit in value)
                    {
                        if (!char.IsAsciiDigit(digit))
                            return false;
                        count = AppendDigit(count, digit);
                    }
                }
                return true;
            }
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"uniq: {ex.Message}\n"), invocation, 1);
        }
    }

    /// <summary>
    /// Executes the uniq tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        // Keep the implicit stdin label empty for read diagnostics.
        TextInputOperand[] inputs = _args.Files.Count == 0 ? [] : [_input];
        var result = await SequentialTextInputs.ProcessAsync(host, inputs, null, _invocation.StdIn,
            _invocation.StdOut, diagnostics, "uniq", ProcessAsync, OpenFailedAsync, cancellationToken).ConfigureAwait(false);
        return result.ExitCode;

        async ValueTask<bool> OpenFailedAsync(ReadOnlyMemory<byte> name, OperationError? error)
        {
            ReadOnlyMemory<byte> message;
            if (error is not { Kind: OperationErrorKind.IsDirectory } directory)
                message = ShellToolErrors.FormatPathError("uniq", name, error);
            else if (_output is { } path && await TextToolIO.OpenEmptyOutputAsync(
                        host, path, FileCreationMode.OpenOrCreate, cancellationToken)
                    .ConfigureAwait(false) is { } failure)
                message = ShellToolErrors.FormatPathError("uniq", path.Display, failure);
            else
                message = TextToolIO.FormatInputError("uniq: error reading "u8, name, ": "u8, directory.Message);
            await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return false;
        }

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            if (_output is not { } path)
                return await FilterAsync(input, _invocation.StdOut).ConfigureAwait(false);

            // The input is open before any truncation. For aliases, the host keeps the original
            // input snapshot readable while the output descriptor receives the filtered version.
            var opened = await host.OpenWritableFileAsync(path.Lookup, WritableFileOpenMode.WriteTruncate,
                FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
                return await ReportAsync(opened.Error ?? new OperationError("Cannot open file\n"), ByteReadResult.EndOfFile).ConfigureAwait(false);

            var failed = true;
            OperationError? closeError;
            TextInputProcessingResult processed;
            try
            {
                processed = await FilterAsync(input, descriptor).ConfigureAwait(false);
                failed = processed.Read.IsError || processed.Output.IsError;
            }
            finally
            {
                closeError = await host.CloseOwnedDescriptorAsync(descriptor, failed).ConfigureAwait(false);
            }

            if (processed.Output.Error is { } writeError)
                return await ReportAsync(writeError, processed.Read).ConfigureAwait(false);
            if (closeError is { } error)
                return await ReportAsync(error, processed.Read).ConfigureAwait(false);
            return processed;

            async Task<TextInputProcessingResult> ReportAsync(OperationError error, ByteReadResult read)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("uniq", path.Display, error),
                    cancellationToken).ConfigureAwait(false);
                return new TextInputProcessingResult(read, DescriptorWriteResult.Failure(error));
            }
        }

        async Task<TextInputProcessingResult> FilterAsync(SequentialTextInput input, FileDescriptor destination)
        {
            using var previous = new ByteMemoryBuilder(0, host.MemoryBudget);
            using var outputBuffer = new ByteMemoryBuilder(0, host.MemoryBudget);
            var emitAll = _args.PrintDuplicates || _args.Groups.Count > 0;
            var emitted = false;
            ReadOnlyMemory<byte> previousKey = default;
            long count = 0;
            using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, input.Descriptor, _terminator,
                DelimitedRecordStorage.Reusable, inputMemory.Grow,
                keepBorrow: input.Descriptor != destination && input.Descriptor != _invocation.StdErr, cancellationToken);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!reader.TryReadBufferedRecord(out var line))
                {
                    if (await reader.ReadNextAsync().ConfigureAwait(false) is not { } next)
                        break;
                    line = next;
                }
                var key = Key(line.Content.Span);
                var same = count != 0 && Matches(previousKey, line.Content[key]);
                if (count != 0 && (!same || emitAll))
                {
                    var output = await EmitAsync(lastInGroup: !same, final: false).ConfigureAwait(false);
                    if (!output.CanAcceptMore)
                        return new TextInputProcessingResult(reader.ReadFailure, output);
                }
                if (!same || emitAll)
                {
                    // Hold one record. When printing all duplicates, seeing the next matching
                    // record lets us release this one without buffering the rest of the run.
                    previous.Truncate(0);
                    previous.Append(line.Content);
                    previousKey = previous.ToMemory()[key];
                }
                count = same ? count + 1 : 1;
                if (same && !emitAll)
                {
                    // An exact repeat also has an equal comparison key under every option.
                    // Consume only whole records from this bounded window.
                    var bytes = reader.BufferedBytes.Span;
                    var representative = previous.ToMemory().Span;
                    var consumed = 0;
                    while (bytes.Length - consumed > representative.Length &&
                           bytes[consumed + representative.Length] == _terminator &&
                           bytes.Slice(consumed, representative.Length).SequenceEqual(representative))
                    {
                        consumed += representative.Length + 1;
                        count++;
                    }
                    if (consumed != 0)
                        reader.SkipBufferedRecords(consumed);
                }
                if (inputMemory.Bytes != DelimitedRecordReader.RawReadBufferMemoryBytes)
                    inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
            }
            // Completed groups remain useful even when the next input read failed.
            var finalOutput = count == 0 ? DescriptorWriteResult.Open
                : await EmitAsync(lastInGroup: true, final: true).ConfigureAwait(false);
            return new TextInputProcessingResult(reader.ReadFailure, finalOutput);

            ValueTask<DescriptorWriteResult> EmitAsync(bool lastInGroup, bool final)
            {
                if (lastInGroup && (((_args.OnlyDuplicates || _args.PrintDuplicates) && count == 1)
                    || (_args.OnlyUnique && count > 1)))
                    return ValueTask.FromResult(DescriptorWriteResult.Open);

                outputBuffer.Truncate(0);
                if (count == 1 && (_separation is Separation.Prepend or Separation.Both
                    || (_separation == Separation.Separate && emitted)))
                    outputBuffer.Append(_terminator);
                emitted = true;
                if (_args.Count)
                {
                    Span<byte> field = stackalloc byte[20];
                    var length = NumberFormatting.WriteCountField(count, 7, (byte)' ', field);
                    outputBuffer.Append(field[..length]);
                }
                outputBuffer.Append(previous.ToMemory()).Append(_terminator);
                if (lastInGroup && (_separation == Separation.Append || (_separation == Separation.Both && final)))
                    outputBuffer.Append(_terminator);
                return host.WriteAsync(destination, outputBuffer.ToMemory(), cancellationToken);
            }
        }
    }

    private Range Key(ReadOnlySpan<byte> line)
    {
        var offset = 0;
        for (var field = 0; field < _comparison.Fields && offset < line.Length; field++)
        {
            while (offset < line.Length && IsBlank(line[offset..], out var length))
                offset += length;
            while (offset < line.Length && !IsBlank(line[offset..], out var length))
                offset += length;
        }
        offset += PrefixLength(line[offset..], _comparison.Skip);
        return offset..(offset + PrefixLength(line[offset..], _comparison.Width));

        static bool IsBlank(ReadOnlySpan<byte> content, out int length)
        {
            if (content[0] < 128)
            {
                length = 1;
                return content[0] is (byte)' ' or (byte)'\t';
            }
            if (Rune.DecodeFromUtf8(content, out var rune, out length) != System.Buffers.OperationStatus.Done)
            {
                length = 1;
                return false;
            }
            return TextDisplayWidth.IsBlank(rune);
        }

        static int PrefixLength(ReadOnlySpan<byte> content, int characters)
        {
            if (characters >= content.Length)
                return content.Length;
            var bytes = 0;
            while (bytes < content.Length && characters-- > 0)
                bytes += Utf8Text.FirstCharacterLength(content[bytes..]);
            return bytes;
        }
    }

    /// <summary>
    /// Determines whether two lines should be considered equal for uniq output.
    /// </summary>
    private bool Matches(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right) =>
        left.Length == right.Length && (_args.IgnoreCase
            ? ByteMemoryComparer.CompareAsciiIgnoreCase(left.Span, right.Span) == 0
            : left.Span.SequenceEqual(right.Span));

    /// <summary>
    /// Returns true when the invocation name refers to uniq.
    /// </summary>
    private static bool IsUniqName(string name) => name is "uniq" || name.EndsWith("/uniq", StringComparison.Ordinal);

}
