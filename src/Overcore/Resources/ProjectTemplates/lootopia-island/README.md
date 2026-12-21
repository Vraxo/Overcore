# Lootopia Island

A playable slice of Lootopia assembled from the engine's gameplay layer. The scene is a
single `Player` object carrying `LootopiaIslandBuilder` and `LootopiaPlayerController`;
everything else — island, HUD, storm, pickups, network — is built by the builder in code.

## Run it

1. Start the Lootopia server (`npm run server` in a Lootopia checkout; it listens on
   `ws://127.0.0.1:4173/play`, the builder's default `ServerUrl` — change the property on
   the builder component to point elsewhere).
2. Run this project. You drop in at the island centre with the match live: the server
   adjudicates shots and storm ticks, remote players appear via the session adapter.

Offline (no server) still works: movement, firing against the three red practice dummies in
front of spawn, potions, and local storm damage all function; health/storm verdicts just
stay client-side, as in Lootopia's offline mode.

## Controls (Lootopia's)

| Input | Action |
| :--- | :--- |
| WASD | Move (camera-relative) |
| Mouse | Look (third-person camera) |
| Shift | Sprint |
| Ctrl | Crouch toggle — or slide while sprinting |
| Space | Jump |
| Right mouse | Aim (slower move, tighter camera) |
| Left mouse | Fire (potion slot: drink) |
| 1 / 2 / 3 | Rifle / shotgun / shield potion |
| R | Reload |
| E | Collect the pickup in reach |
| M | Toggle the minimap |

## What's in the world

- Flat island disc (88 m) with ocean, cone mountains (snowy Frosty Peaks at (36, −32)),
  and a deterministic scatter of trees and rocks — built from the analytic primitives.
- Lootopia's three pickups at their island spots: tactical ammo (0, 6) and (−30, −20),
  shield potion (29, 18), registered into the match at build time.
- The storm wall torus fed by the match's storm clock, match fog (`SceneFog` defaults),
  a sun light, and the full HUD + minimap (background is a plain authored panel; the
  storm ring is a square border graphic — see the minimap docs).

## Scope notes

- The island top is flat (y=0) — rolling Lootopia terrain is not reproduced; movement and
  the radius bound assume it. Figures are capsule primitives; drop the rig-prototype
  character in place of the capsule body if you want the animated mannequin (the session
  and `LootopiaRemoteAvatar` already expect an `Animator`-driven template).
- Weapon kick/dip animation hooks exist (`LootopiaMatch.Fired`/`Reloaded`) but the capsule
  gun here does not animate.
- No bots for offline play — the three dummies are static targets.
