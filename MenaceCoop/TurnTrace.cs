using System;
using System.Collections.Generic;
using System.Text;
using Il2CppMenace.Tactical;
using UnityEngine;

namespace MenaceCoop;

// WHAT A TURN-ORDER REPORT NEEDS (BUGS #115). Read-only; one line per change.
//   [WHOSETURN] who this PC says is acting, and what the banner shows
//   [UNITS]     every squad with owner, tile, AP and turn-done, when the turn changes
//   [REFUSED]   an order this PC did not carry out, for which squad and why
// Laid side by side, the lines of all PCs show which one disagreed, and since when.
internal static class TurnTrace
{
    private static string _last;
    private static int _lastHolder = -1;
    private static bool _wasActive;
    private static float _next;

    internal static void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (now < _next) return;
        _next = now + 0.25f;
        var tm = CoopNet.Connected ? TacticalManager.Get() : null;
        if (tm == null) { _last = null; _wasActive = false; return; }

        bool active = TurnControl.Active;
        string s = $"round {tm.GetRound()}, faction {tm.GetActiveFactionID()}, control: Player {TurnControl.Holder + 1}, "
            + $"banner: {TurnControl.StatusText ?? "none"}"
            + (Replication.SyncPauseActive ? ", sync pause" : "") + (SessionSync.HostHoldFire ? ", hold fire" : "")
            + (GuestReload.LocalCatchingUp ? ", catching up" : "");
        if (s == _last) return;
        _last = s;
        Plugin.Logger.LogInfo($"[WHOSETURN] Player {Peers.LocalSeat + 1}'s PC: {s}");

        if (active && (!_wasActive || TurnControl.Holder != _lastHolder)) Units(tm);
        _wasActive = active;
        _lastHolder = TurnControl.Holder;
    }

    private static void Units(TacticalManager tm)
    {
        if (!Ownership.Active) return;
        var actors = tm.GetPlayerFaction()?.GetActors();
        if (actors == null) return;
        var sb = new StringBuilder("[UNITS]");
        for (int i = 0; i < actors.Count; i++)
        {
            var a = actors[i];
            if (a == null || !Ownership.IsKnownPlayerUnit(a)) continue;
            sb.Append(' ').Append(Describe(a)).Append(';');
        }
        Plugin.Logger.LogInfo(sb.ToString());
    }

    private static string Describe(Actor a)
    {
        string at = "nowhere";
        try { var t = a.GetLastTile(); if (t != null) { var p = t.GetTilePos(); at = $"({p.x},{p.y})"; } } catch { }
        return $"P{Ownership.OwnerOf(a) + 1} {DesyncDetector.TemplateNameOf(a)} {at} AP {a.GetActionPoints()}{(a.IsTurnDone() ? " DONE" : "")}";
    }

    private static readonly Dictionary<string, float> _told = new();

    // Called by the gates that refuse. The same refusal at most every 2 s.
    internal static void Refused(string what, Actor a, string why = null)
    {
        try
        {
            if (!CoopNet.Connected) return;
            if (a != null && Ownership.Active && !Ownership.IsKnownPlayerUnit(a)) return;   // the AI's
            why ??= CoopNet.Status;
            string key = $"{what}|{(a == null ? 0 : a.Pointer.ToInt64())}|{why}";
            float now = Time.realtimeSinceStartup;
            if (_told.TryGetValue(key, out float at) && now - at < 2f) return;
            if (_told.Count > 200) _told.Clear();
            _told[key] = now;
            Plugin.Logger.LogInfo($"[REFUSED] {what}{(a == null ? "" : " by " + Describe(a))}: {why} (control: Player {TurnControl.Holder + 1})");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[REFUSED] {what}: could not describe it ({e.Message})"); }
    }
}
