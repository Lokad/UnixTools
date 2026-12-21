using System;
using System.Linq;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Prints an integer sequence, one number per line.", AllowSingleDashLongOptions = false)]
public partial record SeqArgs
{
    [Argument("Pad numbers with zeroes to equal width.", Short = 'w', Long = "equal-width", AllowRepeated = true)]
    public bool EqualWidth { get; init; }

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
          -w, --equal-width  pad numbers with zeroes to equal width
              --help         display this help and exit
        Options precede numbers. Decimal fractions and custom formats are not supported.

        """);

    private readonly CommandInvocation _invocation;
    private readonly long _first;
    private readonly long _increment;
    private readonly long _last;
    private readonly int _width;

    private Seq(CommandInvocation invocation, long first, long increment, long last, int width)
    {
        _invocation = invocation;
        _first = first;
        _increment = increment;
        _last = last;
        _width = width;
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
                if (!argument.StartsWith('-') || argument is ['-', >= '0' and <= '9', ..])
                {
                    arguments.Insert(index, "--");
                    break;
                }
            }

            var args = Parser.Parse<SeqArgs>(arguments);
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);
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
            return new Seq(invocation, first, increment, last, width);

            static int Width(string number) => number.Length - (number.StartsWith('+') ? 1 : 0);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"seq: {ex.Message}\n"), invocation, 1);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _invocation.StdOut, cancellationToken);
        // A signed Int64 needs at most 20 ASCII bytes, including its minus sign.
        var number = new byte[20];
        // Widen the iteration so the step past either Int64 endpoint cannot wrap.
        for (var value = (Int128)_first;
             output.IsOpen && (_increment > 0 ? value <= _last : value >= _last);
             value += _increment)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Utf8Formatter.TryFormat((long)value, number, out var length))
                throw new InvalidOperationException("The output buffer could not format a 64-bit integer.");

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
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }
        await output.FlushAsync().ConfigureAwait(false);
        if (output.Result.IsError)
            await new ShellDiagnosticWriter(host, _invocation.StdErr).ReportOutputFailureAsync(
                "seq", _invocation.StdOut, output.Result, cancellationToken).ConfigureAwait(false);
        return output.Result.IsError ? 1 : 0;
    }
}
