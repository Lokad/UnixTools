using System;
using System.Collections.Generic;
using System.Globalization;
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
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;
using static Lokad.UnixTools.Tools.IgnoreFiles;

namespace Lokad.UnixTools.Tools;

[Arguments("Displays directory tree.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record TreeArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Max depth.", Short = 'L', ConsumeNextValueVerbatim = true)] public int? MaxDepth { get; init; }
    [Argument("Include hidden (dot) entries.", Short = 'a', AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Directories only.", Short = 'd', AllowRepeated = true)] public bool DirsOnly { get; init; }
    [Argument("Full path.", Short = 'f', AllowRepeated = true)] public bool FullPath { get; init; }
    [Argument("Ignore patterns (separate argument, pipe-separated).", Short = 'I', ConsumeNextValueVerbatim = true)] public string[] IgnorePatterns { get; init; } = [];
    [Argument("Include matching files (separate argument, pipe-separated).", Short = 'P', ConsumeNextValueVerbatim = true)]
    public string[] Patterns { get; init; } = [];
    [Argument("Render the listing and summary as JSON.", Short = 'J', AllowRepeated = true)]
    public bool Json { get; init; }
    [Argument("Remove empty branches after filtering.", Long = "prune", AllowRepeated = true)]
    public bool Prune { get; init; }
    [Argument("Write the listing to a file supplied as the next argument.", Short = 'o', ConsumeNextValueVerbatim = true)]
    public string? Output { get; init; }
    [Argument("Include descendants of matching directories.", Long = "matchdirs", AllowRepeated = true)]
    public bool MatchDirectories { get; init; }
    [Argument("Reverse the sort order.", Short = 'r', AllowRepeated = true)]
    public bool Reverse { get; init; }
    [Argument("Keep directory listing order.", Short = 'U', AllowRepeated = true)]
    public bool Unsorted { get; init; }
    [Argument("Use version order.", Short = 'v', AllowRepeated = true)]
    public bool Version { get; init; }
    [Argument("Sort by name, version, size, mtime or none.", Long = "sort", ConsumeNextValueVerbatim = true)]
    public string? Sort { get; init; }
    [Argument("Print control characters literally.", Short = 'N', AllowRepeated = true)] public bool Literal { get; init; }
    [Argument("Omit indentation and branches.", Short = 'i', AllowRepeated = true)] public bool NoIndent { get; init; }
    [Argument("Omit the final count.", Long = "noreport", AllowRepeated = true)] public bool NoReport { get; init; }
    [Argument("Show metadata before indentation.", Long = "metafirst", AllowRepeated = true)]
    public bool MetadataFirst { get; init; }
    [Argument("Show sizes in bytes.", Short = 's', AllowRepeated = true)] public bool ShowSize { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Disable color (plain output is the default).", Short = 'n', AllowRepeated = true)] public bool NoColor { get; init; }
    [Argument("Color (ignored).", Short = 'C', AllowRepeated = true)] public bool Color { get; init; }
    [Argument("Apply .gitignore and .git/info/exclude under each root.", Long = "gitignore", AllowRepeated = true)]
    public bool GitIgnore { get; init; }
    [Argument("Match -I and -P patterns without ASCII case distinctions.", Long = "ignore-case", AllowRepeated = true)] public bool IgnoreCase { get; init; }
    [Argument("Skip directories with more than N visible entries (zero disables).", Long = "filelimit", ConsumeNextValueVerbatim = true)] public string? FileLimit { get; init; }
    [Argument("Build a tree from LF-delimited paths in files, or stdin for the default operand.", Long = "fromfile", AllowRepeated = true)] public bool FromFile { get; init; }
    [Argument("Files first.", Long = "filesfirst", AllowRepeated = true)] public bool FilesFirst { get; init; }
    [Argument("Enclose names in double quotes.", Short = 'Q', AllowRepeated = true)] public bool Quote { get; init; }
    [Argument("Append file type indicators.", Short = 'F', AllowRepeated = true)] public bool Classify { get; init; }
    [Argument("Show modification times in UTC.", Short = 'D', AllowRepeated = true)] public bool ShowTime { get; init; }
    [Argument("Format modification times with strftime.", Long = "timefmt", ConsumeNextValueVerbatim = true)] public string? TimeFormat { get; init; }
    [Argument("Use UTF-8 or ASCII branches.", Long = "charset", ConsumeNextValueVerbatim = true)] public string? Charset { get; init; }
    [Argument("Sort by modification time, oldest first.", Short = 't', AllowRepeated = true)] public bool SortTime { get; init; }
    [Argument("Directories first.", Long = "dirsfirst", AllowRepeated = true)] public bool DirsFirst { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary>Lists a directory hierarchy, counting the visible entries across all operands.</summary>
public sealed partial class Tree : IShellTool
{
    private enum Order { Name, Version, Size, Modified, None }
    private readonly record struct Details(long? Size, DateTimeOffset ModifiedAt, FileAccessRights Access)
    {
        public Details(FileMetadata metadata) : this(metadata.Size, metadata.ModifiedAt, metadata.EffectiveAccess) { }
    }
    private readonly record struct Node(ReadOnlyMemory<byte> Name, FilePathKind Kind, Details Details, List<Node>? Children)
    {
        public int? SkippedEntries { get; init; }
    }

    private string? Annotation(Node node, bool root)
    {
        if (root && (_args.FromFile ? node.Kind == FilePathKind.Missing :
                node.Kind != FilePathKind.Directory || Prune && node.SkippedEntries.HasValue))
            return "error opening dir";
        return node.SkippedEntries is { } count
            ? FormattableString.Invariant($"{count} entries exceeds filelimit, not opening dir") : null;
    }

    private bool Prune => _args.Prune && !_args.DirsOnly;
    private readonly int _fileLimit;
    private bool ShowSize => _args.ShowSize || _args.HumanSize;
    private readonly ResolvedPath? _destination;
    private readonly Order _order;
    private readonly TreeArgs _args;
    private readonly ResolvedPath[] _paths;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly Pattern[] _exclude;
    private readonly Pattern[] _include;
    private readonly bool _matchPaths;

    private Tree(TreeArgs args, Order order, ResolvedPath? destination, CommandInvocation invocation)
    {
        _args = args;
        _fileLimit = ParseLimit(args.FileLimit);
        _order = order;
        _destination = destination;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _paths = args.Paths.Length == 0 ? [Resolve(".")] : args.Paths.Select(p => Resolve(p.Raw)).ToArray();
        _exclude = Compile(args.IgnorePatterns);
        _include = Compile(args.Patterns);
        _matchPaths = _exclude.Any(p => p.FullPath) || _include.Any(p => p.FullPath);

        static int ParseLimit(string? value)
        {
            // tree reads the leading decimal digits and treats a nonpositive
            // or nonnumeric value as unlimited.
            var digits = value.AsSpan().TrimStart();
            if (!digits.IsEmpty && digits[0] == '+')
                digits = digits[1..];
            var end = digits.IndexOfAnyExceptInRange('0', '9');
            if (end >= 0)
                digits = digits[..end];
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit > 0
                ? limit : int.MaxValue;
        }

        ResolvedPath Resolve(string raw)
        {
            var path = PathResolution.ResolveReadArgument(raw, invocation.CurrentDirectory);
            if (!args.FullPath || !raw.EndsWith('/'))
                return path;
            var display = raw.TrimEnd('/');
            return path.WithDisplay(Utf8Text.Encode(display.Length == 0 ? "/" : display));
        }

        static Pattern[] Compile(string[] values) =>
            values.SelectMany(p => p.Length == 0 ? [""] : p.Split('|').Select(v => v.Length == 0 ? "*" : v))
                .Select(Pattern.Parse).ToArray();
    }

    /// <summary>Parses tree arguments, returning null for another command.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (invocation.CommandName != "tree" && !invocation.CommandName.EndsWith("/tree", StringComparison.Ordinal))
            return null;

        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            if (!TryExpandGroups(textArguments, out var expanded, out var error))
                return new Error(error, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<TreeArgs>(expanded);
            if (Parser.IsHelpRequested<TreeArgs>(tokens))
                return TextToolHelp.FromArguments<TreeArgs>("tree", invocation.StdOut, failureExitCode: 1);

            var order = Order.Name;
            var filesFirst = false;
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgWithValue { Name: 'L' } level &&
                    (!int.TryParse(level.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                        out var depth) || depth <= 0))
                    return new Error(Utf8Text.Encode("tree: Invalid level, must be greater than 0.\n"), invocation, 1);
                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                        order = flag switch { 'v' => Order.Version, 't' => Order.Modified, 'U' => Order.None, _ => order };
                }
                if (token is LongArg { Name: "dirsfirst" or "filesfirst" } grouping)
                    filesFirst = grouping.Name == "filesfirst";
                if (token is LongArgWithValue { Name: "sort" } sort)
                {
                    switch (sort.Value)
                    {
                        case "name": order = Order.Name; break;
                        case "mtime": order = Order.Modified; break;
                        case "size": order = Order.Size; break;
                        case "version": order = Order.Version; break;
                        case "none": order = Order.None; break;
                        default: return new Error(Utf8Text.Encode($"tree: invalid sort type '{sort.Value}'\n"), invocation, 1);
                    }
                }
                arguments.Add(token);
            }
            var args = Parser.ParseTokenized<TreeArgs>(new TokenizedArguments(arguments));
            args = args with
            {
                DirsFirst = !filesFirst && args.DirsFirst,
                FilesFirst = filesFirst,
                ShowTime = args.ShowTime || args.TimeFormat != null
            };
            if (args.TimeFormat is "")
                return new Error("tree: missing time format\n"u8.ToArray(), invocation, 1);
            ResolvedPath? destination = null;
            if (args.Output is { } output)
            {
                if (!PathResolution.TryResolveArgument(output, invocation.CurrentDirectory, out var path))
                    return new Error("tree: invalid output path\n"u8.ToArray(), invocation, 1);
                destination = path;
            }
            return new Tree(args, order, destination, invocation);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tree: {ex.Message}\n"), invocation, 1);
        }

        // tree -oi report takes the next word for -o and continues parsing i.
        // Only -L consumes digits inside a group (including -L1i).
        bool TryExpandGroups(IReadOnlyList<string> words, out List<string> expanded, out ReadOnlyMemory<byte> error)
        {
            expanded = new List<string>(words.Count);
            error = default;
            for (var index = 0; index < words.Count; index++)
            {
                var word = words[index];
                if (word == "--")
                {
                    for (; index < words.Count; index++)
                        expanded.Add(words[index]);
                    break;
                }
                if (word.Length < 2 || word[0] != '-' || word[1] == '-')
                {
                    expanded.Add(word);
                    if (word is "--sort" or "--charset" or "--timefmt" or "--filelimit" && index + 1 < words.Count)
                        expanded.Add(words[++index]);
                    continue;
                }

                var start = 1;
                for (var offset = 1; offset < word.Length; offset++)
                {
                    if (word[offset] is '=' or '-')
                    {
                        error = Utf8Text.Encode($"tree: Invalid argument -`{word[offset]}'.\n");
                        return false;
                    }
                    var takesValue = word[offset] is 'o' or 'I' or 'P' or 'L';
                    if (!takesValue && offset + 1 < word.Length)
                        continue;

                    var attached = word[offset] == 'L' && offset + 1 < word.Length && char.IsAsciiDigit(word[offset + 1]);
                    if (attached)
                        while (offset + 1 < word.Length && char.IsAsciiDigit(word[offset + 1]))
                            offset++;
                    if (start == 1 && offset + 1 == word.Length)
                        expanded.Add(word);
                    else
                    {
                        var length = offset - start + 1;
                        if (!invocation.TryChargeArgumentCopies(1L + length, out error))
                            return false;
                        expanded.Add(string.Concat("-", word.AsSpan(start, length)));
                    }
                    start = offset + 1;
                    if (takesValue && !attached)
                    {
                        if (++index >= words.Count)
                        {
                            error = Utf8Text.Encode($"tree: Missing argument to -{word[offset]} option.\n");
                            return false;
                        }
                        expanded.Add(words[index]);
                    }
                }
            }
            return true;
        }
    }

    /// <inheritdoc />
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        try
        {
            return await RunAsync(host, diagnostics, cancellationToken).ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException)
        {
            await diagnostics.WriteAsync("tree: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<int> RunAsync(IShellHost host, ShellDiagnosticWriter diagnostics, CancellationToken cancellationToken)
    {
        // Reserve the writer before any output can be truncated. The stdout writer is idle for -o
        // and relinquishes its buffer before the named writer receives it.
        using var reservation = host.MemoryBudget.Reserve(ShellOutputBuffer.TargetBufferSize);
        var storage = new byte[ShellOutputBuffer.TargetBufferSize];
        using var standard = new ShellOutputBuffer(host, _stdOut, storage, cancellationToken);
        var output = standard;
        using var retained = new MemoryCapacity(host.MemoryBudget, 0);
        // Filters never retain a path. Share this buffer across siblings and
        // recursive visits instead of allocating another full path per test.
        using var filterPath = !_args.FromFile && (_matchPaths || _args.GitIgnore)
            ? new ByteMemoryBuilder(0, host.MemoryBudget) : null;
        var prune = Prune;
        List<Node>? roots = _args.FromFile || prune || _args.Json || _destination.HasValue ? [] : null;
        var errors = 0;
        var now = _args.ShowTime && _args.TimeFormat == null ? TimeProvider.System.GetUtcNow() : default;
        var ascii = _args.Charset is { } charset && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
            && !charset.Equals("utf8", StringComparison.OrdinalIgnoreCase);
        var attributes = _args.ShowTime || _args.Classify && !_args.Json && !_args.DirsOnly;
        var rootRequest = ShowSize ? FilePathInfoRequest.MetadataWithExactSize :
            attributes ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
        var childRequest = ShowSize || _order == Order.Size ? FilePathInfoRequest.MetadataWithExactSize :
            attributes || _order == Order.Modified ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
        var ancestors = new List<bool>();
        long files = 0, directories = 0;
        var status = 0;
        foreach (var path in _paths)
        {
            if (!output.IsOpen)
                break;
            if (_args.FromFile && roots != null)
            {
                var list = await ReadPathListAsync(host, path, retained, cancellationToken).ConfigureAwait(false);
                if (list.Error is { } listError)
                    await DiagnoseAsync(path, listError).ConfigureAwait(false);
                if (list.Root.Kind == FilePathKind.Missing)
                    status = 2;
                retained.Grow(NodeBytes(path.Display));
                roots.Add(list.Root);
                directories += list.Directories;
                files += list.Files;
                continue;
            }
            var result = (await host.ResolvePathsAsync([path.Lookup],
                rootRequest,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (result.Error is { } error)
            {
                await DiagnoseAsync(path, error).ConfigureAwait(false);
                continue;
            }

            var kind = result.Info.Kind;
            var missing = kind == FilePathKind.Missing;
            if (missing)
                status = 2;
            List<Node>? children = roots != null && kind == FilePathKind.Directory ? [] : null;
            var node = new Node(path.Display, kind, result.Info.HasMetadata ? new Details(result.Info.Metadata) : default, children);
            if (roots != null)
                retained.Grow(NodeBytes(path.Display));
            if (kind == FilePathKind.Directory)
            {
                node = await VisitAsync(path, MatchesDirectory(path), node, null).ConfigureAwait(false);
                if (prune && node.SkippedEntries.HasValue)
                    files++;
                else if (children is { Count: > 0 } || node.SkippedEntries.HasValue)
                    directories++;
            }
            else
            {
                if (roots == null)
                    await WriteEntryAsync(node, true).ConfigureAwait(false);
                if (!missing)
                    files++;
            }
            roots?.Add(node);
        }

        if (_destination is not { } target)
        {
            await RenderAsync().ConfigureAwait(false);
            return Math.Max(status, output.Result.IsError ? 1 : 0);
        }

        // Finish discovery first so a newly created report cannot become its own input.
        cancellationToken.ThrowIfCancellationRequested();
        if (status != 0 && roots is { Count: 0 })
            return status;
        standard.Dispose();
        var opened = await host.OpenWritableFileAsync(target.Lookup, WritableFileOpenMode.WriteTruncate,
            FileCreationMode.OpenOrCreate, FileWriteRetention.ReleaseOnClose, cancellationToken).ConfigureAwait(false);
        if (opened.FileDescriptor is not { } owned)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", target.Display, opened.Error),
                cancellationToken).ConfigureAwait(false);
            return Math.Max(status, 1);
        }

        var completed = false;
        OperationError? failure = null;
        try
        {
            using var named = new ShellOutputBuffer(host, owned, storage, cancellationToken);
            output = named;
            await RenderAsync().ConfigureAwait(false);
            completed = output.IsOpen;
            if (!completed)
                failure = output.Result.Error ?? new OperationError("Output closed before the listing was written\n");
        }
        finally
        {
            var close = await host.CloseOwnedDescriptorAsync(owned, operationFailed: !completed).ConfigureAwait(false);
            failure ??= close;
        }
        if (failure != null)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", target.Display, failure),
                cancellationToken).ConfigureAwait(false);
            return Math.Max(status, 1);
        }
        return status;

        // Include scratch space for decoding each UTF-8 name for the JSON writer.
        long NodeBytes(ReadOnlyMemory<byte> name) => 256L + (_args.Json ? 3L : 1L) * name.Length;

        async Task RenderAsync()
        {
            if (_args.Json && roots != null)
            {
                await WriteJsonAsync(output, roots, directories, files, now, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (roots != null)
                await WriteNodesAsync(roots, true).ConfigureAwait(false);
            if (output.IsOpen && !_args.NoReport)
            {
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await output.WriteIntegerAsync(directories).ConfigureAwait(false);
                await output.WriteUtf8Async(directories == 1 ? " directory".AsMemory() : " directories".AsMemory()).ConfigureAwait(false);
                if (!_args.DirsOnly)
                {
                    await output.WriteUtf8Async(", ".AsMemory()).ConfigureAwait(false);
                    await output.WriteIntegerAsync(files).ConfigureAwait(false);
                    await output.WriteUtf8Async(files == 1 ? " file".AsMemory() : " files".AsMemory()).ConfigureAwait(false);
                }
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
            }
        }

        async Task WriteNodesAsync(List<Node> nodes, bool root)
        {
            if (_args.FromFile && ancestors.Count > 0 && ancestors.Count % 128 == 0)
                await Task.Yield();
            for (var index = 0; index < nodes.Count && output.IsOpen; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = nodes[index];
                if (!root)
                    ancestors.Add(index + 1 < nodes.Count);
                await WriteEntryAsync(node, root).ConfigureAwait(false);
                if (node.Children is { Count: > 0 } descendants && output.IsOpen)
                    await WriteNodesAsync(descendants, false).ConfigureAwait(false);
                if (!root)
                    ancestors.RemoveAt(ancestors.Count - 1);
            }
        }

        async Task DiagnoseAsync(ResolvedPath path, OperationError error)
        {
            errors++;
            status = Math.Max(status, 1);
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tree", path.Display, error), output,
                cancellationToken).ConfigureAwait(false);
        }

        bool MatchesDirectory(ResolvedPath path) =>
            (_args.MatchDirectories || prune) && _include.Length > 0 && Matches(_include, true,
                Utf8Text.Encode(path.Absolute.FileName).Span, path.Display.Span, cancellationToken);

        async Task<Node> VisitAsync(ResolvedPath path, bool includeAll, Node directory, IgnoreList? ignore)
        {
            var nodes = directory.Children;
            var atDepthLimit = ancestors.Count >= _args.MaxDepth;
            var deferred = nodes == null && !atDepthLimit && _fileLimit != int.MaxValue;
            if (nodes == null && !deferred)
                await WriteEntryAsync(directory, ancestors.Count == 0).ConfigureAwait(false);
            if (atDepthLimit || !output.IsOpen)
                return directory;
            var listing = await host.ListDirectoryAsync(path.Lookup,
                childRequest != FilePathInfoRequest.KindOnly ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                await DiagnoseAsync(path, error).ConfigureAwait(false);
                if (!listing.HasListing || !output.IsOpen)
                {
                    if (deferred && output.IsOpen)
                        await WriteEntryAsync(directory, ancestors.Count == 0).ConfigureAwait(false);
                    return directory;
                }
            }

            var visible = 0;
            var entries = listing.Entries;
            using var ignoreMemory = _args.GitIgnore ? host.MemoryBudget.CreateScope() : null;
            if (ignoreMemory != null)
            {
                var loaded = await ReadTreeRulesAsync(host, path, entries, ignore, ignoreMemory, cancellationToken)
                    .ConfigureAwait(false);
                if (loaded.Error is { } failure)
                {
                    await DiagnoseAsync(loaded.Path, failure).ConfigureAwait(false);
                    if (deferred && output.IsOpen)
                        await WriteEntryAsync(directory, ancestors.Count == 0).ConfigureAwait(false);
                    return directory;
                }
                ignore = loaded.Rules;
            }
            using var listingMemory = new MemoryCapacity(host.MemoryBudget, 0);
            var listed = new List<TreeEntry>();
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                if (entry.IsDot)
                    continue;
                if (!entry.HasValidName)
                {
                    await DiagnoseAsync(path, DirectoryEntry.InvalidName).ConfigureAwait(false);
                    if (!output.IsOpen)
                        return directory;
                    continue;
                }
                if (!_args.IncludeDot && entry.Name[0] == '.' || _args.DirsOnly && !entry.IsDirectory)
                    continue;

                var name = Utf8Text.Encode(entry.Name);
                if (filterPath != null)
                {
                    filterPath.Truncate(0);
                    filterPath.Append(path.Display);
                    if (!path.Display.IsEmpty && path.Display.Span[^1] != '/')
                        filterPath.Append((byte)'/');
                    filterPath.Append(name);
                }
                var full = filterPath?.ToMemory() ?? default;
                if (Ignored(ignore, entry.IsDirectory, name.Span, full.Span, cancellationToken) ||
                    Matches(_exclude, entry.IsDirectory, name.Span, full.Span, cancellationToken) ||
                    !entry.IsDirectory && !includeAll && _include.Length > 0 &&
                    !Matches(_include, false, name.Span, full.Span, cancellationToken))
                    continue;

                if (++visible > _fileLimit)
                    continue;
                listingMemory.Grow(192L + name.Length);
                var details = listing.Metadata?[index] is { } metadata ? new Details(metadata) : (Details?)null;
                listed.Add(new TreeEntry(name, entry.Kind, index, details));
            }

            // Count after filtering, before sorting, metadata fallback or descent.
            // A limited streaming listing holds back only its own directory line.
            if (visible > _fileLimit)
            {
                directory = directory with { SkippedEntries = visible };
                if (ancestors.Count > 0 && !prune)
                    status = 2;
            }
            if (deferred)
                await WriteEntryAsync(directory, ancestors.Count == 0).ConfigureAwait(false);
            if (visible > _fileLimit || !output.IsOpen)
                return directory;

            // Only metadata sort keys need all visible siblings before the first
            // child. Other orders keep the bounded traversal-order fallback.
            var sortMetadata = _order is Order.Size or Order.Modified;
            if (!sortMetadata && _order != Order.None)
                listed.SortWithCancellation(Compare, cancellationToken);
            var order = childRequest != FilePathInfoRequest.KindOnly ? listed.Select(entry => entry.ListingIndex).ToArray() : [];
            IReadOnlyDictionary<int, FilePathResolutionResult>? batch = null;
            if (sortMetadata)
            {
                for (var index = 0; index < listed.Count && output.IsOpen; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = listed[index];
                    listed[index] = entry with { Details = await ReadDetailsAsync(entry, index).ConfigureAwait(false) };
                }
                listed.RemoveAll(static entry => entry.Details == null);
                listed.SortWithCancellation(Compare, cancellationToken);
            }

            // Like tree, only count a starting directory if it has visible children.
            if (nodes == null && ancestors.Count == 0 && listed.Count > 0)
                directories++;
            for (var index = 0; index < listed.Count && output.IsOpen; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = listed[index];
                var name = entries[entry.ListingIndex].Name;
                var details = entry.Details.GetValueOrDefault();
                if (!sortMetadata && (ShowSize || _args.ShowTime || attributes && entry.Kind == FilePathKind.File))
                {
                    if (await ReadDetailsAsync(entry, index).ConfigureAwait(false) is not { } resolved)
                        continue;
                    details = resolved;
                }

                var child = entry.IsDirectory || _args.FullPath
                    ? path.Child(name, FileLinkFollowing.NoFollow) : default;
                var display = _args.FullPath ? child.Display : entry.Name;
                var checkpoint = retained.Bytes;
                ancestors.Add(index + 1 < listed.Count);
                List<Node>? children = nodes != null && entry.IsDirectory ? [] : null;
                var node = new Node(display, entry.Kind, details, children);
                if (nodes != null)
                    retained.Grow(NodeBytes(display));
                else if (!entry.IsDirectory)
                    await WriteEntryAsync(node, false).ConfigureAwait(false);
                var keep = true;
                if (entry.IsDirectory)
                {
                    var matched = MatchesDirectory(child);
                    var priorErrors = errors;
                    if (output.IsOpen)
                        node = await VisitAsync(child, includeAll || matched, node, ignore).ConfigureAwait(false);
                    // An incomplete listing does not establish that the directory is empty.
                    keep = !prune || children is { Count: > 0 } || priorErrors != errors || matched && _args.MatchDirectories;
                    if (keep)
                        directories++;
                }
                else
                    files++;
                if (keep)
                    nodes?.Add(node);
                else
                    retained.Resize(checkpoint);
                ancestors.RemoveAt(ancestors.Count - 1);
            }

            return directory;

            async ValueTask<Details?> ReadDetailsAsync(TreeEntry entry, int index)
            {
                if (entry.Details is { } supplied && (childRequest != FilePathInfoRequest.MetadataWithExactSize || supplied.Size != null))
                    return supplied;
                if (batch == null || !batch.TryGetValue(entry.ListingIndex, out var result))
                {
                    batch = await DirectoryMetadataBatch.ResolveAsync(host, path, listing, order, index,
                        followLinks: false, childRequest, cancellationToken).ConfigureAwait(false);
                    result = batch[entry.ListingIndex];
                }
                if (result.Error is { } failure)
                {
                    var child = path.Child(entries[entry.ListingIndex].Name, FileLinkFollowing.NoFollow);
                    await DiagnoseAsync(child, failure).ConfigureAwait(false);
                    return null;
                }
                return result.Info.Kind == FilePathKind.Missing
                    ? new Details(0, DateTimeOffset.UnixEpoch, FileAccessRights.None)
                    : new Details(result.Info.Metadata);
            }
        }

        async ValueTask WriteEntryAsync(Node node, bool root)
        {
            if (_args.MetadataFirst)
                await WriteMetadataAsync(node).ConfigureAwait(false);
            if (!_args.NoIndent && ancestors.Count > 0)
            {
                var bar = ascii ? "|   " : "│\u00a0\u00a0 ";
                for (var index = 0; index < ancestors.Count - 1 && output.IsOpen; index++)
                    await output.WriteUtf8Async((ancestors[index] ? bar : "    ").AsMemory()).ConfigureAwait(false);
                var branch = ancestors[^1] ? ascii ? "|-- " : "├── " : ascii ? "`-- " : "└── ";
                await output.WriteUtf8Async(branch.AsMemory()).ConfigureAwait(false);
            }
            if (!_args.MetadataFirst)
                await WriteMetadataAsync(node).ConfigureAwait(false);
            if (_args.Quote)
                await output.WriteByteAsync((byte)'"').ConfigureAwait(false);
            await WriteNameAsync(node.Name).ConfigureAwait(false);
            if (_args.Quote)
                await output.WriteByteAsync((byte)'"').ConfigureAwait(false);
            if (_args.Classify && !_args.DirsOnly)
            {
                var indicator = node.Kind switch
                {
                    FilePathKind.Directory => '/',
                    FilePathKind.SymbolicLink => '@',
                    FilePathKind.Socket => '=',
                    FilePathKind.Fifo => '|',
                    FilePathKind.File when (node.Details.Access & FileAccessRights.Execute) != 0 => '*',
                    _ => '\0'
                };
                if (indicator != 0)
                    await output.WriteByteAsync((byte)indicator).ConfigureAwait(false);
            }
            if (Annotation(node, root) is { } message)
                await output.WriteUtf8Async($"  [{message}]".AsMemory()).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }

        async ValueTask WriteMetadataAsync(Node node)
        {
            if (node.Kind != FilePathKind.Missing && (ShowSize || _args.ShowTime))
            {
                await output.WriteByteAsync((byte)'[').ConfigureAwait(false);
                if (ShowSize && node.Details.Size is { } bytes)
                    await output.WriteUtf8Async(FormatSize(bytes, _args.HumanSize).AsMemory()).ConfigureAwait(false);
                if (_args.ShowTime)
                {
                    if (ShowSize)
                        await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
                    await output.WriteUtf8Async(FormatTime(node.Details.ModifiedAt, now).AsMemory()).ConfigureAwait(false);
                }
                await output.WriteUtf8Async("]  ".AsMemory()).ConfigureAwait(false);
            }
        }

        async ValueTask WriteNameAsync(ReadOnlyMemory<byte> name)
        {
            // A path list can contain controls and malformed bytes that are
            // never valid host paths. Print those as three-digit octal.
            var start = 0;
            while (!_args.Literal && start < name.Length && output.IsOpen)
            {
                var status = System.Text.Rune.DecodeFromUtf8(name.Span[start..], out var rune, out var length);
                var malformed = status != System.Buffers.OperationStatus.Done;
                if (!malformed && !System.Text.Rune.IsControl(rune))
                {
                    start += length;
                    continue;
                }
                var value = malformed ? name.Span[start] : (byte)rune.Value;
                await output.WriteAsync(name[..start]).ConfigureAwait(false);
                await output.WriteByteAsync((byte)'\\').ConfigureAwait(false);
                await output.WriteByteAsync((byte)('0' + (value >> 6))).ConfigureAwait(false);
                await output.WriteByteAsync((byte)('0' + ((value >> 3) & 7))).ConfigureAwait(false);
                await output.WriteByteAsync((byte)('0' + (value & 7))).ConfigureAwait(false);
                name = name[(start + (malformed ? 1 : length))..];
                start = 0;
            }
            await output.WriteAsync(name).ConfigureAwait(false);
        }
    }

    private string FormatTime(DateTimeOffset modified, DateTimeOffset now)
    {
        var recent = (now - modified).TotalDays is >= 0 and < 187;
        var format = _args.TimeFormat ?? (recent ? "%b %e %H:%M" : "%b %e  %Y");
        // The native strftime buffer holds at most 254 bytes plus NUL.
        return GnuDateFormatting.TryFormat(modified.ToUniversalTime(), format, GnuDateFormatDialect.Strftime,
            254, out var text, static _ => { }) && System.Text.Encoding.UTF8.GetByteCount(text) <= 254 ? text : "";
    }

    private static string FormatSize(long bytes, bool human)
    {
        if (!human)
            return FormattableString.Invariant($"{bytes,11}");
        return $"{FormatHumanSize(bytes),4}";
    }

    private static string FormatHumanSize(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024)
        {
            value /= 1024;
            unit++;
        }
        if (unit == 0)
            return bytes.ToString(CultureInfo.InvariantCulture);
        var digits = value < 9.95 ? "F1" : "F0";
        var number = value.ToString(digits, CultureInfo.InvariantCulture);
        return $"{number}{" KMGTPE"[unit]}";
    }

    private readonly record struct TreeEntry(ReadOnlyMemory<byte> Name, FilePathKind Kind, int ListingIndex, Details? Details)
    {
        public bool IsDirectory => Kind == FilePathKind.Directory;
    }

    private int Compare(TreeEntry left, TreeEntry right)
    {
        if ((_args.DirsFirst || _args.FilesFirst) && left.IsDirectory != right.IsDirectory)
            return left.IsDirectory == _args.DirsFirst ? -1 : 1;
        if (_args.Reverse)
            (left, right) = (right, left);
        var order = _order switch
        {
            Order.Version => CompareVersions(left.Name.Span, right.Name.Span),
            Order.Size => Nullable.Compare(right.Details?.Size, left.Details?.Size),
            Order.Modified => Nullable.Compare(left.Details?.ModifiedAt, right.Details?.ModifiedAt),
            _ => 0
        };
        return order != 0 ? order : ByteMemoryComparer.Compare(left.Name.Span, right.Name.Span);
    }

    // tree uses strverscmp ordering. Leading zeroes introduce fractional runs, so
    // a002 precedes a02 and a2, whereas unpadded runs compare by digit count.
    private static int CompareVersions(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        var prefix = left.CommonPrefixLength(right);
        var start = prefix;
        while (start > 0 && char.IsAsciiDigit((char)left[start - 1]))
            start--;
        var a = DigitCount(left[prefix..]);
        var b = DigitCount(right[prefix..]);
        if (start < prefix && left[start] == '0')
        {
            if ((a == 0) != (b == 0) && !left[start..prefix].ContainsAnyExcept((byte)'0'))
                return a == 0 ? 1 : -1;
        }
        else if (start < prefix || a > 0 && b > 0 && left[start] != '0' && right[start] != '0')
        {
            if (a != b)
                return a.CompareTo(b);
        }
        return left[prefix..].SequenceCompareTo(right[prefix..]);

        static int DigitCount(ReadOnlySpan<byte> bytes)
        {
            var end = bytes.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
            return end < 0 ? bytes.Length : end;
        }
    }

    private readonly record struct Pattern(ByteGlobPattern Glob, bool DirectoriesOnly, bool FullPath)
    {
        public static Pattern Parse(string value)
        {
            var directoriesOnly = value.EndsWith('/');
            if (directoriesOnly)
                value = value[..^1];
            // A path pattern may begin at any component, but only ** can cross a slash.
            var full = value.Contains('/');
            if (full && !value.StartsWith('/'))
                value = "**/" + value;
            if (value.EndsWith("/**", StringComparison.Ordinal))
                value += "/*";
            return new Pattern(ByteGlobMatcher.CompileTree(Utf8Text.Encode(value)), directoriesOnly, full);
        }
    }

    private bool Matches(Pattern[] patterns, bool directory, ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> path, CancellationToken cancellationToken)
    {
        foreach (var pattern in patterns)
            if ((directory || !pattern.DirectoriesOnly) && ByteGlobMatcher.IsMatch(pattern.Glob,
                    pattern.FullPath ? path : name, _args.IgnoreCase ? ByteGlobCaseSensitivity.AsciiInsensitive : ByteGlobCaseSensitivity.Sensitive,
                    ByteGlobSeparatorMode.RequireGlobStar, cancellationToken))
                return true;
        return false;
    }
}
