using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;

namespace WinMacCalendar;

public sealed record Entry(
    Resource File,
    string Title,
    DateTime Start,
    DateTime End,
    bool AllDay,
    bool Editable,
    TimeSpan Travel = default,
    bool Holiday = false,
    string Location = "",
    string Description = "",
    string RecurrenceSummary = "")
{
    public CalendarSource Source { get; init; } = CalendarSource.Local;
    public bool On(DateTime day) => Start < day.AddDays(1) && (End > day || Start.Date == day);
    public string TimeRange => AllDay ? "全天" : $"{Start:HH:mm} – {End:HH:mm}";
}

public static class Events
{
    public static bool SameEventVersion(string local, string remote)
    {
        var a = Calendar.Load(local)?.Events.SingleOrDefault();
        var b = Calendar.Load(remote)?.Events.SingleOrDefault();
        return a != null && b != null && a.Uid == b.Uid && a.Summary == b.Summary && a.Sequence == b.Sequence
            && Equals(a.DtStart, b.DtStart) && Equals(a.DtEnd, b.DtEnd);
    }

    private static DateTime Local(CalDateTime t) => !t.HasTime || t.TzId is null ? t.Value : t.AsUtc.ToLocalTime();
    private static CalDateTime Stamp(DateTime t, bool allDay) => allDay ? new(t.Year, t.Month, t.Day) : new(t.ToUniversalTime(), "UTC");

    private static string DescribeRecurrence(CalendarEvent ev)
    {
        var rrule = ev.RecurrenceRule;
        if (rrule != null)
        {
            string unit = rrule.Frequency switch
            {
                FrequencyType.Daily => "天",
                FrequencyType.Weekly => "周",
                FrequencyType.Monthly => "个月",
                FrequencyType.Yearly => "年",
                _ => ""
            };
            if (unit != "")
            {
                int interval = Math.Max(1, rrule.Interval);
                string freq = interval == 1 ? (unit == "个月" ? "每月" : "每" + unit) : $"每 {interval} {unit}";
                if (rrule.Until != null)
                    return $"{freq}重复，截至 {Local(rrule.Until):yyyy年M月d日}";
                if (rrule.Count is > 0)
                    return $"{freq}重复（共 {rrule.Count} 次）";
                return $"{freq}重复";
            }
            return "重复日程";
        }
        if (ev.Properties.Any(p => p.Name is "RDATE" or "RECURRENCE-ID")) return "重复日程";
        return "";
    }

    private static int IndexOfLineToken(ReadOnlySpan<char> span, ReadOnlySpan<char> token, int startIndex = 0)
    {
        int pos = startIndex;
        while (pos < span.Length)
        {
            int rel = span[pos..].IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (rel < 0) return -1;
            int idx = pos + rel;
            bool atLineStart = idx == 0 || span[idx - 1] is '\n' or '\r';
            int after = idx + token.Length;
            bool atLineEnd = after == span.Length || span[after] is '\r' or '\n';
            if (atLineStart && atLineEnd) return idx;
            pos = idx + 1;
        }
        return -1;
    }

    private static int IndexOfLineProperty(ReadOnlySpan<char> span, ReadOnlySpan<char> propName, int startIndex = 0)
    {
        int pos = startIndex;
        while (pos < span.Length)
        {
            int rel = span[pos..].IndexOf(propName, StringComparison.OrdinalIgnoreCase);
            if (rel < 0) return -1;
            int idx = pos + rel;
            bool atLineStart = idx == 0 || span[idx - 1] is '\n' or '\r';
            int after = idx + propName.Length;
            bool validDelim = after < span.Length && (span[after] == ':' || span[after] == ';');
            if (atLineStart && validDelim) return idx;
            pos = idx + 1;
        }
        return -1;
    }

    private static bool TryExtractIsoDate(ReadOnlySpan<char> vevent, ReadOnlySpan<char> propName, out DateTime date)
    {
        date = default;
        int idx = IndexOfLineProperty(vevent, propName);
        if (idx < 0) return false;

        int colon = -1;
        for (int i = idx + propName.Length; i < vevent.Length; i++)
        {
            char ch = vevent[i];
            if (ch == ':') { colon = i; break; }
            if (ch == '\r')
            {
                if (i + 1 < vevent.Length && vevent[i + 1] == '\n') i++;
                if (i + 1 < vevent.Length && (vevent[i + 1] == ' ' || vevent[i + 1] == '\t')) { i++; continue; }
                return false;
            }
            if (ch == '\n')
            {
                if (i + 1 < vevent.Length && (vevent[i + 1] == ' ' || vevent[i + 1] == '\t')) { i++; continue; }
                return false;
            }
        }
        if (colon < 0 || colon + 9 > vevent.Length) return false;

        int pos = colon + 1;
        // Expect YYYYMMDD (at least 8 ASCII digits immediately after ':'; folded values fall back to Ical.Net)
        for (int i = 0; i < 8; i++)
            if (!char.IsAsciiDigit(vevent[pos + i])) return false;
        int y = (vevent[pos] - '0') * 1000 + (vevent[pos + 1] - '0') * 100 + (vevent[pos + 2] - '0') * 10 + (vevent[pos + 3] - '0');
        int m = (vevent[pos + 4] - '0') * 10 + (vevent[pos + 5] - '0');
        int d = (vevent[pos + 6] - '0') * 10 + (vevent[pos + 7] - '0');
        if (y is < 1900 or > 2200 || m is < 1 or > 12 || d is < 1 or > 31) return false;
        try { date = new DateTime(y, m, d); return true; }
        catch { return false; }
    }

    // Fast allocation-free prefilter scoped strictly to a single VEVENT body (ignoring VTIMEZONE),
    // avoiding heavy Ical.Net deserialization on years of historical/distant non-recurring events.
    private static bool MightIntersect(string ics, DateTime from, DateTime to)
    {
        var span = ics.AsSpan();
        int firstEvent = IndexOfLineToken(span, "BEGIN:VEVENT");
        if (firstEvent < 0) return true;
        int bodyStart = firstEvent + "BEGIN:VEVENT".Length;
        if (IndexOfLineToken(span, "BEGIN:VEVENT", bodyStart) >= 0)
            return true; // Multiple VEVENTs in one file: let Ical.Net parse fully.
        int endEvent = IndexOfLineToken(span, "END:VEVENT", bodyStart);
        if (endEvent < 0) return true;

        var vevent = span.Slice(bodyStart, endEvent - bodyStart);
        if (IndexOfLineProperty(vevent, "RRULE") >= 0
            || IndexOfLineProperty(vevent, "RDATE") >= 0
            || IndexOfLineProperty(vevent, "RECURRENCE-ID") >= 0)
            return true;

        if (!TryExtractIsoDate(vevent, "DTSTART", out var startDate))
            return true;
        if (startDate > to.Date.AddDays(2)) return false;

        if (TryExtractIsoDate(vevent, "DTEND", out var endDate))
        {
            if (endDate < from.Date.AddDays(-2)) return false;
        }
        else if (IndexOfLineProperty(vevent, "DURATION") < 0 && startDate < from.Date.AddDays(-2))
        {
            return false;
        }
        return true;
    }

    public static List<Entry> Expand(Resource file, DateTime from, DateTime to)
    {
        if (!MightIntersect(file.Ics, from, to)) return [];
        var cal = Calendar.Load(file.Ics) ?? throw new FormatException("日历数据为空");
        var result = new List<Entry>();
        // The search bounds are local wall-clock dates. Ical.Net rejects DateTimeKind.Local
        // without a TZID, which DateTime.Today carries but a constructed month boundary does not.
        var lower = new CalDateTime(DateTime.SpecifyKind(from.AddDays(-1), DateTimeKind.Unspecified));
        var upper = new CalDateTime(DateTime.SpecifyKind(to.AddDays(1), DateTimeKind.Unspecified));
        foreach (var occurrence in cal.GetOccurrences(lower).TakeWhileBefore(upper))
        {
            if (occurrence.Source is not CalendarEvent ev || string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            var period = occurrence.Period;
            var start = Local(period.StartTime);
            bool allDay = !period.StartTime.HasTime;
            var end = period.EffectiveEndTime is { } finish ? Local(finish) : (allDay ? start.AddDays(1) : start);
            if (allDay && end <= start) end = start.AddDays(1);
            if (start >= to || (end <= from && start < from)) continue;
            bool editable = cal.Events.Count == 1 && !ev.Properties.Any(p => p.Name is "RRULE" or "RDATE" or "RECURRENCE-ID")
                && ev.Attendees.Count == 0 && ev.Organizer is null;
            var travel = TimeSpan.Zero;
            var property = ev.Properties.FirstOrDefault(p => p.Name == "X-APPLE-TRAVEL-DURATION");
            if (property?.Value is { } value)
            {
                try { travel = System.Xml.XmlConvert.ToTimeSpan(value.ToString()!); }
                catch (FormatException) { }
                catch (OverflowException) { }
            }
            if (travel < TimeSpan.Zero || travel > TimeSpan.FromDays(1)) travel = TimeSpan.Zero;
            bool holiday = ev.Categories.Any(IsHolidayCategory)
                || ev.Properties.Any(p => string.Equals(p.Name, "X-APPLE-SPECIAL-DAY", StringComparison.OrdinalIgnoreCase));
            string location = ev.Location?.Trim() ?? "";
            string description = ev.Description?.Trim() ?? "";
            string recurrence = DescribeRecurrence(ev);
            result.Add(new(file, ev.Summary ?? "无标题日程", start, end, allDay, editable,
                travel, holiday, location, description, recurrence));
        }
        return result;
    }

    private static bool IsHolidayCategory(string category) =>
        category.Contains("HOLIDAY", StringComparison.OrdinalIgnoreCase)
        || category.Contains("节假日", StringComparison.Ordinal)
        || category.Contains("節慶", StringComparison.Ordinal)
        || category.Contains("节庆", StringComparison.Ordinal)
        || category.Contains("节日", StringComparison.Ordinal)
        || category.Contains("節日", StringComparison.Ordinal)
        || category.Contains("祝日", StringComparison.Ordinal);

    public static string Write(Resource? existing, string title, DateTime start, DateTime end, bool allDay,
        string? location = null, string? description = null)
    {
        var cal = existing is null ? new Calendar() : Calendar.Load(existing.Ics)!;
        var ev = existing is null ? new CalendarEvent { Uid = Guid.NewGuid().ToString("N") } : cal.Events.Single();
        if (existing is null) cal.Events.Add(ev);
        ev.Summary = title;
        ev.DtStart = Stamp(start, allDay);
        if (ev.Duration.HasValue) ev.Duration = null;
        ev.DtEnd = Stamp(end, allDay);
        if (location != null) ev.Location = string.IsNullOrWhiteSpace(location) ? null : location.Trim();
        if (description != null) ev.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        ev.DtStamp = CalDateTime.UtcNow;
        ev.Sequence++;
        return new CalendarSerializer().SerializeToString(cal)!;
    }
}
