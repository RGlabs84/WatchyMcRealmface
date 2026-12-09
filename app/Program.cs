using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace WatchyMcRealmface;

// Watchy McRealmface: a small always-there window for your Valheim servers.
//   WatchyMcRealmface.exe                       the widget (one copy at a time)
//   WatchyMcRealmface.exe --demo                made-up data, no ssh (to look at it anywhere)
//   WatchyMcRealmface.exe --snapshot out.png    draw the demo to a picture and stop (the build's own look check)
//   WatchyMcRealmface.exe --tray                start hidden in the tray (what "Start with Windows" runs)
//   WatchyMcRealmface.exe --selftest out.txt    check the restart notifications against scripted words; exit 0 PASS, 1 FAIL
// Starting it again while it runs (the desktop icon, say) shows the running one instead of a second copy.
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        bool demo = Array.IndexOf(args, "--demo") >= 0, tray = Array.IndexOf(args, "--tray") >= 0;
        int test = Array.IndexOf(args, "--selftest");
        if (test >= 0 && test + 1 < args.Length) return Herald.SelfTest(args[test + 1]);
        int cc = Array.IndexOf(args, "--copy-check");   // a player's name reaches the clipboard (what the copy icon calls); the clipboard is put back
        if (cc >= 0 && cc + 1 < args.Length)
        {
            string? before = null;
            try { if (Clipboard.ContainsText()) before = Clipboard.GetText(); } catch (System.Runtime.InteropServices.ExternalException) { }
            const string name = "Ragnhild Æsadóttir 龍";
            bool copied = HallCard.CopyText(name);
            string got = "";
            try { got = Clipboard.GetText(); } catch (System.Runtime.InteropServices.ExternalException) { }
            bool ok = copied && got == name;
            if (before != null) HallCard.CopyText(before);
            File.WriteAllLines(args[cc + 1], new[] { (ok ? "PASS  " : "FAIL  ") + $"a name with accents and CJK reaches the clipboard as it is (got '{got}')",
                $"RESULT: {(ok ? "PASS" : "FAIL")}, {(ok ? 1 : 0)} of 1 copy checks" });
            return ok ? 0 : 1;
        }
        int sc = Array.IndexOf(args, "--settings-check");
        if (sc >= 0 && sc + 1 < args.Length) return Settings.Check(args[sc + 1]);
        int qc = Array.IndexOf(args, "--quit-check");   // --quit-check <out.txt> hidden|shown: Exit works, also when the window was never opened
        if (qc >= 0 && qc + 2 < args.Length)
        {
            bool show = args[qc + 2] == "shown";
            string dir = Path.Combine(Path.GetTempPath(), "watchy-quit-check-" + Environment.ProcessId), what = $"quit, {(show ? "window shown" : "started in the tray and never opened")}";
            Directory.CreateDirectory(dir);
            Settings.PathForTest = Path.Combine(dir, "settings.json");
            File.WriteAllText(Settings.FilePath, "{ \"Left\": 120, \"Top\": 80 }");
            string err = "", said;
            var qa = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var w = new MainWindow(Settings.Load(), demo: true, quiet: false);
            if (show) w.Show();
            qa.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { try { w.Leave(); } catch (Exception e) { err = e.GetType().Name; qa.Shutdown(); } });
            qa.Run();
            var kept = Settings.Load();
            bool good = err == "" && kept.Left == 120 && kept.Top == 80;
            said = $"{(good ? "PASS" : "FAIL")}  {what}: {(err == "" ? "no error" : err)}, saved place {kept.Left},{kept.Top} (wanted 120,80)";
            try { Directory.Delete(dir, true); } catch (IOException) { }
            File.WriteAllLines(args[qc + 1], new[] { said });
            return good ? 0 : 1;
        }
        int rs = Array.IndexOf(args, "--realms-snapshot");   // draws the Realms window with made-up realms to a PNG (the look check)
        if (rs >= 0 && rs + 1 < args.Length)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var sample = new Settings { Host = "watcher@192.0.2.10" };
            sample.Realms.Add(new RealmSetting { Kind = "ftp", Name = "Ironvale", Address = "ftp.example.net:21", User = "ironvale", PasswordProtected = "x" });
            sample.Realms.Add(new RealmSetting { Kind = "a2s", Name = "Frostmere", Address = "203.0.113.5:2457" });
            RealmsWindow.Snapshot(sample, args[rs + 1]);
            return 0;
        }
        int cs = Array.IndexOf(args, "--control-snapshot");   // draws the control window and both questions from a status file, to <out>, <out>-reboot, <out>-shutdown
        if (cs >= 0 && cs + 2 < args.Length)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[cs + 1]));
            var s = MainWindow.ReadServer(d.RootElement.GetProperty("servers")[0]);
            string stem = args[cs + 2].EndsWith(".png") ? args[cs + 2][..^4] : args[cs + 2];
            ControlWindow.Picture(new ControlWindow(new LanSource(new RealmSetting { Kind = "lan", Address = @"Z:\Demo" }, 15), s, _ => { }), stem + ".png");
            AskWindow.Snapshot(s, false, stem + "-reboot.png");
            var card = new HallCard(s.Name, true) { Manage = () => { }, Margin = new Thickness(12) };
            card.Update(s, 48, 12);
            ControlWindow.Picture(new Window { Width = 384, Content = card, FontFamily = new FontFamily("Palatino Linotype, Book Antiqua, Georgia, Segoe UI") }, stem + "-card.png");
            AskWindow.Snapshot(s, true, stem + "-shutdown.png");
            return 0;
        }
        int check = Array.IndexOf(args, "--check-sources");   // a test switch: see SourceCheck.cs
        if (check >= 0 && check + 2 < args.Length) return SourceCheck.Run(args, check);
        int snap = Array.IndexOf(args, "--snapshot");
        // Drawn by the CPU, not the graphics card. For a small window that changes a few times a minute this costs
        // nothing to speak of, and it avoids the graphics driver's memory inside this process (measured 2026-12-07:
        // about 140 MB private with hardware drawing).
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // The only animation is the ember's pulse. 15 frames a second is plenty for it, and in software every frame
        // redraws the window (measured 2026-12-07: at the default 60 the pulse cost 3.7% of a core).
        System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
            typeof(System.Windows.Media.Animation.Timeline), new FrameworkPropertyMetadata { DefaultValue = 15 });
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (snap >= 0 && snap + 1 < args.Length)
        {
            // --at <seconds>: a fixed moment of the demo (Emberfall's 90-second life: 0-29 counting down, 30-39 stopping, 40-44 starting)
            // --open <n>: which hall is open (-1 none); --backdrop <key>: one of the backdrop pack's
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : ""; }
            if (double.TryParse(Arg("--at"), out double at)) MainWindow.DemoClock = 900000 * 90 + at;
            var look = new Settings();
            if (Arg("--backdrop").Length > 0) look.Backdrop = Arg("--backdrop");
            new MainWindow(look, demo: true, quiet: true).Snapshot(args[snap + 1], int.TryParse(Arg("--open"), out int open) ? open : 0);
            return 0;
        }
        using var one = new Mutex(true, "WatchyMcRealmface.single", out bool first);
        using var showMe = new EventWaitHandle(false, EventResetMode.AutoReset, MainWindow.ShowSignal);
        if (!first)
        {
            if (!tray) showMe.Set();   // ask the running copy to come forward
            return 0;
        }
        var window = new MainWindow(Settings.Load(), demo, quiet: false);
        window.ListenForShow(showMe);
        if (!tray) window.Show();
        return app.Run();
    }
}

// %APPDATA%\WatchyMcRealmface\settings.json. Host is the ssh target (user@address or a name from ~/.ssh/config).
// It starts empty: no server address is built into the app. Set it once (right-click, "Open the settings file").
sealed class Settings
{
    public string Host { get; set; } = "";
    public int BeatSec { get; set; } = 15;
    public bool Topmost { get; set; } = true;
    public bool Notify { get; set; } = true;
    public string Backdrop { get; set; } = "aurora-fjord";   // one of MainWindow.Backdrops, or "none"
    public List<RealmSetting> Realms { get; set; } = new();   // extra realms: RebootyMcRealmface over FTP, or a Steam query port   // Windows notifications when a realm is about to restart, restarts, is back
    public double? Left { get; set; }
    public double? Top { get; set; }

    internal static string? PathForTest;   // --settings-check only
    public static string FilePath => PathForTest ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WatchyMcRealmface", "settings.json");

    // --settings-check <out.txt>: a hand edit made while the app runs survives the app's own saves. Exit 0 PASS, 1 FAIL.
    public static int Check(string outPath)
    {
        var lines = new List<string>(); int fail = 0;
        void Ok(bool ok, string what) { lines.Add((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fail++; }
        string dir = Path.Combine(Path.GetTempPath(), "watchy-settings-check-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        PathForTest = Path.Combine(dir, "settings.json");
        try
        {
            var app = Load();                                   // the app starts: no file yet, so it writes one with no host
            Ok(File.Exists(FilePath) && app.Host == "", "a first start writes a file with no host");
            File.WriteAllText(FilePath, File.ReadAllText(FilePath).Replace("\"Host\": \"\"", "\"Host\": \"watcher@192.0.2.10\""));   // the person edits it
            app.Left = 120; app.Top = 80; app.SaveOnly(nameof(Left), nameof(Top));          // then moves the window
            app.Notify = false; app.SaveOnly(nameof(Notify));                                // and turns notifications off
            var now = Load();
            Ok(now.Host == "watcher@192.0.2.10", $"the hand-typed host survives a window move and a toggle (host '{now.Host}')");
            Ok(now.Left == 120 && now.Top == 80 && !now.Notify, "the move and the toggle are saved too");
            File.WriteAllText(FilePath, "{ \"Host\": \"half-typed");                       // a file mid-edit that will not parse
            app.SaveOnly(nameof(Left));
            Ok(File.ReadAllText(FilePath) == "{ \"Host\": \"half-typed", "a file that will not parse is left alone");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } PathForTest = null; }
        lines.Add($"RESULT: {(fail == 0 ? "PASS" : "FAIL")}, {lines.Count - fail} of {lines.Count} settings checks");
        File.WriteAllLines(outPath, lines);
        return fail == 0 ? 0 : 1;
    }

    // the host goes on ssh's command line: plain names only, and never something that could be read as an option
    public static bool HostOk(string h) => Regex.IsMatch(h ?? "", @"^[A-Za-z0-9_][A-Za-z0-9_.@-]{0,120}$");

    public static Settings Load()
    {
        Settings s;
        // carried over from the app's first name (Heimdall's Watch), once
        string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeimdallsWatch", "settings.json");
        if (PathForTest == null && !File.Exists(FilePath) && File.Exists(old))
            try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.Copy(old, FilePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { s = new Settings(); }
        if (!HostOk(s.Host)) s.Host = "";
        s.BeatSec = Math.Clamp(s.BeatSec, 5, 300);
        s.Realms ??= new();
        bool moved = false;
        foreach (var r in s.Realms) moved |= r.Protect();   // a typed-in password goes under Windows' protection at once
        if (moved) s.Save();
        if (!File.Exists(FilePath)) s.Save();   // so there is a file to open and edit
        return s;
    }

    // Write only the named settings, over what the file holds NOW: a hand edit made while the app runs (the host, the realms)
    // is never written over by a window move or a menu toggle (owner, 2026-12-08: "now its overwritting itself").
    // A file that will not parse is left alone: better a lost window position than a lost hand edit.
    public void SaveOnly(params string[] names)
    {
        try
        {
            System.Text.Json.Nodes.JsonObject file;
            if (File.Exists(FilePath))
            {
                try { file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath)) as System.Text.Json.Nodes.JsonObject ?? new(); }
                catch (JsonException) { return; }
            }
            else file = new();
            var mine = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(this))!.AsObject();
            foreach (var n in names) file[n] = mine[n]?.DeepClone();
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // The whole file: only for a new file, and for passwords moved under Windows' protection at load.
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
