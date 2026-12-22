using System;
using Lokad.UnixTools.Helpers;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Evaluates byte-preserving string, logical and integer expressions.</summary>
public sealed partial class Expr : IShellTool
{
    // Bound recursive parsing of parenthesized input before it can exhaust the host stack.
    private const int MaximumParseDepth = 128;

    private readonly CommandInvocation _invocation;

    private readonly IUnixRegexEngine? _regexEngine;
    private readonly UnixRegexTextMode _regexTextMode;

    private Expr(CommandInvocation invocation, IUnixRegexEngine? regexEngine, UnixRegexTextMode regexTextMode)
    {
        _invocation = invocation;
        _regexEngine = regexEngine;
        _regexTextMode = regexTextMode;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) => TryParse(invocation, null, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? engine, UnixRegexTextMode mode) =>
        invocation.CommandName == "expr" ? new Expr(invocation, engine, mode) : null;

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
                "substr STRING POS LENGTH and index STRING CHARS use one-based positions.\n" +
                "Use |, &, <, <=, =, ==, !=, >= and > for logical operations and comparisons.\n" +
                "STRING : REGEX and match STRING REGEX require a basic regular expression engine.\n"),
                cancellationToken).ConfigureAwait(false)).IsError ? 3 : 0;
        }

        var index = arguments.Count > 0 && arguments[0].Bytes.Span.SequenceEqual("--"u8) ? 1 : 0;
        var error = "syntax error";
        var errorCode = 2;
        Value result = default;
        var success = false;
        try
        {
            success = TryEvaluate(0, 0, true, out result) && index == arguments.Count;
        }
        catch (UnixRegexMatchLimitException)
        {
            error = "regular expression match limit exceeded";
            errorCode = 3;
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
        return result.IsTrue ? 0 : 1;

        bool TryMatch(Value subject, Value pattern, out Value value)
        {
            value = default;
            if (_regexEngine == null)
            {
                error = "a regular expression engine is required";
                return false;
            }
            var expression = pattern.Bytes;
            if (!_regexEngine.TryCompile(expression.Span, UnixRegexSyntax.Basic, _regexTextMode, true,
                host.MemoryBudget, cancellationToken, out var regex))
            {
                error = "invalid regular expression";
                return false;
            }

            var text = subject.Bytes;
            (UnixRegexCapture Whole, UnixRegexCapture First) match = default;
            using (regex)
            {
                regex.VisitMatches(text, ref match, static (ReadOnlySpan<UnixRegexCapture> captures,
                    ref (UnixRegexCapture Whole, UnixRegexCapture First) state) =>
                {
                    if (captures[0].ByteIndex == 0)
                        state = (captures[0], captures[1]);
                    return false;
                }, cancellationToken);
            }

            if (UnixRegexGroups.Count(expression.Span, UnixRegexSyntax.Basic) != 0)
                value = new Value(match.First.Success ? text.Slice(match.First.ByteIndex, match.First.ByteLength) : default);
            else
                value = new Value(_regexTextMode == UnixRegexTextMode.Bytes ? match.Whole.ByteLength
                    : CharacterCount(text.Span[..match.Whole.ByteLength], cancellationToken));
            return true;
        }

        bool TryEvaluate(int minimumPrecedence, int depth, bool evaluate, out Value value)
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
                if (!TryEvaluate(0, depth + 1, evaluate, out value)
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
                if (!TryEvaluate(Primary, depth + 1, evaluate, out var operand))
                    return false;
                if (evaluate)
                    value = new Value(CharacterCount(operand.Bytes.Span, cancellationToken));
            }
            else if (token.Span.SequenceEqual("substr"u8))
            {
                if (!TryEvaluate(Primary, depth + 1, evaluate, out var text)
                    || !TryEvaluate(Primary, depth + 1, evaluate, out var start)
                    || !TryEvaluate(Primary, depth + 1, evaluate, out var length))
                    return false;
                if (evaluate)
                    value = Substring(text.Bytes, start, length, cancellationToken);
            }
            else if (token.Span.SequenceEqual("index"u8) || token.Span.SequenceEqual("match"u8))
            {
                if (!TryEvaluate(Primary, depth + 1, evaluate, out var text)
                    || !TryEvaluate(Primary, depth + 1, evaluate, out var pattern))
                    return false;
                if (evaluate && token.Span[0] == 'i')
                    value = new Value(CharacterIndex(text.Bytes.Span, pattern.Bytes.Span, host.MemoryBudget, cancellationToken));
                else if (evaluate && !TryMatch(text, pattern, out value))
                    return false;
            }
            else
                value = new Value(token);

            while (index < arguments.Count)
            {
                var (operation, precedence) = BinaryOperator(arguments[index].Bytes.Span);
                if (precedence < minimumPrecedence)
                    break;

                index++;
                // The skipped operand still has to parse and consume the same number of tokens.
                var skipRight = evaluate && (operation == Op.Or && value.IsTrue || operation == Op.And && !value.IsTrue);
                if (!TryEvaluate(precedence + 1, depth + 1, evaluate && !skipRight, out var right))
                    return false;
                if (!evaluate)
                    continue;
                if (operation == Op.Or)
                {
                    if (!skipRight)
                        value = right.IsTrue ? right : new Value(0);
                    continue;
                }
                if (operation == Op.And)
                {
                    if (skipRight || !right.IsTrue)
                        value = new Value(0);
                    continue;
                }
                if (operation == Op.Match)
                {
                    if (!TryMatch(value, right, out value))
                        return false;
                    continue;
                }
                if (precedence == Comparison)
                {
                    var order = Compare(value.Bytes.Span, right.Bytes.Span);
                    var truth = operation switch
                    {
                        Op.Equal => order == 0,
                        Op.NotEqual => order != 0,
                        Op.Less => order < 0,
                        Op.LessOrEqual => order <= 0,
                        Op.Greater => order > 0,
                        Op.GreaterOrEqual => order >= 0,
                        _ => throw new InvalidOperationException()
                    };
                    value = new Value(truth ? 1 : 0);
                    continue;
                }

                if (!value.TryGetNumber(out var x) || !right.TryGetNumber(out var y))
                {
                    error = "expected a signed 64-bit decimal integer";
                    return false;
                }
                if (operation is Op.Divide or Op.Modulo && y == 0)
                {
                    error = "division by zero";
                    return false;
                }

                var calculated = operation switch
                {
                    Op.Add => checked(x + y),
                    Op.Subtract => checked(x - y),
                    Op.Multiply => checked(x * y),
                    Op.Divide => checked(x / y),
                    // Int64.MinValue % -1 is zero, although the corresponding quotient overflows.
                    Op.Modulo => y == -1 ? 0 : x % y,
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

        public bool IsTrue
        {
            get
            {
                if (_literal == null)
                    return _number != 0;
                var digits = _literal.Value.Span;
                if (digits.Length > 1 && digits[0] == (byte)'-')
                    digits = digits[1..];
                return digits.ContainsAnyExcept((byte)'0');
            }
        }

        public bool TryGetNumber(out long number)
        {
            number = _number;
            return _literal is not { } literal
                || (!literal.Span.StartsWith("+"u8) && Integers.TryParseNumber(literal.Span, out number));
        }
    }
}
