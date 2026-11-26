using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Writes diagnostics until their descriptor stops, including writes through stdout aliases.</summary>
internal sealed class ShellDiagnosticWriter(IShellHost host, FileDescriptor descriptor)
{
    public DescriptorWriteResult Result { get; private set; } = DescriptorWriteResult.Open;

    public bool CanWriteTo(FileDescriptor output) => output != descriptor || Result.CanAcceptMore;

    public void Observe(FileDescriptor output, DescriptorWriteResult result)
    {
        if (output == descriptor && Result.CanAcceptMore)
            Result = result;
    }

    public async ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Result.CanAcceptMore)
            Result = await host.WriteAsync(descriptor, message, cancellationToken).ConfigureAwait(false);
        return Result;
    }

    public ValueTask<DescriptorWriteResult> WriteAsync(string message, CancellationToken cancellationToken) =>
        WriteAsync(Utf8Text.Encode(message), cancellationToken);

    /// <summary>Shares terminal outcomes between streamed output and diagnostics on the same handle.</summary>
    public Stream CreateOutputStream(FileDescriptor output, CancellationToken cancellationToken) =>
        ShellHostIOExtensions.CreateDescriptorWriteStream(output, async (content, token) =>
        {
            if (!CanWriteTo(output))
                return Result;
            var result = await host.WriteAsync(output, content, token).ConfigureAwait(false);
            Observe(output, result);
            return result;
        }, cancellationToken);

    public async ValueTask ReportOutputFailureAsync(
        string commandName, FileDescriptor output, DescriptorWriteResult result, CancellationToken cancellationToken)
    {
        Observe(output, result);
        if (result.Error is { } error)
            await WriteAsync(ShellToolErrors.FormatReadError(commandName, ReadOnlyMemory<byte>.Empty, error),
                cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes earlier buffered stdout before a merged diagnostic and shares terminal state.</summary>
    public async ValueTask<DescriptorWriteResult> WriteAsync(
        ReadOnlyMemory<byte> message, ShellOutputBuffer output, CancellationToken cancellationToken)
    {
        if (descriptor == output.Descriptor)
        {
            output.ObserveResult(Result);
            await output.FlushAsync().ConfigureAwait(false);
            Observe(output.Descriptor, output.Result);
        }
        var result = await WriteAsync(message, cancellationToken).ConfigureAwait(false);
        if (descriptor == output.Descriptor)
            output.ObserveResult(result);
        return result;
    }
}
