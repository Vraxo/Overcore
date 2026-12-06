# Hosting the game view in a webview (PhotinoX / Blazor)

This note explains the off-screen render path in `src/Overcore/Rendering/Headless/` and the contract a
webview-hosted editor (or a remote viewer) has to implement to show the game view.

Both halves exist: [`src/OvercoreEditorPhotino`](webeditor-host.md) is the PhotinoX Blazor editor window, and
[`src/OvercoreEditorSession`](webeditor-host.md) is the library it drives — the window and the webview belong to the
shell, the graphics context, render thread and frame transport belong to the session.
The answer to "can the viewport work in a Blazor UI?" is **yes, as a streamed image** — a webview cannot
host a native OpenGL surface, so the viewport becomes a pixel stream instead of a control.

## Why streaming instead of embedding

PhotinoX is a wrapper around the OS webview (WebView2 on Windows, WKWebView on macOS, WebKitGTK 4.1 on
Linux). The webview owns the whole window surface and sits above it in the compositor, and PhotinoX
exposes no API to parent a native `OpenTK.GameWindow` inside or below it. There is therefore no way to
put a GL surface in a `<div>`.

Overcore is already shaped for the alternative: the scene is rendered into an off-screen framebuffer and
the editor only blits that texture into ImGui (`OpenTKRenderer` → `OpenGLPostProcessor.FinalSceneTexture`
→ `ViewportSurface.Draw`). Replacing `ImGui.Image` with a canvas upload is the same data taking a
different route.

## Pieces

| Type | File | Role |
| :--- | :--- | :--- |
| `HeadlessBackend` | `src/Overcore/Rendering/Headless/HeadlessBackend.cs` | `IRenderingInterface` with a hidden GL context, a `HeadlessGameWindow`, and an `OpenTKRenderer` that has no UI controller. |
| `HeadlessGameWindow` | `src/Overcore/Rendering/Headless/HeadlessGameWindow.cs` | `IGameWindow` stand-in: settable size, no-op events, and frame pacing in place of vsync. |
| `HeadlessInput` | `src/Overcore/Rendering/Headless/HeadlessInput.cs` | Thread-safe queue that applies browser input to the engine's static `Input` at frame start. |
| `SceneFrameCapture` | `src/Overcore/Rendering/Headless/SceneFrameCapture.cs` | Double-buffered pixel-pack readback of the final scene texture into a managed RGBA8 buffer. |

Nothing in `src/OvercoreEditor` or `src/OvercoreRuntime` changes. `Engine` gained a protected constructor
that accepts an `IRenderingInterface`, so a host can pass a `HeadlessBackend`:

```csharp
protected Engine(string windowTitle, bool startWithMouseLocked, IRenderingInterface backend);
```

## Frame contract

The host owns the loop, because the webview's message loop owns the UI thread. In
`src/OvercoreEditorPhotino` the native Photino message loop runs on the `[STAThread]` main thread and the
engine runs on a dedicated "Overcore Engine" thread. Follow this order every frame:

1. `backend.SetViewportSize(width, height)` — device pixels, once per frame **before** rendering. The
   renderer only takes its off-screen path (`isRuntimeMode == false`, no blit to the window) on frames
   where a viewport size was set.
2. The engine renders (its `GameLoop` calls `Update` then `Draw`). `Draw` ends in
   `HeadlessGameWindow.SwapBuffers()`, which sleeps/spins to `TargetFrameRate` and so replaces vsync.
3. `capture.TryCapture(renderer.GetSceneTextureHandle(), width, height, out SceneFrame frame)` — queues a
   readback of the frame just drawn and returns the **previous** frame's pixels. On the first call, and
   the first call after a resize, it returns `false`.

Step 3 can also be done from `engine.OnDrawUI` (invoked at the start of `Update`, i.e. after the previous
frame's `Draw`), which avoids touching the engine at all.

### Pixel format

| Property | Value |
| :--- | :--- |
| Encoding | RGBA8, R in the first byte (matches `PixelFormat.Rgba` / `PixelType.UnsignedByte`) |
| Row order | top-down when `SceneFrameCapture.FlipVertically` is `true` (the default), because the browser canvas expects row 0 at the top and OpenGL produces row 0 at the bottom |
| Stride | `SceneFrame.RowPitch`, tightly packed (`Width * 4`) |
| Y flip | done on the render thread, one extra pass over the buffer |
| Lifetime | `SceneFrame.Pixels` is a reused buffer; upload it before the next `TryCapture` call |
| Cadence | one frame of latency by design; `SceneFrame.Sequence` increments per captured frame so a consumer can drop stale ones |

`glReadPixels` is issued from a pixel-pack buffer that was bound to `PixelPackBuffer`, so the transfer
returns immediately and the pixels are pulled out of the *other* buffer on the next call. That is what
keeps a 1080p readback from stalling the pipeline every frame.

### Sizing

Use the canvas's device pixels (`canvas.width` / `canvas.height`), not CSS pixels: `1920x1080` CSS at
`devicePixelRatio = 2` is a `3840x2160` readback and will not keep up. Cap the render resolution and let
the `<canvas>` element scale it up; a 1280x720 to 1600x900 viewport is a comfortable default.

Budget: 1920x1080 RGBA8 is 8.3 MB per frame, so 60 fps is roughly 500 MB/s of readback plus the same
again for the JS upload. 720p is about 3.7 MB per frame and is usually indistinguishable inside a docked
panel.

## Input contract

`Input` is static and unsynchronized, so it must be mutated on the render thread only. Browser events
therefore go through `HeadlessInput`, which queues them and applies them at the start of the next frame
(`HeadlessGameWindow.ProcessEvents` does this automatically). It then updates the default
[action runtime](input.md), before scripts/UI. Physical key/button commands are non-repeat edges; a
polled gamepad snapshot is state, not a synthetic fresh press.

| Browser event | Call |
| :--- | :--- |
| `keydown` / `keyup` | `HeadlessInput.PressKey(Key.W)` / `ReleaseKey(Key.W)` |
| `mousedown` / `mouseup` | `HeadlessInput.PressMouseButton(MouseButton.Left)` / `ReleaseMouseButton(...)` |
| `mousemove` (not locked) | `HeadlessInput.SetMousePosition(x, y)` — viewport-local device pixels |
| `mousemove` (pointer locked) | `HeadlessInput.MoveMouse(movementX, movementY)` — deltas accumulate per frame |
| `wheel` | `HeadlessInput.AddMouseWheel(0, deltaY)` |
| pointer lock change | `HeadlessInput.SetMouseLocked(bool)` |
| standard Gamepad API snapshot | `HeadlessInput.SetGamepad(index, name, GamepadState.FromBrowser(axes, buttons))` |
| gamepad disconnect | `HeadlessInput.SetGamepad(index, name, default, connected: false)` |
| viewer disconnect | `HeadlessInput.Reset()` and `HeadlessInput.DisconnectGamepads()` |
| webview focus loss | `HeadlessInput.Reset()` so a held key cannot stay stuck |

Photino and FrameViewer share the standard-gamepad poller (`gamepads.js`); it sends quantized changes,
waits for neutral on connection/focus regain and handles a missing/denied browser API. The additive
version-1 `gamepad` command validates index/name/array sizes/ranges before forwarding to the render thread.
Keys released after entering editor chrome are still forwarded, while new gameplay key presses are
suppressed there. See [Action-based Input](input.md) for device pairing, rebinding, timing and limitations.

Gameplay code that sets `Input.IsMouseLocked = true` raises `HeadlessGameWindow.MouseLockChanged` on the
render thread; the host marshals that to `element.requestPointerLock()` (and handles the browser's own
unlock, e.g. Escape, by calling `HeadlessInput.SetMouseLocked(false)`).

Keyboard mapping is the host's job: map `KeyboardEvent.code` (layout independent) onto `Overcore.Key` and
use `Key.Unknown` for anything unmapped.

## Host wiring example

```csharp
public sealed class EditorSession : Engine
{
    public HeadlessBackend Backend { get; }

    public EditorSession(HeadlessBackend backend)
        : base("Overcore", startWithMouseLocked: false, backend)
    {
        Backend = backend;
        Exposure = 0.5f;
    }

    protected override void LoadContent() { /* same as the desktop editor */ }
}

// Render thread:
var backend = new HeadlessBackend();               // creates the hidden GL context on this thread
var engine = new EditorSession(backend);
using var capture = new SceneFrameCapture(1280, 720);

engine.OnDrawUI = _ =>
{
    backend.SetViewportSize(viewportWidth, viewportHeight);

    if (capture.TryCapture(backend.OpenGLRenderer!.GetSceneTextureHandle(), viewportWidth, viewportHeight, out var frame))
    {
        Publish(frame);                            // hand off to the webview
    }
};

engine.Run();
```

`Run()` blocks until something calls `backend.Close()`, so start it on a dedicated thread. `Publish` is
host-defined; the shipping host hands frames to a loopback WebSocket (see
[webeditor-host.md](webeditor-host.md) for why a socket rather than JS interop per frame). In JS the upload
looks like:

```js
function drawFrame(bytes, width, height) {
    const gl = canvas.getContext('webgl2');
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE,
        new Uint8Array(bytes));   // row 0 is the top of the image
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
}
```

## Host project setup

- The host executable needs `EditorResources/` next to it, because shaders are loaded from
  `<BaseDirectory>/EditorResources/Shaders/...` (`EditorResources.Find`). `GameBuilder` already copies that
  folder for exported builds; a webview editor project has to do the same (`Content Include="..\..\src\OvercoreEditor\EditorResources\**\*"` with `CopyToOutputDirectory`).
- Use `PhotinoX.Blazor` (5.5.0 at the time of writing). It targets `net8.0`/`net9.0`/`net10.0`/`net11.0`
  and brings `PhotinoX.App`, `PhotinoX`, `PhotinoX.Native` and `Microsoft.AspNetCore.Components.WebView`
  with it. The root namespace is still `Photino.Blazor`, and the host page boots with
  `_framework/blazor.webview.js`.
- Threading is the reverse of the browser host: `PhotinoBlazorApp.Run()` owns the main thread and the engine
  gets its own thread. Do not start the engine on the Blazor dispatcher — every published frame would then
  block a UI message.
- Windows needs the WebView2 runtime (present on Windows 10/11 by default, missing on clean server images);
  Linux needs WebKitGTK 4.1 plus its dev packages.

## Known limits

- **Latency and throughput.** One frame of readback latency plus the transport. Fine for an editor
  viewport; not appropriate for shipping a 60 fps game inside the same webview. Keep the standalone
  runtime on its native window.
- **Threading.** The renderer, `SceneFrameCapture` and every GL call must live on one thread — the engine
  thread, not the Blazor one; UI state crosses over as immutable snapshots. Creating the GLFW window is the
  exception: OpenTK rejects GLFW initialisation from any thread but the process' main one, so create the
  context there (`HeadlessBackend.CreateGraphicsContext`) and let the render thread `MakeCurrent`. That also
  covers macOS, where GLFW genuinely needs the main thread.
- **Recreate on resize cost.** A viewport resize reallocates the post-processor framebuffers and both
  pack buffers, and drops the pending frame (`TryCapture` returns `false` once). Debounce CSS animations
  instead of chasing every frame of a resize.
- **No in-engine UI.** `OpenTKRenderer` accepts a null `ImGuiController`; the UI pass is skipped. Docking,
  panels, gizmos and picking must be reimplemented in the Blazor UI. `ImGuizmo` has no webview
  equivalent, so gizmo interaction becomes an HTML overlay plus `Engine.CreateRayFromMouse`, which
  expects viewport-local coordinates for the webview path.
- **Selection outlines and debug draws** are part of the scene pass and are captured, but the editor's
  ImGui-drawn overlays are not.
- **Not implemented yet:** viewport picking/gizmos on top of the stream, a project/scene browser, a
  compressed (JPEG/WebCodecs) variant for low-bandwidth remoting, and audio-device selection.
