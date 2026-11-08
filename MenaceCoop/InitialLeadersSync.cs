using HarmonyLib;
using Il2CppMenace.States;
using Il2CppMenace.UI;

namespace MenaceCoop;

// NEW CAMPAIGN: the starting squad leaders are picked in PickInitialLeadersDialog,
// which opens AFTER the campaign exists -- so after the first sync save went out,
// and both machines show the dialog. The host's picks are the campaign's: the
// guest's dialog refuses picks, and the host's confirm sends a fresh sync save
// (forced past the armory the host lands in; the guest is stuck until it loads).
internal static class InitialLeadersPatches
{
    [HarmonyPatch(typeof(StrategyState), nameof(StrategyState.CompletePickingInitialLeaders))]
    [HarmonyPostfix]
    private static void HostPicked()
        => SessionSync.ScheduleAutoSync(1f, "initial squad leaders picked", force: true);   // host+connected gated inside

    [HarmonyPatch(typeof(PickInitialLeadersDialog), nameof(PickInitialLeadersDialog.ToggleLeaderHired))]
    [HarmonyPrefix]
    private static bool GuestToggle() => HostPicks();

    [HarmonyPatch(typeof(PickInitialLeadersDialog), nameof(PickInitialLeadersDialog.ExecuteConfirmButton))]
    [HarmonyPrefix]
    private static bool GuestConfirm() => HostPicks();

    private static bool HostPicks()
    {
        if (CoopNet.Mode != CoopMode.Guest || !CoopNet.Connected) return true;
        const string msg = "BLOCKED -- the host picks the starting squad leaders; you'll get them when the host confirms";
        CoopNet.Status = msg;
        CoopRunner.ShowActionBlocked(msg);
        return false;
    }
}
