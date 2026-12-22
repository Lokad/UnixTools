using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // -a retains raw output; explicit binary files and --binary use match summaries.
    private bool SearchAsBinary(ShellPath path) =>
        _binaryMode != RgBinaryMode.Text && HasBinaryExtension(path.Path);

    private bool SkipBinary(InputName input, long? nulOffset) =>
        input.FromDirectory && _binaryMode == RgBinaryMode.Automatic && nulOffset.HasValue;

    private bool ShouldDecompress(string path) =>
        _args.SearchZip && path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    // Classify the decompressed filename, retaining the binary policy for e.g. image.png.gz.
    private bool HasBinaryExtension(string path) =>
        _options.IsSearchBinary(ShouldDecompress(path) ? path.AsSpan(..^3) : path);

    private static readonly ReadOnlyMemory<byte> JsonBinaryPrefix = "{\"type\":\"binary_match\",\"path\":\""u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonNulOffsetPrefix = "\",\"nul_offset\":"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonNull = "null"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonEnd = "}\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> BinaryPathSeparator = ": "u8.ToArray();
    private static readonly ReadOnlyMemory<byte> BinaryMatch = "binary file matches"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> BinaryOffsetPrefix = " (found \"\\0\" byte around offset "u8.ToArray();

    private async ValueTask<DescriptorWriteResult> WriteBinaryMatchAsync(
        IShellHost host, InputName path, long? nulOffset, bool separate, SearchBudget budget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var outputMemory = budget.BeginTemporaryAllocation();

        var output = budget.GetOutput(host, _stdOut, cancellationToken);
        if (_args.FlatJson)
        {
            await output.WriteAsync(JsonBinaryPrefix).ConfigureAwait(false);
            await output.WriteJsonStringContentAsync(path.Display).ConfigureAwait(false);
            await output.WriteAsync(JsonNulOffsetPrefix).ConfigureAwait(false);
            await output.WriteAsync(nulOffset is { } jsonOffset ? NumberFormatting.FormatNumber(jsonOffset) : JsonNull)
                .ConfigureAwait(false);
            await output.WriteAsync(JsonEnd).ConfigureAwait(false);
        }
        else
        {
            if (separate && _separators.Group is { } group)
            {
                await output.WriteAsync(group).ConfigureAwait(false);
                await output.WriteAsync(RecordEnd).ConfigureAwait(false);
            }
            // Binary summaries are diagnostics, not NUL-delimited filename records.
            if (path.ShowPrefix)
            {
                await WritePathAsync(output, path.Display).ConfigureAwait(false);
                await output.WriteAsync(BinaryPathSeparator).ConfigureAwait(false);
            }
            await output.WriteAsync(BinaryMatch).ConfigureAwait(false);
            if (nulOffset is { } offset)
            {
                await output.WriteAsync(BinaryOffsetPrefix).ConfigureAwait(false);
                await output.WriteAsync(NumberFormatting.FormatNumber(offset)).ConfigureAwait(false);
                await output.WriteByteAsync((byte)')').ConfigureAwait(false);
            }
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result;
    }
}
