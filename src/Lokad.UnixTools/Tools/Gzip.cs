using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Parsed command-line arguments shared by the gzip executor and human recognizer.</summary>
public readonly record struct GzipArguments(
    bool Decompress,
    bool KeepOriginal,
    bool Stdout,
    CompressionLevel CompressionLevel,
    IReadOnlyList<string> Paths);

[Arguments("Compresses or decompresses files.", AllowSingleDashLongOptions = false)]
public partial record GzipArgs
{
    [Argument("Decompress.", Short = 'd', LongNames = new[] { "decompress", "uncompress" }, AllowRepeated = true)]
    public bool Decompress { get; init; }
    [Argument("Keep original files.", Short = 'k', Long = "keep", AllowRepeated = true)]
    public bool KeepOriginal { get; init; }
    [Argument("Write to stdout.", Short = 'c', LongNames = new[] { "stdout", "to-stdout" }, AllowRepeated = true)]
    public bool Stdout { get; init; }
    [Argument("Use fast compression.", ShortNames = new[] { '1', '2', '3', '4', '5' }, Long = "fast", AllowRepeated = true)]
    public bool Fast { get; init; }
    [Argument("Use optimal compression.", ShortNames = new[] { '6', '7', '8', '9' }, Long = "best", AllowRepeated = true)]
    public bool Best { get; init; }
    [Argument("Input files.", Name = "file")]
    public IReadOnlyList<string> Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the gzip/gunzip tools. </summary>
/// <remarks>
/// Supports compression (-1 to -9, --fast, --best), decompression (-d), keep (-k),
/// and stdout (-c) modes. 'gunzip' is an alias for 'gzip -d'.
/// </remarks>
public sealed class Gzip : IShellTool
{
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix =
        Utf8Text.Encode("gzip: ");
    private static readonly ReadOnlyMemory<byte> ErrorUnknownSuffix =
        Utf8Text.Encode(": unknown suffix -- ignored\n");
    private static readonly ReadOnlyMemory<byte> ErrorStdinRequiresC =
        Utf8Text.Encode("gzip: no input files; reading from stdin requires -c\n");
    private static readonly ReadOnlyMemory<byte> ErrorInvalidData =
        Utf8Text.Encode("gzip: invalid compressed data -- format violated\n");

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly bool _decompress;
    private readonly bool _keepOriginal;
    private readonly bool _stdout;
    private readonly CompressionLevel _level;

    private Gzip(
        IReadOnlyList<ResolvedPath> paths,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        bool decompress,
        bool keepOriginal,
        bool stdout,
        CompressionLevel level)
    {
        _paths = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _decompress = decompress;
        _keepOriginal = keepOriginal;
        _stdout = stdout;
        _level = level;
    }

    /// <summary>
    ///     If the provided command invocation is a 'gzip' or 'gunzip' call, parse and
    ///     return it, otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'gzip'/'gunzip' call but the arguments are invalid,
    ///     returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        var isGzip = IsGzipName(invocation.CommandName);
        var isGunzip = IsGunzipName(invocation.CommandName);
        if (!isGzip && !isGunzip)
            return null;

        if (!TryParseArguments(invocation, isGunzip, out var parsed, out var error))
            return new Error(error, invocation, 2);

        var paths = parsed.Paths
            .Select(path => PathResolution.ResolveReadArgument(path, invocation.CurrentDirectory))
            .ToArray();
        return new Gzip(
            paths,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            parsed.Decompress,
            parsed.KeepOriginal,
            parsed.Stdout,
            parsed.CompressionLevel);
    }

    /// <summary>Parses gzip or gunzip arguments without resolving their path operands.</summary>
    /// <param name="invocation">Invocation supplying arguments and their shared decoding budget.</param>
    /// <param name="decompressByDefault">Whether the command name was <c>gunzip</c>.</param>
    /// <param name="parsed">Parsed arguments when successful.</param>
    /// <param name="error">User-facing gzip error when parsing fails.</param>
    public static bool TryParseArguments(
        CommandInvocation invocation,
        bool decompressByDefault,
        out GzipArguments parsed,
        out ReadOnlyMemory<byte> error)
    {
        parsed = default;
        if (!TextToolIO.TryTokenizeFlags<GzipArgs>(invocation, "gzip", ignoreLongOptionValues: true, out var tokens, out error))
            return false;
        try
        {
            var level = CompressionLevel.Optimal;
            foreach (var token in tokens)
            {
                if (token is ShortArgSet flags)
                {
                    foreach (var option in flags.Options)
                    {
                        if (option is >= '1' and <= '5') level = CompressionLevel.Fastest;
                        else if (option is >= '6' and <= '9') level = CompressionLevel.Optimal;
                    }
                }
                else if (token is LongArg { Name: "fast" })
                    level = CompressionLevel.Fastest;
                else if (token is LongArg { Name: "best" })
                    level = CompressionLevel.Optimal;
            }
            var args = Parser.ParseTokenized<GzipArgs>(new TokenizedArguments(tokens));
            parsed = new GzipArguments(decompressByDefault || args.Decompress, args.KeepOriginal, args.Stdout, level, args.Paths);
            return true;
        }
        catch (ParseException ex)
        {
            error = Utf8Text.Encode($"gzip: {ex.Message}\n");
            return false;
        }
    }

    /// <summary> Executes the gzip/gunzip tool using the provided host. </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var outputOpen = true;
        var hadError = false;
        if (_paths.Count == 0)
        {
            if (!_stdout)
            {
                await diagnostics.WriteAsync(ErrorStdinRequiresC, cancellationToken).ConfigureAwait(false);
                return 1;
            }
            return await ProcessInputAsync(_stdIn, ReadOnlyMemory<byte>.Empty, null).ConfigureAwait(false);
        }

        foreach (var path in _paths)
        {
            if (!outputOpen || (_stdout && !diagnostics.CanWriteTo(_stdOut)))
                break;
            var pathStr = path.Absolute.Path;
            string? outputPath = null;
            if (!_stdout)
            {
                if (await PathResolution.CheckMutationParentAsync(host, path.Lookup, path.Absolute, cancellationToken).ConfigureAwait(false) is { } parentError)
                {
                    await ReportAsync(path.Display, parentError).ConfigureAwait(false);
                    continue;
                }
                if (_decompress && !pathStr.EndsWith(".gz", StringComparison.Ordinal))
                {
                    hadError = true;
                    await diagnostics.WriteAsync(FormatUnknownSuffixError(path.Display), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                outputPath = _decompress ? pathStr[..^3] : pathStr + ".gz";
            }

            var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } inputFd)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("gzip", path.Display, opened.Error),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var completed = false;
            int exitCode;
            try
            {
                ResolvedPath? destination = outputPath is { } output
                    ? new ResolvedPath(_decompress ? path.Display[..^3]
                        : ByteMemoryBuilder.CreateUnaccounted(0).Append(path.Display).Append(".gz"u8).ToMemory(), new ShellPath(output))
                    : null;
                exitCode = await ProcessInputAsync(inputFd, path.Display, destination).ConfigureAwait(false);
                completed = exitCode == 0 && outputOpen;
            }
            finally
            {
                var closeError = await host.CloseOwnedDescriptorAsync(inputFd, operationFailed: !completed).ConfigureAwait(false);
                if (closeError is { } error)
                {
                    completed = false;
                    await ReportAsync(path.Display, error).ConfigureAwait(false);
                }
            }
            hadError |= exitCode != 0;
            if (completed && !_keepOriginal && !_stdout)
            {
                var deleted = await host.DeleteFileAsync(path.Lookup.EntryPath, cancellationToken).ConfigureAwait(false);
                if (deleted is { } error)
                    await ReportAsync(path.Display, error).ConfigureAwait(false);
            }
        }
        return hadError || diagnostics.Result.IsError ? 1 : 0;

        async ValueTask ReportAsync(ReadOnlyMemory<byte> display, OperationError error)
        {
            hadError = true;
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("gzip", display, error),
                cancellationToken).ConfigureAwait(false);
        }

        async Task<int> ProcessInputAsync(FileDescriptor inputFd, ReadOnlyMemory<byte> inputDisplay, ResolvedPath? outputPath)
        {
            using var input = new HostDescriptorReadStream(host, inputFd, cancellationToken);
            try
            {
                using Stream? transformed = _decompress
                    ? new GZipStream(input, CompressionMode.Decompress, leaveOpen: true)
                    : outputPath is not null ? new CompressionReadStream(input, _level) : null;
                var source = transformed ?? input;
                if (outputPath is { } destination)
                {
                    var writeError = await host.WriteFileAsync(destination.Lookup, source, FileCreationMode.OpenOrCreate,
                        cancellationToken).ConfigureAwait(false);
                    input.ReadFailure.ThrowIfError();
                    if (writeError is { } error)
                    {
                        await ReportAsync(destination.Display, error).ConfigureAwait(false);
                        return 1;
                    }
                }
                else
                {
                    using var output = diagnostics.CreateOutputStream(_stdOut, cancellationToken);
                    if (_decompress)
                        await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    else
                    {
                        var compressed = new GZipStream(output, _level, leaveOpen: true);
                        var copied = false;
                        try
                        {
                            await source.CopyToAsync(compressed, cancellationToken).ConfigureAwait(false);
                            copied = true;
                        }
                        finally
                        {
                            await ResourceCleanup.DisposeAsync(compressed, operationFailed: !copied).ConfigureAwait(false);
                        }
                    }
                    input.ReadFailure.ThrowIfError();
                }
            }
            catch (ShellDescriptorReadException exception)
            {
                await ReportAsync(inputDisplay, exception.Error).ConfigureAwait(false);
                return 1;
            }
            catch (ShellDescriptorWriteException exception)
            {
                if (outputPath is null)
                {
                    outputOpen = false;
                    diagnostics.Observe(_stdOut, DescriptorWriteResult.Failure(exception.Error));
                }
                await ReportAsync(outputPath?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error).ConfigureAwait(false);
                return 1;
            }
            catch (ClosedPipeException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (outputPath is not null)
                {
                    await ReportAsync(outputPath.Value.Display, new OperationError("Output closed before the file was written\n"))
                        .ConfigureAwait(false);
                    return 1;
                }
                outputOpen = false;
                diagnostics.Observe(_stdOut, DescriptorWriteResult.Closed);
                if (input.ReadFailure.Error is { } error)
                    await ReportAsync(inputDisplay, error).ConfigureAwait(false);
                return hadError ? 1 : 0;
            }
            catch (InvalidDataException)
            {
                if (input.ReadFailure.Error is { } error)
                    await ReportAsync(inputDisplay, error).ConfigureAwait(false);
                else
                    await diagnostics.WriteAsync(ErrorInvalidData, cancellationToken).ConfigureAwait(false);
                return 1;
            }
            return 0;
        }
    }

    /// <summary>Adapts gzip's push compressor to the host's streaming file publication API.</summary>
    /// <remarks>The input is borrowed. Compression and reads advance on the same caller.</remarks>
    private sealed class CompressionReadStream : Stream
    {
        // Match the previous CopyToAsync read batches. Azure blob streams issue a range
        // request per async read, so smaller buffers multiply download requests.
        private const int InputBufferSize = 128 * 1024;
        private readonly Stream _input;
        private readonly byte[] _inputBuffer = new byte[InputBufferSize];
        private readonly MemoryStream _output = new(InputBufferSize);
        private readonly GZipStream _compressor;
        private int _readOffset;
        private bool _finished;
        private bool _disposed;

        public CompressionReadStream(Stream input, CompressionLevel level)
        {
            _input = input;
            _compressor = new GZipStream(_output, level, leaveOpen: true);
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return 0;

            while (_readOffset == _output.Length)
            {
                _output.SetLength(0);
                _output.Position = 0;
                _readOffset = 0;
                if (_finished)
                    return 0;

                // Drain each block before feeding another. Staging holds only one block's
                // output plus the compressor's bounded pending data, regardless of file size.
                // Do not flush between blocks: preserve compression and batch small writes.
                var count = await _input.ReadAsync(_inputBuffer, cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    _compressor.Dispose();
                    _finished = true;
                }
                else
                    _compressor.Write(_inputBuffer, 0, count);
            }

            var length = Math.Min(buffer.Length, (int)_output.Length - _readOffset);
            _output.GetBuffer().AsMemory(_readOffset, length).CopyTo(buffer);
            _readOffset += length;
            return length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                // On failure, discard pending output before finalizing the compressor in memory.
                _output.SetLength(0);
                _output.Position = 0;
                _compressor.Dispose();
                _output.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static bool IsGzipName(string name) =>
        name is "gzip" || name.EndsWith("/gzip");

    private static bool IsGunzipName(string name) =>
        name is "gunzip" || name.EndsWith("/gunzip");

    private static ReadOnlyMemory<byte> FormatUnknownSuffixError(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorNoSuchFilePrefix.Length + path.Length + ErrorUnknownSuffix.Length];
        var offset = 0;
        ErrorNoSuchFilePrefix.CopyTo(buffer.AsMemory(offset));
        offset += ErrorNoSuchFilePrefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        ErrorUnknownSuffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

}
