#if COOP_DEVTOOLS
using System;
using Il2CppMenace.UI;

namespace MenaceCoop;

// RIGS SKIP CUTSCENES AT ONCE AND MAKE NO SOUND (user, 2026-12-11; root CLAUDE.md).
// Dev builds on a dev rig only. -coop_sound keeps the sound for a test about sound.
internal static class RigQuiet
{
    internal static bool KeepSound;      // LaunchArgs
    private static IntPtr _last;
    private static float _retryAt;
    private static bool _errorLogged;

    // Looks every frame: the next clip may follow at once, and the game may set the
    // volume again.
    internal static void Tick()
    {
        if (!SelfTest.OnDevRig) return;
        try
        {
            if (!KeepSound) UnityEngine.AudioListener.volume = 0f;
            var video = UIManager.Get()?.m_CurrentVideoOverlay;
            if (video == null) { _last = IntPtr.Zero; return; }
            // Once per video: ending the same one twice could run what follows it twice.
            // Again only if it is still up a second later.
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (video.Pointer == _last && now < _retryAt) return;
            _last = video.Pointer;
            _retryAt = now + 1f;
            Plugin.Logger.LogInfo("[RIG] [DEVTOOLS] ending a cutscene");
            // The game's own skip. Finish() alone leaves the cheat, dialog and notification
            // layers hidden and the camera's far plane at 1 (Menace Debug, in game, 2026-12-11).
            var player = video.m_VideoPlayer;
            if (player == null) { video.Finish(); return; }
            player.Stop();
            video.OnVideoOver(player);
        }
        catch (Exception e)
        {
            if (_errorLogged) return;
            _errorLogged = true;
            Plugin.Logger.LogWarning($"[RIG] [DEVTOOLS] cutscene skip / mute: {e.Message}");
        }
    }
}
#endif
