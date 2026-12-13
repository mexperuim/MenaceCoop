using System.Runtime.InteropServices;
using Il2CppMenace.Audio;
using UnityEngine;

namespace MenaceCoop;

// A sound when it becomes your turn after somebody else's (player request
// 2026-12-13: "I'll look at my second monitor for too long"). In front, the
// game's own sound; in the background, Windows' notification sound, because the
// game can be set to mute itself there.
internal static class TurnSound
{
    private const float SettleSecs = 0.3f;   // the turn flickers while the engine changes sides

    private static bool _otherHadIt;
    private static float _mineSince = -1f;

    [DllImport("user32.dll")] private static extern bool MessageBeep(uint type);

    internal static void Tick()
    {
        // Only a turn held by somebody else arms it: enemy moves between two
        // turns of your own stay silent.
        if (!CoopNet.Connected) { _otherHadIt = false; _mineSince = -1f; return; }
        if (!TurnControl.Active)
        {
            _mineSince = -1f;
            if (Il2CppMenace.Tactical.TacticalManager.Get() == null) _otherHadIt = false;   // the battle is over
            return;
        }
        if (!TurnControl.IsMyTurn) { _otherHadIt = true; _mineSince = -1f; return; }
        if (!_otherHadIt) return;
        if (_mineSince < 0f) { _mineSince = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - _mineSince < SettleSecs) return;
        _otherHadIt = false;
        if (!Plugin.TurnSound.Value) return;
        bool front = Application.isFocused;
#if COOP_DEVTOOLS
        if (SelfTest.OnDevRig && !RigQuiet.KeepSound) { Plugin.Logger.LogInfo("[TURN] Your turn: sound due (rig is muted)"); return; }
#endif
        if (front) AudioConfig.Get()?.SoundLeaderPromoted.Play(0.6f, 1f);
        else MessageBeep(0x40);   // MB_ICONASTERISK
        Plugin.Logger.LogInfo($"[TURN] Your turn: sound played ({(front ? "game" : "Windows, game in the background")})");
    }
}
