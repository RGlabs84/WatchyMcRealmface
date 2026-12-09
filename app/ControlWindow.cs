using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WatchyMcRealmface;

// One setting as the server itself describes it (RebootyMcRealmface 0.2.0, status.json "settings"): the form is built from this, so
// the widget keeps no list of its own that could fall behind the mod. A "secret" never comes with its value, only "set" or "".
record Dial(string Key, string Type, string Value, double? Min, double? Max, string Help);
// What became of the last settings request, in the server's own words.
record Answer(string Id, bool Ok, List<string> Changed, List<string> Refused);

// The control window of ONE realm (owner, 2026-12-09: "you should be able to adjust all this stuff. Per server, per realm. From watchy";
// "there needs to def be a reboot now or shutdown button with a are you sure?"; "also add discord webhook soppurt per realm").
// It only ever drops request files for the mod, which checks and decides. What it shows is what the server last said, never what
// was only sent. A realm that has gone silent gets no request at all: one left lying could take it down at its next start.
sealed class ControlWindow : Window
{
    readonly ISource _src;
    readonly Action<Herald.Note> _announce;
    Server _s;
    bool _live = true;
    string _waitId = "";
    DateTime _waitUntil;

    readonly TextBlock _state = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 12) };
    readonly TextBlock _said = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Foreground = Ink.Mist };
    readonly StackPanel _form = new();
    readonly List<Field> _fields = new();
    readonly Button _save, _test, _reboot, _shutdown, _callOff;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };

    sealed class Field
    {
        public Dial Dial = null!;
        public FrameworkElement Box = null!;
        public bool Clear;                       // a secret to be removed
        public TextBlock? Mark;                  // a secret: "set" or "not set"
        public string Now() => Box switch
        {
            CheckBox c => c.IsChecked == true ? "true" : "false",
            PasswordBox p => Clear ? "" : p.Password.Trim(),
            TextBox t => t.Text.Trim(),
            _ => "",
        };
        public bool Touched() => Dial.Type == "secret" ? Clear && Dial.Value.Length > 0 || Now().Length > 0 : Now() != Dial.Value;
        public void Show(Dial d)
        {
            Dial = d;
            if (Box is CheckBox c) c.IsChecked = d.Value == "true";
            else if (Box is TextBox t) t.Text = d.Value;
            else if (Box is PasswordBox p) { p.Password = ""; Clear = false; }
            ShowMark();
        }
        public void ShowMark()
        {
            if (Mark == null) return;
            Mark.Text = Clear && Dial.Value.Length > 0 ? "will be removed when you save" : Dial.Value.Length > 0 ? "A webhook is set. Type a new one to replace it." : "No webhook yet: paste this realm's webhook address.";
        }
    }

    // the mod's setting names in plain words; one it gains later shows under its own name until it is added here
    static readonly Dictionary<string, string> Plain = new()
    {
        ["RestarterEnabled"] = "Restart by these rules", ["MaxUptimeHours"] = "Restart after, hours up", ["MaxMemoryGB"] = "Restart at, GB of memory",
        ["MemoryMinUptimeHours"] = "Memory rule waits, hours up", ["OnlyWhenEmpty"] = "Only when nobody is on", ["EmptyMinutes"] = "Empty for, minutes",
        ["MaxWaitHours"] = "Stop waiting after, hours", ["DailyTimes"] = "Every day at", ["WarnMinutes"] = "Warn players, minutes before",
        ["MinUptimeMinutes"] = "Never before, minutes up", ["DiscordWebhookUrl"] = "Webhook address", ["DiscordStops"] = "Post restarts and shutdowns",
        ["DiscordOnline"] = "Post when the server is up", ["DiscordSettings"] = "Post changed settings",
    };
    // what a 0 means where it is not simply zero
    static readonly Dictionary<string, string> Zero = new() { ["MaxUptimeHours"] = "never", ["MaxMemoryGB"] = "never", ["MaxWaitHours"] = "wait for ever" };
    static string Label(string key) => Plain.TryGetValue(key, out var p) ? p : key;

    public string SourceKey => _src.Key;

    public ControlWindow(ISource src, Server s, Action<Herald.Note> announce)
    {
        _src = src; _s = s; _announce = announce;
        Title = $"{s.Name} · Watchy McRealmface";
        Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink.Slab; Foreground = Ink.Bone;
        FontFamily = new FontFamily("Palatino Linotype, Book Antiqua, Georgia, Segoe UI");

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = s.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink.Gold, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(_state);

        _reboot = Btn("Reboot now", () => Stop(shutdown: false));
        _shutdown = Btn("Shut down", () => Stop(shutdown: true), danger: true);
        _callOff = Btn("Call it off", CallOff);
        root.Children.Add(Line(_reboot, _shutdown, _callOff));

        root.Children.Add(_form);
        _save = Btn($"Save to {Short(s.Name)}", Save, primary: true);
        _test = Btn("Send a test post", TestPost);
        var keep = Line(_save, _test);
        keep.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(keep);
        root.Children.Add(_said);
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        Build();
        Refresh();
        _tick.Tick += (_, _) => Waiting();
        _tick.Start();
        Closed += (_, _) => _tick.Stop();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    static string Short(string name) => name.Length > 24 ? name[..24] + "…" : name;

    // ---- the word from the server ------------------------------------------------------------------------------------

    public void Update(Server s)
    {
        _s = s;
        _live = s.State == "active";
        if (_live)
        {
            if (!_fields.Select(f => f.Dial.Key).SequenceEqual(s.Dials.Select(d => d.Key))) Build();
            else
                foreach (var f in _fields)   // a field somebody is changing is left alone; every other one follows the server
                {
                    var d = s.Dials.First(x => x.Key == f.Dial.Key);
                    if (d != f.Dial && !f.Touched()) f.Show(d);
                }
            if (_waitId.Length > 0 && s.Answer is Answer a && a.Id == _waitId) Answered(a);
        }
        Refresh();
    }

    void Answered(Answer a)
    {
        _waitId = "";
        if (!a.Ok)
        {
            Say("The server refused, and changed nothing: " + string.Join("; ", a.Refused), Ink.Ember);
            return;
        }
        foreach (var f in _fields) f.Show(_s.Dials.First(x => x.Key == f.Dial.Key));
        Say(a.Changed.Count > 0 ? "The server has changed: " + string.Join("; ", a.Changed) : "The server has answered: done.", Ink.Alive);
    }

    void Waiting()
    {
        if (_waitId.Length == 0 || DateTime.UtcNow < _waitUntil) return;
        _waitId = "";
        Say("No answer from the server yet. Nothing here shows as changed until it says so.", Ink.Ember);
        Refresh();
    }

    void Refresh()
    {
        bool can(string what) => _live && _src.CanRestart && (_s.Can.Contains(what) || what == "restart" && _s.Can.Count == 0);
        bool planned = _s.Plan.Length > 0 && _s.RestartInMin != null;
        _state.Foreground = !_live ? Ink.Ember : planned ? Ink.Ember : Ink.Mist;
        _state.Text = !_live ? "No word from this server, so nothing can be asked of it. " + _s.Verdict
            : Heads(_s) + (planned ? $" A {_s.Plan} is planned in {_s.RestartInMin} min." : "")
              + (_s.Can.Count == 0 ? $" Settings and shutdown need RebootyMcRealmface 0.2.0 on the server{(_s.Version.Length > 0 ? " (it has " + _s.Version + ")" : "")}." : "");
        _reboot.IsEnabled = can("restart");
        _shutdown.IsEnabled = can("shutdown");
        _shutdown.Visibility = _s.Can.Count == 0 || _s.Can.Contains("shutdown") ? Visibility.Visible : Visibility.Collapsed;
        _callOff.Visibility = planned && _live ? Visibility.Visible : Visibility.Collapsed;
        _form.IsEnabled = can("settings");
        _save.IsEnabled = can("settings") && _waitId.Length == 0;
        _test.IsEnabled = _save.IsEnabled && _s.Dials.Any(d => d.Type == "secret" && d.Value.Length > 0);
        _save.Visibility = _test.Visibility = _fields.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static string Heads(Server s) => s.Players switch
    {
        null => "The head count is unknown.",
        0 => "Nobody is on it now.",
        1 => "1 player is on it now" + Names(s) + ".",
        int n => $"{n} players are on it now" + Names(s) + ".",
    };
    static string Names(Server s) => s.Who is { Count: > 0 } w ? ": " + string.Join(", ", w.Take(6).Select(p => p.Name)) + (w.Count > 6 ? ", …" : "") : "";

    // ---- the form ------------------------------------------------------------------------------------------------------

    void Build()
    {
        _fields.Clear();
        _form.Children.Clear();
        Group("Restart rules", _s.Dials.Where(d => !d.Key.StartsWith("Discord", StringComparison.Ordinal)));
        Group("Discord", _s.Dials.Where(d => d.Key.StartsWith("Discord", StringComparison.Ordinal)));
    }

    void Group(string title, IEnumerable<Dial> dials)
    {
        var list = dials.ToList();
        if (list.Count == 0) return;
        _form.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink.Gold, Margin = new Thickness(0, 14, 0, 2) });
        foreach (var d in list)
        {
            var f = new Field { Dial = d };
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0), ToolTip = d.Help.Length > 0 ? new TextBlock { Text = d.Help, MaxWidth = 380, TextWrapping = TextWrapping.Wrap } : null };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var label = new TextBlock { Text = Label(d.Key), Foreground = Ink.Bone, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            g.Children.Add(label);
            UIElement right;
            if (d.Type == "switch")
                right = f.Box = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
            else if (d.Type == "secret")
            {
                var p = new PasswordBox { Height = 28, FontSize = 13.5, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, CaretBrush = Ink.Bone, VerticalContentAlignment = VerticalAlignment.Center };
                f.Box = p;
                f.Mark = new TextBlock { Foreground = Ink.Mist, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
                var remove = new Button { Content = "Remove", Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 0, 0), Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, Template = Face() };
                remove.Click += (_, _) => { f.Clear = !f.Clear; p.Password = ""; f.ShowMark(); };
                p.PasswordChanged += (_, _) => { if (p.Password.Length > 0 && f.Clear) { f.Clear = false; f.ShowMark(); } };
                var row = new DockPanel();
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(p);
                right = new StackPanel { Children = { row, f.Mark } };
            }
            else
            {
                var t = new TextBox { Height = 28, FontSize = 13.5, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, CaretBrush = Ink.Bone, VerticalContentAlignment = VerticalAlignment.Center };
                f.Box = t;
                string note = d.Type == "text" ? (d.Key == "DailyTimes" ? "such as 04:00,16:00" : "") : d.Min is double lo && d.Max is double hi ? $"{N(lo)} to {N(hi)}" + (Zero.TryGetValue(d.Key, out var z) ? $"; 0: {z}" : "") : "";
                var row = new DockPanel();
                if (note.Length > 0)
                {
                    var n = new TextBlock { Text = note, Foreground = Ink.Mist, FontSize = 12, Width = 148, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(n, Dock.Right);
                    row.Children.Add(n);
                }
                row.Children.Add(t);
                right = row;
            }
            AutomationProperties.SetName(f.Box, Label(d.Key));
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            f.Show(d);
            _fields.Add(f);
            _form.Children.Add(g);
        }
    }

    static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    void Save()
    {
        var lines = new List<string>();
        foreach (var f in _fields.Where(f => f.Touched()))
        {
            string v = f.Now().Replace("\r", "").Replace("\n", "");
            if (f.Dial.Type is "number" or "whole")
            {
                v = v.Replace(',', '.');
                if (!double.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)) { Say($"{Label(f.Dial.Key)}: that is not a number.", Ink.Ember); f.Box.Focus(); return; }
            }
            lines.Add($"{f.Dial.Key} = {v}");
        }
        if (lines.Count == 0) { Say("Nothing is changed here.", Ink.Mist); return; }
        Ask(lines, "Sent. Waiting for the server's answer…");
    }

    void TestPost()
    {
        if (_fields.Any(f => f.Dial.Type == "secret" && f.Touched())) { Say("Save the webhook first, then test it.", Ink.Ember); return; }
        Ask(new List<string> { "test-discord = true" }, "Asked the server for a test post. Look in the Discord channel.");
    }

    async void Ask(List<string> lines, string sent)
    {
        string id = Guid.NewGuid().ToString("N")[..12];
        _waitId = id;
        _waitUntil = DateTime.UtcNow.AddSeconds(120);
        Say("Sending…", Ink.Mist);
        Refresh();
        string why = await _src.Drop(SettingsFile, $"id = {id}\n" + string.Join("\n", lines) + "\n");
        if (why.Length > 0) { _waitId = ""; Say("Not sent: " + why, Ink.Ember); }
        else if (_waitId == id) Say(sent, Ink.Mist);
        Refresh();
    }

    internal const string SettingsFile = "settings-request.txt", ShutdownFile = "shutdown-request.txt";

    void Say(string text, Brush colour) { _said.Text = text; _said.Foreground = colour; }

    // ---- reboot and shut down ------------------------------------------------------------------------------------------

    async void Stop(bool shutdown)
    {
        int? minutes = AskWindow.Ask(this, _s, shutdown);
        if (minutes is not int m) return;
        if (!_live) { Say("Not sent: the server has gone silent in the meantime.", Ink.Ember); return; }
        string why = shutdown ? await _src.Drop(ShutdownFile, m.ToString(CultureInfo.InvariantCulture)) : await _src.RequestRestart(m);
        string what = shutdown ? "shutdown" : "reboot";
        Say(why.Length == 0 ? $"The {what} is asked for. The server saves the world first." : $"The {what} was not sent: {why}", why.Length == 0 ? Ink.Mist : Ink.Ember);
        _announce(new Herald.Note(why.Length == 0 ? $"{_s.Name}: {what} asked for" : $"{_s.Name}: {what} not sent", why.Length == 0 ? "The server picks it up within a few seconds." : why, why.Length > 0));
    }

    async void CallOff()
    {
        string why = await _src.CancelRestart();
        Say(why.Length == 0 ? "Asked the server to call it off." : "Not sent: " + why, why.Length == 0 ? Ink.Mist : Ink.Ember);
    }

    // ---- drawing -------------------------------------------------------------------------------------------------------

    static StackPanel Line(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    // Windows' own button turns white when it is disabled and pale blue under the mouse: unreadable on this window. This one only dims.
    internal static ControlTemplate Face()
    {
        var box = new FrameworkElementFactory(typeof(Border), "box");
        box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        box.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        box.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        box.AppendChild(text);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = box };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BorderBrushProperty, Ink.Bone, "box"));
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "box"));
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Ink.Bone, "box"));
        var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(UIElement.OpacityProperty, .45, "box"));
        t.Triggers.Add(over); t.Triggers.Add(focus); t.Triggers.Add(off);
        return t;
    }

    internal static Button Btn(string text, Action act, bool primary = false, bool danger = false)
    {
        var b = new Button
        {
            Content = text, MinWidth = 104, Height = 34, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 0, 12, 0),
            Background = primary ? Ink.Gold : Ink.Pit, Foreground = primary ? Ink.Pit : Ink.Bone, BorderBrush = danger ? Ink.Blood : Ink.GoldDim, Template = Face(),
        };
        b.Click += (_, _) => act();
        return b;
    }

    // the look check: a window's content to a PNG without showing anything
    internal static void Picture(Window w, string path)
    {
        var root = (UIElement)((w.Content as ScrollViewer)?.Content ?? w.Content);
        if (w.Content is ScrollViewer sv) sv.Content = null; else w.Content = null;
        var host = new Border { Background = Ink.Slab, Child = root };
        System.Windows.Documents.TextElement.SetFontFamily(host, w.FontFamily);
        System.Windows.Documents.TextElement.SetForeground(host, Ink.Bone);
        host.Measure(new Size(w.Width, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, w.Width, host.DesiredSize.Height));
        host.UpdateLayout();
        var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.Width * 2, (int)host.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        shot.Render(host);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
        using var f = System.IO.File.Create(path);
        png.Save(f);
    }
}

// "Are you sure?" It names the server and who is on it, says what will happen, and Cancel is what Enter and Escape do.
// A shutdown also wants the realm's name typed, so that the wrong card cannot take a server down.
sealed class AskWindow : Window
{
    readonly Button _go;
    readonly RadioButton _later = new() { Content = "In 5 minutes: the players are warned in game", Foreground = Ink.Bone, GroupName = "when", Margin = new Thickness(0, 4, 0, 0) };
    int? _answer;

    AskWindow(Server s, bool shutdown)
    {
        string what = shutdown ? "Shut down" : "Reboot";
        Title = $"{what} {s.Name}?";
        Width = 440; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ink.Slab; Foreground = Ink.Bone;
        FontFamily = new FontFamily("Palatino Linotype, Book Antiqua, Georgia, Segoe UI");

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = $"Are you sure? {what} {s.Name}", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = shutdown ? Ink.Ember : Ink.Gold, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(Para(ControlWindow.Heads(s) + (s.Players is 0 ? "" : " Everyone on it is dropped."), s.Players is 0 ? Ink.Mist : Ink.Bone));
        root.Children.Add(Para(shutdown
            ? "The world is saved, then the server stops and stays down. Watchy cannot start it again: that has to be done on the server's machine or in your host's panel. A host that always restarts its servers will bring it back by itself."
            : "The world is saved, then the server stops, and its host starts it again.", Ink.Mist));
        if (s.Players is not 0)
        {
            root.Children.Add(new RadioButton { Content = "Now", Foreground = Ink.Bone, GroupName = "when", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) });
            root.Children.Add(_later);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = ControlWindow.Btn("Cancel", Close, primary: true);
        cancel.IsDefault = true; cancel.IsCancel = true;
        _go = ControlWindow.Btn($"{what}", () => { _answer = _later.IsChecked == true ? 5 : 0; Close(); }, danger: true);
        if (shutdown)
        {
            var typed = new TextBox { Height = 28, FontSize = 13.5, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, CaretBrush = Ink.Bone, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(typed, "The realm's name");
            typed.TextChanged += (_, _) => _go.IsEnabled = Same(typed.Text, s.Name);
            _go.IsEnabled = false;
            root.Children.Add(Para($"To shut it down, type its name: {s.Name}", Ink.Bone));
            root.Children.Add(typed);
            Loaded += (_, _) => typed.Focus();
        }
        else Loaded += (_, _) => cancel.Focus();
        buttons.Children.Add(_go);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;
    }

    internal static bool Same(string typed, string name) => string.Equals(typed.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);

    static TextBlock Para(string text, Brush colour) => new() { Text = text, Foreground = colour, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) };

    // the minutes to wait (0 now), or null when it was called off
    public static int? Ask(Window? owner, Server s, bool shutdown)
    {
        var w = new AskWindow(s, shutdown);
        if (owner is { IsVisible: true }) { w.Owner = owner; w.Topmost = owner.Topmost; } else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w._answer;
    }

    public static void Snapshot(Server s, bool shutdown, string path) => ControlWindow.Picture(new AskWindow(s, shutdown), path);
}
