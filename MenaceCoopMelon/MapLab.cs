#if COOP_DEVTOOLS
using System;
using System.Collections;
using System.Collections.Generic;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tactical.Mapgen;
using Il2CppMenace.Tactical.Mapgen.TerrainGen;
using Il2CppMenace.UI.Strategy;
using UnityEngine;

namespace MenaceCoop;

// DOES ONE SEED MAKE ONE MAP? (player report 2026-12-12: rocks on one machine, none on
// the other). Dev builds on a dev rig only.
//   -coop_maplab      every biome x 3 seeds, each generated with the map pin off, on and
//                     off again. One [MAPLAB] line per map: equal lines = equal maps,
//                     within one machine and between two machines' logs.
//   -coop_prepfirst   the host opens mission prep ALONE, lets the map build, and only
//                     then starts hosting -- what players do who host from the prep screen.
internal static class MapLab
{
    internal static bool Lab, PrepFirst;     // LaunchArgs
    internal static string Biome;            // prepfirst: part of a biome name, e.g. forest
    internal static string Alone;            // "hosting" or "later": the host starts a battle by itself
    private static bool _started;
    private static float _aloneUpAt;
    private static readonly int[] Seeds = { 361877, 4602912, 77123456 };

    internal static bool PlayerSwitch;       // the harness opens the battle, then the player's own auto combat switch fights it

    internal static void Tick()
    {
        if (PlayerSwitch && SelfTest.OnDevRig)
        {
            int round = 0;
            try { round = Il2CppMenace.Tactical.TacticalManager.Get()?.GetRound() ?? 0; } catch { }
            if (round >= 1)
            {
                PlayerSwitch = false;
                AutoCombatBridge.TheirEnabled = true;
                Plugin.SelfTestAutoPlay.Value = false;
                Say($"harness off, player's auto combat switch on: {SelfTest.PlayerAutoCombat}, harness {SelfTest.DevAutoPlay}, mode {CoopNet.Mode}, connected {CoopNet.Connected}");
            }
        }
        if (Alone == "later" && !_started && SelfTest.OnDevRig)
        {
            bool up = Il2CppMenace.Tactical.TacticalManager.Get()?.GetMap()?.IsReady() ?? false;
            if (!up) { _aloneUpAt = 0f; return; }
            if (_aloneUpAt == 0f) _aloneUpAt = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - _aloneUpAt < 5f) return;
            _started = true;
            CoopNet.Start(CoopMode.Host, Plugin.HostAddress.Value, Plugin.Port.Value);
            Say("hosting started in a battle begun alone");
            return;
        }
        if (_started || !(Lab || PrepFirst) || !SelfTest.OnDevRig || !CoopRunner.TitleScreenUp()) return;
        _started = true;
        UiAutopilot.LoadPinnedAtTitle = true;
        MelonLoader.MelonCoroutines.Start(Run());
    }

    private static Mission TheMission()
    {
        try
        {
            var op = Il2CppMenace.States.StrategyState.Get()?.GetCurrentOperation();
            if (op == null) return null;
            var m = op.GetCurrentMission();
            return m ?? (op.m_Missions != null && op.m_Missions.Count > 0 ? op.m_Missions[0] : null);
        }
        catch { return null; }
    }

    private static void Say(string s) => Plugin.Logger.LogInfo("[MAPLAB] [DEVTOOLS] " + s);

    private static IEnumerator Run()
    {
        float until = Time.realtimeSinceStartup + 180f;
        Mission mission = null;
        while ((mission = TheMission()) == null && Time.realtimeSinceStartup < until) yield return new WaitForSeconds(1f);
        if (mission == null) { Say("FAILED: no mission after the save loaded"); yield break; }
        yield return new WaitForSeconds(PrepFirst ? 2f : 8f);
        mission = TheMission();
        while (!SessionSync.PrepSceneReady()) yield return null;
        yield return new WaitForSeconds(1f);

        if (PrepFirst)
        {
            if (Biome != null)
            {
                BiomeTemplate want = null;
                foreach (var b in Resources.FindObjectsOfTypeAll<BiomeTemplate>()) if (b != null && b.name.Contains(Biome, StringComparison.OrdinalIgnoreCase)) want = b;
                if (want == null) { Say("FAILED: no biome like " + Biome); yield break; }
                mission.SetBiome(want); mission.SetPreview(null);
            }
            if (RigPhoto.On)        // photos: host from the strategy screen, with the biome already set
            {
                var off = RigPhoto.Offline(); while (off.MoveNext()) yield return off.Current;
                CoopNet.Start(CoopMode.Host, Plugin.HostAddress.Value, Plugin.Port.Value);
                var strat = RigPhoto.Strategy(); while (strat.MoveNext()) yield return strat.Current;
                yield break;
            }
            Say($"opening prep alone: mission {mission.GetIdx()} seed {mission.GetSeed()} biome {mission.GetBiome()?.name} connected={CoopNet.Connected} mode={CoopNet.Mode}");
            if (!MissionPrepUIScreen.TryOpen(mission)) { Say("FAILED: prep did not open"); yield break; }
            while (mission.GetPreview() == null && Time.realtimeSinceStartup < until) yield return new WaitForSeconds(0.5f);
            Say("prep map " + Describe(mission));
            CoopNet.Start(CoopMode.Host, Plugin.HostAddress.Value, Plugin.Port.Value);
            Say("hosting started");
            yield break;
        }

        MissionPreview gen = null;
        foreach (var g in Resources.FindObjectsOfTypeAll<MissionPreview>()) if (g != null && g.isActiveAndEnabled) gen = g;
        if (gen == null) { Say("FAILED: no MissionPreview in the prep scene"); yield break; }
        var biomes = new List<BiomeTemplate>();
        foreach (var b in Resources.FindObjectsOfTypeAll<BiomeTemplate>()) if (b != null && b.StampCollection != null) biomes.Add(b);
        biomes.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        Say($"start: {biomes.Count} biomes, template {mission.GetTemplate()?.name}, mode {CoopNet.Mode}");
        bool pinWas = Plugin.PinMissionRng.Value;
        foreach (var biome in biomes)
        {
            var sc = biome.StampCollection;
            Say($"{biome.name}: {biome.BiomeType}, baseplates {sc.Baseplates?.Count ?? -1}, large {sc.LargeStamps?.Count ?? -1}, in cheat menu {biome.ShowInCheatMenu}");
            bool dead = (sc.Baseplates?.Count ?? 0) == 0;   // no ground to build on: the generator throws and then hangs for every later map
            foreach (int seed in Seeds)
                foreach (string pin in new[] { "off", "on", "off2" })
                {
                    if (dead) continue;
                    Plugin.PinMissionRng.Value = pin == "on";
                    mission.SetBiome(biome); mission.SetSeed(seed); mission.SetPreview(null);
                    gen.EnqueueGenerate(mission);
                    float end = Time.realtimeSinceStartup + 20f;
                    while (mission.GetPreview() == null && Time.realtimeSinceStartup < end) yield return null;
                    string d; try { d = Describe(mission); } catch (Exception e) { d = "FAILED " + e.Message; }
                    Say($"{biome.name} seed {seed} pin {pin} | {d}");
                    dead = mission.GetPreview() == null;
                    yield return null;
                }
        }
        Plugin.PinMissionRng.Value = pinWas;
        Say("DONE");
    }

    private static uint Mix(uint h, int v) { unchecked { return (h ^ (uint)v) * 16777619u; } }
    private static uint Mix(uint h, string s) { foreach (char c in s ?? "") h = Mix(h, c); return h; }
    private static int Q(float f) => Mathf.RoundToInt(f * 100f);

    // Everything a player can see or hide behind, hashed separately so a difference says what.
    internal static string Describe(Mission mission)
    {
        var p = mission.GetPreview();
        if (p == null) return "FAILED no preview";
        var b = p.Blueprint;
        const uint F = 2166136261u;
        uint tiles = F, chunks = F, ground = F, zones = F;
        var kinds = new SortedDictionary<int, (int n, uint h)>();   // rocks, trees, grass ... by asset type
        int blocked = 0, nStamps = 0;
        var t = b.Tiles;
        for (int i = 0; i < t.Length; i++)
        {
            var x = t[i];
            if (x.IsBlocked()) blocked++;
            tiles = Mix(tiles, (int)x.TileFlags); tiles = Mix(tiles, (int)x.HalfCover);
            tiles = Mix(tiles, x.Roads); tiles = Mix(tiles, (int)x.ReservedBy);
        }
        for (int i = 0; i < b.Chunks.Count; i++)
        {
            var c = b.Chunks[i];
            chunks = Mix(chunks, c.Config?.name); chunks = Mix(chunks, c.TilePosition.x); chunks = Mix(chunks, c.TilePosition.y);
            chunks = Mix(chunks, (int)c.Rotation); chunks = Mix(chunks, c.Entities?.Count ?? 0);
        }
        for (int x = 0; x < b.HeightMapRes; x += 8) for (int y = 0; y < b.HeightMapRes; y += 8) ground = Mix(ground, Q(b.GetHeight(x, y) * 100f));
        var pts = b.TerrainPoints; int n = pts?.Count ?? 0;
        for (int i = 0; i < n; i++)
        {
            var q = pts[i];
            uint h = Mix(Mix(Mix(Mix(F, q.AssetTypeID), Q(q.Position.x)), Q(q.Position.z)), Q(q.Scale));
            kinds.TryGetValue(q.AssetTypeID, out var k); kinds[q.AssetTypeID] = (k.n + 1, unchecked(k.h + h));   // a sum: order does not matter
        }
        string points = ""; foreach (var k in kinds) points += $" {k.Key:X}:{k.Value.n}:{k.Value.h & 0xFFFF:X4}";
        var passes = p.Input?.Generator?.TryCast<TerrainMapGenerator>()?.m_Passes;
        for (int i = 0; passes != null && i < passes.Count; i++)
        {
            var s = passes[i]?.TryCast<ScatterStamps>()?.m_PlacedStamps;
            if (s != null) nStamps = s.Count;
        }
        for (int i = 0; i < p.DeploymentZones.Count; i++) { var z = p.DeploymentZones[i]; zones = Mix(zones, z.x); zones = Mix(zones, z.y); }
        return $"tiles {tiles:X8} blocked {blocked} chunks {chunks:X8}/{b.Chunks.Count} ground {ground:X8} stamps {nStamps} zones {zones:X8} points {n}{points}";
    }
}
#endif
