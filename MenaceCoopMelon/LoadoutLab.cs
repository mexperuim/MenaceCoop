#if COOP_DEVTOOLS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2CppMenace.Items;
using Il2CppMenace.Strategy;
using Il2CppMenace.UI;
using Il2CppMenace.UI.Strategy;
using UnityEngine;
using UnityEngine.UIElements;

namespace MenaceCoop;

// CAN TWO PLAYERS DUPLICATE AN ITEM? (player report 2026-12-13). Dev builds on a dev
// rig only: -coop_loadouts on both games of one PC. On the prep screen the guest uses
// the game's own click handlers on its squads: opens every equipment list, picks an
// item, then both players take the LAST free copy of one item at the same moment, then
// the guest strips a squad. Then the host is paid and buys (nobody owned it before, voucher,
// dossier, blueprint), as the game does it. After each step both log what is owned and who wears what:
// [LOADLAB] lines with the same step must be equal on both sides, and the totals may
// only grow by the game's default weapon and armour.
// The two games talk through a file in the temp folder; host and guest share a clock.
internal static class LoadoutLab
{
    internal static bool On;                 // LaunchArgs
    private static bool _started, _done;
    private static float _holdUntil;
    private static string FilePath => Path.Combine(Path.GetTempPath(), "coop_loadlab.txt");

    private static void Say(string s) => Plugin.Logger.LogInfo("[LOADLAB] [DEVTOOLS] " + s);

    // Host autopilot: do not launch the mission yet.
    internal static bool Hold()
    {
        if (!On || _done) return false;
        if (_holdUntil == 0f) _holdUntil = Time.realtimeSinceStartup + 360f;
        if (Time.realtimeSinceStartup < _holdUntil) return true;
        Say("FAILED: no end from the guest in 360 s"); _done = true;
        return false;
    }

    internal static void Tick()
    {
        if (!On || _started || !SelfTest.OnDevRig || !CoopNet.Connected) return;
        bool host = CoopNet.Mode == CoopMode.Host;
        if (host ? _holdUntil == 0f : !SessionSync.ViewerPrepActive) return;
        _started = true;
        MelonLoader.MelonCoroutines.Start(host ? Host() : Guest());
    }

    private static void Tell(string line)
    {
        using var f = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var w = new StreamWriter(f);
        w.WriteLine(line);
    }

    private static string[] Heard()
    {
        if (!File.Exists(FilePath)) return Array.Empty<string>();
        using var f = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(f);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
    }

    private static List<Item> Owned()
    {
        var result = new List<Item>();
        var list = new Il2CppSystem.Collections.Generic.List<BaseItem>();
        Il2CppMenace.States.StrategyState.Get().OwnedItems.GetInstances(list);
        for (int i = 0; i < list.Count; i++) { var it = list[i]?.TryCast<Item>(); if (it != null) result.Add(it); }
        return result;
    }

    private static BaseItemTemplate Kind(BaseItem i) => i?.m_Template;

    private static List<BaseItem> Market()
    {
        var result = new List<BaseItem>();
        var stacks = Il2CppMenace.States.StrategyState.Get().BlackMarket?.m_ItemStacks;
        for (int i = 0; stacks != null && i < stacks.Count; i++)
            for (int k = 0; stacks[i]?.m_Instances != null && k < stacks[i].m_Instances.Count; k++) result.Add(stacks[i].m_Instances[k]);
        return result;
    }

    private static List<T> All<T>() where T : Il2CppMenace.Tools.DataTemplate
    {
        Il2CppMenace.Tools.DataTemplateLoader.GetAll<T>();
        return Resources.FindObjectsOfTypeAll<T>().Where(t => t != null).OrderBy(t => t.name, StringComparer.Ordinal).ToList();
    }

    // What the host is paid or buys, through the same calls the game uses.
    private static readonly string[] Pays = { "newitem", "missionreward", "voucher", "dossier", "blueprint", "points", "buyitem", "buyvoucher" };

    private static void Pay(string kind)
    {
        var state = Il2CppMenace.States.StrategyState.Get(); var owned = state.OwnedItems;
        // Nobody owns it, nobody sells it: the guest can only know it from the game's data.
        BaseItemTemplate Fresh() => All<AccessoryTemplate>().First(t => owned.GetInstanceCount(t) == 0 && !state.BlackMarket.ContainsItem(t));
        // A dossier that still has somebody to unlock, a blueprint voucher that still has a blueprint.
        bool HasLeader(DossierItemTemplate d) => d.m_UnlockedLeaders != null && d.m_UnlockedLeaders.Any(l =>
        { if (l == null) return false; state.Roster.GetLeaderByTemplate(l, out var st); return st == UnitLeaderStatus.Unknown; });
        bool HasPlan(BlueprintVoucherTemplate b) => b.m_UnlockedBlueprints != null && b.m_UnlockedBlueprints.Any(x => x != null && owned.GetInstanceCount(x) == 0);
        BaseItemTemplate t = kind switch
        {
            "voucher" or "buyvoucher" => All<VoucherTemplate>().First(v => v.VoucherChange > 0),
            "dossier" => All<DossierItemTemplate>().First(HasLeader),
            "blueprint" => All<BlueprintVoucherTemplate>().First(HasPlan),
            "points" => null,
            "buyitem" => Market().Select(Kind).FirstOrDefault(x => x != null && owned.GetInstanceCount(x) == 0 && x.TryCast<ItemTemplate>() != null),
            _ => Fresh(),
        };
        if (kind == "points") { state.ChangeVar(StrategyVars.PromotionPoints, 7); Say("host: pay points +7"); return; }
        if (t == null) { Say($"host: pay {kind}: SKIPPED, the market has none"); return; }
        Say($"host: pay {kind}: {t.name}");
        if (kind.StartsWith("buy"))
        {
            if (kind == "buyvoucher" && !state.BlackMarket.ContainsItem(t)) state.BlackMarket.AddItem(t.CreateItem(BaseItemTemplate.CreateGuid()));
            var item = Market().First(i => Kind(i)?.name == t.name);
            state.BlackMarket.RemoveItem(item);          // BlackMarketUIScreen does these two
            owned.AddItem(t, false, true);
        }
        else if (kind == "missionreward")
            owned.AddItem((AddItemType)0, t, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BaseItemTemplate>(new[] { t }), null, 1f, false, true);
        else owned.AddItem(t, false, true);
    }

    // Owned things that are no equipment: blueprints, materials.
    private static IEnumerable<string> Others()
    {
        var list = new Il2CppSystem.Collections.Generic.List<BaseItem>();
        Il2CppMenace.States.StrategyState.Get().OwnedItems.GetInstances(list);
        var names = new List<string>();
        for (int i = 0; i < list.Count; i++) if (list[i] != null && list[i].TryCast<Item>() == null) names.Add(Kind(list[i])?.name ?? "?");
        return names.GroupBy(n => n).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}");
    }

    private static List<BaseUnitLeader> Units()
    {
        var result = new List<BaseUnitLeader>();
        var h = Il2CppMenace.States.StrategyState.Get().Roster.GetHiredLeaders().TryCast<Il2CppSystem.Collections.Generic.List<BaseUnitLeader>>();
        for (int i = 0; h != null && i < h.Count; i++) result.Add(h[i]);
        return result;
    }

    private static void Census(string step)
    {
        try
        {
            var all = Owned();
            Say($"stock {step}: total {all.Count} | " + string.Join(" ", all.GroupBy(i => i.GetID()).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key}={g.Count()}/{g.Count(i => i.GetContainer() == null)}")));
            var lines = new List<string>(); int n = 0;
            foreach (var u in Units())
            {
                var ids = new List<string>(); var items = u?.GetItems()?.GetAllItems();
                for (int i = 0; items != null && i < items.Count; i++) if (items[i] != null) ids.Add(items[i].GetID());
                ids.Sort(StringComparer.Ordinal);
                lines.Add($"{n++}:{string.Join(",", ids)}");
            }
            Say($"units {step}: " + string.Join(" ", lines));
            var state = Il2CppMenace.States.StrategyState.Get();
            var hire = new List<string>(); var h = state.Roster.m_HirableLeaders;
            for (int i = 0; h != null && i < h.Count; i++) if (h[i] != null) hire.Add(h[i].name);
            hire.Sort(StringComparer.Ordinal);
            Say($"state {step}: vars {string.Join(",", Enumerable.Range(0, (int)StrategyVars.Last + 1).Select(v => state.GetVarRaw((StrategyVars)v)))}"
                + $" | other {string.Join(",", Others())}"
                + $" | hire {string.Join(",", hire)} | market {string.Join(",", Market().Select(i => Kind(i)?.name ?? "?").OrderBy(x => x, StringComparer.Ordinal))}");
        }
        catch (Exception e) { Say($"FAILED: census {step}: {e.Message}"); }
    }

    private static IEnumerator Step(string step)
    {
        yield return new WaitForSeconds(3f);
        Tell("census|" + step);
        yield return new WaitForSeconds(0.5f);
        Census(step);
    }

    private static MissionPrepUIScreen Prep()
    {
        var open = UIManager.Get()?.m_OpenScreens;
        for (int i = 0; open != null && i < open.Count; i++) { var p = open[i]?.TryCast<MissionPrepUIScreen>(); if (p != null) return p; }
        return null;
    }

    private static List<EquipmentSlot> Slots(VisualElement root)
    {
        var result = new List<EquipmentSlot>();
        void Walk(VisualElement e)
        {
            if (e == null) return;
            var s = e.TryCast<EquipmentSlot>();
            if (s != null) { result.Add(s); return; }
            for (int i = 0; i < e.childCount; i++) Walk(e[i]);
        }
        Walk(root);
        return result;
    }

    private static UnitWindowEquipment Window() => Prep()?.m_UnitSelector?.GetUnitWindow()?.m_Equipment;
    private static List<EquipmentSlot> Worn() => Slots(Window()?.m_EquipmentSlotsContainer?.TryCast<VisualElement>());
    private static List<EquipmentSlot> Offered() => Slots(Window()?.m_EquipmentAlternativesContainer);

    private static bool Try(string what, Action a)
    {
        try { a(); return true; }
        catch (Exception e) { Say($"FAILED: {what}: {e.GetType().Name} {e.Message.Split('\n')[0]}"); return false; }
    }

    // Opens the list of worn slot n and returns the first offered free item that is not worn there.
    private static EquipmentSlot OpenAndChoose(int n, string id = null)
    {
        var worn = Worn();
        if (n >= worn.Count) return null;
        string now = worn[n].GetItem()?.GetID();
        if (!Try($"opening list {n}", () => Window().OnEquipmentSlotLeftClick(worn[n].Cast<InteractiveElement>()))) return null;
        foreach (var o in Offered())
        {
            var it = o.GetItem();
            if (it != null && it.GetContainer() == null && (id == null ? it.GetID() != now : it.GetID() == id)) return o;
        }
        return null;
    }

    private static IEnumerator Guest()
    {
        yield return new WaitForSeconds(12f);      // squads assigned, window built
        var mine = Units().Where(u => EquipmentSync.LocalOwns(u)).ToList();
        Say($"guest: {mine.Count} own unit(s)");
        if (mine.Count == 0) { Say("FAILED: no unit of our own"); Tell("done"); yield break; }
        yield return Step("start");

        foreach (var u in mine)
        {
            Try("selecting a unit", () => Prep().m_UnitSelector.SetSelectedUnit(u));
            yield return new WaitForSeconds(0.5f);
            int slots = Worn().Count, offered = 0;
            for (int i = 0; i < slots; i++)
            {
                OpenAndChoose(i); offered += Offered().Count;
                yield return new WaitForSeconds(0.3f);
            }
            Try("closing the list", () => Window().HideEquipmentAlternatives());
            Say($"guest: opened {slots} list(s), {offered} item(s) offered");
        }
        yield return Step("lists");

        bool picked = false; int wornCount = Worn().Count;
        for (int i = 0; i < wornCount && !picked; i++)
        {
            var o = OpenAndChoose(i);
            if (o == null) continue;
            Say($"guest: picks {o.GetItem().GetID()} for slot {i}");
            picked = Try("picking", () => Window().OnAlternativeEquipmentItemClickedAction(o.Cast<InteractiveElement>()));
        }
        if (!picked) Say("FAILED: nothing to pick");
        yield return Step("pick");

        for (int i = 0; i < wornCount; i++)
        {
            var o = OpenAndChoose(i);
            if (o == null) continue;
            string id = o.GetItem().GetID(); int slot = i;
            var at = DateTime.UtcNow.AddSeconds(6);
            Tell($"race|{id}|{at.Ticks}");
            while (DateTime.UtcNow < at.AddSeconds(-0.5)) yield return null;
            o = OpenAndChoose(slot, id);
            Say($"guest: race for {id}, offered {(o != null ? "yes" : "NO")}");
            while (DateTime.UtcNow < at) yield return null;
            if (o != null) Try("racing", () => Window().OnAlternativeEquipmentItemClickedAction(o.Cast<InteractiveElement>()));
            yield return Step("race-" + slot);
        }

        for (int i = 0; i < Worn().Count; i++)
        {
            int n = i;
            Try("unequipping", () => { var w = Worn()[n]; if (w.GetItem() != null) Window().OnEquipmentSlotRightClick(w.Cast<InteractiveElement>()); });
            yield return new WaitForSeconds(0.2f);
        }
        yield return Step("strip");
        foreach (var kind in Pays) { Tell("pay|" + kind); yield return Step("pay-" + kind); }
        Say("guest: DONE");
        Tell("done");
    }

    private static IEnumerator Host()
    {
        int read = 0;
        while (!_done)
        {
            var all = Heard();
            for (; read < all.Length; read++)
            {
                var p = all[read].Split('|');
                if (p[0] == "census") Census(p[1]);
                else if (p[0] == "done") { _done = true; Say("host: DONE"); }
                else if (p[0] == "pay") Try("pay " + p[1], () => Pay(p[1]));
                else if (p[0] == "race")
                {
                    var at = new DateTime(long.Parse(p[2]), DateTimeKind.Utc);
                    Try("leaving one free copy", () =>
                    {
                        foreach (var extra in Owned().Where(i => i.GetID() == p[1] && i.GetContainer() == null).Skip(1).ToList())
                            Il2CppMenace.States.StrategyState.Get().OwnedItems.RemoveItem(extra.Cast<BaseItem>());
                    });
                    while (DateTime.UtcNow < at) yield return null;
                    Try("racing", () =>
                    {
                        var item = Owned().FirstOrDefault(i => i.GetID() == p[1] && i.GetContainer() == null);
                        if (item == null) { Say($"host: race for {p[1]}: none free any more"); return; }
                        bool ok = false;
                        foreach (var u in Units())
                            if (!ok && !EquipmentOfGuest(u) && u.GetItems() != null) ok = u.GetItems().Equip(item, 0, ItemEquipFlags.None);
                        Say($"host: race for {p[1]}: {(ok ? "equipped" : "no unit of ours can wear it")}");
                    });
                }
            }
            yield return new WaitForSeconds(0.1f);
        }
    }

    private static bool EquipmentOfGuest(BaseUnitLeader u) => CoopRunner.PrepSeatOfLeader(u.Pointer) > 0;
}
#endif
