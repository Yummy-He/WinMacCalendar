using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinMacCalendar;

public sealed partial class CalendarCard
{
    private const double AxisWidth = 31;
    private const double TickOffset = 8;
    private const double RailWidth = 2.5;

    private sealed class TimeIndicatorSlot
    {
        public required Canvas Canvas { get; init; }
        public required DateTime From { get; init; }
        public required DateTime Until { get; init; }
        public required int StartHour { get; init; }
        public required int EndHour { get; init; }
        public required Border Line { get; init; }
        public required Ellipse Dot { get; init; }
    }

    private TimeIndicatorSlot? activeIndicator;

    public bool UpdateTimeIndicator(DateTime currentTime)
    {
        if (activeIndicator is not { } slot) return false;
        if (currentTime.Date != now.Date || currentTime < slot.From || currentTime > slot.Until) return false;
        double step = Step(slot.Canvas, slot.StartHour, slot.EndHour);
        if (step <= 0) return false;
        now = currentTime;
        double y = TickOffset + (currentTime - slot.From).TotalHours * step;
        Canvas.SetTop(slot.Line, y);
        Canvas.SetTop(slot.Dot, y - 2.1);
        return true;
    }

    private List<Entry> TimelineDay(DateTime day)
    {
        var nextDay = day.AddDays(1);
        return entries.Where(e => e.On(day) || (!e.AllDay && e.Start >= nextDay && e.Start - EffectiveTravel(e) < nextDay))
            .OrderByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();
    }

    private void Timeline(bool wide)
    {
        var today = TimelineDay(now.Date);
        var tomorrow = now.Date.AddDays(1);
        int todayStart = Math.Min(now.Hour, 20);
        int maxSingleEnd = Math.Min(todayStart + 7, 24);
        int minSingleEnd = Math.Min(todayStart + 4, 24);

        // Compute the latest ending hour among today's timed events after todayStart.
        int latestTodayEnd = minSingleEnd;
        foreach (var ev in today.Where(e => !e.AllDay && e.Start < tomorrow && e.End > now.Date.AddHours(todayStart)))
        {
            double endHour = Math.Min(24, (ev.End - now.Date).TotalHours);
            latestTodayEnd = Math.Max(latestTodayEnd, (int)Math.Ceiling(endHour));
        }
        latestTodayEnd = Math.Clamp(latestTodayEnd, minSingleEnd, 24);

        // Apple elastic Today rule:
        // - If all remaining events today fit within a single 4..7h column (e.g. 15:59 -> 15..22 = 7h),
        //   stretch column 1 to fit them and keep the right side for tomorrow / next 3 days.
        // - Only split today across 2 columns when the required span exceeds 7h (e.g. 12:05 -> 12..22 = 10h -> 12..17 + 17..22).
        if (latestTodayEnd > maxSingleEnd)
        {
            int totalSpan = latestTodayEnd - todayStart;
            int col1Span = Math.Clamp((int)Math.Ceiling(totalSpan / 2.0), 4, 7);
            int col1End = Math.Min(todayStart + col1Span, 24);
            int col2End = Math.Clamp(latestTodayEnd, Math.Min(col1End + 4, 24), Math.Min(col1End + 7, 24));
            TimelineExtendedToday(wide, today, todayStart, col1End, col2End);
            return;
        }

        int todayEnd = Math.Clamp(latestTodayEnd, minSingleEnd, maxSingleEnd);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wide ? 2 : 1, GridUnitType.Star) });

        var left = TodayPlots(today, todayStart, todayEnd);
        left.Margin = new Thickness(0, 0, 5, 0);
        layout.Children.Add(left);

        int days = wide ? 3 : 1;
        var future = BuildFutureColumns(days, wide, marginLeft: wide ? 4 : 3.5);
        Grid.SetColumn(future, 1);
        layout.Children.Add(future);
        body.Children.Add(layout);
    }

    private void TimelineExtendedToday(bool wide, List<Entry> today, int todayStart, int todayEnd, int today2End)
    {
        var layout = TodayPlots(today, todayStart, todayEnd, today2End, wide);
        if (wide)
        {
            var future = BuildFutureColumns(days: 2, wide: true, marginLeft: 2.5);
            Grid.SetColumn(future, 2);
            Grid.SetRowSpan(future, 4);
            layout.Children.Add(future);
        }
        body.Children.Add(layout);
    }

    private Grid TodayPlots(List<Entry> today, int start, int end, int? continuationEnd = null, bool wide = false)
    {
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        if (continuationEnd.HasValue) layout.ColumnDefinitions.Add(new ColumnDefinition());
        // Extended Week reserves half the width for the two following days.
        if (wide) layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        // Both plots share the space left by the actual header, strip and overflow heights.
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        layout.Children.Add(Tap(DateMark(), "今天的全部日程", () => openDay(now.Date), radius: 6, horizontalAlignment: HorizontalAlignment.Left));
        int last = continuationEnd.HasValue ? 1 : 0;
        double axis = last == 1 && end < 10 ? 25 : AxisWidth;
        var allDay = today.Where(e => e.AllDay).ToList();
        if (allDay.Count > 0)
        {
            var strip = AllDayStrip(now.Date, allDay);
            strip.Margin = new Thickness(axis, 2, last == 1 ? 5 : 0, 0);
            Grid.SetRow(strip, 1);
            layout.Children.Add(strip);
        }
        for (int i = 0; i <= last; i++)
        {
            var canvas = Plot(now.Date, today, i == 0 ? start : end, i == 0 ? end : continuationEnd.GetValueOrDefault(), true, i == 0 ? axis : AxisWidth);
            canvas.Margin = new Thickness(i == 0 ? 0 : 4, allDay.Count > 0 ? 10 : 16, i < last ? (wide ? 7 : 5) : wide ? 5 : 0, 2);
            Grid.SetRow(canvas, 2);
            Grid.SetColumn(canvas, i);
            layout.Children.Add(canvas);
        }
        var after = OverflowAfter(now.Date, today, continuationEnd ?? end);
        if (after.Count > 0)
        {
            var more = MoreIndicator(after, now.Date, leftInset: 0, fontSize: 11.5);
            more.Margin = new Thickness(last == 1 ? AxisWidth + (wide ? 4.5 : 7) : axis + 2, 0, 0, 0);
            if (last == 1) more.RenderTransform = new TranslateTransform(0, -2.5);
            Grid.SetRow(more, 3);
            Grid.SetColumn(more, last);
            layout.Children.Add(more);
        }
        return layout;
    }

    private Grid BuildFutureColumns(int days, bool wide, double marginLeft)
    {
        var next = Enumerable.Range(1, days).Select(i => now.Date.AddDays(i)).ToArray();
        var groups = next.Select(TimelineDay).ToList();
        var (start, end) = FutureHours(next, groups);

        var overflows = Enumerable.Range(0, days).Select(i => OverflowAfter(next[i], groups[i], end)).ToList();
        bool anyOverflow = overflows.Any(o => o.Count > 0);

        var future = new Grid { Margin = new Thickness(marginLeft, 0, 0, 2) };
        future.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(AxisWidth + (wide ? 1 : 0)) });
        for (int i = 0; i < days; i++)
        {
            if (i > 0) future.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9) });
            future.ColumnDefinitions.Add(new ColumnDefinition());
        }
        future.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Day heading
        future.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // All-day strip
        future.RowDefinitions.Add(new RowDefinition());                           // Timeline plot
        future.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Overflow ("其他 N 个日程")

        bool hasAllDay = groups.Any(group => group.Any(e => e.AllDay));
        for (int i = 0; i < days; i++)
        {
            var day = next[i];
            var label = Text(wide ? day.ToString("dddd", Dates.Chinese) : "明天", 12, muted, FontWeights.Normal);
            string dayTip = showLunar
                ? day.ToString("M月d日") + " " + Dates.LunarDate(day) + "的全部日程"
                : day.ToString("M月d日") + "的全部日程";
            var heading = Tap(label, dayTip, () => openDay(day), radius: 4, horizontalAlignment: HorizontalAlignment.Left);
            heading.Margin = new Thickness(0, 0, 0, wide && hasAllDay ? 6 : 4);
            int column = 1 + 2 * i;
            Grid.SetColumn(heading, column);
            future.Children.Add(heading);

            var all = groups[i].Where(e => e.AllDay).ToList();
            if (all.Count > 0)
            {
                var strip = AllDayStrip(day, all);
                Grid.SetRow(strip, 1);
                Grid.SetColumn(strip, column);
                future.Children.Add(strip);
            }

            var canvas = Plot(day, groups[i], start, end, false);
            canvas.Margin = new Thickness(0, hasAllDay ? 9 : 8, 0, 0);
            Grid.SetRow(canvas, 2);
            Grid.SetColumn(canvas, column);
            future.Children.Add(canvas);

            if (overflows[i].Count > 0)
            {
                var more = MoreIndicator(overflows[i], day, leftInset: 2);
                more.Margin = new Thickness(0, 2, 0, 0);
                Grid.SetRow(more, 3);
                Grid.SetColumn(more, column);
                future.Children.Add(more);
            }
            else if (anyOverflow)
            {
                var spacer = new Border { Height = 16 };
                Grid.SetRow(spacer, 3);
                Grid.SetColumn(spacer, column);
                future.Children.Add(spacer);
            }
        }

        var axis = new Canvas { Margin = new Thickness(0, hasAllDay ? 9 : 8, 0, 0), ClipToBounds = true };
        axis.SizeChanged += (_, _) => DrawTicks(axis, start, end, 0, false, true);
        Grid.SetRow(axis, 2);
        future.Children.Add(axis);

        return future;
    }

    private List<Entry> OverflowAfter(DateTime day, List<Entry> dayEntries, int endHour)
    {
        var cutoff = day.AddHours(endHour);
        var nextDay = day.AddDays(1);
        return dayEntries
            .Where(e => !e.AllDay && e.Start < nextDay && e.Start - EffectiveTravel(e) >= cutoff)
            .OrderBy(e => e.Start)
            .ToList();
    }

    private FrameworkElement AllDayStrip(DateTime date, List<Entry> events)
    {
        if (events.Count >= 2)
            return AllDaySummaryTile(date, events, EventStyle.Strip);
        var strip = new DockPanel { Height = 21 };
        strip.Children.Add(EventTile(events[0], EventStyle.Strip, showTravel: false));
        return strip;
    }

    private (int Start, int End) FutureHours(DateTime[] dates, List<List<Entry>> groups)
    {
        var perDay = new List<List<(double StartHour, double EndHour)>>();
        for (int i = 0; i < dates.Length; i++)
        {
            var nextDay = dates[i].AddDays(1);
            var list = new List<(double, double)>();
            foreach (var ev in groups[i].Where(e => !e.AllDay && e.Start < nextDay))
            {
                double s = Math.Max(0, (ev.Start - EffectiveTravel(ev) - dates[i]).TotalHours);
                double eHour = Math.Min(24, (ev.End - dates[i]).TotalHours);
                list.Add((s, eHour));
            }
            perDay.Add(list);
        }

        // Anchor on the first future day that has timed events (typically tomorrow) so later days' early
        // morning events never chop off tomorrow's afternoon schedule.
        int anchorIdx = perDay.FindIndex(l => l.Count > 0);
        if (anchorIdx < 0) return (9, 16);

        var anchor = perDay[anchorIdx];
        int start = Math.Clamp((int)Math.Floor(anchor.Min(t => t.StartHour)), 0, 20);
        int maxWindowEnd = Math.Min(start + 7, 24);
        double anchorLatest = anchor
            .Where(t => t.StartHour < maxWindowEnd)
            .Select(t => Math.Min(t.EndHour, maxWindowEnd))
            .DefaultIfEmpty(Math.Min(anchor.Max(t => t.EndHour), maxWindowEnd))
            .Max();
        int end = Math.Clamp((int)Math.Ceiling(anchorLatest), Math.Min(start + 4, 24), maxWindowEnd);

        // Expand slightly to also include compatible events on subsequent days if total span stays within 7h.
        for (int i = anchorIdx + 1; i < perDay.Count; i++)
        {
            foreach (var (s, eHour) in perDay[i])
            {
                int candStart = Math.Min(start, (int)Math.Floor(s));
                int candEnd = Math.Max(end, (int)Math.Ceiling(eHour));
                if (candEnd - candStart <= 7 && candStart >= 0 && candEnd <= 24)
                {
                    start = candStart;
                    end = candEnd;
                }
            }
        }
        return (start, end);
    }

    private Canvas Plot(DateTime date, List<Entry> entries, int start, int end, bool current, double gutter = 0)
    {
        var canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        canvas.SizeChanged += (_, _) => DrawTimeline(canvas, date, entries, start, end, current, gutter);
        return canvas;
    }

    private static void Place(Canvas canvas, UIElement item, double x, double y)
    {
        Canvas.SetLeft(item, x);
        Canvas.SetTop(item, y);
        canvas.Children.Add(item);
    }

    private static double Step(Canvas canvas, int start, int end) => (canvas.ActualHeight - TickOffset - 10) / (end - start);

    private void DrawTicks(Canvas canvas, int start, int end, double inset, bool lines, bool labels)
    {
        canvas.Children.Clear();
        double step = Step(canvas, start, end);
        if (step <= 0 || canvas.ActualWidth <= inset) return;
        for (int h = start; h <= end; h++)
        {
            double y = TickOffset + (h - start) * step;
            if (labels)
            {
                var label = Text($"{h % 24} 时", 11, muted, FontWeights.Medium);
                label.Width = Math.Max(0, (lines ? inset : canvas.ActualWidth) - 4);
                label.TextAlignment = TextAlignment.Right;
                label.TextTrimming = TextTrimming.None;
                Place(canvas, label, 0, y - 6.5);
            }
            if (lines) Place(canvas, new Border { Width = canvas.ActualWidth - inset, Height = 0.55, Background = Paint("#C6C6C8", "#505054") }, inset, y);
        }
    }

    private Button TimedBlock(Entry ev, double width, double height, double travelHeight)
    {
        var colors = Colors(ev, true);
        var rows = new Grid { ClipToBounds = true };
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(travelHeight) });
        rows.RowDefinitions.Add(new RowDefinition());

        var effectiveTravel = EffectiveTravel(ev);
        if (travelHeight > 0 && effectiveTravel > TimeSpan.Zero)
        {
            const double diameter = 2.8, pitch = 5.65, minLabelHeight = 21;
            double topInset = travelHeight < minLabelHeight ? 3 : 2;
            var dots = new Canvas
            {
                Width = diameter,
                Margin = new Thickness(3 + (RailWidth - diameter) / 2, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                ClipToBounds = true
            };
            for (double y = travelHeight - pitch + (travelHeight >= minLabelHeight ? 2 : 0); y >= topInset; y -= pitch)
                Place(dots, new Ellipse { Width = diameter, Height = diameter, Fill = colors.Accent }, 0, y);
            if (dots.Children.Count == 0 && travelHeight >= diameter)
                Place(dots, new Ellipse { Width = diameter, Height = diameter, Fill = colors.Accent }, 0, (travelHeight - diameter) / 2);
            rows.Children.Add(dots);

            if (travelHeight >= minLabelHeight)
            {
                var travel = Text(FormatTravelDuration(effectiveTravel), 12, colors.SubText);
                travel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (travel.DesiredSize.Width + 13 <= width && travel.DesiredSize.Height + 5 <= travelHeight)
                {
                    travel.VerticalAlignment = VerticalAlignment.Top;
                    travel.Margin = new Thickness(10, 4, 3, 0);
                    rows.Children.Add(travel);
                }
            }
            if (travelHeight < height)
                rows.Children.Add(new Border
                {
                    Height = .55, VerticalAlignment = VerticalAlignment.Bottom,
                    Background = colors.Divider
                });
        }

        if (travelHeight < height)
        {
            var rail = new Border
            {
                Width = RailWidth,
                CornerRadius = new CornerRadius(RailWidth / 2),
                Background = colors.Accent,
                Margin = new Thickness(3, travelHeight > 0 ? 0 : 2, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetRow(rail, 1);
            rows.Children.Add(rail);

            const double bodyFont = 12.5, lineHeight = 15.5, topPadding = 2;
            double bodyHeight = height - travelHeight - topPadding;
            var labels = new StackPanel { Margin = new Thickness(9, topPadding, 3, 0), VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
            bool hasLocation = !string.IsNullOrWhiteSpace(ev.Location);
            var title = Text(ev.Title, bodyFont, colors.Text, FontWeights.SemiBold);
            title.TextWrapping = bodyHeight < (hasLocation ? 4 : 3) * lineHeight ? TextWrapping.NoWrap : TextWrapping.Wrap;
            title.MaxHeight = 2 * lineHeight;
            TightLines(title, lineHeight);
            labels.Children.Add(title);

            if (bodyHeight >= 2 * lineHeight)
            {
                var startText = Text(ev.Start.ToString("HH:mm"), bodyFont, colors.SubText);
                TightLines(startText, lineHeight);
                labels.Children.Add(startText);
            }
            if (hasLocation && bodyHeight >= 3 * lineHeight)
            {
                var locText = Text(ev.Location, bodyFont, colors.SubText);
                TightLines(locText, lineHeight);
                labels.Children.Add(locText);
            }

            Grid.SetRow(labels, 1);
            rows.Children.Add(labels);
        }

        var shape = new Border { CornerRadius = new CornerRadius(4), Background = colors.Wash, Child = rows };
        string name = ev.Source.Name + " · " + ev.Title + " · " + ev.TimeRange;
        if (effectiveTravel > TimeSpan.Zero)
            name += $" · {(ev.Start - effectiveTravel):HH:mm} 出发（行程 {(int)effectiveTravel.TotalMinutes} 分钟）";
        if (!string.IsNullOrWhiteSpace(ev.Location))
            name += " · " + ev.Location;
        var button = Tap(shape, name, () => openEvent(ev), highlightBackground: false, radius: 4, tooltip: BuildEventToolTip(ev));
        button.Width = width;
        button.Height = height;
        button.ClipToBounds = true;
        return button;
    }

    private void DrawTimeline(Canvas canvas, DateTime date, List<Entry> all, int start, int end, bool current, double gutter)
    {
        DrawTicks(canvas, start, end, gutter, true, current);
        double step = Step(canvas, start, end);
        if (step <= 0 || canvas.ActualWidth <= gutter) return;
        var from = date.AddHours(start);
        var until = date.AddHours(end);
        var events = all.Where(e => !e.AllDay && e.Start - EffectiveTravel(e) < until && (e.End > from || e.Start == from))
            .OrderBy(e => e.Start - EffectiveTravel(e)).ToList();

        int index = 0;
        while (index < events.Count)
        {
            var group = new List<(Entry Event, int Lane)>();
            var ends = new List<DateTime>();
            var boundary = events[index].End;
            do
            {
                var ev = events[index++];
                var evTravel = EffectiveTravel(ev);
                int lane = ends.FindIndex(t => t <= ev.Start - evTravel);
                if (lane < 0) { lane = ends.Count; ends.Add(ev.End); } else ends[lane] = ev.End;
                group.Add((ev, lane));
                if (ev.End > boundary) boundary = ev.End;
            } while (index < events.Count && events[index].Start - EffectiveTravel(events[index]) < boundary);

            double width = (canvas.ActualWidth - gutter) / ends.Count;
            foreach (var (ev, lane) in group)
            {
                var evTravel = EffectiveTravel(ev);
                double top = Math.Max(0, (ev.Start - evTravel - from).TotalHours) * step + TickOffset;
                double bottom = Math.Min(end - start, (ev.End - from).TotalHours) * step + TickOffset;
                double rawHeight = bottom - top;
                double height = ev.End > from && ev.Start < until ? Math.Max(16, rawHeight) : Math.Max(4, rawHeight);
                double travelHeight = ev.Start >= until ? height :
                    Math.Clamp((ev.Start - from).TotalHours * step + TickOffset - top, 0, Math.Max(0, rawHeight));
                var block = TimedBlock(ev, Math.Max(1, width - (ends.Count > 1 ? 1 : 0)), height, travelHeight);
                Place(canvas, block, gutter + lane * width, top);
            }
        }

        if (current && now >= from && now <= until)
        {
            double y = TickOffset + (now - from).TotalHours * step;
            var line = new Border { Width = canvas.ActualWidth, Height = 1.3, Background = red, IsHitTestVisible = false };
            var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = red, IsHitTestVisible = false };
            Place(canvas, line, 0, y);
            Place(canvas, dot, 0, y - 2.1);
            activeIndicator = new TimeIndicatorSlot
            {
                Canvas = canvas,
                From = from,
                Until = until,
                StartHour = start,
                EndHour = end,
                Line = line,
                Dot = dot
            };
        }
    }
}
