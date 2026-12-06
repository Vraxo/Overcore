# Action-based input

Overcore has a desktop-focused action input layer in **`Overcore.InputSystem`**, independently implemented without Unity code or a Unity dependency. The existing `Overcore.Input` keyboard/mouse API remains available; you can migrate a script at a time.

| Type | Responsibility |
| --- | --- |
| `InputAction` | A named operation, typed value, phase, interaction, and callbacks/edge queries. |
| `InputActionMap` | An enableable context, binding-group mask, and device filter. |
| `InputActionAsset` | Version-1 `.inputactions` YAML configuration, cloning, and JSON user overrides. |
| `InputRuntime` | Devices, timestamped event queue, dynamic/fixed input state, focus gates, and rebinding. |
| `PlayerInput` | A scene component owning its own asset instance, current map/scheme, paired devices and lifecycle. |
| `InputSystemUIInputModule` | Optional Canvas component selecting a player's UI map for the UI pass. |
| `InputEventTrace` | Bounded JSON input recording/replay for debugging and synthetic tests. |

## Quick start: use the built-in controls

1. Add **Player Input** to a GameObject. Leave `ActionsPath` empty and `DefaultActionMap` set to `Gameplay`.
2. Attach this script to the same object. As with other scripts, use `Start` or later to access components whose `OnEnable` may run in another component order.
3. Press Play. Use WASD or the left gamepad stick to move, and Space / the south face button to trigger Jump.

```csharp
using System;
using System.Numerics;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.InputSystem;

public sealed class ActionMovement : Script
{
    private PlayerInput _player = null!;

    public override void Start()
    {
        _player = gameObject.GetComponent<PlayerInput>()
            ?? throw new InvalidOperationException("Add Player Input to this object.");
    }

    public override void Update(float deltaTime)
    {
        if (_player.Actions is not { } actions || !_player.InputActive) return;
        Vector2 move = actions["Gameplay/Move"].ReadValue<Vector2>();
        transform.Position += new Vector3(move.X, 0, -move.Y) * (4 * deltaTime);
        if (actions["Gameplay/Jump"].WasPerformedThisFrame()) Logger.Info("Jump!");
    }
}
```

This example moves a transform, not a physical character. For a physical player, use a `CharacterController` or apply forces/velocity in `FixedUpdate`. Action edge queries are buffered for fixed steps; do not independently apply the same gameplay operation in both `Update` and `FixedUpdate`.

### Default maps and schemes

- **KeyboardMouse** requires a keyboard and mouse; **Gamepad** requires one standard gamepad.
- **Gameplay:** `Move` (WASD / left stick), `Look` (mouse delta / right stick), `Jump` (Space / south), `Interact` (E / west), `Pause` (Escape / Start).
- **UI:** `Navigate` (arrows / d-pad / left stick), `Submit` (Enter or Space / south), `Cancel` (Escape / east), `Point`, `Click`, `ScrollWheel`.

Stick bindings include radial dead zones. Mouse position/delta use viewport pixels, with +Y down; gamepad sticks/d-pad use +Y up and triggers use `[0,1]`. Apply `Invert` and `Scale` processors per binding to choose look signs/sensitivity for your game. Mouse delta and a held stick also have different time units: do not multiply pixel deltas by frame time as though they were a stick velocity.

`InputActionDefaults.CreateBuiltIn()` returns fresh state with stable built-in IDs, including for an empty-path `PlayerInput`, so persisted overrides work across sessions. `InputActionDefaults.Create("Controls")` creates a **new authored asset with new IDs**. Save an authored asset once and keep its IDs when editing it.

## Author an input asset

### Editors

- **ImGui editor:** Content Browser context menu → **Create Input Actions**. Double-click an `.inputactions` file to open **Input Actions & Debugger**. Drag the asset onto `PlayerInput.ActionsPath`. The debugger is also under **Window → Input Debugger**.
- **Photino editor:** Content Browser context menu → **New Input Actions…** or **Input Debugger…**. Double-click a file, or choose **Edit Input Actions**. Assign its project-relative path in Player Input's inspector.

The initial authoring interface is a **validated YAML text editor**, not a Unity-style visual binding tree. Validate, Save and Reload/Discard are explicit. Saving checks the text originally opened and refuses a detected external edit rather than silently overwriting it. File saves are separate from scene Undo. Closing the dialog keeps its current draft; save/discard a dirty draft before opening another asset. Reload the scene to apply saved configuration to already-created players; live asset hot-reload is not implemented.

The debugger shows devices/nonzero controls, enabled actions, phases/values, paired-device filters, binding group, selected binding/control and neutral gates. Photino requests a detached snapshot on the engine thread rather than reading live collections from the webview thread.

### From code

```csharp
using Overcore.InputSystem;

using InputActionAsset controls = InputActionDefaults.Create("My Controls");
InputAction interact = controls["Gameplay/Interact"];
interact.Interaction = new() { Type = InputInteractionType.Hold, Duration = 0.6 };
controls.Save("Input/Controls.inputactions"); // Relative to ProjectFiles.ProjectRoot.
```

Set `ActionsPath` to `Input/Controls.inputactions`. Loading uses `InputActionAsset.Load(path)` and the normal `ProjectFiles` virtual filesystem. An asset file contains `Version`, `Id`, `Name`, `Maps` and `ControlSchemes`; maps/actions/bindings/composite parts have their own GUIDs. YAML does **not** contain live state, delegates, current device filters or user overrides. Unknown/invalid configuration, duplicate/empty IDs, invalid paths, processors and timings are rejected on load.

Scene serialization records the path and the asset's `.meta` identity. Move the file **with its sidecar** to keep editor scene links. Keep paths project-relative for standalone builds. The existing game builder copies `.inputactions` and `.meta` files in loose builds and includes them in `Assets.pak`; no input-specific build step is required. Runtime loading accepts an explicit `.inputactions` path; this is not a `Resources.Load<ScriptableObject>` asset.

## Define actions, bindings and processing

Configure structural changes while actions/maps are disabled:

```csharp
using System.Numerics;
using Overcore.InputSystem;

using InputActionMap gameplay = new("Gameplay");
InputAction move = gameplay.AddAction("Move", InputActionType.Value, InputValueType.Vector2);
move.AddCompositeBinding(InputCompositeType.Vector2, "KeyboardMouse")
    .With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s")
    .With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
move.AddBinding("<Gamepad>/leftStick", "Gamepad")
    .WithProcessor(new() { Type = InputProcessorType.DeadZone, Min = 0.15f, Max = 1 })
    .WithProcessor(new() { Type = InputProcessorType.Scale, X = 0.8f, Y = 0.8f });

move.Performed += context =>
{
    Vector2 valueAtEventTime = context.ReadValue<Vector2>();
    double unscaledTime = context.Time;
};
gameplay.Enable(); // The default engine runtime; hosts already update it before scripts.
```

Paths are case-insensitive layout paths, not device identities: `<Keyboard>/space`, `<Mouse>/leftButton`, `<Gamepad>/buttonSouth`, `<Gamepad>/leftStick/x`, `<Gamepad>/dpad/up`. Keyboard enum aliases such as `ControlLeft`, `leftCtrl`, `Number1`, and `Up` normalize to `leftcontrol`, `1`, and `uparrow`. Unknown named controls can be queued by a custom source, but built-in adapters only supply their supported physical controls. Wildcards and arbitrary HID layouts are not supported.

- **Button:** uses a press threshold (default `0.5`) with release hysteresis (`PressPoint * ReleaseThreshold`, default multiplier `0.75`). `IsPressed` / `ReadValue<bool>()` include that hysteresis.
- **Value:** emits Started on becoming nonzero, Performed on changes, Canceled on returning to zero.
- **PassThrough:** emits Performed on aggregate value changes, including zero; it does not run button interactions. **All three action types currently resolve the strongest eligible binding**, with authored order breaking equal-magnitude ties. PassThrough is not Unity's per-control dispatch semantics.
- `ReadValue<float>()`, `ReadValue<Vector2>()` and `ReadValue<bool>()` are supported. Callbacks carry immutable value/time/pressed snapshots; polling later reads the current action state.
- **Composites:** `Axis` (`Positive`, `Negative`), `Vector2` (`Up`, `Down`, `Left`, `Right`) and `Modifier` (`Modifier`, `Binding`). Opposing directions cancel. A 2D composite normalizes diagonals by default; set `NormalizeComposite = false` to retain their magnitude.
- **Processors:** `DeadZone` (radial for vectors), `Normalize`, `Scale`, `Invert`, `Clamp`, applied in authored order on each binding. For Invert, nonzero `X`/`Y` selects axes to invert. DeadZone uses `Min`/`Max`; Scale uses `X`/`Y`; Clamp uses `Min`/`Max`.
- **Interactions:** one per action: `Press` with `PressOnly`, `ReleaseOnly`, or `PressAndRelease`; `Hold`; `Tap`; `MultiTap`. `Duration` is the hold threshold or maximum tap duration, `TapDelay` is the maximum multi-tap gap, and `TapCount` defaults to two. Hold deadlines advance even without another hardware event.
- Binding `Groups` are semicolon-separated memberships. `map.SetBindingMask("Gamepad")` selects one group; bindings without groups stay shared. `map.SetDevices(null)` means all devices; an **empty filter means no devices**. Filters are runtime-local.

Use `Started`, `Performed`, `Canceled` callbacks, map-level `ActionTriggered`, or the per-player forwarding event. Subscriber exceptions are logged/isolated. Unsubscribe your listeners when their owner is destroyed. Disabling/canceling in a callback is supported; do not recursively call `InputRuntime.Update`.

## Player ownership and local multiplayer

`PlayerInput` loads or clones configuration: two players never share action state or overrides. It enables `DefaultActionMap`, supports `SwitchCurrentActionMap`, `ActivateInput` / `DeactivateInput`, and releases runtime subscriptions on disable/destroy. Map switches and reactivation require neutral before accepting held controls.

```csharp
// Use devices belonging to player.Runtime (the default engine runtime unless SetActions supplied another).
player.PairDevices(new[] { controller });
player.SwitchCurrentControlScheme("Gamepad", controller);
player.SwitchCurrentActionMap("UI");
```

Explicit pairing opts out of automatic switching and is exclusive unless `allowSharedDevices: true` is passed to `PairDevices`. Sharing is explicit, including keyboard sharing; it does not provide split-keyboard partitioning. For a single automatically paired player, activity from an unclaimed device can switch schemes before that actuation is resolved. Automatic switching is disabled when multiple players use the runtime. There is no automatic press-to-join/player spawning manager: the game creates players and pairs devices itself.

`DeviceLost`, `DeviceRegained` and `ControlsChanged` report changes. Reconnection recovers an unclaimed device with matching **layout and display name**, not a guaranteed persistent hardware serial number. With identical controllers, explicitly pair the desired devices if identity matters. New native/browser controller connections wait for neutral to avoid accepting a held button as a new press.

## Interactive rebinding and persistence

Rebind a simple binding's `Id` or one composite part's `Id`, not a composite root. Capture temporarily disables only the target action, ignores controls already held at Start and mouse motion/position/wheel, respects the map's device filter, and supports layout/exact-path exclusions, Escape cancellation, timeout, and magnitude filtering. The captured press cannot immediately trigger the newly rebound action.

```csharp
InputAction jump = player.Actions!["Gameplay/Jump"];
InputRebindingOperation operation = jump.PerformInteractiveRebinding(jump.Bindings[0].Id);
operation.ExpectedDevice = InputDeviceLayout.Keyboard;
operation.Timeout = 10;
operation.Completed += result =>
{
    string json = player.Actions.SaveBindingOverridesAsJson();
    // Write json to your game's user-settings file, NOT the project asset/bundle.
    result.Dispose();
};
operation.Canceled += result => result.Dispose();
operation.Start(); // Keep a reference; cancel/dispose it if your rebinding screen closes.
```

Use a menu/context gate while rebinding if other gameplay actions must not respond; the operation does not consume all input or disable unrelated actions. Disabling the target/map/player cancels the operation without resurrecting it. Focus loss also cancels capture.

Restore with `player.Actions.LoadBindingOverridesFromJson(json)`. Override JSON has its own version, asset ID and stable binding/part IDs. It validates before mutation, rejects an asset mismatch, and ignores unknown IDs so removed bindings do not invalidate all user settings. A null override uses the authored path; an empty override intentionally unbinds. `ApplyBindingOverride(id, "")`, `RemoveBindingOverride(id)` and `RemoveAllBindingOverrides()` expose those operations directly. Authored YAML remains unchanged.

## UI input

Existing UI works without a module using the built-in global UI map. Navigation supports d-pad/stick/arrows, Submit/Cancel and slider adjustment, with a 0.45-second initial repeat delay and 0.1-second repeats. Analog magnitude noise does not bypass the repeat delay. Action edges and legacy text/caret input are applied only once per input update, even across multiple UI render passes.

To route a menu through a player, put `InputSystemUIInputModule` on its Canvas, assign `PlayerInput`, leave `ActionMapName = "UI"`, and explicitly switch/enable that player's UI map. An inactive/missing assigned map does **not** fall back to a different player's devices. The renderer chooses one enabled module in canvas draw order: **one focus owner/module per UI pass, not independent split-screen UI contexts**.

A direct `UIEventSystem` caller can set `Actions` and opt into `UseActionPointerInput`; both renderers opt in. `Click` bindings then control pointer presses/releases. The host still supplies the pointer position in the render viewport's coordinates (important for a docked/letterboxed scene view); rebinding `Point` does not create a virtual gamepad cursor. `ScrollWheel` is available to consumers; there is no new ScrollRect widget in this change. Tab, text input, caret keys, Home/End remain the shared keyboard text-editing path.

An `InputField` owns a text-focus lease suppressing **Gameplay** actions while preserving UI actions. Leases prevent one UI surface from releasing another's focus. ImGui text entry outside the viewport also leases gameplay suppression. Edit/pause transport gates suppress all non-**Always** maps, including player UI maps; the built-in global UI map uses Always for editor tooling. Use Always only for intentional tool input, not ordinary gameplay.

## Timing, resets, custom hosts and tests

- GLFW/OpenTK, SDL/Veldrid, and headless windows pump input **before scripts/UI**. The engine's fixed loop brackets steps with `BeginFixedUpdate` / `EndFixedUpdate` in `try/finally`. Do not manually update the default runtime a second time from a script.
- Events are processed in timestamp/arrival order. Down+up between rendered frames preserves both edges. Future events stay queued; late events apply at the current time. Times are finite, monotonic, **unscaled seconds**; hold/tap timeouts do not use `TimeScale`.
- Mouse delta/scroll reset once per dynamic update; delta events accumulate. Fixed edges accumulate across dynamic frames with no physics and publish once on the next fixed step, not again in catch-up steps. Values are the latest state, not a complete per-physics-step event resimulation.
- Focus loss/disconnect cancels without inventing a user release and drops buffered actuation. A global reset clears devices atomically, avoiding transient fallback to another held controller. Polled held controls must return to neutral; analog safety gates accept a small physical neutral region. Pointer motion/position/wheel are not treated as held buttons.
- `QueueStateEvent` / `QueueDeltaEvent` are thread-safe. Device/action configuration, pairing, leases, tracing setup and `Update` belong on one engine thread. `QueueButtonEvent` represents a real non-repeat physical edge and can follow a key release outside the window; polling adapters must **not** turn held-state snapshots into fresh edges. Native/browser hosts discard key repeats (text repeat arrives separately).

An isolated synthetic example needs no window or GPU:

```csharp
using InputRuntime runtime = new();
using InputAction jump = new("Jump");
jump.AddBinding("<Keyboard>/space");
jump.Enable(runtime);
runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.01);
runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.02);
runtime.Update(0.1);
// Both true, despite the final value being zero:
bool pressed = jump.WasPressedThisFrame();
bool released = jump.WasReleasedThisFrame();
```

`InputEventTrace.Record(runtime, capacity)` records initial device state and processed events. Stop it, serialize with `ToJson`, load with `FromJson`, and `Replay` into a fresh runtime with matching action configuration. The default capacity is 100,000 events; `Truncated` flags overflow. Replay creates recorded devices up front and queues relative timestamps. Match the update schedule for timer/relative-control comparisons; it does not reproduce connection timing, player-join policy, physics or whole-game determinism.

The browser bridge shares `gamepads.js` between Photino and FrameViewer. It accepts standard Web Gamepad mappings, sends quantized changes only, handles denied/missing APIs, waits for neutral on connect/focus regain, and releases devices on disconnect. Webview/browser Gamepad API permissions and secure-context support still determine availability. The additive version-1 command carries index `0..15`, a bounded name, four finite `[-1,1]` axes and 17 finite `[0,1]` buttons. GLFW uses standard gamepad mappings; SDL uses GameController mappings, not raw vendor axis numbers.

## Verification and current boundaries

Run the authoritative release checks with the repository's **.NET 11 SDK**:

```sh
dotnet build Overcore.slnx
dotnet test Overcore.slnx
node tests/js/gamepads.test.js
node tests/js/numberdrag.test.js
```

The SDK-free Linux fallback in [`tools/InputValidation`](../tools/InputValidation/README.md) preserves the isolated Roslyn validation used during development: real input/headless/UI/protocol/YAML sources with explicitly documented scene/native/assertion substitutes. It is **not** a full solution build, Razor compilation or the real xUnit runner. Scene serialization regressions are included in the normal test project, not executed by that fallback.

Photino's existing Play transport restores inspector values in place rather than reconstructing script-private state; current player map/ownership choices are also runtime state. Reload the scene for a fresh session. Restart still resets action actuation/neutral gates, and pause/resume retains the chosen map.

Before release, smoke-test both desktop backends and the Photino viewer: asset create/edit/save/assign; Play/Pause/Stop with a held key; two controllers and a reconnect; rebind/save/restart; Canvas navigation and text-entry suppression; then a standalone loose/packed build. Graphics/editor/native hardware paths still need full SDK and end-to-end validation.

This is not full Unity Input System platform/API compatibility. Console/XR/touch/sensors, arbitrary HID layouts, haptics, generated C# wrappers, stacked/per-binding interactions, multiplayer join management, independent per-player UI focus and live asset hot-reload are outside this implementation. The old raw `Input` API is not silently disabled or device-paired by PlayerInput; migrate gameplay to actions to obtain those guarantees.
