using System;
using Il2CppMenace.Items;
using Il2CppMenace.States;
using Il2CppMenace.Strategy;
using Il2CppMenace.Tactical;

namespace MenaceCoop;

// #88 (Nexus 2026-10-18): on the main battle tank, with a heavy weapon that
// blocks the light slot on other vehicles, the light weapon the host fitted is
// invisible and unusable for the guest commanding the tank.
//
// Describe() dumps a vehicle's weapon slots as the engine holds them: the
// vehicle template's NeverBlockLightSlot, the blocking weapon, whether the
// light slot is deactivated, and what each slot has mounted. Logged for every
// player vehicle once per battle, on every machine.
// The "mbt" harness scenario fits the host's vehicle leader with a tank chassis,
// a slot-blocking heavy weapon and a light weapon before the mission launches.
internal static class VehicleSlotProbe
{
    internal static string Describe(ItemContainer c)
    {
        if (c == null) return "no container";
        var sb = new System.Text.StringBuilder();
        try
        {
            var all = c.GetAllItems();
            int n = all?.Count ?? 0;
            sb.Append("items:");
            for (int k = 0; k < n; k++) sb.Append(' ').Append(all[k]?.GetID() ?? "empty");
            var mv = c.GetModularVehicle();
            if (mv == null) return sb.Append(" (no modular vehicle)").ToString();
            sb.Append($" | vehicle={mv.VehicleTemplate?.name ?? "null"} neverBlock={mv.VehicleTemplate?.NeverBlockLightSlot}");
            try { sb.Append($" blocking={mv.GetWeaponBlockingOtherSlots()?.name ?? "none"}"); } catch { sb.Append(" blocking=?"); }
            try { sb.Append($" lightOff={mv.IsLightSlotDeactivated()}"); } catch { sb.Append(" lightOff=?"); }
            try { sb.Append($" disabled={mv.IsTransportDisabled()}"); } catch { }
            var slots = mv.Slots;
            for (int i = 0; i < (slots?.Length ?? 0); i++)
            {
                var s = slots[i];
                if (s == null) continue;
                sb.Append($" | slot{i} {s.Data?.SlotType} mounted={s.MountedWeapon?.GetID() ?? "none"}");
            }
        }
        catch (Exception e) { sb.Append($" (threw {e.GetType().Name})"); }
        return sb.ToString();
    }

    private static IntPtr _loggedFor;
    internal static void LogTacticalOnce(TacticalManager tm)
    {
        if (tm == null || _loggedFor == tm.Pointer || !Ownership.Active) return;
        try { if (tm.GetRound() < 1) return; } catch { return; }
        _loggedFor = tm.Pointer;
        foreach (var a in DesyncDetector.AllActors(tm))
        {
            try
            {
                if (a == null || !Ownership.IsKnownPlayerUnit(a)) continue;
                var c = a.GetItems();
                if (c?.GetModularVehicle() == null) continue;
                Plugin.Logger.LogInfo($"[LOADOUT] battle '{DesyncDetector.TemplateNameOf(a)}' owner={Ownership.OwnerOf(a)}: {Describe(c)}");
            }
            catch { }
        }
    }

#if COOP_DEVTOOLS
    private static bool _mbtDone;
    // Host, strategy layer, right before the harness presses StartMission.
    internal static void MbtSetup()
    {
        if (_mbtDone) return;
        _mbtDone = true;
        try
        {
            var type = Il2CppInterop.Runtime.Il2CppType.Of<BaseItemTemplate>();
            try { UnityEngine.Resources.LoadAll("Data", type); } catch { }
            var all = UnityEngine.Resources.FindObjectsOfTypeAll(type);
            BaseItemTemplate chassis = null, heavy = null, light = null;
            var names = new System.Text.StringBuilder();
            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i]?.TryCast<BaseItemTemplate>();
                if (t == null || string.IsNullOrEmpty(t.name)) continue;
                string n = t.name;
                if (n.StartsWith("vehicle.chassis_"))
                {
                    var vt = t.TryCast<VehicleItemTemplate>();
                    bool never = false;
                    try { never = vt?.EntityTemplate?.ModularVehicle?.NeverBlockLightSlot ?? false; } catch { }
                    names.Append(' ').Append(n).Append(never ? "(neverBlock)" : "");
                    if (never && chassis == null) chassis = t;
                }
                else if (n.StartsWith("mod_weapon.heavy."))
                {
                    bool blocks = false;
                    try { blocks = t.TryCast<ModularVehicleWeaponTemplate>()?.DisableOtherWeaponSlots ?? false; } catch { }
                    names.Append(' ').Append(n).Append(blocks ? "(blocks)" : "");
                    if (blocks && heavy == null) heavy = t;
                }
                else if (n == "mod_weapon.light.medium_mg") light = t;
            }
            Plugin.Logger.LogInfo($"[DEVTOOLS] mbt: templates:{names}");
            Plugin.Logger.LogInfo($"[DEVTOOLS] mbt: picked chassis={chassis?.name ?? "none"} heavy={heavy?.name ?? "none"} light={light?.name ?? "none"}");
            if (chassis == null || heavy == null || light == null) return;

            var ss = StrategyState.Get();
            var owned = ss?.OwnedItems;
            var hired = ss?.Roster?.GetHiredLeaders()?.TryCast<Il2CppSystem.Collections.Generic.List<BaseUnitLeader>>();
            if (owned == null || hired == null) { Plugin.Logger.LogWarning("[DEVTOOLS] mbt: no strategy state"); return; }
            ItemContainer c = null;
            for (int i = 0; i < hired.Count && c == null; i++)
            {
                var items = hired[i]?.GetItems();
                if (items?.GetModularVehicle() != null) c = items;
            }
            if (c == null) { Plugin.Logger.LogWarning("[DEVTOOLS] mbt: no vehicle leader"); return; }
            Plugin.Logger.LogInfo($"[DEVTOOLS] mbt: before: {Describe(c)}");
            foreach (var t in new[] { chassis, heavy, light })
            {
                var item = owned.AddItem(t, false, false)?.TryCast<Item>();
                bool ok = false;
                try { ok = item != null && c.Equip(item, 0, ItemEquipFlags.None); } catch (Exception e) { Plugin.Logger.LogWarning($"[DEVTOOLS] mbt: equip {t.name} threw {e.GetType().Name}"); }
                Plugin.Logger.LogInfo($"[DEVTOOLS] mbt: equip {t.name}: {ok} -> {Describe(c)}");
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[DEVTOOLS] mbt setup threw {e.GetType().Name}: {e.Message}"); }
    }
#endif
}
