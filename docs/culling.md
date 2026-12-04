# Culling: what a camera draws, and why

Overcore draws everything in the scene that is active, unless a rule says otherwise. This document is the set of
rules: the camera's **culling mask**, its **per-layer distances** and the **view frustum**, in the order they are
applied, and the two places they are applied — the colour pass and the depth pass.

The layer is Unity's `Camera.cullingMask` / `Camera.layerCullDistances` / `Camera.layerCullSpherical`, plus
`Light.cullingMask`, reimplemented as pure arithmetic. It is the one place Overcore deliberately goes further than
Unity, in §6.

## 1. The three rules, and the order they run in

`ViewCuller.Classify` returns the first rule that rejects an object, and nothing else in the engine judges visibility:

| # | Rule | Cost | Rejects when |
| :--- | :--- | :--- | :--- |
| 1 | **Layer mask** | four bit operations | the camera's `CullingMask` does not contain the object's `Layer`. |
| 2 | **Layer distance** | four dot products over the world box | the object is past `LayerCullDistances[layer]` — or past far clip when that layer has no distance. |
| 3 | **Frustum** | six planes × one box | no part of the object's world-space bounds reaches the view. |

The order is the whole design. The cheap decisions are made first, so a hidden object never reaches the expensive one;
and because the first rejection is reported, `CullReason` says *why* a draw disappeared, which is what a profiler
overlay or a bug report needs and what three scattered `if`s could never say.

An object with no mesh — a light, an emitter, a camera — is kept by rules 2 and 3. Its only honest bound is a radius
nobody wrote down, and hiding a light because it has no geometry is how a level goes dark for no reason.

## 2. The frustum

`Frustum.FromCamera(camera, aspect)` is `camera.GetViewMatrix() * camera.GetProjectionMatrix(aspect)`, which is
exactly the matrix the renderer is about to draw through, so the cull and the picture cannot disagree.

`Frustum.FromViewProjection` extracts six planes from it by the Gribb/Hartmann method. Two details are worth recording
because both are silent when wrong:

- **`System.Numerics.Matrix4x4` is row-vector** (`v * M`), the transpose of the column-vector form Gribb/Hartmann is
  normally stated in. The extraction transposes the matrix explicitly and then takes the *rows*, which are that
  form's columns. Taking the rows of the untransposed matrix is the bug that leaves the frustum mirrored through the
  origin: everything behind the camera culled, everything in front kept, and the picture apparently fine.
- **The depth range is `0 ≤ z ≤ w`.** .NET's `CreatePerspectiveFieldOfView` builds a Direct3D-convention matrix, not
  OpenGL's cube clip, so the near plane is `-row2` alone rather than `.NET`'s OpenGL-shaped sum with `row3`. Getting
  this wrong puts the near plane at `z = -near` instead of `z = +near` — the strip between the eye and the near plane
  then reads as visible to every culler while no rasteriser draws it, which matters the moment a layer distance is
  measured from the eye rather than from the near plane.

Every plane faces **out** of the view, so "inside" is a point behind all six planes, and both the box test and the
sphere test are conservative: they may keep something that draws no pixel, but they never reject a shape that touches
the view. A box is tested at its **negative** vertex — the corner closest to the inside — because that corner has the
smallest signed distance; using the positive vertex rejects any box the plane cuts through.

## 3. Layer masks

`Camera.CullingMask` is a `LayerMask`, the same 32-bit type `Physics.IgnoreLayerCollision` already takes, compared
against `GameObject.Layer`. The default is `LayerMask.Everything`, so a scene that never touches the field draws all
32 layers, and a camera at the defaults writes nothing to its scene file.

`Layers` already carries Unity's names for the first eight, including `UI`. A scene camera that does not list layer 5
now leaves the canvas to whichever camera does — the standard two-camera UI setup — where before every camera drew
every canvas.

`Light.CullingMask` is the same type on `Light`, and it is used twice:

- **Shadow.** `ShadowCasters.IsVisibleToLight` filters the depth pass, so a caster on a layer a light does not see is
  absent from that light's shadow map. This closes the gap `docs/shadows.md` §2.1 recorded when `Light` had no mask.
- **Lighting.** The colour pass drops a light whose mask overlaps no layer the camera draws, once per frame.
  Unity applies a light's mask per *surface*, which needs the mask inside the shader; a forward renderer with four
  point and four spot slots cannot afford that per-slot branch, so this is the frame-level approximation, and it is
  stated here rather than silently assumed.

## 4. Per-layer distances

`Camera.LayerCullDistances` is Unity's field, same units and same conventions:

```csharp
camera.LayerCullDistances = new float[32];
camera.LayerCullDistances[10] = 15f;   // layer 10 stops drawing 15 m away
```

- **32 entries, one per layer.** A written array is rehomed into exactly `Layers.Count` entries — padded or truncated
  — and a negative or non-finite entry becomes zero. Writing `null` restores "no per-layer distances", which differs
  from 32 zeros only in what a scene file says: a camera at the defaults writes nothing.
- **`camera.LayerCullDistances[10] = 15f` works.** The setter stores a fresh normalised array and the getter hands
  that array back rather than a copy, so Unity's idiom — assign nothing, index the field — sets layer 10. The *frame's*
  policy copies the array once when the culler is built, so editing it mid-frame changes the next frame and never the
  one in flight. Both halves are pinned by tests, because a copying getter makes the idiom silently do nothing.
- **Zero means far clip.** A layer with no distance of its own falls back to `Camera.FarClipPlane`, which the culler
  carries as `FallbackDistance`.
- **A box is kept when any part of it is in budget.** The farthest corner along the eye's forward axis is compared, so
  a wall whose near half is inside the budget draws in full; rejecting it would pop the wall out of the picture as the
  camera walked toward it.
- **`LayerCullSpherical`** measures straight-line distance to the nearest point of the box instead of projecting onto
  the forward axis — Unity's sphere around the eye rather than a plane in front of it.

The field is a plain `float[]?` because that is already the inspector's list-of-numbers kind (the one
`Shadows.Splits` uses): both front ends draw and edit it with no new control, and the scene file round-trips it as a
flow sequence with no new converter.

## 5. Where it is applied

One `ViewCuller` is built per frame and threaded into every pass that draws, so a rule cannot mean one thing to the
picture and another to the shadows:

| Pass | Gate |
| :--- | :--- |
| OpenGL scene, opaque | `_culler.IsVisible(go, mesh.AABB, worldMatrix)` |
| OpenGL scene, skinned | the same, before the palette is uploaded |
| OpenGL scene, transparent | the same, plus a per-submesh test before a submesh joins the depth sort |
| OpenGL particles | `KeepsPoint(layer, worldPosition)` — an emitter is a point |
| OpenGL depth pass | `frame.Culler` — the camera's mask applies to casters too |
| Veldrid scene | the same whole-mesh and per-submesh tests |
| Veldrid depth pass | the same `frame.Culler` |

`ShadowFrame.Build` takes the culler as an optional last argument. Null — every existing caller and every test —
leaves the depth pass exactly as it was, so the type is a strict addition to the render path: a caller that has not
been taught about it keeps every draw it had.

`ViewCuller.Everything` rejects nothing, and is what a renderer without a camera (a headless capture, a unit test)
draws with.

## 6. What this does that Unity's does not

- **Per-submesh culling.** Unity tests visibility per renderer. Overcore also tests each submesh's cached local sphere
  (`Mesh.GetSubmeshBounds`), so a merged level mesh with one visible courtyard submits that courtyard's index range
  and nothing else. The per-submesh test only runs after the whole mesh passed, and it can only ever drop a range
  that is entirely outside — a saving, never a correctness requirement.
- **One seam, both backends.** `Frustum`, `LayerCullDistances` and `ViewCuller` are backend-neutral: they are built
  from `System.Numerics` matrices and read by both `OpenGLSceneRenderer` and the Veldrid `SceneRenderer`, so the two
  backends drop the same objects for the same reasons. The README's honest "Veldrid needs parity checks" gap shrinks
  rather than grows.
- **One world-box helper.** `GameObject.GetWorldSpaceAABB` and every culler now share `Frustum.WorldBounds`, which
  takes all eight transformed corners rather than the transformed min and max — the latter is only correct for a
  matrix with no rotation and no negative scale, and a rotated cube's selection box was the bug that fix retires.

## 7. What the tests pin

Everything in this layer is arithmetic over vectors and floats, so the tests are exact rather than approximate
(`tests/Overcore.Tests/Rendering/CullingTests.cs`):

| Test | Pins |
| :--- | :--- |
| ✔ The view is in front of the eye; a point behind it is not | the plane sign convention (§2) |
| ✔ A point behind the eye / off to the side / past far / past near is not contained | each plane's side |
| ✔ A rotated camera sees along its own forward axis, not the world's | §2's view-projection |
| ✔ The space between the eye and the near plane is outside | the `0 ≤ z ≤ w` depth range (§2) |
| ✔ A box straddling the near plane, or enclosing the eye, is kept | conservatism of the box test |
| ✔ Over a boundary sweep, a box with a corner in view is never dropped | the negative-vertex test (§2) |
| ✔ Over the same sweep, a box the test drops has no corner in view | no false rejections either way |
| ✔ A point exactly on a plane counts as inside | the boundary is inclusive |
| ✔ A rotated mesh's world box is the box of its moved corners | `Frustum.WorldBounds` (§6) |
| ✔ `GameObject.GetWorldSpaceAABB` and the culler agree | one world-box helper (§6) |
| ✔ The mask drops the layers it does not contain; `Nothing` drops all | `Camera.CullingMask` (§3) |
| ✔ A written distance list is padded/truncated; negative and NaN become zero | `Camera.LayerCullDistances` (§4) |
| ✔ A layer with no distance falls back to far clip | §4 |
| ✔ A layer distance culls that layer and only that layer | §4 |
| ✔ A box that pokes past the layer distance is kept | §4 |
| ✔ Spherical and planar distances differ where they should | `LayerCullSpherical` (§4) |
| ✔ A written entry survives `LayerCullDistances[i] = x` after assignment | Unity's idiom (§4) |
| ✔ A frame's policy does not follow later edits to the camera | §4's copy-on-build |
| ✔ `Classify` names the first rule that rejected | the order (§1) |
| ✔ An object on a hidden layer is dropped before any geometry is measured | §1 |
| ✔ An object with no mesh is never rejected on geometry | §1 |
| ✔ A culler with no camera rejects nothing | `ViewCuller.Everything` (§5) |
| ✔ A submesh is tested after its mesh, and is judged by its world centre | per-submesh (§6) |
| ✔ A world radius grows with the matrix's largest axis, under rotation too | `LargestScale` (§6) |
| ✔ A light reaching no drawn layer is dropped | `Light.CullingMask` (§3) |

Not pinned, and honestly so: the GPU draw. The tests prove which objects are submitted; they cannot prove the driver
accepted them. That is the same boundary `docs/animation.md` §9 and `docs/shadows.md` draw around their shaders.

## 8. What is not here, and why

- **No occlusion culling and no culling hierarchy.** The three rules are per-object tests over a flat list, so a frame
  costs `objects` mask checks, `visible objects` box tests and `visible meshes × submeshes` sphere tests. That is the
  right shape for the scene sizes this engine has been built against and the wrong one for ten thousand objects in a
  city block; a BVH or a spatial partition is what removes the linear walk, and it slots in beside `ViewCuller` without
  changing a rule. `docs/shadows.md` records the same gap for the depth pass.
- **No `Camera.layerCullDistances` per-camera override of the shadow distance.** The depth pass inherits the camera's
  mask and frustum, but a layer that is culled at 40 m for the eye is still cast into every cascade — a distant object
  the camera cannot draw can still shadow something it can. Making the depth pass honour the layer distance as well is
  one more call to `IsVisibleToCascade`'s culler, and it belongs with the occlusion work rather than before it.
- **`Light.CullingMask` is frame-level, not per-surface.** §3 says it: a light that reaches any drawn layer lights all
  of them. Unity compares the mask per fragment. The difference is visible only when two layers with different lights
  share one draw, which the engine cannot produce today — a material is per renderer, not per layer.
- **A planar layer budget cannot cull anything behind the eye.** The distance is a projection onto the forward axis, so
  "behind" is a negative number and trivially inside. That is not a bug and it is what Unity does — the frustum
  rejects what is behind — but it is the kind of asymmetry that looks like one, so it is written down and pinned by
  `TheLayerBudgetIsASphereInFrontOfTheEyeWhenSphericalAndAOneSidedSlabWhenPlanar`.
- **The tests cannot prove the draw.** Every rule here is arithmetic and is asserted exactly, but whether the driver
  accepted the shortened index range is a graphics-context question none of these tests asks. CI compiles the shaders
  and runs the suite; it does not open a window.
- **`ViewCuller` is not consulted by the editor's own overlays.** The grid, gizmos and collider debug lines draw
  through their own paths and are deliberately unfiltered — a gizmo you cannot see is not a gizmo. The runtime
  renderer culls; the editor's furniture does not.

## 9. Where the code lives

| Piece | File |
| --- | --- |
| A plane and its tests | `src/Overcore/Rendering/Culling/CullingPlane.cs` |
| Six planes, box/sphere/point tests, world bounds | `src/Overcore/Rendering/Culling/Frustum.cs` |
| The mask, the distances, the spherical flag | `src/Overcore/Rendering/Culling/LayerCullDistances.cs` |
| The rules applied in order, plus the per-submesh test | `src/Overcore/Rendering/Culling/ViewCuller.cs` |
| The camera's three fields | `src/Overcore/Rendering/Camera.cs` |
| The light's mask | `src/Overcore/Rendering/Light.cs` |
| Caster filtering by light and by camera | `src/Overcore/Rendering/Shadows/ShadowCasters.cs` |
| The frame carrying the culler to the depth pass | `src/Overcore/Rendering/Shadows/ShadowFrame.cs` |
| Submesh bounds (centre and radius) | `src/Overcore/Rendering/Mesh.cs` |
| The tests | `tests/Overcore.Tests/Rendering/CullingTests.cs` |
