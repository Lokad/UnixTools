using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Evaluates expr's integer arithmetic over separate argument tokens.</summary>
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
        if (!_invocation.TryGetTextArguments(out var arguments, out var decodeError))
            return await new Error(decodeError, _invocation, 2).ExecuteAsync(host, cancellationToken).ConfigureAwait(false);
        if (arguments.Count == 1 && arguments[0] == "--help")
        {
            return (await host.WriteAsync(_invocation.StdOut, Utf8Text.Encode(
                "Usage: expr [--] EXPRESSION\n" +
                "Signed 64-bit decimal arithmetic: + - * / % and parentheses.\n" +
                "Pass each number, operator and parenthesis as a separate argument.\n" +
                "String, regex, comparison and logical operations are not supported.\n"),
                cancellationToken).ConfigureAwait(false)).IsError ? 3 : 0;
        }

        var index = arguments.Count > 0 && arguments[0] == "--" ? 1 : 0;
        var error = "syntax error";
        var errorCode = 2;
        IntegerValue result = default;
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

        var output = result.Literal ?? Integers.FormatNumber(result.Number);
        var writeStatus = (await host.WriteAsync(_invocation.StdOut, Utf8Text.Encode(output + "\n"),
            cancellationToken).ConfigureAwait(false)).IsError ? 3 : 0;
        return writeStatus != 0 ? 3 : result.Number == 0 ? 1 : 0;

        bool TryEvaluate(int minimumPrecedence, int depth, out IntegerValue value)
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

            var token = arguments[index++];
            if (token == "(")
            {
                if (!TryEvaluate(0, depth + 1, out value)
                    || index == arguments.Count || arguments[index++] != ")")
                    return false;
            }
            else
            {
                // Unlike shell arithmetic, expr does not accept + prefixes, variable names,
                // base prefixes, or expression text embedded in one argument.
                if (token.StartsWith('+') || !Integers.TryParseNumber(token.AsSpan(), out var number))
                {
                    error = "expected a signed 64-bit decimal integer";
                    return false;
                }

                value = new IntegerValue(number, token);
            }

            while (index < arguments.Count)
            {
                var operation = arguments[index];
                var precedence = operation switch
                {
                    "+" or "-" => 1,
                    "*" or "/" or "%" => 2,
                    _ => -1
                };
                if (precedence < minimumPrecedence)
                    break;

                index++;
                if (!TryEvaluate(precedence + 1, depth + 1, out var right))
                    return false;

                if (operation is "/" or "%" && right.Number == 0)
                {
                    error = "division by zero";
                    return false;
                }

                var calculated = operation switch
                {
                    "+" => checked(value.Number + right.Number),
                    "-" => checked(value.Number - right.Number),
                    "*" => checked(value.Number * right.Number),
                    "/" => checked(value.Number / right.Number),
                    // Int64.MinValue % -1 is zero, although the corresponding quotient overflows.
                    "%" => right.Number == -1 ? 0 : value.Number % right.Number,
                    _ => throw new InvalidOperationException("Unexpected arithmetic operator.")
                };
                value = new IntegerValue(calculated, null);
            }

            return true;
        }
    }

    // expr preserves an unmodified operand's spelling, including leading zeros.
    private readonly record struct IntegerValue(long Number, string? Literal);
}
