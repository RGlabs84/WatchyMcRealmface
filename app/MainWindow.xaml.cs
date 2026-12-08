using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace WatchyMcRealmface;

public partial class MainWindow : Window
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "WatchyMcRealmface";

    Settings _set;
    readonly bool _demo;
    readonly List<(string name, HallCard card)> _cards = new();
    Feed? _feed;
    DispatcherTimer? _demoTimer;
    WF.NotifyIcon? _tray;
    SD.Icon? _trayIcon;
    string _trayLook = "";
    DateTime? _lastWord;
    bool _leaving, _settled;
    readonly Herald _herald = new();
    internal const string ShowSignal = "WatchyMcRealmface.show";

    internal MainWindow(Settings settings, bool demo, bool quiet)
    {
        _set = settings;
        _demo = demo;
        InitializeComponent();
        TitleText.Text = "Watchy McRealmface";   // mixed case on purpose: capitals would lose the "Mc"
        if (quiet) return;   // the snapshot: no tray, no feed, never shown

        Topmost = _set.Topmost;
        Header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { DragMove(); KeepPlace(); } };
        HideButton.MouseLeftButtonDown += (_, e) => e.Handled = true;   // not a drag
        HideButton.MouseLeftButtonUp += (_, e) => { Hide(); e.Handled = true; };
        HideButton.MouseEnter += (_, _) => HideCross.Stroke = Ink.Bone;
        HideButton.MouseLeave += (_, _) => HideCross.Stroke = Ink.Mist;
        ContextMenu = BuildMenu();
        SourceInitialized += (_, _) => { RoundCorners(); Place(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) LetGo(); };
        Closing += OnClosing;
        SetupTray();
        KeepAutostartTrue();
        StartFeed();   // at once, not when first shown: started in the tray it may never be shown
    }

    // A second copy (the desktop icon clicked while this one runs) sets the signal; this one comes forward.
    internal void ListenForShow(EventWaitHandle signal)
    {
        var t = new Thread(() =>
        {
            try { while (signal.WaitOne()) Dispatcher.BeginInvoke(() => { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }); }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true, Name = "show-signal" };
        t.Start();
    }

    // ---- the word from the server ---------------------------------------------------------------------------------

    void StartFeed()
    {
        if (_demo)
        {
            ShowWord(Demo());
            _demoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _demoTimer.Tick += (_, _) => ShowWord(Demo());
            _demoTimer.Start();
            return;
        }
        _feed = new Feed(_set.Host, _set.BeatSec);
        _feed.Word += line => Dispatcher.BeginInvoke(() => ShowWord(line));
        _feed.Lost += why => Dispatcher.BeginInvoke(() => ShowLost(why));
        _feed.Start();
    }

    void Reconnect()
    {
        _feed?.Stop();
        _feed = null;
        var fresh = Settings.Load();   // picks up an edited host or beat
        _set.Host = fresh.Host;
        _set.BeatSec = fresh.BeatSec;
        Word.Text = "Listening...";
        if (!_demo) StartFeed();
    }

    void ShowWord(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); } catch (JsonException) { return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            var servers = new List<Server>();
            if (root.TryGetProperty("servers", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var e in list.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object && servers.Count < MaxHalls) servers.Add(ReadServer(e));
            root.TryGetProperty("limits", out var lim);
            double? upMax = Num(lim, "upH"), memMax = Num(lim, "memGB"), idle = Num(lim, "idleMin");

            if (!_cards.Select(c => c.name).SequenceEqual(servers.Select(s => s.Name)))
            {   // the list of halls changed (or this is the first word): build the cards, keeping which were open
                var open = _cards.Where(c => c.card.Open).Select(c => c.name).ToHashSet();
                _cards.Clear();
                Halls.Children.Clear();
                foreach (var s in servers)
                {
                    var card = new HallCard(s.Name, open.Contains(s.Name));
                    _cards.Add((s.Name, card));
                    Halls.Children.Add(card);
                }
            }
            for (int i = 0; i < servers.Count; i++) _cards[i].card.Update(servers[i], upMax, memMax);
            foreach (var note in _herald.Look(servers)) Announce(note);

            _lastWord = DateTime.TryParse(Str(root, "at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at.ToLocalTime() : DateTime.Now;
            Halls.Opacity = 1;
            Ember.Fill = Ink.Ember;
            Word.Foreground = Ink.Mist;
            Word.Text = "Last word " + _lastWord.Value.ToString("T");
            Pulse();
            if (!_settled)
            {
                _settled = true;
                var soon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                soon.Tick += (_, _) => { soon.Stop(); LetGo(); };
                soon.Start();
            }

            string err = Cut(Str(root, "error"), 60);
            Rule.Text = upMax != null
                ? $"A hall is restarted once it has stood {upMax:0.##} h (or holds {memMax:0.##} GB) and lain empty {idle:0.##} min."
                : "";
            double? age = Num(root, "watcherAgeSec");
            bool late = age == null || age > 180;
            Seer.Foreground = late || err.Length > 0 ? Ink.Ember : Ink.Mist;
            Seer.Text = err.Length > 0 ? $"The watch could not read the halls ({err})."
                : age == null ? "The restart watcher has left no word."
                : late ? $"The restart watcher has been silent {age / 60:0} min."
                : "Restart watcher awake.";

            int standing = servers.Count(s => s.State == "active"), folk = servers.Sum(s => s.Players ?? 0);
            Title = $"{standing}/{servers.Count} standing · Watchy McRealmface";
            var worst = servers.Select(s => Ink.Read(s).mood).DefaultIfEmpty(Mood.Dim)
                .Aggregate(Mood.Ok, (a, m) => m == Mood.Bad || a == Mood.Bad ? Mood.Bad : m == Mood.Warn || a == Mood.Warn ? Mood.Warn : Mood.Ok);
            SetTray(worst == Mood.Bad ? "blood" : worst == Mood.Warn ? "ember" : "gold",
                $"Watchy McRealmface: {standing}/{servers.Count} standing, {folk} in the halls");
        }
    }

    void Announce(Herald.Note note)
    {
        // test hook: with WATCHY_NOTELOG set to a file path, every note is also written there (setting or not)
        string? log = Environment.GetEnvironmentVariable("WATCHY_NOTELOG");
        if (!string.IsNullOrEmpty(log))
            try { System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {(_set.Notify ? "shown" : "muted")} | {note.Title} | {note.Text}" + Environment.NewLine); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { }
        if (!_set.Notify || _tray == null) return;
        string title = note.Title.Length > 63 ? note.Title[..63] : note.Title;
        string text = note.Text.Length > 250 ? note.Text[..250] : note.Text;
        // a tray balloon: on Windows 10 and 11 it shows as a normal notification, and stays in the notification centre
        _tray.ShowBalloonTip(10000, title, text, note.Bad ? WF.ToolTipIcon.Warning : WF.ToolTipIcon.Info);
    }

    void ShowLost(string why)
    {
        Halls.Opacity = .45;
        Ember.Fill = Ink.Ash;
        Word.Foreground = Ink.Ember;
        Word.Text = _lastWord != null ? "No word since " + _lastWord.Value.ToString("T") : "No word from the hall";
        Seer.Foreground = Ink.Ember;
        Seer.Text = why + " (trying again)";
        Title = "No word · Watchy McRealmface";
        SetTray("ash", "Watchy McRealmface: no word from the hall");
    }

    void Pulse()
    {
        var time = TimeSpan.FromSeconds(1.1);
        var grow = new DoubleAnimation(1, 2.6, time) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        Ring.BeginAnimation(OpacityProperty, new DoubleAnimation(.7, 0, time));
    }

    // What the server sends is shown, never run: it only ever becomes plain text in a TextBlock. It is still cut to
    // sane sizes, so a server gone wrong cannot fill the screen or the memory.
    const int MaxHalls = 12, MaxWho = 100;
    static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    static string Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static double? Num(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static Server ReadServer(JsonElement e)
    {
        List<Player>? who = null;
        if (e.TryGetProperty("who", out var w) && w.ValueKind == JsonValueKind.Array)
        {
            who = new List<Player>();
            foreach (var p in w.EnumerateArray())
                if (who.Count < MaxWho) who.Add(new Player(Cut(Str(p, "name"), 40), Cut(Str(p, "platform"), 12)));
        }
        return new Server(Cut(Str(e, "name"), 40), Cut(Str(e, "state"), 20), Cut(Str(e, "verdict"), 300), Num(e, "upH"), Num(e, "memGB"),
            Num(e, "players") is double n ? (int)Math.Clamp(n, 0, 9999) : null, who);
    }

    static string Demo()
    {
        double t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        double up = 7.2 + t % 600 / 600;
        int quiet = (int)(t / 20) % 30;
        return JsonSerializer.Serialize(new
        {
            at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), beatSec = 5, watcherAgeSec = (int)(t % 60),
            limits = new { upH = 12, memGB = 12, idleMin = 30 },
            servers = new object[]
            {
                new { name = "New Dawn", state = "active", verdict = "not due", upH = up, memGB = 6.4, players = 2,
                      who = new[] { new { name = "Thorium", platform = "PC" }, new { name = "Ragnhild", platform = "Xbox" } } },
                new { name = "Scoop of Vanilla", state = "active", verdict = $"due (up 12.6 h), empty for {quiet} of 30 min",
                      upH = 12.6, memGB = 1.4, players = 0, who = Array.Empty<object>() },
                BloodFuryDemo(t),
            },
        });
    }

    // Blood Fury's demo life, 90 seconds round: counting down, stopping, starting, a fresh run.
    static object BloodFuryDemo(double t)
    {
        double c = t % 90;
        if (c < 30) return new { name = "Blood Fury", state = "active", verdict = $"due (up 12.4 h), empty for {26 + (int)(c / 10)} of 30 min", upH = 12.4, memGB = 4.1, players = 0, who = Array.Empty<object>() };
        if (c < 40) return new { name = "Blood Fury", state = "deactivating", verdict = "due (up 12.5 h), empty for 30 of 30 min" };
        if (c < 45) return new { name = "Blood Fury", state = "activating", verdict = "" };
        return new { name = "Blood Fury", state = "active", verdict = "not due: up 0.0 h of 12 h, using 1.2 GB of 12 GB", upH = (c - 45) / 3600, memGB = 1.2, players = 0, who = Array.Empty<object>() };
    }

    // ---- the window ----------------------------------------------------------------------------------------------

    // System32 only: a dwmapi.dll dropped beside this exe must never be loaded in its place
    [DllImport("dwmapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool DestroyIcon(IntPtr handle);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    // Hands back the memory that was only needed to start up (Windows pages back in the little that is used again).
    // Done once, a few seconds after the first word, and each time the widget is hidden.
    static void LetGo()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        try { using var me = Process.GetCurrentProcess(); SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1)); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }

    void RoundCorners()
    {
        int round = 2;   // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2 (Windows 11; older Windows ignores it)
        try { DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int)); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    void Place()
    {
        var area = SystemParameters.WorkArea;
        double left = _set.Left ?? area.Right - Width - 16, top = _set.Top ?? area.Top + 16;
        bool seen = left + 60 > SystemParameters.VirtualScreenLeft && top + 20 > SystemParameters.VirtualScreenTop
            && left + 60 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            && top + 60 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        Left = seen ? left : area.Right - Width - 16;
        Top = seen ? top : area.Top + 16;
    }

    void KeepPlace()
    {
        _set.Left = Left;
        _set.Top = Top;
        _set.Save();
    }

    void ToggleShown()
    {
        if (IsVisible) { Hide(); return; }
        Show();
        Activate();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_leaving) return;
        e.Cancel = true;   // Alt+F4 hides; Exit is in the menu
        Hide();
    }

    void Leave()
    {
        _leaving = true;
        KeepPlace();
        _feed?.Stop();
        _demoTimer?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _trayIcon?.Dispose();
        Application.Current.Shutdown();
    }

    // ---- the menu (right-click the widget or the tray icon) ------------------------------------------------------

    static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) != null; }
        set
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k == null) return;
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --tray");   // starts hidden in the tray
            else k.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }

    // If the app was moved after "Start with Windows" was turned on, the entry would point at nothing: point it here.
    // An entry that still points at a real file is left alone (so a test copy never takes it over).
    static void KeepAutostartTrue()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            if (k?.GetValue(RunName) is not string cmd) return;
            string path = cmd.StartsWith('"') ? cmd[1..].Split('"')[0] : cmd.Split(' ')[0];
            if (!System.IO.File.Exists(path)) Autostart = true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
    }

    void ToggleNotify()
    {
        _set.Notify = !_set.Notify;
        _set.Save();
    }

    void ToggleTopmost()
    {
        _set.Topmost = Topmost = !Topmost;
        _set.Save();
    }

    static void OpenSettings()
    {
        // by full path, for the same reason as ssh.exe (see Feed.cs)
        string notepad = System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe");
        try { Process.Start(new ProcessStartInfo(notepad) { ArgumentList = { Settings.FilePath }, UseShellExecute = false }); }
        catch (Win32Exception) { }
    }

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string text, Action act)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
            return item;
        }
        Item("Hide to the tray", Hide);
        var top = Item("Always on top", ToggleTopmost);
        var auto = Item("Start with Windows (in the tray)", () => Autostart = !Autostart);
        var notify = Item("Restart notifications", ToggleNotify);
        Item("Reconnect now", Reconnect);
        Item("Open the settings file", OpenSettings);
        menu.Items.Add(new Separator());
        Item("Exit", Leave);
        menu.Opened += (_, _) => { top.IsChecked = Topmost; auto.IsChecked = Autostart; notify.IsChecked = _set.Notify; };
        return menu;
    }

    void SetupTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Show or hide", null, (_, _) => ToggleShown());
        var top = new WF.ToolStripMenuItem("Always on top", null, (_, _) => ToggleTopmost());
        var auto = new WF.ToolStripMenuItem("Start with Windows (in the tray)", null, (_, _) => Autostart = !Autostart);
        var notify = new WF.ToolStripMenuItem("Restart notifications", null, (_, _) => ToggleNotify());
        menu.Items.Add(top);
        menu.Items.Add(auto);
        menu.Items.Add(notify);
        menu.Items.Add("Reconnect now", null, (_, _) => Reconnect());
        menu.Items.Add("Open the settings file", null, (_, _) => OpenSettings());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Leave());
        menu.Opening += (_, _) => { top.Checked = Topmost; auto.Checked = Autostart; notify.Checked = _set.Notify; };
        _tray = new WF.NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.BalloonTipClicked += (_, _) => { Show(); Activate(); };
        _tray.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) ToggleShown(); };
        SetTray("ash", "Watchy McRealmface: listening");
    }

    // the tray icon is the warding rune, coloured by the worst news: gold all well, ember a restart due, blood a fallen
    // hall, ash no word. It is redrawn only when that changes.
    void SetTray(string look, string tip)
    {
        if (_tray == null) return;
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        if (look == _trayLook) return;
        _trayLook = look;
        var rune = look switch
        {
            "gold" => SD.Color.FromArgb(0xD2, 0xAB, 0x54), "ember" => SD.Color.FromArgb(0xEA, 0x7A, 0x2E),
            "blood" => SD.Color.FromArgb(0xE0, 0x50, 0x48), _ => SD.Color.FromArgb(0x8A, 0x94, 0xA0),
        };
        int s = Math.Max(16, WF.SystemInformation.SmallIconSize.Width);
        using var bmp = new SD.Bitmap(s, s, SD.Imaging.PixelFormat.Format32bppArgb);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(SD.Color.Transparent);
            float ringW = Math.Max(1f, s / 14f);
            using var bg = new SD.SolidBrush(SD.Color.FromArgb(0x14, 0x1B, 0x23));
            using var ring = new SD.Pen(SD.Color.FromArgb(0x8A, 0x72, 0x38), ringW);
            using var pen = new SD.Pen(rune, Math.Max(1.6f, s / 9f)) { StartCap = SD.Drawing2D.LineCap.Round, EndCap = SD.Drawing2D.LineCap.Round };
            g.FillEllipse(bg, ringW / 2, ringW / 2, s - ringW, s - ringW);
            g.DrawEllipse(ring, ringW / 2, ringW / 2, s - ringW, s - ringW);
            g.DrawLine(pen, s * .5f, s * .8f, s * .5f, s * .2f);
            g.DrawLine(pen, s * .5f, s * .5f, s * .28f, s * .24f);
            g.DrawLine(pen, s * .5f, s * .5f, s * .72f, s * .24f);
        }
        IntPtr handle = bmp.GetHicon();
        var icon = (SD.Icon)SD.Icon.FromHandle(handle).Clone();   // the clone owns its own copy
        DestroyIcon(handle);
        var old = _trayIcon;
        _tray.Icon = _trayIcon = icon;
        old?.Dispose();
    }

    // ---- the look check: draw the demo to a PNG without showing anything -----------------------------------------

    internal void Snapshot(string path)
    {
        ShowWord(Demo());
        if (_cards.Count > 0)   // open the first hall, as a click would
            _cards[0].card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        var root = (FrameworkElement)Content;
        root.Measure(new Size(Width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, Width, root.DesiredSize.Height));
        root.UpdateLayout();
        var shot = new RenderTargetBitmap((int)(Width * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        shot.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using var file = System.IO.File.Create(path);
        png.Save(file);
    }
}
