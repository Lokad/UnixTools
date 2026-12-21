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
public sealed class Find : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: find [PATH...] [EXPRESSION]
        Walk PATHs (default '.') and print matching paths unless an output,
        -exec or -delete action is specified.

        Filters:
          -maxdepth N, -mindepth N   limit depth; starting paths are at depth 0
          -type f|d|b|c|p|s|l       file, directory, block/char device, FIFO, socket, symlink
          -name GLOB, -iname GLOB    match basenames; -iname ignores case
          -path GLOB, -ipath GLOB    match paths; -ipath ignores case
          -mtime [+|-]N             age in complete 24-hour periods
          -mmin [+|-]N              age in complete minutes
          -size [+|-]N[kMG]         size in bytes, or powers-of-1024 units
          -empty                    empty files or directories
        Numeric prefixes: +N means greater than N, -N less than N, N exactly N.

        Expressions (in precedence order):
          ( EXPR ), ! TEST, -not TEST
          EXPR -a EXPR              AND; also implied between adjacent predicates
          EXPR -o EXPR              OR; evaluated with short-circuiting
        Quote glob patterns and escape parentheses from the shell.

        Actions:
          -print, -print0           print paths with LF or NUL delimiters
          -printf FORMAT           print formatted fields (see below)
          -ls                      print detailed file metadata
          -exec COMMAND ... {} \;   run a command for each match
          -exec COMMAND ... {} +    run a command with batches of matching paths
          -delete                  delete children before directories; excludes -prune
          -prune                   skip descending into this directory
          -quit                    stop the search

        Printf fields: %p %f %h %H %P %s %b %k %S %d %M %m %t %y %%.
        Time fields include %TY, %Tm, %Td and %T@. Escapes include \n, \t, \0, \c, \\.
        A final LF is added unless the formatted output ends in LF or NUL.

        -H, -L, -P and -follow are accepted and do not change traversal.
        --help displays this help and exits without walking paths or running actions.

        Example:
          find /archive -maxdepth 1 -type f -mtime +90 -print

        """.ReplaceLineEndings("\n"));

    /// <summary> Placeholder token used by <c>-exec</c> expansions. </summary>
    private const string ExecPlaceholder = "{}";

    /// <summary> Gets the starting paths to traverse. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    /// <summary> Gets whether the expression contains an explicit action. </summary>
    private readonly bool _hasExplicitAction;
    /// <summary>Size required to preserve cached metadata before an action can change the file.</summary>
    private readonly FileSizeRequest _sizeRequestBeforeMutation;
    /// <summary> Gets the parsed predicate expression for matching entries. </summary>
    private readonly ExpressionNode? _expression;
    /// <summary> Stores pending <c>-exec ... {} +</c> actions to flush after traversal. </summary>
    private readonly IReadOnlyList<ExecAction> _execPlusActions;
    // Shared by all pending -exec batches; includes expanded argument vectors.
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

    private Find(
        IReadOnlyList<ResolvedPath> paths,
        ExpressionNode? expression,
        IReadOnlyList<ExecAction> execPlusActions,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        int? maxDepth,
        int minDepth,
        bool mayStopTraversal,
        TraversalOrder traversalOrder,
        bool hasExplicitAction,
        FileSizeRequest sizeRequestBeforeMutation)
    {
        _paths = paths;
        _expression = expression;
        _execPlusActions = execPlusActions;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _maxDepth = maxDepth;
        _minDepth = minDepth;
        _mayStopTraversal = mayStopTraversal;
        _traversalOrder = traversalOrder;
        _hasExplicitAction = hasExplicitAction;
        _sizeRequestBeforeMutation = sizeRequestBeforeMutation;
    }

    /// <summary>
    ///     If the provided command invocation is a 'find' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'find' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsFindName(invocation.CommandName))
            return null;

        var parser = new Parser(invocation);
        return parser.Parse();
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        try
        {
            foreach (var t in _paths)
            {
                var control = await TraversePathAsync(
                        host,
                        output,
                        diagnostics,
                        t,
                        t,
                        0,
                        knownKind: null,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (control == TraversalControl.Quit)
                {
                    break;
                }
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
                action.Clear(this);
            _hadError = false;
        }
    }

    private async Task<TraversalControl> TraversePathAsync(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        ResolvedPath rootPath,
        int depth,
        FilePathKind? knownKind,
        CancellationToken cancellationToken)
    {
        if (!output.IsOpen)
            return TraversalControl.Quit;
        if (_maxDepth.HasValue && depth > _maxDepth.Value)
        {
            return TraversalControl.Continue;
        }

        FilePathKind kind;
        if (knownKind is { } listedKind)
            kind = listedKind;
        else
        {
            var result = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.KindOnly,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (result.Error is { } error)
                return await ReportPathErrorAsync(diagnostics, output, path.Display, error, cancellationToken).ConfigureAwait(false);
            kind = result.Info.Kind;
        }
        if (kind == FilePathKind.Missing)
        {
            return TraversalControl.Continue;
        }

        var isDirectory = kind == FilePathKind.Directory;
        var evaluation = _traversalOrder == TraversalOrder.PreOrder
            ? await EvaluateTermsAsync(host, output, diagnostics, path, rootPath, kind, depth, descendantListingFailed: false, cancellationToken)
                .ConfigureAwait(false)
            : default;
        if (evaluation.Control != TraversalControl.Continue)
        {
            return evaluation.Control;
        }

        var descendantListingFailed = false;
        if (isDirectory && (_maxDepth == null || depth < _maxDepth.Value) && !evaluation.Prune)
        {
            var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.None, DirectorySnapshotRequest.None,
                depth == 0 && _maxDepth == null && !_mayStopTraversal
                    ? DirectoryAccessPattern.RecursiveTraversal : DirectoryAccessPattern.SingleDirectory,
                cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                var control = await ReportPathErrorAsync(diagnostics, output, Utf8Text.Encode(path.Lookup.Path), error, cancellationToken)
                    .ConfigureAwait(false);
                // A search can still visit known children. A deletion must leave a partially
                // enumerated subtree alone and protect its ancestors from deletion.
                if (!listing.HasListing || control == TraversalControl.Quit || _traversalOrder == TraversalOrder.PostOrder)
                    return control;
                descendantListingFailed = true;
            }
            foreach (var entry in listing.Entries)
            {
                var childPath = path.Child(entry.Name, FileLinkFollowing.NoFollow);
                var control = await TraversePathAsync(
                        host,
                        output,
                        diagnostics,
                        childPath,
                        rootPath,
                        depth + 1,
                        entry.Kind,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (control == TraversalControl.Quit)
                {
                    return TraversalControl.Quit;
                }
                descendantListingFailed |= control == TraversalControl.SkipPath;
            }
        }

        if (_traversalOrder == TraversalOrder.PostOrder)
        {
            evaluation = await EvaluateTermsAsync(host, output, diagnostics, path, rootPath, kind, depth, descendantListingFailed, cancellationToken)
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
        ResolvedPath path,
        ResolvedPath rootPath,
        FilePathKind kind,
        int depth,
        bool descendantListingFailed,
        CancellationToken cancellationToken)
    {
        // Output and predicates must name the same entry as the preserved lookup.
        var pathBytes = Utf8Text.Encode(path.Lookup.Path);
        var rootPathBytes = Utf8Text.Encode(rootPath.Lookup.Path);
        var displayPath = path.Display;
        var name = ShellPathText.GetBaseName(ShellValue.FromBytes(pathBytes)).Bytes;
        var metadataCache = new MetadataCache(path);
        var eligible = depth >= _minDepth;
        var context = new EvaluationContext(
            host,
            output,
            diagnostics,
            pathBytes,
            rootPathBytes,
            displayPath,
            name,
            kind,
            depth,
            eligible,
            descendantListingFailed,
            metadataCache,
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

        if (!_hasExplicitAction && match && eligible && context.Control == TraversalControl.Continue)
        {
            await output.WriteAsync(ByteLines.AppendNewline(pathBytes)).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            if (!output.IsOpen)
                return new EvaluationResult(context.Prune, TraversalControl.Quit);
        }

        return new EvaluationResult(context.Prune, context.Control);
    }

    /// <summary>
    /// Matches a glob-style pattern against a value, respecting dotfile rules.
    /// </summary>
    private static bool MatchesPattern(ReadOnlyMemory<byte> pattern, ReadOnlyMemory<byte> value, bool ignoreCase)
    {
        if (pattern.IsEmpty)
        {
            return false;
        }

        var patternSpan = pattern.Span;
        var valueSpan = value.Span;
        if (valueSpan.Length > 0 && valueSpan[0] == (byte)'.')
        {
            if (patternSpan.Length == 0 || patternSpan[0] != (byte)'.')
            {
                return false;
            }
        }

        return IsMatch(patternSpan, valueSpan, ignoreCase);
    }

    private static async Task<bool> MatchesTimeAsync(
        IShellHost host,
        MetadataCache metadataCache,
        Term term,
        CancellationToken cancellationToken)
    {
        await EnsureMetadataAsync(host, metadataCache, FileSizeRequest.KnownOnly, cancellationToken)
            .ConfigureAwait(false);

        var age = DateTimeOffset.UtcNow - metadataCache.Metadata.ModifiedAt;
        var value = term.NumericValue;
        var compare = term.NumericCompare;

        if (term.Kind == TermKind.MTime)
        {
            var days = (int)Math.Floor(age.TotalDays);
            return CompareNumeric(days, value, compare);
        }

        var minutes = (int)Math.Floor(age.TotalMinutes);
        return CompareNumeric(minutes, value, compare);
    }

    private static async Task<bool> MatchesSizeAsync(
        IShellHost host,
        MetadataCache metadataCache,
        Term term,
        CancellationToken cancellationToken)
    {
        await EnsureMetadataAsync(host, metadataCache, FileSizeRequest.Exact, cancellationToken)
            .ConfigureAwait(false);

        var size = metadataCache.Metadata.GetRequiredSize();
        var target = term.SizeValue;
        return CompareNumeric(size, target, term.NumericCompare);
    }

    private async Task<TraversalControl> ReportPathErrorAsync(
        ShellDiagnosticWriter diagnostics, ShellOutputBuffer output, ReadOnlyMemory<byte> path,
        OperationError error, CancellationToken cancellationToken)
    {
        _hadError = true;
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("find", path, error),
            output, cancellationToken).ConfigureAwait(false);
        return output.IsOpen ? TraversalControl.SkipPath : TraversalControl.Quit;
    }

    /// <summary>
    /// Compares numeric values using the provided comparison operator.
    /// </summary>
    private static bool CompareNumeric(long actual, long target, NumericComparison comparison)
    {
        return comparison switch
        {
            NumericComparison.LessThan => actual < target,
            NumericComparison.GreaterThan => actual > target,
            _ => actual == target
        };
    }

    private static async Task EnsureMetadataAsync(
        IShellHost host,
        MetadataCache metadataCache,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken)
    {
        if (metadataCache.Loaded && (sizeRequest == FileSizeRequest.KnownOnly || metadataCache.Metadata.Size.HasValue))
        {
            return;
        }

        var info = await host.GetPathInfoAsync(metadataCache.Path.Lookup, sizeRequest == FileSizeRequest.Exact
            ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata, cancellationToken).ConfigureAwait(false);
        // Preserve find's zero/default metadata when an earlier action removed the path.
        metadataCache.Metadata = info.Kind == FilePathKind.Missing
            ? new FileMetadata(0, default, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null)
            : info.Metadata;
        metadataCache.Loaded = true;
    }

    private async Task<bool> ExecuteActionAsync(Term term, EvaluationContext context)
    {
        // Keep directories with failed descendant listings, while allowing their other expression actions.
        if (term.Kind == TermKind.Delete && context.DescendantListingFailed)
            return false;

        // A later size consumer must see the same file as earlier timestamp/permission checks.
        // Only complete an existing snapshot; the first metadata lookup still follows expression order.
        if (_sizeRequestBeforeMutation == FileSizeRequest.Exact
            && context.MetadataCache.Loaded && context.MetadataCache.Metadata.Size == null
            && term.Kind is TermKind.Delete or TermKind.Exec or TermKind.ExecPlus)
        {
            await EnsureMetadataAsync(context.Host, context.MetadataCache, FileSizeRequest.Exact, context.CancellationToken)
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
                    UnixMetadataFormatting.GetTimestampFormat(UnixTimestampStyle.StableListing),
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
            await EnsureMetadataAsync(context.Host, context.MetadataCache, FileSizeRequest.Exact, context.CancellationToken).ConfigureAwait(false);
            var output = FormatLsOutput(context.Path, context.Kind, context.MetadataCache.Metadata);
            await context.Output.WriteAsync(output).ConfigureAwait(false);
            await context.Output.FlushAsync().ConfigureAwait(false);
        }

        switch (term.Kind)
        {
            case TermKind.Print:
                await context.Output.WriteAsync(ByteLines.AppendNewline(context.Path)).ConfigureAwait(false);
                await context.Output.FlushAsync().ConfigureAwait(false);
                return true;
            case TermKind.Print0:
                await context.Output.WriteAsync(ByteLines.AppendTerminator(context.Path, 0)).ConfigureAwait(false);
                await context.Output.FlushAsync().ConfigureAwait(false);
                return true;
            case TermKind.Printf:
                await ExecutePrintfAsync(
                        context.Host,
                        context.Output,
                        term,
                        context.Path,
                        context.RootPath,
                        context.Depth,
                        context.Kind,
                        context.MetadataCache,
                        context.CancellationToken)
                    .ConfigureAwait(false);
                return true;
            case TermKind.Ls:
                await ExecuteLsAsync().ConfigureAwait(false);
                return true;
            case TermKind.Exec:
            case TermKind.ExecPlus:
                if (term.ExecAction != null)
                {
                    return await term.ExecAction.ExecuteAsync(this, context.Host, context.DisplayPath, context.CancellationToken).ConfigureAwait(false);
                }

                return false;
            case TermKind.Delete:
                var pathText = Utf8Text.Decode(context.DisplayPath);
                var entryPath = context.MetadataCache.Path.Lookup.EntryPath;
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

        static async Task ExecutePrintfAsync(
            IShellHost host,
            ShellOutputBuffer output,
            Term term,
            ReadOnlyMemory<byte> path,
            ReadOnlyMemory<byte> rootPath,
            int depth,
            FilePathKind kind,
            MetadataCache metadataCache,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var format = Utf8Text.Decode(term.Pattern);
            var needsSize = term.SizeRequest == FileSizeRequest.Exact;
            var needsModifiedAt = format.Contains("%t", StringComparison.Ordinal)
                || format.Contains("%T", StringComparison.Ordinal);
            var needsPermission = format.Contains("%M", StringComparison.Ordinal)
                || format.Contains("%m", StringComparison.Ordinal);
            var size = 0L;
            var modifiedAt = DateTimeOffset.MinValue;
            var effectiveAccess = FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute;
            if (needsSize || needsModifiedAt || needsPermission)
            {
                await EnsureMetadataAsync(host, metadataCache,
                    needsSize ? FileSizeRequest.Exact : FileSizeRequest.KnownOnly, cancellationToken).ConfigureAwait(false);
                var metadata = metadataCache.Metadata;
                if (needsSize)
                    size = metadata.GetRequiredSize();
                if (needsModifiedAt)
                    modifiedAt = metadata.ModifiedAt;
                if (needsPermission)
                    effectiveAccess = metadata.EffectiveAccess;
            }

            var pathText = Utf8Text.Decode(path);
            var rootText = Utf8Text.Decode(rootPath);
            // Cache only distinct fields, never a list of format tokens or a rendered record.
            // Validation and writing share these values, including repeated path directives.
            var fields = new Dictionary<char, string>();
            var times = new Dictionary<char, string>();
            var offset = 0;
            while (offset < format.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadPart(ref offset, out _, out var error))
                    throw new FindRuntimeErrorException(error);
            }

            offset = 0;
            var terminated = false;
            while (output.IsOpen && offset < format.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The same parser has validated the entire record without publishing a prefix.
                TryReadPart(ref offset, out var text, out _);
                if (!text.IsEmpty)
                    terminated = text.Span[^1] is '\n' or '\0';
                await output.WriteUtf8Async(text).ConfigureAwait(false);
            }
            if (!terminated)
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            // Flush before evaluating another action, including -exec or -delete.
            await output.FlushAsync().ConfigureAwait(false);

            bool TryReadPart(ref int position, out ReadOnlyMemory<char> text, out string error)
            {
                text = default;
                error = "";
                if (format[position] == '%' && position + 1 < format.Length)
                {
                    var specifier = format[position + 1];
                    position += 2;
                    string? value;
                    if (specifier == 'T')
                    {
                        var timeSpecifier = position < format.Length ? format[position++] : '+';
                        if (!times.TryGetValue(timeSpecifier, out value))
                        {
                            if (!GnuDateFormatting.TryFormatFindTimeDirective(modifiedAt, timeSpecifier, out value))
                            {
                                error = $"'%T{timeSpecifier}' is not supported on this system.";
                                return false;
                            }
                            times.Add(timeSpecifier, value);
                        }
                    }
                    else if (!fields.TryGetValue(specifier, out value))
                    {
                        var field = specifier switch
                        {
                            'p' => pathText,
                            'f' => ShellPathText.GetBaseName(ShellValue.FromBytes(path)).ToUtf8String(),
                            'h' => GetDirectoryName(pathText),
                            'H' => rootText,
                            'P' => GetPathRelativeToRoot(pathText, rootText),
                            's' => size.ToString(),
                            'b' => NumberFormatting.GetBlockCount(size, 512).ToString(),
                            'k' => NumberFormatting.GetBlockCount(size, 1024).ToString(),
                            'S' => size == 0 ? "1.0" : ((double)NumberFormatting.GetBlockCount(size, 512) * 512 / size)
                                .ToString("G", CultureInfo.InvariantCulture),
                            'd' => depth.ToString(),
                            'M' => PermissionFormatting.FormatSymbolic(kind, effectiveAccess),
                            'm' => PermissionFormatting.FormatOctal(effectiveAccess),
                            't' => modifiedAt.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture),
                            'y' => kind switch
                            {
                                FilePathKind.Directory => "d",
                                FilePathKind.File => "f",
                                FilePathKind.BlockDevice => "b",
                                FilePathKind.CharacterDevice => "c",
                                FilePathKind.Fifo => "p",
                                FilePathKind.Socket => "s",
                                FilePathKind.SymbolicLink => "l",
                                _ => "?"
                            },
                            '%' => "%",
                            _ => null
                        };
                        if (field == null)
                        {
                            error = $"'%{specifier}' is not supported on this system.";
                            return false;
                        }
                        value = field;
                        fields.Add(specifier, value);
                    }
                    text = value.AsMemory();
                    return true;
                }

                var start = position++;
                if (format[start] == '\\' && position < format.Length)
                {
                    var escaped = format[position++];
                    if (escaped == 'c')
                    {
                        position = format.Length;
                        return true;
                    }
                    var literal = escaped switch
                    {
                        'a' => "\a",
                        'b' => "\b",
                        'f' => "\f",
                        'n' => "\n",
                        'r' => "\r",
                        't' => "\t",
                        'v' => "\v",
                        '0' => "\0",
                        '\\' => "\\",
                        _ => null
                    };
                    if (literal != null)
                    {
                        text = literal.AsMemory();
                        return true;
                    }
                    if (escaped is >= '1' and <= '7')
                    {
                        var octal = escaped - '0';
                        var digits = 1;
                        while (digits < 3 && position < format.Length && format[position] is >= '0' and <= '7')
                        {
                            octal = octal * 8 + format[position++] - '0';
                            digits++;
                        }
                        text = ((char)octal).ToString().AsMemory();
                        return true;
                    }
                    // Unknown escapes keep both characters. Include the following literal run
                    // so a surrogate pair after a backslash is encoded together.
                }

                var next = format.AsSpan(position).IndexOfAny('%', '\\');
                position = next < 0 ? format.Length : position + next;
                text = format.AsMemory(start, position - start);
                return true;
            }
        }
    }

    private static string GetDirectoryName(string path)
    {
        if (string.IsNullOrEmpty(path) || path == "/")
        {
            return string.Empty;
        }

        var trimmed = path.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        if (index <= 0)
        {
            return "/";
        }

        return trimmed[..index];
    }

    private static string GetPathRelativeToRoot(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        root = root.TrimEnd('/');
        if (root.Length == 0)
        {
            return path.TrimStart('/');
        }

        return path.StartsWith(root + "/", StringComparison.Ordinal)
            ? path[(root.Length + 1)..]
            : path;
    }

    /// <summary>
    /// Returns true when the invocation name refers to find.
    /// </summary>
    private static bool IsFindName(string name) =>
        name is "find" || name.EndsWith("/find");

    /// <summary>
    /// Matches a glob-style pattern against text with optional case folding.
    /// </summary>
    private static bool IsMatch(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> text, bool ignoreCase)
    {
        var p = 0;
        var t = 0;
        var star = -1;
        var match = 0;

        while (t < text.Length)
        {
            if (p < pattern.Length)
            {
                var patternByte = pattern[p];
                if (patternByte == (byte)'?'
                    || EqualsByte(patternByte, text[t], ignoreCase))
                {
                    p++;
                    t++;
                    continue;
                }
            }

            if (p < pattern.Length && pattern[p] == (byte)'*')
            {
                star = p++;
                match = t;
                continue;
            }

            if (p < pattern.Length && pattern[p] == (byte)'[')
            {
                if (TryMatchBracket(pattern, ref p, text[t], ignoreCase))
                {
                    t++;
                    continue;
                }
            }

            if (star >= 0)
            {
                p = star + 1;
                t = ++match;
                continue;
            }

            return false;
        }

        while (p < pattern.Length && pattern[p] == (byte)'*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    /// <summary>
    /// Parses and matches a bracket expression, advancing the pattern position on success.
    /// </summary>
    private static bool TryMatchBracket(ReadOnlySpan<byte> pattern, ref int position, byte value, bool ignoreCase)
    {
        var start = position;
        position++;
        if (position >= pattern.Length)
        {
            position = start;
            return false;
        }

        var negate = false;
        if (pattern[position] == (byte)'!' || pattern[position] == (byte)'^')
        {
            negate = true;
            position++;
        }

        var matched = false;
        for (; position < pattern.Length && pattern[position] != (byte)']'; position++)
        {
            var current = pattern[position];
            if (position + 2 < pattern.Length && pattern[position + 1] == (byte)'-' && pattern[position + 2] != (byte)']')
            {
                var startRange = current;
                var endRange = pattern[position + 2];
                if (IsInRange(value, startRange, endRange, ignoreCase))
                {
                    matched = true;
                }

                position += 2;
                continue;
            }

            if (EqualsByte(current, value, ignoreCase))
            {
                matched = true;
            }
        }

        if (position >= pattern.Length || pattern[position] != (byte)']')
        {
            position = start;
            return false;
        }

        position++;
        return negate ? !matched : matched;
    }

    /// <summary>
    /// Returns true when a byte falls within a range with optional case folding.
    /// </summary>
    private static bool IsInRange(byte value, byte start, byte end, bool ignoreCase)
    {
        if (!ignoreCase)
            return value >= start && value <= end;

        var lowerValue = AsciiByte.ToLowerAscii(value);
        var lowerStart = AsciiByte.ToLowerAscii(start);
        var lowerEnd = AsciiByte.ToLowerAscii(end);
        return lowerValue >= lowerStart && lowerValue <= lowerEnd;
    }

    /// <summary>
    /// Compares two bytes with optional ASCII case folding.
    /// </summary>
    private static bool EqualsByte(byte left, byte right, bool ignoreCase)
    {
        if (!ignoreCase)
        {
            return left == right;
        }

        return AsciiByte.ToLowerAscii(left) == AsciiByte.ToLowerAscii(right);
    }

    /// <summary> Holds state for evaluating a find predicate expression. </summary>
    private sealed class EvaluationContext(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ReadOnlyMemory<byte> path,
        ReadOnlyMemory<byte> rootPath,
        ReadOnlyMemory<byte> displayPath,
        ReadOnlyMemory<byte> name,
        FilePathKind kind,
        int depth,
        bool eligible,
        bool descendantListingFailed,
        MetadataCache metadataCache,
        CancellationToken cancellationToken)
    {
        public IShellHost Host { get; } = host;

        public ShellOutputBuffer Output { get; } = output;
        public ShellDiagnosticWriter Diagnostics { get; } = diagnostics;

        /// <summary>The absolute lookup spelling used by output and path predicates.</summary>
        public ReadOnlyMemory<byte> Path { get; } = path;

        public ReadOnlyMemory<byte> RootPath { get; } = rootPath;

        /// <summary>The original traversal spelling passed to -exec.</summary>
        public ReadOnlyMemory<byte> DisplayPath { get; } = displayPath;

        public ReadOnlyMemory<byte> Name { get; } = name;

        public FilePathKind Kind { get; } = kind;

        public bool IsDirectory => Kind == FilePathKind.Directory;

        public int Depth { get; } = depth;

        public bool Eligible { get; } = eligible;

        public bool DescendantListingFailed { get; } = descendantListingFailed;

        public MetadataCache MetadataCache { get; } = metadataCache;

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
            if (term.Kind == TermKind.Quit)
            {
                if (context.Eligible)
                {
                    context.Control = TraversalControl.Quit;
                }

                result = true;
            }
            else if (term.Kind == TermKind.Prune)
            {
                if (context.Eligible && context.IsDirectory)
                {
                    context.Prune = true;
                }

                result = true;
            }
            else if (term.IsAction)
            {
                result = true;
                if (context.Eligible)
                {
                    result = await find.ExecuteActionAsync(term, context)
                        .ConfigureAwait(false);
                    if (!context.Output.IsOpen)
                        context.Control = TraversalControl.Quit;
                }
            }
            else
            {
                result = term.Kind switch
                {
                    TermKind.Type => term.Type switch
                    {
                        TypeKind.Directory => context.Kind == FilePathKind.Directory,
                        TypeKind.File => context.Kind == FilePathKind.File,
                        TypeKind.BlockDevice => context.Kind == FilePathKind.BlockDevice,
                        TypeKind.CharacterDevice => context.Kind == FilePathKind.CharacterDevice,
                        TypeKind.Fifo => context.Kind == FilePathKind.Fifo,
                        TypeKind.Socket => context.Kind == FilePathKind.Socket,
                        TypeKind.Symlink => context.Kind == FilePathKind.SymbolicLink,
                        _ => false
                    },
                    TermKind.Name => MatchesPattern(term.Pattern, context.Name, term.IgnoreCase),
                    TermKind.Path => MatchesPattern(term.Pattern, context.Path, term.IgnoreCase),
                    TermKind.MTime or TermKind.MMin => await MatchesTimeAsync(
                            context.Host,
                            context.MetadataCache,
                            term,
                            context.CancellationToken)
                        .ConfigureAwait(false),
                    TermKind.Size => await MatchesSizeAsync(
                            context.Host,
                            context.MetadataCache,
                            term,
                            context.CancellationToken)
                        .ConfigureAwait(false),
                    TermKind.Empty => await MatchesEmptyAsync().ConfigureAwait(false),
                    _ => true
                };
            }

            if (term.Negated)
            {
                result = !result;
            }

            return result;

            async Task<bool> MatchesEmptyAsync()
            {
                if (context.IsDirectory)
                {
                    var path = context.MetadataCache.Path.Lookup;
                    var listing = await context.Host.ListDirectoryAsync(path, context.CancellationToken).ConfigureAwait(false);
                    // One known child disproves emptiness. Zero known children only prove it
                    // when enumeration is complete. An indeterminate test stops even a negation.
                    if (listing.HasListing && listing.Entries.Count != 0)
                        return false;
                    if (listing.Error is { } error)
                    {
                        context.Control = await find.ReportPathErrorAsync(context.Diagnostics, context.Output,
                            Utf8Text.Encode(path.Path), error, context.CancellationToken).ConfigureAwait(false);
                        return false;
                    }
                    return true;
                }

                if (context.Kind != FilePathKind.File)
                    return false;
                await EnsureMetadataAsync(context.Host, context.MetadataCache,
                    FileSizeRequest.Exact, context.CancellationToken).ConfigureAwait(false);
                return context.MetadataCache.Metadata.GetRequiredSize() == 0;
            }
        }
    }

    private sealed class AndNode(ExpressionNode left, ExpressionNode right) : ExpressionNode
    {
        public override async Task<bool> EvaluateAsync(Find find, EvaluationContext context)
        {
            if (!await left.EvaluateAsync(find, context).ConfigureAwait(false)
                || context.Control != TraversalControl.Continue)
            {
                return false;
            }

            return await right.EvaluateAsync(find, context).ConfigureAwait(false);
        }
    }

    private sealed class OrNode(ExpressionNode left, ExpressionNode right) : ExpressionNode
    {
        public override async Task<bool> EvaluateAsync(Find find, EvaluationContext context)
        {
            if (await left.EvaluateAsync(find, context).ConfigureAwait(false)
                || context.Control != TraversalControl.Continue)
            {
                return true;
            }

            return await right.EvaluateAsync(find, context).ConfigureAwait(false);
        }
    }

    private enum ExpressionTokenKind
    {
        Term,
        And,
        Or,
        OpenParen,
        CloseParen
    }

    private readonly struct ExpressionToken
    {
        private ExpressionToken(ExpressionTokenKind kind, Term term)
        {
            Kind = kind;
            Term = term;
        }

        public ExpressionTokenKind Kind { get; }

        public Term Term { get; }

        public static ExpressionToken TermToken(Term term) => new(ExpressionTokenKind.Term, term);

        public static ExpressionToken AndToken() => new(ExpressionTokenKind.And, default);

        public static ExpressionToken OrToken() => new(ExpressionTokenKind.Or, default);

        public static ExpressionToken OpenParenToken() => new(ExpressionTokenKind.OpenParen, default);

        public static ExpressionToken CloseParenToken() => new(ExpressionTokenKind.CloseParen, default);
    }

    /// <summary>
    /// Converts ASCII uppercase to lowercase when applicable.
    /// </summary>
    /// <summary> Caches metadata for a single path during predicate evaluation. </summary>
    private sealed class MetadataCache(ResolvedPath path)
    {
        public ResolvedPath Path { get; } = path;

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
        PostOrder
    }

    /// <summary> Represents the traversal decisions for a path. </summary>
    private readonly struct EvaluationResult(bool prune, TraversalControl control)
    {
        public bool Prune { get; } = prune;

        public TraversalControl Control { get; } = control;
    }

    private sealed class FindRuntimeErrorException(string message) : Exception(message);

    /// <summary> Enumerates the type predicates supported by find. </summary>
    private enum TypeKind
    {
        File,
        Directory,
        BlockDevice,
        CharacterDevice,
        Fifo,
        Socket,
        Symlink
    }

    /// <summary> Enumerates the term kinds parsed by find. </summary>
    private enum TermKind
    {
        Type,
        Name,
        Path,
        MTime,
        MMin,
        Size,
        Empty,
        Prune,
        Quit,
        Print,
        Print0,
        Printf,
        Ls,
        Exec,
        ExecPlus,
        Delete
    }

    /// <summary> Enumerates numeric comparison modes for size/time predicates. </summary>
    private enum NumericComparison
    {
        Equal,
        LessThan,
        GreaterThan
    }

    /// <summary> Encapsulates execution of a parsed -exec action, optionally batched. </summary>
    private sealed class ExecAction(
        string command,
        IReadOnlyList<string> arguments,
        IReadOnlyList<int> placeholderIndices,
        CommandInvocation parentInvocation,
        bool batched)
    {
        /// <summary> Stores the command name for the exec action. </summary>
        private readonly string _command = command;
        /// <summary> Stores the argument template for the exec action. </summary>
        private readonly IReadOnlyList<string> _arguments = arguments;
        /// <summary> Stores the parent invocation whose descriptor context the exec invocation inherits. </summary>
        private readonly CommandInvocation _parentInvocation = parentInvocation;
        /// <summary> Stores whether this exec action batches paths into bounded invocations. </summary>
        private readonly bool _batched = batched;
        private readonly int _literalArgumentCount = arguments.Count - placeholderIndices.Count;
        private readonly long _literalArgumentCharacters = arguments.Sum(static argument => (long)argument.Length)
            - (long)ExecPlaceholder.Length * placeholderIndices.Count;
        // String headers and geometrically growing path-list storage, plus fixed batch state.
        private const int PathOverheadBytes = 64;
        private const int BatchOverheadBytes = 256;
        /// <summary>
        /// Stores accumulated paths for batched execs; appended on ExecuteAsync and cleared after FlushAsync.
        /// </summary>
        private List<string> _batchedPaths = [];
        private long _batchedPathCharacters;
        private MemoryCapacity? _memory;
        /// <summary> Stores the indices where the path placeholder should be substituted. </summary>
        private readonly IReadOnlyList<int> _placeholderIndices = placeholderIndices;

        public async Task<bool> ExecuteAsync(Find find, IShellHost host, ReadOnlyMemory<byte> path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_batched)
            {
                var characters = Encoding.UTF8.GetCharCount(path.Span);
                if (!Fits(1, characters))
                    throw new FindRuntimeErrorException("find: -exec command exceeds the 65536-argument or 16 MiB UTF-16 argument limit");

                if (!Fits(_batchedPaths.Count + 1, _batchedPathCharacters + characters))
                    await FlushAsync(find, host, cancellationToken).ConfigureAwait(false);

                // Charge every placeholder's expanded text and reference before decoding.
                // Text references may share a string, so this allowance is conservative.
                var pathMemoryBytes = PathOverheadBytes
                    + _placeholderIndices.Count * (sizeof(char) * (long)characters + IntPtr.Size);
                var batchMemoryBytes = BatchOverheadBytes
                    + sizeof(char) * _literalArgumentCharacters + (long)IntPtr.Size * _literalArgumentCount;
                var reservation = pathMemoryBytes + (_batchedPaths.Count == 0 ? batchMemoryBytes : 0);
                _memory ??= new MemoryCapacity(host.MemoryBudget, 0);
                _memory.Grow(reservation);
                _batchedPaths.Add(Utf8Text.Decode(path));
                _batchedPathCharacters += characters;
                return true;

                bool Fits(int count, long characterCount) =>
                    _literalArgumentCount + (long)_placeholderIndices.Count * count <= CommandArgumentLimits.MaximumCount
                    && _literalArgumentCharacters + _placeholderIndices.Count * characterCount <= CommandArgumentLimits.MaximumCharacters;
            }

            var invocation = BuildInvocation(Utf8Text.Decode(path), includeAllPaths: false);
            var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, cancellationToken).ConfigureAwait(false);
            return result.ShellExitCode == 0;
        }

        public async Task FlushAsync(Find find, IShellHost host, CancellationToken cancellationToken)
        {
            if (!_batched || _batchedPaths.Count == 0)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var invocation = BuildInvocation(string.Empty, includeAllPaths: true);
                var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, cancellationToken).ConfigureAwait(false);
                if (result.ShellExitCode != 0)
                    find._hadError = true;
            }
            finally
            {
                Clear(find);
            }
        }

        public void Clear(Find find)
        {
            if (_memory == null)
                return;
            // Release capacity as well as strings before refunding the shared allowance.
            _batchedPaths = [];
            _batchedPathCharacters = 0;
            _memory.Dispose();
            _memory = null;
        }

        /// <summary>
        /// Builds a command invocation for -exec actions.
        /// </summary>
        private CommandInvocation BuildInvocation(string singlePath, bool includeAllPaths)
        {
            var pathCount = includeAllPaths ? _batchedPaths.Count : 1;
            var args = new string[_literalArgumentCount + _placeholderIndices.Count * pathCount];
            var outputIndex = 0;
            var placeholderIndex = 0;
            for (var index = 0; index < _arguments.Count; index++)
            {
                if (placeholderIndex < _placeholderIndices.Count && _placeholderIndices[placeholderIndex] == index)
                {
                    placeholderIndex++;
                    if (includeAllPaths)
                    {
                        _batchedPaths.CopyTo(args, outputIndex);
                        outputIndex += _batchedPaths.Count;
                    }
                    else
                    {
                        args[outputIndex++] = singlePath;
                    }

                    continue;
                }

                args[outputIndex++] = _arguments[index];
            }

            return _parentInvocation.CreateChild(
                _command,
                args.Select(ShellValue.FromText).ToArray(),
                _parentInvocation.Environment,
                _parentInvocation.StdIn,
                _parentInvocation.StdOut,
                _parentInvocation.StdErr);
        }

    }

    /// <summary> Represents a parsed predicate or action term in the find expression. </summary>
    private readonly struct Term(
        TermKind kind,
        bool negated,
        bool isAction,
        TypeKind type,
        ReadOnlyMemory<byte> pattern,
        bool ignoreCase,
        NumericComparison numericCompare,
        int numericValue,
        long sizeValue,
        ExecAction? execAction)
    {
        public TermKind Kind { get; } = kind;

        /// <summary>The size request this term may make, also used to preserve metadata before mutations.</summary>
        public FileSizeRequest SizeRequest { get; } = kind switch
        {
            TermKind.Size or TermKind.Empty or TermKind.Ls => FileSizeRequest.Exact,
            TermKind.Printf when pattern.Span.IndexOf("%s"u8) >= 0
                || pattern.Span.IndexOf("%b"u8) >= 0
                || pattern.Span.IndexOf("%k"u8) >= 0
                || pattern.Span.IndexOf("%S"u8) >= 0 => FileSizeRequest.Exact,
            _ => FileSizeRequest.KnownOnly
        };

        public bool Negated { get; } = negated;

        public bool IsAction { get; } = isAction;

        public TypeKind Type { get; } = type;

        public ReadOnlyMemory<byte> Pattern { get; } = pattern;

        public bool IgnoreCase { get; } = ignoreCase;

        public NumericComparison NumericCompare { get; } = numericCompare;

        public int NumericValue { get; } = numericValue;

        public long SizeValue { get; } = sizeValue;

        public ExecAction? ExecAction { get; } = execAction;

        public static Term TypeTerm(TypeKind type, bool negated)
        {
            return new Term(TermKind.Type, negated, false, type, ReadOnlyMemory<byte>.Empty, false,
                NumericComparison.Equal, 0, 0, null);
        }

        public static Term NameTerm(ReadOnlyMemory<byte> pattern, bool ignoreCase, bool negated)
        {
            return new Term(TermKind.Name, negated, false, TypeKind.File, pattern, ignoreCase,
                NumericComparison.Equal, 0, 0, null);
        }

        public static Term PathTerm(ReadOnlyMemory<byte> pattern, bool ignoreCase, bool negated)
        {
            return new Term(TermKind.Path, negated, false, TypeKind.File, pattern, ignoreCase,
                NumericComparison.Equal, 0, 0, null);
        }

        public static Term TimeTerm(TermKind kind, NumericComparison compare, int value, bool negated)
        {
            return new Term(kind, negated, false, TypeKind.File, ReadOnlyMemory<byte>.Empty, false,
                compare, value, 0, null);
        }

        public static Term SizeTerm(NumericComparison compare, long value, bool negated)
        {
            return new Term(TermKind.Size, negated, false, TypeKind.File, ReadOnlyMemory<byte>.Empty, false,
                compare, 0, value, null);
        }

        public static Term EmptyTerm(bool negated)
        {
            return new Term(TermKind.Empty, negated, false, TypeKind.File, ReadOnlyMemory<byte>.Empty, false,
                NumericComparison.Equal, 0, 0, null);
        }

        public static Term TraversalTerm(TermKind kind)
        {
            // Neither -prune nor -quit suppresses implicit printing on other branches.
            return new Term(kind, false, false, TypeKind.File, ReadOnlyMemory<byte>.Empty, false,
                NumericComparison.Equal, 0, 0, null);
        }

        public static Term PrintTerm(bool nullTerminated)
        {
            return new Term(nullTerminated ? TermKind.Print0 : TermKind.Print, false, true, TypeKind.File,
                ReadOnlyMemory<byte>.Empty, false, NumericComparison.Equal, 0, 0, null);
        }

        public static Term PrintfTerm(ReadOnlyMemory<byte> format)
        {
            return new Term(TermKind.Printf, false, true, TypeKind.File,
                format, false, NumericComparison.Equal, 0, 0, null);
        }

        public static Term LsTerm()
        {
            return new Term(TermKind.Ls, false, true, TypeKind.File,
                ReadOnlyMemory<byte>.Empty, false, NumericComparison.Equal, 0, 0, null);
        }

        public static Term ExecTerm(ExecAction action, bool plus)
        {
            return new Term(plus ? TermKind.ExecPlus : TermKind.Exec, false, true, TypeKind.File,
                ReadOnlyMemory<byte>.Empty, false, NumericComparison.Equal, 0, 0, action);
        }

        public static Term DeleteTerm()
        {
            return new Term(TermKind.Delete, false, true, TypeKind.File,
                ReadOnlyMemory<byte>.Empty, false, NumericComparison.Equal, 0, 0, null);
        }
    }

    /// <summary> Parses find command-line arguments into paths and predicate terms. </summary>
    private sealed class Parser(CommandInvocation invocation)
    {
        /// <summary> Long option token for <c>-maxdepth</c>. </summary>
        private const string OptionMaxDepth = "maxdepth";
        /// <summary> Long option token for <c>-mindepth</c>. </summary>
        private const string OptionMinDepth = "mindepth";
        /// <summary> Long option token for <c>-type</c>. </summary>
        private const string OptionType = "type";
        /// <summary> Long option token for <c>-name</c>. </summary>
        private const string OptionName = "name";
        /// <summary> Long option token for <c>-iname</c>. </summary>
        private const string OptionIname = "iname";
        /// <summary> Long option token for <c>-path</c>. </summary>
        private const string OptionPath = "path";
        /// <summary> Long option token for <c>-ipath</c>. </summary>
        private const string OptionIpath = "ipath";
        /// <summary> Long option token for <c>-print</c>. </summary>
        private const string OptionPrint = "print";
        /// <summary> Long option token for <c>-print0</c>. </summary>
        private const string OptionPrint0 = "print0";
        /// <summary> Long option token for <c>-printf</c>. </summary>
        private const string OptionPrintf = "printf";
        /// <summary> Long option token for <c>-ls</c>. </summary>
        private const string OptionLs = "ls";
        /// <summary> Long option token for <c>-exec</c>. </summary>
        private const string OptionExec = "exec";
        /// <summary> Long option token for <c>-prune</c>. </summary>
        private const string OptionPrune = "prune";
        /// <summary> Long option token for <c>-quit</c>. </summary>
        private const string OptionQuit = "quit";
        /// <summary> Long option token for <c>-delete</c>. </summary>
        private const string OptionDelete = "delete";
        /// <summary> Long option token for <c>-mtime</c>. </summary>
        private const string OptionMTime = "mtime";
        /// <summary> Long option token for <c>-mmin</c>. </summary>
        private const string OptionMMin = "mmin";
        /// <summary> Long option token for <c>-size</c>. </summary>
        private const string OptionSize = "size";
        /// <summary> Long option token for <c>-empty</c>. </summary>
        private const string OptionEmpty = "empty";
        /// <summary> Long option token for <c>-not</c>. </summary>
        private const string OptionNot = "not";
        /// <summary> Long option token for <c>-follow</c>. </summary>
        private const string OptionFollow = "follow";
        /// <summary> Negation token for find expressions. </summary>
        private const string TokenNot = "!";
        /// <summary> Plus token for batched exec terminator. </summary>
        private const string TokenPlus = "+";
        /// <summary> Semicolon token for exec terminator. </summary>
        private const string TokenSemicolon = ";";
        /// <summary> Escaped semicolon token for exec terminator. </summary>
        private const string TokenEscapedSemicolon = "\\;";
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
        /// <summary> Accumulates predicate expression tokens. </summary>
        private readonly List<ExpressionToken> _expressionTokens = [];
        /// <summary> Accumulates batched exec actions to flush at the end. </summary>
        private readonly List<ExecAction> _execPlusActions = [];
        private static readonly ReadOnlyMemory<byte> ErrorInvalidExpression = "find: invalid expression\n"u8.ToArray();
        /// <summary> Stores the first parse error message encountered. </summary>
        private ReadOnlyMemory<byte> _error;
        private readonly ShellPath _currentDirectory = invocation.CurrentDirectory;
        /// <summary> Stores the parsed maximum depth, when provided. </summary>
        private int? _maxDepth;
        /// <summary> Stores the parsed minimum depth, defaulting to zero. </summary>
        private int _minDepth;
        /// <summary> Tracks whether the next term should be negated. </summary>
        private bool _negateNext;
        /// <summary> Tracks whether arguments are still being treated as start paths. </summary>
        private bool _parsingPaths = true;
        /// <summary> Tracks the last emitted expression token, when any. </summary>
        private ExpressionTokenKind? _lastExpressionToken;
        /// <summary>Tracks whether prune or quit may stop recursive traversal early.</summary>
        private bool _mayStopTraversal;
        /// <summary>Tracks pruning so deletion cannot silently ignore an excluded subtree.</summary>
        private bool _hasPrune;
        /// <summary>Deletion requires evaluating directories after their children.</summary>
        private TraversalOrder _traversalOrder;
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
                        if (IsNegationToken(argument))
                        {
                            _parsingPaths = false;
                            _negateNext = !_negateNext;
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
                            _paths.Add(PathResolution.ResolveReadArgument(argument, _currentDirectory));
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

                        if (IsSymlinkMode(item.ShortName))
                        {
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
                        if (_parsingPaths && IsSymlinkOption(name))
                        {
                            continue;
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

            if (_hasPrune && _traversalOrder == TraversalOrder.PostOrder)
            {
                _error = Utf8Text.Encode("find: -delete cannot be combined with -prune; deletion visits children first\n");
                return BuildErrorTool();
            }

            if (_paths.Count == 0)
            {
                // An omitted operand uses the current directory; -exec still receives ".".
                _paths.Add(new ResolvedPath(Utf8Text.Encode("."), _currentDirectory));
            }

            return new Find(
                _paths,
                expression,
                _execPlusActions,
                _invocation.StdOut,
                _invocation.StdErr,
                _maxDepth,
                _minDepth,
                _mayStopTraversal,
                _traversalOrder,
                _hasExplicitAction,
                _expressionTokens.Any(static token => token.Kind == ExpressionTokenKind.Term
                    && token.Term.SizeRequest == FileSizeRequest.Exact)
                    ? FileSizeRequest.Exact : FileSizeRequest.KnownOnly);
        }

        /// <summary>
        /// Builds a configured tool instance that emits the stored parse error.
        /// </summary>
        private IShellTool BuildErrorTool() =>
            new Error(_error.IsEmpty ? ErrorInvalidExpression : _error, _invocation, 2);

        /// <summary>
        /// Parses a long option and updates term parsing state.
        /// </summary>
        private bool ParseLongOption(
            CommandLineOptionParser parser,
            string name,
            string value,
            bool hasValue)
        {
            if (string.Equals(name, OptionNot, StringComparison.Ordinal))
            {
                _negateNext = !_negateNext;
                return true;
            }

            if (string.Equals(name, OptionFollow, StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(name, OptionMaxDepth, StringComparison.Ordinal))
            {
                return ParseDepth(parser, value, hasValue, isMax: true);
            }

            if (string.Equals(name, OptionMinDepth, StringComparison.Ordinal))
            {
                return ParseDepth(parser, value, hasValue, isMax: false);
            }

            if (string.Equals(name, OptionType, StringComparison.Ordinal))
            {
                return ParseType(parser, value, hasValue);
            }

            if (string.Equals(name, OptionName, StringComparison.Ordinal))
            {
                return ParsePattern(parser, value, hasValue, TermKind.Name, ignoreCase: false);
            }

            if (string.Equals(name, OptionIname, StringComparison.Ordinal))
            {
                return ParsePattern(parser, value, hasValue, TermKind.Name, ignoreCase: true);
            }

            if (string.Equals(name, OptionPath, StringComparison.Ordinal))
            {
                return ParsePattern(parser, value, hasValue, TermKind.Path, ignoreCase: false);
            }

            if (string.Equals(name, OptionIpath, StringComparison.Ordinal))
            {
                return ParsePattern(parser, value, hasValue, TermKind.Path, ignoreCase: true);
            }

            if (string.Equals(name, OptionPrint, StringComparison.Ordinal))
            {
                AddActionTerm(Term.PrintTerm(false));
                return true;
            }

            if (string.Equals(name, OptionPrint0, StringComparison.Ordinal))
            {
                AddActionTerm(Term.PrintTerm(true));
                return true;
            }

            if (string.Equals(name, OptionPrintf, StringComparison.Ordinal))
            {
                return ParsePrintf(parser, value, hasValue);
            }

            if (string.Equals(name, OptionLs, StringComparison.Ordinal))
            {
                AddActionTerm(Term.LsTerm());
                return true;
            }

            if (string.Equals(name, OptionExec, StringComparison.Ordinal))
            {
                return ParseExec(parser);
            }

            if (string.Equals(name, OptionPrune, StringComparison.Ordinal))
            {
                _hasPrune = true;
                _mayStopTraversal = true;
                AddPredicateTerm(Term.TraversalTerm(TermKind.Prune));
                return true;
            }

            if (string.Equals(name, OptionQuit, StringComparison.Ordinal))
            {
                _mayStopTraversal = true;
                AddPredicateTerm(Term.TraversalTerm(TermKind.Quit));
                return true;
            }

            if (string.Equals(name, OptionDelete, StringComparison.Ordinal))
            {
                _traversalOrder = TraversalOrder.PostOrder;
                AddActionTerm(Term.DeleteTerm());
                return true;
            }

            if (string.Equals(name, OptionMTime, StringComparison.Ordinal))
            {
                return ParseNumeric(parser, value, hasValue, TermKind.MTime);
            }

            if (string.Equals(name, OptionMMin, StringComparison.Ordinal))
            {
                return ParseNumeric(parser, value, hasValue, TermKind.MMin);
            }

            if (string.Equals(name, OptionSize, StringComparison.Ordinal))
            {
                return ParseSize(parser, value, hasValue);
            }

            if (string.Equals(name, OptionEmpty, StringComparison.Ordinal))
            {
                AddPredicateTerm(Term.EmptyTerm(_negateNext));
                return true;
            }

            _error = FormatUnknownPredicate(ByteMemoryBuilder.CreateUnaccounted(0).Append((byte)'-').Append(Utf8Text.Encode(name)).ToMemory());
            return false;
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

            return true;
        }

        /// <summary>
        /// Parses -type predicates into a term.
        /// </summary>
        private bool ParseType(CommandLineOptionParser parser, string value, bool hasValue)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            var span = text.AsSpan();
            if (span.Length != 1)
            {
                _error = ErrorInvalidExpression;
                return false;
            }

            TypeKind type;
            switch (span[0])
            {
                case 'f':
                    type = TypeKind.File;
                    break;
                case 'd':
                    type = TypeKind.Directory;
                    break;
                case 'l':
                    type = TypeKind.Symlink;
                    break;
                case 'b':
                    type = TypeKind.BlockDevice;
                    break;
                case 'c':
                    type = TypeKind.CharacterDevice;
                    break;
                case 'p':
                    type = TypeKind.Fifo;
                    break;
                case 's':
                    type = TypeKind.Socket;
                    break;
                default:
                    _error = ErrorInvalidExpression;
                    return false;
            }

            AddPredicateTerm(Term.TypeTerm(type, _negateNext));
            return true;
        }

        /// <summary>
        /// Parses -name/-path patterns into a term.
        /// </summary>
        private bool ParsePattern(CommandLineOptionParser parser, string value, bool hasValue, TermKind kind, bool ignoreCase)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            var patternBytes = Utf8Text.Encode(text);
            AddPredicateTerm(kind == TermKind.Name
                ? Term.NameTerm(patternBytes, ignoreCase, _negateNext)
                : Term.PathTerm(patternBytes, ignoreCase, _negateNext));
            return true;
        }

        private bool ParsePrintf(CommandLineOptionParser parser, string value, bool hasValue)
        {
            if (!TryReadValue(parser, value, hasValue, out var text))
            {
                if (_error.IsEmpty)
                    _error = ErrorInvalidExpression;
                return false;
            }

            AddActionTerm(Term.PrintfTerm(Utf8Text.Encode(text)));
            return true;
        }

        /// <summary>
        /// Parses numeric time predicates such as -mtime/-mmin.
        /// </summary>
        private bool ParseNumeric(CommandLineOptionParser parser, string value, bool hasValue, TermKind kind)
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

            AddPredicateTerm(Term.TimeTerm(kind, comparison, numericValue, _negateNext));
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

            if (!TryParseSize(text.AsSpan(), out var comparison, out var sizeValue))
            {
                _error = ErrorInvalidExpression;
                return false;
            }

            AddPredicateTerm(Term.SizeTerm(comparison, sizeValue, _negateNext));
            return true;
        }

        /// <summary>
        /// Parses -exec ... ; or -exec ... + actions into an execution term.
        /// </summary>
        private bool ParseExec(CommandLineOptionParser parser)
        {
            var values = new List<string>();
            while (parser.TryReadRaw(out var rawArgument))
            {
                if (!_invocation.TryDecodeArgument(rawArgument, out var arg, out _error))
                    return false;
                if (string.Equals(arg, TokenSemicolon, StringComparison.Ordinal)
                    || string.Equals(arg, TokenEscapedSemicolon, StringComparison.Ordinal))
                {
                    return BuildExec(values, plus: false);
                }

                if (string.Equals(arg, TokenPlus, StringComparison.Ordinal))
                {
                    return BuildExec(values, plus: true);
                }

                values.Add(arg);
            }

            _error = ErrorInvalidExpression;
            return false;
        }

        /// <summary>
        /// Builds an execution term from collected -exec arguments.
        /// </summary>
        private bool BuildExec(IReadOnlyList<string> values, bool plus)
        {
            if (values.Count == 0)
            {
                _error = ErrorInvalidExpression;
                return false;
            }

            var command = values[0];
            var args = new List<string>();
            var placeholderIndices = new List<int>();
            for (var index = 1; index < values.Count; index++)
            {
                var argument = values[index];
                if (string.Equals(argument, ExecPlaceholder, StringComparison.Ordinal))
                {
                    placeholderIndices.Add(args.Count);
                }

                args.Add(argument);
            }

            if (placeholderIndices.Count == 0)
            {
                placeholderIndices.Add(args.Count);
                args.Add(ExecPlaceholder);
            }

            var action = new ExecAction(
                command,
                args,
                placeholderIndices,
                _invocation,
                plus);

            if (plus)
            {
                _execPlusActions.Add(action);
            }

            AddActionTerm(Term.ExecTerm(action, plus));
            return true;
        }

        /// <summary>
        /// Adds a term to the current term list, handling implicit operators.
        /// </summary>
        private void AddPredicateTerm(Term term)
        {
            if (_negateNext)
            {
                term = new Term(
                    term.Kind,
                    true,
                    term.IsAction,
                    term.Type,
                    term.Pattern,
                    term.IgnoreCase,
                    term.NumericCompare,
                    term.NumericValue,
                    term.SizeValue,
                    term.ExecAction);
                _negateNext = false;
            }

            AddExpressionToken(ExpressionToken.TermToken(term));
        }

        private void AddActionTerm(Term term)
        {
            if (_negateNext)
            {
                term = new Term(
                    term.Kind,
                    true,
                    term.IsAction,
                    term.Type,
                    term.Pattern,
                    term.IgnoreCase,
                    term.NumericCompare,
                    term.NumericValue,
                    term.SizeValue,
                    term.ExecAction);
                _negateNext = false;
            }

            _hasExplicitAction = true;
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
            _expressionTokens.Add(kind == ExpressionTokenKind.Or
                ? ExpressionToken.OrToken()
                : ExpressionToken.AndToken());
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
                    || next == ExpressionTokenKind.OpenParen);
        }

        private bool TryBuildExpression(out ExpressionNode? expression)
        {
            expression = null;
            if (_expressionTokens.Count == 0)
            {
                return true;
            }

            var output = new List<ExpressionToken>(_expressionTokens.Count);
            var operators = new Stack<ExpressionToken>();

            foreach (var token in _expressionTokens)
            {
                switch (token.Kind)
                {
                    case ExpressionTokenKind.Term:
                        output.Add(token);
                        break;
                    case ExpressionTokenKind.And:
                    case ExpressionTokenKind.Or:
                        while (operators.Count > 0
                            && operators.Peek().Kind is ExpressionTokenKind.And or ExpressionTokenKind.Or
                            && Precedence(operators.Peek().Kind) >= Precedence(token.Kind))
                        {
                            output.Add(operators.Pop());
                        }

                        operators.Push(token);
                        break;
                    case ExpressionTokenKind.OpenParen:
                        operators.Push(token);
                        break;
                    case ExpressionTokenKind.CloseParen:
                        var foundOpen = false;
                        while (operators.Count > 0)
                        {
                            var op = operators.Pop();
                            if (op.Kind == ExpressionTokenKind.OpenParen)
                            {
                                foundOpen = true;
                                break;
                            }

                            output.Add(op);
                        }

                        if (!foundOpen)
                        {
                            return false;
                        }

                        break;
                }
            }

            while (operators.Count > 0)
            {
                var op = operators.Pop();
                if (op.Kind is ExpressionTokenKind.OpenParen or ExpressionTokenKind.CloseParen)
                {
                    return false;
                }

                output.Add(op);
            }

            var stack = new Stack<ExpressionNode>();
            foreach (var token in output)
            {
                if (token.Kind == ExpressionTokenKind.Term)
                {
                    stack.Push(new PredicateNode(token.Term));
                    continue;
                }

                if (stack.Count < 2)
                {
                    return false;
                }

                var right = stack.Pop();
                var left = stack.Pop();
                stack.Push(token.Kind == ExpressionTokenKind.Or
                    ? new OrNode(left, right)
                    : new AndNode(left, right));
            }

            if (stack.Count != 1)
            {
                return false;
            }

            expression = stack.Pop();
            return true;
        }

        private static int Precedence(ExpressionTokenKind kind) => kind == ExpressionTokenKind.And ? 2 : 1;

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

        /// <summary>
        /// Returns true when a long option selects symlink handling mode.
        /// </summary>
        private static bool IsSymlinkOption(string name) =>
            string.Equals(name, OptionFollow, StringComparison.Ordinal);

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
        /// Parses a comparison prefix and integer value from a span.
        /// </summary>
        private static bool TryParseComparison(ReadOnlySpan<char> span, out NumericComparison comparison, out int value)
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

            if (!Integers.TryParseInt(span, out value))
            {
                return false;
            }

            return value >= 0;
        }

        /// <summary>
        /// Parses a size comparison and value with optional suffix.
        /// </summary>
        private static bool TryParseSize(ReadOnlySpan<char> span, out NumericComparison comparison, out long value)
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

            long multiplier = 1;
            if (span.Length > 0)
            {
                var suffix = span[^1];
                switch (suffix)
                {
                    case 'k':
                    case 'K':
                        multiplier = 1024;
                        span = span[..^1];
                        break;
                    case 'm':
                    case 'M':
                        multiplier = 1024 * 1024;
                        span = span[..^1];
                        break;
                    case 'g':
                    case 'G':
                        multiplier = 1024L * 1024L * 1024L;
                        span = span[..^1];
                        break;
                }
            }

            if (!Integers.TryParseInt(span, out var parsed))
            {
                return false;
            }

            if (parsed < 0)
            {
                return false;
            }

            value = parsed * multiplier;
            return true;
        }

        /// <summary>
        /// Formats an unknown predicate error message.
        /// </summary>
        private static ReadOnlyMemory<byte> FormatUnknownPredicate(ReadOnlyMemory<byte> name) =>
            ByteMemoryBuilder.CreateUnaccounted(0).Append("find: unknown predicate: "u8).Append(name).Append((byte)'\n').ToMemory();
    }
}
