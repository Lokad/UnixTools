using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Copies standard input to standard output and files.", AllowSingleDashLongOptions = false)]
public partial record TeeArgs
{
    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }


    [Argument("Append instead of overwriting files.", Short = 'a', Long = "append", AllowRepeated = true)]
    public bool Append { get; init; }

    [Argument("Continue after downstream closure (warn-nopipe).", Short = 'p', AllowRepeated = true)]
    public bool Pipe { get; init; }

    [Argument("Write error policy (warn, warn-nopipe, exit or exit-nopipe).", Long = "output-error")]
    public IReadOnlyList<OptionalValue<string>> OutputErrors { get; init; } = [];

    [Argument("Output files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Streams bytes from standard input to standard output and VFS-backed files.</summary>
public sealed class Tee : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<TeeArgs>("ignore-interrupts");

    private enum OutputPolicy { WarnNoPipe, Warn, ExitNoPipe, Exit }

    private const int BufferSize = 64 * 1024;

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly bool _append;
    private readonly OutputPolicy _policy;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Tee(
        IReadOnlyList<ResolvedPath> paths,
        bool append,
        OutputPolicy policy,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr)
    {
        _paths = paths;
        _append = append;
        _policy = policy;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("tee" or "/usr/bin/tee"))
        {
            return null;
        }

        TeeArgs args;
        // The host treats closure as a successful terminal write. Without a policy,
        // preserve that contract and keep the remaining destinations open.
        var policy = OutputPolicy.WarnNoPipe;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<TeeArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgSet flags && flags.Options.Contains('p')
                    || token is LongArg { Name: "output-error" })
                    policy = OutputPolicy.WarnNoPipe;
                else if (token is LongArgWithValue { Name: "output-error" } option)
                {
                    if (option.Value == "warn")
                        policy = OutputPolicy.Warn;
                    else if (option.Value == "exit")
                        policy = OutputPolicy.Exit;
                    else if (option.Value.Length > 4 && "warn-nopipe".StartsWith(option.Value, StringComparison.Ordinal))
                        policy = OutputPolicy.WarnNoPipe;
                    else if (option.Value.Length > 4 && "exit-nopipe".StartsWith(option.Value, StringComparison.Ordinal))
                        policy = OutputPolicy.ExitNoPipe;
                    else
                        return new Error(Utf8Text.Encode($"tee: invalid --output-error mode '{option.Value}'\n"), invocation, 1);
                }
                else if (token is LongArgWithValue { Name: "append" })
                    return new Error("tee: --append takes no argument\n"u8.ToArray(), invocation, 1);
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<TeeArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tee: {ex.Message}\n"), invocation, 1);
        }

        if (args.Help)
            return TextToolHelp.FromArguments<TeeArgs>("tee", invocation.StdOut, failureExitCode: 1);
        var paths = new List<ResolvedPath>(args.Files.Length);
        try
        {
            foreach (var file in args.Files)
                paths.Add(PathResolution.ResolveArgument(file.Raw, invocation.CurrentDirectory));
        }
        catch (ShellPathException ex)
        {
            return new Error(Utf8Text.Encode($"tee: {ex.Message}\n"), invocation, 1);
        }

        return new Tee(
            paths,
            args.Append,
            policy,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        // Repeated append operands share a handle but each occurrence still receives a write.
        var outputs = new List<OutputDestination>(_paths.Count + 1)
        {
            new(_stdOut, "standard output"u8.ToArray())
        };
        var openedOutputs = new List<OutputDestination>(_paths.Count);
        Dictionary<FilePathLookup, FileDescriptor>? appendDescriptors = _append
            ? new Dictionary<FilePathLookup, FileDescriptor>()
            : null;
        HashSet<FileDescriptor>? stoppedOutputs = null;
        var hadError = false;
        var exitOnError = _policy is OutputPolicy.Exit or OutputPolicy.ExitNoPipe;
        var diagnosePipe = _policy is OutputPolicy.Warn or OutputPolicy.Exit;
        var stop = false;
        using var memory = host.MemoryBudget.Reserve(BufferSize);
        var buffer = new byte[BufferSize];
        ExceptionDispatchInfo? executionError = null;
        var closeFailure = new DescriptorCloseResult(true, null, null);
        try
        {
            foreach (var path in _paths)
            {
                if (appendDescriptors != null
                    && appendDescriptors.TryGetValue(path.Lookup, out var existingDescriptor))
                {
                    outputs.Add(new OutputDestination(existingDescriptor, path.Display));
                    continue;
                }

                var opened = await host.OpenWritableFileAsync(
                        path.Lookup,
                        _append ? WritableFileOpenMode.WriteAppend : WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } descriptor)
                {
                    await ReportErrorAsync(
                            ShellToolErrors.FormatPathError("tee", path.Display, opened.Error), cancellationToken)
                        .ConfigureAwait(false);
                    if (exitOnError)
                    {
                        stop = true;
                        break;
                    }
                    continue;
                }

                var output = new OutputDestination(descriptor, path.Display);
                openedOutputs.Add(output);
                appendDescriptors?.Add(path.Lookup, descriptor);
                outputs.Add(output);
            }

            while (!stop && HasOpenOutput())
            {
                var read = await host.ReadBytesAsync(_stdIn, buffer, cancellationToken).ConfigureAwait(false);
                if (read.BytesRead > 0)
                {
                    var content = buffer.AsMemory(0, read.BytesRead);
                    foreach (var output in outputs)
                    {
                        if (stoppedOutputs?.Contains(output.Descriptor) == true)
                            continue;
                        var written = await WriteAsync(output.Descriptor, content, cancellationToken).ConfigureAwait(false);
                        if (written.CanAcceptMore || (!written.IsError && !diagnosePipe))
                            continue;

                        var error = written.Error ?? new OperationError("Broken pipe\n");
                        await ReportErrorAsync(ShellToolErrors.FormatPathError("tee", output.DisplayPath, error),
                            cancellationToken).ConfigureAwait(false);
                        if (exitOnError)
                        {
                            stop = true;
                            break;
                        }
                    }
                }

                if (read.Error is { } readError)
                {
                    await ReportErrorAsync(
                            ShellToolErrors.FormatReadError("tee", ReadOnlyMemory<byte>.Empty, readError), cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                if (read.ReachedEoF)
                    break;
            }
        }
        catch (MemoryBudgetExceededException)
        {
            await ReportErrorAsync(
                    "tee: shared memory budget exhausted\n"u8.ToArray(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            executionError = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            foreach (var output in openedOutputs)
            {
                var closeResult = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, output.Descriptor)
                    .ConfigureAwait(false);
                closeFailure = DescriptorCloseResult.FirstFailure(closeFailure, closeResult);
                if (closeResult.Closed)
                    continue;

                try
                {
                    await ReportErrorAsync(
                            ShellToolErrors.FormatPathError("tee", output.DisplayPath, closeResult.Error ?? new OperationError("close error\n")),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    closeFailure = DescriptorCloseResult.FirstFailure(closeFailure,
                        new DescriptorCloseResult(false, null, ExceptionDispatchInfo.Capture(ex)));
                }
            }
        }

        executionError?.Throw();
        closeFailure.Exception?.Throw();
        return hadError ? 1 : 0;

        bool HasOpenOutput()
        {
            foreach (var output in outputs)
                if (stoppedOutputs?.Contains(output.Descriptor) != true)
                    return true;
            return false;
        }

        async ValueTask<DescriptorWriteResult> WriteAsync(
            FileDescriptor descriptor, ReadOnlyMemory<byte> content, CancellationToken token)
        {
            if (stoppedOutputs?.Contains(descriptor) == true)
                return DescriptorWriteResult.Closed;

            var result = await host.WriteAsync(descriptor, content, token).ConfigureAwait(false);
            hadError |= result.IsError;
            if (!result.CanAcceptMore)
                (stoppedOutputs ??= []).Add(descriptor);
            return result;
        }

        async ValueTask ReportErrorAsync(ReadOnlyMemory<byte> message, CancellationToken token)
        {
            hadError = true;
            await WriteAsync(_stdErr, message, token).ConfigureAwait(false);
        }
    }

    private readonly record struct OutputDestination(
        FileDescriptor Descriptor,
        ReadOnlyMemory<byte> DisplayPath);
}
