using System;
using System.Collections.Generic;
using System.Linq;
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

    [Argument("Long format.", Short = 'l', AllowRepeated = true)] public bool LongFormat { get; init; }
    [Argument("List directories themselves, not their contents.", Short = 'd', Long = "directory", AllowRepeated = true)] public bool DirectoryAsEntry { get; init; }
    [Argument("Include hidden entries.", Short = 'a', Long = "all", AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Include hidden entries, excluding '.' and '..'.", Short = 'A', Long = "almost-all", AllowRepeated = true)] public bool AlmostAll { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable", AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Sort by modification time.", Short = 't', AllowRepeated = true)] public bool SortTime { get; init; }
    [Argument("Reverse sort.", Short = 'r', Long = "reverse", AllowRepeated = true)] public bool Reverse { get; init; }
    [Argument("Sort by size.", Short = 'S', AllowRepeated = true)] public bool SortSize { get; init; }
    [Argument("One entry per line (ignored).", Short = '1', AllowRepeated = true)] public bool OnePerLine { get; init; }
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
    [Argument("Sort by name, time, size, extension, version or none.", Long = "sort", ConsumeNextValueVerbatim = true)]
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
    private enum Order { Name, Time, Size, Extension, Version, None }
    private enum Indicators { None, Slash, FileType, Classify }

    private readonly ResolvedPath[] _paths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly LsArgs _args;
    private readonly LsTimeStyle? _timeStyle;
    private readonly Order _order;
    private readonly Indicators _indicators;
    private readonly ListingStyle _style;
    private readonly FileNamePattern[] _ignore;
    private readonly LinkMode _links;

    private Ls(CommandInvocation invocation, LsArgs args, LsTimeStyle? timeStyle, Order order,
        Indicators indicators, LinkMode links, ListingStyle style)
    {
        _links = links;
        _style = style;
        var policy = links is LinkMode.FollowRoots or LinkMode.FollowAll
            ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow;
        _paths = args.Paths.Length == 0 ? [Resolve(".")] : args.Paths.Select(p => Resolve(p.Raw)).ToArray();

        ResolvedPath Resolve(string value) =>
            PathResolution.ResolveReadArgument(value, invocation.CurrentDirectory).WithLinkFollowing(policy);

        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _args = args;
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
        if (!TextToolIO.TryGetUnixArguments(invocation,
            [(null, "hide"), (null, "sort"), ('I', "ignore"), (null, "indicator-style")],
            out var textArguments, out var decodeError))
            return new Error(decodeError, invocation, 2);

        var order = Order.Name;
        var indicators = Indicators.None;
        LinkMode? links = null;
        var includeDot = false;
        var style = ListingStyle.Literal;
        var hideControls = false;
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
                                case 'H': links = LinkMode.FollowRoots; break;
                                case 'L': links = LinkMode.FollowAll; break;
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
                            case "zero": style = ListingStyle.Literal; hideControls = false; break;
                            case "literal": style = ListingStyle.Literal; break;
                            case "escape": style = ListingStyle.Escape; break;
                            case "quote-name": style = ListingStyle.Quote; break;
                            case "hide-control-chars": hideControls = true; break;
                            case "show-control-chars": hideControls = false; break;
                            case "file-type": indicators = Indicators.FileType; break;
                            case "classify": indicators = Indicators.Classify; break;
                            case "full-time": expanded.Add(new LongArgWithValue("time-style", "full-iso")); break;
                        }
                        break;
                    case LongArgWithValue option:
                        switch (option.Name)
                        {
                            case "sort":
                                switch (option.Value)
                                {
                                    case "name": order = Order.Name; break;
                                    case "none": order = Order.None; break;
                                    case "size": order = Order.Size; break;
                                    case "time": order = Order.Time; break;
                                    case "version": order = Order.Version; break;
                                    case "extension": order = Order.Extension; break;
                                    default: return Invalid(option);
                                }
                                break;
                            case "indicator-style":
                                switch (option.Value)
                                {
                                    case "none": indicators = Indicators.None; break;
                                    case "slash": indicators = Indicators.Slash; break;
                                    case "file-type": indicators = Indicators.FileType; break;
                                    case "classify": indicators = Indicators.Classify; break;
                                    default: return Invalid(option);
                                }
                                break;
                            case "color" or "classify":
                                if (option.Value is "always" or "yes" or "force")
                                {
                                    if (option.Name == "classify")
                                        indicators = Indicators.Classify;
                                }
                                else if (option.Value is not ("never" or "no" or "none" or "auto" or "tty" or "if-tty"))
                                    return Invalid(option);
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

        args = args with { LongFormat = args.LongFormat || args.FullTime, IncludeDot = includeDot };
        if (style == ListingStyle.Literal && hideControls)
            style = ListingStyle.Question;
        if (!TryParseTimeStyle(args.LongFormat ? args.TimeStyle : null, out var timeStyle, out var error))
            return new Error(Utf8Text.Encode(error), invocation, 2);

        links ??= args.DirectoryAsEntry || args.LongFormat || indicators == Indicators.Classify
            ? LinkMode.Physical : LinkMode.FollowRootDirectories;
        return new Ls(invocation, args, timeStyle, order, indicators, links.Value, style);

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
