using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Joins sorted text records on a selected field.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record JoinArgs
{
    [Argument("Use this input and output field separator.", Short = 't', ConsumeNextValueVerbatim = true)]
    public string? Separator { get; init; }

    [Argument("Join on this field of the first file.", Short = '1', ConsumeNextValueVerbatim = true)]
    public int? FirstField { get; init; }

    [Argument("Join on this field of the second file.", Short = '2', ConsumeNextValueVerbatim = true)]
    public int? SecondField { get; init; }

    [Argument("Select these output fields.", Short = 'o', ConsumeNextValueVerbatim = true)]
    public string[] OutputFields { get; init; } = [];

    [Argument("Include unpaired lines from this file.", Short = 'a', ConsumeNextValueVerbatim = true)]
    public int[] IncludeUnpaired { get; init; } = [];

    [Argument("Join on the same field of both files.", Short = 'j', ConsumeNextValueVerbatim = true)]
    public int? CommonField { get; init; }

    [Argument("Select unpaired lines and suppress matched pairs.", Short = 'v', ConsumeNextValueVerbatim = true)]
    public int[] OnlyUnpaired { get; init; } = [];

    [Argument("Replace missing or empty output fields with this text.", Short = 'e', ConsumeNextValueVerbatim = true)]
    public string[] EmptyFields { get; init; } = [];

    [Argument("Pair the first records as headers.", Long = "header", AllowRepeated = true)]
    public bool Header { get; init; }

    [Argument("Use NUL instead of LF to delimit records.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)]
    public bool ZeroTerminated { get; init; }

    [Argument("Ignore ASCII case in the selected key.", Short = 'i', Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }

    [Argument("Stop on the first out-of-order key.", Long = "check-order", AllowRepeated = true)]
    public bool CheckOrder { get; init; }

    [Argument("Skip input order checks.", Long = "nocheck-order", AllowRepeated = true)]
    public bool NoCheckOrder { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Joins sorted text records on a selected field.</summary>
public sealed class Join : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<JoinArgs>();

    private const int MaxCachedSelectedFields = 64 * 1024;
    private const long RetainedRecordOverheadBytes = 256;
    private const int ProjectionSlotBytes = 2 * sizeof(long);
    private const int ProjectionArrayOverheadBytes = 32;

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: join [OPTION]... FILE1 FILE2
        Join sorted text records on a selected field.

          -t CHAR   use CHAR as the input and output field separator
          -1 FIELD  join on FIELD of FILE1
          -2 FIELD  join on FIELD of FILE2
          -j FIELD  join on FIELD of both files
          -o LIST   select output fields, or use auto for the widths of the first rows
          -e TEXT   replace empty output fields
          -v FILENO select unpaired lines from file 1 or 2 and suppress matched lines
          -z, --zero-terminated  end records with NUL instead of newline
          -i, --ignore-case  fold ASCII case when comparing keys
              --check-order  stop at the first unsorted record
              --nocheck-order  skip input order checks
              --header  join the first lines as headers
          -a FILENO include unpaired lines from file 1 or 2
              --help  display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly JoinOptions _options;

    private Join(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        JoinOptions options)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _options = options;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "join" && !invocation.CommandName.EndsWith("/join", StringComparison.Ordinal))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
        }

        JoinArgs args;
        int? first = null, second = null;
        string? separatorText = null;
        var order = OrderCheck.Automatic;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('t', null), ('1', null), ('2', null), ('o', null), ('a', null), ('j', null), ('v', null),
                 ('e', null)],
                out var text, out var error))
                return new Error(error, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<JoinArgs>(text);
            var arguments = new List<ITokenizedArguments>(text.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgWithValue { Name: '1' or '2' or 'j' } key)
                {
                    if (!int.TryParse(key.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                        out var number) || number <= 0)
                        return Invalid("field numbers must be positive");
                    if (key.Name != '2' && !Agree(ref first, number) || key.Name != '1' && !Agree(ref second, number))
                        return Invalid("incompatible join fields");
                }
                else if (token is ShortArgWithValue { Name: 't' } tab)
                {
                    if (separatorText != null && separatorText != tab.Value)
                        return Invalid("incompatible tabs");
                    separatorText = tab.Value;
                }
                order = MergeOrder.Select(order, token);
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<JoinArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(ex.Message);
        }

        static bool Agree(ref int? field, int number) => (field ??= number) == number;
        Error Invalid(string message) => new(Utf8Text.Encode($"join: {message}\n"), invocation, 1);

        byte? separator = null;
        if (separatorText is { Length: > 0 })
        {
            if (separatorText == @"\0")
                separator = 0;
            else if (separatorText.Length == 1 && char.IsAscii(separatorText[0]))
                separator = (byte)separatorText[0];
            else
                return Invalid("-t requires a single byte");
        }
        var whitespace = separatorText == "" ? ByteFieldWhitespace.WholeRecord
            : args.ZeroTerminated ? ByteFieldWhitespace.BlanksAndLineFeed : ByteFieldWhitespace.Blanks;
        var replacement = args.EmptyFields.FirstOrDefault() ?? "";
        if (args.EmptyFields.Any(value => value != replacement))
            return Invalid("conflicting empty-field replacement strings");

        var includeFirst = false;
        var includeSecond = false;
        foreach (var file in args.IncludeUnpaired.Concat(args.OnlyUnpaired))
        {
            if (file == 1)
                includeFirst = true;
            else if (file == 2)
                includeSecond = true;
            else
                return Invalid("expected file number 1 or 2");
        }

        var automatic = false;
        var outputFields = new List<OutputField>();
        var firstProjectionIndices = new Dictionary<int, int>();
        var secondProjectionIndices = new Dictionary<int, int>();
        for (var index = 0; index < args.OutputFields.Length; index++)
        {
            if (args.OutputFields[index] == "auto")
            {
                automatic = true;
                continue;
            }
            if (!TryParseOutputFields(
                    args.OutputFields[index],
                    outputFields,
                    firstProjectionIndices,
                    secondProjectionIndices))
            {
                return new Error(Utf8Text.Encode(
                    $"join: invalid output field list '{args.OutputFields[index]}'\n"), invocation, 1);
            }
        }

        var firstProjections = BuildProjectionPlan(firstProjectionIndices);
        var secondProjections = BuildProjectionPlan(secondProjectionIndices);

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("join: expected exactly two file operands\n"), invocation, 1);
        }

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        if (TextToolIO.ReferToSameStandardInput(operands))
        {
            return new Error(Utf8Text.Encode("join: both files cannot be standard input\n"), invocation, 1);
        }

        var options = new JoinOptions(
            first ?? 1,
            second ?? 1,
            whitespace,
            separator,
            separator ?? (byte)' ',
            includeFirst,
            includeSecond,
            args.OnlyUnpaired.Length == 0,
            args.Header,
            order,
            args.IgnoreCase,
            automatic && outputFields.Count == 0,
            Utf8Text.Encode(replacement),
            args.ZeroTerminated ? (byte)0 : (byte)'\n',
            [.. outputFields],
            firstProjections,
            secondProjections);
        return new Join(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, options);

        static bool TryParseOutputFields(
            string value,
            List<OutputField> fields,
            Dictionary<int, int> firstProjectionIndices,
            Dictionary<int, int> secondProjectionIndices)
        {
            var valueSpan = value.AsSpan();
            var valueOffset = 0;
            var parsedAny = false;
            while (valueOffset < valueSpan.Length)
            {
                if (valueSpan[valueOffset] is ',' or ' ' or '\t')
                {
                    valueOffset++;
                    if (!parsedAny || valueOffset == valueSpan.Length || valueSpan[valueOffset] is ',' or ' ' or '\t')
                        return false;
                }

                var partStart = valueOffset;
                while (valueOffset < valueSpan.Length && valueSpan[valueOffset] is not (',' or ' ' or '\t'))
                    valueOffset++;

                var part = valueSpan[partStart..valueOffset];
                parsedAny = true;
                if (part.Length == 1 && part[0] == '0')
                {
                    fields.Add(new OutputField(OutputFieldSource.Key, ProjectionIndex: 0));
                    continue;
                }

                if (part.Length < 3 || part[0] is not ('1' or '2') || part[1] != '.'
                    || !int.TryParse(part[2..], NumberStyles.None, CultureInfo.InvariantCulture, out var field) || field <= 0)
                {
                    return false;
                }

                var source = part[0] == '1'
                    ? OutputFieldSource.First
                    : OutputFieldSource.Second;
                var projectionIndices = source == OutputFieldSource.First
                    ? firstProjectionIndices
                    : secondProjectionIndices;
                if (!projectionIndices.TryGetValue(field, out var projectionIndex))
                {
                    projectionIndex = projectionIndices.Count;
                    projectionIndices.Add(field, projectionIndex);
                }

                fields.Add(new OutputField(source, projectionIndex));
            }

            return parsedAny;
        }

        static OutputProjection[] BuildProjectionPlan(Dictionary<int, int> projectionIndices)
        {
            if (projectionIndices.Count == 0)
                return [];

            var projections = new OutputProjection[projectionIndices.Count];
            var projectionIndex = 0;
            foreach (var projection in projectionIndices)
            {
                projections[projectionIndex++] = new OutputProjection(
                    projection.Key,
                    projection.Value);
            }

            Array.Sort(
                projections,
                static (left, right) =>
                {
                    var fieldComparison = left.Field.CompareTo(right.Field);
                    return fieldComparison != 0
                        ? fieldComparison
                        : left.ProjectionIndex.CompareTo(right.ProjectionIndex);
                });
            return projections;
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var retainingGroup = false;
        var order = new MergeOrder(_options.Order, _options.IgnoreCase);
        var lineNumbers = new long[2];
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        using var recordMemory = new MemoryCapacity(host.MemoryBudget, 0);
        using var projectionMemory = new MemoryCapacity(host.MemoryBudget, 0);
        long largestStreamingRecordBytes = 0;
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var inputs = await TextToolIO.OpenInputsAsync(
                host,
                _operands,
                _stdIn,
                _stdOut,
                _stdErr,
                "join",
                TextInputErrorMode.Report,
                ReserveRecordMemory,
                _options.Terminator,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 1;
        }

        var firstProjectionCount = _options.FirstProjections.Length;
        var secondProjectionCount = _options.SecondProjections.Length;
        var selectedFieldCount = checked(firstProjectionCount + secondProjectionCount);
        var selectedFields = Array.Empty<ReadOnlyMemory<byte>>();
        int? leftWidth = null, rightWidth = null;
        ReadOnlyMemory<byte>? replaySuffix = null;
        var completed = false;
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
            completed = true;
        }
        catch (MemoryBudgetExceededException exception)
        {
            await output.FlushAsync().ConfigureAwait(false);
            await diagnostics.WriteAsync(
                Utf8Text.Encode(exception.Message), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        finally
        {
            selectedFields = [];

            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs, output, completed).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatPathError("join", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            if (selectedFieldCount > 0)
            {
                projectionMemory.Resize(ProjectionArrayOverheadBytes + (long)ProjectionSlotBytes * selectedFieldCount);
                selectedFields = new ReadOnlyMemory<byte>[selectedFieldCount];
            }

            var left = await ReadRecordAsync(0).ConfigureAwait(false);
            var right = await ReadRecordAsync(1).ConfigureAwait(false);
            if (_options.Automatic)
            {
                leftWidth = CountFields(left);
                rightWidth = CountFields(right);
            }
            if (_options.Header && (left != null || right != null))
            {
                await WriteRecordAsync(left, right, null, null).ConfigureAwait(false);
                if (output.IsOpen && left != null)
                    left = await ReadRecordAsync(0).ConfigureAwait(false);
                if (output.IsOpen && right != null)
                    right = await ReadRecordAsync(1).ConfigureAwait(false);
            }
            while (output.IsOpen && !order.ShouldStop && (left != null || right != null))
            {
                if (left == null)
                {
                    if (_options.IncludeSecondUnpaired)
                        await WriteRecordAsync(null, right, null, null).ConfigureAwait(false);

                    right = await ReadRecordAsync(1).ConfigureAwait(false);
                    continue;
                }

                if (right == null)
                {
                    if (_options.IncludeFirstUnpaired)
                        await WriteRecordAsync(left, null, null, null).ConfigureAwait(false);

                    left = await ReadRecordAsync(0).ConfigureAwait(false);
                    continue;
                }

                var comparison = order.Compare(left.Value.Key, right.Value.Key);
                if (comparison != 0)
                {
                    // GNU reads past the first unmatched key before enabling
                    // automatic order diagnostics for subsequent transitions.
                    if (comparison < 0)
                    {
                        if (_options.IncludeFirstUnpaired)
                            await WriteRecordAsync(left, null, null, null).ConfigureAwait(false);
                        left = await ReadRecordAsync(0).ConfigureAwait(false);
                    }
                    else
                    {
                        if (_options.IncludeSecondUnpaired)
                            await WriteRecordAsync(null, right, null, null).ConfigureAwait(false);
                        right = await ReadRecordAsync(1).ConfigureAwait(false);
                    }
                    order.SawUnpaired = true;
                    continue;
                }

                if (!_options.PrintPairs)
                {
                    // -v removes the entire product. Skip both groups without buffering duplicates.
                    var matchedKey = left.Value.Key;
                    do
                    {
                        left = await ReadRecordAsync(0).ConfigureAwait(false);
                    } while (left is { } l && order.Compare(l.Key, matchedKey) == 0);
                    do
                    {
                        right = await ReadRecordAsync(1).ConfigureAwait(false);
                    } while (right is { } r && order.Compare(r.Key, matchedKey) == 0);
                    continue;
                }

                if (_options.Order == OrderCheck.Always)
                {
                    // GNU validates the keys immediately following both equal-key runs before
                    // publishing any pair of that group. Only strict mode needs both runs retained.
                    memory.Resize(0);
                    retainingGroup = true;
                    var first = await ReadCheckedGroupAsync(0, left.Value).ConfigureAwait(false);
                    if (order.ShouldStop)
                        break;
                    var second = await ReadCheckedGroupAsync(1, right.Value).ConfigureAwait(false);
                    retainingGroup = false;
                    if (order.ShouldStop)
                        break;
                    for (var i = 0; i < first.Count && output.IsOpen; i++)
                    {
                        var selected = SelectLeftFields(first[i]);
                        for (var j = 0; j < second.Count && output.IsOpen; j++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await WriteRecordAsync(first[i], second[j], selected, null).ConfigureAwait(false);
                        }
                    }
                    left = first.NextRecord;
                    right = second.NextRecord;
                    continue;
                }

                var currentLeft = left.Value;
                var groupKey = currentLeft.Key;
                var nextLeft = await ReadRecordAsync(0).ConfigureAwait(false);
                var hasMultipleLeftRecords = nextLeft is { } candidate
                    && order.Compare(groupKey, candidate.Key) == 0;
                var firstRight = right.Value;
                var currentRight = firstRight;
                List<JoinedRecord>? additionalRightRecords = null;
                JoinedRecord? nextRight = null;
                JoinGroup rightGroup;
                var leftCache = SelectLeftFields(currentLeft);
                ReadOnlyMemory<byte>[]? rightFieldCache = null;
                var rightCacheLength = 0;
                var cacheRightFields = hasMultipleLeftRecords
                    && secondProjectionCount is > 0 and <= MaxCachedSelectedFields;
                try
                {
                    memory.Resize(0);
                    retainingGroup = hasMultipleLeftRecords;
                    if (retainingGroup && nextLeft is { } bufferedLeft)
                    {
                        // These records were read before we knew buffering was needed.
                        // Include full raw arrays or geometric split-record capacity,
                        // plus the reader's current raw buffer and first record metadata.
                        ReserveExistingRecord(currentLeft);
                        ReserveExistingRecord(bufferedLeft);
                        ReserveExistingRecord(firstRight);
                        ReserveGroupMemory(DelimitedRecordReader.RawReadBufferSize + RetainedRecordOverheadBytes);
                    }

                    while (output.IsOpen)
                    {
                        var rightCache = CacheRightFields(currentRight);
                        await WriteRecordAsync(currentLeft, currentRight, leftCache, rightCache)
                            .ConfigureAwait(false);
                        if (!output.IsOpen)
                            break;

                        var followingRight = await ReadRecordAsync(1)
                            .ConfigureAwait(false);
                        if (followingRight is not { } rightRecord)
                            break;

                        if (order.Compare(groupKey, rightRecord.Key) != 0)
                        {
                            nextRight = rightRecord;
                            break;
                        }

                        if (hasMultipleLeftRecords)
                        {
                            // Cover record slices and old/new list arrays during growth.
                            ReserveGroupMemory(RetainedRecordOverheadBytes);
                            additionalRightRecords ??= [];
                            additionalRightRecords.Add(rightRecord);
                        }

                        currentRight = rightRecord;
                    }

                    // Replaying the right group does not retain subsequent left records.
                    retainingGroup = false;
                    if (!output.IsOpen)
                        break;

                    if (!hasMultipleLeftRecords)
                    {
                        left = nextLeft;
                        right = nextRight;
                        continue;
                    }

                    rightGroup = new JoinGroup(firstRight, additionalRightRecords, nextRight);
                    if (rightGroup.Count == 1 && !_options.Automatic && _options.OutputFields.Length == 0)
                        replaySuffix = GetReplaySuffix(firstRight);
                    while (output.IsOpen
                           && nextLeft is { } followingLeft
                           && order.Compare(groupKey, followingLeft.Key) == 0)
                    {
                        leftCache = SelectLeftFields(followingLeft);

                        for (var rightIndex = 0;
                             output.IsOpen && rightIndex < rightGroup.Count;
                             rightIndex++)
                        {
                            var rightOffset = (long)rightIndex * secondProjectionCount;
                            SelectedFieldCache? rightCache = rightFieldCache is { } cachedFields
                                                              && rightOffset + secondProjectionCount
                                                              <= rightCacheLength
                                ? new SelectedFieldCache(cachedFields, (int)rightOffset)
                                : null;
                            await WriteRecordAsync(
                                    followingLeft,
                                    rightGroup[rightIndex],
                                    leftCache,
                                    rightCache)
                                .ConfigureAwait(false);
                        }

                        if (!output.IsOpen)
                            break;

                        nextLeft = await ReadRecordAsync(0).ConfigureAwait(false);
                    }
                }
                finally
                {
                    retainingGroup = false;
                    replaySuffix = null;
                    additionalRightRecords?.Clear();
                    rightFieldCache = null;
                }

                left = nextLeft;
                right = rightGroup.NextRecord;
                rightGroup = default;
                additionalRightRecords = null;

                SelectedFieldCache? CacheRightFields(JoinedRecord record)
                {
                    if (!cacheRightFields)
                        return null;

                    var requiredLength = checked(rightCacheLength + secondProjectionCount);
                    if (requiredLength > MaxCachedSelectedFields)
                    {
                        cacheRightFields = false;
                        return null;
                    }

                    if (rightFieldCache == null || rightFieldCache.Length < requiredLength)
                    {
                        var capacity = rightCacheLength == 0
                            ? requiredLength
                            : Math.Min(
                                MaxCachedSelectedFields,
                                Math.Max(requiredLength, rightCacheLength * 2));
                        // Keep old-array charges until the group has been consumed.
                        ReserveGroupMemory(ProjectionArrayOverheadBytes + (long)ProjectionSlotBytes * capacity);
                        var replacement = new ReadOnlyMemory<byte>[capacity];
                        if (rightFieldCache != null)
                        {
                            Array.Copy(rightFieldCache, replacement, rightCacheLength);
                        }

                        rightFieldCache = replacement;
                    }

                    Array.Clear(rightFieldCache, rightCacheLength, secondProjectionCount);
                    SelectFields(
                        record,
                        _options.SecondProjections,
                        rightFieldCache,
                        rightCacheLength);
                    var result = new SelectedFieldCache(rightFieldCache, rightCacheLength);
                    rightCacheLength = requiredLength;
                    return result;
                }
            }

            await output.FlushAsync().ConfigureAwait(false);
            diagnostics.Observe(_stdOut, output.Result);
            var readFailed = TextToolIO.HasReadFailure(inputs);
            if (readFailed && diagnostics.Result.CanAcceptMore)
                await TextToolIO.ReportRecordReadFailuresAsync(host, inputs, _stdErr, "join", cancellationToken)
                    .ConfigureAwait(false);
            if (!readFailed && order.HasError && !order.ShouldStop)
                await diagnostics.WriteAsync("join: input is not in sorted order\n", cancellationToken).ConfigureAwait(false);
            return output.Result.IsError || readFailed || order.HasError ? 1 : 0;
        }

        async ValueTask<JoinGroup> ReadCheckedGroupAsync(int index, JoinedRecord first)
        {
            ReserveExistingRecord(first);
            List<JoinedRecord>? rest = null;
            while (true)
            {
                var next = await ReadRecordAsync(index).ConfigureAwait(false);
                if (next is not { } row || order.Compare(first.Key, row.Key) != 0)
                    return new JoinGroup(first, rest, next);
                ReserveGroupMemory(RetainedRecordOverheadBytes);
                rest ??= [];
                rest.Add(row);
            }
        }

        void ReserveRecordMemory(long bytes)
        {
            if (retainingGroup)
                ReserveGroupMemory(bytes);
            else
                recordMemory.Grow(bytes);
        }

        void ReserveGroupMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }

        void ReserveExistingRecord(JoinedRecord record) =>
            ReserveGroupMemory(DelimitedRecordReader.GetRetainedMemoryBytes(record.Content));

        async ValueTask<JoinedRecord?> ReadRecordAsync(int index)
        {
            if (!output.IsOpen || order.ShouldStop)
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            var input = inputs[index];
            const int InputCount = 2;
            const long RecordWorkspaceBytesPerByte = 4;
            // Two current records can overlap a new read. Keep a conservative allowance
            // for their backing capacity while replacing the previous streaming record.
            recordMemory.Resize((long)InputCount * DelimitedRecordReader.RawReadBufferSize
                + InputCount * largestStreamingRecordBytes);
            var record = await input.ReadRecordAsync().ConfigureAwait(false);
            largestStreamingRecordBytes = Math.Max(largestStreamingRecordBytes,
                RecordWorkspaceBytesPerByte * (record?.Content.Length ?? 0));
            if (record is not { } value)
            {
                order.Release(index);
                return null;
            }
            var key = GetField(value.Content, _options.Separator, index == 0 ? _options.FirstField : _options.SecondField);
            var lineNumber = ++lineNumbers[index];
            if ((!_options.Header || lineNumber > 1) && order.IsFirstDisorder(index, key))
            {
                var name = Utf8Text.Decode(input.DisplayName);
                await diagnostics.WriteAsync(Utf8Text.Encode($"join: {name}:{lineNumber}: is not sorted: "),
                    output, cancellationToken).ConfigureAwait(false);
                var nul = value.Content.Span.IndexOf((byte)0);
                await diagnostics.WriteAsync(nul < 0 ? value.Content : value.Content[..nul], cancellationToken).ConfigureAwait(false);
                await diagnostics.WriteAsync("\n", cancellationToken).ConfigureAwait(false);
                if (order.ShouldStop)
                    return null;
            }
            return new JoinedRecord(value.Content, key);
        }

        SelectedFieldCache? SelectLeftFields(JoinedRecord record)
        {
            if (firstProjectionCount == 0)
                return null;

            Array.Clear(selectedFields, 0, firstProjectionCount);
            SelectFields(
                record,
                _options.FirstProjections,
                selectedFields,
                destinationOffset: 0);
            return new SelectedFieldCache(selectedFields, Offset: 0);
        }

        int CountFields(JoinedRecord? record)
        {
            if (record == null)
                return 0;
            int cursor = 0, count = 0;
            while (ByteFields.TryReadNext(record.Value.Content.Span, _options.Separator, _options.Whitespace,
                       ref cursor, out _, out _))
                count++;
            return count;
        }

        // A single repeated owner often already contains the exact required suffix, including
        // separators. Borrow it from the admitted right group only for the duration of replay.
        ReadOnlyMemory<byte>? GetReplaySuffix(JoinedRecord record)
        {
            if (_options.SecondField != 1 || !_options.EmptyField.IsEmpty)
                return null;

            var content = record.Content.Span;
            var cursor = 0;
            if (!ByteFields.TryReadNext(content, _options.Separator, _options.Whitespace,
                    ref cursor, out _, out var keyEnd))
                return ReadOnlyMemory<byte>.Empty;

            if (_options.Separator == null)
            {
                var previousEnd = keyEnd;
                while (ByteFields.TryReadNext(content, null, _options.Whitespace,
                           ref cursor, out var start, out var end))
                {
                    if (start != previousEnd + 1 || content[previousEnd] != _options.OutputSeparator)
                        return null;
                    previousEnd = end;
                }
                return record.Content[keyEnd..previousEnd];
            }

            return record.Content[keyEnd..];
        }

        async Task WriteRecordAsync(
            JoinedRecord? left,
            JoinedRecord? right,
            SelectedFieldCache? leftFieldCache,
            SelectedFieldCache? rightFieldCache)
        {
            var isFirstField = true;
            if (_options.OutputFields.Length == 0)
            {
                await WriteFieldAsync(left?.Key ?? right?.Key ?? ReadOnlyMemory<byte>.Empty)
                    .ConfigureAwait(false);
                await WriteNonKeyFieldsAsync(left, leftWidth, _options.FirstField).ConfigureAwait(false);
                if (replaySuffix is { } suffix)
                {
                    if (output.TryWriteRecord(suffix.Span, _options.Terminator))
                        return;
                    await output.WriteAsync(suffix).ConfigureAwait(false);
                }
                else
                    await WriteNonKeyFieldsAsync(right, rightWidth, _options.SecondField).ConfigureAwait(false);
            }
            else
            {
                if (firstProjectionCount > 0 && leftFieldCache == null)
                {
                    Array.Clear(selectedFields, 0, firstProjectionCount);
                    if (left is { } leftRecord)
                        SelectFields(leftRecord, _options.FirstProjections, selectedFields, 0);
                }

                if (secondProjectionCount > 0 && rightFieldCache == null)
                {
                    Array.Clear(selectedFields, firstProjectionCount, secondProjectionCount);
                    if (right is { } rightRecord)
                    {
                        SelectFields(
                            rightRecord,
                            _options.SecondProjections,
                            selectedFields,
                            firstProjectionCount);
                    }
                }

                for (var index = 0; index < _options.OutputFields.Length; index++)
                {
                    var selected = _options.OutputFields[index];
                    var field = selected.Source switch
                    {
                        OutputFieldSource.Key => left?.Key ?? right?.Key ?? ReadOnlyMemory<byte>.Empty,
                        OutputFieldSource.First when leftFieldCache is { } cache =>
                            cache.Fields[cache.Offset + selected.ProjectionIndex],
                        OutputFieldSource.Second when rightFieldCache is { } cache =>
                            cache.Fields[cache.Offset + selected.ProjectionIndex],
                        OutputFieldSource.First => selectedFields[selected.ProjectionIndex],
                        OutputFieldSource.Second => selectedFields[firstProjectionCount + selected.ProjectionIndex],
                        _ => ReadOnlyMemory<byte>.Empty
                    };
                    await WriteFieldAsync(field).ConfigureAwait(false);
                }
            }

            await output.WriteByteAsync(_options.Terminator).ConfigureAwait(false);

            async ValueTask WriteNonKeyFieldsAsync(JoinedRecord? record, int? width, int keyField)
            {
                var fieldNumber = 0;
                var fieldCursor = 0;
                if (record is { } row)
                {
                    while (output.IsOpen && fieldNumber < (width ?? int.MaxValue) && ByteFields.TryReadNext(
                               row.Content.Span, _options.Separator, _options.Whitespace,
                               ref fieldCursor, out var start, out var end))
                    {
                        if (++fieldNumber != keyField)
                            await WriteFieldAsync(row.Content[start..end]).ConfigureAwait(false);
                    }
                }
                while (output.IsOpen && fieldNumber < width)
                    if (++fieldNumber != keyField)
                        await WriteFieldAsync(ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
            }

            async ValueTask WriteFieldAsync(ReadOnlyMemory<byte> field)
            {
                if (!isFirstField)
                    await output.WriteByteAsync(_options.OutputSeparator).ConfigureAwait(false);
                await output.WriteAsync(field.IsEmpty ? _options.EmptyField : field).ConfigureAwait(false);
                isFirstField = false;
            }
        }

        void SelectFields(
            JoinedRecord record,
            OutputProjection[] projections,
            ReadOnlyMemory<byte>[] destination,
            int destinationOffset)
        {
            var fieldNumber = 0;
            var fieldCursor = 0;
            var projectionIndex = 0;
            while (projectionIndex < projections.Length
                   && ByteFields.TryReadNext(
                       record.Content.Span,
                       _options.Separator,
                       _options.Whitespace,
                       ref fieldCursor,
                       out var fieldStart,
                       out var fieldEnd))
            {
                fieldNumber++;
                while (projectionIndex < projections.Length
                       && projections[projectionIndex].Field < fieldNumber)
                {
                    projectionIndex++;
                }

                while (projectionIndex < projections.Length
                       && projections[projectionIndex].Field == fieldNumber)
                {
                    destination[destinationOffset + projections[projectionIndex].ProjectionIndex] =
                        record.Content[fieldStart..fieldEnd];
                    projectionIndex++;
                }
            }
        }

        ReadOnlyMemory<byte> GetField(
            ReadOnlyMemory<byte> content,
            byte? separator,
            int fieldNumber)
        {
            return ByteFields.TryGetField(
                content.Span,
                fieldNumber,
                separator,
                _options.Whitespace,
                out var start,
                out var end)
                ? content[start..end]
                : ReadOnlyMemory<byte>.Empty;
        }
    }

    private readonly record struct JoinedRecord(
        ReadOnlyMemory<byte> Content,
        ReadOnlyMemory<byte> Key);


    private readonly struct JoinGroup
    {
        private readonly JoinedRecord _first;
        private readonly List<JoinedRecord>? _additionalRecords;

        public JoinGroup(
            JoinedRecord first,
            List<JoinedRecord>? additionalRecords,
            JoinedRecord? nextRecord)
        {
            _first = first;
            _additionalRecords = additionalRecords;
            NextRecord = nextRecord;
        }

        public int Count => 1 + (_additionalRecords?.Count ?? 0);

        public JoinedRecord? NextRecord { get; }

        public JoinedRecord this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfNegative(index);
                if (index == 0)
                    return _first;
                if (_additionalRecords == null || index > _additionalRecords.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));

                return _additionalRecords[index - 1];
            }
        }
    }

    private enum OutputFieldSource
    {
        Key,
        First,
        Second
    }

    private readonly record struct OutputField(
        OutputFieldSource Source,
        int ProjectionIndex);

    private readonly record struct OutputProjection(int Field, int ProjectionIndex);

    private readonly record struct SelectedFieldCache(
        ReadOnlyMemory<byte>[] Fields,
        int Offset);

    private readonly record struct JoinOptions(
        int FirstField,
        int SecondField,
        ByteFieldWhitespace Whitespace,
        byte? Separator,
        byte OutputSeparator,
        bool IncludeFirstUnpaired,
        bool IncludeSecondUnpaired,
        bool PrintPairs,
        bool Header,
        OrderCheck Order,
        bool IgnoreCase,
        bool Automatic,
        ReadOnlyMemory<byte> EmptyField,
        byte Terminator,
        OutputField[] OutputFields,
        OutputProjection[] FirstProjections,
        OutputProjection[] SecondProjections);
}
