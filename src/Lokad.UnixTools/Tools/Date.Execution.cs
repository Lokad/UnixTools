using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Date
{
    private readonly record struct RelativeUnit(int Factor, bool Calendar);

    private const int MaximumInputCharacters = 4096;
    private static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-ddzzz",
        "yyyy-MM-dd HH", "yyyy-MM-dd HHzzz",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mmzzz",
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:sszzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
        "ddd, dd MMM yyyy HH:mm:sszzz"
    ];

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var exitCode = 0;
        var outputOpen = true;
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        using var formattingMemory = new MemoryCapacity(host.MemoryBudget, 0);
        if (_source is Reference reference)
        {
            FilePathInfo info;
            try
            {
                info = await host.GetPathInfoAsync(reference.File.Lookup, FilePathInfoRequest.Metadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ShellPathInfoException exception)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", reference.File.Display, exception.Error), cancellationToken)
                    .ConfigureAwait(false);
                return 1;
            }
            if (info.Kind == FilePathKind.Missing)
                await ReportAsync($"{Utf8Text.Decode(reference.File.Display)}: No such file or directory").ConfigureAwait(false);
            else
                await WriteDateAsync(new NanosecondTimestamp(info.Metadata.ModifiedAt.ToUniversalTime())).ConfigureAwait(false);
            return exitCode;
        }

        // All relative expressions in one invocation share the execution-time clock reading.
        var now = _clock.GetUtcNow().ToUniversalTime();
        if (_source is CurrentTime)
            await WriteDateAsync(new NanosecondTimestamp(now)).ConfigureAwait(false);
        else if (_source is Expression expression)
            await WriteExpressionAsync(expression.Text).ConfigureAwait(false);
        else if (_source is BatchInput batch)
        {
            var descriptor = _invocation.StdIn;
            if (batch.File is { } file)
            {
                var opened = await host.OpenFileAsync(file.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } actualDescriptor)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", file.Display, opened.Error), cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                descriptor = actualDescriptor;
            }

            Exception? failure = null;
            try
            {
                using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
                using var reader = new DelimitedRecordReader(host, descriptor, (byte)'\n',
                    DelimitedRecordStorage.Reusable, inputMemory.Grow,
                    keepBorrow: descriptor != _invocation.StdOut && descriptor != _invocation.StdErr, cancellationToken);
                while (outputOpen && await reader.ReadNextBoundedAsync(MaximumInputCharacters).ConfigureAwait(false) is { } line)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        inputMemory.Grow(24L + 2L * line.Content.Length);
                        if (line.ExceedsLimit)
                        {
                            await ReportAsync("input line exceeds 4096 bytes").ConfigureAwait(false);
                            continue;
                        }
                        if (!ShellValue.FromBytes(line.Content).TryGetUtf8Text(out var input))
                        {
                            await ReportAsync("invalid UTF-8 input line").ConfigureAwait(false);
                            continue;
                        }
                        await WriteExpressionAsync(input).ConfigureAwait(false);
                    }
                    finally { inputMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes); }
                }
                if (reader.ReadFailure.Error is { } readError)
                {
                    exitCode = 1;
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("date",
                        batch.File?.Display ?? ReadOnlyMemory<byte>.Empty, readError), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (batch.File is { } inputPath)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failure != null || exitCode != 0)
                        .ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        exitCode = 1;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("date", inputPath.Display, error), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        return exitCode;

        async Task WriteExpressionAsync(string input)
        {
            if (!TryParseInput(input, now, out var value))
                await ReportAsync(input.Length > MaximumInputCharacters ? "expression exceeds 4096 characters" : $"invalid date '{input}'")
                    .ConfigureAwait(false);
            else
                await WriteDateAsync(new NanosecondTimestamp(value.Value.ToUniversalTime(), value.NanosecondsWithinTick))
                    .ConfigureAwait(false);

            // This is a deliberately bounded grammar, not the culture-dependent general date parser.
            // Reuse exact calendar parsing for validity; GNU expressions have their own UTC semantics.
            static bool TryParseInput(string input, DateTimeOffset now, out NanosecondTimestamp value)
            {
                value = default;
                if (input.Length > MaximumInputCharacters || input.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
                    return false;
                var text = input.AsSpan().Trim(" \t");
                if (text.IsEmpty)
                {
                    value = new NanosecondTimestamp(new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero));
                    return true;
                }
                if (text[0] == '@')
                    return TryEpoch(text[1..], out value);
                if (TryAbsolute(text, out value))
                    return true;

                var words = text.ToString().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 2 && (words[0].Equals("next", StringComparison.OrdinalIgnoreCase) ||
                    words[0].Equals("last", StringComparison.OrdinalIgnoreCase)) && TryWeekday(words[1], out var weekday))
                {
                    var days = ((int)weekday - (int)now.DayOfWeek + 7) % 7;
                    days = words[0].Equals("last", StringComparison.OrdinalIgnoreCase) ? days - 7 : days == 0 ? 7 : days;
                    return TryShift(new NanosecondTimestamp(new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero)),
                        0, days * TimeSpan.TicksPerDay, out value);
                }

                var origin = new NanosecondTimestamp(now);
                var firstRelative = 0;
                // Default and RFC output have at most six words. Preserve timestamp offsets,
                // but a signed count following a calendar date belongs to the relative unit.
                for (var count = Math.Min(words.Length - 1, 6); count > 0; count--)
                {
                    if (!TryAbsolute(string.Join(' ', words, 0, count), out var absolute))
                        continue;
                    if (count == 2 && words[0].Length == 10 && TryUnit(words[count], out _) &&
                        long.TryParse(words[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        continue;
                    origin = absolute;
                    firstRelative = count;
                    break;
                }

                var seconds = 0L;
                var months = 0L;
                for (var index = firstRelative; index < words.Length; index++)
                {
                    var word = words[index].AsSpan();
                    long amount;
                    RelativeUnit unit;
                    if (word.Equals("now", StringComparison.OrdinalIgnoreCase) || word.Equals("today", StringComparison.OrdinalIgnoreCase))
                    {
                        amount = 0;
                        unit = new RelativeUnit(1, false);
                    }
                    else if (word.Equals("yesterday", StringComparison.OrdinalIgnoreCase) || word.Equals("tomorrow", StringComparison.OrdinalIgnoreCase))
                    {
                        amount = word.Equals("yesterday", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                        unit = new RelativeUnit(86400, false);
                    }
                    else
                    {
                        amount = 1;
                        if (long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                            || TryOrdinal(word, out number))
                        {
                            amount = number;
                            if (++index == words.Length)
                                return false;
                            word = words[index].AsSpan();
                        }
                        if (!TryUnit(word, out unit))
                            return false;
                    }

                    // Keep intermediate arithmetic inside the complete supported calendar range.
                    // This also preflights multiplication and accumulation without overflow exceptions.
                    var limit = unit.Calendar ? 9999 * 12 : DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond;
                    if (amount < -limit / unit.Factor || amount > limit / unit.Factor)
                        return false;
                    var delta = amount * unit.Factor;
                    if (index + 1 < words.Length && words[index + 1].Equals("ago", StringComparison.OrdinalIgnoreCase))
                    {
                        delta = -delta;
                        index++;
                    }
                    ref var total = ref (unit.Calendar ? ref months : ref seconds);
                    if (delta < -limit - total || delta > limit - total)
                        return false;
                    total += delta;
                }
                return TryShift(origin, months, seconds * TimeSpan.TicksPerSecond, out value);

                static bool TryEpoch(ReadOnlySpan<char> number, out NanosecondTimestamp timestamp)
                {
                    timestamp = default;
                    var digits = number;
                    if (!digits.IsEmpty && digits[0] is '+' or '-')
                        digits = digits[1..];
                    var fraction = digits.IndexOfAny('.', ',');
                    var whole = fraction >= 0 ? digits[..fraction] : digits;
                    if (whole.IsEmpty || whole.IndexOfAnyExceptInRange('0', '9') >= 0)
                        return false;
                    if (fraction >= 0)
                    {
                        var tail = digits[(fraction + 1)..];
                        if (tail.IsEmpty || tail.Length > 9 || tail.IndexOfAnyExceptInRange('0', '9') >= 0)
                            return false;
                    }
                    Span<char> normalized = stackalloc char[number.Length];
                    number.CopyTo(normalized);
                    normalized.Replace(',', '.');
                    if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var seconds))
                        return false;
                    // Preflight before multiplying: hostile epoch numbers may exceed decimal ticks.
                    var minimum = -DateTimeOffset.UnixEpoch.Ticks / (decimal)TimeSpan.TicksPerSecond;
                    var maximum = (DateTime.MaxValue.Ticks + 1 - DateTimeOffset.UnixEpoch.Ticks) / (decimal)TimeSpan.TicksPerSecond;
                    if (seconds < minimum || seconds >= maximum)
                        return false;
                    // Floor before extracting the remainder so @-0.000000001
                    // lies 99 ns after the final tick of the previous second.
                    var exactTicks = seconds * TimeSpan.TicksPerSecond;
                    var ticks = decimal.Floor(exactTicks);
                    timestamp = new NanosecondTimestamp(
                        new DateTimeOffset((long)ticks + DateTimeOffset.UnixEpoch.Ticks, TimeSpan.Zero),
                        (int)((exactTicks - ticks) * 100));
                    return true;
                }

                static bool TryAbsolute(ReadOnlySpan<char> source, out NanosecondTimestamp timestamp)
                {
                    timestamp = default;
                    const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces;
                    if (DateOnly.TryParseExact(source, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        timestamp = new NanosecondTimestamp(new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
                        return true;
                    }
                    if (DateTimeOffset.TryParseExact(source, "ddd MMM d HH:mm:ss 'UTC' yyyy", CultureInfo.InvariantCulture, styles, out var value))
                    {
                        timestamp = new NanosecondTimestamp(value);
                        return true;
                    }

                    // Normalize the spellings exact parsing does not share with GNU date.
                    // Scratch is bounded by the expression limit, including a longer UTC suffix.
                    Span<char> buffer = stackalloc char[source.Length + 8];
                    source.CopyTo(buffer);
                    var length = source.Length;
                    if (length > 10)
                    {
                        if (buffer[10] is 'T' or 't')
                            buffer[10] = ' ';
                        if (char.IsWhiteSpace(buffer[10]))
                        {
                            // GNU date rejects hour 24, even with zero minutes and seconds.
                            var clock = buffer[11..length].TrimStart();
                            if (clock.StartsWith("24", StringComparison.Ordinal) &&
                                (clock.Length == 2 || !char.IsAsciiDigit(clock[2])))
                                return false;
                        }
                    }
                    if (source.EndsWith("UTC", StringComparison.OrdinalIgnoreCase) || source.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                    {
                        length -= source.EndsWith("UTC", StringComparison.OrdinalIgnoreCase) ? 3 : 1;
                        length = buffer[..length].TrimEnd(" \t").Length;
                        "+00:00".CopyTo(buffer[length..]);
                        length += 6;
                    }
                    else if (length >= 5 && buffer[length - 5] is '+' or '-' &&
                        buffer.Slice(length - 4, 4).IndexOfAnyExceptInRange('0', '9') < 0)
                    {
                        buffer[length] = buffer[length - 1];
                        buffer[length - 1] = buffer[length - 2];
                        buffer[length - 2] = ':';
                        length++;
                    }
                    if (length >= 6 && buffer[length - 6] is '+' or '-')
                    {
                        var end = buffer[..(length - 6)].TrimEnd(" \t").Length;
                        buffer.Slice(length - 6, 6).CopyTo(buffer[end..]);
                        length = end + 6;
                    }
                    var remainder = 0;
                    var point = -1;
                    for (var index = 1; index < length; index++)
                        if (buffer[index] is '.' or ',' && char.IsAsciiDigit(buffer[index - 1]))
                        {
                            point = index;
                            break;
                        }
                    if (point >= 0)
                    {
                        var end = point + 1;
                        while (end < length && char.IsAsciiDigit(buffer[end]))
                            end++;
                        var count = end - point - 1;
                        if (count is < 1 or > 9)
                            return false;
                        buffer[point] = '.';
                        if (count > 7)
                        {
                            remainder = (buffer[point + 8] - '0') * 10;
                            if (count == 9)
                                remainder += buffer[point + 9] - '0';
                            buffer[end..length].CopyTo(buffer[(point + 8)..]);
                            length -= count - 7;
                        }
                    }
                    if (!DateTimeOffset.TryParseExact(buffer[..length], TimestampFormats, CultureInfo.InvariantCulture, styles, out value))
                        return false;
                    timestamp = new NanosecondTimestamp(value, remainder);
                    return true;
                }

                static bool TryWeekday(string word, out DayOfWeek weekday)
                {
                    for (var day = 0; day < 7; day++)
                    {
                        var name = CultureInfo.InvariantCulture.DateTimeFormat.GetDayName((DayOfWeek)day);
                        if (word.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                            (word.Length == 3 && name.AsSpan(0, 3).Equals(word, StringComparison.OrdinalIgnoreCase)))
                        {
                            weekday = (DayOfWeek)day;
                            return true;
                        }
                    }
                    weekday = default;
                    return false;
                }

                static bool TryOrdinal(ReadOnlySpan<char> word, out long amount)
                {
                    amount = word.Equals("next", StringComparison.OrdinalIgnoreCase) ? 1
                        : word.Equals("last", StringComparison.OrdinalIgnoreCase) ? -1 : 0;
                    return amount != 0 || word.Equals("this", StringComparison.OrdinalIgnoreCase);
                }

                static bool TryUnit(ReadOnlySpan<char> word, out RelativeUnit unit)
                {
                    if (word.EndsWith("s", StringComparison.OrdinalIgnoreCase))
                        word = word[..^1];
                    unit = word.Equals("second", StringComparison.OrdinalIgnoreCase) || word.Equals("sec", StringComparison.OrdinalIgnoreCase) ? new(1, false)
                        : word.Equals("minute", StringComparison.OrdinalIgnoreCase) || word.Equals("min", StringComparison.OrdinalIgnoreCase) ? new(60, false)
                        : word.Equals("hour", StringComparison.OrdinalIgnoreCase) ? new(3600, false)
                        : word.Equals("day", StringComparison.OrdinalIgnoreCase) ? new(86400, false)
                        : word.Equals("week", StringComparison.OrdinalIgnoreCase) ? new(604800, false)
                        : word.Equals("month", StringComparison.OrdinalIgnoreCase) ? new(1, true)
                        : word.Equals("year", StringComparison.OrdinalIgnoreCase) ? new(12, true) : default;
                    return unit.Factor != 0;
                }

                static bool TryShift(NanosecondTimestamp origin, long months, long ticks, out NanosecondTimestamp timestamp)
                {
                    timestamp = default;
                    var start = origin.Value;
                    var utcTicks = start.UtcTicks;
                    if (months != 0)
                    {
                        // GNU date normalizes the full calendar expression in its
                        // input zone. AddMonths would clamp Jan 31 to February.
                        var month = (start.Year - 1) * 12 + start.Month - 1 + months;
                        if (month is < 0 or >= 9999 * 12)
                            return false;
                        var first = new DateOnly((int)(month / 12) + 1, (int)(month % 12) + 1, 1);
                        utcTicks = (first.DayNumber + start.Day - 1) * TimeSpan.TicksPerDay
                            + start.TimeOfDay.Ticks - start.Offset.Ticks;
                    }
                    if (ticks < -utcTicks || ticks > DateTime.MaxValue.Ticks - utcTicks)
                        return false;
                    timestamp = new NanosecondTimestamp(new DateTimeOffset(utcTicks + ticks, TimeSpan.Zero),
                        origin.NanosecondsWithinTick);
                    return true;
                }
            }
        }

        async Task ReportAsync(string message)
        {
            exitCode = 1;
            await diagnostics.WriteAsync(Utf8Text.Encode($"date: {message}\n"), cancellationToken).ConfigureAwait(false);
            outputOpen &= diagnostics.CanWriteTo(_invocation.StdOut);
        }

        async Task WriteDateAsync(NanosecondTimestamp value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            formattingMemory.Resize(0);
            string text;
            try
            {
                if (!GnuDateFormatting.TryFormat(value, _format, GnuDateFormatDialect.Date,
                    int.MaxValue, out text, count => formattingMemory.Grow(GnuDateFormatting.EstimatedBytesPerCharacter * count)))
                {
                    await ReportAsync("formatted output exceeds the string length limit").ConfigureAwait(false);
                    outputOpen = false;
                    return;
                }
            }
            catch (MemoryBudgetExceededException)
            {
                await ReportAsync("shared memory budget exhausted").ConfigureAwait(false);
                outputOpen = false;
                return;
            }
            catch (GnuDateFormatException ex)
            {
                await ReportAsync(ex.Message).ConfigureAwait(false);
                outputOpen = false;
                return;
            }

            var appended = await host.WriteAsync(_invocation.StdOut, Utf8Text.EncodeLine(text), cancellationToken).ConfigureAwait(false);
            outputOpen = appended.CanAcceptMore;
            diagnostics.Observe(_invocation.StdOut, appended);
            if (appended.IsError)
            {
                exitCode = 1;
                await diagnostics.ReportOutputFailureAsync("date", _invocation.StdOut, appended, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
