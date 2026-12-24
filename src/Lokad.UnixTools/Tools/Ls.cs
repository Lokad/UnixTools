using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Lists directory entries.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record LsArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Long format without owner.", Short = 'g', AllowRepeated = true)] public bool OmitOwner { get; init; }
    [Argument("Suppress group in long listings.", Short = 'G', Long = "no-group", AllowRepeated = true)]
    public bool NoGroup { get; init; }
    [Argument("Long format without group.", Short = 'o', AllowRepeated = true)] public bool OmitGroup { get; init; }
    [Argument("Include all entries in directory order.", Short = 'f', AllowRepeated = true)] public bool AllUnsorted { get; init; }
    [Argument("Long format.", Short = 'l', AllowRepeated = true)] public bool LongFormat { get; init; }
    [Argument("List directories themselves, not their contents.", Short = 'd', Long = "directory", AllowRepeated = true)] public bool DirectoryAsEntry { get; init; }
    [Argument("Include hidden entries.", Short = 'a', Long = "all", AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Include hidden entries, excluding '.' and '..'.", Short = 'A', Long = "almost-all", AllowRepeated = true)] public bool AlmostAll { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable", AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Use access time.", Short = 'u', AllowRepeated = true)] public bool AccessTime { get; init; }
    [Argument("Use status change time.", Short = 'c', AllowRepeated = true)] public bool ChangeTime { get; init; }
    [Argument("Use mtime, atime or ctime for display and time sorting.", Long = "time", ConsumeNextValueVerbatim = true)]
    public string? Time { get; init; }
    [Argument("Sort by selected time.", Short = 't', AllowRepeated = true)] public bool SortTime { get; init; }
    [Argument("Reverse sort.", Short = 'r', Long = "reverse", AllowRepeated = true)] public bool Reverse { get; init; }
    [Argument("Sort by size.", Short = 'S', AllowRepeated = true)] public bool SortSize { get; init; }
    [Argument("One entry per line unless in long format.", Short = '1', AllowRepeated = true)] public bool OnePerLine { get; init; }
    [Argument("Separate names with commas.", Short = 'm', AllowRepeated = true)] public bool Commas { get; init; }
    [Argument("List entries down columns.", Short = 'C', AllowRepeated = true)] public bool Columns { get; init; }
    [Argument("List entries across rows.", Short = 'x', AllowRepeated = true)] public bool Across { get; init; }
    [Argument("Use long, single-column, commas, vertical or horizontal output.", Long = "format", ConsumeNextValueVerbatim = true)] public string? Format { get; init; }
    [Argument("Output width in cells (default 80, zero for unlimited).", Short = 'w', Long = "width", ConsumeNextValueVerbatim = true)] public string? Width { get; init; }
    [Argument("Tab stops for column alignment (default 8, zero for spaces).", Short = 'T', Long = "tabsize", ConsumeNextValueVerbatim = true)] public string? TabSize { get; init; }
    [Argument("Use literal, escape, C, shell or locale quoting.", Long = "quoting-style", ConsumeNextValueVerbatim = true)] public string? QuotingStyle { get; init; }
    [Argument("Recursive listing.", Short = 'R', Long = "recursive", AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Escape nongraphic characters.", Short = 'b', Long = "escape", AllowRepeated = true)] public bool EscapeNames { get; init; }
    [Argument("Hide names ending in ~.", Short = 'B', Long = "ignore-backups", AllowRepeated = true)]
    public bool IgnoreBackups { get; init; }
    [Argument("Hide matching entries unless -a or -A is used.", Long = "hide", ConsumeNextValueVerbatim = true)]
    public string[] Hide { get; init; } = [];
    [Argument("Enclose names in double quotes.", Short = 'Q', Long = "quote-name", AllowRepeated = true)]
    public bool QuoteNames { get; init; }
    [Argument("Replace nongraphic characters with ?.", Short = 'q', Long = "hide-control-chars", AllowRepeated = true)]
    public bool HideControls { get; init; }
    [Argument("Display control characters.", Long = "show-control-chars", AllowRepeated = true)]
    public bool ShowControls { get; init; }
    [Argument("Follow links at command-line operands.", Short = 'H', Long = "dereference-command-line", AllowRepeated = true)]
    public bool FollowOperands { get; init; }
    [Argument("Follow operand links to directories.", Long = "dereference-command-line-symlink-to-dir", AllowRepeated = true)]
    public bool FollowDirectoryOperands { get; init; }
    [Argument("Follow links for operands and entries.", Short = 'L', Long = "dereference", AllowRepeated = true)]
    public bool FollowLinks { get; init; }
    [Argument("Sort by version.", Short = 'v', AllowRepeated = true)] public bool SortVersion { get; init; }
    [Argument("Sort by extension.", Short = 'X', AllowRepeated = true)] public bool SortExtension { get; init; }
    [Argument("Keep directory order.", Short = 'U', AllowRepeated = true)] public bool Unsorted { get; init; }
    [Argument("Sort by name, time, size, extension, version, width or none.", Long = "sort", ConsumeNextValueVerbatim = true)]
    public string? Sort { get; init; }
    [Argument("Group directories before files.", Long = "group-directories-first", AllowRepeated = true)]
    public bool DirectoriesFirst { get; init; }
    [Argument("Ignore matching directory entries.", Short = 'I', Long = "ignore", ConsumeNextValueVerbatim = true)]
    public string[] Ignore { get; init; } = [];
    [Argument("Append / to directories.", Short = 'p', AllowRepeated = true)] public bool Slash { get; init; }
    [Argument("Append a type indicator.", Short = 'F', AllowRepeated = true)] public bool Classify { get; init; }
    [Argument("Append a type indicator (always, never or auto).", Long = "classify")]
    public IReadOnlyList<OptionalValue<string>> Classification { get; init; } = [];
    [Argument("Append type indicators except *.", Long = "file-type", AllowRepeated = true)]
    public bool FileType { get; init; }
    [Argument("Type indicators (none, slash, file-type or classify).", Long = "indicator-style", ConsumeNextValueVerbatim = true)]
    public string? IndicatorStyle { get; init; }
    [Argument("Print names literally.", Short = 'N', Long = "literal", AllowRepeated = true)]
    public bool Literal { get; init; }
    [Argument("Use NUL terminators and literal names.", Long = "zero", AllowRepeated = true)]
    public bool Zero { get; init; }
    [Argument("Use plain pipe output (never or auto).", Long = "hyperlink")]
    public IReadOnlyList<OptionalValue<string>> HyperlinkModes { get; init; } = [];

    [Argument("Color policy (accepted without terminal styling).", Long = "color")]
    public IReadOnlyList<OptionalValue<string>> ColorModes { get; init; } = [];
    public string? Color
    {
        get => field ?? (ColorModes.Count == 0 ? null : ColorModes[^1].TryGetValue(out var value) ? value : "always");
        init;
    }
    [Argument("Timestamp style.", Long = "time-style")] public string? TimeStyle { get; init; }
    [Argument("Long format with full timestamps (like -l --time-style=full-iso).", Long = "full-time", AllowRepeated = true)]
    public bool FullTime { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary>Lists operands and directory entries in the selected order.</summary>
public sealed partial class Ls : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<LsArgs>(
        "author", "block-size", "context", "dired", "inode", "kibibytes", "numeric-uid-gid", "si", "size");

    private enum Order { Name, Time, Size, Extension, Version, Width, None }
    private enum Layout { Single, Long, Commas, Vertical, Across }
    private readonly record struct Presentation(Layout Layout, ulong Width, ulong TabSize, ListingStyle Style, bool HideControls);
    private enum Indicators { None, Slash, FileType, Classify }
    private enum Condition { Always, Never, Auto }

    private static readonly (string Name, Layout Value)[] Formats =
    [
        ("long", Layout.Long), ("verbose", Layout.Long),
        ("single-column", Layout.Single),
        ("commas", Layout.Commas),
        ("vertical", Layout.Vertical),
        ("horizontal", Layout.Across), ("across", Layout.Across),
    ];
    private static readonly (string Name, ListingStyle Value)[] QuotingStyles =
    [
        ("literal", ListingStyle.Literal),
        ("c", ListingStyle.Quote),
        ("c-maybe", ListingStyle.QuoteMaybe),
        ("escape", ListingStyle.Escape),
        ("shell", ListingStyle.Shell),
        ("shell-always", ListingStyle.ShellAlways),
        ("shell-escape", ListingStyle.ShellEscape),
        ("shell-escape-always", ListingStyle.ShellEscapeAlways),
        ("locale", ListingStyle.Locale), ("clocale", ListingStyle.Locale),
    ];
    private static readonly (string Name, Order Value)[] SortOrders =
    [
        ("name", Order.Name),
        ("none", Order.None),
        ("size", Order.Size),
        ("time", Order.Time),
        ("width", Order.Width),
        ("version", Order.Version),
        ("extension", Order.Extension),
    ];
    private static readonly (string Name, Indicators Value)[] IndicatorStyles =
    [
        ("none", Indicators.None),
        ("slash", Indicators.Slash),
        ("file-type", Indicators.FileType),
        ("classify", Indicators.Classify),
    ];
    private static readonly (string Name, Condition Value)[] Conditions =
    [
        ("always", Condition.Always), ("yes", Condition.Always), ("force", Condition.Always),
        ("never", Condition.Never), ("no", Condition.Never), ("none", Condition.Never),
        ("auto", Condition.Auto), ("tty", Condition.Auto), ("if-tty", Condition.Auto)
    ];

    // GNU accepts prefixes shared by synonyms. An exact choice such as
    // "shell" wins even when it also prefixes other quoting styles.
    private static bool TryChoice<T>(string text, (string Name, T Value)[] choices, out T value) where T : struct, Enum
    {
        value = default;
        if (text.Length == 0)
            return false;
        var found = false;
        var ambiguous = false;
        foreach (var choice in choices)
        {
            if (!choice.Name.StartsWith(text, StringComparison.Ordinal))
                continue;
            ambiguous |= found && !EqualityComparer<T>.Default.Equals(value, choice.Value);
            value = choice.Value;
            if (choice.Name.Length == text.Length)
                return true;
            found = true;
        }
        return found && !ambiguous;
    }


    private readonly ResolvedPath[] _paths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly LsArgs _args;
    private readonly FileTimeField _timeField;
    private readonly LsTimeStyle? _timeStyle;
    private readonly Order _order;
    private readonly Indicators _indicators;
    private readonly Presentation _presentation;
    private readonly FileNamePattern[] _ignore;
    private readonly LinkMode _links;

    private Ls(CommandInvocation invocation, LsArgs args, FileTimeField timeField, LsTimeStyle? timeStyle, Order order,
        Indicators indicators, LinkMode links, Presentation presentation)
    {
        _links = links;
        _presentation = presentation;
        var policy = links is LinkMode.FollowRoots or LinkMode.FollowAll
            ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow;
        _paths = args.Paths.Length == 0 ? [Resolve(".")] : args.Paths.Select(p => Resolve(p.Raw)).ToArray();

        ResolvedPath Resolve(string value) =>
            PathResolution.ResolveReadArgument(value, invocation.CurrentDirectory).WithLinkFollowing(policy);

        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _args = args;
        _timeField = timeField;
        _timeStyle = timeStyle;
        _order = order;
        _indicators = indicators;
        var patterns = args.IncludeDot || args.AlmostAll ? args.Ignore : args.Ignore.Concat(args.Hide);
        _ignore = patterns.Select(value => new FileNamePattern(value, false)).ToArray();
    }

    /// <summary>Parses ls arguments, returning null for another command.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsLsName(invocation.CommandName))
            return null;
        if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
            [(null, "hide"), (null, "sort"), ('I', "ignore"), (null, "indicator-style"),
             (null, "format"), (null, "quoting-style"), ('w', "width"), ('T', "tabsize"), (null, "time"), (null, "time-style")],
            out var textArguments, out var decodeError))
            return new Error(decodeError, invocation, 2);

        Order? order = null;
        FileTimeField? timeField = null;
        var indicators = Indicators.None;
        LinkMode? links = null;
        var includeDot = false;
        var layout = Layout.Single;
        ulong width = 80;
        ulong tabSize = 8;
        var style = ListingStyle.Literal;
        var hideControls = false;
        var hyperlinks = false;
        LsArgs args;
        try
        {
            var tokens = TextToolIO.TokenizeArguments<LsArgs>(textArguments);
            if (Parser.IsHelpRequested<LsArgs>(tokens))
                return TextToolHelp.FromArguments<LsArgs>("ls", invocation.StdOut, failureExitCode: 1);
            var expanded = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                expanded.Add(token);
                switch (token)
                {
                    case ShortArgSet flags:
                        foreach (var flag in flags.Options)
                        {
                            switch (flag)
                            {
                                // The host's compact long layout already omits both identity columns.
                                case 'g' or 'o' or 'l': layout = Layout.Long; break;
                                case 'f': includeDot = true; order = Order.None; break;
                                case '1' when layout != Layout.Long: layout = Layout.Single; break;
                                case 'm': layout = Layout.Commas; break;
                                case 'x': layout = Layout.Across; break;
                                case 'C': layout = Layout.Vertical; break;
                                case 'H': links = LinkMode.FollowRoots; break;
                                case 'L': links = LinkMode.FollowAll; break;
                                case 'u': timeField = FileTimeField.Accessed; break;
                                case 'c': timeField = FileTimeField.Changed; break;
                                case 't': order = Order.Time; break;
                                case 'S': order = Order.Size; break;
                                case 'v': order = Order.Version; break;
                                case 'X': order = Order.Extension; break;
                                case 'U': order = Order.None; break;
                                case 'p': indicators = Indicators.Slash; break;
                                case 'F': indicators = Indicators.Classify; break;
                                case 'a': includeDot = true; break;
                                case 'A': includeDot = false; break;
                                case 'b': style = ListingStyle.Escape; break;
                                case 'Q': style = ListingStyle.Quote; break;
                                case 'N': style = ListingStyle.Literal; break;
                                case 'q': hideControls = true; break;
                            }
                        }
                        break;
                    case LongArg flag:
                        switch (flag.Name)
                        {
                            case "dereference": links = LinkMode.FollowAll; break;
                            case "dereference-command-line": links = LinkMode.FollowRoots; break;
                            case "dereference-command-line-symlink-to-dir": links = LinkMode.FollowRootDirectories; break;
                            case "all": includeDot = true; break;
                            case "almost-all": includeDot = false; break;
                            case "zero":
                                if (layout != Layout.Long)
                                    layout = Layout.Single;
                                style = ListingStyle.Literal;
                                hideControls = false;
                                break;
                            case "literal": style = ListingStyle.Literal; break;
                            case "escape": style = ListingStyle.Escape; break;
                            case "quote-name": style = ListingStyle.Quote; break;
                            case "hide-control-chars": hideControls = true; break;
                            case "show-control-chars": hideControls = false; break;
                            case "file-type": indicators = Indicators.FileType; break;
                            case "hyperlink": hyperlinks = true; break;
                            case "classify": indicators = Indicators.Classify; break;
                            case "full-time": layout = Layout.Long; expanded.Add(new LongArgWithValue("time-style", "full-iso")); break;
                        }
                        break;
                    case ShortArgWithValue { Name: 'w' or 'T' } size:
                        if (!SetSize(size.Name == 'w', size.Value))
                            return InvalidSize(size.Name == 'w', size.Value);
                        break;
                    case LongArgWithValue option:
                        switch (option.Name)
                        {
                            case "width" or "tabsize":
                                if (!SetSize(option.Name == "width", option.Value))
                                    return InvalidSize(option.Name == "width", option.Value);
                                break;
                            case "format":
                                if (!TryChoice(option.Value, Formats, out layout))
                                    return Invalid(option);
                                break;
                            case "quoting-style":
                                if (!TryChoice(option.Value, QuotingStyles, out style))
                                    return Invalid(option);
                                break;
                            case "time":
                                // The prefix "c" also names creation time on GNU.
                                if (option.Value == "c" || FileTimeFields.ParseName(option.Value) is not { } field)
                                    return Invalid(option);
                                timeField = field;
                                break;
                            case "sort":
                                if (!TryChoice(option.Value, SortOrders, out var sortOrder))
                                    return Invalid(option);
                                order = sortOrder;
                                break;
                            case "indicator-style":
                                if (!TryChoice(option.Value, IndicatorStyles, out indicators))
                                    return Invalid(option);
                                break;
                            case "color" or "classify" or "hyperlink":
                                if (!TryChoice(option.Value, Conditions, out var when))
                                    return Invalid(option);
                                if (option.Name == "classify" && when == Condition.Always)
                                    indicators = Indicators.Classify;
                                if (option.Name == "hyperlink")
                                    hyperlinks = when == Condition.Always;
                                break;
                            case "full-time":
                                return new Error(Utf8Text.Encode("ls: option \u0060--full-time\u0060 does not accept a value\n"), invocation, 2);
                        }
                        break;
                }
            }
            args = Parser.ParseTokenized<LsArgs>(new TokenizedArguments(expanded));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"ls: {ex.Message}\n"), invocation, 2);
        }

        if (hyperlinks)
            return new Error("ls: forced hyperlinks are not supported\n"u8.ToArray(), invocation, 1);
        args = args with { LongFormat = layout == Layout.Long, IncludeDot = includeDot };
        if (style == ListingStyle.Literal && hideControls)
            style = ListingStyle.Question;
        // An explicit sort wins in either order. Long listings only change the displayed timestamp.
        order ??= timeField.HasValue && !args.LongFormat ? Order.Time : Order.Name;
        var format = args.TimeStyle ?? (timeField.HasValue ? "locale" : null);
        if (!TryParseTimeStyle(args.LongFormat ? format : null, out var timeStyle, out var error))
            return new Error(Utf8Text.Encode(error), invocation, 2);

        links ??= args.DirectoryAsEntry || args.LongFormat || indicators == Indicators.Classify
            ? LinkMode.Physical : LinkMode.FollowRootDirectories;
        return new Ls(invocation, args, timeField ?? FileTimeField.Modified, timeStyle, order.Value, indicators, links.Value,
            new Presentation(layout, width, tabSize, style, hideControls));

        bool SetSize(bool lineWidth, string text)
        {
            if (text.StartsWith('-') || !ulong.TryParse(text, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var value))
                return false;

            if (lineWidth)
                width = value;
            else
                tabSize = value;
            return true;
        }

        Error InvalidSize(bool lineWidth, string value) =>
            new(Utf8Text.Encode($"ls: invalid {(lineWidth ? "line width" : "tab size")}: '{value}'\n"), invocation, 2);

        Error Invalid(LongArgWithValue option) =>
            new(Utf8Text.Encode($"ls: invalid argument '{option.Value}' for '--{option.Name}'\n"), invocation, 1);

        static bool TryParseTimeStyle(string? raw, out LsTimeStyle? timeStyle, out string error)
        {
            timeStyle = null;
            error = string.Empty;
            if (raw == null)
                return true;

            var style = raw.StartsWith("posix-", StringComparison.Ordinal)
                ? raw["posix-".Length..]
                : raw;

            var format = style switch
            {
                "full-iso" => "%Y-%m-%d %H:%M:%S.%N %z",
                "long-iso" => "%Y-%m-%d %H:%M",
                "iso" => "%Y-%m-%d \n%m-%d %H:%M",
                "locale" => "%b %e  %Y\n%b %e %H:%M",
                _ when style.StartsWith("+", StringComparison.Ordinal) => style[1..],
                _ => null
            };

            if (format == null)
            {
                error = $"ls: invalid time style '{raw}'\n";
                return false;
            }

            var newlineIndex = format.IndexOf('\n', StringComparison.Ordinal);
            var nonRecentFormat = newlineIndex < 0
                ? format
                : format[..newlineIndex];
            var recentFormat = newlineIndex < 0
                ? format
                : format[(newlineIndex + 1)..];

            try
            {
                GnuDateFormatting.Validate(nonRecentFormat);
                GnuDateFormatting.Validate(recentFormat);
            }
            catch (GnuDateFormatException ex)
            {
                error = $"ls: {ex.Message}\n";
                return false;
            }

            timeStyle = new LsTimeStyle(nonRecentFormat, recentFormat);
            return true;
        }
    }

    private sealed record LsTimeStyle(string NonRecentFormat, string RecentFormat)
    {
        public string Format(DateTimeOffset value, DateTimeOffset now)
        {
            // Coreutils uses half a mean Gregorian year (365.2425 days per year).
            const long HalfYear = 15_778_476L * TimeSpan.TicksPerSecond;
            var recent = (now - value).Ticks is > 0 and < HalfYear;
            return GnuDateFormatting.Format(value, recent ? RecentFormat : NonRecentFormat);
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to ls.
    /// </summary>
    private static bool IsLsName(string name) => name is "ls" || name.EndsWith("/ls");
}
