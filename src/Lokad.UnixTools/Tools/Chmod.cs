using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Validates executable-script compatibility for regular VFS files.")]
public partial record ChmodArgs
{
    [Argument("Suppress file diagnostics.", Short = 'f', LongNames = new[] { "quiet", "silent" }, AllowRepeated = true)]
    public bool Quiet { get; init; }

    [Argument("Compatibility mode; only +x is supported.", Name = "mode")]
    public string Mode { get; init; } = string.Empty;

    [Argument("Regular VFS files to validate.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>
/// Validates <c>chmod +x FILE...</c> as a compatibility no-op for regular VFS files.
/// </summary>
/// <remarks>
/// The VFS has no executable permission bit. Accepting this single mode lets conventional
/// script-staging workflows proceed without persisting or implying a permission mutation.
/// </remarks>
public sealed class Chmod : IShellTool
{
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor? _stdErr;

    private Chmod(IReadOnlyList<ResolvedPath> paths, FileDescriptor? stdErr)
    {
        _paths = paths;
        _stdErr = stdErr;
    }

    /// <summary>
    /// Returns the constrained chmod compatibility tool when the invocation name matches.
    /// </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "chmod")
        {
            return null;
        }

        if (invocation.Arguments.Count == 0)
            return new Error(Utf8Text.Encode("chmod: missing operand\n"), invocation, 1);

        ChmodArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<ChmodArgs>(textArguments);
        }
        catch (ParseException error)
        {
            return new Error(Utf8Text.Encode($"chmod: {error.Message}\n"), invocation, 2);
        }

        if (args.Mode != "+x")
            return new Error(Utf8Text.Encode($"chmod: unsupported mode '{args.Mode}'\n"), invocation, 2);

        if (args.Files.Length == 0)
            return new Error(Utf8Text.Encode("chmod: missing operand after '+x'\n"), invocation, 1);

        var paths = new ResolvedPath[args.Files.Length];
        for (var index = 0; index < args.Files.Length; index++)
        {
            var rawPath = args.Files[index].Raw;
            if (!PathResolution.TryResolveArgument(rawPath, invocation.CurrentDirectory, out var path))
                return new Error(Utf8Text.Encode($"chmod: invalid path '{rawPath}'\n"), invocation, 1);

            paths[index] = path;
        }

        return new Chmod(paths, args.Quiet ? null : invocation.StdErr);
    }

    /// <summary>
    /// Validates every operand and succeeds only when all paths are regular files.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var paths = new PathLookupBatch<FilePathLookup>();
        foreach (var path in _paths)
            paths.Add(path.Lookup);
        var infos = await host.ResolvePathsAsync(
            paths.Paths,
            FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken)
            .ConfigureAwait(false);

        var hadError = false;
        foreach (var path in _paths)
        {
            var info = infos[paths[path.Lookup]];
            if (info.Error is null && info.Info.Kind == FilePathKind.File)
                continue;

            hadError = true;
            if (_stdErr is not { } stdErr)
                continue;
            var reason = info.Error?.MessageWithoutTerminator
                ?? (info.Info.Kind switch
                {
                    FilePathKind.Missing => "No such file or directory",
                    FilePathKind.Directory => "Is a directory",
                    _ => "Not a regular file"
                });
            var written = await host.WriteAsync(
                    stdErr,
                    FormatPathError(path.Display, reason),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!written.CanAcceptMore)
                return 1;
        }

        return hadError ? 1 : 0;

        static ReadOnlyMemory<byte> FormatPathError(ReadOnlyMemory<byte> path, string reason) =>
            Utf8Text.Encode($"chmod: cannot access {UnixPathFormatting.Quote(path)}: {reason}\n");
    }
}
