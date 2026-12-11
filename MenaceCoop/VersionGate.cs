using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MenaceCoop;

// DIFFERENT GAME BUILDS DO NOT PLAY TOGETHER (0.8.1 triage, 2026-12-11).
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

    // ---- the block ----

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
        if (verdict != Verdict.Different)
        {
            _hostStatus = null;
            CoopRunner.ClearBlockWarning();
            return false;
        }

        bool host = CoopNet.Mode == CoopMode.Host;
        string who = Peers.Clean(hello.Name) ?? (host ? "the joining player" : "the host");
        string text = Text(ours, theirs, who);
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
                // Written from THEIR side. A guest with this check has its own text
                // already; this is for one on an older MenaceCoop.
                HostLinks.Refuse(link, new CoopMsg { T = "notice", From = Peers.HostSeat, Data = Text(theirs, ours, Peers.LocalCustomName ?? "the host") });
                _closing.Add((link, Now + LingerSeconds));
            }
            _hostStatus = $"Refused {who}: their game is {Readable(theirs)}, yours is {Readable(ours)} -- update the older one";
            CoopNet.Status = _hostStatus;
        }
        else
        {
            Plugin.Logger.LogError($"[VERSION] BLOCKED: {text}");
            _blockedGeneration = CoopNet.Generation;
            _leaveAt = Now + LingerSeconds;
            CoopNet.Status = text;
        }
        CoopRunner.ShowBlockWarning(text, fresh);
        return true;
    }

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
            // Closing rewrites the status line; with nobody else here, keep the reason.
            if (_hostStatus != null && CoopNet.Mode == CoopMode.Host && HostLinks.Count == 0) CoopNet.Status = _hostStatus;
        }

        if (_blockedGeneration < 0) return;
        if (!GuestBlocked) { _blockedGeneration = -1; return; }   // the player left or tried again themselves
        if (Now < _leaveAt) return;
        string why = CoopNet.Status;
        _blockedGeneration = -1;
        CoopNet.Stop();
        CoopNet.Status = "Disconnected: different game versions -- update MENACE, then join again";
        Plugin.Logger.LogInfo($"[VERSION] Left the session; joining again is possible once the versions match ({why})");
    }
}
