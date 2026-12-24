using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Numbers lines in files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record NlArgs
{
    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }


    [Argument("Body numbering style (a/t/n/p<regex>).", Short = 'b', Long = "body-numbering", ConsumeNextValueVerbatim = true)] public string? Body { get; init; }
    [Argument("Section delimiter characters.", Short = 'd', Long = "section-delimiter", ConsumeNextValueVerbatim = true)] public string? SectionDelimiter { get; init; }
    [Argument("Footer numbering style.", Short = 'f', Long = "footer-numbering", ConsumeNextValueVerbatim = true)] public string? Footer { get; init; }
    [Argument("Header numbering style.", Short = 'h', Long = "header-numbering", ConsumeNextValueVerbatim = true)] public string? Header { get; init; }
    [Argument("Line increment.", Short = 'i', Long = "line-increment", ConsumeNextValueVerbatim = true)] public int? LineIncrement { get; init; }
    [Argument("Join blank lines count.", Short = 'l', Long = "join-blank-lines", ConsumeNextValueVerbatim = true)] public int? JoinBlankLines { get; init; }
    [Argument("Number format (ln/rn/rz).", Short = 'n', Long = "number-format", ConsumeNextValueVerbatim = true)] public string? NumberFormat { get; init; }
    [Argument("No renumber.", Short = 'p', Long = "no-renumber", AllowRepeated = true)] public bool NoRenumber { get; init; }
    [Argument("Number separator string.", Short = 's', Long = "number-separator", ConsumeNextValueVerbatim = true)] public string? NumberSeparator { get; init; }
    [Argument("Starting line number.", Short = 'v', Long = "starting-line-number", ConsumeNextValueVerbatim = true)] public int? StartingLineNumber { get; init; }
    [Argument("Number width.", Short = 'w', Long = "number-width", ConsumeNextValueVerbatim = true)] public int? NumberWidth { get; init; }
    [Argument("Input files (use - for stdin).", Name = "file")] public RawShellPath[] Files { get; init; } = [];
}

/// <summary> A minimal implementation of the nl tool. </summary>
public sealed class Nl : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<NlArgs>();

    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly IReadOnlyList<StyleChange> _styles;
    private readonly Error? _argumentFailure;
    private readonly int _lineIncrement;
    private readonly int _joinBlankLines;
    private readonly NlNumberFormat _numberFormat;
    private readonly bool _noRenumber;
    private readonly ReadOnlyMemory<byte> _numberSeparator;
    private readonly int _startingLineNumber;
    private readonly int _numberWidth;
    private readonly Delimiters _delimiters;
    private readonly IUnixRegexEngine? _regexEngine;
    private readonly UnixRegexTextMode _regexTextMode;

    private Nl(CommandInvocation invocation, NlArgs args, IReadOnlyList<StyleChange> styles, Error? failure,
        NlNumberFormat format, IUnixRegexEngine? regexEngine, UnixRegexTextMode regexTextMode)
    {
        _inputs = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _styles = styles;
        _argumentFailure = failure;
        _lineIncrement = args.LineIncrement ?? 1;
        _joinBlankLines = Math.Max(1, args.JoinBlankLines ?? 1);
        _numberFormat = format;
        _noRenumber = args.NoRenumber;
        _numberSeparator = Utf8Text.Encode(args.NumberSeparator ?? "\t");
        _startingLineNumber = args.StartingLineNumber ?? 1;
        _numberWidth = args.NumberWidth ?? 6;
        _delimiters = BuildDelimiters(args.SectionDelimiter ?? "\\:");
        _regexEngine = regexEngine;
        _regexTextMode = regexTextMode;
    }

    public static IShellTool? TryParse(CommandInvocation invocation) => TryParse(invocation, null);

    /// <summary>Parses an invocation and uses the supplied engine in UTF-8 mode.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? regexEngine) =>
        TryParse(invocation, regexEngine, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(
        CommandInvocation invocation, IUnixRegexEngine? regexEngine, UnixRegexTextMode regexTextMode)
    {
        if (!IsNlName(invocation.CommandName))
        {
            return null;
        }

        var help = false;
        var styles = new List<StyleChange>();
        var format = NlNumberFormat.RightJustified;
        try
        {
            if (!invocation.TryGetTextArguments(out var words, out var decodeError)
                || !TextToolIO.TryNormalizeOptions(invocation, words,
                [('b', "body-numbering"), ('d', "section-delimiter"), ('f', "footer-numbering"),
                 ('h', "header-numbering"), ('i', "line-increment"), ('l', "join-blank-lines"),
                 ('n', "number-format"), ('s', "number-separator"), ('v', "starting-line-number"),
                 ('w', "number-width")],
                null, LongNames, out var textArguments, out decodeError, out help))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<NlArgs>(textArguments);
            var remaining = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                var (option, value) = token switch
                {
                    ShortArgWithValue arg => (arg.Name, arg.Value),
                    LongArgWithValue arg => (arg.Name switch
                    {
                        "body-numbering" => 'b', "header-numbering" => 'h', "footer-numbering" => 'f',
                        "number-format" => 'n', "number-width" => 'w', "join-blank-lines" => 'l',
                        "line-increment" => 'i', "starting-line-number" => 'v', _ => '\0'
                    }, arg.Value),
                    _ => ('\0', string.Empty)
                };
                if (option is 'b' or 'f' or 'h')
                {
                    var section = option switch { 'b' => NlSection.Body, 'h' => NlSection.Header, _ => NlSection.Footer };
                    if (!TryParseNlStyle(value, out var style))
                        return Invalid($"invalid {section.ToString().ToLowerInvariant()} numbering style '{value}'");
                    styles.Add(new StyleChange(section, style));
                    continue;
                }
                if (option == 'n')
                {
                    if (!TryParseNlNumberFormat(value, out format))
                        return Invalid($"invalid number format '{value}'");
                    continue;
                }
                if (option is 'l' or 'w' or 'i' or 'v')
                {
                    if (!int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
                            System.Globalization.CultureInfo.InvariantCulture, out var number))
                        return Invalid($"invalid number '{value}'");
                    if (option == 'w' && number < 1)
                        return Invalid("number width must be positive");
                    if (option == 'l' && number < 0)
                        return Invalid("blank line count must not be negative");
                }
                remaining.Add(token);
            }
            var args = Parser.ParseTokenized<NlArgs>(new TokenizedArguments(remaining));
            if (args.Help)
                return TextToolHelp.FromArguments<NlArgs>("nl", invocation.StdOut, failureExitCode: 1);
            return new Nl(invocation, args, styles, null, format, regexEngine, regexTextMode);
        }
        catch (ParseException ex)
        {
            // GNU nl reports an unknown switch but continues parsing up to help.
            if (help)
                return new HelpAfterDiagnostic(invocation, ex.Message);
            return Invalid(ex.Message);
        }

        IShellTool Invalid(string reason)
        {
            var failure = new Error(Utf8Text.Encode($"nl: {reason}\n"), invocation, 1);
            // Regex validation requires the execution budget. A preceding bad
            // expression must take precedence over a later scalar option error.
            if (styles.Exists(change => change.Style.Kind == NlStyleKind.Pattern))
                return new Nl(invocation, new NlArgs(), styles, failure, format, regexEngine, regexTextMode);
            return failure;
        }
    }

    private sealed class HelpAfterDiagnostic(CommandInvocation invocation, string message) : IShellTool
    {
        public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
        {
            await host.WriteAsync(invocation.StdErr, Utf8Text.Encode($"nl: {message}\n"), cancellationToken).ConfigureAwait(false);
            return await TextToolHelp.FromArguments<NlArgs>("nl", invocation.StdOut, failureExitCode: 1)
                .ExecuteAsync(host, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        try
        {
            using var regexMemory = host.MemoryBudget.CreateScope();
            using var body = new SectionStyle(NlStyleKind.NonEmpty);
            using var header = new SectionStyle(NlStyleKind.None);
            using var footer = new SectionStyle(NlStyleKind.None);
            foreach (var change in _styles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var selected = Section(change.Section);
                selected.Reset(change.Style.Kind);
                if (change.Style.Pattern is not { } pattern)
                    continue;
                if (_regexEngine is null)
                    return await ReportRegexErrorAsync("a regular expression engine is required", 2).ConfigureAwait(false);
                if (!_regexEngine.TryCompile(pattern.Span, UnixRegexSyntax.Basic, _regexTextMode, dotMatchesNewline: false,
                        regexMemory, cancellationToken, out var compiled))
                    return await ReportRegexErrorAsync("invalid regular expression", 1).ConfigureAwait(false);
                selected.Pattern = compiled;
            }
            if (_argumentFailure != null)
                return await _argumentFailure.ExecuteAsync(host, cancellationToken).ConfigureAwait(false);

            SectionStyle Section(NlSection section) => section switch
            {
                NlSection.Header => header, NlSection.Footer => footer, _ => body
            };

            var state = new NumberingState(_startingLineNumber);
            var result = await SequentialTextInputs.ProcessAsync(host, _inputs, _stdIn, _stdOut, _stdErr, "nl",
                ProcessAsync, cancellationToken).ConfigureAwait(false);
            return result.ExitCode;

            async Task<TextInputProcessingResult> ProcessAsync(SequentialTextInput input)
            {
                using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
                using var reader = new DelimitedRecordReader(host, input.Descriptor, (byte)'\n',
                    DelimitedRecordStorage.Reusable, inputMemory.Grow,
                    keepBorrow: input.Descriptor != _stdOut && input.Descriptor != _stdErr, cancellationToken);
                var output = DescriptorWriteResult.Open;
                using var formatted = new ByteMemoryBuilder(0, host.MemoryBudget);
                var digits = new byte[40]; // Signed Int128, reused across records.
                while (await reader.ReadNextAsync().ConfigureAwait(false) is { } line)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (TryReadDelimiter(line.Content.Span, out var section))
                    {
                        if (!_noRenumber)
                            state.Reset(_startingLineNumber);
                        state.Section = section;
                        output = await host.WriteAsync(_stdOut, "\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        var style = Section(state.Section);
                        var shouldNumber = ShouldNumber(style.Kind, style.Pattern, line.Content);
                        var length = shouldNumber ? NumberFormatting.WritePaddedNumber(state.CurrentNumber, 0, digits) : 0;
                        var numberWidth = Math.Max(_numberWidth, length);
                        // This is a representation limit; the governor admits the actual backing storage.
                        var outputLength = (long)numberWidth + _numberSeparator.Length + line.Content.Length + 1;
                        if (outputLength >= ByteMemoryBuilder.MaxMemoryBuilderBytes)
                            throw new ByteMemoryBuilder.LimitExceededException();
                        var prefixLength = numberWidth + _numberSeparator.Length;
                        formatted.Truncate(0);
                        var prefix = formatted.AppendSpan(prefixLength);
                        prefix.Fill((byte)' ');
                        if (shouldNumber)
                        {
                            var digitOffset = _numberFormat == NlNumberFormat.LeftJustified ? 0 : numberWidth - length;
                            var number = digits.AsSpan(0, length);
                            if (_numberFormat == NlNumberFormat.RightZeroPadded)
                            {
                                prefix[..numberWidth].Fill((byte)'0');
                                if (state.CurrentNumber < 0)
                                {
                                    prefix[0] = (byte)'-';
                                    digitOffset++;
                                    number = number[1..];
                                }
                            }
                            number.CopyTo(prefix[digitOffset..]);
                            _numberSeparator.Span.CopyTo(prefix[numberWidth..]);
                        }
                        formatted.Append(line.Content).Append((byte)'\n');
                        output = await host.WriteAsync(_stdOut, formatted.ToMemory(), cancellationToken).ConfigureAwait(false);
                        if (shouldNumber)
                            state.Advance(_lineIncrement);
                    }
                    inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
                    if (!output.CanAcceptMore)
                        break;
                }
                return new TextInputProcessingResult(reader.ReadFailure, output);
            }

            bool ShouldNumber(NlStyleKind style, IUnixCompiledRegex? pattern, ReadOnlyMemory<byte> line)
            {
                var isBlank = line.IsEmpty;

                if (!isBlank)
                {
                    state.ConsecutiveBlankLines = 0;
                }

                switch (style)
                {
                    case NlStyleKind.None:
                        return false;
                    case NlStyleKind.NonEmpty:
                        return !isBlank;
                    case NlStyleKind.All:
                        if (!isBlank)
                        {
                            return true;
                        }

                        state.ConsecutiveBlankLines++;
                        return state.ConsecutiveBlankLines % _joinBlankLines == 0;
                    case NlStyleKind.Pattern:
                    {
                        return (pattern ?? throw new InvalidOperationException("A pattern style requires a regex."))
                            .IsMatch(line.Span, cancellationToken);
                    }
                    default:
                        return false;
                }
            }
        }
        catch (ByteMemoryBuilder.LimitExceededException)
        {
            await host.WriteAsync(_stdErr, "nl: output line exceeds the CLR array length limit\n"u8.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            return 1;
        }
        catch (UnixRegexMatchLimitException)
        {
            return await ReportRegexErrorAsync("regular expression match limit exceeded", 2).ConfigureAwait(false);
        }

        async Task<int> ReportRegexErrorAsync(string message, int status)
        {
            await host.WriteAsync(_stdErr, Utf8Text.Encode($"nl: {message}\n"), cancellationToken)
                .ConfigureAwait(false);
            return status;
        }
    }

    private bool TryReadDelimiter(ReadOnlySpan<byte> line, out NlSection section)
    {
        section = NlSection.Body;
        if (_delimiters.Disabled)
        {
            return false;
        }

        if (line.SequenceEqual(_delimiters.Header.Span))
        {
            section = NlSection.Header;
            return true;
        }

        if (line.SequenceEqual(_delimiters.Body.Span))
        {
            section = NlSection.Body;
            return true;
        }

        if (line.SequenceEqual(_delimiters.Footer.Span))
        {
            section = NlSection.Footer;
            return true;
        }

        return false;
    }

    private static bool IsNlName(string name) => name is "nl" || name.EndsWith("/nl");

    private static bool TryParseNlStyle(string raw, out NlStyle style)
    {
        style = NlStyle.None();
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        if (raw[0] == 'p')
        {
            style = NlStyle.FromPattern(raw[1..]);
            return true;
        }

        switch (raw[0])
        {
            case 'a':
                style = NlStyle.All();
                return true;
            case 't':
                style = NlStyle.NonEmpty();
                return true;
            case 'n':
                style = NlStyle.None();
                return true;
        }

        return false;
    }

    private static bool TryParseNlNumberFormat(string raw, out NlNumberFormat format)
    {
        switch (raw)
        {
            case "ln":
                format = NlNumberFormat.LeftJustified;
                return true;
            case "rn":
                format = NlNumberFormat.RightJustified;
                return true;
            case "rz":
                format = NlNumberFormat.RightZeroPadded;
                return true;
            default:
                format = NlNumberFormat.RightJustified;
                return false;
        }
    }

    private static Delimiters BuildDelimiters(string delimiterCharacters)
    {
        if (delimiterCharacters.Length == 0)
        {
            return new Delimiters(true, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
        }

        var pair = delimiterCharacters.Length == 1 ? delimiterCharacters + ":" : delimiterCharacters;
        var footer = Utf8Text.Encode(pair);
        var body = Utf8Text.Encode(pair + pair);
        var header = Utf8Text.Encode(pair + pair + pair);
        return new Delimiters(false, header, body, footer);
    }

    private sealed class NumberingState(int startingLineNumber)
    {
        public NlSection Section { get; set; } = NlSection.Body;

        public Int128 CurrentNumber { get; private set; } = startingLineNumber;

        public int ConsecutiveBlankLines { get; set; }

        public void Reset(int startingNumber)
        {
            CurrentNumber = startingNumber;
            ConsecutiveBlankLines = 0;
        }

        public void Advance(int increment)
        {
            CurrentNumber += increment;
            ConsecutiveBlankLines = 0;
        }
    }

    private readonly record struct Delimiters(
        bool Disabled,
        ReadOnlyMemory<byte> Header,
        ReadOnlyMemory<byte> Body,
        ReadOnlyMemory<byte> Footer);

    private readonly record struct StyleChange(NlSection Section, NlStyle Style);

    // Each execution owns at most one compiled expression per section.
    private sealed class SectionStyle(NlStyleKind kind) : IDisposable
    {
        internal NlStyleKind Kind { get; private set; } = kind;
        internal IUnixCompiledRegex? Pattern { get; set; }

        internal void Reset(NlStyleKind replacement)
        {
            Pattern?.Dispose();
            Pattern = null;
            Kind = replacement;
        }

        public void Dispose() => Pattern?.Dispose();
    }

    private readonly record struct NlStyle(NlStyleKind Kind, ReadOnlyMemory<byte>? Pattern)
    {
        public static NlStyle All() => new(NlStyleKind.All, null);

        public static NlStyle NonEmpty() => new(NlStyleKind.NonEmpty, null);

        public static NlStyle None() => new(NlStyleKind.None, null);

        public static NlStyle FromPattern(string pattern) => new(NlStyleKind.Pattern, Utf8Text.Encode(pattern));
    }

    private enum NlStyleKind
    {
        None,
        NonEmpty,
        All,
        Pattern
    }

    private enum NlSection
    {
        Header,
        Body,
        Footer
    }

    private enum NlNumberFormat
    {
        LeftJustified,
        RightJustified,
        RightZeroPadded
    }
}
