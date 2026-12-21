# Authored-world building blocks

The small pieces hand-authored and procedural worlds reach for constantly: analytic primitive
meshes for blockout and props, scene fog for atmosphere, camera-facing sprites and beams for
labels, effects and tracers, and a marker-based minimap.

## Built-in primitives

Every `MeshRenderer` can name a built-in mesh instead of carrying one: in scene YAML,
`Mesh: Sphere` resolves through the resource manager exactly like `Mesh: Cube`. The set follows
Unity's primitive dimensions, so a scene blocked out with overcore primitives rescales 1:1:

| Name | Factory | Default size | Notes |
| :--- | :--- | :--- | :--- |
| `Cube` | `Mesh.CreateCube()` | 1 × 1 × 1 | Flat-shaded faces. |
| `Plane` | `Mesh.CreatePlane(size)` | 20 × 20 (registered) | Flat on XZ, facing +Y. |
| `Sphere` | `Mesh.CreateSphere(radius)` | radius 0.5 | Smooth-shaded; seam duplicated for clean UVs. |
| `Cylinder` | `Mesh.CreateCylinder(radius, height)` | radius 0.5, height 2 | Smooth side, flat caps. |
| `Capsule` | `Mesh.CreateCapsule(radius, cylinderHeight)` | radius 0.5, cylinder 1 (total height 2) | Smooth cap-to-side bend. |
| `Cone` | `Mesh.CreateCone(radius, height)` | radius 0.5, height 1 | Apex up, base capped. |
| `Quad` | `Mesh.CreateQuad(size)` | 1 × 1 in XY, facing +Z | The sprite/billboard shape. |

```yaml
MeshRenderer:
  Mesh: Cylinder
  Material:
    Texture: White
```

In code the factories take explicit dimensions — `Mesh.CreateSphere(2f)` is a 4-metre ball —
and segment counts (`radialSegments`, `heightSegments`, `capSegments`) for quality/cost. All
primitives share the cube's conventions: white vertex colour, UVs in `[0, 1]`, counter-clockwise
*opposite* winding (geometric normals oppose the vertex normals, matching the pipeline's
front-face rule), so a material that shades a cube shades them correctly. Invalid dimensions
(zero/negative radius or height, fewer than three radial segments) throw
`ArgumentOutOfRangeException`.

For Lootopia-style worlds these cover the vocabulary directly: spheres and cones for trees and
rocks (scaled non-uniformly via the transform), cylinders for trunks and poles, capsules for
characters and pickups, quads for decals and labels.

## Scene fog

Add a **Scene Fog** component anywhere in the scene (the first enabled one wins, like the
skybox and main camera). Fog is evaluated per fragment by camera distance in both backends'
lit materials — skinned meshes included — and blends the final colour toward the fog colour.
The skybox is drawn behind it all, unfogged.

| Mode | Curve | Knobs |
| :--- | :--- | :--- |
| `ExponentialSquared` (default) | `1 − exp(−(density·depth)²)` | `Density` — Lootopia's match fog: colour `0xaadcf2`, density `0.0038`, which is also this component's default |
| `Exponential` | `1 − exp(−density·depth)` | `Density` |
| `Linear` | Ramp from `StartDistance` to `EndDistance` | distances in metres |

Lootopia's lobby look is the same component at colour `0x0a0f22`, density `0.028`. Disabling
the component (or having none) is clear air: the shaders test an enabled flag packed beside the
fog colour, so an unfogged scene pays one branch.

`SceneFog.FactorAt(depth)` and `Blend(color, depth)` are the CPU mirror of the shader curve —
handy for gameplay that should agree with the visuals (storm-edge warnings, view-distance
culling), and the numbers above are what the tests pin.

## Billboard sprites

Add a **Sprite Renderer** component and it turns its quad to face the main camera every
frame — the tree, banner, icon and pickup problem. Two ways to feed it:

- **SpriteName** — a `.sprite.json` sidecar (the engine's existing sprite metadata). The quad
  is sized by the sprite's pixels-per-unit and anchored on its pivot, so a 64×32 sprite at
  100 px/unit is a 0.64×0.32 m quad whose pivot sits on the object.
- **TextureName** — a plain texture on a 1×1 quad; scale the object to size it.

**Mode** is `Cylindrical` by default (yaw only — the sprite's top stays at world height, so
trees and characters stand upright) or `Spherical` (faces the camera fully, for icons and
particles). **Color**/**Alpha** tint it, **FlipX/FlipY** mirror it. The component owns the
`MeshRenderer` on its object — it supplies the quad, a blended double-sided material and
`CastShadows = Off`, and drives the object's rotation (position and scale remain yours).
One sprite or beam per object.

## Line beams

A **Line Beam** component draws a camera-facing ribbon through its `Points` (local space) —
Lootopia's laser shots and tracers. `Width` is in metres, `Color` tints per-vertex, and an
optional `TextureName` streaks along it (UV.x is metres along the path). The ribbon rebuilds
whenever the camera or the points move, so it always shows its face; keep beams few and
short — each rebuild re-uploads a small buffer.

## Minimap

The **Minimap** component is the UI-quads version of Lootopia's canvas map: it positions
coloured marker dots and a storm ring over your background map graphic. Author it on a UI
object with a `RectTransform` using **point anchors and a fixed `SizeDelta`** (the component
reads its pixel size from there), plus a background `Image` — an island texture works well.

```csharp
minimap.SetMarker("peer-7", peerWorldPosition, new Vector3(1f, 0.2f, 0.2f)); // enemy dot
minimap.LocalPlayerWorld = playerWorldPosition;                              // your dot
minimap.StormCenter = stormCenter; minimap.StormRadius = stormRadius;        // ring scales/hides
```

**WorldRadius** is the world radius spanning half the map (Lootopia's island: 88 m). World
+X maps right, +Z down-screen. The storm ring is an authored child graphic named
`Storm Ring` (a ring texture on an `Image`); set `StormRadius` negative to hide it. Markers
outside the rect are hidden. Because Overcore has no CPU canvas or render texture, the
background is an asset you author or bake — the live layer (dots, ring) is what the
component drives, rebuilt from the same numbers a canvas map would use.
