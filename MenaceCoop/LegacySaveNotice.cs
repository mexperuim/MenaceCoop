using System;
using HarmonyLib;
using Il2CppMenace.UI;
using UnityEngine.UIElements;

namespace MenaceCoop;

// v0.8.0: LOADING A PRE-0.8 SAVE SHOWS A "LEGACY SAVEGAME" NOTICE
// ("...doesn't feature all new content"), buttons NEW GAME (yes) / CONTINUE (no).
//
// A co-op guest loads the host's campaign on every sync. The host has already
// chosen to carry on with that campaign, so the guest must not be stopped by
// the notice -- and must never press NEW GAME, which drops it to the title
// screen out of the session (what the harness autopilot did in the first 0.8.0
// run). So while a guest is connected, and for the dev autopilot, the notice is
// answered CONTINUE. Recognised by the dialog's name (not its text, which is
// translated); the name is logged once so a renamed dialog shows up in logs.
[HarmonyPatch]
internal static class LegacySaveNoticePatches
{
    [HarmonyPatch(typeof(SimpleDialog), nameof(SimpleDialog.InitBase))]
    [HarmonyPostfix]
    private static void AfterInit(SimpleDialog __instance, string _dialogueName, string _text)
    {
        try
        {
            bool legacy = LegacySaveNotice.IsLegacy(_dialogueName, _text);
            Plugin.Logger.LogInfo($"[DIALOG] '{_dialogueName}' opened{(legacy ? " (legacy-save notice)" : "")}");
            if (legacy && LegacySaveNotice.ShouldContinue) LegacySaveNotice.Pending = __instance;
        }
        catch { }
    }
}

internal static class LegacySaveNotice
{
    internal static SimpleDialog Pending;

    internal static bool ShouldContinue =>
        SelfTest.DevAutoPlay || (CoopNet.Mode == CoopMode.Guest && CoopNet.Connected);

    internal static bool IsLegacy(string name, string text) =>
        (name ?? "").IndexOf("legacy", StringComparison.OrdinalIgnoreCase) >= 0
        || (text ?? "").IndexOf("legacy savegame", StringComparison.OrdinalIgnoreCase) >= 0;

    // CoopRunner.Update: press CONTINUE once the dialog is up.
    internal static void Tick()
    {
        var d = Pending;
        if (d == null) return;
        try
        {
            if (d.m_NoButton == null || !d.m_NoButton.visible) return;
            Pending = null;
            Plugin.Logger.LogInfo("[DIALOG] legacy-save notice: pressing CONTINUE (the host continues this campaign)");
            d.m_NoButton.OnClicked(MouseButton.LeftMouse);
        }
        catch (Exception e) { Pending = null; Plugin.Logger.LogWarning($"[DIALOG] legacy-save notice: {e.Message}"); }
    }
}
