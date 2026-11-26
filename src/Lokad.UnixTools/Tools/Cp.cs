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

[Arguments("Copies files.")]
public partial record CpArgs
{
    [Argument("Recursive copy.", ShortNames = new[] { 'r', 'R' }, AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Do not overwrite existing files.", Short = 'n', Long = "no-clobber")] public bool NoClobber { get; init; }
    [Argument("Preserve source paths inside an existing destination directory.", Long = "parents")] public bool Parents { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Source and destination paths.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the cp tool. </summary>
public sealed class Cp : IShellTool
{
    /// <summary> Error prefix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix = Utf8Text.Encode("cp: ");
    /// <summary> Error suffix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFileSuffix = Utf8Text.Encode(": No such file or directory\n");
    /// <summary> Error prefix for directory omission when recursion is disabled. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorOmitDirectory = Utf8Text.Encode("cp: omitting directory ");
    /// <summary> Error message for non-directory destination with multiple sources. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNotDirectory = Utf8Text.Encode("cp: target is not a directory\n");

    /// <summary> Gets the source paths parsed from the command line. </summary>
    private readonly IReadOnlyList<ResolvedPath> _sources;
    /// <summary> Gets the destination path parsed from the command line. </summary>
    private readonly ResolvedPath _destination;
    /// <summary>Working directory used to resolve source traversal requirements.</summary>
    private readonly ShellPath _currentDirectory;
    /// <summary> Gets the stderr descriptor used to report errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments. </summary>
    private readonly CpArgs _args;

    private Cp(
        IReadOnlyList<ResolvedPath> sources,
        ResolvedPath destination,
        ShellPath currentDirectory,
        FileDescriptor stdErr,
        CpArgs args)
    {
        _sources = sources;
        _destination = destination;
        _currentDirectory = currentDirectory;
        _stdErr = stdErr;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'cp' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'cp' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsCpName(invocation.CommandName))
        {
            return null;
        }

        CpArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<CpArgs>(textArguments);
            if (Parser.IsHelpRequested<CpArgs>(tokens))
                return TextToolHelp.FromArguments<CpArgs>("cp", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<CpArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"cp: {ex.Message}\n"), invocation, 2);
        }

        if (args.Paths.Length == 0)
        {
            return new Error(Utf8Text.Encode("cp: missing file operand\n"), invocation, 1);
        }

        if (args.Paths.Length == 1)
        {
            return new Error(Utf8Text.Encode($"cp: missing destination file operand after {args.Paths[0].Raw}\n"), invocation, 1);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var sources = args.Paths[..^1]
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();
        var destination = PathResolution.ResolveReadArgument(args.Paths[^1].Raw, currentDirectory);

        return new Cp(sources, destination, currentDirectory, invocation.StdErr, args);
    }

    /// <summary>
    /// Executes the cp tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        var copies = new CopyOperations(host, diagnostics, "cp");
        var destinationKind = await copies.TryGetPathKindAsync(_destination, cancellationToken).ConfigureAwait(false);
        if (destinationKind == null)
            return 1;
        var destinationIsDirectory = destinationKind == FilePathKind.Directory;
        if ((_args.Parents || _sources.Count > 1) && !destinationIsDirectory)
        {
            await diagnostics.WriteAsync(ErrorNotDirectory, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        for (var index = 0; index < _sources.Count; index++)
        {
            var source = _sources[index];
            try
            {
                var result = await CopyPathAsync(source, _args.Paths[index])
                    .ConfigureAwait(false);
                hadError |= !result;
            }
            catch (ShellPathInfoException error)
            {
                // The shared --parents traversal/creation helpers expose lookup failures as exceptions.
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cp", Utf8Text.Encode(error.Path.Path),
                    error.Error), cancellationToken).ConfigureAwait(false);
                hadError = true;
            }
        }

        return hadError ? 1 : 0;

        async Task<bool> CopyPathAsync(ResolvedPath source, RawShellPath sourceArgument)
        {
            var destination = _destination;
            if (_args.Parents)
            {
                var sourcePrefix = sourceArgument.Raw.StartsWith('/') ? "" : _currentDirectory.Path;
                if (!PathResolution.FitsPathLimits(destination.Lookup.Path, sourceArgument.Raw)
                    || !PathResolution.FitsPathLimits(sourcePrefix, sourceArgument.Raw))
                {
                    await diagnostics.WriteAsync($"cp: {PathResolution.PathLimitMessage}\n", cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
            }
            // Validate the source's full traversal before --parents can create destination directories.
            var kind = await copies.TryGetPathKindAsync(source, cancellationToken).ConfigureAwait(false);
            if (kind == null)
                return false;
            if (kind == FilePathKind.Missing)
            {
                await diagnostics.WriteAsync(FormatPathError(source.Display), cancellationToken).ConfigureAwait(false);
                return false;
            }

            var target = destination;
            FilePathLookup? parentDirectory = null;
            if (_args.Parents)
            {
                // Use the operand as written: the resolved source would add the working
                // directory to relative paths. A leading slash must not replace the destination.
                var relative = sourceArgument.Raw.TrimStart('/');
                if (relative.Length == 0)
                    relative = ".";
                if (!await copies.CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false))
                    return false;

                if (!PathResolution.TryResolveArgument(relative, destination.Absolute, out var preserved))
                {
                    await diagnostics.WriteAsync(
                            $"cp: cannot resolve destination for '{sourceArgument.Raw}': '..' goes above the root\n",
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                target = new ResolvedPath(ByteMemoryBuilder.CreateUnaccounted(0).Append(destination.Display.Span.TrimEnd((byte)'/'))
                    .Append("/"u8).Append(Utf8Text.Encode(relative)).ToMemory(), preserved.Absolute,
                    new FilePathLookup(RawShellPath.Parse(destination.Lookup.Path.TrimEnd('/') + "/" + relative),
                        ShellPath.Root, FileLinkFollowing.Follow));
                var slash = target.Lookup.Path.LastIndexOf('/');
                parentDirectory = new FilePathLookup(RawShellPath.Parse(slash == 0 ? "/" : target.Lookup.Path[..slash]),
                    ShellPath.Root, FileLinkFollowing.Follow);
            }
            else if (destinationIsDirectory && !source.Absolute.IsRoot && !source.Lookup.HasFinalDotComponent)
            {
                target = destination.Child(source.Absolute.FileName);
            }

            if (kind == FilePathKind.Directory)
            {
                if (!_args.Recursive)
                {
                    await diagnostics.WriteAsync(FormatOmitDirectory(source.Display), cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }

                if (source.Absolute.IsEqualToOrParentOf(target.Absolute))
                {
                    await diagnostics.WriteAsync(
                            $"cp: cannot copy '{Utf8Text.Decode(source.Display)}' to itself or a subdirectory, '{target.Absolute.Path}'\n",
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                if (!await copies.CheckMutationDirectoryAsync(source, cancellationToken).ConfigureAwait(false))
                    return false;
                if (destinationIsDirectory && !_args.Parents
                    && !await copies.CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false))
                    return false;
            }

            if (_args.Parents && !await CheckParentTraversalsAsync(target).ConfigureAwait(false))
                return false;

            if (parentDirectory is { } directory)
            {
                var parentError = await host.EnsureDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
                if (parentError is { } error)
                {
                    var slash = target.Display.Span.LastIndexOf((byte)'/');
                    var parentDisplay = target.Display[..(slash == 0 ? 1 : slash)];
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cp", parentDisplay, error), cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
            }

            if (kind == FilePathKind.Directory)
                return await copies.CopyDirectoryAsync(source, target, _args.NoClobber, cancellationToken).ConfigureAwait(false);

            return await copies.CopyFileAsync(source, target, _args.NoClobber, cancellationToken).ConfigureAwait(false);

            async Task<bool> CheckParentTraversalsAsync(ResolvedPath path)
            {
                // The existing destination is checked. Check each appended '..' crossing
                // a link before creating any parents; missing directories can be created.
                var lookup = path.Lookup.Path;
                var start = destination.Lookup.Path.TrimEnd('/').Length;
                for (var index = lookup.IndexOf("/..", start, StringComparison.Ordinal); index >= 0;
                     index = lookup.IndexOf("/..", index + 3, StringComparison.Ordinal))
                {
                    var end = index + 3;
                    if (end < lookup.Length && lookup[end] != '/')
                        continue;
                    var before = RawShellPath.Parse(index == 0 ? "/" : lookup[..index])
                        .ToAbsoluteClamped(ShellPath.Root, null);
                    var infos = await host.ResolvePathsAsync(
                        [new FilePathLookup(before, FileLinkFollowing.NoFollow)], FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken)
                        .ConfigureAwait(false);
                    if (infos[0].Error is { } error)
                    {
                        await copies.ReportPathErrorAsync(path, error, cancellationToken).ConfigureAwait(false);
                        return false;
                    }
                    if (infos[0].Info.Kind != FilePathKind.SymbolicLink)
                        continue;
                    // Earlier crossings are already checked. Use their normalized prefix
                    // so a missing directory discarded by '..' does not prevent this lookup.
                    var after = PathResolution.ResolveReadArgument(before.Path + "/..", ShellPath.Root);
                    if (!await copies.CheckMutationDirectoryAsync(after, cancellationToken).ConfigureAwait(false))
                        return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// Formats a path error message for missing input files.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatPathError(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorNoSuchFilePrefix.Length + path.Length + ErrorNoSuchFileSuffix.Length];
        var offset = 0;
        ErrorNoSuchFilePrefix.CopyTo(buffer.AsMemory(offset));
        offset += ErrorNoSuchFilePrefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        ErrorNoSuchFileSuffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

    /// <summary>
    /// Formats the error for omitting a directory without recursion.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatOmitDirectory(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorOmitDirectory.Length + path.Length + 1];
        ErrorOmitDirectory.CopyTo(buffer.AsMemory());
        path.CopyTo(buffer.AsMemory(ErrorOmitDirectory.Length));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Returns true when the invocation name refers to cp.
    /// </summary>
    private static bool IsCpName(string name) => name is "cp" || name.EndsWith("/cp");
}
