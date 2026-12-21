using System;
using System.Globalization;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Formatting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Prints an integer sequence, one number per line.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record SeqArgs
{
    [Argument("Pad numbers with zeroes to equal width.", Short = 'w', Long = "equal-width", AllowRepeated = true)]
    public bool EqualWidth { get; init; }

    [Argument("Separate numbers with this string.", Short = 's', Long = "separator", ConsumeNextValueVerbatim = true)]
    public string? Separator { get; init; }

    [Argument("Format each number with one floating point directive.", Short = 'f', Long = "format", ConsumeNextValueVerbatim = true)]
    public string? Format { get; init; }

    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("LAST, FIRST LAST, or FIRST INCREMENT LAST; signed 64-bit decimal integers.", Name = "number")]
    public string[] Numbers { get; init; } = [];
}

/// <summary>Streams integer sequences through the shell's bounded output buffer.</summary>
public sealed class Seq : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode("""
        Usage: seq [OPTION]... LAST
           or: seq [OPTION]... FIRST LAST
           or: seq [OPTION]... FIRST INCREMENT LAST
        Print signed 64-bit decimal integers, one per line.
        FIRST and INCREMENT default to 1; INCREMENT must be nonzero.
          -s, --separator=STR  separate numbers with STR instead of newline
          -f, --format=FORMAT  use one printf floating point conversion per number
          -w, --equal-width  pad numbers with zeroes to equal width
              --help         display this help and exit
        Options precede numbers. Decimal fractions are not supported as operands.

        """);

    private readonly CommandInvocation _invocation;
    private readonly long _first;
    private readonly long _increment;
    private readonly long _last;
    private readonly int _width;
    private readonly ReadOnlyMemory<byte> _separator;
    private readonly NumberFormat? _format;

    private sealed record NumberFormat(ReadOnlyMemory<byte> Prefix, ShellValue Conversion, ReadOnlyMemory<byte> Suffix);

    private Seq(CommandInvocation invocation, long first, long increment, long last, int width,
        ReadOnlyMemory<byte> separator, NumberFormat? format)
    {
        _invocation = invocation;
        _first = first;
        _increment = increment;
        _last = last;
        _width = width;
        _separator = separator;
        _format = format;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "seq")
            return null;

        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var arguments = new List<string>(textArguments);
            // seq stops parsing options at its first number. Mark that boundary for
            // Lokad.Cli so negative operands are not interpreted as short options.
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                if (argument == "--")
                    break;
                if (argument is "--format" or "--separator"
                    || (argument.StartsWith('-') && argument.AsSpan(1).TrimStart('w') is ['s' or 'f']))
                {
                    // A separate option value may itself look like a negative endpoint.
                    index++;
                    continue;
                }
                if (!argument.StartsWith('-') || argument is ['-', >= '0' and <= '9', ..])
                {
                    arguments.Insert(index, "--");
                    break;
                }
            }

            var args = Parser.Parse<SeqArgs>(arguments);
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);
            NumberFormat? format = null;
            if (args.Format != null)
            {
                if (args.EqualWidth)
                    return new Error("seq: cannot combine --format and --equal-width\n"u8.ToArray(), invocation, 1);
                if (!TryParseFormat(args.Format, out format))
                    return new Error("seq: expected one floating point conversion in format\n"u8.ToArray(), invocation, 1);
            }
            if (args.Numbers.Length is < 1 or > 3)
                return new Error(Utf8Text.Encode("seq: expected LAST, FIRST LAST, or FIRST INCREMENT LAST\n"), invocation, 1);

            Span<long> numbers = stackalloc long[3];
            for (var index = 0; index < args.Numbers.Length; index++)
            {
                if (!Integers.TryParseNumber(args.Numbers[index], out numbers[index]))
                    return new Error(Utf8Text.Encode("seq: expected a signed 64-bit decimal integer\n"), invocation, 1);
            }

            var first = args.Numbers.Length == 1 ? 1 : numbers[0];
            var increment = args.Numbers.Length == 3 ? numbers[1] : 1;
            var last = numbers[args.Numbers.Length - 1];
            if (increment == 0)
                return new Error(Utf8Text.Encode("seq: increment must be nonzero\n"), invocation, 1);

            // Width uses the endpoint spellings, including leading zeroes and minus
            // signs, but excludes an explicit plus sign and the increment's width.
            var width = args.EqualWidth
                ? Math.Max(Width(args.Numbers[0]), Width(args.Numbers[^1]))
                : 0;
            return new Seq(invocation, first, increment, last, width, Utf8Text.Encode(args.Separator ?? "\n"), format);

            static int Width(string number) => number.Length - (number.StartsWith('+') ? 1 : 0);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"seq: {ex.Message}\n"), invocation, 1);
        }
    }

    // seq treats backslashes literally, recognizes %% and accepts exactly one floating
    // point directive. Parse the literals once and pass only the directive to printf.
    private static bool TryParseFormat(string text, out NumberFormat? format)
    {
        format = null;
        int start = -1, end = -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '%')
                continue;
            if (index + 1 < text.Length && text[index + 1] == '%')
            {
                index++;
                continue;
            }
            if (start >= 0)
                return false;
            start = index++;
            while (index < text.Length && text[index] is '#' or '0' or '-' or ' ' or '+' or '\'')
                index++;
            if (!ReadFieldSize(ref index))
                return false;
            if (index < text.Length && text[index] == '.')
            {
                index++;
                if (!ReadFieldSize(ref index))
                    return false;
            }
            if (index < text.Length && text[index] == 'L')
                index++;
            if (index == text.Length || !"aAeEfFgG".Contains(text[index]))
                return false;
            end = index + 1;
        }
        if (start < 0)
            return false;
        format = new NumberFormat(Utf8Text.Encode(text[..start].Replace("%%", "%", StringComparison.Ordinal)),
            ShellValue.FromText(text[start..end]), Utf8Text.Encode(text[end..].Replace("%%", "%", StringComparison.Ordinal)));
        return true;

        bool ReadFieldSize(ref int cursor)
        {
            var first = cursor;
            while (cursor < text.Length && char.IsAsciiDigit(text[cursor]))
                cursor++;
            return first == cursor || (int.TryParse(text.AsSpan(first, cursor - first),
                NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size <= PrintfFormatting.MaximumFieldSize);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _invocation.StdOut, cancellationToken);
        // A signed Int64 needs at most 20 ASCII bytes, including its minus sign.
        var number = new byte[20];
        var emitted = false;
        // Widen the iteration so the step past either Int64 endpoint cannot wrap.
        for (var value = (Int128)_first;
             output.IsOpen && (_increment > 0 ? value <= _last : value >= _last);
             value += _increment)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Utf8Formatter.TryFormat((long)value, number, out var length))
                throw new InvalidOperationException("The output buffer could not format a 64-bit integer.");

            if (emitted)
            {
                await output.WriteAsync(_separator).ConfigureAwait(false);
                if (!output.IsOpen)
                    break;
            }
            emitted = true;

            if (_format is { } format)
            {
                using var scope = host.MemoryBudget.CreateScope();
                var result = PrintfFormatting.EvaluateCommand(format.Conversion,
                    [ShellValue.FromBytes(number.AsMemory(0, length))], scope);
                if (result.ExitCode != 0)
                {
                    await output.FlushAsync().ConfigureAwait(false);
                    await new ShellDiagnosticWriter(host, _invocation.StdErr)
                        .WriteAsync("seq: numeric formatting failed\n"u8.ToArray(), output, cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                await output.WriteAsync(format.Prefix).ConfigureAwait(false);
                await output.WriteAsync(result.Output).ConfigureAwait(false);
                await output.WriteAsync(format.Suffix).ConfigureAwait(false);
                continue;
            }

            var signLength = 0;
            if (_width > length)
            {
                if (value < 0)
                {
                    await output.WriteByteAsync((byte)'-').ConfigureAwait(false);
                    signLength = 1;
                }
                await output.WriteRepeatedByteAsync((byte)'0', _width - length).ConfigureAwait(false);
            }
            await output.WriteAsync(number.AsMemory(signLength, length - signLength)).ConfigureAwait(false);
        }
        if (emitted && output.IsOpen)
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        if (output.Result.IsError)
            await new ShellDiagnosticWriter(host, _invocation.StdErr).ReportOutputFailureAsync(
                "seq", _invocation.StdOut, output.Result, cancellationToken).ConfigureAwait(false);
        return output.Result.IsError ? 1 : 0;
    }
}
