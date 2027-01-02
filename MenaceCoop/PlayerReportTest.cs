using System;
using System.Collections.Generic;
using Il2CppMenace.Tactical;
using Il2CppMenace.States;
using UnityEngine;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// Scenario "playerturns" (3 players): the three faults of the player report of 2027-01-02, each
// one first without its fix (rounds 3 and 4) and then with it (rounds 5 and 6), in one start.
//   round 3  player 3 ends a squad while player 2 has the turn: old way, player 3 then has the
//            turn with the engine on the enemy side ("STUCK HERE").
//   round 4  the host's enemy phase disables a client's vehicle: old way, the host waits for it.
//   round 5  as round 3: END TURN is refused ("[REFUSED] end turn").
//   round 6  player 3's end is let through on purpose: the host must leave the turn where it is
//            and nobody gets stuck. Also the vehicle again.
//   with "playerfixed" rounds 3 and 4 have the fixes too.
//   always   the bar over a unit 2.5 s after a relayed hit, against its hitpoints ("BAR").
// In a release build all of this is a constant "no".
internal static class PlayerReportTest
{
#if COOP_DEVTOOLS
    private static bool On => DebugSync.LocalOn && DebugSync.Has("playerturns");
    private static int _round, _oldOverRound = -1;
    internal static bool Old => _round is 3 or 4 && _oldOverRound != _round && On && !DebugSync.Has("playerfixed");
    private static bool _letThrough;
    internal static bool LetEndThrough => _letThrough || Old;
    // Player 2 keeps the old way for the health bars the whole time, player 3 has the fix.
    internal static bool OldBar => Old || (On && Peers.LocalSeat == 1);

    private static readonly HashSet<string> _done = new();
    private static IntPtr _battle;
    private static int _holder = -1;
    private static float _holderSince, _stuckSince = -1f, _stuckSaid, _next;
    private static Actor _ending;
    private static float _endAt;
    private static readonly Dictionary<IntPtr, float> _disabledSeen = new();
    private static readonly Dictionary<IntPtr, (Actor a, float due, bool old)> _bars = new();

    private static void Say(string s) => Plugin.Logger.LogInfo($"[DEBUG] playerturns round {_round}{(Old ? " OLD WAY" : "")}: {s}");

    internal static void NoteRelayedHit(Actor a)
    {
        if (!On || a == null) return;
        _bars[a.Pointer] = (a, Time.realtimeSinceStartup + 2.5f, OldBar);
    }

    internal static void Tick(TacticalManager tm)
    {
        if (!On || tm == null || !CoopNet.Connected || !Ownership.Active) return;
        float now = Time.realtimeSinceStartup;
        if (now < _next) return;
        _next = now + 0.1f;
        if (_battle != tm.Pointer) { _battle = tm.Pointer; _done.Clear(); _bars.Clear(); _disabledSeen.Clear(); _ending = null; _oldOverRound = -1; }
        try { _round = tm.GetRound(); } catch { return; }
        if (TurnControl.Holder != _holder) { _holder = TurnControl.Holder; _holderSince = now; }
        if (Replication.SyncPauseActive) return;
        GiveTanks(tm);
        Bars(now);
        Stuck(tm, now);
        if (Peers.LocalSeat == 2) { EndOutOfTurn(tm, now); VehicleStrafe(tm, now); Wound(tm, now); }
        if (CoopNet.Mode == CoopMode.Host) HostPressesEnd(tm, now);
        Disabled(tm, now);
    }

    // The test campaign has one squad per player, so round 2 gives each player a tank as well.
    // Every PC reads the owner from the tile it arrives on: (x + y) % 3.
    // Player 3 gets a heavy walker instead: it has the twin minigun (VehicleStrafe).
    private const string Tank = "player_vehicle.cveh_heavy_tank", Walker = "player_vehicle.modular_walker_heavy";
    internal static int SeatOfTank(Actor a)
    {
        if (!On || DesyncDetector.TemplateNameOf(a) is not (Tank or Walker)) return -1;
        try { var p = a.GetLastTile().GetTilePos(); return (p.x + p.y) % 3; } catch { return -1; }
    }

    private static void GiveTanks(TacticalManager tm)
    {
        if (CoopNet.Mode != CoopMode.Host || _round != 2 || !tm.IsPlayerTurn() || !_done.Add("tanks")) return;
        var taken = new HashSet<(int, int)>();
        for (int seat = 0; seat < 3; seat++)
        {
            Actor near = null;
            foreach (var a in DesyncDetector.AllActors(tm))
                if (a != null && !a.IsDying() && Ownership.IsKnownPlayerUnit(a) && Ownership.OwnerOf(a) == seat) { near = a; break; }
            if (near == null) { Say($"no squad of player {seat + 1} to put a tank beside"); continue; }
            var c = near.GetLastTile().GetTilePos();
            bool placed = false;
            for (int d = 2; d <= 6 && !placed; d++)
                for (int dx = -d; dx <= d && !placed; dx++)
                    for (int dy = -d; dy <= d && !placed; dy++)
                    {
                        int x = c.x + dx, y = c.y + dy;
                        if (x < 0 || y < 0 || (x + y) % 3 != seat || taken.Contains((x, y))) continue;
                        try { var t = Replication.GetTileAt(x, y); if (t == null || !t.IsEmpty()) continue; } catch { continue; }
                        taken.Add((x, y));
                        placed = true;
                        DebugSync.Request($"spawn|{(seat == 2 ? Walker : Tank)}|{x}|{y}|Player");
                    }
            Say($"tank for player {seat + 1}: {(placed ? "asked for" : "NO TILE")}");
        }
    }

    private static List<Actor> Units(TacticalManager tm, int seat, bool vehicles = false)
    {
        var l = new List<Actor>();
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || a.IsDying() || !Ownership.IsKnownPlayerUnit(a) || Ownership.OwnerOf(a) != seat) continue;
                if (ContainerSync.IsContained(a) || a.IsTurnDone()) continue;
                if (vehicles && !DesyncDetector.TemplateNameOf(a).Contains("vehicle")) continue;
                l.Add(a);
            }
            catch { }
        }
        return l;
    }

    // Our turn, squads left, and our engine on the enemy side: the hourglass of the report.
    private static void Stuck(TacticalManager tm, float now)
    {
        bool stuck = _round >= 3 && CoopNet.Mode == CoopMode.Guest && _holder == Peers.LocalSeat && !tm.IsPlayerTurn()
                     && Units(tm, Peers.LocalSeat).Count > 0;
        if (!stuck) { if (_stuckSaid > 0f) Say($"free again after {now - _stuckSince:0} s"); _stuckSince = -1f; _stuckSaid = 0f; }
        else if (_stuckSince < 0f) _stuckSince = now;
        else if (now - _stuckSince > 6f && now - _stuckSaid > 6f) { _stuckSaid = now; Say($"STUCK HERE for {now - _stuckSince:0} s: it is our turn, our engine is on the enemy side"); }

        // Old way: after 25 s the host lets the battle go on.
        if (Old && _round == 3 && CoopNet.Mode == CoopMode.Host && _done.Contains("sawend") && _holder == 2 && now - _holderSince > 25f)
        {
            Say("player 3 had the turn for 25 s without a move -- STANDSTILL SHOWN, letting the battle go on");
            _oldOverRound = 3;
            Replication.NoteHostPassedTurn();
        }
        if (Old && _round == 3 && _holder == 1) _done.Add("sawend");
    }

    // Player 3 wounds an enemy every round, for the bars on the other PCs.
    private static void Wound(TacticalManager tm, float now)
    {
        if (_round < 2 || _holder != 2 || now - _holderSince < 1f || !tm.IsPlayerTurn() || (_round == 2 && _gunStep < 3) || _done.Contains("wound" + _round)) return;
        var mine = Units(tm, 2);
        if (mine.Count == 0) return;
        Actor pick = null;
        foreach (var e in DesyncDetector.AllActors(tm))
            try
            {
                if (e == null || e.IsDying() || Ownership.IsKnownPlayerUnit(e) || e.IsAlliedWithPlayer() || ContainerSync.IsContained(e) || e.GetHitpointsPct() < 0.5f) continue;
                if (pick == null || (e.GetHUD()?.IsVisible() ?? false)) pick = e;
            }
            catch { }
        if (pick == null) return;
        _done.Add("wound" + _round);
        float before = pick.GetHitpointsPct();
        try { pick.OnDamageReceived(mine[0], null, new DamageInfo { Damage = 20, ArmorPenetration = 999, IsAbleToPenetrate = true, TargetTile = pick.GetTile() }); }
        catch (Exception e) { Say($"wounding threw {e.GetType().Name}: {e.Message}"); }
        Say($"player 3 wounds '{DesyncDetector.TemplateNameOf(pick)}': {before:0.00} -> {pick.GetHitpointsPct():0.00}");
    }

    // A real vehicle strafes several tiles with its own twin minigun (round 2).
    private static int _gunStep;
    private static float _gunAt;
    private static Actor _hitVehicle;
    internal static bool Holds => On && Peers.LocalSeat == 2 && _round == 2 && TurnControl.IsMyTurn && _gunStep < 3 && Time.realtimeSinceStartup - _holderSince < 25f;

    private static void VehicleStrafe(TacticalManager tm, float now)
    {
        if (_round != 2 || _gunStep >= 3 || now < _gunAt || _holder != 2 || !tm.IsPlayerTurn()) return;
        _gunAt = now + 1f;
        Actor v = null;
        foreach (var a in Units(tm, 2, true)) if (DesyncDetector.TemplateNameOf(a) == Walker) { v = a; break; }
        if (v == null) return;
        if (_gunStep == 0) { SpawnScenarios.SpawnNear(v, "enemy.pirate_outcasts", 4, 6, "vehicle strafe"); _gunStep = 1; _gunAt = now + 3f; return; }
        if (!DebugSync.MakeActiveFirst(tm, v)) return;
        try
        {
            Menace.Tactical.Skills.Skill skill = null;
            string found = "";
            foreach (var id in new[] { "active.mod.twin_minigun_strafing", "active.mod.twinfire.twin_minigun_strafing" })
            {
                var s = v.GetSkills()?.GetSkillByID(id, null)?.TryCast<Menace.Tactical.Skills.Skill>();
                if (s != null) { found += id + " "; if (skill == null && s.IsUsable()) skill = s; }
            }
            if (skill == null) { if (now - _holderSince > 15f) { _gunStep = 3; Say($"VEHICLE STRAFE NOT TESTED: no usable strafing skill (has: {found})"); } return; }
            var from = v.GetLastTile();
            foreach (var e in DesyncDetector.AllActors(tm))
            {
                if (e == null || e.IsDying() || Ownership.IsKnownPlayerUnit(e) || e.IsAlliedWithPlayer() || !skill.IsUsableOn(e.GetLastTile(), from)) continue;
                var tiles = SpawnScenarios.PickTiles(skill, from, e.GetLastTile(), out var pick);
                _gunStep = 3;
                Say($"VEHICLE STRAFE '{skill.GetTemplate().name}' at '{DesyncDetector.TemplateNameOf(e)}' over {tiles.Count} of {skill.GetTemplate().SelectableTiles} tile(s), AP {v.GetActionPoints()}");
                pick.OnSelectionCompleted(tiles);
                return;
            }
            if (now - _holderSince > 15f) { _gunStep = 3; Say("VEHICLE STRAFE NOT TESTED: no enemy it can hit"); }
        }
        catch (Exception e) { _gunStep = 3; Say($"VEHICLE STRAFE threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void EndOutOfTurn(TacticalManager tm, float now)
    {
        if (_round is not (3 or 5 or 6) || _done.Contains("end" + _round)) return;
        if (_holder != 1 || now - _holderSince < 0.5f || !tm.IsPlayerTurn()) { _ending = null; return; }
        var mine = Units(tm, 2);
        if (mine.Count < 2 || (_round != 6 && Units(tm, 0).Count == 0) || Units(tm, 1).Count == 0) return;
        if (_ending == null) { _ending = mine[0]; _endAt = now + 0.4f; tm.SetActiveActor(_ending, false); return; }
        if (now < _endAt) return;
        var a = _ending;
        _ending = null;
        _done.Add("end" + _round);
        Say($"player 3 presses END TURN for '{DesyncDetector.TemplateNameOf(a)}' while player 2 has the turn{(_round == 6 ? " (let through on purpose)" : "")}");
        _letThrough = _round == 6;
        try { CoopRunner.LastUserInputAt = now; TacticalState.Get()?.EndTurn(); }
        catch (Exception e) { Say($"EndTurn threw {e.GetType().Name}: {e.Message}"); }
        finally { _letThrough = false; }
        Say($"the squad is {(a.IsTurnDone() ? "DONE" : "still to move")}");
    }

    // The autopilot ends units without the button, and then no enemy acts in between. A player's
    // END TURN gives one enemy its turn: the vehicle has to be hit in there, still to move.
    private static void HostPressesEnd(TacticalManager tm, float now)
    {
        if (_round is not (4 or 6) || _done.Contains("press" + _round)) return;
        if (_holder != 0 || now - _holderSince < 0.5f || !tm.IsPlayerTurn()) return;
        var mine = Units(tm, 0);
        if (mine.Count == 0 || Units(tm, 1, true).Count + Units(tm, 2, true).Count == 0) return;
        if (tm.GetActiveActor()?.Pointer != mine[0].Pointer) { tm.SetActiveActor(mine[0], false); return; }
        _done.Add("press" + _round);
        Say($"the host presses END TURN for '{DesyncDetector.TemplateNameOf(mine[0])}'");
        try { CoopRunner.LastUserInputAt = now; TacticalState.Get()?.EndTurn(); }
        catch (Exception e) { Say($"EndTurn threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void Disabled(TacticalManager tm, float now)
    {
        // The host's enemy phase: what a bug blaster's hit does.
        if (CoopNet.Mode == CoopMode.Host && _round is 4 or 6 && !_done.Contains("veh" + _round) && !tm.IsPlayerTurn() && tm.GetActiveFactionID() > 1)
        {
            var vehicles = Units(tm, 1, true);
            vehicles.AddRange(Units(tm, 2, true));
            vehicles.RemoveAll(v => v.Pointer == _hitVehicle?.Pointer || Has(v, "effect.disabled"));
            if (vehicles.Count > 0)
            {
                var v = vehicles[vehicles.Count - 1];
                _done.Add("veh" + _round);
                _hitVehicle = v;
                _disabledSeen[v.Pointer] = now;
                try
                {
                    var st = EffectSync.FindTemplate("damage_effect.controls_overloaded") ?? EffectSync.FindTemplate("effect.disabled");
                    var skill = st.CreateSkill(new Il2CppSystem.Nullable<Menace.Strategy.Origin>(new Menace.Strategy.Origin(st, -1, null, -1)));
                    Say($"'{st.name}' on player {Ownership.OwnerOf(v) + 1}'s '{DesyncDetector.TemplateNameOf(v)}'");
                    v.GetSkills().Add(skill);
                }
                catch (Exception e) { Say($"adding the effect threw {e.GetType().Name}: {e.Message}"); }
            }
        }
        // Every PC: is a freshly disabled vehicle done here?
        if (_round < 4) return;
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || !Ownership.IsKnownPlayerUnit(a) || (a.Pointer != _hitVehicle?.Pointer && !Has(a, "effect.disabled"))) continue;
                if (!_disabledSeen.TryGetValue(a.Pointer, out float at)) { _disabledSeen[a.Pointer] = now; continue; }
                if (at > 0f && now - at > 2f)
                {
                    _disabledSeen[a.Pointer] = -1f;
                    Say($"VEHICLE '{DesyncDetector.TemplateNameOf(a)}' of player {Ownership.OwnerOf(a) + 1} is disabled and {(a.IsTurnDone() ? "DONE" : "NOT DONE")} here");
                }
                // Old way: the host waits for a vehicle that is done on its owner's PC.
                if (Old && _round == 4 && CoopNet.Mode == CoopMode.Host && at < 0f && !a.IsTurnDone()
                    && _holder == Ownership.OwnerOf(a) && now - _holderSince > 25f && Units(tm, _holder).Count == 1)
                {
                    Say("the host waited 25 s for the disabled vehicle -- STANDSTILL SHOWN, ending it so the battle goes on");
                    _oldOverRound = 4;
                    bool prev = Replication.ApplyingRemote;
                    Replication.ApplyingRemote = true;
                    try { a.SetTurnDone(true); a.MarkAsHasActed(); }
                    finally { Replication.ApplyingRemote = prev; }
                    Replication.NotePartnerTurnEnded();
                }
            }
            catch { }
        }
    }

    private static bool Has(Actor a, string id)
    {
        try { return a.GetSkills()?.GetSkillByID(id, null) != null; } catch { return false; }
    }

    private static void Bars(float now)
    {
        if (_bars.Count == 0) return;
        foreach (var k in new List<IntPtr>(_bars.Keys))
        {
            var (a, due, old) = _bars[k];
            if (now < due) continue;
            _bars.Remove(k);
            try
            {
                if (a == null || a.IsDying()) continue;
                var hud = a.GetHUD();
                var bar = hud?.m_HitpointsBar;
                if (bar == null) continue;
                float shown = bar.m_FillFraction, real = a.GetHitpointsPct();
                Plugin.Logger.LogInfo($"[DEBUG] playerturns BAR {(old ? "OLD WAY" : "fixed")} {(Mathf.Abs(shown - real) > 0.02f ? "STALE" : "right")}: '{DesyncDetector.TemplateNameOf(a)}' shows {shown:0.00}, has {real:0.00}, on screen {hud.IsVisible()}");
            }
            catch (Exception e) { Plugin.Logger.LogInfo($"[DEBUG] playerturns BAR not read: {e.GetType().Name}"); }
        }
    }
#else
    internal static bool Old => false;
    internal static bool LetEndThrough => false;
    internal static bool OldBar => false;
    internal static void NoteRelayedHit(Actor a) { }
#endif
}
