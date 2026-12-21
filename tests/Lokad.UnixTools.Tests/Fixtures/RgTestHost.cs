using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

/// <summary>Owns the mutable tree and all descriptors until the last search assertion.</summary>
internal sealed class RgTestHost : IAsyncDisposable
{
    internal RgTestHost() : this(TreeSource.Empty()) { }

    internal RgTestHost(IFileTreeSource source) : this(source, TestMemoryBudget.TextToolBytes) { }

    internal RgTestHost(long limit) : this(TreeSource.Empty(), limit) { }

    private RgTestHost(IFileTreeSource source, long limit)
    {
        Host = new BasicShellHost(source, StandardShellTools.Registry, new MemoryStore(),
            ShellCaptureLimits.Standard, new MemoryGovernor(limit));
    }

    public BasicShellHost Host { get; }
    public FileTree FileTree => Host.FileTree;

    public async Task AddFileAsync(string path, string content)
    {
        var slash = path.LastIndexOf('/');
        if (slash > 0)
            await FileTree.CreateDirectoryAsync(path[..slash], CancellationToken.None);

        var lookup = new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow);
        if (!await Host.WriteFileAsync(lookup, content, CancellationToken.None))
            throw new InvalidOperationException($"Could not write fixture {path}.");
    }

    public string GetOutput(FileDescriptor descriptor)
    {
        if (descriptor == FileDescriptor.StdOut)
            return Host.StandardOutput.TextContent;
        if (descriptor == FileDescriptor.StdErr)
            return Host.StandardError.TextContent;
        throw new ArgumentOutOfRangeException(nameof(descriptor));
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
