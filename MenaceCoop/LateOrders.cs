#if COOP_DEVTOOLS
using System;
using Il2CppMenace.Tactical;
using UnityEngine;

namespace MenaceCoop;

// Test scenario "lateorders" (#105): orders that arrive after a battle has ended on
// this side. Dev builds only.
//   1. Round 3 or later, the first shot relayed outside the players' turn: the guest's
//      battle ends by itself, the way it does when all its squads are lost.
//   2. With its result screen up it asks the host for a shot; the host sends its last
//      relayed one again. The guest must ignore it.
//   3. 12 s later the host ends its battle. On "mend" the guest sends its own last
//      order again, so the host gets a late one too.
// Both result screens stay open meanwhile (HoldScreen). "nothing more to come" is logged
// 12 s after the late order: the errors of 2026-12-12 came 3 to 5 s after the shot.
internal static class LateOrders
{
    private const float Quiet = 12f;
    private static CoopMsg _lastShot, _lastOwn;
    private static bool _leave, _left, _asked, _endAsked, _finished, _resent, _saidQuiet;
    private static float _screenAt = -1f, _ignoredAt = -1f, _resendAt = -1f;

    private static bool On => DebugSync.Has("lateorders") && CoopNet.Connected;
    internal static bool HoldScreen => On && SessionSync.ResultScreenOpen && !_saidQuiet
        && (_screenAt < 0f || Time.realtimeSinceStartup - _screenAt < 90f);

    private static void Say(string s) => Plugin.Logger.LogInfo("[DEBUG] scenario lateorders: " + s);

    private static bool OtherPhase(TacticalManager tm)
    {
        try { return tm != null && tm.GetActiveFactionID() != tm.GetPlayerFaction().GetIndex(); }
        catch { return false; }
    }

    internal static void Sent(CoopMsg m)
    {
        if (!On || _resent) return;
        if (CoopNet.Mode == CoopMode.Host) { if (m.T == "skill" && OtherPhase(TacticalManager.Get())) _lastShot = m.Clone(); }
        else if (m.T == "skill" || (m.T == "move" && _lastOwn?.T != "skill")) _lastOwn = m.Clone();
    }

    internal static void Received(CoopMsg m)
    {
        if (!On) return;
        if (CoopNet.Mode == CoopMode.Host)
        {
            if (m.T == "lateshot")
            {
                if (_lastShot == null) { Say("FAILED: no shot to send again"); return; }
                CoopNet.Send(_lastShot.Clone());
                Say($"sent the last shot '{_lastShot.SkillId}' again");
            }
            else if (m.T == "lateend") _leave = true;
            return;
        }
        if (m.T == "mend") _resendAt = Time.realtimeSinceStartup + 1f;
        if (_left || m.T != "skill") return;
        try
        {
            var tm = TacticalManager.Get();
            if (OtherPhase(tm) && tm.GetRound() >= 3) _leave = true;
        }
        catch { }
    }

    internal static void Ignored(CoopMsg m)
    {
        if (On && _ignoredAt < 0f && (CoopNet.Mode == CoopMode.Host || m.T == "skill")) _ignoredAt = Time.realtimeSinceStartup;
    }

    internal static void Tick()
    {
        if (!On) return;
        float now = Time.realtimeSinceStartup;
        bool host = CoopNet.Mode == CoopMode.Host;
        if (_leave && !_left)
        {
            _left = true;
            try
            {
                var tm = TacticalManager.Get();
                Say($"ending this side's battle at round {tm.GetRound()}");
                tm.Finish(host ? TacticalFinishReason.Leave : TacticalFinishReason.AllPlayerUnitsDead);
                _finished = true;
            }
            catch (Exception e) { Say("FAILED: could not end the battle: " + e.Message); }
        }
        if (!_finished || !SessionSync.ResultScreenOpen) return;
        if (_screenAt < 0f) _screenAt = now;

        if (!host && !_asked && now - _screenAt > 3f) { _asked = true; CoopNet.Send(new CoopMsg { T = "lateshot" }); }
        if (!host && !_resent && _resendAt > 0f && now > _resendAt)
        {
            _resent = true;
            if (_lastOwn == null) Say("FAILED: no own order to send again");
            else { CoopNet.Send(_lastOwn.Clone()); Say($"sent our last order '{_lastOwn.T}' again"); }
        }
        if (_ignoredAt < 0f || now - _ignoredAt < Quiet) return;
        if (host) { if (!_saidQuiet) { _saidQuiet = true; Say("nothing more to come on the host"); } }
        else if (!_endAsked)
        {
            _endAsked = true;
            Say("nothing more to come on the guest");
            CoopNet.Send(new CoopMsg { T = "lateend" });
        }
    }
}
#endif
