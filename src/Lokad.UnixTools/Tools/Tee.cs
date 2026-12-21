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
    [Argument("Append instead of overwriting files.", Short = 'a', Long = "append", AllowRepeated = true)]
    public bool Append { get; init; }

    [Argument("Output files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Streams bytes from standard input to standard output and VFS-backed files.</summary>
public sealed class Tee : IShellTool
{
    private const int BufferSize = 64 * 1024;

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly bool _append;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Tee(
        IReadOnlyList<ResolvedPath> paths,
        bool append,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr)
    {
        _paths = paths;
        _append = append;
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
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<TeeArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"tee: {ex.Message}\n"), invocation, 1);
        }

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
                    continue;
                }

                var output = new OutputDestination(descriptor, path.Display);
                openedOutputs.Add(output);
                appendDescriptors?.Add(path.Lookup, descriptor);
                outputs.Add(output);
            }

            while (HasOpenOutput())
            {
                var read = await host.ReadBytesAsync(_stdIn, buffer, cancellationToken).ConfigureAwait(false);
                if (read.BytesRead > 0)
                {
                    var content = buffer.AsMemory(0, read.BytesRead);
                    foreach (var output in outputs)
                    {
                        var written = await WriteAsync(output.Descriptor, content, cancellationToken).ConfigureAwait(false);
                        if (written.Error is { } writeError)
                        {
                            await ReportErrorAsync(
                                    ShellToolErrors.FormatPathError("tee", output.DisplayPath, writeError), cancellationToken)
                                .ConfigureAwait(false);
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
