using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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

[Arguments("Identifies file content in the virtual filesystem.")]
public partial record FileInspectionArgs
{
    [Argument("Files to inspect.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Identifies common text, archive, image, document, and table formats.</summary>
public sealed class FileInspection : IShellTool
{
    private const int SampleSize = 8192;

    private static readonly byte[] Utf16LittleEndianBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BigEndianBom = [0xFE, 0xFF];
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private readonly UnixToolOptions _options;

    private FileInspection(
        IReadOnlyList<ResolvedPath> paths,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        UnixToolOptions options)
    {
        _options = options;
        _paths = paths;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (invocation.CommandName is not ("file" or "/usr/bin/file"))
        {
            return null;
        }

        FileInspectionArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<FileInspectionArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"file: {ex.Message}\n"), invocation, 1);
        }

        if (args.Files.Length == 0)
            return new Error(Utf8Text.Encode("file: missing operand\n"), invocation, 1);

        var paths = new List<ResolvedPath>(args.Files.Length);
        try
        {
            foreach (var file in args.Files)
                paths.Add(PathResolution.ResolveReadArgument(file.Raw, invocation.CurrentDirectory));
        }
        catch (ShellPathException ex)
        {
            return new Error(Utf8Text.Encode($"file: {ex.Message}\n"), invocation, 1);
        }

        return new FileInspection(paths, invocation.StdOut, invocation.StdErr, options);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var hadError = false;
        var diagnosticOutput = DescriptorWriteResult.Open;
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        // An extra byte distinguishes a complete unknown-size file from a truncated sample.
        var sample = ArrayPool<byte>.Shared.Rent(SampleSize + 1);
        try
        {
            var paths = new PathLookupBatch<FilePathLookup>();
            foreach (var path in _paths)
                paths.Add(path.Lookup);
            var infos = await host.ResolvePathsAsync(
                paths.Paths,
                FilePathInfoRequest.KindOnly, FileSnapshotRequest.Capture, cancellationToken)
                .ConfigureAwait(false);
            for (var index = 0; index < _paths.Count; index++)
            {
                if (!output.IsOpen || _stdErr == _stdOut && !diagnosticOutput.CanAcceptMore)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                var path = _paths[index];
                var info = infos[paths[path.Lookup]];
                if (info.Error is { } error)
                {
                    await ReportErrorAsync(path.Display, error).ConfigureAwait(false);
                    continue;
                }
                if (info.Info.Kind is not (FilePathKind.Missing or FilePathKind.File))
                {
                    var kindDescription = UnixMetadataFormatting.DescribeKind(info.Info.Kind);
                    if (!await WriteDescriptionAsync(path, kindDescription).ConfigureAwait(false))
                        return GetExitCode();
                    continue;
                }

                if (info.Info.Kind == FilePathKind.Missing)
                {
                    await ReportErrorAsync(path.Display, null).ConfigureAwait(false);
                    continue;
                }

                var opened = await host.OpenFileAsync(path.Lookup, info.File, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } descriptor)
                {
                    await ReportErrorAsync(path.Display, opened.Error).ConfigureAwait(false);
                    continue;
                }

                ByteReadResult sampled;
                var readFailed = false;
                OperationError? closeError = null;
                try
                {
                    sampled = await ReadSampleAsync(descriptor, opened.ReadSize).ConfigureAwait(false);
                    readFailed = sampled.IsError;
                }
                catch
                {
                    readFailed = true;
                    throw;
                }
                finally
                {
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor,
                        operationFailed: readFailed).ConfigureAwait(false);
                }

                if (closeError is { } closeFailure)
                {
                    await ReportErrorAsync(path.Display, closeFailure).ConfigureAwait(false);
                    continue;
                }

                if (sampled.Error is { } readError)
                {
                    await ReportErrorAsync(path.Display, readError).ConfigureAwait(false);
                    continue;
                }

                var length = sampled.BytesRead;
                var complete = (sampled.ReachedEoF || opened.ReadSize <= length) && length <= SampleSize;

                var description = Identify(path.Absolute.FileName, sample.AsSpan(0, Math.Min(length, SampleSize)), complete);
                if (!await WriteDescriptionAsync(path, description).ConfigureAwait(false))
                    return GetExitCode();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(sample);
        }

        if (_stdErr != _stdOut || diagnosticOutput.CanAcceptMore)
            await output.FlushAsync().ConfigureAwait(false);
        return GetExitCode();

        int GetExitCode() => hadError || output.Result.IsError ? 1 : 0;

        async ValueTask<ByteReadResult> ReadSampleAsync(FileDescriptor descriptor, long? size)
        {
            if (size == 0)
                return ByteReadResult.EndOfFile;
            var limit = size == null ? SampleSize + 1 : SampleSize;
            using var read = await host.ReadAsync(descriptor, new DescriptorReadRequest(limit, limit), cancellationToken)
                .ConfigureAwait(false);
            read.Content.CopyTo(sample);
            read.Consume(read.Content.Length);
            return read.Result;
        }

        async ValueTask<bool> WriteDescriptionAsync(
            ResolvedPath path,
            string description)
        {
            await output.WriteAsync(path.Display).ConfigureAwait(false);
            await output.WriteByteAsync((byte)':').ConfigureAwait(false);
            await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
            await output.WriteAsync(Utf8Text.Encode(description)).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.FlushIfFullAsync().ConfigureAwait(false);
            return output.IsOpen;
        }

        async ValueTask ReportErrorAsync(
            ReadOnlyMemory<byte> displayPath,
            OperationError? error)
        {
            hadError = true;
            if (!diagnosticOutput.CanAcceptMore)
                return;
            if (_stdErr == _stdOut)
            {
                // Publish earlier descriptions before their following diagnostic.
                await output.FlushAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    return;
            }
            diagnosticOutput = await host.WriteAsync(_stdErr,
                ShellToolErrors.FormatPathError("file", displayPath, error), cancellationToken).ConfigureAwait(false);
        }

        string Identify(string fileName, ReadOnlySpan<byte> bytes, bool complete)
        {
            if (bytes.IsEmpty)
                return "empty";
            var signatureKind = FileContentDetector.Detect(bytes);
            if (signatureKind != FileContentKind.Unknown)
            {
                return signatureKind switch
                {
                    FileContentKind.Png => "PNG image data",
                    FileContentKind.Jpeg => "JPEG image data",
                    FileContentKind.Gif => "GIF image data",
                    FileContentKind.WebP => "Web/P image data",
                    FileContentKind.Pdf => "PDF document",
                    FileContentKind.Gzip => "gzip compressed data",
                    FileContentKind.Bzip2 => "bzip2 compressed data",
                    FileContentKind.Xz => "XZ compressed data",
                    FileContentKind.Zip => DescribeZip(fileName),
                    FileContentKind.Parquet => "Apache Parquet data",
                    FileContentKind.OleCompoundDocument => "Composite Document File V2 document",
                    FileContentKind.Sqlite => "SQLite 3.x database",
                    _ => throw new InvalidOperationException("Unknown file signature kind.")
                };
            }
            if (bytes.StartsWith(Utf16LittleEndianBom))
                return "Unicode text, UTF-16, little-endian text";
            if (bytes.StartsWith(Utf16BigEndianBom))
                return "Unicode text, UTF-16, big-endian text";

            var hasUtf8Bom = bytes.StartsWith(Utf8Bom);
            var content = hasUtf8Bom ? bytes[3..] : bytes;
            var isAscii = true;
            foreach (var value in content)
            {
                if (value == 0 || value is < 8 or (>= 14 and < 32))
                    return _options.DescribeBinaryFile(fileName);
                if (value >= 128)
                    isAscii = false;
            }

            if (!isAscii && !IsValidUtf8(content, complete))
                return _options.DescribeBinaryFile(fileName);

            var textKind = IdentifyText(fileName);
            if (textKind != null)
                return textKind;

            return isAscii && !hasUtf8Bom ? "ASCII text" : "Unicode text, UTF-8 text";

            static string DescribeZip(string name)
            {
                if (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                    return "Zip archive data, Microsoft Excel .xlsx extension";
                if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                    return "Zip archive data, Microsoft Word .docx extension";
                if (name.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                    return "Zip archive data, Microsoft PowerPoint .pptx extension";
                return "Zip archive data";
            }

            static string? IdentifyText(string name)
            {
                if (name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                    return "CSV text";
                if (name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase))
                    return "TSV text";
                if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    return "JSON text data";
                if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    return "XML document text";
                if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                {
                    return "HTML document text";
                }

                return null;
            }

            static bool IsValidUtf8(ReadOnlySpan<byte> content, bool hasCompleteSample)
            {
                while (!content.IsEmpty)
                {
                    var status = Rune.DecodeFromUtf8(content, out _, out var consumed);
                    if (status == OperationStatus.Done)
                    {
                        content = content[consumed..];
                        continue;
                    }

                    return status == OperationStatus.NeedMoreData && !hasCompleteSample;
                }

                return true;
            }
        }
    }
}
