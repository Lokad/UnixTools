using Engine = Lokad.Bash.Engine;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.Bash.Syntax;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests.EndToEnd;

public static class EndToEndHarness
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        IFileTreeSource tree,
        ReadOnlyMemory<byte> standardInput = default)
    {
        return await RunScriptAsync(script, tree, standardInput, DefaultTimeout).ConfigureAwait(false);
    }

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        IFileTreeSource tree,
        IStore store,
        ReadOnlyMemory<byte> standardInput = default)
    {
        return await RunScriptAsync(script, tree, store, standardInput, DefaultTimeout).ConfigureAwait(false);
    }

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        IFileTreeSource tree,
        ReadOnlyMemory<byte> standardInput,
        TimeSpan timeout)
    {
        var host = new BasicShellHost(tree, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.EvaluationBytes));
        return await RunScriptAsync(script, host, standardInput, timeout, null).ConfigureAwait(false);
    }

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        IFileTreeSource tree,
        IStore store,
        ReadOnlyMemory<byte> standardInput,
        TimeSpan timeout)
    {
        var host = new BasicShellHost(tree, StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.EvaluationBytes));
        return await RunScriptAsync(script, host, standardInput, timeout, null).ConfigureAwait(false);
    }

    private static Task<ExecutionResult> RunScriptAsync(
        string script,
        BasicShellHost host,
        ReadOnlyMemory<byte> standardInput,
        TimeSpan timeout,
        EvaluationOptions? options)
    {
        return RunParsedScriptAsync(Parser.Parse(script), script, host, standardInput, timeout, options);
    }

    /// <summary>Executes raw source through the same timeout and host harness as text fixtures.</summary>
    public static Task<ExecutionResult> RunSourceAsync(
        ReadOnlyMemory<byte> source,
        BasicShellHost host,
        TimeSpan timeout)
    {
        return RunParsedScriptAsync(Parser.Parse(source), Convert.ToHexString(source.Span), host,
            ReadOnlyMemory<byte>.Empty, timeout, null);
    }

    private static async Task<ExecutionResult> RunParsedScriptAsync(
        ParsedScript parsed,
        string scriptDescription,
        BasicShellHost host,
        ReadOnlyMemory<byte> standardInput,
        TimeSpan timeout,
        EvaluationOptions? options)
    {
        var evaluation = new global::Lokad.Bash.Evaluation.Evaluation(parsed, options: options);
        if (!standardInput.IsEmpty)
        {
            host.SetStandardInput(standardInput);
        }

        var engine = new Engine();
        using var cts = new CancellationTokenSource(timeout);
        if (timeout == TimeSpan.Zero)
            cts.Cancel();
        try
        {
            await engine.RunAsync(evaluation, host.ForBash(), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // The engine has unwound. A cooperative return after cancellation also counts.
        }

        if (cts.IsCancellationRequested)
        {
            return new ExecutionResult(
                124,
                Decode(host.StandardOutput.Content),
                FormattableString.Invariant($"End-to-end script exceeded timeout of {timeout.TotalSeconds:0.##} seconds.\n{scriptDescription}\n"),
                host);
        }

        return new ExecutionResult(
            evaluation.LastExitCode ?? 0,
            Decode(host.StandardOutput.Content),
            Decode(host.StandardError.Content),
            host);
    }

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        IFileTreeSource tree,
        EvaluationOptions options,
        ReadOnlyMemory<byte> standardInput = default)
    {
        var host = new BasicShellHost(tree, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.EvaluationBytes));
        return await RunScriptAsync(script, host, standardInput, DefaultTimeout, options).ConfigureAwait(false);
    }

    public static async Task<ExecutionResult> RunScriptAsync(
        string script,
        BasicShellHost host,
        ReadOnlyMemory<byte> standardInput = default)
    {
        return await RunScriptAsync(script, host, standardInput, DefaultTimeout, null).ConfigureAwait(false);
    }

    public static IFileTreeSource BuildTree(IEnumerable<(string Path, string Content)> files)
    {
        var builder = new TreeBuilder();
        foreach (var file in files)
        {
            builder.AddFile(file.Path, file.Content);
        }

        return builder.Build();
    }

    public static IFileTreeSource BuildTree(
        IEnumerable<string> directories,
        IEnumerable<(string Path, string Content)> files)
    {
        var builder = new TreeBuilder();
        foreach (var directory in directories)
        {
            builder.AddDirectory(directory);
        }

        foreach (var file in files)
        {
            builder.AddFile(file.Path, file.Content);
        }

        return builder.Build();
    }

    public static IFileTreeSource BuildTree(
        IEnumerable<(string Path, DateTimeOffset ModifiedAt)> directories,
        IEnumerable<(string Path, string Content, DateTimeOffset ModifiedAt)> files)
    {
        var builder = new TreeBuilder();
        foreach (var directory in directories)
        {
            builder.AddDirectory(directory.Path, directory.ModifiedAt);
        }

        foreach (var file in files)
        {
            builder.AddFile(file.Path, file.Content, file.ModifiedAt);
        }

        return builder.Build();
    }

    public static async Task<bool> DirectoryExistsAsync(BasicShellHost host, string path)
    {
        return (await host.FileTree.GetPathInfoAsync(path, FileSizeRequest.KnownOnly, CancellationToken.None).ConfigureAwait(false)).Kind
               == FilePathKind.Directory;
    }

    public static async Task<bool> FileExistsAsync(BasicShellHost host, string path)
    {
        return (await host.FileTree.GetPathInfoAsync(path, FileSizeRequest.KnownOnly, CancellationToken.None).ConfigureAwait(false)).Kind
               == FilePathKind.File;
    }

    public static async Task<string> ReadFileAsync(BasicShellHost host, string path) =>
        Decode(await ReadFileBytesAsync(host, path).ConfigureAwait(false));

    public static async Task<byte[]> ReadFileBytesAsync(BasicShellHost host, string path)
    {
        var descriptor = await host.FileTree.OpenFileAsync(path, FileOpenMode.Read, CancellationToken.None)
            .ConfigureAwait(false) ?? throw new InvalidOperationException($"Could not open '{path}'.");
        try
        {
            using var output = ByteMemoryBuilder.CreateUnaccounted(256);
            var buffer = new byte[4096];
            while (true)
            {
                var read = await descriptor.ReadBytes(buffer, CancellationToken.None).ConfigureAwait(false);
                read.ThrowIfError();
                output.Append(buffer.AsSpan(0, read.BytesRead));
                if (read.ReachedEoF)
                    return output.ToMemory().ToArray();
            }
        }
        finally
        {
            await descriptor.CloseOwnedAsync().ConfigureAwait(false);
        }
    }

    public readonly struct ExecutionResult
    {
        public ExecutionResult(int exitCode, string stdout, string stderr, BasicShellHost host)
        {
            ExitCode = exitCode;
            StdOut = stdout;
            StdErr = stderr;
            Host = host;
        }

        public int ExitCode { get; }

        public string StdOut { get; }

        public string StdErr { get; }

        public BasicShellHost Host { get; }
    }

    private static string Decode(ReadOnlyMemory<byte> content)
    {
        return content.IsEmpty ? string.Empty : Encoding.UTF8.GetString(content.Span);
    }

    private sealed class TreeBuilder
    {
        private readonly MutableFolder _root = new(string.Empty, DateTimeOffset.UtcNow);

        public void AddDirectory(string path)
        {
            AddDirectory(path, DateTimeOffset.UtcNow);
        }

        public void AddDirectory(string path, DateTimeOffset modifiedAt)
        {
            EnsureAbsolute(path);
            var parts = SplitPath(path);
            var current = _root;
            foreach (var part in parts)
            {
                if (!current.Children.TryGetValue(part, out var child))
                {
                    var created = new MutableFolder(part, modifiedAt);
                    current.Children.Add(part, created);
                    current = created;
                    continue;
                }

                if (child is not MutableFolder folder)
                {
                    throw new InvalidOperationException("Cannot create directory over a file.");
                }

                current = folder;
            }
        }

        public void AddFile(string path, string content)
        {
            AddFile(path, content, DateTimeOffset.UtcNow);
        }

        public void AddFile(string path, string content, DateTimeOffset modifiedAt)
        {
            EnsureAbsolute(path);
            var parts = SplitPath(path);
            if (parts.Count == 0)
            {
                throw new InvalidOperationException("File path must contain a name.");
            }

            var current = _root;
            for (var index = 0; index < parts.Count - 1; index++)
            {
                var part = parts[index];
                if (!current.Children.TryGetValue(part, out var child))
                {
                    var created = new MutableFolder(part, modifiedAt);
                    current.Children.Add(part, created);
                    current = created;
                    continue;
                }

                if (child is not MutableFolder folder)
                {
                    throw new InvalidOperationException("Cannot create file under a file.");
                }

                current = folder;
            }

            var name = parts[^1];
            current.Children[name] = new MutableFile(name, content, modifiedAt);
        }

        public IFileTreeSource Build()
        {
            var builder = new TreeSourceBuilder();
            AddNodes(builder, PathUtilities.RootPath, _root);
            return builder.BuildSource();
        }

        private static void AddNodes(TreeSourceBuilder builder, string parentPath, MutableFolder folder)
        {
            foreach (var child in folder.Children.Values)
            {
                var childPath = parentPath == PathUtilities.RootPath
                    ? parentPath + child.Name
                    : parentPath + "/" + child.Name;
                switch (child)
                {
                    case MutableFolder childFolder:
                        builder.AddDirectory(childPath, childFolder.ModifiedAt);
                        AddNodes(builder, childPath, childFolder);
                        break;
                    case MutableFile childFile:
                        builder.AddFile(childPath, Utf8Bytes(childFile.Content), childFile.ModifiedAt);
                        break;
                }
            }
        }

        private static IReadOnlyList<string> SplitPath(string path)
        {
            var trimmed = path.Trim();
            if (trimmed == "/")
            {
                return [];
            }

            return trimmed.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        private static void EnsureAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path[0] != '/')
            {
                throw new InvalidOperationException("Paths must be absolute.");
            }
        }

                private static byte[] Utf8Bytes(string value)
        {
            return string.IsNullOrEmpty(value) ? [] : Encoding.UTF8.GetBytes(value);
        }

        private abstract class MutableNode
        {
            protected MutableNode(string name)
            {
                Name = name;
            }

            public string Name { get; }
        }

        private sealed class MutableFolder : MutableNode
        {
            public MutableFolder(string name, DateTimeOffset modifiedAt)
                : base(name)
            {
                ModifiedAt = modifiedAt;
            }

            public Dictionary<string, MutableNode> Children { get; } = new(StringComparer.Ordinal);

            public DateTimeOffset ModifiedAt { get; }
        }

        private sealed class MutableFile : MutableNode
        {
            public MutableFile(string name, string content, DateTimeOffset modifiedAt)
                : base(name)
            {
                Content = content ?? string.Empty;
                ModifiedAt = modifiedAt;
            }

            public string Content { get; }

            public DateTimeOffset ModifiedAt { get; }
        }
    }
}
