using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WatchyMcRealmface;

// --check-sources <settings.json> <out.txt> [--request-restart <minutes>]
// The test switch for the realm sources (RebootyMcRealmface's tools/server-scenarios.ps1 uses it): reads the given settings file
// (never the user's own), starts every realm in it once, waits up to 40 s for each to answer, and writes one line per realm:
//   PASS  <kind> <address>: <the first server's name, state, players, upH, memGB, restartInMin>
//   FAIL  <kind> <address>: <why>
// With --request-restart, every FTP and folder realm is then asked for a restart in that many minutes (the file the mod reads), and the
// answer is written as one more line. --set Key=Value sends every such realm a settings request and waits for the server's own answer; --request-shutdown <minutes>
// shuts it down. Both are for throwaway test servers.
// Exit 0 when every realm answered (and every request was sent), 1 otherwise.
static class SourceCheck
{
    public static int Run(string[] args, int at)
    {
        string settingsPath = args[at + 1], outPath = args[at + 2];
        int req = Array.IndexOf(args, "--request-restart");
        int? minutes = req >= 0 && req + 1 < args.Length && int.TryParse(args[req + 1], out int m) ? m : null;
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : ""; }
        string set = Arg("--set"), down = Arg("--request-shutdown");
        var lines = new List<string>();
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath)) ?? new Settings(); }
        catch (Exception e) { File.WriteAllText(outPath, $"FAIL  settings: {e.Message}\n"); return 1; }
        var sources = new List<(RealmSetting r, ISource src)>();
        foreach (var r in s.Realms ?? new())
        {
            if (r.Kind.Equals("ftp", StringComparison.OrdinalIgnoreCase)) sources.Add((r, new FtpSource(r, Math.Max(10, s.BeatSec))));
            else if (r.Kind.Equals("lan", StringComparison.OrdinalIgnoreCase)) sources.Add((r, new LanSource(r, Math.Max(10, s.BeatSec))));
            else if (r.Kind.Equals("a2s", StringComparison.OrdinalIgnoreCase)) sources.Add((r, new A2sSource(r, Math.Max(10, s.BeatSec))));
        }
        bool allOk = sources.Count > 0;
        foreach (var (r, src) in sources)
        {
            string? got = null, lost = null, latest = null;
            using var done = new ManualResetEventSlim();
            src.Word += (_, json) => { got ??= json; latest = json; done.Set(); };
            src.Lost += (_, why) => { lost ??= why; done.Set(); };
            src.Start();
            done.Wait(TimeSpan.FromSeconds(40));
            if (set.Length == 0) src.Stop();
            string label = $"{r.Kind} {r.Address}";
            if (got != null && Describe(got, out string what, out bool reachable) && reachable) lines.Add($"PASS  {label}: {what}");
            else { lines.Add($"FAIL  {label}: {(got != null ? "answered, but " + Short(got) : lost ?? "no answer in 40 s")}"); allOk = false; }
            if (minutes is int n && src.CanRestart)
            {
                string why = src.RequestRestart(n).GetAwaiter().GetResult();
                lines.Add(why.Length == 0 ? $"PASS  {label}: restart request for {n} min sent" : $"FAIL  {label}: restart request not sent: {why}");
                allOk &= why.Length == 0;
            }
            if (set.Length > 0)
            {
                string id = Guid.NewGuid().ToString("N")[..12], why = src.Drop(ControlWindow.SettingsFile, $"id = {id}\n{set}\n").GetAwaiter().GetResult();
                Answer? a = null;
                for (int i = 0; why.Length == 0 && a == null && i < 60; i++)
                {
                    Thread.Sleep(1000);
                    try { using var d = JsonDocument.Parse(latest ?? "{}"); if (MainWindow.ReadServer(d.RootElement.GetProperty("servers")[0]).Answer is Answer x && x.Id == id) a = x; }
                    catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
                }
                src.Stop();
                lines.Add(a is { Ok: true } ? $"PASS  {label}: settings: the server answered: {string.Join("; ", a.Changed)}"
                    : a != null ? $"FAIL  {label}: settings: the server refused: {string.Join("; ", a.Refused)}" : $"FAIL  {label}: settings: {(why.Length > 0 ? why : "no answer in 60 s")}");
                allOk &= a is { Ok: true };
            }
            if (int.TryParse(down, out int dm))
            {
                string why = src.Drop(ControlWindow.ShutdownFile, dm.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetAwaiter().GetResult();
                lines.Add(why.Length == 0 ? $"PASS  {label}: shutdown request for {dm} min sent" : $"FAIL  {label}: shutdown request not sent: {why}");
                allOk &= why.Length == 0;
            }
        }
        if (sources.Count == 0) lines.Add("FAIL  no realm in the settings file");
        File.WriteAllLines(outPath, lines);
        return allOk ? 0 : 1;
    }

    static bool Describe(string json, out string what, out bool reachable)
    {
        what = ""; reachable = false;
        try
        {
            using var d = JsonDocument.Parse(json);
            var srv = d.RootElement.GetProperty("servers")[0];
            string S(string k) => srv.TryGetProperty(k, out var v) ? v.ToString() : "-";
            string state = S("state");
            reachable = state != "unreachable" && state != "-";
            what = $"name '{S("name")}', state {state}, players {S("players")}, upH {S("upH")}, memGB {S("memGB")}, restartInMin {S("restartInMin")}, verdict '{S("verdict")}'";
            return true;
        }
        catch (Exception) { return false; }
    }

    static string Short(string s) => s.Length > 200 ? s[..200] : s;
}
