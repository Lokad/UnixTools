using System;
using System.Collections.Generic;
using System.Linq;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using CliParser = Lokad.Cli.Parser;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Sh
{
    /// <summary>
    /// Splits the sh-specific argument prefix before delegating supported option binding to Lokad.Cli.
    /// </summary>
    /// <remarks>
    /// Lokad.Cli keeps parsing options after positional operands, while sh treats everything after the script
    /// file operand as script arguments. This parser preserves that shell boundary and lets Lokad.Cli handle
    /// the option model on the prefix where its behavior matches. Keep a suffix offset until binding
    /// so raw script arguments are materialized once and never decoded as options.
    /// </remarks>
    private sealed class ShOptionParser
    {
        private readonly IReadOnlyList<ShellValue> _arguments;
        private readonly ShellPath _currentDirectory;
        private readonly ShellValue _argumentZero;

        public ShOptionParser(IReadOnlyList<ShellValue> arguments, ShellPath currentDirectory, ShellValue argumentZero)
        {
            _arguments = arguments;
            _currentDirectory = currentDirectory;
            _argumentZero = argumentZero;
        }

        public ShPlan Parse()
        {
            if (!TrySplitArguments(_arguments, out var split, out var splitError))
            {
                return ShPlan.Error(splitError);
            }

            ShArgs args;
            try
            {
                args = CliParser.Parse<ShArgs>(split.OptionArguments);
            }
            catch (ParseException error)
            {
                return ShPlan.Error($"sh: {error.Message}\n");
            }

            if (args.Help)
            {
                return ShPlan.Help();
            }

            if (args.Version)
            {
                return ShPlan.Version();
            }

            var noExec = args.NoExec;
            foreach (var option in args.ShellOptions)
            {
                if (option == "noexec")
                {
                    noExec = true;
                    continue;
                }

                return ShPlan.Error($"sh: unsupported option -o {option}\n");
            }

            switch (split.Kind)
            {
                case ShSplitKind.Command:
                    var hasArgumentZero = split.RemainingStart < _arguments.Count;
                    var argumentZero = hasArgumentZero ? _arguments[split.RemainingStart] : _argumentZero;
                    var positionalArguments = hasArgumentZero ? RemainingArguments(split.RemainingStart + 1) : NoArguments;
                    return ShPlan.Command(noExec, split.CommandText, argumentZero, positionalArguments);

                case ShSplitKind.Stdin:
                    return ShPlan.Stdin(noExec, _argumentZero, RemainingArguments(split.RemainingStart));

                case ShSplitKind.File:
                    if (split.RemainingStart >= _arguments.Count)
                    {
                        throw new InvalidOperationException("File split requires a script argument.");
                    }

                    var rawScript = _arguments[split.RemainingStart];
                    if (!rawScript.TryGetUtf8Text(out var scriptText)
                        || !PathResolution.TryResolveReadArgument(scriptText, _currentDirectory, out var script))
                    {
                        return ShPlan.Error(FormatPathError(rawScript.Bytes));
                    }

                    return ShPlan.File(noExec, script, rawScript, RemainingArguments(split.RemainingStart + 1));

                default:
                    return ShPlan.Stdin(noExec, _argumentZero, NoArguments);
            }

            IReadOnlyList<ShellValue> RemainingArguments(int start)
            {
                if (start >= _arguments.Count)
                    return NoArguments;

                return start == 0 ? _arguments : _arguments.Skip(start).ToArray();
            }

            static bool TrySplitArguments(
                IReadOnlyList<ShellValue> arguments,
                out ShSplit split,
                out ReadOnlyMemory<byte> error)
            {
                var optionArguments = new List<string>();
                var stdinMode = false;
                var index = 0;
                while (index < arguments.Count)
                {
                    var argument = arguments[index];
                    if (argument.Bytes.Span.SequenceEqual("--"u8))
                    {
                        var remainingStart = index + 1;
                        split = stdinMode
                            ? ShSplit.Stdin(optionArguments, remainingStart)
                            : remainingStart == arguments.Count
                            ? ShSplit.NoScript(optionArguments)
                            : ShSplit.File(optionArguments, remainingStart);
                        error = ReadOnlyMemory<byte>.Empty;
                        return true;
                    }

                    if (argument.Bytes.Span.SequenceEqual("-"u8))
                    {
                        split = ShSplit.Stdin(optionArguments, index + 1);
                        error = ReadOnlyMemory<byte>.Empty;
                        return true;
                    }

                    if (argument.Bytes.Span.StartsWith("+"u8) && argument.Bytes.Length > 1)
                    {
                        split = default;
                        error = FormatUnsupportedOption(argument, ReadOnlySpan<byte>.Empty);
                        return false;
                    }

                    if (argument.Bytes.Length < 2 || argument.Bytes.Span[0] != (byte)'-')
                    {
                        split = stdinMode
                            ? ShSplit.Stdin(optionArguments, index)
                            : ShSplit.File(optionArguments, index);
                        error = ReadOnlyMemory<byte>.Empty;
                        return true;
                    }

                    if (!argument.TryGetUtf8Text(out var argumentText))
                    {
                        split = default;
                        error = FormatUnsupportedOption(argument, ReadOnlySpan<byte>.Empty);
                        return false;
                    }

                    if (argumentText.StartsWith("--", StringComparison.Ordinal))
                    {
                        optionArguments.Add(argumentText);
                        index++;
                        continue;
                    }

                    var argumentAdded = false;
                    for (var optionIndex = 1; optionIndex < argumentText.Length; optionIndex++)
                    {
                        var option = argumentText[optionIndex];
                        switch (option)
                        {
                            case 'c':
                                if (optionIndex != argumentText.Length - 1)
                                {
                                    split = default;
                                    error = Utf8Text.Encode("sh: -c must be the final option in a short option group\n");
                                    return false;
                                }

                                if (index + 1 >= arguments.Count)
                                {
                                    split = default;
                                    error = Utf8Text.Encode("sh: -c requires a command string\n");
                                    return false;
                                }

                                AddShortOptionPrefix(optionArguments, argumentText, optionIndex);
                                split = ShSplit.Command(optionArguments, arguments[index + 1].Bytes, index + 2);
                                error = ReadOnlyMemory<byte>.Empty;
                                return true;

                            case 's':
                                if (optionIndex != argumentText.Length - 1)
                                {
                                    split = default;
                                    error = Utf8Text.Encode("sh: -s must be the final option in a short option group\n");
                                    return false;
                                }

                                AddShortOptionPrefix(optionArguments, argumentText, optionIndex);
                                stdinMode = true;
                                argumentAdded = true;
                                break;

                            case 'o':
                                if (optionIndex != argumentText.Length - 1)
                                {
                                    split = default;
                                    error = Utf8Text.Encode("sh: -o must be the final option in a short option group\n");
                                    return false;
                                }

                                optionArguments.Add(argumentText);
                                argumentAdded = true;
                                if (index + 1 < arguments.Count)
                                {
                                    if (!arguments[index + 1].TryGetUtf8Text(out var shellOption))
                                    {
                                        split = default;
                                        error = FormatUnsupportedOption(arguments[index + 1], "-o "u8);
                                        return false;
                                    }

                                    optionArguments.Add(shellOption);
                                    index++;
                                }

                                break;
                        }
                    }

                    if (!argumentAdded)
                    {
                        optionArguments.Add(argumentText);
                    }

                    index++;
                }

                split = stdinMode
                    ? ShSplit.Stdin(optionArguments, arguments.Count)
                    : ShSplit.NoScript(optionArguments);
                error = ReadOnlyMemory<byte>.Empty;
                return true;

                static void AddShortOptionPrefix(List<string> optionArguments, string argument, int terminalOptionIndex)
                {
                    if (terminalOptionIndex > 1)
                        optionArguments.Add(argument[..terminalOptionIndex]);
                }

                static ReadOnlyMemory<byte> FormatUnsupportedOption(ShellValue option, ReadOnlySpan<byte> prefix)
                {
                    var output = ByteMemoryBuilder.CreateUnaccounted(0);
                    output.Append("sh: unsupported option "u8);
                    output.Append(prefix);
                    output.Append(option.Bytes);
                    output.Append((byte)'\n');
                    return output.ToMemory();
                }
            }
        }
    }

    private readonly record struct ShSplit(
        ShSplitKind Kind,
        IReadOnlyList<string> OptionArguments,
        int RemainingStart,
        ReadOnlyMemory<byte> CommandText)
    {
        public static ShSplit NoScript(IReadOnlyList<string> optionArguments) =>
            new(ShSplitKind.NoScript, optionArguments, 0, ReadOnlyMemory<byte>.Empty);

        public static ShSplit File(IReadOnlyList<string> optionArguments, int remainingStart) =>
            new(ShSplitKind.File, optionArguments, remainingStart, ReadOnlyMemory<byte>.Empty);

        public static ShSplit Command(IReadOnlyList<string> optionArguments, ReadOnlyMemory<byte> commandText, int remainingStart) =>
            new(ShSplitKind.Command, optionArguments, remainingStart, commandText);

        public static ShSplit Stdin(IReadOnlyList<string> optionArguments, int remainingStart) =>
            new(ShSplitKind.Stdin, optionArguments, remainingStart, ReadOnlyMemory<byte>.Empty);
    }

    private enum ShSplitKind
    {
        NoScript,
        File,
        Command,
        Stdin
    }
}
