using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Displays or converts dates in UTC.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record DateArgs
{
    [Argument("Display UTC (also the default).", Short = 'u', LongNames = new[] { "utc", "universal" }, AllowRepeated = true)]
    public bool Utc { get; init; }

    [Argument("Date expression to display.", Short = 'd', Long = "date", ConsumeNextValueVerbatim = true)]
    public string[] Dates { get; init; } = [];

    [Argument("Read one date expression per line; '-' reads stdin.", Short = 'f', Long = "file", ConsumeNextValueVerbatim = true)]
    public string[] Files { get; init; } = [];

    [Argument("Display a file's modification time.", Short = 'r', Long = "reference", ConsumeNextValueVerbatim = true)]
    public string[] References { get; init; } = [];

    [Argument("Display an RFC email date.", Short = 'R', LongNames = new[] { "rfc-email", "rfc-822", "rfc-2822" }, AllowRepeated = true)]
    public bool RfcEmail { get; init; }

    [Argument("RFC 3339 output precision: date, seconds or ns.", Long = "rfc-3339", ConsumeNextValueVerbatim = true)]
    public string[] RfcFormats { get; init; } = [];

    [Argument("ISO output precision: date, hours, minutes, seconds or ns.", Short = 'I', Long = "iso-8601")]
    public IReadOnlyList<OptionalValue<string>> IsoFormats { get; init; } = [];

    [Argument("Display help.", Long = "help")]
    public bool Help { get; init; }

    [Argument("Output format, prefixed with +, using GNU date percent directives.", Name = "+FORMAT")]
    public string? Format { get; init; }
}

/// <summary>Displays or converts dates using the host clock and filesystem, always in UTC.</summary>
public sealed partial class Date : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<DateArgs>("debug", "resolution", "set");

    // Keep static help LF-only even when source files are checked out with CRLF.
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode("""
        Usage: date [OPTION]... [+FORMAT]
        Display or convert dates in UTC, using GNU date percent directives.
          -d, --date=STRING       display a date expression
          -f, --file=FILE         one expression per line; '-' reads stdin
          -r, --reference=FILE    display a file's modification time
          -u, --utc, --universal  display UTC (also the default; TZ does not change it)
          -I[FMT], --iso-8601[=FMT]
                     ISO output: date (default), hours, minutes, seconds or ns.
                     Precision may be abbreviated, e.g. -Is for seconds.
                     Attach the precision.
          -R, --rfc-email         RFC email output (also --rfc-822, --rfc-2822)
              --rfc-3339=FMT      RFC 3339 output: date, seconds or ns
              --help display this help and exit
        Select one source kind. Its last value wins. The last output option
        selects the format. A +FORMAT operand cannot accompany an output option.
        Inputs: YYYY-MM-DD, YYYYMMDD, ISO timestamps with optional Z, UTC,
        GMT, military letters, US fixed zones or numeric offsets after a clock
        (+HH, +HH:MM or +HHMM), signed @seconds with fractions,
        and the default, ISO and RFC output forms. Missing zones mean UTC.
        Also accepts M/D/YYYY, YYYY/M/D and English dates such as
        Feb 28 2021 or 1 January 1970 UTC.
        Relative inputs: now, today, yesterday, tomorrow, next/last weekday,
        or integer seconds/minutes/hours/days/weeks/months/years, signed or
        followed by 'ago'. Arithmetic may follow a calendar date/time.
        Weekdays use English names or three-letter abbreviations.
        Empty input means midnight today; today/yesterday retain the clock's time.
        Explicit fractions preserve up to 9 digits, including negative epochs.
        Supported years: 0001-9999; numeric offsets: -14:00 to +14:00.
        Expressions are limited to 4096 characters (4096 bytes per file line).
        Invalid batch lines are reported; later lines continue and exit status is 1.
        Month and year shifts roll excess days into the following month.
        Named time zones and clock modification are unsupported.

        """.ReplaceLineEndings("\n"));

    private readonly CommandInvocation _invocation;
    private readonly TimeProvider _clock;
    private readonly string _format;
    private readonly DateSource _source;

    private enum Preset { None, Iso, RfcEmail, Rfc3339 }

    private abstract record DateSource;
    private sealed record CurrentTime : DateSource;
    private sealed record Expression(string Text) : DateSource;
    private sealed record BatchInput(ResolvedPath? File) : DateSource;
    private sealed record Reference(ResolvedPath File) : DateSource;

    private Date(CommandInvocation invocation, TimeProvider clock, string format, DateSource source)
    {
        _invocation = invocation;
        _clock = clock;
        _format = format;
        _source = source;
    }

    public static IShellTool? TryParse(CommandInvocation invocation, TimeProvider clock)
    {
        if (invocation.CommandName != "date")
            return null;

        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('d', "date"), ('f', "file"), ('r', "reference"), (null, "rfc-3339")],
                out var arguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var (preset, hasShortIsoAssignment) = ReadFormatOptions();
            var args = Parser.Parse<DateArgs>(arguments);
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);
            if (hasShortIsoAssignment)
                return Failure("invalid ISO precision; attach it directly, for example -Iseconds");
            if (args.Format is { } format && !format.StartsWith('+'))
                return Failure("expected +FORMAT; clock modification is unsupported");
            if (preset != Preset.None && args.Format != null)
                return Failure("multiple output formats specified");
            if ((args.Dates.Length != 0 && (args.Files.Length != 0 || args.References.Length != 0))
                || (args.Files.Length != 0 && args.References.Length != 0))
                return Failure("multiple input sources specified");

            DateSource source = new CurrentTime();
            if (args.Dates.Length != 0)
                source = new Expression(args.Dates[^1]);
            if (args.Files.Length != 0)
            {
                if (args.Files[^1] == "-")
                    source = new BatchInput(null);
                else if (PathResolution.TryResolveReadArgument(args.Files[^1], invocation.CurrentDirectory, out var file))
                    source = new BatchInput(file);
                else
                    return Failure("invalid input path");
            }
            if (args.References.Length != 0)
            {
                if (!PathResolution.TryResolveReadArgument(args.References[^1], invocation.CurrentDirectory, out var file))
                    return Failure("invalid reference path");
                source = new Reference(file);
            }

            // Validate every precision, even if a later option supersedes it.
            var iso = "";
            foreach (var value in args.IsoFormats)
            {
                if (!TryGetOutputFormat(value.HasValue ? value.Value : "date", false, out iso))
                    return Failure("invalid ISO precision; expected date, hours, minutes, seconds or ns");
            }
            var rfc = "";
            foreach (var value in args.RfcFormats)
            {
                if (!TryGetOutputFormat(value, true, out rfc))
                    return Failure("invalid RFC 3339 precision; expected date, seconds or ns");
            }
            var outputFormat = preset switch
            {
                Preset.RfcEmail => "%a, %d %b %Y %H:%M:%S %z",
                Preset.Rfc3339 => rfc,
                Preset.Iso => iso,
                _ => args.Format is null ? "%a %b %e %H:%M:%S %Z %Y" : args.Format[1..]
            };

            return new Date(invocation, clock, outputFormat, source);

            IShellTool Failure(string message) => new Error(Utf8Text.Encode($"date: {message}\n"), invocation, 1);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"date: {ex.Message}\n"), invocation, 1);
        }

        // GNU -I=FMT includes the '=' in the precision, whereas Lokad.Cli accepts
        // '=' assignments on short options. Preserve this rejection without rewriting argv.
        (Preset, bool) ReadFormatOptions()
        {
            var preset = Preset.None;
            var parser = new CommandLineOptionParser(invocation.Arguments, false);
            var hasAssignment = false;
            while (parser.TryRead(out var item))
            {
                if (TextToolIO.TryReadUnicodeShortOption(item, parser, out var rune))
                    throw new ParseException($"unknown short option '-{rune}'");
                if (item.Kind == CommandLineOptionKind.ShortOption && item.ShortName == (byte)'I')
                {
                    preset = Preset.Iso;
                    if (parser.TryReadShortGroupRemainder(out var precision)
                        && precision.Bytes.Span.StartsWith("="u8))
                        hasAssignment = true;
                }
                else if (item.Kind == CommandLineOptionKind.ShortOption && item.ShortName == (byte)'R')
                    preset = Preset.RfcEmail;
                else if (item.Kind == CommandLineOptionKind.ShortOption
                    && item.ShortName is (byte)'d' or (byte)'f' or (byte)'r')
                {
                    if (!parser.TryReadShortGroupRemainder(out _))
                        parser.TryReadRaw(out _);
                }
                else if (item.Kind == CommandLineOptionKind.LongOption)
                {
                    var name = item.LongName.Bytes.Span;
                    if (name.SequenceEqual("iso-8601"u8))
                        preset = Preset.Iso;
                    else if (name.SequenceEqual("rfc-email"u8) || name.SequenceEqual("rfc-822"u8) || name.SequenceEqual("rfc-2822"u8))
                        preset = Preset.RfcEmail;
                    else if (name.SequenceEqual("rfc-3339"u8))
                    {
                        preset = Preset.Rfc3339;
                        if (!item.HasValue)
                            parser.TryReadRaw(out _);
                    }
                    else if (!item.HasValue && (name.SequenceEqual("date"u8) || name.SequenceEqual("file"u8)
                        || name.SequenceEqual("reference"u8)))
                        parser.TryReadRaw(out _);
                }
            }
            return (preset, hasAssignment);
        }

        static bool TryGetOutputFormat(string precision, bool rfc3339, out string format)
        {
            format = precision.Length == 0 ? string.Empty : precision[0] switch
            {
                'd' when "date".StartsWith(precision, StringComparison.Ordinal) => "%F",
                'h' when !rfc3339 && "hours".StartsWith(precision, StringComparison.Ordinal) => "%FT%H%:z",
                'm' when !rfc3339 && "minutes".StartsWith(precision, StringComparison.Ordinal) => "%FT%R%:z",
                's' when "seconds".StartsWith(precision, StringComparison.Ordinal) => rfc3339 ? "%F %T%:z" : "%FT%T%:z",
                'n' when "ns".StartsWith(precision, StringComparison.Ordinal) => rfc3339 ? "%F %T.%N%:z" : "%FT%T,%N%:z",
                _ => string.Empty
            };
            return format.Length != 0;
        }
    }
}
