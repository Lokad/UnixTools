using System.Collections.Frozen;

namespace Lokad.UnixTools;

/// <summary>Application policy for archive creation, file descriptions, and utility regex matching.</summary>
public sealed class UnixToolOptions
{
    private readonly FrozenSet<string> _rejectedArchiveExtensions;
    private readonly FrozenDictionary<string, string> _binaryFileHints;
    private readonly string? _archiveRejectionMessage;
    private readonly string? _archiveRejectionHelp;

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
        IUnixRegexEngine? regexEngine,
        UnixRegexTextMode regexTextMode,
        string? archiveRejectionMessage,
        string? archiveRejectionHelp)
    {
        _rejectedArchiveExtensions = rejectedArchiveExtensions;
        _binaryFileHints = binaryFileHints;
        RegexEngine = regexEngine;
        RegexTextMode = regexTextMode;
        _archiveRejectionMessage = archiveRejectionMessage;
        _archiveRejectionHelp = archiveRejectionHelp;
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
        return new UnixToolOptions(_rejectedArchiveExtensions, _binaryFileHints, regexEngine, textMode,
            _archiveRejectionMessage, _archiveRejectionHelp);
    }

    /// <summary>Explains the configured archive policy in diagnostics and command help.</summary>
    /// <param name="message">A single line to put before the rejected member path.</param>
    /// <param name="help">A single line about the policy to append to command help.</param>
    public UnixToolOptions WithArchiveRejectionText(string message, string help)
    {
        ValidateLine(message, nameof(message));
        ValidateLine(help, nameof(help));
        return new UnixToolOptions(_rejectedArchiveExtensions, _binaryFileHints, RegexEngine, RegexTextMode, message, help);

        static void ValidateLine(string text, string parameter)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
                throw new ArgumentException("The archive policy text must be nonempty and single-line.", parameter);
        }
    }

    internal string ArchiveRejectionMessage => _archiveRejectionMessage ?? "file excluded from archive";

    internal ReadOnlyMemory<byte> DescribeArchiveHelp(ReadOnlyMemory<byte> help) =>
        _rejectedArchiveExtensions.Count == 0 || _archiveRejectionHelp is null
            ? help
            : Hosting.Helpers.ByteMemoryBuilder.CreateUnaccounted(0).Append(help)
                .Append(Hosting.Helpers.Utf8Text.Encode(_archiveRejectionHelp)).Append((byte)'\n').ToMemory();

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
