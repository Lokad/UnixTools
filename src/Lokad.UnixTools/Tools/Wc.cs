using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

[Arguments("Counts lines, words, bytes, or characters in files.", AllowSingleDashLongOptions = false)]
public partial record WcArgs
{
    [Argument("Count lines.", Short = 'l', Long = "lines", AllowRepeated = true)]
    public bool Lines { get; init; }

    [Argument("Count words.", Short = 'w', Long = "words", AllowRepeated = true)]
    public bool Words { get; init; }

    [Argument("Count bytes.", Short = 'c', Long = "bytes", AllowRepeated = true)]
    public bool Bytes { get; init; }

    [Argument("Count characters.", Short = 'm', Long = "chars", AllowRepeated = true)]
    public bool Chars { get; init; }

    [Argument("Print the maximum display width.", Short = 'L', Long = "max-line-length", AllowRepeated = true)]
    public bool MaxLineLength { get; init; }

    [Argument("Print totals (auto, always, only, never).", Long = "total", ConsumeNextValueVerbatim = true)]
    public string[] Totals { get; init; } = [];

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];

    internal int ColumnCount => (Lines ? 1 : 0) + (Words ? 1 : 0) + (Chars ? 1 : 0)
        + (Bytes ? 1 : 0) + (MaxLineLength ? 1 : 0);
}

/// <summary> Counts records, words, Unicode scalars, bytes and display columns. </summary>
/// <remarks>
/// Byte-only counts use the size captured when opening a file; other counts stream descriptor bytes.
/// </remarks>
public sealed class Wc : IShellTool
{
    // Counting must not materialize lines; reuse this bounded buffer across input files.
    private const int ReadBufferSize = 64 * 1024;
    private enum TotalMode { Auto, Always, Only, Never }
    private readonly TotalMode _total;

    /// <summary> Files and borrowed stdin occurrences, in operand order. </summary>
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    /// <summary> Gets the stdin descriptor used for input. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the parsed arguments controlling which counts are active. </summary>
    private readonly WcArgs _args;

    private Wc(
        IReadOnlyList<TextInputOperand> paths,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        WcArgs args,
        TotalMode total)
    {
        _inputs = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        _total = total;
    }

    /// <summary>
    ///     If the provided command invocation is a 'wc' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'wc' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 1.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsWcName(invocation.CommandName))
        {
            return null;
        }

        WcArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            args = Parser.Parse<WcArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"wc: {ex.Message}\n"), invocation, 1);
        }

        var total = TotalMode.Auto;
        foreach (var value in args.Totals)
        {
            // Coreutils accepts unique prefixes. A lone 'a' is ambiguous.
            if (value.Length > 1 && "auto".StartsWith(value, StringComparison.Ordinal))
                total = TotalMode.Auto;
            else if (value.Length > 1 && "always".StartsWith(value, StringComparison.Ordinal))
                total = TotalMode.Always;
            else if (value.Length > 0 && "only".StartsWith(value, StringComparison.Ordinal))
                total = TotalMode.Only;
            else if (value.Length > 0 && "never".StartsWith(value, StringComparison.Ordinal))
                total = TotalMode.Never;
            else
                return new Error(Utf8Text.Encode($"wc: invalid argument '{value}' for '--total'\n"), invocation, 1);
        }

        var paths = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        if (args is { Lines: false, Words: false, Bytes: false, Chars: false, MaxLineLength: false })
            args = args with { Lines = true, Words = true, Bytes = true };

        return new Wc(paths, invocation.StdIn, invocation.StdOut, invocation.StdErr, args, total);
    }

    /// <summary>
    /// Executes the wc tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        byte[] buffer = [];
        var totals = new Counts();
        var width = 1;
        FileSnapshotResult?[]? captures = null;
        if (_inputs.Count > 1 && _total != TotalMode.Only)
            await PrepareColumnsAsync().ConfigureAwait(false);

        var result = await SequentialTextInputs.ProcessAsync(host, _inputs, captures, _stdIn, _stdOut, _stdErr, "wc",
            ProcessAsync, cancellationToken).ConfigureAwait(false);
        var printTotal = _total is TotalMode.Always or TotalMode.Only || (_total == TotalMode.Auto && _inputs.Count > 1);
        if (printTotal && result.OutputOpen)
        {
            var name = _total == TotalMode.Only ? ReadOnlyMemory<byte>.Empty : "total"u8.ToArray();
            var output = await host.WriteAsync(_stdOut, FormatCounts(totals, width, name), cancellationToken).ConfigureAwait(false);
            if (output.IsError)
                return 1;
        }
        return result.ExitCode;

        async Task PrepareColumnsAsync()
        {
            // GNU sizes the columns before the first line. Keep immutable captures, never open
            // descriptors or fetch file bytes just for padding. Process batches in operand order.
            const int batchSize = 256;
            memory.Resize(128L * _inputs.Count);
            captures = new FileSnapshotResult?[_inputs.Count];
            var paths = new List<FilePathLookup>(Math.Min(batchSize, _inputs.Count));
            Int128 size = 0;
            for (var start = 0; start < _inputs.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var end = Math.Min(start + batchSize, _inputs.Count);
                paths.Clear();
                for (var i = start; i < end; i++)
                    if (_inputs[i].Path is { } path)
                        paths.Add(path.Lookup);
                    else
                        width = 7;

                if (paths.Count == 0)
                    continue;
                IReadOnlyList<FilePathResolutionResult> batch;
                try
                {
                    batch = await host.ResolvePathsAsync(paths, FilePathInfoRequest.KindOnly,
                        FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
                {
                    // The host did not report individual outcomes. Open these operands sequentially.
                    width = 7;
                    continue;
                }
                var next = 0;
                for (var i = start; i < end; i++)
                {
                    if (_inputs[i].IsStandardInput)
                        continue;
                    var item = batch[next++];
                    captures[i] = item.File;
                    if (item.File?.Snapshot?.Size is { } length)
                        size += length;
                    if (item.File is { Snapshot.Size: null } or { IsFifo: true }
                        || item is { Error: null, Info.Kind: FilePathKind.CharacterDevice or FilePathKind.BlockDevice })
                        width = 7;
                }
            }
            width = Math.Max(width, Digits(size));
        }

        static int Digits(Int128 size)
        {
            var digits = 1;
            while (size >= 10)
            {
                size /= 10;
                digits++;
            }
            return digits;
        }

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            if (_inputs.Count <= 1 && _total != TotalMode.Only && _args.ColumnCount > 1)
                width = input.ReadSize is { } length ? Digits(length) : 7;

            var counts = new Counts();
            var read = ByteReadResult.EndOfFile;
            if (_args.Bytes && _args.ColumnCount == 1 && input.ReadSize is { } size)
            {
                counts.Bytes = size;
            }
            else
            {
                if (buffer.Length == 0)
                {
                    memory.Resize(memory.Bytes + ReadBufferSize);
                    buffer = new byte[ReadBufferSize];
                }
                var carry = 0;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    read = await host.ReadBytesAsync(input.Descriptor, buffer.AsMemory(carry), cancellationToken).ConfigureAwait(false);
                    var content = buffer.AsSpan(0, carry + read.BytesRead);
                    counts.Bytes += read.BytesRead;
                    if (_args.Lines)
                        counts.Lines += content.Count((byte)'\n');
                    if (_args.Words || _args.Chars || _args.MaxLineLength)
                    {
                        carry = counts.Scan(content, read.ReachedEoF || read.IsError, _args);
                        if (carry != 0)
                            content[^carry..].CopyTo(buffer);
                    }
                } while (!read.IsError && !read.ReachedEoF);
            }
            totals.Add(counts);
            var output = _total == TotalMode.Only ? DescriptorWriteResult.Open
                : await host.WriteAsync(_stdOut, FormatCounts(counts, width, input.DisplayName), cancellationToken).ConfigureAwait(false);
            return new TextInputProcessingResult(read, output);
        }
    }

    private ReadOnlyMemory<byte> FormatCounts(Counts counts, int width, ReadOnlyMemory<byte> name)
    {
        // Each nonnegative Int128 fits in 39 decimal digits.
        var buffer = new byte[40 * _args.ColumnCount + name.Length + 1];
        var offset = 0;
        if (_args.Lines) Append(counts.Lines);
        if (_args.Words) Append(counts.Words);
        if (_args.Chars) Append(counts.Chars);
        if (_args.Bytes) Append(counts.Bytes);
        if (_args.MaxLineLength) Append(counts.Longest);
        if (!name.IsEmpty)
        {
            buffer[offset++] = (byte)' ';
            name.CopyTo(buffer.AsMemory(offset));
            offset += name.Length;
        }
        buffer[offset++] = (byte)'\n';
        return buffer.AsMemory(0, offset);

        void Append(Int128 value)
        {
            if (offset > 0)
                buffer[offset++] = (byte)' ';
            offset += NumberFormatting.WritePaddedNumber(value, width, buffer.AsSpan(offset));
        }
    }

    private static bool IsWcName(string name) => name is "wc" || name.EndsWith("/wc", StringComparison.Ordinal);

    private struct Counts
    {
        public Int128 Lines, Words, Chars, Bytes;
        public long Longest;
        private long _column;
        private bool _inWord;

        public void Add(Counts other)
        {
            Lines += other.Lines;
            Words += other.Words;
            Chars += other.Chars;
            Bytes += other.Bytes;
            Longest = Math.Max(Longest, other.Longest);
        }

        // Return the size of the unfinished scalar to carry into the next read.
        public int Scan(ReadOnlySpan<byte> content, bool final, WcArgs args)
        {
            while (!content.IsEmpty)
            {
                var value = content[0];
                bool space;
                if (value < 128)
                {
                    content = content[1..];
                    space = AsciiByte.IsPosixWhitespace(value);
                    if (args.MaxLineLength)
                    {
                        switch (value)
                        {
                            case (byte)'\r' or (byte)'\n' or (byte)'\f':
                                Longest = Math.Max(Longest, _column);
                                _column = 0;
                                break;
                            case (byte)'\t': _column += 8 - _column % 8; break;
                            case >= 32 and < 127: _column++; break;
                        }
                    }
                }
                else
                {
                    var status = Rune.DecodeFromUtf8(content, out var rune, out var consumed);
                    if (status == OperationStatus.NeedMoreData && !final)
                        break;
                    content = content[consumed..];
                    if (status != OperationStatus.Done)
                    {
                        // Malformed bytes can form a word but contribute no scalar or column.
                        if (args.Words && !_inWord)
                            Words++;
                        _inWord = true;
                        continue;
                    }
                    space = rune.Value == 0x2060 || (rune.Value != 0x85 && Rune.IsWhiteSpace(rune));
                    if (args.MaxLineLength && !Rune.IsControl(rune) && rune.Value is not (0x2028 or 0x2029))
                        _column += TextDisplayWidth.GetWidth(rune);
                }
                if (args.Chars)
                    Chars++;
                if (args.Words && !space && !_inWord)
                    Words++;
                _inWord = !space;
            }
            Longest = Math.Max(Longest, _column);
            return content.Length;
        }
    }
}
