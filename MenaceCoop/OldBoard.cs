using System.Collections.Generic;
using Il2CppMenace.Tactical;

namespace MenaceCoop;

// ORDERS FROM AN OLD BOARD (#116).
//
// A player whose link dropped comes back with the battle as it was when they left. The
// host reloads them, but until that begins they could still give an order: the host
// carried it out on the current battle, so a squad walked back to where it had been two
// rounds earlier and lost its action points.
//
// Decided by state, never by time. HOST: from the moment somebody joins or is reloaded
// during a battle until they report ready WITH the catch-up it sent them, nothing they do
// to the board counts. GUEST: a battle that went on without the link is not the host's any
// more; no orders there until the reload has replaced it.
internal static class OldBoard
{
    // ---- HOST ----
    private static readonly HashSet<int> _behind = new();
    private static readonly HashSet<int> _sent = new();     // the catch-up went out to them
    private static readonly HashSet<int> _told = new();

    internal static void Mark(int seat, string why)
    {
        if (seat <= 0 || CoopNet.Mode != CoopMode.Host || TacticalManager.Get() == null) return;
        _sent.Remove(seat);
        if (!_behind.Add(seat)) return;
        _told.Remove(seat);
        Plugin.Logger.LogInfo($"[RELOAD] No orders from {Peers.NameOf(seat)} until their battle is the host's again ({why})");
    }

    internal static void CatchUpSent(int seat) { if (_behind.Contains(seat)) _sent.Add(seat); }

    // "ready" said on the old board, while the reload that replaces it is under way: it
    // would end that reload. The guest says it again once it has caught up.
    internal static bool ReadyTooEarly(int seat)
        => _behind.Contains(seat) && !_sent.Contains(seat) && GuestReload.HostActive && !GuestReload.StillLoading(seat);

    internal static void OnReady(int seat)
    {
        if (!_sent.Contains(seat) || GuestReload.StillLoading(seat)) return;   // failed: still not our battle
        _sent.Remove(seat);
        if (_behind.Remove(seat)) Plugin.Logger.LogInfo($"[RELOAD] {Peers.NameOf(seat)} has the host's battle: orders count again");
    }

    // What a player's own actions send. Not "ready" and the reload protocol, and not
    // "aunlock", which can only let go of something.
    private static readonly HashSet<string> Acts = new()
    {
        "skill", "move", "moveskill", "land", "skip", "done", "ociexec", "ocitiles", "ociclick", "ociuse",
        "ehp", "edie", "earm", "sdie", "sdiereq", "efx", "esup", "estance", "efacing", "ap", "flee", "mstate",
        "unload", "alock", "passreq", "eseen",
    };

    // Of those, what a player orders. The rest their PC sends by itself (sight, hit points, the end of a move):
    // refused in silence, or everybody who returns is told about an order they never gave.
    private static readonly HashSet<string> Orders = new()
    {
        "skill", "move", "moveskill", "skip", "done", "ociexec", "ocitiles", "ociclick", "ociuse", "unload", "passreq",
    };

    // Host, before a message is passed on or applied.
    internal static bool Refuse(CoopMsg m)
    {
        if (_behind.Count == 0 || !_behind.Contains(m.From) || !Acts.Contains(m.T)) return false;
        if (NoGuard) return false;
        if (Orders.Contains(m.T) && _told.Add(m.From))
        {
            Plugin.Logger.LogWarning($"[RELOAD] Refused '{m.T}' from {Peers.NameOf(m.From)}: it comes from an old board (further ones are not logged)");
            CoopNet.SendTo(new CoopMsg { T = "notice", Data = "Your last order did not count: your battle was behind the host's. You can play once it has been reloaded." }, m.From);
        }
        return true;
    }

    // ---- GUEST ----
    private static bool _old;
    internal const string Text = "Connection was lost: your battle is behind the host's -- no orders until it is reloaded";

    // Guest in the session, on a battle that is not the host's.
    internal static bool Here => _old && !NoGuard && CoopNet.Mode == CoopMode.Guest && CoopNet.Connected && TacticalManager.Get() != null;

    // A fresh battle, or caught up with the host's.
    internal static void Fresh() { _old = false; _linkLost = false; }
    internal static void Failed() { _old = true; _linkLost = false; }

    // Back in the session, and the reload has not begun: the host may be busy resuming a
    // saved battle first. Its live orders are for a board this PC does not have; the
    // catch-up brings their result.
    private static bool _linkLost;
    internal static bool AwaitingReload => _linkLost && Here;

    internal static void Tick()
    {
        bool battle = TacticalManager.Get() != null;
        if (CoopNet.Mode == CoopMode.Host)
        {
            _old = false;
            if (!battle && _behind.Count > 0) { _behind.Clear(); _sent.Clear(); _told.Clear(); }
            return;
        }
        if (_behind.Count > 0) { _behind.Clear(); _sent.Clear(); _told.Clear(); }
        if (!battle) { _old = false; _linkLost = false; }
        else if (!CoopNet.Connected && !_old)
        {
            _old = true;
            _linkLost = true;
            if (CoopNet.Mode == CoopMode.Guest) Plugin.Logger.LogInfo("[RELOAD] The link is gone: this battle is no longer the host's");
        }
    }

#if COOP_DEVTOOLS
    // Scenario "noguard": as before the fix, to show what the test does without it.
    private static bool NoGuard => DebugSync.Has("noguard");

    // Scenario "oldorder" (with rejoin): each time the link is back, the guest orders its
    // first squad one tile on, once through the game's own call and once straight at the
    // host, as if this PC had not noticed. Neither may count.
    // The tile is noted while the link is gone: the reload may begin in the very frame the
    // link is back, and an order given after it would not be from the old board.
    private static bool _armed;
    private static int _ox = -1, _oz;
    internal static void DevTick(TacticalManager tm)
    {
        if (!DebugSync.Has("oldorder")) return;
        if (!CoopNet.Connected)
        {
            if (tm == null) return;
            _armed = true; _ox = -1;
            var a = FirstOwn(tm);
            var t = a?.GetTile();
            if (t != null) { _ox = t.GetX(); _oz = t.GetZ(); }
            return;
        }
        if (!_armed || CoopNet.Mode != CoopMode.Guest) return;
        _armed = false;
        // "rejoin2": two players return, only the last seat orders; the other must not hear of a refused order.
        if (DebugSync.Has("rejoin2") && Peers.LocalSeat != (Plugin.SelfTestPlayers?.Value ?? 2) - 1)
        {
            Plugin.Logger.LogWarning("[DEBUG] scenario oldorder: this player gives no order");
            return;
        }
        if (_ox < 0) { Plugin.Logger.LogWarning("[DEBUG] scenario oldorder: no squad of ours on the board, nothing ordered"); return; }
        if (tm != null && !GuestReload.GuestCatchingUp)
        {
            var a = FirstOwn(tm);
            var to = tm.GetMap()?.GetTile(_ox + 1, _oz);
            var act = MovementAction.Default;
            bool ok = false;
            try { ok = a != null && to != null && a.MoveTo(to, ref act, MovementFlags.None); } catch (System.Exception e) { Plugin.Logger.LogWarning("[DEBUG] scenario oldorder: MoveTo threw " + e.Message); }
            Plugin.Logger.LogWarning($"[DEBUG] scenario oldorder: order through the game, carried out here: {ok}, blocked: {Replication.ActionBlockedByLock()}");
        }
        CoopNet.Send(new CoopMsg { T = "move", AX = _ox, AY = _oz, TX = _ox + 1, TY = _oz });
        Plugin.Logger.LogWarning($"[DEBUG] scenario oldorder: order ({_ox},{_oz})->({_ox + 1},{_oz}) sent straight to the host, reload begun: {GuestReload.GuestCatchingUp}");
    }

    private static Actor FirstOwn(TacticalManager tm)
    {
        var list = tm.GetFaction(1)?.GetActors();
        for (int i = 0; list != null && i < list.Count; i++)
            if (list[i]?.GetTile() != null && Ownership.IsLocal(list[i])) return list[i];
        return null;
    }
#else
    private const bool NoGuard = false;
#endif
}
