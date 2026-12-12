#if COOP_DEVTOOLS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.Mapgen.TerrainGen;
using UnityEngine;

namespace MenaceCoop;

// TERRAIN SYNCED, YES OR NO, as soon as the battle is up on both sides (user, 2026-12-12:
// "terrain sync checks shouldnt take minutes"). Dev builds on a dev rig only; started by
// tools\Check-Terrain.ps1 (-coop_mapcheck on both games).
//
// TerrainCheck compares what the RULES say per tile (surface, cover, line of sight). This
// compares what STANDS there: ground height, every rock and tree the map generator placed,
// and every solid or visible object in the scene that is not a unit. The host sends its
// list, the joined player looks for a partner within 10 cm and 2 degrees for each object.
internal static class MapCheck
{
    internal static bool On, MoveOne;        // LaunchArgs
    private static IntPtr _upTm, _sentTm, _movedTm;
    private static float _upAt;
    private static string _pending;

    private struct Obj { public string Name; public Vector3 P; public Quaternion R; }

    private static void Say(string s) => Plugin.Logger.LogInfo("[MAPCHECK] [DEVTOOLS] " + s);

    internal static void Tick()
    {
        if (!On || !SelfTest.OnDevRig) return;
        try { Step(); } catch (Exception e) { On = false; Say("FAILED: " + e); }
    }

    private static void Step()
    {
        var tm = TacticalManager.Get();
        var map = tm?.GetMap();
        if (map == null) RememberPlaced();
        if (map == null || !map.IsReady()) return;
        if (tm.Pointer != _upTm) { _upTm = tm.Pointer; _upAt = Time.realtimeSinceStartup; Say("battle map is up"); FirstLook(); }
        if (Time.realtimeSinceStartup - _upAt < 0.5f) return;
        if (CoopNet.Mode == CoopMode.Host && CoopNet.Connected && SessionSync.PartnerBattleConfirmed && _sentTm != tm.Pointer)
        {
            _sentTm = tm.Pointer;
            var sw = Stopwatch.StartNew();
            var mine = Collect(map);
            string data = Pack(mine);
            CoopNet.Send(new CoopMsg { T = "mapcheck", Data = data });
            Say($"sent {mine.Count} objects, {data.Length / 1024} KB, {sw.ElapsedMilliseconds} ms, {Time.realtimeSinceStartup - _upAt:F1} s after the map was up");
        }
        if (_pending == null || CoopNet.Mode == CoopMode.Host) return;
        string p = _pending; _pending = null;
        if (MoveOne && _movedTm != tm.Pointer) { _movedTm = tm.Pointer; MoveBoulder(); }
        Compare(Unpack(p), map);
    }

    // The rocks and trees the generator placed. The game empties this list when it builds the
    // battle, so it is copied while the map is still the preview (which IS the battle map).
    // 2000 and up is loose ground cover that is never the same twice, not even on one
    // machine: left out.
    private static readonly List<Obj> _placed = new();
    private static IntPtr _placedFrom;
    private static int _placedCount;

    private static void RememberPlaced()
    {
        var b = Il2CppMenace.States.StrategyState.Get()?.GetCurrentOperation()?.GetCurrentMission()?.GetPreview()?.Blueprint;
        var pts = b?.TerrainPoints;
        if (pts == null || pts.Count == 0 || (b.Pointer == _placedFrom && pts.Count == _placedCount)) return;
        _placedFrom = b.Pointer; _placedCount = pts.Count; _placed.Clear();
        for (int i = 0; i < pts.Count; i++)
        {
            var q = pts[i];
            if (q.AssetTypeID < 2000) _placed.Add(new Obj { Name = "placed type " + q.AssetTypeID, P = q.Position, R = q.Orientation });
        }
    }

    internal static void OnRemote(string data) { if (On) _pending = data; }

    // Units, the dropship flying past and the tile cursor are not the map.
    private static bool OfUnit(Component c)
    {
        if (c.transform.root.name.StartsWith("Visualizers")) return true;
        if (c.GetComponentInParent(Il2CppInterop.Runtime.Il2CppType.Of<Dropship>()) != null) return true;
        var e = c.GetComponentInParent(Il2CppInterop.Runtime.Il2CppType.Of<Element>())?.TryCast<Element>();   // the generic one throws
        return e != null && e.GetEntity()?.TryCast<Actor>() != null;
    }

    private static List<(GameObject go, bool solid)> SceneObjects()
    {
        var seen = new HashSet<int>();
        var list = new List<(GameObject, bool)>();
        foreach (var c in UnityEngine.Object.FindObjectsOfType<Collider>())
            if (c != null && c.enabled && !c.isTrigger && c.TryCast<TerrainCollider>() == null && !OfUnit(c) && seen.Add(c.gameObject.GetInstanceID())) list.Add((c.gameObject, true));
        foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            if (r != null && !OfUnit(r) && seen.Add(r.gameObject.GetInstanceID())) list.Add((r.gameObject, false));
        return list;
    }

    // Rotors and the like turn all the time, so their angle differs by the moment, not by the
    // map. What has turned since the first look, half a second or more ago, counts by place only. One
    // side is enough: which factory rotors run is random on each machine (icehell).
    private static readonly Dictionary<int, Quaternion> _first = new();

    private static void FirstLook()
    {
        _first.Clear();
        foreach (var (go, _) in SceneObjects()) _first[go.GetInstanceID()] = go.transform.rotation;
    }

    private static List<Obj> Collect(Map map)
    {
        var all = new List<Obj>(); int turning = 0;
        foreach (var (go, solid) in SceneObjects())
        {
            var o = new Obj { Name = (solid ? "solid " : "mesh ") + go.name + " <" + go.transform.root.name + ">", P = go.transform.position, R = go.transform.rotation };
            if (_first.TryGetValue(go.GetInstanceID(), out var was) && !SameTurn(was, o.R)) { turning++; o.R = default; }   // all zero = any angle
            all.Add(o);
        }

        int scene = all.Count;
        all.AddRange(_placed);

        var d = map.GetTerrain()?.terrainData;
        Say($"sources: {scene} scene objects ({turning} turning), {_placed.Count} placed rocks and trees, ground {(d != null ? "yes" : "NO")}");
        if (d != null)
            for (int x = 0; x <= 100; x++) for (int z = 0; z <= 100; z++)
                all.Add(new Obj { Name = "ground", P = new Vector3(x * d.size.x / 100f, d.GetInterpolatedHeight(x / 100f, z / 100f), z * d.size.z / 100f), R = Quaternion.identity });
        return all;
    }

    // PROOF THAT THE CHECK CAN FAIL: one rock on this side stands 2 m away.
    private static void MoveBoulder()
    {
        GameObject pick = null;
        foreach (var (go, solid) in SceneObjects())
        {
            string n = go.name.ToLowerInvariant();
            if (n.Contains("rock") || n.Contains("boulder") || n.Contains("stone")) { pick = go; if (solid) break; }
        }
        if (pick == null) { Say("FAILED: no boulder to move"); return; }
        pick.transform.position += new Vector3(2f, 0f, 0f);
        Say($"moved '{pick.name}' by 2 m on this side only, now at {pick.transform.position.ToString()}");
    }

    // Part by part, not Quaternion.Angle: the generator's rotations need not have length 1,
    // and then Angle calls a rotation different from itself. 0.0175 = 2 degrees.
    private static bool SameTurn(Quaternion a, Quaternion b)
    {
        static float Far(Quaternion a, Quaternion b, float s) => Mathf.Max(Mathf.Max(Mathf.Abs(a.x - s * b.x), Mathf.Abs(a.y - s * b.y)), Mathf.Max(Mathf.Abs(a.z - s * b.z), Mathf.Abs(a.w - s * b.w)));
        if (a.Equals(default(Quaternion)) || b.Equals(default(Quaternion))) return true;   // a rotor, see FirstLook
        return Far(a, b, 1f) < 0.0175f || Far(a, b, -1f) < 0.0175f;
    }

    private static void Compare(List<Obj> host, Map map)
    {
        var sw = Stopwatch.StartNew();
        var mine = Collect(map);
        var grid = new Dictionary<(string, int, int), List<int>>();
        static int Cell(float f) => Mathf.FloorToInt(f / 0.5f);
        for (int i = 0; i < mine.Count; i++)
        {
            var k = (mine[i].Name, Cell(mine[i].P.x), Cell(mine[i].P.z));
            if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>();
            l.Add(i);
        }
        var used = new bool[mine.Count];
        var hostOnly = new List<Obj>(); var mineOnly = new List<Obj>();
        foreach (var h in host)
        {
            int hit = -1, cx = Cell(h.P.x), cz = Cell(h.P.z);
            for (int dx = -1; dx <= 1 && hit < 0; dx++) for (int dz = -1; dz <= 1 && hit < 0; dz++)
                if (grid.TryGetValue((h.Name, cx + dx, cz + dz), out var l))
                    foreach (int i in l)
                        if (!used[i] && (mine[i].P - h.P).sqrMagnitude < 0.01f && SameTurn(mine[i].R, h.R)) { hit = i; break; }
            if (hit >= 0) used[hit] = true; else hostOnly.Add(h);
        }
        for (int i = 0; i < mine.Count; i++) if (!used[i]) mineOnly.Add(mine[i]);

        Say($"compared {host.Count} host objects with {mine.Count} here in {sw.ElapsedMilliseconds} ms, {Time.realtimeSinceStartup - _upAt:F1} s after the map was up here; kinds here: {Kinds(mine)}");
        if (hostOnly.Count + mineOnly.Count == 0) { Say("TERRAIN SYNCED"); return; }
        Say($"only on the host: {Kinds(hostOnly)}"); Say($"only here: {Kinds(mineOnly)}");
        for (int i = 0; i < hostOnly.Count && i < 5; i++) Say($"  host only: {hostOnly[i].Name} at {hostOnly[i].P.ToString()} turned ({hostOnly[i].R.x:F4} {hostOnly[i].R.y:F4} {hostOnly[i].R.z:F4} {hostOnly[i].R.w:F4})");
        for (int i = 0; i < mineOnly.Count && i < 5; i++) Say($"  here only: {mineOnly[i].Name} at {mineOnly[i].P.ToString()} turned ({mineOnly[i].R.x:F4} {mineOnly[i].R.y:F4} {mineOnly[i].R.z:F4} {mineOnly[i].R.w:F4})");
        Say($"TERRAIN DIFFERENT: {hostOnly.Count} only on the host, {mineOnly.Count} only here");
    }

    private static string Kinds(List<Obj> l)
    {
        var n = new Dictionary<string, int>();
        foreach (var o in l) { string k = o.Name.StartsWith("placed") || o.Name == "ground" ? o.Name : o.Name.Split('(')[0].Trim(); n.TryGetValue(k, out int c); n[k] = c + 1; }
        var s = new List<KeyValuePair<string, int>>(n); s.Sort((a, b) => b.Value.CompareTo(a.Value));
        string t = ""; for (int i = 0; i < s.Count && i < 25; i++) t += $"{s[i].Key} x{s[i].Value}; ";
        return t + (s.Count > 25 ? $"and {s.Count - 25} more kinds" : "");
    }

    private static string Pack(List<Obj> l)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(new GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest)))
        {
            w.Write(l.Count);
            foreach (var o in l) { w.Write(o.Name); w.Write(o.P.x); w.Write(o.P.y); w.Write(o.P.z); w.Write(o.R.x); w.Write(o.R.y); w.Write(o.R.z); w.Write(o.R.w); }
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    private static List<Obj> Unpack(string s)
    {
        using var r = new BinaryReader(new GZipStream(new MemoryStream(Convert.FromBase64String(s)), CompressionMode.Decompress));
        int n = r.ReadInt32(); var l = new List<Obj>(n);
        for (int i = 0; i < n; i++)
            l.Add(new Obj { Name = r.ReadString(), P = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), R = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) });
        return l;
    }
}
#endif
