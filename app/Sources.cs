using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WatchyMcRealmface;

// Where word comes from. Every source hands the window the same JSON shape (the SSH feed's: {"at","limits","servers":[...]}),
// so the cards, the herald and the tray never need to know which kind it was.
interface ISource
{
    string Key { get; }                 // unique per source, used to keep each source's realms apart
    string Label { get; }               // shown when the source has never answered
    bool CanRestart { get; }            // can this source ask the server to restart (RebootyMcRealmface over FTP)
    event Action<string, string>? Word; // (key, json)
    event Action<string, string>? Lost; // (key, why)
    void Start();
    void Stop();
    Task<string> RequestRestart(int minutes);   // "" on success, else why not
    Task<string> CancelRestart();
}

// One realm in settings.json "Realms": a server running RebootyMcRealmface (Kind "ftp") or any Valheim server's Steam query port
// (Kind "a2s"). Passwords are kept with Windows' own per-user protection (DPAPI): type one in "Password" and the app moves it
// into "PasswordProtected" and clears the plain text the next time it starts.
sealed class RealmSetting
{
    public string Kind { get; set; } = "ftp";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";       // ftp: host or host:port; a2s: host:queryport (game port + 1)
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string PasswordProtected { get; set; } = "";
    public string Path { get; set; } = "/BepInEx/config/RebootyMcRealmface/status.json";
    public bool Tls { get; set; } = true;            // FTPS (explicit TLS); turn off only for a host without it

    public bool Protect()
    {
        if (Password.Length == 0) return false;
        PasswordProtected = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Password), Salt, DataProtectionScope.CurrentUser));
        Password = "";
        return true;
    }

    public string Secret()
    {
        if (Password.Length > 0) return Password;
        if (PasswordProtected.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(PasswordProtected), Salt, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }

    static readonly byte[] Salt = Encoding.UTF8.GetBytes("WatchyMcRealmface.realm");
}

// ---- RebootyMcRealmface's status file, read over FTP or FTPS ----------------------------------------------------------

#pragma warning disable SYSLIB0014 // FtpWebRequest is obsolete but is .NET's only FTP client, and FTP is what rented hosts give
sealed class FtpSource : ISource
{
    readonly RealmSetting _r;
    readonly int _beat;
    readonly CancellationTokenSource _stop = new();
    public event Action<string, string>? Word, Lost;

    public FtpSource(RealmSetting r, int beatSec) { _r = r; _beat = Math.Max(10, beatSec); }
    public string Key => "ftp:" + _r.Address + _r.Path;
    public string Label => _r.Name.Length > 0 ? _r.Name : _r.Address;
    public bool CanRestart => true;

    public void Start() => Task.Run(Loop);
    public void Stop() => _stop.Cancel();

    async Task Loop()
    {
        string last = "";
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                string json = await Download(_r.Path);
                if (json.Length > 256 * 1024) throw new InvalidDataException("the status file is too big to be real");
                if (!json.TrimStart().StartsWith('{')) throw new InvalidDataException("the status file is not JSON");
                // the mod writes "at" every beat; a file that has stopped changing means the server is down or the mod is off
                string stamp = StampOf(json);
                if (stamp.Length > 0 && DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                    && (DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds > Math.Max(120, _beat * 6))
                    Lost?.Invoke(Key, $"{Label}: the status file is {(DateTime.UtcNow - at.ToUniversalTime()).TotalMinutes:0} min old (server down?)");
                else
                    Word?.Invoke(Key, Named(json));
                last = json;
            }
            catch (Exception e) when (e is WebException or IOException or InvalidDataException or UriFormatException or NotSupportedException)
            {
                Lost?.Invoke(Key, $"{Label}: {Short(e)}");
            }
            try { await Task.Delay(_beat * 1000, _stop.Token); } catch (OperationCanceledException) { }
        }
    }

    // a Name in settings wins over the server's own name
    string Named(string json)
    {
        if (_r.Name.Length == 0) return json;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json);
            if (node?["servers"] is System.Text.Json.Nodes.JsonArray a && a.Count == 1 && a[0] is System.Text.Json.Nodes.JsonObject o) o["name"] = _r.Name;
            return node?.ToJsonString() ?? json;
        }
        catch (JsonException) { return json; }
    }

    static string StampOf(string json)
    {
        try { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty("at", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : ""; }
        catch (JsonException) { return ""; }
    }

    Uri Url(string path)
    {
        string host = _r.Address.Contains("://") ? _r.Address : "ftp://" + _r.Address;
        return new Uri(new Uri(host.TrimEnd('/') + "/"), path.TrimStart('/'));
    }

    FtpWebRequest Make(string path, string method)
    {
        var q = (FtpWebRequest)WebRequest.Create(Url(path));
        q.Method = method;
        q.Credentials = new NetworkCredential(_r.User, _r.Secret());
        q.EnableSsl = _r.Tls;
        q.UsePassive = true;
        q.UseBinary = true;
        q.KeepAlive = false;
        q.Timeout = 15000;
        q.ReadWriteTimeout = 15000;
        return q;
    }

    async Task<string> Download(string path)
    {
        var q = Make(path, WebRequestMethods.Ftp.DownloadFile);
        using var resp = (FtpWebResponse)await q.GetResponseAsync();
        using var s = resp.GetResponseStream();
        using var r = new StreamReader(s, Encoding.UTF8);
        var buf = new char[256 * 1024 + 1];
        int n = await r.ReadBlockAsync(buf, 0, buf.Length);
        return new string(buf, 0, n);
    }

    async Task<string> Upload(string name, string body)
    {
        try
        {
            string dir = _r.Path.Contains('/') ? _r.Path[..(_r.Path.LastIndexOf('/') + 1)] : "/";
            var q = Make(dir + name, WebRequestMethods.Ftp.UploadFile);
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            q.ContentLength = bytes.Length;
            using (var s = await q.GetRequestStreamAsync()) await s.WriteAsync(bytes);
            using var resp = (FtpWebResponse)await q.GetResponseAsync();
            return "";
        }
        catch (Exception e) when (e is WebException or IOException or UriFormatException) { return Short(e); }
    }

    // the mod reads these two files (RebootyMcRealmface Restarter.RequestFile / CancelFile) and decides; it warns players itself
    public Task<string> RequestRestart(int minutes) => Upload("restart-request.txt", minutes.ToString(CultureInfo.InvariantCulture));
    public Task<string> CancelRestart() => Upload("restart-cancel.txt", "cancel");

    static string Short(Exception e)
    {
        string m = e is WebException w && w.Response is FtpWebResponse f ? f.StatusDescription?.Trim() ?? e.Message : e.Message;
        return m.Length > 120 ? m[..120] : m;
    }
}
#pragma warning restore SYSLIB0014

// ---- any Valheim server's Steam query port (A2S): up or not, players, and RebootyMcRealmface's rules if it has them ----

sealed class A2sSource : ISource
{
    readonly RealmSetting _r;
    readonly int _beat;
    readonly CancellationTokenSource _stop = new();
    public event Action<string, string>? Word;
    // a query port that does not answer is shown as an unreachable realm (a Word), never as the whole watch going silent
    event Action<string, string>? ISource.Lost { add { } remove { } }

    public A2sSource(RealmSetting r, int beatSec) { _r = r; _beat = Math.Max(10, beatSec); }
    public string Key => "a2s:" + _r.Address;
    public string Label => _r.Name.Length > 0 ? _r.Name : _r.Address;
    public bool CanRestart => false;
    public Task<string> RequestRestart(int minutes) => Task.FromResult("a Steam query cannot restart a server");
    public Task<string> CancelRestart() => Task.FromResult("a Steam query cannot restart a server");

    public void Start() => Task.Run(Loop);
    public void Stop() => _stop.Cancel();

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var (name, players) = await Info();
                var rules = await Rules();
                Word?.Invoke(Key, Json(name, players, rules));
            }
            catch (Exception e) when (e is SocketException or TimeoutException or InvalidDataException or FormatException or ArgumentException)
            {
                // a server that does not answer is shown as a realm that cannot be seen, not as the whole watch going blind
                Word?.Invoke(Key, JsonSerializer.Serialize(new
                {
                    at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    servers = new[] { new { name = Label, state = "unreachable", verdict = $"no answer from the query port ({Short(e)})" } },
                }));
            }
            try { await Task.Delay(_beat * 1000, _stop.Token); } catch (OperationCanceledException) { }
        }
    }

    string Json(string name, int players, Dictionary<string, string> rules)
    {
        double? D(string k) => rules.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        int? rs = D("rb_rs") is double r && r >= 0 ? (int)r : null;
        var server = new Dictionary<string, object?>
        {
            ["name"] = _r.Name.Length > 0 ? _r.Name : name,
            ["state"] = rules.ContainsKey("rb_rs") && rules["rb_rs"] == "0" ? "deactivating" : "active",
            ["verdict"] = rs is int m ? $"planned restart in {m} min" : "",
            ["players"] = players,
        };
        if (D("rb_up") is double up) server["upH"] = up;
        if (D("rb_mem") is double mem) server["memGB"] = mem;
        if (rs != null) server["restartInMin"] = rs;
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), ["servers"] = new[] { server } });
    }

    IPEndPoint Target()
    {
        string a = _r.Address.Trim();
        int colon = a.LastIndexOf(':');
        if (colon <= 0) throw new FormatException("the a2s address needs host:queryport");
        int port = int.Parse(a[(colon + 1)..], CultureInfo.InvariantCulture);
        string host = a[..colon];
        var ip = IPAddress.TryParse(host, out var p) ? p : Array.Find(Dns.GetHostAddresses(host), x => x.AddressFamily == AddressFamily.InterNetwork)
                 ?? throw new FormatException("no IPv4 address for " + host);
        return new IPEndPoint(ip, port);
    }

    static readonly byte[] Head = { 0xFF, 0xFF, 0xFF, 0xFF };

    async Task<byte[]> Ask(byte[] query)
    {
        using var u = new UdpClient(AddressFamily.InterNetwork);
        var to = Target();
        await u.SendAsync(query, query.Length, to);
        var got = u.ReceiveAsync();
        if (await Task.WhenAny(got, Task.Delay(3000)) != got) throw new TimeoutException("timed out");
        byte[] b = (await got).Buffer;
        if (b.Length < 5 || b[0] != 0xFF || b[1] != 0xFF || b[2] != 0xFF || b[3] != 0xFF) throw new InvalidDataException("not an A2S answer (split packets are not read)");
        return b;
    }

    async Task<(string name, int players)> Info()
    {
        var q = new List<byte>(Head) { 0x54 };
        q.AddRange(Encoding.ASCII.GetBytes("Source Engine Query\0"));
        byte[] b = await Ask(q.ToArray());
        if (b[4] == 0x41 && b.Length >= 9) { q.AddRange(b[5..9]); b = await Ask(q.ToArray()); }   // challenge, then ask again
        if (b[4] != 0x49) throw new InvalidDataException("unexpected info answer");
        int i = 6;   // header, 'I', protocol
        string name = Str(b, ref i); Str(b, ref i); Str(b, ref i); Str(b, ref i);   // name, map, folder, game
        i += 2;      // app id
        if (i >= b.Length) throw new InvalidDataException("short info answer");
        return (name.Length > 40 ? name[..40] : name, b[i]);
    }

    async Task<Dictionary<string, string>> Rules()
    {
        var rules = new Dictionary<string, string>();
        try
        {
            byte[] q = { 0xFF, 0xFF, 0xFF, 0xFF, 0x56, 0xFF, 0xFF, 0xFF, 0xFF };
            byte[] b = await Ask(q);
            if (b[4] == 0x41 && b.Length >= 9) { Array.Copy(b, 5, q, 5, 4); b = await Ask(q); }
            if (b[4] != 0x45 || b.Length < 7) return rules;
            int n = b[5] | (b[6] << 8), i = 7;
            for (int k = 0; k < n && k < 200 && i < b.Length; k++)
            {
                string key = Str(b, ref i), val = Str(b, ref i);
                if (key.StartsWith("rb_", StringComparison.Ordinal)) rules[key] = val.Length > 20 ? val[..20] : val;   // only the mod's own
            }
        }
        catch (Exception e) when (e is TimeoutException or InvalidDataException or SocketException) { }   // no rules is fine
        return rules;
    }

    static string Str(byte[] b, ref int i)
    {
        int start = i;
        while (i < b.Length && b[i] != 0) i++;
        string s = Encoding.UTF8.GetString(b, start, Math.Min(i, b.Length) - start);
        i++;
        return s;
    }

    static string Short(Exception e) => e.Message.Length > 80 ? e.Message[..80] : e.Message;
}
