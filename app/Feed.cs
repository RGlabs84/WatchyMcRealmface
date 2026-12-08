using System;
using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WatchyMcRealmface;

// Ties ssh.exe to this app's life: Windows ends it the moment this process is gone, however that happens (Exit, a
// crash, Task Manager). Without this a killed app left its ssh link, and the feed on the server, running for up to a
// minute (measured 2026-12-07).
static class ChildJob
{
    [StructLayout(LayoutKind.Sequential)]
    struct Basic { public long ProcessTime, JobTime; public uint LimitFlags; public UIntPtr MinSet, MaxSet; public uint ActiveLimit; public UIntPtr Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)]
    struct Extended { public Basic Basic; public IoCounters Io; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref Extended info, uint size);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    static readonly IntPtr Job = Make();   // never closed by hand: it closes when this process ends, and that is the point

    static IntPtr Make()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return job;
        var info = new Extended();
        info.Basic.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf<Extended>());   // 9 = extended limit information
        return job;
    }

    public static void Hold(Process child)
    {
        try { if (Job != IntPtr.Zero) AssignProcessToJobObject(Job, child.Handle); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }
}

// The heartbeat. One ssh connection stays open; the feed script (watchy-feed.py, carried inside this exe) is sent to
// python3 on the server over that connection and prints one JSON line per beat. Nothing is installed on the server and no
// port is opened: when this app closes, ssh closes, and the script ends at its next line.
// If the link drops it is tried again after 5, 10, 20, 40, then every 60 seconds.
//
// Safety (review of 2026-12-07):
//   - ssh.exe is started by its full path (Windows' own OpenSSH first), never by bare name: a bare name would also be
//     looked for in this app's folder and the current folder, where anyone could have dropped a fake one.
//   - The host comes from the settings file, so it is checked (Settings.HostOk) and passed after "--": it can never be
//     read as an ssh option. The remote command is fixed text plus one number.
//   - This link needs nothing but one command's output, so agent, X11 and port forwarding and local commands are all
//     switched off here, whatever ~/.ssh/config says. BatchMode means an unknown or changed host key fails; it is never
//     accepted silently.
//   - What comes back is not trusted blindly: a line over MaxLine ends the link.
sealed class Feed : ISource
{
    public event Action<string, string>? Word;   // (key, one status line of JSON). Raised on a worker thread.
    public event Action<string, string>? Lost;   // (key, why the link is down, ssh's own reason). Raised on a worker thread.
    public string Key => "ssh:" + _host;
    public string Label => _host.Length > 0 ? _host : "SSH";
    public bool CanRestart => false;   // the server's own idle-restart watcher decides there
    public Task<string> RequestRestart(int minutes) => Task.FromResult("restarts over SSH are the server's watcher's job");
    public Task<string> CancelRestart() => Task.FromResult("restarts over SSH are the server's watcher's job");

    const int MaxLine = 256 * 1024;

    readonly string _host;
    readonly int _beat;
    readonly CancellationTokenSource _stop = new();
    CancellationTokenSource? _nap;
    Process? _ssh;

    static readonly Lazy<string> Script = new(() =>
    {
        using var s = typeof(Feed).Assembly.GetManifestResourceStream("feed.py")!;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd().Replace("\r\n", "\n");
    });

    public Feed(string host, int beatSec) { _host = host; _beat = beatSec; }

    public void Start() => Task.Run(Loop);

    public void Stop()
    {
        _stop.Cancel();
        Kill(_ssh);
    }

    async Task Loop()
    {
        int fails = 0;
        while (!_stop.IsCancellationRequested)
        {
            string why = await RunOnce(() => fails = 0);
            if (_stop.IsCancellationRequested) break;
            fails++;
            Lost?.Invoke(Key, why);
            int wait = Math.Min(60, 5 << Math.Min(fails - 1, 4));
            _nap = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            try { await Task.Delay(wait * 1000, _nap.Token); } catch (OperationCanceledException) { }
        }
    }

    static string? FindSsh()
    {
        string own = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
        if (File.Exists(own)) return own;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (!Path.IsPathFullyQualified(dir)) continue;   // never a relative entry such as "."
                string found = Path.Combine(dir, "ssh.exe");
                if (File.Exists(found)) return found;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    async Task<string> RunOnce(Action gotWord)
    {
        if (_host.Length == 0) return "No server set yet: right-click, Open the settings file, and fill in Host (user@address)";
        if (!Settings.HostOk(_host)) return "the host in the settings file is not a plain name or address";
        string? ssh = FindSsh();
        if (ssh == null) return "ssh.exe was not found (Windows' OpenSSH client is not installed)";
        var psi = new ProcessStartInfo(ssh)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // BatchMode: never stop to ask for a password (the key or the agent answers, or it fails and says so)
        foreach (var a in new[] { "-T", "-a", "-x", "-o", "BatchMode=yes", "-o", "ConnectTimeout=10",
                     "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=2",
                     "-o", "ForwardAgent=no", "-o", "ClearAllForwardings=yes", "-o", "PermitLocalCommand=no", "--", _host,
                     $"python3 -I -u - --stream --names --beat={_beat}" })
            psi.ArgumentList.Add(a);

        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception e) { return "ssh could not be started: " + e.Message; }
        _ssh = p;
        ChildJob.Hold(p);
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) { if (err.Length < 2000) err.AppendLine(e.Data); } };
        p.BeginErrorReadLine();
        string why = "";
        try
        {
            await p.StandardInput.WriteAsync(Script.Value);
            p.StandardInput.Close();
            var line = new StringBuilder();
            var buf = new char[8192];
            while (why.Length == 0)
            {
                var read = p.StandardOutput.ReadAsync(buf, 0, buf.Length);
                var first = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(_beat * 3 + 20), _stop.Token));
                if (first != read) { why = $"no word for {_beat * 3 + 20} seconds"; break; }
                int n = await read;
                if (n == 0) break;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == '\n')
                    {
                        string word = line.ToString().TrimEnd('\r');
                        line.Clear();
                        if (word.StartsWith('{')) { gotWord(); Word?.Invoke(Key, word); }
                    }
                    else if (line.Length < MaxLine) line.Append(buf[i]);
                    else { why = "a status line was too long to be real"; break; }
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { }
        finally { Kill(p); }
        if (why.Length == 0)
        {
            string[] lines;
            lock (err) lines = err.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            why = lines.Length > 0 ? lines[^1] : "the link closed";
        }
        return why.Length > 160 ? why[..160] : why;
    }

    static void Kill(Process? p)
    {
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        try { p.Dispose(); } catch (InvalidOperationException) { }
    }
}
