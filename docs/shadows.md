> **Status: the layer is implemented; increments 3 and 4 are polish.** `CascadeSplits` (§3), `LightSpaceFit` (§4),
> the `Shadows` component (§2.3), `ShadowCasters` (§5.2), the depth shaders (§5.3), `OpenGLShadowRenderer` with its
> `ShadowDepthTarget` layered attachment (§5.1) and the receiver in `scene.frag` / `skin.frag` (§6) all exist, and
> `OpenTKRenderer.RenderScenePass` runs the pass before `_postProcessor.BeginFrame()`. Every setting in §2 is
> editable from both front ends and round-trips through the scene file, `Splits` included.
> The caster list is also filtered by the camera's culling policy (its mask, per-layer distances and frustum — see
> `docs/culling.md`), so a layer a camera hides casts no shadow either, and by each casting light's own
> `Light.CullingMask`.
> The tests pin what needs no GPU — splits, the fit, the caster rules, the frame's early returns, the receivers'
> text against each other, the inspector's list kind, and the round-trip of every new serialized property. CI also
> compiles every shader and links all ten programs with `glslang`, which is what caught the compile error in both
> receivers that nothing else could (§7.1), and it draws the sun's shadow, a spot lamp's and a point lamp's on Mesa
> (§8). Veldrid now has a matching directional cascade and local point/spot depth/receiver paths, but has not been
> exercised in a graphics context.

Before this layer Overcore lit everything as if nothing were ever in the way. `scene.frag` sums a directional term,
up to four point lights and up to four spot lights over an albedo, and every surface it shades is lit through every
other surface. A crate on a floor casts nothing, a wall casts no shade into the room behind it, a character has no
anchor to the ground, and an interior is lit exactly as brightly as the meadow outside it. `OpenGLSceneRenderer`
issues exactly one `DrawElements` per visible mesh and reads no depth buffer other than the one it is drawing into.

That is the largest visible gap between this renderer and the engines it is modelled on, and unlike most of the
remaining gaps it is **entirely re-derivable**: a directional light's shadow map is an orthographic projection of a
frustum slice onto a depth buffer, compared per pixel. Unity's numbers for it are published in its serialized
`QualitySettings` assets and its `Light` component reference. There is no proprietary bake, no opaque asset format and
no solver to port — which is exactly why this is the layer to take next.

Two properties of the existing engine make it cheap to build and cheap to test:

- **The vertex layout already carries everything the depth pass needs.** `Vertex` has `Position` at location 0,
  `BoneIndices` at 4 and `BoneWeights` at 5, and `skin.vert` already knows how to turn those into a deformed position.
  A shadow caster is that same deformation with no fragment work.
- **The split is already static-then-skinned.** `OpenGLSceneRenderer` draws two passes with two programs and two sets of
  global uniforms. A depth pass is a third and a fourth, sharing that structure rather than inventing one.

Everything except the upload and the draw is arithmetic over matrices and floats, which is what makes it testable
without a window, a context or a GPU — the same property that makes `tests/Overcore.Tests/Animation` cheap to run, and
the reason cascade splits, frustum fitting and texel snapping are separate pure types rather than loops inside the
renderer.

## 1. The model: one depth map per cascade, compared in the receiver

A directional light has no position, so it cannot have a perspective shadow frustum. Its "eye" is cast from a chosen
orthographic box that looks along the light's direction, and the slices of the camera's view frustum are fitted into it.
That is what a **cascade** is: a partition of the camera's view by depth, each slice with its own shadow map, each map
covering the slice as tightly as an axis-aligned orthographic box allows.

Four cascades by default, because one map covering 150 units of view depth at a usable resolution is either enormous or
a blur, and because close geometry is what the eye judges contact by.

The loop, per frame:

1. Split the camera's shadow range into `n` cascades (§3).
2. For each cascade, fit a light-space orthographic box to the slice's eight frustum corners and snap it to texel
   boundaries (§4).
3. Render every caster into that cascade's depth texture, from the light, with a depth-only program (§5).
4. In the receiver's fragment shader, pick the cascade the fragment's view depth falls in, project the fragment into
   that cascade's light space, and compare (§6).

The matrix-fit and cascade derivation below covers directional lights. Point and spot lights now use separate local
shadow arrays: six 90-degree perspective faces per point light and one perspective projection per spot light. The
renderers share the local-light descriptors while keeping local map resolution independent of the cascade target.

## 2. The knobs, and where they live

Unity splits these across two places and Overcore keeps that split, because it is the right one: **per-light** settings
describe how one lamp casts, and **quality** settings describe how much the machine will spend on all of them at once.

### 2.1 Per light — on the `Light` component

Unity's `Light` component reference names six shadow properties. They go on `Overcore.Components.Light` with the same
names and the same meaning:

| `Light` member | Type | Default | Meaning |
| :--- | :--- | :--- | :--- |
| `Shadows` | `ShadowType` | `Soft` | `None`, `Hard`, `Soft`. `Soft` uses a weighted 3x3 PCF filter; `None` still lets the light be a receiver of other lights' shadows. Directional lights use cascades, point lights use six perspective faces, and spot lights use one perspective projection. Local maps pack into one 2048² atlas texture: up to 16 casting locals (≤64 faces) per frame, each tile at most 1024 texels a side and negotiated down under texel pressure (§8). |
| `ShadowStrength` | `float` `0..1` | `1` | How dark the shadow is. `0.4` is a shadow that lets a fifth of the light through — Unity's answer to a scene with no bounce lighting. |
| `ShadowBias` | `float` | `0.02` | Depth bias, in world units along the light (§6.1). |
| `ShadowNormalBias` | `float` | `0.4` | Normal offset, in shadow-map texels (§6.1). |
| `ShadowNearPlane` | `float` | `0.2` | Directional receivers ignore shadows nearer than this camera-space depth; local point/spot projections use it as their near clip plane. |
| `ShadowResolution` | `ShadowResolution` | `High` | `Low`, `Medium`, `High`, `VeryHigh` = 512, 1024, 2048, 4096 texels for directional maps; local tiles cap at 1024 texels a side inside the atlas — the atlas texel budget binds, not an array size (§8). |
| `CullingMask` | `LayerMask` | `Everything` | The layers this light reaches. A light that reaches no layer the camera draws is dropped before its uniforms are uploaded; a caster on a layer the casting light does not list is absent from that light's depth map (§5.2). |

`Light.CullingMask` **is** on this list now — it was deliberately absent while `Light` had no mask at all, and the
culling layer (`docs/culling.md`) is the mask that closes the gap. Two rules, both Unity's: the colour pass drops a
light whose mask overlaps no drawn layer once per frame (a forward renderer cannot test the mask per surface without
carrying it into the shader, so this is the frame-level approximation), and §5.2's caster list is filtered by the
casting light's mask, so a light that does not see a layer casts no shadow from it.

`ShadowType`, `ShadowResolution` and the existing `LightType` are all drawn as enum popups by both front ends — `ComponentValueDrawer.DrawEnum` (`src/OvercoreEditor/Inspector/ComponentValueDrawer.cs`) and `ComponentProperties.cs:360` — and all three round-trip through the existing serializer with no new code: `SerializeComponentProperties` reflects over public writable properties and writes each one only when it differs from a fresh instance's default, and `ComponentDeserializer.TryConvertValue` parses a `string` with `Enum.Parse(..., ignoreCase: true)` and a number with `Convert.ChangeType`. The inspector needs no new control kind either: `ShadowStrength`, `ShadowBias` and `ShadowNormalBias` are floats that `[Range]` already covers.

### 2.2 Per renderer — on `MeshRenderer`

Two more, because "does this cast" and "does this receive" are properties of a renderer, not of a lamp:

| `MeshRenderer` member | Type | Default | Meaning |
| :--- | :--- | :--- | :--- |
| `CastShadows` | `ShadowCastingMode` | `On` | `Off` (never drawn into a depth map), `On`, `TwoSided` (no face culling in the depth pass), `ShadowsOnly` (drawn into depth maps, skipped in the colour pass). |
| `ReceiveShadows` | `bool` | `true` | Whether the receiver shader samples at all. Off is what makes a fake shadow blob or a baked look possible. |

`ShadowsOnly` is the mode that makes an invisible caster — a collider-shaped box standing in for a detailed prop — a
one-line answer instead of a second material trick.

A third setting lives on the *material* rather than on either of those, because it describes the texture rather than the
object: **`Material.AlphaCutoff`**, `0` by default, the threshold below which a fragment is discarded in the colour pass
and in the depth pass alike. A fence whose holes are cut out of its texture needs both, and §5.5 says why one number
drives them.

### 2.3 Per scene — the `Shadows` component on an object

Cascade count, distance and splits are quality settings in Unity, held in `QualitySettings.asset` and overridable per
camera. Overcore has no quality levels, so they belong to the scene: a 20×20 interior and a 2 km valley do not want the
same 150-unit shadow distance, and the scene file is where that difference is written down.

They are a **`Shadows` component** on a single object, not a root-level key, and that is forced by the loader rather
than chosen for taste. `SceneLoader.DeserializeObjects` parses the whole scene as
`Dictionary<string, List<Dictionary<string, object>>>` and looks up exactly `"GameObjects"`: a root-level mapping such
as `Shadows:` is not a list of objects, and the deserialize fails before the first object is read. A component needs no
loader change at all — one factory registration, and `SerializeComponentProperties` writes its non-default values as it
already does for every other component:

```yaml
GameObjects:
- Id: 9b3f…
  Name: Sun
  Components:
    Light: …
    Shadows:
      Distance: 220
      Cascades: 2
      Splits: [0.25]
```

`Splits` appears only when a hand edit has made it differ from the derived list, and the block above is written the way
the serializer writes it: scalars that match a fresh instance are omitted, so a default component is a bare
`Shadows:` line.

| Member | Default | Notes |
| :--- | :--- | :--- |
| `Distance` | `150` | Metres of camera view depth covered by shadows. Past it, nothing is shadowed. |
| `Cascades` | `4` | `1`, `2`, `4`. Unity offers 1/2/4 for the same reason: 3 does not divide a view nicely and the split formula in §3 degenerates. |
| `Splits` | derived from `Cascades` (§3.2) | The `n-1` cumulative boundaries, normalised to `0..1` of `Distance`. Present in the file so a hand-tuned split survives a save, and editable as comma-separated numbers. A list that is out of order, too long or non-finite is repaired by `CascadeSplits.Sanitize` on use rather than rejected. |

`Resolution`, `Softness` and `BlendBand` were in an earlier draft of this table and are **not** on the component. The
map's size is the casting light's `ShadowResolution`, which is where Unity keeps it too; the tent's radius and the
cross-fade's width are `Shadows.PcfTexels` and `Shadows.BlendBand`, constants (§6.2). A scene-level knob that only the
receiver reads is a knob with no second reader, and what it would cost to add later is one property and one uniform.

**Exactly one is consulted.** A scene may hold several — one per region is a reasonable thing to want — and the one in
force is the first on an object that is `ActiveInHierarchy` with the component `Enabled`, which is the same "first
enabled wins" rule `Scene.FindMainComponents` already applies to `Camera` (its `MainCamera ??=` line) and `Skybox`. The rest are ignored without a warning, because a
scene that has two is a scene that has not decided yet, not one that is broken.

**A scene with no `Shadows` component keeps loading.** Absent means the defaults above, and the built-in shadow settings
are structurally complete, so every `.yaml` on disk loads and renders — with shadows now on, which is the point of the
layer, and is worth saying out loud because it is the one backward-compatible change that visibly changes every
existing project. There is therefore nothing to "add" to an existing scene to get shadows; adding the component is how a
project *departs* from the defaults.

Serializing it needed code in three existing files, and the list is why.

`SerializeComponentProperties` skips a property whose value equals a fresh instance's, comparing with `object.Equals`.
A `float[]` is compared by **reference**, so that test is true for every list: a default list would be written into every
scene file and a hand-tuned one would look no different from it. `Splits` is therefore written by its own arm in
`SceneSerializer`, which compares element by element against `CascadeSplits.Derive(Cascades)` and writes the list only
when they differ. On the way back in, `ComponentDeserializer.TryConvertFromList` gained `float[]` and `List<float>` —
before it converted a YAML sequence to `Vector2` and `Vector3` and refused everything else.

The order of the two values matters as much as either conversion. `Cascades`' setter rewrites `Splits`, which is what
makes a fresh instance compare equal to a loaded one, so a file that listed `Splits` before `Cascades` would lose the
hand edit to the derived list. The loader's `CreateShadowsComponent` applies `Cascades` first and `Splits` second
instead of trusting the order the YAML writer emitted.

`Splits` is **not** `[HideInInspector]`, and that was a bug in this layer's first cut rather than a stylistic choice. A
hidden property is never written to a scene file and never read from one, so "a hand-tuned split survives a save" was
a claim with no code path behind it, and `CascadeSplits.Sanitize`'s repair of a descending list could only ever run in a
unit test. The inspector shows it as comma-separated numbers, which is the same text an edit command carries.

## 3. Cascade splits

### 3.1 The rule

Cascade `i` (1-based) ends at view depth

```
splitIndex[i] = (2^i - 1) / (2^n - 1)      i = 1..n
farDepth[i]   = shadowDistance * splitIndex[i]
nearDepth[1]  = camera.NearClipPlane
nearDepth[i]  = farDepth[i-1]
```

For `n = 4` that is `(1, 3, 7, 15) / 15` = `0.0667`, `0.2`, `0.4667`, `1.0`; for `n = 2` it is `(1, 3) / 3` =
`0.3333`, `1.0`. At `Distance = 150` the four cascades end at **10, 30, 70 and 150 metres**, and their *widths* are
**10, 20, 40 and 80** — each cascade is exactly twice as deep as the one inside it.

That is not an invented formula. It is what Unity's own `QualitySettings.asset` contains: `shadowCascade2Split:
0.33333334` and `shadowCascade4Split: {x: 0.06666667, y: 0.19999999, z: 0.46666664}`, in every shipped quality level
from `Good` to `Ultra` in Unity's own sample projects. The halving ratio is what makes the sequence worth copying: a
cascade twice as deep covers twice the volume at the same texel count, so its texel density is half — and it is half
because that is where the eye stops being able to tell.

### 3.2 Overriding it

A scene may write any strictly increasing `Splits` list of `n-1` values in `0..1`. Two rules are enforced on load
rather than trusted:

- a value that is not finite, at or below the previous one, or not inside `(0, 1)` is **clamped** to keep the list
  strictly increasing, and the clamp is logged once;
- a list of the wrong length is **discarded** and the derived default is used, with a warning naming the scene file.

A split list that disagrees with `Cascades` is the kind of thing a hand-edited file produces, and it must not be a
divided-by-zero later.

### 3.3 Why not the logarithmic split

The other published rule is the practical split (Zhang et al., *GPU Gems 3*, chapter 10), which blends a uniform
division with a logarithmic one by a factor `λ`:

```
linear[i] = near + (far - near) * i / n
log[i]    = near * (far / near)^(i/n)
practical[i] = λ * log[i] + (1 - λ) * linear[i]
```

It produces better texel distribution for a very deep view frustum — a 10 km flight sim wants it — and it is worse than
the halving rule for the 100–300 metre scenes this engine is built for, because near the camera it spends a cascade
boundary the frame does not need. It is documented here as the known alternative and the shape a `Splits` list can be
filled from by hand; it is not the default, and no code path computes it. If it ever becomes one, it is a `Splits`
producer and nothing else in this document changes.

## 4. Fitting the light's box to a slice

### 4.1 Corners, then a box

For a cascade covering `[nearDepth, farDepth]`, in the camera's own space:

```
halfHeight = tan(fovY / 2)
halfWidth  = halfHeight * aspect
corner[k]  = cameraWorld * ( ±halfWidth * d, ±halfHeight * d, -d )
```

for the four sign combinations at each of `d = nearDepth` and `d = farDepth` — eight points. -Z is forward, matching
`Transform.Forward` and `Camera.GetViewMatrix`.

Transform all eight by the light's `view` matrix, take the componentwise min and max, and that is the orthographic box:
`left/right` from `x`, `bottom/top` from `y`, and the near/far pair from `z`. The projection is
`Matrix4x4.CreateOrthographicOffCenter(left, right, bottom, top, near, far)`.

**The clip coordinates and texture coordinates need two different remaps.** `System.Numerics` emits depth in `[0, 1]`,
but OpenGL stores `(ndc + 1) / 2`, so the depth texture holds `[0.5, 1]` and the receiver maps its depth with
`storedDepth = (projected.z + 1.0) * 0.5`. The orthographic x/y coordinates are ordinary NDC in `[-1, 1]` and must
map to UVs with `shadowUv = projected.xy * 0.5 + 0.5`. A previous receiver used raw x/y as UVs, silently mapping only
half of each cascade; both OpenGL receivers now remap and `ShadowShaderTests` pins that contract. The depth convention
is asserted from both ends — `TheProjectionsDepthIsDirect3DConventionAndTheShaderRemapsIt` pins the matrix output, and
the receiver test pins the z remap.

The alternative — baking the remap into the matrix — was rejected because it would make every test of §4's extents and
snapping assert against OpenGL's clip convention, which is a property of the backend rather than of the fit.

The light's `view` matrix is `CreateLookAt(eye, eye + lightDirection, up)` where `eye` is the centre of the slice's
bounding sphere and `lightDirection` is the direction the light *travels* — the negated `uDirLight.direction` the
renderer already uploads as "direction to light", since `scene.frag` computes `dot(normal, lightDir)` against a vector
pointing at the sun. Getting this backwards produces shadows pointing away from the sun, which is a bug that looks like
a working feature in a single-caster test scene and is obvious the moment two objects are near each other.

`up` is `Vector3.UnitY` unless the light points within a degree of straight down or straight up, in which case it is
`Vector3.UnitZ`. A degenerate up vector in `CreateLookAt` gives a NaN matrix, and a NaN matrix gives a black screen
rather than an error — the same class of failure `Camera.GetProjectionMatrix` already guards against.

### 4.2 Texel snapping, and why it is the most valuable test here

An orthographic box fitted tightly to eight corners has a size and a centre that move continuously as the camera moves,
so every step of the camera slides the depth map by a fraction of a texel and every shadow edge in the scene **crawls**.
The fix is to stop deriving the box's *size* from the fit at all:

```
radius     = half the diagonal of the slice's own frustum geometry   // from nearDepth, farDepth, fovY, aspect
texelSize  = 2 * radius / resolution
centre     = slice bounding-sphere centre, in light space
centre    = floor(centre / texelSize + 0.5) * texelSize             // snapped to the texel grid
box        = centre ± radius, on x and y
```

Three properties of that, each of which is the reason for the line above it:

- **`radius` is computed from the slice's geometry, never from the fitted box.** For a perspective frustum slice it is a
  function of `nearDepth`, `farDepth`, `fovY` and `aspect` alone — all constants for a frame in which the camera has not
  moved its lens — so translating or rotating the camera does not change it. A radius read back from the fit's min/max
  would change with every camera step, which makes the texel grid itself move and defeats the whole exercise.
- **The box is square and its extent is fixed at `radius`.** A size that varies per frame cannot be snapped to a grid
  that also stays put. A square also keeps the texel size identical in both axes, so the snap moves an integer number of
  texels in each and a diagonal shadow edge does not jitter on one axis and not the other.
- **Only the centre is snapped**, and `x`/`y` alone. The depth extent is widened to cover the slice and never quantised:
  depth resolution is precious and there is no visual gain from snapping it.

Only `x` and `y` are quantised. Depth is left alone: it gains nothing from a texel grid, since the depth buffer's own
resolution is what matters there, and quantising it pushes a corner out of the box on the one frame the rounding goes
the wrong way.

**The invariant, stated precisely,** because the looser version of this sentence is false and was written here first: a
camera translating by less than one texel does *not* leave the whole matrix bit-identical — the box is anchored to the
world, so the camera's distance along the light is a real change. What holds, and is what stops crawling, is three
things:

- **The extent, and therefore the texel size, is identical** for any camera translation that does not change the lens or
  the cascade's depths. This is the property a fit read back from min/max would break.
- **The snapped centre is always an exact whole number of texels** from the origin along each of the light's `x` and `y`
  axes — not merely close to one.
- **The snapped coordinate is a staircase.** As the camera moves, it holds still, then steps by exactly one whole texel
  — it never takes a fractional value. A depth map anchored this way is identical for a whole band of camera positions
  and then changes in one jump; the crawl this removes is a map that slides by a fraction of a texel every frame.

Together those are what "the shadow does not crawl" means, and each is a plain assertion. They catch a snap applied
before the fit instead of after, a snap in a mirrored basis, a snap that quantises depth, and a fit that depends on the
camera's absolute position — the failure that only appears once a level is 20 km from the origin. This is the layer's
equivalent of `palette * rendererWorld == identity` in the skinning layer, and it needs no GPU to check.

## 5. The depth pass

### 5.1 The target

`FramebufferBuilder` can attach a depth **renderbuffer** (`WithDepthStencil()`), which cannot be sampled. Shadows need a
depth **texture**, so the builder grows one method:

```csharp
FramebufferBuilder WithShadowDepthArray(int resolution, int layers)
```

The four cascades are **four layers of one `Texture2DArray`**, not four textures, and the reason is a language rule
rather than taste: GLSL 330 lets a sampler array be indexed only by a constant expression, so a receiver that picked its
cascade at run time could not write `uShadowMaps[cascade]`. A `sampler2DArray` is sampled with an arbitrary integer
layer, which is exactly the operation the receiver needs, so one texture with a layer per cascade is what makes §6.3
expressible in the shader version this engine compiles.

The builder allocates `Texture2DArray` storage of `DepthComponent24` with `layers` slices and a side of `resolution`,
sets nearest filtering and clamps to edge in all three dimensions. Each cascade is attached in turn with
`GL.FramebufferTextureLayer` to `DepthAttachment` of one framebuffer, `glDrawBuffer(GL_NONE)` and `glReadBuffer(GL_NONE)`
once — a depth-only framebuffer declares no colour attachment, and saying so is not optional: a framebuffer the driver
thinks is incomplete draws nothing and raises nothing. Status is checked with `GL.CheckFramebufferStatus` **after each
attachment**, and an incomplete one throws naming the layer rather than rendering a blank frame.

**Not a `sampler2DArrayShadow`, and not `TextureCompareMode = CompareRefToTexture`.** An earlier draft of this document
specified hardware comparison and the implementation does the comparison itself after an ordinary fetch. Two reasons,
and the second is the one that decided it: a slope-scaled bias has to be applied to the fragment's depth *before* the
test, and a hardware comparison's reference value is the one the shader passes in but its configured function and mode
are properties of the sampler, fixed when the program is compiled. `ShadowType.Hard` and `ShadowType.Soft` then cannot
share a program, which costs a whole second pair of lit shaders to save nine ALU instructions. An ordinary fetch of a
depth texture returns the stored depth in `.r`, so the test is `step(projected.z - bias, sampled)` — the same
comparison, written where the bias can be seen.

`DepthComponent24` rather than `DepthComponent32F`: 24 bits over a directional cascade's depth range is 16.7 million
levels across a few hundred metres, far past what the bias in §6.1 can meaningfully use, and 32-bit float depths cost
twice the bandwidth in the pass that runs four times a frame. There is **no reverse-Z** here and no infinite far plane:
both exist to rescue precision in a perspective projection running from a near plane to infinity, and an orthographic
box has neither problem.

`TextureWrapMode` gains a clamp-to-edge value for this — the existing `_wrapMode` defaults to `Repeat`, and a repeated
shadow map wraps the far side of a cascade onto its near side, which reads as a shadow that is present and in the wrong
place.

The array is allocated once at the resolution in force — the casting directional light's `ShadowResolution`, spelled in
texels by `Shadows.TexelsOf` — with `Cascades` layers, and reallocated only when either changes. `ShadowFrame.Build`
takes an explicit override as well, which is what a test uses to pin the two apart.
There is one directional light casting per frame, so there is one allocation to make; the note exists because the
obvious alternative, a texture array per light, is what a two-directional-light future would need and is not what this
increment builds.

**Local lights have a different target, and it is not an array.** Each point/spot face renders into a tile of one
square atlas texture (`LocalShadowAtlasTarget`, 2048² of `DepthComponent24`, nearest, clamped — the same terms as
above). A layer array could not negotiate resolutions: every layer shares one size, so one 1024 light would force
all of them to 1024². Tiles let each light ask for its own `ShadowResolution` (≤1024) and negotiate down when the
texel budget runs out — `LocalShadowAtlas` packs the frame, by count first at 256² tiles and then growing
resolutions in admission order (§8 states the budget). The pass clears the atlas once and renders each face under
its tile's viewport, so no face ever depth-tests against another's texels.

### 5.2 What is drawn

Every `GameObject` that is `ActiveInHierarchy`, has a `MeshRenderer` with a non-null `Mesh`, `Enabled` true and
`CastShadows` not `Off` — **and its `Skybox`, if any, is excluded**: the sky is a source of light, not an occluder.
That exclusion is the same one both existing passes already apply, and it is easy to lose in a third pass written by
copying the first.

**Which list.** Since docs/render-pipeline.md §4.8, that set is built once by
`RenderList.BuildShadowCasters(objects, culler)` and both depth passes draw from the resulting
`ShadowCasterInstance`s: the camera culler's layer policy applies at the builder (the frustum does not — an
off-screen caster still shadows into the slice), and an enabled `LODGroup` claims its levels, so exactly one
level casts, picked by screen height over the caster-valid levels. The per-light mask and per-cascade slice
tests below still apply on top of the subset, per map.

**Which light.** Casters are drawn for the one directional light the frame shades from — the first enabled one the
scene lists, which is exactly the light `Program.UploadLights` picks with
`lights.FirstOrDefault(l => l.Type == LightType.Directional)`. A scene with two directional lights already shades from
the first alone, so it now shadows from the first alone too, and the second's `Shadows` setting is inert rather than
half-honoured.

Each caster is tested against the cascade's slice before it is drawn, in the light's view, where a shadow falls
straight down -z: the bounding sphere of its `GameObject.GetWorldSpaceAABB` has to overlap the slice's eight corners
sideways and must not lie wholly beyond them. There is no test towards the light, because a caster outside the slice on
that side is what shadows it. The stretch of the previous cascade that blends into this one counts as part of the slice.
The test can keep a caster that turns out to shade nothing and never drops one that would have.

### 5.3 The two programs

Two shader files, for the same reason the scene has two: a shader assembled by `#define` substitution is a shader
nobody can read in the repository, and a static vertex must not pay for a bone fetch it never uses.

| File | Declares | Emits |
| :--- | :--- | :--- |
| `shadow.vert` | `aPosition` at location 0 | `gl_Position = lightViewProjection * model * vec4(aPosition, 1)` |
| `shadow_skinned.vert` | locations 0, 4, 5 | the same, after the palette's `SkinMatrix()` |
| `shadow.frag` | — | nothing; the depth buffer is the output |

`shadow_skinned.vert` contains, character for character, the `BoneMatrix` and `SkinMatrix` functions of `skin.vert`,
including `int texel = bone * 3`, the `mat4(column0, column1, column2, vec4(0.0, 0.0, 0.0, 1.0))` reconstruction and the
identity fallback for an unweighted vertex. They are copied rather than shared because GLSL 330 has no include, and
because the test in §9 asserts the two agree on the constants that tie the palette to the shader — a lookup shared by
`#include` would move that assertion from the shader source to a build step and weaken it.

`shadow.vert` must declare **no** bone attributes. That is asserted.

The static program takes exactly two uniforms, `model` and `lightViewProjection`; the skinned one takes those two and a
third, the palette sampler on the bone unit. Not `view`, not `projection`, not `uTiling`, not the lights: a depth pass
that uploads the frame's lighting uniforms is a pass someone forgot to trim.

`shadow.frag` is a `#version` line and an empty `main`, and it exists because `ShaderProgram` always compiles a vertex and a
fragment source pair — the depth buffer is written by the rasteriser before any fragment shader runs, so the fragment
stage has nothing to do and nothing to write. It is a file rather than a null argument because that is the shape
`ShaderProgram` already takes for every other program in the engine, and one empty shader is a smaller price than a
second constructor overload on it.

### 5.4 Depth-pass state

Rasteriser state is deliberately the opposite of the colour pass in the two places it matters:

- **Front-face culling.** Rendering back faces into the depth map moves every surface's recorded depth behind its
  front face, so a lit surface compares against a depth that is already behind it. This is the single change that buys
  the most freedom in §6.1's bias, and it is why the bias can be as small as `0.02`.
- **No MSAA, no blending.** Not applicable and not free.
- **A polygon offset only where face culling cannot help.** It is a bigger hammer than bias and it produces
  peter-panning at grazing angles, so it is the fallback rather than the first move — but `ShadowCastingMode.TwoSided`
  is exactly the mode that turns face culling off for a caster (a foliage card or a double-sided wall has no back face
  to cull to), and then the surface the light cannot reach is the same surface the receiver is, at the same depth.
  That caster gets `glPolygonOffset(3, 1)`, three texels' worth of the fragment's own depth slope plus one unit of
  quantisation, which is enough to clear the filter's reach and the fixed-point rounding. It is set and cleared with
  the culling state so it never leaks into the colour pass or onto a one-sided caster drawn next.

The offset is a NDC-depth offset applied by the rasteriser, so it is only meaningful because the depth stages write no
`gl_FragDepth`: a fragment shader that did would take the offset out of the rasteriser's hands entirely.

### 5.5 Cutouts, and why the test lives on the material

A chain-link fence, a leaf card and a grille are quads with holes cut in a texture. **`Material.AlphaCutoff`, `0` off by
default**, is the threshold below which a fragment is discarded — and it is one value read by three fragment stages:

| Stage | Test | Effect |
| :--- | :--- | :--- |
| `scene.frag`, `skin.frag` | base-color texture × material factor × vertex alpha against `uAlphaCutoff` | the fence has holes to look through |
| `shadow.frag` | the same three alpha factors against `uAlphaCutoff` | its shadow has the same holes |

Two discards on one number, because the failure this avoids is not a coarse shadow but a *disagreeing* one: a fence
that is see-through and casts a wall reads as a bug in the shadows rather than as a missing setting.

**`discard` and not blending**, and that is not a shortcut. There is no `GL.Blend` anywhere in the scene pass — the
composite is a full-screen quad and the scene target is MSAA and resolved, not blended — so a fragment's alpha has
exactly two meanings available: draw it or do not. Sorting translucent geometry per frame is a different feature with a
different cost, and it is not what a fence needs.

The OpenGL depth pass's cost is one extra varying per caster and one texture bind that it did not need before, on the
unit the colour pass already uses. `uAlphaCutoff` is uploaded per caster beside the UV transform, so a scene can mix a
cutout fence and an opaque wall in the same cascade. The Veldrid pass reads the same base-map UV transform, factors, and
vertex alpha from its shared material and vertex buffers.

A material with no cutoff sends `0`, and `alpha < 0.0` is false for every alpha a texture can hold, so the opaque case
costs one comparison and no branch that the compiler cannot fold away. A caster with no texture at all binds unit 0 to
zero rather than leaving the previous draw's texture there: OpenGL then samples `(0, 0, 0, 1)`, alpha 1, and the caster
is opaque, which is the right answer.

## 6. The receiver

### 6.1 Bias: two forms, and what each one costs

A surface's own depth, sampled in its own depth map, is offset from the recorded depth by the interpolation between
texel centres. Exactly zero bias is acne; too much is peter-panning. Two biases, applied together, because they fail in
different places:

**Constant + slope-scaled depth bias**, a distance along the light:

```
ndotl = clamp(dot(normal, lightDirectionToLight), 0, 1)
bias  = shadowBias * tan(acos(ndotl))            // grows to infinity at the horizon
bias  = min(bias, shadowBias * maxSlope)         // clamped, or a grazing floor goes black
```

`shadowBias` is a distance in world units. The map stores depth as a fraction of each cascade's own range, so the
receiver converts with the depth one world unit covers, read off the cascade's matrix; 2 cm then means 2 cm in the
innermost cascade and in the outermost.

The local point and spot maps store a perspective depth instead, which is not proportional to distance at all, so a bias
subtracted from it is worth about half a metre at 5 m from a light of range 10 and nothing at all near the far plane.
The local receiver therefore applies the same world-unit bias as the sun, and applies it to the *position*: after the
normal offset it walks `ShadowBias * max(slope, 0.2)` world units towards the light, then projects, then compares
unstored against stored depth with no bias left in depth space. Walking towards the light keeps the sample on the same
texel for a point light, whose projection is centred on it; the cube face is chosen from the offset position for the
same reason, so a fragment a few millimetres from a face boundary does not sample the neighbouring face.

Unity's `shadowBias` is this constant, and the `tan(acos())` shape is what lets one number work on both a floor facing
the sun and a wall catching it edge-on. The clamp matters: without it, a floor seen at a grazing angle flickers between
lit and unlit along its horizon and looks like z-fighting.

**Normal offset**, applied to the receiver's world position:

```
offset = normal * shadowNormalBias * texelSizeWorld
```

moving the sample point off the surface before it is projected. This is the one that fixes acne on a curved surface
without darkening the shadow's contact point, because it moves *along* the normal rather than *along* the view ray. It
needs the receiver's world normal, which `scene.vert` and `skin.vert` already compute and pass as `Normal`; it must be
applied to the world position **before** the light matrix and not to the resulting depth, because offsetting a depth
value moves the sample in the light's direction rather than the surface's.

The two failure modes, and the honest trade:

| Symptom | Cause | Move |
| :--- | :--- | :--- |
| Striped acne over a lit surface | Bias below the depth quantisation | Raise `ShadowBias`; confirm front-face culling is on in the depth pass. |
| Shadow detached from the caster's feet | Bias too high, or the normal offset scaled by view depth | Lower `ShadowBias`, raise `ShadowNormalBias`. |
| Pinholes and light leaks at a silhouette | Resolution too low for the distance | Raise `ShadowResolution` or lower `Distance`; the two are one dial. |

### 6.2 PCF

`ShadowType.Soft` takes a 3×3 weighted tap set around the fragment's texel, with each tap's offset one texel — the
radius is `Shadows.PcfTexels`, a constant rather than a scene knob. A wider tent is a wider penumbra and also a
penumbra that overflows the map's edge by more than a texel, and no scene in this engine has asked for either yet; the
uniform exists so that it costs nothing to add. What is *not* fixed is the penumbra's width in world units: one texel
of a 512 map covers eight times the ground one texel of a 4096 map does, so a low resolution is both coarser and
softer, which is the honest behaviour rather than a bug to smooth over. Weight is the standard separable tent
(`1, 2, 1` per axis). `ShadowType.Hard` takes the single centre tap, and is the setting that makes a 4× MSAA frame look
crisper at the cost of stair-stepped edges.

Nine taps at 2048² × 4 cascades is the cost this buys; a 4-tap rotated poisson would be cheaper and is a deliberate
non-goal here, since the tent is what makes a shadow edge read as soft rather than noisy and the engine's scenes are
small.

The result is `visibility` in `0..1`, then blended by the per-light strength:

```
shadowFactor = mix(1.0, visibility, shadowStrength)
```

and **multiplied into the light's diffuse and specular terms only** — not the ambient term, not the emissive term, not
the skybox. `shadowStrength` interpolating toward `1.0` rather than toward `0.0` is what makes `0` mean "no shadow" and
`1` mean "black".

### 6.3 Choosing the cascade

The fragment shader picks by **view depth**, not by projection: `depth = dot(fragmentWorld - cameraPosition,
cameraForward)`, compared against the cascade's `nearDepth`/`farDepth`. View depth and not `gl_FragCoord.z`, because
clip-space depth is non-linear in a perspective projection and its comparison in a shadow map's linear orthographic
depth would be meaningless.

Below `ShadowNearPlane` and past `Distance`, no sample is taken and the factor is `1.0`. The two bounds come from
different places on purpose: the first is the light's own setting (§2.1) and the second is the cascade schedule's. Both
of `ShadowNearPlane` and the normal offset were inert in this layer's first cut — the near plane was uploaded from the
first cascade's range instead of from the light, and the offset read only the first component of the texel vector — and
neither showed up as anything but "the shadows look a bit wrong at distance". Both are now asserted in
`ShadowShaderTests`.

In the last `BlendBand` of each cascade's range — 10% by default — the two adjacent cascades are both sampled and mixed
linearly, so the factor at the boundary is identical from either side. The outermost cascade has no successor and ends
in a hard cut to fully lit at `Distance`, which is why `Distance` should be chosen beyond where the eye is judging
contact. Unity's built-in pipeline switches hard and offers blending as an option; we blend unconditionally, because the
seam is unavoidable without it on the one surface every outdoor scene has — a long floor running away from the camera —
and because a visible seam is a worse artefact than one extra tap on a thin band.

### 6.4 Where it goes in the shader

`scene.frag` and `skin.frag` both gain the same receiver code, and the composite is untouched. In order, per fragment:

1. Compute `albedo`, `normal`, `viewDir` as today.
2. Compute the shadow factor **once**, from the directional light's direction, before the light loops.
3. `finalColor += CalcDirLight(...) * shadowFactor` — the directional term only.
4. Point and spot contributions unchanged; ambient and emissive unchanged.

The composite's exposure, Reinhard tonemap and explicit gamma 2.2 stay exactly where they are, **after** all of this,
in linear scene space. This is worth stating because [`color-consistency.md`](color-consistency.md) records how much
trouble a gamma mismatch between the editor viewport and the runtime caused; a shadow layer that sampled its depth map
through the same sRGB path as its colour would reintroduce it in a place that is much harder to see.

`MeshRenderer.ReceiveShadows = false` is a per-draw uniform that makes the receiver return `1.0` immediately, not a
second shader file. That is the one place a branch earns its keep, because the alternative is two more programs and the
loops around them.

### 6.5 The receiver's uniform contract

The two lit programs and the tests agree on a fixed set of names, and — as with `bone * 3` in the skinning layer — the
names are the contract, not an implementation detail. A rename on either side binds silently nothing, and the symptom
is a scene that is simply, uniformly lit:

| Uniform | Type | Meaning |
| :--- | :--- | :--- |
| `uShadowMap` | `sampler2DArray` | The cascades, one layer each. OpenGL reserves texture unit 2 for it, beside the material maps and bone palette. |
| `uShadowMatrices[4]` | `mat4[4]` | `lightViewProjection` per cascade. Fixed at four, as `uPointLights` and `uSpotLights` already are. |
| `uCascadeSplits` | `vec4` | The four `farDepth` values in view depth, `(10, 30, 70, 150)` at the defaults. |
| `uCascadeCount` | `int` | How many of the four are real this frame. |
| `uShadowDistance` | `float` | `Distance`. |
| `uShadowNearPlane` | `float` | `Light.ShadowNearPlane`, in camera view depth — the value below which §6.3 takes no sample. Not `CascadeFit.NearPlane`, which is a distance along the light's axis and is a different quantity in a different space. |
| `uShadowBias` / `uShadowNormalBias` | `float` | §6.1's two biases. |
| `uShadowStrength` | `float` | §6.2's blend toward `1.0`. |
| `uShadowSoftness` / `uShadowBlendBand` | `float` | The PCF tent's radius in texels and the cross-fade's fraction — `Shadows.PcfTexels` and `Shadows.BlendBand`, or `0` for a hard shadow. §6.2 says why they are constants rather than scene settings. |
| `uShadowTexelSize` | `vec4` | World units per texel, one component per cascade, indexed by `[cascade]` for the normal offset. All four, not just the first: one texel is 0.0125 m in the innermost cascade and 0.177 m in the outermost at the defaults, so reusing the first value would leave the outer cascades acne-prone by a factor of fourteen. |
| `uReceiveShadows` | `int` | `0` short-circuits the whole receiver. |
| `uCameraForward` | `vec3` | The view depth's axis (§6.3). Already derivable from the existing view matrix, but uploaded so the shader does not invert a matrix per fragment. |

Point and spot receivers ride the same programs on a parallel contract, matched by `(type, index-within-type)`
against the Forward+ tiled table's lanes:

| Uniform | Type | Meaning |
| :--- | :--- | :--- |
| `uLocalShadowMap` | `sampler2D` | The atlas (§5.1): every admitted face is a tile, addressed by its rect below. Unit 11. |
| `uLocalShadowMatrices` | `sampler2D` (data) | One slot per face: four texels per matrix (`LocalShadowMatrix`), then one rect texel per slot (`LocalShadowRect`: minU, minV, sizeU, sizeV). Unit 6, beside the bone palette's data texture. |
| `uLocalShadowInfo[16]` | `vec4[16]` | Per casting light: (type, index within type, first slot, 1/tileTexels). The last is the normal offset's texel size for that light's negotiated tile. |
| `uLocalShadowParameters[16]` | `vec4[16]` | (strength, bias, normalBias, soft) per casting light, as `Light` sets them. |
| `uLocalShadowMeta` | `vec4` | (casting count, 1/atlasSide — the PCF tap step in atlas UV, rect-row texel offset in the data texture, 0). |

PCF taps clamp into the face's rect before sampling, so a tap at the frustum's rim repeats the edge texel rather
than reading the neighbouring tile; with NEAREST filtering that is exact, not an approximation.

A light whose `Shadows` is `None` never reaches the shader: `ShadowFrame.Build` returns `ShadowFrame.None`, the depth
pass draws nothing, and the receiver uploads `uReceiveShadows = 0`. That is a stronger version of the original intent
below it — no separate "shadows off" code path in the shader, only a uniform that short-circuits the receiver — and it
costs nothing: the pass that would have drawn four depth maps is skipped entirely rather than run and then ignored.

`uReceiveShadows = 0` is also what a per-renderer `ReceiveShadows = false` uploads, so a renderer that does not receive
in a scene that does is the same short circuit rather than a per-object shader variant.

## 7. Frame order and what it costs

`OpenTKRenderer.RenderScenePass` gains one step, and it goes first:

```
1. shadow pass, cascades then local faces  (depth only, no colour, no MSAA; locals into atlas tiles)
2. skybox                       (unchanged, no shadows)
3. static scene pass            (with receiver)
4. skinned scene pass           (with receiver)
5. grid, gizmos, colliders      (editor only, unchanged)
6. resolve MSAA
7. bloom
8. composite (exposure, tonemap, gamma)
```

The shadow pass is the one thing in the frame that runs **before** `_postProcessor.BeginFrame()` binds the scene's MSAA
target: it draws to its own depth-only framebuffers and must not touch that target, the resolve, or the bloom chain. The
skybox is *inside* `BeginFrame()` and stays there — it is scene content and it owns the depth buffer the scene is drawn
against. Getting this backwards renders four cascades into the scene's colour target and one very confused frame.

Cost, stated plainly: **the draw call count per object goes from one to `n + 1`** — four cascades plus the colour pass
at the default — and the same for a skinned object, whose vertices additionally sample the bone palette once per
cascade. §5.2's per-cascade slice test cuts that back to roughly one cascade's worth per caster, so a scene of 500
casters goes from 500 draws a frame to about 520 rather than 2,500. It is a box test, not a hierarchy, so the CPU side is
still one iteration per object per cascade; a tree is what removes that and is not what this builds.
than after it, and the reason `Distance` and `Cascades` are exposed on the scene's `Shadows` component: turning a scene
down to 2 cascades cuts the shadow pass in half immediately, with no code change.

The four depth passes do not pay for MSAA, do not resolve, do not bloom and do not run a fragment shader, so their cost
is the vertex and raster work and not the per-pixel cost of the colour pass. That is what makes `n + 1` draws affordable
here where `n + 1` full shading passes would not be.

### 7.1 The shader gate, and the bug that earned it

The engine loads GLSL at run time. There is no build step that reads a `.frag`, so a shader that does not compile is not
a build failure — it is a program that fails to link when the editor starts, a log line nobody reads, and a black
viewport. This layer shipped one:

```glsl
float texelWorld = uShadowTexelSize[cascade];   // used here

vec3 offsetPos = worldPos + normal * (uShadowNormalBias * texelWorld);

int cascade = 0;                                 // declared here
```

That is an error in both `scene.frag` and `skin.frag`, which together are the entire colour pass. It passed the C#
build, because the shader is a text resource; it passed every test in §9, because those read the shader's text and
nothing in a test can evaluate a fragment stage; and it survived review, because the statement is eleven lines from the
declaration and reads correctly in both places. **The engine drew nothing and said so once, in a log.**

CI now compiles every stage and links all ten programs with `glslang`, which parses against the real specification and
needs no GPU and no display. Three things about it are worth knowing:

- It is built from the glslang **source**, not downloaded as a binary. The official release assets are served from
  `release-assets.githubusercontent.com`, which the environment this was written in cannot reach; `codeload.github.com`
  is reachable wherever the workflow runs, so `curl | tar` a tag and build it. `-DENABLE_OPT=0` is what makes that
  cheap: it drops the SPIRV-Tools submodule you need to *emit* SPIR-V and not at all to say whether a shader is
  well-formed, and the build goes from a 90 MB clone to about fifty seconds. The binary is cached on the glslang
  version alone — 50 s on a miss, 0 s on a hit — and the check itself is 1 s either way.
- The pairs are listed explicitly. A directory full of stages says nothing about which vertex stage belongs with which
  fragment stage, and `shadow.frag` is linked twice — against `shadow.vert` and against `shadow_skinned.vert` — so the
  list is per *program*, not per file. `tests/Overcore.Tests/Rendering/ShadowShaderTests.cs` reads that list out of
  `ci.yml` and asserts it is the same list the OpenTK renderers ask for, which is the only thing stopping the two from
  drifting apart.
- It checks the *programs* too, not just the files. A stage and its partner can each be legal and still not link:
  `out vec2 vTexCoords` against `in vec3 vTexCoords` is two valid files and one broken program, and the error arrives
  at load time exactly like the one above.

What it still cannot do is draw. A shader that compiles and links can be wrong about the sign of a matrix, the axis of a
bias, or which term it multiplies, and all of §6 is that kind of claim. The gate moves the line; it does not remove it.

## 8. Honest gaps — what this is not

- **One directional light casts.** Two directional lights already shade as one, and now cast as one (§5.2). Unity
  shadows every light that says it should; matching that is a texture array per light and a second cascade set, and it
  belongs with the point/spot work rather than before it.
- **Local shadow budget is an atlas, not a count.** Up to 16 point/spot lights cast in a frame (≤64 faces), packed
  as tiles of one 2048² depth texture — a bounded 12 MB at `DepthComponent24`, where the old layer array's worst
  case (four 1024 point lights) was already 72 MB with no bound stated. Admission is by count first (everybody fits
  at 256²), then resolutions grow toward each light's `ShadowResolution` (≤1024) in scene order, so a crowded
  frame degrades tile size rather than dropping casters wholesale; the 17th casting light, and any light past 64
  faces, casts nothing. Raising the atlas side (4096² = 48 MB) is a profiling decision, not a correctness one, and
  stays behind that constant until a scene measures the need.
- **No occlusion culling, and no culling hierarchy.** §5.2 tests each caster's box against each cascade's slice (and
  now against the camera's `ViewCuller` first — `docs/culling.md`), so an object is not drawn into a cascade that
  cannot see it — but the test is an iteration over a flat list, so it is `casters × cascades` box tests a frame. A BVH over the scene's objects is what removes that, and it is what a scene
  with tens of thousands of casters would need; §8's "occlusion" half of the phrase is untouched either way.
- **Cutouts test texture alpha only, not vertex alpha.** `Material.AlphaCutoff` (§5.5) discards in all three fragment
  stages, and the colour passes weigh `Vertex.Color.a` in as well because the output alpha already does. The depth pass
  does not: `shadow.vert` declares location 0 and location 3 and no colour, so a caster whose opacity comes from vertex
  alpha casts its whole quad. Fixing that means a third attribute and a third varying in the cheapest pass in the
  engine, for a case no material in this project uses.
- **Only a first direct-diffuse lightmap pass is baked.** There are no light probes or static shadow masks, and no
  indirect transport. `ShadowStrength` below `1` remains a stand-in for ambient contribution that real-time shadows alone do not provide.
- **No contact shadows, no screen-space ray marching.** A shadow's contact point is as tight as the cascade's texel size,
  which at 150 units over 4 cascades is coarse at the outer ring.
- **No cascade shadows for an orthographic camera.** `Camera` is perspective only, and the split formula in §3 assumes a
  perspective view. An orthographic camera would need an extent-based fit, which is a different §4.
- **Veldrid shadow parity is implemented but not runtime-validated.** It renders directional cascades and the local point/spot perspective layers, including alpha cutouts and CPU-skinned casters, and samples them with per-renderer receive control. Both backends still need a graphics-context run to verify depth conventions, face orientation, bias, filtering, culling, and resource lifetime. The editor currently runs OpenTK.
- **OpenGL reserves eight texture units for this material path.** Base color, bone palette, cascades, metallic-roughness,
  normal, occlusion, environment, and emissive maps occupy units 0 through 7. The Veldrid path uses descriptor sets
  instead. Devices with fewer fragment samplers are not currently capability-checked; the desktop GL baseline has more
  than this path needs.
- **CI draws one shadow, not every case.** Split arithmetic, the light-space fit, texel snapping, bias and the cascade
  choice are pure functions and are tested exactly; since the *Validate shaders* step, every stage and all ten programs
  are compiled and linked by `glslang` against the real GLSL specification, with no GPU involved. That check is not a
  formality: `uShadowTexelSize[cascade]` was written one statement above `int cascade = 0;`, which is a hard compile
  error in both receivers, and it passed the C# build, every CPU test, and a code review. The render tests then draw on
  Mesa's software rasteriser, and one checks that two cubes shade the floor on the side away from the sun. That is the
  test the sun's direction went without: while only the arithmetic was checked, every map was drawn from the far side.
  Since then three more pictures: a spot lamp's shadow at a cube's foot with the floor beside it unstriped, the same
  for a point light, and a two-sided floor out in the fourth cascade where one texel is a long way in depth. Those
  three are what the local bias and the polygon offset are for, and each failed on its own before its fix. What no
  green run proves is the rest of the picture — contact quality, cascade seams, soft-filter shape, a two-sided caster
  that should cast onto something else. Those need an eye.
- **A shadow is not a shadow without a receiver.** An object with `ReceiveShadows` off casts but is not darkened, and so
  does everything else if the frame never uploads §6.5's uniforms — which is the shape this bug takes in practice.
  This is exactly right and is still worth naming, because "my caster casts nothing" usually means the *floor* is the
  problem.
- **An empty custom split list is repaired, not honoured.** `Splits: []` on a four-cascade component is a list of the
  wrong length, so `CascadeSplits.Sanitize` discards it and derives the default rather than treating "no boundaries" as
  "one cascade is three times too wide". The alternative — stretching one boundary over the whole range — would draw
  something; this draws what the count says. The repair is silent outside the component's own return value, so a
  mistyped list looks like the default rather than like an error.

## 9. What the tests pin

Everything but the draw is deterministic, so the tests are exact rather than approximate — with two deliberate
exceptions, both float32 facts rather than choices: the fit's tolerances are `1e-3`-scale because a dot product hundreds
of texels from the origin loses more than that, and the slice-width test composes two rules (the near plane and the
staircase) so it is stated at a near plane of zero. A `…` below is an assertion this layer relies on and does not yet
make: mostly the receiver's arithmetic, which needs a fragment stage to evaluate. Note that the `✔` rows about shader
*text* and the two rows below about the shader *programs* are different kinds of claim: the first reads a file, the
second is `glslang` agreeing the file is legal GLSL, and neither is a rendered frame.

| Test | Pins |
| :--- | :--- |
| ✔ Four cascades split at 1/15, 3/15, 7/15 of the distance | §3.1's formula, against Unity's published `shadowCascade4Split` |
| ✔ Two cascades split at 1/3 | the same formula at `n = 2`, against `shadowCascade2Split` |
| ✔ Slice widths double: 1:2:4:8 | the property the split exists for |
| ✔ A split list out of order is clamped, not trusted | §3.2, and that a hand-edited file cannot divide by zero |
| ✔ A split list of the wrong length falls back to the derived default, and says it did | §3.2's recovery path |
| ✔ A scene with no `Shadows` component gets 150 / 4 / the derived splits | that every existing `.yaml` still loads |
| ✔ Two `Shadows` components resolve to the first on an active, enabled object | §2.3's "exactly one is consulted" |
| ✔ The light's box contains all eight slice corners, at every light angle and slice | §4.1 |
| ✔ A light pointing straight down — or up — does not produce a NaN matrix | the degenerate up vector, §4.1 |
| ✔ The light matrix points the shadow away from the sun, not into it | the negated direction convention |
| ✔ The extent and texel size are identical for any camera translation that leaves the lens alone | the property a min/max fit breaks, §4.2 |
| ✔ The snapped centre is an exact whole number of texels from the origin, on x and y | that the snap is a snap and not an approximation, §4.2 |
| ✔ The snapped x is a staircase: still, then exactly one texel, never a fraction | §4.2's third clause, and that nothing jitters at a fraction of a texel |
| ✔ The depth of the centre is not quantised | §4.2, the axis that is deliberately left alone |
| ✔ The fit's basis is the view matrix's own, and `axisX` is the negation of `cross(up, forward)` | the mirrored-basis bug §4.1 names |
| … A shadow framebuffer is refused, not rendered, when the status is incomplete | §5.1 |
| ✔ `shadow.vert` declares no `aBones` and no `uBoneTexture`; `shadow_skinned.vert` reads 4 and 5 | the two-program split, as `SkinningShaderTests` does for `scene.vert` / `skin.vert` |
| ✔ `shadow_skinned.vert` computes `bone * 3` and rebuilds `vec4(0.0, 0.0, 0.0, 1.0)` | that the palette contract of `skin.vert` is not forked |
| ✔ The receiver samples a `sampler2DArray` and never indexes an array of samplers | §5.1's GLSL 330 constraint |
| ✔ `scene.frag` and `skin.frag` declare the same receiver uniform names | §6.5, in both lit programs at once |
| ✔ The receiver multiplies the `CalcDirLight` term and no other | §6.4's order, asserted on the shader's own text |
| ✔ The depth shaders upload `model` and `lightViewProjection` and nothing else | that the pass was trimmed |
| … A more grazing normal biases more, up to the clamp | the slope term and its ceiling |
| … A normal offset moves the sample along the normal, not along the view | §6.1's two-bias split |
| … Cascade selection uses view depth, and switches at the split | §6.3 |
| … The last 10% of a cascade mixes both | the blend band, and that it lands exactly on the outer cascade |
| … `ShadowStrength = 0` leaves the surface fully lit; `1` fully dark | the `mix` direction, §6.2 |
| … The shadow factor multiplies the directional term and not ambient or emissive | §6.4's order |
| ✔ A `Skybox` object is in no cascade's caster list | the exclusion both colour passes already make |
| ✔ `CastShadows = Off` removes a caster; `ShadowsOnly` still draws in the depth pass and not in the colour pass | §5.2 and §2.2 |
| ✔ Every new serialized property survives a save and a load, and a default writes nothing | §2 and §2.3, through the real `SceneSerializer` and `SceneLoader` |
| ✔ `Cascades` rewrites `Splits`, and a load agrees with the instance that was saved | §2.3's round-trip property |
| ✔ `Build` returns `None` for no camera, no casting directional light, a light whose `Shadows` is `None`, and an empty scene | §5.2's "which light", and that a half-built frame is never returned |
| ✔ `Build` takes the first casting light, and its direction opposes `LightSpaceFit.DirectionToLight` | the same choice `UploadLights` makes, and the sign convention |
| ✔ The maps look along the sun's forward axis, as the lit pass does | that the shadow pass and the colour pass agree on where the sun is |
| ✔ A caster in a nearer cascade is kept for the cascade it shadows | §5.2's culling in the light's view |
| ✔ On a driver, a raised and a resting cube shade the floor away from the sun | direction, culling and bias together, in the picture |
| ✔ On a driver, a spot lamp and a point lamp each shade the floor at the caster's foot, and neither stripes the floor around it | §6.1's world-unit bias in the local maps, which §8 lists as unproven until it was drawn |
| ✔ On a driver, a two-sided floor 100 m out under a 20° sun is not darkened by itself | §5.4's polygon offset, where face culling cannot stand in for bias |
| ✔ An explicit resolution overrides the light's; with none, the light's `ShadowResolution` decides | that the per-light setting is not inert |
| ✔ A child of an inactive object casts nothing, and gets its shadow back when the parent re-activates | §5.2's `ActiveInHierarchy` rule |
| ✔ `TwoSided` culls nothing; every other caster culls front faces | §5.4 |
| ✔ `ShadowFrame.None` is a disabled frame, not null | that the Veldrid backend can be handed it |
| ✔ The fit's projection emits NDC depth in `[0, 1]`, so the buffer holds `[0.5, 1]` and the shader remaps | the convention mismatch that makes every shadow invisible, §4.1 |
| ✔ A hand-tuned split survives a save and a load, and a derived one is not written | §2.3, and the reference-equality trap a `float[]` sets |
| ✔ `Cascades` is applied before `Splits` on load, whatever order the file lists them | §2.3's dependency, asserted on a file written in the order that breaks it |
| ✔ The normal offset reads `uShadowTexelSize[cascade]`, and the receiver honours `uShadowNearPlane` | the two settings that were inert, §6.3 |
| ✔ Each cascade's texel size is wider than the last | §6.3, on the CPU side of the same contract |
| ✔ The inspector reads, writes, empties and refuses a list of numbers | `PropertyKind.Numbers`, §2.3 |
| ✔ All three fragment stages discard below the same `uAlphaCutoff`, and the value defaults to off | §5.5, asserted on the shaders' own text |
| ✔ Both depth vertex stages carry the texcoord the cutout needs | that a fence's shadow is fence-shaped, §5.5 |
| ✔ A material's cutoff survives a save and a load, and an opaque one writes nothing | §5.5 through the real serializer |
| ✔ Every stage compiles, and all ten programs link, in CI under `glslang` | the class of error no C# test can see: mismatched varyings, a name used before its declaration, a storage qualifier the stage may not use |
| ✔ The cascade index is declared before the array is subscripted with it | the exact bug that shipped, in both receivers |
| ✔ The pairs CI compiles are the pairs the renderers link | that a program added to a renderer without a line in the workflow is a program nobody is checking |
| ✔ Six medium spots all cast in the atlas, negotiating 1024/1024/1024/512/256/256 | §5.1's texel budget: admission by count, then resolution in order — six casters where the layer cap allowed four |
| ✔ A medium point light negotiates its cube to 512 tiles, not off | the halving ladder, and that a light is placed whole or not at all |
| ✔ Every local tile is a square inside the atlas and no two overlap | that a shared texel can never blend two lights' depths |
| ✔ The seventeenth casting local is past the receiver arrays | the 16-light cap the uniform arrays size |
| ✔ The matrices-then-rects row packs 64 slots (320 texels); unused slots are identity with zero rects | the data-texture contract both receivers fetch, §6.5 |

## 10. Where the code lives

`✔` means it exists; no mark means it is an increment still to come, and `✔` inside the path column means a piece this
layer reuses rather than adds.

| Piece | File |
| :--- | :--- |
| ✔ Split arithmetic, cascade ranges, the split sanitiser | `src/Overcore/Rendering/Shadows/CascadeSplits.cs` |
| ✔ The slice's corners, the light-space fit, texel snapping | `src/Overcore/Rendering/Shadows/LightSpaceFit.cs` |
| ✔ The per-scene `Shadows` component, its defaults and its resolution table | `src/Overcore/Rendering/Shadows/Shadows.cs` |
| ✔ Which objects cast, and from which side of their faces | `src/Overcore/Rendering/Shadows/ShadowCasters.cs` |
| ✔ A frame's cascades, gathered once, with `None` as the disabled value | `src/Overcore/Rendering/Shadows/ShadowFrame.cs` |
| ✔ Per-light shadow properties | `src/Overcore/Rendering/Light.cs` |
| ✔ Per-renderer casting and receiving modes | `src/Overcore/Rendering/MeshRenderer.cs` |
| ✔ The layered depth texture and its per-layer framebuffer | `src/Overcore/Rendering/OpenTK/ShadowDepthTarget.cs` |
| ✔ The local atlas packing: texel budget, shelf layout, count-then-resolution admission | `src/Overcore/Rendering/Shadows/LocalShadowAtlas.cs` |
| ✔ The atlas depth texture (2D, one framebuffer, tile viewports) | `src/Overcore/Rendering/OpenTK/LocalShadowAtlasTarget.cs` |
| ✔ The matrices-and-rects data row the receivers fetch | `src/Overcore/Rendering/Shadows/LocalShadowMatrixData.cs`, `src/Overcore/Rendering/OpenTK/OpenGLLocalShadowMatrixTexture.cs` |
| ✔ The four depth passes, the caster cull and the pass's GL state | `src/Overcore/Rendering/OpenTK/OpenGLShadowRenderer.cs` |
| ✔ The receiver's uniforms and their upload | `src/Overcore/Rendering/OpenTK/OpenGLSceneRenderer.cs` |
| ✔ The component factory, and the mesh renderer's non-nested properties | `src/Overcore/Scenes/ComponentDeserializer.cs` |
| ✔ The mesh renderer's cast/receive properties in the scene file | `src/Overcore/Scenes/SceneSerializer.cs` |
| ✔ The bone texture the skinned caster reuses | ✔ `src/Overcore/Rendering/OpenTK/OpenGLBoneTexture.cs`, `OpenGLSkinnedMeshData.cs` |
| ✔ The vertex layout both passes share | ✔ `src/Overcore/Rendering/Vertex.cs` |
| ✔ The frame order the pass slots into | ✔ `src/Overcore/Rendering/OpenTK/OpenTKRenderer.cs` |
| ✔ The depth shaders, and the cutout discard in all three fragment stages | `src/OvercoreEditor/EditorResources/Shaders/shadow.vert`, `shadow_skinned.vert`, `shadow.frag` |
| ✔ The cutout threshold on the material, and its two-sided serialization | `src/Overcore/Rendering/Material.cs`, `src/Overcore/Scenes/{SceneSerializer,ComponentDeserializer}.cs` |
| ✔ The receiver in the lit shaders | `src/OvercoreEditor/EditorResources/Shaders/scene.frag`, `skin.frag` |
| ✔ The shader gate: every stage compiled, every program linked, in CI | `.github/workflows/ci.yml` (*Validate shaders*) |
| ✔ The pair list, read back so it cannot drift from the renderers | `tests/Overcore.Tests/Rendering/ShadowShaderTests.cs` |
| ✔ The CPU-side tests: splits, the fit, the caster rules, the frame, the round-trips | `tests/Overcore.Tests/Rendering/{CascadeSplits,LightSpaceFit,Shadows,ShadowCasters,ShadowFrame,ShadowShader}Tests.cs`, `tests/Overcore.Tests/Scenes/ShadowSerializationTests.cs` |
| ✔ The list-of-numbers property kind the split list needs | `src/OvercoreEditorSession/Scene/ComponentProperties.cs`, `src/OvercoreEditorPhotino/Components/InspectorPanel.razor` |
| ✔ A `ComponentCatalog.BuiltIn` entry, so either front end can add a `Shadows` component | `src/Overcore/Components/ComponentCatalog.cs` |
| ✔ The split list's own serialization arm, and the loader's ordering of `Cascades` before `Splits` | `src/Overcore/Scenes/SceneSerializer.cs`, `ComponentDeserializer.cs` |

Three notes on what is deliberately *not* in that table. There is no `FramebufferBuilder` change: the builder's
`Build()` returns a colour target with an optional depth **renderbuffer**, which cannot be sampled, and the shadow target
wants the opposite shape — a samples-able depth texture with no colour at all. Bending one builder to produce both would
put a `layers` parameter on a method that has no use for one in nine of its ten calls, so `ShadowDepthTarget` owns its
own object. There is no `ShadowSoftness`/`BlendBand` on `Shadows` either: the receiver needs a constant, and a scene knob
that only the receiver reads is a knob with no second reader — §6.2 says what it costs to add one later. And the
There are no bespoke inspector rows, and none are needed: both front ends walk public instance properties with a setter
and skip `[HideInInspector]`, so every setting in §2 was already tunable the moment it was declared — `ShadowType`,
`ShadowResolution` and `ShadowCastingMode` as enum popups, the biases as `[Range]`-bounded numbers, `ReceiveShadows` as a
checkbox. An earlier revision of this document claimed those rows were outstanding; they were not, and the correction
matters because "not done" hid a real gap next to it. What genuinely was missing is `PropertyKind.Numbers`, a
comma-separated list of floats, which `Splits` needed and the inspector did not have. That is one `KindOf` case, one
`Read` arm and one `TryApply` case, plus a `case` in the Photino panel's switch — and `ComponentPropertiesTests` now
pins it reading, writing, accepting an empty field and refusing a word.

The Veldrid backend consumes the same `ShadowFrame` from `IRenderer.RenderFrame`; its depth pass renders each cascade
into an array layer before the colour pass and binds the resulting depth array to the receiver. The pass uses the same
material slots and CPU-deformed vertices as the colour path, so alpha-mask and skinning data stay consistent.
