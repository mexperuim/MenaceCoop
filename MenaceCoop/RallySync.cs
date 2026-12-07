using System;
using HarmonyLib;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.Skills.Effects;

namespace MenaceCoop;

// A RALLY RESTORES ACTION POINTS ON EVERY SCREEN (Nexus "Panic", STORM228
// 2026-10-25: "if you snap a commander out of a panicked state, their action
// points are restored -- this does not happen in co-op").
//
// A rally (Pike's order and the like) is a ChangeMorale effect: the engine moves
// the target to the new morale state and re-scales its AP to that state's AP
// multiplier (ChangeMoraleHandler.GetAPMultDiff). That ran only on the machine
// that used the skill. The other machines replay the skill, but a partner's
// morale effects are dropped there (SuppressionSyncPatches.SkipReplayedMorale)
// and a player unit's morale/AP outside a hit is never relayed -- so the
// rallied unit's OWNER kept the panicked AP, and its own morale relay could
// even put the panic back.
//
// So the machine that ran the rally relays the target's resulting morale and AP
// as absolute values ("esup" with morale, then "ap"); receivers set them.
[HarmonyPatch]
internal static class RallySync
{
    [HarmonyPatch(typeof(ChangeMoraleHandler), nameof(ChangeMoraleHandler.ApplyMorale))]
    [HarmonyPostfix]
    private static void AfterRally(Actor _target)
    {
        if (!CoopNet.Connected || Replication.ApplyingRemote || Replication.InPartnersHit || _target == null) return;
        try
        {
            if (TacticalManager.Get() == null || _target.IsDying()) return;
            if (!Ownership.Active || !Ownership.IsKnownPlayerUnit(_target)) return;   // AI morale: the host's relays
            var p = _target.GetLastTile()?.GetTilePos();
            var sup = new CoopMsg
            {
                T = "esup", AX = p?.x ?? -1, AY = p?.y ?? -1,
                Prm = (int)Math.Round(_target.GetSuppression()),
                Seed = (int)Math.Round(_target.GetMorale()),
            };
            Replication.StampIds(sup, _target, isOrder: false);
            CoopNet.Send(sup);
            var ap = new CoopMsg { T = "ap", Ap = _target.GetActionPoints(), AX = sup.AX, AY = sup.AY };
            Replication.StampIds(ap, _target, isOrder: false);
            CoopNet.Send(ap);
            Plugin.Logger.LogInfo($"[RALLY] '{DesyncDetector.TemplateNameOf(_target)}' rallied here: morale {sup.Seed}, {_target.GetMoraleState()}, ap {ap.Ap} -> partners");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[RALLY] relay failed: {e.GetType().Name}"); }
    }
}
