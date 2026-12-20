using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppMenace.States;
using Il2CppMenace.Tactical;

namespace MenaceCoop;

// UNITS OF A BATTLE THAT IS ALREADY GONE (#107).
//
// The guest loads the host's next save while its own last battle is still in the
// scene behind the result screen. The game's load coroutine removes the tactical
// state first (TacticalState.OnRemoved disposes the map and the battle managers)
// and only then waits for the strategy scene. In the frames between, every unit
// still on the old map gets Element.Update and throws a NullReference, which can
// open the game's error window.
//
// The host goes the same way when it resumes a saved battle from inside another one,
// or loads from the result screen, so this runs on both sides.
//
// Nothing in that battle can come back once its state is removed, so its units
// stop updating at exactly that moment. Only objects in the scene are touched
// (FindObjectsOfType), never prefabs: a disabled prefab would freeze the units of
// every later battle.
[HarmonyPatch]
internal static class LeftBattleCleanup
{
    [HarmonyPatch(typeof(TacticalState), nameof(TacticalState.OnRemoved))]
    [HarmonyPostfix]
    private static void StopOldUnits()
    {
        if (!CoopNet.Connected) return;
        try
        {
            int n = 0;
            foreach (var obj in UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<Element>()))
            {
                var el = obj?.TryCast<Element>();
                if (el == null || !el.enabled) continue;
                el.enabled = false;
                n++;
            }
            Plugin.Logger.LogInfo($"[SESSION] Old battle removed: stopped {n} unit model(s) left in the scene");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[SESSION] Could not stop the old battle's units: {e.Message}"); }
    }
}
