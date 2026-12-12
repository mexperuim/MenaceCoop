# 13 - Battle settings: telling two players that theirs differ

Status: v1, 2026-12-11. The helper is ready to copy. Co-op's side is **not built yet**; it
comes in the version after v5.4.0. Publishing early is harmless.

## Why

Every machine simulates its own battle. A mod setting that changes a battle (a chance, a
limit, a range) must be equal on every PC, or something happens on one screen only. Co-op
already compares mod names, versions and files, but not settings.

## For a mod that has such settings

1. Copy [BattleSettings/BattleSettings.cs](BattleSettings/BattleSettings.cs) into the mod, unchanged.
2. In `OnInitializeMelon`, after the `CreateEntry` calls, once per setting:

```csharp
MenaceShared.BattleSettings.Publish("Menace Monolith", "MartyrChance", () => MartyrChance.Value);
```

- **Mod** is the name players know. **Setting** is the name in `MelonPreferences.cfg`, because
  that is where the player will go to change it.
- Publish the value the battle really uses. If the code clamps it, publish the clamped value.
- Publish only what changes a battle's outcome. Not looks, volume, keys or `Dev*` settings:
  every needless one is a false warning.
- A setting that must match is not enough on its own: the random roll it is compared with must
  also be the same on both PCs (from the mission seed, not `new Random()`).

No reference to co-op, no load order, no effect without co-op.

## The format

`AppDomain.CurrentDomain.GetData("Menace.BattleSettings.v1")` is a
`Dictionary<string, Func<string>>`, or null when no mod has published. Key: `"<mod>: <setting>"`.
The function returns the current value as culture-independent text. Use `lock` on
`AppDomain.CurrentDomain` while reading or writing the list.

v1 never changes. Anything incompatible gets a new slot name, and co-op reads both.

## What co-op does with it (to build)

- On connect, both sides read their list and send it in the "hello", as a new optional field.
  A function that throws is logged and left out.
- Each side compares the settings **both** sent, as exact text. A setting only one side has is
  logged, not shown: the mod list check already names a missing or different mod.
- If one differs, every affected player sees it on screen, with both values:
  `DIFFERENT SETTINGS -- battles may not match. Menace Monolith: MartyrChance (you 33, partner 100)`
- A partner without the field (older co-op) is logged as "cannot compare", never as a match.
- It only warns. It never blocks, and never changes a value.
- Compared on connect only. After changing a setting, reconnect.
