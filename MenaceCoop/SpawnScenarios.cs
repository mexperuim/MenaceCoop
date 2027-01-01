using System;
using System.Collections.Generic;
using Il2CppMenace.Tactical;
using UnityEngine;
using Menace = Il2CppMenace;

namespace MenaceCoop;

// TARGETED HARNESS TESTS THAT SPAWN THEIR OWN TRIGGER (user 2026-12-06: "for the
// more specialized tests, spawn it arbitrarily like other mods do"). Each one
// stages the exact situation a player report needs, next to the unit under test,
// through the synced debug commands (spawn / grantskill: the host executes and
// every machine does the same), then lets the battle play it out. One-shot each.
//
//   acid     -- an acid-spitting alien beside a CLIENT's infantry (#85): host log
//               "[EFX] '...acid...' added ... -> partner", client "(partner's)".
//   fire     -- a flamethrower team beside a CLIENT's vehicle (#84 fires/defects).
//   perkfire -- counter + Overtime perks on every player squad and an enemy beside
//               each (#90): PERKPROBE "reaction ... RAN" on every log.
//   mgburst  -- (with mbt) the CLIENT's tank uses its twin-MG area suppression on a
//               spawned enemy (#90 "Griffin Dynamics" burst): the host replays it.
//   rally    -- (with gpanic) the host's Pike gets a rally skill and uses it on the
//               panicked client squad (#101 c): "[RALLY]" on the host, AP on the owner.
//   bunker   -- the host spawns a bunker beside a CLIENT squad, the client walks in,
//               the host destroys it (#82): same squad fate on both logs (r185).
//   moddmg   -- (with mbt) the CLIENT adds a vehicle defect to a tank inside its own
//               action (#84): host "[EFX] 'damage_effect...' (partner's)" (r188).
internal static class SpawnScenarios
{
    private static readonly HashSet<string> _done = new();
    private static bool _entitiesLoaded;

    private static void EnsureEntityTemplatesLoaded()
    {
        if (_entitiesLoaded) return;
        _entitiesLoaded = true;
        try
        {
            var type = Il2CppInterop.Runtime.Il2CppType.Of<EntityTemplate>();
            string folder = Menace.Tools.DataTemplateLoader.GetBaseFolder(type);
            var loaded = Resources.LoadAll(folder ?? "", type);
            Plugin.Logger.LogInfo($"[DEBUG] loaded {loaded?.Length ?? 0} entity template(s) from Resources '{folder}'");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] entity template load threw {e.GetType().Name}"); }
    }

    private static List<string> Names<T>(Func<string, bool> want) where T : UnityEngine.Object
    {
        var r = new List<string>();
        try
        {
            var all = Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<T>());
            for (int i = 0; i < all.Length; i++)
            {
                string n = all[i]?.name;
                if (!string.IsNullOrEmpty(n) && want(n) && !r.Contains(n)) r.Add(n);
            }
        }
        catch { }
        r.Sort(StringComparer.Ordinal);
        return r;
    }

    private static Vector2Int? Pos(Actor a)
    {
        try { var p = a?.GetLastTile()?.GetTilePos(); return p == null ? null : new Vector2Int(p.Value.x, p.Value.y); }
        catch { return null; }
    }

    // Away from the map's edge where it can: a picture taken at the edge is half black.
    private static Tile FreeTileNear(int x, int y, int min, int max)
        => FreeTileNear(x, y, min, max, 7) ?? FreeTileNear(x, y, min, max, 0);
    private static Tile FreeTileNear(int x, int y, int min, int max, int edge)
    {
        bool Inside(int tx, int ty) => edge == 0 || (Replication.GetTileAt(tx - edge, ty) != null && Replication.GetTileAt(tx + edge, ty) != null
                                                     && Replication.GetTileAt(tx, ty - edge) != null && Replication.GetTileAt(tx, ty + edge) != null);
        for (int d = min; d <= max; d++)
            for (int dx = -d; dx <= d; dx++)
                for (int dy = -d; dy <= d; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != d) continue;
                    var t = Replication.GetTileAt(x + dx, y + dy);
                    try { if (t != null && t.IsEmpty() && Inside(x + dx, y + dy)) return t; } catch { }
                }
        return null;
    }

    private static bool SpawnNear(Actor who, string template, int min, int max, string tag)
    {
        var p = Pos(who);
        if (p == null) return false;
        var t = FreeTileNear(p.Value.x, p.Value.y, min, max);
        if (t == null) { Plugin.Logger.LogWarning($"[DEBUG] scenario {tag}: no free tile near '{DesyncDetector.TemplateNameOf(who)}'"); return false; }
        var tp = t.GetTilePos();
        Plugin.Logger.LogInfo($"[DEBUG] scenario {tag}: spawning '{template}' at ({tp.x},{tp.y}) beside '{DesyncDetector.TemplateNameOf(who)}' ({p.Value.x},{p.Value.y})");
        DebugSync.Request($"spawn|{template}|{tp.x}|{tp.y}");
        return true;
    }

    private static IEnumerable<Actor> PlayerUnits(TacticalManager tm, bool? local, bool vehicles)
    {
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            if (a == null) continue;
            bool ok = false;
            try
            {
                ok = !a.IsDying() && Ownership.IsKnownPlayerUnit(a) && !ContainerSync.IsContained(a)
                     && (local == null || Ownership.IsLocal(a) == local.Value)
                     && (DesyncDetector.TemplateNameOf(a).Contains("vehicle") == vehicles);
            }
            catch { }
            if (ok) yield return a;
        }
    }

    // "destroyobj" (#76): from round 2 the guest reports one objective target after the
    // other as "your shot brought this down in my battle" (sdiereq), the path on which
    // the host's kill was not counted. Both machines log every change of the count and
    // of the objective's state, so the run shows N of N and Completed, or not.
    private static float _nextTarget;
    private static readonly Dictionary<int, string> _objSeen = new();
    private static readonly HashSet<IntPtr> _asked = new();
    internal static void DestroyObjectives(TacticalManager tm)
    {
        float now = Time.realtimeSinceStartup;
        if (now < _nextTarget) return;
        _nextTarget = now + 1f;
        try
        {
            if (tm.GetRound() < 2 || Replication.SyncPauseActive) return;
            var mgr = tm.GetMission()?.Objectives;
            int count = mgr == null ? 0 : mgr.GetCount(new Il2CppSystem.Nullable<Menace.Tactical.Objectives.ObjectiveState>());
            bool asked = CoopNet.Mode == CoopMode.Host;   // the host only watches
            for (int i = 0; i < count; i++)
            {
                var ds = mgr.Get(i)?.TryCast<Menace.Tactical.Objectives.DestroyStructure>();
                var targets = ds?.m_Targets;
                if (targets == null) continue;
                string line = $"{ds.m_TargetsDestroyed}/{targets.Count} {ds.GetState()}";
                if (!_objSeen.TryGetValue(i, out var was) || was != line)
                {
                    _objSeen[i] = line;
                    Plugin.Logger.LogInfo($"[DEBUG] scenario destroyobj: objective #{i} is {line}");
                }
                for (int t = 0; t < targets.Count && !asked; t++)
                {
                    var s = targets[t]?.TryCast<Structure>();
                    if (s == null || !s.IsAlive() || !_asked.Add(s.Pointer)) continue;
                    asked = true;
                    Plugin.Logger.LogInfo($"[DEBUG] scenario destroyobj: asking the host to destroy '{StructureSync.Name(s)}' of objective #{i}");
                    StructureSync.RequestDie(s);
                }
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario destroyobj: {e.GetType().Name}: {e.Message}"); }
    }

#if COOP_DEVTOOLS
    // "raze": in round 2 every PC's first squad shoots down one empty building of its own
    // (host the first, client the last) through the engine's damage path.
    internal static void Raze(TacticalManager tm)
    {
        if (tm.GetRound() < 2 || Replication.SyncPauseActive || !_done.Add("raze")) return;
        var mine = First(PlayerUnits(tm, local: true, vehicles: false)) ?? First(PlayerUnits(tm, local: true, vehicles: true));
        var full = new HashSet<(int, int)>();
        foreach (var a in DesyncDetector.AllActors(tm))
            try { if (a != null && ContainerSync.IsContained(a) && Pos(a) is Vector2Int q) full.Add((q.x, q.y)); } catch { }
        var list = tm.m_Structures;
        Structure pick = null;
        for (int i = 0; list != null && i < list.Count; i++)
        {
            var s = list[i];
            var p = s?.GetTile()?.GetTilePos();
            if (p == null || !s.IsAlive() || !s.IsBuilding() || full.Contains((p.Value.x, p.Value.y))) continue;
            pick = s;
            if (CoopNet.Mode == CoopMode.Host) break;
        }
        if (mine == null || pick == null) { Plugin.Logger.LogWarning($"[DEBUG] scenario raze: FAIL, squad={mine != null} building={pick != null}"); return; }
        Plugin.Logger.LogInfo($"[DEBUG] scenario raze: '{DesyncDetector.TemplateNameOf(mine)}' brings down '{StructureSync.Name(pick)}' {StructureSync.Where(pick)}");
        try { pick.OnDamageReceived(mine, null, new DamageInfo { Damage = 9999, ArmorPenetration = 999, IsAbleToPenetrate = true, TargetTile = pick.GetTile() }); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario raze threw {e.GetType().Name}: {e.Message}"); }
        Plugin.Logger.LogInfo($"[DEBUG] scenario raze: alive now {pick.IsAlive()}");
    }

    // "strafe": a CLIENT's squad gets the tripod minigun, sets it up and strafes a spawned
    // enemy over several picked tiles, through the same call the player's last click makes.
    // Two attacks. With "notilesfix" the other PCs replay the first one without the picked tiles.
    private static int _strafeStep, _strafeShots;
    private static float _strafeAt;
    private static Actor _strafer;
    private static int _strafeHoldRound = -1;
    private static float _strafeHoldUntil;
    // Auto combat would walk the squad off and spend its AP before the gun is up: it waits,
    // at most 30 s per round, until the squad has fired or cannot pay for an attack.
    internal static bool StrafeHolds
    {
        get
        {
            if (DebugSync.Has("rotate") && CoopNet.Mode == CoopMode.Host && TurnControl.IsMyTurn
                && !(_rotStep >= 4 && _rotRound == (TacticalManager.Get()?.GetRound() ?? 0)))
                return (TacticalManager.Get()?.GetRound() ?? 0) is 2 or 3;
            bool tiles = DebugSync.Has("tiles") && _tileStep < TileSkills.Length * 2;
            // Shots change morale too: nobody fires while the host's three steps run.
            bool morale = DebugSync.Has("twicemorale") && CoopNet.Mode == CoopMode.Host && _tmStep < 3;
            if (!morale && ((!tiles && (_strafeShots >= 2 || !DebugSync.Has("strafe"))) || CoopNet.Mode == CoopMode.Host)) return false;
            if (!TurnControl.IsMyTurn) return false;
            int round = TacticalManager.Get()?.GetRound() ?? 0;
            if (round < 2) return false;
            if (round != _strafeHoldRound) { _strafeHoldRound = round; _strafeHoldUntil = Time.realtimeSinceStartup + 30f; }
            return Time.realtimeSinceStartup < _strafeHoldUntil;
        }
    }
    private static void Strafe(TacticalManager tm)
    {
        const string gun = "specialweapon.tripod_minigun", attack = "active.tripod_minigun_strafing";
        float now = Time.realtimeSinceStartup;
        if (_strafeShots >= 2 || now < _strafeAt || !TurnControl.IsMyTurn) return;
        _strafeAt = now + 0.5f;
        if (_strafer == null || _strafer.IsDying())
        {
            _strafer = First(PlayerUnits(tm, local: true, vehicles: false));
            _strafeStep = 0;
            if (_strafer == null) return;
        }
        var at = Pos(_strafer);
        if (at == null || _strafer.IsTurnDone() || ContainerSync.IsContained(_strafer)) return;
        if (_strafeStep == 0)
        {
            DebugSync.Request($"giveitem|{at.Value.x}|{at.Value.y}|{gun}");
            SpawnNear(_strafer, "enemy.pirate_outcasts", 5, 7, "strafe");
            _strafeStep = 1; _strafeAt = now + 3f;
            return;
        }
        if (!DebugSync.MakeActiveFirst(tm, _strafer)) return;
        var skill = _strafer.GetSkills()?.GetSkillByID(attack)?.TryCast<Menace.Tactical.Skills.Skill>();
        if (skill == null) { Plugin.Logger.LogWarning($"[DEBUG] scenario strafe: '{attack}' is not on the squad"); _strafeAt = now + 10f; return; }
        if (!skill.IsUsable())
        {
            Plugin.Logger.LogInfo($"[DEBUG] scenario strafe: not usable yet, AP {_strafer.GetActionPoints()}, setting the gun up");
            if (!_strafer.IsDeployed()) DebugSync.UseSkill(_strafer, "stance.deploy", _strafer.GetLastTile(), "set up");
            else if (!_strafer.IsHeavyWeaponDeployed()) _strafer.SetHeavyWeaponDeployed(true);   // the engine's second condition (IsWeaponSetupRequired)
            else _strafeHoldUntil = 0f;   // set up, so it is the AP: the squad is done for this round
            _strafeAt = now + 2f;
            return;
        }
        if (_strafer.GetActionPoints() < 50) { _strafeHoldUntil = 0f; return; }   // IsUsable does not look at the AP: next round
        var from = _strafer.GetLastTile();
        Actor enemy = null;
        foreach (var e in DesyncDetector.AllActors(tm))
            try
            {
                if (e == null || e.IsDying() || Ownership.IsKnownPlayerUnit(e) || e.IsAlliedWithPlayer()) continue;
                if (skill.IsUsableOn(e.GetLastTile(), from)) { enemy = e; break; }
            }
            catch { }
        if (enemy == null) { Plugin.Logger.LogInfo("[DEBUG] scenario strafe: no enemy it can hit"); SpawnNear(_strafer, "enemy.pirate_outcasts", 5, 7, "strafe"); _strafeAt = now + 5f; return; }
        try
        {
            var tiles = PickTiles(skill, from, enemy.GetLastTile(), out var pick);
            int want = skill.GetTemplate().SelectableTiles;
            int ap = _strafer.GetActionPoints();
            _strafeShots++;
            Plugin.Logger.LogInfo($"[DEBUG] scenario strafe: attack {_strafeShots} at '{DesyncDetector.TemplateNameOf(enemy)}' over {tiles.Count} of {want} tile(s)");
            pick.OnSelectionCompleted(tiles);
            _strafeHoldUntil = now + 7f;   // no second attack while the pictures are taken
            Plugin.Logger.LogInfo($"[DEBUG] scenario strafe: AP {ap} -> {_strafer.GetActionPoints()}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario strafe threw {e.GetType().Name}: {e.Message}"); }
        _strafeAt = now + 8f;
    }

    private static Il2CppSystem.Collections.Generic.List<Tile> PickTiles(Menace.Tactical.Skills.Skill skill, Tile from, Tile first, out Menace.States.SelectAoETilesAction pick)
    {
        pick = new Menace.States.SelectAoETilesAction(skill, from, first);
        var tiles = new Il2CppSystem.Collections.Generic.List<Tile>();
        tiles.Add(first);
        while (tiles.Count < skill.GetTemplate().SelectableTiles)
        {
            Tile next = null;
            foreach (var t in pick.GetValidTiles(tiles)) if (t != null && !tiles.Contains(t)) { next = t; break; }
            if (next == null) break;
            tiles.Add(next);
        }
        return tiles;
    }

    // "tiles": the other attacks on several picked tiles, one after the other, by a CLIENT's squad.
    // Smoke and mines leave something on the ground, which every PC then logs (ReportPicked).
    private static readonly string[] TileSkills = { "active.vehicle_smoke_launcher", "active.vehicle_ap_mine_thrower_launch_mines", "active.shoot_laser_strider", "active.mod.minigun_strafing" };
    private static int _tileStep, _tileTries;     // step: 2 per attack (give it, use it)
    private static float _tileAt;
    private static void TileAttacks(TacticalManager tm)
    {
        float now = Time.realtimeSinceStartup;
        if (now < _tileAt || !TurnControl.IsMyTurn) return;
        _tileAt = now + 1f;
        var a = First(PlayerUnits(tm, local: true, vehicles: false));
        var at = a == null ? null : Pos(a);
        if (at == null || a.IsTurnDone() || ContainerSync.IsContained(a)) return;
        string id = TileSkills[_tileStep / 2];
        if (_tileStep % 2 == 0)
        {
            if (_tileStep == 0) SpawnNear(a, "enemy.pirate_outcasts", 4, 6, "tiles");
            DebugSync.EnsureSkillTemplatesLoaded();
            DebugSync.Request($"grantskill|{at.Value.x}|{at.Value.y}|{id}");
            _tileStep++; _tileTries = 0; _tileAt = now + 3f;
            return;
        }
        if (!DebugSync.MakeActiveFirst(tm, a)) return;
        try
        {
            var skill = a.GetSkills()?.GetSkillByID(id)?.TryCast<Menace.Tactical.Skills.Skill>();
            if (skill != null && a.GetActionPoints() < skill.GetTemplate().ActionPointCost) { _strafeHoldUntil = 0f; return; }   // next round
            var from = a.GetLastTile();
            Tile first = null;
            if (skill != null && skill.IsUsable())
            {
                foreach (var e in DesyncDetector.AllActors(tm))
                    if (e != null && !e.IsDying() && !Ownership.IsKnownPlayerUnit(e) && !e.IsAlliedWithPlayer() && skill.IsUsableOn(e.GetLastTile(), from)) { first = e.GetLastTile(); break; }
                for (int d = 2; first == null && d <= 4; d++)
                    for (int x = -d; first == null && x <= d; x++)
                        for (int y = -d; first == null && y <= d; y++)
                        {
                            if (Math.Max(Math.Abs(x), Math.Abs(y)) != d) continue;
                            var t = Replication.GetTileAt(at.Value.x + x, at.Value.y + y);
                            if (t != null && t.GetEntity() == null && skill.IsUsableOn(t, from)) first = t;
                        }
            }
            if (first == null)
            {
                if (++_tileTries < 5) return;
                Plugin.Logger.LogWarning($"[DEBUG] scenario tiles: '{id}' NOT TESTED (on the squad={skill != null}, usable={skill?.IsUsable()}, no tile)");
                _tileStep++;
                return;
            }
            var tiles = PickTiles(skill, from, first, out var pick);
            _tileStep++; _tileAt = now + 7f;
            Plugin.Logger.LogInfo($"[DEBUG] scenario tiles: '{id}' over {tiles.Count} of {skill.GetTemplate().SelectableTiles} tile(s), AP {a.GetActionPoints()}");
            pick.OnSelectionCompleted(tiles);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario tiles: '{id}' threw {e.GetType().Name}: {e.Message}"); if (_tileStep % 2 == 1) _tileStep++; }
    }

    private static readonly List<(float at, string skill, string tiles)> _picked = new();
    internal static void NotePicked(string skill, string tiles)
    {
        if (!string.IsNullOrEmpty(tiles)) _picked.Add((Time.realtimeSinceStartup + 5f, skill, tiles));
    }
    private static void ReportPicked()
    {
        if (_picked.Count == 0 || Time.realtimeSinceStartup < _picked[0].at) return;
        var (_, skill, tiles) = _picked[0];
        _picked.RemoveAt(0);
        var sb = new System.Text.StringBuilder();
        foreach (var xy in tiles.Split(';'))
        {
            var p = xy.Split(':');
            sb.Append($" {xy}=");
            try
            {
                var fx = Replication.GetTileAt(int.Parse(p[0]), int.Parse(p[1]))?.GetEffects();
                for (int i = 0; i < (fx?.Count ?? 0); i++) sb.Append($"{fx[i]?.GetTemplate()?.name}({fx[i]?.GetLifetime()})");
            }
            catch (Exception e) { sb.Append(e.GetType().Name); }
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario tiles: on the ground after '{skill}':{sb}");
    }

    // "mark" (#85): an enemy beside a CLIENT's unit puts the target marking on it in the
    // enemy's turn. Every PC logs which units carry the marking, whenever that changes.
    private static int _markStep, _markTries;
    private static float _markAt;
    private static string _markLast;
    private static Actor _marked;
    private static void Mark(TacticalManager tm)
    {
        const string enemy = "enemy.construct_soldier_tier1", skill = "mark_target_constructs", effect = "effect.designated_target";
        float now = Time.realtimeSinceStartup;
        if (now < _markAt) return;
        _markAt = now + 0.25f;
        var on = new List<string>();
        foreach (var a in DesyncDetector.AllActors(tm))
            try
            {
                if (a == null || a.IsDying() || a.GetSkills()?.GetSkillByID(effect, null) == null) continue;
                var p = Pos(a);
                on.Add($"{DesyncDetector.TemplateNameOf(a)}@({p?.x},{p?.y})");
            }
            catch { }
        on.Sort(StringComparer.Ordinal);
        string list = string.Join(" ", on);
        if (list != (_markLast ?? ""))
            Plugin.Logger.LogInfo($"[DEBUG] scenario mark: round {tm.GetRound()} faction {tm.GetActiveFactionID()} marked now: [{list}]");
        _markLast = list;

        if (CoopNet.Mode != CoopMode.Host || tm.GetRound() < 2) return;
        if (_markStep == 0)
        {
            if (tm.IsPlayerTurn() || Replication.SyncPauseActive) return;   // spawned as its turn begins, or our squads shoot it first
            _marked = First(PlayerUnits(tm, local: false, vehicles: true)) ?? First(PlayerUnits(tm, local: false, vehicles: false));
            if (_marked == null || !SpawnNear(_marked, enemy, 3, 5, "mark")) { _markAt = now + 5f; return; }
            _markStep = 1;
            return;
        }
        if (_markStep != 1 || tm.IsPlayerTurn() || TacticalManager.IsSkillBusy() || TacticalManager.IsAnyActorMoving()) return;
        var who = tm.GetActiveActor();
        if (who == null || who.IsDying() || DesyncDetector.TemplateNameOf(who) != enemy) return;
        if (_marked == null || _marked.IsDying()) { _markStep = 0; return; }
        if (on.Exists(x => x.StartsWith(DesyncDetector.TemplateNameOf(_marked), StringComparison.Ordinal))) { _markStep = 2; return; }   // it did so by itself
        bool ok = DebugSync.UseSkill(who, skill, _marked.GetLastTile(), "marks a client's unit");
        Plugin.Logger.LogInfo($"[DEBUG] scenario mark: '{enemy}' marks '{DesyncDetector.TemplateNameOf(_marked)}': {(ok ? "OK" : "refused")}");
        if (ok) _markStep = 2;
        else if (++_markTries >= 12) { _markStep = 3; Plugin.Logger.LogWarning("[DEBUG] scenario mark: FAIL, never allowed"); }
    }

    // "vehmark" (#85), together with "mark": a CLIENT's tank is marked, and a missile team
    // fires at it from above. Every PC logs the tank's effects, HP and who detects it.
    private const string AtgmTeam = "enemy.rogue_army_atgm_weapon_team";
    private static int _vmStep, _vmTries;
    private static float _vmAt, _vmLook;
    private static string _vmSeen;
    private static void VehMark(TacticalManager tm, bool host)
    {
        float now = Time.realtimeSinceStartup;
        if (now < _vmLook) return;
        _vmLook = now + 0.1f;
        Actor tank = null, team = null;
        foreach (var x in DesyncDetector.AllActors(tm))
        {
            if (x == null || x.IsDying()) continue;
            string n = DesyncDetector.TemplateNameOf(x);
            if (n == Tank) tank = x; else if (n == AtgmTeam) team = x;
        }
        if (tank != null)
        {
            var fx = new List<string>();
            var all = tank.GetSkills()?.GetAllSkills();
            for (int i = 0; all != null && i < all.Count; i++)
            {
                string id = null;
                try { id = all[i]?.GetID(); } catch { }
                if (id != null && id.StartsWith("effect.", StringComparison.Ordinal)) fx.Add(id);
            }
            fx.Sort(StringComparer.Ordinal);
            string det = "";
            for (int k = 1; k < 10; k++) try { if (tank.IsDetectedByFaction(k)) det += k; } catch { }
            string s = $"owner={Ownership.OwnerOf(tank)} HP {tank.GetHitpoints()} armour {tank.GetArmorDurability()} detected by [{det}] effects [{string.Join(" ", fx)}]";
            if (s != _vmSeen) { _vmSeen = s; Plugin.Logger.LogInfo($"[VEHMARK] r{tm.GetRound()} f{tm.GetActiveFactionID()} tank {s}"); }
        }
        else if (_vmSeen != null) { _vmSeen = null; Plugin.Logger.LogInfo($"[VEHMARK] r{tm.GetRound()} the tank is gone"); }

        if (!host || now < _vmAt || tm.GetRound() < 2 || Replication.SyncPauseActive) return;
        _vmAt = now + 0.25f;
        if (_vmStep == 0)
        {
            if (!PlayerPhase(tm)) return;
            if (tank != null) { _vmStep = 1; return; }
            var who = First(PlayerUnits(tm, local: false, vehicles: false));
            var p = Pos(who);
            var t = p == null ? null : FreeTileNear(p.Value.x, p.Value.y, 2, 5)?.GetTilePos();
            if (t != null) DebugSync.Request($"spawn|{Tank}|{t.Value.x}|{t.Value.y}|Player");
            _vmAt = now + 4f;
            return;
        }
        if (tank == null || tm.IsPlayerTurn()) return;
        if (_vmStep == 1)
        {
            DebugSync.EnsureSkillTemplatesLoaded();
            if (SpawnNear(tank, AtgmTeam, 7, 12, "vehmark")) _vmStep = 2;
            _vmAt = now + 2f;
            return;
        }
        if (_vmStep != 2 || team == null || TacticalManager.IsSkillBusy() || TacticalManager.IsAnyActorMoving()) return;
        var active = tm.GetActiveActor();
        if (active == null || active.Pointer != team.Pointer) return;
        bool ok = DebugSync.UseSkill(team, "atgm.indirect_fire", tank.GetLastTile(), "fires at a client's tank from above");
        Plugin.Logger.LogInfo($"[VEHMARK] missile from above: {(ok ? "OK" : "refused")}");
        if (ok || ++_vmTries >= 12) _vmStep = 3;
    }

    internal static IEnumerable<Actor> PhotoSquads(TacticalManager tm) => PlayerUnits(tm, null, false);

    // "wrongbuilding" (#71): just before a joiner's board is restored, put the crews the
    // HOST has in a building into another one, far away. coop_mid has exactly four
    // buildings for its four crews (2026-12-13), so they swap places.
    // The restore must log "aboard something else" and the final check pass.
    internal static void WrongBuildings(string snapshot)
    {
        if (!DebugSync.Has("wrongbuilding") || !_done.Add("wrongbuilding")) return;
        var tm = TacticalManager.Get();
        var list = tm?.m_Structures;
        if (list == null) return;
        var crews = DesyncDetector.InBuildingsOnHost(tm, snapshot);
        var used = new HashSet<IntPtr>();
        int put = 0;
        foreach (var (a, x, y) in crews)
        {
            try
            {
                if (a.IsDying() || ContainerSync.IsContained(a)) continue;
                var own = tm.GetMap()?.GetTile(x, y)?.GetEntity();
                var far = new List<(int d, Structure s)>();
                for (int i = 0; i < list.Count; i++)
                {
                    var s = list[i];
                    var q = s != null && s.IsAlive() && !used.Contains(s.Pointer) && (own == null || own.Pointer != s.Pointer) && s.IsContainerForEntities()
                            && !s.IsContainingAnotherEntity() && a.IsContainableWithin(s) ? s.GetTile()?.GetTilePos() : null;
                    if (q != null) far.Add((Math.Abs(q.Value.x - x) + Math.Abs(q.Value.y - y), s));
                }
                far.Sort((l, r) => r.d.CompareTo(l.d));
                for (int i = 0; i < far.Count && i < 12; i++)
                {
                    if (!ContainerSync.EnterTileLikeEngine(a, far[i].s.GetTile(), "a wrong building")) continue;
                    used.Add(far[i].s.Pointer);
                    put++;
                    break;
                }
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario wrongbuilding: {e.GetType().Name}"); }
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario wrongbuilding: {put} of the host's {crews.Count} garrison(s) sent into wrong buildings before the restore");
    }

    // "crush" (#102): the host, still alone, loses ground features the way a vehicle
    // flattens them (EnvironmentFeatureInstance.RemoveFromTile), before anyone joins.
    internal static void CrushFeatures(TacticalManager tm)
    {
        if (CoopNet.Mode != CoopMode.Host || tm.GetRound() < 2 || !_done.Add("crush")) return;
        var map = tm.GetMap();
        int gone = 0;
        for (int x = 0; x < 512 && gone < 5 && map?.GetTile(x, 0) != null; x++)
            for (int y = 0; y < 512 && gone < 5 && map.GetTile(x, y) != null; y++)
                try
                {
                    var f = map.GetTile(x, y)?.GetEnvironmentFeature();
                    if (f?.Template == null || !f.Template.IsDestroyedByVehicle) continue;
                    f.RemoveFromTile();
                    gone++;
                }
                catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario crush: {e.GetType().Name}"); }
        Plugin.Logger.LogInfo($"[DEBUG] scenario crush: {gone} ground feature(s) flattened in round {tm.GetRound()}");
    }
    // "twicemorale": a host squad loses morale in a hit, recovers on every PC by itself (not
    // relayed), then loses the same amount again. The second loss has to arrive too.
    private static int _tmStep;
    private static float _tmAt, _tmFull;
    private static string _tmSeen;
    private static Actor _tmWho;
    private static void TwiceMorale(TacticalManager tm, bool host)
    {
        if (_tmWho == null)
        {
            foreach (var a in PlayerUnits(tm, local: null, vehicles: false)) if (Ownership.IsLocal(a) == host) { _tmWho = a; break; }
            if (_tmWho == null) return;
            _tmFull = _tmWho.GetMorale();
        }
        string s = $"{_tmWho.GetMorale():F0}";
        if (s != _tmSeen) { _tmSeen = s; Plugin.Logger.LogInfo($"[DEBUG] scenario twicemorale: '{DesyncDetector.TemplateNameOf(_tmWho)}' morale {s}"); }
        float now = Time.realtimeSinceStartup;
        if (_tmStep >= 3) return;
        if (!host)
        {
            // The recovery, worked out here like the engine does at a turn end.
            if (_tmStep == 0 && _tmWho.GetMorale() < _tmFull - 5f) { _tmStep = 1; _tmAt = now + 2f; }
            else if (_tmStep == 1 && now >= _tmAt) { _tmStep = 3; _tmWho.SetMorale(_tmFull); }
            return;
        }
        if (!TurnControl.IsMyTurn || now < _tmAt) return;
        _tmAt = now + (_tmStep == 1 ? 3f : 2f);
        if (_tmStep == 1) _tmWho.SetMorale(_tmFull);
        else
        {
            SuppressionSyncPatches.DevAsOwnHit = true;
            try { _tmWho.SetMorale(_tmFull - 10f); } finally { SuppressionSyncPatches.DevAsOwnHit = false; }
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario twicemorale: {(_tmStep == 0 ? "lost 10" : _tmStep == 1 ? "recovered" : "lost 10 again")}");
        _tmStep++;
    }

    // "rotate" (#93): the host gets a tank and turns it the way a player does: mark a tile,
    // cancel, mark the same tile, confirm. With "rotateold" round 2 runs as before the fix.
    // Every PC logs the tank's facing and AP after each step; they have to be equal.
    private const string Tank = "player_vehicle.cveh_heavy_tank", TurnSkill = "special.vehicle_rotation";
    private static int _rotStep, _rotRound;
    private static float _rotAt;
    private static string _rotSeen;
    private static void Rotate(TacticalManager tm, bool host)
    {
        VehicleTurn.OldWay = tm.GetRound() == 2 && DebugSync.Has("rotateold");
        Actor tank = null;
        foreach (var x in DesyncDetector.AllActors(tm)) if (x != null && !x.IsDying() && DesyncDetector.TemplateNameOf(x) == Tank) { tank = x; break; }
        if (tank != null)
        {
            string s = $"facing {(int)tank.GetDirection()} AP {tank.GetActionPoints()}";
            if (s != _rotSeen) { _rotSeen = s; Plugin.Logger.LogInfo($"[DEBUG] scenario rotate: r{tm.GetRound()} oldway={VehicleTurn.OldWay} tank {s}"); }
        }
        float now = Time.realtimeSinceStartup;
        if (!host || !TurnControl.IsMyTurn || now < _rotAt || tm.GetRound() > 3) return;
        _rotAt = now + 2f;
        if (tank == null)
        {
            var p = Pos(First(PlayerUnits(tm, local: true, vehicles: false)));
            var t = p == null ? null : FreeTileNear(p.Value.x, p.Value.y, 2, 5)?.GetTilePos();
            if (t == null) return;
            DebugSync.EnsureSkillTemplatesLoaded();
            DebugSync.Request($"spawn|{Tank}|{t.Value.x}|{t.Value.y}|Player");
            _rotAt = now + 4f;
            return;
        }
        if (_rotRound != tm.GetRound()) { _rotRound = tm.GetRound(); _rotStep = 0; }
        if (_rotStep >= 4) return;
        var at = Pos(tank);
        if (at == null || !DebugSync.MakeActiveFirst(tm, tank)) return;
        var skill = tank.GetSkills()?.GetSkillByID(TurnSkill)?.TryCast<Menace.Tactical.Skills.Skill>();
        if (skill == null) { DebugSync.Request($"grantskill|{at.Value.x}|{at.Value.y}|{TurnSkill}"); _rotAt = now + 3f; return; }
        try
        {
            if (_rotStep == 1) foreach (var h in skill.GetSkillEventHandlers()) h?.TryCast<Menace.Tactical.Skills.Effects.VehicleRotationHandler>()?.OnCancel();
            else
            {
                // The tile behind or beside it, whichever it does not face.
                int dx = _rotRound == 2 ? 1 : -1;
                var tile = Replication.GetTileAt(at.Value.x + dx, at.Value.y) ?? Replication.GetTileAt(at.Value.x - dx, at.Value.y);
                skill.Use(tile, Menace.Tactical.Skills.UsageParameter.Default);
            }
            string what = _rotStep switch { 0 => "marked", 1 => "cancelled", 2 => "marked again", _ => "confirmed" };
            Plugin.Logger.LogInfo($"[DEBUG] scenario rotate: r{_rotRound} {what}, facing {(int)tank.GetDirection()} AP {tank.GetActionPoints()}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario rotate: step {_rotStep} threw {e.GetType().Name}: {e.Message}"); }
        _rotStep++;
    }
#endif

    private static Actor First(IEnumerable<Actor> e) { foreach (var a in e) return a; return null; }

    private static bool PlayerPhase(TacticalManager tm)
    {
        try { return tm.GetActiveFactionID() == tm.GetPlayerFaction().GetIndex() && !Replication.SyncPauseActive; }
        catch { return false; }
    }

    internal static void Tick(TacticalManager tm)
    {
        if (tm == null || !CoopNet.Connected || !Ownership.Active) return;
        int r;
        try { r = tm.GetRound(); } catch { return; }
        if (r < 2) return;
        bool host = CoopNet.Mode == CoopMode.Host;
        // Enemy triggers are spawned when the ENEMY phase begins, so they act before
        // our units can shoot them (r182/r183: the auto-combat brain killed or pinned
        // every one spawned in our phase before its first turn).
        if (host && !PlayerPhase(tm) && !Replication.SyncPauseActive)
        {
            if (DebugSync.Has("acid") && _done.Add("acid")) Acid(tm);
            if (DebugSync.Has("fire") && _done.Add("fire")) Fire(tm);
            if (DebugSync.Has("perkfire") && _done.Add("perkfire")) PerkFire(tm);
        }
#if COOP_DEVTOOLS
        ReportPicked();
        if (DebugSync.Has("mark")) Mark(tm);   // in every phase: the enemy does the marking
        if (DebugSync.Has("vehmark")) VehMark(tm, CoopNet.Mode == CoopMode.Host);
#endif
        if (!PlayerPhase(tm)) return;
#if COOP_DEVTOOLS
        if (DebugSync.Has("raze")) Raze(tm);
        if (DebugSync.Has("rotate")) Rotate(tm, host);
        if (DebugSync.Has("twicemorale")) TwiceMorale(tm, host);
        if (!host && DebugSync.Has("tiles") && _tileStep < TileSkills.Length * 2) TileAttacks(tm);
        else if (!host && DebugSync.Has("strafe")) Strafe(tm);
#endif
        if (!host && DebugSync.Has("mgburst")) MgBurst(tm);
        if (DebugSync.Has("bunker")) Bunker(tm, host);
        if (!host && DebugSync.Has("moddmg") && _done.Add("moddmg")) ModDmg(tm);
        if (host && DebugSync.Has("rally") && r >= 3) Rally(tm);
        if (!host && DebugSync.Has("wrongtruck") && r >= 3) WrongTruck(tm);
        if (DebugSync.Has("dot") && r >= 3 && _done.Add("dotstrong")) StrongAcid();
        if (host && DebugSync.Has("dot") && r >= 3 && _done.Add("dot")) Dot(tm);
    }

    // "dot" (#39): acid on every squad on the board, so its damage falls at each squad's turn
    // end: on the host inside the replay of a guest's order, and, with "rally" or "gpanic",
    // inside a skip the host held back. Compare the squads' HP and the hash on all logs.
    // Armour stopped the vanilla acid (kills-2027-01-01-132612: every tick -1, no HP lost), so
    // on both rigs it goes straight to the health, in this game's memory only.
    private static void StrongAcid()
    {
        DebugSync.EnsureSkillTemplatesLoaded();
        int n = 0;
        try
        {
            var hs = DebugSync.FindByName<Menace.Tactical.Skills.SkillTemplate>("effect.acid_construct_short")?.EventHandlers;
            for (int i = 0; i < (hs?.Count ?? 0); i++)
            {
                var t = hs[i]?.TryCast<Menace.Tactical.Skills.Effects.DamageOverTime>();
                if (t == null) continue;
                Plugin.Logger.LogInfo($"[DEBUG] scenario dot: vanilla acid {t.DamagePerTurn} per turn, {t.ElementsHit} hit, penetration {t.ArmorPenetration}");
                t.DamagePerTurn = 4f; t.ElementsHit = 1; t.ArmorPenetration = 500f; t.DamagesArmorFirst = false;
                n++;
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario dot: {e.GetType().Name}: {e.Message}"); }
        Plugin.Logger.LogInfo($"[DEBUG] scenario dot: {n} acid effect(s) made strong here");
    }

    private static void Dot(TacticalManager tm)
    {
        const string acid = "active.acid_damage_short";
        DebugSync.EnsureSkillTemplatesLoaded();
        int n = 0;
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || a.IsDying() || !Ownership.IsKnownPlayerUnit(a) || ContainerSync.IsContained(a)) continue;
                if (!DesyncDetector.TemplateNameOf(a).StartsWith("player_squad.")) continue;
                var p = Pos(a);
                if (p == null) continue;
                DebugSync.Request($"grantskill|{p.Value.x}|{p.Value.y}|{acid}");
                n++;
            }
            catch { }
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario dot: '{acid}' on {n} squad(s)");
    }

    // "wrongtruck" (#89), client: what a relayed Enter and the snapshot's repair do with a
    // vehicle that takes no passengers. First through our own two paths (both must refuse),
    // then the engine's bare Enter, as before 5.6.0, to see whether it boards it at all.
    private static int _wtStep;
    private static float _wtAt;
    private static Actor _wtWho;
    private static void WrongTruck(TacticalManager tm)
    {
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (_wtStep == 2 || now < _wtAt) return;
        if (_wtStep == 1)
        {
            _wtStep = 2;
            Plugin.Logger.LogInfo($"[DEBUG] scenario wrongtruck: 3 s after the engine's own Enter: '{DesyncDetector.TemplateNameOf(_wtWho)}' contained={ContainerSync.IsContained(_wtWho)}");
            return;
        }
        Actor who = null, truck = null, carrier = null;
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || a.IsDying() || ContainerSync.IsContained(a)) continue;
                string n = DesyncDetector.TemplateNameOf(a);
                if (Ownership.IsKnownPlayerUnit(a) && Ownership.IsLocal(a) && n.StartsWith("player_squad.")) { who ??= a; continue; }
                if (!n.Contains("vehicle") && !n.Contains("truck")) continue;
                if (a.IsContainerForEntities()) carrier ??= a; else truck ??= a;
            }
            catch { }
        }
        if (who == null || truck == null) return;   // next round, perhaps
        var tt = truck.GetLastTile();
        var tp = Pos(truck).Value;
        bool repair = ContainerSync.EnterTileLikeEngine(who, tt, DesyncDetector.TemplateNameOf(truck));
        Replication.ApplyContainer(who, new CoopMsg { T = "move", CtX = tp.x, CtY = tp.y }, tt);
        bool order = who.m_EnterContainerAfterMovement != null;
        bool control = false;
        if (carrier != null)
        {
            var cp = Pos(carrier).Value;
            Replication.ApplyContainer(who, new CoopMsg { T = "move", CtX = cp.x, CtY = cp.y }, carrier.GetLastTile());
            control = who.m_EnterContainerAfterMovement != null;
        }
        who.m_EnterContainerAfterMovement = null;
        Plugin.Logger.LogInfo($"[DEBUG] scenario wrongtruck: '{DesyncDetector.TemplateNameOf(who)}' into '{DesyncDetector.TemplateNameOf(truck)}' ({tp.x},{tp.y}): repair={repair} order={order} (both must be False); "
            + (carrier == null ? "no real carrier on the board" : $"real carrier '{DesyncDetector.TemplateNameOf(carrier)}' order={control} (must be True)"));
        bool prev = Replication.ApplyingRemote, bare = false;
        Replication.ApplyingRemote = true;
        try { MovementAction act = MovementAction.Enter | MovementAction.Teleport; bare = who.MoveTo(tt, ref act, (MovementFlags)(1 | 2 | 4 | 8)); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario wrongtruck: bare Enter threw {e.GetType().Name}"); }
        finally { Replication.ApplyingRemote = prev; }
        Plugin.Logger.LogInfo($"[DEBUG] scenario wrongtruck: the engine's own Enter: {(bare ? "ACCEPTED" : "refused")}, contained={ContainerSync.IsContained(who)}");
        _wtWho = who; _wtStep = 1; _wtAt = now + 3f;
    }

    private static void Acid(TacticalManager tm)
    {
        EnsureEntityTemplatesLoaded();
        var aliens = Names<EntityTemplate>(n => n.StartsWith("enemy.alien"));
        Plugin.Logger.LogInfo($"[DEBUG] scenario acid: alien templates: {string.Join(" ", aliens)}");
        string pick = aliens.Find(n => n.Contains("acid") || n.Contains("spit") || n.Contains("bombard") || n.Contains("spore"));
        if (pick == null) { Plugin.Logger.LogWarning("[DEBUG] scenario acid: no acid alien template by name -- see the list above"); return; }
        var target = First(PlayerUnits(tm, local: false, vehicles: false)) ?? First(PlayerUnits(tm, local: false, vehicles: true));
        if (target == null) { Plugin.Logger.LogWarning("[DEBUG] scenario acid: no client unit"); return; }
        // 3-5 tiles out, at the enemy phase: at 2 tiles in our phase it was pinned by
        // our MG before it ever fired (r182).
        SpawnNear(target, pick, 3, 5, "acid");
    }

    private static void Fire(TacticalManager tm)
    {
        var target = First(PlayerUnits(tm, local: false, vehicles: true)) ?? First(PlayerUnits(tm, local: null, vehicles: true));
        if (target == null) { Plugin.Logger.LogWarning("[DEBUG] scenario fire: no player vehicle"); return; }
        SpawnNear(target, "enemy.pirate_flamethrower_team", 2, 3, "fire");
    }

    private static void PerkFire(TacticalManager tm)
    {
        int n = 0;
        foreach (var a in new List<Actor>(PlayerUnits(tm, local: null, vehicles: false)))
        {
            var p = Pos(a);
            if (p == null) continue;
            foreach (var perk in new[] { "perk.counter_strike", "perk.overtime_murdock" })
                DebugSync.Request($"grantskill|{p.Value.x}|{p.Value.y}|{perk}");
            if (SpawnNear(a, "enemy.pirate_outcasts", 2, 3, "perkfire")) n++;
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario perkfire: perks + an enemy beside {n} squad(s)");
    }

    // Client side: our tank's twin-MG area attack at an enemy in range; spawn one
    // first (once) if none is in range.
    private static int _mgStep;
    private static void MgBurst(TacticalManager tm)
    {
        if (_mgStep >= 3 || !TurnControl.IsMyTurn) return;
        var tank = First(PlayerUnits(tm, local: true, vehicles: true));
        if (tank == null) return;
        Menace.Tactical.Skills.Skill skill = null;
        try
        {
            var all = tank.GetSkills()?.GetAllSkills();
            for (int i = 0; i < (all?.Count ?? 0); i++)
            {
                var s = all[i]?.TryCast<Menace.Tactical.Skills.Skill>();
                string id = s?.GetID() ?? "";
                if (id.Contains("twin") && id.Contains("suppress") && !id.Contains("medium")) { skill = s; break; }
            }
        }
        catch { }
        if (skill == null) { if (_mgStep == 0) Plugin.Logger.LogWarning("[DEBUG] scenario mgburst: our vehicle has no twin-MG suppression skill (run with mbt)"); _mgStep = 3; return; }
        var tp = Pos(tank).Value;
        Actor enemy = null;
        foreach (var e in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (e == null || e.IsDying() || Ownership.IsKnownPlayerUnit(e) || e.IsAlliedWithPlayer()) continue;
                var ep = Pos(e);
                if (ep != null && Math.Max(Math.Abs(ep.Value.x - tp.x), Math.Abs(ep.Value.y - tp.y)) <= 7) { enemy = e; break; }
            }
            catch { }
        }
        if (enemy == null)
        {
            if (_mgStep == 0) { _mgStep = 1; SpawnNear(tank, "enemy.pirate_outcasts", 4, 6, "mgburst"); }
            return;
        }
        _mgStep = 3;
        var et = enemy.GetLastTile();
        bool ok = false;
        try { ok = skill.Use(et, Menace.Tactical.Skills.UsageParameter.Default); } catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario mgburst: Use threw {e.GetType().Name}"); }
        Plugin.Logger.LogInfo($"[DEBUG] scenario mgburst: '{skill.GetID()}' from our tank at '{DesyncDetector.TemplateNameOf(enemy)}': {(ok ? "used" : "refused")}");
    }

    // Host: give our Pike a rally skill; once Pike has it, break a client's squad
    // the way an enemy hit does (as gpanic) and rally it in the same step.
    private static int _rallyStep;
    private static string _rallySkill;
    private static void Rally(TacticalManager tm)
    {
        if (_rallyStep >= 3 || !TurnControl.IsMyTurn) return;
        Actor victim = null, pike = null;
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || a.IsDying() || !Ownership.IsKnownPlayerUnit(a) || ContainerSync.IsContained(a)) continue;
                string n = DesyncDetector.TemplateNameOf(a);
                if (!Ownership.IsLocal(a) && n.StartsWith("player_squad.") && a.GetMorale() > 1f) victim ??= a;
                // Any squad of the host's will do (it is granted the skill); Pike if he is
                // one, as in building_test. New saves have other crews.
                if (Ownership.IsLocal(a) && n.StartsWith("player_squad.") && !a.IsTurnDone() && (pike == null || n.Contains("pike"))) pike = a;
            }
            catch { }
        }
        if (victim == null || pike == null) return;
        if (_rallyStep == 0)
        {
            DebugSync.EnsureSkillTemplatesLoaded();
            var cands = Names<Menace.Tactical.Skills.SkillTemplate>(n => n.Contains("rally") || n.Contains("discipline") || n.Contains("taking_command") || n.Contains("inspire") || n.Contains("morale"));
            Plugin.Logger.LogInfo($"[DEBUG] scenario rally: candidate skills: {string.Join(" ", cands)}");
            _rallySkill = cands.Find(n => n.Contains("rally") && n.StartsWith("active.")) ?? cands.Find(n => n.Contains("rally") && !n.StartsWith("effect."));
            if (_rallySkill == null) { Plugin.Logger.LogWarning("[DEBUG] scenario rally: no rally skill by name -- see the list above"); _rallyStep = 3; return; }
            var pp = Pos(pike).Value;
            DebugSync.Request($"grantskill|{pp.x}|{pp.y}|{_rallySkill}");
            _rallyStep = 1;
            return;
        }
        var skill = pike.GetSkills()?.GetSkillByID(_rallySkill, null)?.TryCast<Menace.Tactical.Skills.Skill>();
        if (skill == null) { if (++_rallyStep >= 3) Plugin.Logger.LogWarning($"[DEBUG] scenario rally: '{_rallySkill}' not on {DesyncDetector.TemplateNameOf(pike)}"); return; }
        _rallyStep = 3;
        // Break it: our copy to 0, the owner gets the hit's esup (as gpanic).
        bool prev = Replication.ApplyingRemote;
        Replication.ApplyingRemote = true;
        try { victim.SetMorale(0f); } finally { Replication.ApplyingRemote = prev; }
        var vp = Pos(victim).Value;
        var msg = new CoopMsg { T = "esup", AX = vp.x, AY = vp.y, Prm = (int)Math.Round(victim.GetSuppression()), Seed = 0 };
        Replication.StampIds(msg, victim, isOrder: false);
        CoopNet.Send(msg);
        int apBefore = -1; try { apBefore = victim.GetActionPoints(); } catch { }
        Plugin.Logger.LogInfo($"[DEBUG] scenario rally: broke '{DesyncDetector.TemplateNameOf(victim)}' (now {victim.GetMoraleState()}, ap {apBefore}); {DesyncDetector.TemplateNameOf(pike)} rallies it");
        bool ok = false;
        try { ok = skill.Use(victim.GetLastTile(), Menace.Tactical.Skills.UsageParameter.Default); } catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario rally: Use threw {e.GetType().Name}"); }
        // v0.8.0 first run: refused (Pike out of range on the new deployment). The
        // test is the rally's RELAY, not its range rule -- force it and say so.
        if (!ok)
        {
            var pp = Pos(pike).Value;
            Plugin.Logger.LogInfo($"[DEBUG] scenario rally: refused at range {DesyncDetector.TemplateNameOf(pike)}({pp.x},{pp.y}) -> ({vp.x},{vp.y}); forcing with IgnoreUsabilityCheck");
            try { ok = skill.Use(victim.GetLastTile(), Menace.Tactical.Skills.UsageParameter.IgnoreUsabilityCheck); } catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario rally: forced Use threw {e.GetType().Name}"); }
        }
        Plugin.Logger.LogInfo($"[DEBUG] scenario rally: '{_rallySkill}' {(ok ? "used" : "refused")}; here now ap {victim.GetActionPoints()}, morale {victim.GetMorale():F0}, {victim.GetMoraleState()}");
    }

    // ---- bunker (#82, user 2026-12-06: "spawn a building and put a unit in it") ----
    // host:   spawns an enterable building (the template of one already on the map)
    //         2-3 tiles from a CLIENT squad, synced; once that squad is inside on
    //         the host too, destroys the building locally, as an enemy shot would.
    // client: walks its squad into the nearest empty building (its own order).
    // Compare: the squad's fate, [KILL]/ROSTER and the hash on both logs.
    private static int _bunkerStep;
    private static void Bunker(TacticalManager tm, bool host)
    {
        if (_bunkerStep >= 9) return;
        if (host) BunkerHost(tm); else BunkerClient(tm);
    }

    private static Structure EmptyBuildingNear(TacticalManager tm, Vector2Int p, int maxD)
    {
        Structure best = null; int bestD = int.MaxValue;
        var list = tm.m_Structures;
        for (int i = 0; i < (list?.Count ?? 0); i++)
        {
            try
            {
                var st = list[i];
                if (st == null || !st.IsAlive() || !st.IsContainerForEntities() || st.IsContainingAnotherEntity()) continue;
                var q = st.GetTile()?.GetTilePos();
                if (q == null) continue;
                int d = Math.Max(Math.Abs(q.Value.x - p.x), Math.Abs(q.Value.y - p.y));
                if (d <= maxD && d < bestD) { bestD = d; best = st; }
            }
            catch { }
        }
        return best;
    }

    private static void BunkerHost(TacticalManager tm)
    {
        if (_bunkerStep == 0)
        {
            if (!TurnControl.IsMyTurn) return;
            var sq = First(PlayerUnits(tm, local: false, vehicles: false));
            if (sq == null) return;
            _bunkerStep = 1;
            string tmpl = null; int hp = 0;
            var list = tm.m_Structures;
            var kinds = new List<string>();
            for (int i = 0; i < (list?.Count ?? 0); i++)
            {
                try
                {
                    var st = list[i];
                    if (st == null || !st.IsContainerForEntities()) continue;
                    string n = st.GetTemplate()?.name;
                    if (n == null) continue;
                    if (!kinds.Contains(n)) kinds.Add(n);
                    if (tmpl == null) { tmpl = n; hp = Math.Max(1, st.GetHitpointsMax()); }
                }
                catch { }
            }
            Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: enterable building kinds on the map: {string.Join(" ", kinds)}");
            if (tmpl == null)
            {
                EnsureEntityTemplatesLoaded();
                var c = Names<EntityTemplate>(n => n.Contains("bunker") || n.Contains("building"));
                Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: building templates: {string.Join(" ", c)}");
                tmpl = c.Find(n => n.Contains("bunker")) ?? (c.Count > 0 ? c[0] : null);
                hp = 100;
            }
            if (tmpl == null) { Plugin.Logger.LogWarning("[DEBUG] scenario bunker: no building template -- the client uses an existing building"); return; }
            var p = Pos(sq).Value;
            Tile t = null;
            for (int d = 2; d <= 3 && t == null; d++)
                for (int dx = -d; dx <= d && t == null; dx++)
                    for (int dy = -d; dy <= d && t == null; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != d) continue;
                        var c = Replication.GetTileAt(p.x + dx, p.y + dy);
                        try { if (c != null && c.IsEmpty() && !c.HasStructure()) t = c; } catch { }
                    }
            if (t == null) { Plugin.Logger.LogWarning("[DEBUG] scenario bunker: no free tile beside the client squad"); return; }
            var tp = t.GetTilePos();
            Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: spawning '{tmpl}' (hp {hp}) at ({tp.x},{tp.y}) beside '{DesyncDetector.TemplateNameOf(sq)}' ({p.x},{p.y})");
            DebugSync.Request($"building|{tmpl}|{tp.x}|{tp.y}|{hp}");
            return;
        }
        // Destroy it once a client squad is inside HERE and nothing is in flight.
        if (Replication.ActionBlockedByLock() || Replication.AnyActorMoving()) return;
        var all = tm.m_Structures;
        for (int i = 0; i < (all?.Count ?? 0); i++)
        {
            try
            {
                var st = all[i];
                if (st == null || !st.IsAlive()) continue;
                var inside = st.GetContainedEntity()?.TryCast<Actor>();
                if (inside == null || inside.IsDying() || !Ownership.IsKnownPlayerUnit(inside) || Ownership.IsLocal(inside)) continue;
                _bunkerStep = 9;
                var q = st.GetTile()?.GetTilePos();
                Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: destroying '{StructureSync.Name(st)}' at ({q?.x},{q?.y}) with the client's '{DesyncDetector.TemplateNameOf(inside)}' inside (living={inside.GetElements()?.Count ?? -1}) -- locally");
                st.Die(false);
                Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: after -- '{DesyncDetector.TemplateNameOf(inside)}' dying={inside.IsDying()} living={inside.GetElements()?.Count ?? -1} contained={ContainerSync.IsContained(inside)}");
                return;
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario bunker: destroy threw {e.GetType().Name}: {e.Message}"); _bunkerStep = 9; return; }
        }
    }

    private static void BunkerClient(TacticalManager tm)
    {
        if (_bunkerStep >= 3 || !TurnControl.IsMyTurn || Replication.ActionBlockedByLock() || Replication.AnyActorMoving()) return;
        foreach (var sq in new List<Actor>(PlayerUnits(tm, local: true, vehicles: false)))
        {
            Vector2Int p;
            try { if (sq.IsTurnDone()) continue; p = Pos(sq).Value; } catch { continue; }
            var st = EmptyBuildingNear(tm, p, 4);
            if (st == null) continue;
            var q = st.GetTile().GetTilePos();
            var act = MovementAction.Enter;
            bool ok = false;
            try { ok = sq.MoveTo(st.GetTile(), ref act, MovementFlags.None); } catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario bunker: MoveTo threw {e.GetType().Name}"); }
            Plugin.Logger.LogInfo($"[DEBUG] scenario bunker: '{DesyncDetector.TemplateNameOf(sq)}' ({p.x},{p.y}) enters '{StructureSync.Name(st)}' at ({q.x},{q.y}): {(ok ? "moving" : "REFUSED")}");
            _bunkerStep = ok ? 3 : _bunkerStep + 1;
            return;
        }
    }

    // ---- moddmg (#84, user 2026-12-06: "just spawn module damage to a vehicle") ----
    // Client, its own phase: holding its own action lock (an action of ours in
    // flight), adds a vehicle DamageEffect skill to a vehicle -- what the engine
    // does when one of our hits rolls a defect. Host log: "[EFX] ... (partner's)".
    private static void ModDmg(TacticalManager tm)
    {
        if (!TurnControl.IsMyTurn) { _done.Remove("moddmg"); return; }
        Actor veh = First(PlayerUnits(tm, local: true, vehicles: true)) ?? First(PlayerUnits(tm, local: null, vehicles: true));
        if (veh == null)
            foreach (var a in DesyncDetector.AllActors(tm))
                try { if (a != null && !a.IsDying() && DesyncDetector.TemplateNameOf(a).Contains("vehicle")) { veh = a; break; } } catch { }
        if (veh == null) { Plugin.Logger.LogWarning("[DEBUG] scenario moddmg: no vehicle on the map (run with mbt)"); return; }
        // Module damage is a DEFECT: DefectTemplate.DamageEffect is the skill the
        // engine adds (r186: no SkillTemplate is typed DamageEffect by itself).
        var effects = new List<Menace.Tactical.Skills.SkillTemplate>();
        var names = new List<string>();
        try
        {
            var type = Il2CppInterop.Runtime.Il2CppType.Of<DefectTemplate>();
            string folder = Menace.Tools.DataTemplateLoader.GetBaseFolder(type);
            Resources.LoadAll(folder ?? "", type);
            var all = Resources.FindObjectsOfTypeAll(type);
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    var d = all[i]?.TryCast<DefectTemplate>();
                    var t = d?.DamageEffect;
                    if (t == null || names.Contains(t.name)) continue;
                    effects.Add(t); names.Add(t.name);
                }
                catch { }
            }
            Plugin.Logger.LogInfo($"[DEBUG] scenario moddmg: {all.Length} defect template(s) from '{folder}', effects: {string.Join(" ", names)}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario moddmg: defect scan threw {e.GetType().Name}: {e.Message}"); }
        var pick = effects.Find(t => t.name.Contains("engine")) ?? effects.Find(t => t.name.Contains("weapon")) ?? (effects.Count > 0 ? effects[0] : null);
        if (pick == null) { Plugin.Logger.LogWarning("[DEBUG] scenario moddmg: no defect damage effect"); return; }
        Replication.AcquireActionLock();
        bool ok = false;
        try
        {
            var skill = pick.CreateSkill(new Il2CppSystem.Nullable<Menace.Strategy.Origin>(new Menace.Strategy.Origin(pick, -1, null, -1)));
            ok = skill != null && veh.GetSkills().Add(skill);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEBUG] scenario moddmg: add threw {e.GetType().Name}: {e.Message}"); }
        Plugin.Logger.LogInfo($"[DEBUG] scenario moddmg: '{pick.name}' on '{DesyncDetector.TemplateNameOf(veh)}' ({(Ownership.IsLocal(veh) ? "ours" : "not ours")}): {(ok ? "added" : "REFUSED")}");
    }
}
