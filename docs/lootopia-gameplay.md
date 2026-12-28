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
| `LootopiaMenu` | The Esc menu: a real pause (`Time.TimeScale` to zero, the look controller off), resume / settings / report rows, and a settings page turning look sensitivity and sound volume. |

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
the snapshot's flags and the movement measured between the positions they are drawn at). The bots wear it too, but only
once they are close enough to be looked at: see below.

## The playlist and the bots

A match is a **playlist**: `LootopiaPlaylist` with `Solo`, `Duos` and `Squads`, which is Lootopia's own picker. The
name promises teams and the game does not deliver them — in the browser build a playlist sizes the lobby and labels
the mode, and online it *is* the room (people who picked the same playlist share a match). The native build says the
same thing on the wire: `LootopiaOnline` sends the playlist as the room key of its `Connect`, and a server serving
another playlist turns the client away instead of dropping it into the wrong match — one room per server process,
because the engine's world is process-wide ([Netcode](netcode.md#rooms)).

Offline the playlist is a lobby size and a label — `LootopiaPlaylists` carries the label (`"DUOS · ZERO BUILD"`, on
the HUD) and the size (10/12/15) — because the only other player is you and every bot is against you. Online it is
also **sides**: `LootopiaTeams` groups player ids by the playlist's team size (one, two or four), the server's rules
refuse damage between team-mates, and a match is won by the last side standing rather than the last player. Nothing
about that needs a byte on the wire: the grouping is arithmetic on the id, so the server, every client and a replay
agree on who is with whom.

What a side *shows* is deliberately small, because this is a HUD-sized change rather than a team-shaped game: the
minimap marks team-mates in cyan and everybody else in red (grey once they have left), the feed says `TEAM-MATE` when
one of yours is eliminated or does the eliminating, and a round won by your side reads `VICTORY ROYALE` even if you
were not the one left standing.

The world says it too, in the same cyan: `LootopiaTeamMark` tints a team-mate's body toward the side colour at 45 % —
enough to answer "is that one of mine" across the island, not so much that the character becomes a silhouette — and
floats a small emissive dot over their head, which reads at ranges where a 45 % tint does not. Both are per avatar
because the component clones the materials it touches (`Material.Clone`); every remote avatar is otherwise a clone of
one template that shares the template's materials, so a tint without the clone would recolour the whole island. Your own
body is never marked, and offline there are no sides at all (`SelfId` zero), so the island's bots stay untinted. All
three colours live in one place, `LootopiaSideColours`, so the minimap and the world cannot disagree.

The count is a side's too: `LootopiaScore` prints `4 ALIVE · 2 DUOS` where it used to print `4 ALIVE`, because in duos
"3 LEFT" could be three players on one side or a pair and a stranger. The client counts the sides itself — a side is
arithmetic on the id, and the snapshot already says who is down — so there is no byte on the wire and no way for the
server and the HUD to disagree. Solo keeps the wording it always had.

Eliminated, you watch your own side: the server hands you the lowest-id team-mate still standing, and only when your
side is gone does it fall back to the chain of who eliminated whom. In duos and squads that is the body that can still
win the match for you, which is the one worth looking at.

Offline that size is the bot count. `LootopiaIslandBuilder` drops that many `LootopiaBotController`s on the island —
each one an `AIController` running the ported `updateBots` behaviour tree: sight from an `AIPerception`, legs from a
`NavMeshAgent`, aim inside 31 m, approach between 7–43 m at 3.1 m/s with a sine strafe, fire every 1.4–3.3 s when
cover allows at Lootopia's accuracy curve, and 8–15 shield-first damage. Each bot also carries a
`LootopiaTargetDummy` with `HideWhenDowned`, which is what makes it shootable by the same offline hit test the
practice dummies use and what takes it out of the world when it is eliminated.

The bots wear the player's character, which is four megabytes of skinned mesh imported per instance. Ten of those in the
first frame would be a second of frozen input, so a bot starts as the capsule and its `LootopiaRiggedAvatar` dresses it
the first time the camera is within `DressWithin` (90 m, `LootopiaAvatarDressing`) — and the imports are handed out one
per frame by `AvatarDressBudget`, so a wave of bots coming into range costs a frame each rather than all at once. The
solo island's ten are inside 90 m of the spawn at match start, so in practice the first ten frames dress them; a duel
across the island's 78 m bound never does. The capsule is the honest fallback under all of it: if the model is missing
or carries none of the clips the pose table names, the capsule is what stays, armed with the same rifle box the player
holds.

Online the bots are different animals, because a dedicated server has no navmesh bake, no client match and no
dummy hit test: `LootopiaServerBot` lives on the server and hands back the `PlayerCommand` a client would have sent —
nearest player not on its side, aim at their middle, close to within 31 m, strafe inside that, fire, reload. The
server's own rules judge those shots, so cover and lag compensation apply as they do to a person, and on a playlist
with sides the bots leave their team-mates alone. They do not take cover or loot, which is what the offline tree is
for.

The builder bakes the bots' **navigation mesh** at start, over the island disc only: the mountains are steeper than
the agent's slope limit, the ocean is a 500 m plane that would bake as the largest walkable surface in the game, and
the trees are scenery the movement rules let a player walk through — a navmesh that agreed with the colliders instead
of the rules would have bots routing around cover their target ignores. When the island gains real cover, the bake
gains it too. It is off by default (`Bots: 0`) because a test that builds an island wants the island; the template's
scene sets solo's ten.

## The Esc menu

Esc opens a menu that stops the match: the panel is a shade, `LOOTOPIA` and `ISLAND MENU` over `GAME MENU`, three
rows, and a footer line. Esc again resumes from either page, exactly as the browser build's handler does.

**The pause is the engine's.** `Time.TimeScale` goes to zero — frames still run, every delta is zero, physics stops
stepping — so the storm clock, the weapon cadence, the bots and the animation state all stop together without one
line of pause code in any of them. The player controller is disabled on top of that, because the look reads
`Input.MouseDelta` every frame without scaling by time and would otherwise turn the camera behind the panel. Closing
restores the scale that was there before, not a hard 1, so a menu opened over a slow-motion effect gives the
slow-motion back.

The rows are Lootopia's: `RESUME MATCH`, `SETTINGS ›`, `REPORT PLAYER ›`. The report row is a stub and says so in the
footer — `REPORTS ARE NOT CONNECTED IN THIS BUILD`, their wording — because reporting needs a lobby service that
neither game has. There is no `LEAVE MATCH` row: theirs loads the lobby, and a one-scene desktop template has nowhere
to go; quitting the window is the host's job, not a match's.

The settings page holds the two controls the browser build has, and they apply as they are turned:

| Control | Range | Step | Lands on |
| :--- | :--- | :--- | :--- |
| Look sensitivity | 0.5× – 2.0×, default 1.0× | 0.1 | `LootopiaPlayerController.MouseSensitivity`, as a multiplier of `DefaultMouseSensitivity` |
| Sound effects | 0% – 100%, default 70% | 5% | `AudioListener.Volume` |

The menu is driven by the keyboard — arrows select, left/right turn a setting, Enter activates — where theirs is
driven by the mouse. That is a deliberate difference: this engine's cursor lock is a window property and its UI has no
runtime hit-testing, so a pointer that is both free and aimed at a button is not something the template can promise;
keys behave the same in the editor and in a build. Sensitivity is stored as a multiplier rather than as radians per
pixel because that is what their slider shows (`1.0×`) and because an absolute would have to be re-based every time
the default moved.

## Deliberate scope

- **The menu has no `LEAVE MATCH`.** Theirs stops the game and shows the lobby; the template has one scene and no
  lobby, so the row is left out rather than made to pretend. What it does do is close over a result:
  `LootopiaMenu.CanPause` puts `CanOpen` down when the match is over — the server's `Over` phase online, the island's
  own `Finished` offline — and a menu that was open closes itself, so Esc cannot pause a match that has already been
  decided.
- **Bots share nothing but the clip set.** Each bot's avatar imports its own copy of the character, so a solo match
  parses ten copies of a four-megabyte model over its first ten frames. A shared parsed rig is the obvious next step —
  the model's clips are addressed by bone path precisely so that it can be — and it is a bigger change than dressing a
  bot: it means one skeleton driving several instances, which is where the test suite for it belongs.
- **Weapon viewmodels are future work on the rig** — `Reloaded`/`Fired` are the hooks where
  the kick/dip animation belongs; effects here cover flashes and tracers only.
