using System;
using System.Collections.Generic;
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
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Estimates disk usage.")]
public partial record DuArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Count all files.", Short = 'a')] public bool All { get; init; }
    [Argument("Display sizes in bytes.", Short = 'b', Long = "bytes")] public bool Bytes { get; init; }
    [Argument("Show grand total.", Short = 'c', Long = "total")] public bool Total { get; init; }
    [Argument("Max depth.", Short = 'd', Long = "max-depth")] public int? MaxDepth { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable")] public bool HumanSize { get; init; }
    [Argument("Follow symlinks on command line.", Short = 'H')] public bool FollowCommandLineSymlinks { get; init; }
    [Argument("Use kibibytes.", Short = 'k')] public bool Kibibytes { get; init; }
    [Argument("Follow all symlinks.", Short = 'L')] public bool FollowAllSymlinks { get; init; }
    [Argument("Summary only.", Short = 's')] public bool Summary { get; init; }
    [Argument("One filesystem only.", Short = 'x')] public bool OneFileSystem { get; init; }
    [Argument("Use SI units.", Long = "si")] public bool Si { get; init; }
    [Argument("Paths to measure.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the du tool. </summary>
public sealed class Du : IShellTool
{
    private static readonly ShellPath DefaultShellPath = ShellPath.Root;

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly ResolvedPath _defaultPath;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly DuArgs _args;

    private Du(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath defaultPath,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        DuArgs args)
    {
        _paths = paths;
        _defaultPath = defaultPath;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!string.Equals(invocation.CommandName, "du", StringComparison.Ordinal))
            return null;

        DuArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<DuArgs>(textArguments);
            if (Parser.IsHelpRequested<DuArgs>(tokens))
                return TextToolHelp.FromArguments<DuArgs>("du", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<DuArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"du: {ex.Message}\n"), invocation, 2);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var defaultPath = PathResolution.ResolveReadArgument(".", currentDirectory);
        var paths = args.Paths
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();

        return new Du(paths, defaultPath, invocation.StdOut, invocation.StdErr, args);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        long grandTotal = 0;
        var paths = _paths.Count == 0 ? [_defaultPath] : _paths;

        for (var index = 0; index < paths.Count && output.IsOpen; index++)
        {
            var (success, totalSize) = await ProcessPathAsync(host, output, diagnostics, paths[index], cancellationToken).ConfigureAwait(false);
            if (!success)
            {
                hadError = true;
                continue;
            }

            grandTotal += totalSize;
        }

        if (_args.Total && !hadError)
        {
            await WriteLineAsync(output, grandTotal, Utf8Text.Encode("total")).ConfigureAwait(false);
        }

        return hadError || output.Result.IsError ? 1 : 0;
    }

    private async Task<(bool Success, long TotalSize)> ProcessPathAsync(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        CancellationToken cancellationToken)
    {
        var result = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.MetadataWithExactSize,
            FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
        if (result.Error is { } error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("du", path.Display, error), output, cancellationToken)
                .ConfigureAwait(false);
            return (false, 0);
        }
        var pathInfo = result.Info;
        if (pathInfo.Kind == FilePathKind.Missing)
        {
            await diagnostics.WriteAsync(FormatPathError(path.Display), output, cancellationToken).ConfigureAwait(false);
            return (false, 0);
        }

        if (pathInfo.Kind != FilePathKind.Directory)
        {
            if (ShouldEmitFile())
            {
                await WriteLineAsync(output, pathInfo.Metadata.GetRequiredSize(), path.Display).ConfigureAwait(false);
            }

            return (true, pathInfo.Metadata.GetRequiredSize());
        }

        var (success, totalSize) = await WalkDirectoryAsync(
            host,
            output,
            diagnostics,
            path,
            0,
            emitDirectory: !_args.Summary && !HasExplicitMaxDepth(),
            cancellationToken).ConfigureAwait(false);

        if (success && (_args.Summary || HasExplicitMaxDepth()))
        {
            await WriteLineAsync(output, totalSize, path.Display).ConfigureAwait(false);
        }

        return (success, totalSize);
    }

    private async Task<(bool Success, long TotalSize)> WalkDirectoryAsync(
        IShellHost host,
        ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics,
        ResolvedPath path,
        int depth,
        bool emitDirectory,
        CancellationToken cancellationToken)
    {
        var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available,
            DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("du", path.Display, error), output, cancellationToken).ConfigureAwait(false);
            return (false, 0);
        }
        long totalSize = 0;
        var success = true;

        var order = Enumerable.Range(0, listing.Entries.Count)
            .Where(index => listing.Entries[index].Name is not ("." or "..")).ToArray();
        IReadOnlyDictionary<int, FilePathResolutionResult> sizes = new Dictionary<int, FilePathResolutionResult>();
        for (var offset = 0; offset < order.Length; offset++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!output.IsOpen)
                break;

            var index = order[offset];
            var entry = listing.Entries[index];
            var childPath = path.Child(entry.Name, FileLinkFollowing.NoFollow);

            if (entry.IsDirectory)
            {
                var (childSuccess, childTotal) = await WalkDirectoryAsync(
                    host,
                    output,
                    diagnostics,
                    childPath,
                    depth + 1,
                    emitDirectory: ShouldEmitDirectory(depth + 1),
                    cancellationToken).ConfigureAwait(false);
                totalSize += childTotal;
                success &= childSuccess;
                continue;
            }

            var size = listing.Metadata?[index]?.Size;
            if (size == null)
            {
                if (!sizes.TryGetValue(index, out var result))
                {
                    sizes = await DirectorySizeBatch.ResolveAsync(host, path, listing, order, offset, cancellationToken)
                        .ConfigureAwait(false);
                    result = sizes[index];
                }
                if (result.Error is { } metadataError)
                {
                    success = false;
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("du", childPath.Display, metadataError), output, cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }
                size = result.Info.Kind == FilePathKind.Missing ? 0 : result.Info.Metadata.GetRequiredSize();
            }
            totalSize += size.Value;

            if (_args.All && ShouldEmitAtDepth(depth + 1))
            {
                await WriteLineAsync(output, size.Value, childPath.Display).ConfigureAwait(false);
            }
        }

        if (success && emitDirectory && ShouldEmitAtDepth(depth))
        {
            await WriteLineAsync(output, totalSize, path.Display).ConfigureAwait(false);
        }

        return (success, totalSize);
    }

    private static bool ShouldEmitFile() => true;

    private bool ShouldEmitDirectory(int depth)
    {
        if (_args.Summary)
            return false;

        if (_args.MaxDepth is null)
            return true;

        return depth <= _args.MaxDepth.Value;
    }

    private bool ShouldEmitAtDepth(int depth) => _args.MaxDepth is null || depth <= _args.MaxDepth.Value;

    private bool HasExplicitMaxDepth() => _args.MaxDepth.HasValue;

    private async Task WriteLineAsync(
        ShellOutputBuffer output,
        long size,
        ReadOnlyMemory<byte> path)
    {
        var sizeBytes = FormatSize(size);
        var buffer = new byte[sizeBytes.Length + 1 + path.Length + 1];
        sizeBytes.CopyTo(buffer.AsMemory());
        buffer[sizeBytes.Length] = (byte)'\t';
        path.CopyTo(buffer.AsMemory(sizeBytes.Length + 1));
        buffer[^1] = (byte)'\n';
        await output.WriteAsync(buffer).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }

    private ReadOnlyMemory<byte> FormatSize(long size)
    {
        if (_args.Si)
            return FormatSiSize(size);

        if (_args.HumanSize)
            return NumberFormatting.FormatHumanSize(size);

        if (_args.Kibibytes && !_args.Bytes)
            return NumberFormatting.FormatNumber(NumberFormatting.GetBlockCount(size, 1024));

        return NumberFormatting.FormatNumber(size);
    }

    private static ReadOnlyMemory<byte> FormatSiSize(long size)
    {
        if (size < 1000)
            return NumberFormatting.FormatNumber(size);

        const long unit = 1000;
        var suffixes = new[] { "K", "M", "G", "T", "P", "E" };
        decimal scaled = size;
        var suffixIndex = -1;

        while (scaled >= unit && suffixIndex < suffixes.Length - 1)
        {
            scaled /= unit;
            suffixIndex++;
        }

        var rounded = Math.Round(scaled, 1, MidpointRounding.AwayFromZero);
        if (rounded >= unit && suffixIndex < suffixes.Length - 1)
        {
            rounded /= unit;
            suffixIndex++;
        }

        string text;
        if (rounded >= 10 || decimal.Truncate(rounded) == rounded)
            text = $"{decimal.Truncate(rounded):0}{suffixes[suffixIndex]}";
        else
            text = $"{rounded:0.0}{suffixes[suffixIndex]}";

        return Utf8Text.Encode(text);
    }

    private static ReadOnlyMemory<byte> FormatPathError(ReadOnlyMemory<byte> path)
    {
        var suffix = Utf8Text.Encode(": No such file or directory\n");
        var prefix = Utf8Text.Encode("du: ");
        var buffer = new byte[prefix.Length + path.Length + suffix.Length];
        prefix.CopyTo(buffer);
        path.CopyTo(buffer.AsMemory(prefix.Length));
        suffix.CopyTo(buffer.AsMemory(prefix.Length + path.Length));
        return buffer;
    }

}
