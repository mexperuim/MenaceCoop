using System;
using System.Linq;
using Il2CppMenace.Strategy;
using Il2CppMenace.UI.Strategy;
using UnityEngine;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// Scenario "squadmemory" (3 players), in the briefing, before the mission starts:
//   1 the host gives the squads out in an uneven way     2 leaves the briefing and comes back
//   3 takes a leader out     4 adds one nobody had yet    5 forgets this session and comes back
//     (only the file is left, as after a restart)
// Every step logs PASS or FAIL. All the time the clients are "clicking": the first briefing of
// player 2 opens the old way, so it is refused once and must open on the next try.
internal static class SquadMemoryTest
{
#if COOP_DEVTOOLS
    private static bool On => DebugSync.LocalOn && DebugSync.Has("squadmemory");
    private static int _step, _opens;
    private static float _at;
    private static string _want;
    private static BaseUnitLeader _leader;
    private static string _leaderId;
    private static bool _left;

    internal static bool ClickWhileOpening()
    {
        if (!On) return false;
        CoopRunner.LastUserInputAt = Time.realtimeSinceStartup;
        _opens++;
        Plugin.Logger.LogInfo($"[DEBUG] squadmemory: this player clicks while the briefing opens (try {_opens})");
        return Peers.LocalSeat == 1 && _opens == 1;
    }

    private static void Check(string what, string want)
    {
        string got = CoopRunner.DevPicks();
        Plugin.Logger.LogInfo($"[DEBUG] squadmemory {(got == want ? "PASS" : "FAIL")}: {what}: [{got}]{(got == want ? "" : $" wanted [{want}]")}");
    }

    private static string Without(string picks, string id) => string.Join(" ", picks.Split(' ').Where(x => !x.StartsWith(id + "=", StringComparison.Ordinal)));

    // Host, called by the harness in the briefing. True = not finished, do not launch yet.
    internal static bool Hold(MissionPrepUIScreen prep)
    {
        if (!On || CoopNet.Mode != CoopMode.Host || _step > 5) return false;
        float now = Time.realtimeSinceStartup;
        if (_left) { _left = false; _at = now + 6f; return true; }   // back in: let the clients follow
        if (now < _at) return true;
        _at = now + 3f;
        try
        {
            var plan = Menace.States.StrategyState.Get()?.BattlePlan;
            if (plan == null || Peers.SessionSeats().Count < 3) return true;
            string picks = CoopRunner.DevPicks();
            switch (_step)
            {
                case 0:
                    if (picks.Split(' ').Length < 3) return true;
                    Plugin.Logger.LogInfo($"[DEBUG] squadmemory: at first [{picks}]");
                    CoopRunner.DevPick(0); CoopRunner.DevPick(0);
                    CoopRunner.DevPick(1); CoopRunner.DevPick(1);
                    _want = CoopRunner.DevPicks();
                    Plugin.Logger.LogInfo($"[DEBUG] squadmemory: the host gives them out as [{_want}] and leaves the briefing");
                    Leave(prep);
                    break;
                case 1:
                    Check("left the briefing and came back", _want);
                    _leaderId = picks.Split(' ')[0].Split('=')[0];
                    var all = plan.GetEntitiesToDeploy()?.TryCast<Il2CppSystem.Collections.Generic.List<DeployedEntity>>();
                    _leader = all[0].GetUnitLeader();
                    var slot = prep.m_UnitSelector?.GetSlot(_leader);
                    if (slot != null) prep.m_UnitSelector.RemoveDeployedUnitFromMap(slot);
                    plan.RemoveUnit(_leader);
                    prep.ProcessUnitChanges(true);
                    break;
                case 2:
                    Check($"took {_leaderId} out", Without(_want, _leaderId));
                    SquadMemory.DevForget(_leaderId);   // from here on a leader nobody had
                    if (!plan.AddUnit(_leader, false)) Plugin.Logger.LogInfo("[DEBUG] squadmemory FAIL: the leader could not be added");
                    if (prep.m_UnitSelector != null && prep.m_UnitSelector.GetDeployedEntity(_leader) == null) prep.m_UnitSelector.AddDeployedUnitToMap(_leader);
                    prep.ProcessUnitChanges(true);
                    prep.UpdateLaunchButton();
                    break;
                case 3:
                {
                    bool kept = Without(picks, _leaderId) == Without(_want, _leaderId) && picks.Contains(_leaderId + "=");
                    Plugin.Logger.LogInfo($"[DEBUG] squadmemory {(kept ? "PASS" : "FAIL")}: added {_leaderId}, the others keep theirs: [{picks}]");
                    _want = string.Join(" ", picks.Split(' ').OrderBy(x => x, StringComparer.Ordinal));
                    SquadMemory.DevRestart();
                    Leave(prep);
                    break;
                }
                case 4:
                {
                    string got = string.Join(" ", picks.Split(' ').OrderBy(x => x, StringComparer.Ordinal));
                    Plugin.Logger.LogInfo($"[DEBUG] squadmemory {(got == _want ? "PASS" : "FAIL")}: read back from the file: [{got}]");
                    break;
                }
                case 5:
                    Plugin.Logger.LogInfo("[DEBUG] squadmemory: briefing checks finished, starting the mission");
                    break;
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] squadmemory FAIL: step {_step} threw {e.GetType().Name}: {e.Message}"); }
        _step++;
        return _step <= 5;
    }

    private static void Leave(MissionPrepUIScreen prep) { _left = true; prep.Cancel(); }
#else
    internal static bool ClickWhileOpening() => false;
#endif
}
