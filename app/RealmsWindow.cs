using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WatchyMcRealmface;

// The Realms window: add, edit and remove the servers the widget watches, without touching the settings file.
// Owner, 2026-12-08: "how does one adjust the realms on the list? say add and subtract?"
//   SSH        your own machine, read by the feed script over SSH (Settings.Host: one machine, every realm on it)
//   FTP        a rented server running RebootyMcRealmface (its status file and restart requests over FTP or FTPS)
//   Steam query any Steam-only Valheim server's query port (crossplay servers answer no Steam query)
// Saved to %APPDATA%\WatchyMcRealmface\settings.json; a typed FTP password goes under Windows' own per-user protection at once.
sealed class RealmsWindow : Window
{
    readonly Settings _set;
    readonly ListBox _list = new() { MinHeight = 150, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, FontSize = 13.5 };
    readonly ComboBox _kind = new() { MinWidth = 170 };
    readonly TextBox _name = Box(), _address = Box(), _user = Box(), _path = Box();
    readonly PasswordBox _password = new() { Height = 28, FontSize = 13.5, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, CaretBrush = Ink.Bone };
    readonly CheckBox _tls = new() { Content = "Use FTPS (TLS). Turn off only for a host without it", Foreground = Ink.Mist, IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _hint = new() { Foreground = Ink.Mist, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
    readonly StackPanel _ftpOnly = new(), _statusFile = new();
    readonly TextBlock _error = new() { Foreground = Ink.Ember, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly List<Entry> _entries = new();
    Entry? _editing;
    public bool Saved { get; private set; }

    sealed class Entry
    {
        public string Kind = "ftp";       // ssh, ftp, lan, a2s
        public RealmSetting Realm = new();
        public string Address = "";        // for ssh: the host
        public override string ToString() => Kind switch
        {
            "ssh" => $"SSH     {Address}   (every realm on that machine)",
            "ftp" => $"FTP     {(Realm.Name.Length > 0 ? Realm.Name + "   " : "")}{Realm.Address}{Realm.Path}",
            "lan" => $"Folder  {(Realm.Name.Length > 0 ? Realm.Name + "   " : "")}{Realm.Address}",
            _ => $"Steam   {(Realm.Name.Length > 0 ? Realm.Name + "   " : "")}{Realm.Address}",
        };
    }

    static TextBox Box() => new() { Height = 28, FontSize = 13.5, Background = Ink.Pit, Foreground = Ink.Bone, BorderBrush = Ink.Iron, CaretBrush = Ink.Bone, VerticalContentAlignment = VerticalAlignment.Center };

    // the look check: render the window's content to a PNG without showing anything (and without saving anything)
    public static void Snapshot(Settings demo, string path)
    {
        var w = new RealmsWindow(demo);
        var root = (FrameworkElement)w.Content;
        var host = new Border { Background = Ink.Slab, Child = null };
        w.Content = null;
        host.Child = root;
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

    public RealmsWindow(Settings settings)
    {
        _set = settings;
        Title = "Realms · Watchy McRealmface";
        Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink.Slab; Foreground = Ink.Bone;
        FontFamily = new FontFamily("Palatino Linotype, Book Antiqua, Georgia, Segoe UI");

        if (_set.Host.Length > 0) _entries.Add(new Entry { Kind = "ssh", Address = _set.Host });
        foreach (var r in _set.Realms) _entries.Add(new Entry { Kind = r.Kind.ToLowerInvariant() is "a2s" or "lan" ? r.Kind.ToLowerInvariant() : "ftp", Realm = Copy(r) });

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Your realms", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Ink.Gold });
        root.Children.Add(new TextBlock { Text = "Add each server the widget should watch. Changes apply when you press Save.", Foreground = Ink.Mist, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 10), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(_list);
        var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 14) };
        listButtons.Children.Add(Btn("Add", () => Edit(null)));
        listButtons.Children.Add(Btn("Edit", () => { if (_list.SelectedItem is Entry e) Edit(e); }));
        listButtons.Children.Add(Btn("Remove", Remove));
        root.Children.Add(listButtons);

        // the form for one realm
        var form = new StackPanel { Background = Ink.Slab };
        _kind.Items.Add(new ComboBoxItem { Content = "FTP: a server running RebootyMcRealmface", Tag = "ftp" });
        _kind.Items.Add(new ComboBoxItem { Content = "Folder: a server on your network running RebootyMcRealmface", Tag = "lan" });
        _kind.Items.Add(new ComboBoxItem { Content = "Steam query: a Steam-only server", Tag = "a2s" });
        _kind.Items.Add(new ComboBoxItem { Content = "SSH: your own machine", Tag = "ssh" });
        _kind.SelectionChanged += (_, _) => ShowKind();
        form.Children.Add(Row("Kind", _kind));
        form.Children.Add(_hint);
        form.Children.Add(Row("Name", _name, "shown on the card; empty: the server's own name"));
        form.Children.Add(Row("Address", _address, "host:port"));
        _ftpOnly.Children.Add(Row("FTP user", _user));
        _ftpOnly.Children.Add(Row("Password", _password, "kept with Windows' protection; leave empty to keep the saved one"));
        _ftpOnly.Children.Add(_tls);
        form.Children.Add(_ftpOnly);
        _statusFile.Children.Add(Row("Status file", _path, "under the server's folder; the default is where the mod writes it"));
        form.Children.Add(_statusFile);
        var formButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        formButtons.Children.Add(Btn("Keep this realm", Apply));
        formButtons.Children.Add(Btn("Clear", () => Edit(null)));
        form.Children.Add(formButtons);
        form.Children.Add(_error);
        root.Children.Add(new Border { BorderBrush = Ink.Iron, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Child = form });

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        bottom.Children.Add(Btn("Cancel", Close));
        bottom.Children.Add(Btn("Save", Save, primary: true));
        root.Children.Add(bottom);
        Content = root;

        Refresh();
        Edit(null);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    static RealmSetting Copy(RealmSetting r) => new()
    {
        Kind = r.Kind, Name = r.Name, Address = r.Address, User = r.User, Password = r.Password,
        PasswordProtected = r.PasswordProtected, Path = r.Path, Tls = r.Tls,
    };

    static FrameworkElement Row(string label, Control field, string? note = null)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Ink.Mist, VerticalAlignment = VerticalAlignment.Center });
        var right = new StackPanel();
        right.Children.Add(field);
        if (note != null) right.Children.Add(new TextBlock { Text = note, Foreground = Ink.Ash, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    static Button Btn(string text, Action act, bool primary = false)
    {
        var b = new Button
        {
            Content = text, MinWidth = 84, Height = 32, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 0, 12, 0),
            Background = primary ? Ink.Gold : Ink.Pit, Foreground = primary ? Ink.Pit : Ink.Bone, BorderBrush = Ink.GoldDim,
        };
        b.Click += (_, _) => act();
        return b;
    }

    void ShowKind()
    {
        string k = (_kind.SelectedItem as ComboBoxItem)?.Tag as string ?? "ftp";
        _ftpOnly.Visibility = k == "ftp" ? Visibility.Visible : Visibility.Collapsed;
        _statusFile.Visibility = k is "ftp" or "lan" ? Visibility.Visible : Visibility.Collapsed;
        _name.IsEnabled = k != "ssh";
        _hint.Text = k switch
        {
            "ftp" => "Needs RebootyMcRealmface on the server. Use the FTP login your host gives you. The address is usually the host's FTP name with :21.",
            "lan" => "Needs RebootyMcRealmface on the server. The address is the server's own folder as this PC opens it: a mapped drive (Z:\\MyServer) or a share (\\\\nas\\share\\MyServer). Windows' own login to it is used; Watchy can ask the mod for a restart through it.",
            "a2s" => "Any Steam-only Valheim server. The address is the server's address and its query port, the game port + 1 (for example 2457). Crossplay servers answer no Steam query: use FTP for them.",
            _ => "Your own Linux machine running the servers and the idle-restart watcher: user@address, with an SSH key this PC can use. One machine only.",
        };
        if (k == "ssh" && _address.Text.Length == 0) _address.Text = _set.Host;
    }

    void Edit(Entry? e)
    {
        _editing = e;
        _error.Text = "";
        string kind = e?.Kind ?? "ftp";
        _kind.SelectedItem = _kind.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == kind);
        _kind.IsEnabled = e == null;
        _name.Text = e?.Realm.Name ?? "";
        _address.Text = e == null ? "" : kind == "ssh" ? e.Address : e.Realm.Address;
        _user.Text = e?.Realm.User ?? "";
        _password.Password = "";
        _path.Text = e?.Realm.Path ?? new RealmSetting().Path;
        _tls.IsChecked = e?.Realm.Tls ?? true;
        ShowKind();
    }

    void Apply()
    {
        string kind = (_kind.SelectedItem as ComboBoxItem)?.Tag as string ?? "ftp";
        string address = _address.Text.Trim();
        if (kind == "ssh")
        {
            if (!Settings.HostOk(address)) { _error.Text = "The SSH target must be a plain user@address or a host name."; return; }
            if (_editing == null && _entries.Any(x => x.Kind == "ssh")) { _error.Text = "There is already an SSH machine. Edit it, or remove it first."; return; }
            var e = _editing ?? new Entry { Kind = "ssh" };
            e.Address = address;
            if (_editing == null) _entries.Insert(0, e);
        }
        else
        {
            int colon = address.LastIndexOf(':');
            bool portOk = colon > 0 && int.TryParse(address[(colon + 1)..], out int port) && port > 0 && port < 65536;
            if (kind == "a2s" && !portOk) { _error.Text = "A Steam query address needs host:queryport (the game port + 1)."; return; }
            if (kind == "lan" && !(address.StartsWith(@"\\", StringComparison.Ordinal) || (address.Length >= 3 && char.IsAsciiLetter(address[0]) && address[1] == ':' && address[2] is '\\' or '/')))
            {
                _error.Text = @"Give the server's folder as this PC opens it: Z:\MyServer or \\nas\share\MyServer."; return;
            }
            if (kind == "ftp" && address.Length == 0) { _error.Text = "Give the FTP host (host or host:port)."; return; }
            if (kind == "ftp" && _user.Text.Trim().Length == 0) { _error.Text = "Give the FTP user."; return; }
            var e = _editing ?? new Entry { Kind = kind, Realm = new RealmSetting { Kind = kind } };
            e.Realm.Kind = kind;
            e.Realm.Name = _name.Text.Trim();
            e.Realm.Address = address;
            if (kind == "lan") e.Realm.Path = _path.Text.Trim().Length > 0 ? _path.Text.Trim() : new RealmSetting().Path;
            if (kind == "ftp")
            {
                e.Realm.User = _user.Text.Trim();
                if (_password.Password.Length > 0) { e.Realm.Password = _password.Password; e.Realm.PasswordProtected = ""; }
                e.Realm.Path = _path.Text.Trim().Length > 0 ? _path.Text.Trim() : new RealmSetting().Path;
                e.Realm.Tls = _tls.IsChecked == true;
                if (e.Realm.Password.Length == 0 && e.Realm.PasswordProtected.Length == 0) { _error.Text = "Give the FTP password."; return; }
            }
            if (_editing == null) _entries.Add(e);
        }
        Refresh();
        Edit(null);
    }

    void Remove()
    {
        if (_list.SelectedItem is not Entry e) return;
        if (MessageBox.Show(this, $"Stop watching this realm?\n\n{e}", "Watchy McRealmface", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _entries.Remove(e);
        Refresh();
        Edit(null);
    }

    void Refresh()
    {
        _list.Items.Clear();
        foreach (var e in _entries) _list.Items.Add(e);
        if (_entries.Count == 0) _list.Items.Add("No realm yet: press Add.");
    }

    void Save()
    {
        _set.Host = _entries.FirstOrDefault(x => x.Kind == "ssh")?.Address ?? "";
        _set.Realms = _entries.Where(x => x.Kind != "ssh").Select(x => x.Realm).ToList();
        foreach (var r in _set.Realms) r.Protect();   // a typed password goes under Windows' protection before anything is written
        _set.SaveOnly(nameof(Settings.Host), nameof(Settings.Realms));   // what this window changes, and nothing else
        Saved = true;
        Close();
    }
}
