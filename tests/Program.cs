using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using WinMacCalendar;

internal static partial class Program
{
    private static readonly DateTime Day = new(2026, 7, 17);
    private static readonly DateTime Now = Day.AddHours(19).AddMinutes(28);
    private static void Check(bool pass, string detail)
    {
        if (!pass) throw new Exception(detail);
    }
    private static Resource FileAt(string title, DateTime start, DateTime end, bool allDay = false) =>
        new(Guid.NewGuid() + ".ics", Events.Write(null, title, start, end, allDay));
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--check-cache", var path]) { CheckCache(path); return; }
        if (args.FirstOrDefault() is "--desktop" or "--desktop-multi") { DesktopCheck(args[0]=="--desktop-multi"); return; }
        Check(Dates.Parts(Day) == ("六月", "初四"), "参考图农历");
        Check(Dates.Parts(new(2025, 7, 25)) == ("闰六月", "初一"), "闰月初一");
        Check(Dates.GridStart(new(2026, 3, 15)) == new DateTime(2026, 2, 23), "跨月网格");
        var examples = new[]{
            FileAt("设计评审",Day.AddHours(20),Day.AddHours(21)),
            FileAt("项目交付",Day,Day.AddDays(1),true),
            FileAt("项目讨论",Day.AddDays(1).AddHours(19),Day.AddDays(1).AddHours(20.5)),
            FileAt("读书会",Day.AddDays(2).AddHours(20),Day.AddDays(2).AddHours(21)),
            FileAt("出差",Day.AddDays(2),Day.AddDays(4),true)};
        var entries = examples.SelectMany(f => Events.Expand(f, Day, Day.AddDays(7))).ToList();
        var localBounds = DateTime.SpecifyKind(Day,DateTimeKind.Local);
        Check(Events.Expand(examples[0],localBounds,localBounds.AddDays(32)).Count==1,"从今天开始的时间线");
        Check(entries.Count == 5 && entries[0].Start == Day.AddHours(20), "本地时间往返");
        Check(entries[4].On(Day.AddDays(3)) && !entries[4].On(Day.AddDays(4)), "全天排他结束日");
        var ongoing = FileAt("跨月", Day.AddDays(-20), Day.AddDays(4), true);
        Check(Events.Expand(ongoing, Day, Day.AddDays(1)).Count == 1, "跨视口日程");
        var recurring = examples[0] with { Ics = examples[0].Ics.Replace("END:VEVENT", "RRULE:FREQ=DAILY;COUNT=3\r\nEND:VEVENT") };
        var series = Events.Expand(recurring, Day, Day.AddDays(7));
        Check(series.Count == 3 && series.All(e => !e.Editable), "重复日程展开及编辑保护");
        var changed = Events.Write(examples[0], "变更后的日程", Day, Day.AddDays(1), true);
        Check(Events.Expand(examples[0] with { Ics = changed }, Day, Day.AddDays(1)).Single().AllDay, "定时转全天");

        // Regression [P0-1]: VTIMEZONE DTSTART/RRULE must not pollute MightIntersect prefilter.
        string tzInstantIcs = $"""
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VTIMEZONE
            TZID:Asia/Shanghai
            BEGIN:STANDARD
            DTSTART:19890917T020000
            TZOFFSETFROM:+0900
            TZOFFSETTO:+0800
            END:STANDARD
            END:VTIMEZONE
            BEGIN:VEVENT
            UID:tz-instant-1
            SUMMARY:无结束时间瞬时日程
            DTSTART;TZID=Asia/Shanghai:{Day.AddDays(1):yyyyMMdd}T100000
            END:VEVENT
            END:VCALENDAR
            """;
        Check(Events.Expand(new Resource("tz-instant.ics", tzInstantIcs), Day, Day.AddDays(7)).Count == 1,
            "带 VTIMEZONE 且无 DTEND/DURATION 的未来瞬时日程不得被预筛误杀");

        string BuildDstSingleEvent(DateTime when, string uid) => $"""
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VTIMEZONE
            TZID:America/New_York
            BEGIN:DAYLIGHT
            DTSTART:20070311T020000
            RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU
            TZOFFSETFROM:-0500
            TZOFFSETTO:-0400
            END:DAYLIGHT
            BEGIN:STANDARD
            DTSTART:20071104T020000
            RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU
            TZOFFSETFROM:-0400
            TZOFFSETTO:-0500
            END:STANDARD
            END:VTIMEZONE
            BEGIN:VEVENT
            UID:{uid}
            SUMMARY:夏令时单次日程
            DTSTART;TZID=America/New_York:{when:yyyyMMdd}T100000
            DTEND;TZID=America/New_York:{when:yyyyMMdd}T110000
            END:VEVENT
            END:VCALENDAR
            """;
        var dstPast = new Resource("dst-past.ics", BuildDstSingleEvent(Day.AddYears(-1), "dst-past-1"));
        var dstFuture = new Resource("dst-future.ics", BuildDstSingleEvent(Day.AddYears(1), "dst-future-1"));
        Check(Events.Expand(dstPast, Day, Day.AddDays(32)).Count == 0, "1 年前夏令时单次日程在当前窗口应返回 0");
        Check(Events.Expand(dstFuture, Day, Day.AddDays(32)).Count == 0, "1 年后夏令时单次日程在当前窗口应返回 0");
        var dstPastInRange = Events.Expand(dstPast, Day.AddYears(-1).AddDays(-2), Day.AddYears(-1).AddDays(2));
        var dstFutureInRange = Events.Expand(dstFuture, Day.AddYears(1).AddDays(-2), Day.AddYears(1).AddDays(2));
        Check(dstPastInRange.Count == 1 && dstPastInRange[0].Editable, "1 年前夏令时单次日程在目标窗口应正常展开且可编辑");
        Check(dstFutureInRange.Count == 1 && dstFutureInRange[0].Editable, "1 年后夏令时单次日程在目标窗口应正常展开且可编辑");
        foreach (string host in new[] { "caldav.icloud.com", "p01-caldav.icloud.com.cn" })
            SyncChecks(examples[0].Ics, host).GetAwaiter().GetResult();
        var travel = FileAt("测试日程 2（有行程时间）", Day.AddHours(20), Day.AddHours(21));
        travel = travel with { Ics = travel.Ics.Replace("END:VEVENT","X-APPLE-TRAVEL-DURATION:PT15M\r\nEND:VEVENT") };
        var schedule = new[] { travel, FileAt("全天日程 1", Day, Day.AddDays(1), true),
            FileAt("测试日程 2",Day.AddDays(1).AddHours(14),Day.AddDays(1).AddHours(17).AddMinutes(10)),
            FileAt("跨天全天日程",Day.AddDays(2),Day.AddDays(4),true),
            FileAt("测试日程 3",Day.AddDays(2).AddHours(13.5),Day.AddDays(2).AddHours(16.5)),
            FileAt("测试日程 4",Day.AddDays(3).AddHours(17),Day.AddDays(3).AddHours(18)) };
        var shown = schedule.SelectMany(f => Events.Expand(f,Day,Day.AddDays(8))).ToList();
        Check(shown[0].Travel == TimeSpan.FromMinutes(15), "事件行程时间");
        var work = new CalendarSource("example-work","工作","#278AD1",true);
        var personal = new CalendarSource("example-personal","个人","#D72B48",true);
        shown = shown.Select(e => e with { Source = e.File==travel || e.File==schedule[1] ? work : personal }).ToList();
        RenderChecks(shown, args.FirstOrDefault(), dark: false);
        var holiday = FileAt("大暑", Day.AddDays(6), Day.AddDays(7), true);
        holiday = holiday with { Ics = holiday.Ics.Replace("END:VEVENT", "CATEGORIES:HOLIDAY\r\nEND:VEVENT") };
        RenderChecks(Events.Expand(holiday, Day, Day.AddDays(8)).Select(e => e with { Source = new CalendarSource("example-holidays", "节假日", "#F29323", false) }).ToList(), args.ElementAtOrDefault(1), dark: false);
        if (args.ElementAtOrDefault(2) is { Length: > 0 } darkPreview)
            RenderChecks(shown, darkPreview, dark: true);
        CheckMonthLayouts();
        CheckTimelineLayers(null);
        CheckSummaryAndCourseScenario(args.ElementAtOrDefault(3));
        CheckSyncErrorAndMenuBounds();
        CheckSubscriptions();
        CheckConnectDialogFoolproofing();
        CheckEmbeddedFonts();
        Console.WriteLine("通过：农历、日期边界、日程编辑、重复日程、SQLite、CalDAV 同步、ICS 节假日订阅、七种 WPF 视图、月历交互、双栏摘要智能排布及右键菜单宽度边界。");
    }

    private static void CheckSubscriptions()
    {
        Check(SubscriptionClient.NormalizeUrl("webcal://calendars.icloud.com/holidays/cn_zh.ics")
            == "https://calendars.icloud.com/holidays/cn_zh.ics", "webcal 协议归一化为 https");
        Check(SubscriptionPresets.BuiltIn.Count >= 5 && SubscriptionPresets.BuiltIn[0].Name == "中国大陆节假日", "内置中国大陆节假日预设");

        string sampleHolidayIcs = """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:icalendar-ruby
            X-WR-CALNAME:中国大陆节假日
            BEGIN:VEVENT
            DTSTAMP;VALUE=DATE:19760401
            UID:holiday-ny-1
            DTSTART;VALUE=DATE:20260101
            SUMMARY;LANGUAGE=zh_CN:元旦
            RRULE:FREQ=YEARLY;COUNT=3
            CATEGORIES:節慶
            END:VEVENT
            BEGIN:VEVENT
            DTSTAMP;VALUE=DATE:19760401
            UID:holiday-ny-2
            DTSTART;VALUE=DATE:20260101
            SUMMARY;LANGUAGE=zh_CN:元旦（休）
            X-APPLE-SPECIAL-DAY:WORK-HOLIDAY
            END:VEVENT
            END:VCALENDAR
            """;

        string? capturedIfNoneMatch = null;
        var replies = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();
        replies.Enqueue(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sampleHolidayIcs, Encoding.UTF8, "text/calendar")
            };
            resp.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1-holiday\"", isWeak: true);
            return resp;
        });
        replies.Enqueue(req =>
        {
            capturedIfNoneMatch = req.Headers.IfNoneMatch.ToString();
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });

        using var server = new Server(replies);
        var fetched = SubscriptionClient.FetchAsync(
            "webcal://calendars.icloud.com/holidays/cn_zh.ics",
            ct: default,
            handler: server).GetAwaiter().GetResult();
        Check(!fetched.NotModified && fetched.DetectedName == "中国大陆节假日" && fetched.EventCount == 2 && fetched.Etag == "W/\"v1-holiday\"",
            $"首次抓取应解析出日历名称、事件数并保留 Weak ETag（实际 ETag={fetched.Etag}）");

        var notMod = SubscriptionClient.FetchAsync(
            "https://calendars.icloud.com/holidays/cn_zh.ics",
            etag: fetched.Etag,
            ct: default,
            handler: server).GetAwaiter().GetResult();
        Check(notMod.NotModified && capturedIfNoneMatch == "W/\"v1-holiday\"",
            $"携带 Weak ETag 刷新应完整保留 W/ 前缀并命中 304（实际 If-None-Match={capturedIfNoneMatch}）");

        using var memStore = new CalendarStore(":memory:");
        var sub = new CalendarSubscription(
            SubscriptionClient.MakeId("https://calendars.icloud.com/holidays/cn_zh.ics"),
            fetched.DetectedName,
            "https://calendars.icloud.com/holidays/cn_zh.ics",
            "#F29323",
            IsHoliday: true);
        memStore.Save(sub.Scope, new("feed.ics", fetched.Ics, fetched.Etag, ""));
        Check(memStore.HasResources(sub.Scope), "保存后 HasResources 应返回 true");
        Check(memStore.ListPending(sub.Scope).Count == 0, "无待上传项时 ListPending 应为空");
        Check(memStore.ListEtags(sub.Scope)["feed.ics"] == fetched.Etag, "ListEtags 应返回最新 ETag");
        Check(memStore.Find(sub.Scope, "feed.ics")?.Ics == fetched.Ics, "Find 应能按主键按需读取完整 ICS");
        var source = CalendarSource.From(sub);
        var expanded = Events.Expand(memStore.List(sub.Scope).Single(), new DateTime(2026, 1, 1), new DateTime(2026, 1, 5))
            .Select(e => e with { Source = source, Holiday = e.Holiday || source.IsHoliday })
            .ToList();
        Check(expanded.Count == 2 && expanded.All(e => e.AllDay && e.Holiday && !e.Editable && e.End == new DateTime(2026, 1, 2)),
            $"Apple 节假日 ICS 展开异常：count={expanded.Count}");

        memStore.RemoveScope(sub.Scope);
        Check(memStore.List(sub.Scope).Count == 0, "退订后应清空本地缓存 scope");
    }

    private static void CheckConnectDialogFoolproofing()
    {
        Check(Dialogs.IsValidAppSpecificPassword("abcd-efgh-ijkl-mnop"), "标准 16 位带连字符 App 专用密码应通过校验");
        Check(Dialogs.IsValidAppSpecificPassword("AB12-CD34-EF56-GH78"), "大小写字母/数字组成的 4x4 格式应通过校验");
        Check(!Dialogs.IsValidAppSpecificPassword("MyMainPassword123!"), "普通 Apple 主密码不应通过专用密码格式校验");
        Check(!Dialogs.IsValidAppSpecificPassword("abcdefghijklmnop"), "缺少连字符的 16 位字符串不应通过格式校验");
        Check(!Dialogs.IsValidAppSpecificPassword("abc-efgh-ijkl-mnop"), "分组长度不符不应通过格式校验");
        Check(!Dialogs.IsValidAppSpecificPassword(""), "空密码不应通过格式校验");

        var (win, _) = Dialogs.BuildConnectWindow(null, null, dark: false);
        try
        {
            var blocks = new List<TextBlock>();
            var links = new List<System.Windows.Documents.Hyperlink>();
            PasswordBox? pwdBox = null;
            void Walk(object? node)
            {
                if (node is TextBlock tb)
                {
                    blocks.Add(tb);
                    foreach (var inline in tb.Inlines)
                        if (inline is System.Windows.Documents.Hyperlink hl) links.Add(hl);
                }
                else if (node is PasswordBox pb) pwdBox = pb;
                if (node is DependencyObject dep)
                    foreach (var child in LogicalTreeHelper.GetChildren(dep)) Walk(child);
            }
            Walk(win.Content);

            Check(blocks.Any(t => t.Text.Contains("App 专用密码") && t.Text.Contains("请勿填写 Apple 账户主密码")),
                "连接 iCloud 界面应醒目强调必须使用 App 专用密码");
            Check(links.Any(l => l.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text.Contains("https://account.apple.com"))),
                "连接 iCloud 界面应包含 https://account.apple.com 跳转链接");
            var placeholder = blocks.Single(t => t.Text == "xxxx-xxxx-xxxx-xxxx");
            Check(placeholder.Visibility == Visibility.Visible, "空密码框应显示 xxxx-xxxx-xxxx-xxxx 占位提示");
            Check(pwdBox != null, "应包含密码输入框");

            // Measure & arrange the dialog content to verify placeholder X aligns with TextBox caret X.
            var rootFe = (FrameworkElement)win.Content;
            rootFe.Measure(new Size(448, 800));
            rootFe.Arrange(new Rect(0, 0, 448, rootFe.DesiredSize.Height));
            rootFe.UpdateLayout();
            var emailBox = Tree(rootFe).OfType<TextBox>().First();
            var emailPh = blocks.Single(t => t.Text == "例如：name@icloud.com");
            double caretX = emailBox.GetRectFromCharacterIndex(0).Left;
            double phX = emailPh.TranslatePoint(new Point(0, 0), emailBox).X;
            Check(Math.Abs(caretX - phX) <= 1.5, $"占位提示起始 X 应与输入光标对齐（光标={caretX:F1}，占位={phX:F1}）");

            pwdBox!.Password = "MyAppleMainPass!";
            Check(placeholder.Visibility == Visibility.Collapsed, "输入内容后占位提示应隐藏");
            Check(blocks.Any(t => t.Visibility == Visibility.Visible && t.Text.Contains("格式不符")),
                "输入不符合 xxxx-xxxx-xxxx-xxxx 格式时应立即显示格式错误提示");

            pwdBox.Password = "abcd-efgh-ijkl-mnop";
            Check(blocks.Any(t => t.Visibility == Visibility.Visible && t.Text.Contains("格式符合")),
                "输入符合 xxxx-xxxx-xxxx-xxxx 格式时应显示通过提示");
        }
        finally
        {
            win.Close();
        }

        // Regression [P2-10]: corrupted/cross-machine DPAPI secret disables Save and shows clear guidance.
        var badAccount = new Account("demo@icloud.com", "invalid-base64-or-dpapi",
            [new CloudCalendar("https://caldav.icloud.com/w/", "工作", true)]);
        var (badWin, _) = Dialogs.BuildConnectWindow(null, badAccount, dark: false);
        try
        {
            var badBlocks = new List<TextBlock>();
            var badButtons = new List<Button>();
            void WalkBad(object? node)
            {
                if (node is TextBlock tb) badBlocks.Add(tb);
                else if (node is Button b) badButtons.Add(b);
                if (node is DependencyObject dep)
                    foreach (var child in LogicalTreeHelper.GetChildren(dep)) WalkBad(child);
            }
            WalkBad(badWin.Content);
            badWin.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var saveBtn = badButtons.Single(b => (b.Content as string) == "保存选择");
            Check(!saveBtn.IsEnabled, "DPAPI 解密失败后应清空 verifiedSecret 并禁用「保存选择」按钮");
            Check(badBlocks.Any(t => t.Text.Contains("无法在当前 Windows 账户下解密") && t.Text.Contains("重新输入 App 专用密码")),
                "DPAPI 解密失败后应展示明确的重新输入专用密码指引");
        }
        finally
        {
            badWin.Close();
        }

        // Regression [P2-11]: StartupManager resolves root launcher when running from app\WinMacCalendar.exe.
        string fakeRoot = Path.Combine(Path.GetTempPath(), "wmc-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            string fakeAppDir = Path.Combine(fakeRoot, "app");
            Directory.CreateDirectory(fakeAppDir);
            string rootExe = Path.Combine(fakeRoot, "WinMacCalendar.exe");
            string appExe = Path.Combine(fakeAppDir, "WinMacCalendar.exe");
            File.WriteAllText(rootExe, "");
            File.WriteAllText(appExe, "");
            string? resolved = StartupManager.ResolveStartupExecutablePath(appExe);
            Check(string.Equals(resolved, rootExe, StringComparison.OrdinalIgnoreCase),
                $"app\\WinMacCalendar.exe 开机自启应解析为根目录启动器（实际={resolved}）");
        }
        finally
        {
            if (Directory.Exists(fakeRoot)) Directory.Delete(fakeRoot, true);
        }
    }

    private static void CheckEmbeddedFonts()
    {
        var folderUri = WidgetFonts.FontsFolderUri;
        Check(folderUri != null, "应能定位到随程序打包的 Fonts 目录");
        var families = Fonts.GetFontFamilies(folderUri!).ToList();
        var names = families.SelectMany(f => f.FamilyNames.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check(names.Contains("SF Pro Display") && names.Contains("SF Pro Text") && names.Contains("PingFang SC"),
            "Fonts 目录应同时包含 SF Pro Display、SF Pro Text 与 PingFang SC，实际：" + string.Join(", ", names));

        var pf = families.First(f => f.FamilyNames.Values.Contains("PingFang SC"));
        bool hasPfGlyphs = pf.GetTypefaces().Any(tf =>
            tf.TryGetGlyphTypeface(out var gtf) &&
            gtf.CharacterToGlyphMap.ContainsKey('十') &&
            gtf.CharacterToGlyphMap.ContainsKey('廿') &&
            gtf.CharacterToGlyphMap.ContainsKey('星'));
        Check(hasPfGlyphs, "内置 PingFang SC 应能真实解析常用中文及农历字形（十/廿/星）");
    }

    private static void CheckSyncErrorAndMenuBounds()
    {
        var dnsErr = new HttpRequestException(HttpRequestError.NameResolutionError, "不知道这样的主机。 (caldav.icloud.com:443)");
        var (netSummary, netDetail) = MainWindow.FormatSyncFailure([
            ("日历名称与颜色", dnsErr),
            ("家庭", dnsErr),
            ("工作", dnsErr),
            ("个人", dnsErr),
            ("节假日", dnsErr)
        ]);
        Check(netSummary == "同步失败 · 网络暂不可用", "多日历同类网络报错应去重精简：" + netSummary);
        Check(netDetail.Contains("共 5 项失败"), "详情应保留失败项统计：" + netDetail);

        var authErr = new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized);
        var longErr = new InvalidOperationException(new string('错', 300));
        var (mixedSummary, mixedDetail) = MainWindow.FormatSyncFailure([
            ("工作", authErr),
            ("个人", longErr)
        ]);
        Check(mixedSummary.Length <= 28 && mixedSummary.Contains("账户验证失败"), "混合报错摘要应精简：" + mixedSummary);
        Check(mixedDetail.Contains("工作：") && mixedDetail.Contains("个人："), "混合报错详情应包含各日历");

        // Verify ContextMenu and StatusMenuItem never stretch to full screen width even with huge text.
        var menu = new ContextMenu();
        ThemeResources.Apply(menu, false);
        menu.Items.Add(MainWindow.StatusMenuItem(new string('错', 400), mixedDetail));
        menu.Items.Add(new MenuItem { Header = new string('A', 400), IsEnabled = false });
        menu.Measure(new Size(4000, 2000));
        Check(menu.DesiredSize.Width <= 285, $"右键菜单宽度应受控于 285px 以内，实际 {menu.DesiredSize.Width:F1}");

        // Verify 1-digit BigDate ("1" + "十月廿三") is horizontally centered inside the 183x183 card.
        var dec1 = new DateTime(2026, 12, 1, 21, 52, 0);
        var dateCard = new CalendarCard(Variant.Date, dec1, dec1, [], _ => { }, _ => { }, _ => { }, () => { }, false).Root;
        var cardSize = CalendarCard.Sizes[(int)Variant.Date];
        dateCard.Measure(cardSize);
        dateCard.Arrange(new Rect(cardSize));
        dateCard.UpdateLayout();
        var digitPath = Tree(dateCard).OfType<System.Windows.Shapes.Path>().Single(p => AutomationProperties.GetName(p) == "1");
        var lunarPanel = Tree(dateCard).OfType<StackPanel>().Single(p => AutomationProperties.GetName(p) == "十月廿三");
        var leftEdge = digitPath.TransformToAncestor(dateCard).Transform(new Point(0, 0)).X;
        var rightEdge = lunarPanel.TransformToAncestor(dateCard).Transform(new Point(lunarPanel.ActualWidth, 0)).X;
        double visualCenter = (leftEdge + rightEdge) / 2.0;
        Check(Math.Abs(visualCenter - cardSize.Width / 2.0) <= 2.0,
            $"1位大字日期应水平居中（期望 {cardSize.Width / 2.0:F1}，实际 {visualCenter:F1}，左={leftEdge:F1} 右={rightEdge:F1}）");
    }
    private static void CheckCache(string path)
    {
        var options = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder {
            DataSource = path, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false };
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(options.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "SELECT ics FROM resources WHERE pending <> 'delete'";
        using var reader = query.ExecuteReader();
        var failures = new Dictionary<string,int>();
        int total = 0, visible = 0;
        var start = DateTime.Today;
        while (reader.Read())
        {
            total++;
            try { visible += Events.Expand(new Resource("",reader.GetString(0)),start,start.AddDays(32)).Count; }
            catch (Exception ex)
            {
                var error = ex.GetBaseException();
                var reason = error.GetType().Name + " " + error.TargetSite?.DeclaringType?.Name + "." + error.TargetSite?.Name;
                failures[reason] = failures.GetValueOrDefault(reason) + 1;
            }
        }
        Console.WriteLine($"缓存文件 {total}，时间线读取范围内的日程 {visible}，解析失败 {failures.Values.Sum()}");
        foreach (var failure in failures) Console.WriteLine($"{failure.Key}: {failure.Value}");
    }

    private static void DesktopCheck(bool multiple)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string path = Path.Combine(Path.GetTempPath(), "calendar-check-" + Guid.NewGuid() + ".db");
        var store = new CalendarStore(path);
        string targetScope = CalendarStore.Local;
        if (multiple)
        {
            var work = new CloudCalendar("https://caldav.icloud.com/work/","工作",true,"#FF5522FF");
            var shared = new CloudCalendar("https://caldav.icloud.com/shared/","订阅",false,"#9966CCFF");
            // Deliberately invalid secret keeps this UI exercise entirely offline.
            var demo = new Account("test@example.invalid","!",[work,shared]);
            store.Set("account",System.Text.Json.JsonSerializer.Serialize(demo));
            store.Set("hiddenCalendars","[]");
            targetScope=demo.ScopeFor(work);
            foreach (var cal in demo.Calendars)
                store.Save(demo.ScopeFor(cal),FileAt(cal.Name,DateTime.Today.AddHours(9),DateTime.Today.AddHours(10)));
        }
        var window = new MainWindow(store);
        Exception? failure = null;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        int stage = 0;
        var timeout = DateTime.UtcNow.AddSeconds(15);
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        timer.Tick += (_, _) =>
        {
            try
            {
                if (DateTime.UtcNow > timeout) throw new TimeoutException("桌面交互超时，步骤 " + stage);
                var modal = app.Windows.OfType<Window>().FirstOrDefault(w => w != window && w.IsVisible);
                if (stage == 0 && window.IsVisible)
                {
                    var today = DateTime.Today;
                    var button = Tree(window).OfType<Button>().Single(b => AutomationProperties.GetName(b).StartsWith(today.ToString("M月d日") + " "));
                    stage++; window.Dispatcher.BeginInvoke(() => Click(button));
                }
                else if (stage == 1 && modal != null)
                {
                    if (multiple) foreach (string name in new[]{"工作","订阅"})
                        Check(Tree(modal).OfType<Button>().Any(b=>Equals(b.ToolTip,name)),"两本日历同时显示");
                    var add = Tree(modal).OfType<Button>().Single(b => Equals(b.Content, "新建日程"));
                    stage++; window.Dispatcher.BeginInvoke(() => Click(add));
                }
                else if (stage == 2 && modal?.Title == "新建日程")
                {
                    Tree(modal).OfType<TextBox>().First().Text = "窗口交互测试";
                    if (multiple)
                    {
                        var picker=Tree(modal).OfType<ComboBox>().Single(b=>b.Items.OfType<ComboBoxItem>().Any(i=>i.Tag is CalendarSource));
                        var choices=picker.Items.Cast<ComboBoxItem>().ToArray();
                        Check(choices.Length==2 && choices.All(i=>((CalendarSource)i.Tag).Writable),"仅本地及可写日历可选");
                        picker.SelectedItem=choices.Single(i=>((CalendarSource)i.Tag).Scope==targetScope);
                    }
                    var save = Tree(modal).OfType<Button>().Single(b => Equals(b.Content, "保存"));
                    stage++; window.Dispatcher.BeginInvoke(() => Click(save));
                }
                else if (stage == 3 && modal == null)
                {
                    Check(store.List(targetScope).Any(r=>r.Ics.Contains("窗口交互测试")), "界面保存");
                    CheckVariableGridAnchor(window);
                    stage++; timer.Stop(); window.Close(); app.Shutdown();
                }
            }
            catch (Exception e) { failure = e; timer.Stop(); app.Shutdown(); }
        };
        timer.Start(); app.Run(window);
        if (failure != null) throw failure;
        Check(stage == 4, "桌面窗口生命周期");
        using (var reopened = new CalendarStore(path)) Check(reopened.List(targetScope).Count(r=>r.Ics.Contains("窗口交互测试")) == 1, "重启后日程保留");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path);
        Console.WriteLine("通过：启动原生窗口、打开当天、创建并保存日程、关闭程序、重新打开 SQLite 验证持久化。");
    }

    private static void CheckVariableGridAnchor(MainWindow win)
    {
        var w1 = win.GridAnchor;
        Check(win.GridAnchorNumber == 1, "默认网格基准应为 #1");
        var w2 = win.AddWidget(Variant.Summary);
        var w3 = win.AddWidget(Variant.Agenda);

        win.SetGridAnchor(w2.Id);
        Check(win.GridAnchor.Id == w2.Id && win.GridAnchorNumber == 2, "切换基准为 #2 后 GridAnchor 应指向 #2");
        Check(win.GetGridCell(w2) == (0, 0), "新基准 #2 的网格坐标应为 (0, 0)");

        var beforeW1 = win.GetGridCell(w1);
        win.NudgeWidgetOnGrid(w1.Id, -1, 0);
        var afterW1 = win.GetGridCell(w1);
        Check(afterW1 == (beforeW1.Col - 1, beforeW1.Row), $"以 #2 为基准时，#1 应可按网格左移一格（前={beforeW1} 后={afterW1}）");

        var w2PosBefore = (w2.Left, w2.Top);
        win.NudgeWidgetOnGrid(w2.Id, 1, 0);
        Check((w2.Left, w2.Top) == w2PosBefore, "当前基准 #2 不应被网格移位移动");

        win.SetGridAnchor(w3.Id);
        Check(win.GridAnchor.Id == w3.Id && win.GridAnchorNumber == 3, "可切换基准为 #3");

        win.RemoveWidget(w3.Id);
        Check(win.GridAnchor.Id == w1.Id && win.GridAnchorNumber == 1, "删除当前基准 #3 后应自动回退至标号最小的 #1");

        win.SetGridAnchor(w2.Id);
        win.RemoveWidget(w1.Id);
        Check(win.GridAnchor.Id == w2.Id && win.GridAnchorNumber == 1, "删除非基准 #1 后，原基准 #2 顺位为 #1 且仍保持为基准");
    }
    private static async Task SyncChecks(string ics, string host)
    {
        string collection = $"https://{host}/sample/calendar/";
        string href = collection + "example.ics";
        using var db = new CalendarStore(":memory:");
        var tests = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();
        var calendar = new CloudCalendar(collection, "测试日历", true);
        var account = new Account("demo@example.com", "", [calendar]);
        string scope = account.ScopeFor(calendar);
        var d = (XNamespace)"DAV:"; var c = (XNamespace)"urn:ietf:params:xml:ns:caldav";
        XElement Row(params XElement[] props) => new(d + "response", new XElement(d + "href", href), new XElement(d + "propstat",
            new XElement(d + "prop", props), new XElement(d + "status", "HTTP/1.1 200 OK")));
        string Multi(params XElement[] rows) => new XElement(d + "multistatus", rows).ToString();
        void Reply(string method, int code, string body, string? required = null, string? tag = null, string? expectedUrl = null)
        {
            tests.Enqueue(r =>
            {
                if (expectedUrl != null) Check(r.RequestUri?.AbsoluteUri == expectedUrl, "请求指向所发现的日历服务器");
                Check(r.Method.Method == method, "意外的 HTTP 方法 " + r.Method);
                if (required != null) Check((r.ToString() + r.Content?.ReadAsStringAsync().Result).Contains(required), "请求缺少 " + required);
                var response = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body, Encoding.UTF8), RequestMessage = r };
                if (tag != null) response.Headers.ETag = new(tag);
                return response;
            });
        }
        using var cloud = new ICloud(account.Email, "example", new Server(tests));
        string hrefProp(string prop, string target) => Multi(Row(new XElement(prop == "calendar-home-set" ? c + prop : d + prop, new XElement(d + "href", target))));
        Reply("PROPFIND", 207, hrefProp("current-user-principal", "/sample/"), "current-user-principal");
        Reply("PROPFIND", 207, hrefProp("calendar-home-set", $"https://{host}/sample/"), "calendar-home-set");
        var calendarRow = Row(new XElement(d + "resourcetype", new XElement(c + "calendar")),
            new XElement(d + "displayname", "工作"), new XElement(d + "current-user-privilege-set", new XElement(d + "privilege", new XElement(d + "write"))));
        calendarRow.Element(d + "href")!.Value = "calendar/";
        var apple=(XNamespace)"http://apple.com/ns/ical/";
        calendarRow.Descendants(d+"prop").Single().Add(new XElement(apple+"calendar-color","#CA3244FF"));
        var sharedRow=new XElement(calendarRow);
        sharedRow.Element(d+"href")!.Value="shared/";
        sharedRow.Descendants(apple+"calendar-color").Single().Value="#118833CC";
        sharedRow.Descendants(d+"current-user-privilege-set").Remove();
        Reply("PROPFIND", 207, Multi(calendarRow,sharedRow), "calendar-color", expectedUrl: $"https://{host}/sample/");
        var discovered = await cloud.Discover(default);
        var found = discovered.First();
        Check(discovered.Count==2 && !discovered[1].Writable && CalendarSource.ColorOf(discovered[1])=="#118833","多日历发现与 RGBA 颜色");
        var legacy=Account.Load(System.Text.Json.JsonSerializer.Serialize(new { account.Email,account.Secret,Calendar=calendar }))!;
        Check(legacy.ScopeFor(legacy.Calendars.Single())==scope,"旧单日历设置和缓存兼容");
        Check(found is { Name: "工作", Writable: true } && found.Url == collection, "日历发现");
        Reply("REPORT", 207, Multi(Row(new XElement(d + "getetag", "\"1\"")),
            new XElement(d + "response", new XElement(d + "href", collection), new XElement(d + "status", "HTTP/1.1 507 Insufficient Storage")),
            new XElement(d + "sync-token", "page-2")), "sync-collection");
        Reply("REPORT", 207, Multi(new XElement(d + "sync-token", "t1")), "page-2");
        Reply("REPORT", 207, Multi(Row(new XElement(d + "getetag", "\"1\""), new XElement(c + "calendar-data", ics))), "calendar-multiget");
        await cloud.Sync(db, account, calendar, default);
        var other=discovered[1];
        Reply("REPORT",207,Multi(new XElement(d+"sync-token","shared-token")),"sync-collection",expectedUrl:other.Url);
        await cloud.Sync(db,account,other,default);
        Check(db.Get("token:"+scope)=="t1" && db.Get("token:"+account.ScopeFor(other))=="shared-token","每本日历独立保存增量标记");
        var item = db.List(scope).Single(); Check(item.Ics.ReplaceLineEndings() == ics.ReplaceLineEndings() && item.Etag == "\"1\"", "首次同步");
        db.Save(scope, item with { Pending = "put" });
        Reply("PUT", 412, "", "If-Match: \"1\"");
        Reply("GET", 200, ics.Replace("设计评审", "远端优先"), tag: "\"2\"");
        Reply("REPORT", 207, Multi(new XElement(d + "sync-token", "t2")), "t1");
        await cloud.Sync(db, account, calendar, default);
        Check(db.List(scope).Single().Ics.Contains("远端优先"), "ETag 冲突保留远端");
        Reply("REPORT", 207, Multi(new XElement(d + "response", new XElement(d + "href", href),
            new XElement(d + "status", "HTTP/1.1 404 Not Found")), new XElement(d + "sync-token", "t3")), "t2");
        await cloud.Sync(db, account, calendar, default); Check(db.List(scope).Count == 0, "远端删除");
        db.Save(scope, new(href, ics, "", "put")); Reply("PUT", 503, "", "If-None-Match: *");
        try { await cloud.Sync(db, account, calendar, default); throw new Exception("应报告同步失败"); } catch (HttpRequestException) { }
        Check(db.List(scope).Single().Pending == "creating", "失败后保留待同步更改");
        Reply("PUT", 201, "", "If-None-Match: *"); Reply("GET", 200, ics, tag: "\"3\"");
        Reply("REPORT", 403, new XElement(d + "error", new XElement(d + "valid-sync-token")).ToString(), "t3");
        Reply("REPORT", 207, Multi(Row(new XElement(d + "getetag", "\"3\"")), new XElement(d + "sync-token", "t4")));
        await cloud.Sync(db, account, calendar, default);
        Check(db.List(scope).Single().Pending == "" && db.Get("token:" + scope) == "t4", "重试和过期标记");
        db.Save(scope, db.List(scope).Single() with { Pending = "delete" });
        Reply("DELETE", 204, "", "If-Match: \"3\""); Reply("REPORT", 207, Multi(new XElement(d + "sync-token", "t5")), "t4");
        await cloud.Sync(db, account, calendar, default); Check(tests.Count == 0 && db.List(scope).Count == 0, "删除推送");
        db.Save(scope, new(href, ics, "", "delete"));
        Reply("GET", 200, ics, tag: "\"4\"");
        Reply("DELETE", 204, "", "If-Match: \"4\"");
        Reply("REPORT", 207, Multi(new XElement(d + "sync-token", "t6")), "t5");
        await cloud.Sync(db, account, calendar, default);
        Check(db.List(scope).Count == 0 && tests.Count == 0, "取消未收到上传回执的日程");
        // A redirect to the regional host may precede DAV discovery.
        tests.Enqueue(r => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        {
            RequestMessage = r, Headers = { Location = new Uri($"https://{host}/principal/") }
        });
        Reply("PROPFIND", 207, hrefProp("current-user-principal", "https://calendar.example/account/"),
            "current-user-principal", expectedUrl: $"https://{host}/principal/");
        try
        {
            await cloud.Discover(default);
            throw new Exception("应拒绝非 iCloud 日历域名");
        }
        catch (InvalidDataException ex)
        {
            Check(ex.Message.Contains("calendar.example") && !ex.Message.Contains("/account/"), "错误提示只显示域名");
        }
        Check(tests.Count == 0, "区域重定向后仍校验后续地址");
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var obj in Tree(VisualTreeHelper.GetChild(root, i))) yield return obj;
    }
    private static void CheckMonthLayouts()
    {
        // February fits four weeks in 2027; March 2026 needs six. Both must expose every day.
        foreach (var date in new[] { new DateTime(2027,2,1), new DateTime(2026,3,31) })
        foreach (var detailed in new[] { false,true })
        {
            DateTime selected = default;
            var card = new CalendarCard(Variant.Month,date,date,[],d => selected=d,_=>{},_=>{},()=>{},
                dark:true,detailedLunar:detailed).Root;
            var size = CalendarCard.Sizes[(int)Variant.Month];
            card.Measure(size);
            card.Arrange(new Rect(size));
            card.UpdateLayout();
            var buttons = Tree(card).OfType<Button>().ToList();
            int days = DateTime.DaysInMonth(date.Year,date.Month);
            Check(buttons.Count == (detailed ? 42 : days)+3, "月份行数与农历模式");
            var last = new DateTime(date.Year,date.Month,days);
            var day = buttons.Single(b=>AutomationProperties.GetName(b).StartsWith(last.ToString("M月d日")+" "));
            var origin = day.TranslatePoint(new Point(),card);
            Check(origin.Y>=0 && origin.Y+day.ActualHeight<=size.Height, "末日完整可见");
            day.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(selected==last, "可选中当月最后一天");
            if (!detailed && date == new DateTime(2027, 2, 1))
            {
                // 2027-02-06 is 正月初一 -> underline must be 2x thick (2.4px vs 1.2px)
                var cny = buttons.Single(b => AutomationProperties.GetName(b).StartsWith("2月6日 正月初一"));
                var cnyLine = Tree(cny).OfType<Border>().Single(b => Math.Abs(b.Width - 11.5) < 0.01);
                Check(Math.Abs(cnyLine.Height - 2.4) < 0.01, $"正月初一红线应为两倍粗 2.4px，实际 {cnyLine.Height}");
            }
            if (!detailed && date == new DateTime(2026, 3, 31))
            {
                // 2026-03-19 is 二月初一 -> normal underline 1.2px
                var normalFirst = buttons.Single(b => AutomationProperties.GetName(b).StartsWith("3月19日 二月初一"));
                var normalLine = Tree(normalFirst).OfType<Border>().Single(b => Math.Abs(b.Width - 11.5) < 0.01);
                Check(Math.Abs(normalLine.Height - 1.2) < 0.01, $"普通初一红线应为 1.2px，实际 {normalLine.Height}");
            }
        }
    }
    private static void RenderChecks(List<Entry> entries, string? preview, bool dark = false)
    {
        var panels = new List<(Variant V, Border Card)>();
        foreach (var variant in Enum.GetValues<Variant>())
        {
            DateTime selected = default; int moved = 0;
            var card = new CalendarCard(variant, Day, Now, entries, d => selected = d, _ => { }, n => moved = n, () => { }, dark).Root;
            var size = CalendarCard.Sizes[(int)variant];
            card.Measure(size); card.Arrange(new Rect(size)); card.UpdateLayout();
            if (variant == Variant.Month)
            {
                var buttons = Tree(card).OfType<Button>().ToList();
                Check(buttons.Count == 34, "本月 31 天和 3 个导航按钮");
                buttons.Single(b => AutomationProperties.GetName(b).StartsWith("7月17日 ")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                buttons.Single(b => AutomationProperties.GetName(b) == "下个月").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(selected == Day && moved == 1, "月份导航及选中日期");
            }
            if (variant is Variant.Compact or Variant.Summary or Variant.ShortTimeline or Variant.Week)
            {
                var dateMarkBtn = Tree(card).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "今天的全部日程");
                Check(dateMarkBtn.HorizontalAlignment == HorizontalAlignment.Left && dateMarkBtn.ActualWidth < 110,
                    $"{variant} 今日日期标记热区不应拉伸占据右侧空白 (ActualWidth={dateMarkBtn.ActualWidth:F1})");
            }
            if (variant is Variant.ShortTimeline or Variant.Week)
            {
                var headingBtns = Tree(card).OfType<Button>()
                    .Where(b => AutomationProperties.GetName(b).EndsWith("的全部日程") && AutomationProperties.GetName(b) != "今天的全部日程" && b.Content is TextBlock)
                    .ToList();
                Check(headingBtns.Count == (variant == Variant.Week ? 3 : 1), $"{variant} 应包含未来日标题按钮");
                foreach (var hb in headingBtns)
                    Check(hb.HorizontalAlignment == HorizontalAlignment.Left && hb.ActualWidth < 60,
                        $"{variant} 未来日标题热区不应拉伸占据右侧空白 (ActualWidth={hb.ActualWidth:F1})");
            }
            if (variant == Variant.Agenda)
            {
                var sv = Tree(card).OfType<ScrollViewer>().Single();
                Check(!sv.Focusable, "日程列表 ScrollViewer 应关闭 Focusable 以免拦截空白处左键拖动");
            }
            foreach (var moreBtn in Tree(card).OfType<Button>()
                .Where(b => b.Content is StackPanel sp && sp.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("其他 "))))
            {
                Check(moreBtn.HorizontalAlignment == HorizontalAlignment.Left && moreBtn.ActualWidth < 120,
                    $"{variant} 折叠提示按钮热区不应拉伸占据右侧空白 (ActualWidth={moreBtn.ActualWidth:F1})");
            }
            panels.Add((variant, card));
        }
        if (preview == null) return;
        var board = new Canvas { Width = 1325, Height = 853, Background = Brushes.Transparent };
        var positions = new Dictionary<Variant, (int X, int Y)>
        {
            [Variant.Compact] = (43,24), [Variant.Date] = (255,24), [Variant.Week] = (467,24),
            [Variant.Summary] = (43,233), [Variant.Month] = (43,442), [Variant.Agenda] = (467,441),
            [Variant.ShortTimeline] = (891,441)
        };
        foreach (var (v, card) in panels)
        {
            var (x, y) = positions[v];
            card.Width = CalendarCard.Sizes[(int)v].Width;
            card.Height = CalendarCard.Sizes[(int)v].Height;
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = dark ? 0.34 : 0.14,
                Color = Colors.Black
            };
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, y);
            board.Children.Add(card);
        }
        board.Measure(new(board.Width,board.Height));
        board.Arrange(new Rect(0,0,board.Width,board.Height));
        board.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)(board.Width*1.5),(int)(board.Height*1.5),144,144,PixelFormats.Pbgra32);
        bmp.Render(board);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(preview);
        encoder.Save(output);
    }
    private sealed class Server(Queue<Func<HttpRequestMessage, HttpResponseMessage>> replies) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(replies.Dequeue()(req));
    }
}
