using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tree
{
    // Path components here are labels, including "..". Only the list itself
    // can ever be resolved or opened by the host.
    private sealed class Branch(ReadOnlyMemory<byte> name, ReadOnlyMemory<byte> display, bool matched)
    {
        public ReadOnlyMemory<byte> Name { get; } = name;
        public ReadOnlyMemory<byte> Display { get; } = display;
        public bool Matched { get; } = matched;
        public Dictionary<ReadOnlyMemory<byte>, Branch>? Children { get; set; }
        public List<Node>? Visible { get; set; }
    }

    private readonly record struct PathList(Node Root, long Directories, long Files, OperationError? Error);

    private async Task<PathList> ReadPathListAsync(IShellHost host, ResolvedPath path, MemoryCapacity retained,
        CancellationToken token)
    {
        var stdin = path.Display.Span.SequenceEqual("."u8);
        var descriptor = _stdIn;
        var kind = FilePathKind.Directory;
        var details = new Details(0, DateTimeOffset.UnixEpoch, FileAccessRights.None);
        var failed = new Node(path.Display, FilePathKind.Missing, default, null);
        if (stdin && _args.ShowTime)
        {
            var current = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
            if (current.Error is { } error)
                return new PathList(failed, 0, 0, error);
            if (current.Info.HasMetadata)
                details = details with { ModifiedAt = current.Info.Metadata.ModifiedAt };
        }
        if (!stdin)
        {
            var resolved = await host.ResolveFileAsync(path.Lookup,
                _args.ShowTime ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly, token).ConfigureAwait(false);
            if (resolved.Error != null || resolved.Info.Kind == FilePathKind.Missing)
                return new PathList(failed, 0, 0, resolved.Error);
            kind = resolved.Info.Kind;
            if (resolved.Info.HasMetadata)
                details = details with { ModifiedAt = resolved.Info.Metadata.ModifiedAt };
            if (kind == FilePathKind.Directory)
                return new PathList(new Node(path.Display, kind, details, null), 0, 0, null);
            var opened = await host.OpenInputAsync(path.Lookup, resolved.File, allowFifo: true, token).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } owned)
                return new PathList(failed, 0, 0, opened.Error);
            descriptor = owned;
        }

        OperationError? failure = null;
        var complete = false;
        PathList result;
        try
        {
            using var memory = new MemoryCapacity(host.MemoryBudget, 256);
            var root = new Branch(path.Display, path.Display, false) { Children = new(ByteMemoryComparer.Instance) };
            var branches = new List<Branch> { root };
            using var line = new ByteMemoryBuilder(0, host.MemoryBudget);
            // Slash filters borrow one normalized prefix. Only -f needs to
            // retain full displays after the current input line is consumed.
            using var prefix = _matchPaths && !_args.FullPath ? new ByteMemoryBuilder(0, host.MemoryBudget) : null;
            while (true)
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
                AddPath(new ByteLine(record.Content).Content);
                if (record.ReachedEoF)
                    break;
            }

            // Parents are created first. A reverse pass can prune and order
            // children without recursion, even for very deep input records.
            var directories = 0L;
            var files = 0L;
            for (var index = branches.Count - 1; index >= 0; index--)
            {
                token.ThrowIfCancellationRequested();
                var branch = branches[index];
                if (branch.Children == null)
                    continue;
                var entries = new List<TreeEntry>(branch.Children.Count);
                var children = branch.Children.Values.ToArray();
                for (var childIndex = 0; childIndex < children.Length; childIndex++)
                {
                    token.ThrowIfCancellationRequested();
                    var child = children[childIndex];
                    var directory = child.Children != null;
                    if (directory && Prune && child.Visible is not { Count: > 0 } && !child.Matched)
                        continue;
                    if (directory)
                        directories++;
                    else
                        files++;
                    entries.Add(new TreeEntry(child.Name, directory ? FilePathKind.Directory : FilePathKind.File,
                        childIndex, null));
                }
                if (_order != Order.None)
                    entries.SortWithCancellation(Compare, token);
                retained.Grow(64L + 192L * entries.Count);
                branch.Visible = new List<Node>(entries.Count);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var child = children[entry.ListingIndex];
                    branch.Visible.Add(new Node(_args.FullPath ? child.Display : child.Name, entry.Kind,
                        new Details(0, DateTimeOffset.UnixEpoch, FileAccessRights.None), child.Visible));
                }
            }
            if (root.Visible is { Count: > 0 })
                directories++;
            complete = failure == null;
            result = new PathList(new Node(path.Display, kind, details, root.Visible), directories, files, failure);

            void AddPath(ReadOnlyMemory<byte> text)
            {
                var nul = text.Span.IndexOf((byte)0);
                if (nul >= 0)
                    text = text[..nul];
                if (!text.IsEmpty && text.Span[^1] == '\r')
                    text = text[..^1];
                prefix?.Truncate(0);
                prefix?.Append(path.Display);
                var parent = root;
                var depth = 0;
                var all = false;
                while (!text.IsEmpty && !(_args.MaxDepth is { } maximum && depth >= maximum))
                {
                    token.ThrowIfCancellationRequested();
                    var slash = text.Span.IndexOf((byte)'/');
                    var part = slash < 0 ? text : text[..slash];
                    text = slash < 0 ? default : text[(slash + 1)..];
                    if (part.IsEmpty || part.Span.SequenceEqual("."u8))
                        continue;
                    var directory = slash >= 0;
                    if (!_args.IncludeDot && part.Span[0] == '.' || _args.DirsOnly && !directory)
                        break;
                    depth++;
                    prefix?.Append((byte)'/').Append(part);
                    if (parent.Children == null)
                    {
                        memory.Grow(256);
                        parent.Children = new(ByteMemoryComparer.Instance);
                    }
                    if (!parent.Children.TryGetValue(part, out var item))
                    {
                        using var temporary = _args.FullPath
                            ? host.MemoryBudget.Reserve(32L + parent.Display.Length + part.Length) : null;
                        var display = _args.FullPath ? Append(parent.Display, part) : default;
                        var candidate = prefix?.ToMemory() ?? display;
                        if (Matches(_exclude, directory, part.Span, candidate.Span, token) ||
                            !directory && !all && _include.Length > 0 && !Matches(_include, false, part.Span, candidate.Span, token))
                            break;

                        var matched = directory && _args.MatchDirectories && Matches(_include, true, part.Span, candidate.Span, token);
                        memory.Grow(512);
                        retained.Grow(32L + part.Length + display.Length);
                        var copy = part.ToArray();
                        item = new Branch(copy, display, matched);
                        parent.Children.Add(copy, item);
                        branches.Add(item);
                    }
                    if (directory)
                        item.Children ??= new(ByteMemoryComparer.Instance);
                    all |= item.Matched;
                    parent = item;
                }
            }
        }
        finally
        {
            if (!stdin)
            {
                var close = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !complete).ConfigureAwait(false);
                failure ??= close;
            }
        }
        return result with { Error = failure };

        static ReadOnlyMemory<byte> Append(ReadOnlyMemory<byte> parent, ReadOnlyMemory<byte> part)
        {
            var display = new byte[checked(parent.Length + 1 + part.Length)];
            parent.CopyTo(display);
            display[parent.Length] = (byte)'/';
            part.CopyTo(display.AsMemory(parent.Length + 1));
            return display;
        }
    }
}
