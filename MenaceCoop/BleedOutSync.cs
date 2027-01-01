using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.TileEffects;

namespace MenaceCoop;

// A DOWNED SQUAD BLEEDS OUT AFTER THE SAME NUMBER OF ROUNDS ON EVERY PC.
//
// Every machine counts the rounds itself, one per round start. A squad that falls just
// after the host has rolled its round also falls on a client that is still in the round
// before: that client's next round start was already counted, and the squad died for good
// there one round early (run 3p-20261231-203327, player 2).
//
// So the host says in which round a squad fell and what its count is after each round
// start. A client does not count the rounds up to the fall, and takes over the host's
// number where its own differs (a rejoined client starts the count anew). The engine still
// does the counting and the dying: at each round start it works out the rounds left from the
// rounds the effect has been on the tile (m_Lifetime), so that is the number to correct. The
// leader's own count is only the result.
internal static class BleedOutSync
{
    internal const string Msg = "bleed";

    private struct HostCount { internal int Round, Left; internal bool Fell; }
    private static readonly Dictionary<int, HostCount> _host = new();

    // The round being started. Taken at NextRound: the tile effects run inside it.
    private static int _round;

    internal static void OnNextRound(TacticalManager tm)
    {
        int r = tm.GetRound();
        if (r == 0) _host.Clear();   // a new battle
        _round = r + 1;
    }

    // Host: a squad starts to bleed out.
    internal static void Fell(BleedOutTileEffectHandler h)
    {
        var leader = h?.m_Leader;
        if (leader == null) return;
        int idx = DesyncDetector.RosterIndexOfLeader(leader);
        int round = TacticalManager.Get()?.GetRound() ?? 0;
        Plugin.Logger.LogInfo($"[BLEED] Squad #{idx} is down in round {round}, {leader.m_RemainingBleedOutRounds} round(s) left");
        Send(idx, round, leader.m_RemainingBleedOutRounds, fell: true);
    }

    private static void Send(int idx, int round, int left, bool fell)
    {
        if (CoopNet.Mode != CoopMode.Host || idx < 0) return;
        GuestReload.JournalAndSend(new CoopMsg { T = Msg, RId = idx, TX = round, Seed = left, Prm = fell ? 1 : 0 });
    }

    // Client (and a host that resumes a saved battle, from its journal).
    internal static void HandleRemote(CoopMsg m)
        => _host[m.RId] = new HostCount { Round = m.TX, Left = m.Seed, Fell = m.Prm == 1 };

    // False: this round start does not count here.
    internal static bool BeforeRoundStart(BleedOutTileEffectHandler handler, BaseUnitLeader leader, out int idx)
    {
        idx = DesyncDetector.RosterIndexOfLeader(leader);
#if COOP_DEVTOOLS
        if (DebugSync.Has("nobleedfix")) return true;   // count as 5.6.0 does
#endif
        if (!_host.TryGetValue(idx, out var h)) return true;
        int left = leader.m_RemainingBleedOutRounds;
        if (h.Fell)
        {
            if (_round > h.Round) return true;
            Plugin.Logger.LogInfo($"[BLEED] Squad #{idx} fell in the host's round {h.Round}: the start of round {_round} does not count here ({left} left)");
            Align(handler, left);
            return false;
        }
        // What the count must be before this round start to agree with the host after it.
        if (_round > h.Round + 1 && h.Left > 0) return true;   // the host's word is too old
        int want = Math.Max(1, h.Left + Math.Max(-1, h.Round - _round) + 1);
        int was = handler.m_Lifetime;
        if (!Align(handler, want - 1) && want == left) return true;
        Plugin.Logger.LogInfo($"[BLEED] Squad #{idx}: {left} round(s) left here, {want} by the host's count -- corrected (on the tile {was} -> {handler.m_Lifetime})");
        leader.m_RemainingBleedOutRounds = want;
        return true;
    }

    // Make the effect as old as it must be for this many rounds left. True when it was not.
    private static bool Align(BleedOutTileEffectHandler handler, int left)
    {
        var template = handler.m_Template;
        if (template == null) return false;
        int age = template.PermanentlyDieAfterRounds - left;
        if (handler.m_Lifetime == age) return false;
        handler.m_Lifetime = age;
        return true;
    }

    internal static void AfterRoundStart(BleedOutTileEffectHandler handler, BaseUnitLeader leader, int idx)
    {
        int left = leader.m_RemainingBleedOutRounds;
        Plugin.Logger.LogInfo($"[BLEED] Squad #{idx}: {left} round(s) left at the start of round {_round} (on the tile {handler.m_Lifetime} of {handler.m_Template?.PermanentlyDieAfterRounds})");
        if (CoopNet.Mode != CoopMode.Host || GuestReload.LocalCatchingUp) return;
        _host.Remove(idx);   // the saved count has done its work
        Send(idx, _round, left, fell: false);
    }
}

[HarmonyPatch]
internal static class BleedOutPatches
{
    [HarmonyPatch(typeof(TacticalManager), nameof(TacticalManager.NextRound))]
    [HarmonyPrefix]
    private static void RoundRolls(TacticalManager __instance)
    {
        try
        {
            if (__instance.GetRound() == 0) DesyncDetector.FreezeRoster();
            BleedOutSync.OnNextRound(__instance);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BLEED] round start failed: {e.Message}"); }
    }

    [HarmonyPatch(typeof(BleedOutTileEffectHandler), nameof(BleedOutTileEffectHandler.OnAdded))]
    [HarmonyPostfix]
    private static void Down(BleedOutTileEffectHandler __instance)
    {
        try { BleedOutSync.Fell(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BLEED] fall not sent: {e.Message}"); }
    }

    [HarmonyPatch(typeof(BleedOutTileEffectHandler), nameof(BleedOutTileEffectHandler.OnRoundStart))]
    [HarmonyPrefix]
    private static bool CountGate(BleedOutTileEffectHandler __instance, out (BaseUnitLeader leader, int idx) __state)
    {
        __state = default;
        try
        {
            var leader = __instance.m_Leader;
            if (leader == null) return true;
            bool counts = BleedOutSync.BeforeRoundStart(__instance, leader, out int idx);
            if (counts) __state = (leader, idx);
            return counts;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BLEED] count check failed: {e.Message}"); return true; }
    }

    [HarmonyPatch(typeof(BleedOutTileEffectHandler), nameof(BleedOutTileEffectHandler.OnRoundStart))]
    [HarmonyPostfix]
    private static void Counted(BleedOutTileEffectHandler __instance, (BaseUnitLeader leader, int idx) __state)
    {
        if (__state.leader == null) return;
        try { BleedOutSync.AfterRoundStart(__instance, __state.leader, __state.idx); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BLEED] count not sent: {e.Message}"); }
    }
}
