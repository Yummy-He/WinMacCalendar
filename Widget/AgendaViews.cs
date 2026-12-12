using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinMacCalendar;

public sealed partial class CalendarCard
{
    private enum EventStyle { Summary, List, Strip }
    private sealed record EventColors(Brush Accent, Brush Text, Brush SubText, Brush Wash, Brush Divider);
    private static readonly Dictionary<(string Accent, bool Strong, bool Night), EventColors> SharedColorCache = new();
    private static readonly Geometry CarGeometry = FreezeGeometry("M2,7 L4,2 H12 L14,7 M2,7 H14 Q15,7 15,9 V12 H1 V9 Q1,7 2,7 M3,12 V14 M13,12 V14 M3,9.5 H5 M11,9.5 H13");
    private static readonly Geometry PinGeometry = FreezeGeometry("M8,1.5 A5,5 0 0 1 13,6.5 C13,10 8,15 8,15 C8,15 3,10 3,6.5 A5,5 0 0 1 8,1.5 Z M8,4.8 A1.8,1.8 0 1 0 8,8.4 A1.8,1.8 0 1 0 8,4.8 Z");

    private static Geometry FreezeGeometry(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    private static double RelativeLuminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

    private Brush ResolveAccentBrush(string hex)
    {
        var raw = (SolidColorBrush)Palette.Color(hex);
        if (night && RelativeLuminance(raw.Color) < 0.20)
            return Palette.Color("#A1A1A6");
        return raw;
    }

    private EventColors Colors(Entry ev, bool strong)
    {
        var key = (ev.Source.Accent, strong, night);
        if (SharedColorCache.TryGetValue(key, out var cached)) return cached;

        var raw = (SolidColorBrush)Palette.Color(ev.Source.Accent);
        double lum = RelativeLuminance(raw.Color);
        bool veryDark = lum < 0.18;
        bool nearNeutral = Math.Max(raw.Color.R, Math.Max(raw.Color.G, raw.Color.B)) - Math.Min(raw.Color.R, Math.Min(raw.Color.G, raw.Color.B)) < 20;

        SolidColorBrush accent = veryDark && night
            ? (SolidColorBrush)Palette.Color("#A1A1A6")
            : veryDark && !night && !strong
                ? (SolidColorBrush)Palette.Color("#161616")
                : raw;

        Brush Mix(byte baseColor, double amount, byte alpha = 255)
        {
            byte Channel(byte value) => (byte)Math.Clamp(Math.Round(baseColor + (value - baseColor) * amount), 0, 255);
            var color = accent.Color;
            var brush = new SolidColorBrush(Color.FromArgb(alpha, Channel(color.R), Channel(color.G), Channel(color.B)));
            brush.Freeze();
            return brush;
        }

        // Let the underlying hour grid show faintly through the timeline tint.
        const byte washAlpha = 180;
        double tint = night ? 0.34 : (veryDark ? 0.16 : 0.14);
        double softTint = night ? (veryDark ? 0.20 : 0.22) : (veryDark ? 0.077 : 0.072);

        Brush wash = strong
            ? Mix(night ? (byte)36 : (byte)255, tint * 255 / washAlpha, washAlpha)
            : Mix(night ? (byte)36 : (byte)255, softTint);

        Brush text = night
            ? (nearNeutral ? Palette.Color("#F5F5F7") : Mix(255, 0.34))
            : (veryDark ? Palette.Color("#161616") : Mix(0, 0.47));

        Brush subText = night
            ? (nearNeutral ? Palette.Color("#D1D1D6") : Mix(255, 0.44, 225))
            : (veryDark ? Palette.Color("#161616") : Mix(0, 0.76));

        var colors = new EventColors(accent, text, subText, wash, Mix(0, 1, 100));
        SharedColorCache[key] = colors;
        return colors;
    }

    private static string FormatTravelDuration(TimeSpan travel) => $"行程时间 {(int)travel.TotalMinutes} 分钟";

    private TimeSpan EffectiveTravel(Entry ev) =>
        !ev.AllDay && ev.Travel > TimeSpan.Zero && travelMode != TravelDisplayMode.Never
            ? ev.Travel
            : TimeSpan.Zero;

    private bool ShouldShowTravelRow(Entry ev, bool isCompactFuture)
    {
        if (EffectiveTravel(ev) <= TimeSpan.Zero) return false;
        return travelMode switch
        {
            TravelDisplayMode.Never => false,
            TravelDisplayMode.Always => true,
            // Only dense future previews omit travel. A single Compact preview has room.
            _ => !isCompactFuture
        };
    }

    private static Path CarGlyph(Brush stroke) => new()
    {
        Width = 14,
        Height = 11,
        Stretch = Stretch.Uniform,
        Stroke = stroke,
        StrokeThickness = 1.35,
        StrokeLineJoin = PenLineJoin.Round,
        Margin = new Thickness(1, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Data = CarGeometry
    };

    private static Path PinGlyph(Brush stroke) => new()
    {
        Width = 10,
        Height = 11.5,
        Stretch = Stretch.Uniform,
        Stroke = stroke,
        StrokeThickness = 1.35,
        StrokeLineJoin = PenLineJoin.Round,
        Margin = new Thickness(1, 0, 4.5, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Data = PinGeometry
    };

    private FrameworkElement Badge(bool holiday, Brush accent, double size, Thickness? margin = null)
    {
        var badge = new Grid { Width = size, Height = size, Margin = margin ?? new Thickness(1, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.Children.Add(new Ellipse { Fill = accent });
        if (holiday)
        {
            var star = Text("★", size * 0.72, Brushes.White);
            star.HorizontalAlignment = HorizontalAlignment.Center;
            badge.Children.Add(star);
        }
        else
        {
            var glyph = new Grid { Width = size * 0.48, Height = size * 0.44 };
            glyph.Children.Add(new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(0.75), CornerRadius = new CornerRadius(1) });
            glyph.Children.Add(new Border { Background = Brushes.White, Height = 0.8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 2, 1, 0) });
            var dots = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Rows = 2, Margin = new Thickness(1.5, 3, 1.5, 1) };
            for (int i = 0; i < 6; i++) dots.Children.Add(new Ellipse { Fill = Brushes.White, Width = 0.9, Height = 0.9 });
            glyph.Children.Add(dots);
            badge.Children.Add(glyph);
        }
        return badge;
    }

    private FrameworkElement OverlappingBadges(IReadOnlyList<Entry> allDay, double size)
    {
        var row = Row();
        row.VerticalAlignment = VerticalAlignment.Center;
        row.Margin = new Thickness(1, 0, 5, 0);
        var shown = allDay.Take(3).ToList();
        double overlap = Math.Round(size * 0.36, 1);
        for (int i = 0; i < shown.Count; i++)
        {
            var ev = shown[i];
            var inner = Badge(ev.Holiday, ResolveAccentBrush(ev.Source.Accent), size, new Thickness(0));
            if (i == 0)
            {
                row.Children.Add(inner);
            }
            else
            {
                // Draw a crisp paper-colored halo behind each overlapping badge so adjacent circles separate cleanly.
                var ring = new Grid
                {
                    Width = size + 2.4,
                    Height = size + 2.4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(-overlap, -1.2, 0, -1.2)
                };
                ring.Children.Add(new Ellipse { Fill = paper });
                ring.Children.Add(inner);
                row.Children.Add(ring);
            }
        }
        return row;
    }

    private Button AllDaySummaryTile(DateTime day, IReadOnlyList<Entry> allDay, EventStyle style)
    {
        bool list = style == EventStyle.List;
        bool strip = style == EventStyle.Strip;
        double badgeSize = list ? 18 : 15;
        double fontSize = list ? 13.5 : strip ? 11.5 : 12.5;

        var content = new DockPanel
        {
            Margin = list ? new Thickness(6, 4, 10, 4) : strip ? new Thickness(0, 1, 4, 1) : new Thickness(2, 2, 4, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        Dock(content, OverlappingBadges(allDay, badgeSize), System.Windows.Controls.Dock.Left);
        if (list)
        {
            var rightAllDay = Text("全天", 13, muted);
            rightAllDay.Margin = new Thickness(8, 0, 0, 0);
            Dock(content, rightAllDay, System.Windows.Controls.Dock.Right);
        }
        content.Children.Add(Text($"{allDay.Count}个全天日程", fontSize, ink, FontWeights.SemiBold));

        var shape = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = list ? 28 : strip ? 21 : 22,
            Child = content
        };

        string label = $"{day:M月d日} {allDay.Count}个全天日程";
        var tip = BuildEventsListToolTip($"{day:M月d日} · {allDay.Count} 个全天日程", allDay);
        var button = Tap(
            shape,
            label,
            () => openDay(day),
            highlightBackground: true,
            radius: list ? 8 : 5,
            horizontalAlignment: list ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            tooltip: tip);
        button.Margin = list ? new Thickness(0, 3, 0, 3) : strip ? new Thickness(0) : new Thickness(0, 1.5, 0, 1.5);
        return button;
    }

    private sealed record DisplayUnit(Entry? Single, IReadOnlyList<Entry>? CollapsedAllDay)
    {
        public bool IsCollapsedAllDay => CollapsedAllDay != null;
        public IEnumerable<Entry> Underlying => CollapsedAllDay ?? (Single != null ? [Single] : Enumerable.Empty<Entry>());
    }

    private static List<DisplayUnit> BuildDisplayUnits(IReadOnlyList<Entry> group, int collapseAllDayThreshold)
    {
        var units = new List<DisplayUnit>();
        var allDay = group.Where(e => e.AllDay).ToList();
        if (allDay.Count >= collapseAllDayThreshold)
            units.Add(new DisplayUnit(null, allDay));
        else
            foreach (var ev in allDay) units.Add(new DisplayUnit(ev, null));

        foreach (var ev in group.Where(e => !e.AllDay))
            units.Add(new DisplayUnit(ev, null));
        return units;
    }

    private string AllDayRange(Entry ev)
    {
        var last = ev.End.Date.AddDays(-1);
        return last <= ev.Start.Date ? "全天" : ev.Start.ToString("M月d日") + "至" +
            last.ToString(last.Month == ev.Start.Month && last.Year == ev.Start.Year ? "d日" : "M月d日");
    }

    private Button EventTile(Entry ev, EventStyle style, bool showTravel = true, bool showLocation = false, bool dimmed = false)
    {
        bool list = style == EventStyle.List;
        bool strip = style == EventStyle.Strip;
        var colors = Colors(ev, strip);
        double metaSize = list ? 14.5 : 13;
        bool includeTravel = showTravel && !ev.AllDay && ev.Travel > TimeSpan.Zero;
        bool includeLocation = showLocation && !ev.AllDay && !string.IsNullOrWhiteSpace(ev.Location);

        double titleSize = strip ? 11.5 : 14.5;
        double verticalPadding = !ev.AllDay && !includeTravel && !includeLocation ? 2 : 5;
        var content = new DockPanel
        {
            Margin = list ? new Thickness(5, verticalPadding, 6, verticalPadding) : strip ? new Thickness(3, 1, 5, 1) : new Thickness(2, 3, 5, 3)
        };

        if (ev.AllDay)
        {
            Dock(content, Badge(ev.Holiday, colors.Accent, list ? 18 : 15), System.Windows.Controls.Dock.Left);
            if (list)
            {
                var when = Text(AllDayRange(ev), metaSize, colors.SubText);
                when.Margin = new Thickness(8, 0, 0, 0);
                Dock(content, when, System.Windows.Controls.Dock.Right);
            }
            content.Children.Add(Text(ev.Title, list ? titleSize : 12.5, colors.Text, FontWeights.SemiBold));
        }
        else
        {
            Dock(content, new Border
            {
                Background = colors.Accent,
                Width = list ? 3 : 2.8,
                CornerRadius = new CornerRadius(1.4),
                Margin = new Thickness(1, 1, list ? 5 : 4, 1)
            }, System.Windows.Controls.Dock.Left);

            if (list)
            {
                const double timeSize = 15.5;
                var times = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                System.Windows.Documents.Typography.SetNumeralAlignment(times, FontNumeralAlignment.Tabular);
                if (includeTravel)
                {
                    var dep = Text((ev.Start - ev.Travel).ToString("HH:mm"), timeSize, colors.SubText);
                    dep.HorizontalAlignment = HorizontalAlignment.Right;
                    TightLines(dep, 18.2);
                    times.Children.Add(dep);
                }
                var startLabel = Text(ev.Start.ToString("HH:mm"), timeSize, colors.Text, FontWeights.Medium);
                startLabel.HorizontalAlignment = HorizontalAlignment.Right;
                TightLines(startLabel, 18.2);
                times.Children.Add(startLabel);

                var endLabel = Text(ev.End.ToString("HH:mm"), timeSize, colors.SubText);
                endLabel.HorizontalAlignment = HorizontalAlignment.Right;
                TightLines(endLabel, 18.2);
                times.Children.Add(endLabel);
                Dock(content, times, System.Windows.Controls.Dock.Right);
            }

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (includeTravel)
            {
                var travel = Row();
                if (list) travel.Children.Add(CarGlyph(colors.Accent));
                var travelText = Text(FormatTravelDuration(ev.Travel), list ? 14 : metaSize, colors.SubText);
                TightLines(travelText, list ? 18.2 : 15.25);
                travel.Children.Add(travelText);
                labels.Children.Add(travel);
            }

            var title = Text(ev.Title, titleSize, colors.Text, FontWeights.SemiBold);
            TightLines(title, list ? 18.2 : 15.25);
            labels.Children.Add(title);

            if (includeLocation)
            {
                var locRow = Row();
                if (list) locRow.Children.Add(PinGlyph(colors.SubText));
                var locText = Text(ev.Location, metaSize, colors.SubText);
                TightLines(locText, list ? 18.2 : 15.25);
                locRow.Children.Add(locText);
                labels.Children.Add(locRow);
            }

            if (!list)
            {
                var timeText = Text(ev.TimeRange, metaSize, colors.SubText);
                TightLines(timeText, 15.25);
                labels.Children.Add(timeText);
            }
            content.Children.Add(labels);
        }

        double corner = ev.AllDay ? (list ? 14 : 10) : (list ? 6 : 4);
        var shape = new Border
        {
            Background = colors.Wash,
            CornerRadius = new CornerRadius(corner),
            Child = content,
            ClipToBounds = true
        };

        if (list)
        {
            shape.MinHeight = ev.AllDay ? 28 : ListTileHeight(includeTravel, includeLocation);
            content.VerticalAlignment = VerticalAlignment.Center;
        }
        else if (style == EventStyle.Summary)
        {
            int rows = (includeTravel ? 1 : 0) + 1 + (includeLocation ? 1 : 0) + 1;
            shape.MinHeight = ev.AllDay ? 22 : rows >= 4 ? 67 : rows == 3 ? 52 : 37;
        }

        string name = ev.Source.Name + " · " + ev.Title + " · " + ev.TimeRange;
        if (!string.IsNullOrEmpty(ev.Location)) name += " · " + ev.Location;
        var button = Tap(shape, name, () => openEvent(ev), highlightBackground: false, radius: corner, tooltip: BuildEventToolTip(ev));
        button.Margin = new Thickness(0, list ? 3 : 1.5, 0, list ? 3 : 1.5);
        if (dimmed) button.Opacity = 0.52;
        return button;
    }

    private ToolTip BuildEventToolTip(Entry ev)
    {
        var stack = new StackPanel { MaxWidth = 280 };

        var headRow = new DockPanel();
        var dot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = ResolveAccentBrush(ev.Source.Accent),
            Margin = new Thickness(0, 5.5, 6, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        Dock(headRow, dot, System.Windows.Controls.Dock.Left);
        var titleText = Text($"{ev.Source.Name} · {ev.Title}", 12, ink, FontWeights.SemiBold);
        titleText.TextWrapping = TextWrapping.Wrap;
        titleText.TextTrimming = TextTrimming.None;
        TightLines(titleText, 17.5);
        headRow.Children.Add(titleText);
        stack.Children.Add(headRow);

        string timeText = ev.AllDay ? AllDayRange(ev) : ev.TimeRange;
        var travel = EffectiveTravel(ev);
        if (travel > TimeSpan.Zero)
            timeText += $" · {(ev.Start - travel):HH:mm} 出发（行程 {(int)travel.TotalMinutes} 分钟）";
        var timeBlock = Text(timeText, 11.5, muted);
        timeBlock.TextWrapping = TextWrapping.Wrap;
        timeBlock.TextTrimming = TextTrimming.None;
        timeBlock.Margin = new Thickness(0, 2, 0, 0);
        TightLines(timeBlock, 17);
        stack.Children.Add(timeBlock);

        if (!string.IsNullOrWhiteSpace(ev.Location))
        {
            var locBlock = Text(ev.Location, 11.5, muted);
            locBlock.TextWrapping = TextWrapping.Wrap;
            locBlock.TextTrimming = TextTrimming.None;
            locBlock.Margin = new Thickness(0, 1.5, 0, 0);
            TightLines(locBlock, 17);
            stack.Children.Add(locBlock);
        }

        return WrapToolTip(stack);
    }

    private ToolTip BuildEventsListToolTip(string heading, IReadOnlyList<Entry> list)
    {
        const int maxShown = 8;
        var stack = new StackPanel { MaxWidth = 280 };

        var header = Text(heading, 11.5, muted, FontWeights.Medium);
        header.TextWrapping = TextWrapping.Wrap;
        header.TextTrimming = TextTrimming.None;
        header.Margin = new Thickness(0, 0, 0, 4);
        TightLines(header, 16.5);
        stack.Children.Add(header);

        foreach (var ev in list.Take(maxShown))
        {
            var itemRow = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var bar = new Border
            {
                Background = ResolveAccentBrush(ev.Source.Accent),
                Width = 2.5,
                CornerRadius = new CornerRadius(1.25),
                Margin = new Thickness(0, 2, 6, 2)
            };
            Dock(itemRow, bar, System.Windows.Controls.Dock.Left);

            var info = new StackPanel();
            var title = Text(ev.Title, 12, ink, FontWeights.Medium);
            title.TextWrapping = TextWrapping.Wrap;
            title.TextTrimming = TextTrimming.None;
            TightLines(title, 16.5);
            info.Children.Add(title);

            string meta = ev.AllDay ? AllDayRange(ev) : ev.TimeRange;
            if (!string.IsNullOrWhiteSpace(ev.Location)) meta += " · " + ev.Location;
            var metaBlock = Text(meta, 11, muted);
            metaBlock.TextWrapping = TextWrapping.Wrap;
            metaBlock.TextTrimming = TextTrimming.None;
            TightLines(metaBlock, 15.5);
            info.Children.Add(metaBlock);

            itemRow.Children.Add(info);
            stack.Children.Add(itemRow);
        }

        if (list.Count > maxShown)
        {
            var rest = Text($"…… 另有 {list.Count - maxShown} 个日程", 11, muted);
            rest.Margin = new Thickness(0, 3, 0, 0);
            TightLines(rest, 15.5);
            stack.Children.Add(rest);
        }

        return WrapToolTip(stack);
    }

    private Button MoreIndicator(IReadOnlyList<Entry> hidden, DateTime day, double leftInset = 5, double fontSize = 12, bool agenda = false)
    {
        var accent = ResolveAccentBrush(hidden[0].Source.Accent);
        var row = Row();
        // List cards inset the accent by 5 DIP of padding plus a 1 DIP margin.
        if (agenda) fontSize = 12.75;
        row.Margin = agenda ? new Thickness(6, 8.5, 4, 1) : new Thickness(leftInset, 1, 4, 1);
        row.Children.Add(new Border
        {
            Background = accent,
            Width = agenda ? 3 : 2.5,
            Height = agenda ? 16 : fontSize + 1,
            CornerRadius = new CornerRadius(1.25),
            Margin = new Thickness(0, 0, agenda ? 4.75 : 5.5, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var label = Text($"其他 {hidden.Count} 个日程", fontSize, muted, FontWeights.Medium);
        if (agenda) label.RenderTransform = new TranslateTransform(0, .5);
        row.Children.Add(label);

        var tip = BuildEventsListToolTip($"{day:M月d日} · 其他 {hidden.Count} 个日程", hidden);
        var button = Tap(row, day.ToString("M月d日") + "的全部日程", () => openDay(day), radius: 4, horizontalAlignment: HorizontalAlignment.Left, tooltip: tip);
        button.Margin = new Thickness(0, 1, 0, 1);
        return button;
    }

    private IEnumerable<DateTime> FutureGroups()
    {
        var start = now.Date.AddDays(1);
        var horizon = now.Date.AddDays(32);
        var days = new SortedSet<DateTime>();
        foreach (var ev in entries)
        {
            var last = ev.AllDay || (ev.End > ev.Start && ev.End.TimeOfDay == TimeSpan.Zero)
                ? ev.End.Date.AddDays(-1)
                : ev.End.Date;
            if (last < ev.Start.Date) last = ev.Start.Date;
            var from = ev.Start.Date > start ? ev.Start.Date : start;
            var to = last < horizon ? last : horizon;
            for (var d = from; d <= to; d = d.AddDays(1)) days.Add(d);
        }
        return days;
    }

    private static double EstimateSummaryTileHeight(Entry ev, bool showTravel, bool showLocation)
    {
        if (ev.AllDay) return 22 + 3;
        int rows = (showTravel && ev.Travel > TimeSpan.Zero ? 1 : 0)
                 + 1
                 + (showLocation && !string.IsNullOrWhiteSpace(ev.Location) ? 1 : 0)
                 + 1;
        double minH = rows >= 4 ? 67 : rows == 3 ? 52 : 37;
        return minH + 3;
    }

    private void Summary(bool wide)
    {
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        if (wide) columns.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new DockPanel { Margin = new Thickness(0, 0, wide ? 10 : 0, 0), ClipToBounds = true };
        Dock(left, Tap(DateMark(), "今天的全部日程", () => openDay(now.Date), radius: 6, horizontalAlignment: HorizontalAlignment.Left));

        var todayAll = Day(now.Date).ToList();
        var remaining = todayAll.Where(e => e.AllDay || e.End > now).ToList();
        double contentHeight = Sizes[(int)(wide ? Variant.Summary : Variant.Compact)].Height - cardPadding.Top - cardPadding.Bottom;
        const double moreHeight = 18;
        var todayUnits = BuildDisplayUnits(remaining, collapseAllDayThreshold: 2);
        int todayShownLeft = 0;

        if (!wide)
        {
            // Compact (Small 183x183):
            // 1) Prioritize today's upcoming timed events.
            // 2) If today has no remaining timed events and tomorrow has events, preview tomorrow
            //    (matching Apple iPadOS Compact behavior with "明天" + collapsed multi all-day + timed).
            // 3) Otherwise fall back to today's all-day events or empty state.
            var todayTimed = remaining.Where(e => !e.AllDay).ToList();
            var tomorrowDay = now.Date.AddDays(1);
            var tomorrowItems = Day(tomorrowDay).ToList();

            if (todayTimed.Count == 1)
            {
                var list = new StackPanel { Margin = new Thickness(0, 9.5, 0, 0) };
                var primary = todayTimed[0];
                bool showTravel = ShouldShowTravelRow(primary, isCompactFuture: false);
                list.Children.Add(EventTile(primary, EventStyle.Summary, showTravel, showLocation: true));
                left.Children.Add(list);
            }
            else if (todayTimed.Count >= 2)
            {
                var list = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
                double budget = contentHeight - 38 - 7;
                var first = todayTimed[0];
                var second = todayTimed[1];
                bool firstKeepLoc = !string.IsNullOrWhiteSpace(first.Location)
                    && EstimateSummaryTileHeight(first, false, true) + EstimateSummaryTileHeight(second, false, false)
                       + (todayTimed.Count > 2 ? moreHeight : 0) <= budget;

                int shown = 0;
                for (int i = 0; i < todayTimed.Count; i++)
                {
                    var ev = todayTimed[i];
                    bool loc = i == 0 && firstKeepLoc;
                    double h = EstimateSummaryTileHeight(ev, false, loc);
                    bool hasMore = i < todayTimed.Count - 1;
                    if (shown > 0 && budget < (hasMore ? h + moreHeight : h)) break;
                    list.Children.Add(EventTile(ev, EventStyle.Summary, showTravel: false, showLocation: loc));
                    budget -= h;
                    shown++;
                }
                int hiddenCount = todayTimed.Count - shown;
                if (hiddenCount > 0 && shown > 0 && budget >= moreHeight - 2)
                    list.Children.Add(MoreIndicator(todayTimed.Skip(shown).ToList(), now.Date));
                left.Children.Add(list);
            }
            else if (tomorrowItems.Count > 0)
            {
                const double gap = 11;
                var list = new StackPanel { Margin = new Thickness(0, gap, 0, 0) };
                double budget = contentHeight - 38 - gap;
                var label = Text("明天", 12.5, muted, FontWeights.SemiBold);
                label.Height = 15.2;
                label.Margin = new Thickness(0, 0, 0, 3);
                list.Children.Add(label);
                budget -= label.Height + label.Margin.Bottom;
                var tomorrowUnits = BuildDisplayUnits(tomorrowItems, collapseAllDayThreshold: 2);
                bool singleTimed = tomorrowItems.Count == 1 && !tomorrowItems[0].AllDay;
                FillDayUnits(list, tomorrowDay, tomorrowUnits, ref budget, isCompactFuture: !singleTimed, showLocation: singleTimed, allowOverflowIndicator: true, moreHeight: moreHeight);
                left.Children.Add(list);
            }
            else if (todayUnits.Count > 0)
            {
                var list = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
                double budget = contentHeight - 38 - 7;
                FillDayUnits(list, now.Date, todayUnits, ref budget, isCompactFuture: false, showLocation: false, allowOverflowIndicator: true, moreHeight: moreHeight);
                left.Children.Add(list);
            }
            else
            {
                var empty = Text(todayAll.Count > 0 ? "今天无其他日程" : "今天无日程", 16.75, muted);
                empty.VerticalAlignment = VerticalAlignment.Center;
                empty.Margin = new Thickness(0, 5, 0, 0);
                left.Children.Add(empty);
            }
        }
        else if (todayUnits.Count == 0)
        {
            var empty = Text(todayAll.Count > 0 ? "今天无其他日程" : "今天无日程", 16.75, muted);
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.Margin = new Thickness(0, 5, 0, 0);
            left.Children.Add(empty);
        }
        else
        {
            // Wide Summary left column: pack today's units without folding yet; overflow spills to right column first!
            var list = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
            double leftBudget = contentHeight - 38 - 7;
            for (int i = 0; i < todayUnits.Count; i++)
            {
                var unit = todayUnits[i];
                double h = EstimateSummaryUnitHeight(unit, isCompactFuture: false, showLocation: true);
                if (todayShownLeft > 0 && leftBudget < h) break;
                list.Children.Add(RenderSummaryUnit(now.Date, unit, isCompactFuture: false, showLocation: true));
                leftBudget -= h;
                todayShownLeft++;
            }
            left.Children.Add(list);
        }
        columns.Children.Add(left);

        if (wide)
        {
            var right = new StackPanel { Margin = new Thickness(9, .5, 0, 0), ClipToBounds = true };
            double budget = contentHeight - right.Margin.Top;
            bool todayOverflowedRight = false;

            // Phase A (Today Priority): First render any remaining today units that didn't fit in left column.
            if (todayShownLeft < todayUnits.Count)
            {
                var spilledToday = todayUnits.Skip(todayShownLeft).ToList();
                todayOverflowedRight = FillDayUnits(
                    right,
                    now.Date,
                    spilledToday,
                    ref budget,
                    isCompactFuture: false,
                    showLocation: true,
                    allowOverflowIndicator: true,
                    moreHeight: moreHeight);
            }

            // Phase B (Future Days): Only after ALL of today's events are displayed, fill remaining height with tomorrow & future days.
            if (!todayOverflowedRight)
            {
                bool firstFuture = right.Children.Count == 0;
                foreach (var day in FutureGroups())
                {
                    var group = Day(day).ToList();
                    if (group.Count == 0) continue;
                    var units = BuildDisplayUnits(group, collapseAllDayThreshold: 2);

                    double labelTop = firstFuture ? 0 : 6.5;
                    double labelHeight = labelTop + 16 + 3;
                    double firstTileHeight = EstimateSummaryUnitHeight(units[0], isCompactFuture: true, showLocation: false);
                    double firstRequired = units.Count > 1 ? firstTileHeight + moreHeight : firstTileHeight;

                    if (budget < labelHeight + firstRequired)
                    {
                        // Match Apple iPadOS Summary: when there isn't enough room for the first unit
                        // plus its overflow indicator, collapse the entire day into "Date Header + 其他 N 个日程".
                        if (budget >= labelHeight + moreHeight)
                        {
                            var collapseLabel = Text(DayName(day), 13, muted, FontWeights.SemiBold);
                            collapseLabel.Margin = new Thickness(0, labelTop, 0, 3);
                            right.Children.Add(collapseLabel);
                            right.Children.Add(MoreIndicator(group, day));
                        }
                        break;
                    }

                    var label = Text(DayName(day), 13, muted, FontWeights.SemiBold);
                    label.Margin = new Thickness(0, labelTop, 0, 3);
                    right.Children.Add(label);
                    budget -= labelHeight;
                    firstFuture = false;

                    bool overflowed = FillDayUnits(
                        right,
                        day,
                        units,
                        ref budget,
                        isCompactFuture: true,
                        showLocation: false,
                        allowOverflowIndicator: true,
                        moreHeight: moreHeight);
                    if (overflowed) break;
                }
            }

            Grid.SetColumn(right, 1);
            columns.Children.Add(right);
        }

        body.Children.Add(columns);
    }

    private double EstimateSummaryUnitHeight(DisplayUnit unit, bool isCompactFuture, bool showLocation) =>
        unit.IsCollapsedAllDay
            ? 22 + 3
            : EstimateSummaryTileHeight(unit.Single!, ShouldShowTravelRow(unit.Single!, isCompactFuture), showLocation);

    private Button RenderSummaryUnit(DateTime day, DisplayUnit unit, bool isCompactFuture, bool showLocation) =>
        unit.IsCollapsedAllDay
            ? AllDaySummaryTile(day, unit.CollapsedAllDay!, EventStyle.Summary)
            : EventTile(unit.Single!, EventStyle.Summary, ShouldShowTravelRow(unit.Single!, isCompactFuture), showLocation);

    private bool FillDayUnits(
        StackPanel container,
        DateTime day,
        IReadOnlyList<DisplayUnit> units,
        ref double budget,
        bool isCompactFuture,
        bool showLocation,
        bool allowOverflowIndicator,
        double moreHeight = 18)
    {
        int shown = 0;
        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            double tileHeight = EstimateSummaryUnitHeight(unit, isCompactFuture, showLocation);
            bool hasMoreAfter = i < units.Count - 1;

            double required = hasMoreAfter && allowOverflowIndicator ? tileHeight + moreHeight : tileHeight;
            if (budget < required)
                break;

            container.Children.Add(RenderSummaryUnit(day, unit, isCompactFuture, showLocation));
            budget -= tileHeight;
            shown++;
        }

        if (shown < units.Count)
        {
            var hiddenEntries = units.Skip(shown).SelectMany(u => u.Underlying).ToList();
            if (allowOverflowIndicator && hiddenEntries.Count > 0 && budget >= moreHeight - 2)
            {
                container.Children.Add(MoreIndicator(hiddenEntries, day));
                budget -= moreHeight;
                return true;
            }
            return true;
        }
        return false;
    }

    // The time column always has start and end, plus departure for travel.
    private static double ListTileHeight(bool travel, bool location) =>
        travel ? 65.5 : location ? 48 : 42.5;

    private static double EstimateListTileHeight(Entry ev, bool showTravel, bool showLocation)
    {
        if (ev.AllDay) return 28 + 6;
        return ListTileHeight(showTravel && ev.Travel > TimeSpan.Zero,
            showLocation && !string.IsNullOrWhiteSpace(ev.Location)) + 6;
    }

    private double EstimateListUnitHeight(DisplayUnit unit, bool showLocation) =>
        unit.IsCollapsedAllDay
            ? 28 + 6
            : EstimateListTileHeight(unit.Single!, ShouldShowTravelRow(unit.Single!, false), showLocation);

    private Button RenderListUnit(DateTime day, DisplayUnit unit, bool showLocation) =>
        unit.IsCollapsedAllDay
            ? AllDaySummaryTile(day, unit.CollapsedAllDay!, EventStyle.List)
            : EventTile(unit.Single!, EventStyle.List, ShouldShowTravelRow(unit.Single!, false), showLocation);

    private const double AgendaCaptionSize = 14.75;
    private const double AgendaCaptionHeight = 17.5;

    private void Agenda()
    {
        double pageHeight = Sizes[(int)Variant.Agenda].Height - cardPadding.Top - cardPadding.Bottom;
        var scroll = new StackPanel();
        var firstPage = new StackPanel { MinHeight = pageHeight };
        scroll.Children.Add(firstPage);

        double used = 0;
        bool onFirstPage = true;
        int groups = 0;
        const double emptyHeight = 38.75;
        const double sectionGap = 15.25;
        const double moreHeight = 28;

        foreach (var day in FutureGroups().Prepend(now.Date))
        {
            bool today = day == now.Date;
            // Match Apple Calendar Agenda: today only lists all-day + upcoming/ongoing events.
            var todayAll = today ? Day(day).ToList() : null;
            var items = today
                ? todayAll!.Where(e => e.AllDay || e.End > now).ToList()
                : Day(day).ToList();
            // Apple Agenda collapses 3+ all-day events into "N个全天日程", while 1–2 show individually.
            var units = BuildDisplayUnits(items, collapseAllDayThreshold: 3);

            double gapH = groups > 0 ? sectionGap : 0;
            double captionHeight = AgendaCaptionHeight + 4.5;
            double firstItemHeight = units.Count == 0
                ? emptyHeight
                : EstimateListUnitHeight(units[0], true);

            if (onFirstPage && groups > 0)
            {
                double remainingSpace = pageHeight - used;
                double firstRequired = firstItemHeight + (units.Count > 1 ? moreHeight : 0);
                if (remainingSpace < gapH + captionHeight + firstRequired)
                {
                    // If there isn't room for a full event card, show "Date Header + 其他 N 个日程"
                    // cleanly on the first page, while placing full items in scroll below.
                    if (items.Count > 0 && remainingSpace >= gapH + captionHeight + moreHeight)
                    {
                        var summaryCap = Caption(DayName(day), Dates.LunarDate(day), AgendaCaptionSize, false, AgendaCaptionHeight);
                        summaryCap.Margin = new Thickness(0, sectionGap, 0, 4.5);
                        firstPage.Children.Add(summaryCap);
                        firstPage.Children.Add(MoreIndicator(items, day, agenda: true));
                    }
                    onFirstPage = false;
                }
            }

            if (onFirstPage)
            {
                var caption = Caption(today ? day.ToString("M月d日 dddd", Dates.Chinese) : DayName(day), Dates.LunarDate(day), AgendaCaptionSize, today, AgendaCaptionHeight);
                caption.Margin = new Thickness(0, groups > 0 ? sectionGap : 0, 0, 4.5);
                firstPage.Children.Add(caption);
                used += gapH + captionHeight;

                if (units.Count == 0)
                {
                    var empty = Text(todayAll is { Count: > 0 } ? "今天无其他日程" : "今天无日程", 16.75, muted);
                    empty.Height = emptyHeight - 12.5 - 4.75;
                    empty.Margin = new Thickness(0, 12.5, 0, 4.75);
                    firstPage.Children.Add(empty);
                    used += emptyHeight;
                }
                else
                {
                    int shown = 0;
                    for (int i = 0; i < units.Count; i++)
                    {
                        var unit = units[i];
                        double itemH = EstimateListUnitHeight(unit, true);
                        double required = itemH + (i + 1 < units.Count ? moreHeight : 0);
                        if (shown > 0 && used + required > pageHeight)
                        {
                            if (pageHeight - used >= moreHeight)
                            {
                                var hiddenEntries = units.Skip(shown).SelectMany(u => u.Underlying).ToList();
                                firstPage.Children.Add(MoreIndicator(hiddenEntries, day, agenda: true));
                                used += moreHeight;
                            }
                            foreach (var hidden in units.Skip(shown))
                                scroll.Children.Add(RenderListUnit(day, hidden, showLocation: true));
                            onFirstPage = false;
                            break;
                        }
                        firstPage.Children.Add(RenderListUnit(day, unit, showLocation: true));
                        used += itemH;
                        shown++;
                    }
                }
            }
            else
            {
                // Subsequent pages inside the ScrollViewer render full groups
                var caption = Caption(DayName(day), Dates.LunarDate(day), AgendaCaptionSize, false, AgendaCaptionHeight);
                caption.Margin = new Thickness(0, sectionGap, 0, 4.5);
                scroll.Children.Add(caption);
                foreach (var unit in units)
                    scroll.Children.Add(RenderListUnit(day, unit, showLocation: true));
            }

            groups++;
        }

        body.Children.Add(new ScrollViewer { Content = scroll, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false });
    }
}
