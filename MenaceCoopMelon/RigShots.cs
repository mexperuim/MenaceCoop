#if COOP_DEVTOOLS
using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace MenaceCoop;

// PICTURES FROM INSIDE THE GAME, and the frame rate. Dev builds on a dev rig only.
// Rigs stay behind other windows, so nothing is ever filmed off the screen.
// -coop_shots: one picture 2 s after the screen changes, 3 s into each round and 1 s
// after the version block appears, in UserData\coop_shots\<run>\. Also compares the
// ground of both machines every round.
internal static class RigShots
{
    internal static bool On;             // LaunchArgs
    private static string _screen = "", _why;
    private static int _round = -1, _frames;
    private static bool _block, _ground;
    private static float _at, _next, _fpsFrom;

    // A partner's attack as THIS screen shows it: the camera on its first tile, four pictures.
    internal static void Watch(Il2CppMenace.Tactical.Tile t, string why)
    {
        if (!SelfTest.OnDevRig) return;
        try { Il2CppMenace.Tactical.TacticalManager.Get()?.GetCamera()?.Focus(t); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[SHOT] [DEVTOOLS] camera: {e.Message}"); }
        MelonLoader.MelonCoroutines.Start(Series(why));
    }
    private static IEnumerator Series(string why)
    {
        foreach (float wait in new[] { 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f })
        {
            yield return new WaitForSecondsRealtime(wait);
            MelonLoader.MelonCoroutines.Start(Take(why));
        }
    }

    internal static void Tick()
    {
        if (!SelfTest.OnDevRig) return;
        float now = Time.realtimeSinceStartup;
        _frames++;
        if (now - _fpsFrom >= 15f)
        {
            if (_fpsFrom > 0f) Plugin.Logger.LogInfo($"[RIG] [DEVTOOLS] fps {_frames / (now - _fpsFrom):F0}");
            _fpsFrom = now; _frames = 0;
        }
        Vars(now);
        if (!On) return;
        if (_why != null && now >= _at) { string w = _why; _why = null; MelonLoader.MelonCoroutines.Start(Take(w)); }
        if (now < _next) return;
        _next = now + 0.25f;
        try
        {
            if (CoopRunner.BlockWarningUp != _block) { _block = !_block; if (_block) Plan("versionblock", now + 1f); return; }
            string s = UiAutopilot.TopScreen();
            if (s != _screen) { _screen = s; Plan(s, now + 2f); return; }
            var tm = Il2CppMenace.Tactical.TacticalManager.Get();
            int r = tm == null ? -1 : tm.GetRound();
            if (r != _round) { _round = r; _ground = r > 1; if (r > 0) Plan($"round{r}", now + 3f); }
            // Both machines' ground again each round, not only at the start: is what a
            // vehicle crushed gone on both? The guest logs [TERRAIN] MATCH or DIFFER.
            if (_ground && CoopNet.Mode == CoopMode.Host && tm.IsPlayerTurn() && Replication.BoardSettled())
            { _ground = false; TerrainCheck.Publish(tm); }
        }
        catch (Exception e) { On = false; Plugin.Logger.LogWarning($"[SHOT] [DEVTOOLS] stopped: {e.Message}"); }
    }

    // Every strategy value (Intelligence, supplies...) whenever one changes: the two
    // machines' last lines must be equal after a save was sent over.
    private static string _vars = "";
    private static float _varsNext;
    private static void Vars(float now)
    {
        if (now < _varsNext) return;
        _varsNext = now + 2f;
        string line = "";
        try
        {
            var st = Il2CppMenace.States.StrategyState.Get();
            if (st == null) return;
            foreach (Il2CppMenace.Strategy.StrategyVars v in Enum.GetValues(typeof(Il2CppMenace.Strategy.StrategyVars)))
                try { line += $" {v}={st.GetVarRaw(v)}"; } catch { }      // COUNT-like members have no value
        }
        catch { return; }
        if (line == _vars) return;
        _vars = line;
        Plugin.Logger.LogInfo($"[VARS] [DEVTOOLS]{line}");
    }

    private static void Plan(string why, float at) { _why = why == "" ? "noscreen" : why; _at = at; }

    private static IEnumerator Take(string why)
    {
        yield return new WaitForEndOfFrame();
        Texture2D tex = null;
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserData", "coop_shots", SaveGuard.RunId ?? "norun");
            Directory.CreateDirectory(dir);
            tex = ScreenCapture.CaptureScreenshotAsTexture();
            string file = Path.Combine(dir, $"{DateTime.Now:HHmmss}_{why}.jpg");
            File.WriteAllBytes(file, ImageConversion.EncodeToJPG(tex, 90));
            Plugin.Logger.LogInfo($"[SHOT] [DEVTOOLS] {file}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[SHOT] [DEVTOOLS] {why}: {e.Message}"); }
        finally { if (tex != null) UnityEngine.Object.Destroy(tex); }
    }
}
#endif
