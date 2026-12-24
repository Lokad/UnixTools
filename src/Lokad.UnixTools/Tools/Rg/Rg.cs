using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

namespace Lokad.UnixTools.Tools.Rg;

/// <summary>A nonnegative byte threshold; zero leaves printed lines unlimited.</summary>
public readonly record struct RgColumnLimit(ulong Bytes) : IParsable<RgColumnLimit>
{
    public static bool TryParse(string? text, IFormatProvider? provider, out RgColumnLimit limit)
    {
        limit = default;
        if (text is null || text.StartsWith('-')
            || !ulong.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bytes))
            return false;
        limit = new RgColumnLimit(bytes);
        return true;
    }

    public static RgColumnLimit Parse(string text, IFormatProvider? provider) =>
        TryParse(text, provider, out var limit) ? limit
            : throw new ParseException($"invalid value for --max-columns: '{text}'");
}

[Arguments("Searches files for a pattern using ripgrep-compatible syntax.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues)]
public partial record RgArgs
{
    [Argument("Show line numbers.", Short = 'n', Long = "line-number", AllowRepeated = true)] public bool ShowLineNumbers { get; init; }
    [Argument("Disable line numbers.", Short = 'N', Long = "no-line-number", AllowRepeated = true)] public bool NoLineNumber { get; init; }
    [Argument("Print the full line once per match with filename, line and byte column.", Long = "vimgrep", AllowRepeated = true)] public bool VimGrep { get; init; }
    [Argument("Show the one-based byte column of the match.", Long = "column", AllowRepeated = true)] public bool Column { get; init; }
    [Argument("Hide match columns.", Long = "no-column", AllowRepeated = true)] public bool NoColumn { get; init; }
    [Argument("Show zero-based byte offsets.", Short = 'b', Long = "byte-offset", AllowRepeated = true)] public bool ByteOffset { get; init; }
    [Argument("Hide byte offsets.", Long = "no-byte-offset", AllowRepeated = true)] public bool NoByteOffset { get; init; }
    [Argument("Always show filename prefixes in text output.", Short = 'H', Long = "with-filename", AllowRepeated = true)] public bool WithFilename { get; init; }
    [Argument("Suppress filename prefixes in text output.", Short = 'I', Long = "no-filename", AllowRepeated = true)] public bool NoFilename { get; init; }
    [Argument("Terminate filenames with NUL instead of the usual separator.", Short = '0', Long = "null", AllowRepeated = true)] public bool Null { get; init; }
    [Argument("Recognize CRLF line endings.", Long = "crlf", AllowRepeated = true)]
    public bool Crlf { get; init; }
    [Argument("Disable CRLF handling.", Long = "no-crlf", AllowRepeated = true)]
    public bool NoCrlf { get; init; }
    [Argument("Read and print NUL-delimited records.", Long = "null-data", AllowRepeated = true)] public bool NullData { get; init; }
    [Argument("Ignore case.", Short = 'i', Long = "ignore-case", AllowRepeated = true)] public bool IgnoreCase { get; init; }
    [Argument("Smart case.", Short = 'S', Long = "smart-case", AllowRepeated = true)] public bool SmartCase { get; init; }
    [Argument("Case sensitive.", Short = 's', Long = "case-sensitive", AllowRepeated = true)] public bool CaseSensitive { get; init; }
    [Argument("Select files of this type.", Short = 't', Long = "type", ConsumeNextValueVerbatim = true)]
    public string[] Types { get; init; } = [];
    [Argument("Exclude files of this type.", Short = 'T', Long = "type-not", ConsumeNextValueVerbatim = true)]
    public string[] ExcludedTypes { get; init; } = [];
    [Argument("Add NAME:GLOB or NAME:include:TYPE,...", Long = "type-add", ConsumeNextValueVerbatim = true)]
    public string[] TypeAdditions { get; init; } = [];
    [Argument("Remove the definition of a type.", Long = "type-clear", ConsumeNextValueVerbatim = true)]
    public string[] ClearedTypes { get; init; } = [];
    [Argument("List file types and their globs.", Long = "type-list", AllowRepeated = true)]
    public bool ListTypes { get; init; }
    [Argument("Exclude a glob, or include it with a leading !.", Short = 'G', Long = "glob-not", ConsumeNextValueVerbatim = true)] public string[] NegativeGlobs { get; init; } = [];
    [Argument("Glob patterns, including brace alternatives.", Short = 'g', Long = "glob", ConsumeNextValueVerbatim = true)] public string[] Globs { get; init; } = [];
    [Argument("ASCII case-insensitive globs.", Long = "iglob", ConsumeNextValueVerbatim = true)] public string[] IgnoreCaseGlobs { get; init; } = [];
    [Argument("Ignore ASCII case in --glob.", Long = "glob-case-insensitive", AllowRepeated = true)] public bool GlobCaseInsensitive { get; init; }
    [Argument("Match case in --glob.", Long = "no-glob-case-insensitive", AllowRepeated = true)] public bool NoGlobCaseInsensitive { get; init; }
    [Argument("Search for a pattern; repeat to match any pattern.", Short = 'e', Long = "regexp", ConsumeNextValueVerbatim = true)] public string[] Patterns { get; init; } = [];
    [Argument("Read patterns from file.", Short = 'f', Long = "file", ConsumeNextValueVerbatim = true)] public string[] PatternFiles { get; init; } = [];
    [Argument("Fixed strings.", Short = 'F', Long = "fixed-strings", AllowRepeated = true)] public bool FixedString { get; init; }
    [Argument("Interpret patterns as regular expressions.", Long = "no-fixed-strings", AllowRepeated = true)] public bool NoFixedString { get; init; }
    [Argument("Search gzip-compressed (.gz) files; other compression formats are unsupported.", Short = 'z', Long = "search-zip", AllowRepeated = true)] public bool SearchZip { get; init; }
    [Argument("Read compressed files as ordinary bytes.", Long = "no-search-zip", AllowRepeated = true)] public bool NoSearchZip { get; init; }
    [Argument("Word match.", Short = 'w', Long = "word-regexp", AllowRepeated = true)] public bool WordMatch { get; init; }
    [Argument("Match whole lines.", Short = 'x', Long = "line-regexp", AllowRepeated = true)] public bool WholeLine { get; init; }
    [Argument("Invert match.", Short = 'v', Long = "invert-match", AllowRepeated = true)] public bool InvertMatch { get; init; }
    [Argument("Restore positive selection.", Long = "no-invert-match", AllowRepeated = true)] public bool NoInvertMatch { get; init; }
    [Argument("Quiet.", Short = 'q', Long = "quiet", AllowRepeated = true)] public bool Quiet { get; init; }
    [Argument("Replace printed matches. Use $0 for the match and $$ for a dollar sign.", Short = 'r', Long = "replace", ConsumeNextValueVerbatim = true)]
    public string? Replace { get; init; }
    [Argument("Only matching.", Short = 'o', Long = "only-matching", AllowRepeated = true)] public bool OnlyMatching { get; init; }
    [Argument("Count matching lines (occurrences with -o).", Short = 'c', Long = "count", AllowRepeated = true)] public bool Count { get; init; }
    [Argument("Allow matches to span lines; buffers input within the search memory limit.", Short = 'U', Long = "multiline", AllowRepeated = true)] public bool Multiline { get; init; }
    [Argument("Let dot match newlines during multiline regex searches.", Long = "multiline-dotall", AllowRepeated = true)]
    public bool MultilineDotall { get; init; }
    [Argument("Restore the default dot behavior.", Long = "no-multiline-dotall", AllowRepeated = true)]
    public bool NoMultilineDotall { get; init; }
    [Argument("Search each record independently.", Long = "no-multiline", AllowRepeated = true)] public bool NoMultiline { get; init; }
    [Argument("Source encoding; auto detects UTF-8/UTF-16 BOMs, none searches raw bytes. Names match iconv.", Short = 'E', Long = "encoding", ConsumeNextValueVerbatim = true)] public string[] Encodings { get; init; } = [];
    [Argument("Restore automatic BOM detection.", Long = "no-encoding", AllowRepeated = true)] public bool NoEncoding { get; init; }
    [Argument("Omit printed lines exceeding this byte length; zero disables the limit.", Short = 'M', Long = "max-columns", ConsumeNextValueVerbatim = true)] public RgColumnLimit? MaxColumns { get; init; }
    [Argument("Preview long lines instead of omitting them.", Long = "max-columns-preview", AllowRepeated = true)] public bool MaxColumnsPreview { get; init; }
    [Argument("Restore omission of long lines.", Long = "no-max-columns-preview", AllowRepeated = true)] public bool NoMaxColumnsPreview { get; init; }
    [Argument("Restore automatic binary detection.", Long = "no-text", AllowRepeated = true)] public bool NoText { get; init; }
    [Argument("Follow symbolic links.", Short = 'L', Long = "follow", AllowRepeated = true)] public bool Follow { get; init; }
    [Argument("Skip encountered symbolic links.", Long = "no-follow", AllowRepeated = true)] public bool NoFollow { get; init; }
    [Argument("Exclude hidden files.", Long = "no-hidden", AllowRepeated = true)] public bool NoHidden { get; init; }
    [Argument("Count individual occurrences.", Long = "count-matches", AllowRepeated = true)] public bool CountMatches { get; init; }
    [Argument("Search binary files as text.", Short = 'a', Long = "text", AllowRepeated = true)] public bool Text { get; init; }
    [Argument("Restore automatic binary handling.", Long = "no-binary", AllowRepeated = true)] public bool NoBinary { get; init; }
    [Argument("Search known binary files without printing their contents.", Long = "binary", AllowRepeated = true)] public bool Binary { get; init; }
    [Argument("Remove leading ASCII whitespace from printed records.", Long = "trim", AllowRepeated = true)]
    public bool Trim { get; init; }
    [Argument("Keep leading whitespace.", Long = "no-trim", AllowRepeated = true)]
    public bool NoTrim { get; init; }
    [Argument("Print every other line as context.", LongNames = new[] { "passthru", "passthrough" }, AllowRepeated = true)]
    public bool Passthru { get; init; }
    [Argument("Stop after the first nonmatch following a match. Overrides -U and vice versa.", Long = "stop-on-nonmatch", AllowRepeated = true)]
    public bool StopOnNonmatch { get; init; }
    [Argument("Context lines (both).", Short = 'C', Long = "context", ConsumeNextValueVerbatim = true)] public int? Context { get; init; }
    [Argument("After context lines.", Short = 'A', Long = "after-context", ConsumeNextValueVerbatim = true)] public int? AfterContext { get; init; }
    [Argument("Before context lines.", Short = 'B', Long = "before-context", ConsumeNextValueVerbatim = true)] public int? BeforeContext { get; init; }
    [Argument("Max matches per file.", Short = 'm', Long = "max-count", ConsumeNextValueVerbatim = true)] public int? MaxMatches { get; init; }
    [Argument("Limit traversal depth from each operand.", Short = 'd', LongNames = new[] { "max-depth", "maxdepth" }, ConsumeNextValueVerbatim = true)] public ulong? MaxDepth { get; init; }
    [Argument("Sort directory entries by path, modified time or none.", Long = "sort", ConsumeNextValueVerbatim = true)] public string? Sort { get; init; }
    [Argument("Sort directory entries in reverse by path, modified time or none.", Long = "sortr", ConsumeNextValueVerbatim = true)] public string? ReverseSort { get; init; }
    [Argument("Sort by path.", Long = "sort-files", AllowRepeated = true)] public bool SortFiles { get; init; }
    [Argument("Restore discovery order.", Long = "no-sort-files", AllowRepeated = true)] public bool NoSortFiles { get; init; }
    [Argument("Search up to N bytes per input, after decompression and before decoding.", Long = "max-bytes", ConsumeNextValueVerbatim = true)] public ulong? MaxBytes { get; init; }
    [Argument("Skip files larger than this many bytes (optional K/M/G binary suffix).", Long = "max-filesize")] public string? MaxFileSize { get; init; }
    [Argument("Select the regex engine (default or pcre2).", Long = "engine")] public string? Engine { get; init; }
    [Argument("Enable color, headings and line numbers.", Short = 'p', Long = "pretty", AllowRepeated = true)] public bool Pretty { get; init; }
    [Argument("Thread limit (zero selects the host default). Execution is serial.", Short = 'j', Long = "threads", ConsumeNextValueVerbatim = true)] public ulong? Threads { get; init; }
    [Argument("Use always or ansi for color on pipes, never or auto for plain output.", Long = "color")] public string? Color { get; init; }
    [Argument("Use the existing configuration-free mode.", Long = "no-config", AllowRepeated = true)] public bool NoConfig { get; init; }
    [Argument("Use PCRE2.", Short = 'P', Long = "pcre2", AllowRepeated = true)] public bool UsePcre2 { get; init; }
    [Argument("Use the default regex engine.", Long = "no-pcre2", AllowRepeated = true)] public bool NoPcre2 { get; init; }
    [Argument("Include hidden files.", Short = '.', Long = "hidden", AllowRepeated = true)] public bool IncludeHidden { get; init; }
    [Argument("List files.", Long = "files", AllowRepeated = true)] public bool ListFiles { get; init; }
    [Argument("List files with matches.", Short = 'l', Long = "files-with-matches", AllowRepeated = true)] public bool ListFilesWithMatches { get; init; }
    [Argument("List files without matches.", Long = "files-without-match", AllowRepeated = true)] public bool ListFilesWithoutMatch { get; init; }
    [Argument("Print zero counts.", Long = "include-zero", AllowRepeated = true)] public bool IncludeZero { get; init; }
    [Argument("Suppress zero counts.", Long = "no-include-zero", AllowRepeated = true)] public bool NoIncludeZero { get; init; }
    [Argument("Print search statistics.", Long = "stats", AllowRepeated = true)] public bool Stats { get; init; }
    [Argument("Omit text statistics.", Long = "no-stats", AllowRepeated = true)] public bool NoStats { get; init; }
    [Argument("Write ripgrep JSON events.", Long = "json", AllowRepeated = true)] public bool JsonOutput { get; init; }
    [Argument("Use the original flat JSON record format.", Long = "json-flat", AllowRepeated = true)] public bool FlatJson { get; init; }
    [Argument("Disable JSON output.", Long = "no-json", AllowRepeated = true)] public bool NoJson { get; init; }
    [Argument("Add an ignore file relative to the working directory.", Long = "ignore-file", ConsumeNextValueVerbatim = true)]
    public string[] IgnoreFiles { get; init; } = [];
    [Argument("Skip explicit ignore files.", Long = "no-ignore-files", AllowRepeated = true)]
    public bool NoIgnoreFiles { get; init; }
    [Argument("Use explicit ignore files.", Long = "ignore-files", AllowRepeated = true)]
    public bool UseIgnoreFiles { get; init; }
    [Argument("Ignore ASCII case in local ignore files.", Long = "ignore-file-case-insensitive", AllowRepeated = true)]
    public bool IgnoreFileCaseInsensitive { get; init; }
    [Argument("Match case in local ignore files.", Long = "no-ignore-file-case-insensitive", AllowRepeated = true)]
    public bool NoIgnoreFileCaseInsensitive { get; init; }
    [Argument("Disable global Git ignores (the host never reads them).", Long = "no-ignore-global", AllowRepeated = true)]
    public bool NoIgnoreGlobal { get; init; }
    [Argument("Limit ignore file discovery to each search root (the default).", Long = "no-ignore-parent", AllowRepeated = true)]
    public bool NoIgnoreParent { get; init; }
    [Argument("Skip local ignore files.", Long = "no-ignore", AllowRepeated = true)] public bool NoIgnore { get; init; }
    [Argument("Use local ignore files.", Long = "ignore", AllowRepeated = true)] public bool Ignore { get; init; }
    [Argument("Skip .ignore and .rgignore.", Long = "no-ignore-dot", AllowRepeated = true)] public bool NoIgnoreDot { get; init; }
    [Argument("Read .ignore and .rgignore.", Long = "ignore-dot", AllowRepeated = true)] public bool IgnoreDot { get; init; }
    [Argument("Skip repository-local .git/info/exclude.", Long = "no-ignore-exclude", AllowRepeated = true)]
    public bool NoIgnoreExclude { get; init; }
    [Argument("Read repository-local .git/info/exclude.", Long = "ignore-exclude", AllowRepeated = true)]
    public bool IgnoreExclude { get; init; }
    [Argument("Suppress missing ignore file warnings.", Long = "no-ignore-messages", AllowRepeated = true)]
    public bool NoIgnoreMessages { get; init; }
    [Argument("Restore ignore file warnings.", Long = "ignore-messages", AllowRepeated = true)]
    public bool IgnoreMessages { get; init; }
    [Argument("Skip .gitignore and .git/info/exclude.", Long = "no-ignore-vcs", AllowRepeated = true)] public bool NoIgnoreVcs { get; init; }
    [Argument("Read .gitignore.", Long = "ignore-vcs", AllowRepeated = true)] public bool IgnoreVcs { get; init; }
    [Argument("Apply .gitignore outside Git trees.", Long = "no-require-git", AllowRepeated = true)] public bool NoRequireGit { get; init; }
    [Argument("Require a .git marker for .gitignore.", Long = "require-git", AllowRepeated = true)] public bool RequireGit { get; init; }
    [Argument("Group matching lines under their filename.", Long = "heading", AllowRepeated = true)]
    public bool Heading { get; init; }
    [Argument("Override the directory separator in printed paths.", Long = "path-separator", ConsumeNextValueVerbatim = true)]
    public string? PathSeparator { get; init; }
    [Argument("Separate match fields with these bytes.", Long = "field-match-separator", ConsumeNextValueVerbatim = true)]
    public string? MatchSeparator { get; init; }
    [Argument("Separate context fields with these bytes.", Long = "field-context-separator", ConsumeNextValueVerbatim = true)]
    public string? ContextFieldSeparator { get; init; }
    [Argument("Separate disjoint context groups with this record.", Long = "context-separator", ConsumeNextValueVerbatim = true)]
    public string? ContextSeparator { get; init; }
    [Argument("Omit the separator between context groups.", Long = "no-context-separator", AllowRepeated = true)]
    public bool NoContextSeparator { get; init; }
    [Argument("Print filenames as prefixes.", Long = "no-heading", AllowRepeated = true)] public bool NoHeading { get; init; }
    [Argument("Show file access errors.", Long = "messages", AllowRepeated = true)] public bool Messages { get; init; }
    [Argument("Suppress file access error messages.", Long = "no-messages", AllowRepeated = true)] public bool NoMessages { get; init; }
    [Argument("Repeat to include hidden files (-uu) and known binary files (-uuu).", Short = 'u', Long = "unrestricted", AllowRepeated = true)] public bool Unrestricted { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Pattern (positional) and files.", Name = "pattern-or-file")] public string[] Args { get; init; } = [];
}

public sealed partial class Rg : IShellTool
{
    /// <summary> Display name for stdin in JSON or filename output. </summary>
    private static readonly ReadOnlyMemory<byte> StandardInputName = "<stdin>"u8.ToArray();
    /// <summary> Stores inline search patterns collected from the command line. </summary>
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _inlinePatterns;
    /// <summary> Stores pattern files and their positions among inline patterns. </summary>
    private readonly IReadOnlyList<SearchPatternFile> _patternFiles;
    /// <summary> Stores the input paths to search. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly ResolvedPath _defaultPath;
    private readonly IReadOnlyList<TypeOption> _typeOptions;
    private readonly IReadOnlyList<GlobOption> _globs;
    private readonly PathOrder _order;
    private readonly OutputSeparators _separators;
    private readonly Replacement? _replacement;
    private readonly RgBinaryMode _binaryMode;
    /// <summary> Borrows the invocation's input; the command caller owns its lifetime. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments. </summary>
    private readonly RgArgs _args;
    private byte Terminator => _args.NullData ? (byte)0 : (byte)'\n';
    private bool Color => _args.Color is "always" or "ansi" && !_args.JsonOutput && !_args.FlatJson;
    private bool QuietSearch => _args.Quiet && !_args.JsonOutput;
    private bool StopOnFirstFile => QuietSearch && !_args.Stats;
    private bool ListsFilesByMatch => _args.ListFilesWithMatches || _args.ListFilesWithoutMatch;
    private readonly int _beforeContext;
    private readonly int _afterContext;
    private bool PrintEachMatch => _args.VimGrep && !_args.OnlyMatching && !_args.InvertMatch
        && !_args.JsonOutput && !_args.FlatJson;
    private bool HasContext => _beforeContext > 0 || _afterContext > 0;
    /// <summary> Stores the maximum number of matches to emit per file. </summary>
    private readonly int _maxMatches;
    private readonly FileSizeLimit? _maxFileSize;
    private readonly InputEncoding _inputEncoding;
    private readonly UnixToolOptions _options;

    private Rg(
        UnixToolOptions options,
        IReadOnlyList<ReadOnlyMemory<byte>> inlinePatterns,
        IReadOnlyList<SearchPatternFile> patternFiles,
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath defaultPath,
        IReadOnlyList<TypeOption> typeOptions,
        IReadOnlyList<GlobOption> globs,
        Replacement? replacement,
        OutputSeparators separators,
        PathOrder order,
        RgBinaryMode binaryMode,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        RgArgs args,
        int maxMatches,
        FileSizeLimit? maxFileSize,
        InputEncoding inputEncoding)
    {
        _options = options;
        _inlinePatterns = inlinePatterns;
        _patternFiles = patternFiles;
        _paths = paths;
        _defaultPath = defaultPath;
        _typeOptions = typeOptions;
        _globs = globs;
        _replacement = replacement;
        _separators = separators;
        _order = order;
        _binaryMode = binaryMode;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        // An explicit direction overrides -C regardless of argument order.
        _beforeContext = args.BeforeContext ?? args.Context ?? 0;
        _afterContext = args.AfterContext ?? args.Context ?? 0;
        _maxMatches = maxMatches;
        _maxFileSize = maxFileSize;
        _inputEncoding = inputEncoding;
    }

    /// <summary>
    ///     If the provided command invocation is a 'rg' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'rg' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsRgName(invocation.CommandName))
        {
            return null;
        }

        // ripgrep accepts '=' as a short-option separator (for example -r=X).
        if (!invocation.TryGetTextArguments(out var arguments, out var decodeError))
            return new Error(decodeError, invocation, 2);

        var boundary = LiteralBoundary.None;
        var caseMode = RgCaseMode.CaseSensitive;
        var encoding = InputEncoding.Auto;
        var invertMatch = false;
        var fixedString = false;
        var usePcre2 = false;
        var lineMode = LineMode.Records;
        var dotall = false;
        var searchZip = false;
        byte? pathSeparator = null;
        var noContextSeparator = false;
        var heading = false;
        string? colorMode = null;
        var crlf = false;
        var nullData = false;
        var trim = false;
        var passthru = false;
        int? before = null, after = null, both = null;
        var columnsPreview = false;
        var order = PathOrder.Discovery;
        var binaryMode = RgBinaryMode.Automatic;
        var unrestrictedCount = 0;
        var includeHidden = false;
        var follow = false;
        var includeZero = false;
        var ignoreGlobCase = false;
        var ignoreFileCase = false;
        var noMessages = false;
        var stats = false;
        var skipExplicit = false;
        var skipDot = false;
        var skipVcs = false;
        var skipExclude = false;
        var noIgnoreMessages = false;
        var requireGit = true;
        bool? showLineNumbers = null;
        bool? showColumn = null;
        var byteOffset = false;
        var filenameMode = FilenameMode.Default;
        var outputMode = OutputMode.Lines;
        FileSizeLimit? maxFileSize = null;
        RgArgs args;
        var globs = new List<GlobOption>();
        var typeOptions = new List<TypeOption>();
        var parserArguments = new List<ITokenizedArguments>();
        try
        {
            var tokens = TextToolIO.TokenizeArguments<RgArgs>(arguments);
            if (Parser.IsHelpRequested<RgArgs>(tokens))
                return TextToolHelp.FromArgumentsWithNotes<RgArgs>("rg",
                    "With -e/--regexp or -f/--file, all positional arguments are search paths; patterns are combined.",
                    invocation.StdOut, failureExitCode: 2);
            if (!TryResolveOverrides(tokens, out var overrideError))
                return new Error(Utf8Text.Encode(overrideError), invocation, 2);
            args = Parser.ParseTokenized<RgArgs>(new TokenizedArguments(parserArguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"rg: {ex.Message}\n"), invocation, 2);
        }

        showColumn ??= args.VimGrep;
        if (args.VimGrep && filenameMode == FilenameMode.Default)
            filenameMode = FilenameMode.Show;
        args = args with
        {
            WholeLine = boundary == LiteralBoundary.Line,
            WordMatch = boundary == LiteralBoundary.Word,
            IgnoreCase = caseMode == RgCaseMode.IgnoreCase,
            SmartCase = caseMode == RgCaseMode.SmartCase,
            CaseSensitive = caseMode == RgCaseMode.CaseSensitive,
            InvertMatch = invertMatch,
            FixedString = fixedString,
            UsePcre2 = usePcre2,
            Multiline = lineMode == LineMode.Multiline,
            MultilineDotall = lineMode == LineMode.Multiline && dotall,
            StopOnNonmatch = lineMode == LineMode.StopOnNonmatch,
            SearchZip = searchZip,
            Color = colorMode,
            Heading = heading && !args.VimGrep,
            NoContextSeparator = noContextSeparator,
            Crlf = crlf,
            NullData = nullData,
            Trim = trim,
            Passthru = passthru,
            BeforeContext = before,
            AfterContext = after,
            Context = both,
            MaxColumnsPreview = columnsPreview,
            ShowLineNumbers = showLineNumbers ?? (args.VimGrep || showColumn.Value),
            Column = showColumn.Value,
            ByteOffset = byteOffset,
            WithFilename = filenameMode == FilenameMode.Show,
            NoFilename = filenameMode == FilenameMode.Hide,
            ListFiles = outputMode == OutputMode.Files,
            ListFilesWithMatches = outputMode == OutputMode.FilesWithMatches,
            ListFilesWithoutMatch = outputMode == OutputMode.FilesWithoutMatch,
            IncludeZero = includeZero,
            GlobCaseInsensitive = ignoreGlobCase,
            IgnoreFileCaseInsensitive = ignoreFileCase,
            NoMessages = noMessages,
            Stats = stats && outputMode is not (OutputMode.Json or OutputMode.Files or OutputMode.FlatJson),
            Count = outputMode is OutputMode.Count or OutputMode.CountMatches,
            OnlyMatching = args.OnlyMatching || outputMode == OutputMode.CountMatches,
            JsonOutput = outputMode == OutputMode.Json,
            NoLineNumber = showLineNumbers == false,
            FlatJson = outputMode == OutputMode.FlatJson,
            IncludeHidden = includeHidden,
            Follow = follow,
            NoIgnoreFiles = skipExplicit,
            NoIgnore = skipDot && skipVcs,
            NoIgnoreDot = skipDot,
            NoIgnoreVcs = skipVcs,
            NoIgnoreExclude = skipExclude,
            NoIgnoreMessages = noIgnoreMessages,
            NoRequireGit = !requireGit,
            Text = binaryMode == RgBinaryMode.Text,
            Binary = binaryMode == RgBinaryMode.Binary,
            Unrestricted = unrestrictedCount > 0
        };

        // Pattern and file resolution
        var patterns = args.ListFiles || args.ListTypes ? [] : args.Patterns;
        string[] filePaths;
        if (args.ListFiles || args.ListTypes || patterns.Length > 0 || args.PatternFiles.Length > 0)
        {
            filePaths = args.Args;
        }
        else if (args.Args.Length > 0)
        {
            patterns = args.Args[..1];
            filePaths = args.Args[1..];
        }
        else
        {
            return new Error(Utf8Text.Encode("rg: missing search pattern\n"), invocation, 2);
        }

        var stdinFiles = filePaths.Count(path => path == "-");
        var stdinPatterns = args.PatternFiles.Count(path => path == "-");
        if (stdinFiles > 1)
            return new Error("rg: error: attempted to read from stdin: stdin has already been consumed\n"u8.ToArray(), invocation, 2);
        if (stdinPatterns > 1)
            return new Error("rg: error reading -f/--file from stdin: stdin has already been consumed\n"u8.ToArray(), invocation, 2);
        if (stdinFiles > 0 && stdinPatterns > 0)
            return new Error("rg: error: attempted to read patterns or input file paths from stdin while also searching stdin\n"u8.ToArray(),
                invocation, 2);

        // Bound encoded copies before the loader adds pattern-file contents to the same allowance.
        if (patterns.Length > SearchPatternLoader.MaximumCount)
            return new Error(Utf8Text.Encode(ErrorPatternLimit), invocation, 2);
        var inlinePatterns = new List<ReadOnlyMemory<byte>>(patterns.Length);
        var patternBytes = 0;
        foreach (var pattern in patterns)
        {
            var length = System.Text.Encoding.UTF8.GetByteCount(pattern);
            if (length > SearchPatternLoader.MaximumBytes - patternBytes)
                return new Error(Utf8Text.Encode(ErrorPatternLimit), invocation, 2);
            patternBytes += length;
            inlinePatterns.Add(Utf8Text.Encode(pattern));
        }

        // Reuse the search-pattern allowance before allocating compiled glob tables.
        const string globLimitError = "rg: glob patterns exceed the limit of 1MiB or 4096 patterns\n";
        if (globs.Count > SearchPatternLoader.MaximumCount - args.IgnoreCaseGlobs.Length)
            return new Error(Utf8Text.Encode(globLimitError), invocation, 2);
        var globBytes = 0;
        foreach (var glob in globs.Select(option => option.Value).Concat(args.IgnoreCaseGlobs))
        {
            var length = System.Text.Encoding.UTF8.GetByteCount(glob);
            if (length > SearchPatternLoader.MaximumBytes - globBytes)
                return new Error(Utf8Text.Encode(globLimitError), invocation, 2);
            globBytes += length;
        }

        var currentDirectory = invocation.CurrentDirectory;
        var defaultPath = new ResolvedPath(ReadOnlyMemory<byte>.Empty, currentDirectory);
        // Binding keeps values per option; the same tokens retain their interleaving.
        var patternFiles = new List<SearchPatternFile>(args.PatternFiles.Length);
        var precedingInlineCount = 0;
        foreach (var token in parserArguments)
        {
            if (token is ShortArgWithValue { Name: 'e' } or LongArgWithValue { Name: "regexp" })
                precedingInlineCount++;
            else if (token is ShortArgWithValue { Name: 'f' } or LongArgWithValue { Name: "file" })
            {
                if (!PathResolution.TryResolveReadArgument(args.PatternFiles[patternFiles.Count], currentDirectory, out var source))
                    return new Error("rg: invalid pattern file path\n"u8.ToArray(), invocation, 2);
                patternFiles.Add(new SearchPatternFile(source, precedingInlineCount));
            }
        }
        if (!PathResolution.TryResolveReadArguments(filePaths, currentDirectory, out var paths))
            return new Error("rg: invalid input path\n"u8.ToArray(), invocation, 2);

        // Only reverse path order sorts the explicit roots. Sort this
        // invocation's private list once, retaining repeated operands.
        if (order == PathOrder.Descending)
            paths.Sort(static (left, right) => ByteMemoryComparer.Compare(right.Display.Span, left.Display.Span));

        Replacement? replacement = null;
        if (args.Replace is { } template)
        {
            if (!invocation.TryChargeArgumentCopies(4L * template.Length, out var replacementError))
                return new Error(replacementError, invocation, 2);
            if (!Replacement.TryCompile(template, out replacement))
                return new Error("rg: replacement supports only the whole match ($0 or ${0}) and $$\n"u8.ToArray(), invocation, 2);
        }

        var separatorSize = (args.MatchSeparator?.Length ?? 0L) + (args.ContextFieldSeparator?.Length ?? 0L)
                            + (args.NoContextSeparator ? 0 : args.ContextSeparator?.Length ?? 0L);
        if (separatorSize > 0 && !invocation.TryChargeArgumentCopies(2 * separatorSize, out var separatorError))
            return new Error(separatorError, invocation, 2);

        return new Rg(
            options,
            inlinePatterns,
            patternFiles,
            paths,
            defaultPath,
            typeOptions,
            globs,
            replacement,
            OutputSeparators.Create(args, pathSeparator),
            order,
            binaryMode,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            args,
            args.MaxMatches ?? 0,
            maxFileSize,
            encoding);

        static bool TryParseFileSize(string value, out FileSizeLimit fileSize)
        {
            fileSize = default;
            var bytes = Utf8Text.Encode(value).Span;
            // The shared human-number parser also accepts signs and surrounding whitespace.
            // File sizes require an unsigned decimal with an optional binary suffix.
            if (bytes.IsEmpty || !Integers.IsDigit(bytes[0]) || AsciiByte.IsWhitespace(bytes[^1])
                || !Integers.TryParseHumanNumber(bytes, out var parsed))
                return false;

            fileSize = new FileSizeLimit(parsed);
            return true;
        }

        bool TryResolveOverrides(TokenizedArguments tokens, out string error)
        {
            error = string.Empty;
            while (tokens.Shift() is { } token)
            {
                if (token is LongArg { Name: "unrestricted" })
                    token = new ShortArgSet("u");
                if (token is LongArg { Name: "pretty" })
                    token = new ShortArgSet("p");
                parserArguments.Add(token);
                switch (token)
                {
                    case LongArgWithValue { Name: "engine" } engine:
                        if (engine.Value is not ("default" or "pcre2"))
                        {
                            error = $"rg: unsupported --engine choice '{engine.Value}' (expected default or pcre2)\n";
                            return false;
                        }
                        usePcre2 = engine.Value == "pcre2";
                        break;
                    case LongArgWithValue { Name: "color" } color when color.Value is not ("never" or "auto" or "always" or "ansi"):
                        error = $"rg: invalid --color choice '{color.Value}'\n";
                        return false;
                    case LongArgWithValue { Name: "color" } chosen:
                        colorMode = chosen.Value;
                        break;
                    case ShortArgWithValue { Name: 'g' or 'G' } glob:
                        globs.Add(new(glob.Value, glob.Name == 'G'));
                        break;
                    case LongArgWithValue { Name: "glob" or "glob-not" } glob:
                        globs.Add(new(glob.Value, glob.Name == "glob-not"));
                        break;
                    case ShortArgWithValue { Name: 't' } include:
                        typeOptions.Add(new(TypeAction.Include, include.Value));
                        break;
                    case ShortArgWithValue { Name: 'T' } exclude:
                        typeOptions.Add(new(TypeAction.Exclude, exclude.Value));
                        break;
                    case LongArgWithValue { Name: "type" } include:
                        typeOptions.Add(new(TypeAction.Include, include.Value));
                        break;
                    case LongArgWithValue { Name: "type-not" } exclude:
                        typeOptions.Add(new(TypeAction.Exclude, exclude.Value));
                        break;
                    case LongArgWithValue { Name: "type-add" } add:
                        typeOptions.Add(new(TypeAction.Add, add.Value));
                        break;
                    case LongArgWithValue { Name: "type-clear" } clear:
                        typeOptions.Add(new(TypeAction.Clear, clear.Value));
                        break;
                }
                if (token is ShortArgSet flags)
                {
                    foreach (var option in flags.Options)
                    {
                        caseMode = option switch
                        {
                            'i' => RgCaseMode.IgnoreCase,
                            'S' => RgCaseMode.SmartCase,
                            's' => RgCaseMode.CaseSensitive,
                            _ => caseMode
                        };
                        if (option == 'v') invertMatch = true;
                        if (option == 'F') fixedString = true;
                        if (option == 'P') usePcre2 = true;
                        if (option == 'U') lineMode = LineMode.Multiline;
                        if (option == 'z') searchZip = true;
                        if (option == 'x') boundary = LiteralBoundary.Line;
                        if (option == 'w') boundary = LiteralBoundary.Word;
                        if (option == 'b') byteOffset = true;
                        if (option == 'p')
                        {
                            heading = true;
                            colorMode = "always";
                            showLineNumbers = true;
                        }
                        if (option == 'n') showLineNumbers = true;
                        if (option == 'N') showLineNumbers = false;
                        if (option == '.') includeHidden = true;
                        if (option == 'L') follow = true;
                        if (option == 'l') outputMode = OutputMode.FilesWithMatches;
                        if (option == 'c') outputMode = OutputMode.Count;
                        if (option == 'H') filenameMode = FilenameMode.Show;
                        if (option == 'I') filenameMode = FilenameMode.Hide;
                        if (option == 'a') binaryMode = RgBinaryMode.Text;
                        if (option == 'u')
                        {
                            unrestrictedCount++;
                            if (unrestrictedCount > 3)
                            {
                                error = "rg: -u can only be repeated up to 3 times\n";
                                return false;
                            }
                            if (unrestrictedCount == 1) skipDot = skipVcs = skipExclude = true;
                            if (unrestrictedCount == 2) includeHidden = true;
                            if (unrestrictedCount == 3) binaryMode = RgBinaryMode.Binary;
                        }
                    }
                }
                else if (token is LongArg flag)
                {
                    caseMode = flag.Name switch
                    {
                        "ignore-case" => RgCaseMode.IgnoreCase,
                        "smart-case" => RgCaseMode.SmartCase,
                        "case-sensitive" => RgCaseMode.CaseSensitive,
                        _ => caseMode
                    };
                    switch (flag.Name)
                    {
                        case "invert-match": invertMatch = true; break;
                        case "no-invert-match": invertMatch = false; break;
                        case "fixed-strings": fixedString = true; break;
                        case "no-fixed-strings": fixedString = false; break;
                        case "pcre2": usePcre2 = true; break;
                        case "no-pcre2": usePcre2 = false; break;
                        case "multiline-dotall": dotall = true; break;
                        case "no-multiline-dotall": dotall = false; break;
                        case "multiline": lineMode = LineMode.Multiline; break;
                        case "no-multiline":
                            if (lineMode == LineMode.Multiline)
                                lineMode = LineMode.Records;
                            break;
                        case "stop-on-nonmatch": lineMode = LineMode.StopOnNonmatch; break;
                        case "search-zip": searchZip = true; break;
                        case "no-search-zip": searchZip = false; break;
                        case "heading": heading = true; break;
                        case "no-heading": heading = false; break;
                        case "no-context-separator": noContextSeparator = true; break;
                        case "crlf": crlf = true; nullData = false; break;
                        case "no-crlf": crlf = false; break;
                        case "null-data": nullData = true; crlf = false; break;
                        case "trim": trim = true; break;
                        case "no-trim": trim = false; break;
                        case "passthru" or "passthrough":
                            passthru = true;
                            before = after = both = null;
                            break;
                        case "line-regexp": boundary = LiteralBoundary.Line; break;
                        case "word-regexp": boundary = LiteralBoundary.Word; break;
                        case "column": showColumn = true; break;
                        case "no-column": showColumn = false; break;
                        case "byte-offset": byteOffset = true; break;
                        case "no-byte-offset": byteOffset = false; break;
                        case "line-number": showLineNumbers = true; break;
                        case "no-line-number": showLineNumbers = false; break;
                        case "hidden": includeHidden = true; break;
                        case "follow": follow = true; break;
                        case "no-follow": follow = false; break;
                        case "stats": stats = true; break;
                        case "no-stats": stats = false; break;
                        case "messages": noMessages = false; break;
                        case "no-messages": noMessages = true; break;
                        case "ignore-file-case-insensitive": ignoreFileCase = true; break;
                        case "no-ignore-file-case-insensitive": ignoreFileCase = false; break;
                        case "glob-case-insensitive": ignoreGlobCase = true; break;
                        case "no-glob-case-insensitive": ignoreGlobCase = false; break;
                        case "no-ignore-files": skipExplicit = true; break;
                        case "ignore-files": skipExplicit = false; break;
                        case "no-ignore": skipDot = skipVcs = skipExclude = true; break;
                        case "ignore": skipDot = skipVcs = skipExclude = false; break;
                        case "no-ignore-exclude": skipExclude = true; break;
                        case "ignore-exclude": skipExclude = false; break;
                        case "no-ignore-messages": noIgnoreMessages = true; break;
                        case "ignore-messages": noIgnoreMessages = false; break;
                        case "no-ignore-dot": skipDot = true; break;
                        case "ignore-dot": skipDot = false; break;
                        case "no-ignore-vcs": skipVcs = true; break;
                        case "ignore-vcs": skipVcs = false; break;
                        case "no-require-git": requireGit = false; break;
                        case "require-git": requireGit = true; break;
                        case "no-hidden": includeHidden = false; break;
                        case "sort-files": order = PathOrder.Ascending; break;
                        case "no-sort-files": order = PathOrder.Discovery; break;
                        case "no-binary":
                        case "no-text": binaryMode = RgBinaryMode.Automatic; break;
                        case "count": outputMode = OutputMode.Count; break;
                        case "count-matches": outputMode = OutputMode.CountMatches; break;
                        case "files": outputMode = OutputMode.Files; break;
                        case "files-with-matches": outputMode = OutputMode.FilesWithMatches; break;
                        case "files-without-match": outputMode = OutputMode.FilesWithoutMatch; break;
                        case "include-zero": includeZero = true; break;
                        case "no-include-zero": includeZero = false; break;
                        case "json": outputMode = OutputMode.Json; break;
                        case "json-flat": outputMode = OutputMode.FlatJson; break;
                        case "no-json":
                            if (outputMode is OutputMode.Json or OutputMode.FlatJson)
                                outputMode = OutputMode.Lines;
                            break;
                        case "with-filename": filenameMode = FilenameMode.Show; break;
                        case "no-filename": filenameMode = FilenameMode.Hide; break;
                        case "text": binaryMode = RgBinaryMode.Text; break;
                        case "binary": binaryMode = RgBinaryMode.Binary; break;
                        case "no-encoding": encoding = InputEncoding.Auto; break;
                        case "max-columns-preview": columnsPreview = true; break;
                        case "no-max-columns-preview": columnsPreview = false; break;
                    }
                }
                if (token is LongArgWithValue { Name: "context-separator" })
                    noContextSeparator = false;
                if (token is LongArgWithValue { Name: "path-separator" } separator)
                {
                    if (separator.Value.Length > 4 || OutputSeparators.Decode(separator.Value) is not { Length: <= 1 } bytes)
                    {
                        error = "rg: --path-separator requires at most one byte\n";
                        return false;
                    }
                    pathSeparator = bytes.IsEmpty ? null : bytes.Span[0];
                }
                if (token is LongArgWithValue { Name: "max-bytes" } limit
                    && (limit.Value.StartsWith('-')
                        || !ulong.TryParse(limit.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)))
                {
                    error = $"rg: invalid value for --max-bytes: '{limit.Value}'\n";
                    return false;
                }
                if (token is LongArgWithValue { Name: "max-filesize" } size)
                {
                    if (!TryParseFileSize(size.Value, out var parsed))
                    {
                        error = $"rg: invalid value for --max-filesize: '{size.Value}'\n";
                        return false;
                    }
                    maxFileSize = parsed;
                }
                if (token is LongArgWithValue { Name: "sort" or "sortr" } sort)
                {
                    if (sort.Value is not ("none" or "path" or "modified"))
                    {
                        error = $"rg: unsupported --{sort.Name} choice '{sort.Value}' (expected path, modified or none)\n";
                        return false;
                    }
                    order = sort.Value switch
                    {
                        "none" => PathOrder.Discovery,
                        "modified" => sort.Name == "sort" ? PathOrder.Oldest : PathOrder.Newest,
                        _ => sort.Name == "sort" ? PathOrder.Ascending : PathOrder.Descending
                    };
                }
                var unsigned = token switch
                {
                    ShortArgWithValue { Name: 'd' or 'j' } value => value.Value,
                    LongArgWithValue { Name: "max-depth" or "maxdepth" or "threads" } value => value.Value,
                    _ => null
                };
                if (unsigned != null && (unsigned.StartsWith('-')
                    || !ulong.TryParse(unsigned, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)))
                {
                    var label = token is ShortArgWithValue { Name: 'j' } or LongArgWithValue { Name: "threads" }
                        ? "thread count" : "depth";
                    error = $"rg: invalid {label} '{unsigned}'\n";
                    return false;
                }
                var columns = token switch
                {
                    ShortArgWithValue { Name: 'M' } value => value.Value,
                    LongArgWithValue { Name: "max-columns" } value => value.Value,
                    _ => null
                };
                if (columns != null && !RgColumnLimit.TryParse(columns, CultureInfo.InvariantCulture, out _))
                {
                    error = $"rg: invalid value for --max-columns: '{columns}'\n";
                    return false;
                }
                var count = token switch
                {
                    ShortArgWithValue { Name: 'A' or 'B' or 'C' or 'm' } number => number.Value,
                    LongArgWithValue { Name: "after-context" or "before-context" or "context" or "max-count" } number => number.Value,
                    _ => null
                };
                if (count != null)
                {
                    if (count.StartsWith('-') ||
                        !int.TryParse(count, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var length))
                    {
                        var label = token is ShortArgWithValue { Name: 'm' } or LongArgWithValue { Name: "max-count" }
                            ? "match limit" : "context length";
                        error = $"rg: invalid {label} '{count}'\n";
                        return false;
                    }
                    switch (token)
                    {
                        case ShortArgWithValue { Name: 'A' } or LongArgWithValue { Name: "after-context" }:
                            passthru = false;
                            after = length;
                            break;
                        case ShortArgWithValue { Name: 'B' } or LongArgWithValue { Name: "before-context" }:
                            passthru = false;
                            before = length;
                            break;
                        case ShortArgWithValue { Name: 'C' } or LongArgWithValue { Name: "context" }:
                            passthru = false;
                            both = length;
                            break;
                    }
                }
                var encodingValue = token switch
                {
                    ShortArgWithValue { Name: 'E' } value => value.Value,
                    LongArgWithValue { Name: "encoding" } value => value.Value,
                    _ => null
                };
                if (encodingValue != null && !InputEncoding.TryParse(encodingValue, out encoding))
                {
                    error = $"rg: unknown encoding '{encodingValue}'\n";
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Executes the rg tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var budget = new SearchBudget(host.MemoryBudget);
        return await ExecuteAsync(host, budget, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Executes with the supplied accounting budget, including any prior reservations.</summary>
    internal Task<int> ExecuteAsync(IShellHost host, SearchBudget budget, CancellationToken cancellationToken) =>
        ExecuteAsync(host, budget, null, cancellationToken);

    /// <summary>Observes the byte position during long Unicode literal scans on this invocation.</summary>
    internal async Task<int> ExecuteAsync(
        IShellHost host, SearchBudget budget, Action<int>? scanProgress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);

        try
        {
            return await ExecuteCoreAsync(host, diagnostics, budget, scanProgress, cancellationToken).ConfigureAwait(false);
        }
        catch (SearchPatternLoader.LimitExceededException)
        {
            await diagnostics.WriteAsync(Utf8Text.Encode(ErrorPatternLimit), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch (MemoryBudgetExceededException ex)
        {
            await host.WriteAsync(_stdErr, Utf8Text.Encode("rg: " + ex.Message + "\n"), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch (UnixSearchRegexException ex)
        {
            await diagnostics.WriteAsync(Utf8Text.Encode($"rg: {ex.Message}\n"), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch (SearchLimitException ex)
        {
            await diagnostics.WriteAsync(Utf8Text.Encode(ex.Message), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch (ByteMemoryBuilder.LimitExceededException)
        {
            await diagnostics.WriteAsync(Utf8Text.Encode("rg: a line or output buffer exceeds the CLR array length limit\n"),
                    cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }
    }

    private async Task<DescriptorWriteResult> ReportFileErrorAsync(
        ShellDiagnosticWriter diagnostics,
        ReadOnlyMemory<byte> error,
        CancellationToken cancellationToken)
    {
        return _args.NoMessages ? DescriptorWriteResult.Open
            : await diagnostics.WriteAsync(error, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DescriptorWriteResult> ReportReadErrorAsync(
        ShellDiagnosticWriter diagnostics, ReadOnlyMemory<byte> path, OperationError error, CancellationToken cancellationToken)
    {
        var result = await ReportFileErrorAsync(diagnostics,
                ShellToolErrors.FormatPathError("rg", path, error), cancellationToken)
            .ConfigureAwait(false);
        // A diagnostic sharing stdout participates in its stop/failure contract.
        return _stdErr == _stdOut ? result : DescriptorWriteResult.Open;
    }

    private readonly record struct FileSizeLimit(long Bytes);


    private enum LineMode { Records, Multiline, StopOnNonmatch }
    private enum PathOrder { Discovery, Ascending, Descending, Oldest, Newest }

    private enum OutputMode { Lines, Count, CountMatches, Files, FilesWithMatches, FilesWithoutMatch, Json, FlatJson }

    private enum RgBinaryMode { Automatic, Text, Binary }

    private enum RgCaseMode
    {
        CaseSensitive,
        IgnoreCase,
        SmartCase
    }
}
