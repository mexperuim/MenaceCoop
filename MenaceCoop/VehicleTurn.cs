using System;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.Skills;
using Il2CppMenace.Tactical.Skills.Effects;

namespace MenaceCoop;

// TURNING A VEHICLE ON THE SPOT TAKES TWO CLICKS (#93), and both are a Skill.Use.
//
// VehicleRotationHandler.OnUse, for a unit of the player faction: a tile other than the
// remembered one (m_TargetTile) is only MARKED -- cost preview and arrow in this player's
// interface. The same tile again turns the vehicle and pays. Both clicks used to be relayed.
// The mark has no business on another PC: it drew in that player's interface or threw there,
// and a cancel is not relayed, so the other PC kept a tile the owner had dropped. The owner's
// next mark on that tile then turned the vehicle there, and took its AP, on that PC only.
//
// So a mark stays at home, and the real turn is replayed as the turn itself (DoTurn), which
// leaves the other player's own selection and cost preview alone.
internal static class VehicleTurn
{
#if COOP_DEVTOOLS
    internal static bool OldWay;   // scenario "rotate": as before the fix
#endif

    private static VehicleRotationHandler HandlerOf(Skill skill)
    {
        var hs = skill?.GetSkillEventHandlers();
        for (int i = 0; i < (hs?.Length ?? 0); i++)
        {
            var h = hs[i]?.TryCast<VehicleRotationHandler>();
            if (h != null) return h;
        }
        return null;
    }

    internal static bool IsMark(Skill skill, Actor actor, Tile target)
    {
#if COOP_DEVTOOLS
        if (OldWay) return false;
#endif
        try
        {
            if (actor == null || !actor.IsPlayer()) return false;   // the AI turns at once
            var h = HandlerOf(skill);
            return h != null && h.m_TargetTile?.Pointer != target.Pointer;
        }
        catch { return false; }
    }

    // True: this was a vehicle turn and it is done.
    internal static bool Replay(Skill skill, Actor actor, Tile target)
    {
#if COOP_DEVTOOLS
        if (OldWay) return false;
#endif
        if (!actor.IsPlayer() || HandlerOf(skill) == null) return false;
        int ap = actor.GetActionPoints();
        VehicleRotationHandler.DoTurn(actor, target);
        if (actor.GetActionPoints() < ap) actor.MarkAsHasActed();   // as the engine does for a turn that costs
        return true;
    }
}
