using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Moves files.")]
public partial record MvArgs
{
    [Argument("No-clobber: do not overwrite.", Short = 'n')] public bool NoClobber { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Source and destination paths.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the mv tool. </summary>
public sealed class Mv : IShellTool
{
    /// <summary> Error prefix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix = Utf8Text.Encode("mv: ");
    /// <summary> Error suffix for missing file messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFileSuffix = Utf8Text.Encode(": No such file or directory\n");
    /// <summary> Error message for non-directory destination with multiple sources. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorNotDirectory = Utf8Text.Encode("mv: target is not a directory\n");

    /// <summary> Gets the source paths parsed from the command line. </summary>
    private readonly IReadOnlyList<ResolvedPath> _sources;
    /// <summary> Gets the destination path parsed from the command line. </summary>
    private readonly ResolvedPath _destination;
    /// <summary> Gets the stderr descriptor used to report errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments. </summary>
    private readonly MvArgs _args;

    private Mv(
        IReadOnlyList<ResolvedPath> sources,
        ResolvedPath destination,
        FileDescriptor stdErr,
        MvArgs args)
    {
        _sources = sources;
        _destination = destination;
        _stdErr = stdErr;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'mv' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'mv' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsMvName(invocation.CommandName))
        {
            return null;
        }

        MvArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<MvArgs>(textArguments);
            if (Parser.IsHelpRequested<MvArgs>(tokens))
                return TextToolHelp.FromArguments<MvArgs>("mv", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<MvArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"mv: {ex.Message}\n"), invocation, 2);
        }

        if (args.Paths.Length == 0)
        {
            return new Error(Utf8Text.Encode("mv: missing file operand\n"), invocation, 1);
        }

        if (args.Paths.Length == 1)
        {
            return new Error(Utf8Text.Encode($"mv: missing destination file operand after {args.Paths[0].Raw}\n"), invocation, 1);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var sources = args.Paths[..^1]
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();
        var destination = PathResolution.ResolveReadArgument(args.Paths[^1].Raw, currentDirectory);

        return new Mv(sources, destination, invocation.StdErr, args);
    }

    /// <summary>
    /// Executes the mv tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        var copies = new CopyOperations(host, diagnostics, "mv");
        var destinationKind = await copies.TryGetPathKindAsync(_destination, cancellationToken).ConfigureAwait(false);
        if (destinationKind == null)
            return 1;
        var destinationIsDirectory = destinationKind == FilePathKind.Directory;
        if (_sources.Count > 1 && !destinationIsDirectory)
        {
            await diagnostics.WriteAsync(ErrorNotDirectory, cancellationToken).ConfigureAwait(false);
            return 1;
        }

        for (var index = 0; index < _sources.Count; index++)
        {
            var source = _sources[index];
            var target = destinationIsDirectory && !source.Absolute.IsRoot
                ? _destination.Child(source.Absolute.FileName)
                : _destination;
            var result = await MovePathAsync(source, target).ConfigureAwait(false);
            hadError |= !result;
        }

        return hadError ? 1 : 0;

        async Task<bool> MovePathAsync(ResolvedPath source, ResolvedPath destination)
        {
            source = RenameOperand(source);
            destination = RenameOperand(destination);
            if (_args.NoClobber)
            {
                var destKind = await copies.TryGetPathKindAsync(destination, cancellationToken).ConfigureAwait(false);
                if (destKind == null)
                    return false;
                if (destKind != FilePathKind.Missing)
                {
                    return true;
                }
            }

            var kind = await copies.TryGetPathKindAsync(source, cancellationToken).ConfigureAwait(false);
            if (kind == null)
                return false;
            if (kind == FilePathKind.Missing)
            {
                await diagnostics.WriteAsync(FormatPathError(source.Display), cancellationToken).ConfigureAwait(false);
                return false;
            }

            var moveError = await host.RenameEntryAsync(source.Lookup.EntryPath, destination.Lookup.EntryPath,
                _args.NoClobber ? FileOverwriteMode.RequireNewDestination : FileOverwriteMode.ReplaceExisting,
                cancellationToken).ConfigureAwait(false);
            if (_args.NoClobber && moveError is { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
                return true;
            if (moveError is { } error)
            {
                await diagnostics.WriteAsync(
                    ShellToolErrors.FormatTransferError("mv", source.Display, destination.Display, error),
                    cancellationToken).ConfigureAwait(false);
                return false;
            }

            return true;
        }

        static ResolvedPath RenameOperand(ResolvedPath path) => new(path.Display, path.Absolute,
            new FilePathLookup(RawShellPath.Parse(path.Lookup.Path), ShellPath.Root, FileLinkFollowing.NoFollow));
    }

    /// <summary>
    /// Formats a path error message for missing entries.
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
    /// Returns true when the invocation name refers to mv.
    /// </summary>
    private static bool IsMvName(string name) => name is "mv" || name.EndsWith("/mv");
}
