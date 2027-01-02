# MenaceCoop v5.6.6 (MelonLoader)

Co-op for 2 to 4 players in MENACE (requires game v0.8.0 or later). One player hosts,
the others join; the squads are split between you and you fight each mission together.

**Make sure everyone is in the lobby before starting a mission.** See Known limitations.

## What's new in v5.6.6
Everyone in the session must update.
- Added: The mod remembers who plays which squad leader. Adding or removing a leader, or leaving the briefing and coming back, keeps everybody's squads; only a new leader gets a player (the one with the fewest squads), and the host can change it as before. The host's PC keeps the list, so it is still there next time you play together. Your save is not touched.
- Fixed: With three or four players, a player could end a unit's turn while it was another player's turn. The turn then went to a player who could not act, with an hourglass, until somebody else ended a unit. END TURN now only works when it is your turn.
- Fixed: A joined player's vehicle that was disabled by an enemy hit could keep the turn for good: nobody could end it, and only hosting again helped.
- Fixed: A player could be left on the mission select when the host opened the briefing, if they clicked at that moment.
- Fixed: When a player joined or rejoined a running battle, cover that had appeared during the battle was missing on their PC ("MAPS DIFFER"). They now get the host's cover.
- Fixed: The health bar of an enemy shot by another player could show the old value until you pointed at the enemy.

## What's new in v5.6.5
Everyone in the session must update.
- Fixed: Loading back into a saved battle while the host was alone could bring other enemies than the battle had. The same could happen to a player who joined a battle that the host had started alone.
- Fixed: An airdropped squad could have a different number of soldiers on each PC.
- Fixed: Damage and kills of a squad were only counted right on the PC of the player who controls it, so the mission result differed and the host saved wrong numbers.
- Fixed: A crew that got out of its truck could be put back inside on the other PC.
- Fixed: Armour worn down by a hit could differ between PCs.
- Fixed: A player who came back while the host was still loading the battle could get a wrong message that their last order did not count.

## What's new in v5.6.4
Everyone in the session must update.
- Changed: Friendly fire by a joined player now counts. Until now, when a joined player hit one of the players' own squads, the damage was lost on every PC. Take care where you aim.
- Fixed: The battle could stand still for up to 3 minutes when a player's own shot broke the morale of their own squad.
- Fixed: Turning a vehicle on the spot: clicking a tile, cancelling and clicking it again could turn the vehicle on the other PCs and take its action points there.
- Fixed: A squad that lost morale, recovered and lost the same amount again kept the higher morale on the other PC until the next resync.
- Fixed: Suppression could be off by 1 between PCs and cause a short resync.

## What's new in v5.6.3
Everyone in the session must update.
- Fixed: A strafing attack over several tiles (minigun) by one player caused errors on the other players' PCs and was not shown there. All PCs now get every tile of the attack.

## What's new in v5.6.2
Everyone in the session must update.
- Fixed: The battle could stand still for up to 3 minutes when enemy fire broke the morale of another player's squad that was already wavering. The squad now panics on both PCs and the turn goes on.
- Fixed: A building destroyed by one player was missing from the other player's mission result. Both PCs now count it.
- Fixed: On a PC that loads a battle slowly, the first enemy orders could be lost, and the battles drifted apart until the next resync.
- Fixed: A unit that had just started to move could be put back on its old tile on the other PC for a moment.

## What's new in v5.6.1
Everyone in the session must update.
- Fixed: After a squad died for good, orders and health could go to the wrong squad, or orders were lost.
- Fixed: A downed squad now bleeds out after the same number of rounds on every PC.
- Fixed: After FIX DESYNC or a rejoin, orders given before the reload are no longer carried out on the new board.
- Fixed: After FIX DESYNC or a rejoin, a player whose PC loads slowly could get an empty battle and a lost mission, and the others waited for that player without end.
- Fixed: When the only squads left were panicked and belonged to a joined player, the battle stood still for minutes. In most cases it now goes on at once.
- Fixed: A battle stuck on an enemy or allied turn (PASS TURN grey for everybody) now moves on by itself: the host ends the stuck turn after the stall time in the settings (3 minutes by default).
- Health jumping back for a moment after a hit should no longer happen: an older state from the host is now ignored. We could not make it happen on purpose, so tell us if you still see it.
- Fixed: Enemy squads that had just left a truck could have more action points on one PC than on another.
- Fixed: Cover destroyed on the host's PC is now removed on the other players' PCs at the same moment.
- Fixed: Fewer false desync alarms: maps are compared only for the same round, and never while a unit is dying.

## What's new in v5.6.0
Everyone in the session must update.
- Added: **Look around as a guest.** Between missions a guest can open Squads, the perk trees and O.C.I. with **Look around (view only)** in the Co-op panel. It is view only: every button that would change the campaign does nothing. It ends when you turn it off, or when the host starts a mission or an event.
- Fixed: Log sharing: a "yes" now counts only on the PC it was given on. Before, a copied settings file could carry one player's yes to a friend's PC, and that log was shared without asking. If you had said yes, you are asked once more.
- Fixed: The host's "one player at a time" setting now holds for everyone in the session. If it differed between PCs, they could show different players as acting.
- Fixed: A name changed in a settings menu or in the settings file now reaches the other players too.
- Fixed: After FIX DESYNC or a rejoin, a player could load forever if a drone had been deployed earlier in the battle and its squad had died since, or if the deployment placed nothing.
- Fixed: STOP WAITING at the start of a mission: the turn no longer goes to the player who is still loading. They are brought into the battle properly when they are ready.
- Fixed: A player whose reload failed twice no longer gets the turn; their squads sit out until they are brought back in with FIX DESYNC.
- Fixed: While the host resumed a saved battle, the other player could briefly see a "Round desync" banner.
- Fixed: A unit can no longer board something that does not take passengers when the players' boards differ.
- Fixed: The host refuses messages that only a host may send, so a faulty or altered game cannot change the session.

## What's new in v5.5.8
Everyone in the session must update.
- Added: shared logs. With your permission each game sends its co-op log to the other
  players, so one bug report covers every PC. Private details are masked first.
- Added: **SAVE BUG REPORT** in the Co-op panel puts those logs into one zip file.
- Added: the log now records whose turn each PC thinks it is, every resync and every
  refused order.
- Fixed (3-4 players): after FIX DESYNC or a rejoin the battle goes on only when every
  player being reloaded is in.
- Fixed: a player who drops and rejoins always gets their own squads and place back.
- Fixed: after STOP WAITING the others play on: the turn no longer goes to the player who is still loading, and their squads sit out until they are in.
- Fixed: two players pressing FIX DESYNC at the same time could leave one paused for good.
- Fixed: a failed reload is tried once more by itself, and a slow PC is no longer given up
  on after a fixed time.
- Fixed: FIX DESYNC also works when the players' maps differ.
- Changed: in-game settings menus no longer list the developer settings, the install id
  and the settings version.

## What's new in v5.5.6
Tested on MENACE v0.8.2. **Everyone in the session must update:** players on different mod versions are refused.
- Fixed: when the battle ended for one player a few seconds before the other, late shots and moves could still play on the finished battle and open the game's red error window. They are now ignored for both players.
- Fixed: when the host resumes a saved battle from inside another battle, the units of the old battle stop properly. They could cause errors while loading.

## What's new in v5.5.5
Tested on MENACE v0.8.2. **Everyone in the session must update:** players on different mod versions are refused.
- Fixed: after resuming a saved battle, the joining player has the same enemies as the host, also the ones that arrived later or had left their trucks.
- Fixed: ship support that was still on its way when you saved a battle now arrives for both players after resuming.

## What's new in v5.5.4
- Updated for MENACE v0.8.2: the game removed the setting "End turn on selecting unit", so co-op no longer uses it.

## What's new in v5.5.3
Tested on MENACE v0.8.1. **Everyone in the session must update:** players on different mod versions are refused.
- Fixed: joining a battle that is already running could open the game's red error window, and soldiers of an enemy squad could stand inside each other on the joining player's screen.

## What's new in v5.5.2
Tested on MENACE v0.8.1. **Everyone in the session must update:** players on different mod versions are refused.
- Fixed: after joining a battle that is already running, the joining player has the same enemies as the host. Before, crews that had left their trucks could be mixed up, and crews in buildings could end up in the wrong building.
- Fixed: autocannon shrapnel could hurt a squad twice on the joining player's screen, so a soldier could be dead there and alive for the host.

## What's new in v5.5.1
Tested on MENACE v0.8.1. **Everyone in the session must update:** 5.5.1 and 5.5.0 refuse each other.
- Changed: the sound when it becomes your turn is now off by default, also if you already used 5.5.0. Switch it on with **Sound when it is your turn** in the co-op panel, under **Banners and sound**.
- Improved: switches in the co-op panel are saved the moment you press them.

## What's new in v5.5.0
Tested on MENACE v0.8.1. **Everyone in the session must update:** players on different mod versions are refused.
- Fixed: items could be duplicated when two players changed equipment during mission planning. If both pick the last one, the host's game decides; the other player gets a message.
- Fixed: both players now see the same equipment. New items, vouchers and leaders reach the joining player at once.
- Fixed: the joining player saw promotion points and O.C.I. components counted twice.
- Fixed: after squads were lost, the joining player's evacuation counter could be wrong. It now shows the host's number.
- Improved: loading the next mission after a battle should give the joining player fewer errors. The game's error window can still open: close it and play on.
- Added: a sound when it becomes your turn. Switch it off with **Sound when it is your turn** in the co-op panel.

## What's new in v5.4.2
Tested on MENACE v0.8.1. Everyone in the session must update.
- Fixed: a friend could stay stuck on "connecting" after entering the Steam lobby if their PC had been on for more than 24 days. Shutting Windows down does not always reset that time; a restart does.
- Fixed: a friend whose connection dropped could stay stuck on "connecting" for ever. They now reconnect by themselves.
- Added: if Steam cannot connect two PCs, the co-op panel now shows Steam's reason, and the mod keeps trying.

## What's new in v5.4.1
Tested on MENACE v0.8.1. **Everyone in the session must update:** this version and older ones
build different maps.
- Fixed: players got different maps when the host opened mission planning before hosting.
  Rocks and cover stood in other places on each screen, and enemies could be inside a rock.
- Changed: players on different MENACE versions can no longer play together. The connection
  is refused and both players see a message naming both versions.
- Fixed: after rejoining a battle, trees and rocks flattened by a vehicle no longer still
  stand on the rejoining player's screen.
- Fixed: a rock or other object destroyed in battle could stay standing on the other
  player's screen.
- Changed: players with different versions of this mod are refused too, with a message that
  says who must update. To connect anyway, both players turn on **Allow different mod
  versions** in the co-op panel (off by default). You can then get different maps.
- Added: a red message on screen if the maps still differ.

## What's new in v5.4.0
Requires MENACE v0.8.0. Everyone in the session must update.
- Fixed: co-op on game v0.8.0 (mission start, shared ship support uses).
- Fixed: with an older campaign, a joining player now continues through the game's new
  "legacy savegame" notice automatically instead of being offered a new game.

## What's new in v5.3.2
Requires MENACE v0.7.18. Everyone in the session must update.
- Fixed: vehicle module damage (engine, weapons, fires, crew) now shows for every player.
- Fixed: a joining player's panicked squad could stay panicked for many turns.
- Fixed: a panicked squad now runs from the nearest enemy before it recovers.
- Fixed: a rally that ends a panic now returns the squad's action points for every player.
- Fixed: PASS TURN by a joining player could leave the other player waiting on an hourglass.

## What's new in v5.3.1
Requires MENACE v0.7.18. Everyone in the session must update.
- Fixed: co-op on game v0.7.18. If you use MenaceIntroSkip, update it to 2.5.1 (2.5.0
  stops saves loading from the title screen on v0.7.18).
- Fixed: a joining player could be thrown out at mission start, or enter with no bottom
  panel, over a slow connection. Mission start now waits for every player to load.
- Fixed: perk counterattacks now play on every player's screen.
- Fixed: errors on a joining player's result screen after a battle.
- Fixed: in a new campaign, the host's starting squad leaders now reach every player.
- Added: STOP WAITING FOR PLAYERS (host), for a player whose game never finishes loading.
- Added: the workshop is shared like the black market: everyone sees it, the host assembles.

## What's new in v5.3.0
Requires MENACE v0.7.17. Everyone in the session must update.
- Fixed: a squad that broke and fled could hang the turn for everyone.
- Fixed: a host crash when a unit died with no attacker.
- Fixed: joining players' kills now count after the mission.
- Fixed: status effects, vehicle module damage and buildings destroyed with a squad
  inside now show the same for everyone.
- Fixed: the workshop now appears for joining players after the workshop event.
- Fixed: enemy positions, garrisons and arriving trucks drifting on joining players'
  screens.

## What's new in v5.2.0
Requires MENACE v0.7.17. Everyone in the session must update.
- Fixed: co-op on game v0.7.17.
- Fixed: a vehicle turned at the end of its own move kept its old facing on the other
  players' screens.
- Fixed: a player's game could end another player's unit's turn at the start of a
  round, so that unit's next move was refused on that machine.

## What's new in v5.1.0
Everyone in the session must update.
- Added (EXPERIMENTAL): Steam lobbies. **Host (Steam)** opens a lobby; friends join by invite or from the
  Steam friends list, and the connection is made automatically. Typing Steam IDs is no
  longer needed (it still works).
- Added: **INVITE FRIENDS (Steam)** button for the host, and a **JOIN** button in the panel
  for each friend who is hosting.
- Fixed: a player who left a Steam session and joined again while the host stayed up could
  be left half-connected.
- Changed: a message Steam refuses to send is now reported in the log instead of being
  dropped silently.

Steam lobbies are new and experimental. If a lobby does not connect you, use the Steam ID
fallback or direct IP (see Connecting), and please send both players'
`MelonLoader\Latest.log`.

## What's new in v5.0.1
Everyone in the session must update.
- Fixed: a mission-objective object (eggs, supplies, landing ships) destroyed by the host
  could disappear without the kill being counted, so the mission could not be completed.
- Fixed: when the host pressed PASS TURN TO PARTNER without ending a unit, a player who
  had just ended a unit's turn could be left on the hourglass.
- Changed: automatic desync repair no longer moves a player's own units back or brings
  dead units back. The full restore now only runs when a player presses FIX DESYNC.

## What's new in v5.0.0
- Added: up to 4 players (host plus up to three others). Squads are split evenly.
- Added: a player who drops or crashes mid-battle can rejoin. While they are away their
  units are played automatically (needs MenaceAutoCombat) and are handed back on return.
  Everyone is paused while they load back in and resumes together.
- Changed: the host decides the fog of war, so every player sees the same units.
- Fixed: mission loot is the host's on every result screen.
- Fixed: a fleeing enemy could escape on one machine only.
- Fixed: destroyed vehicles' wrecks and destroyed buildings were missing after a rejoin.
- Fixed: hosting with no one connected stopped enemies from moving.

v4.0.0 was the first MelonLoader release. v3.14.0 was the last BepInEx build; the two
cannot be installed together, and settings do not carry over from BepInEx.

---

## Install

1. Both players need **MelonLoader** (the MENACE Modkit / Menace Mod Manager installs it).
2. Put `MenaceCoop.dll` directly in the game's `Mods\` folder -- `Mods\MenaceCoop.dll`.
   Not in a subfolder: MelonLoader does not load a DLL one folder deep.
3. Both players must run the **same MenaceCoop version** and the same content mods. A
   different MenaceCoop version is refused when you connect. The mod also compares
   both players' mod lists and tells you what differs.
4. Co-op does not skip the intro video. To skip it, install **MenaceIntroSkip 2.3.0 or
   newer** -- older versions stand down whenever co-op is installed, so with them the
   intro still plays.

Uninstall: delete `Mods\MenaceCoop.dll`. To reset settings, delete the `[MenaceCoop]`,
`[MenaceCoop_Network]`, `[MenaceCoop_UI]` and `[MenaceCoop_Dev]` sections from
`UserData\MelonPreferences.cfg` (that file is shared with your other mods -- do not
delete the whole file).

## Connecting

Use the **co-op panel** in game:

- **Over Steam:** the host presses **Host (Steam)**. That opens a Steam lobby (friends
  only). Players then get in any of these ways, and are connected automatically:
  - the host presses **INVITE FRIENDS (Steam)** (needs the Steam overlay), or invites from
    the Steam friends list, and the friend accepts -- this also starts the game for a
    friend who does not have it running;
  - the friend picks **Join Game** on the host in their Steam friends list;
  - the friend opens the co-op panel and presses **JOIN <host's name> (Steam)**, or
    **Join (Steam)** with **Partner ID** left empty.

  An invite is not followed while you are already connected to a session: press
  **Disconnect** first.
- **Over Steam, by ID (fallback):** the panel shows **Your Steam ID** (hover to reveal).
  The host types the other players' IDs into **Partner ID** (comma separated) and presses
  **Host (Steam)**; each other player types the host's ID and presses **Join (Steam)**.
- **Direct IP / VPN (e.g. Tailscale):** both players need the same **Password**
  (required). The **host** types a password of their choice into **Password** -- or
  presses **NEW CODE** for a random one (pressing **Host (direct IP)** with the field
  empty also makes one) -- then presses **COPY** and pastes it to the partner (or
  **SHOW** and reads it out). The **guest** enters the **host's** password -- case,
  spaces and dashes do not matter. The host presses **Host (direct IP)**; the guest enters the host's address in
  **Host IP** (and **Port**, default 27555, which must be reachable on the host) and
  presses **Join (direct IP)**. The password is never sent over the network, and the
  connection is encrypted. Anyone without it is refused. If you type your own
  instead, do not use a password you use anywhere else.
- **Disconnect** ends the session.

The same values are saved in `UserData\MelonPreferences.cfg`, section
`[MenaceCoop_Network]` (`Mode`, `PartnerSteamId`, `HostAddress`, `Port`,
`SessionPassword`). The password is stored there in plain text, on your own machine.

The host runs the campaign. The guest is brought into the same battle from the host's
save automatically.

---

## Features

### Playing together
- **Squads are split between you.** You command your squads, your partner commands
  theirs; neither can move or end the turn of the other's units.
- **Choosing who commands which squad (host).** During mission planning, open the
  co-op panel and scroll to **SQUAD ASSIGNMENT** at the bottom. Each deployed squad is
  listed with a button in its commander's colour; **click it to hand that squad to the
  next player**. Keep clicking to cycle through the players. Everyone else sees the
  choice live. A player left with no squad is shown as SPECTATOR. The split is fixed
  when the battle starts.
- **Squad size is the host's.** Adding or removing soldiers in a squad happens on the
  host's planning screen, and everyone sees it live. During planning you can still
  **change your own squads' loadouts** and **deploy them where you like**.
- **HOST / GUEST labels** above units show whose is whose (toggle in the co-op panel).
- **Your partner's cursor** shows on your screen; their planned move line can be shown
  too. Each can be turned off in the `[MenaceCoop]` section
  (`ShowPartnerCursor`, `ShowPartnerLine`).

### Taking turns
- One player acts at a time; when you have nothing left to move, your partner gets the
  turn. A banner shows whose turn it is. You can also have a sound when it becomes yours
  (off by default; switch it on in the co-op panel).
- While the enemy is acting, nobody can give orders: the guest sees "Hold on -- the
  enemy is acting" until it finishes.
- **PASS TURN TO PARTNER** hands over whenever you like.
- No timer decides whose turn it is -- take as long as you need.

### Auto combat
- Needs the separate **MenaceAutoCombat** mod (both players). With it installed,
  **"Auto combat (your squads)"** in the co-op panel turns it on and off; it only ever
  commands your own units and steps back the moment you touch anything.
- Without it, that button is greyed out and tells you the mod is needed.

### Staying in sync
- Positions, hitpoints and turn state are checked continuously and corrected from the
  host without interrupting play.
- **FIX DESYNC** reloads the guest into the host's current battle (about 20 seconds).
- **Rejoining:** a guest who disconnects mid-battle can reconnect and is brought back in.
- **SAVE BATTLE STATE / RESUME SAVED BATTLE** (host) saves a battle in progress and
  resumes it later with the guest.
- Ship support (strikes, supply drops, turrets, airdropped troops) is shared from one
  pool and appears for both players.
- Skybot drones: deploying and commanding them is synchronised for both players.

---

## Known limitations

- **Make sure everyone is in the lobby before starting a mission.** It is still the
  safest way. Joining a running battle now gives you the host's enemies, also the ones in
  buildings and trucks, but this was only tested with two games on one PC.
- The game's error window can open when you abandon a battle or when the next mission loads. Close it and play on.
- After joining or rejoining mid-battle, **dead enemies' bodies may not show** on the
  joining player's screen (cosmetic -- they are dead everywhere).
- **Delayed ship support** (turrets, airdrops) that is still inbound during a FIX DESYNC or
  a rejoin should now arrive, but this was only confirmed for a resumed saved battle.
- Resuming a saved battle was tested with two players, not with three or four.
- Small corrections to an enemy's facing, stance or morale are logged a few times per
  round. They are not visible in play.
- Most testing has been two copies of the game on one machine. Play over real network
  latency has had less coverage; reports are welcome.

## Reporting a problem

Open the Co-op panel and press **SAVE BUG REPORT** (LOGS AND BUG REPORTS). It makes one
`bug-report-<time>.zip` in `UserData\MenaceCoop_Logs\` with your log and the logs the
other players share. Attach that file, and say who was acting and what each player saw.

**Shared logs.** The first time you play with others the mod asks whether to share your
co-op log with the players in that session. Nothing is sent until you choose, and you can
change it any time in the same part of the panel. Passwords, IP addresses, Steam IDs,
e-mail addresses, your Windows user name and your PC's name are masked before anything is
sent. Player names are not masked. The log goes only to the games in your session.

If somebody does not share, attach **`MelonLoader\Latest.log`** from their PC too. That
file is not masked.
