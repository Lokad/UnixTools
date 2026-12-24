using System;
using System.IO;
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
    private readonly record struct InputEncoding(Encoding Codec, bool DetectBom, bool ExplicitCodec)
    {
        internal static readonly InputEncoding Auto = new(Encoding.UTF8, true, false);
        internal static readonly InputEncoding Raw = new(Encoding.UTF8, false, false);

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
            encoding = new InputEncoding(codec, true, true);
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

    private enum SearchSource { StandardInput, Fifo, File }

    // For multiline searches the entire decoded stream is the subject. Otherwise
    // retain only the current record, using the existing LF batch path when possible.
    private sealed class SearchRecords : IDisposable
    {
        private readonly EncodingLineReader _input;
        private readonly CancellationToken _token;
        private readonly AsyncLineReader? _lines;
        private ReadOnlyMemory<byte>? _pending;
        private ByteMemoryBuilder? _binaryRecord;
        private readonly IMemoryBudget _memory;
        public long BytesSearched { get; private set; }

        internal SearchRecords(EncodingLineReader input, RgArgs args, SearchSource source,
            IMemoryBudget memory, CancellationToken token)
        {
            _memory = memory;
            _input = input;
            input.DetectBinary = !args.Text && !args.NullData;
            input.Source = source;
            _token = token;
            if (!args.NullData || args.Multiline)
                _lines = source == SearchSource.StandardInput
                    ? new AsyncLineReader(input.ReadLinesAsync, token, 1, memory)
                    : AsyncLineReader.CreateStreaming(input.ReadLinesAsync, token, LargeSearchBatchSize, memory);
        }

        public ValueTask<bool> ReachedEof() => _pending.HasValue
            ? ValueTask.FromResult(false) : _lines?.ReachedEof() ?? PeekNullRecordAsync();

        private async ValueTask<bool> PeekNullRecordAsync()
        {
            _pending ??= await _input.ReadNullRecordAsync(_token).ConfigureAwait(false);
            return !_pending.HasValue;
        }

        internal ReadOnlyMemory<byte> TakeTextBatch()
        {
            if (_lines == null || _pending.HasValue || _input.NulOffset.HasValue)
                return default;
            var bytes = _lines.TakeBufferedLines();
            BytesSearched += bytes.Length;
            return bytes;
        }

        public ReadOnlyMemory<byte> ReadRecord()
        {
            var raw = _pending ?? _lines?.ReadLine().Raw ?? throw new InvalidOperationException("No buffered record.");
            _pending = null;
            // ripgrep replaces NUL by LF in the streaming decoder. A regular
            // file can be searched directly, with NUL still part of the subject.
            if (_input.Streaming && _input.NulOffset.HasValue && raw.Span.IndexOf((byte)0) is var nul && nul >= 0)
            {
                if (nul + 1 < raw.Length)
                    _pending = raw[(nul + 1)..];
                _binaryRecord ??= new ByteMemoryBuilder(0, _memory);
                _binaryRecord.Truncate(0);
                raw = _binaryRecord.Append(raw[..nul]).Append((byte)'\n').ToMemory();
            }
            BytesSearched += raw.Length;
            return raw;
        }

        public async ValueTask<ReadOnlyMemory<byte>> ReadToEndAsync()
        {
            var lines = _lines ?? throw new InvalidOperationException("Expected multiline mode.");
            var content = await lines.ReadToEndAsync().ConfigureAwait(false);
            BytesSearched = content.Length;
            return content;
        }

        public void Dispose()
        {
            _binaryRecord?.Dispose();
            _lines?.Dispose();
        }
    }

    // A probe may return the same bytes several times. Charge only the prefix
    // actually consumed and keep the unread suffix on the original descriptor.
    private sealed class LimitedInput
    {
        private readonly Func<DescriptorReadRequest, CancellationToken, ValueTask<DescriptorReadBuffer>> _read;
        private readonly DescriptorReadBufferOwner _owner;
        private DescriptorReadBuffer _active;
        private ulong _remaining;

        internal LimitedInput(Func<DescriptorReadRequest, CancellationToken, ValueTask<DescriptorReadBuffer>> read,
            ulong limit, IMemoryBudget budget)
        {
            _read = read;
            _remaining = limit;
            _owner = new DescriptorReadBufferOwner(Commit, budget, null, length => _active.Retain(length));
        }

        internal async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_remaining == 0)
                return DescriptorReadBuffer.EndOfFile;

            var maximum = (int)Math.Min((ulong)request.MaximumBytes, _remaining);
            _active = await _read(maximum == request.MaximumBytes ? request
                : new DescriptorReadRequest(maximum, () => Math.Min(maximum, request.MinimumBytes)), token)
                .ConfigureAwait(false);
            var outcome = _active.Result;
            if (outcome.BytesRead == 0)
                return _active;
            if ((ulong)outcome.BytesRead == _remaining && !outcome.IsError)
                outcome = ByteReadResult.Success(outcome.BytesRead, true);
            return _owner.Borrow(_active.Content, outcome, canRetain: false);
        }

        private void Commit(int count)
        {
            using var borrow = _active;
            _active = default;
            borrow.Consume(count);
            _remaining -= (ulong)count;
        }
    }

    /// <summary>Decodes before framing, borrowing the source descriptor without closing it.</summary>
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
        private GzipReadStream? _gzip;
        private StreamDescriptorReader? _inflated;
        private Stream? _transcoder;
        private StreamDescriptorReader? _decoded;
        private ByteMemoryBuilder? _singleLine;
        private bool _initialized;
        private bool _nullEnd;
        private long _position;
        private int _probedAhead;
        internal SearchSource Source { private get; set; }
        internal bool Streaming => Source != SearchSource.File || _inflated != null || _encoding.ExplicitCodec || _decoded != null;
        internal bool DetectBinary { private get; set; }
        internal long? NulOffset { get; private set; }

        // A streamed search can publish complete lines from the initial
        // three-byte encoding probe before the next window reveals a NUL.
        internal bool InEncodingProbe(long consumed) => Streaming && consumed <= 3;

        internal bool IsBinaryAt(long consumed) =>
            NulOffset is { } nul && (nul < 3 || !InEncodingProbe(consumed));

        private void Probe(ReadOnlySpan<byte> bytes)
        {
            if (!DetectBinary || NulOffset.HasValue || bytes.Length <= _probedAhead)
                return;
            var nul = bytes[_probedAhead..].IndexOf((byte)0);
            if (nul >= 0)
                NulOffset = _position + _probedAhead + nul;
            _probedAhead = bytes.Length;
        }

        // A failed refill ends the searchable prefix, not the command. Callers must
        // report this separately from EOF, including after emitting retained matches.
        internal OperationError? ReadError { get; private set; }
        internal bool HadReadError => ReadError.HasValue;

        internal EncodingLineReader(InputEncoding encoding, IShellHost host, FileDescriptor descriptor, bool gzip, ulong? maxBytes, IMemoryBudget budget)
            : this(encoding, (request, token) => host.ReadAsync(descriptor, request, token),
                (limit, memory, token) => host.ReadLinesAsync(descriptor, limit, memory, token), gzip, maxBytes, budget)
        {
        }

        internal EncodingLineReader(InputEncoding encoding, ReadOnlyMemory<byte> content, bool gzip, IMemoryBudget budget)
            : this(encoding, new MemoryInput(content, budget), gzip, budget)
        {
        }

        private EncodingLineReader(InputEncoding encoding, MemoryInput descriptor, bool gzip, IMemoryBudget budget)
            : this(encoding, descriptor.ReadAsync,
                (limit, memory, token) => DescriptorReader.ReadLinesAsync(descriptor,
                    static (source, request, cancel) => source.ReadAsync(request, cancel), limit, memory, token), gzip, null, budget)
        {
        }

        private EncodingLineReader(InputEncoding encoding,
            Func<DescriptorReadRequest, CancellationToken, ValueTask<DescriptorReadBuffer>> read,
            Func<int, IMemoryBudget, CancellationToken, ValueTask<ReadResult>> readLines, bool gzip, ulong? maxBytes, IMemoryBudget budget)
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
                    _gzip = new GzipReadStream(_compressedSource);
                    _inflated = new StreamDescriptorReader(_gzip, DescriptorReader.BufferSize, budget);
                    _read = _inflated.ReadAsync;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            if (maxBytes is { } bytes)
                _read = new LimitedInput(_read, bytes, budget).ReadAsync;
            if (gzip || maxBytes != null)
                _readLines = (limit, memory, token) => DescriptorReader.ReadLinesAsync(_read,
                    static (source, request, cancel) => source(request, cancel), limit, memory, token);
        }

        // A reusable raw record includes its NUL when present. Consume only through
        // that byte so an early match leaves the next stdin record available.
        internal async ValueTask<ReadOnlyMemory<byte>?> ReadNullRecordAsync(CancellationToken token)
        {
            if (_nullEnd)
                return null;
            try
            {
                if (!_initialized && await InitializeAsync(token).ConfigureAwait(false) is { } failure)
                {
                    ReadError = failure;
                    return null;
                }
                _singleLine ??= new ByteMemoryBuilder(0, _memoryBudget);
                _singleLine.Truncate(0);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var request = DescriptorReadRequest.UpTo(DescriptorReader.BufferSize);
                    using var borrow = await ReadDecodedAsync(request, token).ConfigureAwait(false);
                    var end = borrow.Content.Span.IndexOf((byte)0);
                    var length = end < 0 ? borrow.Content.Length : end + 1;
                    _singleLine.Append(borrow.Content[..length]);
                    borrow.Consume(length);
                    // A terminal result describes the end of the entire borrow. A
                    // failed final window can still contain several complete records.
                    ReadError ??= borrow.Result.Error ?? _compressedSource?.ReadFailure.Error;
                    _nullEnd = length == borrow.Content.Length && (borrow.Result.ReachedEoF || HadReadError);
                    if (end >= 0 || _nullEnd)
                        break;
                }
                if (_singleLine.Length > 0)
                    return _singleLine.ToMemory();
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                SetFailure(exception, token);
            }
            return null;
        }

        // A regular file count needs neither line offsets nor a retained copy. Leave the
        // first binary window, transcoded input and long records to the normal framing path.
        internal async ValueTask<(int Matches, bool Complete)> CountFilePrefixAsync(
            ReadOnlyMemory<byte> literal, CancellationToken token)
        {
            var matches = 0;
            try
            {
                if (!_initialized && await InitializeAsync(token).ConfigureAwait(false) is { } failure)
                {
                    ReadError = failure;
                    return (0, true);
                }

                while (!Streaming && !NulOffset.HasValue)
                {
                    token.ThrowIfCancellationRequested();
                    using var borrow = await _read(DescriptorReadRequest.UpTo(DescriptorReader.BufferSize), token)
                        .ConfigureAwait(false);
                    // Like DescriptorReader.ReadLinesAsync, never publish a failed refill.
                    if (borrow.Result.Error is { } error)
                    {
                        ReadError = error;
                        return (matches, true);
                    }
                    var bytes = borrow.Content.Span;
                    if (bytes.IsEmpty)
                        return (matches, true);
                    var length = borrow.Result.ReachedEoF ? bytes.Length : bytes.LastIndexOf((byte)'\n') + 1;
                    if (length == 0)
                        break;

                    Probe(bytes[..length]);
                    if (NulOffset.HasValue)
                        break;
                    matches += CountMatchingLines(bytes[..length], literal.Span, token);
                    borrow.Consume(length);
                    _position += length;
                    _probedAhead = Math.Max(0, _probedAhead - length);
                    if (borrow.Result.ReachedEoF)
                        return (matches, true);
                }
                return (matches, false);
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                SetFailure(exception, token);
                return (matches, true);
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
                Probe(result.Content.Span);
                _position += result.Content.Length;
                _probedAhead = Math.Max(0, _probedAhead - result.Content.Length);
                // The inflater can finish without requesting another refill after
                // receiving bytes together with an error.
                ReadError = result.Error ?? _compressedSource?.ReadFailure.Error;
                return result.IsError ? ReadResult.EndOfFile : result;
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                SetFailure(exception, cancellationToken);
                return ReadResult.EndOfFile;
            }

            async ValueTask<ReadResult> ReadCoreAsync(int limit, CancellationToken cancellationToken)
            {
                if (!_initialized && await InitializeAsync(cancellationToken).ConfigureAwait(false) is { } failure)
                    return ReadResult.Failure(failure);
                if (limit == 1)
                {
                    _singleLine ??= new ByteMemoryBuilder(0, _memoryBudget);
                    return await DescriptorReader.ReadReusableLineAsync(this,
                        static (source, request, token) => source.ReadAndProbeAsync(request, token),
                        _singleLine, cancellationToken).ConfigureAwait(false);
                }
                if (_decoded is { } decoded)
                    return await DescriptorReader.ReadLinesAsync(decoded,
                        static (reader, request, token) => reader.ReadAsync(request, token), limit, destinationBudget, cancellationToken)
                        .ConfigureAwait(false);

                return await _readLines(limit, destinationBudget, cancellationToken).ConfigureAwait(false);
            }
        }

        private bool IsReadFailure(Exception error) =>
            error is IOException || error is InvalidDataException && _gzip != null;

        private void SetFailure(Exception error, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadError = _compressedSource?.ReadFailure.Error ?? (error is InvalidDataException
                ? new OperationError("invalid gzip data\n") : OperationError.FromException(error));
        }

        // The stdin reader consumes only one line, but binary detection can
        // inspect the entire borrowed window without advancing the descriptor.
        private async ValueTask<DescriptorReadBuffer> ReadAndProbeAsync(DescriptorReadRequest request, CancellationToken token)
        {
            var borrow = await ReadDecodedAsync(request, token).ConfigureAwait(false);
            Probe(borrow.Content.Span);
            return borrow;
        }

        private ValueTask<DescriptorReadBuffer> ReadDecodedAsync(DescriptorReadRequest request, CancellationToken token) =>
            _decoded is { } decoded ? decoded.ReadAsync(request, token) : _read(request, token);

        private async ValueTask<OperationError?> InitializeAsync(CancellationToken cancellationToken)
        {
            var codec = _encoding.Codec;
            // Inspect the borrowed file window, including any unterminated
            // suffix outside the first LF batch. Only a BOM is consumed.
            var probeFile = DetectBinary && !Streaming && codec.CodePage == Encoding.UTF8.CodePage;
            if (_encoding.DetectBom || probeFile)
            {
                // UTF-32 is an explicitly selected extension; auto retains rg's UTF-8/16 detection.
                var utf32 = codec.CodePage is 12000 or 12001;
                var minimum = 1;
                while (true)
                {
                    using var prefix = await _read(new DescriptorReadRequest(minimum,
                            probeFile ? DescriptorReader.BufferSize : utf32 ? 4 : 3), cancellationToken)
                        .ConfigureAwait(false);
                    if (prefix.Result.Error is { } error)
                        return error;
                    var bytes = prefix.Content.Span;
                    if (!_encoding.DetectBom)
                    {
                        Probe(bytes);
                        break;
                    }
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
                    if (probeFile && codec.CodePage == Encoding.UTF8.CodePage)
                        Probe(bytes[bomLength..]);
                    prefix.Consume(bomLength);
                    break;
                }
            }
            // Auto passes malformed UTF-8 through. An explicit codec replaces
            // malformed sequences, including a code point cut by --max-bytes.
            if (_encoding.ExplicitCodec || codec.CodePage != Encoding.UTF8.CodePage)
            {
                _scratchMemory = _memoryBudget.Reserve(ScratchBudgetBytes);
                codec = (Encoding)codec.Clone();
                codec.DecoderFallback = new DecoderReplacementFallback("\uFFFD");
                var source = new HostDescriptorReadStream(ReadBytesAsync, cancellationToken);
                _transcoder = Encoding.CreateTranscodingStream(source, codec, Encoding.UTF8, leaveOpen: false);
                _decoded = new StreamDescriptorReader(_transcoder, DescriptorReader.BufferSize, _memoryBudget);
            }
            _initialized = true;
            return null;

            ValueTask<ByteReadResult> ReadBytesAsync(Memory<byte> bytes, CancellationToken token) =>
                DescriptorReader.CopyAsync(this,
                    static (reader, request, cancel) => reader._read(request, cancel), bytes, token);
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
