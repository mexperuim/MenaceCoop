using System;
using System.Collections.Generic;
using Il2CppMenace.States;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tactical;
using UnityEngine;

namespace MenaceCoop;

// ONE SET OF MISSION STATISTICS FOR EVERYBODY (#86).
//
// The game counts what a squad deals from the hits it sees on this PC. For another
// player's squad those are the hits of the replay, which rolls its own dice and whose
// damage is thrown away: the host had 8 damage for a squad that had done none, and a
// client had 0 kills for a squad that had killed five. The host's numbers go into the
// campaign save, so they were kept.
//
// What a squad DEALS is right only on the PC that commands it: that PC sends it to the
// host whenever it changes. What it RECEIVES is right on the host. The host sends the
// finished table with the loot, and every result screen shows that one.
internal static class UnitStats
{
    // Replaced by the owner's number.
    private static readonly UnitStatistic[] Dealt =
    {
        UnitStatistic.DamageDealtToHitpoints, UnitStatistic.DamageDealtToArmor, UnitStatistic.SuppressionDealt,
    };

    // The higher of the two: a kill may also be decided on the host (acid, fire, a mine).
    private static readonly UnitStatistic[] Killed =
    {
        UnitStatistic.EnemyElementsKilled, UnitStatistic.EnemyElementsExploded, UnitStatistic.KilledCivilianElements,
        UnitStatistic.KilledEnemyEntities, UnitStatistic.EnemyInfantrySquadsKilled, UnitStatistic.EnemyVehiclesDestroyed,
        UnitStatistic.EnemyTurretsDestroyed, UnitStatistic.KilledEnemyMiniBosses,
    };

    private static IntPtr _battle;
    private static float _nextTick;
    private static readonly Dictionary<string, string> _sent = new();            // client: what the host has of ours
    private static readonly Dictionary<string, int> _seat = new();               // host: who commands the leader
    private static readonly Dictionary<string, (int Seat, int[] V)> _got = new(); // host: the owners' numbers
    private static string _table;                                                // client: the host's finished table
    private static int _tableMission = -1;

    private static void CheckBattle(TacticalManager tm)
    {
        if (_battle == tm.Pointer) return;
        _battle = tm.Pointer;
        _sent.Clear(); _seat.Clear(); _got.Clear();
        _table = null;
    }

    internal static void Tick()
    {
        if (!CoopNet.Connected || !Ownership.Active) return;
        float now = Time.realtimeSinceStartup;
        if (now < _nextTick) return;
        _nextTick = now + 0.25f;
        var tm = TacticalManager.Get();
        if (tm == null) return;
        CheckBattle(tm);
        var actors = tm.GetPlayerFaction()?.GetActors();
        if (actors == null) return;
        for (int i = 0; i < actors.Count; i++)
        {
            var leader = actors[i]?.TryCast<UnitActor>()?.GetLeader();
            string id = leader?.GetTemplate()?.GetID();
            if (string.IsNullOrEmpty(id)) continue;
            int seat = Ownership.OwnerOf(actors[i]);
            if (CoopNet.Mode == CoopMode.Host) { _seat[id] = seat; continue; }
            if (seat != Peers.LocalSeat) continue;
            var v = leader.GetStatistics()?.m_LastMissionValues;
            if (v == null) continue;
            string row = Row(v);
            if (_sent.TryGetValue(id, out var old) && old == row) continue;
            _sent[id] = row;
            CoopNet.Send(new CoopMsg { T = "ustat", To = Peers.HostSeat, SkillId = id, Data = row });
        }
    }

    private static string Row(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int> v)
    {
        var p = new List<string>();
        foreach (var s in Dealt) p.Add(((int)s < v.Length ? v[(int)s] : 0).ToString());
        foreach (var s in Killed) p.Add(((int)s < v.Length ? v[(int)s] : 0).ToString());
        return string.Join(",", p);
    }

    // HOST: a player's own numbers for one of their squads.
    internal static void OnOwnersRow(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Host || string.IsNullOrEmpty(m.SkillId) || m.Data == null) return;
        var tm = TacticalManager.Get();
        if (tm == null) return;
        CheckBattle(tm);
        var p = m.Data.Split(',');
        if (p.Length != Dealt.Length + Killed.Length) return;
        var v = new int[p.Length];
        for (int i = 0; i < p.Length; i++) if (!int.TryParse(p[i], out v[i]) || v[i] < 0) return;
        if (_seat.TryGetValue(m.SkillId, out int owner) && owner != m.From) return;   // not theirs (any more)
        _got[m.SkillId] = (m.From, v);
    }

    // Every PC, just before its result screen is drawn. The screen, the squads' mood and
    // the campaign totals are all worked out after this.
    internal static void BeforeResultScreen()
    {
        if (!CoopNet.Connected) return;
        try
        {
            if (CoopNet.Mode == CoopMode.Host) TakeOwnersRows();
            else if (CoopNet.Mode == CoopMode.Guest) TakeHostTable();
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[STATS] {e.Message}"); }
    }

    private static void TakeOwnersRows()
    {
        int changed = 0;
        foreach (var (id, st) in Leaders())
        {
            if (!_got.TryGetValue(id, out var g)) continue;
            if (_seat.TryGetValue(id, out int owner) && owner != g.Seat) continue;    // the host took the squad over
            for (int i = 0; i < Dealt.Length; i++) changed += Set(st, (int)Dealt[i], g.V[i]);
            for (int i = 0; i < Killed.Length; i++)
                changed += Set(st, (int)Killed[i], Math.Max(st.GetLastMissionValue(Killed[i]), g.V[Dealt.Length + i]));
        }
        Plugin.Logger.LogInfo($"[STATS] Mission statistics: {_got.Count} squad(s) reported by their players, {changed} value(s) corrected");
    }

    // HOST: before "mend", like the loot.
    internal static void SendTable()
    {
        if (CoopNet.Mode != CoopMode.Host || !CoopNet.Connected) return;
        try
        {
            var result = StrategyState.Get()?.GetLastMissionResult();
            if (result == null) return;
            var rows = new List<string>();
            foreach (var (id, st) in Leaders())
            {
                var v = st.m_LastMissionValues;
                if (v == null) continue;
                var p = new string[v.Length];
                for (int i = 0; i < v.Length; i++) p[i] = v[i].ToString();
                rows.Add(id + "=" + string.Join(",", p));
            }
            CoopNet.Send(new CoopMsg { T = "mstat", MIdx = result.GetMissionIdx(), Data = string.Join("|", rows) });
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[STATS] send failed: {e.Message}"); }
    }

    internal static void OnHostTable(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        _table = m.Data;
        _tableMission = m.MIdx;
    }

    private static void TakeHostTable()
    {
        string table = _table;
        _table = null;
        var result = StrategyState.Get()?.GetLastMissionResult();
        if (string.IsNullOrEmpty(table) || result == null || result.GetMissionIdx() != _tableMission)
        {
            Plugin.Logger.LogWarning("[STATS] Result screen opened without the host's statistics -- showing this PC's own");
            return;
        }
        var rows = new Dictionary<string, string[]>();
        foreach (var r in table.Split('|'))
        {
            int eq = r.IndexOf('=');
            if (eq > 0) rows[r.Substring(0, eq)] = r.Substring(eq + 1).Split(',');
        }
        int changed = 0;
        foreach (var (id, st) in Leaders())
        {
            if (!rows.TryGetValue(id, out var p)) continue;
            for (int i = 0; i < p.Length; i++)
                if (int.TryParse(p[i], out int want)) changed += Set(st, i, want);
        }
        Plugin.Logger.LogInfo($"[STATS] Result screen shows the host's statistics: {rows.Count} leader(s), {changed} value(s) differed here");
    }

    private static List<(string, UnitStatistics)> Leaders()
    {
        var list = new List<(string, UnitStatistics)>();
        var hired = StrategyState.Get()?.Roster?.m_HiredLeaders;
        for (int i = 0; hired != null && i < hired.Count; i++)
        {
            string id = hired[i]?.GetTemplate()?.GetID();
            var st = hired[i]?.GetStatistics();
            if (!string.IsNullOrEmpty(id) && st != null) list.Add((id, st));
        }
        return list;
    }

    // ChangeValue keeps the mission's value and the campaign total in step.
    private static int Set(UnitStatistics st, int stat, int want)
    {
        var v = st.m_LastMissionValues;
        if (v == null || stat >= v.Length || v[stat] == want) return 0;
        st.ChangeValue((UnitStatistic)stat, want - v[stat]);
        return 1;
    }
}
