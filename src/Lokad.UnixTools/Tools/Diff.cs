using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Compares two text files line by line.", AllowSingleDashLongOptions = false)]
public partial record DiffArgs : ISideBySideOptions
{
    [Argument("Search for a smaller set of changes.", Short = 'd', Long = "minimal", AllowRepeated = true)]
    public bool Minimal { get; init; }

    [Argument("Prefer sparse comparison for large files.", Short = 'H', Long = "speed-large-files", AllowRepeated = true)]
    public bool SpeedLargeFiles { get; init; }

    [Argument("Select normal output.", Long = "normal", AllowRepeated = true)]
    public bool Normal { get; init; }

    [Argument("Emit an RCS edit script.", Short = 'n', Long = "rcs", AllowRepeated = true)]
    public bool Rcs { get; init; }

    [Argument("Emit a reverse-order ed script.", Short = 'e', Long = "ed", AllowRepeated = true)]
    public bool Ed { get; init; }

    [Argument("Merge using conditional directives for NAME.", Short = 'D', Long = "ifdef", ConsumeNextValueVerbatim = true)]
    public string[] Defines { get; init; } = [];

    [Argument("Start line contents at a tab stop.", Short = 'T', Long = "initial-tab", AllowRepeated = true)]
    public bool InitialTab { get; init; }

    [Argument("Omit prefix whitespace on empty output lines.", Long = "suppress-blank-empty", AllowRepeated = true)]
    public bool SuppressBlankEmpty { get; init; }

    [Argument("Use uncolored pipe output.", Long = "color")]
    public IReadOnlyList<OptionalValue<string>> Colors { get; init; } = [];

    [Argument("Emit a unified diff.", Short = 'u', Long = "unified", AllowRepeated = true)]
    public bool Unified { get; init; }

    [Argument("Emit a unified diff with N context lines.", Short = 'U', Name = "N")]
    public int? Context { get; init; }

    [Argument("Emit a context diff.", Short = 'c', Long = "context", AllowRepeated = true)]
    public bool ContextFormat { get; init; }

    [Argument("Emit a context diff with N context lines.", Short = 'C', Name = "N")]
    public int? ContextLines { get; init; }

    [Argument("Report only whether files differ.", Short = 'q', Long = "brief", AllowRepeated = true)]
    public bool Brief { get; init; }

    [Argument("Treat binary inputs as text.", Short = 'a', Long = "text", AllowRepeated = true)]
    public bool Text { get; init; }

    [Argument("Report identical files.", Short = 's', Long = "report-identical-files", AllowRepeated = true)]
    public bool ReportIdentical { get; init; }

    [Argument("Ignore differences in case.", Short = 'i', Long = "ignore-case", AllowRepeated = true)]
    public bool IgnoreCase { get; init; }

    [Argument("Ignore changes consisting only of blank lines.", Short = 'B', Long = "ignore-blank-lines", AllowRepeated = true)]
    public bool IgnoreBlankLines { get; init; }

    [Argument("Use LABEL for an input name; repeat for the second input.", Short = 'L', Long = "label", Name = "LABEL")]
    public string[] Labels { get; init; } = [];

    [Argument("Strip a carriage return immediately before each input newline.", Long = "strip-trailing-cr", AllowRepeated = true)]
    public bool StripTrailingCr { get; init; }

    [Argument("Ignore changes in the amount of whitespace.", Short = 'b', Long = "ignore-space-change", AllowRepeated = true)]
    public bool IgnoreSpaceChange { get; init; }

    [Argument("Ignore all whitespace within each line.", Short = 'w', Long = "ignore-all-space", AllowRepeated = true)]
    public bool IgnoreAllSpace { get; init; }

    [Argument("Ignore whitespace at line ends.", Short = 'Z', Long = "ignore-trailing-space", AllowRepeated = true)]
    public bool IgnoreTrailingSpace { get; init; }

    [Argument("Ignore changes where every changed line matches a pattern.", Short = 'I', Long = "ignore-matching-lines", ConsumeNextValueVerbatim = true)]
    public string[] IgnoreMatchingLines { get; init; } = [];

    [Argument("Show the preceding C function in hunk headers.", Short = 'p', Long = "show-c-function", AllowRepeated = true)]
    public bool ShowCFunction { get; init; }

    [Argument("Show the last preceding line matching any supplied basic regular expression in hunk headers.",
        Short = 'F', Long = "show-function-line", ConsumeNextValueVerbatim = true)]
    public string[] ShowFunctionLine { get; init; } = [];

    [Argument("Ignore changes in tab expansion.", Short = 'E', Long = "ignore-tab-expansion", AllowRepeated = true)]
    public bool IgnoreTabExpansion { get; init; }

    [Argument("Show the files side by side.", Short = 'y', Long = "side-by-side", AllowRepeated = true)]
    public bool SideBySide { get; init; }

    [Argument("Set the side-by-side display width.", Short = 'W', Long = "width", ConsumeNextValueVerbatim = true)]
    public string[] Widths { get; init; } = [];

    [Argument("Omit common rows in side-by-side output.", Long = "suppress-common-lines", AllowRepeated = true)]
    public bool SuppressCommon { get; init; }

    [Argument("Print only the first column on common rows.", Long = "left-column", AllowRepeated = true)]
    public bool LeftColumn { get; init; }

    [Argument("Expand tabs to spaces.", Short = 't', Long = "expand-tabs", AllowRepeated = true)]
    public bool ExpandTabs { get; init; }

    [Argument("Set the tab stop interval.", Long = "tabsize", ConsumeNextValueVerbatim = true)]
    public string[] TabSizes { get; init; } = [];

    [Argument("Treat one absent file as empty.", Short = 'N', Long = "new-file", AllowRepeated = true)]
    public bool NewFile { get; init; }

    [Argument("Treat an absent first file as empty.", Long = "unidirectional-new-file", AllowRepeated = true)]
    public bool UnidirectionalNewFile { get; init; }

    [Argument("Begin at NAME in the top-level directories.", Short = 'S', Long = "starting-file", ConsumeNextValueVerbatim = true)]
    public string[] StartingFiles { get; init; } = [];

    [Argument("Pair names without regard to case.", Long = "ignore-file-name-case", AllowRepeated = true)]
    public bool IgnoreFileNameCase { get; init; }

    [Argument("Pair names case sensitively.", Long = "no-ignore-file-name-case", AllowRepeated = true)]
    public bool NoIgnoreFileNameCase { get; init; }

    internal TextInputErrorMode InputMode(IReadOnlyList<TextInputOperand> operands) =>
        NewFile || UnidirectionalNewFile && operands[0].Resolution is
            { Error.Kind: OperationErrorKind.NotFound } or { Error: null, Info.Kind: FilePathKind.Missing }
            ? TextInputErrorMode.EmptyMissing : TextInputErrorMode.Report;

    [Argument("Compare subdirectories recursively.", Short = 'r', Long = "recursive", AllowRepeated = true)]
    public bool Recursive { get; init; }

    [Argument("Skip names matching PATTERN.", Short = 'x', Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Exclude { get; init; } = [];

    [Argument("Read exclusion patterns from FILE.", Short = 'X', Long = "exclude-from", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] ExcludeFrom { get; init; } = [];

    [Argument("Format every line.", Long = "line-format", ConsumeNextValueVerbatim = true)]
    public string[] LineFormats { get; init; } = [];

    [Argument("Format removed lines.", Long = "old-line-format", ConsumeNextValueVerbatim = true)]
    public string[] OldLineFormats { get; init; } = [];

    [Argument("Format added lines.", Long = "new-line-format", ConsumeNextValueVerbatim = true)]
    public string[] NewLineFormats { get; init; } = [];

    [Argument("Format common lines.", Long = "unchanged-line-format", ConsumeNextValueVerbatim = true)]
    public string[] CommonLineFormats { get; init; } = [];

    [Argument("Compare this file to every operand.", Long = "from-file", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] FromFiles { get; init; } = [];

    [Argument("Compare every operand to this file.", Long = "to-file", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] ToFiles { get; init; } = [];

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Compares two VFS-backed text inputs.</summary>
public sealed partial class Diff : IShellTool
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        TextToolIO.GnuOptionNames<DiffArgs>("changed-group-format", "horizon-lines", "new-group-format",
        "no-dereference", "old-group-format", "paginate", "palette", "unchanged-group-format"));

    // Keep option names aligned with Lokad.Cli's argument metadata.
    private static readonly ReadOnlyMemory<byte>[] LongOptions = typeof(DiffArgs).GetProperties()
        .Select(property => property.GetCustomAttribute<ArgumentAttribute>()?.Long)
        .OfType<string>().Select(name => Utf8Text.Encode(name)).ToArray();
    private static readonly byte[] ShortFlags = typeof(DiffArgs).GetProperties()
        .Where(property => property.PropertyType == typeof(bool))
        .Select(property => property.GetCustomAttribute<ArgumentAttribute>()?.Short)
        .OfType<char>().Where(name => name != '\0').Select(name => (byte)name).ToArray();
    private sealed class LinePrefixes(string separator)
    {
        public readonly ReadOnlyMemory<byte> UnifiedSpace = Utf8Text.Encode(separator);
        public readonly ReadOnlyMemory<byte> UnifiedRemoved = Utf8Text.Encode(separator == " " ? "-" : "-\t");
        public readonly ReadOnlyMemory<byte> UnifiedAdded = Utf8Text.Encode(separator == " " ? "+" : "+\t");
        public readonly ReadOnlyMemory<byte> Space = Utf8Text.Encode(" " + separator);
        public readonly ReadOnlyMemory<byte> Changed = Utf8Text.Encode("!" + separator);
        public readonly ReadOnlyMemory<byte> Removed = Utf8Text.Encode("-" + separator);
        public readonly ReadOnlyMemory<byte> Added = Utf8Text.Encode("+" + separator);
        public readonly ReadOnlyMemory<byte> Deleted = Utf8Text.Encode("<" + separator);
        public readonly ReadOnlyMemory<byte> Inserted = Utf8Text.Encode(">" + separator);
    }

    private static readonly LinePrefixes Spaced = new(" ");
    private static readonly LinePrefixes Tabbed = new("\t");
    private static readonly ReadOnlyMemory<byte> NormalSeparator = Utf8Text.Encode("---\n");
    private static readonly ReadOnlyMemory<byte> UnifiedOriginalPrefix = Utf8Text.Encode("--- ");
    private static readonly ReadOnlyMemory<byte> UnifiedCurrentPrefix = Utf8Text.Encode("+++ ");
    private static readonly ReadOnlyMemory<byte> UnifiedHunkOriginalPrefix = Utf8Text.Encode("@@ -");
    private static readonly ReadOnlyMemory<byte> UnifiedHunkCurrentPrefix = Utf8Text.Encode(" +");
    private static readonly ReadOnlyMemory<byte> UnifiedHunkSuffix = Utf8Text.Encode(" @@");
    private static readonly ReadOnlyMemory<byte> MissingNewlineMarker =
        Utf8Text.Encode("\\ No newline at end of file\n");
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: diff [OPTION]... FILES
        Compare two files line by line.

              --normal               select normal output
              --color[=WHEN]         accept auto or never for pipe output
              --suppress-blank-empty omit prefix whitespace on empty output lines
          -p, --show-c-function        show the preceding C function in context or unified output
          -F, --show-function-line=RE  include the last matching line before each hunk
          -T, --initial-tab          align line contents with an initial tab
          -u, --unified[=N]  output a unified diff with N context lines (default 3)
          -U N, -UN     output a unified diff with N context lines (N >= 0)
          -c, --context[=N]   output both sides with N context lines (default 3)
          -C N, -CN          select context format with N lines of context
          -n, --rcs                emit an RCS edit script
          -e, --ed                 emit a reverse-order ed script
          -D, --ifdef=NAME         merge with conditional directives
          -q, --brief    report only when files differ
          -a, --text                 treat binary inputs as text
          -s, --report-identical-files  report identical files
          -i, --ignore-case          ignore differences in case
          -B, --ignore-blank-lines   ignore changes consisting only of blank lines
          -I, --ignore-matching-lines=RE  ignore changes entirely covered by the supplied BREs
          -E, --ignore-tab-expansion  ignore changes in tab expansion
          -y, --side-by-side          display lines in two columns
          -W, --width=NUM             set the side-by-side width (default 130)
              --suppress-common-lines omit equal side-by-side rows
              --left-column           show only the left column on common rows
              --tabsize=NUM          set tab stops for comparison and output (default 8)
          -t, --expand-tabs           expand tabs to spaces
          -N, --new-file             treat one missing file as empty
              --unidirectional-new-file  treat an absent first file as empty
          -S, --starting-file=NAME   start the top-level directory comparison at NAME
              --ignore-file-name-case  pair directory names ignoring case
              --no-ignore-file-name-case  restore case-sensitive pairing
              --from-file=FILE        compare FILE to each operand
              --to-file=FILE          compare each operand to FILE
              --line-format=FMT       format each line (%L with LF if present, %l without,
                                      %% percent, %dn line number, e.g. %03dn)
              --old-line-format=FMT   format removed lines
              --new-line-format=FMT   format added lines
              --unchanged-line-format=FMT format common lines
          -r, --recursive            compare subdirectories recursively
          -x, --exclude=PATTERN      skip matching directory entry names
          -X, --exclude-from=FILE    read exclusion patterns, one per line
          -L, --label LABEL           use LABEL for an input name; repeat for the second input
              --strip-trailing-cr     strip a carriage return before each input newline
          -b, --ignore-space-change   ignore changes in the amount of whitespace
          -w, --ignore-all-space      ignore all whitespace within each line
          -Z, --ignore-trailing-space ignore whitespace at line ends
          -d, --minimal           search for a smaller set of changes
          -H, --speed-large-files prefer sparse comparison for large files
              --help     display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly DiffArgs _args;
    private readonly DiffLayout _layout;
    private readonly LineFormats? _formats;
    private readonly IReadOnlyList<TextInputOperand> _excludeFiles;
    private readonly record struct CommandWords(IReadOnlyList<ShellValue> Arguments, IReadOnlyList<int> FileIndices);
    private readonly record struct FixedOperand(TextInputOperand Input, bool FromFile);
    private readonly FixedOperand? _fixedOperand;
    private readonly CommandWords _command;
    private readonly IUnixRegexEngine? _regexEngine;
    private readonly UnixRegexTextMode _textMode;

    private Diff(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        DiffArgs args,
        LineFormats? formats,
        FixedOperand? fixedOperand,
        IReadOnlyList<TextInputOperand> excludeFiles,
        CommandWords command,
        DiffLayout layout,
        IUnixRegexEngine? regexEngine,
        UnixRegexTextMode textMode)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        _formats = formats;
        _fixedOperand = fixedOperand;
        _layout = layout;
        _excludeFiles = excludeFiles;
        _command = command;
        _regexEngine = regexEngine;
        _textMode = textMode;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) => TryParse(invocation, null, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? regexEngine, UnixRegexTextMode textMode)
    {
        if (invocation.CommandName is not "diff" && !invocation.CommandName.EndsWith("/diff"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 2);
        }

        int? requestedContext = null;
        int? requestedTraditional = null;
        var fileIndices = new List<int>();
        var ignoreFileNameCase = false;
        DiffArgs args;
        try
        {
            if (!TryTokenizeArguments(out var arguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.ParseTokenized<DiffArgs>(arguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"diff: {ex.Message}\n"), invocation, 2);
        }

        if (args.Unified)
            requestedContext = Math.Max(3, requestedContext ?? 0);

        if (args.ContextFormat)
            requestedTraditional = Math.Max(3, requestedTraditional ?? 0);
        foreach (var color in args.Colors)
            if (color.TryGetValue(out var when) && when is not ("never" or "auto"))
                return new Error("diff: unsupported color option\n"u8.ToArray(), invocation, 2);
        if (!LineFormats.TryCreate(args, invocation, out var formats, out var formatError))
            return new Error(formatError, invocation, 2);
        var styles = (requestedContext.HasValue ? 1 : 0) + (requestedTraditional.HasValue ? 1 : 0)
            + (args.SideBySide ? 1 : 0) + (args.Normal ? 1 : 0)
            + (args.Ed ? 1 : 0) + (args.Rcs ? 1 : 0) + (args.Defines.Length != 0 || formats != null ? 1 : 0);
        if (styles == 0 && args.ShowCFunction)
            requestedTraditional = 3;
        if (styles > 1)
            return new Error("diff: conflicting output style options\n"u8.ToArray(), invocation, 2);
        if (args.Defines.Any(define => define != args.Defines[0]))
            return new Error("diff: conflicting -D option values\n"u8.ToArray(), invocation, 2);
        if (!DiffLayout.TryParse(args.Widths, args.TabSizes, out var layout, out var error))
            return new Error(Utf8Text.Encode($"diff: {error}\n"), invocation, 2);

        if (args.StartingFiles.Any(name => name != args.StartingFiles[0]))
            return new Error("diff: conflicting -S option values\n"u8.ToArray(), invocation, 2);
        if (args.Labels.Length > 2)
            return new Error(Utf8Text.Encode("diff: too many file label options\n"), invocation, 2);

        FixedOperand? fixedOperand = null;
        if (args.FromFiles.Length != 0 || args.ToFiles.Length != 0)
        {
            var from = args.FromFiles.Length != 0;
            var files = from ? args.FromFiles : args.ToFiles;
            if (from && args.ToFiles.Length != 0 || files.Any(path => path.Raw != files[0].Raw))
                return new Error("diff: conflicting --from-file or --to-file options\n"u8.ToArray(), invocation, 2);
            fixedOperand = new FixedOperand(TextToolIO.ResolveOperands([files[0]], invocation.CurrentDirectory)[0], from);
        }
        else if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("diff: expected exactly two file operands\n"), invocation, 2);
        }

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Diff(
            operands,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            args with
            {
                IgnoreFileNameCase = ignoreFileNameCase,
                Unified = requestedContext.HasValue,
                ContextFormat = requestedTraditional.HasValue,
                Context = requestedContext ?? requestedTraditional
            }, formats, fixedOperand, TextToolIO.ResolveOperands(args.ExcludeFrom, invocation.CurrentDirectory),
            new CommandWords(invocation.Arguments, fileIndices),
            layout, regexEngine, textMode);

        // Read label values verbatim, then let Lokad.Cli bind and validate the options.
        bool TryTokenizeArguments(out TokenizedArguments arguments, out ReadOnlyMemory<byte> error)
        {
            var tokens = new List<ITokenizedArguments>();
            arguments = new TokenizedArguments(tokens);
            error = ReadOnlyMemory<byte>.Empty;
            var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
            var shortOptions = new StringBuilder();
            static bool NeedsValue(byte name) => name is (byte)'L' or (byte)'U' or (byte)'C'
                or (byte)'I' or (byte)'F' or (byte)'W' or (byte)'D' or (byte)'x' or (byte)'X' or (byte)'S';

            while (parser.TryRead(LongOptions, out var item))
            {
                TextToolIO.ExpandLongOption(ref item, LongNames);
                if (item.Kind == CommandLineOptionKind.ShortOption && !NeedsValue(item.ShortName))
                {
                    if (!invocation.TryChargeArgumentCopies(1, out error))
                        return false;
                    shortOptions.Append((char)item.ShortName);
                    continue;
                }

                FlushShortOptions();
                if (item.Kind == CommandLineOptionKind.Argument)
                {
                    if (!invocation.TryDecodeArgument(item.ArgumentValue, out var operand, out error))
                        return false;
                    // Preserve original option words for the directory diff preamble.
                    if (tokens.Count == 0 || tokens[^1] is not ShortArgSet flags || !flags.Options.Contains('U'))
                    {
                        fileIndices.Add(parser.ArgumentsConsumed - 1);
                    }
                    tokens.Add(new ValueArg(operand));
                    continue;
                }

                var shortOption = item.Kind == CommandLineOptionKind.ShortOption;
                var rawValue = item.Value;
                var hasValue = item.HasValue;
                if (shortOption && NeedsValue(item.ShortName))
                {
                    hasValue = parser.TryReadShortGroupRemainder(out rawValue);
                    // Let Lokad.Cli bind standalone -U and flag groups such as -Uq to the next value.
                    if (item.ShortName == (byte)'U' && rawValue.Bytes.Span.IndexOfAnyExcept(ShortFlags) < 0)
                    {
                        if (!invocation.TryChargeArgumentCopies(1L + rawValue.Bytes.Length, out error))
                            return false;
                        shortOptions.Append('U');
                        foreach (var name in rawValue.Bytes.Span)
                            shortOptions.Append((char)name);
                        FlushShortOptions();
                        continue;
                    }
                    if (!hasValue)
                        hasValue = parser.TryReadRaw(out rawValue);
                }
                else if (!shortOption && !hasValue && (item.LongName.Bytes.Span.SequenceEqual("label"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("ignore-matching-lines"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("show-function-line"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("tabsize"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("starting-file"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("exclude"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("exclude-from"u8)
                    || item.LongName.Bytes.Span.EndsWith("line-format"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("from-file"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("to-file"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("ifdef"u8)
                    || item.LongName.Bytes.Span.SequenceEqual("width"u8)))
                    hasValue = parser.TryReadRaw(out rawValue);

                var value = string.Empty;
                if (hasValue && !invocation.TryDecodeArgument(rawValue, out value, out error))
                    return false;

                if (shortOption)
                {
                    var name = (char)item.ShortName;
                    tokens.Add(hasValue ? new ShortArgWithValue(name, value) : new ShortArgSet(name.ToString()));
                }
                else
                {
                    if (!invocation.TryDecodeArgument(item.LongName, out var name, out error))
                        return false;
                    if (name is "ignore-file-name-case" or "no-ignore-file-name-case")
                    {
                        if (hasValue)
                        {
                            error = Utf8Text.Encode($"diff: option '--{name}' does not accept a value\n");
                            return false;
                        }
                        ignoreFileNameCase = name == "ignore-file-name-case";
                        continue;
                    }
                    if (hasValue && name is "unified" or "context")
                        tokens.Add(new ShortArgWithValue(name == "unified" ? 'U' : 'C', value));
                    else
                        tokens.Add(hasValue ? new LongArgWithValue(name, value) : new LongArg(name));
                }
            }
            FlushShortOptions();

            // diffutils keeps the largest context requested by any occurrence.
            for (var index = 0; index < tokens.Count; index++)
            {
                var raw = tokens[index] switch
                {
                    ShortArgWithValue { Name: 'U' or 'C' } option => option.Value,
                    ShortArgSet flags when flags.Options.Contains('U') && index + 1 < tokens.Count
                        && tokens[index + 1] is ValueArg next => next.Value,
                    _ => null
                };
                if (raw == null)
                    continue;
                if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                {
                    error = Utf8Text.Encode("diff: invalid context length\n");
                    return false;
                }
                if (tokens[index] is ShortArgWithValue { Name: 'C' })
                    requestedTraditional = Math.Max(requestedTraditional ?? 0, length);
                else
                    requestedContext = Math.Max(requestedContext ?? 0, length);
            }
            return true;

            void FlushShortOptions()
            {
                if (shortOptions.Length == 0)
                    return;
                tokens.Add(new ShortArgSet(shortOptions.ToString()));
                shortOptions.Clear();
            }
        }
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        new DiffComparison(_args, _layout.TabSize, cancellationToken).RunAsync("diff", _regexEngine, _textMode, host.MemoryBudget,
            new ShellDiagnosticWriter(host, _stdErr), rules => CompareAsync(host, rules, cancellationToken));

    // One heading per file pair. Copy just the printable prefix before the input window is reused.
    private sealed class FunctionHeading(DiffComparison rules, bool showCFunction, UnixRegexTextMode textMode)
    {
        private readonly byte[] _text = new byte[40];
        private int? _length;
        private int _scanned;

        public bool Consider(DelimitedRecord record)
        {
            var line = rules.Comparer.GetLineContent(record);
            if (!(showCFunction && StartsFunction(line.Span)) && !rules.MatchesFunction(line))
                return false;

            var trimmed = line.Span.TrimStart(" \t\v\f\r"u8);
            var heading = trimmed[..Math.Min(trimmed.Length, _text.Length)].TrimEnd(" \t\v\f\r"u8);
            heading.CopyTo(_text);
            _length = heading.Length;
            return true;
        }

        // GNU -p looks at the first character, before trimming the heading.
        private bool StartsFunction(ReadOnlySpan<byte> line)
        {
            if (line.IsEmpty)
                return false;
            if (line[0] < 128)
                return line[0] is (byte)'_' or (byte)'$' || char.IsAsciiLetter((char)line[0]);
            return textMode == UnixRegexTextMode.Utf8 &&
                Rune.DecodeFromUtf8(line, out var first, out _) == System.Buffers.OperationStatus.Done &&
                Rune.IsLetter(first);
        }

        public ReadOnlyMemory<byte>? Before(IReadOnlyList<DelimitedRecord> original, int start, CancellationToken token)
        {
            // Search backwards only as far as the preceding hunk's search boundary.
            for (var index = start - 1; index >= _scanned; index--)
            {
                token.ThrowIfCancellationRequested();
                if (Consider(original[index]))
                    break;
            }
            _scanned = start;
            if (_length is not { } length)
                return null;
            return _text.AsMemory(0, length);
        }
    }

    private async Task<int> CompareFilesAsync(IShellHost host, DiffComparison rules,
        IReadOnlyList<TextInputOperand> operands, ShellOutputBuffer output, ReadOnlyMemory<byte> command,
        CancellationToken cancellationToken)
    {
        var binary = false;
        if (_args.SideBySide && !_args.Brief)
        {
            var sideBySide = new SideBySideComparison("diff", _args.Labels, operands, _stdIn, _stdOut, _stdErr, _args, _layout);
            var status = await sideBySide.ExecuteAsync(host, rules, output, command, cancellationToken).ConfigureAwait(false);
            return status == 0 ? await ReportComparisonAsync(equal: true).ConfigureAwait(false) : status;
        }
        var merge = !_args.Brief && (_args.Defines.Length != 0 || _formats != null);
        var ed = !_args.Brief && _args.Ed;
        if (!merge && TextToolIO.ReferToSameStandardInput(operands))
            return await ReportComparisonAsync(equal: true).ConfigureAwait(false);

        var comparer = rules.Comparer;
        using var budget = new TextDiffMemoryBudget(host.MemoryBudget);
        var inputs = await TextToolIO.OpenInputsAsync(
                host,
                operands,
                _stdIn,
                _stdOut,
                _stdErr,
                "diff",
                _args.InputMode(operands),
                budget.Reserve,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 2;
        }

        var failed = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var heading = !_args.Brief && _args.Context.HasValue && (_args.ShowCFunction || _args.ShowFunctionLine.Length > 0)
            ? new FunctionHeading(rules, _args.ShowCFunction, _textMode) : null;
        var contextCount = _args.Brief ? 0 : _args.Context ?? 0;
        List<DelimitedRecord> original = [];
        List<DelimitedRecord> current = [];
        var originalOffset = 0;
        var currentOffset = 0;
        TextInputFailure? closeFailure = null;
        int? earlyExitCode;
        try
        {
            var compareBytes = _args.Brief && !rules.FoldsLines && !rules.CanIgnore;
            var mode = compareBytes ? DiffInputMode.CompareBytes
                : _args.Text ? DiffInputMode.ForceText : DiffInputMode.DetectBinary;
            var comparison = await TextToolIO.TryCompareAsBytesAsync(host, inputs, mode, _stdErr, "diff",
                cancellationToken).ConfigureAwait(false);
            binary = comparison.HasValue && mode == DiffInputMode.DetectBinary;
            failed = comparison == ByteComparisonKind.Incomplete;
            earlyExitCode = comparison switch
            {
                null => await ReadInputsAsync().ConfigureAwait(false),
                ByteComparisonKind.Incomplete => 2,
                ByteComparisonKind.Equal => 0,
                _ => 1
            };
        }
        catch (MemoryBudgetExceededException exception)
        {
            failed = true;
            await host.WriteAsync(_stdErr, Utf8Text.Encode(exception.Message), cancellationToken).ConfigureAwait(false);
            return 2;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs,
                operationFailed: failed || TextToolIO.HasReadFailure(inputs)).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("diff", closed.Input.DisplayName, closed.Error), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        if (earlyExitCode is { } exitCode)
            return exitCode == 2 ? 2 : await ReportComparisonAsync(exitCode == 0).ConfigureAwait(false);

        async Task<int?> ReadInputsAsync()
        {
            var retainedContext = new Queue<DelimitedRecord>();
            // Traditional context output needs both original spellings of comparison-equal lines.
            var rightContext = _args.ContextFormat && contextCount > 0 ? new Queue<DelimitedRecord>() : null;
            var retainedContextBytes = 0L;
            var commonPrefixCount = 0;
            var left = await inputs[0].ReadRecordAsync().ConfigureAwait(false);
            var sharedInput = inputs[0] == inputs[1];
            var right = sharedInput ? null : await inputs[1].ReadRecordAsync().ConfigureAwait(false);
            // Conditional output includes the entire common prefix. Keep an
            // unterminated ed tail for its diagnostic even if both files agree.
            while (!merge && left is { } leftRecord && (!ed || leftRecord.HasTerminator)
                   && right is { } rightRecord
                   && comparer.Equals(leftRecord, rightRecord))
            {
                if (rules.FoldsLines && !_args.Minimal)
                    budget.ObservePrefix(leftRecord, rightRecord, rules.Comparer);
                cancellationToken.ThrowIfCancellationRequested();
                commonPrefixCount++;
                var retainedBytes = GetReadMemory(leftRecord, contextCount > 0) + GetReadMemory(rightRecord, rightContext != null);
                if (contextCount > 0)
                {
                    if (retainedContext.Count == contextCount)
                    {
                        var released = retainedContext.Dequeue();
                        heading?.Consider(released);
                        retainedContextBytes -= GetContextMemoryBytes(released);
                        if (rightContext != null)
                            retainedContextBytes -= GetContextMemoryBytes(rightContext.Dequeue());
                    }
                    retainedContextBytes += GetContextMemoryBytes(leftRecord);
                    if (rightContext != null)
                        retainedContextBytes += GetContextMemoryBytes(rightRecord);
                    retainedBytes += retainedContextBytes;
                }
                else
                    heading?.Consider(leftRecord);
                var count = contextCount > 0 ? retainedContext.Count + 1 : 0;
                budget.ResetForStreamingPrefix(retainedBytes, rightContext != null ? count * 2 : count);
                if (contextCount > 0)
                {
                    retainedContext.Enqueue(Retain(leftRecord));
                    rightContext?.Enqueue(Retain(rightRecord));
                }

                // Copy short slices so a single line does not hold a whole read window.
                static DelimitedRecord Retain(DelimitedRecord record) =>
                    record.Content.Length < DelimitedRecordReader.RawReadBufferSize
                        ? record with { Content = record.Content.ToArray() } : record;

                static long GetReadMemory(DelimitedRecord record, bool retain) =>
                    retain && record.Content.Length >= DelimitedRecordReader.RawReadBufferSize
                        ? 0 : DelimitedRecordReader.GetRetainedMemoryBytes(record.Content);

                left = await inputs[0].ReadRecordAsync().ConfigureAwait(false);
                right = await inputs[1].ReadRecordAsync().ConfigureAwait(false);
            }

            if (!left.HasValue && !right.HasValue)
                return await TextToolIO.ReportRecordReadFailuresAsync(
                    host, inputs, _stdErr, "diff", cancellationToken).ConfigureAwait(false) ? 2 : 0;

            if (_args.Brief && !rules.CanIgnore)
                return await TextToolIO.ReportRecordReadFailuresAsync(
                    host, inputs, _stdErr, "diff", cancellationToken).ConfigureAwait(false) ? 2 : 1;

            var retainedContextCount = retainedContext.Count;
            originalOffset = commonPrefixCount - retainedContextCount;
            currentOffset = originalOffset;
            budget.ReserveRecords(2 * retainedContextCount);
            original = [.. retainedContext];
            current = [.. rightContext ?? retainedContext];
            await TextToolIO.ReadRemainingRecordsAsync(
                    inputs[0],
                    inputs[1],
                    left,
                    right,
                    original,
                    current,
                    budget)
                .ConfigureAwait(false);
            if (sharedInput)
                current = original;
            if (await TextToolIO.ReportRecordReadFailuresAsync(
                    host, inputs, _stdErr, "diff", cancellationToken).ConfigureAwait(false))
                return 2;
            return null;
        }

        var incompleteEd = false;
        if (ed)
        {
            await TerminateAsync(original, 0).ConfigureAwait(false);
            await TerminateAsync(current, 1).ConfigureAwait(false);

            async ValueTask TerminateAsync(List<DelimitedRecord> lines, int side)
            {
                if (lines.Count == 0 || lines[^1].HasTerminator)
                    return;
                incompleteEd = true;
                lines[^1] = lines[^1] with { HasTerminator = true };
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("diff", DisplayName(side),
                    new OperationError("No newline at end of file\n\n")), cancellationToken).ConfigureAwait(false);
            }
        }

        var operations = SequenceDiff.BuildOperations(
            original,
            current,
            comparer,
            DelimitedRecordEqualityComparer.Exact,
            budget.PrefixValues,
            rules.CanIgnore ? rules.IgnoreLine : null,
            _args.Minimal,
            _args.SpeedLargeFiles,
            cancellationToken);

        if (!merge && rules.IgnoreChanges(operations, 0, operations.Count))
            return incompleteEd ? 2 : await ReportComparisonAsync(equal: true).ConfigureAwait(false);
        if (_args.Brief)
            return await ReportComparisonAsync(equal: false).ConfigureAwait(false);

        if (!command.IsEmpty)
            await WriteCommandAsync(output, command, DisplayName(0), DisplayName(1)).ConfigureAwait(false);
        var prefixes = _args.InitialTab ? Tabbed : Spaced;
        var textWriter = _args.ExpandTabs ? new DiffTextWriter(output, int.MaxValue, true, _layout.TabSize, cancellationToken) : null;
        if (ed || _args.Rcs || merge)
        {
            var changed = await WriteScriptAsync(output, operations, originalOffset, rules,
                line => WriteRecordAsync(output, line, default), textWriter, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            if (incompleteEd || output.Result.IsError)
                return 2;
            return changed ? 1 : await ReportComparisonAsync(equal: true).ConfigureAwait(false);
        }
        if (_args.ContextFormat)
            await FormatContextAsync().ConfigureAwait(false);
        else if (_args.Unified)
        {
            await FormatUnifiedAsync(
                    output,
                    operations,
                    originalOffset,
                    currentOffset,
                    contextCount,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await FormatNormalAsync(
                    output,
                    operations,
                    originalOffset,
                    currentOffset,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : 1;

        ReadOnlyMemory<byte> DisplayName(int index) =>
            index < _args.Labels.Length ? Utf8Text.Encode(_args.Labels[index])
                : operands[index].Path?.Display ?? Utf8Text.Encode("-");

        async ValueTask WriteHeaderNameAsync(int index)
        {
            var display = DisplayName(index);
            await output.WriteAsync(index < _args.Labels.Length ? display : HeaderPath(display)).ConfigureAwait(false);
            if (index < _args.Labels.Length || inputs[index].ModifiedAt is not { } modified)
                return;
            // diffutils 3.12 uses the epoch for both timestamps if the
            // original operand is absent under -N.
            var time = inputs[0].IsAbsent ? DateTimeOffset.UnixEpoch : modified.ToUniversalTime();
            await output.WriteUtf8Async(time.ToString("\tyyyy-MM-dd HH:mm:ss.fffffff00 +0000",
                CultureInfo.InvariantCulture).AsMemory()).ConfigureAwait(false);
        }

        ReadOnlyMemory<byte> SummaryName(int index) =>
            index < _args.Labels.Length ? DisplayName(index) : UnixPathFormatting.ListingName(DisplayName(index), ListingStyle.Shell, false);

        async ValueTask<int> ReportComparisonAsync(bool equal)
        {
            if (equal && !_args.ReportIdentical)
                return 0;
            var message = equal ? ComparisonMessage.Identical
                : binary && !_args.Brief ? ComparisonMessage.BinaryDifference : ComparisonMessage.Different;
            return await TextToolIO.ReportComparisonAsync(output, SummaryName(0), SummaryName(1), message)
                .ConfigureAwait(false);
        }

        static long GetContextMemoryBytes(DelimitedRecord record) =>
            record.Content.Length < DelimitedRecordReader.RawReadBufferSize
                ? record.Content.Length
                : DelimitedRecordReader.GetRetainedMemoryBytes(record.Content);

        async Task FormatNormalAsync(
            ShellOutputBuffer output,
            IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations,
            int originalOffset,
            int currentOffset,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = 0;
            while (output.IsOpen && index < operations.Count)
            {
                while (index < operations.Count && operations[index].Kind == SequenceDiffKind.Equal)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    index++;
                }

                if (index >= operations.Count)
                {
                    break;
                }

                var hunkStart = index;
                while (index < operations.Count && operations[index].Kind != SequenceDiffKind.Equal)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    index++;
                }

                if (rules.IgnoreChanges(operations, hunkStart, index))
                    continue;

                var deletedCount = 0;
                var insertedCount = 0;
                var firstDeletedIndex = -1;
                var firstInsertedIndex = -1;
                for (var operationIndex = hunkStart; operationIndex < index; operationIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var operation = operations[operationIndex];
                    if (operation.Kind == SequenceDiffKind.Delete)
                    {
                        firstDeletedIndex = firstDeletedIndex < 0 ? operationIndex : firstDeletedIndex;
                        deletedCount++;
                    }
                    else if (operation.Kind == SequenceDiffKind.Insert)
                    {
                        firstInsertedIndex = firstInsertedIndex < 0 ? operationIndex : firstInsertedIndex;
                        insertedCount++;
                    }
                }

                var first = operations[hunkStart];

                if (deletedCount > 0 && insertedCount > 0)
                {
                    await WriteRangeAsync(
                            operations[firstDeletedIndex].OriginalIndex + originalOffset + 1,
                            deletedCount)
                        .ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'c').ConfigureAwait(false);
                    await WriteRangeAsync(
                            operations[firstInsertedIndex].CurrentIndex + currentOffset + 1,
                            insertedCount)
                        .ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await WriteRecordsAsync(
                            output,
                            operations,
                            hunkStart,
                            index,
                            SequenceDiffKind.Delete,
                            prefixes.Deleted,
                            cancellationToken)
                        .ConfigureAwait(false);
                    await output.WriteAsync(NormalSeparator).ConfigureAwait(false);
                    await WriteRecordsAsync(
                            output,
                            operations,
                            hunkStart,
                            index,
                            SequenceDiffKind.Insert,
                            prefixes.Inserted,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else if (deletedCount > 0)
                {
                    await WriteRangeAsync(
                            operations[firstDeletedIndex].OriginalIndex + originalOffset + 1,
                            deletedCount)
                        .ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'d').ConfigureAwait(false);
                    await output.WriteIntegerAsync(first.CurrentIndex + currentOffset).ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await WriteRecordsAsync(
                            output,
                            operations,
                            hunkStart,
                            index,
                            SequenceDiffKind.Delete,
                            prefixes.Deleted,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await output.WriteIntegerAsync(first.OriginalIndex + originalOffset).ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'a').ConfigureAwait(false);
                    await WriteRangeAsync(
                            operations[firstInsertedIndex].CurrentIndex + currentOffset + 1,
                            insertedCount)
                        .ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await WriteRecordsAsync(
                            output,
                            operations,
                            hunkStart,
                            index,
                            SequenceDiffKind.Insert,
                            prefixes.Inserted,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            async ValueTask WriteRangeAsync(int start, int count)
            {
                await output.WriteIntegerAsync(start).ConfigureAwait(false);
                if (count == 1)
                    return;

                await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                await output.WriteIntegerAsync(start + count - 1).ConfigureAwait(false);
            }
        }

        async ValueTask EndHunkHeaderAsync(SequenceDiffHunk range)
        {
            if (heading?.Before(original, operations[range.Start].OriginalIndex, cancellationToken) is { } title)
            {
                await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
                await output.WriteAsync(title).ConfigureAwait(false);
            }
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }

        async Task FormatContextAsync()
        {
            await output.WriteUtf8Async("*** ".AsMemory()).ConfigureAwait(false);
            await WriteHeaderNameAsync(0).ConfigureAwait(false);
            await output.WriteUtf8Async("\n--- ".AsMemory()).ConfigureAwait(false);
            await WriteHeaderNameAsync(1).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            foreach (var range in SequenceDiff.BuildHunks(operations, contextCount, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!output.IsOpen)
                    break;
                var end = range.Start + range.Length;
                if (rules.IgnoreChanges(operations, range.Start, end))
                    continue;

                await output.WriteUtf8Async("***************".AsMemory()).ConfigureAwait(false);
                await EndHunkHeaderAsync(range).ConfigureAwait(false);
                await output.WriteUtf8Async("*** ".AsMemory()).ConfigureAwait(false);
                await SideAsync(range.OriginalStart + originalOffset, range.OriginalCount, SequenceDiffKind.Delete)
                    .ConfigureAwait(false);
                await output.WriteUtf8Async("--- ".AsMemory()).ConfigureAwait(false);
                await SideAsync(range.CurrentStart + currentOffset, range.CurrentCount, SequenceDiffKind.Insert)
                    .ConfigureAwait(false);

                async Task SideAsync(int start, int count, SequenceDiffKind side)
                {
                    await output.WriteIntegerAsync(start).ConfigureAwait(false);
                    if (count > 1)
                    {
                        await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                        await output.WriteIntegerAsync(start + count - 1).ConfigureAwait(false);
                    }
                    var before = side == SequenceDiffKind.Delete;
                    await output.WriteUtf8Async((before ? " ****\n" : " ----\n").AsMemory()).ConfigureAwait(false);

                    // A pure insertion or deletion keeps the opposite range header but no body.
                    var first = range.Start;
                    while (first < end && operations[first].Kind != side)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        first++;
                    }
                    if (first == end)
                        return;

                    var index = range.Start;
                    while (output.IsOpen && index < end)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var operation = operations[index];
                        if (operation.Kind == SequenceDiffKind.Equal)
                        {
                            var value = before ? operation.Value : current[operation.CurrentIndex];
                            await WriteRecordAsync(output, value, prefixes.Space).ConfigureAwait(false);
                            index++;
                            continue;
                        }
                        var begin = index;
                        var replacement = false;
                        while (index < end && operations[index].Kind != SequenceDiffKind.Equal)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            replacement |= operations[index++].Kind != operation.Kind;
                        }
                        var prefix = replacement ? prefixes.Changed : before ? prefixes.Removed : prefixes.Added;
                        for (var i = begin; output.IsOpen && i < index; i++)
                            if (operations[i].Kind == side)
                                await WriteRecordAsync(output, operations[i].Value, prefix).ConfigureAwait(false);
                    }
                }
            }
        }

        async Task FormatUnifiedAsync(
            ShellOutputBuffer output,
            IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations,
            int originalOffset,
            int currentOffset,
            int contextCount,
            CancellationToken cancellationToken)
        {
            await output.WriteAsync(UnifiedOriginalPrefix).ConfigureAwait(false);
            await WriteHeaderNameAsync(0).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.WriteAsync(UnifiedCurrentPrefix).ConfigureAwait(false);
            await WriteHeaderNameAsync(1).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);

            var hunks = SequenceDiff.BuildHunks(
                operations,
                contextCount,
                cancellationToken);
            foreach (var range in hunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!output.IsOpen)
                    break;

                var end = range.Start + range.Length;
                if (rules.IgnoreChanges(operations, range.Start, end))
                    continue;

                await output.WriteAsync(UnifiedHunkOriginalPrefix).ConfigureAwait(false);
                await WriteRangeAsync(range.OriginalStart + originalOffset, range.OriginalCount)
                    .ConfigureAwait(false);
                await output.WriteAsync(UnifiedHunkCurrentPrefix).ConfigureAwait(false);
                await WriteRangeAsync(range.CurrentStart + currentOffset, range.CurrentCount)
                    .ConfigureAwait(false);
                await output.WriteAsync(UnifiedHunkSuffix).ConfigureAwait(false);
                await EndHunkHeaderAsync(range).ConfigureAwait(false);

                for (var operationIndex = range.Start;
                     output.IsOpen && operationIndex < end;
                     operationIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var operation = operations[operationIndex];
                    var prefix = operation.Kind switch
                    {
                        SequenceDiffKind.Insert => prefixes.UnifiedAdded,
                        SequenceDiffKind.Delete => prefixes.UnifiedRemoved,
                        _ => prefixes.UnifiedSpace
                    };
                    await WriteRecordAsync(output, operation.Value, prefix).ConfigureAwait(false);
                }
            }

            async ValueTask WriteRangeAsync(int start, int count)
            {
                await output.WriteIntegerAsync(start).ConfigureAwait(false);
                if (count == 1)
                    return;

                await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                await output.WriteIntegerAsync(count).ConfigureAwait(false);
            }
        }

        async ValueTask WriteRecordsAsync(
            ShellOutputBuffer output,
            IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations,
            int start,
            int end,
            SequenceDiffKind kind,
            ReadOnlyMemory<byte> prefix,
            CancellationToken cancellationToken)
        {
            for (var index = start; output.IsOpen && index < end; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var operation = operations[index];
                if (operation.Kind != kind)
                    continue;

                await WriteRecordAsync(output, operation.Value, prefix).ConfigureAwait(false);
            }
        }

        async ValueTask WriteRecordAsync(ShellOutputBuffer output, DelimitedRecord record, ReadOnlyMemory<byte> prefix)
        {
            var content = comparer.GetLineContent(record);
            if (!prefix.IsEmpty)
            {
                if (_args.SuppressBlankEmpty && content.IsEmpty)
                    prefix = prefix.Span[0] is (byte)' ' or (byte)'\t' ? default : prefix[..1];
                await output.WriteAsync(prefix).ConfigureAwait(false);
            }
            if (textWriter != null)
                await textWriter.WriteColumnAsync(content, 0, _args.Unified ? default : prefix).ConfigureAwait(false);
            else
                await output.WriteAsync(content).ConfigureAwait(false);
            if (record.HasTerminator || !_args.Rcs)
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            if (!record.HasTerminator && !merge && !_args.Rcs)
                await output.WriteAsync(MissingNewlineMarker).ConfigureAwait(false);
        }
    }
}
