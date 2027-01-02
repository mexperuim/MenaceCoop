using System.Collections.Generic;

namespace MenaceCoop;

// WHAT THE HOST PASSES ON -- v5 Phase 2 (star topology).
//
// A client is linked to the host only, so anything another client must also see
// has to be forwarded. The rule is "forward everything a client sends, except
// what is addressed to the host alone": requests the host answers, handshakes,
// checks the host compares, file transfers. Forwarding keeps From = the original
// sender, so a receiver applies it exactly as it applied the partner's message
// before v5 -- a move is a move whoever made it.
//
// At two players there are no other clients and this sends nothing.
internal static class Relay
{
    private static readonly HashSet<string> HostOnly = new()
    {
        "hello", "seat", "players", "pname", "ping", "auth1", "auth2",
        "passreq",                                  // the host decides the turn
        "catchreq", "reqreload", "reloadfail", "reloadstate",   // guest reload protocol
        "reqsync", "reqhard", "hash", "hashrows", "hashok", "spdone",   // desync checks are host <-> each client
        "ready", "prepready", "synced", "trust",    // per-client readiness
        "syncfail", "entryfail",                    // per-client failure reports
        "tcovreq",                                  // a joiner asks for the cover of some tiles
        "roster", "terrain",                        // per-client manifest checks against the host's
        "dbgreq", "sdiereq", "ireq", "dposreq",                // asks the host to do something
        "fmeta", "fchunk", "fdone",                 // file transfers are point to point
    };

    // WHAT ONLY THE HOST MAY SAY. No client sends any of these, so one that arrives
    // from a client is a fault or a tampered game. The host neither obeys it nor
    // passes it on: a client trusts everything its link to the host delivers, so a
    // forwarded "loadreq" or "ctrl" would count as the host's own word.
    //
    // Checked where a message comes in from a link, not in Replication.Apply: the
    // host replays its own journal through Apply when it resumes a saved battle.
    // A new message that only the host sends belongs in this list.
    private static readonly HashSet<string> FromHostOnly = new()
    {
        "seat", "players", "notice",                                    // the session
        "fmeta", "fchunk", "fdone", "loadreq", "startmission",          // saves and mission entry
        "prepopen", "prepclose", "dpos", "dposrej", "dadd", "drem", "sqadd", "sqrem",
        "assign", "own", "olend", "oreturn", "iplace", "irem", "irej", "trust", "perk",
        "svar", "sitem", "slead", "sopen", "sclose", "scart", "sship",  // the campaign
        "convopen", "convnext", "convchoice", "convrole", "convend",
        "ctrl", "hphase", "hoststay", "aiadvance", "aidone", "seed",    // whose turn it is
        "statesync", "hardsync", "hash", "spause",                      // the board
        "reload", "reloadstop", "catchup", "rjhold", "rjdone",
        "obj", "objprog", "reinfs", "setfac", "mend", "mloot", "mstat", "dbg",
        "aioci", "ocitick", "ocisched", "ociupd",
        "tcov",                                                         // cover of the tiles a joiner asked for
        "hcrm", "featrm",                                               // cover that is gone
        "bleed",                                                        // a downed squad's rounds
        "adie", "leave",                                                // journal only, never sent alone
    };
    private static readonly HashSet<string> _refused = new();

    // Host, on every message from a client's link.
    internal static bool Refuse(CoopMsg m)
    {
        if (m.T == null) return true;
        if (!FromHostOnly.Contains(m.T) && !m.T.StartsWith("cu:", System.StringComparison.Ordinal)) return false;
        // Once per player and kind: a flood must not fill the log.
        if (_refused.Count < 200 && _refused.Add(m.From + ":" + m.T))
            Plugin.Logger.LogWarning($"[NET] Refused '{m.T}' from {Peers.NameOf(m.From)}: only the host may send that");
        return true;
    }

#if COOP_DEVTOOLS
    // Scenario "tamper": once in battle, the first guest sends messages only the host may
    // send, and claims to be the host. Nothing may come of it on any PC.
    private static bool _tampered;
    internal static void DevTamperTick()
    {
        if (_tampered || CoopNet.Mode != CoopMode.Guest || Peers.LocalSeat != 1 || !DebugSync.Has("tamper")) return;
        var tm = Il2CppMenace.Tactical.TacticalManager.Get();
        if (tm == null || tm.GetRound() < 2) return;
        _tampered = true;
        Plugin.Logger.LogWarning("[DEBUG] scenario tamper: sending forged host messages");
        foreach (var t in new[] { "loadreq", "startmission", "ctrl", "own", "olend", "spause", "statesync", "hardsync", "fmeta", "cu:begin", "mend", "reload" })
            CoopNet.Send(new CoopMsg { T = t, From = Peers.HostSeat, Prm = 2, Data = "", FName = "tamper.save", FSize = 10 });
    }
#endif

    private static int _forwarded;
    internal static int Forwarded => _forwarded;

    internal static void MaybeForward(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Host || m == null || m.T == null) return;
        if (m.From <= 0) return;                    // ours, or an unadmitted link
        if (m.To == Peers.HostSeat) return;         // addressed to us
        if (HostOnly.Contains(m.T)) return;
        if (CoopNet.ClientCount < 2 && m.To < 0) return;   // nobody else to tell
        CoopNet.Forward(m);
        _forwarded++;
    }
}
