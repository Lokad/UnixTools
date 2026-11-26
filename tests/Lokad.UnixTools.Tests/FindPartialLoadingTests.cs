using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class FindPartialLoadingTests
{
    [Fact]
    public async Task Find_QuitAtRootDoesNotLoadTheSource()
    {
        var source = new ScriptedTreeSource(_ => throw new InvalidOperationException("Root kind needs no source lookup."));
        var host = new BasicShellHost(source, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync("find / /later -print -quit", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/\n", host.StandardOutput.TextContent);
    }

    [Fact]
    public async Task Find_NameFilter_DoesNotLoadLazyFileChildren()
    {
        var requests = new List<string>();
        var source = new ScriptedTreeSource(
            path =>
            {
                requests.Add(path);
                return path switch
                {
                    "/" => new FileTreeSourceResponse(
                    [
                        new FileTreeSourceTree(
                            "/",
                            new FileTreeSourceDirectory(
                                string.Empty,
                                DateTimeOffset.UnixEpoch,
                                DateTimeOffset.UnixEpoch,
                                [
                                    new FileTreeSourceLazy(
                                        "docs",
                                        true,
                                        DateTimeOffset.UnixEpoch,
                                        DateTimeOffset.UnixEpoch)
                                ]))
                    ]),
                    "/docs" => new FileTreeSourceResponse(
                    [
                        new FileTreeSourceTree(
                            "/docs",
                            new FileTreeSourceDirectory(
                                "docs",
                                DateTimeOffset.UnixEpoch,
                                DateTimeOffset.UnixEpoch,
                                [
                                    new FileTreeSourceLazy(
                                        "alpha.txt",
                                        false,
                                        DateTimeOffset.UnixEpoch,
                                        DateTimeOffset.UnixEpoch),
                                    new FileTreeSourceLazy(
                                        "products.csv",
                                        false,
                                        DateTimeOffset.UnixEpoch,
                                        DateTimeOffset.UnixEpoch),
                                    new FileTreeSourceLazy(
                                        "zeta.txt",
                                        false,
                                        DateTimeOffset.UnixEpoch,
                                        DateTimeOffset.UnixEpoch)
                                ]))
                    ]),
                    "/docs/alpha.txt" or "/docs/products.csv" or "/docs/zeta.txt" =>
                        throw new InvalidOperationException($"Unexpected file-content load for {path}."),
                    _ => new FileTreeSourceResponse([])
                };
            });
        var host = new BasicShellHost(source, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync("find / -maxdepth 2 -name 'products.csv'", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/docs/products.csv\n", host.StandardOutput.TextContent);
        Assert.Equal(new[] { "/", "/docs" }, requests.ToArray());
    }

    private sealed class ScriptedTreeSource(Func<string, FileTreeSourceResponse> responder) : IFileTreeSource
    {
        public ValueTask<FileTreeSourceResponse> LoadAsync(
            IReadOnlyList<string> paths,
            Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trees = new List<FileTreeSourceTree>();
            foreach (var path in paths)
            {
                trees.AddRange(responder(path).Trees);
            }

            return ValueTask.FromResult(new FileTreeSourceResponse(trees));
        }

        public ValueTask<FileTreeSourceResponse> PrepareRecursiveTraversalAsync(
            IReadOnlyList<string> paths,
            Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
            CancellationToken cancellationToken) =>
            LoadAsync(paths, responseMemory, cancellationToken);
    }
}
