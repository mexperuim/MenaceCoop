using System;
using System.IO;
using System.Text.RegularExpressions;
using Il2CppMenace.Strategy;
using MelonLoader;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(MenaceCoop.RigGuardMelon), "Co-op Rig Guard (DEV)", "1.0.0", "mexperuim")]
[assembly: MelonGame("Overhype Studios", "Menace")]
[assembly: MelonPriority(-10000)]   // before the co-op mod

namespace MenaceCoop;

// DEV ONLY. The release DLL has no save guard, so this melon brings the dev build's own one
// (SaveGuard.cs, compiled in) plus the mute, the cutscene skip and the game's error log.
public sealed class RigGuardMelon : MelonMod
{
    public override void OnInitializeMelon()
    {
        Plugin.Logger = new LogShim(LoggerInstance);
        if (!SelfTest.OnDevRig) { LoggerInstance.Error("[SAVEGUARD] [DEVTOOLS] FAILED: not a co-op rig (MenaceM1..M4)"); return; }
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-coop_run");
        if (i >= 0 && i + 1 < args.Length) SaveGuard.RunId = args[i + 1];
        SaveGuard.Install(HarmonyInstance);
        MenaceShared.PatchReport.Log(HarmonyInstance, typeof(RigGuardMelon).Assembly, s => LoggerInstance.Msg(s), s => LoggerInstance.Error(s));
    }

    public override void OnUpdate()
    {
        if (!SelfTest.OnDevRig) return;
        SaveGuard.Check(); GameErrors.Tick(); RigQuiet.Tick(); SoundCheck.Tick();
    }
}

// The few names the compiled-in files ask for.
internal static class Plugin { internal static LogShim Logger; }

internal static class SelfTest
{
    internal static readonly bool OnDevRig = Regex.IsMatch(Path.GetFileName(MelonEnvironment.GameRootDirectory.TrimEnd('\\', '/')), "^MenaceM[1-4]$");
}

internal static class SaveTransfer
{
    // Where the release build's own SaveTransfer writes: it asks the game the same question.
    internal static string PathFor(string name) => Path.Combine(SaveSystem.GetAndCreateSaveFileFolderPath(), name);
}

internal sealed class LogShim
{
    private readonly MelonLogger.Instance _log;
    internal LogShim(MelonLogger.Instance log) { _log = log; }
    internal void LogInfo(string s) => _log.Msg(s);
    internal void LogWarning(string s) => _log.Warning(s);
    internal void LogError(string s) => _log.Error(s);
}
