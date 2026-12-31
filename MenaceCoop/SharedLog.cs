using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;

namespace MenaceCoop;

// SHARED LOGS: while connected, each game sends its co-op log lines to the others,
// so one player's bug report covers every machine in the session.
//   - Asked once on screen; nothing is sent before a yes. Changeable in the panel.
//   - Private details are masked HERE, before a line leaves this PC.
//   - Small and slow on purpose: 4 KB twice a second, whole lines, and never through
//     CoopNet.Send, so the reload journal, the fog and the game messages never see it.
//   - Files are written on a background thread. Nothing here touches the board.
internal static class SharedLog
{
    internal const string MsgType = "slog";
    internal const string Folder = "MenaceCoop_Logs";

    private const int QueueMax = 256 * 1024;     // kept while waiting
    private const int BacklogMax = 64 * 1024;    // of that, sent from before the connection
    private const int BatchChars = 4096;
    private const float BatchEvery = 0.5f;
    private const float StartDelay = 3f;         // the seats are dealt out first
    private const int LineMax = 4000;
    private const int MessageMax = 60000;
    private const long FileMax = 8L * 1024 * 1024;
    private const double RateChars = 32 * 1024, BurstChars = 128 * 1024;

    // ---- the player's choice -------------------------------------------------
    // A YES COUNTS ONLY ON THE PC IT WAS GIVEN ON. Players copy the settings file to each
    // other; the copy must not answer for the friend. A copied "no" does no harm.
    internal static bool Answered => Sharing || Is("no");
    internal static bool Sharing => Is("yes") && Plugin.ShareLogPc?.Value == ThisPc;

    private static string _thisPc;
    private static string ThisPc
    {
        get
        {
            if (_thisPc != null) return _thisPc;
            string s = "";
            try { s = Environment.MachineName + "|" + Environment.UserName + "|" + Plugin.InstallId?.Value; } catch { }
            using var sha = System.Security.Cryptography.SHA256.Create();
            return _thisPc = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 8);
        }
    }
    private static bool Is(string v) => string.Equals(Plugin.ShareLog?.Value?.Trim(), v, StringComparison.OrdinalIgnoreCase);

    internal static void Choose(bool share)
    {
        Plugin.ShareLog.Value = share ? "yes" : "no";
        Plugin.ShareLogPc.Value = share ? ThisPc : "";
        try { MelonLoader.MelonPreferences.Save(); } catch (Exception e) { Plugin.Logger.LogWarning($"[LOGS] Could not save the choice: {e.Message}"); }
        Plugin.Logger.LogInfo($"[LOGS] Sharing this log with the other players: {(share ? "ON" : "OFF")}");
        if (!share) { ClearQueue(); _tellOff = true; }
    }

    // ---- collecting (any thread) ---------------------------------------------
    private static readonly object _gate = new();
    private static readonly Queue<string> _queue = new();
    private static int _queued;
    private static long _dropped;

    internal static void Line(string level, string text)
    {
        if (text == null || Is("no")) return;
        if (text.Length > LineMax) text = text.Substring(0, LineMax) + " (cut)";
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {level}{text}\n";
        lock (_gate)
        {
            _queue.Enqueue(line);
            _queued += line.Length;
            if (_queued > QueueMax) TrimTo(QueueMax * 3 / 4);
        }
    }

    private static void TrimTo(int max)
    {
        while (_queued > max && _queue.Count > 0) { int n = _queue.Dequeue().Length; _queued -= n; _dropped += n; }
    }

    private static void ClearQueue() { lock (_gate) { _queue.Clear(); _queued = 0; _dropped = 0; } }

    private static string TakeBatch()
    {
        lock (_gate)
        {
            if (_queue.Count == 0) return null;
            var sb = new StringBuilder();
            if (_dropped > 0) { sb.Append($"({_dropped} characters of older log lines were not sent)\n"); _dropped = 0; }
            do { string l = _queue.Dequeue(); _queued -= l.Length; sb.Append(l); }
            while (_queue.Count > 0 && sb.Length + _queue.Peek().Length <= BatchChars);
            return sb.ToString();
        }
    }

    // ---- sending (main thread) -----------------------------------------------
    private static bool _up, _tellOff;
    private static float _upAt, _next;

    internal static void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (now < _next) return;
        _next = now + BatchEvery;
        NoteSecrets();
        bool up = CoopNet.Connected;
        if (up != _up)
        {
            _up = up; _upAt = now;
            if (up) { lock (_gate) TrimTo(BacklogMax); _tellOff = Is("no"); }
        }
        if (!up || now - _upAt < StartDelay || !Answered) return;
#if COOP_DEVTOOLS
        DevTest(now);
#endif
        if (!Sharing)
        {
            if (_tellOff) { _tellOff = false; Post("(this player's game does not share its log)\n"); }
            return;
        }
        // A slow link: the game's own messages go first, the log waits in its queue.
        if (CoopNet.Mode != CoopMode.Host && CoopNet.Outgoing.Count > 40) return;
        string batch = TakeBatch();
        if (batch != null) Post(Mask(batch));
    }

    private static void Post(string text)
    {
        if (CoopNet.Mode == CoopMode.Host) ToClients(Peers.HostSeat, text);
        else CoopNet.Outgoing.Enqueue(new CoopMsg { T = MsgType, From = Peers.LocalSeat, Data = text });
    }

    // Seat by seat: a link that has no seat yet (not admitted) gets nothing.
    private static void ToClients(int from, string text)
    {
        foreach (int seat in Peers.SessionSeats())
            if (seat != Peers.HostSeat && seat != from)
                HostLinks.Enqueue(new CoopMsg { T = MsgType, From = from, To = seat, Data = text });
    }

    // ---- masking -------------------------------------------------------------
    private const RegexOptions Rx = RegexOptions.CultureInvariant;
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[A-Za-z]{2,}", Rx);
    private static readonly Regex UsersDir = new(@"([\\/](?:Users|home)[\\/]+)[^\\/\r\n""'<>|]+", Rx | RegexOptions.IgnoreCase);
    private static readonly Regex LongId = new(@"(?<!\d)\d{17,20}(?!\d)", Rx);          // SteamID64, Steam lobby
    private static readonly Regex ShortSteam = new(@"\[U:1:\d+\]|STEAM_\d:\d:\d+", Rx);
    private static readonly Regex SteamUserDir = new(@"(userdata[\\/]+)\d+", Rx | RegexOptions.IgnoreCase);
    private static readonly Regex Ip4 = new(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d]|\.\d)", Rx);
    private static readonly Regex Ip6 = new(@"(?<![\w:])[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,8}(?![\w:])", Rx);

    // Words that must never leave: everything they were during this run, not only now.
    private static readonly Dictionary<string, string> _secrets = new();
    private static volatile KeyValuePair<Regex, string>[] _secretRx = Array.Empty<KeyValuePair<Regex, string>>();
    private static bool _pcDone;

    private static void Secret(string value, string label)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || _secrets.ContainsKey(value)) return;
        _secrets[value] = label;
        var list = new List<KeyValuePair<Regex, string>>();
        var words = new List<string>(_secrets.Keys);
        words.Sort(LongestFirst);      // the longest first: one may contain another
        foreach (string w in words)
        {
            string p = Regex.Escape(w);
            // A name or a very short password only as a whole word, or it would eat the log.
            if (w.Length < 6 || _secrets[w] is "[user]" or "[pc]") p = @"(?<![A-Za-z0-9])" + p + @"(?![A-Za-z0-9])";
            list.Add(new(new Regex(p, Rx | RegexOptions.IgnoreCase), _secrets[w]));
        }
        _secretRx = list.ToArray();
    }

    private static int LongestFirst(string a, string b) => b.Length - a.Length;

    private static void NoteSecrets()
    {
        if (!_pcDone)
        {
            _pcDone = true;
            try
            {
                Secret(Environment.UserName, "[user]");
                Secret(Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "[user]");
                Secret(Environment.MachineName, "[pc]");
            }
            catch { }
        }
        Secret(Plugin.SessionPassword?.Value, "[password]");
        Secret(Plugin.InstallId?.Value, "[install id]");
        Secret(Plugin.PartnerSteamId?.Value, "[id]");
        string host = Plugin.HostAddress?.Value?.Trim();
        if (host != "127.0.0.1" && host != "localhost") Secret(host, "[address]");
    }

    internal static string Mask(string s)
    {
        foreach (var kv in _secretRx) s = kv.Key.Replace(s, kv.Value);
        s = Email.Replace(s, "[e-mail]");
        s = UsersDir.Replace(s, "$1[user]");
        s = SteamUserDir.Replace(s, "$1[id]");
        s = ShortSteam.Replace(s, "[id]");
        s = LongId.Replace(s, "[id]");
        s = Ip4.Replace(s, MaskIp4);
        // 12:34:56 is a time, not an address: only what really parses as IPv6 goes.
        s = Ip6.Replace(s, MaskIp6);
        return s;
    }

    // Methods, not lambdas: this build has no NullableAttribute for the compiler to put on those.
    private static string MaskIp4(Match m) => m.Value is "127.0.0.1" or "0.0.0.0" ? m.Value : "[IP]";
    private static string MaskIp6(Match m) => m.Value.Length > 3 && System.Net.IPAddress.TryParse(m.Value, out _) ? "[IP]" : m.Value;

    // ---- receiving (main thread) ---------------------------------------------
    private sealed class Peer
    {
        internal double Tokens = BurstChars;
        internal float At, StampAt = -999f;
        internal bool FloodTold;
        internal CoopMode Role;
        internal string File;        // from here on: the file thread only
        internal long Size;
        internal bool Full, Failed;
    }
    private static readonly Dictionary<int, Peer> _peers = new();

    // File work, one piece after the other, never on the game's thread.
    private static readonly Queue<Action> _work = new();
    private static bool _working;
    private static void Io(Action a)
    {
        lock (_work) { _work.Enqueue(a); if (_working) return; _working = true; }
        Task.Run(Drain);
    }
    private static void Drain()
    {
        while (true)
        {
            Action a;
            lock (_work) { if (_work.Count == 0) { _working = false; return; } a = _work.Dequeue(); }
            try { a(); } catch (Exception e) { Plugin.Logger.LogWarning($"[LOGS] {e.Message}"); }
        }
    }

    internal static string Dir => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, Folder);

    // Host: `from` is the seat of the LINK it came in on, never what the message says.
    internal static void HandleOnHost(int from, CoopMsg m)
    {
        if (from <= Peers.HostSeat || !Allow(from, m.Data)) return;
        ToClients(from, m.Data);
        Keep(from, m.Data);
    }

    internal static void HandleOnClient(CoopMsg m)
    {
        if (m.From < 0 || m.From == Peers.LocalSeat || !Allow(m.From, m.Data)) return;
        Keep(m.From, m.Data);
    }

    private static Peer PeerOf(int seat)
    {
        if (!_peers.TryGetValue(seat, out var p)) _peers[seat] = p = new Peer { At = Time.realtimeSinceStartup };
        return p;
    }

    private static bool Allow(int seat, string text)
    {
        if (string.IsNullOrEmpty(text) || seat > 15) return false;
        var p = PeerOf(seat);
        float now = Time.realtimeSinceStartup;
        p.Tokens = Math.Min(BurstChars, p.Tokens + (now - p.At) * RateChars);
        p.At = now;
        if (text.Length <= MessageMax && text.Length <= p.Tokens) { p.Tokens -= text.Length; return true; }
        if (!p.FloodTold)
        {
            p.FloodTold = true;
            Plugin.Logger.LogWarning($"[LOGS] Player {seat + 1} sends more log than allowed; the excess is dropped");
        }
        return false;
    }

    private static void Keep(int seat, string text)
    {
        var p = PeerOf(seat);
        var sb = new StringBuilder(text.Length + 200);
        if (p.Role != CoopNet.Mode)
        {
            p.Role = CoopNet.Mode;
            sb.Append($"=== Player {seat + 1}'s co-op log, sent by their game (private details masked there; times are their PC's clock). This PC was the {(CoopNet.Mode == CoopMode.Host ? "host" : $"guest, player {Peers.LocalSeat + 1}")}. ===\n");
        }
        float now = Time.realtimeSinceStartup;
        if (now - p.StampAt >= 60f) { p.StampAt = now; sb.Append($"--- received at {DateTime.Now:HH:mm:ss} on this PC ---\n"); }
        foreach (char c in text) if (c == '\n' || c == '\t' || !char.IsControl(c)) sb.Append(c);
        string piece = sb.ToString(), file = Path.Combine(Dir, $"player-{seat + 1}.log");
        Io(() => Append(p, file, piece));
    }

    private static void Append(Peer p, string file, string piece)
    {
        if (p.Full || p.Failed) return;
        try
        {
            if (p.File == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                if (File.Exists(file)) File.Move(file, file + ".prev", true);   // the run before
                p.File = file;
            }
            int size = Encoding.UTF8.GetByteCount(piece);
            if (p.Size + size > FileMax) { p.Full = true; piece = "--- this log reached its size limit; the rest is not kept ---\n"; }
            using var f = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            f.Write(Encoding.UTF8.GetBytes(piece));
            p.Size += size;
        }
        catch (Exception e)
        {
            p.Failed = true;
            Plugin.Logger.LogWarning($"[LOGS] Could not write {Path.GetFileName(file)}: {e.Message}");
        }
    }

    // ---- the bug report ------------------------------------------------------
    internal static volatile string ReportStatus = "";
    private static volatile bool _reporting;

    internal static void SaveReport()
    {
        if (_reporting) return;
        _reporting = true;
        ReportStatus = "Saving the bug report...";
        NoteSecrets();
        var sum = new StringBuilder();
        sum.Append($"MenaceCoop bug report, {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        sum.Append($"MenaceCoop {Plugin.PluginVersion}, game build {Plugin.GameFingerprint}\n");
        sum.Append($"This PC: {CoopNet.Mode}, player {Peers.LocalSeat + 1}, connected: {CoopNet.Connected}\n");
        try { foreach (int s in Peers.SessionSeats()) sum.Append($"  in the session: player {s + 1}\n"); } catch { }
        sum.Append($"Turn: {TurnControl.StatusText ?? "none"}\nStatus: {CoopNet.Status}\n");
        sum.Append("\nthis-pc.log: this PC's log. this-pc-previous.log: the run before.\n"
            + "player-N.log: what player N's game sent. A player without a file here did not share a log.\n"
            + "player-N.log.prev: the same from an earlier run.\n");
        string dir = Dir, logDir = MelonLoader.Utils.MelonEnvironment.MelonLoaderDirectory;
        string zip = Path.Combine(dir, $"bug-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        // Behind the pieces still being written, so the report has them.
        Io(() =>
        {
            try
            {
                Directory.CreateDirectory(dir);
                using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                {
                    Add(z, "summary.txt", Mask(sum.ToString()));
                    string latest = Path.Combine(logDir, "Latest.log");
                    if (File.Exists(latest)) Add(z, "this-pc.log", Mask(Tail(latest)));
                    string prev = PreviousLog(Path.Combine(logDir, "Logs"));
                    if (prev != null) Add(z, "this-pc-previous.log", Mask(Tail(prev)));
                    foreach (string f in Directory.GetFiles(dir, "player-*.log*")) Add(z, Path.GetFileName(f), Mask(Tail(f)));
                }
                ReportStatus = $"Saved: UserData\\{Folder}\\{Path.GetFileName(zip)} in the game folder";
                Plugin.Logger.LogInfo($"[LOGS] Bug report saved: {Path.GetFileName(zip)}");
            }
            catch (Exception e)
            {
                ReportStatus = "Could not save the bug report: " + e.Message;
                Plugin.Logger.LogWarning($"[LOGS] Bug report failed: {e.Message}");
            }
            finally { _reporting = false; }
        });
    }

    private static void Add(ZipArchive z, string name, string text)
    {
        using var w = new StreamWriter(z.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    private static string Tail(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (f.Length > FileMax) f.Seek(-FileMax, SeekOrigin.End);
        using var r = new StreamReader(f, Encoding.UTF8);
        return r.ReadToEnd();
    }

    // MelonLoader keeps one file per run, this run's included: the second newest.
    private static int NewestFirst(string a, string b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a));
    private static string PreviousLog(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var files = new List<string>(Directory.GetFiles(dir, "*.log"));
        files.Sort(NewestFirst);
        return files.Count > 1 ? files[1] : null;
    }

#if COOP_DEVTOOLS
    // [MenaceCoop_Dev] SharedLogTest: every machine logs a line full of made-up private
    // details 20 s after connecting, a guest then floods the host for 4 s claiming to be
    // the host, and everybody saves a bug report at 45 s.
    private static bool _said, _saved;
    private static float _flood;
    private static void DevTest(float now)
    {
        if (Plugin.SharedLogTest?.Value != true) return;
        float t = now - _upAt;
        if (!_said && t > 20f)
        {
            _said = true;
            Plugin.Logger.LogInfo($"[LOGS] [DEVTOOLS] SECRETS user={Environment.UserName} pc={Environment.MachineName} "
                + $"home={Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\\x.txt other=C:/Users/Some One/x.txt "
                + $"pw={Plugin.SessionPassword.Value} id={Plugin.InstallId.Value} steam=76561190000000001 lobby=109775240000000001 "
                + "s3=[U:1:1234567] ip4=203.0.113.77:27555 ip6=[2001:db8::7f]:27555 mail=some.one@example.com "
                + "KEEP local=127.0.0.1 time=12:34:56 ver=5.5.8 tile=(10,19)");
        }
        if (CoopNet.Mode != CoopMode.Host && t > 25f && t < 29f && now > _flood)
        {
            _flood = now;
            for (int i = 0; i < 5; i++)
                CoopNet.Outgoing.Enqueue(new CoopMsg { T = MsgType, From = Peers.HostSeat, Data = "FLOOD\u0007\u001b[31m" + new string('x', 50000) + "\n" });
        }
        if (!_saved && t > 45f) { _saved = true; SaveReport(); }
    }
#endif
}
