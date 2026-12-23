using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private static readonly ReadOnlyMemory<byte> Nul = new byte[] { 0 };
    private static readonly ReadOnlyMemory<byte> LineFeed = "\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> CarriageReturnLineFeed = "\r\n"u8.ToArray();
    private ReadOnlyMemory<byte> RecordEnd => _args.NullData ? Nul : _args.Crlf ? CarriageReturnLineFeed : LineFeed;

    private readonly record struct OutputSeparators(byte? Path, ReadOnlyMemory<byte> Match,
        ReadOnlyMemory<byte> Context, ReadOnlyMemory<byte>? Group)
    {
        public static OutputSeparators Create(RgArgs args, byte? path) =>
            new(path, Decode(args.MatchSeparator ?? ":"), Decode(args.ContextFieldSeparator ?? "-"),
                args.NoContextSeparator ? (ReadOnlyMemory<byte>?)null : Decode(args.ContextSeparator ?? "--"));

        // ripgrep accepts a small byte escape language. Unknown and incomplete
        // escapes stay literal. Decode in place to preserve even non-UTF-8 separators.
        public static ReadOnlyMemory<byte> Decode(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var length = 0;
            for (var index = 0; index < bytes.Length; index++)
            {
                var current = bytes[index];
                if (current == '\\' && index + 1 < bytes.Length)
                {
                    var next = bytes[index + 1];
                    if (next == 'x' && index + 3 < bytes.Length &&
                        ShellEscapeDecoder.TryDigitValue((char)bytes[index + 2], 16, out var high) &&
                        ShellEscapeDecoder.TryDigitValue((char)bytes[index + 3], 16, out var low))
                    {
                        current = (byte)(high * 16 + low);
                        index += 3;
                    }
                    else if (next is (byte)'\\' or (byte)'n' or (byte)'t' or (byte)'r' or (byte)'0')
                    {
                        index++;
                        current = next switch
                        {
                            (byte)'n' => (byte)'\n', (byte)'t' => (byte)'\t', (byte)'r' => (byte)'\r',
                            (byte)'0' => (byte)0, _ => next
                        };
                    }
                }
                bytes[length++] = current;
            }
            return bytes.AsMemory(0, length);
        }
    }

    private async ValueTask WritePathAsync(ShellOutputBuffer output, ReadOnlyMemory<byte> path)
    {
        if (Color)
            await output.WriteAsync(FileColor).ConfigureAwait(false);
        if (_separators.Path is { } separator && separator != '/')
        {
            while (output.Result.CanAcceptMore)
            {
                var index = path.Span.IndexOf((byte)'/');
                if (index < 0)
                    break;
                await output.WriteAsync(path[..index]).ConfigureAwait(false);
                await output.WriteByteAsync(separator).ConfigureAwait(false);
                path = path[(index + 1)..];
            }
        }
        await output.WriteAsync(path).ConfigureAwait(false);
        if (Color)
            await output.WriteAsync(ResetColor).ConfigureAwait(false);
    }

    private static readonly ReadOnlyMemory<byte> OmittedMatchingLine = "[Omitted long matching line]"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> OmittedContextLine = "[Omitted long context line]"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> PreviewSuffix = " [... omitted end of long line]"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> OnlyMatchPreviewSuffix = " [... 0 more matches]"u8.ToArray();
    // Control tokens keep malformed sequences separate during segmentation only.
    // Output still uses original bytes; a literal U+FFFD retains its Unicode behavior.
    // Use SOH because NUL is the decoder-fallback end marker.
    private static readonly Encoding PreviewEncoding = Encoding.GetEncoding(
        Encoding.UTF8.CodePage, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("\u0001"));

    // Files are printed in discovery order. Delay the separator until the next
    // output line so inputs with no matches never create empty groups.
    private sealed class SearchOutput(JsonEvents? events, TextStatistics? statistics)
    {
        public JsonEvents? Events { get; } = events;
        public TextStatistics? Stats { get; } = statistics;
        private bool _hasOutput;
        private int _previousLine;

        public void BeginInput() => _previousLine = 0;

        public bool FirstLine => _previousLine == 0;

        public bool HasGapBefore(int lineNumber) => !FirstLine && lineNumber - _previousLine > 1;

        public bool BeginLine(int lineNumber)
        {
            var separate = _hasOutput && (FirstLine || HasGapBefore(lineNumber));
            _hasOutput = true;
            _previousLine = lineNumber;
            return separate;
        }
    }

    // Keep an input's label available to diagnostics, JSON and file lists even when
    // normal line output omits the prefix for a single explicit file or stdin.
    private readonly record struct InputName(ReadOnlyMemory<byte> Display, bool ShowPrefix, bool FromDirectory);

    private InputName DescribeInput(ReadOnlyMemory<byte> display, bool fromDirectory) =>
        new(display, !_args.NoFilename && (_args.WithFilename || fromDirectory || _paths.Count > 1), fromDirectory);

    // Flush each record before further reads: pipelines need prompt output and
    // must observe closure/failure before executing more input effects.
    private async ValueTask<DescriptorWriteResult> WriteOutputLineAsync(
        IShellHost host,
        InputName path,
        LineInfo line,
        SearchOutput groups,
        SearchBudget budget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var outputMemory = budget.BeginTemporaryAllocation();

        var output = budget.GetOutput(host, _stdOut, cancellationToken);
        if (_args.FlatJson)
        {
            await output.WriteAsync(JsonMatchPrefix).ConfigureAwait(false);
            await output.WriteJsonStringContentAsync(path.Display).ConfigureAwait(false);
            await output.WriteAsync(JsonLineNumberPrefix).ConfigureAwait(false);
            await output.WriteIntegerAsync(line.LineNumber).ConfigureAwait(false);
            await output.WriteAsync(JsonLinePrefix).ConfigureAwait(false);
            await output.WriteJsonStringContentAsync(line.Content).ConfigureAwait(false);
            if (line.Content.IsEmpty || line.Content.Span[^1] != (byte)'\n')
                await output.WriteAsync(JsonLineFeed).ConfigureAwait(false);
            await output.WriteAsync(JsonStringEnd).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return output.Result;
        }

        var content = line.Content;
        if (_args.Trim)
        {
            var start = 0;
            while (start < content.Length && content.Span[start] != Terminator &&
                   !(_args.Crlf && content.Span[start] == '\r') &&
                   content.Span[start] is (byte)' ' or >= 9 and <= 13)
                start++;
            content = content[start..];
        }
        var trimmed = line.Content.Length - content.Length;
        var highlight = Color && (line.Counts != null || line.Kind == LineKind.OnlyMatching && line.Column.HasValue);
        ReadOnlyMemory<byte> suffix = ReadOnlyMemory<byte>.Empty;
        if (_args.MaxColumns is { Bytes: > 0 } limit && (ulong)content.Length > limit.Bytes)
        {
            if (!_args.MaxColumnsPreview)
                highlight = false;
            if (_args.MaxColumnsPreview)
            {
                // The threshold counts bytes, but native previews count grapheme clusters.
                var body = !content.IsEmpty && content.Span[^1] == Terminator ? content[..^1] : content;
                content = body[..PreviewLength(body.Span, (int)limit.Bytes)];
                if (line.Counts is { } preview)
                {
                    // Colored --vimgrep previews count the selected match alone.
                    // Plain previews and omitted lines use the full line count.
                    var hidden = line.HighlightIndex is { } index
                        ? (preview.Spans[index].Start - preview.Offset < trimmed + content.Length ? 0 : 1)
                        : preview.Hidden(trimmed + content.Length);
                    suffix = Utf8Text.Encode(FormattableString.Invariant(
                        $" [... {hidden} more {(hidden == 1 ? "match" : "matches")}]"));
                }
                else
                    suffix = line.Kind == LineKind.OnlyMatching ? OnlyMatchPreviewSuffix : PreviewSuffix;
            }
            else if (line.Counts is { Count: > 0 } replacements)
                content = Utf8Text.Encode(FormattableString.Invariant($"[Omitted long line with {replacements.Count} matches]"));
            else
                content = line.Kind == LineKind.Context
                    ? OmittedContextLine : OmittedMatchingLine;
        }
        var first = groups.FirstLine;
        var separate = groups.BeginLine(line.LineNumber);
        if (_args.Heading && first)
        {
            if (separate)
                // ripgrep joins parallel file buffers with LF. Its serial
                // sorted printer uses the configured record terminator.
                await output.WriteAsync(_order == PathOrder.Discovery ? LineFeed : RecordEnd).ConfigureAwait(false);
            if (path.ShowPrefix)
            {
                await WritePathAsync(output, path.Display).ConfigureAwait(false);
                await output.WriteAsync(_args.Null ? Nul : RecordEnd).ConfigureAwait(false);
            }
        }
        else if (HasContext && separate && _separators.Group is { } group)
        {
            await output.WriteAsync(group).ConfigureAwait(false);
            await output.WriteAsync(RecordEnd).ConfigureAwait(false);
        }
        var separator = line.Kind == LineKind.Context ? _separators.Context : _separators.Match;
        if (path.ShowPrefix && !_args.Heading)
        {
            await WritePathAsync(output, path.Display).ConfigureAwait(false);
            await output.WriteAsync(_args.Null ? Nul : separator).ConfigureAwait(false);
        }
        if (_args.ShowLineNumbers)
        {
            if (Color)
                await output.WriteAsync(LineNumberColor).ConfigureAwait(false);
            await output.WriteIntegerAsync(line.LineNumber).ConfigureAwait(false);
            if (Color)
                await output.WriteAsync(ResetColor).ConfigureAwait(false);
            await output.WriteAsync(separator).ConfigureAwait(false);
        }
        if (_args.Column && line.Column is { } column)
        {
            if (Color)
                await output.WriteAsync(ResetColor).ConfigureAwait(false);
            await output.WriteIntegerAsync(column).ConfigureAwait(false);
            if (Color)
                await output.WriteAsync(ResetColor).ConfigureAwait(false);
            await output.WriteAsync(separator).ConfigureAwait(false);
        }
        if (_args.ByteOffset)
        {
            if (Color)
                await output.WriteAsync(ResetColor).ConfigureAwait(false);
            await output.WriteIntegerAsync(line.ByteOffset).ConfigureAwait(false);
            if (Color)
                await output.WriteAsync(ResetColor).ConfigureAwait(false);
            await output.WriteAsync(separator).ConfigureAwait(false);
        }
        if (highlight)
            await WriteColoredAsync(output, line, content, trimmed, cancellationToken).ConfigureAwait(false);
        else
            await output.WriteAsync(content).ConfigureAwait(false);
        await output.WriteAsync(suffix).ConfigureAwait(false);
        if (!suffix.IsEmpty || content.IsEmpty || content.Span[^1] != Terminator)
            await output.WriteAsync(RecordEnd).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result;

        int PreviewLength(ReadOnlySpan<byte> bytes, int elements)
        {
            var asciiLength = Math.Min(bytes.Length, elements + 1);
            if (Ascii.IsValid(bytes[..asciiLength]))
                return Math.Min(bytes.Length, elements);

            // Decode a bounded prefix with one extra grapheme proving the last included
            // cluster is complete. Grow only for unusually long combining sequences.
            var window = (int)Math.Min(bytes.Length, Math.Max(64L, 4L * elements + 4));
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var decodeLength = window;
                if (window < bytes.Length)
                {
                    var tail = window - 1;
                    while (tail > 0 && (bytes[tail] & 0xc0) == 0x80)
                        tail--;
                    if (Rune.DecodeFromUtf8(bytes[tail..window], out _, out _) == OperationStatus.NeedMoreData)
                        decodeLength = tail;
                }
                using var scratch = budget.BeginTemporaryAllocation();
                budget.Charge(24L + 2L * decodeLength);
                var text = PreviewEncoding.GetString(bytes[..decodeLength]);
                var end = 0;
                for (var count = 0; count < elements && end < text.Length; count++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    end += StringInfo.GetNextTextElementLength(text.AsSpan(end));
                }
                if (end < text.Length || window == bytes.Length)
                {
                    var byteEnd = 0;
                    var characters = 0;
                    while (characters < end)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Rune.DecodeFromUtf8(bytes[byteEnd..decodeLength], out var rune, out var consumed);
                        byteEnd += consumed;
                        characters += rune.Utf16SequenceLength;
                    }
                    return byteEnd;
                }
                window = (int)Math.Min(bytes.Length, 2L * window);
            }
        }
    }

    private static readonly ReadOnlyMemory<byte> JsonMatchPrefix = "{\"type\":\"match\",\"path\":\""u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonLineNumberPrefix = "\",\"line_number\":"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonLinePrefix = ",\"line\":\""u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonStringEnd = "\"}\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> JsonLineFeed = "\\n"u8.ToArray();

    private async ValueTask<DescriptorWriteResult> WriteFileNameAsync(
        IShellHost host, ReadOnlyMemory<byte> path, SearchBudget budget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var outputMemory = budget.BeginTemporaryAllocation();

        var output = budget.GetOutput(host, _stdOut, cancellationToken);
        await WritePathAsync(output, path).ConfigureAwait(false);
        await output.WriteAsync(_args.Null ? Nul : _args.ListFiles ? LineFeed : RecordEnd).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result;
    }
}
