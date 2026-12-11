using System;
using MelonLoader;

namespace MenaceCoop;

// SMALL LAUNCH ARGUMENTS FOR FOCUSED TESTS (user, 2026-12-09: "like DD and OGSR").
//
// One test = one short command line instead of a rewritten MelonPreferences.cfg:
//
//   Menace.exe -coop_host -coop_test rally -coop_rounds 4
//   Menace.exe -coop_guest 127.0.0.1 -coop_test rally
//
// tools\Run-Tests.ps1 is the battery that launches these and checks the logs.
//
//   -coop_host                  host a session
//   -coop_guest [address]       join one (default 127.0.0.1)
//   -coop_port N                network port
//   -coop_name X                player name
//   -coop_password X            session password
//   -coop_test a,b              harness scenario(s) (DebugSync / SpawnScenarios):
//                               turns on autoplay + synced debug; "none" = a clean run
//   -coop_rounds N              abandon the mission after N rounds (short tests)
//   -coop_players N             players the host waits for
//   -coop_lag ms[,jitter]       simulated slow link (dev builds)
//   -coop_loop                  chain into the next mission
//   -coop_fakever V             report game version V to the partner (dev builds; VersionGate test)
//
// DEV RIGS ONLY: ignored unless the _CoopModDev marker sits beside the game
// (SelfTest.OnDevRig), so a player's shortcut can never switch the harness on.
// Overrides live in memory for this run; the test runner kills the game, so
// nothing is written back to the cfg.
internal static class LaunchArgs
{
    internal static string Summary = "";

    internal static void Apply()
    {
        string[] args;
        try { args = Environment.GetCommandLineArgs(); } catch { return; }
        if (args == null || Array.FindIndex(args, a => a.StartsWith("-coop_", StringComparison.OrdinalIgnoreCase)) < 0) return;
        if (!SelfTest.OnDevRig)
        {
            Plugin.Logger.LogWarning("[ARGS] -coop_* test arguments ignored: not a dev rig (no _CoopModDev folder beside the game)");
            return;
        }

        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            string next = i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : null;
            switch (a)
            {
                case "-coop_host":
                    Plugin.ModeSetting.Value = "Host"; Note("host"); break;
                case "-coop_guest":
                    Plugin.ModeSetting.Value = "Guest";
                    Plugin.HostAddress.Value = next ?? "127.0.0.1";
                    if (next != null) i++;
                    Note("guest of " + Plugin.HostAddress.Value); break;
                case "-coop_port":
                    if (int.TryParse(next, out int port)) { Plugin.Port.Value = port; i++; Note("port " + port); } break;
                case "-coop_name":
                    if (next != null) { Plugin.PlayerName.Value = next; i++; Note("name " + next); } break;
                case "-coop_password":
                    if (next != null) { Plugin.SessionPassword.Value = next; i++; Note("password set"); } break;
                case "-coop_test":
                    string sc = (next ?? "none").ToLowerInvariant();
                    if (next != null) i++;
                    Plugin.SyncedDebug.Value = true;
                    Plugin.SyncedDebugScenario.Value = sc;
                    Plugin.SelfTestAutoPlay.Value = true;
                    Plugin.TraceDamage.Value = true;
                    Plugin.ProbeBugs.Value = true;
                    Note("test " + sc); break;
                case "-coop_rounds":
                    if (int.TryParse(next, out int r)) { Plugin.SelfTestMaxRounds.Value = r; i++; Note("rounds " + r); } break;
                case "-coop_players":
                    if (int.TryParse(next, out int p)) { Plugin.SelfTestPlayers.Value = p; i++; Note("players " + p); } break;
                case "-coop_loop":
                    Plugin.SelfTestLoopMissions.Value = true; Note("loop"); break;
                case "-coop_lag":
#if COOP_DEVTOOLS
                    if (next != null)
                    {
                        var parts = next.Split(',');
                        if (int.TryParse(parts[0], out int lat)) Plugin.SimLatencyMs.Value = lat;
                        if (parts.Length > 1 && int.TryParse(parts[1], out int jit)) Plugin.SimJitterMs.Value = jit;
                        i++; Note("lag " + next);
                    }
#else
                    Plugin.Logger.LogWarning("[ARGS] -coop_lag needs a dev build"); if (next != null) i++;
#endif
                    break;
                case "-coop_fakever":
#if COOP_DEVTOOLS
                    if (next != null) { Plugin.GameFingerprint = next; i++; Note("[DEVTOOLS] pretending to be game " + next); }
#else
                    Plugin.Logger.LogWarning("[ARGS] -coop_fakever needs a dev build"); if (next != null) i++;
#endif
                    break;
                default:
                    if (a.StartsWith("-coop_")) Plugin.Logger.LogWarning($"[ARGS] unknown argument {args[i]}");
                    break;
            }
        }
        if (Summary.Length > 0) Plugin.Logger.LogInfo($"[ARGS] launch arguments: {Summary}");
    }

    private static void Note(string s) => Summary = Summary.Length == 0 ? s : Summary + ", " + s;
}

// Every save a test run writes is named in its log, so Run-Tests.ps1 can remove
// exactly those files afterwards. The Saves folder is shared with the user and
// other chats' rigs; "newer than the backup" cannot tell whose a file is.
[HarmonyLib.HarmonyPatch]
internal static class TestSaveLogPatches
{
    [HarmonyLib.HarmonyPatch(typeof(Il2CppMenace.Strategy.SaveSystem), nameof(Il2CppMenace.Strategy.SaveSystem.Save))]
    [HarmonyLib.HarmonyPostfix]
    private static void AfterSave(string _filePath)
    {
        if (LaunchArgs.Summary.Length == 0) return;   // test runs only
        try
        {
            string name = System.IO.Path.GetFileName(_filePath ?? "");
            if (name.Length == 0)
            {
                // Autosaves pass no path; the game names the file. It is the newest one.
                var dir = new System.IO.DirectoryInfo(System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, "Saves"));
                System.IO.FileInfo newest = null;
                foreach (var f in dir.GetFiles("*.save")) if (newest == null || f.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = f;
                if (newest != null && (System.DateTime.UtcNow - newest.LastWriteTimeUtc).TotalSeconds < 10) name = newest.Name;
            }
            Plugin.Logger.LogInfo($"[SAVEFILE] wrote {name}");
        }
        catch { }
    }
}
