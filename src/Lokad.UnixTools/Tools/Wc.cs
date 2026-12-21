using System;
using System.Collections.Generic;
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

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary> A minimal implementation of the wc tool. </summary>
/// <remarks>
/// Byte-only counts use the size captured when opening a file; other counts stream descriptor bytes.
/// </remarks>
public sealed class Wc : IShellTool
{
    // Counting must not materialize lines; reuse this bounded buffer across input files.
    private const int ReadBufferSize = 64 * 1024;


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
        WcArgs args)
    {
        _inputs = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'wc' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'wc' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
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
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<WcArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"wc: {ex.Message}\n"), invocation, 2);
        }

        var paths = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        if (args is { Lines: false, Words: false, Bytes: false, Chars: false })
            args = args with { Lines = true, Words = true, Bytes = true };

        return new Wc(paths, invocation.StdIn, invocation.StdOut, invocation.StdErr, args);
    }

    /// <summary>
    /// Executes the wc tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        byte[] buffer = [];
        var decoder = _args.Chars ? Encoding.UTF8.GetDecoder() : null;
        var characters = _args.Chars ? new char[Encoding.UTF8.GetMaxCharCount(ReadBufferSize)] : [];
        var totals = new CountResult();
        var result = await SequentialTextInputs.ProcessAsync(host, _inputs, _stdIn, _stdOut, _stdErr, "wc",
            ProcessAsync, cancellationToken).ConfigureAwait(false);
        if (_inputs.Count > 1 && result.OutputOpen)
        {
            var output = await host.WriteAsync(_stdOut, FormatCounts(totals, "total"u8.ToArray()), cancellationToken).ConfigureAwait(false);
            if (output.IsError)
                return 1;
        }
        return result.ExitCode;

        async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
        {
            CountResult counts;
            var failure = ByteReadResult.EndOfFile;
            if (_args is { Bytes: true, Lines: false, Words: false, Chars: false } && input.ReadSize is { } size)
            {
                // Count the opened snapshot without fetching its content.
                counts = new CountResult(0, 0, size, 0);
            }
            else
            {
                counts = await CountDescriptorAsync(input.Descriptor).ConfigureAwait(false);
            }
            totals = totals.Add(counts);
            var output = await host.WriteAsync(_stdOut, FormatCounts(counts, input.DisplayName), cancellationToken).ConfigureAwait(false);
            return new TextInputProcessingResult(failure, output);

            async Task<CountResult> CountDescriptorAsync(FileDescriptor descriptor)
            {
                if (buffer.Length == 0)
                    buffer = new byte[ReadBufferSize];
                long lines = 0, words = 0, bytes = 0, chars = 0;
                var inWord = false;
                decoder?.Reset();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await host.ReadBytesAsync(descriptor, buffer, cancellationToken).ConfigureAwait(false);
                    var content = buffer.AsSpan(0, read.BytesRead);
                    if (_args.Lines)
                        lines += content.Count((byte)'\n');
                    if (_args.Words)
                        words += CountWords(content, ref inWord);
                    if (_args.Bytes)
                        bytes += content.Length;
                    // Preserve the existing UTF-16 count, flushing a final partial character once.
                    if (decoder != null)
                        chars += decoder.GetChars(content, characters, flush: read.ReachedEoF || read.IsError);
                    if (read.IsError || read.ReachedEoF)
                    {
                        failure = read;
                        return new CountResult(lines, words, bytes, chars);
                    }
                }

                static int CountWords(ReadOnlySpan<byte> content, ref bool inWord)
                {
                    var count = 0;
                    foreach (var value in content)
                    {
                        if (value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                        {
                            inWord = false;
                            continue;
                        }

                        if (!inWord)
                        {
                            inWord = true;
                            count++;
                        }
                    }
                    return count;
                }
            }
        }
    }

    /// <summary>
    /// Formats counts for output, optionally including the file name.
    /// </summary>
    private ReadOnlyMemory<byte> FormatCounts(CountResult counts, ReadOnlyMemory<byte> name)
    {
        var segments = new List<ReadOnlyMemory<byte>>();
        if (_args.Lines)
            segments.Add(NumberFormatting.FormatNumber(counts.Lines));
        if (_args.Words)
            segments.Add(NumberFormatting.FormatNumber(counts.Words));
        if (_args.Bytes)
            segments.Add(NumberFormatting.FormatNumber(counts.Bytes));
        if (_args.Chars)
            segments.Add(NumberFormatting.FormatNumber(counts.Chars));

        var totalLength = 0;
        for (var index = 0; index < segments.Count; index++)
        {
            totalLength += segments[index].Length;
            if (index < segments.Count - 1)
            {
                totalLength++;
            }
        }

        if (!name.IsEmpty)
        {
            totalLength += 1 + name.Length;
        }

        var buffer = new byte[totalLength + 1];
        var offset = 0;
        for (var index = 0; index < segments.Count; index++)
        {
            segments[index].CopyTo(buffer.AsMemory(offset));
            offset += segments[index].Length;
            if (index < segments.Count - 1)
            {
                buffer[offset++] = (byte)' ';
            }
        }

        if (!name.IsEmpty)
        {
            buffer[offset++] = (byte)' ';
            name.CopyTo(buffer.AsMemory(offset));
            offset += name.Length;
        }

        buffer[offset] = (byte)'\n';
        return buffer;
    }


    /// <summary>
    /// Returns true when the invocation name refers to wc.
    /// </summary>
    private static bool IsWcName(string name) => name is "wc" || name.EndsWith("/wc");

    /// <summary> Holds the line, word, byte, and character counts for a path. </summary>
    private readonly struct CountResult(long lines, long words, long bytes, long chars)
    {
        public long Lines { get; } = lines;

        public long Words { get; } = words;

        public long Bytes { get; } = bytes;

        public long Chars { get; } = chars;

        public CountResult Add(CountResult other)
        {
            return new CountResult(
                Lines + other.Lines,
                Words + other.Words,
                Bytes + other.Bytes,
                Chars + other.Chars);
        }
    }
}
