using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Controls whether an input-opening failure is written to standard error.</summary>
[Flags]
internal enum TextInputErrorMode
{
    Report = 0,
    // diff -N accepts one confirmed absent path in a pair of operands.
    EmptyMissing = 1,
    Suppress = 2,
    // A directory occupies an input position and fails on the first read.
    DeferDirectory = 4
}

/// <summary>Retains a provider failure and the input it concerns.</summary>
internal readonly record struct TextInputFailure(TextInput Input, OperationError Error);

/// <summary>A resolved file or standard-input operand.</summary>
internal readonly record struct TextInputOperand(ResolvedPath? Path)
{
    // Only comparisons pre-inspect both sides. Keep the full metadata and
    // snapshot result out of every other command's operand array.
    private sealed record Capture(FilePathResolutionResult Result);
    private readonly Capture? _capture;
    internal FilePathResolutionResult? Resolution => _capture?.Result;

    internal TextInputOperand(ResolvedPath path, FilePathResolutionResult resolution) : this(path) =>
        _capture = new Capture(resolution);

    public static TextInputOperand StandardInput { get; } = default;

    /// <summary>Resolve an explicit read operand where a lone dash borrows stdin.</summary>
    internal static bool TryResolve(string name, ShellPath directory, out TextInputOperand operand)
    {
        operand = StandardInput;
        if (name == "-")
            return true;
        if (!PathResolution.TryResolveReadArgument(name, directory, out var path))
            return false;
        operand = new TextInputOperand(path);
        return true;
    }

    public bool IsStandardInput => Path == null;
}

/// <summary>An opened byte-oriented input.</summary>
internal sealed class TextInput : IDisposable
{
    private readonly IShellHost _host;
    private readonly Action<long> _reserveRecordMemory;
    private readonly byte _terminator;
    private readonly bool _keepBorrow;
    private readonly CancellationToken _cancellationToken;
    private DelimitedRecordReader? _recordReader;
    private DescriptorReadBuffer? _prefix;

    public TextInput(
        FileDescriptor descriptor,
        ReadOnlyMemory<byte> displayName,
        bool ownsDescriptor,
        IShellHost host,
        Action<long> reserveRecordMemory,
        byte terminator,
        bool keepBorrow,
        CancellationToken cancellationToken)
    {
        Descriptor = descriptor;
        DisplayName = displayName;
        OwnsDescriptor = ownsDescriptor;
        _host = host;
        _reserveRecordMemory = reserveRecordMemory;
        _terminator = terminator;
        _keepBorrow = keepBorrow;
        _cancellationToken = cancellationToken;
    }

    public FileDescriptor Descriptor { get; }

    public ReadOnlyMemory<byte> DisplayName { get; }

    public bool OwnsDescriptor { get; }

    /// <summary>Size supplied by the open, if known without additional I/O.</summary>
    public long? ReadSize { get; init; }

    /// <summary>Modification time from the resolution that captured this input, when requested and available.</summary>
    public DateTimeOffset? ModifiedAt { get; init; }
    public bool IsAbsent { get; init; }

    internal OperationError InitialReadError
    {
        init => _prefix = DescriptorReadBuffer.Failure(ByteReadResult.Failure(0, value, reachedEoF: false));
    }

    /// <summary>The record reader's failure, or default if none; raw reads return their own outcome.</summary>
    public ByteReadResult RecordReadFailure => _recordReader?.ReadFailure
        ?? (_prefix is { Result.IsError: true } prefix ? prefix.Result : default);

    /// <summary>Probe the first block once. The next record or raw read takes ownership of that same block.</summary>
    public async ValueTask<bool> StartsWithBinaryDataAsync()
    {
        _prefix ??= await _host.ReadAsync(Descriptor, DescriptorReadRequest.UpTo(DelimitedRecordReader.RawReadBufferSize),
            _cancellationToken).ConfigureAwait(false);
        var bytes = _prefix.Value.Content;
        return bytes.Span[..Math.Min(bytes.Length, 4096)].Contains((byte)0);
    }

    public ValueTask<DelimitedRecord?> ReadRecordAsync() =>
        GetRecordReader(DelimitedRecordStorage.Retained).ReadNextAsync();

    /// <summary>Borrow the input's reader. Select the same storage for every use of a shared input.</summary>
    internal DelimitedRecordReader GetRecordReader(DelimitedRecordStorage storage)
    {
        _recordReader ??= new DelimitedRecordReader(
            _host,
            Descriptor,
            _terminator,
            storage,
            _reserveRecordMemory,
            _keepBorrow,
            _cancellationToken) { InitialBorrow = _prefix };
        _prefix = null;
        return _recordReader;
    }

    public ValueTask<ByteReadResult> ReadBytesAsync(Memory<byte> buffer)
    {
        if (_prefix is { } prefix)
        {
            _prefix = null;
            using (prefix)
            {
                var count = Math.Min(prefix.Content.Length, buffer.Length);
                prefix.Content[..count].CopyTo(buffer);
                prefix.Consume(count);
                return ValueTask.FromResult(count == prefix.Content.Length
                    ? prefix.Result
                    : ByteReadResult.Success(count, reachedEoF: false));
            }
        }
        _recordReader?.ReleaseBorrow();
        return _host.ReadBytesAsync(Descriptor, buffer, _cancellationToken);
    }

    public void Dispose()
    {
        _prefix?.Dispose();
        _recordReader?.Dispose();
    }
}
