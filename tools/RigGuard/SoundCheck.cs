using System;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMenace.Tactical;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.UIElements;

namespace MenaceCoop;

// DEV ONLY (tools\Run-Sound.ps1). Presses the RELEASE DLL's own panel buttons:
//   -rig_saveprefs      save the settings as the installed co-op version makes them
//   -rig_soundpress N   in battle, from round N on: press "Sound when it is your turn" once
//   -rig_soundlook      open the panel with its Co-op button, scroll to the switch, take a picture
internal static class SoundCheck
{
    private const string Prefix = "Sound when it is your turn: ";
    private static readonly string[] Args = Environment.GetCommandLineArgs();
    private static readonly bool Save = Array.IndexOf(Args, "-rig_saveprefs") >= 0;
    private static readonly bool Look = Array.IndexOf(Args, "-rig_soundlook") >= 0;
    private static readonly int PressRound = Array.IndexOf(Args, "-rig_soundpress") is var i and >= 0 ? int.Parse(Args[i + 1]) : 0;
    private static int _step;
    private static float _at;
    private static bool _started, _done;

    internal static void Tick()
    {
        if (_done || !(Save || Look || PressRound > 0)) return;
        try
        {
            var panel = Field("_container"); var pill = Field("_collapsed");
            if (panel == null || pill == null) return;
            var sound = Find(panel, Prefix);
            if (!_started) { _started = true; _at = Time.realtimeSinceStartup + 5f; Plugin.Logger.LogInfo($"[SOUNDCHECK] at start: {(sound == null ? "no switch" : sound.text)}"); }
            if (Time.realtimeSinceStartup < _at) return;
            if (Save) { MelonPreferences.Save(); End("settings saved"); return; }
            if (sound == null) { End("FAILED: no switch in the panel"); return; }
            if (PressRound > 0)
            {
                var tm = TacticalManager.Get();
                if (tm == null || tm.GetRound() < PressRound) return;
                sound.clickable.clicked.Invoke();
                End($"pressed in round {tm.GetRound()}: {sound.text}");
                return;
            }
            if (_step == 0) { Find(pill, "Co-op").clickable.clicked.Invoke(); Next(1f); return; }
            var scroll = Runner().GetField("_panelScroll", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as ScrollView;
            if (_step == 1) { scroll?.ScrollTo(sound); Next(1f); return; }
            var tex = ScreenCapture.CaptureScreenshotAsTexture(1);
            File.WriteAllBytes(System.IO.Path.Combine(MelonEnvironment.UserDataDirectory, "soundcheck.jpg"), ImageConversion.EncodeToJPG(tex, 90));
            UnityEngine.Object.Destroy(tex);
            End($"panel open: {sound.text}, at {sound.worldBound.ToString()}");
        }
        catch (Exception e) { End("FAILED: " + e); }
    }

    private static void Next(float wait) { _step++; _at = Time.realtimeSinceStartup + wait; }
    private static void End(string s) { _done = true; Plugin.Logger.LogInfo("[SOUNDCHECK] done, " + s); }

    private static Type _runner;
    private static Type Runner()
    {
        if (_runner != null) return _runner;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            if (a.GetName().Name == "MenaceCoop") _runner = a.GetType("MenaceCoop.CoopRunner");
        return _runner;
    }
    private static VisualElement Field(string n) =>
        Runner()?.GetField(n, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as VisualElement;

    private static Button Find(VisualElement e, string prefix)
    {
        var b = e.TryCast<Button>();
        if (b != null && b.text != null && b.text.StartsWith(prefix)) return b;
        for (int i = 0; i < e.hierarchy.childCount; i++) { var r = Find(e.hierarchy[i], prefix); if (r != null) return r; }
        return null;
    }
}
