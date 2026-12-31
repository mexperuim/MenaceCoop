using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppMenace.Items;
using Il2CppMenace.States;
using Il2CppMenace.Strategy;
using Il2CppMenace.UI;
using Il2CppMenace.UI.Strategy;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling
using UnityEngine.UIElements;

namespace MenaceCoop;

// LOOK AROUND: between missions a guest may open Squads, the perk trees and O.C.I. on
// their own, while the host does something else. Read-only, and closed by default:
//
//   - Only the clicks named in Allowed() reach the game. Everything else does nothing,
//     also a button of a later game version or of another mod. A button somebody forgot
//     is then a button that does not work, never one that changes the campaign.
//   - Behind that the data gates (StrategyMirrorPatches, GuestBrowsePatches) refuse the
//     change itself, for whatever does not come in as a click: keys, dragging.
//   - Behind that the host refuses such a message from a guest (Relay.FromHostOnly).
//
// It ends by STATE, never by a clock: the player turns it off, or the host opens an
// event, mission planning or a battle, or the campaign is loaded again.
//
// The perk tree and the O.C.I. tree are dialogs, and dialogs used to pass every click.
// The list therefore also decides whenever one of those is open, looking around or not.
internal static class GuestBrowse
{
    internal static bool On { get; private set; }
    private static string _home;     // the screen the guest was on

    // The list decides about this click, not the older gates.
    internal static bool Decides => On || (CoopNet.Mode == CoopMode.Guest && CoopNet.Connected && ViewDialog() != null);

    internal static string ButtonText()
    {
        if (!On) return "Look around (view only)";
        string host = StrategyMirror.HostOpenScreen;
        return host == null ? "Stop looking around" : $"Stop looking around (host: {StrategyMirror.FriendlyName(host)})";
    }

    internal static void Toggle()
    {
        if (On) { Stop("the player turned it off"); return; }
        string why = Obstacle();
        if (why != null) { CoopNet.Status = $"You can't look around now: {why}"; return; }
        _home = HomeScreen();
        On = true;
        StrategyMirror.ViewerLocked = false;
        Plugin.Logger.LogInfo($"[BROWSE] Looking around: on (from {_home}, host in {StrategyMirror.HostOpenScreen ?? "no mirrored screen"})");
        CoopNet.Status = "Looking around: open Squads or O.C.I. in the bar. You can't change anything.";
    }

    // Why looking around is impossible now, or null. The same answer ends it.
    internal static string Obstacle()
    {
        if (CoopNet.Mode != CoopMode.Guest || !CoopNet.Connected || !Plugin.LiveStrategy.Value) return "not connected to a host";
        if (Menace.Tactical.TacticalManager.Get() != null) return "a battle is running";
        if (StrategyState.Get() == null) return "no campaign is loaded";
        if (SessionSync.RemoteLoadInProgress || SessionSync.ModLaunching) return "the campaign is loading";
        if (SessionSync.GuestEnteringBattle) return "the host started the mission";
        if (SessionSync.ViewerPrepActive || SessionSync.HostWantsPrep) return "the host plans a mission";
        if (ConversationSync.ScreenOpen) return "an event is open";
        if (StrategyMirror.OnResultScreen()) return "the results are open";
        // The game menu or a pop-up. In here every button of it is refused, its close button
        // too, which looks like a hang; outside, the ordinary rules for dialogs hold.
        try { if (UIManager.Get()?.GetCurrentDialog() != null && ViewDialog() == null) return "another window opened"; } catch { }
        return null;
    }

    internal static void Tick()
    {
        if (!On) return;
        string why = Obstacle();
        if (why != null) Stop(why);
    }

    // Also called right before the host's event, planning or save comes in, so that it
    // finds the guest where it always was.
    internal static void Stop(string why)
    {
        if (!On) return;
        On = false;
        Plugin.Logger.LogInfo($"[BROWSE] Looking around: off ({why})");
        CoopNet.Status = $"Looking around ended: {why}";
        if (!CoopNet.Connected || StrategyState.Get() == null || Menace.Tactical.TacticalManager.Get() != null) return;
        bool was = StrategyMirror.Applying;
        StrategyMirror.Applying = true;
        try
        {
            var ui = UIManager.Get();
            if (ui == null) return;
            for (int i = 0; i < 4 && ViewDialog() is { } d; i++) Close(ui, d);
            string host = StrategyMirror.HostOpenScreen;
            if (host != null) StrategyMirror.HandleScreen(new CoopMsg { SkillId = host }, open: true);
            StrategyMirror.Applying = true;    // HandleScreen clears it
            var close = new List<UIScreen>();
            var open = ui.m_OpenScreens;
            for (int i = 0; open != null && i < open.Count; i++)
                if (open[i] != null && StrategyMirror.IsMirroredScreen(NameOf(open[i])) && NameOf(open[i]) != host) close.Add(open[i]);
            // Never leave the guest without a screen.
            if (host == null && open != null && close.Count == open.Count && _home != null) ui.OpenScreen(_home);
            foreach (var s in close) s.CloseScreen();
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BROWSE] Going back failed: {e.GetType().Name}: {e.Message}"); }
        finally { StrategyMirror.Applying = was; }
    }

    internal static string NameOf(UIScreen s)
    {
        try { return s?.GetIl2CppType()?.Name; } catch { return null; }
    }

    private static string HomeScreen()
    {
        try
        {
            var open = UIManager.Get()?.m_OpenScreens;
            for (int i = (open?.Count ?? 0) - 1; i >= 0; i--)
                if (open[i]?.TryCast<StrategyUIScreen>() != null && !StrategyMirror.IsMirroredScreen(NameOf(open[i]))) return NameOf(open[i]);
            return StrategyState.Get()?.Operations?.GetCurrentOperation() != null ? "MissionSelectUIScreen" : "SystemMapUIScreen";
        }
        catch { return null; }
    }

    // ---- clicks ------------------------------------------------------------

    // The dialog on top, if it is one that looking around opens (or that has buttons
    // which change what those show).
    internal static BaseDialog ViewDialog()
    {
        try
        {
            var d = UIManager.Get()?.GetCurrentDialog();
            if (d == null) return null;
            return d.TryCast<UnitPromoteDialog>() != null || d.TryCast<ShipUpgradeTechTreeDialog>() != null
                || d.TryCast<UnitStatisticsDialog>() != null || d.TryCast<ShipUpgradeConfirmationDialog>() != null
                || d.TryCast<SquaddiesEditDialog>() != null ? d : null;
        }
        catch { return null; }
    }

    // Not by the button's own handler. For the O.C.I. tree that one has the screen refill
    // the ship's support uses, which changes the campaign. The screen opens no other slot
    // while it still holds a tree, so it lets go of this one here.
    private static void Close(UIManager ui, BaseDialog d)
    {
        var tree = d.TryCast<ShipUpgradeTechTreeDialog>();
        if (tree == null) { ui.CloseDialog(d); return; }
        tree.OnDialogClosed = null;
        tree.CloseDialog();
        var screen = ui.GetActiveScreen()?.TryCast<ShipUpgradesUIScreen>();
        if (screen == null) return;
        screen.m_SelectedSlot?.SetSelected(false);
        screen.ResetSelectedSlot();
        screen.m_ShipUpgradeTechTreeDialog = null;
    }

    // True = the game handles the click.
    internal static bool Click(InteractiveElement el, MouseButton button)
    {
        string what = null;
        try
        {
            var ui = UIManager.Get();
            var dialog = ui?.GetCurrentDialog();
            if (dialog != null)
            {
                var view = ViewDialog();
                if (view != null && button == MouseButton.LeftMouse && el?.name == "CloseButton" && Under(el, dialog))
                {
                    Close(ui, view);
                    Count("close", true);
                    return false;
                }
            }
            else if (On && button == MouseButton.LeftMouse) what = Allowed(ui, el);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[BROWSE] Click check failed, refused: {e.Message}"); what = null; }
        if (what != null) { Count(what, true); return true; }
        Count(null, false);
        CoopNet.Status = "View only: the host changes the campaign";
        CoopRunner.ShowActionBlocked("VIEW ONLY -- the host changes the campaign");
        return false;
    }

    // THE LIST. By what the element is and where it sits, compared by identity.
    // Anything not named here is refused.
    private static string Allowed(UIManager ui, InteractiveElement el)
    {
        var screen = ui?.GetActiveScreen();
        if (screen == null || el == null) return null;

        var nav = screen.TryCast<StrategyUIScreen>()?.GetNavigation();
        if (Same(el, nav?.GetButton(NavigationButtonType.Armory))) return "Squads";
        if (Same(el, nav?.GetButton(NavigationButtonType.OCI))) return "O.C.I.";

        if (screen.TryCast<ArmoryUIScreen>() != null)
        {
            if (el.TryCast<ArmoryUnitSelectSlot>() != null) return "unit";
            for (VisualElement e = el.parent; e != null; e = e.parent)
            {
                var stats = e.TryCast<UnitStatsAndAttributesPanel>();
                if (stats != null)
                {
                    if (Same(el, stats.m_AttributesTabButton) || Same(el, stats.m_StatsTabButton) || Same(el, stats.m_PerksTabButton)) return "tab";
                    if (Same(el, stats.m_PerksButton) || el.TryCast<UnitPerkButton>() != null) return "perk tree";
                }
                var unit = e.TryCast<UnitWindow>();
                if (unit != null)
                {
                    if (Same(el, unit.m_PerksButton)) return "perk tree";
                    if (Same(el, unit.m_StatisticsButton)) return "statistics";
                }
            }
            return null;
        }

        var ship = screen.TryCast<ShipUpgradesUIScreen>();
        if (ship?.m_ShipSlots != null)
            foreach (var slot in ship.m_ShipSlots)
                if (Same(el, slot) || Same(el, slot?.m_ShipUpgradeSlot)) return "O.C.I. tree";
        return null;
    }

    private static bool Same(VisualElement a, VisualElement b) => a != null && b != null && a.Pointer == b.Pointer;

    private static bool Under(VisualElement el, VisualElement root)
    {
        for (var e = el; e != null; e = e.parent)
            if (e.Pointer == root.Pointer) return true;
        return false;
    }

    // Per kind, for the test and for a bug report: how often each was let through.
    internal static readonly SortedDictionary<string, int> Passed = new();
    internal static int Refused;
    private static void Count(string what, bool passed)
    {
        if (!passed) { Refused++; return; }
        Passed.TryGetValue(what, out int n);
        Passed[what] = n + 1;
        if (n == 0) Plugin.Logger.LogInfo($"[BROWSE] First click let through: {what}");
    }

    // Equipment moves by dragging too, which is no click. Only a hired unit's own
    // equipment: the game builds other containers for display.
    internal static bool RefuseEquipment(ItemContainer c)
    {
        if (!On || EquipmentSync.ApplyingRemote || StrategyMirror.Applying || SessionSync.RemoteLoadInProgress) return false;
        if (!EquipmentSync.IsHiredUnits(c)) return false;
        Plugin.Logger.LogInfo("[BROWSE] Refused an equipment change while looking around");
        CoopRunner.ShowActionBlocked("VIEW ONLY -- the host changes the campaign");
        return true;
    }
}

[HarmonyPatch]
internal static class GuestBrowsePatches
{
    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Equip))]
    [HarmonyPrefix]
    private static bool GateEquip(ItemContainer __instance) => !GuestBrowse.RefuseEquipment(__instance);

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(Item), typeof(ItemEquipFlags))]
    [HarmonyPrefix]
    private static bool GateRemove(ItemContainer __instance) => !GuestBrowse.RefuseEquipment(__instance);

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Remove), typeof(ItemSlot), typeof(int))]
    [HarmonyPrefix]
    private static bool GateRemoveSlot(ItemContainer __instance) => !GuestBrowse.RefuseEquipment(__instance);

    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.RemoveAll))]
    [HarmonyPrefix]
    private static bool GateRemoveAll(ItemContainer __instance) => !GuestBrowse.RefuseEquipment(__instance);
}
