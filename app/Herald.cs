using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace WatchyMcRealmface;

// The herald: turns each word from the server into the few moments worth a Windows notification.
//   "will restart soon"   the restart watcher says the realm is due and its hall is empty (the 30-minute countdown has
//                         begun), or that it is ready and waiting its turn. Once per countdown; someone joining resets it.
//   "is restarting"       the service is stopping or starting.
//   "is back up"          the service is running again as a new run (its uptime started over). If the stop was too
//                         quick to be seen, this one says "restarted" instead.
//   "has stopped"         it went from running to stopped or failed, outside a restart.
//   "did not come back"   a restart ended with the service failed.
//   "will shut down", "is shutting down"   the same two moments for a shutdown somebody asked for (RebootyMcRealmface 0.2.0).
// The first word after the app starts only sets the baseline: nothing is announced for what was already so.
sealed class Herald
{
    public record Note(string Title, string Text, bool Bad);

    sealed class Seen
    {
        public string State = "";
        public double? UpH;
        public bool Warned, Going;
    }

    static readonly Regex Countdown = new(@"empty for (\d+) of (\d+) min");
    readonly Dictionary<string, Seen> _seen = new();

    public List<Note> Look(IEnumerable<Server> servers)
    {
        var notes = new List<Note>();
        foreach (var s in servers)
        {
            bool known = _seen.TryGetValue(s.Name, out var p);
            var now = new Seen { State = s.State, UpH = s.UpH, Warned = p?.Warned ?? false, Going = p?.Going ?? false };
            bool up = s.State == "active";
            bool planned = up && s.RestartInMin is int;   // RebootyMcRealmface: a restart with warnings, players or not
            bool countdown = planned || up && (s.Verdict.StartsWith("ready") || (s.Verdict.StartsWith("due") && s.Verdict.Contains("empty for")));
            bool newRun = up && p?.State == "active" && p.UpH is double was && s.UpH is double nowUp && nowUp + 0.02 < was;

            if (!known)
            {
                now.Warned = countdown;   // the baseline: already counting down is not news
                _seen[s.Name] = now;
                continue;
            }

            if (countdown && !now.Warned)
            {
                now.Warned = true;
                var m = Countdown.Match(s.Verdict);
                string when = planned ? $"in about {Math.Max(1, s.RestartInMin ?? 1)} min. Players on it are being warned in game"
                    : s.Verdict.StartsWith("ready") ? "as soon as its turn comes"
                    : m.Success ? $"in about {Math.Max(1, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) - int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))} min, if the hall stays empty"
                    : "once the hall has been empty long enough";
                if (planned && s.Plan == "shutdown")
                    notes.Add(new Note($"{s.Name} will shut down", $"A shutdown was asked for, in about {Math.Max(1, s.RestartInMin ?? 1)} min. Players on it are being warned in game.", false));
                else notes.Add(new Note($"{s.Name} will restart soon", (planned ? $"A restart is planned. It restarts {when}." : $"Its hall is empty and a restart is due. It restarts {when}."), false));
            }
            else if (!countdown && up && !s.Verdict.StartsWith("restart"))
                now.Warned = false;   // someone joined, or it is no longer due: a later countdown is news again

            if (!now.Going && (s.State is "deactivating" or "activating" || s.Verdict.StartsWith("restarting") || s.Verdict.StartsWith("shutting down")))
            {
                now.Going = true;
                notes.Add(s.Plan == "shutdown"
                    ? new Note($"{s.Name} is shutting down", "The world is being saved. The server stays down until it is started on its own machine.", false)
                    : new Note($"{s.Name} is restarting", "The world is being saved and the server started again.", false));
            }
            else if (p!.State == "active" && s.State is "inactive" or "failed" && !now.Going)
            {
                now.Going = true;
                notes.Add(new Note($"{s.Name} has stopped", s.State == "failed" ? "The server failed and is not running." : "The server is not running.", true));
            }
            else if (now.Going && s.State == "failed" && p.State is "deactivating" or "activating")
                notes.Add(new Note($"{s.Name} did not come back", "The restart failed: the server is not running.", true));

            if (up && (p!.State != "active" || newRun))
            {
                notes.Add(p!.Going || p.State != "active"
                    ? new Note($"{s.Name} is back up", "The restart is complete. The world may take a minute to load before you can join.", false)
                    : new Note($"{s.Name} restarted", "It restarted and is running again. The world may take a minute to load.", false));
                now.Going = false;
                now.Warned = false;
            }
            _seen[s.Name] = now;
        }
        return notes;
    }

    // ---- the self-test: scripted words in, the notes that must come out ---------------------------------------------

    public static int SelfTest(string outPath)
    {
        static Server S(string state, double? up, string verdict) => new("Hall", state, verdict, up, 1, 0, null);
        var cases = new (string name, Server[] words, string[] want)[]
        {
            ("quiet running hall: no notes", new[] { S("active", 3, "not due"), S("active", 3.01, "not due") }, Array.Empty<string>()),
            ("countdown starts: one warning, not repeated",
                new[] { S("active", 12, "not due"), S("active", 12.1, "due (up 12.1 h), empty for 3 of 30 min"), S("active", 12.2, "due (up 12.2 h), empty for 9 of 30 min") },
                new[] { "Hall will restart soon|in about 27 min" }),
            ("already counting down at start-up: not news", new[] { S("active", 12.3, "due (up 12.3 h), empty for 20 of 30 min"), S("active", 12.4, "due (up 12.4 h), empty for 26 of 30 min") }, Array.Empty<string>()),
            ("ready and waiting its turn: warned",
                new[] { S("active", 12, "due (up 12.0 h), 2 player(s) online"), S("active", 12.6, "ready (up 12.6 h, empty for 31 min), waiting its turn") },
                new[] { "Hall will restart soon|as soon as its turn comes" }),
            ("someone joins, leaves again: warned again",
                new[] { S("active", 12, "due (up 12.0 h), empty for 5 of 30 min"), S("active", 12.1, "due (up 12.1 h), 1 player(s) online"), S("active", 12.4, "due (up 12.4 h), empty for 2 of 30 min") },
                new[] { "Hall will restart soon" }),
            ("full restart seen: restarting, then back up",
                new[] { S("active", 12.5, "due (up 12.5 h), empty for 29 of 30 min"), S("deactivating", null, ""), S("activating", null, ""), S("active", 0.01, "not due: up 0.0 h of 12 h") },
                new[] { "Hall is restarting", "Hall is back up" }),
            ("restart too quick to see: one 'restarted' note", new[] { S("active", 8, "not due"), S("active", 0.05, "not due") }, new[] { "Hall restarted" }),
            ("stopped by hand, then started", new[] { S("active", 4, "not due"), S("inactive", null, "not running (inactive): left alone"), S("inactive", null, ""), S("active", 0.01, "not due") },
                new[] { "Hall has stopped", "Hall is back up" }),
            ("failed restart", new[] { S("active", 12.5, "due"), S("deactivating", null, ""), S("failed", null, "") }, new[] { "Hall is restarting", "Hall did not come back" }),
            ("planned shutdown: said as a shutdown, twice",
                new[] { S("active", 5, "not due"), S("active", 5.1, "planned shutdown at 12:00 (in 5 min): requested by the admin") with { Plan = "shutdown", RestartInMin = 5 },
                        S("deactivating", 5.2, "shutting down now: requested by the admin") with { Plan = "shutdown" } },
                new[] { "Hall will shut down|in about 5 min", "Hall is shutting down|stays down" }),
            ("planned restart with minutes: warned once",
                new[] { S("active", 5, "not due"), S("active", 5.1, "planned restart at 12:00 (in 10 min)") with { Plan = "restart", RestartInMin = 10 }, S("active", 5.2, "planned restart at 12:00 (in 4 min)") with { Plan = "restart", RestartInMin = 4 } },
                new[] { "Hall will restart soon|in about 10 min" }),
            ("stopped hall stays quiet", new[] { S("inactive", null, ""), S("inactive", null, "") }, Array.Empty<string>()),
        };
        int ok = 0;
        var report = new List<string>();
        foreach (var (name, words, want) in cases)
        {
            var h = new Herald();
            var got = new List<Note>();
            foreach (var w in words) got.AddRange(h.Look(new[] { w }));
            bool pass = got.Count == want.Length;
            for (int i = 0; pass && i < want.Length; i++)
            {
                var parts = want[i].Split('|');
                pass = got[i].Title == parts[0] && (parts.Length < 2 || got[i].Text.Contains(parts[1]));
            }
            ok += pass ? 1 : 0;
            report.Add($"   {(pass ? "PASS" : "FAIL")}  {name}" + (pass ? "" : $": got [{string.Join("; ", got.ConvertAll(n => n.Title + " / " + n.Text))}]"));
        }
        report.Add($"RESULT: {(ok == cases.Length ? "PASS" : "FAIL")}, {ok} of {cases.Length} herald checks");
        File.WriteAllLines(outPath, report);
        return ok == cases.Length ? 0 : 1;
    }
}
