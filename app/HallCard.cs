using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WatchyMcRealmface;

record Player(string Name, string Platform);
record Server(string Name, string State, string Verdict, double? UpH, double? MemGB, int? Players, List<Player>? Who)
{
    public double? UpMax { get; init; }        // this realm's restart limits, from its own source
    public double? MemMax { get; init; }
    public double? IdleMin { get; init; }       // the rule's empty-for minutes
    public double? MemPeak { get; init; }       // live: the most memory this run has held (GB)
    public int? RestartInMin { get; init; }    // a restart is planned (RebootyMcRealmface), minutes to go
    public string Source { get; init; } = "";  // which source it came from (ISource.Key)
    public string Plan { get; init; } = "";    // "restart" or "shutdown" while one is planned or running (RebootyMcRealmface 0.2.0)
    public string Version { get; init; } = ""; // the mod's version
    public IReadOnlyList<string> Can { get; init; } = Array.Empty<string>();   // what may be asked of it: restart, shutdown, settings
    public IReadOnlyList<Dial> Dials { get; init; } = Array.Empty<Dial>();
    public Answer? Answer { get; init; }
}
enum Mood { Ok, Warn, Bad, Dim }

// The colours and the few shared bits of drawing. Every brush is frozen (cheap, and safe to share).
static class Ink
{
    public static readonly Brush Iron = B("#2C3743"), Gold = B("#D2AB54"), GoldDim = B("#8A7238"), Bone = B("#E9DFC8"),
        Mist = B("#9A927F"), Alive = B("#63C7AD"), Ember = B("#EA7A2E"), Blood = B("#C4463E"), Ash = B("#5B6672"),
        Pit = B("#0B1015");
    public static readonly Brush Slab = Grad(90, "#1B242E", "#141B23"), BarGold = Grad(0, "#8A7238", "#D2AB54"),
        BarNear = Grad(0, "#D2AB54", "#EA7A2E");
    public static readonly Brush Boss = Radial(("#2A3642", 0), ("#2A3642", .2), ("#182029", .21), ("#182029", .62), ("#232D38", .63), ("#232D38", 1));

    static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static Brush B(string hex) { var b = new SolidColorBrush(C(hex)); b.Freeze(); return b; }
    static Brush Grad(double angle, string a, string b) { var g = new LinearGradientBrush(C(a), C(b), angle); g.Freeze(); return g; }
    static Brush Radial(params (string hex, double at)[] stops)
    {
        var g = new RadialGradientBrush();
        foreach (var (hex, at) in stops) g.GradientStops.Add(new GradientStop(C(hex), at));
        g.Freeze();
        return g;
    }

    public static Brush Tone(Mood m) => m switch { Mood.Ok => Alive, Mood.Warn => Ember, Mood.Bad => Blood, _ => Ash };

    // carved lettering: capitals with a hair of air between them (WPF has no letter-spacing of its own)
    public static string Carved(string s) => string.Join(" ", s.ToUpperInvariant().ToCharArray());

    public static (Mood mood, string label) Read(Server s)
    {
        string v = s.Verdict;
        if (s.State == "active")
        {
            if (v.StartsWith("planned") || s.RestartInMin != null) return (Mood.Warn, s.Plan == "shutdown" ? "Shutdown planned" : "Restart planned");
            if (v.StartsWith("restart")) return (Mood.Warn, "Just restarted");
            if (v.StartsWith("ready")) return (Mood.Warn, "Restart ready");
            if (v.StartsWith("due")) return (Mood.Warn, "Restart due");
            return (Mood.Ok, "Standing watch");
        }
        return s.State switch
        {
            "activating" => (Mood.Warn, "Waking"),
            "deactivating" => (Mood.Warn, "Going to rest"),
            "failed" => (Mood.Bad, "Fallen"),
            "inactive" => (Mood.Dim, "At rest"),
            _ => (Mood.Dim, "Unseen"),
        };
    }
}

// One measure with its bar: "Up  [=====   ]  7.2 of 12 h".
sealed class Bar : Grid
{
    readonly ColumnDefinition _full = new(), _rest = new();
    readonly Border _fill = new() { CornerRadius = new CornerRadius(1) };
    readonly Run _value = new() { Foreground = Ink.Bone, FontWeight = FontWeights.SemiBold }, _of = new() { Foreground = Ink.Mist, FontSize = 11.5 };
    readonly Border _track;

    public Bar(string label)
    {
        Margin = new Thickness(0, 7, 0, 0);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });
        Children.Add(new TextBlock { Text = label, Foreground = Ink.Mist, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        var inner = new Grid();
        inner.ColumnDefinitions.Add(_full);
        inner.ColumnDefinitions.Add(_rest);
        inner.Children.Add(_fill);
        _track = new Border
        {
            Height = 8, CornerRadius = new CornerRadius(2), Background = Ink.Pit, BorderBrush = Ink.Iron,
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = inner,
        };
        SetColumn(_track, 1);
        Children.Add(_track);
        var num = new TextBlock { FontSize = 12.5, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        num.Inlines.Add(_value);
        num.Inlines.Add(_of);
        SetColumn(num, 2);
        Children.Add(num);
    }

    // The number is the LIVE value and nothing else; the bar shows how far it is toward the restart rule (hidden when the
    // realm has no rule for it). extra is a second live figure, such as the peak.
    public void Set(double? value, double? max, string unit, string extra = "")
    {
        if (value is not double v || v < 0) { Visibility = Visibility.Collapsed; return; }
        Visibility = Visibility.Visible;
        bool rule = max is double m && m > 0;
        _track.Visibility = rule ? Visibility.Visible : Visibility.Hidden;
        if (rule)
        {
            double p = Math.Clamp(v / max!.Value, 0, 1);
            _full.Width = new GridLength(p, GridUnitType.Star);
            _rest.Width = new GridLength(1 - p, GridUnitType.Star);
            _fill.Background = p >= 1 ? Ink.Ember : p >= .85 ? Ink.BarNear : Ink.BarGold;
        }
        string inv(double x) => x.ToString("0.0", CultureInfo.InvariantCulture);
        _value.Text = $"{inv(v)} {unit}";
        _of.Text = extra.Length > 0 ? "  " + extra : "";
        ToolTip = rule ? $"Live: {inv(v)} {unit}. The bar fills toward the restart rule, {max!.Value.ToString("0.##", CultureInfo.InvariantCulture)} {unit}."
                       : $"Live: {inv(v)} {unit}. No restart rule for this.";
    }
}

// One server: its rune shield, name and state, the two bars, the head count, and (clicked open) who is in the hall.
sealed class HallCard : Border
{
    // a rune per hall, drawn as lines: day for the dawn, ice for the vanilla, Tyr for the fury, warding for any other
    static readonly (Regex rx, string lines, string tip)[] Runes =
    {
        (new Regex("dawn|day|iron", RegexOptions.IgnoreCase), "M6,5 V19 L18,5 V19 Z", "Dagaz, the rune of day"),
        (new Regex("vanilla|ice|snow|frost", RegexOptions.IgnoreCase), "M12,4 V20", "Isa, the rune of ice"),
        (new Regex("fury|blood|war|ember", RegexOptions.IgnoreCase), "M12,20 V4 M6,10 L12,4 L18,10", "Tiwaz, the rune of Tyr"),
        (new Regex("."), "M12,20 V4 M12,12 L6,5 M12,12 L18,5", "Algiz, the rune of warding"),
    };

    readonly Border _strip = new() { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 11, 0) };
    readonly Ellipse _rim = new() { StrokeThickness = 2, Fill = Ink.Boss };
    readonly Path _rune = new() { StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
    readonly Rectangle _gem = new() { Width = 7, Height = 7, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(45), Margin = new Thickness(1, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _state = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    readonly Bar _up = new("Up"), _mem = new("Memory");
    readonly TextBlock _live = new() { FontSize = 10.5, Foreground = Ink.Alive, Margin = new Thickness(0, 9, 0, -3), Text = Ink.Carved("Live now") };
    readonly TextBlock _rule = new() { FontSize = 12, Foreground = Ink.GoldDim, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    readonly Grid _folkRow = new() { Margin = new Thickness(0, 9, 0, 0) };
    readonly TextBlock _folk = new() { FontSize = 13 };
    readonly Path _chevron = new() { Data = Geometry.Parse("M0,0 L5,5 L10,0"), Stroke = Ink.Mist, StrokeThickness = 1.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(.5, .5) };
    readonly StackPanel _who = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    readonly Border _verdictBox = new() { BorderBrush = Ink.Iron, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Padding = new Thickness(0, 7, 0, 0) };
    readonly TextBlock _verdict = new() { Foreground = Ink.Mist, FontSize = 12.5, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap };
    Server? _shown;

    public bool Open { get; private set; }
    public Action? Manage { get; set; }   // opens the realm's control window; only a realm that can be asked for things has one
    readonly Border _manage = new() { Background = Brushes.Transparent, BorderBrush = Ink.GoldDim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4), VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand, ToolTip = "Settings, reboot, shut down" };

    public HallCard(string name, bool open)
    {
        Open = open;
        Margin = new Thickness(0, 0, 0, 10);
        Padding = new Thickness(8, 12, 12, 12);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        BorderBrush = Ink.Iron;
        Background = Ink.Slab;
        Cursor = Cursors.Hand;
        ToolTip = "Click to see who is in the hall";

        var rune = Runes.First(r => r.rx.IsMatch(name));
        _rune.Data = Geometry.Parse(rune.lines);
        var shield = new Grid { Width = 48, Height = 48, Margin = new Thickness(0, 0, 11, 0), ToolTip = rune.tip };
        shield.Children.Add(_rim);
        shield.Children.Add(new Canvas { Width = 24, Height = 24, Children = { _rune } });

        var stateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0), Children = { _gem, _state } };
        var title = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = name, FontSize = 16.5, FontWeight = FontWeights.SemiBold, Foreground = Ink.Bone, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name }, stateRow },
        };
        _manage.Child = new TextBlock { Text = "Manage", Foreground = Ink.Gold, FontSize = 12.5 };
        AutomationProperties.SetName(_manage, "Manage " + name);
        _manage.MouseEnter += (_, _) => _manage.Background = Ink.Pit;
        _manage.MouseLeave += (_, _) => _manage.Background = Brushes.Transparent;
        _manage.MouseLeftButtonDown += (_, e) => e.Handled = true;   // this click is the button's alone, not the card's
        _manage.MouseLeftButtonUp += (_, e) => { e.Handled = true; Manage?.Invoke(); };
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_manage, Dock.Right);
        DockPanel.SetDock(shield, Dock.Left);
        head.Children.Add(_manage);
        head.Children.Add(shield);
        head.Children.Add(title);

        _folkRow.Children.Add(_folk);
        _folkRow.Children.Add(_chevron);
        _verdictBox.Child = _verdict;
        var body = new StackPanel { Children = { head, _live, _up, _mem, _rule, _folkRow, _who, _verdictBox } };

        var dock = new DockPanel();
        DockPanel.SetDock(_strip, Dock.Left);
        dock.Children.Add(_strip);
        dock.Children.Add(body);
        Child = dock;

        MouseEnter += (_, _) => BorderBrush = Ink.GoldDim;
        MouseLeave += (_, _) => BorderBrush = Ink.Iron;
        MouseLeftButtonUp += (_, e) => { Open = !Open; if (_shown != null) ShowWho(_shown); e.Handled = true; };
    }

    public void Update(Server s, double? upMax, double? memMax)
    {
        _shown = s;
        var (mood, label) = Ink.Read(s);
        var tone = Ink.Tone(mood);
        bool up = s.State == "active";
        _manage.Visibility = Manage != null ? Visibility.Visible : Visibility.Collapsed;
        _strip.Background = tone;
        _gem.Fill = tone;
        _state.Foreground = tone;
        _state.Text = Ink.Carved(label);
        _rim.Stroke = mood == Mood.Dim ? Ink.Iron : Ink.GoldDim;
        _rune.Stroke = mood == Mood.Dim ? Ink.Ash : Ink.Gold;
        _live.Visibility = up ? Visibility.Visible : Visibility.Collapsed;
        _up.Set(up ? s.UpH : null, upMax, "h");
        _mem.Set(up ? s.MemGB : null, memMax, "GB", s.MemPeak is double pk && pk > 0 ? $"peak {pk.ToString("0.0", CultureInfo.InvariantCulture)}" : "");
        // the restart rule, said apart from the live numbers, in its own colour
        var parts = new List<string>();
        if (upMax is double um && um > 0) parts.Add($"{um.ToString("0.##", CultureInfo.InvariantCulture)} h up");
        if (memMax is double mm && mm > 0) parts.Add($"{mm.ToString("0.##", CultureInfo.InvariantCulture)} GB of memory");
        _rule.Text = parts.Count == 0 ? "" : "\u21BB Restart rule: " + string.Join(" or ", parts)
            + (s.IdleMin is double im && im > 0 ? $", once empty {im.ToString("0.##", CultureInfo.InvariantCulture)} min" : "");
        _rule.ToolTip = "The restart rule, not live data. The bars above fill toward it.";
        _rule.Visibility = up && parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _folkRow.Visibility = up ? Visibility.Visible : Visibility.Collapsed;
        _folk.Foreground = s.Players > 0 ? Ink.Bone : Ink.Mist;
        _folk.Text = s.Players switch
        {
            null => "Head count unknown",
            0 => "The hall is empty",
            1 => "1 warrior in the hall",
            int n => n + " warriors in the hall",
        };
        bool plain = s.Verdict.StartsWith("not due");   // the bars already say it
        _verdictBox.Visibility = s.Verdict.Length > 0 && !plain ? Visibility.Visible : Visibility.Collapsed;
        _verdict.Text = s.Verdict;
        ShowWho(s);
    }

    void ShowWho(Server s)
    {
        bool up = s.State == "active";
        _chevron.RenderTransform = new ScaleTransform(1, Open ? -1 : 1);
        _who.Visibility = Open && up ? Visibility.Visible : Visibility.Collapsed;
        if (!Open || !up) return;
        _who.Children.Clear();
        if (s.Who == null || s.Players == null)
            _who.Children.Add(Note("The watch cannot tell who is here."));
        else if (s.Who.Count == 0)
            _who.Children.Add(Note(s.Players > 0 ? "Their names were not in the last count." : "No one is feasting here."));
        else
            foreach (var p in s.Who)
            {
                var row = new Grid { Margin = new Thickness(2, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new Rectangle { Width = 6, Height = 6, Fill = Ink.Gold, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(45), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                var name = new TextBlock { Text = p.Name, Foreground = Ink.Bone, FontSize = 13.5, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(name, 1);
                row.Children.Add(name);
                var copy = CopyButton(p.Name);
                Grid.SetColumn(copy, 2);
                row.Children.Add(copy);
                var via = new TextBlock { Text = p.Platform, Foreground = Ink.Mist, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(via, 4);
                row.Children.Add(via);
                _who.Children.Add(row);
            }
    }

    // The little copy icon beside a player's name (owner, 2026-12-08: "a copy icon next to the name for easy cut and paste").
    // A click puts the name on the clipboard and shows a tick for a moment; it never opens or closes the hall.
    const string CopyGlyph = "", DoneGlyph = "";   // Segoe Fluent Icons / Segoe MDL2 Assets: Copy, CheckMark
    static FrameworkElement CopyButton(string text)
    {
        var glyph = new TextBlock
        {
            Text = CopyGlyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12,
            Foreground = Ink.Mist, VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new Border
        {
            Child = glyph, Background = Brushes.Transparent, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand, ToolTip = "Copy the name", VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(box, "Copy " + text);
        box.MouseEnter += (_, _) => { if (glyph.Text == CopyGlyph) glyph.Foreground = Ink.Gold; };
        box.MouseLeave += (_, _) => { if (glyph.Text == CopyGlyph) glyph.Foreground = Ink.Mist; };
        box.MouseLeftButtonDown += (_, e) => e.Handled = true;   // the card toggles on a click: this click is the icon's alone
        box.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!CopyText(text)) { box.ToolTip = "The clipboard is busy: try again"; return; }
            glyph.Text = DoneGlyph; glyph.Foreground = Ink.Gold; box.ToolTip = "Copied";
            var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            back.Tick += (_, _) => { back.Stop(); glyph.Text = CopyGlyph; glyph.Foreground = box.IsMouseOver ? Ink.Gold : Ink.Mist; box.ToolTip = "Copy the name"; };
            back.Start();
        };
        return box;
    }

    // Another program may hold the clipboard for a moment: try a few times, then give up quietly.
    internal static bool CopyText(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (System.Runtime.InteropServices.ExternalException) { System.Threading.Thread.Sleep(40); }
        }
        return false;
    }

    static TextBlock Note(string text) => new() { Text = text, Foreground = Ink.Mist, FontSize = 12.5, FontStyle = FontStyles.Italic, Margin = new Thickness(2, 2, 0, 2) };
}
