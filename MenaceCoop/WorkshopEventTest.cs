#if COOP_DEVTOOLS
using System;
using Il2CppMenace.Conversations;
using Il2CppMenace.States;
using Menace = Il2CppMenace;   // MelonLoader prefixes game namespaces; keeps Menace.X.Y references compiling
using UnityEngine;

namespace MenaceCoop;

// Scenario "workshop" (#87): the host plays the game's own event that unlocks the
// Workshop, on the campaign map. Both machines log the unlock whenever it changes; the
// guest must read 1 after the sync that follows the event.
internal static class WorkshopEventTest
{
    private const string Event = "event_story_workshop_unlock";
    private static bool Wanted => DebugSync.Has("workshop") && CoopNet.Connected;
    private static int _step, _last = -1;
    private static float _at;

    private static bool OnMap => StrategyState.Get() != null && Menace.Tactical.TacticalManager.Get() == null;

    // Host: UiAutopilot waits while this is set.
    internal static bool HoldHost => Wanted && CoopNet.Mode == CoopMode.Host && _step < 4 && OnMap;

    private static void Say(string s) => Plugin.Logger.LogInfo("[WORKSHOPTEST] " + s);

    private static int Unlocked()
    {
        var all = ConversationTemplate.GetAll();
        var inst = all != null && all.Length > 0 ? all[0].GetDummyInstance() : null;
        return new ConversationCondition { ExpressionStr = "workshop_unlocked" }.EvaluateToInt(inst);
    }

    internal static void Tick()
    {
        if (!Wanted || !OnMap) return;
        float now = Time.realtimeSinceStartup;
        if (now < _at) return;
        _at = now + 1.5f;
        try
        {
            int v = Unlocked();
            if (v != _last) { _last = v; Say($"{CoopNet.Mode}: workshop_unlocked={v}"); }
            if (CoopNet.Mode == CoopMode.Host) HostStep(now);
        }
        catch (Exception e) { Say($"FAIL, {e.GetType().Name}: {e.Message}"); _step = 4; }
    }

    // The game refuses the event while nobody on the ship fits its role. The unlock is in
    // the event's own nodes, so any speaker will do: build the instance and play it.
    private static bool PlayDirectly(ConversationTemplate t)
    {
        SpeakerTemplate fit = null, any = null;
        foreach (var s in Resources.FindObjectsOfTypeAll<SpeakerTemplate>())
        {
            if (s == null) continue;
            any ??= s;
            if ((s.Tags ?? "").Contains("hayflick")) { fit = s; break; }
        }
        var who = fit ?? any;
        if (who == null) { Say("FAIL, no speaker loaded"); return false; }
        var cast = new Il2CppSystem.Collections.Generic.Dictionary<int, SpeakerTemplate>();
        foreach (var role in t.Roles) if (role != null) cast[role.Guid] = who;
        Say($"the game refused the event; playing it directly with speaker '{who.name}' in {cast.Count} role(s)");
        // Events.Play alone shows no screen (run 3p-20261231-203327).
        var ev = new ConversationInstance(t, cast, ConversationTriggerType.OperationOver);
        Menace.UI.UIManager.Get().OpenScreen(Menace.UI.Strategy.ConversationUIScreen.PREFAB_NAME,
            new Menace.UI.Strategy.OpenConversationUIScreenParams(ev, null).Cast<Menace.UI.IOpenScreenParams>(), false, false);
        return true;
    }

    private static void HostStep(float now)
    {
        int want = Math.Max(2, Plugin.SelfTestPlayers?.Value ?? 2) - 1;
        switch (_step)
        {
            case 0:   // the campaign the guests join with must have reached them first
                if (CoopNet.ClientCount < want) return;
                _step = 1; _at = now + 40f;
                return;
            case 1:
            {
                ConversationTemplate t = null;
                foreach (var c in ConversationTemplate.GetAll()) if (c != null && c.name == Event) { t = c; break; }
                if (t == null) { Say("FAIL, no such event"); _step = 4; return; }
                bool ok = StrategyState.Get().Events.TryCreateAndStartEvent(t, null, null) || PlayDirectly(t);
                Say($"host starts '{Event}': {ok}");
                _step = ok ? 2 : 4;
                _at = now + 4f;
                return;
            }
            case 2:
            {
                var p = ConversationSync.HostPresenter;
                if (p != null && p.IsConversationRunning()) { p.ProcessContinue(); return; }
                Say("host's event is over");
                _step = 3; _at = now + 40f;   // the sync, and the guest's load of it
                return;
            }
            case 3:
                _step = 4;
                Say("host goes on");
                return;
        }
    }
}
#endif
