using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Normalizes paths lexically. The host cannot return symbolic link targets.</summary>
public sealed class Readlink : IShellTool
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        "canonicalize", "canonicalize-existing", "canonicalize-missing", "help", "no-newline", "quiet", "silent",
        "verbose", "version", "zero");

    private static readonly ReadOnlyMemory<byte> HelpMessage = """
        Usage: readlink [OPTION]... FILE...
        Print a lexically normalized absolute path.

          -f, --canonicalize           require existing directories before the final component
          -e, --canonicalize-existing  require every component to exist
          -m, --canonicalize-missing   allow missing components
          -n, --no-newline             omit the delimiter for a single operand
          -q, --quiet, -s, --silent    suppress path errors (default)
          -v, --verbose               report path errors
          -z, --zero                  delimit output with NUL instead of newline
              --help                  display this help and exit
              --version               display version information and exit

        The host cannot return symbolic link targets. Without -f, -e or -m,
        operands produce no output and fail. Canonicalization assumes there are
        no symbolic links in the path. Paths must stay within the root and the
        4096-character and 64-component limits.

        """u8.ToArray();

    private readonly IReadOnlyList<Operand> _paths;
    private readonly IReadOnlyList<ShellPath> _lookupPaths;
    private readonly int _operandCount;
    private readonly CanonicalizationMode _mode;
    private readonly bool _verbose;
    private readonly bool _noNewline;
    private readonly byte _delimiter;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Readlink(
        IReadOnlyList<Operand> paths,
        IReadOnlyList<ShellPath> lookupPaths,
        int operandCount,
        CanonicalizationMode mode,
        bool verbose,
        bool noNewline,
        byte delimiter,
        CommandInvocation invocation)
    {
        _paths = paths;
        _lookupPaths = lookupPaths;
        _operandCount = operandCount;
        _mode = mode;
        _verbose = verbose;
        _noNewline = noNewline;
        _delimiter = delimiter;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "readlink")
            return null;

        var mode = CanonicalizationMode.LinkTarget;
        var posix = invocation.Environment.Any(entry => entry.Name == "POSIXLY_CORRECT");
        var verbose = posix;
        var noNewline = false;
        var delimiter = (byte)'\n';
        var rawPaths = new List<ShellValue>();
        // Keep byte-valued diagnostics, early help and the environment-dependent operand
        // boundary together with readlink's last-option-wins semantics.
        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            TextToolIO.ExpandLongOption(ref item, LongNames);
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                rawPaths.Add(item.ArgumentValue);
                if (posix)
                    while (parser.TryReadRaw(out var remaining))
                        rawPaths.Add(remaining);
                continue;
            }

            var option = item.ShortName;
            if (item.Kind == CommandLineOptionKind.LongOption)
            {
                if (item.HasValue)
                    return OptionFailure(item);
                if (item.LongName.Bytes.Span.SequenceEqual("help"u8))
                    return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
                if (item.LongName.Bytes.Span.SequenceEqual("version"u8))
                    return new TextToolHelp("readlink (Lokad.UnixTools)\n"u8.ToArray(), invocation.StdOut, failureExitCode: 1);
                option = item.LongName.Bytes.Span switch
                {
                    var name when name.SequenceEqual("canonicalize"u8) => (byte)'f',
                    var name when name.SequenceEqual("canonicalize-existing"u8) => (byte)'e',
                    var name when name.SequenceEqual("canonicalize-missing"u8) => (byte)'m',
                    var name when name.SequenceEqual("no-newline"u8) => (byte)'n',
                    var name when name.SequenceEqual("quiet"u8) => (byte)'q',
                    var name when name.SequenceEqual("silent"u8) => (byte)'s',
                    var name when name.SequenceEqual("verbose"u8) => (byte)'v',
                    var name when name.SequenceEqual("zero"u8) => (byte)'z',
                    _ => 0
                };
            }

            switch (option)
            {
                case (byte)'f': mode = CanonicalizationMode.AllButLast; break;
                case (byte)'e': mode = CanonicalizationMode.Existing; break;
                case (byte)'m': mode = CanonicalizationMode.Missing; break;
                case (byte)'n': noNewline = true; break;
                case (byte)'q':
                case (byte)'s': verbose = false; break;
                case (byte)'v': verbose = true; break;
                case (byte)'z': delimiter = 0; break;
                default:
                    return OptionFailure(item);
            }
        }

        if (rawPaths.Count == 0)
            return new Error("readlink: missing operand\n"u8.ToArray(), invocation, 1);
        // POSIX requires diagnostics even when a quiet option was supplied.
        verbose |= posix;
        var quietLinkTarget = mode == CanonicalizationMode.LinkTarget && !verbose;
        var paths = new List<Operand>(quietLinkTarget ? 0 : rawPaths.Count);
        var lookups = new PathLookupBatch<ShellPath>();
        foreach (var value in rawPaths)
        {
            if (!invocation.TryDecodeArgument(value, out var raw, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (quietLinkTarget)
                continue;
            var directories = new HashSet<ShellPath>();
            var prefix = raw.StartsWith('/') ? "" : invocation.CurrentDirectory.Path;
            if (!PathResolution.FitsPathLimits(prefix, raw))
            {
                Reject(PathResolution.PathLimitMessage);
                continue;
            }

            var trailingSlash = raw.EndsWith('/');
            var resolveText = mode == CanonicalizationMode.AllButLast && trailingSlash
                ? raw.TrimEnd('/')
                : raw;
            if (raw.Length > 0 && resolveText.Length == 0)
                resolveText = "/";
            if (!RawShellPath.TryParse(resolveText, out var rawPath)
                || !rawPath.TryToAbsolute(invocation.CurrentDirectory, jail: false,
                    mode == CanonicalizationMode.Missing ? null : directories, out var absolute))
            {
                Reject("invalid path or traversal above the root");
                continue;
            }

            var directoryLookups = directories.Select(lookups.Add).ToArray();
            var checkTarget = mode is CanonicalizationMode.Existing or CanonicalizationMode.LinkTarget
                || (mode == CanonicalizationMode.AllButLast && trailingSlash);
            var targetLookup = checkTarget ? lookups.Add(absolute) : -1;
            // With -f, a trailing slash accepts a missing leaf, but an existing leaf must be a directory.
            var requireTargetDirectory = mode == CanonicalizationMode.AllButLast && trailingSlash;
            paths.Add(new Operand(value.Bytes, absolute, directoryLookups,
                targetLookup, requireTargetDirectory, ""));

            void Reject(string error) => paths.Add(new Operand(value.Bytes, null, [], -1, false, error));
        }

        return new Readlink(paths, lookups.Paths, rawPaths.Count, mode, verbose, noNewline, delimiter, invocation);

        Error OptionFailure(CommandLineOptionItem item)
        {
            if (!invocation.TryChargeArgumentCopies(out var error))
                return new Error(error, invocation, 2);
            var message = ByteMemoryBuilder.CreateUnaccounted(0).Append(item.HasValue
                ? "readlink: option '"u8
                : item.Kind == CommandLineOptionKind.LongOption
                    ? "readlink: unrecognized option '"u8
                    : "readlink: invalid option '"u8);
            if (item.Kind == CommandLineOptionKind.LongOption)
                message.Append("--"u8).Append(item.LongName.Bytes);
            else
                message.Append((byte)'-').Append(item.ShortName);
            return new Error(message.Append(item.HasValue
                ? "' does not allow an argument\n"u8 : "'\n"u8).ToMemory(), invocation, 1);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        if (_noNewline && _operandCount > 1)
        {
            var warning = await diagnostics.WriteAsync(
                "readlink: ignoring --no-newline with multiple arguments\n"u8.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            if (warning.IsError || !diagnostics.CanWriteTo(_stdOut))
                return warning.IsError ? 1 : 0;
        }

        if (_mode == CanonicalizationMode.LinkTarget && !_verbose)
            return 1;

        var results = _lookupPaths.Count == 0
            ? Array.Empty<FilePathResolutionResult>()
            : await host.ResolvePathsAsync(
                _lookupPaths.Select(path => new FilePathLookup(path, FileLinkFollowing.Follow)).ToArray(),
                FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var failed = false;
        foreach (var operand in _paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = operand.TargetLookup >= 0 ? results[operand.TargetLookup] : default;
            var lookupError = operand.DirectoryLookups.Select(index => results[index].Error)
                .FirstOrDefault(error => error is not null) ?? target.Error;
            var directoriesExist = operand.DirectoryLookups.All(index =>
                results[index].Error is null && results[index].Info.Kind == FilePathKind.Directory);
            var targetExists = target.Error is null && target.Info.Kind != FilePathKind.Missing;
            var trailingSlashAllowed = !operand.RequireTargetDirectory
                || !targetExists || target.Info.Kind == FilePathKind.Directory;
            if (lookupError is not null || operand.Path is not { } path || !directoriesExist || !trailingSlashAllowed
                || _mode == CanonicalizationMode.LinkTarget
                || (_mode == CanonicalizationMode.Existing && !targetExists))
            {
                failed = true;
                if (_verbose)
                {
                    var message = lookupError?.MessageWithoutTerminator ?? (operand.Error.Length > 0 ? operand.Error
                        : _mode == CanonicalizationMode.LinkTarget && directoriesExist && targetExists
                            ? "not a symbolic link" : "cannot resolve path");
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("readlink", operand.Display,
                        new OperationError(message + "\n")), output, cancellationToken).ConfigureAwait(false);
                    if (!output.IsOpen)
                        break;
                }
                continue;
            }

            await output.WriteUtf8Async(path.Path.AsMemory()).ConfigureAwait(false);
            if (!_noNewline || _operandCount > 1)
                await output.WriteByteAsync(_delimiter).ConfigureAwait(false);
            if (!output.IsOpen)
                break;
        }
        await output.FlushAsync().ConfigureAwait(false);

        return output.Result.IsError || diagnostics.Result.IsError || failed ? 1 : 0;
    }

    private enum CanonicalizationMode { LinkTarget, AllButLast, Existing, Missing }

    private readonly record struct Operand(
        ReadOnlyMemory<byte> Display,
        ShellPath? Path,
        IReadOnlyList<int> DirectoryLookups,
        int TargetLookup,
        bool RequireTargetDirectory,
        string Error);
}
