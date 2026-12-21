using System.Collections.Frozen;

namespace Lokad.UnixTools;

/// <summary>Application policy for archive creation, file descriptions, search, and regex matching.</summary>
public sealed class UnixToolOptions
{
    private readonly FrozenSet<string> _rejectedArchiveExtensions;
    private readonly FrozenDictionary<string, string> _binaryFileHints;
    private string? ArchiveMessage { get; init; }
    private string? ArchiveHelp { get; init; }

    /// <summary>No extension policies, search file limit or regex providers.</summary>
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
    }

    private static string ValidateExtension(string extension)
    {
        if (extension.Length < 2 || extension[0] != '.' ||
            extension.AsSpan(1).ContainsAny('.', '/', '\\') || extension.Any(char.IsWhiteSpace) ||
            extension.Any(char.IsControl))
            throw new ArgumentException($"Invalid file extension '{extension}'.", nameof(extension));
        return extension;
    }

    private UnixToolOptions(UnixToolOptions source)
    {
        _rejectedArchiveExtensions = source._rejectedArchiveExtensions;
        _binaryFileHints = source._binaryFileHints;
        ArchiveMessage = source.ArchiveMessage;
        ArchiveHelp = source.ArchiveHelp;
        RegexEngine = source.RegexEngine;
        RegexTextMode = source.RegexTextMode;
        SearchRegexEngine = source.SearchRegexEngine;
        SearchBinaryExtensions = source.SearchBinaryExtensions;
        RgMaxSearchFiles = source.RgMaxSearchFiles;
    }

    internal IUnixRegexEngine? RegexEngine { get; private init; }
    internal UnixRegexTextMode RegexTextMode { get; private init; }
    internal IUnixSearchRegexEngine? SearchRegexEngine { get; private init; }
    internal int? RgMaxSearchFiles { get; private init; }
    private FrozenSet<string> SearchBinaryExtensions { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Supplies regex matching for grep and rg. Fixed strings and file listings need no engine.</summary>
    public UnixToolOptions WithSearchRegexEngine(IUnixSearchRegexEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return new UnixToolOptions(this) { SearchRegexEngine = engine };
    }

    /// <summary>Classifies binary files by suffix for grep -I and rg. The default set is empty.</summary>
    /// <remarks>Extensions include a leading dot. The set is copied and compared case-insensitively.</remarks>
    public UnixToolOptions WithSearchBinaryExtensions(IEnumerable<string> extensions) =>
        new(this)
        {
            SearchBinaryExtensions = extensions.Select(ValidateExtension).ToFrozenSet(StringComparer.OrdinalIgnoreCase)
        };

    /// <summary>Limits files searched by one rg invocation, inclusive. Listings and stdin are exempt.</summary>
    /// <remarks>By default there is no file count limit.</remarks>
    public UnixToolOptions WithRgMaxSearchFiles(int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        return new UnixToolOptions(this) { RgMaxSearchFiles = maximum };
    }

    internal bool IsSearchBinary(ReadOnlySpan<char> path) =>
        SearchBinaryExtensions.Count != 0 &&
        SearchBinaryExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ExtensionOf(path));

    /// <summary>Returns options that use the supplied engine in UTF-8 mode.</summary>
    public UnixToolOptions WithRegexEngine(IUnixRegexEngine regexEngine) =>
        WithRegexEngine(regexEngine, UnixRegexTextMode.Utf8);

    /// <summary>Returns options that use the supplied engine and matching mode for sed and nl.</summary>
    public UnixToolOptions WithRegexEngine(IUnixRegexEngine regexEngine, UnixRegexTextMode textMode)
    {
        ArgumentNullException.ThrowIfNull(regexEngine);
        if (textMode is not (UnixRegexTextMode.Utf8 or UnixRegexTextMode.Bytes))
            throw new ArgumentOutOfRangeException(nameof(textMode));
        return new UnixToolOptions(this) { RegexEngine = regexEngine, RegexTextMode = textMode };
    }

    /// <summary>Explains the configured archive policy in diagnostics and command help.</summary>
    /// <param name="message">A single line to put before the rejected member path.</param>
    /// <param name="help">A single line about the policy to append to command help.</param>
    public UnixToolOptions WithArchiveRejectionText(string message, string help)
    {
        ValidateLine(message, nameof(message));
        ValidateLine(help, nameof(help));
        return new UnixToolOptions(this) { ArchiveMessage = message, ArchiveHelp = help };

        static void ValidateLine(string text, string parameter)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
                throw new ArgumentException("The archive policy text must be nonempty and single-line.", parameter);
        }
    }

    internal string ArchiveRejectionMessage => ArchiveMessage ?? "file excluded from archive";

    internal ReadOnlyMemory<byte> DescribeArchiveHelp(ReadOnlyMemory<byte> help) =>
        _rejectedArchiveExtensions.Count == 0 || ArchiveHelp is null
            ? help
            : Hosting.Helpers.ByteMemoryBuilder.CreateUnaccounted(0).Append(help)
                .Append(Hosting.Helpers.Utf8Text.Encode(ArchiveHelp)).Append((byte)'\n').ToMemory();

    internal bool RejectsArchiveMember(string path) =>
        _rejectedArchiveExtensions.Count != 0 &&
        _rejectedArchiveExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ExtensionOf(path));

    internal string DescribeBinaryFile(string path) =>
        _binaryFileHints.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(ExtensionOf(path), out var hint)
            ? $"data, {hint}" : "data";

    private static ReadOnlySpan<char> ExtensionOf(ReadOnlySpan<char> path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path[dot..] : ReadOnlySpan<char>.Empty;
    }
}
