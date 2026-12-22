using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary> Finds filesystem entries using predicates and actions. </summary>
public sealed partial class Find : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: find [-H|-L|-P] [PATH...] [EXPRESSION]
        Walk PATHs (default '.') and print matching paths unless an output,
        -exec or -delete action is specified.

        Filters:
          -maxdepth N, -mindepth N   limit depth; starting paths are at depth 0
          -files0-from FILE         read literal NUL-delimited starting points, - for stdin
          -depth                    evaluate directories after their children
          -type f,d,b,c,p,s,l       match any listed type, e.g. -type f,d
          -xtype f,d,b,c,p,s,l      test the complementary link policy
          -true, -false             constant predicates
          -name GLOB, -iname GLOB    match basenames; -iname ignores case
          -path GLOB, -ipath GLOB    match paths, ignoring case with -ipath
          -regextype posix-extended  select ERE syntax for subsequent regex tests
          -regex ERE, -iregex ERE   match the entire path with a configured provider
          -wholename, -iwholename    aliases for -path and -ipath
          -readable, -writable, -executable    test effective access
          -newer FILE, -newermm FILE  modification time strictly after FILE
          -newermt DATE             strictly after a UTC date expression or @seconds
          -daystart                 measure subsequent ages from the next UTC midnight
          -samefile FILE            same object as FILE, requires host identities
          -mtime [+|-]N             age in complete 24-hour periods
          -mmin [+|-]N              Nth minute of age (1 for the first minute)
          -size [+|-]N[bcwkMG]      size rounded up in units of 512 bytes (b, default),
                                    bytes (c), two bytes (w), KiB (k), MiB (M), GiB (G)
          -empty                    empty files or directories
        Numeric prefixes: +N means greater than N, -N less than N, N exactly N. Ages may be fractional.

        Expressions (in precedence order):
          ( EXPR ), ! TEST, -not TEST
          EXPR -a EXPR              AND; also implied between adjacent predicates
          EXPR -o EXPR              OR; evaluated with short-circuiting
          EXPR , EXPR               evaluate both in order and use the second result
        Quote glob patterns and escape parentheses from the shell.

        Actions:
          -print, -print0           print paths with LF or NUL delimiters
          -printf FORMAT           print formatted fields (see below)
          -fprint FILE, -fprint0 FILE, -fprintf FILE FORMAT
                                   truncate FILE before traversal and send output there
          -ls                      print detailed file metadata
          -exec COMMAND ... \;      replace each {} with the path for this match
          -exec COMMAND ... {} +    run a command with batches of matching paths
          -delete                  delete children before directories; excludes -prune
          -prune                   skip descending into this directory
          -quit                    stop the search

        Printf fields: %p %f %h %H %P %s %b %k %S %d %M %m %t %y %%.
        Time fields include %TY, %Tm, %Td and %T@. Escapes include \n, \t, \0, \c, \\.
        Include \n or \0 explicitly to terminate each formatted record.

        -P inspects links (default). -H follows links on starting paths only.
        -L and -follow follow links throughout the traversal.
        --help displays this help and exits without walking paths or running actions.

        Example:
          find /archive -maxdepth 1 -type f -mtime +90 -print

        """.ReplaceLineEndings("\n"));

    /// <summary> Placeholder token used by <c>-exec</c> expansions. </summary>
    private const string ExecPlaceholder = "{}";

    /// <summary> Gets the starting paths to traverse. </summary>
    private abstract record StartingPoints;
    private sealed record Operands(IReadOnlyList<ResolvedPath> Paths) : StartingPoints;
    private sealed record FileList(TextInputOperand Source, ShellPath Directory, FileDescriptor Input) : StartingPoints;

    private readonly StartingPoints _roots;
    private readonly SearchSetup _setup;
    /// <summary> Gets whether the expression contains an explicit action. </summary>
    private readonly bool _hasExplicitAction;
    /// <summary>Size required to preserve cached metadata before an action can change the file.</summary>
    private readonly FileSizeRequest _sizeRequestBeforeMutation;
    /// <summary> Gets the parsed predicate expression for matching entries. </summary>
    private readonly ExpressionNode? _expression;
    /// <summary> Stores pending <c>-exec ... {} +</c> actions to flush after traversal. </summary>
    private readonly IReadOnlyList<ExecAction> _execPlusActions;
    private bool _hadError;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Stores the maximum traversal depth, if any. </summary>
    private readonly int? _maxDepth;
    /// <summary> Stores the minimum traversal depth. </summary>
    private readonly int _minDepth;
    /// <summary>Gets whether prune or quit may stop traversal before the configured depth.</summary>
    private readonly bool _mayStopTraversal;
    /// <summary>Gets whether expressions run before or after a directory's children.</summary>
    private readonly TraversalOrder _traversalOrder;
    private readonly LinkMode _linkMode;

    private Find(
        StartingPoints roots,
        SearchSetup setup,
        ExpressionNode? expression,
        IReadOnlyList<ExecAction> execPlusActions,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        int? maxDepth,
        int minDepth,
        bool mayStopTraversal,
        TraversalOrder traversalOrder,
        LinkMode linkMode,
        bool hasExplicitAction,
        FileSizeRequest sizeRequestBeforeMutation)
    {
        _roots = roots;
        _setup = setup;
        _expression = expression;
        _execPlusActions = execPlusActions;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _maxDepth = maxDepth;
        _minDepth = minDepth;
        _mayStopTraversal = mayStopTraversal;
        _traversalOrder = traversalOrder;
        _linkMode = linkMode;
        _hasExplicitAction = hasExplicitAction;
        _sizeRequestBeforeMutation = sizeRequestBeforeMutation;
    }

    /// <summary>
    ///     If the provided command invocation is a 'find' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'find' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits nonzero.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, null, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? engine, UnixRegexTextMode mode)
    {
        if (!IsFindName(invocation.CommandName))
            return null;

        var parser = new Parser(invocation, engine, mode);
        return parser.Parse();
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        ExecuteAsync(host, TimeProvider.System, cancellationToken);

    internal async Task<int> ExecuteAsync(IShellHost host, TimeProvider clock, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var facts = new SearchFacts(clock.GetUtcNow());
        using var reportMemory = _setup.Reports.Length == 0 ? null : host.MemoryBudget.Reserve(ShellOutputBuffer.TargetBufferSize);
        var status = 1;
        (ResolvedPath Path, DescriptorCloseResult Result)? failure = null;
        try
        {
            status = await RunAsync(host, facts, output, diagnostics, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Close all owned reports even after cancellation, keeping the earliest failure.
            foreach (var (path, descriptor) in facts.Reports.Values)
            {
                var result = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                if (!result.Closed)
                    failure ??= (path, result);
            }
        }
        if (status == 0 && failure is { } close)
        {
            close.Result.Exception?.Throw();
            if (close.Result.Error != null)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("find", close.Path.Display, close.Result.Error),
                    cancellationToken).ConfigureAwait(false);
                return 1;
            }
        }
        return status;
    }

    private async Task<int> RunAsync(IShellHost host, SearchFacts facts, ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var term in _setup.Timestamps)
            {
                if (!DateExpression.TryParse(term.Text, facts.StartTime, out var stamp))
                {
                    await diagnostics.WriteAsync("find: invalid date for -newermt\n"u8.ToArray(), cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                facts.Timestamps.Add(term, stamp.Value);
            }
            foreach (var term in _setup.Patterns)
            {
                if (_setup.Compile(term, host, cancellationToken) is not { } pattern)
                {
                    await diagnostics.WriteAsync("find: invalid or unsupported regular expression\n"u8.ToArray(), cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                facts.Patterns.Add(term, pattern);
            }
            if (!await ReadReferencesAsync(host, facts, output, diagnostics, cancellationToken).ConfigureAwait(false))
                return 1;

            if (_setup.Reports.Length != 0)
            {
                // All actions flush synchronously with respect to the next expression term.
                facts.ReportBuffer = new byte[ShellOutputBuffer.TargetBufferSize];
                facts.Reports.EnsureCapacity(_setup.Reports.Length);
                foreach (var report in _setup.Reports)
                {
                    var path = report.Path;
                    var opened = await host.OpenWritableFileAsync(path.Lookup, WritableFileOpenMode.WriteTruncate,
                        FileCreationMode.OpenOrCreate, FileWriteRetention.ReleaseOnClose, cancellationToken).ConfigureAwait(false);
                    if (opened.FileDescriptor is not { } descriptor)
                    {
                        await ReportPathErrorAsync(diagnostics, output, path.Display, opened.Error, cancellationToken)
                            .ConfigureAwait(false);
                        return 1;
                    }
                    facts.Reports.Add(report.Key, (path, descriptor));
                }
            }

            if (_roots is FileList list)
            {
                var result = await SequentialTextInputs.ProcessAsync(host, [list.Source], null, list.Input, _stdOut,
                    diagnostics, "find", ReadListAsync, cancellationToken).ConfigureAwait(false);
                _hadError |= result.ExitCode != 0;

                async Task<TextInputProcessingResult> ReadListAsync(SequentialTextInput input)
                {
                    using var reader = new NulPathReader(host, input, _stdOut, _stdErr, list.Directory, diagnostics,
                        "find", NulPathPolicy.Literal, cancellationToken);
                    while (await reader.ReadNextAsync().ConfigureAwait(false) is { Path: { } path })
                    {
                        if (list.Source.IsStandardInput)
                            reader.ReleaseBorrow();
                        if (!await VisitRootAsync(path).ConfigureAwait(false))
                            break;
                    }
                    _hadError |= reader.HadInvalidPath;
                    return new TextInputProcessingResult(reader.ReadFailure, output.Result);
                }
            }
            else if (_roots is Operands operands)
            {
                foreach (var operand in operands.Paths)
                    if (!await VisitRootAsync(operand).ConfigureAwait(false))
                        break;
            }

            async Task<bool> VisitRootAsync(ResolvedPath operand)
            {
                var root = operand.WithLinkFollowing(_linkMode == LinkMode.Physical
                    ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);
                var control = await TraversePathAsync(host, output, diagnostics, root, root, facts, 0,
                    listed: null, ancestors: null, cancellationToken).ConfigureAwait(false);
                return control != TraversalControl.Quit;
            }

            if (output.Result.IsError)
            {
                await diagnostics.ReportOutputFailureAsync("find", _stdOut, output.Result, cancellationToken).ConfigureAwait(false);
                return 1;
            }

            // A closed output stops the command, including unfinished -exec batches.
            for (var index = 0; output.IsOpen && index < _execPlusActions.Count; index++)
            {
                await _execPlusActions[index].FlushAsync(this, host, cancellationToken).ConfigureAwait(false);
            }

            return _hadError ? 1 : 0;
        }
        catch (UnixRegexMatchLimitException)
        {
            await diagnostics.WriteAsync("find: regular expression match limit exceeded\n"u8.ToArray(), output, cancellationToken)
                .ConfigureAwait(false);
            return 1;
        }
        catch (FindRuntimeErrorException ex)
        {
            await diagnostics.WriteAsync(Utf8Text.EncodeLine(ex.Message), output, cancellationToken)
                .ConfigureAwait(false);
            return 1;
        }
        finally
        {
            // Do not run unfinished batches after cancellation or an exception.
            foreach (var action in _execPlusActions)
                action.Clear();
            _hadError = false;
        }
    }

    private async Task<TraversalControl> TraversePathAsync(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        ResolvedPath rootPath,
        SearchFacts facts,
        int depth,
        FilePathInfo? listed,
        DirectoryAncestor? ancestors,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!output.IsOpen)
            return TraversalControl.Quit;
        if (_maxDepth.HasValue && depth > _maxDepth.Value)
            return TraversalControl.Continue;

        var logical = _linkMode == LinkMode.FollowAll;
        var followedLinks = ancestors?.FollowedLinks ?? 0;
        var followChild = logical && listed is { Kind: FilePathKind.SymbolicLink };
        // A host may omit identities. Bound link expansion even on such hosts.
        if (followChild && ++followedLinks > DirectoryAncestor.MaximumFollowedLinks)
            return await ReportPathErrorAsync(diagnostics, output, path.Display,
                new OperationError("Too many levels of symbolic links\n"), cancellationToken).ConfigureAwait(false);

        FilePathInfo info;
        var dangling = false;
        if (listed is { } known && !followChild
            && (!logical || known.Kind != FilePathKind.Directory || known.HasMetadata))
        {
            info = known;
        }
        else
        {
            var request = logical ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
            var result = (await host.ResolvePathsAsync([path.Lookup], request,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (result.Error is { } error)
                return await ReportPathErrorAsync(diagnostics, output, path.Display, error, cancellationToken).ConfigureAwait(false);
            info = result.Info;
            if (info.Kind == FilePathKind.Missing && path.Lookup.LinkFollowing == FileLinkFollowing.Follow)
            {
                dangling = true;
                // A dangling link is still an entry. Use its own metadata for later predicates.
                path = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
                var link = (await host.ResolvePathsAsync([path.Lookup], request,
                    FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
                if (link.Error is { } linkError)
                    return await ReportPathErrorAsync(diagnostics, output, path.Display, linkError, cancellationToken).ConfigureAwait(false);
                info = link.Info;
            }
        }

        if (info.Kind == FilePathKind.Missing)
            return depth == 0
                ? await ReportPathErrorAsync(diagnostics, output, path.Display, null, cancellationToken).ConfigureAwait(false)
                : TraversalControl.Continue;

        var kind = info.Kind;
        var isDirectory = kind == FilePathKind.Directory;
        var metadata = new VisitCache(path, facts)
        {
            // A logical child already has its physical kind from the directory listing.
            PhysicalKind = path.Lookup.LinkFollowing == FileLinkFollowing.Follow ? listed?.Kind : kind,
            Target = dangling ? FilePathInfo.FromKind(FilePathKind.Missing) : null
        };
        if (info.HasMetadata)
        {
            metadata.Metadata = info.Metadata;
            metadata.Loaded = true;
        }
        if (logical && isDirectory)
        {
            var identity = info.HasMetadata ? info.Metadata.Identity : null;
            if (identity != null && ancestors?.Contains(identity) == true)
                return await ReportPathErrorAsync(diagnostics, output, path.Display,
                    new OperationError("File system loop detected\n"), cancellationToken).ConfigureAwait(false);
            ancestors = new DirectoryAncestor(ancestors, identity, followedLinks);
        }
        var evaluation = _traversalOrder == TraversalOrder.PreOrder
            ? await EvaluateTermsAsync(host, output, diagnostics, metadata, rootPath, kind, depth, descendantListingFailed: false, cancellationToken)
                .ConfigureAwait(false)
            : default;
        if (evaluation.Control != TraversalControl.Continue)
        {
            return evaluation.Control;
        }

        var descendantListingFailed = false;
        if (isDirectory && (_maxDepth == null || depth < _maxDepth.Value) && !evaluation.Prune)
        {
            // Reuse a pre-order -empty probe. Never carry this listing into
            // postorder predicates, since children may have been deleted.
            var listing = metadata.Listing ?? await host.ListDirectoryAsync(path.Lookup,
                logical ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None, DirectorySnapshotRequest.None,
                depth == 0 && _maxDepth == null && !_mayStopTraversal
                    ? DirectoryAccessPattern.RecursiveTraversal : DirectoryAccessPattern.SingleDirectory,
                cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                var control = await ReportPathErrorAsync(diagnostics, output, path.Display, error, cancellationToken)
                    .ConfigureAwait(false);
                // A search can still visit known children. A deletion must leave a partially
                // enumerated subtree alone and protect its ancestors from deletion.
                if (!listing.HasListing || control == TraversalControl.Quit || _traversalOrder == TraversalOrder.Delete)
                    return control;
                descendantListingFailed = true;
            }
            for (var index = 0; index < listing.Entries.Count; index++)
            {
                var entry = listing.Entries[index];
                if (entry.IsDot)
                    continue;
                if (!path.TryChild(entry.Name, logical ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow, out var childPath))
                {
                    if (await ReportPathErrorAsync(diagnostics, output, path.Display,
                            DirectoryEntry.InvalidName, cancellationToken).ConfigureAwait(false)
                        == TraversalControl.Quit)
                        return TraversalControl.Quit;
                    descendantListingFailed = true;
                    continue;
                }

                var childInfo = listing.Metadata?[index] is { } childMetadata
                    ? new FilePathInfo(entry.Kind, childMetadata)
                    : FilePathInfo.FromKind(entry.Kind);
                var control = await TraversePathAsync(host, output, diagnostics, childPath, rootPath, facts,
                    depth + 1, childInfo, ancestors, cancellationToken).ConfigureAwait(false);
                if (control == TraversalControl.Quit)
                {
                    return TraversalControl.Quit;
                }
                descendantListingFailed |= control == TraversalControl.SkipPath;
            }
        }

        if (_traversalOrder != TraversalOrder.PreOrder)
        {
            evaluation = await EvaluateTermsAsync(host, output, diagnostics, metadata, rootPath, kind, depth, descendantListingFailed, cancellationToken)
                .ConfigureAwait(false);
        }

        if (evaluation.Control != TraversalControl.Continue)
            return evaluation.Control;
        return descendantListingFailed ? TraversalControl.SkipPath : TraversalControl.Continue;
    }

    private async Task<EvaluationResult> EvaluateTermsAsync(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        VisitCache visit,
        ResolvedPath rootPath,
        FilePathKind kind,
        int depth,
        bool descendantListingFailed,
        CancellationToken cancellationToken)
    {
        if (depth < _minDepth)
            return default;
        var path = visit.Path;
        var name = ShellPathText.GetBaseName(ShellValue.FromBytes(path.Display)).Bytes;
        var context = new EvaluationContext(
            host,
            output,
            diagnostics,
            path.Display,
            rootPath.Display,
            name,
            kind,
            depth,
            descendantListingFailed,
            visit,
            cancellationToken);

        bool match;
        try
        {
            match = _expression == null || await _expression.EvaluateAsync(this, context).ConfigureAwait(false);
        }
        catch (ShellPathInfoException exception)
        {
            var control = await ReportPathErrorAsync(diagnostics, output, path.Display, exception.Error, cancellationToken)
                .ConfigureAwait(false);
            return new EvaluationResult(context.Prune, control);
        }

        if (!_hasExplicitAction && match && context.Control == TraversalControl.Continue)
        {
            await output.WriteAsync(ByteLines.AppendNewline(path.Display)).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            if (!output.IsOpen)
                return new EvaluationResult(context.Prune, TraversalControl.Quit);
        }

        return new EvaluationResult(context.Prune, context.Control);
    }

    private static async Task<bool> MatchesTimeAsync(
        IShellHost host,
        VisitCache visit,
        TimeTerm term,
        CancellationToken cancellationToken)
    {
        await EnsureMetadataAsync(host, visit, FileSizeRequest.KnownOnly, cancellationToken)
            .ConfigureAwait(false);

        var start = visit.Facts.StartTime;
        var age = start - visit.Metadata.ModifiedAt;
        if (term.DayStart)
            age += TimeSpan.FromDays(1) - start.TimeOfDay;
        return term.Matches(age);
    }

    private static async Task<bool> MatchesSizeAsync(
        IShellHost host,
        VisitCache visit,
        SizeTerm term,
        CancellationToken cancellationToken)
    {
        await EnsureMetadataAsync(host, visit, FileSizeRequest.Exact, cancellationToken)
            .ConfigureAwait(false);

        return term.Size.Matches(visit.Metadata.GetRequiredSize());
    }

    private async Task<TraversalControl> ReportPathErrorAsync(
        ShellDiagnosticWriter diagnostics, ShellOutputBuffer output, ReadOnlyMemory<byte> path,
        OperationError? error, CancellationToken cancellationToken)
    {
        _hadError = true;
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("find", path, error),
            output, cancellationToken).ConfigureAwait(false);
        return output.IsOpen ? TraversalControl.SkipPath : TraversalControl.Quit;
    }

    private static async Task EnsureMetadataAsync(
        IShellHost host,
        VisitCache visit,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken)
    {
        if (visit.Loaded && (sizeRequest == FileSizeRequest.KnownOnly || visit.Metadata.Size.HasValue))
        {
            return;
        }

        var info = await host.GetPathInfoAsync(visit.Path.Lookup, sizeRequest == FileSizeRequest.Exact
            ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata, cancellationToken).ConfigureAwait(false);
        // Preserve find's zero/default metadata when an earlier action removed the path.
        visit.Metadata = info.Kind == FilePathKind.Missing
            ? new FileMetadata(0, default, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null)
            : info.Metadata;
        visit.Loaded = true;
    }

    private async Task<bool> ExecuteActionAsync(Term term, EvaluationContext context)
    {
        // Keep directories with failed descendant listings, while allowing their other expression actions.
        if (term is SimpleTerm { Kind: SimpleKind.Delete } && context.DescendantListingFailed)
            return false;

        if (term.CanMutate)
        {
            context.VisitCache.Listing = null;
            context.VisitCache.Target = null;
            context.VisitCache.PhysicalKind = null;
        }

        // A later size consumer must see the same file as earlier timestamp/permission checks.
        // Only complete an existing snapshot; the first metadata lookup still follows expression order.
        if (_sizeRequestBeforeMutation == FileSizeRequest.Exact
            && context.VisitCache.Loaded && context.VisitCache.Metadata.Size == null
            && term.CanMutate)
        {
            await EnsureMetadataAsync(context.Host, context.VisitCache, FileSizeRequest.Exact, context.CancellationToken)
                .ConfigureAwait(false);
        }

        static ReadOnlyMemory<byte> FormatLsOutput(
            ReadOnlyMemory<byte> lsPath,
            FilePathKind lsKind,
            FileMetadata metadata)
        {
            Span<byte> blockCountBytes = stackalloc byte[20];
            Span<byte> sizeBytes = stackalloc byte[20];
            Span<char> timestampChars = stackalloc char[24];
            var blockCount = NumberFormatting.GetBlockCount(metadata.GetRequiredSize(), 1024);
            if (!Utf8Formatter.TryFormat(blockCount, blockCountBytes, out var blockCountLength)
                || !Utf8Formatter.TryFormat(metadata.GetRequiredSize(), sizeBytes, out var sizeLength)
                || !metadata.ModifiedAt.TryFormat(
                    timestampChars,
                    out var timestampLength,
                    UnixMetadataFormatting.StableListingFormat,
                    CultureInfo.InvariantCulture))
            {
                throw new InvalidOperationException("Unable to format find listing metadata.");
            }

            var escapedPathLength = UnixPathFormatting.GetEscapedListingPathLength(lsPath.Span);
            var symbolicPermission = PermissionFormatting.FormatSymbolic(lsKind, metadata.EffectiveAccess);
            var ownerName = UnixMetadataFormatting.OwnerName;
            var groupName = UnixMetadataFormatting.GroupName;
            const int fixedFieldLength = 2 + 1 + 10 + 5 + 1 + 1 + 1;
            var output = new byte[
                fixedFieldLength
                + ownerName.Length
                + groupName.Length
                + blockCountLength
                + sizeLength
                + timestampLength
                + escapedPathLength];
            var offset = 0;
            output[offset++] = (byte)'0';
            output[offset++] = (byte)' ';
            blockCountBytes[..blockCountLength].CopyTo(output.AsSpan(offset));
            offset += blockCountLength;
            output[offset++] = (byte)' ';
            for (var index = 0; index < symbolicPermission.Length; index++)
            {
                output[offset++] = (byte)symbolicPermission[index];
            }

            // The virtual filesystem has no inode or hard-link metadata. Stable placeholders
            // retain GNU find's field layout around the metadata that the host does expose.
            output[offset++] = (byte)' ';
            output[offset++] = (byte)'1';
            output[offset++] = (byte)' ';
            for (var index = 0; index < ownerName.Length; index++)
            {
                output[offset++] = (byte)ownerName[index];
            }

            output[offset++] = (byte)' ';
            for (var index = 0; index < groupName.Length; index++)
            {
                output[offset++] = (byte)groupName[index];
            }

            output[offset++] = (byte)' ';
            sizeBytes[..sizeLength].CopyTo(output.AsSpan(offset));
            offset += sizeLength;
            output[offset++] = (byte)' ';
            for (var index = 0; index < timestampLength; index++)
            {
                output[offset++] = (byte)timestampChars[index];
            }

            output[offset++] = (byte)' ';
            UnixPathFormatting.WriteEscapedListingPath(lsPath.Span, output.AsSpan(offset));
            output[^1] = (byte)'\n';
            return output;
        }

        async Task ExecuteLsAsync()
        {
            await EnsureMetadataAsync(context.Host, context.VisitCache, FileSizeRequest.Exact, context.CancellationToken).ConfigureAwait(false);
            var output = FormatLsOutput(context.Path, context.Kind, context.VisitCache.Metadata);
            await context.Output.WriteAsync(output).ConfigureAwait(false);
            await context.Output.FlushAsync().ConfigureAwait(false);
        }

        switch (term)
        {
            case SimpleTerm { Kind: SimpleKind.Print }:
                await context.Output.WriteAsync(ByteLines.AppendNewline(context.Path)).ConfigureAwait(false);
                await context.Output.FlushAsync().ConfigureAwait(false);
                return true;
            case SimpleTerm { Kind: SimpleKind.Print0 }:
                await context.Output.WriteAsync(ByteLines.AppendTerminator(context.Path, 0)).ConfigureAwait(false);
                await context.Output.FlushAsync().ConfigureAwait(false);
                return true;
            case PrintfTerm print:
                if (print.Report is not { } report)
                {
                    await print.Format.WriteAsync(context, context.Output).ConfigureAwait(false);
                    return true;
                }
                var facts = context.VisitCache.Facts;
                using (var named = new ShellOutputBuffer(context.Host, facts.Reports[report.Key].Descriptor,
                    facts.ReportBuffer, context.CancellationToken))
                {
                    await print.Format.WriteAsync(context, named).ConfigureAwait(false);
                    if (!named.IsOpen)
                    {
                        await ReportPathErrorAsync(context.Diagnostics, context.Output, report.Path.Display,
                            named.Result.Error ?? new OperationError("Output closed before report completed\n"),
                            context.CancellationToken).ConfigureAwait(false);
                        context.Control = TraversalControl.Quit;
                        return false;
                    }
                }
                return true;
            case SimpleTerm { Kind: SimpleKind.Ls }:
                await ExecuteLsAsync().ConfigureAwait(false);
                return true;
            case ExecTerm exec:
                return await exec.Action.ExecuteAsync(this, context.Host, context.Path, context.CancellationToken)
                    .ConfigureAwait(false);
            case SimpleTerm { Kind: SimpleKind.Delete }:
                var pathText = Utf8Text.Decode(context.Path);
                var entryPath = context.VisitCache.Path.Lookup.EntryPath;
                var error = context.IsDirectory
                    ? await context.Host.DeleteDirectoryAsync(entryPath, context.CancellationToken).ConfigureAwait(false)
                    : await context.Host.DeleteFileAsync(entryPath, context.CancellationToken).ConfigureAwait(false);
                if (error != null)
                {
                    throw new FindRuntimeErrorException($"find: cannot delete {pathText}: {error.Value.MessageWithoutTerminator}");
                }

                return true;
            default:
                return true;
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to find.
    /// </summary>
    private static bool IsFindName(string name) =>
        name is "find" || name.EndsWith("/find");

    /// <summary> Holds state for evaluating a find predicate expression. </summary>
    private sealed class EvaluationContext(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ReadOnlyMemory<byte> path,
        ReadOnlyMemory<byte> rootPath,
        ReadOnlyMemory<byte> name,
        FilePathKind kind,
        int depth,
        bool descendantListingFailed,
        VisitCache visit,
        CancellationToken cancellationToken)
    {
        public IShellHost Host { get; } = host;

        public ShellOutputBuffer Output { get; } = output;
        public ShellDiagnosticWriter Diagnostics { get; } = diagnostics;

        /// <summary>The spelling supplied by the caller, including a relative starting point.</summary>
        public ReadOnlyMemory<byte> Path { get; } = path;

        public ReadOnlyMemory<byte> RootPath { get; } = rootPath;

        public ReadOnlyMemory<byte> Name { get; } = name;

        public FilePathKind Kind { get; } = kind;

        public bool IsDirectory => Kind == FilePathKind.Directory;

        public int Depth { get; } = depth;

        public bool DescendantListingFailed { get; } = descendantListingFailed;

        public VisitCache VisitCache { get; } = visit;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public bool Prune { get; set; }

        public TraversalControl Control { get; set; }
    }

    /// <summary> Represents a parsed predicate expression. </summary>
    private abstract class ExpressionNode
    {
        /// <summary>Evaluates until a branch short-circuits or the context stops evaluation of this path.</summary>
        public abstract Task<bool> EvaluateAsync(Find find, EvaluationContext context);
    }

    private sealed class PredicateNode(Term term) : ExpressionNode
    {
        public override async Task<bool> EvaluateAsync(Find find, EvaluationContext context)
        {
            bool result;
            if (term is SimpleTerm { Kind: SimpleKind.Quit })
            {
                context.Control = TraversalControl.Quit;

                result = true;
            }
            else if (term is SimpleTerm { Kind: SimpleKind.Prune })
            {
                if (context.IsDirectory)
                {
                    context.Prune = true;
                }

                result = true;
            }
            else if (term.IsAction)
            {
                result = await find.ExecuteActionAsync(term, context).ConfigureAwait(false);
                if (!context.Output.IsOpen)
                    context.Control = TraversalControl.Quit;
            }
            else
            {
                result = term switch
                {
                    AccessTerm access => await HasAccessAsync(access.Required).ConfigureAwait(false),
                    TimestampTerm timestamp => await IsNewerAsync(context.VisitCache.Facts.Timestamps[timestamp])
                        .ConfigureAwait(false),
                    ReferenceTerm reference => await MatchesReferenceAsync(reference).ConfigureAwait(false),
                    TypeTerm type => type.Kinds.Contains(type.Complementary
                        ? await ComplementaryKindAsync().ConfigureAwait(false) : context.Kind),
                    RegexTerm regex => regex.Matches(context),
                    PatternTerm pattern => pattern.Pattern.IsMatch(
                        pattern.Subject == PatternSubject.Name ? context.Name.Span : context.Path.Span, context.CancellationToken),
                    TimeTerm time => await MatchesTimeAsync(context.Host, context.VisitCache, time,
                        context.CancellationToken).ConfigureAwait(false),
                    SizeTerm size => await MatchesSizeAsync(context.Host, context.VisitCache, size,
                        context.CancellationToken).ConfigureAwait(false),
                    SimpleTerm { Kind: SimpleKind.Empty } => await MatchesEmptyAsync().ConfigureAwait(false),
                    SimpleTerm { Kind: SimpleKind.True } => true,
                    SimpleTerm { Kind: SimpleKind.False } => false,
                    _ => throw new InvalidOperationException("Unexpected find predicate.")
                };
            }

            return result;

            async Task<FilePathKind> ComplementaryKindAsync()
            {
                var visit = context.VisitCache;
                if (visit.Path.Lookup.LinkFollowing == FileLinkFollowing.Follow)
                {
                    if (visit.PhysicalKind is { } known)
                        return known;
                    var physical = visit.Path.WithLinkFollowing(FileLinkFollowing.NoFollow);
                    var kind = await context.Host.GetPathKindAsync(physical.Lookup, context.CancellationToken).ConfigureAwait(false);
                    visit.PhysicalKind = kind;
                    return kind;
                }
                if (context.Kind != FilePathKind.SymbolicLink)
                    return context.Kind;
                var target = await TargetAsync().ConfigureAwait(false);
                return target.Kind == FilePathKind.Missing ? FilePathKind.SymbolicLink : target.Kind;
            }

            async ValueTask<FilePathInfo> TargetAsync()
            {
                var visit = context.VisitCache;
                if (visit.Target is { } target)
                    return target;
                var followed = visit.Path.WithLinkFollowing(FileLinkFollowing.Follow);
                var result = (await context.Host.ResolvePathsAsync([followed.Lookup], FilePathInfoRequest.Metadata,
                    FileSnapshotRequest.None, context.CancellationToken).ConfigureAwait(false))[0];
                if (result.Error is { Kind: not OperationErrorKind.NotFound } error)
                    throw new ShellPathInfoException(followed.Lookup, error);
                var info = result.Error == null ? result.Info : FilePathInfo.FromKind(FilePathKind.Missing);
                visit.Target = info;
                return info;
            }

            async Task<bool> HasAccessAsync(FileAccessRights required)
            {
                var visit = context.VisitCache;
                if (context.Kind == FilePathKind.SymbolicLink)
                {
                    var target = await TargetAsync().ConfigureAwait(false);
                    return target.HasMetadata && (target.Metadata.EffectiveAccess & required) != 0;
                }
                await EnsureMetadataAsync(context.Host, visit, FileSizeRequest.KnownOnly, context.CancellationToken)
                    .ConfigureAwait(false);
                return (visit.Metadata.EffectiveAccess & required) != 0;
            }

            async Task<bool> IsNewerAsync(DateTimeOffset baseline)
            {
                var visit = context.VisitCache;
                await EnsureMetadataAsync(context.Host, visit, FileSizeRequest.KnownOnly, context.CancellationToken)
                    .ConfigureAwait(false);
                return visit.Metadata.ModifiedAt > baseline;
            }

            async Task<bool> MatchesReferenceAsync(ReferenceTerm reference)
            {
                var visit = context.VisitCache;
                var baseline = visit.Facts.References[reference.Path.Lookup];
                if (reference.Test == ReferenceTest.Newer)
                    return await IsNewerAsync(baseline.ModifiedAt).ConfigureAwait(false);
                await EnsureMetadataAsync(context.Host, visit, FileSizeRequest.KnownOnly, context.CancellationToken)
                    .ConfigureAwait(false);
                if (visit.Metadata.Identity is { } identity)
                    return identity == baseline.Identity;
                // Unknown identity must not become a positive result through ! or -o.
                context.Control = await find.ReportPathErrorAsync(context.Diagnostics, context.Output,
                    visit.Path.Display, UnknownIdentity, context.CancellationToken).ConfigureAwait(false);
                return false;
            }

            async Task<bool> MatchesEmptyAsync()
            {
                if (context.IsDirectory)
                {
                    var visit = context.VisitCache;
                    var listing = visit.Listing ??= await context.Host.ListDirectoryAsync(visit.Path.Lookup,
                        find._linkMode == LinkMode.FollowAll ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                        DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory,
                        context.CancellationToken).ConfigureAwait(false);
                    // One known child disproves emptiness. Zero known children only prove it
                    // when enumeration is complete. An indeterminate test stops even a negation.
                    if (listing.HasListing && listing.Entries.Any(entry => !entry.IsDot))
                        return false;
                    if (listing.Error is { } error)
                    {
                        context.Control = await find.ReportPathErrorAsync(context.Diagnostics, context.Output,
                            visit.Path.Display, error, context.CancellationToken).ConfigureAwait(false);
                        return false;
                    }
                    return true;
                }

                if (context.Kind != FilePathKind.File)
                    return false;
                await EnsureMetadataAsync(context.Host, context.VisitCache,
                    FileSizeRequest.Exact, context.CancellationToken).ConfigureAwait(false);
                return context.VisitCache.Metadata.GetRequiredSize() == 0;
            }
        }
    }

    private sealed class NotNode(ExpressionNode operand) : ExpressionNode
    {
        public override async Task<bool> EvaluateAsync(Find find, EvaluationContext context) =>
            !await operand.EvaluateAsync(find, context).ConfigureAwait(false);
    }

    private sealed class BinaryNode(ExpressionNode left, ExpressionTokenKind operation, ExpressionNode right) : ExpressionNode
    {
        public override async Task<bool> EvaluateAsync(Find find, EvaluationContext context)
        {
            var result = await left.EvaluateAsync(find, context).ConfigureAwait(false);
            if (context.Control != TraversalControl.Continue
                || operation == ExpressionTokenKind.And && !result
                || operation == ExpressionTokenKind.Or && result)
                return result;

            return await right.EvaluateAsync(find, context).ConfigureAwait(false);
        }
    }

    private enum ExpressionTokenKind
    {
        Term,
        And,
        Or,
        Comma,
        Not,
        OpenParen,
        CloseParen
    }

    private readonly struct ExpressionToken
    {
        private ExpressionToken(ExpressionTokenKind kind, Term? term)
        {
            Kind = kind;
            Term = term;
        }

        public ExpressionTokenKind Kind { get; }

        public Term? Term { get; }

        public static ExpressionToken TermToken(Term term) => new(ExpressionTokenKind.Term, term);

        public static ExpressionToken NotToken() => new(ExpressionTokenKind.Not, default);

        public static ExpressionToken AndToken() => new(ExpressionTokenKind.And, default);

        public static ExpressionToken Operator(ExpressionTokenKind kind) => new(kind, default);

        public static ExpressionToken OpenParenToken() => new(ExpressionTokenKind.OpenParen, default);

        public static ExpressionToken CloseParenToken() => new(ExpressionTokenKind.CloseParen, default);
    }

    /// <summary>Metadata and listing information retained for one visit.</summary>
    private sealed class VisitCache(ResolvedPath path, SearchFacts facts)
    {
        public SearchFacts Facts { get; } = facts;
        public ResolvedPath Path { get; } = path;
        public FilePathInfo? Target { get; set; }
        public FilePathKind? PhysicalKind { get; set; }

        public DirectoryListingResult? Listing { get; set; }

        /// <summary> Tracks whether metadata has been loaded for the current path. </summary>
        public bool Loaded { get; set; }

        /// <summary> Stores the loaded metadata when <see cref="Loaded"/> is true. </summary>
        public FileMetadata Metadata { get; set; }
    }

    /// <summary> Indicates whether traversal should continue after evaluating a path. </summary>
    private enum TraversalControl
    {
        Continue,
        // A listing failure skips the failed path and prevents deletion of its ancestors.
        SkipPath,
        Quit
    }

    /// <summary> Selects when expressions run relative to a directory's children. </summary>
    private enum TraversalOrder
    {
        PreOrder,
        PostOrder,
        Delete
    }

    /// <summary> Represents the traversal decisions for a path. </summary>
    private readonly struct EvaluationResult(bool prune, TraversalControl control)
    {
        public bool Prune { get; } = prune;

        public TraversalControl Control { get; } = control;
    }

    private sealed class FindRuntimeErrorException(string message) : Exception(message);

    private enum SimpleKind { True, False, Empty, Prune, Quit, Print, Print0, Ls, Delete }
    private enum TimeUnit { Minutes, Days }
    private enum PatternSubject { Path, Name }

    /// <summary> Enumerates numeric comparison modes for size/time predicates. </summary>
    private enum NumericComparison
    {
        Equal,
        LessThan,
        GreaterThan
    }

    /// <summary>
    /// A semicolon action substitutes the current path in each word. A batch has
    /// a literal prefix and one final {}. With no prefix the first path names the command.
    /// </summary>
    private sealed class ExecAction
    {
        private const string LimitError = "find: -exec command exceeds the 65536-argument or 16 MiB UTF-16 argument limit";
        private readonly CommandInvocation _parent;
        private readonly string? _command;
        private readonly ShellValue[] _arguments;
        private readonly bool _batched;
        private readonly long _occurrences;
        private readonly long _literalCharacters;
        private List<ShellValue> _paths = [];
        private long _pathCharacters;
        private MemoryCapacity? _memory;

        public ExecAction(CommandInvocation parent, string? command, ShellValue[] arguments, bool batched)
        {
            _parent = parent;
            _command = command;
            _arguments = arguments;
            _batched = batched;
            _occurrences = command.AsSpan().Count(ExecPlaceholder.AsSpan());
            _literalCharacters = command?.Length ?? 0;
            foreach (var argument in arguments)
            {
                _occurrences += argument.Bytes.Span.Count("{}"u8);
                _literalCharacters += Encoding.UTF8.GetCharCount(argument.Bytes.Span);
            }
            _literalCharacters -= _occurrences * ExecPlaceholder.Length;
        }

        public async Task<bool> ExecuteAsync(Find find, IShellHost host, ReadOnlyMemory<byte> path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var characters = _batched || _occurrences != 0 ? Encoding.UTF8.GetCharCount(path.Span) : 0;
            if (_batched)
            {
                if (!Fits(1, characters))
                    throw new FindRuntimeErrorException(LimitError);
                if (!Fits(_paths.Count + 1, _pathCharacters + characters))
                    await FlushAsync(find, host, cancellationToken).ConfigureAwait(false);

                // Keep display bytes alive through dispatch. Include the growing list,
                // final vector and a possible decoded command name in the reservation.
                _memory ??= new MemoryCapacity(host.MemoryBudget, 256L + 16L * _arguments.Length);
                _memory.Grow(96L + path.Length + (_command is null && _paths.Count == 0 ? 2L * characters : 0));
                _paths.Add(ShellValue.FromBytes(path));
                _pathCharacters += characters;
                return true;

                bool Fits(int count, long pathCharacters) =>
                    (long)_arguments.Length + count - (_command is null ? 1 : 0) <= CommandArgumentLimits.MaximumCount
                    && _literalCharacters + pathCharacters <= CommandArgumentLimits.MaximumCharacters;
            }

            var expanded = _literalCharacters + _occurrences * characters;
            if (_arguments.Length > CommandArgumentLimits.MaximumCount || expanded > CommandArgumentLimits.MaximumCharacters)
                throw new FindRuntimeErrorException(LimitError);

            var command = _command ?? throw new InvalidOperationException("A single execution requires a command.");
            if (_occurrences == 0)
                return await RunAsync(host, command, _arguments, cancellationToken).ConfigureAwait(false);

            using var memory = host.MemoryBudget.CreateScope();
            memory.Reserve(32L + 16L * _arguments.Length);
            if (command.Contains(ExecPlaceholder, StringComparison.Ordinal))
            {
                var commandLength = command.Length + (long)command.AsSpan().Count(ExecPlaceholder.AsSpan()) * (characters - ExecPlaceholder.Length);
                memory.Reserve(64L + 2L * (characters + commandLength));
                command = command.Replace(ExecPlaceholder, Utf8Text.Decode(path), StringComparison.Ordinal);
            }
            var arguments = new ShellValue[_arguments.Length];
            for (var index = 0; index < arguments.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                arguments[index] = Expand(_arguments[index]);
            }
            return await RunAsync(host, command, arguments, cancellationToken).ConfigureAwait(false);

            ShellValue Expand(ShellValue argument)
            {
                var source = argument.Bytes.Span;
                if (source.SequenceEqual("{}"u8))
                    return ShellValue.FromBytes(path);
                var count = source.Count("{}"u8);
                if (count == 0)
                    return argument;

                var length = checked(source.Length + count * (path.Length - ExecPlaceholder.Length));
                memory.Reserve(32L + length);
                var bytes = new byte[length];
                var remaining = bytes.AsSpan();
                int offset;
                while ((offset = source.IndexOf("{}"u8)) >= 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    source[..offset].CopyTo(remaining);
                    path.Span.CopyTo(remaining[offset..]);
                    remaining = remaining[(offset + path.Length)..];
                    source = source[(offset + ExecPlaceholder.Length)..];
                }
                source.CopyTo(remaining);
                return ShellValue.FromBytes(bytes);
            }
        }

        public async Task FlushAsync(Find find, IShellHost host, CancellationToken cancellationToken)
        {
            if (_paths.Count == 0)
                return;

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var start = _command is null ? 1 : 0;
                var arguments = new ShellValue[_arguments.Length + _paths.Count - start];
                _arguments.CopyTo(arguments, 0);
                _paths.CopyTo(start, arguments, _arguments.Length, _paths.Count - start);
                if (!await RunAsync(host, _command ?? _paths[0].ToUtf8String(), arguments, cancellationToken).ConfigureAwait(false))
                    find._hadError = true;
            }
            finally
            {
                Clear();
            }
        }

        public void Clear()
        {
            _paths = [];
            _pathCharacters = 0;
            _memory?.Dispose();
            _memory = null;
        }

        private async Task<bool> RunAsync(IShellHost host, string command, ShellValue[] arguments, CancellationToken cancellationToken)
        {
            var invocation = _parent.CreateChild(command, arguments, _parent.Environment, _parent.StdIn, _parent.StdOut, _parent.StdErr);
            var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, cancellationToken).ConfigureAwait(false);
            return result.ShellExitCode == 0;
        }
    }

    private readonly record struct SizePredicate(NumericComparison Comparison, ulong Count, int UnitBytes)
    {
        public bool Matches(long size)
        {
            var units = (ulong)NumberFormatting.GetBlockCount(size, UnitBytes);
            return Comparison switch
            {
                NumericComparison.LessThan => units < Count,
                NumericComparison.GreaterThan => units > Count,
                _ => units == Count
            };
        }

        public static bool TryParse(ReadOnlySpan<char> text, out SizePredicate predicate)
        {
            predicate = default;
            var comparison = text switch
            {
                ['+', ..] => NumericComparison.GreaterThan,
                ['-', ..] => NumericComparison.LessThan,
                _ => NumericComparison.Equal
            };
            if (comparison != NumericComparison.Equal)
                text = text[1..];
            if (text.IsEmpty)
                return false;

            var unit = text[^1] switch
            {
                'c' => 1,
                'w' => 2,
                'b' => 512,
                'k' => 1024,
                'M' => 1024 * 1024,
                'G' => 1024 * 1024 * 1024,
                _ => 0
            };
            if (unit != 0)
                text = text[..^1];
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                return false;

            predicate = new SizePredicate(comparison, count, unit == 0 ? 512 : unit);
            return true;
        }
    }

    /// <summary>A parsed term. Only output, dispatch and deletion suppress implicit printing.</summary>
    private abstract record Term
    {
        public bool IsAction => this is SimpleTerm { Kind: SimpleKind.Print or SimpleKind.Print0 or SimpleKind.Ls
            or SimpleKind.Delete } or PrintfTerm or ExecTerm;
        public bool CanMutate => this is SimpleTerm { Kind: SimpleKind.Delete } or ExecTerm;
        public bool NeedsSize => this is SimpleTerm { Kind: SimpleKind.Empty or SimpleKind.Ls }
            or SizeTerm or PrintfTerm { Format.NeedsSize: true };
    }

    private sealed record SimpleTerm(SimpleKind Kind) : Term;
    private sealed record PatternTerm(PatternSubject Subject, FileNamePattern Pattern) : Term;
    private sealed record AccessTerm(FileAccessRights Required) : Term;
    private enum ReferenceTest { Newer, SameFile }
    private sealed record ReferenceTerm(ReferenceTest Test, ResolvedPath Path) : Term;
    private sealed record TypeTerm(IReadOnlySet<FilePathKind> Kinds, bool Complementary) : Term;
    private sealed record TimestampTerm(string Text) : Term;
    private sealed record TimeTerm(TimeUnit Unit, NumericComparison Comparison, decimal Count, bool DayStart) : Term
    {
        public bool Matches(TimeSpan age)
        {
            // GNU find numbers the current day 0 and the current minute 1. Its
            // negative day comparison includes the second at the cutoff. Compare
            // ticks directly so neither rounding nor a large count moves a boundary.
            var days = Unit == TimeUnit.Days;
            var width = days ? TimeSpan.TicksPerDay : TimeSpan.TicksPerMinute;
            var threshold = Count * width;
            if (Comparison == NumericComparison.LessThan)
                return age.Ticks < threshold + (days ? TimeSpan.TicksPerSecond : 0);

            var end = threshold + (days ? width : 0);
            return Comparison == NumericComparison.GreaterThan
                ? age.Ticks > end
                : age.Ticks >= end - width && age.Ticks < end;
        }
    }

    private sealed record SizeTerm(SizePredicate Size) : Term;
    private sealed record Report(ResolvedPath Path)
    {
        // Preserve directory requirements and parent traversals in the sharing key.
        public string Key { get; } = Path.Lookup.Path.EndsWith('/') || Path.Lookup.Path.EndsWith("/.", StringComparison.Ordinal)
            ? Path.Lookup.Path : PathResolution.GetTraversalKey(Path.Lookup, Path.Absolute);
    }
    private sealed record PrintfTerm(PrintFormat Format, Report? Report) : Term;
    private sealed record ExecTerm(ExecAction Action) : Term;

    /// <summary> Parses find command-line arguments into paths and predicate terms. </summary>
    private sealed class Parser(CommandInvocation invocation, IUnixRegexEngine? engine, UnixRegexTextMode mode)
    {
        /// <summary> Negation token for find expressions. </summary>
        private const string TokenNot = "!";
        /// <summary> Short option token for <c>-o</c> (OR). </summary>
        private const char OptionOr = 'o';
        /// <summary> Short option token for <c>-a</c> (AND). </summary>
        private const char OptionAnd = 'a';
        /// <summary> Open parenthesis token. </summary>
        private const string TokenOpenParen = "(";
        /// <summary> Close parenthesis token. </summary>
        private const string TokenCloseParen = ")";

        /// <summary> Stores the invocation being parsed. </summary>
        private readonly CommandInvocation _invocation = invocation;
        /// <summary> Accumulates path arguments before predicates. </summary>
        private readonly List<ResolvedPath> _paths = [];
        private TextInputOperand? _filesFrom;
        private bool _dayStart;
        private bool _extendedRegex;
        /// <summary> Accumulates predicate expression tokens. </summary>
        private readonly List<ExpressionToken> _expressionTokens = [];
        /// <summary> Accumulates batched exec actions to flush at the end. </summary>
        private readonly List<ExecAction> _execPlusActions = [];
        private static readonly ReadOnlyMemory<byte> ErrorInvalidExpression = "find: invalid expression\n"u8.ToArray();
        private int _errorCode = 2;
        private ReadOnlyMemory<byte> _error;
        private readonly ShellPath _currentDirectory = invocation.CurrentDirectory;
        /// <summary> Stores the parsed maximum depth, when provided. </summary>
        private int? _maxDepth;
        /// <summary> Stores the parsed minimum depth, defaulting to zero. </summary>
        private int _minDepth;
        /// <summary> Tracks whether arguments are still being treated as start paths. </summary>
        private bool _parsingPaths = true;
        /// <summary> Tracks the last emitted expression token, when any. </summary>
        private ExpressionTokenKind? _lastExpressionToken;
        /// <summary>Tracks whether prune or quit may stop recursive traversal early.</summary>
        private bool _mayStopTraversal;
        /// <summary>Tracks pruning so deletion cannot silently ignore an excluded subtree.</summary>
        private bool _hasPrune;
        private bool _explicitDepth;
        /// <summary>Deletion requires evaluating directories after their children.</summary>
        private TraversalOrder _traversalOrder;
        private LinkMode _linkMode;
        /// <summary>Tracks whether the expression contains an explicit action.</summary>
        private bool _hasExplicitAction;

        public IShellTool Parse()
        {
            var parser = new CommandLineOptionParser(_invocation.Arguments, allowSingleDashLongOptions: true);
            while (parser.TryRead(out var item))
            {
                switch (item.Kind)
                {
                    case CommandLineOptionKind.Argument:
                        if (!_invocation.TryDecodeArgument(item.ArgumentValue, out var argument, out _error))
                            return BuildErrorTool();
                        // GNU accepts a literal comma as a starting path before the expression.
                        if (argument == "," && !_parsingPaths)
                        {
                            AddOperator(ExpressionTokenKind.Comma);
                            continue;
                        }
                        if (IsNegationToken(argument))
                        {
                            _parsingPaths = false;
                            AddExpressionToken(ExpressionToken.NotToken());
                            continue;
                        }

                        if (IsOpenParenToken(argument))
                        {
                            _parsingPaths = false;
                            AddOpenParen();
                            continue;
                        }

                        if (IsCloseParenToken(argument))
                        {
                            _parsingPaths = false;
                            AddCloseParen();
                            continue;
                        }

                        if (_parsingPaths)
                        {
                            if (!PathResolution.TryResolveReadArgument(argument, _currentDirectory, out var operand))
                            {
                                _errorCode = 1;
                                _error = "find: invalid starting path\n"u8.ToArray();
                                return BuildErrorTool();
                            }
                            _paths.Add(operand);
                            continue;
                        }

                        _error = FormatUnknownPredicate(item.ArgumentValue.Bytes);
                        return BuildErrorTool();
                    case CommandLineOptionKind.ShortOption:
                        if (IsOrOperator(item.ShortName))
                        {
                            _parsingPaths = false;
                            AddOperator(ExpressionTokenKind.Or);
                            continue;
                        }

                        if (IsAndOperator(item.ShortName))
                        {
                            _parsingPaths = false;
                            AddOperator(ExpressionTokenKind.And);
                            continue;
                        }

                        if (_parsingPaths && _paths.Count == 0 && IsSymlinkMode(item.ShortName))
                        {
                            _linkMode = item.ShortName switch
                            {
                                (byte)'H' => LinkMode.FollowRoots,
                                (byte)'L' => LinkMode.FollowAll,
                                _ => LinkMode.Physical
                            };
                            continue;
                        }

                        _parsingPaths = false;
                        _error = FormatUnknownPredicate(new byte[] { (byte)'-', item.ShortName });
                        return BuildErrorTool();
                    case CommandLineOptionKind.LongOption:
                        if (!_invocation.TryDecodeArgument(item.LongName, out var name, out _error))
                            return BuildErrorTool();
                        if (string.Equals(name, "help", StringComparison.Ordinal))
                        {
                            if (item.HasValue)
                            {
                                _error = "find: --help does not accept a value\n"u8.ToArray();
                                return BuildErrorTool();
                            }
                            return new TextToolHelp(HelpMessage, _invocation.StdOut, failureExitCode: 1);
                        }
                        _parsingPaths = false;
                        if (!_invocation.TryDecodeArgument(item.Value, out var optionValue, out _error)
                            || !ParseLongOption(parser, name, optionValue, item.HasValue))
                        {
                            return BuildErrorTool();
                        }

                        continue;
                }
            }

            if (!TryBuildExpression(out var expression))
            {
                _error = ErrorInvalidExpression;
                return BuildErrorTool();
            }

            if (_hasPrune && !_explicitDepth && _traversalOrder == TraversalOrder.Delete)
            {
                _error = Utf8Text.Encode("find: -delete cannot be combined with -prune; deletion visits children first\n");
                return BuildErrorTool();
            }

            StartingPoints roots;
            if (_filesFrom is { } source)
            {
                if (_paths.Count > 0)
                {
                    _errorCode = 1;
                    _error = "find: file operands cannot be combined with -files0-from\n"u8.ToArray();
                    return BuildErrorTool();
                }
                roots = new FileList(source, _currentDirectory, _invocation.StdIn);
            }
            else
            {
                if (_paths.Count == 0)
                    _paths.Add(new ResolvedPath(Utf8Text.Encode("."), _currentDirectory));
                roots = new Operands(_paths);
            }

            return new Find(
                roots,
                new SearchSetup(_expressionTokens, engine, mode),
                expression,
                _execPlusActions,
                _invocation.StdOut,
                _invocation.StdErr,
                _maxDepth,
                _minDepth,
                _mayStopTraversal,
                _traversalOrder,
                _linkMode,
                _hasExplicitAction,
                _expressionTokens.Any(static token => token.Term is { NeedsSize: true })
                    ? FileSizeRequest.Exact : FileSizeRequest.KnownOnly);
        }

        /// <summary>
        /// Builds a configured tool instance that emits the stored parse error.
        /// </summary>
        private IShellTool BuildErrorTool() =>
            new Error(_error.IsEmpty ? ErrorInvalidExpression : _error, _invocation, _errorCode);

        /// <summary>
        /// Parses a long option and updates term parsing state.
        /// </summary>
        private bool ParseLongOption(
            CommandLineOptionParser parser,
            string name,
            string value,
            bool hasValue)
        {
            switch (name)
            {
                case "maxdepth":
                case "mindepth":
                    return ParseDepth(parser, value, hasValue, isMax: name == "maxdepth");
                case "files0-from":
                    if (!TryReadValue(parser, value, hasValue, out var file))
                    {
                        _errorCode = 1;
                        return false;
                    }
                    if (file == "-")
                        _filesFrom = TextInputOperand.StandardInput;
                    else if (PathResolution.TryResolveReadArgument(file, _currentDirectory, out var source))
                        _filesFrom = new TextInputOperand(source);
                    else
                    {
                        _errorCode = 1;
                        _error = "find: invalid file list path\n"u8.ToArray();
                        return false;
                    }
                    return AddSimple(SimpleKind.True);
                case "newermt":
                    if (!TryReadValue(parser, value, hasValue, out var date))
                    {
                        _errorCode = 1;
                        return false;
                    }
                    AddTerm(new TimestampTerm(date));
                    return true;
                case "newermm":
                case "newer":
                case "samefile":
                    if (!TryReadValue(parser, value, hasValue, out var raw)
                        || !PathResolution.TryResolveReadArgument(raw, _currentDirectory, out var path))
                    {
                        _errorCode = 1;
                        return false;
                    }
                    var policy = _linkMode == LinkMode.Physical ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow;
                    AddTerm(new ReferenceTerm(name == "samefile" ? ReferenceTest.SameFile : ReferenceTest.Newer,
                        path.WithLinkFollowing(policy)));
                    return true;
                case "type":
                case "xtype":
                    return ParseType(parser, value, hasValue, name == "xtype");
                case "regextype":
                    if (!TryReadValue(parser, value, hasValue, out var dialect) || dialect != "posix-extended")
                    {
                        _errorCode = 1;
                        _error = "find: only -regextype posix-extended is supported\n"u8.ToArray();
                        return false;
                    }
                    _extendedRegex = true;
                    return AddSimple(SimpleKind.True);
                case "regex":
                case "iregex":
                    if (!_extendedRegex || engine == null || name == "iregex" && engine is not IUnixCaseInsensitiveRegexEngine)
                    {
                        _errorCode = 1;
                        _error = "find: regex tests require -regextype posix-extended and a compatible regex provider\n"u8.ToArray();
                        return false;
                    }
                    if (!TryReadValue(parser, value, hasValue, out var pattern))
                    {
                        _errorCode = 1;
                        return false;
                    }
                    AddTerm(new RegexTerm(pattern, name == "iregex"));
                    return true;
                case "name":
                case "iname":
                    return ParsePattern(parser, value, hasValue, PatternSubject.Name, name == "iname");
                case "path":
                case "ipath":
                case "wholename":
                case "iwholename":
                    return ParsePattern(parser, value, hasValue, PatternSubject.Path, name[0] == 'i');
                case "printf":
                    return ParsePrintf(parser, value, hasValue, null);
                case "fprint":
                case "fprint0":
                case "fprintf":
                    if (!TryReadValue(parser, value, hasValue, out var output)
                        || !PathResolution.TryResolveArgument(output, _currentDirectory, out var destination))
                    {
                        _errorCode = 1;
                        _error = "find: invalid report path\n"u8.ToArray();
                        return false;
                    }
                    var report = new Report(destination);
                    if (name == "fprintf")
                        return ParsePrintf(parser, string.Empty, false, report);
                    AddTerm(new PrintfTerm(new PrintFormat(name == "fprint" ? "%p\n" : "%p\0"), report));
                    return true;
                case "mtime":
                case "mmin":
                    return ParseNumeric(parser, value, hasValue, name == "mtime" ? TimeUnit.Days : TimeUnit.Minutes);
                case "size":
                    return ParseSize(parser, value, hasValue);
            }
            if (hasValue)
            {
                _errorCode = 1;
                _error = Utf8Text.Encode($"find: -{name} does not accept a value\n");
                return false;
            }
            switch (name)
            {
                case "and":
                case "or":
                    AddOperator(name == "and" ? ExpressionTokenKind.And : ExpressionTokenKind.Or);
                    return true;
                case "not":
                    AddExpressionToken(ExpressionToken.NotToken());
                    return true;
                case "daystart":
                    _dayStart = true;
                    return AddSimple(SimpleKind.True);
                case "follow":
                    _linkMode = LinkMode.FollowAll;
                    return AddSimple(SimpleKind.True);
                case "depth":
                    _explicitDepth = true;
                    if (_traversalOrder == TraversalOrder.PreOrder)
                        _traversalOrder = TraversalOrder.PostOrder;
                    return AddSimple(SimpleKind.True);
                case "exec":
                    return ParseExec(parser);
                case "prune":
                    _hasPrune = true;
                    _mayStopTraversal = true;
                    return AddSimple(SimpleKind.Prune);
                case "quit":
                    _mayStopTraversal = true;
                    return AddSimple(SimpleKind.Quit);
                case "delete":
                    _traversalOrder = TraversalOrder.Delete;
                    return AddSimple(SimpleKind.Delete);
                case "readable":
                case "writable":
                case "executable":
                    AddTerm(new AccessTerm(name switch
                    {
                        "readable" => FileAccessRights.Read,
                        "writable" => FileAccessRights.Write,
                        _ => FileAccessRights.Execute
                    }));
                    return true;
                case "print": return AddSimple(SimpleKind.Print);
                case "print0": return AddSimple(SimpleKind.Print0);
                case "ls": return AddSimple(SimpleKind.Ls);
                case "empty": return AddSimple(SimpleKind.Empty);
                case "true": return AddSimple(SimpleKind.True);
                case "false": return AddSimple(SimpleKind.False);
                default:
                    _error = FormatUnknownPredicate(Utf8Text.Encode("-" + name));
                    return false;
            }
        }

        private bool AddSimple(SimpleKind kind)
        {
            AddTerm(new SimpleTerm(kind));
            return true;
        }

        /// <summary>
        /// Parses -maxdepth/-mindepth values into depth terms.
        /// </summary>
        private bool ParseDepth(CommandLineOptionParser parser, string value, bool hasValue, bool isMax)
        {
            if (!TryReadValue(parser, value, hasValue, out var depthValue))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            if (!Integers.TryParseInt(depthValue.AsSpan(), out var depth) || depth < 0)
            {
                _error = ErrorInvalidExpression;
                return false;
            }

            if (isMax)
            {
                _maxDepth = depth;
            }
            else
            {
                _minDepth = depth;
            }

            return AddSimple(SimpleKind.True);
        }

        /// <summary>
        /// Parses -type predicates into a term.
        /// </summary>
        private bool ParseType(CommandLineOptionParser parser, string value, bool hasValue, bool complementary)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            var kinds = new HashSet<FilePathKind>();
            for (var index = 0; index <= text.Length; index += 2)
            {
                var kind = index == text.Length ? FilePathKind.Missing : text[index] switch
                {
                    'f' => FilePathKind.File,
                    'd' => FilePathKind.Directory,
                    'l' => FilePathKind.SymbolicLink,
                    'b' => FilePathKind.BlockDevice,
                    'c' => FilePathKind.CharacterDevice,
                    'p' => FilePathKind.Fifo,
                    's' => FilePathKind.Socket,
                    _ => FilePathKind.Missing
                };
                if (kind == FilePathKind.Missing || !kinds.Add(kind)
                    || index + 1 < text.Length && text[index + 1] != ',')
                {
                    _error = ErrorInvalidExpression;
                    _errorCode = 1;
                    return false;
                }
            }

            AddTerm(new TypeTerm(kinds, complementary));
            return true;
        }

        /// <summary>
        /// Parses -name/-path patterns into a term.
        /// </summary>
        private bool ParsePattern(CommandLineOptionParser parser, string value, bool hasValue, PatternSubject subject, bool ignoreCase)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            if (!_invocation.TryChargeArgumentCopies(Encoding.UTF8.GetByteCount(text) * (text.Contains('\\') ? 2L : 1L), out _error))
                return false;
            AddTerm(new PatternTerm(subject, new FileNamePattern(text, ignoreCase)));
            return true;
        }

        private bool ParsePrintf(CommandLineOptionParser parser, string value, bool hasValue, Report? report)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            // The compiled action owns the encoded literal bytes and at most
            // two parts per directive, including spare list capacity.
            if (!_invocation.TryChargeArgumentCopies(Encoding.UTF8.GetByteCount(text)
                    + 48L * text.AsSpan().Count('%'), out _error))
                return false;
            var format = new PrintFormat(text);
            if (report != null && format.Error != null)
            {
                _errorCode = 1;
                _error = Utf8Text.EncodeLine(format.Error);
                return false;
            }
            AddTerm(new PrintfTerm(format, report));
            return true;
        }

        /// <summary>
        /// Parses numeric time predicates such as -mtime/-mmin.
        /// </summary>
        private bool ParseNumeric(CommandLineOptionParser parser, string value, bool hasValue, TimeUnit unit)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            if (!TryParseComparison(text.AsSpan(), out var comparison, out var numericValue))
            {
                _error = ErrorInvalidExpression;
                return false;
            }

            AddTerm(new TimeTerm(unit, comparison, numericValue, _dayStart));
            return true;
        }

        /// <summary>
        /// Parses -size predicates into a size term.
        /// </summary>
        private bool ParseSize(CommandLineOptionParser parser, string value, bool hasValue)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            if (!SizePredicate.TryParse(text, out var size))
            {
                _errorCode = 1;
                _error = "find: invalid argument to -size\n"u8.ToArray();
                return false;
            }

            AddTerm(new SizeTerm(size));
            return true;
        }

        /// <summary>
        /// Parses -exec ... ; or -exec ... + actions into an execution term.
        /// </summary>
        private bool ParseExec(CommandLineOptionParser parser)
        {
            var words = new List<ShellValue>();
            long occurrences = 0;
            while (parser.TryReadRaw(out var word))
            {
                var bytes = word.Bytes.Span;
                var batch = bytes.SequenceEqual("+"u8) && words.Count != 0 && words[^1].Bytes.Span.IndexOf("{}"u8) >= 0;
                if (bytes.SequenceEqual(";"u8) || batch)
                {
                    if (words.Count == 0)
                        break;
                    if (batch)
                    {
                        if (occurrences != 1 || !words[^1].Bytes.Span.SequenceEqual("{}"u8))
                        {
                            _error = "find: -exec ... + requires one standalone {} immediately before +\n"u8.ToArray();
                            _errorCode = 1;
                            return false;
                        }
                        words.RemoveAt(words.Count - 1);
                    }

                    string? command = null;
                    if (words.Count != 0 && !words[0].TryGetUtf8Text(out command))
                    {
                        _error = "find: -exec command name must be valid UTF-8\n"u8.ToArray();
                        _errorCode = 1;
                        return false;
                    }
                    var action = new ExecAction(_invocation, command, words.Skip(1).ToArray(), batch);
                    if (batch)
                        _execPlusActions.Add(action);
                    AddTerm(new ExecTerm(action));
                    return true;
                }

                if (!_invocation.TryChargeArgumentCopies(bytes.Length, out _error))
                    return false;
                occurrences += bytes.Count("{}"u8);
                words.Add(word);
            }

            _error = "find: missing argument to -exec\n"u8.ToArray();
            _errorCode = 1;
            return false;
        }

        /// <summary>
        /// Adds a term to the current term list, handling implicit operators.
        /// </summary>
        private void AddTerm(Term term)
        {
            _hasExplicitAction |= term.IsAction;
            AddExpressionToken(ExpressionToken.TermToken(term));
        }

        private void AddExpressionToken(ExpressionToken token)
        {
            if (NeedsImplicitAnd(token.Kind))
            {
                _expressionTokens.Add(ExpressionToken.AndToken());
                _lastExpressionToken = ExpressionTokenKind.And;
            }

            _expressionTokens.Add(token);
            _lastExpressionToken = token.Kind;
        }

        private void AddOperator(ExpressionTokenKind kind)
        {
            _expressionTokens.Add(ExpressionToken.Operator(kind));
            _lastExpressionToken = kind;
        }

        private void AddOpenParen()
        {
            AddExpressionToken(ExpressionToken.OpenParenToken());
        }

        private void AddCloseParen()
        {
            _expressionTokens.Add(ExpressionToken.CloseParenToken());
            _lastExpressionToken = ExpressionTokenKind.CloseParen;
        }

        private bool NeedsImplicitAnd(ExpressionTokenKind next)
        {
            if (_lastExpressionToken == null)
            {
                return false;
            }

            return (_lastExpressionToken == ExpressionTokenKind.Term
                    || _lastExpressionToken == ExpressionTokenKind.CloseParen)
                && (next == ExpressionTokenKind.Term
                    || next == ExpressionTokenKind.OpenParen || next == ExpressionTokenKind.Not);
        }

        private bool TryBuildExpression(out ExpressionNode? expression)
        {
            expression = null;
            if (_expressionTokens.Count == 0)
            {
                return true;
            }

            var nodes = new Stack<ExpressionNode>();
            var operators = new Stack<ExpressionTokenKind>();
            var needsOperand = true;
            foreach (var token in _expressionTokens)
            {
                switch (token.Kind)
                {
                    case ExpressionTokenKind.Term when token.Term is { } term:
                        nodes.Push(new PredicateNode(term));
                        needsOperand = false;
                        break;
                    case ExpressionTokenKind.Not:
                    case ExpressionTokenKind.OpenParen:
                        operators.Push(token.Kind);
                        break;
                    case ExpressionTokenKind.And:
                    case ExpressionTokenKind.Or:
                    case ExpressionTokenKind.Comma:
                        if (needsOperand)
                            return false;
                        while (operators.TryPeek(out var top) && top != ExpressionTokenKind.OpenParen
                            && Precedence(top) >= Precedence(token.Kind))
                            Reduce();
                        operators.Push(token.Kind);
                        needsOperand = true;
                        break;
                    case ExpressionTokenKind.CloseParen:
                        if (needsOperand)
                            return false;
                        while (operators.TryPeek(out var group) && group != ExpressionTokenKind.OpenParen)
                            Reduce();
                        if (!operators.TryPop(out _))
                            return false;
                        break;
                }
            }

            if (needsOperand)
                return false;
            while (operators.Count > 0)
            {
                if (operators.Peek() == ExpressionTokenKind.OpenParen)
                    return false;
                Reduce();
            }

            expression = nodes.Pop();
            return true;

            static int Precedence(ExpressionTokenKind kind) => kind switch
            {
                ExpressionTokenKind.Not => 4,
                ExpressionTokenKind.And => 3,
                ExpressionTokenKind.Or => 2,
                ExpressionTokenKind.Comma => 1,
                _ => throw new InvalidOperationException()
            };

            void Reduce()
            {
                var kind = operators.Pop();
                var right = nodes.Pop();
                if (kind == ExpressionTokenKind.Not)
                    nodes.Push(new NotNode(right));
                else
                {
                    var left = nodes.Pop();
                    nodes.Push(new BinaryNode(left, kind, right));
                }
            }
        }

        /// <summary>
        /// Returns true when a token represents logical negation.
        /// </summary>
        private static bool IsNegationToken(string value) =>
            string.Equals(value, TokenNot, StringComparison.Ordinal);

        private static bool IsOpenParenToken(string value) =>
            string.Equals(value, TokenOpenParen, StringComparison.Ordinal);

        private static bool IsCloseParenToken(string value) =>
            string.Equals(value, TokenCloseParen, StringComparison.Ordinal);

        private static bool IsOrOperator(byte option) => option == OptionOr;

        private static bool IsAndOperator(byte option) => option == OptionAnd;

        /// <summary>
        /// Returns true when a short option selects symlink handling mode.
        /// </summary>
        private static bool IsSymlinkMode(byte option) =>
            option is (byte)'L' or (byte)'H' or (byte)'P';

        private bool TryReadValue(
            CommandLineOptionParser parser,
            string value,
            bool hasValue,
            out string result)
        {
            if (hasValue)
            {
                result = value;
                return true;
            }

            var found = parser.TryReadRaw(out var rawValue);
            result = string.Empty;
            return found && _invocation.TryDecodeArgument(rawValue, out result, out _error);
        }

        /// <summary>
        /// Parses a comparison prefix and fractional age.
        /// </summary>
        private static bool TryParseComparison(ReadOnlySpan<char> span, out NumericComparison comparison, out decimal value)
        {
            comparison = NumericComparison.Equal;
            value = 0;
            if (span.IsEmpty)
            {
                return false;
            }

            if (span[0] == '+')
            {
                comparison = NumericComparison.GreaterThan;
                span = span[1..];
            }
            else if (span[0] == '-')
            {
                comparison = NumericComparison.LessThan;
                span = span[1..];
            }

            // Bound the product with TicksPerDay even for ages beyond the host date range.
            return decimal.TryParse(span, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out value) && value <= 1e15m;
        }

        /// <summary>
        /// Formats an unknown predicate error message.
        /// </summary>
        private static ReadOnlyMemory<byte> FormatUnknownPredicate(ReadOnlyMemory<byte> name) =>
            ByteMemoryBuilder.CreateUnaccounted(0).Append("find: unknown predicate: "u8).Append(name).Append((byte)'\n').ToMemory();
    }
}
