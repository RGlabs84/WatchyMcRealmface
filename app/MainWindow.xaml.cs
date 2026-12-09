using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
    readonly List<ISource> _sources = new();
    readonly Dictionary<string, Realmset> _realms = new();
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
        ApplyBackdrop();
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

    // Each source's latest word: its realms, limits and watcher age, or why it is silent.
    sealed class Realmset
    {
        public List<Server> Servers = new();
        public double? Up, Mem, Idle, WatcherAge, HostTotal, HostAvail, Cpus;
        public string Err = "", Why = "";
        public bool Lost;
        public DateTime? At;
    }

    void StartFeed()
    {
        _realms.Clear();
        if (_demo)
        {
            ShowWord("demo", Demo());
            _demoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _demoTimer.Tick += (_, _) => ShowWord("demo", Demo());
            _demoTimer.Start();
            return;
        }
        _sources.Clear();
        if (_set.Host.Length > 0) _sources.Add(new Feed(_set.Host, _set.BeatSec));
        foreach (var r in _set.Realms)
        {
            if (r.Address.Length == 0) continue;
            if (r.Kind.Equals("ftp", StringComparison.OrdinalIgnoreCase)) _sources.Add(new FtpSource(r, _set.BeatSec));
            else if (r.Kind.Equals("lan", StringComparison.OrdinalIgnoreCase)) _sources.Add(new LanSource(r, _set.BeatSec));
            else if (r.Kind.Equals("a2s", StringComparison.OrdinalIgnoreCase)) _sources.Add(new A2sSource(r, _set.BeatSec));
        }
        if (_sources.Count == 0)
        {
            ShowLost("No realm yet: right-click and choose Realms to add your server");
            if (!_askedForRealms) { _askedForRealms = true; Dispatcher.BeginInvoke(new Action(FirstRealms), System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
            return;
        }
        foreach (var src in _sources)
        {
            src.Word += (key, line) => Dispatcher.BeginInvoke(() => ShowWord(key, line));
            src.Lost += (key, why) => Dispatcher.BeginInvoke(() => SourceLost(key, why));
            src.Start();
        }
    }

    void StopFeeds()
    {
        foreach (var src in _sources) src.Stop();
        _sources.Clear();
        _demoTimer?.Stop();
    }

    void Reconnect()
    {
        StopFeeds();
        var fresh = Settings.Load();   // picks up an edited host, beat or realm list
        _set.Host = fresh.Host;
        _set.BeatSec = fresh.BeatSec;
        _set.Realms = fresh.Realms;
        Word.Text = "Listening...";
        StartFeed();
    }

    void ShowWord(string key, string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); } catch (JsonException) { return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            root.TryGetProperty("limits", out var lim);
            root.TryGetProperty("host", out var host);
            var set = new Realmset { Up = Num(lim, "upH"), Mem = Num(lim, "memGB"), Idle = Num(lim, "idleMin"), WatcherAge = Num(root, "watcherAgeSec"), Err = Cut(Str(root, "error"), 60),
                                     HostTotal = Num(host, "memTotalGB"), HostAvail = Num(host, "memAvailGB"), Cpus = Num(host, "cpus") };
            if (root.TryGetProperty("servers", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var e in list.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object && set.Servers.Count < MaxHalls)
                        set.Servers.Add(ReadServer(e) with { UpMax = set.Up, MemMax = set.Mem, IdleMin = set.Idle, MemPeak = Num(e, "memPeakGB"), Source = key, Version = Cut(Str(root, "version"), 20) });
            set.At = DateTime.TryParse(Str(root, "at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at.ToLocalTime() : DateTime.Now;
            _realms[key] = set;
        }
        Render(fresh: true);
    }

    void SourceLost(string key, string why)
    {
        if (!_realms.TryGetValue(key, out var set)) _realms[key] = set = new Realmset();
        set.Lost = true;
        set.Why = why;
        Render(fresh: false);
    }

    IEnumerable<string> SourceOrder() => _demo ? new[] { "demo" } : _sources.Select(x => x.Key);

    void Render(bool fresh)
    {
        var servers = new List<Server>();
        foreach (string key in SourceOrder())
        {
            if (!_realms.TryGetValue(key, out var set)) continue;
            if (!set.Lost) { servers.AddRange(set.Servers); continue; }
            string why = "no word: " + set.Why;
            if (set.Servers.Count == 0)
                servers.Add(new Server(_sources.FirstOrDefault(x => x.Key == key)?.Label ?? key, "unknown", why, null, null, null, null) { Source = key });
            else
                servers.AddRange(set.Servers.Select(x => x with { State = "unknown", Verdict = why, Players = null, Who = null }));
        }
        servers = servers.Take(MaxHalls).ToList();

        if (!_cards.Select(c => c.name).SequenceEqual(servers.Select(s => s.Name)))
        {   // the list of halls changed (or this is the first word): build the cards, keeping which were open
            var open = _cards.Where(c => c.card.Open).Select(c => c.name).ToHashSet();
            _cards.Clear();
            Halls.Children.Clear();
            foreach (var s in servers)
            {
                var card = new HallCard(s.Name, open.Contains(s.Name));
                var src = _sources.FirstOrDefault(x => x.Key == s.Source);
                if (src is { CanRestart: true })
                {
                    card.ContextMenu = RestartMenu(src, s.Name);
                    card.Manage = () => OpenControl(src, s.Name);
                }
                _cards.Add((s.Name, card));
                Halls.Children.Add(card);
            }
        }
        for (int i = 0; i < servers.Count; i++) _cards[i].card.Update(servers[i], servers[i].UpMax, servers[i].MemMax);
        foreach (var note in _herald.Look(servers)) Announce(note);
        _shown = servers;
        foreach (var win in _controls.ToList())
            if (servers.FirstOrDefault(s => s.Source == win.SourceKey) is Server mine) win.Update(mine); else win.Close();   // the realm was removed

        var live = _realms.Where(kv => SourceOrder().Contains(kv.Key) && !kv.Value.Lost).Select(kv => kv.Value).ToList();
        if (live.Count == 0)
        {
            ShowLost(_realms.Values.Select(v => v.Why).FirstOrDefault(w => w.Length > 0) ?? "no word yet");
            return;
        }
        _lastWord = live.Max(v => v.At);
        Halls.Opacity = 1;
        Ember.Fill = Ink.Ember;
        Word.Foreground = Ink.Mist;
        Word.Text = "Last word " + _lastWord!.Value.ToString("T");
        if (fresh) Pulse();
        if (!_settled)
        {
            _settled = true;
            var soon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            soon.Tick += (_, _) => { soon.Stop(); LetGo(); };
            soon.Start();
        }

        // the machine the realms run on, live (the SSH feed reads it; a rented host's mod does not, since its machine is shared)
        var mach = live.FirstOrDefault(v => v.HostTotal is > 0);
        Rule.Text = mach != null
            ? $"Server machine, live: {mach.HostTotal - mach.HostAvail:0.0} of {mach.HostTotal:0.0} GB memory in use, {mach.HostAvail:0.0} GB free"
              + (mach.Cpus is double c ? $", {c:0} cores" : "") + "."
            : "";
        string err = live.Select(v => v.Err).FirstOrDefault(e => e.Length > 0) ?? "";
        var lostOnes = _realms.Where(kv => SourceOrder().Contains(kv.Key) && kv.Value.Lost).ToList();
        double? age = live.Where(v => v.WatcherAge != null).Select(v => v.WatcherAge).DefaultIfEmpty(null).Max();
        bool late = age == null || age > 180;
        Seer.Foreground = late || err.Length > 0 || lostOnes.Count > 0 ? Ink.Ember : Ink.Mist;
        Seer.Text = err.Length > 0 ? $"The watch could not read the halls ({err})."
            : lostOnes.Count > 0 ? $"{lostOnes.Count} of {SourceOrder().Count()} sources silent: {lostOnes[0].Value.Why}"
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

    // One control window per realm: its settings, its Discord webhook, reboot and shut down (ControlWindow.cs).
    readonly List<ControlWindow> _controls = new();
    List<Server> _shown = new();

    void OpenControl(ISource src, string name)
    {
        if (_controls.FirstOrDefault(c => c.SourceKey == src.Key) is ControlWindow open) { open.Activate(); return; }
        if (_shown.FirstOrDefault(s => s.Source == src.Key) is not Server s) return;
        var w = new ControlWindow(src, s, Announce) { Topmost = Topmost };
        _controls.Add(w);
        w.Closed += (_, _) => _controls.Remove(w);
        w.Update(s);
        w.Show();
    }

    // Right-click a realm that runs RebootyMcRealmface (read over FTP or from a folder): ask it to restart. The mod decides and warns
    // its players itself; this only drops its request file, the same way the status is read.
    ContextMenu RestartMenu(ISource src, string name)
    {
        var menu = new ContextMenu();
        void Add(string text, Func<Task<string>> act)
        {
            var item = new MenuItem { Header = text };
            item.Click += async (_, _) =>
            {
                if (_shown.FirstOrDefault(s => s.Source == src.Key)?.State != "active")
                {   // a request left for a server that is down would be acted on at its next start
                    Announce(new Herald.Note($"{name}: request not sent", "There is no word from this server, so nothing is asked of it.", true));
                    return;
                }
                string why = await act();
                Announce(new Herald.Note(why.Length == 0 ? $"{name}: request sent" : $"{name}: request not sent",
                    why.Length == 0 ? "The server picks it up within a few seconds and warns its players." : why, why.Length > 0));
            };
            menu.Items.Add(item);
        }
        var manage = new MenuItem { Header = $"Manage {name}: settings, reboot, shut down…" };
        manage.Click += (_, _) => OpenControl(src, name);
        menu.Items.Add(manage);
        menu.Items.Add(new Separator());
        Add($"Restart {name} in 10 min (players warned)", () => src.RequestRestart(10));
        Add($"Restart {name} in 1 min", () => src.RequestRestart(1));
        menu.Items.Add(new Separator());
        Add("Call off a planned restart or shutdown", src.CancelRestart);
        return menu;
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

    internal static Server ReadServer(JsonElement e)
    {
        List<Player>? who = null;
        if (e.TryGetProperty("who", out var w) && w.ValueKind == JsonValueKind.Array)
        {
            who = new List<Player>();
            foreach (var p in w.EnumerateArray())
                if (who.Count < MaxWho) who.Add(new Player(Cut(Str(p, "name"), 40), Cut(Str(p, "platform"), 12)));
        }
        return new Server(Cut(Str(e, "name"), 40), Cut(Str(e, "state"), 20), Cut(Str(e, "verdict"), 300), Num(e, "upH"), Num(e, "memGB"),
            Num(e, "players") is double n ? (int)Math.Clamp(n, 0, 9999) : null, who)
        {
            RestartInMin = Num(e, "restartInMin") is double m ? (int)Math.Clamp(m, 0, 9999) : null,
            Plan = Str(e, "plan") is "shutdown" or "restart" ? Str(e, "plan") : "",
            Can = Texts(e, "can", 8, 20), Dials = ReadDials(e), Answer = ReadAnswer(e),
        };
    }

    static List<string> Texts(JsonElement e, string key, int most, int length)
    {
        var list = new List<string>();
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var t in a.EnumerateArray())
                if (t.ValueKind == JsonValueKind.String && list.Count < most) list.Add(Cut(t.GetString() ?? "", length));
        return list;
    }

    static List<Dial> ReadDials(JsonElement e)
    {
        var list = new List<Dial>();
        if (e.TryGetProperty("settings", out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var d in a.EnumerateArray())
            {
                string key = Str(d, "key");
                if (list.Count < 40 && key.Length is > 0 and <= 60 && key.All(char.IsAsciiLetterOrDigit) && list.All(x => x.Key != key))
                    list.Add(new Dial(key, Cut(Str(d, "type"), 12), Cut(Str(d, "value"), 200), Num(d, "min"), Num(d, "max"), Cut(Str(d, "help"), 600)));
            }
        return list;
    }

    static Answer? ReadAnswer(JsonElement e) =>
        e.TryGetProperty("settingsResult", out var r) && r.ValueKind == JsonValueKind.Object
            ? new Answer(Cut(Str(r, "id"), 40), r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True, Texts(r, "changed", 40, 200), Texts(r, "refused", 40, 200)) : null;

    internal static double? DemoClock;   // --snapshot --at: a fixed moment of the demo, for pictures

    static string Demo()
    {
        double t = DemoClock ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        double up = 7.2 + t % 600 / 600;
        int quiet = (int)(t / 20) % 30;
        return JsonSerializer.Serialize(new
        {
            at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), beatSec = 5, watcherAgeSec = (int)(t % 60),
            limits = new { upH = 12, memGB = 12, idleMin = 30 },
            host = new { memTotalGB = 30.0, memAvailGB = 9.4, cpus = 12 },
            servers = new object[]
            {
                new { name = "Ironvale", state = "active", verdict = "not due", upH = up, memGB = 6.4, memPeakGB = 7.1, players = 2,
                      who = new[] { new { name = "Thorium", platform = "PC" }, new { name = "Ragnhild", platform = "Xbox" } } },
                new { name = "Frostmere", state = "active", verdict = $"due (up 12.6 h), empty for {quiet} of 30 min",
                      upH = 12.6, memGB = 1.4, players = 0, who = Array.Empty<object>() },
                EmberfallDemo(t),
            },
        });
    }

    // Emberfall's demo life, 90 seconds round: counting down, stopping, starting, a fresh run.
    static object EmberfallDemo(double t)
    {
        double c = t % 90;
        if (c < 30) return new { name = "Emberfall", state = "active", verdict = $"due (up 12.4 h), empty for {26 + (int)(c / 10)} of 30 min", upH = 12.4, memGB = 4.1, players = 0, who = Array.Empty<object>() };
        if (c < 40) return new { name = "Emberfall", state = "deactivating", verdict = "due (up 12.5 h), empty for 30 of 30 min" };
        if (c < 45) return new { name = "Emberfall", state = "activating", verdict = "" };
        return new { name = "Emberfall", state = "active", verdict = "not due: up 0.0 h of 12 h, using 1.2 GB of 12 GB", upH = (c - 45) / 3600, memGB = 1.2, players = 0, who = Array.Empty<object>() };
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
        // started in the tray and never opened: the window has no place yet (NaN), and the saved one still stands
        if (!double.IsFinite(Left) || !double.IsFinite(Top)) return;
        _set.Left = Left;
        _set.Top = Top;
        _set.SaveOnly(nameof(Settings.Left), nameof(Settings.Top));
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

    internal void Leave()
    {
        _leaving = true;
        KeepPlace();
        StopFeeds();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _trayIcon?.Dispose();
        Application.Current.Shutdown();
    }

    // ---- the backdrop pack (the owner's picks, art batches 1 and 2) -------------------------------------------------

    internal static readonly (string key, string name)[] Backdrops =
    {
        ("aurora-fjord", "Aurora fjord"), ("longship", "Longship"), ("mead-hall", "Mead hall"), ("runestones", "Runestones"),
        ("world-tree", "World tree"), ("mountain-forge", "Mountain forge"), ("valhalla", "Valhalla"), ("none", "None (plain night)"),
    };

    void ApplyBackdrop()
    {
        var src = _set.Backdrop == "none" ? null : LoadImage($"assets.backdrop-{_set.Backdrop}.jpg", 760);
        // a brush, not an Image: it fills the whole window however tall the cards make it, anchored at the top (the sky)
        Backdrop.Fill = src == null ? null : new ImageBrush(src) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
        Aurora1.Visibility = Aurora2.Visibility = src == null ? Visibility.Visible : Visibility.Collapsed;   // the drawn glow only on plain night
    }

    void ChooseBackdrop(string key)
    {
        _set.Backdrop = key;
        _set.SaveOnly(nameof(Settings.Backdrop));
        ApplyBackdrop();
    }

    static BitmapImage? LoadImage(string resource, int width)
    {
        using var s = typeof(MainWindow).Assembly.GetManifestResourceStream(resource);
        if (s == null) return null;
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;   // read now, so the stream can close
        b.DecodePixelWidth = width;
        b.StreamSource = s;
        b.EndInit();
        b.Freeze();
        return b;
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
        _set.SaveOnly(nameof(Settings.Notify));
    }

    void ToggleTopmost()
    {
        _set.Topmost = Topmost = !Topmost;
        _set.SaveOnly(nameof(Settings.Topmost));
    }

    bool _askedForRealms;

    // First start with nothing to watch: open the Realms window if the widget is on screen, else say so from the tray.
    void FirstRealms()
    {
        if (IsVisible) OpenRealms();
        else _tray?.ShowBalloonTip(10000, "Watchy McRealmface", "No realm yet. Right-click this icon and choose Realms to add your server.", WF.ToolTipIcon.Info);
    }

    // The Realms window: add, edit and remove realms (RealmsWindow.cs). Saving reconnects at once.
    void OpenRealms()
    {
        var w = new RealmsWindow(_set) { Topmost = true };
        if (IsVisible) w.Owner = this;
        w.ShowDialog();
        if (w.Saved) Reconnect();
    }

    void OpenSettings()
    {
        // Make the file only if it is missing (owner, 2026-12-08: "clicking open the settings file leads to a does not exist");
        // never write over one that is there: it may hold a hand edit the app has not read yet.
        if (!System.IO.File.Exists(Settings.FilePath)) _set.Save();
        // by full path, for the same reason as ssh.exe (see Feed.cs)
        string notepad = System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe");
        try { Process.Start(new ProcessStartInfo(notepad) { ArgumentList = { Settings.FilePath }, UseShellExecute = false }); }
        catch (Win32Exception)
        {
            // no Notepad: show the file in Explorer instead
            try { Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { "/select," + Settings.FilePath }, UseShellExecute = false }); }
            catch (Win32Exception) { }
        }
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
        var backdrop = new MenuItem { Header = "Backdrop" };
        foreach (var (key, name) in Backdrops)
        {
            var b = new MenuItem { Header = name, Tag = key };
            b.Click += (_, _) => ChooseBackdrop(key);
            backdrop.Items.Add(b);
        }
        menu.Items.Add(backdrop);
        Item("Reconnect now", Reconnect);
        Item("Realms (add, edit, remove)", OpenRealms);
        Item("Open the settings file", OpenSettings);
        menu.Items.Add(new Separator());
        Item("Exit", Leave);
        menu.Opened += (_, _) =>
        {
            top.IsChecked = Topmost; auto.IsChecked = Autostart; notify.IsChecked = _set.Notify;
            foreach (MenuItem b in backdrop.Items) b.IsChecked = b.Tag as string == _set.Backdrop;
        };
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
        var pack = new WF.ToolStripMenuItem("Backdrop");
        foreach (var (key, name) in Backdrops) pack.DropDownItems.Add(new WF.ToolStripMenuItem(name, null, (_, _) => ChooseBackdrop(key)) { Tag = key });
        menu.Items.Add(pack);
        menu.Items.Add("Reconnect now", null, (_, _) => Reconnect());
        menu.Items.Add("Realms (add, edit, remove)", null, (_, _) => { Show(); Activate(); OpenRealms(); });
        menu.Items.Add("Open the settings file", null, (_, _) => OpenSettings());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Leave());
        menu.Opening += (_, _) =>
        {
            top.Checked = Topmost; auto.Checked = Autostart; notify.Checked = _set.Notify;
            foreach (WF.ToolStripMenuItem b in pack.DropDownItems) b.Checked = b.Tag as string == _set.Backdrop;
        };
        _tray = new WF.NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.BalloonTipClicked += (_, _) => { Show(); Activate(); };
        _tray.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) ToggleShown(); };
        SetTray("ash", "Watchy McRealmface: listening");
    }

    // The tray icon is the owner's picked app icon with a dot for the worst news: green all well, ember a restart due,
    // red a fallen hall, grey no word. It is redrawn only when that changes.
    static readonly Lazy<SD.Image?> TrayArt = new(() =>
    {
        var s = typeof(MainWindow).Assembly.GetManifestResourceStream("assets.icon-256.png");
        return s == null ? null : SD.Image.FromStream(s);
    });
    void SetTray(string look, string tip)
    {
        if (_tray == null) return;
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        if (look == _trayLook) return;
        _trayLook = look;
        var dot = look switch
        {
            "gold" => SD.Color.FromArgb(0x63, 0xC7, 0xAD), "ember" => SD.Color.FromArgb(0xEA, 0x7A, 0x2E),
            "blood" => SD.Color.FromArgb(0xE0, 0x50, 0x48), _ => SD.Color.FromArgb(0x8A, 0x94, 0xA0),
        };
        int s = Math.Max(16, WF.SystemInformation.SmallIconSize.Width);
        using var bmp = new SD.Bitmap(s, s, SD.Imaging.PixelFormat.Format32bppArgb);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(SD.Color.Transparent);
            g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
            if (TrayArt.Value is SD.Image art) g.DrawImage(art, 0, 0, s, s);
            float d = s * .42f, x = s - d, y = s - d;   // the state dot, bottom right, ringed in night so it reads on any taskbar
            using var night = new SD.SolidBrush(SD.Color.FromArgb(0x0A, 0x0F, 0x15));
            using var fill = new SD.SolidBrush(dot);
            g.FillEllipse(night, x - 1, y - 1, d + 1, d + 1);
            g.FillEllipse(fill, x + s * .05f, y + s * .05f, d - s * .1f - 1, d - s * .1f - 1);
        }
        IntPtr handle = bmp.GetHicon();
        var icon = (SD.Icon)SD.Icon.FromHandle(handle).Clone();   // the clone owns its own copy
        DestroyIcon(handle);
        var old = _trayIcon;
        _tray.Icon = _trayIcon = icon;
        old?.Dispose();
    }

    // ---- the look check: draw the demo to a PNG without showing anything -----------------------------------------

    internal void Snapshot(string path, int open = 0)
    {
        ShowWord("demo", Demo());
        if (open >= 0 && open < _cards.Count)   // open that hall, as a click would (-1: none open)
            _cards[open].card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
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
