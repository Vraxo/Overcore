# Baked lighting (first usable pass)

Overcore has an editor-triggered static diffuse bake, persisted as project PNG assets and sampled by both scene-renderer sources. It is intentionally smaller than Unity's production lightmapper: the bake is deterministic and testable, with a triangle-BVH visibility pass and generated UV charts where UV1 is missing.

## Bake a scene

1. Mark each fixed `MeshRenderer` **Lightmap Static** in the Inspector. Moving objects should remain unmarked.
2. Provide non-overlapping `TEXCOORD_1` / UV1 lightmap coordinates in `[0,1]` for quality results. If UV1 is missing, collapsed, or non-positive in area anywhere, Overcore unwraps the mesh itself: it welds positions, splits the surface into charts at a 55° hard angle, unrolls any chart whose normals lie in one plane (a lathe's ground, exactly), projects the rest by dominant normal axis, growing each projection only as far as it cannot cover itself, and shelf-packs the charts into the atlas with a gutter. It persists the per-index seam UVs in the scene and expands the runtime mesh, so one surface point can carry two coordinates either side of a seam. Only if that unwrap cannot pack the mesh does it fall back to a grid of one triangle per chart. Both paths replace UV1 on that renderer, so materials authored to sample UV1 may look different.
3. Choose **File → Bake Lightmaps** while in Edit mode. Enabled directional, point, and spot lights with `ContributeToLightmap` enabled contribute, including the spot light's range and inner/outer cone falloff. Set it false for a realtime-only light. The bake writes content-addressed PNGs under `Assets/Lightmaps/`, assigns the path to each renderer, and marks the scene dirty. Save the scene to persist the bindings.

Bake resolution defaults to 128 (supported range 8–1024), with 2 texels of edge dilation, a small uniform ambient floor, and eight deterministic cosine-hemisphere visibility samples for ambient occlusion (50% default strength, 2-unit range). AO only attenuates the ambient floor, not direct light. The optional single diffuse-indirect bounce defaults to 35% strength with four deterministic samples and an 8-unit reach; hit-surface vertex colors and material base-color factors tint the bounce. Texture-based albedo, emissive contribution, and recursive/multiple bounces are not yet included. Baked values are linear RGBA8 diffuse irradiance; chart alpha records coverage. `CoveredTexels` and `OverlappedTexels` are reported in the bake result. Any UV overlap means distinct surfaces compete for the same texel and the result is not reliable.

By default, a renderer with a lightmap uses baked-only diffuse lighting: the sampled irradiance is multiplied by the material base color, alpha cutouts, material AO, and emission are retained, and realtime direct light and IBL are bypassed. Enable **Lightmap Realtime** on that renderer to add realtime-only direct lights and specular IBL over the baked result. Mark such lights with `Light.ContributeToLightmap = false`; lights left enabled for baking are skipped in this mixed pass to avoid double-counting. Unmarked renderers keep the ordinary realtime PBR path. This remains diffuse-only for baked energy: metallic response, normal-map influence, and specular reflections are not represented in the bake. The OpenGL and Veldrid scene shader sources both support the binding; Veldrid still needs context-level validation.

## Baking a world that builds itself in code

`SceneLightmapBaker.BakeInMemory(scene, settings)` is the same bake with the file step removed: it charts, bakes
and attaches the result to each renderer as encoded PNG bytes (`MeshRenderer.LightmapTextureData`), writing nothing.
The scene renderer prefers those bytes over `LightmapTextureName`, so a world that only exists after its builder has
run — the Lootopia template's island — can light its statics without a project root, an asset on disk, or a second
bake on the next run. `BakeAndSave` and `BakeInMemory` share the extraction and the kernel, so the two see the same
world and the same margins.

The split that keeps a mixed bake honest: leave the sun realtime (`ContributeToLightmap = false`) and let the map
carry *ambient × occlusion* only. The shader skips the ambient term a mixed lightmap replaces and keeps the direct
one, so nothing is counted twice and nothing loses its sun — including the player, which no lightmap can follow —
while the bounce stays with the probe layer every object reads.

### Where this leaves the lathe island

The island's receivers are lathe primitives, and the two chart sources it could have used before were both unusable:

| Source | What went wrong |
| --- | --- |
| The mesh's parametric UVs (a cylinder's `u` around, `v` along) | A cylinder's **cap** collapses to a line in UV space — degenerate, zero area — and that cap is the island's entire walkable surface. Cones and spheres fail the same way at their poles. |
| The per-triangle grid fallback | Island triangles are large: a 48-segment ground cylinder is 553 m around, so one triangle spans ~11.5 m. At 128² each chart is a few texels and the baked value is constant across a whole triangle — an occlusion harlequin at the scale of the geometry rather than the scale of the occlusion. |

`LightmapChartUnwrap` answers both. The ground is a chart whose normals lie in one plane, so it **unrolls
exactly** — arc length against height, angles integrated along the mesh's own edges rather than read per vertex,
with the seam triangle lifted so the atlas is cut instead of folded. The cap is planar, so it **projects
exactly**. Both keep one chart over hundreds of triangles, which is what a lightmap needs. The tests hold that
to numbers rather than to an eye: a grid and a cylinder flatten at unit scale (a cylinder with the right
circumference-to-height aspect), a cube splits into one chart per face, and every coordinate lands in `[0,1]`
with positive area in every triangle.

Non-ring charts are bucketed by dominant normal axis — normals within about 35°, which bounds the distortion — and
each bucket is grown into charts whose projections provably do not overlap: a triangle joins one only if its
projection is clear of everything already in it. That rule earns its place on surfaces that fold over themselves. A
helical ramp two turns high projects both turns onto the same annulus, so a naive whole-bucket projection puts two
surfaces on one texel and the bake lies exactly where the ramp folds; growing the charts splits it, and a test asserts
that no two triangles in the atlas overlap.

It is still not conformal, and the reason is structural rather than a shortage of effort: least-squares conformal maps
and angle-based flattening need a chart with a boundary to pin, and a closed chart — a sphere, a rock — has none until
it is **cut**. Cutting a closed surface into disks is the missing piece; conformal flattening is the easy half that
comes after it.

What the island still does not do is *bake*. The template bakes light **probes** and nothing calls `BakeInMemory`
for the map: attaching a static map at build time would add seconds to startup, for ambient × occlusion the probe
layer already delivers to every object in it. The unwrap exists so that decision stays about cost, not capability.

## Current limits and next work

- Automatic charts come from a hard-angle split, exact unrolling for planar-normal charts, overlap-free chart growth for the rest, and shelf packing. Box projection is not conformal, so a smooth curved chart gets seams; a one-triangle-per-chart grid remains only as the last resort when a mesh cannot be packed at all. Imported meshes with existing non-degenerate UV1 use it as-authored; the importer also uses UV1 for material coordinate selection, so inspect it for lightmap overlaps.
- Direct Lambert lighting from directional, point, and spot lights plus an optional single sampled diffuse bounce. Visibility uses a CPU triangle BVH, but the per-texel bake is still CPU-bound. Mixed mode only adds explicitly realtime-only direct lights; there is no denoising, emissive GI or HDR output; dynamic objects are lit by the separate probe layer in [Light Probes](light-probes.md), which bakes on the same kernel.
- A single map is made per renderer, shelf-packed with a fixed gutter. Mip-aware chart padding (a gutter that survives a mip chain), cutting closed charts into disks and conformal flattening for what remains are future work.
- Transparent materials and skinned renderers are not bake targets. Cutout materials retain their alpha test when rendered, but the CPU visibility pass treats their triangles as solid occluders. Static lightmaps are not expected to remain correct when their renderer or contributing lights move.
- Old content-hashed bake PNGs are intentionally left in `Assets/Lightmaps/` after rebakes; deleting unreferenced generated assets is a later cleanup step.

The CPU kernel is directly callable through `LightmapBaker.Bake`; `SceneLightmapBaker.BakeAndSave` performs scene extraction, PNG persistence, and binding; `BakeInMemory` does the same without the files. Tests cover UV rasterization, directional/spot energy, ambient occlusion, a diffuse-indirect bounce, shadow visibility, PNG decoding, saved bindings, validation, and cancellation.
