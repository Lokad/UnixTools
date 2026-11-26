using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;

namespace Lokad.UnixTools.Helpers;

/// <summary>Encoding names, aliases and Unicode BOMs shared by text conversion and search.</summary>
internal static class TextEncodingCatalog
{
    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
    private static readonly IReadOnlyDictionary<string, Encoding> Encodings;
    private static readonly IReadOnlyDictionary<int, Encoding> CodePages;
    internal static IEnumerable<string> Names => Encodings.Keys;

    internal static bool TryGetEncoding(string name, [NotNullWhen(true)] out Encoding? encoding)
    {
        if (Encodings.TryGetValue(name, out encoding))
            return true;
        // Let Microsoft resolve its aliases, while keeping --list authoritative
        // about the supported codecs. Do not register process-wide providers.
        var alias = CodePagesEncodingProvider.Instance.GetEncoding(name);
        return alias != null && CodePages.TryGetValue(alias.CodePage, out encoding);
    }

    internal static bool TryReadUnicodeBom(ReadOnlySpan<byte> bytes, bool utf32, out Encoding encoding, out int length)
    {
        encoding = utf32 ? Encoding.UTF32 : Encoding.Unicode;
        length = utf32 ? 4 : 2;
        if (bytes.StartsWith(encoding.Preamble))
            return true;
        var bigEndian = utf32 ? Utf32BigEndian : Encoding.BigEndianUnicode;
        if (bytes.StartsWith(bigEndian.Preamble))
        {
            encoding = bigEndian;
            return true;
        }
        length = 0;
        return false;
    }

    static TextEncodingCatalog()
    {
        // Query the Microsoft provider directly: registering it would change process-wide
        // Encoding.GetEncoding(0) behavior on Windows. No custom providers or codecs.
        var encodings = new Dictionary<string, Encoding>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in CodePagesEncodingProvider.Instance.GetEncodings())
            if (CodePagesEncodingProvider.Instance.GetEncoding(info.CodePage) is { } encoding)
                encodings[info.Name] = encoding;
        // These .NET codecs are supported but omitted by the provider's enumeration.
        foreach (var name in new[] { "gb18030", "euc-kr", "euc-jp", "iso-2022-jp", "iso-2022-kr", "hz-gb-2312" })
            if (CodePagesEncodingProvider.Instance.GetEncoding(name) is { } encoding)
                encodings[name] = encoding;
        Add(Encoding.ASCII, "ASCII", "US-ASCII");
        Add(Encoding.Latin1, "ISO-8859-1", "LATIN1", "LATIN-1");
        Add(Encoding.UTF8, "UTF-8", "UTF8");
        Add(Encoding.Unicode, "UTF-16", "UTF16", "UTF-16LE", "UTF16LE");
        Add(Encoding.BigEndianUnicode, "UTF-16BE", "UTF16BE");
        Add(Encoding.UTF32, "UTF-32", "UTF32", "UTF-32LE", "UTF32LE");
        Add(Utf32BigEndian, "UTF-32BE", "UTF32BE");
        // Common iconv aliases absent from the provider's canonical-name listing.
        foreach (var encoding in encodings.Values.ToArray())
            encodings.TryAdd($"CP{encoding.CodePage}", encoding);
        if (encodings.TryGetValue("shift_jis", out var shiftJis))
            Add(shiftJis, "SHIFT-JIS", "SJIS");
        Encodings = encodings;
        CodePages = encodings.Values.DistinctBy(encoding => encoding.CodePage)
            .ToDictionary(encoding => encoding.CodePage);

        void Add(Encoding encoding, params string[] names)
        {
            foreach (var name in names)
                encodings[name] = encoding;
        }
    }
}
