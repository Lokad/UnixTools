using System;
using System.Globalization;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static class DateExpression
{
    private readonly record struct RelativeUnit(int Factor, bool Calendar);

    internal const int MaximumInputCharacters = 4096;
    private static readonly string[] CalendarFormats =
    [
        "M/d/yyyy", "yyyy/M/d",
        "MMM d yyyy", "MMMM d yyyy", "MMM d, yyyy", "MMMM d, yyyy",
        "d MMM yyyy", "d MMMM yyyy"
    ];
    private static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-ddzzz",
        "yyyy-MM-dd HH", "yyyy-MM-dd HHzzz",
        "ddd, dd MMM yyyy HH:mm:sszzz",
        "yyyy-MM-dd H:m", "yyyy-MM-dd H:mzzz",
        "yyyy-MM-dd H:m:s", "yyyy-MM-dd H:m:szzz",
        "yyyy-MM-dd H:m:s.FFFFFFF", "yyyy-MM-dd H:m:s.FFFFFFFzzz",
        "yyyy-MM-dd htt", "yyyy-MM-dd httzzz",
        "yyyy-MM-dd h:mtt", "yyyy-MM-dd h:mttzzz",
        "yyyy-MM-dd h:m:stt", "yyyy-MM-dd h:m:sttzzz"
    ];

    // This is a deliberately bounded grammar, not the culture-dependent general date parser.
    // Reuse exact calendar parsing for validity; GNU expressions have their own UTC semantics.
    internal static bool TryParse(string input, DateTimeOffset now, out NanosecondTimestamp value)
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
        if (TryOrigin(text, allowZoneOnly: true, out value))
            return true;

        var words = text.ToString().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 2 && (words.Length == 1 || words[0].Equals("next", StringComparison.OrdinalIgnoreCase) ||
            words[0].Equals("last", StringComparison.OrdinalIgnoreCase)) && TryWeekday(words[^1], out var weekday))
        {
            var days = ((int)weekday - (int)now.UtcDateTime.DayOfWeek + 7) % 7;
            if (words.Length == 2)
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
            if (!TryOrigin(string.Join(' ', words, 0, count), allowZoneOnly: false, out var absolute))
                continue;
            if (count == 2 && words[0].Length == 10 && TryUnit(words[count], out _) &&
                long.TryParse(words[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                continue;
            // A signed number immediately after a clock is a zone. If the longer
            // prefix failed, never reinterpret an invalid zone as a relative count.
            if (words[count][0] is '+' or '-' && EndsInClock(words[count - 1]))
                return false;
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

        static bool EndsInClock(ReadOnlySpan<char> text)
        {
            var clock = text[(text.LastIndexOfAny(' ', 'T', 't') + 1)..];
            return clock.Contains(':') && clock.IndexOfAny('+', '-') < 0 && char.IsAsciiDigit(clock[^1]);
        }

        static int? NamedZoneHours(ReadOnlySpan<char> name)
        {
            if (name.Length == 1)
            {
                var letter = char.ToUpperInvariant(name[0]);
                return letter switch
                {
                    >= 'A' and <= 'I' => letter - 'A' + 1,
                    >= 'K' and <= 'M' => letter - 'A',
                    >= 'N' and <= 'Y' => 'N' - letter - 1,
                    'J' or 'Z' => 0,
                    _ => null
                };
            }
            if (name.Length != 3)
                return null;
            Span<char> upper = stackalloc char[3];
            name.ToUpperInvariant(upper);
            return upper switch
            {
                "UTC" or "GMT" => 0,
                "EDT" => -4,
                "EST" or "CDT" => -5,
                "CST" or "MDT" => -6,
                "MST" or "PDT" => -7,
                "PST" => -8,
                _ => null
            };
        }

        bool TryOrigin(ReadOnlySpan<char> source, bool allowZoneOnly, out NanosecondTimestamp timestamp)
        {
            if (TryAbsolute(source, out timestamp))
                return true;

            // Anchor clocks to the supplied UTC day. Let the timestamp parser
            // apply the offset and preserve fractional nanoseconds as usual.
            var clock = source;
            ReadOnlySpan<char> zone = default;
            var space = source.IndexOfAny(' ', '\t');
            if (NamedZoneHours(source) != null)
            {
                if (!allowZoneOnly)
                    return false;
                zone = source;
                clock = "00:00";
            }
            else if (space > 0 && NamedZoneHours(source[..space]) != null)
            {
                zone = source[..space];
                clock = source[space..].TrimStart();
            }
            if (clock.IsEmpty || !char.IsAsciiDigit(clock[0]))
                return false;
            if (!clock.Contains(':') && !HasMeridiem(clock))
                return false;

            Span<char> dated = stackalloc char[source.Length + 18];
            if (!now.UtcDateTime.TryFormat(dated, out var length, "yyyy-MM-dd ", CultureInfo.InvariantCulture))
                return false;
            clock.CopyTo(dated[length..]);
            length += clock.Length;
            if (!zone.IsEmpty)
            {
                dated[length++] = ' ';
                zone.CopyTo(dated[length..]);
                length += zone.Length;
            }
            return TryAbsolute(dated[..length], out timestamp);
        }

        static bool HasMeridiem(ReadOnlySpan<char> clock) =>
            clock.Contains("am", StringComparison.OrdinalIgnoreCase) ||
            clock.Contains("pm", StringComparison.OrdinalIgnoreCase);

        static bool TryAbsolute(ReadOnlySpan<char> source, out NanosecondTimestamp timestamp)
        {
            timestamp = default;
            const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces;
            var calendar = source;
            if (source.EndsWith("UTC", StringComparison.OrdinalIgnoreCase))
                calendar = source[..^3].TrimEnd(" \t");
            else if (source.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                calendar = source[..^1].TrimEnd(" \t");
            if (DateOnly.TryParseExact(calendar, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                calendar.IndexOfAny('/', ' ', '\t') >= 0 && DateOnly.TryParseExact(calendar, CalendarFormats,
                    CultureInfo.InvariantCulture, DateTimeStyles.AllowInnerWhite, out date))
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
                    // The framework also accepts hour zero with AM/PM.
                    if (clock.Length > 1 && clock[0] == '0' && clock[1] is not (>= '1' and <= '9')
                        && HasMeridiem(clock))
                        return false;
                    if (clock.StartsWith("24", StringComparison.Ordinal) &&
                        (clock.Length == 2 || !char.IsAsciiDigit(clock[2])))
                        return false;
                }
            }
            var sign = source.LastIndexOfAny('+', '-');
            var zoneStart = source.LastIndexOfAny(' ', '\t') + 1;
            if (source.EndsWith("UTC", StringComparison.OrdinalIgnoreCase))
                zoneStart = source.Length - 3;
            else if (source.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                zoneStart = source.Length - 1;
            if (zoneStart > 0 && NamedZoneHours(source[zoneStart..]) is { } hours)
            {
                length = zoneStart;
                buffer[length++] = hours < 0 ? '-' : '+';
                buffer[length++] = (char)('0' + Math.Abs(hours) / 10);
                buffer[length++] = (char)('0' + Math.Abs(hours) % 10);
                ":00".CopyTo(buffer[length..]);
                length += 3;
            }
            else if (sign >= 10)
            {
                if (source[..sign].TrimEnd().Length == 10)
                    return false;
                var offset = source[(sign + 1)..];
                if (offset.Length is >= 1 and <= 4 && offset.IndexOfAnyExceptInRange('0', '9') < 0 &&
                    (offset.Length == 4 || EndsInClock(source[..sign].TrimEnd())))
                {
                    var hourDigits = offset.Length <= 2 ? offset.Length : offset.Length - 2;
                    length = sign + 1;
                    buffer[length++] = hourDigits == 2 ? offset[0] : '0';
                    buffer[length++] = offset[hourDigits - 1];
                    buffer[length++] = ':';
                    buffer[length++] = offset.Length > 2 ? offset[^2] : '0';
                    buffer[length++] = offset.Length > 2 ? offset[^1] : '0';
                }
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
