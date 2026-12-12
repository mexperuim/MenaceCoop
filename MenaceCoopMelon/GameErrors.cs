#if COOP_DEVTOOLS
using System;
using System.Collections.Generic;
using UnityEngine;

namespace MenaceCoop;

// The errors the game's own red ERROR LOG window shows. MelonLoader's log does not have
// them, and Player.log is shared by every rig on this PC (2026-12-12: that window was open
// through a whole loop run and no log of ours said why).
internal static class GameErrors
{
    private static readonly Dictionary<string, int> _seen = new();
    private static bool _on;

    internal static void Tick()
    {
        if (_on) return;
        _on = true;
        try
        {
            Application.add_logMessageReceived(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Application.LogCallback>(
                new Action<string, string, LogType>(OnLog)));
            Plugin.Logger.LogInfo("[GAMEERR] [DEVTOOLS] recording the game's own errors");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[GAMEERR] [DEVTOOLS] not recording: {e.Message}"); }
    }

    private static void OnLog(string text, string stack, LogType type)
    {
        try
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            string where = (stack ?? "").Replace("\r", "").Replace("\n", " < ");
            if (where.Length > 300) where = where.Substring(0, 300);
            string key = text + "|" + where;
            _seen.TryGetValue(key, out int n);
            _seen[key] = ++n;
            if (n == 1 || n == 10 || n == 100 || n == 1000) Plugin.Logger.LogWarning($"[GAMEERR] #{n} {type}: {text} | {where}");
        }
        catch { }
    }
}
#endif
