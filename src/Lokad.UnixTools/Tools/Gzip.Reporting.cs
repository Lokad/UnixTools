using System;
using System.Buffers.Binary;
using System.Globalization;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Gzip
{
    private readonly record struct Sizes(long Compressed, long Uncompressed, long Overhead, uint Crc)
    {
        public string Ratio
        {
            get
            {
                var ratio = Uncompressed == 0 ? 0 : (Uncompressed - Compressed + (double)Overhead) * 100 / Uncompressed;
                return ratio.ToString("F1", CultureInfo.InvariantCulture).PadLeft(5) + "%";
            }
        }
    }

    private string? Progress(ReadOnlyMemory<byte> input, ResolvedPath? output, Sizes sizes)
    {
        var prefix = input.IsEmpty ? "" : Utf8Text.Decode(input) + ":\t";
        if (_outputMode == OutputMode.Test)
            return prefix + " OK\n";
        if (input.IsEmpty)
            return _decompress ? null : sizes.Ratio + "\n";
        var destination = output is { } path ? Utf8Text.Decode(path.Display) : "stdout";
        var action = _keepOriginal ? "created" : "replaced with";
        return $"{prefix}{sizes.Ratio} -- {action} {destination}\n";
    }

    private sealed class Listing(Reporting reporting)
    {
        private const string Header = "         compressed        uncompressed  ratio uncompressed_name\n";
        private const string VerboseHeader = "method  crc     date  time  ";
        private Sizes _total;
        private bool _started;

        public string Row(string name, DateTimeOffset modified, Sizes sizes)
        {
            var verbose = reporting == Reporting.Verbose;
            var header = _started || reporting == Reporting.Quiet ? "" : verbose ? VerboseHeader + Header : Header;
            _started = true;
            // GNU gzip subtracts the final input's framing in the totals line.
            _total = new Sizes(_total.Compressed + sizes.Compressed, _total.Uncompressed + sizes.Uncompressed,
                sizes.Overhead, 0);
            var prefix = verbose
                ? FormattableString.Invariant($"defla {sizes.Crc:x8} {GnuDateFormatting.Format(modified, "%b %e %H:%M")} ")
                : "";
            return header + prefix + Format(sizes, name);
        }

        public string? Totals() =>
            reporting == Reporting.Quiet || _total.Uncompressed == 0 ? null
            : (reporting == Reporting.Verbose ? new string(' ', VerboseHeader.Length) : "") + Format(_total, "(totals)");

        private static string Format(Sizes sizes, string name) =>
            FormattableString.Invariant($"{sizes.Compressed,19} {sizes.Uncompressed,19} {sizes.Ratio} {name}\n");
    }

    // Only listing and verbose modes need compressed byte counts. Count the
    // first member header and retain the final trailer across arbitrary read
    // boundaries. The normal decoder is responsible for validation of every
    // member. Only -N requests the first header's bounded name and timestamp.
    private sealed partial class GzipFraming(bool inspectName)
    {
        private enum Part { Fixed, ExtraLow, ExtraHigh, Extra, Name, Comment, HeaderCrc, Body }
        private readonly byte[] _trailer = new byte[8];
        private long _compressed;
        private long _header;
        private Part _part;
        private int _flags;
        private int _remaining;

        internal void Observe(ReadOnlySpan<byte> bytes)
        {
            _compressed += bytes.Length;
            if (bytes.Length >= _trailer.Length)
                bytes[^8..].CopyTo(_trailer);
            else
            {
                _trailer.AsSpan(bytes.Length).CopyTo(_trailer);
                bytes.CopyTo(_trailer.AsSpan(8 - bytes.Length));
            }

            foreach (var value in bytes)
            {
                if (_part == Part.Body)
                    break;
                _header++;
                switch (_part)
                {
                    case Part.Fixed:
                        if (_header == 4)
                            _flags = value;
                        if (_header == 10)
                            Next();
                        break;
                    case Part.ExtraLow:
                        _remaining = value;
                        _part = Part.ExtraHigh;
                        break;
                    case Part.ExtraHigh:
                        _remaining += value << 8;
                        if (_remaining == 0)
                            Next();
                        else
                            _part = Part.Extra;
                        break;
                    case Part.Extra:
                    case Part.HeaderCrc:
                        if (--_remaining == 0)
                            Next();
                        break;
                    case Part.Name:
                        if (value == 0)
                            Next();
                        else if (_nameBytes != null)
                        {
                            if (_nameLength == _nameBytes.Length)
                                throw new InvalidDataException("Gzip name too long");
                            _nameBytes[_nameLength++] = value;
                        }
                        break;
                    case Part.Comment:
                        if (value == 0)
                            Next();
                        break;
                }
            }

            void Next()
            {
                if ((_flags & 4) != 0)
                {
                    _flags &= ~4;
                    _part = Part.ExtraLow;
                }
                else if ((_flags & 8) != 0)
                {
                    _flags &= ~8;
                    if (inspectName)
                        _nameBytes = new byte[PathResolution.MaximumPathCharacters * 4];
                    _part = Part.Name;
                }
                else if ((_flags & 16) != 0)
                {
                    _flags &= ~16;
                    _part = Part.Comment;
                }
                else if ((_flags & 2) != 0)
                {
                    _flags &= ~2;
                    _part = Part.HeaderCrc;
                    _remaining = 2;
                }
                else
                    _part = Part.Body;
            }
        }

        // GNU counts all framing in the compressed size of a concatenated stream.
        internal Sizes GetSizes(long uncompressed, bool concatenated) =>
            new(_compressed, uncompressed, concatenated ? 0 : _header + 8, BinaryPrimitives.ReadUInt32LittleEndian(_trailer));
    }
}
