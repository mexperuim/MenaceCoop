using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2CppMenace.Strategy;

namespace MenaceCoop;

// WHO COMMANDS WHICH SQUAD LEADER, REMEMBERED (player request 2027-01-02: "a little tedious to
// re-assign 9 SLs each time one is added"). The picks used to be a list by position, and the
// whole list went back to the even split whenever the number of squads changed or the host
// left the briefing. Now the host remembers the player per LEADER:
//   - a leader keeps their player when another leader is added, removed or swapped, and when
//     the briefing is closed and opened again;
//   - a leader nobody had goes to the player with the fewest squads;
//   - kept for the next session by player name, in the host's own UserData (never in a save).
// Host only: clients are told the result with "assign" and "own", as before.
internal static class SquadMemory
{
    private const string HostName = "@host";
    private static readonly Dictionary<string, int> _seat = new();      // leader -> seat, this run of the game
    private static readonly Dictionary<string, string> _name = new();   // leader -> player name, also in the file
    private static readonly HashSet<string> _known = new();             // players who have been in a briefing before
    private static bool _loaded;

    private static string FilePath => Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "MenaceCoop_Squads.txt");

    // A leader's template names them; two hired from one template are told apart by order.
    internal static string[] Ids(IEnumerable<BaseUnitLeader> leaders)
    {
        var ids = new List<string>();
        foreach (var l in leaders)
        {
            string id = null;
            try { id = l?.LeaderTemplate?.name; } catch { }
            if (string.IsNullOrEmpty(id)) id = "?";
            int same = ids.Count(x => x == id || x.StartsWith(id + "#", StringComparison.Ordinal));
            ids.Add(same == 0 ? id : $"{id}#{same + 1}");
        }
        return ids.ToArray();
    }

    private static string PlayerKey(int seat)
        => seat == Peers.HostSeat ? HostName : Peers.NameOf(seat).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    // The player this leader belongs to, or -1: nobody yet, or a player who is not here.
    private static int Find(string id, List<int> order)
    {
        if (_name.TryGetValue(id, out string n))
        {
            var hit = order.Where(s => PlayerKey(s) == n).ToList();
            if (hit.Count == 1) return hit[0];
        }
        return _seat.TryGetValue(id, out int seat) && order.Contains(seat) ? seat : -1;
    }

    internal static int[] SeatsFor(string[] ids)
    {
        if (DebugSync.LocalOn && DebugSync.Has("spectator")) return Ownership.DefaultSeats(ids.Length);
        Load();
        var order = Peers.SessionSeats();
        var seats = ids.Select(id => Find(id, order)).ToArray();
        int kept = seats.Count(s => s >= 0);
        int Squads(int seat) => seats.Count(s => s == seat);

        for (int i = 0; i < seats.Length; i++)
            if (seats[i] < 0) seats[i] = order.OrderBy(Squads).First();   // stable: ties go in seat order

        // A player who is new here gets a squad without a click, if there is one to spare.
        foreach (int seat in order)
        {
            if (_known.Contains(PlayerKey(seat)) || Squads(seat) > 0) continue;
            int from = order.OrderByDescending(Squads).First();
            if (Squads(from) < 2) continue;
            int slot = Array.LastIndexOf(seats, from);
            seats[slot] = seat;
            _name[ids[slot]] = PlayerKey(seat);
        }

        for (int i = 0; i < ids.Length; i++)
        {
            _seat[ids[i]] = seats[i];
            // A player who is away tonight keeps their name on the leader.
            if (!_name.ContainsKey(ids[i])) _name[ids[i]] = PlayerKey(seats[i]);
        }
        foreach (int seat in order) _known.Add(PlayerKey(seat));
        Save();
        Plugin.Logger.LogInfo($"[OWN] Squads for the briefing: {kept}/{ids.Length} leaders remembered; "
            + string.Join(" ", ids.Select((id, i) => $"{id}=P{seats[i] + 1}")));
        return seats;
    }

    // The host's own pick in the panel.
    internal static void Picked(string id, int seat)
    {
        _seat[id] = seat;
        _name[id] = PlayerKey(seat);
        Save();
    }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                var p = line.Split('\t');
                if (p.Length == 3 && p[0] == "squad") _name[p[1]] = p[2];
                else if (p.Length == 2 && p[0] == "player") _known.Add(p[1]);
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[OWN] Remembered squads not read: {e.Message}"); }
    }

    private static string _written;
    private static void Save()
    {
        try
        {
            string text = string.Join("\n", _name.Select(kv => $"squad\t{kv.Key}\t{kv.Value}").Concat(_known.Select(k => $"player\t{k}"))) + "\n";
            if (text == _written) return;
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, FilePath, true);
            _written = text;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[OWN] Remembered squads not written: {e.Message}"); }
    }

#if COOP_DEVTOOLS
    internal static void DevForget(string id) { _seat.Remove(id); _name.Remove(id); Save(); }
    internal static void DevRestart() { _seat.Clear(); _name.Clear(); _known.Clear(); _loaded = false; }
#endif
}
