using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.Objectives;

namespace MenaceCoop;

// OBJECTIVE PROGRESS, NOT JUST OUTCOMES (user, 2026-09-25: "do objective progress
// and side missions sync? ... host takes priority").
//
// ObjectiveSync already makes every objective's STATE the host's (primary and
// secondary alike; the guest may not complete or fail one on its own). But the
// counters shown while a mission runs -- "Do not destroy more than 1 structures
// (0/2)", rounds held, units rescued -- are computed from each machine's own
// board, and each objective type keeps its own private counters, so there is no
// one field to copy.
//
// What the player SEES is the HUD text, so that is what is made the host's: the
// host sends each objective's HUD text and progress string whenever either
// changes (polled every 2 s -- cheap, and it catches progress changes that raise
// no event), and on the guest Objective.GetTranslatedHUDText and
// GetProgressAsString return the host's. The second one is the "(0/2)" counter: the
// HUD draws it apart from the text, so with the text alone the guest kept showing
// its own count (#106: evac 0/4 beside the host's 0/2 after losing squads).
// The guest's own counters keep running underneath, but nothing is decided from
// them: completion and failure still come only from the host.
internal static class ObjectiveProgressSync
{
    private static readonly Dictionary<int, string> _sent = new();
    private static readonly Dictionary<int, string> _hostHud = new();
    private static readonly Dictionary<int, string> _hostProg = new();
    private static readonly Dictionary<int, string> _loggedDiff = new();
    private static IntPtr _battle;
    private static float _nextPoll;
    internal static bool Applying;

    private static ObjectiveManager Mgr() => TacticalManager.Get()?.GetMission()?.Objectives;

    private static void ResetIfNewBattle()
    {
        var tm = TacticalManager.Get();
        if (tm == null || _battle == tm.Pointer) return;
        _battle = tm.Pointer; _sent.Clear(); _hostHud.Clear(); _hostProg.Clear(); _loggedDiff.Clear(); _unread.Clear();
    }

    // Host: called every frame from CoopRunner; polls every 2 s.
    internal static void Tick()
    {
        if (!CoopNet.Connected || CoopNet.Mode != CoopMode.Host) return;
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (now < _nextPoll) return;
        _nextPoll = now + 2f;
        try
        {
            if (TacticalManager.Get() == null) return;
            // The guest loads into the battle ~40 s after the host; anything sent
            // before then lands on no objectives and would never be re-sent.
            if (!SessionSync.PartnerBattleConfirmed) return;
            ResetIfNewBattle();
            var mgr = Mgr();
            if (mgr == null) return;
            int n = mgr.GetCount(new Il2CppSystem.Nullable<ObjectiveState>());
            for (int i = 0; i < n; i++)
            {
                var o = mgr.Get(i);
                if (o == null) continue;
                string hud = "", prog = "";
                try { hud = o.GetTranslatedHUDText() ?? ""; } catch { }
                // A read that failed is not an empty counter: send the text alone, and the guest keeps its own count.
                try { prog = o.GetProgressAsString() ?? ""; }
                catch (Exception e)
                {
                    if (_unread.Add(i)) Plugin.Logger.LogWarning($"[OBJ] #{i} counter could not be read: {e.GetType().Name}: {e.Message}");
                    prog = null;
                }
                string payload = prog == null ? hud : hud + "|~|" + prog;   // plain separator: control chars in the JSON payload are a risk
                if (_sent.TryGetValue(i, out var last) && last == payload) continue;
                _sent[i] = payload;
                CoopNet.Send(new CoopMsg { T = "objprog", Prm = i, Data = payload });
                Plugin.Logger.LogInfo($"[OBJ] #{i} progress sent: '{hud}' {prog}");
            }
        }
        catch (Exception e)
        {
            if (!_failLogged) { _failLogged = true; Plugin.Logger.LogWarning($"[OBJ] progress poll failed: {e.GetType().Name}: {e.Message}"); }
        }
    }
    private static bool _failLogged;
    private static readonly HashSet<int> _unread = new();

    internal static void HandleRemote(CoopMsg m)
    {
        if (CoopNet.Mode == CoopMode.Host) return;
        try
        {
            ResetIfNewBattle();
            var mgr = Mgr();
            if (mgr == null) return;
            int n = mgr.GetCount(new Il2CppSystem.Nullable<ObjectiveState>());
            if (m.Prm < 0 || m.Prm >= n) return;
            var o = mgr.Get(m.Prm);
            if (o == null) return;
            string data = m.Data ?? "";
            int sep = data.IndexOf("|~|");
            string hud = sep < 0 ? data : data.Substring(0, sep);
            string prog = sep < 0 ? null : data.Substring(sep + 3);
            _hostHud[m.Prm] = hud;
            _hostProg[m.Prm] = prog;
            // Let the objective UI redraw from the text it will now read.
            Applying = true;
            try { o.InvokeObjectiveProgressChanged(); } catch { }
            finally { Applying = false; }
            Plugin.Logger.LogInfo($"[OBJ] #{m.Prm} progress from host: '{hud}' {prog}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[OBJ] progress apply failed: {e.Message}"); }
    }

    internal static bool TryHostHud(Objective o, out string hud) => TryHost(_hostHud, o, out hud, out _) && hud.Length > 0;

    internal static bool TryHostProgress(Objective o, string own, out string prog)
    {
        if (!TryHost(_hostProg, o, out prog, out int i)) return false;
        string diff = $"{prog} (own count {own})";
        if (prog != (own ?? "") && (!_loggedDiff.TryGetValue(i, out var last) || last != diff))
        {
            _loggedDiff[i] = diff;
            Plugin.Logger.LogInfo($"[OBJ] #{i} counter shown as the host's: {diff}");
        }
        return true;
    }

    // The host's text for this objective of the CURRENT battle, if it sent one.
    private static bool TryHost(Dictionary<int, string> from, Objective o, out string text, out int index)
    {
        text = null; index = -1;
        if (CoopNet.Mode != CoopMode.Guest || !CoopNet.Connected || from.Count == 0) return false;
        try
        {
            ResetIfNewBattle();   // the last battle's numbers never show in the next one
            var mgr = Mgr();
            if (mgr == null) return false;
            int n = mgr.GetCount(new Il2CppSystem.Nullable<ObjectiveState>());
            for (int i = 0; i < n; i++)
            {
                if (mgr.Get(i)?.Pointer != o.Pointer) continue;
                index = i;
                return from.TryGetValue(i, out text) && text != null;   // an empty counter is an answer too: the host shows none
            }
        }
        catch { }
        return false;
    }
}

[HarmonyPatch]
internal static class ObjectiveProgressPatches
{
    [HarmonyPatch(typeof(Objective), nameof(Objective.GetTranslatedHUDText))]
    [HarmonyPostfix]
    private static void HostText(Objective __instance, ref string __result)
    {
        if (ObjectiveProgressSync.TryHostHud(__instance, out var hud)) __result = hud;
    }
}

// The "(0/2)" counter (#106). Virtual: every type with its own version needs its own
// hook, so this lists them all.
[HarmonyPatch]
internal static class ObjectiveCounterPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var t in new[] { typeof(Objective), typeof(Collateral), typeof(DefendStructure),
                                  typeof(KillPercentageOfEnemies), typeof(LowProfile), typeof(SparseResources) })
        {
            var m = AccessTools.DeclaredMethod(t, nameof(Objective.GetProgressAsString));
            if (m != null) yield return m;
            else Plugin.Logger.LogWarning($"[OBJ] {t.Name} has no counter text of its own; not hooked");
        }
    }

    [HarmonyPostfix]
    private static void HostCounter(Objective __instance, ref string __result)
    {
        if (ObjectiveProgressSync.TryHostProgress(__instance, __result, out var prog)) __result = prog;
    }
}
