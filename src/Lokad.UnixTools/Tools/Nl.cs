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
    [Argument("Body numbering style (a/t/n/p<regex>).", Short = 'b', Long = "body-numbering")] public string? Body { get; init; }
    [Argument("Section delimiter characters.", Short = 'd', Long = "section-delimiter", ConsumeNextValueVerbatim = true)] public string? SectionDelimiter { get; init; }
    [Argument("Footer numbering style.", Short = 'f', Long = "footer-numbering")] public string? Footer { get; init; }
    [Argument("Header numbering style.", Short = 'h', Long = "header-numbering")] public string? Header { get; init; }
    [Argument("Line increment.", Short = 'i', Long = "line-increment", ConsumeNextValueVerbatim = true)] public int? LineIncrement { get; init; }
    [Argument("Join blank lines count.", Short = 'l', Long = "join-blank-lines")] public int? JoinBlankLines { get; init; }
    [Argument("Number format (ln/rn/rz).", Short = 'n', Long = "number-format")] public string? NumberFormat { get; init; }
    [Argument("No renumber.", Short = 'p', Long = "no-renumber", AllowRepeated = true)] public bool NoRenumber { get; init; }
    [Argument("Number separator string.", Short = 's', Long = "number-separator", ConsumeNextValueVerbatim = true)] public string? NumberSeparator { get; init; }
    [Argument("Starting line number.", Short = 'v', Long = "starting-line-number", ConsumeNextValueVerbatim = true)] public int? StartingLineNumber { get; init; }
    [Argument("Number width.", Short = 'w', Long = "number-width")] public int? NumberWidth { get; init; }
    [Argument("Input files (use - for stdin).", Name = "file")] public RawShellPath[] Files { get; init; } = [];
}

/// <summary> A minimal implementation of the nl tool. </summary>
public sealed class Nl : IShellTool
{
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly NlStyle _bodyStyle;
    private readonly NlStyle _headerStyle;
    private readonly NlStyle _footerStyle;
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

    private Nl(
        IReadOnlyList<TextInputOperand> inputs,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        NlStyle bodyStyle,
        NlStyle headerStyle,
        NlStyle footerStyle,
        int lineIncrement,
        int joinBlankLines,
        NlNumberFormat numberFormat,
        bool noRenumber,
        ReadOnlyMemory<byte> numberSeparator,
        int startingLineNumber,
        int numberWidth,
        Delimiters delimiters,
        IUnixRegexEngine? regexEngine,
        UnixRegexTextMode regexTextMode)
    {
        _inputs = inputs;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _bodyStyle = bodyStyle;
        _headerStyle = headerStyle;
        _footerStyle = footerStyle;
        _lineIncrement = lineIncrement;
        _joinBlankLines = joinBlankLines;
        _numberFormat = numberFormat;
        _noRenumber = noRenumber;
        _numberSeparator = numberSeparator;
        _startingLineNumber = startingLineNumber;
        _numberWidth = numberWidth;
        _delimiters = delimiters;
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

        NlArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<NlArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"nl: {ex.Message}\n"), invocation, 2);
        }

        if (!TryParseNlStyle(args.Body ?? "t", out var bodyStyle))
            return new Error(Utf8Text.Encode($"nl: invalid body numbering style '{args.Body}'\n"), invocation, 2);

        if (!TryParseNlStyle(args.Header ?? "n", out var headerStyle))
            return new Error(Utf8Text.Encode($"nl: invalid header numbering style '{args.Header}'\n"), invocation, 2);

        if (!TryParseNlStyle(args.Footer ?? "n", out var footerStyle))
            return new Error(Utf8Text.Encode($"nl: invalid footer numbering style '{args.Footer}'\n"), invocation, 2);

        if (!TryParseNlNumberFormat(args.NumberFormat ?? "rn", out var numberFormat))
            return new Error(Utf8Text.Encode($"nl: invalid number format '{args.NumberFormat}'\n"), invocation, 2);

        var lineIncrement = args.LineIncrement ?? 1;
        var joinBlankLines = args.JoinBlankLines ?? 1;
        var startingLineNumber = args.StartingLineNumber ?? 1;
        var numberWidth = args.NumberWidth ?? 6;
        if (numberWidth < 1)
            return new Error("nl: number width must be positive\n"u8.ToArray(), invocation, 2);

        var numberSeparator = args.NumberSeparator != null
            ? Utf8Text.Encode(args.NumberSeparator)
            : (ReadOnlyMemory<byte>)new[] { (byte)'\t' };
        var delimiterChars = args.SectionDelimiter ?? "\\:";

        var inputs = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);

        return new Nl(
            inputs,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            bodyStyle,
            headerStyle,
            footerStyle,
            lineIncrement,
            joinBlankLines,
            numberFormat,
            args.NoRenumber,
            numberSeparator,
            startingLineNumber,
            numberWidth,
            BuildDelimiters(delimiterChars),
            regexEngine,
            regexTextMode);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        try
        {
            using var regexMemory = host.MemoryBudget.CreateScope();
            if (!TryCompilePattern(_bodyStyle, out var compiledBody, out var error))
                return await ReportRegexErrorAsync(error).ConfigureAwait(false);
            using var bodyPattern = compiledBody;
            if (!TryCompilePattern(_headerStyle, out var compiledHeader, out error))
                return await ReportRegexErrorAsync(error).ConfigureAwait(false);
            using var headerPattern = compiledHeader;
            if (!TryCompilePattern(_footerStyle, out var compiledFooter, out error))
                return await ReportRegexErrorAsync(error).ConfigureAwait(false);
            using var footerPattern = compiledFooter;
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
                        var (style, pattern) = state.Section switch
                        {
                            NlSection.Header => (_headerStyle, headerPattern),
                            NlSection.Footer => (_footerStyle, footerPattern),
                            _ => (_bodyStyle, bodyPattern)
                        };
                        var shouldNumber = ShouldNumber(style.Kind, pattern, line.Content);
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
                        if (isBlank)
                        {
                            return false;
                        }

                        return (pattern ?? throw new InvalidOperationException("A pattern style requires a regex."))
                            .IsMatch(line.Span, cancellationToken);
                    }
                    default:
                        return false;
                }
            }

            bool TryCompilePattern(NlStyle style, out IUnixCompiledRegex? compiled, out string error)
            {
                compiled = null;
                error = string.Empty;
                if (style.Pattern is not { } pattern)
                    return true;
                if (_regexEngine is null)
                {
                    error = "a regular expression engine is required";
                    return false;
                }
                if (_regexEngine.TryCompile(pattern.Span, UnixRegexSyntax.Basic, _regexTextMode, dotMatchesNewline: false,
                    regexMemory, cancellationToken, out compiled))
                    return true;
                error = "invalid regular expression";
                return false;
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
            return await ReportRegexErrorAsync("regular expression match limit exceeded").ConfigureAwait(false);
        }

        async Task<int> ReportRegexErrorAsync(string message)
        {
            await host.WriteAsync(_stdErr, Utf8Text.Encode($"nl: {message}\n"), cancellationToken)
                .ConfigureAwait(false);
            return 2;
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
