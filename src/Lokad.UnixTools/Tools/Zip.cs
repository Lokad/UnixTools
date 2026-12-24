using System;
using Lokad.UnixTools.Hosting.Exceptions;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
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

namespace Lokad.UnixTools.Tools;

[Arguments("Creates or updates ZIP archives.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record ZipArgs
{
    [Argument("Replace newer files and add new names.", Short = 'u', Long = "update", AllowRepeated = true)]
    public bool Update { get; init; }
    [Argument("Replace newer files already in the archive.", Short = 'f', Long = "freshen", AllowRepeated = true)]
    public bool Freshen { get; init; }

    [Argument("Delete matching members from an existing archive.", Short = 'd', Long = "delete", AllowRepeated = true)]
    public bool Delete { get; init; }

    [Argument("Read newline-separated filenames from standard input.", Short = '@', AllowRepeated = true)]
    public bool NamesFromStdin { get; init; }

    [Argument("Require every input operand to match.", Long = "must-match", AllowRepeated = true)]
    public bool MustMatch { get; init; }

    [Argument("Omit directory entries.", Short = 'D', Long = "no-dir-entries", AllowRepeated = true)]
    public bool OmitDirectories { get; init; }

    [Argument("Recurse into directories.", Short = 'r', Long = "recurse", AllowRepeated = true)]
    public bool Recursive { get; init; }

    [Argument("Show uncompressed member sizes unless quiet.", Long = "display-usize", AllowRepeated = true)]
    public bool DisplaySize { get; init; }

    [Argument("Show one dot per 10 MiB of each input unless quiet.", Long = "display-dots", AllowRepeated = true)]
    public bool DisplayDots { get; init; }

    [Argument("Suppress creation progress (the default).", Short = 'q', Long = "quiet", AllowRepeated = true)]
    public bool Quiet { get; init; }

    [Argument("Store files by basename, without directory entries.", Short = 'j', Long = "junk-paths", AllowRepeated = true)]
    public bool JunkPaths { get; init; }

    [Argument("Store the given suffixes without deflation.", Short = 'n', Long = "suffixes", ConsumeNextValueVerbatim = true)]
    public string[] Suffixes { get; init; } = [];

    [Argument("Omit optional extra fields (already the default).", Short = 'X', Long = "strip-extra", AllowRepeated = true)]
    public bool StripExtra { get; init; }

    [Argument("Select compression level.", ShortNames = new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' },
        AllowRepeated = true)]
    public bool NumericLevel { get; init; }

    [Argument("Compression level from 0 (store) to 9 (best).", Long = "compression-level",
        ConsumeNextValueVerbatim = true)]
    public int? CompressionLevel { get; init; }

    [Argument("Include only matching members.", Short = 'i', Long = "include", ConsumeNextValueVerbatim = true)]
    public string[] Includes { get; init; } = [];

    [Argument("Exclude matching members.", Short = 'x', Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Excludes { get; init; } = [];

    [Argument("Archive file.", Name = "archive")]
    public string? ArchiveFile { get; init; }

    [Argument("Files or archive members.", Name = "path")]
    public string[] Paths { get; init; } = [];
}

/// <summary>A host-backed implementation of ZIP archive creation.</summary>
public sealed partial class Zip : IShellTool
{
    private const int EntryOverheadBytes = 512;
    private const int SnapshotOverheadBytes = 1024;

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: zip [OPTION]... ARCHIVE [FILE]...
        Creates or updates ZIP archives.

          -u, --update                  update newer members and add new names
          -f, --freshen                 update newer members only
          -d, --delete                  delete selected archive members without reading source files
          -r, --recurse                 recurse into directories
          -du, --display-usize          display uncompressed member sizes
          -dd, --display-dots           one progress dot per 10 MiB per file (two -d actions conflict)
          -q, --quiet                   suppress creation progress (the default)
          -j, --junk-paths              store files by basename, without directory entries
          -D, --no-dir-entries          omit directory entries, preserving file paths
          -l, --to-crlf                 convert LF to CR LF in text
          -ll, --from-crlf              convert CR LF to LF in text
          -n, --suffixes LIST           store files ending in these colon-separated suffixes
          -X, --strip-extra             omit optional extra fields (the default)
          -MM, --must-match             require every input operand to match
          -i, --include PATTERN...      include only matching members
          -x, --exclude PATTERN...      exclude matching members
          -@                           read newline-separated filenames from standard input
          -0 ... -9, --compression-level=LEVEL
                                         compression level from 0 (store) to 9 (best)
              --help                    display this help and exit

        Without file operands, -u and -f check existing names relative to the working directory.
        Missing inputs are skipped by default. Conflicting names fail before creation.
        Pattern lists end at the next option or a separate @. Attached patterns
        take one value. @FILE loads LF-delimited patterns. Wildcards may match
        across directory separators. With -j, only the last component of each
        pattern is matched against the full input name before storing its basename.
        Use - as ARCHIVE to write the archive to standard output.
        Use - as FILE to store stdin once in a member named -. Use ./- for a disk file.
        With -@, stdin supplies names first, leaving an empty - member if selected.
        """);

    private enum Action { Add, Update, Freshen, Delete }
    private readonly Action _action;
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly IReadOnlyList<string>? _deletePatterns;
    private readonly ResolvedPath? _archive;
    private readonly ShellPath _currentDirectory;
    private readonly bool _recursive;
    private readonly bool _junkPaths;
    private readonly bool _omitDirectories;
    private readonly bool _mustMatch;
    private readonly bool _displayDots;
    private readonly bool _displaySize;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdIn;
    private readonly bool _namesFromStdin;
    private readonly IReadOnlyList<string> _includes;
    private readonly IReadOnlyList<string> _excludes;

    private readonly UnixToolOptions _options;

    private Zip(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath? archive,
        ZipArgs args,
        CompressionLevel compressionLevel,
        LineConversion conversion,
        CommandInvocation invocation,
        UnixToolOptions options)
    {
        _options = options;
        _action = args.Update ? Action.Update : args.Freshen ? Action.Freshen : args.Delete ? Action.Delete : Action.Add;
        _paths = paths;
        _deletePatterns = args.Delete ? args.Paths : null;
        _archive = archive;
        _currentDirectory = invocation.CurrentDirectory;
        _recursive = args.Recursive;
        _junkPaths = args.JunkPaths;
        _omitDirectories = args.OmitDirectories || args.JunkPaths;
        _mustMatch = args.MustMatch;
        _displaySize = args.DisplaySize && !args.Quiet;
        _displayDots = args.DisplayDots && !args.Quiet;
        _includes = args.Includes;
        _excludes = args.Excludes;
        _conversion = conversion;
        _compressionLevel = compressionLevel;
        _suffixes = args.Suffixes.LastOrDefault() ?? ".Z:.zip:.zoo:.arc:.lzh:.arj";
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _stdIn = invocation.StdIn;
        _namesFromStdin = args.NamesFromStdin;
    }

    private readonly LineConversion _conversion;
    private readonly CompressionLevel _compressionLevel;
    private readonly string _suffixes;

    private CompressionLevel MemberCompression(string name)
    {
        if (_compressionLevel is CompressionLevel.NoCompression or CompressionLevel.SmallestSize)
            return _compressionLevel;
        var suffixes = _suffixes.AsSpan();
        foreach (var range in suffixes.SplitAny(":;"))
        {
            var suffix = suffixes[range];
            if (!suffix.IsEmpty && name.AsSpan().EndsWith(suffix, StringComparison.Ordinal))
                return CompressionLevel.NoCompression;
        }
        return _compressionLevel;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsZipName(invocation.CommandName))
            return null;

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(options.DescribeArchiveHelp(HelpMessage), invocation.StdOut, failureExitCode: 1);

        ZipArgs args;
        LineConversion conversion;
        int? level = null;
        var actions = 0;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (!TryExpandLists(textArguments, out var expanded, out conversion, out var error))
                return new Error(error, invocation, 16);
            var tokens = TextToolIO.TokenizeArguments<ZipArgs>(expanded);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                actions += token switch
                {
                    ShortArgSet set => set.Options.Count(flag => flag is 'd' or 'u' or 'f'),
                    LongArg { Name: "delete" or "update" or "freshen" } => 1,
                    _ => 0
                };
                if (actions > 1)
                    return new Error("zip: specify just one action\n"u8.ToArray(), invocation, 16);
                // -0 selects the store method independently of later deflate levels.
                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                        if (char.IsAsciiDigit(flag) && level != 0)
                            level = flag - '0';
                }
                else if (token is LongArgWithValue { Name: "compression-level" } option)
                {
                    if (!int.TryParse(option.Value, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var value) || value is < 0 or > 9)
                        return Invalid(invocation, "zip: compression level must be between 0 and 9\n");
                    if (level != 0)
                        level = value;
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<ZipArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(invocation, $"zip: {ex.Message}\n");
        }

        var newer = args.Update || args.Freshen;
        if ((args.ArchiveFile == null || args.Paths.Length == 0 && !args.NamesFromStdin && !newer)
            && (args.Includes.Length != 0 || args.Excludes.Length != 0))
            return new Error("zip: nothing to select from\n"u8.ToArray(), invocation, 16);
        if (args.ArchiveFile is null)
            return Invalid(invocation, "zip: missing archive operand\n");

        // A rejected input must not turn a filtered update into an implicit
        // update of every member. Delete operands are archive patterns.
        var paths = args.Delete ? [] : new ResolvedPath[args.Paths.Length];
        for (var index = 0; index < paths.Length; index++)
            if (!PathResolution.TryResolveArgument(args.Paths[index], invocation.CurrentDirectory, out paths[index]))
                return new Error("zip: invalid input path\n"u8.ToArray(), invocation, args.MustMatch ? 18 : 12);
        if (paths.Length == 0 && !args.NamesFromStdin && actions == 0)
            return Invalid(invocation, "zip: Nothing to do\n");

        if (!ZipArchiveOperations.TryResolveOutput(args.ArchiveFile, invocation.CurrentDirectory, out var archive))
            return Invalid(invocation, "zip: invalid archive path\n");
        if (actions != 0 && (archive == null || archive.Value.Absolute.Equals(FileDescriptor.DevNullPath)))
            return new Error("zip: action requires a named archive\n"u8.ToArray(), invocation, 16);
        var compressionLevel = level switch
        {
            0 => CompressionLevel.NoCompression,
            >= 1 and <= 5 => CompressionLevel.Fastest,
            9 => CompressionLevel.SmallestSize,
            _ => CompressionLevel.Optimal
        };

        return new Zip(paths, archive, args, compressionLevel, conversion, invocation, options);

        // Only a separate -i/-x value starts a list. Normalize each additional
        // pattern into one occurrence for the generated option binder.
        static bool TryExpandLists(IReadOnlyList<string> words, out List<string> result,
            out LineConversion conversion, out ReadOnlyMemory<byte> error)
        {
            conversion = LineConversion.None;
            error = default;
            var mustMatch = false;
            var displayDots = false;
            var displaySize = false;
            result = new List<string>(words.Count);
            for (var index = 0; index < words.Count; index++)
            {
                var option = words[index];
                // Recognize two-letter flags in the original group. Stripping MM
                // first could turn two conflicting actions in -dMMd into -dd.
                if (option is "--display-usize" or "--display-usize-")
                {
                    displaySize = option == "--display-usize";
                    continue;
                }
                if (option == "--display-dots-")
                    continue;
                if (option is "--to-crlf" or "--from-crlf")
                {
                    conversion = option == "--to-crlf" ? LineConversion.ToCrlf : LineConversion.FromCrlf;
                    continue;
                }
                if (option.Length > 1 && option[0] == '-' && option[1] != '-')
                {
                    StringBuilder? remaining = null;
                    var start = 0;
                    for (var i = 1; i < option.Length && option[i] is not ('i' or 'x' or 'n'); i++)
                    {
                        var first = option[i];
                        // Removing a prefix must never turn a malformed group
                        // such as -dd--delete into a valid long option.
                        if (first == '-')
                        {
                            error = "zip: invalid '-' in short option group\n"u8.ToArray();
                            return false;
                        }
                        if (first == 'l')
                        {
                            remaining ??= new StringBuilder(option.Length);
                            remaining.Append(option, start, i - start);
                            if (i + 1 < option.Length && option[i + 1] == 'l')
                            {
                                conversion = LineConversion.FromCrlf;
                                i++;
                            }
                            else
                                conversion = LineConversion.ToCrlf;
                            start = i + 1;
                            continue;
                        }
                        if (i + 1 == option.Length)
                            continue;
                        var pair = option.AsSpan(i, 2);
                        if (pair is not ("MM" or "dd" or "du"))
                            continue;
                        remaining ??= new StringBuilder(option.Length);
                        remaining.Append(option, start, i - start);
                        i++;
                        var negate = first == 'd' && i + 1 < option.Length && option[i + 1] == '-';
                        if (negate)
                            i++;
                        switch (pair)
                        {
                            case "MM": mustMatch = true; break;
                            case "dd": displayDots |= !negate; break;
                            case "du": displaySize = !negate; break;
                        }
                        start = i + 1;
                    }
                    if (remaining != null)
                    {
                        option = remaining.Append(option, start, option.Length - start).ToString();
                        if (option == "-")
                            continue;
                    }
                }
                result.Add(option);
                if (option == "--")
                {
                    while (++index < words.Count)
                        result.Add(words[index]);
                    break;
                }
                var valueIndex = option.Length > 1 && option[0] == '-' && option[1] != '-'
                    ? option.AsSpan(1).IndexOfAny('i', 'x', 'n') : -1;
                if ((option is "--compression-level" or "--suffixes" ||
                    valueIndex >= 0 && valueIndex == option.Length - 2 && option[^1] == 'n') && index + 1 < words.Count)
                {
                    result.Add(words[++index]);
                    continue;
                }
                var flag = option switch
                {
                    "--include" => "-i",
                    "--exclude" => "-x",
                    _ when valueIndex >= 0 && valueIndex == option.Length - 2 && option[^1] != 'n'
                        => option[^1] == 'i' ? "-i" : "-x",
                    _ => null
                };
                if (flag == null)
                    continue;
                if (++index == words.Count || words[index] == "@")
                {
                    error = "zip: missing pattern for -i or -x\n"u8.ToArray();
                    return false;
                }
                result.Add(words[index]);
                while (index + 1 < words.Count && !words[index + 1].StartsWith('-'))
                {
                    if (words[++index] == "@")
                        break;
                    result.Add(flag);
                    result.Add(words[index]);
                }
            }
            // Emit each resolved flag once, before any end-of-options marker.
            if (mustMatch)
                result.Insert(0, "--must-match");
            if (displayDots)
                result.Insert(0, "--display-dots");
            if (displaySize)
                result.Insert(0, "--display-usize");
            return true;
        }
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        ExecuteAsync(host, TimeProvider.System, cancellationToken);

    internal async Task<int> ExecuteAsync(IShellHost host, TimeProvider clock, CancellationToken ct)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var newer = _action is Action.Update or Action.Freshen;
        var matchExisting = newer && _paths.Count == 0 && !_namesFromStdin;
        var memberPatterns = new List<string>();
        IReadOnlyList<ResolvedPath> paths;
        int? stdinPosition = null;
        try
        {
            IReadOnlyList<ResolvedPath> inputs = _paths;
            if (_namesFromStdin && _deletePatterns == null)
            {
                if (!memory.TryResize((long)ArchiveFileLists.FileListPathOverheadBytes * _paths.Count))
                    return await ReportAsync("zip: shared memory budget exhausted\n", ct).ConfigureAwait(false);
                var listedPaths = new List<ResolvedPath>();
                if (await ArchiveFileLists.VisitAsync(host, TextInputOperand.StandardInput, (byte)'\n',
                        (_, path) => listedPaths.Add(path), ResolvedPath.FromDirectory(_currentDirectory),
                        _stdIn, _stdOut, _stdErr, "zip", memory, ct)
                    .ConfigureAwait(false) != ArchiveListResult.Completed)
                    return 1;
                // Info-ZIP processes the list before the command-line names.
                listedPaths.AddRange(_paths);
                inputs = listedPaths;
            }
            if (inputs.Count > 0 && (newer || inputs.Any(p => p.Display.Span.SequenceEqual("-"u8))))
            {
                var literals = new List<ResolvedPath>(inputs.Count);
                foreach (var input in inputs)
                {
                    if (input.Display.Span.SequenceEqual("-"u8))
                        stdinPosition ??= literals.Count;
                    else if (newer && input.Display.Span.IndexOfAny((byte)'*', (byte)'?', (byte)'[') >= 0)
                        memberPatterns.Add(Utf8Text.Decode(input.Display));
                    else
                        literals.Add(input);
                }
                inputs = literals;
                matchExisting = memberPatterns.Count > 0;
            }
            if (inputs.Count == 0 && stdinPosition == null && _deletePatterns == null && !matchExisting)
                return await NothingSelectedAsync().ConfigureAwait(false);

            // A nonrecursive directory never covers an explicit child. Strict
            // selection must also resolve descendants that could be missing.
            paths = await PathResolution.PruneCreatePathsAsync(host, inputs,
                pruneDescendants: _recursive && !_mustMatch, ct).ConfigureAwait(false);
            // Pruning keeps the original path objects in order. Locate the
            // stream between surviving roots without treating it as a file.
            if (stdinPosition is { } before && inputs.Count != paths.Count)
            {
                var kept = 0;
                for (var index = 0; index < before && kept < paths.Count; index++)
                    if (paths[kept].Lookup == inputs[index].Lookup)
                        kept++;
                stdinPosition = kept;
            }
            if (_archive is { } outputArchive)
            {
                if (await PathResolution.CheckMutationParentAsync(host, outputArchive.Lookup, outputArchive.Absolute, ct)
                        .ConfigureAwait(false) is { } error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", outputArchive.Display, error), ct).ConfigureAwait(false);
                    return 1;
                }
                foreach (var path in paths)
                {
                    if (path.Absolute.IsRoot || !path.Absolute.IsEqualToOrParentOf(outputArchive.Absolute))
                        continue;
                    if (_omitDirectories && !_recursive
                        && (await host.GetPathInfoAsync(path.Lookup, FilePathInfoRequest.KindOnly, ct).ConfigureAwait(false)).Kind
                            == FilePathKind.Directory)
                        continue;
                    return await ReportAsync("zip: archive file is inside an input path\n", ct).ConfigureAwait(false);
                }
            }
        }
        catch (IOException ex)
        {
            return await ReportAsync($"zip: {ex.Message}\n", ct).ConfigureAwait(false);
        }
        var creation = new ArchiveCreation(host, "zip", _archive, diagnostics, ct);
        ZipMemberSelection? filters = null;
        var allowEmptyArchive = false;
        if (_includes.Count != 0 || _excludes.Count != 0)
        {
            var includes = await ExpandPatternsAsync(_includes).ConfigureAwait(false);
            if (includes == null)
                return 18;
            var excludes = await ExpandPatternsAsync(_excludes).ConfigureAwait(false);
            if (excludes == null)
                return 18;
            filters = new ZipMemberSelection(includes, excludes, ignoreCase: false, ct);
            allowEmptyArchive = includes.Count != 0;
        }

        // Snapshot names and references, never the input payloads. Complete
        // discovery before claiming an output or creating an update sibling.
        var prepared = new Dictionary<string, SourceMember>(StringComparer.Ordinal);
        // A streamed archive owns stdout, even when stderr aliases it.
        ShellDiagnosticWriter? progress = null;
        if ((_displayDots || _displaySize) && (_archive != null || _stdOut != _stdErr))
            progress = _archive == null || _stdOut == _stdErr ? diagnostics : new ShellDiagnosticWriter(host, _stdOut);
        var sizes = _displaySize ? progress : null;
        byte[]? copyBuffer = null;
        if (_deletePatterns != null && _archive is { } original)
        {
            var names = new List<string>(_deletePatterns.Count);
            foreach (var pattern in _deletePatterns)
                AddPattern(pattern);
            if (_namesFromStdin && await ArchiveFileLists.ReadRecordsAsync(host, TextInputOperand.StandardInput,
                    (byte)'\n', AddPattern, 0, _stdIn, _stdOut, _stdErr, "zip", memory, ct).ConfigureAwait(false) != ArchiveListResult.Completed)
                return 1;
            if (names.Count == 0)
                return await NothingSelectedAsync().ConfigureAwait(false);
            var deletion = new Deletion(new ZipMemberSelection(names, [], false, ct), filters, sizes);
            return await UpdateAsync(host, original, diagnostics, memory, prepared, deletion, null, WriteEntryAsync, ct)
                .ConfigureAwait(false);

            string? AddPattern(string pattern)
            {
                var value = pattern.AsSpan().TrimStart('/');
                while (value.StartsWith("./", StringComparison.Ordinal))
                    value = value[2..].TrimStart('/');
                if (!value.IsEmpty)
                    names.Add(value.ToString());
                return null;
            }
        }

        if (_conversion != LineConversion.None || _displayDots && progress != null)
        {
            const int bufferSize = 64 * 1024;
            if (!memory.TryResize(memory.Bytes + bufferSize))
                return await ReportAsync("zip: shared memory budget exhausted\n", ct).ConfigureAwait(false);
            copyBuffer = new byte[bufferSize];
        }

        var failureStatus = 1;
        try
        {
            if (!await PrepareInputsAsync(paths, _recursive, fromArchive: false).ConfigureAwait(false))
                return failureStatus;
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            return await ReportAsync($"zip: {error.Message}\n", ct).ConfigureAwait(false);
        }
        if (prepared.Count == 0 && !matchExisting && (!allowEmptyArchive || newer))
            return await NothingSelectedAsync().ConfigureAwait(false);

        async Task<int> NothingSelectedAsync()
        {
            if (!newer)
                await diagnostics.WriteAsync("zip: Nothing to do\n", ct).ConfigureAwait(false);
            return 12;
        }

        async Task<IReadOnlyList<string>?> ExpandPatternsAsync(IReadOnlyList<string> source)
        {
            var flattenPatterns = _junkPaths && _action != Action.Delete;
            if (!source.Any(pattern => pattern.StartsWith('@') || flattenPatterns && pattern.Contains('/')))
                return source;
            var expanded = new List<string>(source.Count);
            foreach (var pattern in source)
            {
                ct.ThrowIfCancellationRequested();
                if (!pattern.StartsWith('@'))
                {
                    if (AddPattern(pattern) is { } problem)
                    {
                        await ReportAsync($"zip: {problem}\n", ct).ConfigureAwait(false);
                        return null;
                    }
                }
                else
                {
                    if (!PathResolution.TryResolveReadArgument(pattern[1..], _currentDirectory, out var path))
                    {
                        await ReportAsync("zip: invalid pattern file\n", ct).ConfigureAwait(false);
                        return null;
                    }
                    if (await ArchiveFileLists.ReadRecordsAsync(host, new TextInputOperand(path), (byte)'\n',
                            AddPattern, 0, _stdIn, _stdOut, _stdErr, "zip", memory, ct)
                        .ConfigureAwait(false) != ArchiveListResult.Completed)
                        return null;
                }
            }
            return expanded;

            string? AddPattern(string pattern)
            {
                // Info-ZIP applies -j to the pattern itself, but tests it
                // against the complete source name before flattening entries.
                if (flattenPatterns && pattern.LastIndexOf('/') is var slash && slash >= 0)
                {
                    if (!memory.TryResize(memory.Bytes + 48L + 2L * (pattern.Length - slash - 1)))
                        return "shared memory budget exhausted";
                    pattern = pattern[(slash + 1)..];
                }
                expanded.Add(pattern);
                return null;
            }
        }

        var descriptor = _stdOut;
        if (_archive is { } archivePath)
        {
            if (_action == Action.Freshen || matchExisting && prepared.Count == 0)
                return await UpdateAsync(host, archivePath, diagnostics, memory, prepared, null,
                    PrepareUpdatesAsync, WriteEntryAsync, ct).ConfigureAwait(false);

            // New files must be claimed exclusively. Open an existing archive for
            // reading only, then build its replacement in a separate sibling.
            var device = archivePath.Absolute.Equals(FileDescriptor.DevNullPath);
            var opened = await host.OpenWritableFileAsync(archivePath.Lookup, WritableFileOpenMode.WriteTruncate,
                device ? FileCreationMode.OpenExisting : FileCreationMode.CreateNew,
                FileWriteRetention.AllowInMemory, ct).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } output)
            {
                if (!device && opened.Error is { Kind: OperationErrorKind.AlreadyExists })
                {
                    if (prepared.Count == 0)
                        return await NothingSelectedAsync().ConfigureAwait(false);
                    return await UpdateAsync(host, archivePath, diagnostics, memory, prepared, null, newer ? PrepareUpdatesAsync : null, WriteEntryAsync, ct)
                        .ConfigureAwait(false);
                }
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display, opened.Error), ct).ConfigureAwait(false);
                return 1;
            }
            descriptor = output;
        }

        return await creation.WriteAsync(descriptor, GenerateAsync).ConfigureAwait(false);

        async Task<bool> GenerateAsync(Stream output)
        {
            var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            var completed = false;
            try
            {
                foreach (var member in prepared.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!await WriteEntryAsync(archive, member, Action.Add).ConfigureAwait(false))
                        return false;
                }
                completed = true;
                return completed;
            }
            finally
            {
                ResourceCleanup.Dispose(archive, operationFailed: !completed);
            }
        }

        async Task<int> PrepareUpdatesAsync(ZipArchive original)
        {
            if (matchExisting)
            {
                var selected = memberPatterns.Count > 0 ? new ZipMemberSelection(memberPatterns, [], false, ct) : null;
                var candidates = new List<ResolvedPath>();
                foreach (var entry in original.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = entry.FullName;
                    if (prepared.ContainsKey(name) || selected != null && !selected.Select(name, ct)
                        || filters != null && !filters.Select(name, ct))
                        continue;
                    // Archive names are untrusted. Never turn absolute paths or parent
                    // traversals into host requests, even for an implicit update.
                    if (!PathResolution.FitsPathLimits(_currentDirectory.Path, name)
                        || ArchiveMemberPath.TryResolveMember(name, _currentDirectory) is not { } absolute
                        || absolute.Equals(_currentDirectory))
                        return await ReportAsync($"zip: unsafe member name {name}\n", ct).ConfigureAwait(false);
                    if (absolute.Equals(_archive?.Absolute))
                        continue;
                    memory.Grow(256L + 10L * absolute.Path.Length);
                    candidates.Add(new ResolvedPath(Utf8Text.Encode(name), absolute)
                        .WithLinkFollowing(FileLinkFollowing.NoFollow));
                }
                if (_mustMatch && selected != null && await selected.ReportMissingAsync("zip", diagnostics, ct).ConfigureAwait(false))
                    return 18;
                if (!await PrepareInputsAsync(candidates, recursive: false, fromArchive: true).ConfigureAwait(false))
                    return failureStatus;
            }

            // Compare DOS wall-clock fields in UTC, independent of the local offset
            // that ZipArchive attaches when reading a timestamp.
            foreach (var entry in original.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (prepared.TryGetValue(entry.FullName, out var source)
                    && ZipTimestamp(source.ModifiedAt).DateTime <= entry.LastWriteTime.DateTime)
                    prepared.Remove(entry.FullName);
            }
            if (_action == Action.Freshen)
            {
                foreach (var name in prepared.Keys)
                    if (original.GetEntry(name) == null)
                        prepared.Remove(name);
            }
            return prepared.Count == 0 ? 12 : 0;
        }

        async Task<bool> PrepareInputsAsync(IReadOnlyList<ResolvedPath> roots, bool recursive, bool fromArchive)
        {
            var members = new ArchiveMemberSelector(roots, _currentDirectory, recursive, _archive?.Absolute,
                _junkPaths ? ArchiveMemberNaming.FileNamesOnly : ArchiveMemberNaming.PreservePaths);

            if (fromArchive || stdinPosition is not { } position || filters != null && !filters.Select("-", ct))
                return await WalkAsync(roots).ConfigureAwait(false);

            if (position > 0 && !await WalkAsync(roots.Take(position)).ConfigureAwait(false))
                return false;
            if (prepared.ContainsKey("-"))
            {
                failureStatus = 16;
                await ReportAsync("zip: conflicting archive member: -\n", ct).ConfigureAwait(false);
                return false;
            }
            if (!memory.TryResize(memory.Bytes + EntryOverheadBytes + 128))
            {
                await ReportAsync("zip: shared memory budget exhausted\n", ct).ConfigureAwait(false);
                return false;
            }
            prepared.Add("-", new StandardInputMember(clock.GetUtcNow()));
            return position == roots.Count || await WalkAsync(roots.Skip(position)).ConfigureAwait(false);

            Task<bool> WalkAsync(IEnumerable<ResolvedPath> batch) =>
                FileTreeWalker.WalkAsync(host, batch, VisitAsync, MissingAsync, StopAsync, FileSizeRequest.KnownOnly, ct);

            Task<bool> MissingAsync(ResolvedPath path, OperationError error)
            {
                // A failed traversal through ".." must not be hidden by another
                // spelling of the normalized path.
                if (PathResolution.GetTraversalKey(path.Lookup, path.Absolute) != path.Absolute.Path)
                    return StopAsync(path, error);
                if (!_mustMatch)
                    return Task.FromResult(true);
                failureStatus = 18;
                return StopAsync(path, error);
            }

            async Task<bool> StopAsync(ResolvedPath path, OperationError error)
            {
                await ReportAsync($"zip: {path.Absolute.Path}: {error.Message}", ct).ConfigureAwait(false);
                return false;
            }

            async Task<FileTreeVisit> VisitAsync(ResolvedPath root, FileTreeEntry entry)
            {
                if (!await AddEntryAsync(root, entry).ConfigureAwait(false))
                    return FileTreeVisit.Stop;
                return recursive ? FileTreeVisit.Continue : FileTreeVisit.SkipChildren;
            }

            async Task<bool> AddEntryAsync(ResolvedPath root, FileTreeEntry entry)
            {
                var sourceName = ArchiveMemberPath.GetArchiveName(root, entry.Path, _currentDirectory);
                // Omitted directory members must still bound recursive traversal.
                if (_omitDirectories && recursive && entry.IsDirectory
                    && !PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, sourceName.Span))
                    return await RejectAsync($"input {PathResolution.PathLimitMessage}").ConfigureAwait(false);
                if (_omitDirectories && entry.IsDirectory)
                    return true;
                string? selectedName = null;
                if (!fromArchive && filters != null && !sourceName.IsEmpty)
                {
                    selectedName = entry.IsDirectory ? string.Concat(sourceName.Span, "/") : sourceName.ToString();
                    if (!filters.Select(selectedName, ct))
                        return true;
                }
                var name = _junkPaths && !entry.IsDirectory ? entry.Path.FileName.AsMemory() : sourceName;
                var selection = await members.SelectAsync(host, root, entry, name, ct).ConfigureAwait(false);
                if (selection == ArchiveMemberSelection.Skip)
                    return true;
                if (selection == ArchiveMemberSelection.Conflict)
                    return await ConflictAsync().ConfigureAwait(false);

                if (!entry.IsDirectory && _options.RejectsArchiveMember(entry.Path.Path))
                    return await RejectAsync($"{_options.ArchiveRejectionMessage}: {entry.Path.Path}").ConfigureAwait(false);

                if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, name.Span))
                    return await RejectAsync($"member {PathResolution.PathLimitMessage}").ConfigureAwait(false);

                var suffixLength = entry.IsDirectory ? 1 : 0;
                // The shared path limit also keeps UTF-8 names below ZIP's 65,535-byte limit.
                var encodedNameBytes = Encoding.UTF8.GetByteCount(name.Span) + suffixLength;
                var nameBytes = sizeof(char) * (name.Length + suffixLength) + encodedNameBytes;
                var memberName = !_junkPaths && selectedName != null ? selectedName
                    : entry.IsDirectory ? string.Concat(name.Span, "/") : name.ToString();
                // Implicit sources were derived from untrusted archive names. A
                // changed kind or -j must not introduce a different stored name.
                if (fromArchive && (entry.IsDirectory != root.Display.Span.EndsWith("/"u8) || _junkPaths && root.Display.Span.Contains((byte)'/')))
                    return true;
                if (prepared.TryGetValue(memberName, out var previous))
                {
                    if (previous is FileMember file && (entry.IsDirectory || file.Entry.Lookup == entry.Lookup
                        || entry.Metadata.Identity is { } identity && file.Entry.Metadata.Identity == identity))
                        return true;
                    return await ConflictAsync().ConfigureAwait(false);
                }

                // Account for the dictionary, captured paths, and ZipArchive's
                // own entry and encoded name, all retained until finalization.
                var bytes = SnapshotOverheadBytes + 4L * entry.Lookup.Path.Length + EntryOverheadBytes + nameBytes;
                if (!memory.TryResize(memory.Bytes + bytes))
                    return await RejectAsync("shared memory budget exhausted").ConfigureAwait(false);
                prepared.Add(memberName, new FileMember(memberName, root, entry));
                return true;

                Task<bool> ConflictAsync()
                {
                    failureStatus = 16;
                    return RejectAsync($"conflicting archive member: {name}");
                }

                async Task<bool> RejectAsync(string message)
                {
                    await ReportAsync($"zip: {message}\n", ct).ConfigureAwait(false);
                    return false;
                }
            }
        }

        async Task<bool> WriteEntryAsync(ZipArchive archive, SourceMember member, Action action)
        {
            if (sizes != null)
            {
                var size = member is FileMember { Entry.IsDirectory: false } source ? source.Entry.Metadata.Size : 0;
                if (!await WriteSizeAsync(sizes, diagnostics, action, member.Name, size, ct).ConfigureAwait(false))
                    return false;
            }
            var level = MemberCompression(member.Name);
            var zipEntry = archive.CreateEntry(member.Name, level);
            zipEntry.LastWriteTime = ZipTimestamp(member.ModifiedAt);
            ArchiveInputResult result;
            if (member is StandardInputMember)
            {
                // -@ already consumed stdin through EOF. Do not issue a second
                // read against a descriptor that might be a live stream.
                if (_namesFromStdin)
                    return true;
                result = await creation.CopyStandardInputAsync(_stdIn, CopyAsync).ConfigureAwait(false);
            }
            else
            {
                var file = (FileMember)member;
                if (file.Entry.IsDirectory)
                    return true;
                result = await creation.CopyAsync(file.Root, file.Entry, CopyAsync).ConfigureAwait(false);
            }
            if (progress?.Result.IsError == true)
            {
                if (progress != diagnostics)
                    await diagnostics.ReportOutputFailureAsync("zip", _stdOut, progress.Result, ct).ConfigureAwait(false);
                return false;
            }
            return result == ArchiveInputResult.Written;

            async Task CopyAsync(Stream input)
            {
                var target = zipEntry.Open();
                var readCompleted = false;
                try
                {
                    if (copyBuffer == null)
                    {
                        await input.CopyToAsync(target, ct).ConfigureAwait(false);
                        readCompleted = true;
                    }
                    else
                        readCompleted = await CopyPayloadAsync(input, target, level, copyBuffer, _displayDots ? progress : null, ct)
                            .ConfigureAwait(false);
                }
                finally
                {
                    ResourceCleanup.Dispose(target, operationFailed: !readCompleted);
                }
            }
        }

        async Task<int> ReportAsync(string message, CancellationToken token)
        {
            await diagnostics.WriteAsync(message, token).ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<bool> WriteSizeAsync(ShellDiagnosticWriter output, ShellDiagnosticWriter diagnostics,
        Action action, string name, long? size, CancellationToken token)
    {
        if (!output.Result.CanAcceptMore)
            return !output.Result.IsError;
        var verb = action switch
        {
            Action.Delete => "deleting",
            Action.Update => "updating",
            _ => "  adding"
        };
        var result = await output.WriteAsync($"{verb}: {name} ({DisplaySize(size)})\n", token).ConfigureAwait(false);
        if (result.IsError && output != diagnostics)
            await diagnostics.ReportOutputFailureAsync("zip", _stdOut, result, token).ConfigureAwait(false);
        return !result.IsError;

        static string DisplaySize(long? size)
        {
            if (size is not { } bytes)
                return "?";
            if (bytes < 1000)
                return bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // Info-ZIP truncates tenths and changes units at 1000.
            const string units = "KMGTPE";
            var unit = 0;
            var divisor = 1024L;
            while (bytes / divisor >= 1000)
            {
                unit++;
                divisor *= 1024;
            }
            var whole = bytes / divisor;
            return whole < 10
                ? FormattableString.Invariant($"{whole}.{(long)((decimal)(bytes % divisor) * 10 / divisor)}{units[unit]}")
                : FormattableString.Invariant($"{whole}{units[unit]}");
        }
    }

    // Info-ZIP rounds an odd whole second up to the next DOS two-second unit.
    private static DateTimeOffset ZipTimestamp(DateTimeOffset modified)
    {
        if (modified <= ZipArchiveOperations.ZipEpoch)
            return ZipArchiveOperations.ZipEpoch;
        if (modified >= ZipArchiveOperations.ZipMaximumTimestamp)
            return ZipArchiveOperations.ZipMaximumTimestamp;
        return DateTimeOffset.FromUnixTimeSeconds(ZipArchiveOperations.DosSeconds(modified));
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsZipName(string name) => name is "zip" || name.EndsWith("/zip", StringComparison.Ordinal);
}
