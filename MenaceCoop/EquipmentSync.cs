using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppMenace.Items;
using Il2CppMenace.States;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tactical;
using Il2CppMenace.UI;
using Il2CppMenace.UI.Strategy;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling

namespace MenaceCoop;

// EXPERIMENTAL best-effort equipment mirroring for the planning phase. This is
// DISPLAY-ONLY and cannot affect battle correctness: the battle always loads
// from the host's autosave, which carries the authoritative loadouts. So even
// a partial/imperfect mirror here is safe -- worst case the guest's planning
// view is slightly off, exactly the pre-v1.1 behaviour.
//
// Approach: replicate ItemContainer.Place/Remove on UNIT containers. Units are
// identified by hired-roster index (stable across machines from the same save)
// and items by GUID (Item.GetID / OwnedItems.GetItemByGuid).
internal static class EquipmentSync
{
    internal static bool ApplyingRemote;

    // THE EQUIPMENT LIST TRIES ITEMS ON. To tell whether a pick fits the mission's
    // supplies, the game adds a throwaway copy of every listed item to the owned
    // items, equips it, adds up the cost, puts the old item back and removes the
    // copy -- all inside CreateEquipmentAlternativeSlot. Nothing has changed when
    // it returns, so nothing of it is blocked, relayed or recorded. (Until this
    // was known the client's add passed and its remove was blocked: the copies
    // stayed, could be picked, and the host then created a real one.)
    internal static int Probing;

    // The two items the game itself makes more of when none is free: the basic
    // infantry weapon and armour (OwnedItems.GetUnusedDefaultItemInstance).
    internal static bool IsDefaultItem(BaseItemTemplate t)
    {
        if (t == null) return false;
        try
        {
            var cfg = StrategyConfig.GetDefault();
            return cfg != null && (t.name == cfg.DefaultInfantryArmor?.name || t.name == cfg.DefaultInfantryWeapon?.name);
        }
        catch { return false; }
    }

    // Client: may this machine add the item itself?
    internal static bool MayAddLocally(BaseItemTemplate t) => Probing > 0 || (InOwnLoadoutClick && IsDefaultItem(t));

    // Mission prep OR the strategy Squads tab (ArmoryUIScreen). Prep-only missed
    // every loadout change made from Squads (user 2026-10-02: host's CMG50 never
    // reached the guest). Not during a save load: the load's own Equip calls are
    // not edits, and the guest gets the same save anyway.
    private static bool ActiveHost =>
        CoopNet.Mode == CoopMode.Host && CoopNet.Connected && !ApplyingRemote && Probing == 0
        && !SessionSync.RemoteLoadInProgress
        && (SessionSync.HostPrepActive || StrategyMirror.HostInArmory());

    private static Il2CppSystem.Collections.Generic.List<BaseUnitLeader> Hired()
        => StrategyState.Get()?.Roster?.GetHiredLeaders()
            ?.TryCast<Il2CppSystem.Collections.Generic.List<BaseUnitLeader>>();

    // Match a container to the hired-roster index of the unit that owns it.
    private static int ContainerUnitIndex(ItemContainer container)
    {
        var hired = Hired();
        if (hired == null || container == null) return -1;
        for (int i = 0; i < hired.Count; i++)
        {
            var c = hired[i]?.GetItems();
            if (c != null && c.Pointer == container.Pointer) return i;
        }
        return -1;
    }

    internal static bool IsHiredUnits(ItemContainer container) => ContainerUnitIndex(container) >= 0;

    internal static void OnHostPlace(ItemContainer container, Item item, int index)
    {
        if (!ActiveHost || item == null) return;
        int idx = ContainerUnitIndex(container);
        if (idx < 0) return; // non-unit (stash) container: handled implicitly on apply
        try
        {
            CoopNet.Send(new CoopMsg { T = "iplace", MIdx = idx, Prm = index, SkillId = item.GetID(), Name = _applyingFor > 0 ? _applyingFor.ToString() : null });
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] place broadcast failed: {e.Message}"); }
    }

    internal static void OnHostRemove(ItemContainer container, Item item)
    {
        if (!ActiveHost || item == null) return;
        int idx = ContainerUnitIndex(container);
        if (idx < 0) return;
        try
        {
            CoopNet.Send(new CoopMsg { T = "irem", MIdx = idx, SkillId = item.GetID(), Name = _applyingFor > 0 ? _applyingFor.ToString() : null });
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] remove broadcast failed: {e.Message}"); }
    }

    // Find an item by GUID anywhere the guest can reach it: unit containers
    // first, then the shared owned-items pool.
    // Find an item to equip on the guest, matching the host's item by its
    // (template) ID. Items are fungible by template, so we prefer an UNUSED
    // instance from the owned-items pool (stash) rather than stealing one that
    // is already equipped on another unit. Item.GetID() is a template id, not a
    // per-instance GUID, so GetItemByGuid does NOT work -- enumerate the pool.
    private static Item FindItem(string id)
    {
        var hired = Hired();
        try
        {
            var owned = StrategyState.Get()?.OwnedItems;
            if (owned != null)
            {
                var list = new Il2CppSystem.Collections.Generic.List<BaseItem>();
                owned.GetInstances(list);
                Item anyMatch = null;
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i]?.TryCast<Item>();
                    if (item == null || item.GetID() != id) continue;
                    if (anyMatch == null) anyMatch = item;
                    if (item.GetContainer() == null) return item; // prefer unused
                }
                if (anyMatch != null) return anyMatch;
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] pool search failed: {e.Message}"); }

        // fallback: item already in a unit container (matches by id)
        if (hired != null)
            for (int i = 0; i < hired.Count; i++)
            {
                var it = hired[i]?.GetItems()?.GetItemByID(id);
                if (it != null) return it;
            }
        return null;
    }

    internal static void HandlePlace(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        if (m.Name != null && m.Name == Peers.LocalSeat.ToString()) return;   // our own change, already applied here
        try
        {
            var hired = Hired();
            if (hired == null || m.MIdx < 0 || m.MIdx >= hired.Count) return;
            var container = hired[m.MIdx]?.GetItems();
            var item = FindItem(m.SkillId);
            if (container == null || item == null) return;
            if (container.HasItem(item)) return; // already there

            ApplyingRemote = true;
            try
            {
                // detach from its current container so the visual is consistent
                for (int i = 0; i < hired.Count; i++)
                {
                    var c = hired[i]?.GetItems();
                    if (c != null && c.HasItem(item)) { c.Remove(item, ItemEquipFlags.None); break; }
                }
                container.Equip(item, m.Prm, ItemEquipFlags.None);
            }
            finally { ApplyingRemote = false; }
            RefreshPrepUnitWindow();
            Plugin.Logger.LogInfo($"[EQUIP] Mirrored place: item {m.SkillId} -> unit {m.MIdx} slot {m.Prm}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] place apply failed: {e.Message}"); }
    }

    internal static void HandleRemove(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        if (m.Name != null && m.Name == Peers.LocalSeat.ToString()) return;   // our own change, already applied here
        try
        {
            var hired = Hired();
            if (hired == null || m.MIdx < 0 || m.MIdx >= hired.Count) return;
            var container = hired[m.MIdx]?.GetItems();
            var item = container?.GetItemByID(m.SkillId);
            if (container == null || item == null) return;
            ApplyingRemote = true;
            try { container.Remove(item, ItemEquipFlags.None); }
            finally { ApplyingRemote = false; }
            RefreshPrepUnitWindow();
            Plugin.Logger.LogInfo($"[EQUIP] Mirrored remove: item {m.SkillId} from unit {m.MIdx}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] remove apply failed: {e.Message}"); }
    }

    // ---- PLAYERS EDIT THEIR OWN SQUADS' LOADOUTS (user 2026-10-02) ----------
    // A squad assigned to you in the prep panel's picker is yours to equip.
    // The client never changes its own copy: the edit goes to the host as a
    // REQUEST ("ireq"), the host checks the seat still owns that unit and the
    // item is free, applies it with the normal container call, and the
    // existing iplace/irem mirror shows the result to everyone -- the asker
    // included. Reassign the squad and the old owner's requests are refused.

    [ThreadStatic] internal static int InClick;
    internal static bool InOwnLoadoutClick => InClick > 0 && ClientInPrep;

    private static bool ClientInPrep =>
        CoopNet.Mode == CoopMode.Guest && CoopNet.Connected && !ApplyingRemote
        && SessionSync.ViewerPrepActive && !SessionSync.RemoteLoadInProgress
        && Menace.Tactical.TacticalManager.Get() == null;

    internal static bool LocalOwns(BaseUnitLeader leader)
        => leader != null && SessionSync.ViewerPrepActive
           && CoopRunner.PrepSeatOfLeader(leader.Pointer) == Peers.LocalSeat;

    // THE CLICK SHIELD'S ONE EXCEPTION (user hand test 2026-10-02: "user can't
    // click on the characters to be able to change their equipment"). Every
    // client click in the strategy layer is refused (StrategyMirror); during
    // prep these pass, for the player's OWN units only: selecting the unit's
    // portrait, and the equipment slots / alternatives list / unequip buttons of
    // the unit window. Deploy toggle, squaddie +/- and perks stay the host's.
    internal static bool OwnLoadoutClick(Menace.UI.InteractiveElement el)
    {
        if (el == null || CoopNet.Mode != CoopMode.Guest || !SessionSync.ViewerPrepActive) return false;
        try
        {
            for (UnityEngine.UIElements.VisualElement e = el; e != null; e = e.parent)
            {
                var marker = e.TryCast<MissionPrepDeployedEntity>();   // own unit on the prep map (DeploySync)
                if (marker != null) return DeploySync.LocalOwns(marker.GetEntity());
                var slot = e.TryCast<MissionPrepUnitSelectSlot>();
                if (slot != null) return LocalOwns(slot.TryCast<BaseUnitSelectSlot>()?.GetLeader());
            }
            var open = UIManager.Get()?.m_OpenScreens;
            for (int i = 0; open != null && i < open.Count; i++)
            {
                var ps = open[i]?.TryCast<MissionPrepUIScreen>();
                if (ps == null) continue;
                var eq = ps.m_UnitSelector?.GetUnitWindow()?.m_Equipment;
                if (eq == null || !LocalOwns(eq.m_Leader)) return false;
                return Inside(el, eq.m_EquipmentSlotsContainer?.TryCast<UnityEngine.UIElements.VisualElement>())
                    || Inside(el, eq.m_EquipmentAlternativesContainer)
                    || Inside(el, eq.m_UnequipButton?.TryCast<UnityEngine.UIElements.VisualElement>())
                    || Inside(el, eq.m_UnequipAllButton?.TryCast<UnityEngine.UIElements.VisualElement>());
            }
        }
        catch { }
        return false;
    }

    private static bool Inside(UnityEngine.UIElements.VisualElement el, UnityEngine.UIElements.VisualElement target)
    {
        if (target == null) return false;
        for (var e = el; e != null; e = e.parent)
            if (e.Pointer == target.Pointer) return true;
        return false;
    }

    // Client: a container write the UI attempted. Always applied HERE (false):
    // the game's equipment UI changes the container as part of one click -- a
    // left-click on a slot takes the item off and puts it back to open the
    // alternatives list (hand test 2026-10-02: turning each step into a host
    // round trip redrew the window and closed that list at once). So the writes
    // of a click on our own unit are recorded, and when the click ends only the
    // NET change goes to the host (EndClick).
    private static readonly System.Collections.Generic.List<(int idx, string id, int index, bool place)> _clickOps = new();

    internal static void RecordClientWrite(ItemContainer container, Item item, int index, bool place)
    {
        if (Probing > 0 || InClick <= 0 || !ClientInPrep || item == null) return;
        int idx = ContainerUnitIndex(container);
        var hired = Hired();
        var leader = idx >= 0 && hired != null ? hired[idx] : null;
        if (leader != null && LocalOwns(leader)) _clickOps.Add((idx, item.GetID(), index, place));
    }

    // Client: the number of the newest request per unit. The host answers every
    // request with what the unit wears; only the answer to the newest one counts,
    // or a quick second click would be undone by the answer to the first.
    private static int _requestNo;
    private static readonly System.Collections.Generic.Dictionary<int, int> _lastSent = new();

    // Client: default items the game made during this click. "Strip" makes a new
    // carbine BEFORE it frees the one worn, so the change cancels out, the host
    // makes none, and one is left over here: drop it.
    private static readonly System.Collections.Generic.List<string> _made = new();

    internal static void NoteMade(BaseItem item)
    {
        if (Probing > 0 || !InOwnLoadoutClick) return;
        var id = item.TryCast<Item>()?.GetID();
        if (id != null) _made.Add(id);
    }

    private static void DropSpares(System.Collections.Generic.List<(int idx, string id, int index, bool place)> sent)
    {
        if (_made.Count == 0) return;
        var made = new System.Collections.Generic.List<string>(_made);
        _made.Clear();
        foreach (var o in sent) if (o.place) made.Remove(o.id);   // the host makes this one too
        StrategyMirror.Applying = true;
        try
        {
            foreach (var id in made)
            {
                var spare = FreeItem(id);
                if (spare != null) StrategyState.Get().OwnedItems.RemoveItem(spare.Cast<BaseItem>());
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] dropping a spare failed: {e.Message}"); }
        finally { StrategyMirror.Applying = false; }
    }

    // The outermost equipment click finished: send its net effect.
    internal static void EndClick()
    {
        if (InClick > 0) InClick--;
        if (InClick > 0 || (_clickOps.Count == 0 && _made.Count == 0)) return;
        var ops = new System.Collections.Generic.List<(int idx, string id, int index, bool place)>(_clickOps);
        _clickOps.Clear();
        // A take-off and put-back of the same item on the same unit cancels out.
        for (int i = 0; i < ops.Count; i++)
            for (int j = i + 1; j < ops.Count; j++)
                if (ops[i].idx == ops[j].idx && ops[i].id == ops[j].id && ops[i].place != ops[j].place)
                { ops.RemoveAt(j); ops.RemoveAt(i); i = -1; break; }
        DropSpares(ops);
        // One request per unit: the host does all of it or none of it.
        foreach (var unit in System.Linq.Enumerable.GroupBy(ops, o => o.idx))
        {
            var lines = new System.Collections.Generic.List<string>();
            foreach (var o in unit) lines.Add($"{(o.place ? "place" : "remove")}|{o.index}|{o.id}");
            _lastSent[unit.Key] = ++_requestNo;
            CoopNet.Send(new CoopMsg { T = "ireq", MIdx = unit.Key, Prm = _requestNo, Data = string.Join("\n", lines) });
            Plugin.Logger.LogInfo($"[EQUIP] Changed our unit {unit.Key}; sent to the host: {string.Join(", ", lines)}");
        }
    }

    // Host: whose request is being applied right now (its mirror is not echoed back).
    private static int _applyingFor = -1;

    // Host: a player changed one of their units. A pick is "take the old one off,
    // put the new one on": if any step fails, the steps before it are undone.
    internal static void HandleRequest(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Host || m.From <= 0) return;
        string why = null;
        ItemContainer container = null;
        var undo = new System.Collections.Generic.Stack<Action>();
        _applyingFor = m.From;
        try
        {
            var hired = Hired();
            var leader = hired != null && m.MIdx >= 0 && m.MIdx < hired.Count ? hired[m.MIdx] : null;
            container = leader?.GetItems();
            if (container == null) why = "that unit is not in the roster";
            else if (!SessionSync.HostPrepActive) why = "loadouts can only be changed during mission planning";
            else if (CoopRunner.PrepSeatOfLeader(leader.Pointer) != m.From) why = "that squad is not assigned to you";
            else
                foreach (var line in (m.Data ?? "").Split('\n'))
                {
                    var p = line.Split(new[] { '|' }, 3);
                    if (p.Length != 3 || !int.TryParse(p[1], out int index)) { why = "unreadable request"; break; }
                    why = p[0] == "place" ? HostPlace(container, p[2], index, m.From, undo)
                                          : HostRemove(container, p[2], undo);
                    if (why != null) break;
                }
        }
        catch (Exception e) { why = "error: " + e.Message; }
        if (why != null)
            while (undo.Count > 0)
                try { undo.Pop()(); } catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] undo failed: {e.Message}"); }
        _applyingFor = -1;
        string what = (m.Data ?? "").Replace("\n", ", ");
        if (why == null)
            Plugin.Logger.LogInfo($"[EQUIP] {Peers.NameOf(m.From)} changed unit {m.MIdx}: {what}");
        else
            Plugin.Logger.LogInfo($"[EQUIP] Refused {Peers.NameOf(m.From)}'s change of unit {m.MIdx} ({what}): {why}");
        string wears = null;
        try { if (container != null) wears = Loadout(container); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] reading unit {m.MIdx} failed: {e.Message}"); }
        CoopNet.SendTo(new CoopMsg { T = "irej", Data = why, MIdx = m.MIdx, Prm = m.Prm, SkillId = wears }, m.From);
        RefreshPrepUnitWindow();
    }

    private static string HostPlace(ItemContainer container, string id, int index, int from, System.Collections.Generic.Stack<Action> undo)
    {
        var item = FreeItem(id) ?? CreateDefault(id, from);
        if (item == null) return "none of that item is free -- all are equipped";
        // Equip takes off what is in the slot; keep it for the undo.
        var before = Read(container);
        if (!container.Equip(item, index, ItemEquipFlags.None)) return "the game refused that equipment there";
        undo.Push(() =>
        {
            container.Remove(item, ItemEquipFlags.None);
            foreach (var b in before)
                if (b.item.GetContainer() == null) container.Equip(b.item, b.index, ItemEquipFlags.None);
        });
        return null;
    }

    private static string HostRemove(ItemContainer container, string id, System.Collections.Generic.Stack<Action> undo)
    {
        var item = container.GetItemByID(id);
        if (item == null) return "that item is no longer on the unit";
        int index = SlotIndex(container, item);
        if (!container.Remove(item, ItemEquipFlags.None)) return "the game refused to remove it";
        undo.Push(() => container.Equip(item, index, ItemEquipFlags.None));
        return null;
    }

    private static int SlotIndex(ItemContainer container, Item item)
    {
        var slot = container.GetAllItemsAtSlotCopy(item.GetTemplate().SlotType);
        for (int i = 0; slot != null && i < slot.Length; i++)
            if (slot[i] != null && slot[i].Pointer == item.Pointer) return i;
        return 0;
    }

    // What a unit wears: every item once, with its place in its slot.
    private static System.Collections.Generic.List<(Item item, int index)> Read(ItemContainer container)
    {
        var result = new System.Collections.Generic.List<(Item item, int index)>();
        var seen = new System.Collections.Generic.HashSet<IntPtr>();
        var all = container.GetAllItems();
        for (int i = 0; all != null && i < all.Count; i++)
            if (all[i] != null && seen.Add(all[i].Pointer)) result.Add((all[i], SlotIndex(container, all[i])));
        return result;
    }

    private static string Loadout(ItemContainer container)
    {
        var lines = new System.Collections.Generic.List<string>();
        foreach (var r in Read(container)) lines.Add($"{r.index}|{r.item.GetID()}");
        return string.Join("\n", lines);
    }

    // Client: the host's answer to our change: why not (Data, null = done) and
    // what the unit wears now. Make ours the same.
    internal static void HandleRefusal(CoopMsg m)
    {
        if (CoopNet.Mode != CoopMode.Guest) return;
        if (m.Data != null)
        {
            CoopNet.Status = "Loadout change refused: " + m.Data;
            Plugin.Logger.LogInfo($"[EQUIP] Host refused our change of unit {m.MIdx}: {m.Data} -- back to the host's loadout");
        }
        if (m.SkillId == null || !_lastSent.TryGetValue(m.MIdx, out int last) || last != m.Prm) return;
        bool changed = false;
        try
        {
            var hired = Hired();
            var container = hired != null && m.MIdx >= 0 && m.MIdx < hired.Count ? hired[m.MIdx]?.GetItems() : null;
            if (container == null) return;
            var want = new System.Collections.Generic.List<string>(
                m.SkillId.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
            ApplyingRemote = true;
            try
            {
                foreach (var r in Read(container))
                    if (!want.Remove($"{r.index}|{r.item.GetID()}")) { container.Remove(r.item, ItemEquipFlags.None); changed = true; }
                foreach (var w in want)
                {
                    changed = true;
                    var p = w.Split(new[] { '|' }, 2);
                    var item = FreeItem(p[1]);
                    if (item == null || !container.Equip(item, int.Parse(p[0]), ItemEquipFlags.None))
                        Plugin.Logger.LogWarning($"[EQUIP] could not put {p[1]} on unit {m.MIdx} (next sync heals)");
                }
            }
            finally { ApplyingRemote = false; }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] taking over the host's loadout failed: {e.Message}"); }
        if (!changed) return;   // redrawing would close an open list
        Plugin.Logger.LogInfo($"[EQUIP] Unit {m.MIdx} now wears what the host has: {m.SkillId.Replace("\n", ", ")}");
        RefreshPrepUnitWindow();
    }

    // No free copy: the game makes another one for the default weapon and armour
    // only, and so do we. Anything else would be a duplicate in the campaign.
    // Made without the usual relay: every OTHER client is told to make its own;
    // the player who asked already has one.
    private static Item CreateDefault(string id, int requester)
    {
        var strat = StrategyState.Get();
        var tmpl = strat == null ? null : StrategyMirror.FindTemplate(strat, id);
        if (!IsDefaultItem(tmpl)) return null;
        BaseItem made;
        StrategyMirror.Applying = true;
        try { made = strat.OwnedItems.AddItem(tmpl, false, false); }
        finally { StrategyMirror.Applying = false; }
        foreach (int seat in Peers.SessionSeats())
            if (seat != Peers.HostSeat && seat != requester)
                CoopNet.SendTo(new CoopMsg { T = "sitem", Prm = 0, SkillId = id }, seat);
        Plugin.Logger.LogInfo($"[EQUIP] Made another {id} for {Peers.NameOf(requester)} (default item)");
        return made?.TryCast<Item>();
    }

    // An UNUSED instance only: never take an item off another unit (it may be
    // someone else's squad). In no container at all = unused, the game's own rule.
    private static Item FreeItem(string id)
    {
        var owned = StrategyState.Get()?.OwnedItems;
        if (owned == null) return null;
        var list = new Il2CppSystem.Collections.Generic.List<BaseItem>();
        owned.GetInstances(list);
        for (int i = 0; i < list.Count; i++)
        {
            var item = list[i]?.TryCast<Item>();
            if (item != null && item.GetID() == id && item.GetContainer() == null) return item;
        }
        return null;
    }

    private static void RefreshPrepUnitWindow()
    {
        // best-effort: nudge the prep screen to re-read unit data
        try { SessionSync.RefreshViewerUnits(); }
        catch { }
        // ...and the prep screen's open unit window, on every machine (hand test
        // 2026-10-02: a player's swap reached the host in 11 ms but showed only
        // after reselecting the unit). ProcessUnitChanges is the screen's own
        // "a unit changed" path: supplies, list, and the unit window.
        try
        {
            var open = UIManager.Get()?.m_OpenScreens;
            for (int i = 0; open != null && i < open.Count; i++)
            {
                var ps = open[i]?.TryCast<MissionPrepUIScreen>();
                if (ps == null) continue;
                ps.ProcessUnitChanges(true);
                var w = ps.m_UnitSelector?.GetUnitWindow();
                if (w != null) { w.Refresh(); w.GetEquipment()?.UpdateSquaddiesElements(); }
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] prep refresh failed: {e.Message}"); }
        // ...and the Squads tab, if the guest has it open.
        try
        {
            var open = UIManager.Get()?.m_OpenScreens;
            if (open == null) return;
            for (int i = 0; i < open.Count; i++)
            {
                var armory = open[i]?.TryCast<ArmoryUIScreen>();
                if (armory == null) continue;
                armory.m_UnitSelector?.Refresh();
                var window = armory.m_UnitSelector?.GetUnitWindow();
                if (window != null)
                {
                    window.Refresh();
                    window.GetEquipment()?.UpdateSquaddiesElements();
                }
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[EQUIP] squads refresh failed: {e.Message}"); }
    }
}

[HarmonyPatch]
internal static class EquipmentPatches
{
    // Host authority: a connected guest may not change loadouts (only the host
    // does; the guest sees the host's changes mirrored). Blocking at the UI
    // click level leaves the low-level container calls that save-loading and
    // battles depend on untouched.
    // A client may click the equipment of a squad assigned to it in the prep
    // picker (the write itself becomes a request -- EquipmentSync.ireq); every
    // other loadout stays the host's.
    private static bool GuestMayNotEquip(UnitWindowEquipment w)
    {
        if (CoopNet.Mode == CoopMode.Guest && CoopNet.Connected)
        {
            BaseUnitLeader leader = null;
            try { leader = w?.m_Leader; } catch { }
            if (EquipmentSync.LocalOwns(leader)) return false;
            CoopNet.Status = "Only the player this squad is assigned to (or the host) changes its equipment";
            return true; // block
        }
        return false;
    }

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.CreateEquipmentAlternativeSlot))]
    [HarmonyPrefix]
    private static void BeginProbe() => EquipmentSync.Probing++;

    // Runs even when the original throws.
    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.CreateEquipmentAlternativeSlot))]
    [HarmonyFinalizer]
    private static void EndProbe() { if (EquipmentSync.Probing > 0) EquipmentSync.Probing--; }

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnEquipmentSlotLeftClick))]
    [HarmonyPrefix]
    private static bool BlockGuestEquipLeftClick(UnitWindowEquipment __instance)
    {
        if (GuestMayNotEquip(__instance)) return false;
        EquipmentSync.InClick++;
        return true;
    }

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnEquipmentSlotRightClick))]
    [HarmonyPrefix]
    private static bool BlockGuestEquipRightClick(UnitWindowEquipment __instance)
    {
        if (GuestMayNotEquip(__instance)) return false;
        EquipmentSync.InClick++;
        return true;
    }

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnAlternativeEquipmentItemClickedAction))]
    [HarmonyPrefix]
    private static bool BlockGuestEquipAlternative(UnitWindowEquipment __instance)
    {
        if (GuestMayNotEquip(__instance)) return false;
        EquipmentSync.InClick++;
        return true;
    }

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnEquipmentSlotLeftClick))]
    [HarmonyFinalizer]
    private static void EndLeftClick() => EquipmentSync.EndClick();

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnEquipmentSlotRightClick))]
    [HarmonyFinalizer]
    private static void EndRightClick() => EquipmentSync.EndClick();

    [HarmonyPatch(typeof(UnitWindowEquipment), nameof(UnitWindowEquipment.OnAlternativeEquipmentItemClickedAction))]
    [HarmonyFinalizer]
    private static void EndAltClick() => EquipmentSync.EndClick();

    // Any click the own-loadout exception lets through (the unequip buttons are
    // plain buttons, not the slot handlers above) is one recorded click too.
    [HarmonyPatch(typeof(Menace.UI.InteractiveElement), nameof(Menace.UI.InteractiveElement.OnClicked))]
    [HarmonyPrefix]
    private static void BeginOwnLoadoutClick(Menace.UI.InteractiveElement __instance, out bool __state)
    {
        __state = EquipmentSync.OwnLoadoutClick(__instance);
        if (__state) EquipmentSync.InClick++;
    }

    [HarmonyPatch(typeof(Menace.UI.InteractiveElement), nameof(Menace.UI.InteractiveElement.OnClicked))]
    [HarmonyFinalizer]
    private static void EndOwnLoadoutClick(bool __state) { if (__state) EquipmentSync.EndClick(); }

    // v0.7.15 renamed Place -> Equip and ItemEventFlags -> ItemEquipFlags.
    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Equip))]
    [HarmonyPostfix]
    private static void PlacePostfix(ItemContainer __instance, Item _item, int _index, bool __result)
    {
        if (!__result) return;
        EquipmentSync.OnHostPlace(__instance, _item, _index);
        EquipmentSync.RecordClientWrite(__instance, _item, _index, true);
    }

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(Item), typeof(ItemEquipFlags))]
    [HarmonyPostfix]
    private static void RemovePostfix(ItemContainer __instance, Item _item, bool __result)
    {
        if (!__result || _inSlotRemove) return;
        EquipmentSync.OnHostRemove(__instance, _item);
        EquipmentSync.RecordClientWrite(__instance, _item, -1, false);
    }

    // The by-slot overload (unequip from a slot). Engine behaviour unknown: it
    // may or may not call Remove(Item) inside. Capture the item first, relay it
    // once here, and mute the inner overload meanwhile -- one relay either way.
    [ThreadStatic] private static bool _inSlotRemove;

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(ItemSlot), typeof(int))]
    [HarmonyPrefix]
    private static void SlotRemovePrefix(ItemContainer __instance, ItemSlot _slot, int _index, out Item __state)
    {
        __state = null;
        try
        {
            var items = __instance.GetAllItemsAtSlotCopy(_slot);
            if (items != null && _index >= 0 && _index < items.Length) __state = items[_index];
        }
        catch { }
        _inSlotRemove = true;
    }

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(ItemSlot), typeof(int))]
    [HarmonyPostfix]
    private static void SlotRemovePostfix(ItemContainer __instance, Item __state, bool __result)
    {
        _inSlotRemove = false;
        if (!__result || __state == null) return;
        EquipmentSync.OnHostRemove(__instance, __state);
        EquipmentSync.RecordClientWrite(__instance, __state, -1, false);
    }

    // Runs even when the original throws -- never leave removals muted.
    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(ItemSlot), typeof(int))]
    [HarmonyFinalizer]
    private static void SlotRemoveFinalizer() => _inSlotRemove = false;
}

// A BOX IN THE OWNER'S COLOUR ROUND EACH PORTRAIT ON THE PREP SCREEN (user
// 2026-10-02, for clarity once squads -- and so loadout rights -- are split
// between players). Colour = the seat the prep picker assigns that unit to;
// no box for a unit not being deployed. Tiles are collected as the screen
// draws them and recoloured every second, so a reassignment shows at once.
[HarmonyPatch]
internal static class PrepPortraits
{
    private static readonly System.Collections.Generic.List<MissionPrepUnitSelectSlot> _slots = new();
    private static float _nextAt;

    [HarmonyPatch(typeof(MissionPrepUnitSelectSlot), nameof(MissionPrepUnitSelectSlot.UpdateDeployed))]
    [HarmonyPostfix]
    private static void Collect(MissionPrepUnitSelectSlot __instance)
    {
        if (__instance == null || !CoopNet.Connected) return;
        foreach (var s in _slots) if (s != null && s.Pointer == __instance.Pointer) { Paint(__instance); return; }
        _slots.Add(__instance);
        Paint(__instance);
    }

    // Called from the co-op panel's 1 s tick.
    internal static void Tick()
    {
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (now < _nextAt) return;
        _nextAt = now + 1f;
        bool prep = CoopNet.Connected && (SessionSync.HostPrepActive || SessionSync.ViewerPrepActive);
        if (!prep) { _slots.Clear(); return; }
        for (int i = _slots.Count - 1; i >= 0; i--)
            if (!Paint(_slots[i])) _slots.RemoveAt(i);
    }

    internal static void RepaintNow() => _nextAt = 0f;

    private static bool Paint(MissionPrepUnitSelectSlot slot)
    {
        try
        {
            var ve = slot?.TryCast<UnityEngine.UIElements.VisualElement>();
            var leader = slot?.TryCast<BaseUnitSelectSlot>()?.GetLeader();
            if (ve == null) return false;
            int seat = leader == null ? -1 : CoopRunner.PrepSeatOfLeader(leader.Pointer);
            float w = seat >= 0 ? 3f : 0f;
            var c = new UnityEngine.UIElements.StyleColor(SeatColors.Of(seat));
            ve.style.borderTopWidth = w; ve.style.borderBottomWidth = w;
            ve.style.borderLeftWidth = w; ve.style.borderRightWidth = w;
            ve.style.borderTopColor = c; ve.style.borderBottomColor = c;
            ve.style.borderLeftColor = c; ve.style.borderRightColor = c;
            return true;
        }
        catch { return false; }
    }
}
