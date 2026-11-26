using System;
using System.Linq;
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

[Arguments("Joins sorted text records on a selected field.")]
public partial record JoinArgs
{
    [Argument("Use this input and output field separator.", Short = 't')]
    public string? Separator { get; init; }

    [Argument("Join on this field of the first file.", Short = '1')]
    public int? FirstField { get; init; }

    [Argument("Join on this field of the second file.", Short = '2')]
    public int? SecondField { get; init; }

    [Argument("Select these output fields.", Short = 'o')]
    public string[] OutputFields { get; init; } = [];

    [Argument("Include unpaired lines from this file.", Short = 'a')]
    public int[] IncludeUnpaired { get; init; } = [];

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Joins sorted text records on a selected field.</summary>
public sealed class Join : IShellTool
{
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
          -o LIST   select output fields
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
        if (invocation.CommandName is not "join" && !invocation.CommandName.EndsWith("/join"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
        }

        var normalizedArguments = new List<string>(invocation.Arguments.Count);
        var parseOptions = true;
        for (var index = 0; index < invocation.Arguments.Count; index++)
        {
            if (!invocation.TryDecodeArgument(invocation.Arguments[index], out var argument, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (argument == "--")
            {
                parseOptions = false;
            }

            if (parseOptions
                && argument.Length > 2
                && argument[0] == '-'
                && argument[1] is 't' or '1' or '2' or 'o' or 'a')
            {
                normalizedArguments.Add(argument[..2]);
                normalizedArguments.Add(argument[2..]);
            }
            else
            {
                normalizedArguments.Add(argument);
            }
        }

        JoinArgs args;
        try
        {
            args = Parser.Parse<JoinArgs>([.. normalizedArguments]);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"join: {ex.Message}\n"), invocation, 2);
        }

        var firstField = args.FirstField ?? 1;
        var secondField = args.SecondField ?? 1;
        if (firstField <= 0 || secondField <= 0)
        {
            return new Error(Utf8Text.Encode("join: field numbers must be positive\n"), invocation, 2);
        }

        byte? separator = null;
        if (args.Separator != null)
        {
            if (!TextToolIO.TryDecodeDelimiterList(args.Separator, out var decoded)
                || decoded.Length != 1
                || TextToolIO.IsEmptyDelimiter(decoded.Span[0]))
            {
                return new Error(Utf8Text.Encode(
                    "join: -t requires one non-empty single-byte separator\n"), invocation, 2);
            }

            separator = decoded.Span[0];
        }

        var includeFirst = false;
        var includeSecond = false;
        for (var index = 0; index < args.IncludeUnpaired.Length; index++)
        {
            if (args.IncludeUnpaired[index] == 1)
            {
                includeFirst = true;
            }
            else if (args.IncludeUnpaired[index] == 2)
            {
                includeSecond = true;
            }
            else
            {
                return new Error(Utf8Text.Encode("join: -a accepts only file number 1 or 2\n"), invocation, 2);
            }
        }

        var outputFields = new List<OutputField>();
        var firstProjectionIndices = new Dictionary<int, int>();
        var secondProjectionIndices = new Dictionary<int, int>();
        for (var index = 0; index < args.OutputFields.Length; index++)
        {
            if (!TryParseOutputFields(
                    args.OutputFields[index],
                    outputFields,
                    firstProjectionIndices,
                    secondProjectionIndices))
            {
                return new Error(Utf8Text.Encode(
                    $"join: invalid output field list '{args.OutputFields[index]}'\n"), invocation, 2);
            }
        }

        var firstProjections = BuildProjectionPlan(firstProjectionIndices);
        var secondProjections = BuildProjectionPlan(secondProjectionIndices);

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("join: expected exactly two file operands\n"), invocation, 2);
        }

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        if (TextToolIO.ReferToSameStandardInput(operands))
        {
            return new Error(Utf8Text.Encode("join: both files cannot be standard input\n"), invocation, 2);
        }

        var options = new JoinOptions(
            firstField,
            secondField,
            separator,
            separator ?? (byte)' ',
            includeFirst,
            includeSecond,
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
                while (valueOffset < valueSpan.Length && valueSpan[valueOffset] is ',' or ' ')
                    valueOffset++;
                if (valueOffset >= valueSpan.Length)
                    break;

                var partStart = valueOffset;
                while (valueOffset < valueSpan.Length && valueSpan[valueOffset] is not (',' or ' '))
                    valueOffset++;

                var part = valueSpan[partStart..valueOffset];
                parsedAny = true;
                if (part.Length == 1 && part[0] == '0')
                {
                    fields.Add(new OutputField(OutputFieldSource.Key, ProjectionIndex: 0));
                    continue;
                }

                if (part.Length < 3 || part[0] is not ('1' or '2') || part[1] != '.'
                    || !int.TryParse(part[2..], out var field) || field <= 0)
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
        var failed = false;
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException exception)
        {
            failed = true;
            await output.FlushAsync().ConfigureAwait(false);
            await new ShellDiagnosticWriter(host, _stdErr).WriteAsync(
                Utf8Text.Encode(exception.Message), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            selectedFields = [];

            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs,
                operationFailed: failed || output.Result.IsError || TextToolIO.HasReadFailure(inputs)).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            await new ShellDiagnosticWriter(host, _stdErr).WriteAsync(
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

            var left = await ReadRecordAsync(inputs[0], _options.FirstField).ConfigureAwait(false);
            var right = await ReadRecordAsync(inputs[1], _options.SecondField).ConfigureAwait(false);
            while (output.IsOpen && (left != null || right != null))
            {
                if (left == null)
                {
                    if (_options.IncludeSecondUnpaired)
                        await WriteRecordAsync(null, right, null, null).ConfigureAwait(false);

                    right = await ReadRecordAsync(inputs[1], _options.SecondField).ConfigureAwait(false);
                    continue;
                }

                if (right == null)
                {
                    if (_options.IncludeFirstUnpaired)
                        await WriteRecordAsync(left, null, null, null).ConfigureAwait(false);

                    left = await ReadRecordAsync(inputs[0], _options.FirstField).ConfigureAwait(false);
                    continue;
                }

                var comparison = ByteMemoryComparer.Compare(left.Value.Key.Span, right.Value.Key.Span);
                if (comparison < 0)
                {
                    if (_options.IncludeFirstUnpaired)
                        await WriteRecordAsync(left, null, null, null).ConfigureAwait(false);

                    left = await ReadRecordAsync(inputs[0], _options.FirstField).ConfigureAwait(false);
                    continue;
                }

                if (comparison > 0)
                {
                    if (_options.IncludeSecondUnpaired)
                        await WriteRecordAsync(null, right, null, null).ConfigureAwait(false);

                    right = await ReadRecordAsync(inputs[1], _options.SecondField).ConfigureAwait(false);
                    continue;
                }

                var currentLeft = left.Value;
                var groupKey = currentLeft.Key;
                var nextLeft = await ReadRecordAsync(inputs[0], _options.FirstField).ConfigureAwait(false);
                var hasMultipleLeftRecords = nextLeft is { } candidate
                    && ByteMemoryComparer.Compare(groupKey.Span, candidate.Key.Span) == 0;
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

                        var followingRight = await ReadRecordAsync(inputs[1], _options.SecondField)
                            .ConfigureAwait(false);
                        if (followingRight is not { } rightRecord)
                            break;

                        if (ByteMemoryComparer.Compare(groupKey.Span, rightRecord.Key.Span) != 0)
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
                    while (output.IsOpen
                           && nextLeft is { } followingLeft
                           && ByteMemoryComparer.Compare(groupKey.Span, followingLeft.Key.Span) == 0)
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

                        nextLeft = await ReadRecordAsync(inputs[0], _options.FirstField).ConfigureAwait(false);
                    }
                }
                finally
                {
                    retainingGroup = false;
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
            var readFailed = await TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, "join", cancellationToken).ConfigureAwait(false);
            return output.Result.IsError || readFailed ? 1 : 0;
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

        async ValueTask<JoinedRecord?> ReadRecordAsync(TextInput input, int keyField)
        {
            const int InputCount = 2;
            const long RecordWorkspaceBytesPerByte = 4;
            // Two current records can overlap a new read. Keep a conservative allowance
            // for their backing capacity while replacing the previous streaming record.
            recordMemory.Resize((long)InputCount * DelimitedRecordReader.RawReadBufferSize
                + InputCount * largestStreamingRecordBytes);
            var record = await input.ReadRecordAsync().ConfigureAwait(false);
            largestStreamingRecordBytes = Math.Max(largestStreamingRecordBytes,
                RecordWorkspaceBytesPerByte * (record?.Content.Length ?? 0));
            return record is { } value ? ParseRecord(value, keyField) : null;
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

        JoinedRecord ParseRecord(DelimitedRecord record, int keyField)
        {
            var key = GetField(record.Content, _options.Separator, keyField);
            return new JoinedRecord(record.Content, key, keyField);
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
                if (left is { } leftRecord)
                    await WriteNonKeyFieldsAsync(leftRecord).ConfigureAwait(false);
                if (right is { } rightRecord)
                    await WriteNonKeyFieldsAsync(rightRecord).ConfigureAwait(false);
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

            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);

            async ValueTask WriteNonKeyFieldsAsync(JoinedRecord record)
            {
                var fieldNumber = 0;
                var fieldCursor = 0;
                while (ByteFields.TryReadNext(
                           record.Content.Span,
                           _options.Separator,
                           ByteFieldWhitespace.Blanks,
                           ref fieldCursor,
                           out var fieldStart,
                           out var fieldEnd))
                {
                    fieldNumber++;
                    if (fieldNumber != record.KeyField)
                    {
                        await WriteFieldAsync(record.Content[fieldStart..fieldEnd]).ConfigureAwait(false);
                    }
                }
            }

            async ValueTask WriteFieldAsync(ReadOnlyMemory<byte> field)
            {
                if (!isFirstField)
                    await output.WriteByteAsync(_options.OutputSeparator).ConfigureAwait(false);
                await output.WriteAsync(field).ConfigureAwait(false);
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
                       ByteFieldWhitespace.Blanks,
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

        static ReadOnlyMemory<byte> GetField(
            ReadOnlyMemory<byte> content,
            byte? separator,
            int fieldNumber)
        {
            return ByteFields.TryGetField(
                content.Span,
                fieldNumber,
                separator,
                ByteFieldWhitespace.Blanks,
                out var start,
                out var end)
                ? content[start..end]
                : ReadOnlyMemory<byte>.Empty;
        }
    }

    private readonly record struct JoinedRecord(
        ReadOnlyMemory<byte> Content,
        ReadOnlyMemory<byte> Key,
        int KeyField);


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
        byte? Separator,
        byte OutputSeparator,
        bool IncludeFirstUnpaired,
        bool IncludeSecondUnpaired,
        OutputField[] OutputFields,
        OutputProjection[] FirstProjections,
        OutputProjection[] SecondProjections);
}
