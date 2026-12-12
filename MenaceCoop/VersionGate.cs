using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MenaceCoop;

// DIFFERENT GAME BUILDS DO NOT PLAY TOGETHER (0.8.1 triage, 2026-12-11), AND
// DIFFERENT VERSIONS OF THIS MOD ONLY WHEN BOTH SIDES ALLOW IT (user, 2026-12-12:
// v5.3.0-v5.4.0 build other maps than v5.4.1). The setting AllowDifferentModVersions,
// off by default, lets a different mod version in, with a red warning. Each side
// judges for itself, so both need it; a side older than v5.4.1 has no check.
// The game version has no such setting.
//
// Until v5.4.0 a mismatch was only reported: the host still sent its save and
// both still entered missions, on builds whose rules and data differ. Now the
// session is refused at the "hello", before the player gets a seat. No seat
// means no save sync, no mission entry, no reload and no live mirror, and at 3-4
// players the others play on undisturbed.
//
//   host   refuses that LINK (HostLinks.Refuse): nothing is sent to or taken from
//          it, and it is closed after LingerSeconds.
//   guest  ignores the host from its hello on, then disconnects. Judged on its own,
//          so it also holds against a host on an older MenaceCoop.
//
// Nothing is remembered about the PLAYER: after updating, joining again is a new
// hello and a new verdict.
//
// ONLY A PROVEN DIFFERENCE BLOCKS. Both version strings must be readable and
// different. A version that is missing or unreadable ("unknown", an older mod that
// sends none) is logged and let in: it proves nothing, and the builds may match.
// The metadata size after '|' never blocks either; same version with another size
// keeps the old warning.
internal static class VersionGate
{
    internal enum Verdict { Match, Different, Unreadable, SizeOnly }

    // Long enough for both hellos and the refusal notice to arrive.
    private const float LingerSeconds = 2f;

    // ---- the comparison (no engine types: testable outside the game) ----

    private static readonly Regex VersionShape = new(@"^v?\d+\.\d+[0-9A-Za-z.+\-]{0,30}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // "v0.8.1+23859|16077224" -> "v0.8.1+23859"; null when it is not a version.
    // Also keeps a partner's arbitrary text off the screen.
    internal static string Readable(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return null;
        int bar = fingerprint.IndexOf('|');
        string v = (bar >= 0 ? fingerprint.Substring(0, bar) : fingerprint).Trim();
        return VersionShape.IsMatch(v) ? v : null;
    }

    internal static Verdict Compare(string ours, string theirs)
    {
        string a = Readable(ours), b = Readable(theirs);
        if (a == null || b == null) return Verdict.Unreadable;
        if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return Verdict.Different;
        return string.Equals(ours.Trim(), theirs.Trim(), StringComparison.OrdinalIgnoreCase) ? Verdict.Match : Verdict.SizeOnly;
    }

    internal static string Text(string ours, string theirs, string who) =>
        $"DIFFERENT GAME VERSIONS -- you have {Readable(ours)}, {who} has {Readable(theirs)}. "
        + "Co-op is blocked until they match: update MENACE in Steam on the older one, restart the game and connect again.";

    // ---- different versions of this mod ----

    internal const string SettingLabel = "Allow different mod versions";

    private static string ModText(string ours, string theirs, string who)
    {
        string a = Readable(ours) ?? "an unknown version", b = Readable(theirs) ?? "an unknown version";
        string fix = "Install the same version on both: the older one must update";
        if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) && va != vb)
            fix = va < vb ? $"YOU must update the co-op mod to {b}" : $"{who} must update the co-op mod to {a}";
        return $"DIFFERENT CO-OP MOD VERSIONS -- you have {a}, {who} has {b}. Not connected, because the maps can differ. "
            + $"{fix}, restart the game and connect again. "
            + $"(To connect anyway, turn on \"{SettingLabel}\" in the co-op panel on both computers; it exists from v5.4.1 on.)";
    }

    private static bool RefuseModVersion(CoopMsg hello)
    {
        string ours = Plugin.ReportedVersion, theirs = hello.Ver;
        if (ours == theirs) return false;
        if (Plugin.AllowDifferentModVersions.Value)
        {
            Plugin.Logger.LogWarning($"[VERSION] Mod versions differ (ours {ours}, partner's {theirs}) -- let in by the setting AllowDifferentModVersions");
            return false;
        }
        string who = Who(hello);
        Block(hello, ModText(ours, theirs, who), ModText(theirs, ours, Peers.LocalCustomName ?? "the host"),
            $"Refused {who}: their co-op mod is {Readable(theirs) ?? "unknown"}, yours is {ours} -- update the older one",
            "Disconnected: different co-op mod versions -- update the older one, then join again");
        return true;
    }

    // ---- the block ----

    // Prm of the host's "notice" that goes with a refusal. Older versions ignore it.
    internal const int RefusalMark = 1;

    private static string _leftStatus;                                     // guest: status line after leaving

    private static readonly HashSet<int> _refusedLinks = new();            // host; link ids are never reused
    private static readonly List<(Link link, float at)> _closing = new();  // host
    private static int _blockedGeneration = -1;                            // guest: the connection attempt that is blocked
    private static float _leaveAt;
    private static float _lastBlockAt = -999f;
    private static string _hostStatus;

    private static float Now => UnityEngine.Time.realtimeSinceStartup;

    // Tied to the connection attempt: pressing Disconnect or Join starts a new
    // generation, so a block can never carry over into the next try.
    private static bool GuestBlocked => _blockedGeneration == CoopNet.Generation;

    // Peers.Accept: is this message from a session we have refused?
    internal static bool Discard(CoopMsg m)
        => CoopNet.Mode == CoopMode.Host ? m.ViaLink > 0 && _refusedLinks.Contains(m.ViaLink) : GuestBlocked;

    // On a hello, before anything else is done with it. True = refused.
    internal static bool Refuse(CoopMsg hello)
    {
        string ours = Plugin.GameFingerprint, theirs = hello.GVer;
        var verdict = Compare(ours, theirs);
        if (verdict == Verdict.Unreadable)
            Plugin.Logger.LogWarning($"[VERSION] Cannot compare game versions (ours '{ours}', partner's '{theirs ?? "none sent"}') -- NOT blocking. Check by hand that both run the same MENACE build.");
        if (verdict == Verdict.Different)
        {
            string who = Who(hello);
            Block(hello, Text(ours, theirs, who), Text(theirs, ours, Peers.LocalCustomName ?? "the host"),
                $"Refused {who}: their game is {Readable(theirs)}, yours is {Readable(ours)} -- update the older one",
                "Disconnected: different game versions -- update MENACE, then join again");
            return true;
        }
        if (RefuseModVersion(hello)) return true;

        _hostStatus = null;
        CoopRunner.ClearBlockWarning();
        return false;
    }

    private static string Who(CoopMsg hello)
        => Peers.Clean(hello.Name) ?? (CoopNet.Mode == CoopMode.Host ? "the joining player" : "the host");

    // `forThem` is written from THEIR side. A guest with this check has its own text
    // already; it is for one on an older MenaceCoop, or one whose setting lets us in.
    private static void Block(CoopMsg hello, string text, string forThem, string hostStatus, string leftStatus)
    {
        bool host = CoopNet.Mode == CoopMode.Host;
        // An older guest retries every 5 s; a banner the player has closed stays
        // closed through that, but a later attempt shows it again.
        bool fresh = !host || Now - _lastBlockAt > 30f;
        _lastBlockAt = Now;
        if (host)
        {
            Plugin.Logger.LogError($"[VERSION] REFUSED link {hello.ViaLink}: {text}");
            _refusedLinks.Add(hello.ViaLink);
            var link = HostLinks.ById(hello.ViaLink);
            if (link != null)
            {
                HostLinks.Refuse(link, new CoopMsg { T = "notice", From = Peers.HostSeat, Prm = RefusalMark, Data = forThem });
                _closing.Add((link, Now + LingerSeconds));
            }
            _hostStatus = hostStatus;
            CoopNet.Status = _hostStatus;
            CoopRunner.ShowBlockWarning(text, fresh);
        }
        else
        {
            Plugin.Logger.LogError($"[VERSION] BLOCKED: {text}");
            BlockGuest(text, leftStatus);
        }
    }

    private static void BlockGuest(string text, string leftStatus)
    {
        _blockedGeneration = CoopNet.Generation;
        _leaveAt = Now + LingerSeconds;
        _leftStatus = leftStatus;
        CoopNet.Status = text;
        CoopRunner.ShowBlockWarning(text, true);
    }

    // Guest: our own check let the host in, the host's check refused us. Without this
    // the closed connection would be retried every 5 s with no word on screen.
    internal static void OnRefusedByHost(string text)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        Plugin.Logger.LogError($"[VERSION] REFUSED BY HOST: {text}");
        BlockGuest(text, "Disconnected: the host refused a different version -- see the message, then join again");
    }

#if COOP_DEVTOOLS
    internal static int AllowAfterRefusals;   // -coop_allowmodver N: turn the setting on after N refusals
    internal static bool LeftAfterRefusal;    // the dev autopilot must not go on alone and start a battle
#endif

    // Every frame, main thread, from CoopRunner.
    internal static void Tick()
    {
        for (int i = _closing.Count - 1; i >= 0; i--)
        {
            if (Now < _closing[i].at) continue;
            var link = _closing[i].link;
            _closing.RemoveAt(i);
            HostLinks.CloseRefused(link);
            Plugin.Logger.LogInfo($"[VERSION] Closed refused link {link.Id}; they can join again once the versions match");
#if COOP_DEVTOOLS
            if (AllowAfterRefusals > 0 && --AllowAfterRefusals == 0)
            {
                Plugin.AllowDifferentModVersions.Value = true;
                Plugin.Logger.LogInfo("[DEVTOOLS] AllowDifferentModVersions turned ON");
            }
#endif
            // Closing rewrites the status line; with nobody else here, keep the reason.
            if (_hostStatus != null && CoopNet.Mode == CoopMode.Host && HostLinks.Count == 0) CoopNet.Status = _hostStatus;
        }

        if (_blockedGeneration < 0) return;
        if (!GuestBlocked) { _blockedGeneration = -1; return; }   // the player left or tried again themselves
        if (Now < _leaveAt) return;
        string why = CoopNet.Status;
        _blockedGeneration = -1;
        CoopNet.Stop();
        CoopNet.Status = _leftStatus;
#if COOP_DEVTOOLS
        LeftAfterRefusal = true;
#endif
        Plugin.Logger.LogInfo($"[VERSION] Left the session; joining again is possible once the versions match ({why})");
    }
}
