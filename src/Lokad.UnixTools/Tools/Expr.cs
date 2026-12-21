using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Evaluates byte-preserving literals, character lengths and integer arithmetic.</summary>
public sealed class Expr : IShellTool
{
    // Bound recursive parsing of parenthesized input before it can exhaust the host stack.
    private const int MaximumParseDepth = 128;

    private readonly CommandInvocation _invocation;

    private Expr(CommandInvocation invocation) => _invocation = invocation;

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        invocation.CommandName == "expr" ? new Expr(invocation) : null;

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var arguments = _invocation.Arguments;
        if (!_invocation.TryChargeArgumentCopies(out var decodeError))
            return await new Error(decodeError, _invocation, 2).ExecuteAsync(host, cancellationToken).ConfigureAwait(false);
        if (arguments.Count == 1 && arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return (await host.WriteAsync(_invocation.StdOut, Utf8Text.Encode(
                "Usage: expr [--] EXPRESSION\n" +
                "Signed 64-bit decimal arithmetic: + - * / % and parentheses.\n" +
                "Pass each number, operator and parenthesis as a separate argument.\n" +
                "length STRING counts characters. Use + TOKEN to quote a literal.\n" +
                "Regex, comparison and logical operations are not supported.\n"),
                cancellationToken).ConfigureAwait(false)).IsError ? 3 : 0;
        }

        var index = arguments.Count > 0 && arguments[0].Bytes.Span.SequenceEqual("--"u8) ? 1 : 0;
        var error = "syntax error";
        var errorCode = 2;
        Value result = default;
        var success = false;
        try
        {
            success = TryEvaluate(0, 0, out result) && index == arguments.Count;
        }
        catch (OverflowException)
        {
            error = "integer overflow";
            errorCode = 3;
        }

        if (!success)
        {
            await host.WriteAsync(_invocation.StdErr, Utf8Text.Encode($"expr: {error}\n"),
                cancellationToken).ConfigureAwait(false);
            return errorCode;
        }

        var bytes = result.Bytes;
        using var output = new ByteMemoryBuilder(bytes.Length + 1, host.MemoryBudget);
        output.Append(bytes).Append((byte)'\n');
        if ((await host.WriteAsync(_invocation.StdOut, output.ToMemory(), cancellationToken).ConfigureAwait(false)).IsError)
            return 3;
        var digits = bytes.Span;
        if (digits.Length > 1 && digits[0] == (byte)'-')
            digits = digits[1..];
        return digits.ContainsAnyExcept((byte)'0') ? 0 : 1;

        bool TryEvaluate(int minimumPrecedence, int depth, out Value value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            value = default;
            if (depth >= MaximumParseDepth)
            {
                error = "expression nesting limit exceeded";
                errorCode = 3;
                return false;
            }

            if (index == arguments.Count)
                return false;

            var token = arguments[index++].Bytes;
            if (token.Span.SequenceEqual("("u8))
            {
                if (!TryEvaluate(0, depth + 1, out value)
                    || index == arguments.Count || !arguments[index++].Bytes.Span.SequenceEqual(")"u8))
                    return false;
            }
            else if (token.Span.SequenceEqual(")"u8))
                return false;
            else if (token.Span.SequenceEqual("+"u8))
            {
                if (index == arguments.Count)
                    return false;
                value = new Value(arguments[index++].Bytes);
            }
            else if (token.Span.SequenceEqual("length"u8))
            {
                if (!TryEvaluate(3, depth + 1, out var operand))
                    return false;
                var text = operand.Bytes.Span;
                var length = 0;
                while (!text.IsEmpty)
                {
                    if ((length++ & 0x3fff) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    text = text[Utf8Text.FirstCharacterLength(text)..];
                }
                value = new Value(length);
            }
            else
                value = new Value(token);

            while (index < arguments.Count)
            {
                var operand = arguments[index].Bytes.Span;
                if (operand.Length != 1)
                    break;
                var operation = (char)operand[0];
                var precedence = operation switch
                {
                    '+' or '-' => 1,
                    '*' or '/' or '%' => 2,
                    _ => -1
                };
                if (precedence < minimumPrecedence)
                    break;

                index++;
                if (!TryEvaluate(precedence + 1, depth + 1, out var right))
                    return false;

                if (!value.TryGetNumber(out var x) || !right.TryGetNumber(out var y))
                {
                    error = "expected a signed 64-bit decimal integer";
                    return false;
                }
                if (operation is '/' or '%' && y == 0)
                {
                    error = "division by zero";
                    return false;
                }

                var calculated = operation switch
                {
                    '+' => checked(x + y),
                    '-' => checked(x - y),
                    '*' => checked(x * y),
                    '/' => checked(x / y),
                    // Int64.MinValue % -1 is zero, although the corresponding quotient overflows.
                    '%' => y == -1 ? 0 : x % y,
                    _ => throw new InvalidOperationException("Unexpected arithmetic operator.")
                };
                value = new Value(calculated);
            }

            return true;
        }
    }

    // Keep literal spelling through parentheses and length. Only arithmetic needs a conversion.
    private readonly struct Value
    {
        private readonly ReadOnlyMemory<byte>? _literal;
        private readonly long _number;

        public Value(ReadOnlyMemory<byte> literal) => _literal = literal;
        public Value(long number) => _number = number;

        public ReadOnlyMemory<byte> Bytes => _literal ?? NumberFormatting.FormatNumber(_number);

        public bool TryGetNumber(out long number)
        {
            number = _number;
            return _literal is not { } literal
                || (!literal.Span.StartsWith("+"u8) && Integers.TryParseNumber(literal.Span, out number));
        }
    }
}
