using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public enum ZipinfoFormat { Summary, NamesOnly, Names, Short, Medium, Long, Verbose }

/// <summary>Validated listing behavior, independent of the command-line option syntax.</summary>
public sealed record ZipinfoListingOptions(
    ZipinfoFormat Format, bool ShowHeader, bool ShowTotals, bool DecimalTime, bool Comment, bool IgnoreCase,
    IReadOnlyList<string> Paths, IReadOnlyList<string> ExcludedPaths);

/// <summary>A ZIP inspection command with its required archive operand.</summary>
public sealed record ZipinfoArguments(string ArchiveFile, ZipinfoListingOptions Listing);

[Arguments("Lists ZIP archive information.", AllowSingleDashLongOptions = false)]
public partial record ZipinfoArgs
{
    [Argument("List names only, without summaries or comments.", Short = '1', AllowRepeated = true)]
    public bool NamesOnly { get; init; }
    [Argument("List names, allowing summaries and comments.", Short = '2', AllowRepeated = true)]
    public bool Names { get; init; }
    [Argument("Use short listing format (the default).", Short = 's', AllowRepeated = true)]
    public bool Short { get; init; }
    [Argument("Include compression percentages.", Short = 'm', AllowRepeated = true)]
    public bool Medium { get; init; }
    [Argument("Include compressed sizes.", Short = 'l', AllowRepeated = true)]
    public bool Long { get; init; }
    [Argument("Show verbose entry metadata and comments.", Short = 'v', AllowRepeated = true)]
    public bool Verbose { get; init; }
    [Argument("Show the archive header; alone, omit member rows.", Short = 'h', AllowRepeated = true)]
    public bool Header { get; init; }
    [Argument("Show totals for selected members; alone, omit member rows.", Short = 't', AllowRepeated = true)]
    public bool Totals { get; init; }
    [Argument("Use sortable timestamps (yymmdd.hhmmss).", Short = 'T', AllowRepeated = true)]
    public bool DecimalTime { get; init; }
    [Argument("Show the archive comment.", Short = 'z', AllowRepeated = true)]
    public bool Comment { get; init; }
    [Argument("Match member names without case sensitivity.", Short = 'C', AllowRepeated = true)]
    public bool IgnoreCase { get; init; }
    [Argument("Stream output without paging in this noninteractive shell.", Short = 'M', AllowRepeated = true)]
    public bool Pager { get; init; }
    [Argument("Exclude subsequent member patterns, including names beginning with -.", Short = 'x', AllowRepeated = true)]
    public bool Exclude { get; init; }
    [Argument("Select ZIP information mode when invoked through unzip.", Short = 'Z', AllowRepeated = true)]
    public bool Zipinfo { get; init; }
    [Argument("Suppress the archive header (also --h).", Long = "no-header", AllowRepeated = true)]
    public bool NoHeader { get; init; }
    [Argument("Suppress totals (also --t).", Long = "no-totals", AllowRepeated = true)]
    public bool NoTotals { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }
    [Argument("Archive file, or - for standard input.", Name = "archive")]
    public string? ArchiveFile { get; init; }
    [Argument("Member names or wildcard patterns.", Name = "member")]
    public IReadOnlyList<string> Paths { get; init; } = [];
}

/// <summary>Host-backed ZIP inspection, also exposed as unzip -Z.</summary>
public sealed class Zipinfo : IShellTool
{
    private const string HelpNotes = """
        Also available as: unzip -Z[OPTION]... ARCHIVE [MEMBER]... [-x MEMBER]...
        Short, medium, and long listings include summaries unless members are specified.
        Member patterns support *, ?, and bracket expressions. Literal directory filters include descendants.
        Negative options --h, --t, and --h-t suppress the header, totals, or both.
        The last listing format wins. Use -- before operands beginning with -.
        Everything after -x is an exclusion pattern. Use - as ARCHIVE to read standard input.
        """;

    private readonly ZipinfoListingOptions _options;
    private readonly ResolvedPath? _archive;
    private readonly CommandInvocation _invocation;
    private readonly string _command;

    private Zipinfo(ZipinfoListingOptions options, ResolvedPath? archive, CommandInvocation invocation, string command)
    {
        _options = options;
        _archive = archive;
        _invocation = invocation;
        _command = command;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        var command = invocation.CommandName.Split('/')[^1];
        if (command != "zipinfo" && command != "unzip")
            return null;
        if (!invocation.TryGetTextArguments(out var arguments, out var decodeError))
            return new Error(decodeError, invocation, 2);
        if (!TryParseArguments(arguments, out var parsed, out var error))
            return new Error(Utf8Text.Encode($"{command}: {error}\n"), invocation, 2);
        if (parsed is null)
            return TextToolHelp.FromArgumentsWithNotes<ZipinfoArgs>("zipinfo", HelpNotes, invocation.StdOut, failureExitCode: 1);
        ResolvedPath? archive = parsed.ArchiveFile == "-" ? null
            : PathResolution.ResolveReadArgument(parsed.ArchiveFile, invocation.CurrentDirectory);
        return new Zipinfo(parsed.Listing, archive, invocation, command);
    }

    /// <summary>Parses the inspection arguments; a successful null result requests help.</summary>
    public static bool TryParseArguments(IReadOnlyList<string> arguments, out ZipinfoArguments? parsed, out string error)
    {
        parsed = null;
        error = "";
        var tokens = new List<ITokenizedArguments>();
        ZipinfoArgs args;
        try
        {
            if (!TryTokenize(out error))
                return false;
            args = Parser.ParseTokenized<ZipinfoArgs>(new TokenizedArguments(tokens));
        }
        catch (ParseException ex)
        {
            error = ex.Message;
            return false;
        }
        if (args.Help)
            return true;
        if (args.ArchiveFile is not { } archiveFile)
        {
            error = "missing archive operand";
            return false;
        }

        ZipinfoFormat? format = null;
        bool? header = null, totals = null;
        var paths = new List<string>();
        var exclusions = new List<string>();
        var excluding = false;
        var seenArchive = false;
        foreach (var token in tokens)
        {
            if (token is ShortArgSet flags)
            {
                foreach (var option in flags.Options)
                {
                    format = option switch
                    {
                        '1' => ZipinfoFormat.NamesOnly, '2' => ZipinfoFormat.Names,
                        's' => ZipinfoFormat.Short, 'm' => ZipinfoFormat.Medium,
                        'l' => ZipinfoFormat.Long, 'v' => ZipinfoFormat.Verbose,
                        _ => format
                    };
                    if (option == 'h') header = true;
                    if (option == 't') totals = true;
                    if (option == 'x')
                    {
                        if (!seenArchive)
                        {
                            error = "-x must follow the archive operand";
                            return false;
                        }
                        excluding = true;
                    }
                }
            }
            else if (token is LongArg { Name: "no-header" }) header = false;
            else if (token is LongArg { Name: "no-totals" }) totals = false;
            else if (token is ValueArg value)
            {
                if (!seenArchive) seenArchive = true;
                else (excluding ? exclusions : paths).Add(value.Value);
            }
        }
        if (args.Exclude && exclusions.Count == 0)
        {
            error = "-x requires a member pattern";
            return false;
        }

        var selected = format ?? (paths.Count == 0 && (header == true || totals == true)
            ? ZipinfoFormat.Summary : ZipinfoFormat.Short);
        var defaultSummaries = (selected is ZipinfoFormat.Short or ZipinfoFormat.Medium or ZipinfoFormat.Long)
            && paths.Count == 0;
        parsed = new ZipinfoArguments(archiveFile, new ZipinfoListingOptions(selected,
            ShowHeader: selected != ZipinfoFormat.NamesOnly
                && (header ?? (defaultSummaries || selected == ZipinfoFormat.Verbose)),
            ShowTotals: selected != ZipinfoFormat.NamesOnly && (totals ?? defaultSummaries),
            args.DecimalTime, args.Comment, args.IgnoreCase, paths, exclusions));
        return true;

        bool TryTokenize(out string tokenError)
        {
            tokenError = "";
            var literal = false;
            var excludedSuffix = false;
            foreach (var argument in arguments)
            {
                if (excludedSuffix)
                {
                    tokens.Add(new ValueArg(argument));
                    continue;
                }
                if (!literal && argument == "--")
                {
                    literal = true;
                    continue;
                }
                if (literal || argument.Length < 2 || argument[0] != '-')
                {
                    tokens.Add(new ValueArg(argument));
                    continue;
                }

                // Translate Info-ZIP's negative switches directly into tokens; operands stay untouched.
                if (argument.Length >= 3 && argument.AsSpan(1).Contains('-')
                    && (!argument.StartsWith("--", StringComparison.Ordinal)
                        || !argument.AsSpan(1).ContainsAnyExcept("-ht")))
                {
                    var negative = false;
                    var flags = new StringBuilder();
                    foreach (var option in argument.AsSpan(1))
                    {
                        if (option == '-') { negative = true; continue; }
                        if (!negative) { flags.Append(option); continue; }
                        FlushFlags();
                        if (option is not ('h' or 't'))
                        {
                            tokenError = $"unsupported negated option -{option}";
                            return false;
                        }
                        tokens.Add(new LongArg(option == 'h' ? "no-header" : "no-totals"));
                        negative = false;
                    }
                    FlushFlags();

                    void FlushFlags()
                    {
                        if (flags.Length == 0) return;
                        var options = flags.ToString();
                        tokens.Add(new ShortArgSet(options));
                        excludedSuffix |= options.Contains('x');
                        flags.Clear();
                    }
                }
                else
                {
                    var cursor = TextToolIO.TokenizeArguments<ZipinfoArgs>([argument]);
                    while (cursor.Shift() is { } token)
                    {
                        tokens.Add(token);
                        if (token is ShortArgSet flags && flags.Options.Contains('x'))
                            excludedSuffix = true;
                    }
                }
            }
            return true;
        }
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var listing = new ZipArchiveListing(_options, _archive?.Display ?? "-"u8.ToArray(), _invocation.StdOut,
            ZipArchiveListingKind.Zipinfo, _command);
        return ZipArchiveOperations.ReadArchiveAsync(host, _archive, _invocation.StdIn, _invocation.StdOut,
            _invocation.StdErr, _command, captured: null, listing.ListAsync, cancellationToken);
    }
}
