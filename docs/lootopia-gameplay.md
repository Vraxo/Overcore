# Lootopia gameplay layer

The rules of a Lootopia match: inventory and cadence, shield potions, the storm, pickups, tracers, and a HUD —
the numbers and feed texts of Lootopia's `combat.ts`, `storm.ts` and `matchFlow.ts`, mirrored in C#. What follows is
the offline match. On a server, `OvercoreServer` judges combat instead; see [Netcode](netcode.md).

## Pieces

| Component | Job |
| :--- | :--- |
| `LootopiaMatch` | Weapon slots (0 rifle / 1 shotgun / 2 potion), cadence (140 ms / 650 ms), magazines and reserves, instant reload, potion use (+50 shield), eliminations, the storm clock (radius 56 → 12 from 65 s, shrinking every 48 s), pickup collection, and `Messaged` feed events with Lootopia's kinds and texts. |
| `LootopiaEffects` | 70 ms muzzle flashes and tracer ribbons for local fire (`Match.Fired`) and other players' shots, in Lootopia's colours. |
| `LootopiaStormWall` | The translucent cyan boundary torus, rebuilt when the radius moves &gt; 0.45 m (Lootopia's threshold), hovering at 0.35 m. Defaults to the lobby ring (58 m). |
| `Pickup` | The bobbing/spinning glowing drop (amber ammo, blue shield): faceted core, flat ring, point light. |
| `LootopiaHud` | Bars, ammo readout, feed line, hitmarker, damage flash, pickup prompt and storm warning, bound from `LootopiaMatch` to authored child UI graphics found by name. |

## Wiring a player

Put `LootopiaMatch` and `LootopiaEffects` on the local player object and wire them in a controller script:

```csharp
effects.Match = match;
hud.Match = match;
match.StartMatch();            // resets inventory, storm, and every registered pickup
```

Firing is your controller's aim math calling into the rules:

```csharp
Vector3 eye = cameraPosition;
Vector3 dir = cameraForward;
Vector3 muzzle = rigMuzzleWorldPosition;   // or eye + dir * 0.8
match.TryFire(eye, dir, muzzle, aiming: Input.IsAimHeld());
```

Pass target dummies and the call resolves them with Lootopia's aim test — nearest along-line within the weapon's hit
radius (rifle 1.4 m hip / 1.05 m ADS, 67 m range; shotgun 2.5 / 2.1, 27 m) — applies damage straight to health
(Lootopia's offline quirk), and counts eliminations.

Storm: feed `LootopiaStormWall.Radius = match.StormRadius` and
`Minimap.StormCenter/StormRadius` from the match; outside the eye, the player takes 5-per-second shield-first
ticks.
`match.OutsideStorm(pos)` answers for HUD warnings and AI.

Pickups: author `Pickup` objects at Lootopia's spots — ammo at (0, 6) and (−30, −20), shield
potion at (29, 18) — register them (`match.Pickups.Add(...)`), collect with
`match.TryCollectPickup(playerPosition)` (3.1 m, Lootopia's refusals when shotgun reserve
hits its 48 cap or the potion pouch its 2), and prompt with
`match.NearestAvailablePickup(...)` / `LootopiaHud.PickupPrompt(...)`.

Events: `Messaged(kind, text)` mirrors Lootopia's HUD feed (`hit`, `elim`, `damage`,
`reload`, `storm` — e.g. `RELOADED`, `SHIELD +50`, `STORM EYE SHRINKING`,
`HIT BY A PLAYER · 26`), plus `Fired`, `HitConfirmed`, `Damaged`, `MatchFinished` and
`Reloaded` (weapon-dip hook).

## The Lootopia template

The **Lootopia** project template assembles all of the above into a running scene:
one `Player` object with `LootopiaIslandBuilder` (builds terrain/props/pickups/storm/fog/
HUD/minimap in code, adds match+effects), `LootopiaPlayerController` (third-person camera, Lootopia
movement tiers — walk 8 / sprint 12.5 / ADS 4.2 / crouch 3.8 / slide 14.5 m/s, jump 8.8
under gravity 22, island bound 78 m — firing through the match along the camera, and
feeding the minimap markers and storm wall from match state), and
`LootopiaRiggedAvatar` (imports the bundled CC0 armed UAL character, hides the builder's
capsule Body, re-parents its Gun onto the model's `weapon_socket`, and plays the clip its
situation calls for — `LootopiaAvatarClips`, which is Lootopia's `clips.ts` verbatim:
idle, the eight-way walk ring, run, sprint, crouch idle/walk, slide, jump and fall, with
that file's crossfade lengths). The clips bake the rifle hold, so nothing poses a bone per
frame; the engine's aim.ts rig remains for un-armed clips and is off by default
(`LootopiaRiggedAvatar.AimRig`, docs/rigging.md §5). Controls:
WASD + mouse, Shift sprint, Ctrl crouch/slide, Space jump, RMB aim, LMB fire, R reload,
1/2/3 weapons, E pickup, M map. Offline the island is populated with bots (below) and still has the builder's three
practice dummies. The island top is flat; the player figure is the imported character, the dummies remain capsule
primitives,
and in an online match the other players' avatars wear the same character (`LootopiaRemoteActor` animates them from
the snapshot's flags and the movement measured between the positions they are drawn at). See the template README for
scope notes.

## The playlist and the bots

A match is a **playlist**: `LootopiaPlaylist` with `Solo`, `Duos` and `Squads`, which is Lootopia's own picker. The
name promises teams and the game does not deliver them — in the browser build a playlist sizes the lobby and labels
the mode, and online it *is* the room (people who picked the same playlist share a match). There is no friendly fire
and no team scoring to copy, so none is invented here: `LootopiaPlaylists` carries the label (`"DUOS · ZERO BUILD"`,
on the HUD) and the lobby size (10/12/15).

Offline that size is the bot count. `LootopiaIslandBuilder` drops that many `LootopiaBotController`s on the island —
each one an `AIController` running the ported `updateBots` behaviour tree: sight from an `AIPerception`, legs from a
`NavMeshAgent`, aim inside 31 m, approach between 7–43 m at 3.1 m/s with a sine strafe, fire every 1.4–3.3 s when
cover allows at Lootopia's accuracy curve, and 8–15 shield-first damage. Each bot also carries a
`LootopiaTargetDummy` with `HideWhenDowned`, which is what makes it shootable by the same offline hit test the
practice dummies use and what takes it out of the world when it is eliminated.

The builder bakes the bots' **navigation mesh** at start, over the island disc only: the mountains are steeper than
the agent's slope limit, the ocean is a 500 m plane that would bake as the largest walkable surface in the game, and
the trees are scenery the movement rules let a player walk through — a navmesh that agreed with the colliders instead
of the rules would have bots routing around cover their target ignores. When the island gains real cover, the bake
gains it too. It is off by default (`Bots: 0`) because a test that builds an island wants the island; the template's
scene sets solo's ten.

## Deliberate scope

- **Bots are capsules.** They are Lootopia's bots by behaviour and by number, but they wear the fallback body: ten
  rigged avatars would be ten imports of the character model at start (`LootopiaRiggedAvatar`'s remarks say why each
  avatar imports its own), and the bots' job is to be shot at rather than to be looked at.
- **Weapon viewmodels are future work on the rig** — `Reloaded`/`Fired` are the hooks where
  the kick/dip animation belongs; effects here cover flashes and tracers only.
