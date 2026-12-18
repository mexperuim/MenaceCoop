using System;
using System.Text;
using HarmonyLib;
using Il2CppMenace.Tactical;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// PROBES FOR REPORTS THAT CANNOT BE FIXED BY READING. (2026-12-06: the probes
// for reports 1-3, #19, #28, #37 and leader bleed-out were removed -- those bugs
// are fixed; reports 1-4 below are kept as the history of this file.)
//
// Every stub in this engine has no method body, so behaviour is established by
// PROBING, never by inference -- a rule this project earned three separate times.
// Four player reports from v3.14.0 turn on behaviour we cannot see:
//
//   1. "an anti-tank drone, when used by a guest, does not cause damage"
//      SuicideDroneHandler is a SkillEventHandler, not a spawned unit, so the
//      ownership fix does not touch it. The suspicion is the unexplained
//      `IsUsable=True IsUsableOn=True` refusal class already seen in
//      testing for launch_lrm5_indirect. PROBE: every effect handler's OnUse and
//      OnApply on both machines, with the user, the target and who owns it.
//
//   2. "reconnaissance drones do not reveal the fog of war to the other player"
//      PROBE: at every skill use that could grant vision, dump this machine's
//      view of the acting unit -- owner, faction, tile -- so a host/guest pair
//      shows whether the unit exists on both sides at all.
//
//   3. "the impact zone is not shown to the other player, as well as the impact
//      animation itself" (ship support). PROBE: the offmap ability's use, its
//      skill template and target, on both machines.
//
//   4. "if hostages controlled by the host board vehicles controlled by the
//      guest, it triggers desyncs". PROBE: every container enter/leave with BOTH
//      parties' ownership, which is the thing that makes this case different
//      from the rider bug already fixed.
//
// GATED ON A SETTING, DEFAULT OFF, AND STRIPPED BEFORE RELEASE. These are loud
// by design: a probe that samples is a probe that misses the one event you needed.
// Plugin.ProbeBugs must never ship enabled -- the rule that dev-harness
// settings never ship enabled applies to this file exactly.
internal static class BugProbes
{
    internal static bool On => Plugin.ProbeBugs != null && Plugin.ProbeBugs.Value;

    // Which side wrote the line. Reading a host/guest pair is the whole method,
    // so every line must say which log it belongs to without cross-referencing.
    private static string Side => CoopNet.Mode == CoopMode.Host ? "H" : (CoopNet.Mode == CoopMode.Guest ? "G" : "-");

    internal static string Who(Actor a)
    {
        if (a == null) return "null";
        try
        {
            string own = !Ownership.Active ? "own?" : (Ownership.IsKnownPlayerUnit(a)
                ? (Ownership.IsLocal(a) ? "MINE" : "PARTNER") : "notplayer");
            string pos = "nowhere";
            try { var t = a.GetLastTile(); if (t != null) { var p = t.GetTilePos(); pos = $"({p.x},{p.y})"; } } catch { }
            return $"'{DesyncDetector.TemplateNameOf(a)}' {own} fac={SafeFac(a)} at {pos}";
        }
        catch (Exception e) { return $"unreadable({e.Message})"; }
    }

    private static int SafeFac(Actor a) { try { return a.GetFactionID(); } catch { return -1; } }

    private static string TileStr(Tile t)
    {
        if (t == null) return "null";
        try { var p = t.GetTilePos(); return $"({p.x},{p.y})"; } catch { return "unreadable"; }
    }

    // ---- 4: cross-owned boarding -------------------------------------------
    // The rider bug was one faction's transport ejecting its own passengers.
    // THIS case is a unit one player owns climbing into a unit the OTHER player
    // owns, which is a different question: who is authoritative for the move
    // afterwards. Both owners are printed for exactly that reason.
    internal static void Boarding(string what, Actor passenger, Actor container, Tile at)
    {
        if (!On) return;
        try
        {
            Plugin.Logger.LogWarning(
                $"[PROBE:{Side}] BOARD-{what} passenger={Who(passenger)} container={Who(container)} at={TileStr(at)} "
                + $"remote={Replication.ApplyingRemote} crossOwned={CrossOwned(passenger, container)}");
        }
        catch { }
    }

    // ---- 5: a truck that empties and vanishes on one machine only ----------
    // 2026-09-25: after special.vehicle_eject_passengers_free the host's empty
    // pirate truck left the roster (EntityTemplate.DespawnIfEmpty) and the
    // guest's stayed. Which call removes it, and does the guest's replay (run
    // with SuppressElementDamage) swallow it? Every death of a NON-player actor
    // is printed with the flags that decide swallowing.
    internal static void Death(string what, Entity e, bool quiet)
    {
        if (!On) return;
        try
        {
            var a = e?.TryCast<Actor>();
            if (a != null && Ownership.Active && Ownership.IsKnownPlayerUnit(a)) return;
            Plugin.Logger.LogWarning(
                $"[PROBE:{Side}] DIE-{what} {Who(a)} quiet={quiet} remote={Replication.ApplyingRemote} "
                + $"suppress={Replication.SuppressElementDamage} swallow={Replication.ShouldSwallowDamage(a)}");
        }
        catch { }
    }

    private static string CrossOwned(Actor a, Actor b)
    {
        try
        {
            if (!Ownership.Active || a == null || b == null) return "?";
            bool ka = Ownership.IsKnownPlayerUnit(a), kb = Ownership.IsKnownPlayerUnit(b);
            if (!ka || !kb) return "no(one side is not a player unit)";
            return Ownership.OwnerOf(a) == Ownership.OwnerOf(b) ? "no(same owner)" : "YES";
        }
        catch { return "?"; }
    }
}

// Separate patch class: if any of these hooks fails to bind, ONLY probing is lost
// (SafePatch catches per class). Registered in MelonEntry's patchClasses list, so
// ApiCheck also reports whether these targets still resolve.
[HarmonyPatch]
internal static class BugProbePatches
{
    // BUGS.md #37: a routing squad vanished on the shooter's machine only (r69),
    // three members gone with no Element death. Which machines see the morale-STATE
    // change, and how many members are alive at that instant? (The snapshot's
    // ROSTER DIFFERS line reports the counts afterwards.)
    [HarmonyPatch(typeof(TacticalManager), nameof(TacticalManager.InvokeOnMoraleStateChanged))]
    [HarmonyPostfix]
    private static void MoraleStateChanged(Actor _actor, MoraleState _moraleState)
    {
        if (!BugProbes.On) return;
        try
        {
            Plugin.Logger.LogWarning($"[PROBE:{(CoopNet.Mode == CoopMode.Host ? "H" : "G")}] MORALE-STATE '{DesyncDetector.TemplateNameOf(_actor)}' -> {_moraleState} morale={_actor?.GetMorale():F0} living={_actor?.GetElements()?.Count ?? -1} dying={_actor?.IsDying()} remote={Replication.ApplyingRemote}");
        }
        catch { }
    }

    // Empty-truck despawn -- probe 5. Prefixes, so a swallowed death still logs.
    [HarmonyPatch(typeof(Actor), nameof(Actor.Die))]
    [HarmonyPrefix]
    private static void ActorDie(Actor __instance, bool _quiet) => BugProbes.Death("ACTOR", __instance, _quiet);

    [HarmonyPatch(typeof(Element), nameof(Element.Die))]
    [HarmonyPrefix]
    private static void ElementDie(Element __instance)
    {
        Entity e = null;
        try { e = __instance?.GetEntity(); } catch { }
        BugProbes.Death("ELEMENT", e, false);
    }

}
