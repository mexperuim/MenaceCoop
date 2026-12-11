#if COOP_DEVTOOLS
using System;
using System.IO;
using HarmonyLib;
using Il2CppMenace.Strategy;

namespace MenaceCoop;

// EXPERIMENT, OFF BY DEFAULT: a test rig saves into its OWN UserData\coop_rigsaves
// instead of the Saves folder every MENACE on the PC shares (-coop_saveredirect).
//
// Only the path handed to SaveSystem.Save is changed, as AutoCombat's rig did on
// 0.8.0 (one save seen to land there, shared latest.save untouched). It does NOT
// touch GetAndCreateSaveFileFolderPath: rewriting that one crashed PvP on 0.7.14.
// SaveTransfer.PathFor follows the same folder, so the sync save, the battle
// autosave and what a guest receives still go through the code players run.
//
// The patch is applied by hand, and only when switched on: off, the game is not
// patched at all. [SAVEREDIRECT] lines are marked [DEVTOOLS]; release builds have
// none of this.
internal static class SaveRedirect
{
    internal static bool Requested;       // LaunchArgs, dev rigs only
    internal static string Folder;        // set only once the patch is really in place

    private static string RigFolder => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "coop_rigsaves");

    // After the normal patches, so it can run ahead of every other prefix on Save.
    internal static void Apply(HarmonyLib.Harmony harmony)
    {
        if (!Requested) return;
        try
        {
            Directory.CreateDirectory(RigFolder);
            var save = AccessTools.Method(typeof(SaveSystem), nameof(SaveSystem.Save));
            harmony.Patch(save, prefix: new HarmonyMethod(typeof(SaveRedirect), nameof(BeforeSave)) { priority = Priority.First });
            Folder = RigFolder;
            Plugin.Logger.LogWarning($"[SAVEREDIRECT] [DEVTOOLS] ON -> {Folder}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"[SAVEREDIRECT] [DEVTOOLS] FAILED, saves go to the shared folder: {e}"); }
    }

    private static void BeforeSave(SaveStateType _saveStateType, ref string _filePath)
    {
        if (Folder == null) return;
        try
        {
            string name = string.IsNullOrEmpty(_filePath) ? "" : Path.GetFileName(_filePath);
            // The game names these itself; keep its form, which SaveFileLog and
            // SessionSync's "newest save since launch" both work with.
            bool own = name.Length == 0;
            if (own) name = (_saveStateType == SaveStateType.Auto ? "auto" : _saveStateType.ToString().ToLowerInvariant()) + $"_{DateTime.Now:yyyyMMdd_HHmmss}.save";
            string to = Path.Combine(Folder, name);
            if (string.Equals(to, _filePath, StringComparison.OrdinalIgnoreCase)) return;
            _filePath = to;
            Plugin.Logger.LogInfo($"[SAVEREDIRECT] [DEVTOOLS] {_saveStateType} save {(own ? "(no path given) " : "")}-> {to}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"[SAVEREDIRECT] [DEVTOOLS] this save was NOT redirected: {e.Message}"); }
    }
}
#endif
