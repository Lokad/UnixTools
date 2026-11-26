using System.Collections.Frozen;

namespace Lokad.UnixTools;

/// <summary>Application policy for archive creation, file descriptions, and utility regex matching.</summary>
public sealed class UnixToolOptions
{
    private readonly FrozenSet<string> _rejectedArchiveExtensions;
    private readonly FrozenDictionary<string, string> _binaryFileHints;

    /// <summary>No extension-specific archive rejection or binary description hints.</summary>
    public static UnixToolOptions Default { get; } = new([], new Dictionary<string, string>());

    /// <param name="rejectedArchiveExtensions">Extensions rejected by tar and zip during creation.</param>
    /// <param name="binaryFileHints">Text appended to generic binary descriptions by file.</param>
    /// <remarks>Extensions include a leading dot and compare case-insensitively. Both inputs are copied.</remarks>
    public UnixToolOptions(
        IEnumerable<string> rejectedArchiveExtensions,
        IReadOnlyDictionary<string, string> binaryFileHints)
    {
        _rejectedArchiveExtensions = rejectedArchiveExtensions
            .Select(ValidateExtension).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (extension, hint) in binaryFileHints)
        {
            if (string.IsNullOrWhiteSpace(hint) || hint.Any(char.IsControl))
                throw new ArgumentException("File hints must be nonempty, single-line text.", nameof(binaryFileHints));
            hints.Add(ValidateExtension(extension), hint);
        }
        _binaryFileHints = hints.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        static string ValidateExtension(string extension)
        {
            if (extension.Length < 2 || extension[0] != '.' ||
                extension.AsSpan(1).ContainsAny('.', '/', '\\') || extension.Any(char.IsWhiteSpace) ||
                extension.Any(char.IsControl))
                throw new ArgumentException($"Invalid file extension '{extension}'.", nameof(extension));
            return extension;
        }
    }

    private UnixToolOptions(
        FrozenSet<string> rejectedArchiveExtensions,
        FrozenDictionary<string, string> binaryFileHints,
        IUnixRegexEngine regexEngine,
        UnixRegexTextMode regexTextMode)
    {
        _rejectedArchiveExtensions = rejectedArchiveExtensions;
        _binaryFileHints = binaryFileHints;
        RegexEngine = regexEngine;
        RegexTextMode = regexTextMode;
    }

    internal IUnixRegexEngine? RegexEngine { get; }

    internal UnixRegexTextMode RegexTextMode { get; }

    /// <summary>Returns options that use the supplied engine in UTF-8 mode.</summary>
    public UnixToolOptions WithRegexEngine(IUnixRegexEngine regexEngine) =>
        WithRegexEngine(regexEngine, UnixRegexTextMode.Utf8);

    /// <summary>Returns options that use the supplied engine and matching mode for sed and nl.</summary>
    public UnixToolOptions WithRegexEngine(IUnixRegexEngine regexEngine, UnixRegexTextMode textMode)
    {
        ArgumentNullException.ThrowIfNull(regexEngine);
        if (textMode is not (UnixRegexTextMode.Utf8 or UnixRegexTextMode.Bytes))
            throw new ArgumentOutOfRangeException(nameof(textMode));
        return new UnixToolOptions(_rejectedArchiveExtensions, _binaryFileHints, regexEngine, textMode);
    }

    internal bool RejectsArchiveMember(string path) =>
        _rejectedArchiveExtensions.Count != 0 &&
        _rejectedArchiveExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ExtensionOf(path));

    internal string DescribeBinaryFile(string path) =>
        _binaryFileHints.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(ExtensionOf(path), out var hint)
            ? $"data, {hint}" : "data";

    private static ReadOnlySpan<char> ExtensionOf(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path.AsSpan(dot) : ReadOnlySpan<char>.Empty;
    }
}
