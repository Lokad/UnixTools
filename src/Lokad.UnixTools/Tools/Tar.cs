using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Archives files.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record TarArgs
{
    [Argument("Append members to a named uncompressed archive.", Short = 'r', Long = "append", AllowRepeated = true)]
    public bool Append { get; init; }
    [Argument("Append new or newer members.", Short = 'u', Long = "update", AllowRepeated = true)]
    public bool Update { get; init; }
    [Argument("Delete named archive members.", Long = "delete", AllowRepeated = true)]
    public bool Delete { get; init; }
    [Argument("Create an archive.", Short = 'c', Long = "create", AllowRepeated = true)] public bool Create { get; init; }
    [Argument("Write posix (pax) or ustar members.", Short = 'H', Long = "format", ConsumeNextValueVerbatim = true)]
    public string[] Formats { get; init; } = [];
    [Argument("Select POSIX pax format.", Long = "posix", AllowRepeated = true)]
    public bool Posix { get; init; }
    [Argument("Set member modification time.", Long = "mtime", ConsumeNextValueVerbatim = true)]
    public string[] ModificationTimes { get; init; } = [];
    [Argument("Warn about inaccessible input files.", Long = "ignore-failed-read", AllowRepeated = true)]
    public bool IgnoreFailedRead { get; init; }
    [Argument("Back up replaced regular files on extraction.", Long = "backup")]
    public IReadOnlyList<OptionalValue<string>> Backups { get; init; } = [];
    [Argument("Use this simple backup suffix.", Long = "suffix", ConsumeNextValueVerbatim = true)]
    public string[] Suffixes { get; init; } = [];
    [Argument("Extract an archive.", Short = 'x', Long = "extract", AllowRepeated = true)] public bool Extract { get; init; }
    [Argument("List an archive.", Short = 't', Long = "list", AllowRepeated = true)] public bool List { get; init; }
    [Argument("Quote reported member names.", Long = "quoting-style", ConsumeNextValueVerbatim = true)]
    public string[] QuotingStyles { get; init; } = [];
    [Argument("Show detailed timestamps in UTC.", Long = "utc", AllowRepeated = true)] public bool Utc { get; init; }
    [Argument("Report numeric owner IDs.", Long = "numeric-owner", AllowRepeated = true)] public bool NumericOwner { get; init; }
    [Argument("Show seconds in detailed listings.", Long = "full-time", AllowRepeated = true)] public bool FullTime { get; init; }
    [Argument("Use host modification times on extraction.", Short = 'm', Long = "touch", AllowRepeated = true)] public bool Touch { get; init; }
    [Argument("Use host ownership on extraction.", Long = "no-same-owner", AllowRepeated = true)] public bool NoSameOwner { get; init; }
    [Argument("Use host permissions on extraction.", Long = "no-same-permissions", AllowRepeated = true)] public bool NoSamePermissions { get; init; }
    [Argument("Increase detail of entry reports.", Short = 'v', Long = "verbose", AllowRepeated = true)] public bool Verbose { get; init; }
    [Argument("Select compression by archive suffix.", Short = 'a', Long = "auto-compress", AllowRepeated = true)]
    public bool AutoCompress { get; init; }
    [Argument("Disable suffix-based compression.", Long = "no-auto-compress", AllowRepeated = true)]
    public bool NoAutoCompress { get; init; }
    [Argument("Skip zero blocks between members.", Short = 'i', Long = "ignore-zeros", AllowRepeated = true)]
    public bool IgnoreZeros { get; init; }
    [Argument("Use gzip compression.", Short = 'z', Long = "gzip", AllowRepeated = true)] public bool Gzip { get; init; }
    [Argument("Send extracted files to standard output.", Short = 'O', Long = "to-stdout", AllowRepeated = true)]
    public bool ToStdout { get; init; }
    [Argument("Extract beneath DIR or a directory named for the archive.", Long = "one-top-level")]
    public IReadOnlyList<OptionalValue<string>> TopLevels { get; init; } = [];
    [Argument("Remove leading components when extracting.", Long = "strip-components", ConsumeNextValueVerbatim = true)]
    public int[] StripComponents { get; init; } = [];
    [Argument("Report existing files and keep them intact.", Short = 'k', Long = "keep-old-files", AllowRepeated = true)]
    public bool KeepOld { get; init; }
    [Argument("Skip existing files without failing.", Long = "skip-old-files", AllowRepeated = true)]
    public bool SkipOld { get; init; }
    [Argument("Preserve files at least as new as the member.", Long = "keep-newer-files", AllowRepeated = true)]
    public bool KeepNewer { get; init; }
    [Argument("Resolve following operands relative to DIR.", Short = 'C', Long = "directory", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] Directories { get; init; } = [];
    [Argument("Insert a literal file operand.", Long = "add-file", ConsumeNextValueVerbatim = true)]
    public string[] AddedFiles { get; init; } = [];
    [Argument("Use literal input list names (the default).", Long = "verbatim-files-from", AllowRepeated = true)]
    public bool VerbatimFilesFrom { get; init; }
    [Argument("Keep only the directory and its marker.", Long = "exclude-tag", ConsumeNextValueVerbatim = true)]
    public string[] TagsToKeep { get; init; } = [];
    [Argument("Keep only the marked directory.", Long = "exclude-tag-under", ConsumeNextValueVerbatim = true)]
    public string[] TagsToSkip { get; init; } = [];
    [Argument("Omit the marked directory.", Long = "exclude-tag-all", ConsumeNextValueVerbatim = true)]
    public string[] TagsToOmit { get; init; } = [];
    [Argument("Omit typical editor backups.", Long = "exclude-backups", AllowRepeated = true)]
    public bool ExcludeBackups { get; init; }
    [Argument("Omit version control files.", Long = "exclude-vcs", AllowRepeated = true)]
    public bool ExcludeVcs { get; init; }
    [Argument("Exclude matching member paths.", Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Excludes { get; init; } = [];
    [Argument("Read exclusions from FILE.", Short = 'X', Long = "exclude-from", ConsumeNextValueVerbatim = true)]
    public string[] ExcludeFrom { get; init; } = [];
    [Argument("Anchor subsequent patterns at the beginning of a path.", Long = "anchored", AllowRepeated = true)]
    public bool Anchored { get; init; }
    [Argument("Allow matches starting at any path component.", Long = "no-anchored", AllowRepeated = true)]
    public bool NoAnchored { get; init; }
    [Argument("Let wildcards cross path separators.", Long = "wildcards-match-slash", AllowRepeated = true)]
    public bool WildcardsMatchSlash { get; init; }
    [Argument("Keep wildcards inside a path component.", Long = "no-wildcards-match-slash", AllowRepeated = true)]
    public bool NoWildcardsMatchSlash { get; init; }
    [Argument("Use wildcards in subsequent names.", Long = "wildcards", AllowRepeated = true)]
    public bool Wildcards { get; init; }
    [Argument("Match subsequent names literally.", Long = "no-wildcards", AllowRepeated = true)]
    public bool NoWildcards { get; init; }
    [Argument("Ignore case in subsequent names.", Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }
    [Argument("Match subsequent names case-sensitively.", Long = "no-ignore-case", AllowRepeated = true)]
    public bool NoIgnoreCase { get; init; }
    [Argument("Select the Nth occurrence of each requested member.", Long = "occurrence")]
    public IReadOnlyList<OptionalValue<string>> Occurrences { get; init; } = [];
    [Argument("Order each directory by name or retain host order.", Long = "sort", ConsumeNextValueVerbatim = true)]
    public string[] SortModes { get; init; } = [];
    [Argument("Do not descend into following directories.", Long = "no-recursion", AllowRepeated = true)]
    public bool NoRecursion { get; init; }
    [Argument("Restore recursive selection.", Long = "recursion", AllowRepeated = true)]
    public bool Recursion { get; init; }
    [Argument("Archive file.", Short = 'f', Long = "file", ConsumeNextValueVerbatim = true)] public string? ArchiveFile { get; init; }
    [Argument("Read NUL-delimited names from subsequent file lists.", Long = "null", AllowRepeated = true)]
    public bool Null { get; init; }
    [Argument("Restore LF-delimited file lists.", Long = "no-null", AllowRepeated = true)]
    public bool NoNull { get; init; }
    [Argument("Read paths or member names from FILE (or - for stdin).", Short = 'T', Long = "files-from", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] FilesFrom { get; init; } = [];
    [Argument("Files or archive members.", Name = "path")] public string[] Paths { get; init; } = [];
}

/// <summary> A host-backed implementation of the common tar create, list, and extract modes. </summary>
public sealed partial class Tar : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: tar [OPTION]... [FILE]...
               tar KEY [ARG]... [FILE]...
        Archive files.

          -c, --create       create an archive
          -r, --append       append to a named uncompressed archive
          -u, --update       append new or newer files to a named uncompressed archive
              --delete       remove requested members from a named uncompressed archive
          -H, --format=FORMAT write posix (pax, default) or ustar
              --posix        select pax format
              --mtime=DATE   override member modification time (e.g. @0)
              --ignore-failed-read warn and continue on missing or inaccessible sources
          -x, --extract      extract an archive
          -t, --list         list archive contents (repeat for details)
          -v, --verbose      report members, with details when repeated
              --full-time    include seconds in detailed reports
              --utc          show detailed reports in UTC
              --numeric-owner  display user and group IDs
              --quoting-style=STYLE  escape (default), literal, shell or c
          -m, --touch        use host modification times on extraction (default)
              --no-same-owner, --no-same-permissions
                             leave ownership and permissions to the host (default)
          -z, --gzip         use gzip compression
          -i, --ignore-zeros read past zero blocks between members
          -a, --auto-compress select gzip by .gz, .tgz or .taz suffix on creation
              --no-auto-compress disable suffix-based compression
              --add-file=PATH insert an operand, even one starting with a dash
              --verbatim-files-from use literal file lists (default)
              --exclude-tag=NAME keep only a marked directory and its marker
              --exclude-tag-under=NAME keep the directory alone
              --exclude-tag-all=NAME omit the marked directory
              --exclude-backups skip editor backups
              --exclude-vcs  skip version control files and directories
          -O, --to-stdout    write extracted file contents to stdout in archive order
              --backup[=CONTROL]  back up existing regular files on extraction
                             (existing, simple, numbered or none)
              --suffix=TEXT  set the simple backup suffix and request backups
          -k, --keep-old-files
                            preserve existing files and report an error
              --skip-old-files
                            preserve existing files without failing
              --keep-newer-files
                            warn and skip files at least as new as the member
              --one-top-level[=DIR]
                            place extracted files beneath DIR or the archive basename
              --strip-components=N
                            remove N leading components from extracted paths
          -C, --directory=DIR
                            resolve following operands relative to DIR
              --exclude=GLOB omit matching names and their descendants
          -X, --exclude-from=FILE
                            add LF-delimited exclusion patterns from FILE or stdin (-)
              --[no-]wildcards
                            enable or disable globbing for subsequent requests and exclusions
              --[no-]anchored
                            match from the start or at any component boundary
              --[no-]wildcards-match-slash
                            allow or prevent wildcards crossing path separators
              --[no-]ignore-case
                            enable or disable case folding for subsequent patterns
              --occurrence[=N]
                            select occurrence N of each requested member (default 1, 0 for all)
              --sort=name|none
                            order each directory on creation or retain host order
              --no-recursion select following directories without their children
              --recursion    restore recursive directory selection
          -f, --file=FILE    use FILE as the archive
          -T, --files-from=FILE
                            insert literal paths or member names from FILE (or - for stdin)
              --null         subsequent file lists use NUL
              --no-null      subsequent file lists use LF (default)
              --help         display this help and exit

        A traditional KEY such as tf or czf takes its option arguments in order.
        Gzip is detected for named archive inputs. Use -z for compressed stdin.
        Use - as FILE to read from standard input or write to standard output.
        File lists and explicit names are processed in argument order.
        Empty records are ignored. Directory changes accumulate. Archive and
        list files are opened relative to the original working directory.
        """);

    private readonly Mode _mode;
    private readonly CreationSettings _creation;
    private readonly Listing _listing;
    private readonly Extraction _extraction;
    private readonly IReadOnlyList<Source> _sources;
    private readonly ResolvedPath? _archive;
    private readonly bool _gzip;
    private readonly bool _ignoreZeros;
    private readonly long _occurrence;
    private readonly FileTreeOrder _order;
    private readonly ShellPath _currentDirectory;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private readonly UnixToolOptions _options;

    private Tar(
        Mode mode,
        CreationSettings creation,
        Listing listing,
        Extraction extraction,
        IReadOnlyList<Source> sources,
        ResolvedPath? archive,
        bool gzip,
        bool ignoreZeros,
        long occurrence,
        FileTreeOrder order,
        CommandInvocation invocation,
        UnixToolOptions options)
    {
        _options = options;
        _mode = mode;
        _creation = creation;
        _listing = listing;
        _extraction = extraction;
        _sources = sources;
        _archive = archive;
        _gzip = gzip;
        _ignoreZeros = ignoreZeros;
        _occurrence = occurrence;
        _order = order;
        _currentDirectory = invocation.CurrentDirectory;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    /// <summary> Parses a tar invocation, returning null for another command. </summary>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsTarName(invocation.CommandName))
            return null;

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(options.DescribeArchiveHelp(HelpMessage), invocation.StdOut, failureExitCode: 1);

        TarArgs args;
        var verbosity = 0;
        var stripComponents = 0;
        var autoCompress = false;
        var format = TarEntryFormat.Pax;
        var sources = new List<Source>();
        var stdinList = false;
        var matching = new Matching();
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (textArguments.Count > 0 && textArguments[0] is { Length: > 0 } key && key[0] != '-')
            {
                // In the traditional syntax "cfv t" the v is a flag. Each
                // option that needs a value consumes the next separate word.
                if (!invocation.TryChargeArgumentCopies(2L * key.Length, out var copyError))
                    return new Error(copyError, invocation, 2);
                var expanded = new List<string>();
                var index = 1;
                foreach (var option in key)
                {
                    if (option is not ('r' or 'u' or 'm' or 'a' or 'c' or 't' or 'x' or 'v' or 'z' or 'f' or 'T' or 'X' or 'O' or 'k' or 'i' or 'C' or 'H'))
                        return Invalid(invocation, $"tar: invalid option -- '{option}'\n");
                    expanded.Add("-" + option);
                    if (option is 'f' or 'T' or 'X' or 'C' or 'H')
                    {
                        if (index == textArguments.Count)
                            return Invalid(invocation, $"tar: option requires an argument -- '{option}'\n");
                        expanded.Add(textArguments[index++]);
                    }
                }
                while (index < textArguments.Count)
                    expanded.Add(textArguments[index++]);
                textArguments = expanded;
            }
            if (!TextToolIO.TryPreserveAttachedEquals(invocation, textArguments,
                [(null, "quoting-style"), (null, "suffix"), ('H', "format"), (null, "mtime"), ('f', "file"), ('C', "directory"), ('T', "files-from"), ('X', "exclude-from"),
                 (null, "exclude-tag"), (null, "exclude-tag-all"), (null, "exclude-tag-under"),
                 (null, "exclude"), (null, "add-file"), (null, "sort"), (null, "strip-components")], out textArguments, out decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<TarArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            var hasArchive = false;
            while (tokens.Shift() is { } token)
            {
                if (token is LongArgWithValue { Name: "strip-components" } strip)
                {
                    var text = strip.Value.AsSpan().TrimStart(" \t\r\n\v\f");
                    if (text.StartsWith("+"))
                        text = text[1..];
                    if (text.IsEmpty || text.IndexOfAnyExceptInRange('0', '9') >= 0
                        || !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                        return Invalid(invocation, $"tar: {strip.Value}: Invalid number of elements\n");
                    // More components than any representable member path skips every member.
                    stripComponents = (int)Math.Min(count, int.MaxValue);
                    continue;
                }
                if (token is ShortArgWithValue { Name: 'f' } or LongArgWithValue { Name: "file" })
                {
                    if (hasArchive)
                        return Invalid(invocation, "tar: Multiple archive files require '-M' option\n");
                    hasArchive = true;
                }
                if (token is ShortArgSet flags)
                {
                    foreach (var option in flags.Options)
                    {
                        if (option is 'v' or 't')
                            verbosity++;
                        if (option == 'a')
                            autoCompress = true;
                    }
                }
                else if (token is LongArg { Name: "verbose" or "list" })
                    verbosity++;
                switch (token)
                {
                    case LongArg { Name: "posix" }:
                        format = TarEntryFormat.Pax;
                        break;
                    case ShortArgWithValue { Name: 'H' } or LongArgWithValue { Name: "format" }:
                        var requestedFormat = token is ShortArgWithValue shortFormat
                            ? shortFormat.Value : ((LongArgWithValue)token).Value;
                        if (requestedFormat is not ("posix" or "pax" or "ustar"))
                            return Invalid(invocation, $"tar: unsupported archive format '{requestedFormat}'\n");
                        format = requestedFormat == "ustar" ? TarEntryFormat.Ustar : TarEntryFormat.Pax;
                        break;
                    case LongArg { Name: "auto-compress" or "no-auto-compress" } compression:
                        autoCompress = compression.Name == "auto-compress";
                        break;
                    case LongArgWithValue { Name: "exclude-tag" or "exclude-tag-all" or "exclude-tag-under" } tag:
                        if (!ShellPath.IsValidChildName(tag.Value) || !PathResolution.FitsPathLimits("", tag.Value))
                            return Invalid(invocation, $"tar: --{tag.Name} requires a single file name\n");
                        sources.Add(new Tag(tag.Value, tag.Name switch
                        {
                            "exclude-tag-all" => TagMode.OmitDirectory,
                            "exclude-tag-under" => TagMode.KeepDirectory,
                            _ => TagMode.KeepMarker
                        }));
                        break;
                    case LongArg { Name: "exclude-vcs" }:
                        sources.Add(Preset.Vcs);
                        break;
                    case LongArg { Name: "exclude-backups" }:
                        sources.Add(Preset.Backups);
                        break;
                    case LongArg { Name: "verbatim-files-from" }:
                        sources.Add(Preset.Verbatim);
                        break;
                    case ShortArgWithValue { Name: 'C' } dir:
                        sources.Add(new ChangeDirectory(dir.Value));
                        break;
                    case LongArgWithValue { Name: "directory" } directory:
                        sources.Add(new ChangeDirectory(directory.Value));
                        break;
                    case LongArg { Name: "wildcards" or "no-wildcards" or "ignore-case" or "no-ignore-case"
                        or "anchored" or "no-anchored" or "wildcards-match-slash" or "no-wildcards-match-slash" } flag:
                        matching = flag.Name switch
                        {
                            "wildcards" or "no-wildcards" => matching with { Wildcards = flag.Name == "wildcards" },
                            "ignore-case" or "no-ignore-case" => matching with { IgnoreCase = flag.Name == "ignore-case" },
                            "anchored" or "no-anchored" => matching with { Anchored = flag.Name == "anchored" },
                            _ => matching with { RestrictSlash = flag.Name == "no-wildcards-match-slash" }
                        };
                        sources.Add(new MatchingOption(flag.Name));
                        break;
                    case LongArgWithValue { Name: "exclude" } exclude:
                        if (!invocation.TryChargeArgumentCopies(6L * exclude.Value.Length, out var error))
                            return new Error(error, invocation, 2);
                        sources.Add(new Exclusion(matching.Exclusion(exclude.Value)));
                        break;
                    case LongArg { Name: "recursion" or "no-recursion" } recursion:
                        sources.Add(new Recursion(recursion.Name == "recursion"));
                        break;
                    case ValueArg or LongArgWithValue { Name: "add-file" }:
                        var name = token is ValueArg value ? value.Value : ((LongArgWithValue)token).Value;
                        if (matching.Wildcards == true && !invocation.TryChargeArgumentCopies(6L * name.Length, out var wildcardError))
                            return new Error(wildcardError, invocation, 2);
                        sources.Add(new Literal(name, matching));
                        break;
                    case LongArg { Name: "null" or "no-null" } delimiter:
                        sources.Add(new FileListDelimiter(delimiter.Name == "null"));
                        break;
                    case ShortArgWithValue { Name: 'X' or 'T' } or LongArgWithValue { Name: "files-from" or "exclude-from" }:
                        var exclusions = token is ShortArgWithValue { Name: 'X' } or LongArgWithValue { Name: "exclude-from" };
                        var raw = token is ShortArgWithValue option ? option.Value : ((LongArgWithValue)token).Value;
                        var list = TextInputOperand.StandardInput;
                        if (raw != "-")
                        {
                            if (!PathResolution.TryResolveReadArgument(raw, invocation.CurrentDirectory, out var file))
                                return Invalid(invocation, "tar: invalid file list path\n");
                            list = new TextInputOperand(file);
                        }
                        else if (stdinList)
                            return Invalid(invocation, "tar: Options '-T' and '-T' both want standard input\n");
                        else
                            stdinList = true;
                        sources.Add(exclusions ? new ExclusionFile(list, matching) : new FileList(list, matching));
                        break;
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<TarArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tar: {ex.Message}\n"), invocation, 64);
        }

        var selectedModes = (args.Create ? 1 : 0) + (args.Extract ? 1 : 0) + (args.List ? 1 : 0) +
            (args.Append ? 1 : 0) + (args.Update ? 1 : 0) + (args.Delete ? 1 : 0);
        if (selectedModes > 1)
            return Invalid(invocation, "tar: conflicting operation options\n");

        var mode = args.Create ? Mode.Create : args.Extract ? Mode.Extract : args.List ? Mode.List :
            args.Append ? Mode.Append : args.Update ? Mode.Update : args.Delete ? Mode.Delete : Mode.None;
        if (mode == Mode.None)
            return Invalid(invocation, "tar: You must specify one of -c, -r, -u, -t, -x or --delete\n");

        ResolvedPath? archive = null;
        if (args.ArchiveFile is { } archiveName && archiveName != "-")
        {
            var valid = mode is Mode.Create or Mode.Append or Mode.Update or Mode.Delete
                ? PathResolution.TryResolveArgument(archiveName, invocation.CurrentDirectory, out var path)
                : PathResolution.TryResolveReadArgument(archiveName, invocation.CurrentDirectory, out path);
            if (!valid)
                return Invalid(invocation, "tar: invalid archive path\n");
            archive = path;
        }
        if (mode is Mode.Append or Mode.Update or Mode.Delete &&
            (archive == null || args.Gzip || args.IgnoreZeros || args.ToStdout))
            return Invalid(invocation, "tar: updates require a named uncompressed archive without -i or -O\n");
        if (mode != Mode.Create && archive == null && stdinList)
            return Invalid(invocation, "tar: Options '-f' and '-T' both want standard input\n");
        if (mode == Mode.Create && !sources.Any(source => source is Literal or FileList))
            return Invalid(invocation, "tar: Cowardly refusing to create an empty archive\n");

        if (args.SortModes.Any(value => value is not ("none" or "name")))
            return Invalid(invocation, "tar: --sort requires name or none\n");
        var order = args.SortModes.LastOrDefault() == "name" ? FileTreeOrder.Name : FileTreeOrder.Host;
        long occurrence = 0;
        foreach (var requested in args.Occurrences)
        {
            occurrence = 1;
            if (requested.HasValue && (!long.TryParse(requested.Value, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out occurrence) || occurrence < 0))
                return Invalid(invocation, "tar: Invalid occurrence number\n");
        }
        if (occurrence != 0 && (mode is Mode.Create or Mode.Append or Mode.Update || !sources.Any(source => source is Literal or FileList)))
            return Invalid(invocation, "tar: --occurrence requires member names when listing or extracting\n");
        if (args.KeepOld && args.SkipOld)
            return Invalid(invocation, "tar: '--skip-old-files' cannot be used with '--keep-old-files'\n");
        if (args.KeepNewer && (args.KeepOld || args.SkipOld))
            return Invalid(invocation, "tar: incompatible existing file options with '--keep-newer-files'\n");
        var existing = args.KeepOld ? ExistingFile.Keep : args.SkipOld ? ExistingFile.Skip :
            args.KeepNewer ? ExistingFile.KeepNewer : ExistingFile.Overwrite;
        BackupOptions? backup = null;
        if (args.Backups.Count > 0 || args.Suffixes.Length > 0)
        {
            if (mode != Mode.Extract)
                return Invalid(invocation, "tar: backups are supported only on extraction\n");
            string? control = null;
            foreach (var requested in args.Backups)
                if (requested.HasValue)
                    control = requested.Value;
            var suffix = args.Suffixes.LastOrDefault();
            if (suffix is { Length: 0 } || suffix?.Contains('/') == true)
                return Invalid(invocation, "tar: invalid backup suffix\n");
            backup = TransferOptions.ReadBackup(invocation, control, suffix, out var error);
            if (error.Length > 0)
                return Invalid(invocation, $"tar: {error}\n");
        }
        var top = string.Empty;
        if (mode == Mode.Extract && args.TopLevels.Count > 0)
        {
            var requested = args.TopLevels[^1];
            if (requested.HasValue)
                top = requested.Value;
            else if (!TryArchiveDirectory(archive?.Absolute.FileName, out top))
                return Invalid(invocation, "tar: Cannot deduce top-level directory name\n");
            var prefix = top.AsSpan();
            while (prefix.StartsWith("./", StringComparison.Ordinal))
                prefix = prefix[2..];
            top = prefix.SequenceEqual(".") ? string.Empty : prefix.ToString();
            if (!PathResolution.FitsPathLimits("", top) || ArchiveMemberPath.TryResolveMember(top, ShellPath.Root) == null)
                return Invalid(invocation, "tar: invalid top-level directory\n");
            top = top.TrimEnd('/');
        }
        var extraction = new Extraction(args.ToStdout, stripComponents, existing, top, backup);
        var style = ListingStyle.EscapeControls;
        foreach (var value in args.QuotingStyles)
        {
            switch (value)
            {
                case "literal": style = ListingStyle.Literal; break;
                case "escape": style = ListingStyle.EscapeControls; break;
                case "shell": style = ListingStyle.Shell; break;
                case "c": style = ListingStyle.Quote; break;
                default: return Invalid(invocation, $"tar: Unknown quoting style '{value}'\n");
            }
        }
        if (args.Utc)
            verbosity = Math.Max(2, verbosity);
        var detail = verbosity switch { 0 => Detail.Silent, 1 => Detail.Name, _ => args.FullTime ? Detail.FullTime : Detail.Verbose };
        var gzip = args.Gzip;
        if (mode == Mode.Create && autoCompress && args.ArchiveFile is { } fileName)
        {
            var dot = fileName.LastIndexOf('.');
            var suffix = dot < 0 ? default : fileName.AsSpan(dot);
            switch (suffix)
            {
                case ".gz" or ".tgz" or ".taz":
                    gzip = true;
                    break;
                case ".Z" or ".taZ" or ".bz2" or ".tbz" or ".tbz2" or ".tz2" or ".lz" or ".lzma" or ".tlz"
                    or ".lzo" or ".xz" or ".txz" or ".zst" or ".tzst":
                    return Invalid(invocation, $"tar: unsupported compression suffix '{suffix}'\n");
            }
        }
        DateTimeOffset? mtime = null;
        if (args.ModificationTimes.Length != 0)
        {
            var now = TimeProvider.System.GetUtcNow();
            foreach (var date in args.ModificationTimes)
            {
                if (!DateExpression.TryParse(date, now, out var stamp) || stamp.NanosecondsWithinTick != 0)
                    return Invalid(invocation, $"tar: invalid or unrepresentable modification time '{date}'\n");
                mtime = stamp.Value;
            }
            if (format == TarEntryFormat.Ustar && mtime is { } time && !CreationSettings.FitsUstar(time))
                return Invalid(invocation, "tar: modification time out of range for ustar\n");
        }
        var creation = new CreationSettings(format, args.Posix || args.Formats.Length > 0, mtime, args.IgnoreFailedRead);
        var listing = new Listing(detail, style, args.NumericOwner);
        return new Tar(mode, creation, listing, extraction, sources, archive, gzip, args.IgnoreZeros, occurrence, order, invocation, options);
    }

    private async Task<int> ReadArchiveAsync(
        IShellHost host, ReadSelection selection, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        var opened = _archive is { } archive
            ? await host.OpenFileAsync(archive.Lookup, ct).ConfigureAwait(false)
            : FileOpenResult.Opened(_stdIn, readSize: null);

        if (opened.FileDescriptor is not { } descriptor)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar",
                _archive?.Display ?? ReadOnlyMemory<byte>.Empty, opened.Error), ct).ConfigureAwait(false);
            return 1;
        }

        var completed = false;
        await using var input = new HostDescriptorReadStream(host, descriptor, ct);
        OperationError? closeError = null;
        var exitCode = await ProcessArchiveAsync().ConfigureAwait(false);
        if (closeError is { } closeFailure)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, closeFailure), ct).ConfigureAwait(false);
            return 1;
        }
        return exitCode;

        async Task<int> ProcessArchiveAsync()
        {
            try
            {
                if (_archive is not null && !_gzip)
                    await input.EnableRandomAccessAsync(host.MemoryBudget, ct).ConfigureAwait(false);
                // Probe at most one TAR record. A short read can split the gzip magic.
                const int recordSize = 512;
                using var prefixMemory = host.MemoryBudget.Reserve(recordSize);
                var prefix = new byte[recordSize];
                var count = await input.ReadAtLeastAsync(prefix, 2, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (count == 0)
                {
                    await diagnostics.WriteAsync("tar: This does not look like a tar archive\n", ct).ConfigureAwait(false);
                    return 2;
                }
                var gzip = count >= 2 && prefix[0] == 0x1f && prefix[1] == 0x8b;
                if (gzip && !_gzip && _archive == null)
                {
                    await diagnostics.WriteAsync("tar: Archive is compressed. Use -z option\n", ct).ConfigureAwait(false);
                    return 2;
                }

                var rewind = input.CanSeek && !input.ReadFailure.IsError;
                if (rewind)
                    input.Position = 0;
                using var replay = rewind ? null : ReplayPrefix(input, prefix.AsMemory(0, count));
                var archiveInput = replay ?? input;
                using var decompressed = _gzip || gzip ? new GzipReadStream(archiveInput) : null;
                using var reader = new TarMetadataReader((Stream?)decompressed ?? archiveInput, host.MemoryBudget, _ignoreZeros);
                var result = await ReadMembersAsync(host, reader, selection, diagnostics, decompressed, ct).ConfigureAwait(false);
                input.ReadFailure.ThrowIfError();
                completed = result == 0;
                return result;
            }
            catch (ShellDescriptorReadException exception)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar",
                    _archive?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (MemoryBudgetExceededException)
            {
                return await ErrorAsync(diagnostics, "tar: shared memory budget exhausted\n", ct).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                await diagnostics.WriteAsync(input.ReadFailure.Error is { } error
                    ? ShellToolErrors.FormatReadError("tar", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, error)
                    : Utf8Text.Encode($"tar: {ex.Message}\n"), ct).ConfigureAwait(false);
                return 1;
            }
            catch (IOException ex) { return await ErrorAsync(diagnostics, $"tar: {ex.Message}\n", ct).ConfigureAwait(false); }
            finally
            {
                if (_archive is not null)
                    // Release the owned archive descriptor even after a canceled read.
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
            }
        }
    }

    // The returned adapter borrows both the prefix and the archive stream.
    private static HostDescriptorReadStream ReplayPrefix(Stream input, ReadOnlyMemory<byte> prefix) =>
        new(async (buffer, token) =>
        {
            if (!prefix.IsEmpty)
            {
                var length = Math.Min(prefix.Length, buffer.Length);
                prefix[..length].CopyTo(buffer);
                prefix = prefix[length..];
                return ByteReadResult.Success(length, reachedEoF: false);
            }
            var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            return count == 0 ? ByteReadResult.EndOfFile : ByteReadResult.Success(count, reachedEoF: false);
        }, CancellationToken.None);

    private async Task<int> ReadMembersAsync(
        IShellHost host, TarMetadataReader reader, ReadSelection selection,
        ShellDiagnosticWriter diagnostics, GzipReadStream? decompressed, CancellationToken ct)
    {
        using var matchMemory = new MemoryCapacity(host.MemoryBudget, 0);
        var matcher = new MemberMatcher(selection, _occurrence, matchMemory, ct);
        using var backups = _extraction.Backup is { } options ? new BackupNames(options, host.MemoryBudget) : null;
        var failed = false;
        while (await reader.GetNextEntryAsync(ct).ConfigureAwait(false) is { } entry)
        {
            if (!matcher.Selected(entry.Name, out var directory))
                continue;
            if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, entry.Name))
                return await ErrorAsync(diagnostics, $"tar: member {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);
            if (selection.Excludes.Count > 0 && selection.Excludes.Matches(entry.Name.AsSpan(), includeAncestors: true, ct))
                continue;
            if (_mode == Mode.Extract)
            {
                switch (await ExtractEntryAsync(host, entry, directory, diagnostics, backups, ct).ConfigureAwait(false))
                {
                    case ExtractionResult.Omitted: continue;
                    case ExtractionResult.Kept: failed = true; break;
                    case ExtractionResult.Closed: return failed ? 2 : 0;
                    case ExtractionResult.Failed: return 1;
                }
            }

            var report = await ReportEntryAsync(host, diagnostics, entry, ct).ConfigureAwait(false);
            if (!report.CanAcceptMore)
                return report.IsError ? 1 : failed ? 2 : 0;
        }

        // TarReader stops at the zero record, before the gzip footer. Only drain
        // after normal archive completion, never after early output closure.
        if (decompressed != null)
        {
            const int drainBufferSize = 8192;
            using var memory = host.MemoryBudget.Reserve(drainBufferSize);
            await decompressed.CopyToAsync(Stream.Null, drainBufferSize, ct).ConfigureAwait(false);
        }

        failed |= await matcher.ReportMissingAsync(diagnostics).ConfigureAwait(false);
        if (!failed)
            return 0;
        await diagnostics.WriteAsync("tar: Exiting with failure status due to previous errors\n", ct).ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> ErrorAsync(ShellDiagnosticWriter diagnostics, string message, CancellationToken ct)
    {
        await diagnostics.WriteAsync(message, ct).ConfigureAwait(false);
        return 1;
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsTarName(string name) => name is "tar" || name.EndsWith("/tar", StringComparison.Ordinal);
    private enum Mode { None, Create, Extract, List, Append, Update, Delete }

    // TarWriter requires seekable entry streams when its archive output is not seekable.
    // The host stream is forward-only, but the metadata gives TarWriter the length it needs.
    private sealed class LengthAwareReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private long _position;

        public LengthAwareReadStream(Stream inner, long length)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            _inner = inner;
            _length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (count == 0 || remaining == 0)
                return 0;

            var read = _inner.Read(buffer, offset, (int)Math.Min(count, remaining));
            if (read == 0)
                throw new EndOfStreamException("The file changed while it was being archived.");
            _position += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken)
        {
            var remaining = _length - _position;
            if (buffer.IsEmpty || remaining == 0)
                return 0;

            var read = await _inner.ReadAsync(
                    buffer[..(int)Math.Min(buffer.Length, remaining)],
                    cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("The file changed while it was being archived.");
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target != _position)
                throw new NotSupportedException("The host-backed archive entry cannot seek.");
            return _position;
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
