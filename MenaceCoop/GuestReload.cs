using System;
using System.Collections.Generic;
using System.IO;
using Il2CppMenace.Tactical;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// FIX DESYNC AS A RELOAD, AND REJOINING A BATTLE IN PROGRESS (BUGS.md #2, #1).
//
// A battle cannot be saved, so incremental reconciliation was the only repair
// there was -- and it cannot converge on a whole board: it pushes unit state onto
// whatever the guest's engine believes, and the engine's own bookkeeping (turn
// order, containment, spawned waves, structures) is outside its reach. Players
// reported the button "never fixes anything".
//
// So the guest is rebuilt from scratch instead, the way it entered in the first
// place:
//
//   1. The host freezes (sync pause, no timeout while this runs) and re-ships
//      the battle-start autosave plus the same mission/seed/deployment.
//   2. The guest leaves its battle, loads that save and relaunches the mission,
//      regenerating the pristine round-1 board. Identity is assigned exactly as
//      on first entry (slot index on a pristine board).
//   3. The guest asks to catch up. The host answers with its STATE JOURNAL --
//      the relayed messages whose effect is permanent state rather than an order
//      (reinforcement budgets, faction changes, unloads, destroyed structures,
//      objectives, ship-support uses) -- then its round and a full snapshot.
//   4. The guest rolls its rounds forward with the engine's own NextRound (never
//      m_Round: engine law), which also rolls the same pinned reinforcement waves,
//      replays the journal, and applies the snapshot as a HARD restore twice.
//   5. The guest reports ready through the normal handshake; the host resumes.
//
// A guest that connects while the host is already in a battle takes the same
// path, which is the whole of the rejoin feature.
internal static class GuestReload
{
    // ---- HOST: how to regenerate this battle -------------------------------
    private static IntPtr _battle;
    private static string _saveName;
    private static int _missionIdx = -1, _seed;
    private static string _deploy = "";

    internal static void RecordBattleEntry(string saveName, int missionIdx, int seed, string deploy)
    {
        _battle = TacticalManager.Get()?.Pointer ?? IntPtr.Zero;
        _saveName = saveName;
        _missionIdx = missionIdx;
        _seed = seed;
        _deploy = deploy ?? "";
        Plugin.Logger.LogInfo($"[RELOAD] Battle entry recorded: save '{saveName}', mission idx={missionIdx}, seed={seed}");
    }

    internal static bool CanJoinMidBattle(TacticalManager tm) => CanReload(tm);

    private static bool CanReload(TacticalManager tm)
        => tm != null && _saveName != null && _missionIdx >= 0 && tm.Pointer == _battle
           && File.Exists(SaveTransfer.PathFor(_saveName));

    // Everything a later resume needs (BattleSave).
    internal static bool TryGetResumeData(TacticalManager tm, out BattleSave.Data d)
    {
        d = null;
        if (!CanReload(tm)) return false;
        d = new BattleSave.Data
        {
            SaveName = _saveName, MissionIdx = _missionIdx, Seed = _seed, Deploy = _deploy,
            GuestSlots = Ownership.LastGuestSlots, Seats = Ownership.LastSeats,
            Round = tm.GetRound(), Faction = tm.GetActiveFactionID(),
            Snapshot = DesyncDetector.BuildSnapshotFor(tm),
        };
        if (_journalBattle == tm.Pointer)
            foreach (var j in _journal) d.Journal.Add(j.Clone());
        var pending = DelayedOffmapSync.BuildPending();   // #36: the state now, not history
        if (pending != null) d.Journal.Add(pending);
        return true;
    }

    // ---- HOST: the state journal ------------------------------------------
    // Only messages whose effect OUTLIVES the moment -- never orders. Orders are
    // already folded into the snapshot (positions, HP, deaths).
    private static readonly HashSet<string> Journaled = new()
        { "reinfs", "setfac", "unload", "sdie", "obj", "ociuse", "flee",
          // Synced debug (spawn / kill / grant skill) changes the board for good
          // too. r103: the harness granted the deploy skill while a client was
          // out, so the rejoined client could not replay the journaled deploy.
          "dbg" };
    private static readonly List<CoopMsg> _journal = new();
    private static IntPtr _journalBattle;

    // Called for every message the host SENDS and every one it APPLIES.
    internal static void Note(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Host || m?.T == null || !Journaled.Contains(m.T)) return;
        if (LocalCatchingUp && !IsNewWaveBudget(m)) return;
        if (m.T == "dbg" && TryParseGrant(m.Data, out int gx, out int gy, out _))
        {
            // A grant names the unit by its tile NOW; by catch-up it has moved.
            // Stamp who it is, so the replay can find it wherever it stands.
            var c = m.Clone();
            try { var a = Replication.GetTileAt(gx, gy)?.GetActor(); if (a != null) Replication.StampIds(c, a, false); } catch { }
            AddToJournal(c);
            return;
        }
        AddToJournal(m);
    }

    private static bool TryParseGrant(string data, out int x, out int y, out string skill)
    {
        x = y = 0; skill = null;
        var a = data?.Split('|');
        if (a == null || a.Length != 4 || a[0] != "grantskill") return false;
        skill = a[3];
        return int.TryParse(a[1], out x) && int.TryParse(a[2], out y);
    }

    // Catch-up: re-aim a stamped grant at the unit's tile on this (snapshotted) board.
    private static void RetargetGrant(CoopMsg m)
    {
        if (m.T != "dbg" || !TryParseGrant(m.Data, out _, out _, out string skill)) return;
        if (m.RId < 0 && m.CId == -1) return;
        var a = Replication.ResolveOrderActor(m);
        var t = a?.GetLastTile();
        if (t == null) return;
        var (x, y) = ReplicationPatches.TilePos(t);
        m.Data = $"grantskill|{x}|{y}|{skill}";
    }

    // ---- HOST: unloads (#57/#67) ------------------------------------------------
    // An AI transport unloads by giving each passenger a Leave MOVE, relayed as an
    // ordinary order and therefore never journaled. While the crew lives, the
    // snapshot ejects it on a rebuilt board; once it is DEAD the snapshot has no
    // row for it, the rebuild keeps it aboard, and its replayed death happened
    // inside the vehicle -- no bodies, the "loaded" truck never placed (hand test
    // 2026-10-04 10:55/10:58). Every accepted Leave is journaled, alone or not.
    internal static void NoteLeave(Actor a, Tile dest)
    {
        var tm = TacticalManager.Get();
        if (CoopNet.Mode != CoopMode.Host || tm == null || a == null || dest == null) return;
        if (_replaying || LocalCatchingUp) return;
        try { if (tm.GetRound() < 1) return; } catch { return; }
        var p = dest.GetTilePos();
        var m = new CoopMsg { T = "leave", AX = p.x, AY = p.y };
        Replication.StampIds(m, a, isOrder: false);
        AddToJournal(m);
        Plugin.Logger.LogInfo($"[RELOAD] Journaled unload: '{DesyncDetector.TemplateNameOf(a)}' -> ({p.x},{p.y}) cid={m.CId} rid={m.RId}");
    }

    // Catch-up replay of a journaled unload: the engine's own dismount.
    internal static void ApplyLeave(CoopMsg m)
    {
        var a = Replication.ResolveOrderActor(m);
        if (a == null) { Plugin.Logger.LogInfo($"[RELOAD] Journaled unload to ({m.AX},{m.AY}) cid={m.CId}: not on this board"); return; }
        if (!ContainerSync.IsContained(a)) return;   // already out
        var t = Replication.GetTile(m.AX, m.AY);
        bool ok = t != null && (ContainerSync.LeaveLikeEngine(a, t) || ContainerSync.ForceLeaveContainer(a, t));
        Plugin.Logger.LogInfo($"[RELOAD] Replayed unload: '{DesyncDetector.TemplateNameOf(a)}' -> ({m.AX},{m.AY}){(ok ? "" : " -- REFUSED, still aboard")}");
    }

    // A RESUMED BATTLE KEEPS ITS HISTORY. Replaying a saved journal does not journal
    // it again, so a client reloaded into the resumed battle (and the next save of it)
    // only got the wave budgets: units that had died before the save were alive again
    // there, and unloaded crews sat back in their trucks. Replaces whatever the fresh
    // battle's first round put in the journal.
    private static void SeedJournal(List<CoopMsg> saved)
    {
        _journalBattle = TacticalManager.Get()?.Pointer ?? IntPtr.Zero;
        _journal.Clear();
        foreach (var j in saved)
            if (j.T != DelayedOffmapSync.PendingMsg) _journal.Add(j.Clone());
    }

    // While a saved battle catches up, everything in it is already in the journal.
    // Only a wave budget the saved one does not have is new.
    private static bool IsNewWaveBudget(CoopMsg m)
    {
        if (m.T != "reinfs") return false;
        foreach (var j in _journal)
            if (j.T == "reinfs" && j.MoveFlags == m.MoveFlags && j.Prm == m.Prm) return false;
        return true;
    }

    // Host, outside a replay: for the clients now and for one that rejoins later.
    internal static void JournalAndSend(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Host || _replaying || LocalCatchingUp) return;
        AddToJournal(m);
        if (CoopNet.Connected) CoopNet.Send(m);
    }

    private static void AddToJournal(CoopMsg m)
    {
        var tm = TacticalManager.Get();
        if (tm == null) return;
        if (tm.Pointer != _journalBattle) { _journalBattle = tm.Pointer; _journal.Clear(); }
        _journal.Add(m.Clone());
    }

    // ---- HOST: summons (#62) ------------------------------------------------
    // A skybot -- any minion a PLAYER unit deploys -- comes from a deploy SKILL,
    // and orders are not journaled, so a rejoined client never had it (r99: 48
    // "never resolved" orders for the drones' coop ids). The host remembers the
    // last skill message (its own, or one it applied for a client); when that
    // skill spawns something for the same actor, the skill itself is journaled.
    // Replaying it re-runs the engine's own deploy, which also binds the
    // move/strike commands to the new minion -- a bare spawn would not. Coop ids
    // count per faction+template, so replaying in journal order gives the same id.
    // AI summons stay out: their waves are journaled as reinfs already.
    private static CoopMsg _lastSkill, _lastSummonJournaled;
    private static IntPtr _lastSkillActor;

    internal static void NoteSkill(CoopMsg m, Actor a)
    {
        if (CoopNet.Mode != CoopMode.Host || m == null || a == null) return;
        _lastSkill = m;
        _lastSkillActor = a.Pointer;
    }

    internal static void NoteSummon(Actor user, Entity spawned)
    {
        if (CoopNet.Mode != CoopMode.Host || user == null || spawned == null || _lastSkill == null) return;
        if (_replaying || LocalCatchingUp) return;
        if (user.Pointer != _lastSkillActor || ReferenceEquals(_lastSkill, _lastSummonJournaled)) return;
        if (!Ownership.IsKnownPlayerUnit(user)) return;
        AddToJournal(_lastSkill);
        _lastSummonJournaled = _lastSkill;
#if COOP_DEVTOOLS
        DebugSync.NoteDeployer(user);
#endif
        Plugin.Logger.LogInfo($"[RELOAD] Journaled summon: {_lastSkill.SkillId} by {DesyncDetector.TemplateNameOf(user)} -> ({_lastSkill.TX},{_lastSkill.TY})");
    }

    // ---- HOST: crushed half-cover (#61) --------------------------------------
    // A vehicle driving through fences/props destroys their half-cover on every
    // machine that SEES it drive. A rejoined client only gets the vehicle
    // teleported to where it ended up, so that cover stays standing there (r98 +
    // r99: the same 5 tiles on the carrier's path, rejoined client 0 -> 8 cover).
    // Every removal during the battle is journaled by tile + the cover's world
    // position; catch-up removes the matching instance.
    internal static void NoteHalfCoverRemoved(Tile tile, HalfCover hc, bool mirror)
    {
        if (CoopNet.Mode != CoopMode.Host || tile == null || hc == null) return;
        if (_replaying || LocalCatchingUp) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.GetRound() < 1) return;   // map generation / deployment
        var (x, y) = ReplicationPatches.TilePos(tile);
        var p = hc.m_Position;
        var msg = new CoopMsg { T = "hcrm", TX = x, TY = y, CX = p.x, CY = p.z, Prm = mirror ? 1 : 0 };
        AddToJournal(msg);
        if (CoopNet.Connected) CoopNet.Send(msg);
        Plugin.Logger.LogInfo($"[COVER] Half-cover removed at ({x},{y}) -- journaled");
    }

    // The same for a whole ground feature (trees, rocks) a vehicle flattened: after a
    // rejoin the client had 5 tiles with cover the host no longer had (2026-12-11).
    internal static void NoteFeatureRemoved(Menace.Tactical.Mapgen.EnvironmentFeatureInstance f)
    {
        if (CoopNet.Mode != CoopMode.Host || f?.Tile == null) return;
        if (_replaying || LocalCatchingUp) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.GetRound() < 1) return;
        var (x, y) = ReplicationPatches.TilePos(f.Tile);
        var msg = new CoopMsg { T = "featrm", TX = x, TY = y };
        AddToJournal(msg);
        if (CoopNet.Connected) CoopNet.Send(msg);
        Plugin.Logger.LogInfo($"[COVER] Ground feature removed at ({x},{y}) -- journaled");
    }

    private static bool ReplayFeatureRemoval(CoopMsg m)
    {
        var f = TacticalManager.Get()?.GetMap()?.GetTile(m.TX, m.TY)?.GetEnvironmentFeature();
        if (f == null) return false;
        try { f.RemoveFromTile(); return true; }
        catch (Exception e) { Plugin.Logger.LogWarning($"[COVER] feature remove threw: {e.Message}"); return false; }
    }

    // ---- HOST: whole-unit deaths (#66) ----------------------------------------
    // The snapshot only settles ELEMENTS of units both boards list; a unit the
    // host destroyed outright stayed alive on a rejoined client (hand test
    // 2026-10-03 22:02: light truck, chaingun team, heavy truck all killed before
    // M3's crash, all back on M3 -> MAPS DIFFER + ENEMY FORCES DIFFER, and FIX
    // DESYNC would have done the same). Every death on the host is journaled,
    // including ones applied from a client's relay; escapes keep their own "flee".
    internal static void NoteActorDeath(Actor a)
    {
        if (CoopNet.Mode != CoopMode.Host || a == null) return;
        if (_replaying || LocalCatchingUp) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.GetRound() < 1) return;
        try { if (a.IsDying()) return; } catch { }
        if (FleeSync.IsEscape(a)) return;   // journaled as "flee" by FleeSync
        var p = a.GetLastTile()?.GetTilePos();
        var m = new CoopMsg { T = "adie", AX = p?.x ?? -1, AY = p?.y ?? -1 };
        Replication.StampIds(m, a, isOrder: false);
        AddToJournal(m);
        Plugin.Logger.LogInfo($"[RELOAD] Journaled death: '{DesyncDetector.TemplateNameOf(a)}' at ({m.AX},{m.AY}) cid={m.CId}");
    }

    // Catch-up replay of a journaled death.
    internal static void ApplyActorDeath(CoopMsg m)
    {
        var a = Replication.ResolveOrderActor(m);
        if (a == null) { Plugin.Logger.LogInfo($"[RELOAD] Journaled death at ({m.AX},{m.AY}) cid={m.CId}: not on this board"); return; }
        try { if (a.IsDying()) return; } catch { }
        // STILL ABOARD ON THE FIRST PASS = ITS UNLOAD IS STILL PLAYING. A replayed
        // "leave" is a real (animated) dismount; dying now would die inside the
        // vehicle (no bodies). The deaths re-run after the first snapshot pass.
        // ...or still MOVING: a dismount counts as "out" the moment it starts, and a
        // death 20 ms later left no body (hand test 2026-10-04 11:02).
        bool midMove = false;
        try { midMove = a.IsMoving(); } catch { }
        if ((ContainerSync.IsContained(a) || midMove) && !_deathsRetried)
        {
            Plugin.Logger.LogInfo($"[RELOAD] '{DesyncDetector.TemplateNameOf(a)}' still aboard -- its death waits for the second pass");
            return;
        }
        // ONCE PER UNIT. A dead unit is not "dying", so the retry pass (and the
        // host's duplicate entries) killed the light truck a SECOND time 6 s after
        // the first, and its wreck/cover never appeared (hand test 2026-10-04 08:56).
        if (!_deathsApplied.Add(a.Pointer)) return;
        try { if ((a.GetElements()?.Count ?? 0) == 0) return; } catch { }
        bool prev = Replication.ApplyingRemote;
        Replication.ApplyingRemote = true;
        try
        {
            // DIE WHERE IT DIED. Deaths replay in pass 1, before the snapshot has
            // moved anyone, so a vehicle died on its battle-start spawn tile and left
            // its wreck (and cover) there (hand test 2026-10-04: light truck wreck at
            // (31,22) on the rejoined client, (15,21) on the host -- MAPS DIFFER).
            // OUT OF ITS VEHICLE FIRST. An unload the host made while ALONE is not
            // journaled, so the crew can still be aboard here; killing it aboard
            // left no bodies (hand test 2026-10-04 10:51: chaingun crew died "inside"
            // the truck at (31,22), host had them dead at (7,21)).
            string ejected = "";
            if (ContainerSync.IsContained(a) && m.AX >= 0)
            {
                var deathTile = Replication.GetTile(m.AX, m.AY);
                ejected = deathTile != null && ContainerSync.ForceLeaveContainer(a, deathTile) ? " (ejected from its vehicle first)" : " (still aboard -- eject refused)";
            }
            var at = a.GetLastTile()?.GetTilePos();
            string moved = ejected;
            if (m.AX >= 0 && at != null && (at.Value.x != m.AX || at.Value.y != m.AY))
            {
                var dest = Replication.GetTile(m.AX, m.AY);
                var occ = dest == null ? null : Replication.ActorOn(dest);
                if (dest != null && (occ == null || occ.Pointer == a.Pointer)
                    && DesyncDetector.PlaceDirectly(a, dest, m.AX, m.AY, out _))
                    moved = $" (moved from ({at.Value.x},{at.Value.y}) first)";
                else moved = $" (could NOT move it from ({at.Value.x},{at.Value.y}) first)";
            }
            // THE LIVE KILL'S ROAD, NOT A BARE Die(). A vehicle's wreck (Tile.Wreckage,
            // its cover) comes from the element death; Actor.Die() alone skips it --
            // r142: both replayed trucks died on the right tiles and left NO wreck
            // (MAPS DIFFER cover 15->0 on exactly those tiles), while the live
            // relay's element-death path made one on every other machine.
            var living = new List<Element>();
            try { var els = a.GetElements(); if (els != null) for (int i = 0; i < els.Count; i++) if (els[i] != null) living.Add(els[i]); } catch { }
            foreach (var el in living)
            {
                int hp = 0;
                try { hp = el.GetHitpoints(); el.SetHitpoints(0); } catch { }
                Replication.KillElementLikeEngine(el, null, System.Math.Max(hp, 1));
            }
            try { a.UpdateHitpoints(); } catch { }
            Replication.MarkDeadIfNoLivingElements(a);
            bool stillUp = false;
            try { stillUp = !a.IsDying() && (a.GetElements()?.Count ?? 0) > 0; } catch { }
            if (stillUp) a.Die(false);
            Plugin.Logger.LogInfo($"[RELOAD] Replayed death: '{DesyncDetector.TemplateNameOf(a)}' at ({m.AX},{m.AY}){moved}{(stillUp ? " [bare Die fallback]" : "")}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] Replaying a death threw: {e.Message}"); }
        finally { Replication.ApplyingRemote = prev; }
    }

    // Entries addressed by a unit's CURRENT tile (synced debug: "unit at (x,y)")
    // or cast from one (a summon) must wait until the first snapshot pass has put
    // every unit where the host has it (r107: all 7 harness grants missed on the
    // battle-start board, so the journaled deploy had no skill to replay).
    // setfac waits too: an abandoned transport must be moved first.
    private static bool _lateReplayed, _deathsRetried;
    private static readonly HashSet<IntPtr> _deathsApplied = new();

    // Deploys the engine is running right now, by the unit that deploys. Only what was
    // accepted counts, and each one ends when its unit has spawned OR the deployer is done
    // with it: a deploy that places nothing used to hold this player for good.
    private static readonly List<Actor> _deploying = new();
    private static bool _countDeploys;

    internal static void NoteReplayedSkill(Actor a)
    {
        if (_countDeploys && GuestCatchingUp && a != null) _deploying.Add(a);
    }

    private static bool DeploysRunning()
    {
        for (int i = _deploying.Count - 1; i >= 0; i--)
        {
            if (Deploying(_deploying[i])) continue;
            _deploying.RemoveAt(i);
            Plugin.Logger.LogWarning($"[RELOAD] A deploy ended without a unit ({_deploying.Count} still running)");
        }
        return _deploying.Count > 0 || Replication.SkillDeferred;
    }

    private static bool Deploying(Actor a)
    {
        try { return TacticalManager.IsSkillBusy() || (a.GetSkills()?.IsBusy() ?? false); }
        catch { return false; }
    }

    // A unit that deployed something and died later: its death waits until the deploy has
    // been replayed, or nobody is there to deploy (the deaths go in first).
    private static bool DiedAfterDeploying(CoopMsg death)
    {
        if (death.T != "adie") return false;
        foreach (var b in _buffer)
        {
            if (ReferenceEquals(b, death)) return false;
            if (b.T == "skill" && (death.RId >= 0 ? b.RId == death.RId : death.CId >= 0 && b.CId == death.CId)) return true;
        }
        return false;
    }

    // Client, mid catch-up: a replayed deploy's minion has spawned.
    internal static void NoteSummonLanded(Actor user)
    {
        if (!GuestCatchingUp || user == null || !Ownership.IsKnownPlayerUnit(user)) return;
        bool busy = Deploying(user);
        int at = _deploying.FindIndex(a => a.Pointer == user.Pointer);
        if (at >= 0) _deploying.RemoveAt(at);
        Plugin.Logger.LogInfo($"[RELOAD] Summon landed ({_deploying.Count} still to come; {(at >= 0 ? "awaited" : "not awaited")}, deployer {(busy ? "busy" : "not busy")})");
    }

    // GUEST: COVER SHOT AWAY IS THE HOST'S ROLL (#70b). Which fence a burst breaks is
    // random on every machine: the host lost four tiles of cover, one client lost the
    // same four and the other none. The client breaks none itself (CoverJournalPatches)
    // and removes what the host removed. HostSendsCover: a 5.6.0 host never says.
    internal static bool HostSendsCover;

    internal static void OnRemoteCoverRemoved(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        bool done = m.T == "hcrm" ? ReplayHalfCoverRemoval(m) : ReplayFeatureRemoval(m);
        if (done) Plugin.Logger.LogInfo($"[COVER] Removed at ({m.TX},{m.TY}), as on the host ({m.T})");
    }

    private static bool AfterFirstPass(CoopMsg b) => b.T == "setfac" || b.T == "dbg" || b.T == "skill";

    private static bool ReplayHalfCoverRemoval(CoopMsg m)
    {
        var tile = TacticalManager.Get()?.GetMap()?.GetTile(m.TX, m.TY);
        var list = tile?.GetHalfCoverInstances();
        if (list == null) return false;
        for (int i = 0; i < list.Count; i++)
        {
            var hc = list[i];
            if (hc == null) continue;
            var p = hc.m_Position;
            if (Math.Abs(p.x - m.CX) > 0.05f || Math.Abs(p.z - m.CY) > 0.05f) continue;
            try { hc.OnDie(); } catch (Exception e) { Plugin.Logger.LogWarning($"[COVER] OnDie threw: {e.Message}"); }
            try { if (tile.GetHalfCoverInstances().Contains(hc)) tile.RemoveHalfCoverInstance(hc, m.Prm == 1); }
            catch (Exception e) { Plugin.Logger.LogWarning($"[COVER] remove threw: {e.Message}"); }
            return true;
        }
        return false;   // already gone here (removed by the mirror call, or never generated)
    }

    // ---- HOST: run a reload -----------------------------------------------
    internal static bool HostActive;
    private static float _hostSince;

    // NO CLOCK ENDS THE WAIT (user rule). It used to be given up after 240 s on both
    // sides, which also gave up on a PC that was only slow, and left it in spawn while the
    // others played on (#115). The host goes on when a player reports that they are in
    // ("ready") or that it failed ("reloadfail"), when they leave the session, when the
    // battle ends, or when a person presses STOP WAITING.
    // _late: players somebody stopped waiting for. They are still loading; when they get
    // here their board is older than ours, so they are brought in properly then.
    private static readonly HashSet<int> _late = new();

    // HOST: play went on without this player, who is still loading.
    internal static bool StillLoading(int seat) => _late.Contains(seat) || _failed.Contains(seat);

    // Players whose reload failed twice: their board is not the battle. Like a late player
    // they get no turn and their squads sit the round out, until they are brought in again
    // (FIX DESYNC). Not _late: their "ready" must not start a third reload by itself.
    private static readonly HashSet<int> _failed = new();

    // HOST, STOP WAITING at the start of a mission: whoever is not in yet is late, exactly
    // as in a reload, and is brought in properly when their battle has loaded.
    internal static void NoteLateAtStart()
    {
        foreach (int x in Peers.SessionSeats())
            if (x > 0 && Peers.IsConnected(x) && !Peers.IsReady(x)) { _late.Add(x); OldBoard.Mark(x, "still loading"); }
        Plugin.Logger.LogWarning($"[RELOAD] The mission starts without seat(s) {string.Join(",", _late)}; they come in when they have loaded");
    }

    internal static void StopWaiting()
    {
        if (LocalCatchingUp) { Finish(false, "STOP WAITING pressed"); return; }
        if (!HostActive) return;
        if (_target > 0) _late.Add(_target);
        else { foreach (int x in _loading) _late.Add(x); _loading.Clear(); }
        Plugin.Logger.LogWarning($"[RELOAD] Going on without seat(s) {string.Join(",", _late)}; they come in when they have loaded");
        EndHost("STOP WAITING pressed");
    }

    // A player reported that their reload failed. again = it wants another try.
    private static void HandleFailed(int seat, bool again, string why)
    {
        Plugin.Logger.LogError($"[RELOAD] {Peers.NameOf(seat)} could not get into the battle: {why}{(again ? " -- trying again" : "")}");
        _late.Remove(seat);
        if (!again) _failed.Add(seat);
        if (again) { Again(seat, "second try after: " + why); return; }
        CoopRunner.ShowVersionWarning($"{Peers.NameOf(seat)} could not get back into the battle ({why}). Press FIX DESYNC to try again.", sticky: true);
        if (!HostActive) return;
        _loading.Remove(seat);   // everyone reloading: Tick ends it once nobody is loading
        if (_target == seat) EndHost(why);
    }

    // Bring this player in from the start again, without letting the others go in between.
    private static void Again(int seat, string why)
    {
        if (!HostActive) { Start(why, seat); return; }
        _loading.Remove(seat);
        _in.Remove(seat);
        if (!_rejoinQueue.Contains(seat)) _rejoinQueue.Add(seat);
        if (_target == seat) EndHost(why);
    }

    // The battle is over here: whoever is still loading into it can stop.
    private static void CancelLoading()
    {
        foreach (int x in Peers.SessionSeats())
            if (x > 0 && (x == _target || _loading.Contains(x) || _late.Contains(x) || _rejoinQueue.Contains(x)))
                CoopNet.SendTo(new CoopMsg { T = "reloadstop" }, x);
        _loading.Clear();
        _late.Clear();
        _failed.Clear();
        _rejoinQueue.Clear();
    }

    // v5: the client being reloaded (-1 = every client: a host-side FIX DESYNC or
    // battle resume reloads them all). A client's own request or a mid-battle
    // join reloads only that client.
    private static int _target = -1;
    // ---- EVERYONE: "player X is rejoining" pause (user, 2026-10-03) -----------
    // While one client reloads into the battle, the host holds the board -- and
    // the OTHER clients used to just sit there with no word why. Now the host
    // tells them (rjhold / rjdone); every screen shows who is rejoining and the
    // sync pause refuses actions until they are back.
    internal static string RejoiningName { get; private set; }
    private static int _rejoiningSeat = -1;

    internal static void OtherRejoining(CoopMsg m)
    {
        if (m.Prm == Peers.LocalSeat) return;   // the one rejoining has its own screen
        RejoiningName = string.IsNullOrEmpty(m.Data) ? "A player" : m.Data;
        _rejoiningSeat = m.Prm;
        Plugin.Logger.LogWarning($"[RELOAD] {RejoiningName} is rejoining -- pausing until they are back");
        DesyncDetector.StartSyncPause($"{RejoiningName} rejoining", notifyPartner: false, hostPush: false);
        CoopRunner.SetSyncBlocker(true, $"{RejoiningName.ToUpperInvariant()} IS REJOINING -- PLEASE WAIT");
        CoopNet.Status = $"{RejoiningName} is rejoining -- please wait";
    }

    internal static void OtherRejoined(CoopMsg m)
    {
        if (m.Prm == Peers.LocalSeat || RejoiningName == null) return;
        string who = RejoiningName;
        ClearRejoining();
        DesyncDetector.EndSyncPause($"{who} rejoined");
        CoopRunner.ShowDesyncWarning($"{who} is back -- game resumed");
    }

    // Disconnect: drop the name with the pause.
    internal static void ClearRejoining() { RejoiningName = null; _rejoiningSeat = -1; }

    // The one rejoining dropped out again: nobody is coming back, resume.
    internal static void OnRoster(ICollection<int> seats)
    {
        if (RejoiningName == null || _rejoiningSeat < 0 || seats.Contains(_rejoiningSeat)) return;
        string who = RejoiningName;
        ClearRejoining();
        DesyncDetector.EndSyncPause($"{who} left again");
        CoopRunner.ShowDesyncWarning($"{who} left -- game resumed");
    }

    // EVERYONE RELOADS (FIX DESYNC on the host, a resumed battle): who is still loading.
    // The first player back used to end the pause for all, and could move while another
    // was still loading: that one drops live moves and then gets the older board (#115).
    // Now those who are in wait, with the ordinary "X is rejoining" pause.
    // Not Peers.AllClientsReady: a player joining meanwhile waits in _rejoinQueue for this
    // reload to end, so counting them here would never end it.
    private static readonly HashSet<int> _loading = new();
    private static readonly HashSet<int> _in = new();
    private static int _heldFor = -1;

    // True = somebody is still loading, keep the pause.
    private static bool HoldForOthers()
    {
        var seats = new HashSet<int>(Peers.SessionSeats());
        _loading.RemoveWhere(x => !seats.Contains(x) || _rejoinQueue.Contains(x));
        if (_loading.Count == 0) return false;
        int next = int.MaxValue;
        foreach (int x in _loading) if (x < next) next = x;
        if (next != _heldFor)
        {
            _heldFor = next;
            RejoiningName = Peers.NameOf(next);
            CoopRunner.SetSyncBlocker(true, $"{RejoiningName.ToUpperInvariant()} IS REJOINING -- PLEASE WAIT");
            foreach (int x in _in) SendHold(x);
        }
        return true;
    }

    private static void SendHold(int seat)
        => CoopNet.SendTo(new CoopMsg { T = "rjhold", Prm = _heldFor, Data = RejoiningName }, seat);

    private static void Out(CoopMsg m)
    {
        if (_target > 0) CoopNet.SendTo(m, _target); else CoopNet.Send(m);
    }

    internal static void Start(string why, int target = -1)
    {
        if (CoopNet.Mode != CoopMode.Host)
        {
            // Prm 1: we are stuck in a reload already, start it over.
            CoopNet.Send(new CoopMsg { T = "reqreload", Data = why, Prm = GuestCatchingUp ? 1 : 0 });
            CoopNet.Status = "Asked the host to reload you into the battle";
            Plugin.Logger.LogInfo($"[RELOAD] Asked the host for a reload ({why})");
            return;
        }
        var tm = TacticalManager.Get();
        if (!CoopNet.Connected || tm == null) { CoopNet.Status = "Not in a co-op battle -- nothing to reload"; return; }
        if (HostActive)
        {
            // TWO DROPPED PLAYERS (user 2026-10-04). A second one reconnecting while
            // the first is still loading in used to be IGNORED -- connected, never
            // brought into the battle. Queue it: EndHost brings it in next, and the
            // pause holds unbroken until the last one is fully in.
            if (target > 0 && target != _target && !_rejoinQueue.Contains(target))
            {
                _rejoinQueue.Add(target);
                Plugin.Logger.LogWarning($"[RELOAD] {Peers.NameOf(target)} reconnected while {RejoiningName} is still loading in -- queued ({_rejoinQueue.Count} waiting); everyone stays paused");
            }
            else Plugin.Logger.LogInfo($"[RELOAD] Already reloading the guest; ignoring '{why}'");
            return;
        }
        if (!CanReload(tm))
        {
            // No battle-entry record (e.g. the host itself loaded mid-way): the old
            // unit-state push is all there is.
            Plugin.Logger.LogWarning($"[RELOAD] Cannot reload ({why}): no battle-entry save for this battle -- pushing the host board instead");
            DesyncDetector.ForceGuestToHostState(false);
            return;
        }

        HostActive = true;
        _target = target;
        _loading.Clear(); _in.Clear(); _heldFor = -1;
        if (target > 0) { _late.Remove(target); _failed.Remove(target); } else { _late.Clear(); _failed.Clear(); }
        if (target <= 0)
            foreach (int x in Peers.SessionSeats()) if (x > 0) _loading.Add(x);
        _hostSince = UnityEngine.Time.realtimeSinceStartup;
        int round = 0;
        try { round = tm.GetRound(); } catch { }
        Plugin.Logger.LogWarning($"[RELOAD] Reloading the guest into the battle ({why}); host round {round}, journal {_journal.Count} entr{(_journal.Count == 1 ? "y" : "ies")}");
        DesyncDetector.StartSyncPause($"guest reloading the battle ({why})", notifyPartner: false, hostPush: false);
        RejoiningName = target > 0 ? Peers.NameOf(target) : "Your partner";
        CoopRunner.SetSyncBlocker(true, $"{RejoiningName.ToUpperInvariant()} IS REJOINING -- PLEASE WAIT");
        CoopNet.Status = $"{RejoiningName} is rejoining -- please wait";
        // The other clients pause too (the one rejoining ignores it by seat).
        if (target > 0) CoopNet.Send(new CoopMsg { T = "rjhold", Prm = target, Data = RejoiningName });
        // v5: un-ready only the client being reloaded; the others are still in.
        foreach (int x in Peers.SessionSeats()) if (x > 0 && (target <= 0 || x == target)) OldBoard.Mark(x, "being reloaded");
        if (target > 0) Peers.Unready(target);
        else SessionSync.PartnerBattleConfirmed = false;

        // Order matters: "reload" arms the guest's catch-up BEFORE its load runs.
        Out(new CoopMsg { T = "reload", Prm = round, Data = why });
        string path = SaveTransfer.PathFor(_saveName);
        SaveTransfer.SendFile(path, _target);
        string jpg = System.IO.Path.ChangeExtension(path, ".jpg");
        if (File.Exists(jpg)) SaveTransfer.SendFile(jpg, _target);
        Out(new CoopMsg { T = "loadreq", FName = _saveName });
        if (target > 0) Ownership.AssignForLateJoin();   // battle started alone: give the joiner squads
        string slots = Ownership.LastGuestSlots;
        if (slots != null) Out(new CoopMsg { T = "own", Data = slots, Seats = Ownership.LastSeats });
        Out(new CoopMsg { T = "startmission", MIdx = _missionIdx, Seed = _seed, Data = _deploy, FName = _saveName });
    }

    private static void HandleCatchRequest(int from)
    {
        var tm = TacticalManager.Get();
        if (CoopNet.Mode != CoopMode.Host || tm == null) return;
        if (!HostActive)
        {
            // A guest that restarted mid-reload, or a stray request: still answer
            // -- a catch-up is always safe to give -- but hold while it runs.
            HostActive = true;
            _hostSince = UnityEngine.Time.realtimeSinceStartup;
            DesyncDetector.StartSyncPause("guest catching up", notifyPartner: false, hostPush: false);
            // The others wait too: a move they make now would be missing on this board.
            if (from > 0)
            {
                _late.Remove(from);
                _failed.Remove(from);
                RejoiningName = Peers.NameOf(from);
                CoopRunner.SetSyncBlocker(true, $"{RejoiningName.ToUpperInvariant()} IS REJOINING -- PLEASE WAIT");
                CoopNet.Send(new CoopMsg { T = "rjhold", Prm = from, Data = RejoiningName });
            }
        }
        // Asked twice because the first answer was slow: the second replaces it.
        Answer(new CoopMsg { T = "cu:begin" }, from);
        foreach (var j in _journal)
        {
            var c = j.Clone();
            c.T = "cu:" + j.T;
            c.To = -1;
            Answer(c, from);
        }
        var pending = DelayedOffmapSync.BuildPending();   // #36
        if (pending != null) { pending.T = "cu:" + pending.T; Answer(pending, from); }
        int round = tm.GetRound();
        Answer(new CoopMsg
        {
            T = "catchup", Prm = round, MIdx = tm.GetActiveFactionID(),
            Data = DesyncDetector.BuildSnapshotFor(tm)
        }, from);
        OldBoard.CatchUpSent(from);
        Plugin.Logger.LogInfo($"[RELOAD] Player {from + 1} asked to catch up: sent {_journal.Count} journal entr{(_journal.Count == 1 ? "y" : "ies")} + round {round} + snapshot");
    }

    // Only to the one who asked. To all, every player got every other player's journal
    // too, and replayed its entries twice.
    private static void Answer(CoopMsg m, int from)
    {
        if (from > 0) CoopNet.SendTo(m, from); else Out(m);
    }

    // The guest's "ready" after a catch-up ends the reload (Replication "ready").
    internal static void OnPartnerReady(int from = -1)
    {
        // Somebody stopped waiting for this one and play went on: its board is old.
        if (from > 0 && _late.Remove(from)) { Start("loaded after the others went on", from); return; }
        if (!HostActive) return;
        if (_target > 0 && from > 0 && from != _target) return;   // another client's ready
        if (_target <= 0 && from > 0)
        {
            _loading.Remove(from);
            _in.Add(from);
            int before = _heldFor;
            if (HoldForOthers())
            {
                if (_heldFor == before) SendHold(from);   // the others have been told already
                Plugin.Logger.LogWarning($"[RELOAD] {Peers.NameOf(from)} is in; still loading: {_loading.Count} -- pause held");
                return;
            }
        }
        EndHost("guest caught up and ready");
        // The map fingerprint was compared against the guest's OLD battle; check
        // the regenerated one.
        // Not while the next in line is still on its old board: a false MAPS DIFFER there.
        if (HostActive) return;
        try { TerrainCheck.Publish(TacticalManager.Get()); } catch { }
    }

    private static readonly List<int> _rejoinQueue = new();

    private static void EndHost(string why)
    {
        HostActive = false;
        // NEXT IN THE QUEUE, WITHOUT RELEASING THE PAUSE. Seats that left again
        // are dropped. Start() re-sends rjhold for the next player, which also
        // pauses the one who just finished; rjdone goes out only when the queue
        // is empty, so everyone resumes together.
        var seats = new HashSet<int>(Peers.SessionSeats());
        _rejoinQueue.RemoveAll(s => !seats.Contains(s));
        if (_rejoinQueue.Count > 0 && CoopNet.Connected)
        {
            int next = _rejoinQueue[0];
            _rejoinQueue.RemoveAt(0);
            Plugin.Logger.LogWarning($"[RELOAD] Done with {RejoiningName} ({why}); bringing in {Peers.NameOf(next)} next -- pause held");
            Start("partner joined mid-battle (queued)", next);
            if (HostActive) return;   // started: the pause carries on
        }
        if (_target <= 0 && _heldFor > 0 && CoopNet.Connected)
            CoopNet.Send(new CoopMsg { T = "rjdone", Prm = Peers.HostSeat, Data = RejoiningName });
        _loading.Clear(); _in.Clear(); _heldFor = -1;
        if (_target > 0 && CoopNet.Connected) CoopNet.Send(new CoopMsg { T = "rjdone", Prm = _target, Data = RejoiningName });
        RejoiningName = null;
        DesyncDetector.EndSyncPause(why);
        CoopRunner.SetSyncBlocker(false);
        float took = UnityEngine.Time.realtimeSinceStartup - _hostSince;
        Plugin.Logger.LogWarning($"[RELOAD] Host resumed after {took:F0}s: {why}");
    }

    // ---- GUEST: catch up ---------------------------------------------------
#if COOP_DEVTOOLS
    private static bool _devFrozen;
#endif
    private enum Phase { Idle, WaitBattle, WaitSettle, WaitData, Rounds, Replay, Snapshot, Snapshot2 }
    private static Phase _phase = Phase.Idle;
    internal static bool GuestCatchingUp => _phase != Phase.Idle;
    private static float _armedAt, _phaseAt, _nextStepAt;
    private static IntPtr _oldBattle;
    private static int _targetRound, _targetFaction, _roundTries, _lastRound, _dropped;
    private static string _snapshot;
    private static readonly List<CoopMsg> _buffer = new();
    private static float _reportedAt;

    // What this PC is doing, for the host's log and status line (and our own log).
    private static void Report(string state)
    {
        _reportedAt = UnityEngine.Time.realtimeSinceStartup;
        if (!_local && CoopNet.Connected) CoopNet.Send(new CoopMsg { T = "reloadstate", Data = state });
    }

    private static string WaitingFor(bool settled)
    {
        switch (_phase)
        {
            case Phase.WaitBattle: return "still loading the battle";
            case Phase.WaitData: return "waiting for the host's state";
            default:
                return !settled ? "waiting for units to stop moving"
                    : _deploying.Count > 0 ? $"waiting for {_deploying.Count} deployed unit(s) to land"
                    : DesyncDetector.HardSnapshotPending ? "placing the units"
                    : DesyncDetector.RestoreMovesOutstanding ? "checking the units' places"
                    : "catching up";
        }
    }

    // The entry itself failed (save unreadable, mission would not start...). True = this was
    // a reload, and it has been reported as one.
    internal static bool EntryFailed(string why)
    {
        if (_local || _phase == Phase.Idle) return false;
        Finish(false, why);
        return true;
    }
    // Our own replay of the journal goes through Replication.Apply, and must not
    // be caught by the drop filter it exists to get past.
    private static bool _replaying;

    private static void Replay(CoopMsg m)
    {
        _replaying = true;
        try { Replication.Apply(m); }
        finally { _replaying = false; }
    }

    // ---- HOST: catch up ITSELF (BattleSave resume) ---------------------------
    // The same phases the guest runs, fed from the save instead of the wire.
    private static bool _local;
    internal static bool LocalCatchingUp => _local && _phase != Phase.Idle;

    internal static void StartLocal(int round, int faction, string snapshot, List<CoopMsg> journal)
    {
        _local = true;
        _armedAt = UnityEngine.Time.realtimeSinceStartup;
        _buffer.Clear();
        foreach (var j in journal) _buffer.Add(j.Clone());
        SeedJournal(journal);
        _targetRound = round;
        _targetFaction = faction;
        _snapshot = snapshot;
        _dropped = 0;
        _roundTries = 0;
        _lastRound = -1;
        Step(Phase.Rounds, $"resuming a saved battle: round {round}, {_buffer.Count} journal entr{(_buffer.Count == 1 ? "y" : "ies")}");
        foreach (var b in _buffer)
            if (b.T == "reinfs") Replay(b);
    }

    private static void QueueRestore()
    {
        // The guest's restore waits in DesyncDetector for an idle board; the host
        // restores its own board directly (localAllowed), the checkpoint path.
#if COOP_DEVTOOLS
        if (!_local) SpawnScenarios.WrongBuildings(_snapshot);
#endif
        if (_local) DesyncDetector.ApplySnapshot(_snapshot, hard: true, localAllowed: true);
        else DesyncDetector.QueueHardSnapshot(_snapshot);
    }

    private static void Arm(CoopMsg m)
    {
        // WE MAY HAVE BEEN WAITING FOR ANOTHER PLAYER. That pause ends on their "rjdone",
        // but once the host brings US in, the only one it sends names us, and OtherRejoined
        // skips that: we caught up and then stayed paused for good (#115). Our own reload
        // replaces the wait.
#if COOP_DEVTOOLS
        if (DebugSync.Has("oldhold")) Plugin.Logger.LogWarning("[DEBUG] scenario oldhold: keeping the old wait, as before 5.5.8");
        else
#endif
        {
            ClearRejoining();
            DesyncDetector.EndSyncPause("we are being reloaded ourselves", quiet: true);
        }
        _phase = Phase.WaitBattle;
        _armedAt = _phaseAt = UnityEngine.Time.realtimeSinceStartup;
        _oldBattle = TacticalManager.Get()?.Pointer ?? IntPtr.Zero;
        _buffer.Clear();
        _snapshot = null;
        _dropped = 0;
        _targetRound = m.Prm;
        SessionSync.GuestBattleReady = false;
        SessionSync.PartnerBattleConfirmed = false;
        CoopRunner.SetSyncBlocker(true, "RELOADING THE BATTLE FROM THE HOST -- PLEASE WAIT");
        CoopNet.Status = "Reloading the battle from the host...";
        Plugin.Logger.LogWarning($"[RELOAD] Host is reloading us into its battle ({m.Data}); host round {m.Prm}");
        Report("loading the battle");
    }

    // SessionSync.OnGuestBattleStarted -- the regenerated battle is up.
    internal static void OnGuestBattleStarted()
    {
        if (_phase != Phase.WaitBattle) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.Pointer == _oldBattle) return;
        Step(Phase.WaitSettle, "fresh battle started");
        CoopRunner.SetSyncBlocker(true, "CATCHING UP WITH THE HOST'S BATTLE -- PLEASE WAIT");
    }

    private static void Step(Phase p, string why)
    {
        _phase = p;
        _phaseAt = UnityEngine.Time.realtimeSinceStartup;
        Plugin.Logger.LogInfo($"[RELOAD] -> {p}: {why}");
        Report(why);
    }

    // Replication.Apply calls this first; true = consumed.
    internal static bool Intercept(CoopMsg m)
    {
        if (m?.T == null || _replaying) return false;
        if (CoopNet.Mode == CoopMode.Host)
        {
            switch (m.T)
            {
                case "reqreload":
                    if (m.Prm == 1 && m.From > 0) Again(m.From, "guest asked again: " + (m.Data ?? "FIX DESYNC"));
                    else Start("guest asked: " + (m.Data ?? "FIX DESYNC"), m.From);
                    return true;
                case "reloadfail": HandleFailed(m.From, m.Prm == 1, m.Data ?? "unknown"); return true;
                case "reloadstate":
                    Plugin.Logger.LogInfo($"[RELOAD] {Peers.NameOf(m.From)} reports: {m.Data}");
                    if (HostActive) CoopNet.Status = $"{Peers.NameOf(m.From)}: {m.Data}";
                    return true;
                case "catchreq": if (!HostActive) _target = m.From; HandleCatchRequest(m.From); return true;
            }
            Note(m);
            return false;
        }
        switch (m.T)
        {
            case "reload": Arm(m); return true;
            case "reloadstop":
                if (_phase == Phase.Idle) return true;
                Plugin.Logger.LogWarning($"[RELOAD] The host's battle is over -- reload stopped in phase {_phase}");
                Clear();
                CoopRunner.SetSyncBlocker(false);
                return true;
            case "cu:begin": if (_phase == Phase.WaitData) _buffer.Clear(); return true;
            case "catchup":
                if (_phase != Phase.WaitData) { Plugin.Logger.LogWarning($"[RELOAD] Catch-up data arrived in phase {_phase}; ignored"); return true; }
                _targetRound = m.Prm;
                _targetFaction = m.MIdx;
                _snapshot = m.Data;
                DesyncDetector.NoteHostRound(m.Prm);
                _roundTries = 0;
                _lastRound = -1;
                Step(Phase.Rounds, $"host round {m.Prm}, {_buffer.Count} journal entr{(_buffer.Count == 1 ? "y" : "ies")}");
                // Reinforcement budgets must be known BEFORE the rounds that draw them roll.
                foreach (var b in _buffer)
                    if (b.T == "reinfs") Replay(b);
                return true;
        }
        if (m.T.StartsWith("cu:"))
        {
            if (_phase != Phase.WaitData) return true;   // a second answer; the first is in use
            var c = m.Clone();
            c.T = m.T.Substring(3);
            _buffer.Add(c);
            return true;
        }
        if ((_phase != Phase.Idle || OldBoard.AwaitingReload) && DropWhileCatchingUp.Contains(m.T))
        {
            if (_dropped++ == 0) Plugin.Logger.LogInfo($"[RELOAD] Dropping live board traffic until caught up (first: '{m.T}')");
            return true;
        }
        return false;
    }

    // Live traffic describing the host's CURRENT board, which the guest's
    // half-rebuilt board cannot interpret yet. The catch-up snapshot supersedes it.
    private static readonly HashSet<string> DropWhileCatchingUp = new()
    {
        "statesync", "hardsync", "hash", "hashok", "hashrows", "objprog", "aiadvance", "aidone",
        "spause", "spdone", "esup", "estance", "efacing", "efx", "ehp", "edie", "earm", "skill", "move", "moveskill",
        "skip", "done", "setfac", "sdie", "obj", "ociuse", "unload", "reinfs", "eseen", "roster",
        "ocitick", "ocisched", "ociupd", "aioci",   // the host's pending list is in the catch-up (#36)
    };

    // CoopRunner tick.
    internal static void Tick()
    {
        OldBoard.Tick();
        if (CoopNet.Mode == CoopMode.Host)
        {
            if ((HostActive || _late.Count > 0 || _failed.Count > 0) && CoopNet.Connected && TacticalManager.Get() == null) CancelLoading();
            if (HostActive)
            {
                if (!CoopNet.Connected) EndHost("partner disconnected");
                else if (TacticalManager.Get() == null) EndHost("the battle is over");
                // The client being reloaded dropped again: nobody to wait for.
                else if (_target > 0 && !Peers.SessionSeats().Contains(_target)) EndHost("the rejoining player left again");
                // Everyone reloading: the last one still loading left, failed or is queued.
                else if (_target <= 0 && !HoldForOthers()) EndHost("nobody is loading any more");
#if COOP_DEVTOOLS
                else if (DebugSync.Has("stopwait") && !_devStopped && UnityEngine.Time.realtimeSinceStartup - _hostSince > 60f)
                {
                    _devStopped = true;
                    Plugin.Logger.LogWarning("[DEBUG] scenario stopwait: pressing STOP WAITING");
                    SessionSync.StopWaiting();
                }
#endif
            }
            if (!_local) return;   // the host runs the phases only when resuming a save
        }
        if (_phase == Phase.Idle) return;
        float now = UnityEngine.Time.realtimeSinceStartup;
        // Abandoned only for something that HAPPENED, never because it takes long.
        if (!_local && !CoopNet.Connected) { Finish(false, "disconnected"); return; }
        if (_phase != Phase.WaitBattle && TacticalManager.Get() == null) { Finish(false, "the battle closed"); return; }
        // Still at it: say so now and then, so nobody has to guess.
        if (now - _reportedAt > 30f)
        {
            string state = WaitingFor(Replication.BoardSettled() && !TacticalManager.IsAnyActorMoving());
            Plugin.Logger.LogInfo($"[RELOAD] {now - _armedAt:F0}s so far, phase {_phase}: {state}");
            Report(state);
        }
#if COOP_DEVTOOLS
        // Scenario "catchfail" (#115): player 3's first catch-up is abandoned.
        if (!_local && !_retried && Peers.LocalSeat == 2 && _phase == Phase.Rounds && DebugSync.Has("catchfail"))
        {
            Plugin.Logger.LogWarning("[DEBUG] scenario catchfail: abandoning this catch-up");
            Finish(false, "scenario catchfail");
            return;
        }
#endif
        if (now < _nextStepAt) return;
        var tm = TacticalManager.Get();
        if (tm == null) return;
        if (_phase == Phase.WaitBattle) { OnGuestBattleStarted(); return; }

        bool settled = Replication.BoardSettled() && !TacticalManager.IsAnyActorMoving();
        switch (_phase)
        {
            case Phase.WaitSettle:
#if COOP_DEVTOOLS
                // Scenario "freezeload": player 3's PC freezes 5 s while the map is still empty.
                if (!_local && !_devFrozen && Peers.LocalSeat == 2 && DebugSync.Has("freezeload"))
                {
                    _devFrozen = true;
                    Plugin.Logger.LogWarning($"[DEBUG] scenario freezeload: frozen for 5 s at round {tm.GetRound()}");
                    System.Threading.Thread.Sleep(5000);
                }
#endif
                // The units spawn after the battle exists, and the engine opens round 1 right after.
                // A PC whose loading froze for 4 s went on with an empty map: the round check then
                // found no squad, the mission was lost there, and everybody waited for that player
                // for good (run 3p-20261231-222642, player 3).
                if (tm.GetRound() < 1) { _phaseAt = now; return; }
                if (now - _phaseAt < 4f || !settled) return;
                CoopNet.Send(new CoopMsg { T = "catchreq" });
                Step(Phase.WaitData, "board settled; asked the host for its state");
                return;

            case Phase.WaitData:
                // Re-ask once if the answer went missing.
                if (now - _phaseAt > 20f) { CoopNet.Send(new CoopMsg { T = "catchreq" }); _phaseAt = now; Plugin.Logger.LogWarning("[RELOAD] No catch-up data after 20s -- asked again"); }
                return;

            case Phase.Rounds:
            {
                if (!settled) return;
#if COOP_DEVTOOLS
                // Scenario "slowguest" (#115): player 3's PC takes 25 s longer than the others.
                if (!_local && Peers.LocalSeat == 2 && DebugSync.Has("slowguest") && now - _phaseAt < 25f && _lastRound < 0) return;
                // Scenario "verylate": still loading two rounds after STOP WAITING, once (260 s, over the old 240 s limit, passed 2026-12-30).
                if (!_local && Peers.LocalSeat == 2 && !_devLate && DebugSync.Has("verylate"))
                {
                    if (now - _phaseAt < 130f) return;
                    _devLate = true;
                }
#endif
                DesyncDetector.IdentifyDeployment(tm);
                int r = tm.GetRound();
                if (r >= _targetRound)
                {
                    Step(Phase.Replay, $"at round {r}");
                    return;
                }
                if (r == _lastRound && ++_roundTries > 3)
                {
                    Plugin.Logger.LogError($"[RELOAD] The engine will not roll past round {r} (target {_targetRound}) -- continuing with the snapshot anyway");
                    Step(Phase.Replay, "round roll gave up");
                    return;
                }
                if (r != _lastRound) { _lastRound = r; _roundTries = 0; }
                Plugin.Logger.LogInfo($"[RELOAD] Rolling round {r} -> {r + 1} (target {_targetRound})");
                // THE ENGINE'S OWN ROLLOVER, NOT NextRound. NextRound bumps the
                // counter and leaves the active faction at 0, and nothing moves it
                // on: run 32's guest sat on "r=3 fac=0" while the host played round
                // 4. CheckRound on a spent round is the same call the guest already
                // uses to follow the host, and it opens the next round properly.
                // So: finish every unit's turn, then ask for the check.
                Replication.ApplyingRemote = true;
                try
                {
                    foreach (var a in DesyncDetector.AllActors(tm))
                    {
                        if (a == null) continue;
                        try { if (a.IsDying() || a.IsTurnDone()) continue; a.SetTurnDone(true); a.MarkAsHasActed(); } catch { }
                    }
                    tm.CheckRound();
                    if (tm.GetRound() == r && _roundTries >= 2)
                    {
                        Plugin.Logger.LogWarning($"[RELOAD] CheckRound did not roll round {r} -- falling back to NextRound");
                        tm.NextRound();
                    }
                }
                catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] Round roll threw: {e.Message}"); }
                finally { Replication.ApplyingRemote = false; }
                _nextStepAt = now + 1.5f;
                return;
            }

            case Phase.Replay:
            {
                if (!settled) return;
                int n = 0, covers = 0, features = 0, deployers = 0;
                foreach (var b in _buffer)
                {
                    // setfac waits for the first snapshot pass: an abandoned
                    // transport must be moved to the host's tile while still active.
                    if (b.T == "reinfs" || b.T == DelayedOffmapSync.PendingMsg || AfterFirstPass(b)) continue;
                    if (DiedAfterDeploying(b)) { deployers++; continue; }   // goes with the deaths after the deploys
                    if (b.T == "hcrm") { if (ReplayHalfCoverRemoval(b)) covers++; continue; }
                    if (b.T == "featrm") { if (ReplayFeatureRemoval(b)) features++; continue; }
                    try { Replay(b); n++; }
                    catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] Journal '{b.T}' threw: {e.Message}"); }
                }
                Plugin.Logger.LogInfo($"[RELOAD] Replayed {n} journal entr{(n == 1 ? "y" : "ies")}, removed {covers} crushed half-cover(s) and {features} ground feature(s){(deployers > 0 ? $"; {deployers} death(s) wait for that unit's deploy" : "")}");
                _nextStepAt = now + 2f;
                QueueRestore();
                Step(Phase.Snapshot, "journal replayed; hard snapshot queued");
                return;
            }

            case Phase.Snapshot:
                if (DesyncDetector.HardSnapshotPending || !settled) return;
                if (!_lateReplayed)
                {
                    _lateReplayed = true;
                    int f = 0, summons = 0;
                    _deploying.Clear();
                    foreach (var b in _buffer)
                        if (AfterFirstPass(b))
                        {
                            _countDeploys = b.T == "skill";
                            try { RetargetGrant(b); Replay(b); f++; if (b.T == "skill") summons++; }
                            catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] {b.T} threw: {e.Message}"); }
                            finally { _countDeploys = false; }
                        }
                    if (f > 0) Plugin.Logger.LogInfo($"[RELOAD] Replayed {f} faction change(s) / summon(s) / debug action(s) after the first pass");
                    // A deploy spawns its minion after the skill's animation. r108:
                    // the drone landed after the final pass and stayed on its
                    // deploy tile while the host's had moved -- so the second pass
                    // waits until every replayed deploy has actually spawned
                    // (NoteSummonLanded) or ended without one, then places them.
                    if (summons > 0)
                        Plugin.Logger.LogInfo($"[RELOAD] Replayed {summons} deploy(s), {_deploying.Count} running, before the second pass");
                }
                if (DeploysRunning()) return;
                // DEATHS AGAIN, NOW THAT SUMMONS EXIST. A minion that was deployed and
                // then died was "not on this board" when its death replayed (deaths go
                // in pass 1, deploys after it) -- and the deploy then brought it back
                // alive (hand test 2026-10-04: a detonated wardog). A death already
                // applied is skipped: the unit is no longer on the board.
                if (!_deathsRetried)
                {
                    _deathsRetried = true;
                    foreach (var b in _buffer)
                        if (b.T == "adie") { try { ApplyActorDeath(b); } catch { } }
                }
                _lateReplayed = false;
                _deathsRetried = false;
                // Twice: the first pass revives, kills, ejects and moves; units it
                // could not place because a tile was still taken land on the second.
                _nextStepAt = now + 2f;
                QueueRestore();
                Step(Phase.Snapshot2, "first pass applied; second pass queued");
                return;

            case Phase.Snapshot2:
                if (DesyncDetector.HardSnapshotPending || !settled) return;
                // FULLY IN, NOT NEARLY IN. Every accepted restore move is checked a
                // moment later and re-placed if it never landed; "ready" (which ends
                // everyone's pause) waits for that check. Hand test 2026-10-04: an
                // abandoned truck's "never reached" was the LAST line of a catch-up
                // and play resumed on a board that was still wrong.
                if (DesyncDetector.RestoreMovesOutstanding) return;
                Finish(true);
                return;
        }
    }

    // One automatic second try after an abandoned catch-up.
    private static bool _retried;
#if COOP_DEVTOOLS
    internal static bool DevLeftBehind => _retried && _phase == Phase.Idle;
    private static bool _devLate, _devStopped;
#endif

    private static void Clear()
    {
        _phase = Phase.Idle;
        _lateReplayed = false;
        _deathsRetried = false;
        _deathsApplied.Clear();
        _deploying.Clear();
        _buffer.Clear();
        _snapshot = null;
    }

    private static void Finish(bool ok, string why = null)
    {
        var tm = TacticalManager.Get();
        // Still waiting for the new battle = the one on screen, if any, is the old one.
        bool newBoard = tm != null && _phase != Phase.WaitBattle;
        if (!ok) Plugin.Logger.LogError($"[RELOAD] Reload failed in phase {_phase} after {UnityEngine.Time.realtimeSinceStartup - _armedAt:F0}s: {why}");
        int r = -1;
        try { r = tm?.GetRound() ?? -1; } catch { }
        float took = UnityEngine.Time.realtimeSinceStartup - _armedAt;
        _phase = Phase.Idle;
        // Last of all: rolling rounds on the way here must not advance them (#36).
        if (ok && tm != null)
            foreach (var b in _buffer)
                if (b.T == DelayedOffmapSync.PendingMsg) DelayedOffmapSync.RebuildPending(b);
        Clear();
        int fac = -1;
        try { fac = tm?.GetActiveFactionID() ?? -1; } catch { }
        if (ok) Plugin.Logger.LogWarning($"[RELOAD] Caught up in {took:F0}s: round {r} (host {_targetRound}), faction {fac} (host {_targetFaction}), dropped {_dropped} live message(s) meanwhile");
        // UNITS PLACED BY TELEPORT LEAVE STALE COVER. r98 (4p rejoin): the catch-up
        // snapshot put the troop carriers where the host had driven them, but the
        // cover a vehicle gives its neighbours is only recomputed on a real move --
        // "MAPS DIFFER" at the 5 tiles round them (cover 2 -> 14), i.e. different
        // hit chances on the rejoined client. Recompute once, now the board is final.
        if (ok)
        {
            try { tm?.GetMap()?.UpdateCover(); Plugin.Logger.LogInfo("[RELOAD] Cover recomputed after catch-up"); }
            catch (System.Exception e) { Plugin.Logger.LogWarning($"[RELOAD] Cover recompute failed: {e.Message}"); }
        }
        if (ok) DesyncDetector.CheckSharedIds(tm);
        CoopRunner.SetSyncBlocker(false);
        if (_local)
        {
            _local = false;
            BattleSave.OnLocalCatchUpDone(ok);
            return;
        }
        // FAILED = this board is still the start of the battle: squads in spawn, orders that
        // fit nobody else's board (#115). Tell the host, and have it bring us in once more;
        // the others stay paused meanwhile. After a second failure play goes on.
        if (ok) _retried = false;
        else if (CoopNet.Connected)
        {
            bool again = !_retried;
            _retried = true;
#if COOP_DEVTOOLS
            if (again && DebugSync.Has("noretry")) { again = false; Plugin.Logger.LogWarning("[DEBUG] scenario noretry: staying on this board, as before 5.5.8"); }
#endif
            CoopNet.Send(new CoopMsg { T = "reloadfail", Prm = again ? 1 : 0, Data = why });
            if (again)
            {
                Plugin.Logger.LogWarning("[RELOAD] This board is not the host's -- asked for the battle once more");
                CoopRunner.SetSyncBlocker(true, "RELOAD FAILED -- TRYING ONCE MORE");
                return;
            }
        }
        if (ok) OldBoard.Fresh(); else OldBoard.Failed();
        if (ok || newBoard) SessionSync.GuestReadyAfterCatchUp();
        CoopRunner.ShowDesyncWarning(ok ? "Battle reloaded from the host" : "Battle reload failed -- press FIX DESYNC to try again");
    }
}

// Separate patch class (#61): if this hook stops binding after a game update,
// only the crushed-cover journal degrades.
[HarmonyLib.HarmonyPatch]
internal static class CoverJournalPatches
{
    [HarmonyLib.HarmonyPatch(typeof(Tile), nameof(Tile.RemoveHalfCoverInstance))]
    [HarmonyLib.HarmonyPrefix]
    private static void JournalHalfCoverRemoval(Tile __instance, HalfCover _hc, bool _mirror)
    {
        try { GuestReload.NoteHalfCoverRemoved(__instance, _hc, _mirror); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[COVER] journal failed: {e.Message}"); }
    }

    [HarmonyLib.HarmonyPatch(typeof(Menace.Tactical.Mapgen.EnvironmentFeatureInstance), nameof(Menace.Tactical.Mapgen.EnvironmentFeatureInstance.RemoveFromTile))]
    [HarmonyLib.HarmonyPrefix]
    private static void JournalFeatureRemoval(Menace.Tactical.Mapgen.EnvironmentFeatureInstance __instance)
    {
        try { GuestReload.NoteFeatureRemoved(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[COVER] feature journal failed: {e.Message}"); }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2CppMenace.Tactical.Skills.Effects.AttackHandler), nameof(Il2CppMenace.Tactical.Skills.Effects.AttackHandler.DestroyHalfCover))]
    [HarmonyLib.HarmonyPrefix]
    private static bool HostBreaksCover()
        => !(CoopNet.Mode == CoopMode.Guest && CoopNet.Connected && GuestReload.HostSendsCover);

    // #66: whole-unit deaths for the reload journal. Own hook, NOT FleeSync's: that
    // one returns early under ApplyingRemote, which is how a client's kill reaches
    // the host. Prefix: IsDying() is still false here, so the death is new.
    // #57/#67: every accepted Leave (an unload) for the reload journal.
    [HarmonyLib.HarmonyPatch(typeof(Actor), nameof(Actor.MoveTo))]
    [HarmonyLib.HarmonyPostfix]
    private static void JournalLeave(Actor __instance, Tile _tile, ref MovementAction _action, bool __result)
    {
        if (!__result || ((int)_action & (int)MovementAction.Leave) == 0) return;
        try { GuestReload.NoteLeave(__instance, _tile); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] unload journal failed: {e.Message}"); }
    }

    [HarmonyLib.HarmonyPatch(typeof(Actor), nameof(Actor.Die))]
    [HarmonyLib.HarmonyPrefix]
    private static void JournalDeath(Actor __instance)
    {
        DesyncDetector.LastDeathFrame = UnityEngine.Time.frameCount;
        try { GuestReload.NoteActorDeath(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[RELOAD] death journal failed: {e.Message}"); }
    }
}
