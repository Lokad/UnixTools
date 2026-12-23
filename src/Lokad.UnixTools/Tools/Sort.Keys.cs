using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Sort
{
    private readonly record struct LineEntry(
        ReadOnlyMemory<byte> Line,
        ReadOnlyMemory<byte>[] Keys,
        ExtendedFloatingPoint[] GeneralKeys,
        NumericKey[] Numbers,
        long InputIndex)
    {
        public ReadOnlySpan<byte> Key(int index) => Keys.Length == 0 ? Line.Span : Keys[index].Span;
    }

    /// <summary>Offsets into the original key, with the sign and human-size rank folded together.</summary>
    private readonly record struct NumericKey(int Start, int WholeLength, int FractionLength, int Rank)
    {
        public static NumericKey Parse(ReadOnlySpan<byte> key, bool human)
        {
            var number = DecimalPrefix.Parse(key, DecimalPrefixSyntax.Numeric);
            if (number.Sign == 0)
                return default;
            var suffix = !human ? 0 : number.Suffix == (byte)'k' ? 1 : "KMGTPEZYRQ"u8.IndexOf(number.Suffix) + 1;
            // With a zero whole part the decimal point immediately precedes the fraction.
            if (!key.Overlaps(number.Whole, out var start))
            {
                key.Overlaps(number.Fraction, out start);
                start--;
            }
            return new NumericKey(start, number.Whole.Length, number.Fraction.Length, number.Sign * (suffix + 1));
        }

        public int CompareTo(NumericKey other, ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            var result = Rank.CompareTo(other.Rank);
            if (result != 0 || Rank == 0)
                return result;

            result = WholeLength.CompareTo(other.WholeLength);
            if (result == 0)
                result = left.Slice(Start, WholeLength).SequenceCompareTo(right.Slice(other.Start, other.WholeLength));
            if (result == 0)
                result = Fraction(left).SequenceCompareTo(other.Fraction(right));
            return Rank > 0 ? result : -result;
        }

        private ReadOnlySpan<byte> Fraction(ReadOnlySpan<byte> value) =>
            FractionLength == 0 ? default : value.Slice(Start + WholeLength + 1, FractionLength);
    }

    /// <summary>One serialized scratch area per invocation. Entries retain their own slices, never the offsets.</summary>
    private sealed class KeyReader
    {
        private readonly record struct Boundary(KeyPosition Position, int Slot);
        private readonly IReadOnlyList<SortKey> _keys;
        private readonly byte? _separator;
        private readonly Boundary[] _boundaries;
        private readonly int[] _offsets;
        private readonly bool _general;
        private readonly bool _numeric;
        private readonly bool _wholeLine;
        private readonly MemoryCapacity _scratch;
        private readonly Action<long> _reserveWorkspace;
        private readonly CancellationToken _cancellationToken;
        private long _workspace;

        public KeyReader(IReadOnlyList<SortKey> keys, FieldSeparator separator, MemoryCapacity scratch,
            CancellationToken cancellationToken)
        {
            _keys = keys;
            _separator = separator.IsCustom ? separator.Value : null;
            _scratch = scratch;
            _reserveWorkspace = ReserveWorkspace;
            _cancellationToken = cancellationToken;
            _general = keys.Any(key => key.Comparison.Mode == ComparisonMode.GeneralNumeric);
            _numeric = keys.Any(key => key.Comparison.Mode is ComparisonMode.Numeric or ComparisonMode.HumanNumeric);
            _wholeLine = keys[0].Start.Field == 0 && !NeedsFilter(keys[0].Comparison);
            if (keys[0].Start.Field == 0)
            {
                _boundaries = [];
                _offsets = [];
                return;
            }

            scratch.Grow(128L + 48L * keys.Count);
            _offsets = new int[keys.Count * 2];
            _boundaries = new Boundary[keys.Count + keys.Count(key => key.End.HasValue)];
            var count = 0;
            for (var index = 0; index < keys.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _boundaries[count++] = new Boundary(keys[index].Start, index * 2);
                if (keys[index].End is { } end)
                    _boundaries[count++] = new Boundary(end, index * 2 + 1);
            }
            Array.Sort(_boundaries, static (a, b) => a.Position.Field.CompareTo(b.Position.Field));
        }

        // A single integral key fits directly in the ordering record. Fractional or
        // arbitrary precision keys require the general representation for the entire sort.
        public bool TryInteger(ReadOnlySpan<byte> line, out int value)
        {
            value = 0;
            if (!_wholeLine)
            {
                LocateFields(line);
                var end = _keys[0].End.HasValue ? _offsets[1] : line.Length;
                line = line.Slice(_offsets[0], Math.Max(0, end - _offsets[0]));
            }
            var number = DecimalPrefix.Parse(line, DecimalPrefixSyntax.Numeric);
            if (!number.Fraction.IsEmpty || number.Whole.Length > 9)
                return false;
            foreach (var digit in number.Whole)
                value = value * 10 + digit - '0';
            value *= number.Sign;
            return true;
        }

        public LineEntry Create(ReadOnlyMemory<byte> line, long inputIndex, MemoryCapacity retained)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            // Includes list growth, array headers and the selected keys retained by this entry.
            retained.Grow(256L + (_wholeLine ? 0 : 16L * _keys.Count)
                + (_general ? 32L * _keys.Count : 0) + (_numeric ? 24L + 16L * _keys.Count : 0));
            if (_wholeLine && !_general && !_numeric)
                return new LineEntry(line, [], [], [], inputIndex);

            if (_boundaries.Length != 0)
                LocateFields(line.Span);

            var keys = _wholeLine ? Array.Empty<ReadOnlyMemory<byte>>() : new ReadOnlyMemory<byte>[_keys.Count];
            var numbers = _numeric ? new NumericKey[_keys.Count] : Array.Empty<NumericKey>();
            var generalKeys = _general ? new ExtendedFloatingPoint[_keys.Count] : Array.Empty<ExtendedFloatingPoint>();
            for (var index = 0; index < _keys.Count; index++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var key = _keys[index];
                var content = line;
                if (_boundaries.Length != 0)
                {
                    var start = _offsets[index * 2];
                    var end = key.End.HasValue ? _offsets[index * 2 + 1] : line.Length;
                    content = line.Slice(start, Math.Max(0, end - start));
                }

                if (NeedsFilter(key.Comparison))
                {
                    retained.Grow(24L + content.Length);
                    var filtered = new byte[content.Length];
                    var position = 0;
                    var count = 0;
                    while (TryReadComparableByte(content.Span, ref position, key.Comparison, out var value))
                        filtered[count++] = value;
                    content = filtered.AsMemory(0, count);
                }

                if (!_wholeLine)
                    keys[index] = content;
                if (key.Comparison.Mode == ComparisonMode.GeneralNumeric)
                    generalKeys[index] = ExtendedFloatingPoint.ParseGeneral(content.Span, _reserveWorkspace, _cancellationToken);
                else if (key.Comparison.Mode is ComparisonMode.Numeric or ComparisonMode.HumanNumeric)
                    numbers[index] = NumericKey.Parse(content.Span, key.Comparison.Mode == ComparisonMode.HumanNumeric);
            }
            return new LineEntry(line, keys, generalKeys, numbers, inputIndex);
        }

        private static bool NeedsFilter(ComparisonOptions options) =>
            options.Mode == ComparisonMode.Version && (options.DictionaryOrder || options.IgnoreNonprinting);

        private void ReserveWorkspace(long bytes)
        {
            if (bytes <= _workspace)
                return;
            _scratch.Grow(bytes - _workspace);
            _workspace = bytes;
        }

        // Endpoints are visited in field order regardless of key priority. GNU byte offsets
        // can extend beyond a field, but never beyond the record.
        private void LocateFields(ReadOnlySpan<byte> line)
        {
            var field = 0;
            var cursor = 0;
            var start = 0;
            var end = 0;
            foreach (var boundary in _boundaries)
            {
                var position = boundary.Position;
                while (field < position.Field)
                {
                    if ((field & 1023) == 0)
                        _cancellationToken.ThrowIfCancellationRequested();
                    if (!ByteFields.TryReadNext(line, _separator, ByteFieldWhitespace.BlanksWithLeading,
                        ref cursor, out start, out end))
                    {
                        start = end = line.Length;
                        field = int.MaxValue;
                        break;
                    }
                    field++;
                }
                if (position.Byte == 0)
                {
                    _offsets[boundary.Slot] = end;
                    continue;
                }

                var origin = start;
                if (position.SkipBlanks)
                    origin = line.Length - AsciiByte.TrimLeadingSortBlanks(line[start..]).Length;
                var offset = position.Byte - ((boundary.Slot & 1) == 0 ? 1 : 0);
                _offsets[boundary.Slot] = origin + Math.Min(offset, line.Length - origin);
            }
        }
    }
}
