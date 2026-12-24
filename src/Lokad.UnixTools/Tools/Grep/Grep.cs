using System;
using System.Collections.Generic;
using System.IO;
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
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

[Arguments("Searches for patterns in files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues)]
public partial record GrepArgs
{
    [Argument("Align prefixes and insert a tab before content.", Short = 'T', Long = "initial-tab", AllowRepeated = true)]
    public bool InitialTab { get; init; }
    [Argument("Preserve CR bytes (the default).", Short = 'U', Long = "binary", AllowRepeated = true)]
    public bool Binary { get; init; }
    [Argument("Send each output record to the host immediately.", Long = "line-buffered", AllowRepeated = true)]
    public bool LineBuffered { get; init; }
    [Argument("Read or skip explicitly named FIFOs.", Short = 'D', Long = "devices", ConsumeNextValueVerbatim = true)]
    public string? Devices { get; init; }
    internal bool ForceColor { get; init; }
    internal bool HighlightLines => ForceColor && !OnlyMatching && !CountOnly && !ListFilesOnly && !Quiet &&
        (!InvertMatch || BeforeContext > 0 || AfterContext > 0);

    [Argument("Always, never or auto for nonterminal output.", Long = "color")]
    public IReadOnlyList<OptionalValue<string>> Color { get; init; } = [];
    [Argument("Alias for --color.", Long = "colour")]
    public IReadOnlyList<OptionalValue<string>> Colour { get; init; } = [];
    [Argument("Separate records with NUL.", Short = 'z', Long = "null-data", AllowRepeated = true)] public bool NullData { get; init; }
    [Argument("Show byte offsets.", Short = 'b', Long = "byte-offset", AllowRepeated = true)] public bool ByteOffset { get; init; }
    [Argument("Separate context groups.", Long = "group-separator", ConsumeNextValueVerbatim = true)] public string? GroupSeparator { get; init; }
    [Argument("Suppress context separators.", Long = "no-group-separator", AllowRepeated = true)] public bool NoGroupSeparator { get; init; }
    [Argument("Show line numbers.", Short = 'n', Long = "line-number", AllowRepeated = true)] public bool ShowLineNumbers { get; init; }
    [Argument("Recursive.", ShortNames = new[] { 'r', 'R' }, LongNames = new[] { "recursive", "dereference-recursive" }, AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Ignore case.", ShortNames = new[] { 'i', 'y' }, Long = "ignore-case", AllowRepeated = true)] public bool IgnoreCase { get; init; }
    [Argument("Invert match.", Short = 'v', Long = "invert-match", AllowRepeated = true)] public bool InvertMatch { get; init; }
    [Argument("List matching files only.", Short = 'l', Long = "files-with-matches", AllowRepeated = true)] public bool ListFilesOnly { get; init; }
    [Argument("Count matching lines.", Short = 'c', Long = "count", AllowRepeated = true)] public bool CountOnly { get; init; }
    [Argument("Use basic regex.", Short = 'G', Long = "basic-regexp", AllowRepeated = true)] public bool UseBasicRegex { get; init; }
    [Argument("Match case.", Long = "no-ignore-case", AllowRepeated = true)] public bool MatchCase { get; init; }
    [Argument("List files without a match.", Short = 'L', Long = "files-without-match", AllowRepeated = true)] public bool ListWithoutMatch { get; init; }
    [Argument("Standard input name.", Long = "label", ConsumeNextValueVerbatim = true)] public string? Label { get; init; }
    [Argument("Quiet.", Short = 'q', LongNames = new[] { "quiet", "silent" }, AllowRepeated = true)] public bool Quiet { get; init; }
    [Argument("Suppress filename.", Short = 'h', Long = "no-filename", AllowRepeated = true)] public bool NoFilename { get; init; }
    [Argument("Show filename.", Short = 'H', Long = "with-filename", AllowRepeated = true)] public bool ShowFilename { get; init; }
    [Argument("Word match.", Short = 'w', Long = "word-regexp", AllowRepeated = true)] public bool WordMatch { get; init; }
    [Argument("Match whole lines.", Short = 'x', Long = "line-regexp", AllowRepeated = true)] public bool WholeLine { get; init; }
    [Argument("Extended regex.", Short = 'E', Long = "extended-regexp", AllowRepeated = true)] public bool UseExtendedRegex { get; init; }
    [Argument("Perl-compatible regex.", Short = 'P', Long = "perl-regexp", AllowRepeated = true)] public bool UsePerlRegex { get; init; }
    [Argument("Fixed strings.", Short = 'F', Long = "fixed-strings", AllowRepeated = true)] public bool UseFixedStrings { get; init; }
    [Argument("Print only matching text.", Short = 'o', Long = "only-matching", AllowRepeated = true)] public bool OnlyMatching { get; init; }
    [Argument("After context lines.", Short = 'A', Long = "after-context", ConsumeNextValueVerbatim = true)] public int? AfterContext { get; init; }
    [Argument("Before context lines.", Short = 'B', Long = "before-context", ConsumeNextValueVerbatim = true)] public int? BeforeContext { get; init; }
    [Argument("Context lines before and after matches.", Short = 'C', Long = "context", ConsumeNextValueVerbatim = true)] public int? Context { get; init; }
    [Argument("Terminate file names with NUL.", Short = 'Z', Long = "null", AllowRepeated = true)] public bool NullAfterFilename { get; init; }
    [Argument("Treat all files as text.", Short = 'a', Long = "text", AllowRepeated = true)] public bool Text { get; init; }
    [Argument("Ignore binary files.", Short = 'I', AllowRepeated = true)] public bool IgnoreBinary { get; init; }
    [Argument("Control binary file handling.", Long = "binary-files", ConsumeNextValueVerbatim = true)] public string? BinaryFiles { get; init; }
    [Argument("Suppress file access error messages.", Short = 's', Long = "no-messages", AllowRepeated = true)] public bool SuppressMessages { get; init; }
    [Argument("Max match count.", Short = 'm', Long = "max-count", ConsumeNextValueVerbatim = true)] public int? MaxMatches { get; init; }
    [Argument("Exclude directories matching pattern.", Long = "exclude-dir", ConsumeNextValueVerbatim = true)] public string[] ExcludeDirs { get; init; } = [];
    [Argument("How to handle directories.", Short = 'd', Long = "directories", ConsumeNextValueVerbatim = true)] public string? Directories { get; init; }
    [Argument("Read exclusion patterns.", Long = "exclude-from", ConsumeNextValueVerbatim = true)] public string[] ExcludeFrom { get; init; } = [];
    [Argument("Exclude files matching pattern.", Long = "exclude", ConsumeNextValueVerbatim = true)] public string[] ExcludeFiles { get; init; } = [];
    [Argument("Include files matching pattern.", Long = "include", ConsumeNextValueVerbatim = true)] public string[] IncludeFiles { get; init; } = [];
    [Argument("Pattern via flag.", Short = 'e', Long = "regexp", ConsumeNextValueVerbatim = true)] public string? PatternFlag { get; init; }
    [Argument("Read patterns from file.", Short = 'f', Long = "file", ConsumeNextValueVerbatim = true)] public string[] PatternFiles { get; init; } = [];
    [Argument("Display help.", Long = "help", AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Pattern (positional) and files.", Name = "pattern-or-file")] public string[] Args { get; init; } = [];
}

/// <summary> A small implementation of the most common flags of the grep tool. </summary>
/// <remarks>
/// This tool follows the operation-based I/O model required by AGENTS.md.
/// It supports a subset of grep flags focused on fixed-string matching and recursive scans.
/// </remarks>
public sealed partial class Grep : IShellTool
{
    [Flags]
    private enum GrepBooleanOptions : uint
    {
        None = 0,
        ShowLineNumbers = 1 << 0,
        Recursive = 1 << 1,
        IgnoreCase = 1 << 2,
        InvertMatch = 1 << 3,
        ListFilesOnly = 1 << 4,
        CountOnly = 1 << 5,
        Quiet = 1 << 6,
        ShowFilename = 1 << 7,
        WordMatch = 1 << 8,
        WholeLine = 1 << 9,
        UseExtendedRegex = 1 << 10,
        UsePerlRegex = 1 << 11,
        UseFixedStrings = 1 << 12,
        OnlyMatching = 1 << 13,
        NullAfterFilename = 1 << 14,
        Text = 1 << 15,
        IgnoreBinary = 1 << 16,
        SuppressMessages = 1 << 17,
        Help = 1 << 18,
        NoFilename = 1 << 19,
        UseBasicRegex = 1 << 20,
        MatchCase = 1 << 21,
        ListWithoutMatch = 1 << 22,
        NullData = 1 << 23,
        ByteOffset = 1 << 24,
        NoGroupSeparator = 1 << 25,
        InitialTab = 1 << 26,
        Binary = 1 << 27,
        LineBuffered = 1 << 28
    }

    // Lokad.Cli owns the public option declarations above. Normalization runs before that parser,
    // so this is the single local source for value boundaries, aliases, and idempotent booleans.
    private static readonly GrepOptionMetadata[] OptionMetadata =
    [
        new('T', "initial-tab", GrepBooleanOptions.InitialTab, false),
        new('U', "binary", GrepBooleanOptions.Binary, false),
        new('D', "devices", GrepBooleanOptions.None, true),
        new('\0', "color", GrepBooleanOptions.None, false),
        new('\0', "colour", GrepBooleanOptions.None, false),
        new('\0', "line-buffered", GrepBooleanOptions.LineBuffered, false),
        new('z', "null-data", GrepBooleanOptions.NullData, false),
        new('b', "byte-offset", GrepBooleanOptions.ByteOffset, false),
        new('\0', "group-separator", GrepBooleanOptions.None, true),
        new('\0', "no-group-separator", GrepBooleanOptions.NoGroupSeparator, false),
        new('G', "basic-regexp", GrepBooleanOptions.UseBasicRegex, false),
        new('\0', "no-ignore-case", GrepBooleanOptions.MatchCase, false),
        new('L', "files-without-match", GrepBooleanOptions.ListWithoutMatch, false),
        new('\0', "label", GrepBooleanOptions.None, true),
        new('\0', "silent", GrepBooleanOptions.Quiet, false),
        new('d', "directories", GrepBooleanOptions.None, true),
        new('\0', "exclude-from", GrepBooleanOptions.None, true),
        new('A', "after-context", GrepBooleanOptions.None, true),
        new('B', "before-context", GrepBooleanOptions.None, true),
        new('C', "context", GrepBooleanOptions.None, true),
        new('\0', "binary-files", GrepBooleanOptions.None, true),
        new('c', "count", GrepBooleanOptions.CountOnly, false),
        new('\0', "exclude", GrepBooleanOptions.None, true),
        new('\0', "exclude-dir", GrepBooleanOptions.None, true),
        new('E', "extended-regexp", GrepBooleanOptions.UseExtendedRegex, false),
        new('f', "file", GrepBooleanOptions.None, true),
        new('l', "files-with-matches", GrepBooleanOptions.ListFilesOnly, false),
        new('F', "fixed-strings", GrepBooleanOptions.UseFixedStrings, false),
        new('\0', "help", GrepBooleanOptions.Help, false),
        new('i', "ignore-case", GrepBooleanOptions.IgnoreCase, false),
        new('y', "", GrepBooleanOptions.IgnoreCase, false),
        new('I', "", GrepBooleanOptions.IgnoreBinary, false),
        new('\0', "include", GrepBooleanOptions.None, true),
        new('v', "invert-match", GrepBooleanOptions.InvertMatch, false),
        new('n', "line-number", GrepBooleanOptions.ShowLineNumbers, false),
        new('x', "line-regexp", GrepBooleanOptions.WholeLine, false),
        new('m', "max-count", GrepBooleanOptions.None, true),
        new('h', "no-filename", GrepBooleanOptions.NoFilename, false),
        new('s', "no-messages", GrepBooleanOptions.SuppressMessages, false),
        new('Z', "null", GrepBooleanOptions.NullAfterFilename, false),
        new('o', "only-matching", GrepBooleanOptions.OnlyMatching, false),
        new('P', "perl-regexp", GrepBooleanOptions.UsePerlRegex, false),
        new('q', "quiet", GrepBooleanOptions.Quiet, false),
        new('r', "recursive", GrepBooleanOptions.Recursive, false),
        new('R', "dereference-recursive", GrepBooleanOptions.Recursive, false),
        new('e', "regexp", GrepBooleanOptions.None, true),
        new('a', "text", GrepBooleanOptions.Text, false),
        new('H', "with-filename", GrepBooleanOptions.ShowFilename, false),
        new('w', "word-regexp", GrepBooleanOptions.WordMatch, false)
    ];

    private const int InitialContextLineCapacity = 256;
    private const int ContextQueueSlotBytes = 32;
    private const int ContextArrayOverhead = 32;
    private const int ContextQueueOverhead = 64;
    private const int ContextCapacityGrowthFactor = 2;
    private const int OutputBatchBytes = 32 * 1024;
    private const string ErrorPatternLimit = "grep: patterns exceed the limit of 1MiB or 4096 patterns\n";
    private readonly ReadOnlyMemory<byte> _contextGroupSeparator;
    private readonly ReadOnlyMemory<byte> _recordEnd;
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode(
        "Usage: grep [OPTION]... PATTERN [FILE]...\n"
        + "Search for PATTERN in each FILE or standard input.\n"
        + "\n"
        + "  -G, --basic-regexp            use basic regular expressions (default)\n"
        + "  -e, --regexp=PATTERN          add patterns separated by LF\n"
        + "  -f, --file=FILE               read patterns from FILE or -\n"
        + "  -m, --max-count=NUM           stop after NUM selected records per input\n"
        + "  -q, --quiet, --silent         stop on the first match\n"
        + "      --label=NAME              use NAME for standard input\n"
        + "  -L, --files-without-match     print names of files without matches\n"
        + "      --no-ignore-case          match case\n"
        + "  -E, --extended-regexp         use extended regular expressions\n"
        + "  -F, --fixed-strings           match fixed strings\n"
        + "  -P, --perl-regexp             use Perl-compatible regular expressions\n"
        + "  -i, -y, --ignore-case         ignore case distinctions\n"
        + "  -w, --word-regexp             match whole words\n"
        + "  -x, --line-regexp             match whole lines\n"
        + "  -H, --with-filename           print the filename for each match\n"
        + "  -h, --no-filename             suppress the filename prefix\n"
        + "  -o, --only-matching           print only matched text\n"
        + "  -A, --after-context=NUM       print NUM lines after matches\n"
        + "  -B, --before-context=NUM      print NUM lines before matches\n"
        + "  -C, --context=NUM             print NUM lines before and after matches\n"
        + "  -r, --recursive               search directories recursively\n"
        + "  -R, --dereference-recursive   also follow symbolic links during traversal\n"
        + "  -I                            ignore binary files\n"
        + "  -NUM                          same as --context=NUM\n"
        + "  -T, --initial-tab             align prefixes and add a tab before content\n"
        + "  -U, --binary                  preserve CR bytes (the default)\n"
        + "  -D, --devices=ACTION          read or skip explicitly named FIFOs\n"
        + "      --line-buffered           send each output record to the host immediately\n"
        + "      --color, --colour=WHEN    always, never or auto (plain on a pipe)\n"
        + "      --binary-files=TYPE       TYPE is binary, text or without-match\n"
        + "  -d, --directories=ACTION      read, skip or recurse into directories\n"
        + "      --exclude-from=FILE       read one file exclusion glob per line\n"
        + "      --exclude=GLOB            skip matching files\n"
        + "      --exclude-dir=GLOB        skip matching directories\n"
        + "      --include=GLOB            search only files matching GLOB\n"
        + "  -l, --files-with-matches      print matching file names only\n"
        + "  -b, --byte-offset             show zero-based byte offsets\n"
        + "  -z, --null-data               separate records with NUL\n"
        + "      --group-separator=TEXT    print TEXT between context groups\n"
        + "      --no-group-separator      omit the context separator\n"
        + "  -Z, --null                    terminate printed file names with NUL\n"
        + "      --help                    display this help and exit\n");
    /// <summary> Name used for standard input in output formatting. </summary>
    private readonly ReadOnlyMemory<byte> _standardInputName;

    /// <summary> Stores inline search patterns collected from the command line. </summary>
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _inlinePatterns;
    /// <summary> Stores pattern-file paths to read before searching. </summary>
    private readonly IReadOnlyList<SearchPatternFile> _patternFiles;
    /// <summary> Stores the input paths to search. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly IReadOnlyList<FilterSource> _filters;
    private readonly FileTraversal.DirectoryMode _directories;
    /// <summary> Gets the stdin descriptor used for input. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Stores the parsed arguments controlling grep behavior. </summary>
    private readonly GrepArgs _args;
    private readonly long? _maxMatches;

    private readonly UnixToolOptions _options;

    private Grep(
        UnixToolOptions options,
        IReadOnlyList<ReadOnlyMemory<byte>> inlinePatterns,
        IReadOnlyList<SearchPatternFile> patternFiles,
        IReadOnlyList<ResolvedPath> paths,
        IReadOnlyList<FilterSource> filters,
        FileTraversal.DirectoryMode directories,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        GrepArgs args,
        long? maxMatches)
    {
        _maxMatches = maxMatches;
        _options = options;
        _recordEnd = args.NullData ? "\0"u8.ToArray() : "\n"u8.ToArray();
        _contextGroupSeparator = args.GroupSeparator is { } separator
            ? Utf8Text.Encode(args.ForceColor ? $"\e[36m\e[K{separator}\e[m\e[K\n" : separator + "\n")
            : ReadOnlyMemory<byte>.Empty;
        _standardInputName = Utf8Text.Encode(args.Label ?? "(standard input)");
        _inlinePatterns = inlinePatterns;
        _patternFiles = patternFiles;
        _paths = paths;
        _filters = filters;
        _directories = directories;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'grep' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'grep' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsGrepName(invocation.CommandName))
        {
            return null;
        }

        var inlinePatterns = new List<ReadOnlyMemory<byte>>();
        var patternFiles = new List<SearchPatternFile>();
        var filters = new List<FilterSource>();
        var directories = FileTraversal.DirectoryMode.Read;
        var dereference = false;
        string? groupSeparator = "--";
        var binaryMode = GrepBinaryMode.Default;
        long? maxMatches = null;
        var currentDirectory = invocation.CurrentDirectory;
        NormalizedGrepArguments normalizedArguments;
        GrepArgs args;
        var forceColor = false;
        try
        {
            if (!TryNormalizeArguments(invocation, out normalizedArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<GrepArgs>(normalizedArguments.Arguments);
            // The public GrepArgs.PatternFlag is a scalar. Collect all values before binding
            // so that attached, separate and long forms interleave with files in argv order.
            var classified = new List<ITokenizedArguments>();
            while (tokens.Shift() is { } token)
            {
                if (token is LongArg { Name: "dereference-recursive" }
                    || token is ShortArgSet recursion && recursion.Options.Contains('R'))
                    dereference = true;
                if (token is LongArg { Name: "recursive" or "dereference-recursive" }
                    || token is ShortArgSet flags && (flags.Options.Contains('r') || flags.Options.Contains('R')))
                    directories = FileTraversal.DirectoryMode.Recurse;
                if (token is LongArg { Name: "no-group-separator" })
                    groupSeparator = null;
                if (token is LongArgWithValue { Name: "group-separator" } separator)
                    groupSeparator = separator.Value;
                if (token is ShortArgSet binaryFlags)
                {
                    foreach (var flag in binaryFlags.Options)
                    {
                        if (flag == 'a') binaryMode = GrepBinaryMode.Text;
                        if (flag == 'I') binaryMode = GrepBinaryMode.WithoutMatch;
                    }
                }
                else if (token is LongArg { Name: "text" })
                    binaryMode = GrepBinaryMode.Text;
                else if (token is LongArgWithValue { Name: "binary-files" } binary)
                {
                    switch (binary.Value)
                    {
                        case "text": binaryMode = GrepBinaryMode.Text; break;
                        case "binary": binaryMode = GrepBinaryMode.Default; break;
                        case "without-match": binaryMode = GrepBinaryMode.WithoutMatch; break;
                        default: return new Error("grep: unknown binary-files type\n"u8.ToArray(), invocation, 2);
                    }
                }
                if (token is LongArg { Name: "color" or "colour" })
                    forceColor = true;
                if (token is LongArgWithValue { Name: "color" or "colour" } color)
                {
                    if (color.Value is "always" or "yes" or "force")
                        forceColor = true;
                    else if (color.Value is "never" or "no" or "none" or "auto" or "tty" or "if-tty")
                        forceColor = false;
                    else
                        return new Error("grep: invalid color mode\n"u8.ToArray(), invocation, 2);
                }

                var value = token switch
                {
                    ShortArgWithValue option => option.Value,
                    LongArgWithValue option => option.Value,
                    _ => null
                };
                if (value is not null)
                {
                    if (token is ShortArgWithValue { Name: 'e' } or LongArgWithValue { Name: "regexp" })
                        inlinePatterns.Add(Utf8Text.Encode(value));
                    else if (token is ShortArgWithValue { Name: 'f' } or LongArgWithValue { Name: "file" })
                    {
                        if (!PathResolution.TryResolveReadArgument(value, currentDirectory, out var source))
                            return new Error("grep: invalid pattern file path\n"u8.ToArray(), invocation, 2);
                        patternFiles.Add(new SearchPatternFile(source, inlinePatterns.Count));
                    }
                    else if (token is LongArgWithValue { Name: "include" or "exclude" } filter)
                        filters.Add(new InlineFilter(new FileTraversal.Rule(Utf8Text.Encode(value), filter.Name == "include")));
                    else if (token is LongArgWithValue { Name: "exclude-from" })
                    {
                        if (!PathResolution.TryResolveReadArgument(value, currentDirectory, out var source))
                            return new Error("grep: invalid exclusion file path\n"u8.ToArray(), invocation, 2);
                        filters.Add(new ExclusionFile(source));
                    }
                    else if (token is ShortArgWithValue { Name: 'D' } or LongArgWithValue { Name: "devices" })
                    {
                        if (value is not ("read" or "skip"))
                            return new Error("grep: unknown devices method\n"u8.ToArray(), invocation, 2);
                    }
                    else if (token is ShortArgWithValue { Name: 'd' } or LongArgWithValue { Name: "directories" })
                    {
                        switch (value)
                        {
                            case "skip": directories = FileTraversal.DirectoryMode.Skip; break;
                            case "recurse": directories = FileTraversal.DirectoryMode.Recurse; break;
                            case "read": directories = FileTraversal.DirectoryMode.Read; break;
                            default: return new Error("grep: invalid argument for --directories\n"u8.ToArray(), invocation, 2);
                        }
                    }
                    else if (token is ShortArgWithValue { Name: 'm' } or LongArgWithValue { Name: "max-count" })
                    {
                        // Bypass the public Int32 property for this option only. GNU accepts
                        // larger counts and treats a negative nonzero count as unlimited.
                        var digits = value.AsSpan().TrimStart(" \t\n\r\f\v");
                        var negative = digits.StartsWith("-");
                        if (negative || digits.StartsWith("+"))
                            digits = digits[1..];
                        if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
                            return InvalidNumber(token, value);
                        if (!long.TryParse(digits, System.Globalization.NumberStyles.None,
                                System.Globalization.CultureInfo.InvariantCulture, out var count))
                            count = long.MaxValue;
                        maxMatches = negative && count != 0 ? null : count;
                        continue;
                    }
                    else if (token is ShortArgWithValue { Name: 'A' or 'B' or 'C' }
                        or LongArgWithValue { Name: "after-context" or "before-context" or "context" })
                    {
                        if (!int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
                                System.Globalization.CultureInfo.InvariantCulture, out var length))
                            return InvalidNumber(token, value);
                        if (length < 0)
                            return new Error("grep: context length must be non-negative\n"u8.ToArray(), invocation, 2);
                    }
                }
                classified.Add(token);
            }
            args = Parser.ParseTokenized<GrepArgs>(new TokenizedArguments(classified));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"grep: {ex.Message}\n"), invocation, 2);
        }

        var matcherCount = (args.UseBasicRegex ? 1 : 0)
            + (args.UseExtendedRegex ? 1 : 0)
            + (args.UsePerlRegex ? 1 : 0)
            + (args.UseFixedStrings ? 1 : 0);
        if (matcherCount > 1)
        {
            return new Error(Utf8Text.Encode("grep: conflicting matchers specified\n"), invocation, 2);
        }

        if (args.Help)
        {
            return new Grep(
                options,
                [],
                [],
                [],
                [],
                directories,
                invocation.StdIn,
                invocation.StdOut,
                invocation.StdErr,
                args, maxMatches);
        }

        var filePaths = args.Args;
        if (patternFiles.Count == 0 && inlinePatterns.Count == 0)
        {
            if (filePaths.Length == 0)
                return new Error(Utf8Text.Encode("grep: missing search pattern\n"), invocation, 2);
            if (ExceedsPatternLimit(filePaths[0]))
                return new Error(Utf8Text.Encode(ErrorPatternLimit), invocation, 2);
            inlinePatterns.Add(Utf8Text.Encode(filePaths[0]));
            filePaths = filePaths[1..];
        }

        if (!PathResolution.TryResolveReadArguments(filePaths, currentDirectory, out var resolvedPaths))
            return new Error("grep: invalid input path\n"u8.ToArray(), invocation, 2);

        if (resolvedPaths.Count == 0 && directories == FileTraversal.DirectoryMode.Recurse)
        {
            var root = PathResolution.ResolveReadArgument(".", currentDirectory);
            resolvedPaths.Add(root.WithDisplay(ReadOnlyMemory<byte>.Empty));
        }
        args = args with
        {
            GroupSeparator = groupSeparator,
            Recursive = directories == FileTraversal.DirectoryMode.Recurse,
            ShowFilename = normalizedArguments.FilenameMode switch
            {
                FilenameMode.Show => true,
                FilenameMode.Hide => false,
                _ => resolvedPaths.Count > 1
            },
            ListFilesOnly = args.ListFilesOnly || args.ListWithoutMatch,
            ListWithoutMatch = normalizedArguments.ListWithoutMatch && !args.Quiet,
            IgnoreCase = normalizedArguments.IgnoreCase,
            ForceColor = forceColor,
            IgnoreBinary = binaryMode == GrepBinaryMode.WithoutMatch,
            Text = binaryMode == GrepBinaryMode.Text,
            BeforeContext = args.BeforeContext ?? args.Context,
            AfterContext = args.AfterContext ?? args.Context
        };

        if (dereference && directories == FileTraversal.DirectoryMode.Recurse)
            directories = FileTraversal.DirectoryMode.Dereference;
        return new Grep(
            options,
            inlinePatterns,
            patternFiles,
            resolvedPaths,
            filters,
            directories,
            invocation.StdIn, invocation.StdOut, invocation.StdErr,
            args, maxMatches);

        Error InvalidNumber(ITokenizedArguments option, string value)
        {
            var flag = option is ShortArgWithValue shortOption
                ? "-" + shortOption.Name : "--" + ((LongArgWithValue)option).Name;
            return new Error(Utf8Text.Encode($"grep: invalid value `{value}` for `{flag}`\n"), invocation, 2);
        }

        // Keep the pre-copy pattern limit, binary-mode ordering and legacy group spellings
        // on the same raw boundaries. Removing duplicates can expose a single-dash long name
        // (for example -nfixed-strings); generated repeat handling alone cannot preserve that.
        static bool TryNormalizeArguments(
            CommandInvocation invocation,
            out NormalizedGrepArguments result,
            out ReadOnlyMemory<byte> error)
        {
            result = default;
            error = ReadOnlyMemory<byte>.Empty;
            var arguments = invocation.Arguments;
            List<NormalizedGrepArgument>? normalized = null;
            ShellValue? positionalPattern = null;
            var hasExplicitPattern = false;
            var remainingBytes = SearchPatternLoader.MaximumBytes;
            var remainingPatterns = SearchPatternLoader.MaximumCount;
            var seenBooleanOptions = GrepBooleanOptions.None;
            var parseOptions = true;
            var nextArgumentIsOptionValue = false;
            var filenameMode = FilenameMode.Default;
            var listWithoutMatch = false;
            var ignoreCase = false;

            for (var argumentIndex = 0; argumentIndex < arguments.Count; argumentIndex++)
            {
                var argument = arguments[argumentIndex];
                if (nextArgumentIsOptionValue)
                {
                    nextArgumentIsOptionValue = false;
                    normalized?.Add(new NormalizedGrepArgument(argument, string.Empty));
                    continue;
                }

                if (!parseOptions)
                {
                    positionalPattern ??= argument;
                    normalized?.Add(new NormalizedGrepArgument(argument, string.Empty));
                    continue;
                }

                if (argument.Bytes.Span.SequenceEqual("--"u8))
                {
                    parseOptions = false;
                    normalized?.Add(new NormalizedGrepArgument(argument, string.Empty));
                    continue;
                }

                if (argument.Bytes.Length < 2 || argument.Bytes.Span[0] != '-')
                {
                    positionalPattern ??= argument;
                    normalized?.Add(new NormalizedGrepArgument(argument, string.Empty));
                    continue;
                }

                // Lokad.Cli recognizes known single-dash long names before short option groups.
                var nameOffset = argument.Bytes.Span[1] == '-' ? 2 : 1;
                var equalsIndex = argument.Bytes.Span.IndexOf((byte)'=');
                var nameEnd = equalsIndex < 0 ? argument.Bytes.Length : equalsIndex;
                var optionName = argument.Bytes.Span.Slice(nameOffset, nameEnd - nameOffset);
                var longOptionMetadata = optionName.IsEmpty ? null : FindLongOption(optionName, prefix: null);
                if (nameOffset == 2 || longOptionMetadata != null)
                {
                    if (!TryNormalizeLongOption(longOptionMetadata, equalsIndex < 0 ? null : equalsIndex + 1,
                            rebuild: false, ref argumentIndex))
                    {
                        error = Utf8Text.Encode(ErrorPatternLimit);
                        return false;
                    }
                    continue;
                }

                var rebuilt = default(ByteMemoryBuilder);
                var attachedSeparateValue = false;
                var precedingBooleanOptions = seenBooleanOptions;
                var precedingFilenameMode = filenameMode;
                var precedingListMode = listWithoutMatch;
                var precedingIgnoreCase = ignoreCase;
                for (var optionIndex = 1; optionIndex < argument.Bytes.Length; optionIndex++)
                {
                    // Duplicates removed anywhere in a group can form a long name. Match the
                    // retained prefix and remaining input without copying a possible pattern.
                    if (rebuilt != null && nameEnd > optionIndex
                        && FindLongOption(argument.Bytes.Span.Slice(optionIndex, nameEnd - optionIndex), rebuilt) is { } rebuiltMetadata)
                    {
                        // The prefix belongs to the long name, not to separate boolean flags.
                        seenBooleanOptions = precedingBooleanOptions;
                        filenameMode = precedingFilenameMode;
                        listWithoutMatch = precedingListMode;
                        ignoreCase = precedingIgnoreCase;
                        if (!TryNormalizeLongOption(rebuiltMetadata, equalsIndex < 0 ? null : equalsIndex + 1,
                                rebuild: true, ref argumentIndex))
                        {
                            error = Utf8Text.Encode(ErrorPatternLimit);
                            return false;
                        }
                        attachedSeparateValue = true;
                        break;
                    }

                    var option = argument.Bytes.Span[optionIndex];
                    // A digit run is a context option, even inside a group. Options taking
                    // a value consume the entire remaining suffix before the next iteration.
                    if (option is >= (byte)'0' and <= (byte)'9')
                    {
                        rebuilt ??= ByteMemoryBuilder.CreateUnaccounted(optionIndex).Append(argument.Bytes[..optionIndex]);
                        var start = optionIndex;
                        while (optionIndex + 1 < argument.Bytes.Length
                            && argument.Bytes.Span[optionIndex + 1] is >= (byte)'0' and <= (byte)'9')
                            optionIndex++;
                        StartNormalization(argumentIndex).Add(new NormalizedGrepArgument(
                            ShellValue.FromBytes(argument.Bytes[start..(optionIndex + 1)]), "--context="));
                        continue;
                    }
                    var optionMetadata = FindShortOption(option);
                    int? valueOffset = optionIndex + 1 < argument.Bytes.Length ? optionIndex + 1 : null;
                    if (!CheckInlinePatternOption(optionMetadata, argumentIndex, valueOffset))
                    {
                        error = Utf8Text.Encode(ErrorPatternLimit);
                        return false;
                    }
                    var booleanOption = optionMetadata?.BooleanOption ?? GrepBooleanOptions.None;
                    if (booleanOption != GrepBooleanOptions.None)
                    {
                        var isDuplicate = RecordBooleanOption(booleanOption);
                        if (isDuplicate)
                        {
                            // Only the flag prefix is needed until an attached value is validated.
                            rebuilt ??= ByteMemoryBuilder.CreateUnaccounted(optionIndex).Append(argument.Bytes[..optionIndex]);
                            continue;
                        }
                    }

                    if (optionMetadata is { TakesValue: true } && optionIndex + 1 < argument.Bytes.Length)
                    {
                        var prefix = rebuilt?.ToMemory() ?? argument.Bytes[..optionIndex];
                        // GNU short options consume the whole suffix, including a leading '='.
                        if (prefix.Length > 1 || argument.Bytes.Span[optionIndex + 1] == '=')
                        {
                            var attachedValueArguments = StartNormalization(argumentIndex);
                            if (prefix.Length > 1)
                                attachedValueArguments.Add(new NormalizedGrepArgument(ShellValue.FromBytes(prefix), string.Empty));
                            attachedValueArguments.Add(
                                new NormalizedGrepArgument(ShellValue.FromBytes(argument.Bytes[(optionIndex + 1)..]),
                                    $"--{optionMetadata.Value.LongName}="));
                            attachedSeparateValue = true;
                            break;
                        }
                    }

                    if (optionMetadata is { TakesValue: true }
                        && optionIndex == argument.Bytes.Length - 1
                        && argumentIndex + 1 < arguments.Count
                        && IsOptionLikeValue(arguments[argumentIndex + 1]))
                    {
                        var attachedValueArguments = StartNormalization(argumentIndex);
                        var prefix = rebuilt?.ToMemory() ?? argument.Bytes[..optionIndex];
                        if (prefix.Length > 1)
                        {
                            attachedValueArguments.Add(new NormalizedGrepArgument(ShellValue.FromBytes(prefix), string.Empty));
                        }

                        attachedValueArguments.Add(
                            new NormalizedGrepArgument(arguments[++argumentIndex], $"--{optionMetadata.Value.LongName}="));
                        attachedSeparateValue = true;
                        break;
                    }

                    rebuilt?.Append(option);
                    if (optionMetadata is not { TakesValue: true })
                    {
                        continue;
                    }

                    if (optionIndex == argument.Bytes.Length - 1)
                    {
                        nextArgumentIsOptionValue = true;
                    }

                    if (rebuilt != null && optionIndex + 1 < argument.Bytes.Length)
                    {
                        rebuilt.Append(argument.Bytes[(optionIndex + 1)..]);
                    }

                    break;
                }

                if (attachedSeparateValue)
                {
                    continue;
                }

                if (rebuilt == null)
                {
                    normalized?.Add(new NormalizedGrepArgument(argument, string.Empty));
                    continue;
                }

                var rebuiltArguments = StartNormalization(argumentIndex);
                if (rebuilt.Length > 1)
                {
                    rebuiltArguments.Add(new NormalizedGrepArgument(ShellValue.FromBytes(rebuilt.ToMemory()), string.Empty));
                }
            }

            if (!hasExplicitPattern && positionalPattern is { } pattern
                && pattern.Bytes.Length > SearchPatternLoader.MaximumBytes)
            {
                error = Utf8Text.Encode(ErrorPatternLimit);
                return false;
            }

            if (normalized == null)
            {
                if (!invocation.TryGetTextArguments(out var textArguments, out error))
                    return false;
                result = new NormalizedGrepArguments(textArguments, filenameMode, listWithoutMatch, ignoreCase);
                return true;
            }

            var decoded = new List<string>(normalized.Count);
            foreach (var argument in normalized)
            {
                // Only source bytes consume the argv reservation. Synthetic option prefixes are
                // CLI normalization, not shell expansion, and must not cause a late budget failure.
                if (!invocation.TryDecodeArgument(argument.Value, out var text, out error))
                    return false;
                decoded.Add(argument.Prefix.Length == 0 ? text : argument.Prefix + text);
            }
            result = new NormalizedGrepArguments(decoded, filenameMode, listWithoutMatch, ignoreCase);
            error = ReadOnlyMemory<byte>.Empty;
            return true;

            bool RecordBooleanOption(GrepBooleanOptions option)
            {
                // In -HhH the final -H overrides -h even though it is a duplicate.
                if (option == GrepBooleanOptions.ShowFilename)
                    filenameMode = FilenameMode.Show;
                else if (option == GrepBooleanOptions.NoFilename)
                    filenameMode = FilenameMode.Hide;
                else if (option is GrepBooleanOptions.ListFilesOnly or GrepBooleanOptions.ListWithoutMatch)
                    listWithoutMatch = option == GrepBooleanOptions.ListWithoutMatch;
                else if (option is GrepBooleanOptions.IgnoreCase or GrepBooleanOptions.MatchCase)
                    ignoreCase = option == GrepBooleanOptions.IgnoreCase;

                var duplicate = (seenBooleanOptions & option) != 0;
                seenBooleanOptions |= option;
                // Retain switches that can supersede an intervening value option.
                return duplicate && option is not (GrepBooleanOptions.Recursive or GrepBooleanOptions.NoGroupSeparator
                    or GrepBooleanOptions.IgnoreBinary or GrepBooleanOptions.Text);
            }

            bool TryNormalizeLongOption(
                GrepOptionMetadata? metadata, int? valueOffset, bool rebuild, ref int argumentIndex)
            {
                if (!CheckInlinePatternOption(metadata, argumentIndex, valueOffset))
                    return false;
                if (valueOffset == null)
                {
                    var booleanOption = metadata?.BooleanOption ?? GrepBooleanOptions.None;
                    if (booleanOption != GrepBooleanOptions.None)
                    {
                        var isDuplicate = RecordBooleanOption(booleanOption);
                        if (isDuplicate)
                        {
                            StartNormalization(argumentIndex);
                            return true;
                        }
                    }
                }

                var argument = arguments[argumentIndex];
                var normalizedArgument = new NormalizedGrepArgument(argument, string.Empty);
                if (rebuild && metadata is { } knownMetadata)
                {
                    normalizedArgument = valueOffset is { } offset
                        ? new NormalizedGrepArgument(ShellValue.FromBytes(argument.Bytes[offset..]), $"--{knownMetadata.LongName}=")
                        : new NormalizedGrepArgument(ShellValue.Empty, $"--{knownMetadata.LongName}");
                }

                var hasSeparateValue = valueOffset == null && metadata is { TakesValue: true };
                if (hasSeparateValue
                    && metadata is { } valueMetadataWithName
                    && argumentIndex + 1 < arguments.Count
                    && IsOptionLikeValue(arguments[argumentIndex + 1]))
                {
                    var longOptionArguments = StartNormalization(argumentIndex);
                    var dashes = rebuild || argument.Bytes.Span[1] == '-' ? "--" : "-";
                    longOptionArguments.Add(new NormalizedGrepArgument(arguments[++argumentIndex],
                        $"{dashes}{valueMetadataWithName.LongName}="));
                    return true;
                }

                nextArgumentIsOptionValue = hasSeparateValue;
                if (rebuild)
                    StartNormalization(argumentIndex).Add(normalizedArgument);
                else
                    normalized?.Add(normalizedArgument);
                return true;
            }

            bool CheckInlinePatternOption(GrepOptionMetadata? metadata, int argumentIndex, int? valueOffset)
            {
                if (metadata is { ShortName: 'e' or 'f' })
                    hasExplicitPattern = true;
                if (metadata is not { ShortName: 'e' })
                    return true;

                var pattern = valueOffset is { } offset
                    ? arguments[argumentIndex].Bytes.Span[offset..]
                    : argumentIndex + 1 < arguments.Count ? arguments[argumentIndex + 1].Bytes.Span : default;
                if (pattern.Length > remainingBytes)
                    return false;
                remainingBytes -= pattern.Length;
                remainingPatterns -= 1 + pattern.Count((byte)'\n');
                return remainingPatterns >= 0;
            }

            List<NormalizedGrepArgument> StartNormalization(int currentArgumentIndex)
            {
                if (normalized != null)
                {
                    return normalized;
                }

                normalized = new List<NormalizedGrepArgument>(arguments.Count - 1);
                for (var previousIndex = 0; previousIndex < currentArgumentIndex; previousIndex++)
                {
                    normalized.Add(new NormalizedGrepArgument(arguments[previousIndex], string.Empty));
                }

                return normalized;
            }

            static GrepOptionMetadata? FindLongOption(ReadOnlySpan<byte> optionName, ByteMemoryBuilder? prefix)
            {
                var prefixLength = prefix == null ? 0 : prefix.Length - 1;
                for (var index = 0; index < OptionMetadata.Length; index++)
                {
                    var longName = OptionMetadata[index].LongName.AsSpan();
                    if (longName.Length != prefixLength + optionName.Length
                        || !System.Text.Ascii.Equals(optionName, longName[prefixLength..]))
                    {
                        continue;
                    }

                    var prefixMatches = true;
                    if (prefix != null)
                    {
                        for (var prefixIndex = 0; prefixIndex < prefixLength; prefixIndex++)
                        {
                            if (prefix.ToMemory().Span[prefixIndex + 1] == longName[prefixIndex])
                                continue;
                            prefixMatches = false;
                            break;
                        }
                    }

                    if (prefixMatches)
                        return OptionMetadata[index];
                }

                return null;
            }

            static GrepOptionMetadata? FindShortOption(byte option)
            {
                for (var index = 0; index < OptionMetadata.Length; index++)
                {
                    if (OptionMetadata[index].ShortName == option)
                    {
                        return OptionMetadata[index];
                    }
                }

                return null;
            }

            static bool IsOptionLikeValue(ShellValue argument) => argument.Bytes.Length > 1 && argument.Bytes.Span[0] == '-';
        }

        static bool ExceedsPatternLimit(ReadOnlySpan<char> pattern) =>
            pattern.Length > SearchPatternLoader.MaximumBytes
            || System.Text.Encoding.UTF8.GetByteCount(pattern) > SearchPatternLoader.MaximumBytes;
    }

    /// <summary>
    /// Executes the grep tool using the provided host.
    /// </summary>
    /// <remarks>
    /// Stdout failure or downstream closure stops further reads, writes and traversal.
    /// Write failures return status 2; normal closure preserves earlier input errors.
    /// Opened inputs are closed even after failure or cancellation; stdin remains borrowed.
    /// Full-file searches overlap at most four small snapshot opens; matching and diagnostics
    /// remain ordered. Missing listing captures are resolved in bounded batches; available captures
    /// enter the load window directly. Early-match modes, large inputs and unknown sizes stay sequential.
    /// </remarks>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        if (_args.Help)
        {
            return (await host.WriteAsync(_stdOut, HelpMessage, cancellationToken).ConfigureAwait(false)).IsError ? 2 : 0;
        }

        using var patternMemory = host.MemoryBudget.CreateScope();
        FileTraversal traversal;
        (PatternSet PatternSet, int ExitCode) patternSetLoad;
        try
        {
            var rules = await LoadFiltersAsync(host, diagnostics, patternMemory, cancellationToken).ConfigureAwait(false);
            if (rules is null)
                return 2;
            traversal = new FileTraversal(rules, _args.ExcludeDirs, _directories) { SkipDevices = _args.Devices == "skip" };
            patternSetLoad = await LoadPatternSetAsync().ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException)
        {
            patternMemory.Dispose();
            return await ReportMemoryRefusalAsync().ConfigureAwait(false);
        }
        if (patternSetLoad.ExitCode != 0)
        {
            return patternSetLoad.ExitCode;
        }

        using var patternSet = patternSetLoad.PatternSet;
        if (_maxMatches == 0 && !_args.ListWithoutMatch)
        {
            return 1;
        }

        var anyMatch = false;
        var previousGroup = false;
        var anyError = false;
        var output = DescriptorWriteResult.Open;
        var includeFilename = _args.ShowFilename;
        var pendingFiles = new Queue<(int Index, ResolvedPath Path)>();
        var nextFile = 0;
        var canReadAhead = !_args.Quiet && !_args.ListFilesOnly && _maxMatches == null;
        using var captureMemory = new MemoryCapacity(host.MemoryBudget, 0);
        var pending = new FileReadAhead<FileOpenResult>(
            OpenAheadAsync, DiscardOpenAsync, static _ => { }, static _ => { }, cancellationToken);
        var captures = new FileSnapshotBatch(FileSnapshotRequest.Capture, TryResolveAsync, QueueCapturedFilesAsync, captureMemory, cancellationToken);
        try
        {
            await using var pendingLifetime = pending;
            if (_paths.Count == 0)
                await SearchStandardInputAsync().ConfigureAwait(false);
            foreach (var path in _paths)
            {
                if (path.Display.Span.SequenceEqual("-"u8))
                {
                    if (!await FlushFilesAsync().ConfigureAwait(false))
                        break;
                    await SearchStandardInputAsync().ConfigureAwait(false);
                }
                else if (!await traversal.TraverseAsync(host, path, DiscoverFileAsync, ReportTraversalErrorAsync,
                            ReportLoopAsync, FlushFilesAsync, cancellationToken).ConfigureAwait(false)
                         || !await captures.FlushAsync().ConfigureAwait(false))
                    break;
                if (!output.CanAcceptMore || _args.Quiet && anyMatch)
                    break;
            }
            await FlushFilesAsync().ConfigureAwait(false);
            if (!output.CanAcceptMore)
                return output.IsError || anyError ? 2 : 0;

            async Task SearchStandardInputAsync() =>
                Accept(await SearchDescriptorAsync(host, diagnostics, _standardInputName, _stdIn, null,
                    includeFilename, patternSet, previousGroup, cancellationToken).ConfigureAwait(false));
        }
        catch (MemoryBudgetExceededException)
        {
            return await ReportMemoryRefusalAsync().ConfigureAwait(false);
        }
        catch (UnixSearchRegexException ex)
        {
            var matcher = _args.UsePerlRegex ? "Perl regular expression" : "regular expression";
            await diagnostics.WriteAsync(Utf8Text.Encode($"grep: {matcher} matching failed: {ex.Message}\n"),
                    cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }
        if (anyError)
            return 2;

        return anyMatch ? 0 : 1;

        async Task<int> ReportMemoryRefusalAsync()
        {
            await diagnostics.WriteAsync("grep: shared memory budget exhausted\n"u8.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }

        async Task<(PatternSet PatternSet, int ExitCode)> LoadPatternSetAsync()
        {
            var loader = new SearchPatternLoader(patternMemory);
            try
            {
                if (await loader.LoadAsync(host, _stdIn, _inlinePatterns, _patternFiles, splitInline: true, cancellationToken)
                        .ConfigureAwait(false) is { } failure)
                {
                    await ReportReadErrorAsync(diagnostics, failure.Path.Display, failure.Error, cancellationToken)
                        .ConfigureAwait(false);
                    return (PatternSet.Empty, 2);
                }
            }
            catch (SearchPatternLoader.LimitExceededException)
            {
                await diagnostics.WriteAsync(Utf8Text.Encode(ErrorPatternLimit), cancellationToken).ConfigureAwait(false);
                return (PatternSet.Empty, 2);
            }

            var patternSetBuild = PatternSet.Build(loader.ReserveCompilation(), _args, _options.SearchRegexEngine,
                patternMemory, cancellationToken);
            if (!patternSetBuild.Success)
            {
                await diagnostics.WriteAsync(patternSetBuild.Error, cancellationToken).ConfigureAwait(false);
                return (PatternSet.Empty, 2);
            }

            return (patternSetBuild.PatternSet, 0);
        }

        // Opens overlap, but grep still streams the selected descriptor. In particular, a late
        // read error is not observed before output has reached that part of the input.
        async Task<FileOpenResult> OpenAheadAsync(FileSnapshot snapshot, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await host.OpenReadAsync(snapshot, FileReadOpenMode.Immediate, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
            {
                return FileOpenResult.Failed(OperationError.FromException(exception));
            }
        }

        async Task DiscardOpenAsync(FileOpenResult opened)
        {
            if (opened.FileDescriptor is { } descriptor)
            {
                var close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                if (close.Exception is { SourceException: MemoryBudgetExceededException } refusal)
                    refusal.Throw();
            }
        }

        async Task<bool> DiscoverFileAsync(ResolvedPath path, FileSnapshotResult? captured)
        {
            // Early-match modes keep their streaming acquisition behavior. Binary-extension skips
            // never resolve or open their content merely to fill a speculative slot.
            if (!canReadAhead || captured is { IsFifo: true } || _args.IgnoreBinary && _options.IsSearchBinary(path.Absolute.Path))
            {
                if (!await FlushFilesAsync().ConfigureAwait(false))
                    return false;
                Accept(await SearchFileAsync(path, captured, prepared: null, allowFifo: captured is { IsFifo: true })
                    .ConfigureAwait(false));
                return output.CanAcceptMore && !(_args.Quiet && anyMatch);
            }
            if (!captures.HasPendingFiles)
            {
                // Available captures can fill the load window immediately. Finish their output
                // before attempting a later missing capture, whose lookup could fail or block.
                if (captured is not null)
                    return await QueueFileAsync(path, captured).ConfigureAwait(false);
                if (!await DrainAsync().ConfigureAwait(false))
                    return false;
            }
            return await captures.AddAsync(path, captured).ConfigureAwait(false);
        }

        async Task<IReadOnlyList<FilePathResolutionResult>?> TryResolveAsync(IReadOnlyList<FilePathLookup> paths)
        {
            try
            {
                return await host.ResolvePathsAsync(paths, FilePathInfoRequest.KindOnly,
                    FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A thrown batch failure has no operand attribution. Fall back to the ordinary
                // per-file open helper so failures retain their diagnostics and siblings are searched.
                if (paths.Count > 1)
                    return null;
                var error = OperationError.FromException(exception);
                return [FilePathResolutionResult.Failure(error) with { File = FileSnapshotResult.Failure(error) }];
            }
        }

        async Task<bool> QueueCapturedFilesAsync(List<DiscoveredFile> files)
        {
            foreach (var file in files)
                if (!await QueueFileAsync(file.Path, file.Resolution).ConfigureAwait(false))
                    return false;
            return await DrainAsync().ConfigureAwait(false);
        }

        async Task<bool> FlushFilesAsync() =>
            await captures.FlushAsync().ConfigureAwait(false) && await DrainAsync().ConfigureAwait(false);

        async Task<bool> QueueFileAsync(ResolvedPath path, FileSnapshotResult? captured)
        {
            if (canReadAhead && captured?.Snapshot is { } snapshot && FileReadAhead<FileOpenResult>.CanLoad(snapshot))
            {
                var index = nextFile++;
                pending.Add(index, snapshot);
                pendingFiles.Enqueue((index, path));
                return pending.Count < FileReadAhead<FileOpenResult>.MaximumFiles
                    || await ConsumeFirstAsync().ConfigureAwait(false);
            }
            if (!await DrainAsync().ConfigureAwait(false))
                return false;
            Accept(await SearchFileAsync(path, captured, prepared: null, allowFifo: false).ConfigureAwait(false));
            return output.CanAcceptMore;
        }

        async Task<bool> ConsumeFirstAsync()
        {
            var (index, path) = pendingFiles.Dequeue();
            if (!pending.TryGetValue(index, out var load))
                throw new InvalidOperationException("The pending file has no scheduled open.");
            var opened = await load.ConfigureAwait(false);
            // SearchFileAsync assumes cleanup ownership before reading or writing.
            pending.Release(index);
            Accept(await SearchFileAsync(path, captured: null, opened, allowFifo: false).ConfigureAwait(false));
            return output.CanAcceptMore;
        }

        async Task<bool> DrainAsync()
        {
            while (output.CanAcceptMore && pendingFiles.Count > 0)
                await ConsumeFirstAsync().ConfigureAwait(false);
            return output.CanAcceptMore;
        }

        async Task<bool> ReportLoopAsync(ResolvedPath path)
        {
            await ReportFileErrorAsync(diagnostics,
                Utf8Text.Encode($"grep: {Utf8Text.Decode(path.Display)}: warning: recursive directory loop\n"), cancellationToken)
                .ConfigureAwait(false);
            if (!diagnostics.CanWriteTo(_stdOut))
                output = diagnostics.Result;
            return output.CanAcceptMore;
        }

        async Task<bool> ReportTraversalErrorAsync(ResolvedPath path, OperationError error)
        {
            if (!await FlushFilesAsync().ConfigureAwait(false))
                return false;
            anyError = true;
            await ReportFileErrorAsync(diagnostics,
                Utf8Text.Encode($"grep: {Utf8Text.Decode(path.Display)}: {error.Message}"), cancellationToken).ConfigureAwait(false);
            if (!diagnostics.CanWriteTo(_stdOut))
                output = diagnostics.Result;
            return output.CanAcceptMore;
        }

        void Accept(SearchResult result)
        {
            anyMatch |= result.Matched;
            previousGroup |= result.EmittedGroup;
            // Quiet success supersedes earlier operands. A host failure returned with
            // this match (including a failed read carrying bytes) still belongs to it.
            anyError = result.HadError || anyError && !(_args.Quiet && result.Matched);
            output = result.Output;
        }

        async Task<SearchResult> SearchFileAsync(
            ResolvedPath filePath, FileSnapshotResult? captured, FileOpenResult? prepared, bool allowFifo)
        {
            var displayPath = filePath.Display;
            var showName = includeFilename || _args.Recursive && !_args.NoFilename
                && _paths.Count == 1 && filePath.Lookup.Path != _paths[0].Lookup.Path;
            if (_args.IgnoreBinary && _options.IsSearchBinary(filePath.Absolute.Path))
            {
                if (_args.ListWithoutMatch)
                    return new SearchResult(false, false,
                        await host.WriteAsync(_stdOut, FormatFileName(displayPath), cancellationToken).ConfigureAwait(false));
                if (_args.CountOnly && !_args.ListFilesOnly && !_args.Quiet)
                {
                    var output = await host.WriteAsync(
                            _stdOut,
                            FormatCountLine(displayPath, 0, showName),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return new SearchResult(false, false, output);
                }

                return SearchResult.None;
            }

            var opened = prepared ?? await host.OpenInputAsync(filePath.Lookup, captured, allowFifo, cancellationToken)
                .ConfigureAwait(false);
            if (opened.FileDescriptor is not { } openedDescriptor)
            {
                await ReportFileErrorAsync(
                        diagnostics,
                        ShellToolErrors.FormatPathError("grep", displayPath, opened.Error),
                        cancellationToken)
                    .ConfigureAwait(false);
                return new SearchResult(false, true, diagnostics.CanWriteTo(_stdOut)
                    ? DescriptorWriteResult.Open : diagnostics.Result);
            }

            var failed = false;
            SearchResult result;
            try
            {
                result = await SearchDescriptorAsync(
                        host,
                        diagnostics,
                        displayPath,
                        openedDescriptor,
                        opened.ReadSize,
                        showName,
                        patternSet,
                        previousGroup,
                        cancellationToken)
                    .ConfigureAwait(false);
                failed = result.HadError || result.Output.IsError;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                var close = await ShellDescriptorCleanup.CloseAsync(host, openedDescriptor, earlierException: null)
                    .ConfigureAwait(false);
                if (!failed && (!anyError || _args.Quiet))
                {
                    close.Exception?.Throw();
                    if (close.Error is { } error)
                    {
                        failed = true;
                        await ReportReadErrorAsync(diagnostics, displayPath, error, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            return result with { HadError = failed, Output = diagnostics.CanWriteTo(_stdOut) ? result.Output : diagnostics.Result };
        }
    }

    private async Task<SearchResult> SearchDescriptorAsync(
        IShellHost host,
        ShellDiagnosticWriter diagnostics,
        ReadOnlyMemory<byte> name,
        FileDescriptor descriptor,
        long? size,
        bool includeFilename,
        PatternSet patternSet,
        bool previousGroup,
        CancellationToken cancellationToken)
    {
        // Unknown-length streams need room for any nonnegative Int64 line number or offset.
        var numberWidth = 0;
        if (_args.InitialTab && (_args.ShowLineNumbers || _args.ByteOffset))
        {
            var limit = size ?? long.MaxValue;
            do
            {
                numberWidth++;
                limit /= 10;
            } while (limit > 0);
        }
        var beforeContext = _args.BeforeContext ?? 0;
        var afterContext = _args.AfterContext ?? 0;
        var useContext = _args.BeforeContext.HasValue || _args.AfterContext.HasValue;
        var emitContextLines = useContext
            && !_args.OnlyMatching
            && !_args.CountOnly
            && !_args.ListFilesOnly
            && !_args.Quiet;
        Queue<BufferedLine>? beforeLines = beforeContext > 0 && emitContextLines
            ? new Queue<BufferedLine>()
            : null;
        var contextQueueCapacity = 0;
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var contextPayloadBytes = 0L;
        var contextReadBytes = 0L;
        var emitOnlyMatches = _args.OnlyMatching
            && !_args.InvertMatch
            && !_args.CountOnly
            && !_args.ListFilesOnly
            && !_args.Quiet;
        var highlight = _args.HighlightLines;
        var afterRemaining = 0;
        long lastOutputLine = 0;
        var hasOutputGroup = false;
        var onlyMatchContextEnd = 0L;
        var hasOnlyMatchContextGroup = false;
        var progress = new SearchProgress(0, 0, 0);
        var binaryMatch = false;
        using var onlyMatchOutput = new ByteMemoryBuilder(0, host.MemoryBudget);
        using var formattedOutput = new ByteMemoryBuilder(0, host.MemoryBudget);
        var outputResult = DescriptorWriteResult.Open;
        using var reader = new DelimitedRecordReader(
            host, descriptor, _recordEnd.Span[0], DelimitedRecordStorage.Reusable,
            ReserveContextReadMemory, keepBorrow: true, cancellationToken)
        {
            BorrowBeforeAllocating = true,
            SplitAtNul = !_args.Text && !_args.NullData
        };

        // In the UTF-8 locale grep checks the bytes it would print, not unmatched
        // records or bytes outside a selected -o span.
        bool Printable(ReadOnlyMemory<byte> bytes)
        {
            if (_args.Text || System.Text.Unicode.Utf8.IsValid(bytes.Span))
                return true;
            binaryMatch |= !_args.IgnoreBinary;
            return false;
        }

        async ValueTask<bool> TryWriteAsync(ReadOnlyMemory<byte> output)
        {
            // Output may alias the input. Commit the processed prefix before awaiting a write.
            reader.ReleaseBorrow();
            outputResult = await host.WriteAsync(_stdOut, output, cancellationToken).ConfigureAwait(false);
            return outputResult.CanAcceptMore;
        }

        // Keep stdin, streams and limited searches immediate. On sized inputs publish the
        // first line immediately, then coalesce only within the current read window.
        var batchLines = size.HasValue && descriptor != _stdOut && !_args.LineBuffered && !_maxMatches.HasValue;
        var wroteLine = false;
        var pendingBytes = 0;

        ValueTask<bool> FlushLinesAsync()
        {
            if (pendingBytes == 0)
                return new ValueTask<bool>(true);

            var output = formattedOutput.ToMemory()[..pendingBytes];
            pendingBytes = 0;
            formattedOutput.Truncate(0);
            return TryWriteAsync(output);
        }

        ValueTask<bool> WriteLineAsync(LineInfo line, byte separator)
        {
            AppendPrefix(formattedOutput, name, includeFilename, line.LineNumber, line.ByteOffset, separator, numberWidth);
            formattedOutput.Append(line.Content).Append(_recordEnd);
            pendingBytes = formattedOutput.Length;
            if (batchLines && wroteLine && pendingBytes < OutputBatchBytes)
                return new ValueTask<bool>(true);

            wroteLine = true;
            return FlushLinesAsync();
        }

        void CheckContextMemory(long additionalBytes)
        {
            var retainedBytes = contextPayloadBytes
                + (long)contextQueueCapacity * ContextQueueSlotBytes + ContextQueueOverhead;
            memory.Resize(checked(retainedBytes + contextReadBytes + additionalBytes));
        }

        void ReserveContextReadMemory(long bytes)
        {
            CheckContextMemory(bytes);
            contextReadBytes += bytes;
        }

        void RetainContextLine(Queue<BufferedLine> lines, ReadOnlyMemory<byte> content)
        {
            // The current match has already consumed its full before-context window.
            byte[]? reuse = null;
            if (lines.Count == beforeContext)
            {
                reuse = lines.Dequeue().Content;
                contextPayloadBytes -= reuse.Length + ContextArrayOverhead;
            }

            if (lines.Count == contextQueueCapacity)
            {
                var capacity = contextQueueCapacity == 0
                    ? InitialContextLineCapacity
                    : contextQueueCapacity * ContextCapacityGrowthFactor;
                // Both queue arrays coexist during growth. Keep charging capacity after eviction.
                CheckContextMemory((long)capacity * ContextQueueSlotBytes + ContextArrayOverhead);
                contextQueueCapacity = lines.EnsureCapacity(capacity);
            }

            var payloadBytes = (long)content.Length + ContextArrayOverhead;
            CheckContextMemory(payloadBytes);
            // Exact copies cannot pin a host batch or be overwritten by the reusable reader.
            lines.Enqueue(new BufferedLine(progress.LineNumber, progress.ByteOffset, ContextBuffer.Copy(content.Span, reuse)));
            contextPayloadBytes += payloadBytes;
        }

        async Task<bool> WriteContextLineAsync(LineInfo line, bool isMatch)
        {
            if (!Printable(line.Content))
                return true;
            // Offsets and line numbers reset for each input. A previous group
            // survives empty and nonmatching files until a line is emitted.
            var separate = hasOutputGroup ? line.LineNumber > lastOutputLine + 1 : previousGroup;
            if (!_contextGroupSeparator.IsEmpty && separate)
            {
                if (batchLines && wroteLine)
                    formattedOutput.Append(_contextGroupSeparator);
                else if (!await TryWriteAsync(_contextGroupSeparator).ConfigureAwait(false))
                    return false;
            }

            if (!await WriteLineAsync(line, isMatch ? (byte)':' : (byte)'-').ConfigureAwait(false))
                return false;
            lastOutputLine = line.LineNumber;
            hasOutputGroup = true;
            return true;
        }

        async Task<bool> WriteOnlyMatchesAsync(
            PatternSet.OnlyMatchCursor cursor,
            ReadOnlyMemory<byte> line,
            bool separateContextGroup)
        {
            // Reserve room for two Int64 fields and separators when sizing a batch.
            var prefixBound = (includeFilename ? name.Length + 1 : 0)
                + (_args.ShowLineNumbers ? 20 : 0) + (_args.ByteOffset ? 20 : 0);
            if (_args.InitialTab && prefixBound != 0)
                prefixBound++;
            if (_args.ForceColor)
                prefixBound += MaxColorOverhead;
            var wroteMatch = false;

            while (cursor.TryGetNext(out var onlyMatch))
            {
                if (!Printable(onlyMatch))
                    continue;
                var matchOffset = progress.ByteOffset;
                if (_args.ByteOffset)
                {
                    if (!line.Span.Overlaps(onlyMatch.Span, out var start)
                        || start < 0 || start > line.Length - onlyMatch.Length)
                        throw new UnixSearchRegexException("grep -bo requires matches sliced from the input record");
                    matchOffset += start;
                }
                if (!wroteMatch && separateContextGroup && !_contextGroupSeparator.IsEmpty)
                {
                    if (onlyMatchOutput is { Length: > 0 } pendingOutput)
                    {
                        if (!await TryWriteAsync(pendingOutput.ToMemory()).ConfigureAwait(false))
                            return false;
                        pendingOutput.Truncate(0);
                    }

                    if (!await TryWriteAsync(_contextGroupSeparator).ConfigureAwait(false))
                        return false;
                }

                wroteMatch = true;
                var outputLength = (long)prefixBound + onlyMatch.Length + 1;
                if (outputLength >= OutputBatchBytes)
                {
                    if (onlyMatchOutput is { Length: > 0 } pendingOutput)
                    {
                        if (!await TryWriteAsync(pendingOutput.ToMemory()).ConfigureAwait(false))
                            return false;
                        pendingOutput.Truncate(0);
                    }

                    if (prefixBound > 0)
                    {
                        AppendPrefix(onlyMatchOutput, name, includeFilename, progress.LineNumber, matchOffset, (byte)':', numberWidth);
                        if (_args.ForceColor)
                            onlyMatchOutput.Append(MatchStart);
                        if (!await TryWriteAsync(onlyMatchOutput.ToMemory()).ConfigureAwait(false))
                            return false;
                        onlyMatchOutput.Truncate(0);
                    }

                    if (!await TryWriteAsync(onlyMatch).ConfigureAwait(false)
                        || _args.ForceColor && !await TryWriteAsync(ColorEnd).ConfigureAwait(false)
                        || !await TryWriteAsync(_recordEnd).ConfigureAwait(false))
                        return false;
                    continue;
                }

                if (onlyMatchOutput.Length + outputLength > OutputBatchBytes)
                {
                    if (!await TryWriteAsync(onlyMatchOutput.ToMemory()).ConfigureAwait(false))
                        return false;
                    onlyMatchOutput.Truncate(0);
                }

                AppendPrefix(onlyMatchOutput, name, includeFilename, progress.LineNumber, matchOffset, (byte)':', numberWidth);
                AppendMatch(onlyMatchOutput, onlyMatch);
                onlyMatchOutput.Append(_recordEnd);
                if (_args.LineBuffered || onlyMatchOutput.Length >= OutputBatchBytes)
                {
                    if (!await TryWriteAsync(onlyMatchOutput.ToMemory()).ConfigureAwait(false))
                        return false;
                    onlyMatchOutput.Truncate(0);
                }
            }

            if (onlyMatchOutput is { Length: > 0 } completedOutput)
            {
                if (!await TryWriteAsync(completedOutput.ToMemory()).ConfigureAwait(false))
                    return false;
                completedOutput.Truncate(0);
            }

            return wroteMatch;
        }

        async Task<bool> ProcessLineAsync(ReadOnlyMemory<byte> line)
        {
            using PatternSet.OnlyMatchCursor? onlyMatchCursor = emitOnlyMatches || highlight
                ? new PatternSet.OnlyMatchCursor(patternSet, line, cancellationToken)
                : null;
            var matched = onlyMatchCursor?.IsMatch ?? patternSet.IsMatch(line, cancellationToken);
            var isMatch = _args.InvertMatch ? !matched : matched;
            // Color before retaining inverted context. The same cursor both
            // selected this line and supplies every nonempty span in it.
            if (highlight && matched && onlyMatchCursor is { } matches && !reader.HasNul)
                line = Highlight(line, matches, onlyMatchOutput, cancellationToken);

            if (isMatch && progress.TrySelect(_maxMatches))
            {
                if (_args.Quiet)
                {
                    return true;
                }
                else if (_args.ListFilesOnly)
                {
                    if (!_args.ListWithoutMatch)
                        await TryWriteAsync(FormatFileName(name)).ConfigureAwait(false);

                    return true;
                }
                else if (!_args.CountOnly && reader.HasNul)
                {
                    binaryMatch = true;
                    return true;
                }
                else if (emitContextLines)
                {
                    if (beforeLines is { } bufferedLines)
                    {
                        foreach (var beforeLine in bufferedLines)
                        {
                            if (beforeLine.LineNumber > lastOutputLine)
                            {
                                if (!await WriteContextLineAsync(beforeLine.Line, isMatch: false).ConfigureAwait(false))
                                    return true;
                            }
                        }

                        bufferedLines.Clear();
                        contextPayloadBytes = 0;
                    }

                    if (!await WriteContextLineAsync(new LineInfo(progress.LineNumber, progress.ByteOffset, line), isMatch: true).ConfigureAwait(false))
                        return true;
                    afterRemaining = afterContext;
                }
                else if (emitOnlyMatches && onlyMatchCursor is { } populatedOnlyMatchCursor)
                {
                    var contextStart = Math.Max(1L, progress.LineNumber - (long)beforeContext);
                    var separatesContextGroup = useContext
                        && (hasOnlyMatchContextGroup ? contextStart > onlyMatchContextEnd + 1 : previousGroup);
                    if (await WriteOnlyMatchesAsync(populatedOnlyMatchCursor, line, separatesContextGroup)
                        .ConfigureAwait(false))
                    {
                        hasOnlyMatchContextGroup = true;
                        onlyMatchContextEnd = Math.Max(
                            onlyMatchContextEnd,
                            progress.LineNumber + (long)afterContext);
                    }
                }
                else if (!_args.CountOnly && !_args.OnlyMatching && Printable(line))
                {
                    await WriteLineAsync(new LineInfo(progress.LineNumber, progress.ByteOffset, line), (byte)':')
                        .ConfigureAwait(false);
                }
            }
            else if (afterRemaining > 0 && !_args.CountOnly && !_args.ListFilesOnly && !_args.OnlyMatching)
            {
                if (!await WriteContextLineAsync(new LineInfo(progress.LineNumber, progress.ByteOffset, line), isMatch: false).ConfigureAwait(false))
                    return true;
                afterRemaining--;
            }

            if (!outputResult.CanAcceptMore)
                return true;

            if (progress.LineNumber > lastOutputLine && beforeLines is { } bufferedLinesForNextMatch)
            {
                RetainContextLine(bufferedLinesForNextMatch, line);
            }

            return progress.AtLimit(_maxMatches) && afterRemaining == 0;
        }

        var counting = _args.CountOnly && !_args.ListFilesOnly && !_args.Quiet;
        var literal = !_args.InvertMatch && beforeContext <= 32 ? patternSet.Literal : default;
        try
        {
            while (_maxMatches != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!literal.IsEmpty && afterRemaining == 0)
                {
                    // Skip only complete nonmatching records. Keep the requested context before
                    // the first possible hit, including a hit spanning the next window.
                    var bytes = reader.BufferedBytes.Span;
                    var hit = bytes.IndexOf(literal.Span);
                    var end = hit < 0 ? bytes.Length : hit;
                    for (var i = 0; i <= beforeContext && end >= 0; i++)
                        end = bytes[..end].LastIndexOf(_recordEnd.Span[0]);
                    if (end >= 0)
                    {
                        progress.Advance(bytes[..(end + 1)].Count(_recordEnd.Span[0]), end + 1);
                        reader.SkipBufferedRecords(end + 1);
                    }
                }
                else if (counting && !_maxMatches.HasValue && !_args.IgnoreBinary)
                {
                    // A count retains no subjects. Match complete records directly in the
                    // current borrow, leaving split records and terminal errors to the reader.
                    var batch = reader.BufferedBytes;
                    var consumed = 0;
                    var lines = 0;
                    if (patternSet.Counter is { } counter && !batch.IsEmpty)
                    {
                        var terminator = _recordEnd.Span[0];
                        var complete = batch.Span[..(batch.Span.LastIndexOf(terminator) + 1)];
                        if (!complete.IsEmpty &&
                            counter.TryCountMatchingRecords(complete, terminator, cancellationToken, out var matches))
                        {
                            consumed = complete.Length;
                            lines = complete.Count(terminator);
                            if ((uint)matches > (uint)lines)
                                throw new UnixSearchRegexException("invalid matching record count");
                            progress.AddMatches(_args.InvertMatch ? lines - matches : matches);
                        }
                    }
                    try
                    {
                        while (consumed < batch.Length)
                        {
                            var end = batch.Span[consumed..].IndexOf(_recordEnd.Span[0]);
                            if (end < 0)
                                break;
                            cancellationToken.ThrowIfCancellationRequested();
                            var subject = batch.Slice(consumed, end);
                            consumed += end + 1;
                            lines++;
                            if (patternSet.IsMatch(subject, cancellationToken) != _args.InvertMatch)
                                progress.TrySelect(null);
                        }
                    }
                    finally
                    {
                        // A provider error still consumes its subject on a shared descriptor.
                        if (consumed > 0)
                            reader.SkipBufferedRecords(consumed);
                    }
                    progress.Advance(lines, consumed);
                }
                if (!reader.TryReadBufferedRecord(out var record))
                {
                    if (pendingBytes != 0 && !await FlushLinesAsync().ConfigureAwait(false))
                        break;
                    if (await reader.ReadNextAsync().ConfigureAwait(false) is not { } next) break;
                    record = next;
                }
                if (_args.IgnoreBinary && reader.HasNul)
                    break;
                if (counting)
                {
                    if (patternSet.IsMatch(record.Content, cancellationToken) != _args.InvertMatch)
                        progress.TrySelect(_maxMatches);
                    if (progress.AtLimit(_maxMatches)) break;
                }
                else if (await ProcessLineAsync(record.Content).ConfigureAwait(false))
                    break;

                progress.Advance(record);

                // Refund completed reads, allowing overlap with the previous record's backing
                // array while assembling the next one. Split records grow geometrically.
                contextReadBytes = DelimitedRecordReader.RawReadBufferSize + ContextArrayOverhead
                    + (long)record.Content.Length * ContextCapacityGrowthFactor + ContextArrayOverhead;
            }
        }
        catch (Exception error) when (error is MemoryBudgetExceededException or UnixSearchRegexException)
        {
            // A formatting failure can leave a partial line after the last complete one.
            await FlushLinesAsync().ConfigureAwait(false);
            throw;
        }
        await FlushLinesAsync().ConfigureAwait(false);

        if (outputResult.CanAcceptMore && _args.ListWithoutMatch && progress.MatchCount == 0 && !reader.ReadFailure.IsError)
            await TryWriteAsync(FormatFileName(name)).ConfigureAwait(false);

        if (outputResult.CanAcceptMore && _args.CountOnly && !_args.ListFilesOnly && !_args.Quiet)
        {
            await TryWriteAsync(FormatCountLine(name, progress.MatchCount, includeFilename)).ConfigureAwait(false);
        }

        if (binaryMatch && outputResult.CanAcceptMore)
        {
            reader.ReleaseBorrow();
            var diagnostic = await diagnostics.WriteAsync(
                $"grep: {Utf8Text.Decode(name)}: binary file matches\n", cancellationToken).ConfigureAwait(false);
            if (diagnostic.IsError || _stdErr == _stdOut)
                outputResult = diagnostic;
        }
        var readFailure = reader.ReadFailure;
        if (readFailure.Error is { } readError && !outputResult.IsError
            && (_stdErr != _stdOut || outputResult.CanAcceptMore))
        {
            reader.ReleaseBorrow();
            var diagnostic = await ReportReadErrorAsync(diagnostics, name, readError, cancellationToken).ConfigureAwait(false);
            if (_stdErr == _stdOut)
                outputResult = diagnostic;
        }
        return new SearchResult(progress.MatchCount != 0, readFailure.IsError, outputResult)
        {
            EmittedGroup = hasOutputGroup || hasOnlyMatchContextGroup
        };
    }

    private ReadOnlyMemory<byte> FormatFileName(ReadOnlyMemory<byte> name)
    {
        var end = _args.NullAfterFilename ? (byte)0 : (byte)'\n';
        return _args.ForceColor ? ColoredFileName(name, end) : ByteLines.AppendTerminator(name, end);
    }

    private void AppendPrefix(ByteMemoryBuilder output, ReadOnlyMemory<byte> fileName,
        bool includeFilename, long lineNumber, long byteOffset, byte separator, int numberWidth)
    {
        if (includeFilename)
        {
            if (_args.ForceColor)
                output.Append(FileStart);
            output.Append(fileName);
            if (_args.ForceColor)
                output.Append(ColorEnd);
            if (_args.NullAfterFilename)
                output.Append((byte)0);
            else
                AppendSeparator();
        }
        if (_args.ShowLineNumbers)
            AppendNumber(lineNumber);
        if (_args.ByteOffset)
            AppendNumber(byteOffset);
        if (_args.InitialTab && (includeFilename || _args.ShowLineNumbers || _args.ByteOffset))
            output.Append((byte)'\t');

        void AppendNumber(long value)
        {
            Span<byte> digits = stackalloc byte[20];
            var length = NumberFormatting.WritePaddedNumber(value, numberWidth, digits);
            if (_args.ForceColor)
                output.Append(NumberStart);
            output.Append(digits[..length]);
            if (_args.ForceColor)
                output.Append(ColorEnd);
            AppendSeparator();
        }

        void AppendSeparator()
        {
            if (_args.ForceColor)
                output.Append(SeparatorStart);
            output.Append(separator);
            if (_args.ForceColor)
                output.Append(ColorEnd);
        }
    }

    internal ReadOnlyMemory<byte> FormatCountLine(
        ReadOnlyMemory<byte> fileName,
        long count,
        bool includeFilename)
    {
        Span<byte> digits = stackalloc byte[20];
        var length = NumberFormatting.WritePaddedNumber(count, 0, digits);
        if (includeFilename && _args.ForceColor)
        {
            var name = ColoredFileName(fileName, _args.NullAfterFilename ? (byte)0 : (byte)':');
            return (byte[])[..name.Span, ..digits[..length], (byte)'\n'];
        }
        var prefixLength = includeFilename ? fileName.Length + 1 : 0;
        var buffer = new byte[prefixLength + length + 1];
        var offset = 0;
        if (includeFilename)
        {
            fileName.CopyTo(buffer.AsMemory(offset));
            offset += fileName.Length;
            buffer[offset++] = _args.NullAfterFilename ? (byte)0 : (byte)':';
        }

        digits[..length].CopyTo(buffer.AsSpan(offset));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Returns true when the invocation name refers to grep.
    /// </summary>
    private static bool IsGrepName(string name) => name is "grep" || name.EndsWith("/grep");

    private ValueTask<DescriptorWriteResult> ReportFileErrorAsync(
        ShellDiagnosticWriter diagnostics,
        ReadOnlyMemory<byte> error,
        CancellationToken cancellationToken) =>
        _args.SuppressMessages ? ValueTask.FromResult(DescriptorWriteResult.Open)
            : diagnostics.WriteAsync(error, cancellationToken);

    private ValueTask<DescriptorWriteResult> ReportReadErrorAsync(
        ShellDiagnosticWriter diagnostics, ReadOnlyMemory<byte> name, OperationError error, CancellationToken cancellationToken) =>
        ReportFileErrorAsync(diagnostics,
            ShellToolErrors.FormatPathError("grep", name, error),
            cancellationToken);

    /// <summary> Retains matches, input errors and the downstream output outcome of a search. </summary>
    private readonly record struct SearchResult(bool Matched, bool HadError, DescriptorWriteResult Output)
    {
        public static SearchResult None => new(false, false, DescriptorWriteResult.Open);
        public static SearchResult Error => new(false, true, DescriptorWriteResult.Open);
        public bool EmittedGroup { get; init; }
    }

    /// <summary>Position before a record and the number of records selected in this input.</summary>
    internal struct SearchProgress(long recordsRead, long bytesRead, long matches)
    {
        public long LineNumber { get; private set; } = recordsRead + 1;
        public long ByteOffset { get; private set; } = bytesRead;
        public long MatchCount { get; private set; } = matches;

        public readonly bool AtLimit(long? limit) => limit.HasValue && MatchCount >= limit.Value;

        public bool TrySelect(long? limit)
        {
            if (AtLimit(limit))
                return false;
            MatchCount++;
            return true;
        }

        public void AddMatches(int count) => MatchCount += count;

        public void Advance(int records, int bytes)
        {
            LineNumber += records;
            ByteOffset += bytes;
        }

        public void Advance(DelimitedRecord record)
        {
            LineNumber++;
            ByteOffset += (long)record.Content.Length + (record.HasTerminator ? 1 : 0);
        }
    }

    private readonly record struct BufferedLine(long LineNumber, long ByteOffset, byte[] Content)
    {
        public LineInfo Line => new(LineNumber, ByteOffset, Content);
    }

    private readonly record struct LineInfo(long LineNumber, long ByteOffset, ReadOnlyMemory<byte> Content);

    private readonly record struct NormalizedGrepArguments(
        IReadOnlyList<string> Arguments,
        FilenameMode FilenameMode,
        bool ListWithoutMatch,
        bool IgnoreCase);

    private readonly record struct NormalizedGrepArgument(ShellValue Value, string Prefix);

    private readonly record struct GrepOptionMetadata(
        char ShortName,
        string LongName,
        GrepBooleanOptions BooleanOption,
        bool TakesValue);

    private enum GrepBinaryMode
    {
        Default,
        Text,
        WithoutMatch
    }
}
