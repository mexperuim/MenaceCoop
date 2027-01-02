using System;
using System.Collections.Generic;
using System.Text;
using Il2CppMenace.Tactical;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// IS IT EVEN THE SAME MAP?
//
// The mod has never checked. Not one line of it touched terrain: the guest
// relaunches the mission from the host's mission seed and the two machines are
// assumed to generate identical ground. Exactly the same bet that turned out to
// be losing for the enemy roster (see BattleRoster), made for the larger and
// more visible half of the board.
//
// A player reported it directly after a terrain update: "the game update added
// and updated terrain and these new or changed entities did not sync between our
// games either in the planning mission screen or in battle."
//
// Terrain divergence is worse than it sounds, because terrain is not scenery
// here. Cover decides whether a shot lands, line-of-sight decides what each
// player can see at all, and surface decides where a unit may walk. Two players
// on subtly different maps will disagree about hit chances and about which
// squares are reachable, and every one of those disagreements is invisible --
// the state hash covers actor position, hitpoints and player action points, and
// nothing else. A map made of different rock has always hashed as identical.
//
// So: fingerprint every tile, ship it once at battle start, and diff. Like the
// roster check this DETECTS rather than repairs -- regenerating one machine's
// terrain to match the other's is not something the engine exposes -- but it
// names the tiles, which is the difference between a bug report and a fix.
internal static class TerrainCheck
{
    // Probed, not assumed. GetTile's bool overload is bounds-checked, so the
    // real extent is discovered by walking until the rows run out. Missions in
    // the reported logs ran to roughly (40,39); the ceiling is generous and only
    // costs a bounded number of failed probes once per battle.
    private const int MaxDim = 256;

    // NOT WALKABILITY. IsValidMovementDestination is board state, not terrain: a
    // tile with a unit standing on it is not a valid destination, so including it
    // made the map report differences wherever the two sides had units in
    // different places. The first real catch was twenty tiles differing on
    // "walkable" alone, at exactly the tiles the enemies were standing on -- a
    // roster difference wearing a terrain costume.
    //
    // Three bytes a tile: surface, cover, flags. At the sizes this game uses
    // that is a few tens of KB before base64 -- the file transfer in this same
    // message channel moves 256KB chunks, so shipping the whole grid rather than
    // a hash costs nothing and buys the ability to say WHICH tiles differ.
    private const int Stride = 3;

    private static string _pending;
    private static bool _checkedThisBattle;
    private static IntPtr _lastTm;

    internal static bool Mismatched { get; private set; }

    internal static void Reset()
    {
        _pending = null;
        _checkedThisBattle = false;
        Mismatched = false;
        _asked = null;
    }

    private static bool TryTile(Map map, int x, int z, out Tile tile)
    {
        tile = null;
        try { tile = map.GetTile(x, z); } catch { return false; }
        return tile != null;
    }

    // "W,H,<base64>" -- dimensions travel with the payload so a size difference
    // is itself reportable rather than a decoding accident.
    internal static string Build(TacticalManager tm)
    {
        try
        {
            var map = tm?.GetMap();
            if (map == null) return null;

            int w = 0, h = 0;
            for (int x = 0; x < MaxDim; x++) { if (!TryTile(map, x, 0, out _)) break; w = x + 1; }
            for (int z = 0; z < MaxDim; z++) { if (!TryTile(map, 0, z, out _)) break; h = z + 1; }
            if (w == 0 || h == 0) return null;

            var bytes = new byte[w * h * Stride];
            for (int x = 0; x < w; x++)
            {
                for (int z = 0; z < h; z++)
                {
                    if (!TryTile(map, x, z, out var t)) continue;
                    int i = (x * h + z) * Stride;
                    try { bytes[i] = (byte)(int)t.GetSurfaceType(); } catch { }
                    try { bytes[i + 1] = (byte)(t.GetCoverMask() & 0xFF); } catch { }

                    int flags = 0;
                    try { if (t.IsBlockingLineOfSight()) flags |= 1; } catch { }
                    try { if (t.HasStructure()) flags |= 2; } catch { }
                    try { if (t.HasEnvironmentFeature()) flags |= 4; } catch { }
                    bytes[i + 2] = (byte)flags;
                }
            }
            return BattleRoster.BattleId(tm) + "#" + w + "," + h + "," + Convert.ToBase64String(bytes);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning("[TERRAIN] Build failed: " + e.Message);
            return null;
        }
    }

    internal static void Publish(TacticalManager tm)
    {
        LogLight();
        if (!Plugin.CheckTerrain.Value) return;
        if (tm == null) return;
        try
        {
            string payload = Build(tm);
            if (payload == null) return;
            CoopNet.Send(new CoopMsg { T = "terrain", Data = payload, Prm = tm.GetRound() + 1 });
            var d = payload.Substring(payload.IndexOf('#') + 1).Split(',');
            Plugin.Logger.LogInfo("[TERRAIN] Sent map fingerprint: " + d[0] + "x" + d[1] + " tiles");
        }
        catch (Exception e) { Plugin.Logger.LogWarning("[TERRAIN] Publish failed: " + e.Message); }
    }

    // v0.7.15 daylight cycle: the light condition changes vision, so both
    // machines must fight under the same one. Logged on both (host at publish,
    // guest on receipt) for log comparison.
    private static void LogLight()
    {
        try
        {
            var op = Menace.States.StrategyState.Get()?.Operations?.GetCurrentOperation();
            var mission = op?.GetCurrentMission();
            Plugin.Logger.LogInfo($"[LIGHT] Battle light: mission={mission?.GetLightCondition()} operation={op?.GetCurrentLightCondition()} (idx {op?.GetCurrentLightConditionIndex()})");
        }
        catch (Exception e) { Plugin.Logger.LogWarning("[LIGHT] read failed: " + e.Message); }
    }

    // _hostRound: round + 1 from the host, 0 from one that does not say (5.6.0).
    private static int _hostRound;
    private static float _since, _nextTry;
    private const float Patience = 6f;

    internal static void OnRemote(string payload, int hostRound)
    {
        LogLight();
        _hostRound = hostRound;
        GuestReload.HostSendsCover = hostRound > 0;
        _since = UnityEngine.Time.realtimeSinceStartup;
        _nextTry = 0f;
        if (!Plugin.CheckTerrain.Value) return;
        _pending = payload ?? "";
        _checkedThisBattle = false;
        TryCompare();
    }

#if COOP_DEVTOOLS
    // "covermiss" (with "rejoin"): cover that appears in round 2 and is in no journal.
    private static IntPtr _missFor;
    private static void CoverMiss()
    {
        if (!DebugSync.LocalOn || !DebugSync.Has("covermiss") || CoopNet.Mode != CoopMode.Host || !CoopNet.Connected) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.Pointer == _missFor || tm.GetRound() != 2 || !tm.IsPlayerTurn()) return;
        _missFor = tm.Pointer;
        var map = tm.GetMap();
        int n = 0;
        for (int x = 8; x < 36 && n < 6; x += 4)
            for (int z = 8; z < 36 && n < 6; z += 7)
            {
                if (!TryTile(map, x, z, out var t) || !t.IsEmpty() || t.GetCoverMask() != 0) continue;
                t.SetInherentCover((CoverType)(1 + n % 3));
                map.UpdateCoverAroundTile(t);
                Plugin.Logger.LogInfo($"[DEBUG] covermiss: ({x},{z}) has cover {t.m_InherentCover} now, mask {t.GetCoverMask()}");
                n++;
            }
    }
#endif

    internal static void Tick()
    {
#if COOP_DEVTOOLS
        try { CoverMiss(); } catch (Exception e) { Plugin.Logger.LogWarning("[DEBUG] covermiss threw: " + e.Message); }
#endif
        PublishPerBattle();
        if (_asked != null && UnityEngine.Time.realtimeSinceStartup - _askedAt > 10f)
        {
            string host = _asked;
            _asked = null;
            Plugin.Logger.LogWarning("[TERRAIN] The host did not send its cover");
            var tmNow = TacticalManager.Get();
            string now = tmNow == null ? null : Build(tmNow);
            if (now != null) Report(host, now);
        }
        if (_pending == null || _checkedThisBattle) return;
        TryCompare();
    }

    // Per battle, not per session -- see BattleRoster.PublishPerBattle for why
    // hanging this off the join handshake meant only the first mission of a
    // session was ever checked.
    private static IntPtr _publishedFor;

    private static void PublishPerBattle()
    {
        if (CoopNet.Mode != CoopMode.Host || !CoopNet.Connected) return;
        if (!SessionSync.PartnerBattleConfirmed) return;
        var tm = TacticalManager.Get();
        if (tm == null || tm.Pointer == _publishedFor) return;
        if (Build(tm) == null) return;                  // map not up yet
        // Same settle gate as the roster, so both manifests describe the board at
        // the same moment rather than one mid-spawn and one after.
        if (!BattleRoster.BoardSettled(tm)) return;
        _publishedFor = tm.Pointer;
        Publish(tm);
    }

    private static void TryCompare()
    {
        var tm = TacticalManager.Get();
        if (tm == null) return;
        if (tm.Pointer != _lastTm) { _lastTm = tm.Pointer; Mismatched = false; }

        float now = UnityEngine.Time.realtimeSinceStartup;
        if (now < _nextTry) return;
        _nextTry = now + 0.5f;
        string mine = Build(tm);
        if (string.IsNullOrEmpty(mine)) return;      // map not up yet

        // NOT AT THE FIRST LOOK. A vehicle gives cover to the tiles around it, and the
        // host's list can be here some ms before its new vehicle is (every "4 tiles
        // differ" of 2026-12-31). Look again for a few seconds before saying anything.
        if (mine != _pending && now - _since < Patience) return;
        // Another round: this is still the board from before a resume or a rejoin. The
        // host sends its map again once we are in.
        if (mine != _pending && _hostRound > 0)
        {
            int round = -1;
            try { round = tm.GetRound(); } catch { }
            if (round + 1 != _hostRound)
            {
                Plugin.Logger.LogInfo($"[TERRAIN] Not compared: the host's map is from round {_hostRound - 1}, this board is in round {round}");
                _checkedThisBattle = true;
                _pending = null;
                return;
            }
        }

        _checkedThisBattle = true;
        string theirs = _pending;
        _pending = null;

        if (mine == theirs)
        {
            var d = mine.Substring(mine.IndexOf('#') + 1).Split(',');
            Plugin.Logger.LogInfo("[TERRAIN] Map fingerprints MATCH (" + d[0] + "x" + d[1] + ") -- both machines generated the same ground");
            return;
        }

        Mismatched = true;
        // Two different missions is not a terrain fault -- see BattleRoster.BattleId.
        if (BattleRoster.DifferentBattle(theirs, mine, out string ba, out string bb))
        {
            BattleRoster.NotSameBattle(ba, bb);
            return;
        }
        if (AskForCover(theirs, mine)) return;
        Report(theirs, mine);
    }

    // COVER MADE DURING THE BATTLE. Some of it (a hole a spiderling dug itself out of, what
    // is left after heavy shells) is in no journal, so a player who joins a running battle
    // has the ground as it was at the start (player logs 2027-01-02: 10 tiles, cover only).
    // Cover is plain data on the tile: take the host's for exactly the tiles that differ.
    // Asked for now, not read from the fingerprint: that is some seconds old and only says
    // THAT there is cover, not how much.
    private static string _asked;
    private static float _askedAt;

    private static bool AskForCover(string hostText, string mineText)
    {
        if (!TryDecode(hostText, out int hw, out int hh, out var hb) || !TryDecode(mineText, out int w, out int h, out var mb)) return false;
        if (hw != w || hh != h) return false;
        int total = 0;
        var tiles = new List<string>();
        for (int x = 0; x < w; x++)
            for (int z = 0; z < h; z++)
            {
                int i = (x * h + z) * Stride;
                if (hb[i] == mb[i] && hb[i + 1] == mb[i + 1] && hb[i + 2] == mb[i + 2]) continue;
                total++;
                if (hb[i + 1] != mb[i + 1]) tiles.Add(x + "," + z);
            }
        if (tiles.Count == 0 || total * 50 >= w * h) return false;   // nothing to take, or another map
        _asked = hostText;
        _askedAt = UnityEngine.Time.realtimeSinceStartup;
        Plugin.Logger.LogInfo($"[TERRAIN] {total} tile(s) differ, {tiles.Count} in cover -- asked the host for its cover at {string.Join(" ", tiles)}");
        CoopNet.Send(new CoopMsg { T = "tcovreq", Data = string.Join(";", tiles) });
        return true;
    }

    // Host: x,z,own cover,half-cover sides,cover per direction -- one entry a tile.
    internal static void HostSendCover(int seat, string tiles)
    {
        if (CoopNet.Mode != CoopMode.Host || string.IsNullOrEmpty(tiles)) return;
        var map = TacticalManager.Get()?.GetMap();
        if (map == null) return;
        var sb = new System.Text.StringBuilder();
        foreach (var part in tiles.Split(';'))
        {
            var p = part.Split(',');
            if (p.Length != 2 || !int.TryParse(p[0], out int x) || !int.TryParse(p[1], out int z) || !TryTile(map, x, z, out var t)) continue;
            try
            {
                string half = "", cover = "";
                var hc = t.m_HasHalfCover;
                for (int i = 0; hc != null && i < hc.Length; i++) half += hc[i] ? '1' : '0';
                var c = t.Cover;
                for (int i = 0; c != null && i < c.Length; i++) cover += (char)('0' + (int)c[i]);
                if (sb.Length > 0) sb.Append(';');
                sb.Append(x).Append(',').Append(z).Append(',').Append((int)t.m_InherentCover).Append(',').Append(half).Append(',').Append(cover);
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[TERRAIN] Could not read the cover at ({x},{z}): {e.Message}"); }
        }
        CoopNet.SendTo(new CoopMsg { T = "tcov", Data = sb.ToString() }, seat);
        Plugin.Logger.LogInfo($"[TERRAIN] Sent player {seat + 1} the cover of {tiles.Split(';').Length} tile(s)");
    }

    internal static void TakeCover(string data)
    {
        if (CoopNet.Mode != CoopMode.Guest || _asked == null) return;
        string hostText = _asked;
        _asked = null;
        var tm = TacticalManager.Get();
        var map = tm?.GetMap();
        if (map == null) return;
        int done = 0;
        foreach (var part in (data ?? "").Split(';'))
        {
            var p = part.Split(',');
            if (p.Length != 5 || !int.TryParse(p[0], out int x) || !int.TryParse(p[1], out int z) || !int.TryParse(p[2], out int own) || !TryTile(map, x, z, out var t)) continue;
            try
            {
                int before = t.GetCoverMask();
                t.m_InherentCover = (CoverType)own;
                var hc = t.m_HasHalfCover;
                for (int i = 0; hc != null && i < hc.Length && i < p[3].Length; i++) hc[i] = p[3][i] == '1';
                var c = t.Cover;
                for (int i = 0; c != null && i < c.Length && i < p[4].Length; i++) c[i] = (CoverType)(p[4][i] - '0');
                Plugin.Logger.LogInfo($"[TERRAIN]   ({x},{z}): cover {before} -> {t.GetCoverMask()} (own {own})");
                done++;
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[TERRAIN] Could not set the cover at ({x},{z}): {e.Message}"); }
        }
        string mine = Build(tm);
        if (mine == hostText)
        {
            Mismatched = false;
            Plugin.Logger.LogInfo($"[TERRAIN] Took the host's cover on {done} tile(s): the maps MATCH now");
        }
        else if (mine != null && OnlyCoverDiffers(hostText, mine))
        {
            // The host's list is some seconds old by now: a vehicle that moved since gives
            // cover elsewhere. Its answer just now is the newer word.
            Mismatched = false;
            Plugin.Logger.LogInfo($"[TERRAIN] Took the host's cover on {done} tile(s)");
        }
        else if (mine != null) Report(hostText, mine);
    }

    private static bool OnlyCoverDiffers(string a, string b)
    {
        if (!TryDecode(a, out int w, out int h, out var x) || !TryDecode(b, out int w2, out int h2, out var y) || w != w2 || h != h2) return false;
        for (int i = 0; i < w * h * Stride; i++) if (i % Stride != 1 && x[i] != y[i]) return false;
        return true;
    }

    private static void Report(string hostText, string mineText)
    {
        Plugin.Logger.LogError("[TERRAIN] ================= MAPS DIFFER =================");

        if (!TryDecode(hostText, out int hw, out int hh, out var hb) ||
            !TryDecode(mineText, out int mw, out int mh, out var mb))
        {
            Plugin.Logger.LogError("[TERRAIN] A fingerprint could not be decoded -- treat the maps as different.");
            Announce();
            return;
        }

        if (hw != mw || hh != mh)
        {
            Plugin.Logger.LogError("[TERRAIN] MAP SIZE DIFFERS: host " + hw + "x" + hh + ", you " + mw + "x" + mh + ".");
            Plugin.Logger.LogError("[TERRAIN] These are not the same map at all.");
            Announce();
            return;
        }

        int surf = 0, cover = 0, los = 0, structure = 0, feature = 0, total = 0;
        var samples = new List<string>();

        for (int x = 0; x < mw; x++)
        {
            for (int z = 0; z < mh; z++)
            {
                int i = (x * mh + z) * Stride;
                bool dS = hb[i] != mb[i];
                bool dC = hb[i + 1] != mb[i + 1];
                int hf = hb[i + 2], mf = mb[i + 2];
                if (!dS && !dC && hf == mf) continue;

                total++;
                if (dS) surf++;
                if (dC) cover++;
                if (((hf ^ mf) & 1) != 0) los++;
                if (((hf ^ mf) & 2) != 0) structure++;
                if (((hf ^ mf) & 4) != 0) feature++;

                if (samples.Count < 12)
                {
                    var what = new List<string>();
                    if (dS) what.Add("surface " + hb[i] + "->" + mb[i]);
                    if (dC) what.Add("cover " + hb[i + 1] + "->" + mb[i + 1]);
                    if (((hf ^ mf) & 1) != 0) what.Add("line-of-sight");
                    if (((hf ^ mf) & 2) != 0) what.Add("structure");
                    if (((hf ^ mf) & 4) != 0) what.Add("environment feature");
                    samples.Add("(" + x + "," + z + "): " + string.Join(", ", what));
                }
            }
        }

        int all = mw * mh;
        Plugin.Logger.LogError("[TERRAIN] " + total + " of " + all + " tiles differ (" +
            (all > 0 ? (total * 100.0 / all).ToString("F1") : "0") + "%).");
        Plugin.Logger.LogError("[TERRAIN]   surface=" + surf + " cover=" + cover + " lineOfSight=" + los +
            " structures=" + structure + " features=" + feature);
        Plugin.Logger.LogError("[TERRAIN] Cover and line-of-sight decide hit chances and what each player can see,");
        Plugin.Logger.LogError("[TERRAIN] so the two of you will disagree about shots that should have connected.");
        foreach (var s in samples) Plugin.Logger.LogError("[TERRAIN]   " + s);
        if (total > samples.Count) Plugin.Logger.LogError("[TERRAIN]   ... first " + samples.Count + " shown");
        Announce(total * 50 < all);   // a few tiles (a rejoin, #102) is not another map
    }

    private static void Announce(bool small = false)
    {
        Plugin.Logger.LogError(small ? "[TERRAIN] Only a few tiles: the battle can go on, but cover may differ there." : "[TERRAIN] Abandon this mission and relaunch it.");
        Plugin.Logger.LogError("[TERRAIN] ===============================================");
        CoopNet.Status = "MAPS DIFFER between the two machines";
        if (small) CoopRunner.ShowVersionWarning("A FEW TILES OF THE MAP DIFFER between the two players -- cover there can disagree.");
        else CoopRunner.ShowCriticalWarning("YOU AND THE HOST ARE ON DIFFERENT MAPS -- rocks and cover are not in the same places. Leave this mission and start it again together.");
    }

    private static bool TryDecode(string text, out int w, out int h, out byte[] bytes)
    {
        w = h = 0; bytes = null;
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            int __h = text.IndexOf('#');
            if (__h >= 0) text = text.Substring(__h + 1);
            int a = text.IndexOf(','); if (a < 0) return false;
            int b = text.IndexOf(',', a + 1); if (b < 0) return false;
            if (!int.TryParse(text.Substring(0, a), out w)) return false;
            if (!int.TryParse(text.Substring(a + 1, b - a - 1), out h)) return false;
            bytes = Convert.FromBase64String(text.Substring(b + 1));
            return bytes.Length >= w * h * Stride;
        }
        catch { return false; }
    }
}
