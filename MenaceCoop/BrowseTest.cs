#if COOP_DEVTOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Il2CppMenace.Items;
using Il2CppMenace.States;
using Il2CppMenace.Strategy;
using Il2CppMenace.UI;
using Il2CppMenace.UI.Strategy;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling
using UnityEngine;
using UnityEngine.UIElements;

namespace MenaceCoop;

// Scenario "browse". With the campaign loaded the host stays where it is. The first guest
// looks around: Squads, every unit, O.C.I., every ship slot, and in each of them, and in
// each dialog that opens, clicks EVERY element with both buttons, shown or not. Then it
// sends the host forged campaign messages. The campaign on the host, and the guest's copy,
// must read the same before and after. Last it looks around again and the host goes on into
// planning, which must end it.
internal static class BrowseTest
{
    private static bool Wanted => DebugSync.Has("browse") && CoopNet.Connected;
    private static bool _hostDone, _guestDone;
    private static string _before;

    // Host: UiAutopilot waits while this is set.
    internal static bool HoldHost => Wanted && CoopNet.Mode == CoopMode.Host && !_hostDone
        && StrategyState.Get() != null && Menace.Tactical.TacticalManager.Get() == null;

    private static void Say(string s) => Plugin.Logger.LogInfo("[BROWSETEST] " + s);

    // Host, from the guest: Prm 0 = about to start, 1 = done.
    internal static void Handle(CoopMsg m)
    {
        if (!Wanted || CoopNet.Mode != CoopMode.Host) return;
        if (m.Prm == 0) { _before = Campaign(); Say("host's campaign before: " + Short(_before)); return; }
        Compare("HOST", _before, Campaign());
        _hostDone = true;
    }

    private static string Short(string c) => $"{c.Split('\n').Length} lines, {c.Length} characters";

    private static void Compare(string who, string a, string b)
    {
        if (a == null) { Say($"{who}: FAIL, no state from before"); return; }
        if (a == b) { Say($"{who}: campaign UNCHANGED ({Short(b)})"); return; }
        var x = a.Split('\n'); var y = b.Split('\n');
        foreach (var l in x.Except(y).Take(10)) Say($"{who}: - {l}");
        foreach (var l in y.Except(x).Take(10)) Say($"{who}: + {l}");
        Say($"{who}: FAIL, campaign CHANGED");
    }

    // Everything a click in these screens could change. Not: what counts as "seen".
    private static string Campaign()
    {
        var sb = new StringBuilder();
        var st = StrategyState.Get();
        void Part(string name, Action a) { try { a(); } catch (Exception e) { sb.Append(name).Append(" unreadable: ").Append(e.GetType().Name).Append('\n'); Say($"FAIL, could not read {name}: {e.Message}"); } }
        Part("vars", () => { for (int i = 0; i < st.m_Vars.Length; i++) sb.Append($"var {(StrategyVars)i}={st.m_Vars[i]}\n"); });
        Part("items", () =>
        {
            var all = new Il2CppSystem.Collections.Generic.List<BaseItem>();
            st.OwnedItems.GetInstances(all);
            var lines = new List<string>();
            for (int i = 0; i < all.Count; i++) lines.Add($"item {all[i].GetBaseItemTemplate()?.name} {all[i].m_Guid}");
            lines.Sort(StringComparer.Ordinal);
            foreach (var l in lines) sb.Append(l).Append('\n');
        });
        Part("market", () =>
        {
            var all = new Il2CppSystem.Collections.Generic.List<BaseItem>();
            st.BlackMarket.GetInstances(all, false);
            for (int i = 0; i < all.Count; i++) sb.Append($"market {all[i]?.GetBaseItemTemplate()?.name}\n");
        });
        Part("leaders", () =>
        {
            var hired = st.Roster.m_HiredLeaders;
            for (int i = 0; i < hired.Count; i++)
            {
                var l = hired[i];
                var perks = new List<string>();
                for (int k = 0; k < l.m_Perks.Count; k++) perks.Add(l.m_Perks[k]?.name);
                var men = new List<string>();
                if (l.m_SquaddieIds != null) for (int k = 0; k < l.m_SquaddieIds.Count; k++) men.Add(l.m_SquaddieIds[k].ToString());
                var gear = new List<string>();
                var items = l.GetItems()?.GetAllItems();
                if (items != null) for (int k = 0; k < items.Count; k++) gear.Add(items[k] == null ? "-" : items[k].GetBaseItemTemplate()?.name + ":" + items[k].m_Guid);
                sb.Append($"leader {i} {l.GetTemplate()?.name} {l.GetHealthStatus()} perks[{string.Join(",", perks)}] men[{string.Join(",", men)}] gear[{string.Join(",", gear)}]\n");
            }
            sb.Append($"hirable {st.Roster.m_HirableLeaders.Count} dismissed {st.Roster.m_DismissedLeaders.Count}\n");
        });
        Part("squaddies", () => sb.Append($"squaddies {st.Squaddies.m_AliveSquaddies.Count} next {st.Squaddies.m_NextSquaddieId}\n"));
        Part("ship", () =>
        {
            var s = st.ShipUpgrades;
            for (int i = 0; i < s.m_EquippedUpgrades.Length; i++) sb.Append($"ship {i} {s.m_EquippedUpgrades[i]?.name} paid {s.m_SpentOciComponentsBySlot[i]}\n");
        });
        Part("operation", () =>
        {
            var op = st.Operations?.GetCurrentOperation();
            sb.Append($"operation {op?.GetTemplate()?.name} mission {op?.m_CurrentMissionIdx} played {op?.m_PlayedMissionIndices?.Count}\n");
        });
        return sb.ToString();
    }

    // ---- the guest ----------------------------------------------------------

    private static IEnumerator<bool> _run;
    private static float _next;
    private static int _clicked;

    internal static void Tick()
    {
        if (!Wanted || CoopNet.Mode != CoopMode.Guest || Peers.LocalSeat != 1 || _guestDone) return;
        if (Time.realtimeSinceStartup < _next) return;
        _next = Time.realtimeSinceStartup + 0.4f;
        if (_run == null)
        {
            if (GuestBrowse.Obstacle() != null || UIManager.Get()?.GetCurrentDialog() != null || !(Active()?.TryCast<StrategyUIScreen>() != null)) return;
            _run = Run().GetEnumerator();
            _next += 4f;     // let the screen finish building
            return;
        }
        try { if (!_run.MoveNext()) _guestDone = true; }
        catch (Exception e) { _guestDone = true; Say("FAIL, the test stopped: " + e); CoopNet.Send(new CoopMsg { T = "dbrowse", Prm = 1, To = Peers.HostSeat }); }
    }

    private static UIScreen Active() => UIManager.Get()?.GetActiveScreen();

    private static IEnumerable<bool> Run()
    {
        CoopNet.Send(new CoopMsg { T = "dbrowse", Prm = 0, To = Peers.HostSeat });
        string mine = Campaign();
        string home = GuestBrowse.NameOf(Active());
        Say($"start on {home}; my copy: {Short(mine)}");
        GuestBrowse.Toggle();
        if (!GuestBrowse.On) Say("FAIL, looking around did not start");
        foreach (var _ in Sweep("home " + home)) yield return true;

        Press(Nav(NavigationButtonType.Armory));
        for (int i = 0; i < 20 && Active()?.TryCast<ArmoryUIScreen>() == null; i++) yield return true;
        if (Active()?.TryCast<ArmoryUIScreen>() == null) Say("FAIL, Squads did not open");
        else
        {
            for (int i = 0; i < 5; i++) yield return true;
            int units = All(Active()).Count(e => e.TryCast<ArmoryUnitSelectSlot>() != null);
            Say($"Squads open, {units} units");
            if (units == 0) Say("FAIL, no unit to select");
            for (int u = 0; u < units; u++)
            {
                var slot = All(Active()).Where(e => e.TryCast<ArmoryUnitSelectSlot>() != null).ElementAtOrDefault(u);
                Press(slot);
                yield return true; yield return true;
                foreach (var _ in Sweep("unit " + u)) yield return true;
            }
        }

        Press(Nav(NavigationButtonType.OCI));
        for (int i = 0; i < 20 && Active()?.TryCast<ShipUpgradesUIScreen>() == null; i++) yield return true;
        if (Active()?.TryCast<ShipUpgradesUIScreen>() == null) Say("FAIL, O.C.I. did not open");
        else
        {
            for (int i = 0; i < 5; i++) yield return true;
            foreach (var _ in Sweep("O.C.I.")) yield return true;
            foreach (var _ in Slots()) yield return true;
        }

        Say($"{_clicked} elements clicked; let through: {string.Join(", ", GuestBrowse.Passed.Select(p => p.Key + " " + p.Value))}; refused {GuestBrowse.Refused}");
        foreach (var kind in new[] { "Squads", "O.C.I.", "unit", "tab", "perk tree", "statistics", "O.C.I. tree", "close" })
            if (!GuestBrowse.Passed.ContainsKey(kind)) Say($"FAIL, never got through: {kind}");

        GuestBrowse.Toggle();
        for (int i = 0; i < 5; i++) yield return true;
        string back = GuestBrowse.NameOf(Active()), want = StrategyMirror.HostOpenScreen ?? home;
        Say(back == want ? $"back on {back}" : $"FAIL, ended on {back}, expected {want}");

        Say("sending forged campaign messages");
        foreach (var t in new[] { "svar", "sitem", "slead", "sship", "perk", "iplace", "irem", "sqadd", "sqrem", "assign", "ireq", "dposreq" })
            CoopNet.Send(new CoopMsg { T = t, From = Peers.HostSeat, Prm = 0, MIdx = 0, Seed = 999, SkillId = "x", Data = t == "ireq" ? "remove|0|x" : "0:1:1" });
        for (int i = 0; i < 10; i++) yield return true;
        Compare("GUEST", mine, Campaign());

        GuestBrowse.Toggle();
        Press(Nav(NavigationButtonType.Armory));
        for (int i = 0; i < 5; i++) yield return true;
        Say($"looking around again on {GuestBrowse.NameOf(Active())}; the host goes on now");
        CoopNet.Send(new CoopMsg { T = "dbrowse", Prm = 1, To = Peers.HostSeat });
    }

    private static InteractiveElement Nav(NavigationButtonType t) => Active()?.TryCast<StrategyUIScreen>()?.GetNavigation()?.GetButton(t);

    // Every clickable of the screen, and of each dialog a click opens. The ways to another
    // screen or unit are left out: Run takes those itself.
    private static IEnumerable<bool> Sweep(string where)
    {
        var nav = new[] { Nav(NavigationButtonType.Armory), Nav(NavigationButtonType.OCI) };
        var seen = new HashSet<string>();
        int n = 0, dialogs = 0;
        string screen = GuestBrowse.NameOf(Active());
        foreach (var el in All(Active()))
        {
            if (el.TryCast<ArmoryUnitSelectSlot>() != null || nav.Any(b => b?.Pointer == el.Pointer)) continue;
            n++;
            Press(el, both: true);
            var d = UIManager.Get()?.GetCurrentDialog();
            if (d == null)
            {
                if (GuestBrowse.NameOf(Active()) != screen) { Say($"FAIL, '{el.name}' led from {screen} to {GuestBrowse.NameOf(Active())}"); yield break; }
                continue;
            }
            dialogs++;
            yield return true; yield return true;
            string kind = d.GetIl2CppType().Name;
            if (seen.Add(kind) || kind == nameof(ShipUpgradeTechTreeDialog))
            {
                var inside = Under(d);
                foreach (var e in inside)
                {
                    if (e.name == "CloseButton") continue;
                    Press(e, both: true);
                    if (UIManager.Get()?.GetCurrentDialog()?.Pointer != d.Pointer) { Say($"FAIL, '{e.name}' closed or covered {kind}"); break; }
                }
                Say($"{where}: {kind} open, {inside.Count} elements clicked");
            }
            Press(Under(d).FirstOrDefault(e => e.name == "CloseButton"));
            yield return true;
            if (UIManager.Get()?.GetCurrentDialog() != null) { Say($"FAIL, {kind} does not close (buttons: {string.Join(" ", Under(d).Select(e => e.name).Distinct())})"); UIManager.Get().CloseAllDialogs(); yield return true; }
        }
        Say($"{where}: {n} elements clicked, {dialogs} dialogs");
    }

    // Each ship slot by itself, read afresh from the screen: every one that is not locked
    // must open its own tree.
    private static IEnumerable<bool> Slots()
    {
        var opened = new List<string>();
        int n = Active()?.TryCast<ShipUpgradesUIScreen>()?.m_ShipSlots?.Count ?? 0;
        for (int i = 0; i < n; i++)
        {
            var slot = Active()?.TryCast<ShipUpgradesUIScreen>()?.m_ShipSlots?[i];
            if (slot == null) { Say($"FAIL, ship slot {i} is gone"); continue; }
            string name = slot.m_SlotTemplate?.name ?? "(no kind)";
            string locked = "?";
            try { locked = slot.m_ShipUpgradeSlot?.IsLocked().ToString() ?? "no inner slot"; } catch { }
            Press(slot.m_ShipUpgradeSlot);   // the outer frame has no click of its own
            for (int k = 0; k < 4; k++) yield return true;
            var tree = UIManager.Get()?.GetCurrentDialog()?.TryCast<ShipUpgradeTechTreeDialog>();
            string shown = tree == null ? "nothing" : $"tree of {tree.m_SlotTemplate?.name} slot {tree.m_SelectedSlotIndex}";
            Say($"ship slot {i} {name}: locked={locked}, shown={slot.enabledInHierarchy}, opened {shown}");
            if (tree == null) continue;
            opened.Add(name);
            Press(Under(tree).FirstOrDefault(e => e.name == "CloseButton"));
            for (int k = 0; k < 4; k++) yield return true;
        }
        Say($"{opened.Count} of {n} ship slots opened their tree");
        if (opened.Count < 2) Say("FAIL, fewer than two ship slots opened");
    }

    private static void Press(InteractiveElement el, bool both = false)
    {
        if (el == null) { Say("FAIL, a button is missing"); return; }
        _clicked++;
        try
        {
            if (both) el.OnClicked(MouseButton.RightMouse);
            if (UIManager.Get()?.GetCurrentDialog() == null || !both || GuestBrowse.ViewDialog() != null) el.OnClicked(MouseButton.LeftMouse);
        }
        catch (Exception e) { Say($"'{el.name}' threw {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
    }

    private static List<InteractiveElement> All(UIScreen s) => s == null ? new() : Under(s.GetRootElement());

    private static List<InteractiveElement> Under(VisualElement root)
    {
        var list = new List<InteractiveElement>();
        void Walk(VisualElement e, int depth)
        {
            if (e == null || depth > 60) return;
            var i = e.TryCast<InteractiveElement>();
            if (i != null) list.Add(i);
            for (int k = 0; k < e.childCount; k++) Walk(e.ElementAt(k), depth + 1);
        }
        Walk(root, 0);
        return list;
    }
}
#endif
