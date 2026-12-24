using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Displays two files side by side.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record SdiffArgs : ISideBySideOptions
{
    [Argument("Search for a smaller set of changes.", Short = 'd', Long = "minimal", AllowRepeated = true)]
    public bool Minimal { get; init; }

    [Argument("Prefer sparse comparison for large files.", Short = 'H', Long = "speed-large-files", AllowRepeated = true)]
    public bool SpeedLargeFiles { get; init; }

    [Argument("Suppress common lines.", Short = 's', Long = "suppress-common-lines", AllowRepeated = true)]
    public bool SuppressCommon { get; init; }

    [Argument("Maximum display width.", Short = 'w', Long = "width", ConsumeNextValueVerbatim = true)]
    public string[] Widths { get; init; } = [];

    [Argument("Treat binary inputs as text.", Short = 'a', Long = "text", AllowRepeated = true)]
    public bool Text { get; init; }

    [Argument("Expand tabs to spaces.", Short = 't', Long = "expand-tabs", AllowRepeated = true)]
    public bool ExpandTabs { get; init; }

    [Argument("Set the tab stop interval.", Long = "tabsize", ConsumeNextValueVerbatim = true)]
    public string[] TabSizes { get; init; } = [];

    [Argument("Show only the first column on common rows.", Short = 'l', Long = "left-column", AllowRepeated = true)]
    public bool LeftColumn { get; init; }

    [Argument("Ignore differences in case.", Short = 'i', Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }

    [Argument("Ignore changes consisting only of blank lines.", Short = 'B', Long = "ignore-blank-lines", AllowRepeated = true)]
    public bool IgnoreBlankLines { get; init; }

    [Argument("Strip a carriage return immediately before each input newline.", Long = "strip-trailing-cr", AllowRepeated = true)]
    public bool StripTrailingCr { get; init; }

    [Argument("Ignore changes in the amount of whitespace.", Short = 'b', Long = "ignore-space-change", AllowRepeated = true)]
    public bool IgnoreSpaceChange { get; init; }

    [Argument("Ignore all whitespace within each line.", Short = 'W', Long = "ignore-all-space", AllowRepeated = true)]
    public bool IgnoreAllSpace { get; init; }

    [Argument("Ignore whitespace at line ends.", Short = 'Z', Long = "ignore-trailing-space", AllowRepeated = true)]
    public bool IgnoreTrailingSpace { get; init; }

    [Argument("Ignore changes where every changed line matches a pattern.", Short = 'I', Long = "ignore-matching-lines", ConsumeNextValueVerbatim = true)]
    public string[] IgnoreMatchingLines { get; init; } = [];

    [Argument("Ignore changes in tab expansion.", Short = 'E', Long = "ignore-tab-expansion", AllowRepeated = true)]
    public bool IgnoreTabExpansion { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Formats a side-by-side line comparison.</summary>
public sealed class Sdiff : IShellTool
{
    private readonly SdiffArgs _args;
    private readonly SideBySideComparison _comparison;
    private readonly IUnixRegexEngine? _regexEngine;
    private readonly UnixRegexTextMode _textMode;
    private readonly FileDescriptor _stdErr;
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: sdiff [OPTION]... FILE1 FILE2
        Display a side-by-side comparison of two files.

          -s, --suppress-common-lines  omit equal rows
          -l, --left-column            show only the left column on common rows
          -i, --ignore-case            ignore differences in case
          -b, --ignore-space-change    ignore changes in amounts of space
          -W, --ignore-all-space       ignore all whitespace
          -Z, --ignore-trailing-space  ignore trailing whitespace
          -E, --ignore-tab-expansion   ignore tab expansion
          -B, --ignore-blank-lines     ignore changes containing only blank lines
          -I, --ignore-matching-lines=RE  ignore lines covered by basic expressions
              --strip-trailing-cr      strip CR immediately preceding LF
          -w, --width=NUM              maximum display width (default 130)
              --tabsize=NUM          set tab stops for comparison and output (default 8)
          -t, --expand-tabs            expand tabs to spaces
          -a, --text                   treat binary inputs as text
          -d, --minimal           search for a smaller set of changes
          -H, --speed-large-files prefer sparse comparison for large files
              --help  display this help and exit
        """);

    private Sdiff(CommandInvocation invocation, IReadOnlyList<TextInputOperand> operands, SdiffArgs args,
        DiffLayout layout, IUnixRegexEngine? engine, UnixRegexTextMode mode)
    {
        _args = args;
        _regexEngine = engine;
        _textMode = mode;
        _stdErr = invocation.StdErr;
        _comparison = new SideBySideComparison("sdiff", [], operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, args, layout);
    }

    public static IShellTool? TryParse(CommandInvocation invocation) => TryParse(invocation, null, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? engine, UnixRegexTextMode mode)
    {
        if (invocation.CommandName is not "sdiff" && !invocation.CommandName.EndsWith("/sdiff"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 2);
        }

        SdiffArgs args;
        try
        {
            if (!TextToolIO.TryGetUnixArguments(invocation,
                [('w', "width"), ('I', "ignore-matching-lines"), (null, "tabsize")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<SdiffArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"sdiff: {ex.Message}\n"), invocation, 2);
        }

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("sdiff: expected exactly two file operands\n"), invocation, 2);
        }

        if (!DiffLayout.TryParse(args.Widths, args.TabSizes, out var layout, out var error))
            return new Error(Utf8Text.Encode($"sdiff: {error}\n"), invocation, 2);
        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Sdiff(invocation, operands, args, layout, engine, mode);
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        new DiffComparison(_args, _comparison.TabSize, cancellationToken).RunAsync("sdiff", _regexEngine, _textMode, host.MemoryBudget,
            new ShellDiagnosticWriter(host, _stdErr), rules => _comparison.ExecuteAsync(host, rules, cancellationToken));
}
