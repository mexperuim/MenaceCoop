#if COOP_DEVTOOLS
using System;
using System.IO;
using HarmonyLib;
using Il2CppMenace.Achievements;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tools;

namespace MenaceCoop;

// A TEST RIG NEVER TOUCHES THE SAVES FOLDER EVERY MENACE ON THE PC SHARES.
// Always on for a dev build on a dev rig; no switch, nothing in a release build.
//
// SaveSystem.Save(type, path, name) writes <Saves>\temporary.save, copies it over
// <Saves>\latest.save and only then to `path`, and an autosave deletes older ones.
// So changing the path alone protects nothing (this file's first version did that).
// All of it asks GetAndCreateUserDataFolderPath("Saves"), so THAT is redirected, to
// <rig>\UserData\coop_rigsaves. Every rig has its own UserData, so a guest can only
// have the host's save if the transfer really delivered it.
// (0.8.1 game code as read by OVERLORD; approach from _Tools\TestSaveMaker\Guard.cs.)
//
// NOT GetAndCreateSaveFileFolderPath: rewriting that crashed PvP on 0.7.14. This one
// also rewrites a string result, so it counts as unproven until a run has shown it.
//
// settings.cfg is shared too, and with an empty Saves folder the title screen could
// store an empty "leaders you have unlocked" list in it: rigs do not write it.
//
// Achievements are the user's as well (every rig runs on their Steam account), and test
// battles are fought by the harness: rigs unlock none.
//
// Problem() asks the engine itself where it would save. Not inside the rig's folder =
// the game quits on its first frame, and the launchers close every rig that has not
// logged "[SAVEGUARD] ... OK run=<id>" (tools\RigPaths.ps1, Wait-SaveGuard).
internal static class SaveGuard
{
    internal static string Folder;           // the rig's save folder; null = not a guarded rig
    internal static string RunId = "none";   // -coop_run: ties the OK line to one start
    private static bool _checked;

    // Before every other patch.
    internal static void Install(HarmonyLib.Harmony harmony)
    {
        if (!SelfTest.OnDevRig) return;
        Folder = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "coop_rigsaves");
        try
        {
            Directory.CreateDirectory(Folder);
            harmony.Patch(AccessTools.Method(typeof(SaveSystem), nameof(SaveSystem.GetAndCreateUserDataFolderPath)),
                prefix: new HarmonyMethod(typeof(SaveGuard), nameof(SavesFolder)));
            harmony.Patch(AccessTools.Method(typeof(ConfigFile), nameof(ConfigFile.Save)),
                prefix: new HarmonyMethod(typeof(SaveGuard), nameof(NoSettings)));
            harmony.Patch(AccessTools.Method(typeof(AchievementManager), nameof(AchievementManager.Unlock)),
                prefix: new HarmonyMethod(typeof(SaveGuard), nameof(NoAchievement)));
        }
        catch (Exception e) { Plugin.Logger.LogError($"[SAVEGUARD] [DEVTOOLS] install failed: {e}"); }   // Check() then stops the game
    }

    // First frame, long before the title screen.
    internal static void Check()
    {
        if (_checked || !SelfTest.OnDevRig) return;
        _checked = true;
        string why;
        try { why = Problem(); } catch (Exception e) { why = e.Message; }
        if (why == null) { Plugin.Logger.LogInfo($"[SAVEGUARD] [DEVTOOLS] OK run={RunId}: the engine saves to {Folder}"); return; }
        Plugin.Logger.LogError($"[SAVEGUARD] [DEVTOOLS] FAILED: {why} -- closing the game before it can save");
        UnityEngine.Application.Quit();
    }

    private static string Problem()
    {
        if (Folder == null) return "it was never installed";
        if (!Installed(typeof(SaveSystem), nameof(SaveSystem.GetAndCreateUserDataFolderPath), nameof(SavesFolder))) return "the save folder is not redirected";
        if (!Installed(typeof(ConfigFile), nameof(ConfigFile.Save), nameof(NoSettings))) return "settings.cfg is not protected";
        if (!Installed(typeof(AchievementManager), nameof(AchievementManager.Unlock), nameof(NoAchievement))) return "Steam achievements are not blocked";
        // These call the redirected method natively, so they show what a save would do.
        foreach (string path in new[]
        {
            SaveSystem.GetSaveFilePath("temporary"), SaveSystem.GetLatestSaveFilePath(),
            SaveSystem.GetAndCreateSaveFileFolderPath() + "\\x", SaveTransfer.PathFor("x"),
        })
            if (!IsInside(path)) return $"the engine would save to '{path}'";
        return null;
    }

    private static bool Installed(Type type, string method, string patch)
    {
        var target = AccessTools.Method(type, method);
        var info = target == null ? null : HarmonyLib.Harmony.GetPatchInfo(target);
        if (info == null) return false;
        foreach (var p in info.Prefixes)
            if (p.PatchMethod?.DeclaringType == typeof(SaveGuard) && p.PatchMethod.Name == patch) return true;
        return false;
    }

    internal static bool IsInside(string path)
    {
        if (Folder == null || string.IsNullOrEmpty(path)) return false;
        return Path.GetFullPath(path).StartsWith(Path.GetFullPath(Folder).TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // Only "Saves": the game's log and settings folders stay its own.
    private static bool SavesFolder(string _subfolder, ref string __result)
    {
        if (!string.Equals(_subfolder, "Saves", StringComparison.OrdinalIgnoreCase)) return true;
        Directory.CreateDirectory(Folder);
        __result = Folder;
        return false;
    }

    private static bool NoSettings() => false;

    private static bool NoAchievement(Achievement _achievement, ref bool __result)
    {
        Plugin.Logger.LogInfo($"[SAVEGUARD] [DEVTOOLS] blocked achievement {_achievement}");
        __result = false;
        return false;
    }
}
#endif
