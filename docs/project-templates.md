# Project templates and samples

The project launchers offer a small built-in library of projects. Pick **Blank project**, **3D starter**, **UI showcase**, or **Lootopia** when creating a project.

- **Blank project** creates the same clean workspace as before, with an empty start scene.
- **3D starter** opens a lit built-in cube scene. It has no imported assets or network dependencies.
- **UI showcase** opens a responsive Canvas with an interactive button, a keyboard-editable input field, and Arabic/Persian text to exercise the bundled font fallback and RTL layout.
- **Lootopia** opens a playable island whose player is the rigged Lootopia mannequin: one Player object whose `LootopiaIslandBuilder` constructs the terrain, pickups, storm wall, fog, HUD and minimap in code and wires the session/match/effects stack, driven by `LootopiaPlayerController`, while `LootopiaRiggedAvatar` imports the bundled CC0 UAL mannequin over the builder's capsule and drives it with a freeform-directional `BlendTree2D` locomotion controller plus a `RigBuilder` aim rig (docs/rigging.md) ported from Lootopia's `aim.ts` (docs/lootopia-gameplay.md).

Creating from a sample copies its files into a new folder and changes the copied `project.yaml` to the name you entered. The bundled source stays untouched. If the destination already exists, creation fails without modifying it. Each copied sample includes a README with a few things to try.

Template files live under `src/Overcore/Resources/ProjectTemplates/` and are copied with the engine resources into application output. Keep templates self-contained: rely on built-in engine assets where possible, include licenses for any bundled third-party assets, and make sure the project's declared start scene exists. New templates should be added to `ProjectTemplateCatalog` and covered by a copy/load test.
