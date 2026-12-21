using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private readonly record struct InputEncoding(Encoding Codec, bool DetectBom)
    {
        internal static readonly InputEncoding Auto = new(Encoding.UTF8, true);
        internal static readonly InputEncoding Raw = new(Encoding.UTF8, false);

        internal static bool TryParse(string name, out InputEncoding encoding)
        {
            encoding = Auto;
            if (name == "auto")
                return true;
            if (name == "none")
            {
                encoding = Raw;
                return true;
            }
            if (!TextEncodingCatalog.TryGetEncoding(name, out var codec))
                return false;
            encoding = new InputEncoding(codec, true);
            return true;
        }
    }

    /// <summary>Provides a cursor over an immutable, already admitted read-ahead buffer.</summary>
    private sealed class MemoryInput
    {
        private readonly DescriptorReadBufferOwner _owner;
        private ReadOnlyMemory<byte> _remaining;

        public MemoryInput(ReadOnlyMemory<byte> content, IMemoryBudget budget)
        {
            _remaining = content;
            _owner = new DescriptorReadBufferOwner(count => _remaining = _remaining[count..], budget);
        }

        public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_remaining.IsEmpty)
                return ValueTask.FromResult(DescriptorReadBuffer.EndOfFile);
            var count = Math.Min(request.MaximumBytes, _remaining.Length);
            return ValueTask.FromResult(_owner.Borrow(_remaining[..count],
                ByteReadResult.Success(count, count == _remaining.Length), canRetain: true));
        }
    }

    /// <summary>Decodes before LF framing, borrowing the source descriptor without closing it.</summary>
    private sealed class EncodingLineReader : IDisposable
    {
        // Admit decoder/encoder workspace only when transcoding is needed. Framing
        // buffers and returned batches reserve their own capacity separately.
        private const int ScratchBudgetBytes = 1024 * 1024;
        // Reserve the inflater's fixed window and input buffers separately from decoded lines.
        private const int GzipScratchBudgetBytes = 128 * 1024;
        private readonly InputEncoding _encoding;
        private readonly Func<DescriptorReadRequest, CancellationToken, ValueTask<DescriptorReadBuffer>> _read;
        private readonly Func<int, IMemoryBudget, CancellationToken, ValueTask<ReadResult>> _readLines;
        private readonly IMemoryBudget _memoryBudget;
        private IMemoryReservation? _scratchMemory;
        private IMemoryReservation? _gzipMemory;
        private HostDescriptorReadStream? _compressedSource;
        private GZipStream? _gzip;
        private StreamDescriptorReader? _inflated;
        private Stream? _transcoder;
        private StreamDescriptorReader? _decoded;
        private ByteMemoryBuilder? _singleLine;
        private bool _initialized;

        // A failed refill ends the searchable prefix, not the command. Callers must
        // report this separately from EOF, including after emitting retained matches.
        internal OperationError? ReadError { get; private set; }
        internal bool HadReadError => ReadError.HasValue;

        internal EncodingLineReader(InputEncoding encoding, IShellHost host, FileDescriptor descriptor, bool gzip, IMemoryBudget budget)
            : this(encoding, (request, token) => host.ReadAsync(descriptor, request, token),
                (limit, memory, token) => host.ReadLinesAsync(descriptor, limit, memory, token), gzip, budget)
        {
        }

        internal EncodingLineReader(InputEncoding encoding, ReadOnlyMemory<byte> content, bool gzip, IMemoryBudget budget)
            : this(encoding, new MemoryInput(content, budget), gzip, budget)
        {
        }

        private EncodingLineReader(InputEncoding encoding, MemoryInput descriptor, bool gzip, IMemoryBudget budget)
            : this(encoding, descriptor.ReadAsync,
                (limit, memory, token) => DescriptorReader.ReadLinesAsync(descriptor,
                    static (source, request, cancel) => source.ReadAsync(request, cancel), limit, memory, token), gzip, budget)
        {
        }

        private EncodingLineReader(InputEncoding encoding,
            Func<DescriptorReadRequest, CancellationToken, ValueTask<DescriptorReadBuffer>> read,
            Func<int, IMemoryBudget, CancellationToken, ValueTask<ReadResult>> readLines, bool gzip, IMemoryBudget budget)
        {
            _encoding = encoding;
            _read = read;
            _readLines = readLines;
            _memoryBudget = budget;
            if (gzip)
            {
                try
                {
                    _gzipMemory = budget.Reserve(GzipScratchBudgetBytes);
                    _compressedSource = new HostDescriptorReadStream(
                        (bytes, token) => DescriptorReader.CopyAsync(read,
                            static (source, request, cancel) => source(request, cancel), bytes, token), CancellationToken.None);
                    // TODO: GZipStream accepts truncated input as EOF. Detect it without
                    // changing process-wide validation settings.
                    _gzip = new GZipStream(_compressedSource, CompressionMode.Decompress, leaveOpen: true);
                    _inflated = new StreamDescriptorReader(_gzip, DescriptorReader.BufferSize, budget);
                    _read = _inflated.ReadAsync;
                    _readLines = (limit, memory, token) => DescriptorReader.ReadLinesAsync(_inflated,
                        static (source, request, cancel) => source.ReadAsync(request, cancel), limit, memory, token);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
        }

        internal async ValueTask<ReadResult> ReadLinesAsync(int limit, IMemoryBudget destinationBudget, CancellationToken cancellationToken)
        {
            if (HadReadError)
                return ReadResult.EndOfFile;
            try
            {
                var result = await ReadCoreAsync(limit, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!result.IsError)
                {
                    // An input may return its final bytes together with an error. The inflater
                    // can finish without requesting another refill, so retain that error here.
                    ReadError = _compressedSource?.ReadFailure.Error;
                    return result;
                }
                ReadError = result.Error;
            }
            catch (InvalidDataException) when (_gzip != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadError = _compressedSource?.ReadFailure.Error ?? new OperationError("invalid gzip data\n");
            }
            catch (IOException exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadError = OperationError.FromException(exception);
            }
            return ReadResult.EndOfFile;

            async ValueTask<ReadResult> ReadCoreAsync(int limit, CancellationToken cancellationToken)
            {
                if (!_initialized)
                {
                    var codec = _encoding.Codec;
                    if (_encoding.DetectBom)
                    {
                        // UTF-32 is an explicitly selected extension; auto retains rg's UTF-8/16 detection.
                        var utf32 = codec.CodePage is 12000 or 12001;
                        var minimum = 1;
                        while (true)
                        {
                            using var prefix = await _read(new DescriptorReadRequest(minimum, utf32 ? 4 : 3), cancellationToken)
                                .ConfigureAwait(false);
                            if (prefix.Result.Error is { } error)
                                return ReadResult.Failure(error);
                            var bytes = prefix.Content.Span;
                            // Request another byte only while the available prefix can still be a BOM.
                            var required = bytes.Length switch
                            {
                                0 => 1,
                                1 when bytes[0] is 0xef or 0xff or 0xfe || (utf32 && bytes[0] == 0) => 2,
                                2 when bytes is [0xef, 0xbb] => 3,
                                2 when utf32 && (bytes is [0xff, 0xfe] or [0, 0]) => 3,
                                3 when utf32 && (bytes is [0xff, 0xfe, 0] or [0, 0, 0xfe]) => 4,
                                _ => 0
                            };
                            if (bytes.Length < required && !prefix.Result.ReachedEoF)
                            {
                                minimum = required;
                                continue;
                            }
                            var bomLength = 0;
                            if (utf32 && TextEncodingCatalog.TryReadUnicodeBom(bytes, utf32: true,
                                    out var utf32Codec, out bomLength))
                                codec = utf32Codec;
                            else if (bytes.StartsWith("\uFEFF"u8))
                            {
                                codec = Encoding.UTF8;
                                bomLength = 3;
                            }
                            else if (TextEncodingCatalog.TryReadUnicodeBom(bytes, utf32: false,
                                         out var utf16Codec, out bomLength))
                            {
                                codec = utf16Codec;
                            }
                            prefix.Consume(bomLength);
                            break;
                        }
                    }
                    // Native rg passes UTF-8 through, including malformed bytes. Other
                    // encodings replace malformed sequences rather than throwing codec errors.
                    if (codec.CodePage != Encoding.UTF8.CodePage)
                    {
                        _scratchMemory = _memoryBudget.Reserve(ScratchBudgetBytes);
                        codec = (Encoding)codec.Clone();
                        codec.DecoderFallback = new DecoderReplacementFallback("\uFFFD");
                        var source = new HostDescriptorReadStream(ReadBytesAsync, cancellationToken);
                        _transcoder = Encoding.CreateTranscodingStream(source, codec, Encoding.UTF8, leaveOpen: false);
                        _decoded = new StreamDescriptorReader(_transcoder, DescriptorReader.BufferSize, _memoryBudget);
                    }
                    _initialized = true;
                }
                if (limit == 1)
                {
                    _singleLine ??= new ByteMemoryBuilder(0, _memoryBudget);
                    return await DescriptorReader.ReadReusableLineAsync(this,
                        static (source, request, token) => source._decoded is { } decoded
                            ? decoded.ReadAsync(request, token) : source._read(request, token),
                        _singleLine, cancellationToken).ConfigureAwait(false);
                }
                if (_decoded is { } decoded)
                    return await DescriptorReader.ReadLinesAsync(decoded,
                        static (reader, request, token) => reader.ReadAsync(request, token), limit, destinationBudget, cancellationToken)
                        .ConfigureAwait(false);

                return await _readLines(limit, destinationBudget, cancellationToken).ConfigureAwait(false);

                ValueTask<ByteReadResult> ReadBytesAsync(Memory<byte> bytes, CancellationToken token) =>
                    DescriptorReader.CopyAsync(this,
                        static (reader, request, cancel) => reader._read(request, cancel), bytes, token);
            }
        }

        public void Dispose()
        {
            try
            {
                _singleLine?.Dispose();
                _decoded?.Dispose();
                _transcoder?.Dispose();
            }
            finally
            {
                try
                {
                    _inflated?.Dispose();
                    _gzip?.Dispose();
                    _compressedSource?.Dispose();
                }
                finally
                {
                    _gzipMemory?.Dispose();
                    _scratchMemory?.Dispose();
                }
            }
        }
    }
}
