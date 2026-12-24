using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WinMacCalendar;

internal static partial class Program
{
    private static void CheckTimelineLayers(string? preview)
    {
        CheckReferenceLayouts();
        var start = Day.AddDays(1).AddHours(8).AddMinutes(55);
        var lesson = new Entry(new Resource("", ""), "架构评审例会", start, start.AddMinutes(95),
            false, true, TimeSpan.FromMinutes(15)) { Source = new("work","工作","#161616",true) };
        foreach (var variant in new[] { Variant.ShortTimeline, Variant.Week })
        foreach (bool dark in new[] { false, true })
        {
            Entry? selected = null;
            var card = new CalendarCard(variant, Day, Day.AddHours(8), [lesson], _=>{}, e=>selected=e, _=>{}, ()=>{}, dark).Root;
            var size = CalendarCard.Sizes[(int)variant];
            card.Measure(size);
            card.Arrange(new Rect(size));
            card.UpdateLayout();
            var block = Tree(card).OfType<Button>().Single(b=>AutomationProperties.GetName(b).Contains(lesson.Title));
            var plot = (Canvas)VisualTreeHelper.GetParent(block);
            var ticks = plot.Children.OfType<Border>().Select(Canvas.GetTop).ToList();
            double hour = ticks[1] - ticks[0];
            double top = Canvas.GetTop(block);
            Check(Math.Abs(top - (ticks[0] + hour * 40/60)) < .01, "08:40 行程起点");
            Check(Tree(block).OfType<Ellipse>().Count() == 2 &&
                !Tree(block).OfType<TextBlock>().Any(t => t.Text.Contains("行程时间")), $"{variant} 15 分钟窄行程仅显示两个圆点");
            var rail = Tree(block).OfType<Border>().Single(b=>b.Width==2.5);
            var railOrigin = rail.TranslatePoint(new Point(), plot);
            Check(Math.Abs(railOrigin.Y - (ticks[0] + hour * 55/60)) < .01, "08:55 实线起点");
            foreach (var fraction in new[] { .1, .6 })
            {
                var point = block.TranslatePoint(new Point(block.Width/2, block.Height*fraction), plot);
                var hit = VisualTreeHelper.HitTest(plot, point)?.VisualHit;
                while (hit!=null && hit is not Button) hit=VisualTreeHelper.GetParent(hit);
                Check(hit==block, "行程段和日程段共用点击区域");
            }
            block.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(selected==lesson, "打开所属日程");

            foreach (double scale in new[] { 1.0, 1.5, 2.0 })
            {
                var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width*scale), (int)Math.Ceiling(size.Height*scale),
                    96*scale, 96*scale, PixelFormats.Pbgra32);
                image.Render(card);
                var pixels = new byte[image.PixelWidth*image.PixelHeight*4];
                image.CopyPixels(pixels, image.PixelWidth*4, 0);
                var origin = plot.TranslatePoint(new Point(), card);
                int Red(double x, double y, int offset = 0)
                {
                    int px = (int)Math.Floor((origin.X+x)*scale);
                    int py = (int)Math.Floor((origin.Y+y)*scale) + offset;
                    return pixels[(py*image.PixelWidth+px)*4+2];
                }
                double stripe = railOrigin.X + rail.ActualWidth/2;
                double blank = Canvas.GetLeft(block) + block.Width - 9;
                foreach (double tick in ticks.Skip(1).Take(2))
                {
                    int plain = Red(blank,tick-3);
                    bool visible = false;
                    for (int dy=-1; dy<=2; dy++)
                    {
                        Check(Red(stripe,tick,dy)==Red(stripe,tick-3), "小时线不能覆盖事件色条");
                        int contrast = Red(blank,tick,dy)-plain;
                        visible |= dark ? contrast>=2 : contrast<=-2;
                    }
                    Check(visible, "小时线透过事件底色可见");
                }
                if (preview!=null && !dark && scale==2 && variant==Variant.ShortTimeline)
                {
                    var crop = new Int32Rect((int)((origin.X-32)*scale),(int)((origin.Y+top-10)*scale),
                        (int)((block.Width+32)*scale),(int)((block.Height+20)*scale));
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(image,crop)));
                    using var output = File.Create(preview);
                    encoder.Save(output);
                }
            }
        }
        var midnight = Day.AddDays(1);
        var overnight = lesson with { Start = midnight.AddMinutes(5), End = midnight.AddHours(1) };
        var late = new CalendarCard(Variant.ShortTimeline, Day, Day.AddHours(23), [overnight],
            _=>{}, _=>{}, _=>{}, ()=>{}, false).Root;
        var lateSize = CalendarCard.Sizes[(int)Variant.ShortTimeline];
        late.Measure(lateSize);
        late.Arrange(new Rect(lateSize));
        late.UpdateLayout();
        var segments = Tree(late).OfType<Button>().Where(b => AutomationProperties.GetName(b).Contains(lesson.Title)).ToList();
        Check(segments.Count==2, "跨午夜的行程在前一天也可见");
        Check(!Tree(segments[0]).OfType<TextBlock>().Any(t=>t.Text==lesson.Title) &&
            Tree(segments[1]).OfType<TextBlock>().Any(t=>t.Text==lesson.Title), "日程标题从实际开始时间显示");

        // Verify in-place time indicator update matches a fresh render and falls back outside the window.
        var t1 = Day.AddHours(13).AddMinutes(10);
        var t2 = Day.AddHours(13).AddMinutes(37);
        foreach (var variant in new[] { Variant.ShortTimeline, Variant.Week })
        {
            var size = CalendarCard.Sizes[(int)variant];
            var cardObj = new CalendarCard(variant, Day, t1, [lesson], _=>{}, _=>{}, _=>{}, ()=>{}, false);
            cardObj.Root.Measure(size);
            cardObj.Root.Arrange(new Rect(size));
            cardObj.Root.UpdateLayout();

            Check(cardObj.UpdateTimeIndicator(t2), $"{variant} 同小时内红线应支持原地更新");

            var fresh = new CalendarCard(variant, Day, t2, [lesson], _=>{}, _=>{}, _=>{}, ()=>{}, false).Root;
            fresh.Measure(size);
            fresh.Arrange(new Rect(size));
            fresh.UpdateLayout();

            var updatedLine = Tree(cardObj.Root).OfType<Border>().Single(b => Math.Abs(b.Height - 1.3) < 0.01);
            var updatedDot = Tree(cardObj.Root).OfType<Ellipse>().Single(e => Math.Abs(e.Width - 5.5) < 0.01);
            var freshLine = Tree(fresh).OfType<Border>().Single(b => Math.Abs(b.Height - 1.3) < 0.01);
            var freshDot = Tree(fresh).OfType<Ellipse>().Single(e => Math.Abs(e.Width - 5.5) < 0.01);

            Check(Math.Abs(Canvas.GetTop(updatedLine) - Canvas.GetTop(freshLine)) < 0.01,
                $"{variant} 原地更新后红线位置应与重绘一致");
            Check(Math.Abs(Canvas.GetTop(updatedDot) - Canvas.GetTop(freshDot)) < 0.01,
                $"{variant} 原地更新后红点位置应与重绘一致");
            Check(!cardObj.UpdateTimeIndicator(Day.AddHours(19)),
                $"{variant} 超出当前时间窗口时应返回 false 以触发完整重绘");
            Check(!cardObj.UpdateTimeIndicator(Day.AddDays(1).AddHours(13).AddMinutes(20)),
                $"{variant} 跨天时应返回 false 以触发完整重绘");
        }

        // Regression [P1-7]: TravelDisplayMode.Never must hide travel dots/segment and tooltip travel text in timelines.
        foreach (var variant in new[] { Variant.ShortTimeline, Variant.Week })
        {
            var size = CalendarCard.Sizes[(int)variant];
            var card = new CalendarCard(variant, Day, Day.AddHours(8), [lesson],
                _ => { }, _ => { }, _ => { }, () => { }, false,
                travelMode: TravelDisplayMode.Never).Root;
            card.Measure(size);
            card.Arrange(new Rect(size));
            card.UpdateLayout();

            var block = Tree(card).OfType<Button>().Single(b => AutomationProperties.GetName(b).Contains(lesson.Title));
            var plot = (Canvas)VisualTreeHelper.GetParent(block);
            var ticks = plot.Children.OfType<Border>().Select(Canvas.GetTop).ToList();
            double hour = ticks[1] - ticks[0];
            double top = Canvas.GetTop(block);
            Check(Math.Abs(top - (ticks[0] + hour * 55 / 60)) < 0.01,
                $"{variant} 关闭行程提示后日程块应直接对齐 08:55 起点（而非 08:40）");
            Check(!Tree(block).OfType<Ellipse>().Any(),
                $"{variant} 关闭行程提示后不应绘制行程虚线圆点");
            Check(!AutomationProperties.GetName(block).Contains("行程"),
                $"{variant} 关闭行程提示后辅助名称不应包含行程文案");
        }
    }

    private static void CheckReferenceLayouts()
    {
        var day = new DateTime(2026, 12, 12);
        var exam = new Entry(new Resource("", ""), "英语六级", day.AddMinutes(880), day.AddMinutes(1025),
            false, true, TimeSpan.FromMinutes(30), Location: "李四光111") { Source = new("exam", "考试", "#A62B1E", true) };
        var course = exam with { Title = "合成化学-理论计算", Start = day.AddDays(2).AddMinutes(810),
            End = day.AddDays(2).AddMinutes(975), Travel = TimeSpan.FromMinutes(15) };
        var evening = day.AddMinutes(-59);

        static Border Render(Variant variant, DateTime time, Entry[] events, TravelDisplayMode mode = TravelDisplayMode.TodayOnly)
        {
            var root = new CalendarCard(variant, time.Date, time, events, _ => { }, _ => { }, _ => { }, () => { }, false,
                travelMode: mode).Root;
            var size = CalendarCard.Sizes[(int)variant];
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            return root;
        }

        foreach (var variant in Enum.GetValues<Variant>())
        {
            var root = Render(variant, evening, [exam, course]);
            Check(root.Background == null && VisualTreeHelper.HitTest(root, new Point(2, 2)) == null &&
                VisualTreeHelper.HitTest(root, new Point(15, 15))?.VisualHit is System.Windows.Shapes.Path,
                $"{variant} 圆角外穿透、内部空白可拖动");
        }
        var rounded = Fonts.GetFontFamilies(WidgetFonts.FontsFolderUri!)
            .Single(f => f.FamilyNames.Values.Contains("SF Pro Rounded"));
        var face = new Typeface(rounded, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        Check(WidgetFonts.Rounded.Source.Contains("#SF Pro Rounded") &&
            face.TryGetGlyphTypeface(out var glyphs) && glyphs.FontUri.LocalPath.EndsWith("SF-Pro-Rounded-Semibold.otf", StringComparison.OrdinalIgnoreCase) &&
            glyphs.CharacterToGlyphMap.Keys.Order().SequenceEqual(Enumerable.Range('0', 10)),
            "内置圆体应只包含 0–9，且解析到 Semibold 字体文件");
        foreach (var (date, left, top, right) in new[] { (evening, 67, 123, 197), (day, 55, 120, 222), (new DateTime(2026, 12, 24, 22, 23, 0), 45, 120, 244) })
        {
            var root = Render(Variant.Date, date, []);
            var number = date.Day.ToString();
            var path = Tree(root).OfType<System.Windows.Shapes.Path>().Single(p => AutomationProperties.GetName(p) == number);
            var outlines = (GeometryGroup)path.Data;
            Check(path.Stroke == null && outlines.IsFrozen && outlines.Children.Count == number.Length, "大日期使用无描边圆体轮廓");
            for (int i = 0; i < number.Length; i++)
            {
                var expected = new FormattedText(number[i].ToString(), Dates.Chinese, FlowDirection.LeftToRight,
                    face, 100, Brushes.Black, 1).BuildGeometry(new Point());
                var actual = outlines.Children[i].Clone();
                actual.Transform = Transform.Identity;
                Check(actual.GetFlattenedPathGeometry().ToString() == expected.GetFlattenedPathGeometry().ToString(),
                    $"大日期 {number} 字形应与内置圆体一致");
            }
            var bounds = path.TransformToAncestor(root).TransformBounds(outlines.Bounds);
            const double scale = 324.0 / 183;
            Check(Math.Abs(bounds.Left * scale - left) < 1.5 && Math.Abs(bounds.Right * scale - right) < 1.5 &&
                Math.Abs(bounds.Top * scale - top) < 1.5 && Math.Abs(bounds.Bottom * scale - 251) < 1.5,
                $"大日期 {number} 轮廓位置 {bounds}");
        }

        var compact = Render(Variant.Compact, evening, [exam]);
        var preview = Tree(compact).OfType<Button>().Single(b => AutomationProperties.GetName(b).Contains(exam.Title));
        Check(Math.Abs(preview.TranslatePoint(new Point(), compact).Y - 88.7) < .5 &&
            Math.Abs(preview.ActualHeight - 67) < .5, "紧凑摘要明天四行预览位置和高度");

        var agenda = Render(Variant.Agenda, evening, [exam with { Location = "" }]);
        var tile = Tree(agenda).OfType<Button>().Single(b => AutomationProperties.GetName(b).Contains(exam.Title));
        Check(tile.ActualHeight >= 65.5 && Tree(tile).OfType<TextBlock>().Count(t => t.FontSize == 15.5) == 3,
            "日程列表无地点时仍需保留出发、开始和结束时间");

        var second = course with { Title = "研究生英语通过性考试", Start = day.AddDays(3).AddMinutes(1050),
            End = day.AddDays(3).AddMinutes(1170), Location = "计算机楼A211" };
        var last = exam with { Title = "课程A", Start = day.AddDays(5).AddHours(9), End = day.AddDays(5).AddMinutes(630),
            Travel = TimeSpan.Zero, Location = "" };
        var lateAgenda = Render(Variant.Agenda, day.AddHours(22).AddMinutes(6),
            [exam, course, second, last, last with { Title = "课程B", Start = last.Start.AddHours(2), End = last.End.AddHours(2) }]);
        var scroll = (StackPanel)Tree(lateAgenda).OfType<ScrollViewer>().Single().Content;
        var firstPage = Tree(scroll.Children[0]).OfType<TextBlock>().Select(t => t.Text).ToList();
        Check(firstPage.Contains("12月17日 星期四") && firstPage.Contains("其他 2 个日程") &&
            !firstPage.Contains("课程A") && !firstPage.Contains("课程B"), "日程列表末组应完整折叠并提示两项");
        var page = Tree(scroll.Children[0]).ToList();
        var moreLabel = page.OfType<TextBlock>().Single(t => t.Text == "其他 2 个日程");
        var moreBar = ((StackPanel)moreLabel.Parent).Children.OfType<Border>().Single();
        var header = page.OfType<TextBlock>().Single(t => t.Text == "12月17日 星期四");
        Point Position(FrameworkElement element) => element.TranslatePoint(new Point(), lateAgenda);
        Check(Math.Abs(Position(moreBar).Y - 345.3) < .6 && Position(moreBar).Y > Position(header).Y + header.ActualHeight &&
            moreBar.ActualHeight == 16 && moreBar.ActualWidth == 3 && moreLabel.FontSize == 12.75,
            $"日程列表折叠提示位置 {Position(moreBar)}");
        foreach (var (entry, expectedY) in new[] { (course, 121.9), (second, 230.2) })
        {
            var item = Tree(scroll.Children[0]).OfType<Button>().Single(b => AutomationProperties.GetName(b).Contains(entry.Title));
            var accent = Tree(item).OfType<Border>().Single(b => b.Width == 3);
            var title = Tree(item).OfType<TextBlock>().Single(t => t.Text == entry.Title);
            Check(Math.Abs(Position(accent).X - Position(moreBar).X) * 700 / 395 < 1 &&
                Math.Abs(Position(title).X - Position(moreLabel).X) * 700 / 395 < 1, "折叠提示竖条与文字应分别对齐日程竖条和标题");
            Check(Math.Abs(item.TranslatePoint(new Point(), lateAgenda).Y - expectedY) < 1, $"日程列表位置 {entry.Title}");
        }

        foreach (var mode in Enum.GetValues<TravelDisplayMode>())
        {
            var labels = Tree(Render(Variant.Compact, evening, [exam], mode)).OfType<TextBlock>().Select(t => t.Text).ToList();
            Check(labels.Contains("明天") && labels.Contains(exam.Location) &&
                labels.Contains("行程时间 30 分钟") == (mode != TravelDisplayMode.Never), $"紧凑摘要明天单项 {mode}");
        }

        foreach (var variant in new[] { Variant.ShortTimeline, Variant.Week })
        {
            var root = Render(variant, evening, [exam, course]);
            var block = Tree(root).OfType<Button>().Single(b => AutomationProperties.GetName(b).Contains(exam.Title));
            Check(Tree(block).OfType<TextBlock>().Any(t => t.Text == "行程时间 30 分钟"), $"{variant} 行程文字");
            Check(Tree(block).OfType<Ellipse>().Count() == (variant == Variant.Week ? 5 : 6), $"{variant} 30 分钟行程圆点");
            Check(Tree(block).OfType<Border>().Any(b => b.Height is > 0 and < 1 && Math.Abs(b.ActualWidth - block.ActualWidth) < .5),
                $"{variant} 行程分隔线应横跨整个日程");
            var hidden = Render(variant, evening, [exam], TravelDisplayMode.Never);
            Check(!Tree(hidden).OfType<TextBlock>().Any(t => t.Text.Contains("行程时间")), $"{variant} 隐藏行程文字");

            foreach (bool overflow in new[] { false, true })
            foreach (bool strip in new[] { false, true })
            {
                var events = new List<Entry> { overflow ? exam : exam with { Start = day.AddHours(12), End = day.AddHours(14) } };
                if (strip) events.Add(exam with { AllDay = true, Start = day, End = day.AddDays(1) });
                var split = Render(variant, day.AddMinutes(21), events.ToArray());
                var labels = Tree(split).OfType<TextBlock>().ToList();
                Check(labels.Any(t => t.Text == "其他 1 个日程") == overflow, $"{variant} 延续列溢出");
                var plots = Tree(split).OfType<Canvas>().Where(c => c.Children.OfType<TextBlock>().Any())
                    .OrderBy(c => c.TranslatePoint(new Point(), split).X).Take(2).ToArray();
                double Y(int col, int hour) => plots[col].Children.OfType<TextBlock>().Single(t => t.Text == $"{hour} 时")
                    .TranslatePoint(new Point(), split).Y;
                Check(Math.Abs(Y(0, 0) - Y(1, 7)) < .5 && Math.Abs(Y(0, 7) - Y(1, 14)) < .5,
                    $"{variant} 两列首尾刻度对齐 overflow={overflow} strip={strip}");
            }
        }
    }
}
