// Battle settings, v1 -- copy this file into your mod unchanged.
// Spec: _CoopModDev\DeveloperDocs\13-BATTLE-SETTINGS.md
//
// Publishes settings that change a battle, so co-op can tell two players that
// theirs differ. Needs nothing: without co-op the list is simply never read.
//
//   BattleSettings.Publish("Menace Monolith", "MartyrChance", () => MartyrChance.Value);
//
// Once per setting, in OnInitializeMelon, after its CreateEntry.
namespace MenaceShared
{
    internal static class BattleSettings
    {
        private const string Slot = "Menace.BattleSettings.v1";

        internal static void Publish(string mod, string setting, System.Func<object> value)
        {
            // Every copy of this file shares one list through the AppDomain, so it
            // holds only .NET's own types: two mods never share a type of ours.
            var domain = System.AppDomain.CurrentDomain;
            lock (domain)
            {
                var list = domain.GetData(Slot) as System.Collections.Generic.Dictionary<string, System.Func<string>>;
                if (list == null) domain.SetData(Slot, list = new System.Collections.Generic.Dictionary<string, System.Func<string>>());
                // Invariant: 0.5 must not read "0,5" on a German PC.
                list[mod + ": " + setting] = () => System.Convert.ToString(value(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }
}
