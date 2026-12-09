using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace WinMacCalendar;

public sealed class MainWindow : Window
{
    private readonly CalendarStore store;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly SemaphoreSlim syncLock = new(1, 1);
    private CancellationTokenSource? activeSync;
    private readonly CancellationTokenSource closing = new();
    private readonly Forms.NotifyIcon tray;
    private readonly System.Drawing.Icon trayIcon;

    private readonly List<WidgetInstance> widgets = [];
    private readonly List<CalendarSubscription> subscriptions = [];
    private readonly Dictionary<string, WidgetWindow> extraWindows = new();
    private readonly Dictionary<string, CalendarCard> renderedCards = new();
    private readonly DispatcherTimer desktopLayerTimer = new() { Interval = TimeSpan.FromMilliseconds(1000) };
    private IDisposable? desktopWatch;
    private SettingsWindow? settingsWindow;
    private Window? trayMenuHost;

    private Account? account;
    private ThemePreference themePreference;
    private TravelDisplayMode travelMode;
    private bool monthDots;
    private bool showLunar = true;
    private bool uniformScale = true;
    private bool snapToGrid = true;
    private string gridAnchorId = "";
    private double globalScale = 1.0;
    private double cardOpacity = 1.0;

    private DateTime month = DateTime.Today, lastPaint, lastAttempt, nextMetadataRefresh, lastTrimUtc = DateTime.UtcNow;
    private bool followToday = true, cacheDirty = true, modalOpen, isClosing, idleTrimScheduled;
    private bool? dark;
    private DateTime cacheFrom, cacheTo;
    private List<Entry> entries = [];
    private string syncText = "等待同步";
    private string syncDetail = "";
    private int recoveryScheduled;
    private readonly Dictionary<string, int> readErrors = new();
    private readonly HashSet<string> hidden = new();

    private WidgetInstance Primary => widgets[0];
    internal WidgetInstance GridAnchor => widgets.FirstOrDefault(w => w.Id == gridAnchorId) ?? Primary;
    internal int GridAnchorNumber
    {
        get
        {
            var anchor = GridAnchor;
            int idx = widgets.IndexOf(anchor);
            return idx >= 0 ? idx + 1 : 1;
        }
    }
    private IEnumerable<CalendarSource> Sources => new[] { CalendarSource.Local }
        .Concat(account?.Calendars.Select(c => CalendarSource.From(account, c)) ?? Enumerable.Empty<CalendarSource>())
        .Concat(subscriptions.Select(CalendarSource.From));
    private IEnumerable<CalendarSource> Visible => Sources.Where(s => !hidden.Contains(s.Scope));
    private bool Writable => Visible.Any(s => s.Writable);
    private bool IsDark => Palette.ResolveDark(themePreference);

    public MainWindow(CalendarStore store)
    {
        this.store = store;
        Title = "桌面日历";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        LoadPreferencesAndStateFromStore(applyLegacySourceMigration: true);

        using var iconStream = Application.GetResourceStream(new Uri("/WinMacCalendar;component/Resources/Calendar.ico", UriKind.Relative)).Stream;
        using var icon = new System.Drawing.Icon(iconStream, 32, 32);
        trayIcon = (System.Drawing.Icon)icon.Clone();
        tray = new Forms.NotifyIcon { Text = "桌面日历", Icon = trayIcon, Visible = true };
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
                Dispatcher.Invoke(ShowTrayMenu);
        };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettings);

        RenderAll();
        ApplyGeometry(Primary, this, saveAfter: false);

        SourceInitialized += (_, _) => Desktop.Attach(this);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                Dispatcher.BeginInvoke(() => { WindowState = WindowState.Normal; Desktop.Lower(this); });
        };
        MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(Primary, this); };
        MouseLeftButtonDown += (_, e) =>
        {
            if (!Primary.Locked && e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
                SyncWindowPositionToConfig(Primary, this, fromDrag: true);
                Desktop.Lower(this);
            }
        };

        timer.Tick += async (_, _) =>
        {
            if (isClosing || modalOpen || ContextMenu?.IsOpen == true || extraWindows.Values.Any(w => w.ContextMenu?.IsOpen == true))
                return;
            LowerAll();
            var now = DateTime.Now;
            bool dayOrThemeChanged = now.Date != lastPaint.Date || dark != IsDark;
            if (now.Date != lastPaint.Date && followToday) month = now.Date;

            if (dayOrThemeChanged)
            {
                RenderAll();
                ScheduleIdleTrim();
            }
            else if (now.Hour != lastPaint.Hour || now.Minute != lastPaint.Minute)
            {
                // Smart selective repaint:
                // - On intra-hour minutes with no ended event, move the timeline red indicator in-place (zero allocations).
                // - Rebuild the full visual tree only on hour changes, event completion, or indicator fallback.
                bool eventEndedThisMinute = entries.Any(e => !e.AllDay && e.End > lastPaint && e.End <= now);
                bool hourChanged = now.Hour != lastPaint.Hour;
                bool timelineWindowShifted = hourChanged && now.Hour <= 20;
                bool rebuiltVisualTree = false;
                foreach (var cfg in widgets)
                {
                    bool isTimeline = cfg.Variant is Variant.ShortTimeline or Variant.Week;
                    bool isAgendaOrSummary = cfg.Variant is Variant.Compact or Variant.Summary or Variant.Agenda;
                    if (isTimeline)
                    {
                        if (!timelineWindowShifted && !eventEndedThisMinute
                            && renderedCards.TryGetValue(cfg.Id, out var existing)
                            && existing.UpdateTimeIndicator(now))
                        {
                            // Red indicator moved in-place; no full visual tree rebuild needed.
                        }
                        else
                        {
                            RenderWidget(cfg, WindowFor(cfg), now);
                            rebuiltVisualTree = true;
                        }
                    }
                    else if (isAgendaOrSummary && eventEndedThisMinute)
                    {
                        RenderWidget(cfg, WindowFor(cfg), now);
                        rebuiltVisualTree = true;
                    }
                }
                lastPaint = now;
                if (rebuiltVisualTree) ScheduleIdleTrim();
            }
            if (now - lastAttempt >= TimeSpan.FromSeconds(60)) await Sync();
            if (DateTime.UtcNow - lastTrimUtc >= TimeSpan.FromMinutes(2) && settingsWindow == null)
            {
                lastTrimUtc = DateTime.UtcNow;
                Desktop.TrimManagedMemoryIfNeeded();
            }
        };

        desktopLayerTimer.Tick += (_, _) =>
        {
            if (!isClosing) Desktop.CheckDesktopState(OnShowDesktopChanged);
        };

        Loaded += async (_, _) =>
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            desktopWatch = Desktop.WatchDesktopSwitch(OnShowDesktopChanged);
            desktopLayerTimer.Start();
            EnsureExtraWindowsShown();
            timer.Start();
            await Sync();
            ScheduleIdleTrim();
        };

        Closed += (_, _) =>
        {
            isClosing = true;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            desktopWatch?.Dispose();
            desktopWatch = null;
            desktopLayerTimer.Stop();
            timer.Stop();
            closing.Cancel();
            CloseTrayMenuHost();
            if (settingsWindow != null)
            {
                var sw = settingsWindow;
                settingsWindow = null;
                try { sw.Close(); } catch { }
            }
            foreach (var extra in extraWindows.Values.ToList())
            {
                try { extra.Close(); } catch { }
            }
            extraWindows.Clear();
            tray.Visible = false;
            tray.Dispose();
            trayIcon.Dispose();
            store.Dispose();
        };
    }

    private void LoadPreferencesAndStateFromStore(bool applyLegacySourceMigration)
    {
        if (!Enum.TryParse(store.Get("theme"), out themePreference) || !Enum.IsDefined(themePreference))
            themePreference = ThemePreference.System;
        if (!Enum.TryParse(store.Get("travelMode"), out travelMode) || !Enum.IsDefined(travelMode))
            travelMode = TravelDisplayMode.TodayOnly;
        monthDots = store.Get("monthDots") == "1";
        showLunar = store.Get("showLunar") != "0";
        uniformScale = store.Get("uniformScale") != "0";
        snapToGrid = store.Get("snapToGrid") != "0";
        gridAnchorId = store.Get("gridAnchorId");
        globalScale = 1.0;
        cardOpacity = 1.0;
        if (double.TryParse(store.Get("globalScale"), CultureInfo.InvariantCulture, out var gs) && double.IsFinite(gs))
            globalScale = Math.Clamp(gs, 0.60, 1.30);
        if (double.TryParse(store.Get("opacity"), CultureInfo.InvariantCulture, out var op) && double.IsFinite(op))
            cardOpacity = Math.Clamp(op, 0.75, 1.0);

        LoadWidgets();

        try { account = Account.Load(store.Get("account")); }
        catch { account = null; }
        LoadSubscriptions();

        hidden.Clear();
        string filter = store.Get("hiddenCalendars");
        if (filter != "")
        {
            try
            {
                foreach (var s in JsonSerializer.Deserialize<HashSet<string>>(filter) ?? [])
                    hidden.Add(s);
            }
            catch { }
        }
        else if (applyLegacySourceMigration && account != null)
        {
            if (store.Get("source") == "cloud") hidden.Add(CalendarStore.Local);
            else foreach (var calendar in account.Calendars) hidden.Add(account.ScopeFor(calendar));
        }
    }

    private void LoadWidgets()
    {
        widgets.Clear();
        string raw = store.Get("widgets");
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<WidgetInstance>>(raw);
                if (parsed is { Count: > 0 })
                {
                    foreach (var w in parsed)
                    {
                        if (!Enum.IsDefined(w.Variant)) w.Variant = Variant.Month;
                        w.Scale = double.IsFinite(w.Scale) ? Math.Clamp(w.Scale, 0.60, 1.30) : 1.0;
                        if (string.IsNullOrWhiteSpace(w.Id)) w.Id = Guid.NewGuid().ToString("N")[..8];
                        widgets.Add(w);
                    }
                    return;
                }
            }
            catch { }
        }

        var savedView = store.Get("variant");
        Variant v;
        if (savedView == "Timeline") v = Variant.ShortTimeline;
        else if (!Enum.TryParse(savedView, out v) || !Enum.IsDefined(v)) v = Variant.Month;

        double left = double.NaN, top = double.NaN;
        if (double.TryParse(store.Get("left"), CultureInfo.InvariantCulture, out var x)
            && double.TryParse(store.Get("top"), CultureInfo.InvariantCulture, out var y)
            && double.IsFinite(x) && double.IsFinite(y))
        {
            left = x;
            top = y;
        }

        widgets.Add(new WidgetInstance
        {
            Id = "primary",
            Variant = v,
            Left = left,
            Top = top,
            Scale = globalScale,
            DetailedLunar = store.Get("detailedLunar") == "1",
            Locked = store.Get("locked") == "1"
        });
    }

    private void SaveWidgets()
    {
        store.Set("widgets", JsonSerializer.Serialize(widgets));
        var p = Primary;
        store.Set("variant", p.Variant.ToString());
        store.Set("detailedLunar", p.DetailedLunar ? "1" : "0");
        store.Set("locked", p.Locked ? "1" : "0");
        if (double.IsFinite(p.Left) && double.IsFinite(p.Top))
        {
            store.Set("left", p.Left.ToString("R", CultureInfo.InvariantCulture));
            store.Set("top", p.Top.ToString("R", CultureInfo.InvariantCulture));
        }
    }

    private double EffectiveScale(WidgetInstance w) => Math.Clamp(uniformScale ? globalScale : w.Scale, 0.60, 1.30);

    // Apple-style widget grid anchored at the selected GridAnchor's top-left corner (defaults to #1):
    // step = (183 + 29) * scale = 212 * scale so 2x(1x1) == 2x1 width and 2x(1x1) == 2x2 height to the pixel!
    internal double GridStepPixels() => Math.Round(WidgetInstance.GridStep * EffectiveScale(GridAnchor));
    internal double GridGapPixels() => Math.Round(WidgetInstance.GridGap * EffectiveScale(GridAnchor));

    internal void SetGridAnchor(string id)
    {
        var target = widgets.FirstOrDefault(w => w.Id == id);
        if (target == null) return;
        gridAnchorId = target.Id;
        store.Set("gridAnchorId", gridAnchorId);
        settingsWindow?.NotifyWidgetsChanged();
    }

    internal (int Col, int Row) GetGridCell(WidgetInstance cfg)
    {
        var anchor = GridAnchor;
        if (cfg == anchor || !double.IsFinite(anchor.Left) || !double.IsFinite(anchor.Top)
            || !double.IsFinite(cfg.Left) || !double.IsFinite(cfg.Top))
            return (0, 0);
        double step = Math.Max(1, GridStepPixels());
        int col = (int)Math.Round((cfg.Left - anchor.Left) / step);
        int row = (int)Math.Round((cfg.Top - anchor.Top) / step);
        return (col, row);
    }

    private (double Left, double Top) GridCellToPixels(int col, int row)
    {
        var anchor = GridAnchor;
        double step = GridStepPixels();
        double ox = double.IsFinite(anchor.Left) ? anchor.Left : SystemParameters.WorkArea.Right - anchor.EffectiveSize(uniformScale, globalScale).Width - 24;
        double oy = double.IsFinite(anchor.Top) ? anchor.Top : SystemParameters.WorkArea.Top + 28;
        return (Math.Round(ox + col * step), Math.Round(oy + row * step));
    }

    private HashSet<(int Col, int Row)> OccupiedGridCells(string? excludeId = null)
    {
        var used = new HashSet<(int, int)>();
        foreach (var w in widgets)
        {
            if (w.Id == excludeId) continue;
            var (c0, r0) = GetGridCell(w);
            var (cols, rows) = w.GridSpan;
            for (int c = c0; c < c0 + cols; c++)
                for (int r = r0; r < r0 + rows; r++)
                    used.Add((c, r));
        }
        return used;
    }

    private static bool OverlapsOccupied(int col, int row, WidgetInstance cfg, HashSet<(int Col, int Row)> occupied)
    {
        var (cols, rows) = cfg.GridSpan;
        for (int c = col; c < col + cols; c++)
            for (int r = row; r < row + rows; r++)
                if (occupied.Contains((c, r))) return true;
        return false;
    }

    private bool FitsAtGridCell(int col, int row, WidgetInstance cfg, HashSet<(int Col, int Row)> occupied)
    {
        if (OverlapsOccupied(col, row, cfg, occupied)) return false;

        var (px, py) = GridCellToPixels(col, row);
        var size = cfg.EffectiveSize(uniformScale, globalScale);
        double cx = px + size.Width / 2.0;
        double cy = py + size.Height / 2.0;
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double vr = vx + SystemParameters.VirtualScreenWidth, vb = vy + SystemParameters.VirtualScreenHeight;
        if (cx < vx || cx > vr || cy < vy || cy > vb) return false;

        var work = Desktop.GetWorkAreaForDipPoint(cx, cy);
        return px >= work.Left - 4 && py >= work.Top - 4
            && px + size.Width <= work.Right + 4 && py + size.Height <= work.Bottom + 4;
    }

    private (int Col, int Row) FindNearestFreeGridCell(WidgetInstance cfg, int targetCol, int targetRow)
    {
        var occupied = OccupiedGridCells(cfg.Id);
        if (FitsAtGridCell(targetCol, targetRow, cfg, occupied)) return (targetCol, targetRow);

        (int Col, int Row)? best = null;
        double bestDist = double.MaxValue;
        for (int dr = -6; dr <= 6; dr++)
        {
            for (int dc = -8; dc <= 8; dc++)
            {
                int c = targetCol + dc;
                int r = targetRow + dr;
                if (!FitsAtGridCell(c, r, cfg, occupied)) continue;
                double dist = dc * dc + dr * dr;
                if (dist < bestDist) { bestDist = dist; best = (c, r); }
            }
        }
        if (best != null) return best.Value;

        // Secondary fallback: avoid overlapping existing widgets even if the display work area is tight.
        for (int dr = -6; dr <= 6; dr++)
        {
            for (int dc = -8; dc <= 8; dc++)
            {
                int c = targetCol + dc;
                int r = targetRow + dr;
                if (OverlapsOccupied(c, r, cfg, occupied)) continue;
                double dist = dc * dc + dr * dr;
                if (dist < bestDist) { bestDist = dist; best = (c, r); }
            }
        }
        return best ?? (targetCol, targetRow);
    }

    internal void SnapWidgetToGrid(string id, bool avoidOverlap = true)
    {
        var cfg = widgets.FirstOrDefault(w => w.Id == id);
        if (cfg == null || cfg == GridAnchor) return;
        var (col, row) = GetGridCell(cfg);
        if (avoidOverlap) (col, row) = FindNearestFreeGridCell(cfg, col, row);
        var (nx, ny) = GridCellToPixels(col, row);
        cfg.Left = nx;
        cfg.Top = ny;
        ApplyGeometry(cfg, WindowFor(cfg), saveAfter: true);
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    internal void NudgeWidgetOnGrid(string id, int dCol, int dRow)
    {
        var cfg = widgets.FirstOrDefault(w => w.Id == id);
        if (cfg == null || cfg == GridAnchor) return;
        var (col, row) = GetGridCell(cfg);
        var (nx, ny) = GridCellToPixels(col + dCol, row + dRow);
        cfg.Left = nx;
        cfg.Top = ny;
        ApplyGeometry(cfg, WindowFor(cfg), saveAfter: true);
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    internal void SnapAllToGrid()
    {
        if (widgets.Count <= 1) return;
        var anchor = GridAnchor;
        var placed = new HashSet<(int, int)>();
        var (aCols, aRows) = anchor.GridSpan;
        for (int c = 0; c < aCols; c++)
            for (int r = 0; r < aRows; r++)
                placed.Add((c, r));

        foreach (var cfg in widgets)
        {
            if (cfg == anchor) continue;
            var (tCol, tRow) = GetGridCell(cfg);
            (int Col, int Row)? best = null;
            double bestDist = double.MaxValue;
            for (int dr = -6; dr <= 6; dr++)
                for (int dc = -8; dc <= 8; dc++)
                {
                    int c = tCol + dc, r = tRow + dr;
                    if (!FitsAtGridCell(c, r, cfg, placed)) continue;
                    double d = dc * dc + dr * dr;
                    if (d < bestDist) { bestDist = d; best = (c, r); }
                }
            if (best == null)
            {
                for (int dr = -6; dr <= 6; dr++)
                    for (int dc = -8; dc <= 8; dc++)
                    {
                        int c = tCol + dc, r = tRow + dr;
                        if (OverlapsOccupied(c, r, cfg, placed)) continue;
                        double d = dc * dc + dr * dr;
                        if (d < bestDist) { bestDist = d; best = (c, r); }
                    }
            }
            var (fc, fr) = best ?? (tCol, tRow);
            var (cols, rows) = cfg.GridSpan;
            for (int c = fc; c < fc + cols; c++)
                for (int r = fr; r < fr + rows; r++)
                    placed.Add((c, r));
            var (nx, ny) = GridCellToPixels(fc, fr);
            cfg.Left = nx;
            cfg.Top = ny;
            ApplyGeometry(cfg, WindowFor(cfg), saveAfter: false);
        }
        SaveWidgets();
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    private Window WindowFor(WidgetInstance w) =>
        w == Primary ? this : extraWindows.TryGetValue(w.Id, out var win) ? win : this;

    private void OnShowDesktopChanged(bool isShowDesktop)
    {
        if (isClosing) return;
        desktopLayerTimer.Interval = TimeSpan.FromMilliseconds(isShowDesktop ? 100 : 1000);
    }

    private void LowerAll()
    {
        Desktop.Lower(this);
        foreach (var w in extraWindows.Values) Desktop.Lower(w);
    }

    private void ScheduleIdleTrim()
    {
        if (isClosing || modalOpen || settingsWindow != null || idleTrimScheduled) return;
        idleTrimScheduled = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            idleTrimScheduled = false;
            if (isClosing || modalOpen || settingsWindow != null) return;
            lastTrimUtc = DateTime.UtcNow;
            Desktop.TrimMemory();
        });
    }

    private void EnsureExtraWindowsShown()
    {
        var activeIds = widgets.Skip(1).Select(w => w.Id).ToHashSet();
        var allWidgetIds = widgets.Select(w => w.Id).ToHashSet();
        foreach (var staleCardId in renderedCards.Keys.Where(id => !allWidgetIds.Contains(id)).ToList())
            renderedCards.Remove(staleCardId);
        foreach (var staleId in extraWindows.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (extraWindows.Remove(staleId, out var oldWin))
                try { oldWin.Close(); } catch { }
        }

        for (int i = 1; i < widgets.Count; i++)
        {
            var cfg = widgets[i];
            if (!extraWindows.TryGetValue(cfg.Id, out var win))
            {
                win = new WidgetWindow(
                    cfg.Id,
                    () => widgets.FirstOrDefault(x => x.Id == cfg.Id)?.Locked == true,
                    movedWin =>
                    {
                        var item = widgets.FirstOrDefault(x => x.Id == movedWin.WidgetId);
                        if (item != null) SyncWindowPositionToConfig(item, movedWin, fromDrag: true);
                    },
                    menuWin =>
                    {
                        var item = widgets.FirstOrDefault(x => x.Id == menuWin.WidgetId);
                        if (item != null) ShowMenu(item, menuWin);
                    });
                extraWindows[cfg.Id] = win;
                RenderWidget(cfg, win, DateTime.Now);
                bool needsInitialSave = !double.IsFinite(cfg.Left) || !double.IsFinite(cfg.Top);
                ApplyGeometry(cfg, win, saveAfter: needsInitialSave);
                if (IsVisible) win.Show();
                Desktop.Lower(win);
            }
        }
    }

    private void ApplyGeometry(WidgetInstance cfg, Window win, bool saveAfter)
    {
        var size = cfg.EffectiveSize(uniformScale, globalScale);
        win.Width = size.Width;
        win.Height = size.Height;

        if (!double.IsFinite(cfg.Left) || !double.IsFinite(cfg.Top))
        {
            var work = SystemParameters.WorkArea;
            var anchor = GridAnchor;
            if (cfg == anchor)
            {
                cfg.Left = Math.Round(work.Right - size.Width - 24);
                cfg.Top = Math.Round(work.Top + 28);
            }
            else
            {
                var (aCols, aRows) = anchor.GridSpan;
                // Prefer placing right below the grid anchor, then to its left/right on the Apple grid.
                var (col, row) = FindNearestFreeGridCell(cfg, 0, aRows);
                var (nx, ny) = GridCellToPixels(col, row);
                cfg.Left = nx;
                cfg.Top = ny;
            }
        }

        win.Left = cfg.Left;
        win.Top = cfg.Top;
        KeepOnScreen(cfg, win);
        if (saveAfter) SaveWidgets();
    }

    private static void KeepOnScreen(WidgetInstance cfg, Window win)
    {
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double maxX = Math.Max(vx, vx + SystemParameters.VirtualScreenWidth - win.Width);
        double maxY = Math.Max(vy, vy + SystemParameters.VirtualScreenHeight - win.Height);
        win.Left = Math.Round(Math.Clamp(win.Left, vx, maxX));
        win.Top = Math.Round(Math.Clamp(win.Top, vy, maxY));
        cfg.Left = win.Left;
        cfg.Top = win.Top;
    }

    private void SyncWindowPositionToConfig(WidgetInstance cfg, Window win, bool fromDrag)
    {
        KeepOnScreen(cfg, win);
        if (fromDrag && snapToGrid && cfg != GridAnchor)
        {
            var (col, row) = GetGridCell(cfg);
            (col, row) = FindNearestFreeGridCell(cfg, col, row);
            var (nx, ny) = GridCellToPixels(col, row);
            win.Left = nx;
            win.Top = ny;
            KeepOnScreen(cfg, win);
        }
        SaveWidgets();
        settingsWindow?.NotifyWidgetsChanged();
    }

    private void ResetAllPositions()
    {
        var work = SystemParameters.WorkArea;
        var anchor = GridAnchor;
        var aSize = anchor.EffectiveSize(uniformScale, globalScale);
        anchor.Left = Math.Round(work.Right - aSize.Width - 24);
        anchor.Top = Math.Round(work.Top + 28);
        ApplyGeometry(anchor, WindowFor(anchor), saveAfter: false);

        var placed = new HashSet<(int, int)>();
        var (aCols, aRows) = anchor.GridSpan;
        for (int c = 0; c < aCols; c++)
            for (int r = 0; r < aRows; r++)
                placed.Add((c, r));

        foreach (var cfg in widgets)
        {
            if (cfg == anchor) continue;
            (int Col, int Row)? chosen = null;
            double bestScore = double.MaxValue;
            for (int c = 0; c >= -6; c--)
                for (int r = 0; r <= 6; r++)
                {
                    if (!FitsAtGridCell(c, r, cfg, placed)) continue;
                    double score = Math.Abs(c) * 10 + r;
                    if (score < bestScore) { bestScore = score; chosen = (c, r); }
                }
            var (fc, fr) = chosen ?? (0, aRows);
            var (cols, rows) = cfg.GridSpan;
            for (int c = fc; c < fc + cols; c++)
                for (int r = fr; r < fr + rows; r++)
                    placed.Add((c, r));
            var (nx, ny) = GridCellToPixels(fc, fr);
            cfg.Left = nx;
            cfg.Top = ny;
            ApplyGeometry(cfg, WindowFor(cfg), saveAfter: false);
        }
        SaveWidgets();
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    private void LoadRange(DateTime from, DateTime to)
    {
        if (!cacheDirty && from >= cacheFrom && to <= cacheTo) return;
        var result = new List<Entry>();
        readErrors.Clear();
        foreach (var source in Visible)
            foreach (var item in store.List(source.Scope).Where(r => r.Pending != "delete"))
            {
                try
                {
                    var stub = item with { Ics = "" };
                    result.AddRange(Events.Expand(item, from, to)
                        .Select(e => e with { File = stub, Source = source, Holiday = e.Holiday || source.IsHoliday }));
                }
                catch (Exception ex)
                {
                    string reason = source.Name + " · " + ex.GetBaseException().Message;
                    readErrors[reason] = readErrors.GetValueOrDefault(reason) + 1;
                }
            }
        entries = result.OrderBy(e => e.Start).ToList();
        cacheFrom = from;
        cacheTo = to;
        cacheDirty = false;
    }

    private void RenderAll()
    {
        var now = DateTime.Now;
        if (followToday) month = now.Date;
        bool hasMonth = widgets.Any(w => w.Variant == Variant.Month);
        var from = hasMonth ? (Dates.GridStart(month) < now.Date ? Dates.GridStart(month) : now.Date) : now.Date;
        var to = hasMonth
            ? (Dates.GridStart(month).AddDays(42) > now.Date.AddDays(32) ? Dates.GridStart(month).AddDays(42) : now.Date.AddDays(32))
            : now.Date.AddDays(32);
        LoadRange(from, to);
        dark = IsDark;

        RenderWidget(Primary, this, now);
        foreach (var cfg in widgets.Skip(1))
        {
            if (extraWindows.TryGetValue(cfg.Id, out var win))
                RenderWidget(cfg, win, now);
        }
        lastPaint = now;
    }

    private void RenderWidget(WidgetInstance cfg, Window target, DateTime now)
    {
        var cardObj = new CalendarCard(
            cfg.Variant,
            month,
            now,
            entries,
            OpenDay,
            e => Edit(e.Start.Date, e),
            MoveMonth,
            () => ShowMenu(cfg, target),
            dark,
            cfg.DetailedLunar,
            travelMode,
            cardOpacity,
            monthDots,
            showLunar);
        renderedCards[cfg.Id] = cardObj;
        var card = cardObj.Root;

        double scale = EffectiveScale(cfg);
        var baseSize = cfg.BaseSize;
        if (target is WidgetWindow ww)
        {
            ww.ApplyContent(card, baseSize, scale);
        }
        else
        {
            card.Width = baseSize.Width;
            card.Height = baseSize.Height;
            card.LayoutTransform = Math.Abs(scale - 1.0) < 0.001 ? Transform.Identity : new ScaleTransform(scale, scale);
            target.Width = Math.Round(baseSize.Width * scale);
            target.Height = Math.Round(baseSize.Height * scale);
            target.Content = card;
        }
    }

    internal WidgetInstance AddWidget(Variant variant)
    {
        var cfg = new WidgetInstance
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Variant = variant,
            Scale = globalScale
        };
        widgets.Add(cfg);
        EnsureExtraWindowsShown();
        SaveWidgets();
        settingsWindow?.NotifyWidgetsChanged();
        return cfg;
    }

    internal void RemoveWidget(string id)
    {
        if (widgets.Count <= 1) return;
        int idx = widgets.FindIndex(w => w.Id == id);
        if (idx < 0) return;

        if (idx == 0)
        {
            var next = widgets[1];
            if (extraWindows.Remove(next.Id, out var promotedWin))
                try { promotedWin.Close(); } catch { }
            renderedCards.Remove(id);
            widgets.RemoveAt(0);
            if (gridAnchorId == id)
            {
                gridAnchorId = "";
                store.Set("gridAnchorId", "");
            }
            RenderAll();
            ApplyGeometry(Primary, this, saveAfter: true);
        }
        else
        {
            renderedCards.Remove(id);
            widgets.RemoveAt(idx);
            if (extraWindows.Remove(id, out var win))
                try { win.Close(); } catch { }
            if (gridAnchorId == id)
            {
                gridAnchorId = "";
                store.Set("gridAnchorId", "");
            }
            SaveWidgets();
        }
        settingsWindow?.NotifyWidgetsChanged();
    }

    internal void UpdateWidget(string id, Action<WidgetInstance> mutate, bool geometryChanged = false)
    {
        var cfg = widgets.FirstOrDefault(w => w.Id == id);
        if (cfg == null) return;
        mutate(cfg);
        cfg.Scale = Math.Clamp(cfg.Scale, 0.60, 1.30);
        var win = WindowFor(cfg);
        RenderAll();
        if (geometryChanged) ApplyGeometry(cfg, win, saveAfter: false);
        else KeepOnScreen(cfg, win);
        SaveWidgets();
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    private void RescaleWithGridPreservation(Action applyScaleChange)
    {
        // Capture current grid cells relative to GridAnchor BEFORE scale changes so all widgets stay tightly aligned on the grid!
        var anchor = GridAnchor;
        var savedCells = snapToGrid
            ? widgets.Where(w => w != anchor).ToDictionary(w => w.Id, GetGridCell)
            : null;

        applyScaleChange();
        RenderAll();
        ApplyGeometry(anchor, WindowFor(anchor), saveAfter: false);

        foreach (var cfg in widgets)
        {
            if (cfg == anchor) continue;
            if (savedCells != null && savedCells.TryGetValue(cfg.Id, out var cell))
            {
                var (nx, ny) = GridCellToPixels(cell.Col, cell.Row);
                cfg.Left = nx;
                cfg.Top = ny;
            }
            ApplyGeometry(cfg, WindowFor(cfg), saveAfter: false);
        }

        SaveWidgets();
        LowerAll();
        settingsWindow?.NotifyWidgetsChanged();
    }

    private void MoveMonth(int delta)
    {
        var target = month.AddMonths(delta);
        if (target.Year is < 1901 or > 2100) return;
        month = target;
        followToday = month.Year == DateTime.Today.Year && month.Month == DateTime.Today.Month;
        RenderAll();
    }

    private void Today()
    {
        month = DateTime.Today;
        followToday = true;
        RenderAll();
        LowerAll();
    }

    private static MenuItem Item(string title, Action action, bool? active = null)
    {
        var m = new MenuItem { Header = title, IsCheckable = active.HasValue, IsChecked = active ?? false };
        m.Click += (_, _) => action();
        return m;
    }

    internal static MenuItem StatusMenuItem(string summary, string detail = "")
    {
        var text = new TextBlock
        {
            Text = summary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
            VerticalAlignment = VerticalAlignment.Center
        };
        var item = new MenuItem { Header = text, IsEnabled = false };
        if (!string.IsNullOrWhiteSpace(detail))
        {
            ToolTipService.SetShowOnDisabled(item, true);
            item.ToolTip = detail;
        }
        return item;
    }

    private void CloseTrayMenuHost()
    {
        if (trayMenuHost == null) return;
        var hostWin = trayMenuHost;
        trayMenuHost = null;
        try { hostWin.Close(); } catch { }
    }

    // Modern WPF rounded dark/light tray context menu (replaces ugly legacy WinForms ContextMenuStrip)
    private void ShowTrayMenu()
    {
        if (isClosing) return;
        CloseTrayMenuHost();

        var hostWin = new Window
        {
            Width = 1,
            Height = 1,
            Left = -10000,
            Top = -10000,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true
        };
        trayMenuHost = hostWin;
        hostWin.Show();
        Desktop.BringToForeground(hostWin);

        var menu = new ContextMenu();
        ThemeResources.Apply(menu, IsDark);

        menu.Items.Add(Item("设置与布局…", OpenSettings));
        var addMenu = new MenuItem { Header = "添加新小组件" };
        foreach (var v in Enum.GetValues<Variant>())
            addMenu.Items.Add(Item(CalendarCard.Names[(int)v], () => AddWidget(v)));
        menu.Items.Add(addMenu);
        if (Writable) menu.Items.Add(Item("新建日程…", () => Edit(DateTime.Today, null)));
        menu.Items.Add(Item("回到今天", Today));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"对齐到网格（以 #{GridAnchorNumber} 为基准）", () =>
        {
            snapToGrid = !snapToGrid;
            store.Set("snapToGrid", snapToGrid ? "1" : "0");
            if (snapToGrid) SnapAllToGrid();
            settingsWindow?.NotifyWidgetsChanged();
        }, snapToGrid));
        menu.Items.Add(Item("全部移回主屏幕", ResetAllPositions));
        if (account != null || subscriptions.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("立即同步", async () => await Sync(forceSubscriptions: true)));
            menu.Items.Add(StatusMenuItem(syncText, syncDetail));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("退出桌面日历", Close));

        menu.Closed += (_, _) =>
        {
            menu.Resources.MergedDictionaries.Clear();
            Dispatcher.BeginInvoke(() =>
            {
                CloseTrayMenuHost();
                ScheduleIdleTrim();
            });
        };
        hostWin.Deactivated += (_, _) => { if (menu.IsOpen) menu.IsOpen = false; };
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ShowMenu(WidgetInstance cfg, Window target)
    {
        if (modalOpen || isClosing) return;
        CloseTrayMenuHost();
        if (ContextMenu is { IsOpen: true } openPrimary) openPrimary.IsOpen = false;
        foreach (var w in extraWindows.Values)
            if (w.ContextMenu is { IsOpen: true } openExtra) openExtra.IsOpen = false;

        bool night = IsDark;
        var menu = new ContextMenu();
        ThemeResources.Apply(menu, night);

        var views = new MenuItem { Header = "切换此组件样式" };
        foreach (var v in Enum.GetValues<Variant>())
            views.Items.Add(Item(CalendarCard.Names[(int)v], () =>
            {
                UpdateWidget(cfg.Id, w => w.Variant = v, geometryChanged: true);
            }, v == cfg.Variant));
        menu.Items.Add(views);

        var addMenu = new MenuItem { Header = "添加新小组件" };
        foreach (var v in Enum.GetValues<Variant>())
            addMenu.Items.Add(Item(CalendarCard.Names[(int)v], () => AddWidget(v)));
        menu.Items.Add(addMenu);

        if (Writable) menu.Items.Add(Item("新建日程…", () => Edit(DateTime.Today, null)));
        menu.Items.Add(Item("回到今天", Today));
        menu.Items.Add(Item("锁定此组件位置", () =>
        {
            UpdateWidget(cfg.Id, w => w.Locked = !w.Locked);
        }, cfg.Locked));

        bool isAnchor = cfg == GridAnchor;
        menu.Items.Add(Item(
            isAnchor ? "当前为网格基准" : $"设为网格基准（当前 #{GridAnchorNumber}）",
            () => SetGridAnchor(cfg.Id),
            isAnchor));

        menu.Items.Add(new Separator());

        var sources = new MenuItem { Header = "显示日历" };
        foreach (var source in Sources)
        {
            string suffix = source.IsSubscription ? "（订阅）" : source.Writable ? "" : "（只读）";
            var entry = Item(source.Name + suffix, () => ToggleSource(source), !hidden.Contains(source.Scope));
            entry.Header = Dialogs.SourceLabel(source.Name + suffix, source.Accent, night, maxTextWidth: 200);
            sources.Items.Add(entry);
        }
        menu.Items.Add(sources);

        if (account != null || subscriptions.Count > 0)
        {
            menu.Items.Add(Item("立即同步", async () => await Sync(forceSubscriptions: true)));
            menu.Items.Add(StatusMenuItem(syncText, syncDetail));
        }

        menu.Items.Add(Item("设置与布局…", OpenSettings));

        if (widgets.Count > 1)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("移除此小组件", () => RemoveWidget(cfg.Id)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("退出桌面日历", Close));

        target.ContextMenu = menu;
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;

        EventHandler? onDeactivated = null;
        onDeactivated = (_, _) => { if (menu.IsOpen) menu.IsOpen = false; };
        target.Deactivated += onDeactivated;
        menu.Closed += (_, _) =>
        {
            target.Deactivated -= onDeactivated;
            if (target.ContextMenu == menu) target.ContextMenu = null;
            menu.PlacementTarget = null;
            menu.Resources.MergedDictionaries.Clear();
            Desktop.Lower(target);
            ScheduleIdleTrim();
        };

        target.Activate();
        Desktop.BringToForeground(target);
        menu.IsOpen = true;
    }

    private void OpenSettings()
    {
        if (isClosing) return;
        if (settingsWindow != null)
        {
            if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
            settingsWindow.Activate();
            Desktop.BringToForeground(settingsWindow);
            return;
        }

        var host = new SettingsHost
        {
            GetWidgets = () => widgets.ToList(),
            AddWidget = AddWidget,
            RemoveWidget = RemoveWidget,
            UpdateWidget = UpdateWidget,
            GetUniformScale = () => uniformScale,
            SetUniformScale = on =>
            {
                RescaleWithGridPreservation(() =>
                {
                    uniformScale = on;
                    store.Set("uniformScale", on ? "1" : "0");
                    if (on) foreach (var w in widgets) w.Scale = globalScale;
                });
            },
            GetGlobalScale = () => globalScale,
            SetGlobalScale = s =>
            {
                RescaleWithGridPreservation(() =>
                {
                    globalScale = Math.Clamp(s, 0.60, 1.30);
                    store.Set("globalScale", globalScale.ToString("R", CultureInfo.InvariantCulture));
                    if (uniformScale) foreach (var w in widgets) w.Scale = globalScale;
                });
            },
            GetSnapToGrid = () => snapToGrid,
            SetSnapToGrid = on =>
            {
                snapToGrid = on;
                store.Set("snapToGrid", on ? "1" : "0");
                if (on) SnapAllToGrid();
                else settingsWindow?.NotifyWidgetsChanged();
            },
            GetGridCell = GetGridCell,
            GetGridAnchorId = () => GridAnchor.Id,
            SetGridAnchorId = SetGridAnchor,
            GetGridStepPixels = GridStepPixels,
            GetGridGapPixels = GridGapPixels,
            SnapWidgetToGrid = id => SnapWidgetToGrid(id, avoidOverlap: true),
            SnapAllToGrid = SnapAllToGrid,
            NudgeWidgetOnGrid = NudgeWidgetOnGrid,
            GetTheme = () => themePreference,
            SetTheme = t =>
            {
                themePreference = t;
                store.Set("theme", t.ToString());
                RenderAll();
            },
            GetTravelMode = () => travelMode,
            SetTravelMode = m =>
            {
                travelMode = m;
                store.Set("travelMode", m.ToString());
                RenderAll();
            },
            GetMonthDots = () => monthDots,
            SetMonthDots = on =>
            {
                monthDots = on;
                store.Set("monthDots", on ? "1" : "0");
                RenderAll();
            },
            GetShowLunar = () => showLunar,
            SetShowLunar = on =>
            {
                showLunar = on;
                store.Set("showLunar", on ? "1" : "0");
                RenderAll();
            },
            GetOpacity = () => cardOpacity,
            SetOpacity = val =>
            {
                cardOpacity = Math.Clamp(val, 0.75, 1.0);
                store.Set("opacity", cardOpacity.ToString("R", CultureInfo.InvariantCulture));
                RenderAll();
            },
            GetAccount = () => account,
            GetSyncText = () => syncText,
            GetSyncDetail = () => syncDetail,
            GetReadErrors = () => readErrors,
            GetSources = () => Sources.Select(s => (s, !hidden.Contains(s.Scope))),
            SetSourceVisible = (s, visible) =>
            {
                if (visible) hidden.Remove(s.Scope);
                else hidden.Add(s.Scope);
                SaveFilter();
            },
            ConnectAccount = ownerWin => ConnectFrom(ownerWin),
            DisconnectAccount = Disconnect,
            SyncNow = () => Sync(forceSubscriptions: true),
            GetSubscriptions = () => subscriptions.ToList(),
            AddSubscription = ownerWin => AddSubscriptionFrom(ownerWin),
            QuickAddPreset = (ownerWin, preset) => QuickAddPresetAsync(ownerWin, preset),
            RemoveSubscription = RemoveSubscription,
            RefreshSubscriptions = onlyId => RefreshSubscriptionsAsync(onlyId),
            ResetAllPositions = ResetAllPositions,
            GoToday = Today,
            GetDataFolder = () => store.FolderPath,
            ChangeDataFolder = (ownerWin, targetFolder) => ChangeDataFolderAsync(ownerWin, targetFolder)
        };

        settingsWindow = new SettingsWindow(null, host);
        var swRef = settingsWindow;
        settingsWindow.Closed += (_, _) =>
        {
            swRef.Resources.MergedDictionaries.Clear();
            settingsWindow = null;
            LowerAll();
            ScheduleIdleTrim();
        };
        settingsWindow.Show();
        settingsWindow.Activate();
        Desktop.BringToForeground(settingsWindow);
    }

    private async Task<bool> ChangeDataFolderAsync(Window ownerWindow, string targetFolder)
    {
        if (string.IsNullOrWhiteSpace(targetFolder)) return false;
        string normalizedTarget;
        try { normalizedTarget = StorageLocation.Normalize(targetFolder); }
        catch (Exception ex)
        {
            Dialogs.Alert(ownerWindow, "无效目录", ex.Message, IsDark);
            return false;
        }
        string current = StorageLocation.Normalize(store.FolderPath);
        if (string.Equals(normalizedTarget, current, StringComparison.OrdinalIgnoreCase))
            return false;

        bool useExistingTarget = false;
        string candidateDb = Path.Combine(normalizedTarget, "calendar.db");
        if (File.Exists(candidateDb))
        {
            int choice = Dialogs.Choice(
                ownerWindow,
                "目标位置已有缓存",
                $"所选目录中已存在日历缓存文件：\n{candidateDb}\n\n请选择处理方式（选择「使用目标已有数据」时，原目录中的旧缓存文件将保留在原处不被删除）：",
                "使用目标已有数据",
                "用当前数据覆盖",
                IsDark);
            if (choice == 0) return false;
            useExistingTarget = choice == 1;
        }

        activeSync?.Cancel();
        await syncLock.WaitAsync(closing.Token);
        try
        {
            store.MigrateToFolder(normalizedTarget, useExistingTarget);
            StorageLocation.SetFolder(normalizedTarget);

            if (useExistingTarget)
            {
                // Reload preferences, widgets, account, and calendar filters from the adopted database.
                LoadPreferencesAndStateFromStore(applyLegacySourceMigration: false);
                EnsureExtraWindowsShown();
                foreach (var w in widgets) ApplyGeometry(w, WindowFor(w), saveAfter: false);
            }

            cacheDirty = true;
            RenderAll();
            LowerAll();
        }
        catch (Exception ex)
        {
            Dialogs.Alert(ownerWindow, "更改缓存位置失败", ex.Message, IsDark);
            return false;
        }
        finally
        {
            syncLock.Release();
        }

        Dialogs.Alert(ownerWindow, "缓存位置已更改", $"本地缓存已成功切换到：\n{store.FolderPath}", IsDark);
        if (account != null || subscriptions.Count > 0) _ = Sync();
        return true;
    }

    private void SaveFilter()
    {
        store.Set("hiddenCalendars", JsonSerializer.Serialize(hidden));
        cacheDirty = true;
        RenderAll();
    }

    private void ToggleSource(CalendarSource source)
    {
        if (!hidden.Remove(source.Scope)) hidden.Add(source.Scope);
        SaveFilter();
    }

    private bool HasPendingOutside(Account? next)
    {
        if (account == null) return false;
        var kept = next?.Calendars.Select(next.ScopeFor).ToHashSet() ?? new HashSet<string>();
        return account.Calendars.Select(account.ScopeFor).Any(scope =>
            !kept.Contains(scope) && store.ListPending(scope).Count > 0);
    }

    private async Task ApplyAccountTransitionAsync(List<string> removedScopes, bool triggerSync)
    {
        if (isClosing) return;
        activeSync?.Cancel();
        try
        {
            await syncLock.WaitAsync(closing.Token);
            try
            {
                if (removedScopes.Count > 0)
                {
                    foreach (var scope in removedScopes)
                    {
                        store.RemoveScope(scope);
                        store.RemoveSetting("token:" + scope);
                        hidden.Remove(scope);
                    }
                    store.Set("hiddenCalendars", JsonSerializer.Serialize(hidden));
                    cacheDirty = true;
                    RenderAll();
                }
            }
            finally { syncLock.Release(); }

            if (triggerSync && !isClosing) await Sync();
        }
        catch (OperationCanceledException) when (isClosing) { }
    }

    private bool ConnectFrom(Window ownerWindow)
    {
        var newAccount = Dialogs.Connect(ownerWindow, account, IsDark);
        if (newAccount == null) return false;
        if (HasPendingOutside(newAccount))
        {
            Dialogs.Alert(ownerWindow, "iCloud 日历", "当前日历有待上传的更改，请先同步后再切换账户或日历。", IsDark);
            return false;
        }
        var oldScopes = account?.Calendars.Select(account.ScopeFor).ToList() ?? [];
        var keptScopes = newAccount.Calendars.Select(newAccount.ScopeFor).ToHashSet();
        var removedScopes = oldScopes.Where(s => !keptScopes.Contains(s)).ToList();

        activeSync?.Cancel();
        if (account == null && !store.HasResources(CalendarStore.Local)) hidden.Add(CalendarStore.Local);
        account = newAccount;
        store.Set("account", JsonSerializer.Serialize(account));
        foreach (var c in account.Calendars) hidden.Remove(account.ScopeFor(c));
        SaveFilter();
        syncText = "等待同步";
        syncDetail = "";
        lastAttempt = DateTime.MinValue;
        nextMetadataRefresh = DateTime.UtcNow.AddHours(1);
        _ = ApplyAccountTransitionAsync(removedScopes, triggerSync: true);
        return true;
    }

    private void Disconnect()
    {
        if (account == null) return;
        if (HasPendingOutside(null))
        {
            Dialogs.Alert(settingsWindow ?? (Window)this, "iCloud 日历", "还有待上传的更改，请在同步完成后断开连接。", IsDark);
            return;
        }
        var removedScopes = account.Calendars.Select(account.ScopeFor).ToList();
        activeSync?.Cancel();
        account = null;
        syncText = "等待同步";
        syncDetail = "";
        store.Set("account", "");
        hidden.Remove(CalendarStore.Local);
        SaveFilter();
        _ = ApplyAccountTransitionAsync(removedScopes, triggerSync: false);
    }

    private void OpenDay(DateTime date)
    {
        if (modalOpen) return;
        modalOpen = true;
        Entry? selected = null;
        bool edit = false;
        try
        {
            Dialogs.Day(
                this,
                date,
                entries.Where(e => e.On(date)).OrderByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList(),
                Writable,
                e => { edit = true; selected = e; },
                IsDark,
                showLunar);
        }
        finally
        {
            modalOpen = false;
            LowerAll();
            if (!edit) ScheduleIdleTrim();
        }
        if (edit) Edit(date, selected);
    }

    private async void Edit(DateTime day, Entry? ev)
    {
        if (modalOpen) return;
        modalOpen = true;
        try
        {
            var destinations = Visible.Where(s => s.Writable).ToList();
            var change = Dialogs.Event(this, day, ev, destinations, IsDark, showLunar);
            if (change == null) return;
            var source = ev?.Source ?? change.Destination!;
            if (!source.Writable) return;
            await syncLock.WaitAsync(closing.Token);
            try
            {
                Resource? existing = null;
                if (ev != null)
                {
                    var current = store.Find(source.Scope, ev.File.Href);
                    if (current == null || current.Etag != ev.File.Etag || current.Pending != ev.File.Pending)
                    {
                        Dialogs.Alert(this, "日程已更新", "此日程已更新，请重新打开后再编辑。", IsDark);
                        return;
                    }
                    existing = current;
                }
                if (change.Delete)
                {
                    if (source.Remote != null && (existing!.Etag != "" || existing.Pending == "creating"))
                        store.Save(source.Scope, existing with { Pending = "delete" });
                    else
                        store.Remove(source.Scope, existing!.Href);
                }
                else
                {
                    var href = existing?.Href ?? (source.Remote?.Url ?? "") + Guid.NewGuid().ToString("N") + ".ics";
                    var ics = Events.Write(existing, change.Title, change.Start, change.End, change.AllDay, change.Location, change.Description);
                    string pending = source.Remote != null ? (existing?.Pending == "creating" ? "creating" : "put") : "";
                    store.Save(source.Scope, new(href, ics, existing?.Etag ?? "", pending));
                }
                cacheDirty = true;
                RenderAll();
            }
            finally { syncLock.Release(); }
        }
        catch (OperationCanceledException) when (isClosing) { }
        catch (Exception ex) { if (!isClosing) Dialogs.Alert(this, "保存失败", ex.Message, IsDark); }
        finally
        {
            modalOpen = false;
            LowerAll();
            ScheduleIdleTrim();
        }
        await Sync();
    }

    private void LoadSubscriptions()
    {
        subscriptions.Clear();
        string raw = store.Get("subscriptions");
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            var parsed = JsonSerializer.Deserialize<List<CalendarSubscription>>(raw);
            if (parsed == null) return;
            foreach (var sub in parsed)
            {
                if (string.IsNullOrWhiteSpace(sub.Id) || string.IsNullOrWhiteSpace(sub.Url)) continue;
                subscriptions.Add(sub with
                {
                    Name = string.IsNullOrWhiteSpace(sub.Name) ? "订阅日历" : sub.Name,
                    Color = SubscriptionClient.NormalizeColor(sub.Color, sub.Url),
                    RefreshMinutes = Math.Clamp(sub.RefreshMinutes <= 0 ? 360 : sub.RefreshMinutes, 30, 10080)
                });
            }
        }
        catch { }
    }

    private void SaveSubscriptions() => store.Set("subscriptions", JsonSerializer.Serialize(subscriptions));

    private bool AddSubscriptionFrom(Window ownerWindow)
    {
        var choice = Dialogs.AddSubscription(ownerWindow, subscriptions.Select(s => s.Url).ToList(), IsDark);
        if (choice == null) return false;
        ApplyAddedSubscription(choice.Subscription, choice.Ics);
        return true;
    }

    private async Task<bool> QuickAddPresetAsync(Window ownerWindow, SubscriptionPreset preset)
    {
        string url = SubscriptionClient.NormalizeUrl(preset.Url);
        if (subscriptions.Any(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase)))
            return false;
        try
        {
            var fetched = await SubscriptionClient.FetchAsync(url, ct: closing.Token);
            if (isClosing) return false;
            var sub = new CalendarSubscription(
                Id: SubscriptionClient.MakeId(url),
                Name: string.IsNullOrWhiteSpace(preset.Name) ? fetched.DetectedName : preset.Name,
                Url: url,
                Color: preset.Color,
                IsHoliday: preset.IsHoliday,
                RefreshMinutes: 360,
                Etag: fetched.Etag,
                LastModified: fetched.LastModified,
                LastSyncedUtc: DateTime.UtcNow,
                EventCount: fetched.EventCount,
                LastError: "");
            ApplyAddedSubscription(sub, fetched.Ics);
            return true;
        }
        catch (OperationCanceledException) when (isClosing) { return false; }
        catch (Exception ex)
        {
            if (!isClosing)
                Dialogs.Alert(ownerWindow, "订阅失败", $"无法获取「{preset.Name}」日历：\n{ex.Message}", IsDark);
            return false;
        }
    }

    private void ApplyAddedSubscription(CalendarSubscription sub, string ics)
    {
        subscriptions.RemoveAll(s => s.Id == sub.Id || string.Equals(s.Url, sub.Url, StringComparison.OrdinalIgnoreCase));
        subscriptions.Add(sub);
        store.Save(sub.Scope, new("feed.ics", ics, sub.Etag, ""));
        hidden.Remove(sub.Scope);
        SaveSubscriptions();
        SaveFilter();
        if (account == null)
        {
            syncText = "上次同步 " + DateTime.Now.ToString("HH:mm");
            syncDetail = "";
        }
    }

    private void RemoveSubscription(string id)
    {
        int idx = subscriptions.FindIndex(s => s.Id == id);
        if (idx < 0) return;
        var sub = subscriptions[idx];
        subscriptions.RemoveAt(idx);
        store.RemoveScope(sub.Scope);
        hidden.Remove(sub.Scope);
        SaveSubscriptions();
        SaveFilter();
    }

    private async Task RefreshSubscriptionsAsync(string? onlyId)
    {
        if (isClosing || subscriptions.Count == 0) return;
        await syncLock.WaitAsync(closing.Token);
        var revision = store.Revision;
        try
        {
            var failures = await SyncSubscriptionsCoreAsync(force: true, onlyId: onlyId, closing.Token);
            if (account == null)
            {
                if (failures.Count == 0) { syncText = "上次同步 " + DateTime.Now.ToString("HH:mm"); syncDetail = ""; }
                else (syncText, syncDetail) = FormatSyncFailure(failures);
            }
        }
        catch (OperationCanceledException) when (isClosing) { }
        finally
        {
            syncLock.Release();
            if (!isClosing && (cacheDirty || revision != store.Revision))
            {
                cacheDirty = true;
                RenderAll();
                ScheduleIdleTrim();
            }
        }
    }

    private async Task<List<(string Target, Exception Error)>> SyncSubscriptionsCoreAsync(bool force, string? onlyId, CancellationToken ct)
    {
        var failures = new List<(string Target, Exception Error)>();
        bool metaChanged = false;
        var snapshot = subscriptions.ToList();
        foreach (var sub in snapshot)
        {
            if (onlyId != null && sub.Id != onlyId) continue;
            ct.ThrowIfCancellationRequested();

            bool hasCachedData = store.HasResources(sub.Scope);
            bool isDue = force || !hasCachedData || sub.LastSyncedUtc == null
                || DateTime.UtcNow - sub.LastSyncedUtc.Value >= TimeSpan.FromMinutes(sub.RefreshMinutes);
            if (!isDue) continue;

            try
            {
                var fetched = await SubscriptionClient.FetchAsync(
                    sub.Url,
                    hasCachedData ? sub.Etag : null,
                    hasCachedData ? sub.LastModified : null,
                    ct);
                ct.ThrowIfCancellationRequested();

                int idx = subscriptions.FindIndex(s => s.Id == sub.Id);
                if (idx < 0) continue;

                CalendarSubscription updated;
                if (fetched.NotModified)
                {
                    updated = subscriptions[idx] with
                    {
                        Etag = string.IsNullOrWhiteSpace(fetched.Etag) ? subscriptions[idx].Etag : fetched.Etag,
                        LastModified = string.IsNullOrWhiteSpace(fetched.LastModified) ? subscriptions[idx].LastModified : fetched.LastModified,
                        LastSyncedUtc = DateTime.UtcNow,
                        LastError = ""
                    };
                }
                else
                {
                    store.Save(sub.Scope, new("feed.ics", fetched.Ics, fetched.Etag, ""));
                    updated = subscriptions[idx] with
                    {
                        Etag = fetched.Etag,
                        LastModified = fetched.LastModified,
                        LastSyncedUtc = DateTime.UtcNow,
                        EventCount = fetched.EventCount,
                        LastError = ""
                    };
                    cacheDirty = true;
                }

                subscriptions[idx] = updated;
                metaChanged = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                int idx = subscriptions.FindIndex(s => s.Id == sub.Id);
                if (idx >= 0)
                {
                    failures.Add((sub.Name, ex));
                    subscriptions[idx] = subscriptions[idx] with { LastError = SummarizeSyncError(ex) };
                    metaChanged = true;
                }
            }
        }

        if (metaChanged) SaveSubscriptions();
        return failures;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (isClosing || e.Reason is not (SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon)) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (isClosing) return;
            LowerAll();
            if ((account != null || subscriptions.Count > 0) && (syncText.StartsWith("同步失败") || DateTime.Now - lastAttempt >= TimeSpan.FromSeconds(10)))
                TriggerDelayedRecoverySync();
        });
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (isClosing || !e.IsAvailable) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (isClosing || (account == null && subscriptions.Count == 0)) return;
            if (syncText.StartsWith("同步失败") || syncText == "等待同步")
                TriggerDelayedRecoverySync();
        });
    }

    private void TriggerDelayedRecoverySync()
    {
        if (Interlocked.CompareExchange(ref recoveryScheduled, 1, 0) != 0) return;
        _ = RunRecoverySyncAsync();
    }

    private async Task RunRecoverySyncAsync()
    {
        try
        {
            await Task.Delay(1500, closing.Token);
            if (!isClosing && (account != null || subscriptions.Count > 0)) await Sync();
        }
        catch (OperationCanceledException) { }
        finally
        {
            Interlocked.Exchange(ref recoveryScheduled, 0);
        }
    }

    internal static string SummarizeSyncError(Exception ex)
    {
        if (ex is TaskCanceledException or TimeoutException) return "连接超时";
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode == HttpStatusCode.Unauthorized) return "账户验证失败（401）";
            if (hre.StatusCode == HttpStatusCode.Forbidden) return "无访问权限（403）";
            if (hre.StatusCode is { } code) return $"服务器错误（{(int)code}）";
            if (hre.HttpRequestError is HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
                or HttpRequestError.ProxyTunnelError)
                return "网络暂不可用";
        }
        if (ex.GetBaseException() is SocketException) return "网络暂不可用";

        string raw = NormalizeSingleLine(ex.Message);
        if (string.IsNullOrEmpty(raw)) return "未知错误";
        return raw.Length > 20 ? raw[..20] + "…" : raw;
    }

    internal static (string Summary, string Detail) FormatSyncFailure(IReadOnlyList<(string Target, Exception Error)> failures)
    {
        if (failures.Count == 0) return ("同步失败", "");

        var reasons = failures.Select(f => SummarizeSyncError(f.Error)).Distinct().ToList();
        string summary = reasons.Count == 1
            ? $"同步失败 · {reasons[0]}"
            : $"同步失败 · {reasons[0]} 等 {reasons.Count} 项";
        if (summary.Length > 28) summary = summary[..27] + "…";

        var lines = failures
            .Select(f => $"{f.Target}：{NormalizeSingleLine(f.Error.Message)}")
            .Distinct()
            .ToList();
        string detail = reasons.Count == 1 && failures.Count > 1
            ? $"{reasons[0]}（共 {failures.Count} 项失败）\n" + string.Join("\n", lines.Take(6))
            : string.Join("\n", lines.Take(6));
        if (lines.Count > 6) detail += $"\n…另有 {lines.Count - 6} 项";
        return (summary, detail);
    }

    private static string NormalizeSingleLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private async Task Sync(bool forceSubscriptions = false)
    {
        var active = account;
        bool hasSubs = subscriptions.Count > 0;
        if ((active == null && !hasSubs) || isClosing || !await syncLock.WaitAsync(0)) return;
        lastAttempt = DateTime.Now;
        var revision = store.Revision;
        if (active != null || forceSubscriptions) syncText = "正在同步…";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        activeSync = request;
        try
        {
            var failures = new List<(string Target, Exception Error)>();
            if (active != null)
            {
                using var cloud = new ICloud(active.Email, active.Password());
                if (DateTime.UtcNow >= nextMetadataRefresh)
                {
                    try
                    {
                        var discovered = await cloud.Discover(request.Token);
                        request.Token.ThrowIfCancellationRequested();
                        nextMetadataRefresh = DateTime.UtcNow.AddHours(1);
                        var refreshed = active.Calendars.Select(old => discovered.FirstOrDefault(c => c.Url == old.Url) ?? old).ToList();
                        if (account == active && !refreshed.SequenceEqual(active.Calendars))
                        {
                            active = active with { Calendars = refreshed };
                            account = active;
                            store.Set("account", JsonSerializer.Serialize(active));
                            cacheDirty = true;
                        }
                    }
                    catch (Exception ex) when (!request.IsCancellationRequested)
                    {
                        failures.Add(("日历名称与颜色", ex));
                    }
                }
                foreach (var calendar in active.Calendars)
                {
                    request.Token.ThrowIfCancellationRequested();
                    try { await cloud.Sync(store, active, calendar, request.Token); }
                    catch (Exception ex) when (!request.IsCancellationRequested) { failures.Add((calendar.Name, ex)); }
                }
            }

            if (subscriptions.Count > 0)
            {
                var subFailures = await SyncSubscriptionsCoreAsync(forceSubscriptions, null, request.Token);
                failures.AddRange(subFailures);
            }

            if (active == account)
            {
                if (failures.Count == 0)
                {
                    if (active != null || forceSubscriptions || syncText == "等待同步" || syncText.StartsWith("同步失败"))
                    {
                        syncText = "上次同步 " + DateTime.Now.ToString("HH:mm");
                        syncDetail = "";
                    }
                }
                else
                {
                    (syncText, syncDetail) = FormatSyncFailure(failures);
                }
            }
        }
        catch (Exception ex)
        {
            if (active == account) (syncText, syncDetail) = FormatSyncFailure([(active != null ? "iCloud 账户" : "日历订阅", ex)]);
        }
        finally
        {
            activeSync = null;
            syncLock.Release();
            if (!isClosing && (cacheDirty || revision != store.Revision))
            {
                cacheDirty = true;
                RenderAll();
                ScheduleIdleTrim();
            }
        }
    }
}
