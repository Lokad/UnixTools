using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

public sealed partial class Diff
{
    private sealed record DirectorySide(ResolvedPath Path, DirectoryAncestor Ancestors, bool Missing);
    private sealed record Child(DirectoryEntry Entry, FileMetadata? Metadata);
    private sealed class Pair(string segment, ReadOnlyMemory<byte> name, ReadOnlyMemory<byte> key)
    {
        public string LeftName => Left?.Entry.Name ?? segment;
        public string RightName => Right?.Entry.Name ?? segment;
        public ReadOnlyMemory<byte> Key { get; } = key;
        public ReadOnlyMemory<byte> Name { get; } = name;
        public Child? Left { get; set; }
        public Child? Right { get; set; }
    }

    private sealed class DirectoryPair(DirectorySide left, DirectorySide right, long mark)
    {
        public DirectorySide Left { get; } = left;
        public DirectorySide Right { get; } = right;
        public long Mark { get; } = mark;
        public List<Pair> Entries { get; } = [];
        public int Next { get; set; }
        public bool LeftComplete { get; set; }
        public bool RightComplete { get; set; }
    }

    // Keep every spelling in a folded group. Exact pairs precede the remaining
    // left and right entries, which are paired once each in byte order.
    private static void PairCaseVariants(List<Pair> entries, CancellationToken token)
    {
        entries.SortWithCancellation(static (a, b) =>
        {
            var order = a.Key.Span.SequenceCompareTo(b.Key.Span);
            if (order != 0)
                return order;
            static int Rank(Pair pair) => pair.Left == null ? 2 : pair.Right == null ? 1 : 0;
            order = Rank(a).CompareTo(Rank(b));
            return order != 0 ? order : a.Name.Span.SequenceCompareTo(b.Name.Span);
        }, token);

        var write = 0;
        var left = 0;
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var pair = entries[index];
            if (index == 0 || !pair.Key.Span.SequenceEqual(entries[write - 1].Key.Span))
                left = write;
            if (pair.Left == null && left < write && entries[left].Right == null)
            {
                entries[left++].Right = pair.Right;
                continue;
            }
            entries[write++] = pair;
            if (pair.Right != null)
                left = write;
        }
        entries.RemoveRange(write, entries.Count - write);
    }

    private async Task<int> CompareAsync(IShellHost host, DiffComparison rules, CancellationToken token)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var patterns = new List<FileNamePattern>();
        foreach (var pattern in _args.Exclude)
        {
            token.ThrowIfCancellationRequested();
            memory.Grow(128L + 6L * pattern.Length);
            patterns.Add(new FileNamePattern(pattern, _args.IgnoreFileNameCase));
        }
        foreach (var source in _excludeFiles)
        {
            var failure = await ReadExclusionsAsync(host, source, patterns, memory, token).ConfigureAwait(false);
            if (failure != null)
            {
                await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "diff", source.Path?.Display ?? "-"u8.ToArray(),
                    failure, token).ConfigureAwait(false);
                return 2;
            }
        }

        using var output = new ShellOutputBuffer(host, _stdOut, token);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var request = _args.Recursive || (!_args.Brief && (_args.Unified || _args.ContextFormat) && _args.Labels.Length < 2)
            ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
        if (_fixedOperand is not { } fixedOperand)
            return await ComparePairAsync(_operands[0], _operands[1]).ConfigureAwait(false);
        if (_operands.Count == 0)
            return 0;

        // A regular file snapshot is immutable and can open independent cursors.
        // Borrowed stdin and live FIFOs have no repeatable snapshot.
        var common = await CaptureAsync(fixedOperand.Input).ConfigureAwait(false);
        var status = 0;
        for (var index = 0; index < _operands.Count && output.IsOpen && diagnostics.CanWriteTo(_stdOut); index++)
        {
            token.ThrowIfCancellationRequested();
            if (index != 0 && (common.IsStandardInput || common.Resolution is { Error: null, Info.Kind: FilePathKind.Fifo }))
            {
                await diagnostics.WriteAsync("diff: cannot reuse a stream as a fixed input\n"u8.ToArray(), output, token)
                    .ConfigureAwait(false);
                return 2;
            }
            var other = _operands[index];
            var result = fixedOperand.FromFile
                ? await ComparePairAsync(common, other).ConfigureAwait(false)
                : await ComparePairAsync(other, common).ConfigureAwait(false);
            status = Math.Max(status, result);
        }
        return status;

        async ValueTask<TextInputOperand> CaptureAsync(TextInputOperand input)
        {
            if (input.Resolution != null || input.Path is not { } path)
                return input;
            return new TextInputOperand(path, await ResolveAsync(host, path, request, token).ConfigureAwait(false));
        }

        async Task<int> ComparePairAsync(TextInputOperand left, TextInputOperand right)
        {
            var inputs = new[] { await CaptureAsync(left).ConfigureAwait(false), await CaptureAsync(right).ConfigureAwait(false) };
            return await CompareResolvedAsync(host, rules, inputs, request, patterns, output, diagnostics, token)
                .ConfigureAwait(false);
        }
    }

    private static async Task<FilePathResolutionResult> ResolveAsync(
        IShellHost host, ResolvedPath path, FilePathInfoRequest info, CancellationToken token)
    {
        try
        {
            return await host.ResolveFileAsync(path.Lookup, info, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PermissionDeniedException or MissingPathException or IOException)
        {
            return FilePathResolutionResult.Failure(OperationError.FromException(ex));
        }
    }

    private async Task<int> CompareResolvedAsync(IShellHost host, DiffComparison rules, TextInputOperand[] inputs,
        FilePathInfoRequest request, IReadOnlyList<FileNamePattern> patterns, ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics, CancellationToken token)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var status = 0;
        var dir = Array.FindIndex(inputs, input => input.Resolution is { Error: null, Info.Kind: FilePathKind.Directory });
        if (dir < 0)
            return await CompareFilesAsync(host, rules, inputs, output, default, token).ConfigureAwait(false);
        if (inputs[1 - dir].Path is not { } other)
            return await RejectAsync("cannot compare '-' to a directory").ConfigureAwait(false);

        var directory = inputs[dir].Path.GetValueOrDefault();
        var result = inputs[1 - dir].Resolution.GetValueOrDefault();
        var absent = result.Error?.Kind == OperationErrorKind.NotFound ||
            result.Error == null && result.Info.Kind == FilePathKind.Missing;
        if (absent && (_args.NewFile || _args.UnidirectionalNewFile) && dir == 1)
        {
            await ReportAsync(directory, new OperationError("Is a directory\n")).ConfigureAwait(false);
            return 2;
        }
        if (!(absent && _args.NewFile) && (result.Error != null || result.Info.Kind != FilePathKind.Directory))
        {
            if (result.Error != null || absent)
            {
                await ReportAsync(other, result.Error ?? Missing).ConfigureAwait(false);
                return 2;
            }
            // With a single directory, compare the other file to its namesake there.
            var child = directory.Child(other.Absolute.FileName);
            inputs[dir] = new TextInputOperand(child, await ResolveAsync(host, child, request, token).ConfigureAwait(false));
            return await CompareFilesAsync(host, rules, inputs, output, default, token).ConfigureAwait(false);
        }
        if (_args.Defines.Length != 0 || _formats != null)
            return await RejectAsync("-D option not supported with directories").ConfigureAwait(false);

        using var command = new ByteMemoryBuilder(16, host.MemoryBudget);
        command.Append("diff"u8);
        if (!_args.Brief)
        {
            var operand = 0;
            for (var index = 0; index < _command.Arguments.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (operand < _command.FileIndices.Count && index == _command.FileIndices[operand])
                {
                    operand++;
                    continue;
                }
                var option = _command.Arguments[index].Bytes;
                command.Append((byte)' ').Append(UnixPathFormatting.ListingName(option, ListingStyle.Shell, false));
            }
        }

        var pending = new Stack<DirectoryPair>();
        await PushAsync(Root(0), Root(1), memory.Bytes).ConfigureAwait(false);
        while (pending.TryPeek(out var frame) && output.IsOpen && diagnostics.CanWriteTo(_stdOut))
        {
            token.ThrowIfCancellationRequested();
            if (frame.Next == frame.Entries.Count)
            {
                pending.Pop();
                memory.Resize(frame.Mark);
                continue;
            }

            var pair = frame.Entries[frame.Next++];
            // An omitted entry on an incomplete side is not evidence of absence.
            if (pair.Left == null && !frame.LeftComplete || pair.Right == null && !frame.RightComplete)
                continue;
            var mark = memory.Bytes;
            if (!_args.NewFile && (pair.Right == null || pair.Left == null && !_args.UnidirectionalNewFile))
            {
                var parent = pair.Left == null ? frame.Right.Path : frame.Left.Path;
                await PrintAsync($"Only in {Name(parent)}: {Utf8Text.Decode(UnixPathFormatting.ListingName(pair.Name, ListingStyle.Shell, false))}\n", 1).ConfigureAwait(false);
                continue;
            }

            var nameA = pair.LeftName;
            var nameB = pair.RightName;
            memory.Grow(1024 + frame.Left.Path.EstimateMemoryBytes(3 * nameA.Length + 1)
                + frame.Right.Path.EstimateMemoryBytes(3 * nameB.Length + 1));
            var a = frame.Left.Path.Child(nameA);
            var b = frame.Right.Path.Child(nameB);
            var left = await InspectAsync(frame.Left, pair.Left, a).ConfigureAwait(false);
            if (left is { } first && await InspectAsync(frame.Right, pair.Right, b).ConfigureAwait(false) is { } right)
            {
                var kindA = pair.Left == null ? right.Info.Kind : first.Info.Kind;
                var kindB = pair.Right == null ? first.Info.Kind : right.Info.Kind;
                if (kindA == FilePathKind.Directory && kindB == FilePathKind.Directory)
                {
                    if (!_args.Recursive)
                        await PrintAsync($"Common subdirectories: {Name(a)} and {Name(b)}\n", 0).ConfigureAwait(false);
                    else
                    {
                        var branchA = Descend(frame.Left, pair.Left, first.Info, a);
                        var branchB = Descend(frame.Right, pair.Right, right.Info, b);
                        if (branchA != null && branchB != null)
                        {
                            await PushAsync(branchA, branchB, mark).ConfigureAwait(false);
                            continue;
                        }
                        await ReportAsync(branchA == null ? a : b, new OperationError("recursive directory loop\n")).ConfigureAwait(false);
                    }
                }
                else if (kindA == FilePathKind.File && kindB == FilePathKind.File)
                {
                    var comparison = await CompareFilesAsync(host, rules,
                        [new TextInputOperand(a, first), new TextInputOperand(b, right)],
                        output, command.ToMemory(), token).ConfigureAwait(false);
                    status = Math.Max(status, comparison);
                }
                else
                {
                    // In particular, never open a discovered FIFO as a live operand.
                    var leftName = _args.Labels.Length > 0 ? _args.Labels[0] : Name(a);
                    var rightName = _args.Labels.Length > 1 ? _args.Labels[1] : Name(b);
                    await PrintAsync($"File {leftName} is a {Describe(first.Info)} while file {rightName} is a {Describe(right.Info)}\n", 1)
                        .ConfigureAwait(false);
                }
            }
            memory.Resize(mark);
        }
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : status;

        DirectorySide Root(int index)
        {
            var input = inputs[index];
            var info = input.Resolution is { Error: null } resolved ? resolved.Info : default;
            return new DirectorySide(input.Path.GetValueOrDefault(), DirectoryAncestor.Root(info), info.Kind == FilePathKind.Missing);
        }

        async Task PushAsync(DirectorySide left, DirectorySide right, long mark)
        {
            memory.Grow(512);
            var frame = new DirectoryPair(left, right, mark);
            ReadOnlyMemory<byte> lower = default;
            if (pending.Count == 0 && _args.StartingFiles.FirstOrDefault() is { } start)
            {
                memory.Grow(64L + 6L * start.Length);
                lower = Utf8Text.Encode(_args.IgnoreFileNameCase ? start.ToLowerInvariant() : start);
            }
            var byName = new Dictionary<ReadOnlyMemory<byte>, Pair>(ByteMemoryComparer.Instance);
            frame.LeftComplete = await ListAsync(left, true).ConfigureAwait(false);
            frame.RightComplete = await ListAsync(right, false).ConfigureAwait(false);
            if (_args.IgnoreFileNameCase)
                PairCaseVariants(frame.Entries, token);
            else
                frame.Entries.SortWithCancellation(static (a, b) => a.Name.Span.SequenceCompareTo(b.Name.Span), token);
            pending.Push(frame);

            async Task<bool> ListAsync(DirectorySide parent, bool isLeft)
            {
                if (parent.Missing)
                    return true;
                var listing = await host.ListDirectoryAsync(parent.Path.Lookup, DirectoryMetadataRequest.Available,
                    DirectorySnapshotRequest.CaptureAvailable, DirectoryAccessPattern.SingleDirectory, token).ConfigureAwait(false);
                if (listing.Error is { } error)
                    await ReportAsync(parent.Path, error).ConfigureAwait(false);
                if (!listing.HasListing)
                    return false;
                var complete = listing.IsComplete;
                for (var i = 0; i < listing.Entries.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = listing.Entries[i];
                    if (entry.IsDot)
                        continue;
                    if (!entry.HasValidName)
                    {
                        await ReportAsync(parent.Path, DirectoryEntry.InvalidName).ConfigureAwait(false);
                        complete = false;
                        continue;
                    }
                    memory.Grow(320L + (_args.IgnoreFileNameCase ? 12L : 6L) * entry.Name.Length);
                    var name = Utf8Text.Encode(entry.Name);
                    var key = _args.IgnoreFileNameCase ? Utf8Text.Encode(entry.Name.ToLowerInvariant()) : name;
                    if (key.Span.SequenceCompareTo(lower.Span) < 0 || patterns.Any(pattern => pattern.IsMatch(name.Span, token)))
                        continue;
                    if (!byName.TryGetValue(name, out var pair))
                    {
                        pair = new Pair(entry.Name, name, key);
                        byName.Add(name, pair);
                        frame.Entries.Add(pair);
                    }
                    var child = new Child(entry, listing.Metadata?[i]);
                    if (isLeft)
                        pair.Left = child;
                    else
                        pair.Right = child;
                }
                return complete;
            }
        }

        async Task<FilePathResolutionResult?> InspectAsync(DirectorySide parent, Child? child, ResolvedPath path)
        {
            if (child == null)
                return FilePathResolutionResult.Success(default);
            if (child.Entry.Kind == FilePathKind.SymbolicLink && parent.Ancestors.FollowedLinks >= DirectoryAncestor.MaximumFollowedLinks)
            {
                await ReportAsync(path, new OperationError("Too many levels of symbolic links\n")).ConfigureAwait(false);
                return null;
            }
            if (child.Entry.Kind != FilePathKind.SymbolicLink && child.Metadata is { } metadata &&
                (child.Entry.Kind != FilePathKind.File || child.Entry.Snapshot != null))
            {
                var info = new FilePathInfo(child.Entry.Kind, metadata);
                return FilePathResolutionResult.Success(info) with
                {
                    File = child.Entry.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null
                };
            }
            var resolved = await ResolveAsync(host, path, FilePathInfoRequest.Metadata, token).ConfigureAwait(false);
            if (resolved.Error == null && resolved.Info.Kind != FilePathKind.Missing)
                return resolved;
            await ReportAsync(path, resolved.Error ?? Missing).ConfigureAwait(false);
            return null;
        }

        async Task PrintAsync(string text, int difference)
        {
            status = Math.Max(status, difference);
            await output.WriteUtf8Async(text.AsMemory()).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }

        async Task ReportAsync(ResolvedPath path, OperationError failure)
        {
            status = 2;
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("diff", path.Display, failure), output, token)
                .ConfigureAwait(false);
        }

        async Task<int> RejectAsync(string text)
        {
            await diagnostics.WriteAsync($"diff: {text}\n", token).ConfigureAwait(false);
            return 2;
        }

        static DirectorySide? Descend(DirectorySide parent, Child? child, FilePathInfo info, ResolvedPath path) =>
            child == null ? new DirectorySide(path, parent.Ancestors, true)
            : parent.Ancestors.Descend(child.Entry, info) is { } ancestors ? new DirectorySide(path, ancestors, false) : null;

        static string Name(ResolvedPath path) => Utf8Text.Decode(UnixPathFormatting.ListingName(path.Display, ListingStyle.Shell, false));

        static string Describe(FilePathInfo info) => info.Kind switch
        {
            FilePathKind.Directory => "directory",
            FilePathKind.File when info.HasMetadata && info.Metadata.Size == 0 => "regular empty file",
            FilePathKind.File => "regular file",
            FilePathKind.Fifo => "fifo",
            FilePathKind.Socket => "socket",
            FilePathKind.BlockDevice => "block special file",
            FilePathKind.CharacterDevice => "character special file",
            _ => "special file"
        };
    }

    private static readonly OperationError Missing = new("No such file or directory\n") { Kind = OperationErrorKind.NotFound };

    private static ReadOnlyMemory<byte> HeaderPath(ReadOnlyMemory<byte> path) =>
        UnixPathFormatting.ListingName(path, path.Span.Contains((byte)' ') ? ListingStyle.Quote : ListingStyle.QuoteMaybe, false);

    internal static async Task WriteCommandAsync(ShellOutputBuffer output, ReadOnlyMemory<byte> command,
        ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
    {
        await output.WriteAsync(command).ConfigureAwait(false);
        await WritePathAsync(left).ConfigureAwait(false);
        await WritePathAsync(right).ConfigureAwait(false);
        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);

        async ValueTask WritePathAsync(ReadOnlyMemory<byte> path)
        {
            await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
            await output.WriteAsync(HeaderPath(path)).ConfigureAwait(false);
        }
    }

    private async Task<OperationError?> ReadExclusionsAsync(IShellHost host, TextInputOperand source,
        List<FileNamePattern> patterns, MemoryCapacity memory, CancellationToken token)
    {
        var descriptor = _stdIn;
        if (source.Path is { } path)
        {
            var opened = await host.OpenFileAsync(path.Lookup, token).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } file)
                return opened.Error;
            descriptor = file;
        }

        var complete = false;
        OperationError? failure = null;
        try
        {
            using var line = new ByteMemoryBuilder(0, host.MemoryBudget);
            while (!complete)
            {
                token.ThrowIfCancellationRequested();
                var record = await DescriptorReader.ReadReusableLineAsync((host, descriptor),
                    static (source, request, ct) => source.host.ReadAsync(source.descriptor, request, ct), line, token)
                    .ConfigureAwait(false);
                if (record.Error is { } error)
                {
                    failure = error;
                    break;
                }
                var pattern = new ByteLine(record.Content).Content.Span;
                if (!pattern.IsEmpty)
                {
                    memory.Grow(128L + 2L * pattern.Length);
                    patterns.Add(new FileNamePattern(pattern, _args.IgnoreFileNameCase));
                }
                complete = record.ReachedEoF;
            }
        }
        finally
        {
            if (!source.IsStandardInput)
            {
                var close = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !complete).ConfigureAwait(false);
                failure ??= close;
            }
        }
        return failure;
    }
}
