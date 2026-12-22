# Lootopia gameplay layer

The client rules of a Lootopia match, built on the
[networking adapter](networking.md): inventory and cadence, shield potions, the storm,
pickups, tracers, and a HUD — the numbers and feed texts of Lootopia's `combat.ts`,
`storm.ts` and `matchFlow.ts`, mirrored in C#. The server stays authoritative for health:
online shots are adjudicated by the Lootopia server, and the match mirrors its verdicts.

## Pieces

| Component | Job |
| :--- | :--- |
| `LootopiaMatch` | Weapon slots (0 rifle / 1 shotgun / 2 potion), cadence (140 ms / 650 ms), magazines and reserves, instant reload, potion use (+50 shield), eliminations, the storm clock (radius 56 → 12 from 65 s, shrinking every 48 s), pickup collection, and `Messaged` feed events with Lootopia's kinds and texts. |
| `LootopiaEffects` | 70 ms muzzle flashes and tracer ribbons for local fire (`Match.Fired`) and remote shots (`player-shot`), in Lootopia's colours. |
| `LootopiaStormWall` | The translucent cyan boundary torus, rebuilt when the radius moves &gt; 0.45 m (Lootopia's threshold), hovering at 0.35 m. Defaults to the lobby ring (58 m). |
| `Pickup` | The bobbing/spinning glowing drop (amber ammo, blue shield): faceted core, flat ring, point light. |
| `LootopiaHud` | Bars, ammo readout, feed line, hitmarker, damage flash, pickup prompt and storm warning, bound from `LootopiaMatch` to authored child UI graphics found by name. |

## Wiring a player

Put `LootopiaSession`, `LootopiaMatch` and `LootopiaEffects` on the local player object and
wire them in a controller script (the session's own fields — `LocalPlayer`, pose bools,
weapon — are yours to feed each frame as before):

```csharp
match.Session = session;
effects.Session = session;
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

Online, `TryFire` sends the shot (`SendShot` with Lootopia yaw/pitch derived from the
direction) and returns the resolved `LootopiaShotInfo` for your effects; the server decides
hits. Offline (no session), pass target dummies and the same call predicts with Lootopia's
aim test — nearest along-line within the weapon's hit radius (rifle 1.4 m hip / 1.05 m ADS,
67 m range; shotgun 2.5 / 2.1, 27 m) — applies damage straight to health (Lootopia's offline
quirk; the server absorbs shield first), and counts eliminations.

Storm: feed `LootopiaStormWall.Radius = match.StormRadius` and
`Minimap.StormCenter/StormRadius` from the match; outside the eye, offline play takes the
5-per-second shield-first ticks locally, online the server sends them as storm damage.
`match.OutsideStorm(pos)` answers for HUD warnings and AI.

Pickups: author `Pickup` objects at Lootopia's spots — ammo at (0, 6) and (−30, −20), shield
potion at (29, 18) — register them (`match.Pickups.Add(...)`), collect with
`match.TryCollectPickup(playerPosition)` (3.1 m, Lootopia's refusals when shotgun reserve
hits its 48 cap or the potion pouch its 2), and prompt with
`match.NearestAvailablePickup(...)` / `LootopiaHud.PickupPrompt(...)`.

Events: `Messaged(kind, text)` mirrors Lootopia's HUD feed (`hit`, `elim`, `damage`,
`reload`, `storm` — e.g. `RELOADED`, `SHIELD +50`, `STORM EYE SHRINKING`,
`HIT BY A PLAYER · 26`), plus `Fired`, `HitConfirmed` (offline), `Damaged`, `MatchFinished`,
`Reloaded` (weapon-dip hook) and `Notice`.

## The Lootopia template

The **Lootopia** project template assembles all of the above into a running scene:
one `Player` object with `LootopiaIslandBuilder` (builds terrain/props/pickups/storm/fog/
HUD/minimap in code, adds session+match+effects and a `NetworkManager` aimed at
`ws://127.0.0.1:4173/play`), `LootopiaPlayerController` (third-person camera, Lootopia
movement tiers — walk 8 / sprint 12.5 / ADS 4.2 / crouch 3.8 / slide 14.5 m/s, jump 8.8
under gravity 22, island bound 78 m — firing through the match along the camera, and
feeding the minimap markers and storm wall from session/match state), and
`LootopiaRiggedAvatar` (imports the bundled CC0 UAL mannequin, hides the builder's capsule
Body/Gun, and poses the mannequin from the controller's velocity sector and camera aim —
`BlendTree2D` locomotion plus the aim.ts `RigBuilder` rig, docs/rigging.md §5). Controls:
WASD + mouse, Shift sprint, Ctrl crouch/slide, Space jump, RMB aim, LMB fire, R reload,
1/2/3 weapons, E pickup, M map. Offline it still works against the builder's three practice
dummies. The island top is flat; the player figure is the imported mannequin and the
dummies remain capsule primitives. See the template README for scope notes.

## Deliberate scope

- **Bots/AI are not included.** Lootopia's offline bots need pathing/aim AI this layer does
  not invent; offline prediction takes caller-supplied `LootopiaTarget`s instead.
- **Loot is client-local**, as in Lootopia: the server has no loot entities, pickup state is
  not synchronized, and potion shield is a client mirror (the server's shield stays its own).
- **Weapon viewmodels are future work on the rig** — `Reloaded`/`Fired` are the hooks where
  the kick/dip animation belongs; effects here cover flashes and tracers only.
