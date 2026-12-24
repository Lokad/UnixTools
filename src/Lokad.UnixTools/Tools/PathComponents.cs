using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Lexical path arguments stay byte-valued even when they are not valid host paths.</summary>
internal sealed class PathComponents
{
    private static readonly ShellValue[] BasenameNames = TextToolIO.ByteOptionNames(
        "help", "multiple", "suffix", "version", "zero");
    private static readonly ShellValue[] DirnameNames = TextToolIO.ByteOptionNames("help", "version", "zero");

    private readonly IReadOnlyList<ShellValue> _paths;
    private readonly ShellValue _suffix;
    private readonly byte _terminator;
    private readonly FileDescriptor _stdOut;

    private PathComponents(IReadOnlyList<ShellValue> paths, ShellValue suffix, byte terminator, FileDescriptor stdOut)
    {
        _paths = paths;
        _suffix = suffix;
        _terminator = terminator;
        _stdOut = stdOut;
    }

    public static IShellTool Parse(CommandInvocation invocation)
    {
        var command = invocation.CommandName;
        if (!invocation.TryChargeArgumentCopies(out var error))
            return new Error(error, invocation, 2);

        var basename = command == "basename";
        var multiple = !basename;
        var suffix = ShellValue.Empty;
        var terminator = (byte)'\n';
        var paths = new List<ShellValue>();
        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            TextToolIO.ExpandLongOption(ref item, basename ? BasenameNames : DirnameNames);
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                paths.Add(item.ArgumentValue);
                // Only basename stops option processing at its first operand.
                if (basename)
                    while (parser.TryReadRaw(out var path))
                        paths.Add(path);
                continue;
            }

            var name = item.LongName.Bytes.Span;
            if (basename && (item.ShortName == 's' || name.SequenceEqual("suffix"u8)))
            {
                if (item.HasValue)
                    suffix = item.Value;
                else if (!parser.TryReadShortGroupRemainder(out suffix) && !parser.TryReadRaw(out suffix))
                    return Failure("missing suffix");
                multiple = true;
            }
            else if (item.HasValue)
                return Failure("unexpected option value");
            else if (item.ShortName == 'z' || name.SequenceEqual("zero"u8))
                terminator = 0;
            else if (basename && (item.ShortName == 'a' || name.SequenceEqual("multiple"u8)))
                multiple = true;
            else if (name.SequenceEqual("help"u8))
                return new TextToolHelp(basename
                    ? "Usage: basename [-z] NAME [SUFFIX]\n       basename [-z] [-a|--multiple] [-s|--suffix SUFFIX] NAME...\nUse -z or --zero for NUL termination.\n"u8.ToArray()
                    : "Usage: dirname [-z|--zero] NAME...\nUse -z or --zero for NUL termination.\n"u8.ToArray(),
                    invocation.StdOut, 1);
            else
                return Failure("invalid option");
        }
        if (paths.Count == 0)
            return Failure("missing operand");
        if (!multiple && paths.Count > 2)
            return Failure("extra operand");
        if (!multiple && paths.Count == 2)
        {
            suffix = paths[1];
            paths.RemoveAt(1);
        }

        var components = new PathComponents(paths, suffix, terminator, invocation.StdOut);
        return basename ? new Basename(components) : new Dirname(components);

        Error Failure(string message) => new(Utf8Text.Encode($"{command}: {message}\n"), invocation, 1);
    }

    public async Task<int> WriteAsync(IShellHost host, Func<ShellValue, ShellValue> select, CancellationToken cancellationToken)
    {
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        foreach (var path in _paths)
        {
            if (!output.IsOpen)
                break;
            cancellationToken.ThrowIfCancellationRequested();
            var name = select(path).Bytes;
            if (!_suffix.IsEmpty && _suffix.Bytes.Length < name.Length && name.Span.EndsWith(_suffix.Bytes.Span))
                name = name[..^_suffix.Bytes.Length];
            await output.WriteAsync(name).ConfigureAwait(false);
            await output.WriteByteAsync(_terminator).ConfigureAwait(false);
        }
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 1 : 0;
    }
}
