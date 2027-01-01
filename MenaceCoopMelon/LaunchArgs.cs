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
//   -coop_fakemodver V          report mod version V to the partner (dev builds; mod mismatch warning)
//   -coop_allowmodver N         turn AllowDifferentModVersions on: 0 = now, N = after N refusals (dev builds)
//   -coop_alone hosting|later|solo (solo = co-op stays off)   the host starts a battle by itself, hosting from the start or only
//                               once the battle is up (dev builds; MapLab.cs)
//   -coop_loadtest              load UserData\coop_test.save at the title (hand tests)
//   -coop_sound                 keep the rig's sound (dev builds mute it)
//   -coop_photo                 page photos, the same moment on both screens (dev builds; RigPhoto.cs)
//   -coop_shots                 pictures of every screen and round (dev builds; RigShots.cs)
//   -coop_steamself host|host2|guest|guest2   rigs connect over real Steam P2P on one account, no hands (dev builds).
//                               The host loads its campaign once the first guest is in; host2 lets the second guest
//                               into the lobby only after the first one has synced
//   -coop_oldsteam              the Steam handshake as 5.4.1 had it, to show a fault (dev builds)
//   -coop_uptime DAYS           pretend Windows has been up this much longer (dev builds; Steam handshake clock)
//   -coop_losehello             host: our pings and first hello never arrive (dev builds)
//   -coop_playerswitch          the harness opens the battle, then auto combat's own switch fights it (dev builds)
//   -coop_droplink SECONDS      host: lose the player's link once, without the player noticing (dev builds)
//   -coop_run ID                tag for this start, repeated in the [SAVEGUARD] OK line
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
                case "-coop_sound":
#if COOP_DEVTOOLS
                    RigQuiet.KeepSound = true; Note("[DEVTOOLS] sound on");
#endif
                    break;
                case "-coop_shots":
#if COOP_DEVTOOLS
                    RigShots.On = true; Note("[DEVTOOLS] pictures");
#endif
                    break;
                case "-coop_photo":
#if COOP_DEVTOOLS
                    RigPhoto.On = true; Note("[DEVTOOLS] page photos");
#endif
                    break;
                case "-coop_loadouts":      // LoadoutLab: both players change equipment
#if COOP_DEVTOOLS
                    LoadoutLab.On = true; Note("[DEVTOOLS] loadout lab");
#endif
                    break;
                case "-coop_maplab":
#if COOP_DEVTOOLS
                    MapLab.Lab = true; Note("[DEVTOOLS] map lab");
#endif
                    break;
                case "-coop_mapcheck":      // next: "move" = move one boulder on this side first
#if COOP_DEVTOOLS
                    MapCheck.On = true; MapCheck.MoveOne = next == "move"; Note("[DEVTOOLS] map check");
#endif
                    break;
                case "-coop_biome":
#if COOP_DEVTOOLS
                    MapLab.Biome = next;
#endif
                    break;
                case "-coop_prepfirst":
#if COOP_DEVTOOLS
                    Plugin.ModeSetting.Value = "Off"; MapLab.PrepFirst = true; Note("[DEVTOOLS] prep before hosting");
#endif
                    break;
                case "-coop_playerswitch":
#if COOP_DEVTOOLS
                    MapLab.PlayerSwitch = true; Note("[DEVTOOLS] the player's auto combat switch fights the battle");
#endif
                    break;
                case "-coop_alone":
#if COOP_DEVTOOLS
                    MapLab.Alone = next ?? "hosting"; if (next != null) i++;
                    if (MapLab.Alone is "later" or "solo") Plugin.ModeSetting.Value = "Off";
                    UiAutopilot.LoadPinnedAtTitle = true; Note("[DEVTOOLS] battle started alone, " + MapLab.Alone);
#endif
                    break;
                case "-coop_run":
#if COOP_DEVTOOLS
                    if (next != null) SaveGuard.RunId = next;
#endif
                    if (next != null) i++;
                    break;
                case "-coop_steamself":
#if COOP_DEVTOOLS
                    Plugin.ModeSetting.Value = "Off"; Plugin.SteamSelfTest.Value = true;
                    // Otherwise the rig's own settings walk the host into a battle.
                    Plugin.SelfTestAutoPlay.Value = false; Plugin.SelfTestLoopMissions.Value = false;
                    SteamLobby.AutoSelfTest = next ?? "host";
                    if (SteamLobby.AutoSelfTest == "guest2") CoopNet.DevGuest = 1;
                    Note("[DEVTOOLS] Steam self test, " + SteamLobby.AutoSelfTest);
#endif
                    if (next != null) i++;
                    break;
                case "-coop_uptime":
#if COOP_DEVTOOLS
                    if (double.TryParse(next, out double days)) { CoopNet.DevUptimeMs = (long)(days * 86400000.0); Note("[DEVTOOLS] uptime + " + next + " days"); }
#endif
                    if (next != null) i++;
                    break;
                case "-coop_droplink":
#if COOP_DEVTOOLS
                    if (float.TryParse(next, out float dropAt)) { SteamLobby.DropLinkAfter = dropAt; Note("[DEVTOOLS] link dropped after " + next + " s"); }
#endif
                    if (next != null) i++;
                    break;
                case "-coop_oldsteam":
#if COOP_DEVTOOLS
                    CoopNet.DevOld = true; Note("[DEVTOOLS] Steam handshake of 5.4.1");
#endif
                    break;
                case "-coop_losehello":
#if COOP_DEVTOOLS
                    CoopNet.DevLoseHello = true; Note("[DEVTOOLS] the host's pings and first hello are lost");
#endif
                    break;
                case "-coop_loadtest":
                    UiAutopilot.LoadPinnedAtTitle = true; Note("load the test save"); break;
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
                case "-coop_fakemodver":
#if COOP_DEVTOOLS
                    if (next != null) { Plugin.ReportedVersion = next; i++; Note("[DEVTOOLS] pretending to be mod " + next); }
#else
                    Plugin.Logger.LogWarning("[ARGS] -coop_fakemodver needs a dev build"); if (next != null) i++;
#endif
                    break;
                case "-coop_allowmodver":
#if COOP_DEVTOOLS
                    if (int.TryParse(next, out int refusals))
                    {
                        i++; Note("[DEVTOOLS] different mod versions allowed after " + refusals + " refusal(s)");
                        if (refusals > 0) VersionGate.AllowAfterRefusals = refusals; else Plugin.AllowDifferentModVersions.Value = true;
                    }
#else
                    Plugin.Logger.LogWarning("[ARGS] -coop_allowmodver needs a dev build"); if (next != null) i++;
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

