using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Hosting.Formatting;

/// <summary>Shared byte formatting for echo builtins and hosted commands.</summary>
public static class EchoFormatting
{
    /// <summary>Resolves option handling and calculates the bytes to reserve before formatting.</summary>
    public static OutputFormat GetOutputFormat(IReadOnlyList<ShellValue> arguments)
    {
        var suppressNewline = false;
        var escapes = false;
        var first = 0;
        for (; first < arguments.Count; first++)
        {
            var option = arguments[first].Bytes.Span;
            if (option.Length < 2 || option[0] != (byte)'-'
                || option[1..].ContainsAnyExcept((byte)'n', (byte)'e', (byte)'E'))
                break;
            suppressNewline |= option.Contains((byte)'n');
            var last = option.LastIndexOfAny((byte)'e', (byte)'E');
            if (last >= 0)
                escapes = option[last] == (byte)'e';
        }
        var format = new OutputFormat(first, suppressNewline, 0) { InterpretEscapes = escapes };
        return format with { Length = Render(arguments, format, null) };
    }

    /// <summary>Reserves and formats output owned until the caller's memory scope ends.</summary>
    public static ReadOnlyMemory<byte> Format(
        IReadOnlyList<ShellValue> arguments, OutputFormat format, IMemoryScope memory)
    {
        using var output = new ByteMemoryBuilder(checked((int)format.Length), memory);
        Render(arguments, format, output);
        return output.DetachSnapshot();
    }

    // The size pass follows the same byte grammar as emission, including early termination by \c.
    private static long Render(IReadOnlyList<ShellValue> arguments, OutputFormat format, ByteMemoryBuilder? output)
    {
        long length = 0;
        Span<byte> encoded = stackalloc byte[ShellEscapeDecoder.MaximumEscapeBytes];
        for (var index = format.FirstArgument; index < arguments.Count; index++)
        {
            if (index > format.FirstArgument)
            {
                output?.Append((byte)' ');
                length++;
            }

            var bytes = arguments[index].Bytes.Span;
            while (format.InterpretEscapes)
            {
                var slash = bytes.IndexOf((byte)'\\');
                if (slash < 0 || slash + 1 == bytes.Length)
                    break;
                output?.Append(bytes[..slash]);
                length += slash;
                bytes = bytes[(slash + 1)..];
                // Bash echo requires the leading zero for octal escapes. Missing digits
                // after x, u or U leave the original bytes intact without a warning.
                var escape = bytes[0] is >= (byte)'1' and <= (byte)'7' ? default
                    : ShellEscapeDecoder.Decode(bytes, ShellEscapeMode.PrintfArgument, encoded);
                if (escape.Status == ShellEscapeStatus.StopOutput)
                    return length;
                if (escape.Status == ShellEscapeStatus.Decoded)
                {
                    output?.Append(encoded[..escape.Written]);
                    length += escape.Written;
                    bytes = bytes[escape.Consumed..];
                }
                else
                {
                    output?.Append((byte)'\\');
                    length++;
                }
            }
            output?.Append(bytes);
            length += bytes.Length;
        }

        if (!format.SuppressNewline)
        {
            output?.Append((byte)'\n');
            length++;
        }
        return length;
    }

    public readonly record struct OutputFormat(int FirstArgument, bool SuppressNewline, long Length)
    {
        internal bool InterpretEscapes { get; init; }
    }
}
