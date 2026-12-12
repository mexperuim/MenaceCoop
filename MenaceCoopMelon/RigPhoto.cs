#if COOP_DEVTOOLS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using Il2CppMenace.Tactical;
using Il2CppMenace.Tactical.Skills;
using Il2CppMenace.UI;
using UnityEngine;
using Object = UnityEngine.Object;
using Path = System.IO.Path;

namespace MenaceCoop;

// PHOTOS FOR THE MOD PAGE, the same moment on both screens. Dev builds on a dev rig only.
// -coop_photo on both rigs (Take-Photos.ps1). The host writes each order to a file in its own
// UserData, the guest reads it there (both rigs stand side by side on this PC), and both act at the
// moment named in the order. In a battle both games stand still for the picture: with the interface,
// then without. Camera and interface switch copied from MenaceMech's Lens.cs.
internal static class RigPhoto
{
    internal static bool On;                          // LaunchArgs
    internal static bool Hold;                        // UiAutopilot waits
    private static string _orders, _states, _out, _lastLine = "", _state = "";
    private static int _n;
    private static bool _busy, _prepDone, _prepRunning;
    private static float _nextFight, _nextRead, _pulledAt;
    private static Vector3 _eye, _look; private static float _fov; private static bool _camera;
    private static TacticalCamera _cam;

    private static void Say(string s) => Plugin.Logger.LogInfo("[PHOTO] [DEVTOOLS] " + s);
    private static bool Host => CoopNet.Mode == CoopMode.Host;

    private static void Paths()
    {
        if (_out != null) return;
        string rig = Path.GetDirectoryName(Application.dataPath), all = Path.GetDirectoryName(rig);
        _orders = Path.Combine(all, "MenaceM1", "UserData", "coop_photo_orders.txt");
        _states = Path.Combine(all, "MenaceM2", "UserData", "coop_photo_state.txt");
        string me = Path.GetFileName(rig);
        string o = Path.Combine(rig, "UserData", "coop_photos", SaveGuard.RunId ?? "norun");
        Directory.CreateDirectory(o);
        if (me == "MenaceM1") File.WriteAllText(_orders, "");
        if (me == "MenaceM2") File.WriteAllText(_states, "");
        _out = o;
    }

    internal static void Tick()
    {
        if (!On || !SelfTest.OnDevRig) return;
        Paths();
        if (CoopNet.Mode != CoopMode.Guest) return;
        float now = Time.realtimeSinceStartup;
        string s = UiAutopilot.TopScreen() + (TacticalManager.Get() != null ? " battle" : "");
        if (s != _state) { _state = s; try { File.WriteAllText(_states, s); } catch { } }
        if (now < _nextRead) return;
        _nextRead = now + 0.02f;
        try
        {
            string line;
            using (var f = new StreamReader(new FileStream(_orders, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) line = f.ReadToEnd();
            if (!line.EndsWith("\n") || line == _lastLine) return;
            _lastLine = line;
            Obey(line.Trim());
        }
        catch { }
    }

    // After the game's own camera code, so ours is the last word.
    internal static void LateTick()
    {
        if (!_camera) return;
        var c = _cam?.GetCamera(); if (c == null) return;
        c.transform.position = _eye; c.transform.rotation = Quaternion.LookRotation(_look - _eye); c.fieldOfView = _fov;
    }

    // ---- orders ------------------------------------------------------------

    private static string F(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);
    private static Vector3 V(string s) { var p = s.Split(','); float G(int i) => float.Parse(p[i], CultureInfo.InvariantCulture); return new Vector3(G(0), G(1), G(2)); }

    private static void Order(string kind, string name, Vector3 eye, Vector3 look, float fov, int ms)
    {
        string line = $"{++_n}|{kind}|{name}|{F(eye)}|{F(look)}|{fov.ToString(CultureInfo.InvariantCulture)}|{DateTime.UtcNow.AddMilliseconds(ms).Ticks}";
        File.WriteAllText(_orders, line + "\n");
        Obey(line);
    }
    private static void Order(string kind, string name = "") => Order(kind, name, Vector3.zero, Vector3.zero, 0f, 400);

    private static void Obey(string line)
    {
        var p = line.Split('|');
        MelonLoader.MelonCoroutines.Start(Do(int.Parse(p[0]), p[1], p[2], V(p[3]), V(p[4]), float.Parse(p[5], CultureInfo.InvariantCulture), long.Parse(p[6])));
    }

    private static IEnumerator Do(int n, string kind, string name, Vector3 eye, Vector3 look, float fov, long at)
    {
        if (kind == "battle")
        {
            if (_busy) yield break;
            _busy = true;
            _cam = TacticalManager.Get()?.GetCamera();
            if (_cam != null) { _cam.enabled = false; _eye = eye; _look = look; _fov = fov; _camera = true; Try(NoBlur); }
        }
        while (DateTime.UtcNow.Ticks < at) yield return null;
        if (kind == "panel") { Try(() => CoopRunner.PhotoPanel(name == "open")); yield break; }
        if (kind == "assign") { Try(CoopRunner.PhotoAssign); yield break; }
        if (kind == "nav") { Try(() => UiAutopilot.PhotoNav(name)); yield break; }
        if (kind == "screen") { yield return new WaitForEndOfFrame(); Try(() => Shoot($"{n:000}_{name}", 1)); yield break; }

        float t0 = Time.time;
        foreach (float dt in name.StartsWith("squads") ? new[] { 0.6f } : new[] { 0.35f, 0.6f, 0.85f, 1.15f, 1.5f, 2.0f })
        {
            float give = Time.realtimeSinceStartup + 10f;
            while (Time.time - t0 < dt && Time.realtimeSinceStartup < give) yield return null;
            Time.timeScale = 0f;
            Try(() => Tips(false));
            yield return null; yield return null;
            Try(() => Tips(false));
            yield return new WaitForEndOfFrame();
            Try(() => Shoot($"{n:000}_{name}_{dt * 100:000}_ui", 1));
            Try(() => Tips(true));
            Try(() => Hud(false));
            for (int i = 0; i < 5; i++) yield return null;
            yield return new WaitForEndOfFrame();
            Try(() => Shoot($"{n:000}_{name}_{dt * 100:000}_clean", 1));
            Try(() => Hud(true));
            Time.timeScale = 1f;
            yield return null;
        }
        _camera = false; if (_cam != null) _cam.enabled = true;
        _busy = false;
    }

    private static void Try(Action a) { try { a(); } catch (Exception e) { Plugin.Logger.LogWarning($"[PHOTO] [DEVTOOLS] {e.Message}"); } }

    private static void Shoot(string name, int size)
    {
        var tex = ScreenCapture.CaptureScreenshotAsTexture(size);
        try { File.WriteAllBytes(Path.Combine(_out, name + ".jpg"), ImageConversion.EncodeToJPG(tex, 96)); Say($"{name} {tex.width}x{tex.height}"); }
        finally { Object.Destroy(tex); }
    }

    // The box under the rig's idle mouse pointer.
    private static void Tips(bool on)
    {
        foreach (var doc in Object.FindObjectsByType<UnityEngine.UIElements.UIDocument>(FindObjectsSortMode.None))
            if (doc?.rootVisualElement != null) Tips(doc.rootVisualElement, on);
    }
    private static void Tips(UnityEngine.UIElements.VisualElement v, bool on)
    {
        if (v.GetIl2CppType().Name == "Tooltip") { v.style.opacity = on ? 1f : 0f; return; }
        for (int i = 0; i < v.hierarchy.childCount; i++) Tips(v.hierarchy[i], on);
    }

    // The game's depth of field is made for a camera far above and blurs everything near.
    private static void NoBlur()
    {
        foreach (var v in Object.FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
        {
            var parts = v?.profile?.components;
            for (int i = 0; i < (parts?.Count ?? 0); i++) if (parts[i] != null && parts[i].GetIl2CppType().Name == "DepthOfField") parts[i].active = false;
        }
    }

    // The best of 24 places round two subjects: both in free sight, no map edge in the picture,
    // preferably from where `from` points (behind the one who fires).
    private static Vector3 Eye(Vector3 a, Vector3 b, Vector3 mid, Vector3 from, float back, out int score)
    {
        var map = TacticalManager.Get().GetMap();
        bool In(Vector3 p) { try { return map.GetTileAtPos(p) != null; } catch { return false; } }
        Vector3 best = Above(mid + from * back, back * 0.5f); float top = -1e9f; score = 0;
        for (int i = 0; i < 24; i++)
        {
            Vector3 d = Quaternion.Euler(0f, i * 15f, 0f) * from, e = Above(mid + d * back, back * 0.5f), right = Vector3.Cross(Vector3.up, d);
            float s = Vector3.Dot(d, from) * 2f;
            if (In(e)) s += 2f;
            foreach (float f in new[] { 12f, 25f, 40f }) foreach (float w in new[] { -0.5f, 0f, 0.5f }) if (In(mid - d * f + right * f * w)) s += 0.7f;
            foreach (var t in new[] { a, b })
                foreach (float w in new[] { -1.5f, 0f, 1.5f }) if (!Physics.SphereCast(new Ray(e, t + Vector3.up * 1.6f + right * w - e), 0.35f, Vector3.Distance(e, t) - 2.5f)) s += 1f;
            if (s > top) { top = s; best = e; }
        }
        score = (int)(top * 10f);
        return best;
    }

    private static readonly List<UnityEngine.UIElements.VisualElement> _hidden = new();
    private static void Hud(bool on)
    {
        try { UITactical.SetUIVisibility(on); } catch { }          // also the aim and path lines on the ground
        if (on) { foreach (var v in _hidden) try { v.style.display = UnityEngine.UIElements.DisplayStyle.Flex; } catch { } _hidden.Clear(); return; }
        foreach (var doc in Object.FindObjectsByType<UnityEngine.UIElements.UIDocument>(FindObjectsSortMode.None))
        {
            var root = doc?.rootVisualElement;
            if (root == null || root.resolvedStyle.display == UnityEngine.UIElements.DisplayStyle.None) continue;
            root.style.display = UnityEngine.UIElements.DisplayStyle.None; _hidden.Add(root);
        }
    }

    // ---- the host's shot list ----------------------------------------------

    // MapLab: the save is loaded, nobody is hosting yet.
    internal static IEnumerator Offline()
    {
        Paths(); Hold = true;
        CoopRunner.PhotoPanel(true); yield return new WaitForSecondsRealtime(1.5f);
        yield return new WaitForEndOfFrame(); Try(() => Shoot("000_panel_offline", 1));
        CoopRunner.PhotoPanel(false);
    }

    // MapLab: hosting has just started.
    internal static IEnumerator Strategy()
    {
        float until = Time.realtimeSinceStartup + 300f;
        string s = "";
        while (Time.realtimeSinceStartup < until)
        {
            try { s = File.ReadAllText(_states); } catch { }
            if (CoopNet.ClientCount > 0 && s.Contains("UIScreen") && !s.StartsWith("Title") && !s.StartsWith("Empty") && !s.StartsWith("Splash") && !s.StartsWith("Load")) break;
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Say("guest is on " + s);
        yield return new WaitForSecondsRealtime(4f);
        Order("panel", "open"); yield return new WaitForSecondsRealtime(2f);
        Order("screen", "panel_connected"); yield return new WaitForSecondsRealtime(1.5f);
        Order("panel", "close"); yield return new WaitForSecondsRealtime(0.7f);
        foreach (var b in new[] { "BlackMarketButton", "ArmoryButton", "HiringButton", "MissionSelectButton" })
        {
            Order("nav", b); yield return new WaitForSecondsRealtime(5f);
            if (b != "MissionSelectButton") { Order("screen", b.Replace("Button", "").ToLowerInvariant()); yield return new WaitForSecondsRealtime(1.5f); }
        }
        Hold = false;
    }

    // UiAutopilot, when the mission could be started: true = wait, pictures first.
    internal static bool PrepHold()
    {
        if (!On || _prepDone) return false;
        if (!_prepRunning) { _prepRunning = true; MelonLoader.MelonCoroutines.Start(Prep()); }
        return true;
    }

    private static IEnumerator Prep()
    {
        yield return new WaitForSecondsRealtime(6f);
        Order("screen", "planning"); yield return new WaitForSecondsRealtime(1.5f);
        Order("panel", "open"); yield return new WaitForSecondsRealtime(2f);
        Order("screen", "planning_panel"); yield return new WaitForSecondsRealtime(1.5f);
        Order("assign"); yield return new WaitForSecondsRealtime(1f);
        Order("screen", "planning_assignment"); yield return new WaitForSecondsRealtime(1.5f);
        Order("panel", "close"); yield return new WaitForSecondsRealtime(1f);
        _prepDone = true;
    }

    // Both players' squads close together, from low: the HOST/GUEST tags. Then a pull every 45 s.
    internal static void SquadsTick()
    {
        if (!On || !Host || _busy) return;
        var tm = TacticalManager.Get();
        float now = Time.realtimeSinceStartup;
        if (tm == null || tm.GetRound() < 1 || !tm.IsPlayerTurn() || !Replication.BoardSettled()) { _pulledAt = Mathf.Max(_pulledAt, now - 35f); return; }
        if (now - _pulledAt < 45f) return;
        _pulledAt = now;
        Actor a = null, b = null; float best = 1e9f;
        var all = new List<Actor>();
        foreach (var f in SpawnScenarios.PhotoSquads(tm)) all.Add(f);
        foreach (var x in all) foreach (var y in all)
        {
            if (Ownership.OwnerOf(x) >= Ownership.OwnerOf(y)) continue;
            float d = Vector3.Distance(At(x), At(y)); if (d < best) { best = d; a = x; b = y; }
        }
        if (a == null) return;
        Vector3 pa = At(a), pb = At(b), mid = (pa + pb) / 2f, side = Vector3.Cross((pb - pa).normalized, Vector3.up);
        var eye = Eye(pa, pb, mid, side, Mathf.Clamp(best * 0.85f, 10f, 30f), out int score);
        Say($"squads {best:F0} apart, view {score}");
        Order("battle", "squads", eye, mid + Vector3.up, 42f, 120);
    }

    private static Vector3 At(Actor a) => a.GetLastTile().GetPos();
    private static Vector3 Above(Vector3 p, float up)
    {
        float g = p.y; try { g = Mathf.Max(g, TacticalManager.Get().GetMap().GetTileAtPos(p).GetPos().y); } catch { }
        return new Vector3(p.x, g + up, p.z);
    }

    // A player's squad attacks: over the shoulder, low, both games at once.
    [HarmonyPatch(typeof(Skill), nameof(Skill.Use))]
    internal static class Fight
    {
        [HarmonyPostfix]
        private static void After(Skill __instance, Tile _targetTile, UsageParameter _parameters, bool __result)
        {
            if (!On || !__result || _busy || !Host || Time.realtimeSinceStartup < _nextFight) return;
            try
            {
                if (((int)_parameters & (int)UsageParameter.Fake) != 0 || _targetTile == null || !__instance.IsAttack()) return;
                var who = __instance.GetActor();
                if (who == null || Ownership.OwnerOf(who) < 0 || !TacticalManager.Get().IsPlayerTurn()) return;
                Vector3 from = At(who), to = _targetTile.GetPos(), way = to - from; way.y = 0f;
                float far = way.magnitude; if (far < 3f) return;
                way /= far; Vector3 side = Vector3.Cross(Vector3.up, way) * (_n % 2 == 0 ? 1f : -1f);
                Vector3 mid = from + way * Mathf.Min(far * 0.45f, 9f);
                _nextFight = Time.realtimeSinceStartup + 9f;
                var eye = Eye(from, to, mid, (side * 0.7f - way).normalized, Mathf.Clamp(far * 0.5f + 8f, 11f, 18f), out int score);
                Say($"fight {far:F0} apart, view {score}");
                Order("battle", "fight" + Ownership.OwnerOf(who), eye, mid + Vector3.up * 0.8f, 42f, 60);
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[PHOTO] [DEVTOOLS] {e.Message}"); }
        }
    }
}
#endif
