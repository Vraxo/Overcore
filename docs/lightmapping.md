# Baked lighting (first usable pass)

Overcore has an editor-triggered static diffuse bake, persisted as project PNG assets and sampled by both scene-renderer sources. It is intentionally smaller than Unity's production lightmapper: the bake is deterministic and testable, with a triangle-BVH visibility pass and simple generated UV charts where UV1 is missing.

## Bake a scene

1. Mark each fixed `MeshRenderer` **Lightmap Static** in the Inspector. Moving objects should remain unmarked.
2. Provide non-overlapping `TEXCOORD_1` / UV1 lightmap coordinates in `[0,1]` for quality results. If UV1 is missing or degenerate, Overcore generates a simple one-triangle-per-chart grid, persists per-index seam UVs in the scene, and expands the runtime mesh so each triangle can use its own chart. This fallback keeps simple meshes bakeable but is not a production UV unwrap: it can be very inefficient, needs sufficient bake resolution, and replaces UV1 on that renderer (so materials authored to sample UV1 may look different).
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

### Why the template does not use it yet

The island's receivers are lathe primitives, and neither available chart source is good enough for them:

| Source | What goes wrong |
| --- | --- |
| The mesh's parametric UVs (a cylinder's `u` around, `v` along) | A cylinder's **cap** collapses to a line in UV space — degenerate, zero area — and that cap is the island's entire walkable surface. Cones and spheres fail the same way at their poles. |
| The per-triangle grid fallback | Island triangles are large: a 48-segment ground cylinder is 553 m around, so one triangle spans ~11.5 m. At 128² each chart is a few texels and the baked value is constant across a whole triangle — an occlusion harlequin at the scale of the geometry rather than the scale of the occlusion. |

That needs a real chart unwrap — connected components, a conformal or angle-based flattening, and a packing pass
with a gutter — which is this document's "atlas packing and mip-aware chart padding" item, not a template change.
Until then the island keeps its realtime sun and shadows, and its ambient comes from the probe layer.

## Current limits and next work

- The automatic fallback is a basic per-triangle grid, not a quality atlas unwrap. Imported meshes with existing non-degenerate UV1 use it as-authored; the importer also uses UV1 for material coordinate selection, so inspect it for lightmap overlaps.
- Direct Lambert lighting from directional, point, and spot lights plus an optional single sampled diffuse bounce. Visibility uses a CPU triangle BVH, but the per-texel bake is still CPU-bound. Mixed mode only adds explicitly realtime-only direct lights; there is no denoising, emissive GI or HDR output; dynamic objects are lit by the separate probe layer in [Light Probes](light-probes.md), which bakes on the same kernel.
- A single map is made per renderer. It is acceptable as a first pass but wastes space and can expose seams; atlas packing and mip-aware chart padding are future work.
- Transparent materials and skinned renderers are not bake targets. Cutout materials retain their alpha test when rendered, but the CPU visibility pass treats their triangles as solid occluders. Static lightmaps are not expected to remain correct when their renderer or contributing lights move.
- Old content-hashed bake PNGs are intentionally left in `Assets/Lightmaps/` after rebakes; deleting unreferenced generated assets is a later cleanup step.

The CPU kernel is directly callable through `LightmapBaker.Bake`; `SceneLightmapBaker.BakeAndSave` performs scene extraction, PNG persistence, and binding; `BakeInMemory` does the same without the files. Tests cover UV rasterization, directional/spot energy, ambient occlusion, a diffuse-indirect bounce, shadow visibility, PNG decoding, saved bindings, validation, and cancellation.
