using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HarmonyLib;
using Il2CppMenace.Strategy;

namespace MenaceCoop;

// PROOF OF WHICH SAVE FILES A TEST RIG WROTE.
//
// Every MENACE on a PC shares one Saves folder, so after a test run the cleanup
// (tools\Test-Saves.ps1) must never guess whose a file is. It used to: "an
// autosave newer than the backup is ours" also matched the saves of someone who
// played meanwhile. Now it touches only what these log lines prove:
//
//     [SAVEFILE] wrote <name> sha256=<hash of the finished file>
//     [SAVEFILE] deleted <name>
//
// The hash matters as much as the name: a file that no longer has it was written
// again by somebody else and is left alone.
//
// WHICH AUTOSAVE IS OURS: the game is given no path for one, so it is recognised
// by three things together: it did not exist when our Save call began, the time in
// its name (auto_yyyyMMdd_HHmmss) is the time of that call, and it is the only
// such file. Two candidates (another MENACE saved in the same moment) = no claim.
//
// This stands on its own: SaveRedirect.cs (an experiment, off by default) may keep
// saves out of the shared folder altogether, and the lines are logged either way.
//
// Dev rigs only (SelfTest.OnDevRig); a player's install logs and tracks nothing.
internal static class SaveFileLog
{
    private sealed class Watch
    {
        internal DateTime Start, End;
        internal string Path;                 // null until an autosave is recognised
        internal HashSet<string> Before;      // names in the folder before an autosave
        internal string LastHash;
        internal bool SaveLogged;
        internal float GiveUpAt;
    }

    private static readonly List<Watch> _watches = new();
    private static float _nextPoll;
    private const float GiveUpSeconds = 20f;
    private static readonly Regex AutoName = new(@"^auto_(\d{8}_\d{6})\.save$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static float Now => UnityEngine.Time.realtimeSinceStartup;

    // ---- the mod's own writes (finished when this is called) ----
    internal static void Wrote(string path)
    {
        if (!SelfTest.OnDevRig) return;
        try { if (TryHash(path, out var h)) Log(path, h); } catch { }
    }

    internal static void Deleted(string path)
    {
        // "deleted" makes the cleanup put a file back into the SHARED folder, so a
        // file of a redirected rig must not be named.
#if COOP_DEVTOOLS
        if (SaveRedirect.Folder != null && path != null && path.StartsWith(SaveRedirect.Folder, StringComparison.OrdinalIgnoreCase)) return;
#endif
        if (SelfTest.OnDevRig) Plugin.Logger.LogInfo($"[SAVEFILE] deleted {Path.GetFileName(path)}");
    }

    // ---- the game's own saves ----
    internal static object Begin(string filePath)
    {
        if (!SelfTest.OnDevRig) return null;
        try
        {
            var w = new Watch { Start = DateTime.Now };
            if (!string.IsNullOrEmpty(filePath) && !string.IsNullOrEmpty(Path.GetFileName(filePath))) w.Path = filePath;
            else
            {
                w.Before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(SaveTransfer.PathFor(""))) w.Before.Add(Path.GetFileName(f));
            }
            return w;
        }
        catch { return null; }
    }

    internal static void End(object watch)
    {
        if (watch is not Watch w) return;
        w.End = DateTime.Now;
        w.GiveUpAt = Now + GiveUpSeconds;
        _watches.Add(w);
    }

    // Saving runs on after the Save call returns, so the file is hashed once it is
    // closed and has read the same twice. From CoopRunner.Update.
    internal static void Tick()
    {
        if (_watches.Count == 0 || Now < _nextPoll) return;
        _nextPoll = Now + 0.25f;
        for (int i = _watches.Count - 1; i >= 0; i--)
        {
            bool done;
            try { done = Step(_watches[i]); } catch { done = false; }
            if (done || Now > _watches[i].GiveUpAt) _watches.RemoveAt(i);
        }
    }

    private static bool Step(Watch w)
    {
        if (w.Path == null)
        {
            var found = new List<string>();
            foreach (var f in Directory.GetFiles(SaveTransfer.PathFor(""), "auto_*.save"))
                if (!w.Before.Contains(Path.GetFileName(f)) && IsFrom(Path.GetFileName(f), w.Start, w.End)) found.Add(f);
            if (found.Count == 0) return false;
            if (found.Count > 1)
            {
                Plugin.Logger.LogWarning($"[SAVEFILE] unproven: {found.Count} new autosaves from the same moment ({string.Join(", ", found.ConvertAll(Path.GetFileName))}) -- claiming none");
                return true;
            }
            w.Path = found[0];
        }

        string file = w.SaveLogged ? Path.ChangeExtension(w.Path, ".jpg") : w.Path;
        if (!File.Exists(file) || File.GetLastWriteTime(file) < w.Start.AddSeconds(-2) || !TryHash(file, out var hash)) return false;
        if (hash != w.LastHash) { w.LastHash = hash; return false; }
        Log(file, hash);
        w.LastHash = null;
        if (w.SaveLogged) return true;
        w.SaveLogged = true;      // now its thumbnail
        return false;
    }

    // Is the time in this autosave's name the time of a Save call that ran from..to?
    internal static bool IsFrom(string name, DateTime from, DateTime to)
    {
        var m = AutoName.Match(name);
        return m.Success
            && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            && t >= from.AddSeconds(-2) && t <= to.AddSeconds(2);
    }

    // False while anyone still has the file open for writing.
    private static bool TryHash(string path, out string hash)
    {
        hash = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length == 0) return false;
            using var sha = SHA256.Create();
            hash = Convert.ToHexString(sha.ComputeHash(fs));
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void Log(string path, string hash)
        => Plugin.Logger.LogInfo($"[SAVEFILE] wrote {Path.GetFileName(path)} sha256={hash}");
}

[HarmonyPatch]
internal static class TestSaveLogPatches
{
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.Save))]
    [HarmonyPrefix]
    private static void BeforeSave(string _filePath, out object __state) => __state = SaveFileLog.Begin(_filePath);

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.Save))]
    [HarmonyPostfix]
    private static void AfterSave(object __state) => SaveFileLog.End(__state);
}

#if COOP_DEVTOOLS
// The game drops the oldest autosave to make room for a new one. On the shared
// folder that can be the user's, so say which: the cleanup puts it back.
[HarmonyPatch]
internal static class TestSaveDeletePatches
{
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.Delete))]
    [HarmonyPrefix]
    private static void BeforeDelete(string _saveStateFilePath, out string __state)
    {
        __state = null;
        try { if (SelfTest.OnDevRig && File.Exists(_saveStateFilePath)) __state = _saveStateFilePath; } catch { }
    }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.Delete))]
    [HarmonyPostfix]
    private static void AfterDelete(string __state)
    {
        try
        {
            if (__state == null || File.Exists(__state)) return;
            SaveFileLog.Deleted(__state);
            string jpg = Path.ChangeExtension(__state, ".jpg");
            if (!File.Exists(jpg)) SaveFileLog.Deleted(jpg);
        }
        catch { }
    }
}
#endif
