# Light probes: the light that moves

Unity's `LightProbeGroup`, rebuilt — with the bake sharing the lightmapper's own visibility kernel instead of
being a second, disagreeing pass.

> **Status: landed end to end on the OpenGL backend.** `Overcore.Rendering.Lighting` holds the
> spherical-harmonic field, the Delaunay tetrahedralisation, the volume and its sampling, the CPU bake, the
> `.lightprobes` asset and the scene baker; `LightProbeGroup` is a component (Inspector → **Add Component →
> Light Probe Group**) and **File → Bake Light Probes** writes one asset per group. The consumption is in
> `SceneProbeSampler` (coverage snapshotted per frame, one lookup per object) and `scene.frag`/`skin.frag`
> (`ProbeIrradiance` replacing the flat ambient term, off unless the scene has coverage) — §7. The Lootopia
> template bakes its own grid at start, because its island only exists once it has been built. The Veldrid
> backend and a GPU bake remain §9's gaps.

## 1. What is missing, and why it is the lighting gap that matters

Every other part of this engine's lighting model is present. `docs/lightmapping.md` bakes direct irradiance
into static renderers; `ReflectionProbe` and the skybox IBL bake give specular a local environment; the sun and
the Forward+ tiled locals give direct light with cascaded and atlas shadows. What is missing is the one thing
the others cannot cover: **indirect light on objects that move**.

A baked wall carries its own irradiance in a texture, so it looks right in a doorway. The character standing
beside it has no texture, no chart and no bake — it receives the flat ambient term, which is the *same colour
in the shadow of a building as in the open, the same colour above a green meadow as above white rock*. That is
exactly the artifact that makes a real-time character read as pasted into a scene rather than lit by it, and
it is the one a Fortnite-scale island cannot hide: the island is thousands of static props and a handful of
moving things, and the moving things are the ones the player looks at.

Unity's answer is the probe group: sample the scene's light into a cloud of points, store each point's
angular distribution, and interpolate between the nearest four for anything that moves. This document is that
system, its maths, and where it deliberately improves on the original.

## 2. The field: `SphericalHarmonicsL2`

A probe stores the incoming radiance field around its point, projected onto the first nine real spherical
harmonics:

```
c_lm = ∫ L(ω) Y_lm(ω) dω
```

Nine three-vectors: one for `l=0` (the average), three for `l=1` (which way the light comes from), five for
`l=2` (how tight the lobe is). That is the same nine coefficients Unity packs into `SHAr…SHCb`, in the same
order, so the numbers are portable.

Evaluating a normal applies the Ramamoorthi–Hanrahan convolution that turns radiance into a Lambertian
response:

```
(1/π) ∫ L(ω) max(0, n·ω) dω = Σ_l k_l Σ_m c_lm Y_lm(n),   k = (1, 2/3, 1/4)
```

The `1/π` is folded into `k` rather than left in the shader because of the next paragraph.

### The normalisation is chosen to replace the ambient term, not add to it

The engine's existing ambient is `Light.AmbientStrength × Light.Color × Light.Intensity`, added as
`ambient · albedo`. A uniform field of that same value evaluates — through the formula above — to exactly
that value for every normal. So a probe baked under an open sky holding the scene's own ambient term produces
the *identical pixel* to the flat term it replaces, and the difference between the two is only where the
scene's geometry makes them differ. That property is what lets the probe path ship behind a switch without a
"looks different everywhere" bump, and it is pinned by
`LightProbeTests.Ambient_EvaluatesToTheSameRadianceInEveryDirection`.

Order-2 truncation is real and is not hidden: a single delta light evaluates to a smooth lobe peaking at ~0.85
of the true clamped cosine. That is why a probe holds **indirect** light only; see §4.

## 3. The cells: Delaunay, and why

`ProbeTetrahedralizer` is Bowyer–Watson with a super-tetrahedron: insert probes one at a time, delete every
cell whose circumsphere contains the new point, refill the cavity from the point and the cavity's boundary
faces, and drop the cells that still touch the super-tetrahedron at the end.

Delaunay is the right structure for the same reason it is Unity's: barycentric interpolation across a
tetrahedron is **exact for any field that varies linearly in space**, and the empty-circumsphere property
keeps cells as well-shaped as the points allow, so a moving object never crosses a long thin cell. The
linear-exactness property is pinned directly — a probe grid whose field varies with height must reconstruct
that line at any interior point (`Sample_ReproducesALinearFieldExactly`) — because it is the difference
between interpolating between probes and snapping to the nearest one.

Two degeneracies are handled rather than discovered later:

- **Points on a neighbour's circumsphere.** A regular grid, the commonest probe layout there is, lands on
  degeneracies constantly. Points exactly on the sphere count as inside, which keeps the cavity closed. The
  test compares against a tolerance instead of requiring strict insidedness.
- **Coplanar or near-coplanar cells.** `Orient` rejects a cell whose six-times-volume is below `1e-18` and
  otherwise stores it positively oriented, so the circumsphere sign test has one precondition in one place.

## 4. The bake: indirect only, on the lightmapper's kernel

`LightProbeBaker` integrates the light reaching each probe with the *same* pieces the static bake uses:
`LightmapBakeMesh`, `BakedLight` and the same triangle BVH. That sharing is the substantive difference from
Unity, where the progressive lightmapper and the probe bake are separate passes whose results a scene has to
reconcile. Here a probe and the wall next to it agree about where the light comes from by construction.

Per direction (a Fibonacci spiral, so the sample set is deterministic and seed-free):

- **A ray hits geometry within the bounce reach** → that surface's albedo times the light it receives
  (ambient plus direct from every enabled light, with the same attenuation, spot cone, layer mask and shadow
  ray a texel gets) times the bounce strength.
- **The ray reaches open sky** → the ambient radiance.

Occlusion therefore *is* the ambient occlusion: a probe under a roof is darker than one beside it without a
separate AO pass, and a probe buried in a mesh comes out nearly black — the honest answer for a probe that
is not in the play space.

**Direct light is deliberately not in the field.** A sun-lit character gets its sun from the realtime light;
what the probe adds is the part the realtime path cannot see. Baking the sun in as well would double every
light that has a probe under it. The one place direct light *does* enter is through the bounce — sun on the
ground, reflected up onto the character — which is the effect the layer exists for.

The bake defaults are Lootopia-shaped (`DirectionCount = 128`, bounce 35% over 8 m, ambient 0.08 — the same
numbers `LightmapBakeSettings` uses), and `SceneLightProbeBaker` replaces the ambient with the scene's own
first directional light, `Color × Intensity × AmbientStrength`, so the bake speaks the same units as the
frame it lights. `Bake_AGroundPlaneBrightensTheProbeFromBelow` pins the consequence: white above, green
bounce below, on a green floor.

## 5. Sampling, and the edges

`LightProbeVolume.TrySample` returns the four probe indices and four weights for a point:

| Where the point is | What happens |
| :--- | :--- |
| Inside a cell | That cell's barycentrics, normalised. Continuous, exact for linear fields. |
| Inside the bounds but outside the hull (a notch, a corner) | The closest cell, negative barycentrics clamped away and renormalised — the nearest point on the hull, so light stays continuous at the boundary. |
| Outside every cell's box | The nearest probe, weight 1. |
| Fewer than four probes | The nearest probe. A line of probes spans no volume, and pretending otherwise would invent light. |

`LightProbes` is the scene-facing half: `Groups` (priority descending, then scene order), `Load` (resolves each
group's `BakedProbes` against the project root), `TrySample`, `Evaluate` and `HasCoverage`. A point no cloud
covers keeps the flat ambient term — "this corner was never probed" is a real answer.

## 6. What is authored, what is baked

- **Authored:** `LightProbeGroup.Probes` — local-space positions, plus `Priority`. `GenerateGrid(x, y, z,
  spacing)` fills a lattice centred on the object, which is the "add probes over this room" button in code.
- **Baked:** `Assets/LightProbes/<object id>.lightprobes` — positions and nine coefficients per probe, as
  YAML with a `.meta` sidecar like every other asset. `LightProbeGroup.BakedProbes` names it.

Probe positions are local so a group can be moved with its level; the *bake* is world-space light, so moving
the object after a bake leaves the probes behind — the same rule `docs/lightmapping.md` states for static
renderers. Bake after the level is where it belongs.

The tetrahedralisation is not stored. It is derived on load, so a hand-edited position cannot leave the asset
describing a cell that no longer exists. Loading is instant at the tens-to-hundreds of probes a scene authors.

## 7. The renderer: one lookup per object, one function per stage

The draw path asks a `SceneProbeSampler`, which snapshots the scene's loaded clouds once per frame
(`BeginFrame(Scene.Active)`, at the top of `OpenGLSceneRendererRenderPass.Render`) and memoises the answer per
object for the rest of that frame. A draw then binds the object's nine coefficients and the stage does the rest.

- **Sample where the object is.** `DrawBound` uses the submesh's world centre keyed by the `GameObject`; an
  instanced run and a script-instance batch sample once at the run's centre and share the field across
  instances — per-instance probes want a per-instance block in the instanced stage, which is the
  skinned-instancing increment's problem, not this one's.
- **Bind.** `OpenGLSceneProgram.UploadProbeLighting(SphericalHarmonicsL2?)` uploads `uProbeLighting = 1` and the
  nine coefficients, or just the flag at `0`. A uniform a program dropped reads back as `-1` and the upload is
  ignored, which is what makes a *custom shader variant* of `scene.frag` work without any extra wiring.
- **Evaluate.** `ProbeIrradiance(n)` in both fragment stages is the mirror of
  `SphericalHarmonicsL2.Evaluate`: the same basis constants, the same `k = (1, 2/3, 1/4)` band weights, the same
  clamp at zero. It replaces the ambient term:

  ```glsl
  result += (uProbeLighting != 0
             ? ProbeIrradiance(norm)
             : uDirLight.ambientStrength * uDirLight.color * uDirLight.intensity)
          * albedo * (1.0 - metallic) * ao;
  ```

  With no coverage the expression is the original one, evaluated in the original order, so a scene without
  probes draws the frame it drew before this layer existed. That is the compatibility gate, and it is structural
  rather than a promise: the flag is zero unless a cloud covers the object.

`skin.frag` is the stage a skinned character draws through, which is the object probe lighting exists for: the
mannequin walking past a tree now darkens under it and picks up the meadow's bounce.

## 8. The tests

| Test | Pins |
| :--- | :--- |
| ✔ Ambient evaluates to the same radiance in every direction | §2 normalisation — the replacement property |
| ✔ A directional field is brightest toward the light, symmetric sideways | §2 basis order and band weights |
| ✔ A constant field integrated over the spiral comes back constant | §4 quadrature weight `4π/N` |
| ✔ The spiral's directions are unit length and sum to zero | §4 even coverage without a seed |
| ✔ `WeightedSum`/`Lerp` blend by weight | §5 interpolation |
| ✔ A cube's corners produce ≥ 5 cells using all eight corners | §3 cells exist and are used |
| ✔ Four coplanar probes produce no cells | §3 degeneracy |
| ✔ An interior probe becomes a cell corner and samples exactly | §3 circumsphere sign |
| ✔ A linear field is reconstructed exactly at interior points | §3 Delaunay linear exactness |
| ✔ Outside the hull stays finite and returns the boundary field | §5 clamping |
| ✔ Two probes fall back to the nearest | §5 no volume |
| ✔ An open sky reproduces the sky | §4 bake identity |
| ✔ A green floor brightens the probe from below, green-tinted | §4 bounce |
| ✔ Two bakes of one input are equal | §4 determinism |
| ✔ Settings outside their ranges throw | §4 validation |
| ✔ A saved cloud round-trips positions and fields, with a `.meta` | §6 asset |
| ✔ A probe without nine coefficients is refused | §6 validation |
| ✔ A scene bake writes the asset, attaches the volume, and reports coverage | §6 end to end |
| ✔ A scene with no group says so | §6 error path |
| ✔ An in-memory bake attaches the cloud and writes nothing | §6 template path |
| ✔ The sampler answers inside coverage, null outside, and forgets between frames | §7 per-frame snapshot |
| ✔ The Lootopia island has coverage after it is built | §6–§7 end to end |

## 9. Honest gaps

- **OpenGL only.** Veldrid's fragment source does not declare the probe uniforms yet, so that backend draws
  the flat ambient term; it is a smaller edit than this one was (one string constant, one uniform struct, the
  same three call sites) and it belongs with the Veldrid context validation already owed.
- **No GPU bake, no progressive refinement.** The bake is one deterministic CPU pass; a 5 000-probe island at
  128 directions is a few million rays and belongs off the main thread (or on the GPU) before it is a
  production tool. `CancellationToken` is honoured per probe for exactly that reason.
- **No probe occlusion by the moving objects themselves.** A character does not darken the probes it walks
  through; that is a dynamic-GI problem, not a probe problem.
- **No `LightProbeProxyVolume`.** Unity's box-shaped volume for objects too large for one probe (a train, a
  rope bridge) is a second interpolation mode; nothing in the templates needs it yet.
- **No streaming tier.** Probes load whole with the scene, like bundles (`docs/addressables.md` §8).
- **No editor gizmo.** `NavMeshSurface`, `NavMeshAgent` and the joints have selection gizmos; probe positions
  draw only through the inspector list for now.
- **Sparse clouds interpolate across things they should not.** Delaunay has no idea a wall is between two
  probes; a doorway with probes either side will bleed. The fix is probes on both sides of the wall, which is
  what a human does — the same answer Unity gives.
