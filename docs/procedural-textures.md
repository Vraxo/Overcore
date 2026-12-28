# Procedural Textures

A tileable PBR surface — albedo, tangent-space normal, packed ORM — generated from a recipe and a seed, with no file
in the repository and no codec dependency.

> **Status: landed.** `ProceduralTextures` generates a `SurfaceTextureSet`; `PngWriter` encodes it to bytes a
> `Material` accepts; the Lootopia template builds four sets at start and hands them to the island's ground, rock,
> snow, bark and foliage. §5 lists what it is not.

## 1. Why generate rather than ship

The comparison target (`vraxo/lootopia`) ships KTX2 sets — albedo+height, normal, roughness+AO — baked from Cycles
and encoded for the browser. This template ships nothing: its island is flat-coloured primitives, and in a
screenshot that is the single largest difference between the two builds. Three ways to close it, and why this one:

| Approach | Why not |
| --- | --- |
| Ship texture files | The repository becomes the delivery mechanism for megabytes of binary, and the template's whole point is that it is a few thousand lines of C# you can read. |
| Download a CC0 set at build time | A template that cannot run offline is not a template. |
| **Generate** | Deterministic, reviewable, zero bytes in git, and it exercises the engine's texture path the way a shipped asset would. |

The trade is honest: a generated surface is not a photographed one. It has no macro variation across a valley, no
author's intent, and its relief is derived from noise rather than from a sculptor. What it does have is *detail* at
the frequency the eye reads as material, and a normal map, and roughness that varies — which is most of what makes a
surface read as one.

## 2. The generator

`ProceduralTextures.Build(SurfaceRecipe, size, seed)`:

1. **A height field.** Value noise on a lattice whose coordinates wrap modulo the octave's frequency, bilinearly
   interpolated with a smoothstep, summed over `Octaves` doublings at half amplitude each. Because every octave's
   lattice wraps, the tile is seamless by construction rather than by blending an edge.
2. **A contrast stretch.** Summed value noise never reaches 0 or 1 — the average of eight lattice corners cannot be
   that extreme — so the field is rescaled to span `[0, 1]`. Without it, a recipe's roughness range would be sampled
   from its middle third.
3. **Three maps.** Albedo mixes the recipe's two colours by the height field and multiplies a high-frequency grain by
   `Speckle`, encoded to sRGB bytes because the engine binds base colour as `TextureColorSpace.Srgb`. The normal is
   central differences of the height field with wrapped neighbours, scaled by `NormalStrength × 32` (the height is
   unitless, so the slope scale is a taste constant). ORM packs occlusion in R (`0.55 + 0.45 × height`, so creases
   darken), roughness in G (the recipe's range across the height), and metallic in B (constant).

**Determinism** is a requirement, not a nicety: the template builds its world in code at start, so two runs of the
same build have to look identical. The lattice is an integer hash of `(x, y, seed)` — no clock, no `Random`, no
thread-order dependence.

**Tileability has a hard constraint**, and it is checked rather than hoped for: the highest octave's lattice
(`Cells × 2^(Octaves-1)`) must divide the tile size, or the Wrap at the tile's edge stops lining up and the seam
appears. `Build` throws `ArgumentOutOfRangeException` naming the frequency when it does not. This is also why every
recipe's `Cells` is a power of two.

## 3. The encoder

`PngWriter.EncodeRgba8(bytes, width, height, flipVertically, compression)` — a signature, `IHDR` (8-bit RGBA, no
interlace), one `IDAT` of unfiltered scanlines through `ZLibStream`, and `IEND`, each with a CRC-32. It is the
encoder the lightmap baker had inline (`BakedLightmap.EncodePng` now calls it with `CompressionLevel.Optimal` and
its row flip preserved); a generated surface uses `Fastest`, because it is decoded once and its bytes are not seen
again.

Storing the PNG bytes rather than raw pixels is deliberate: `Material.TextureData` is exactly that — a byte array
the engine's own `ImageLoader` decodes on the frame the material is first drawn — so a generated texture enters the
renderer through the same door as a file from disk, and costs nothing until it is sampled.

## 4. Using it

```csharp
SurfaceTextureSet grass = ProceduralTextures.Build(SurfaceRecipe.Grass);
Material ground = grass.ToMaterial(new Vector2(48f, 48f));   // tiling over the mesh's 0..1 UV
```

`ToMaterial` binds the ORM image to *both* the occlusion and metallic-roughness slots — the glTF packing puts
occlusion in R and roughness/metallic in G/B, which is what the built-in stages read — and sets every scalar factor
to 1 so the texture decides.

The recipes are `Grass`, `Rock`, `Wood`, `Foliage` and `Snow`, and a recipe is a record struct, so a variation is
`SurfaceRecipe.Foliage with { AccentColor = … }`. The template uses exactly that to get its second foliage shade
from the same generated bytes.

## 5. Honest gaps

- **No macro variation.** One tile repeated 48 times has no large-scale change across the island; a shipped set would
  blend two scaled layers or use a distance-driven macro mask. The engine has no layered material yet, so this is
  a materials-increment question, not a generator one.
- **No parallax or height output.** The height field is used to derive a normal and nothing else, because the
  built-in stages sample a normal map, not a height map.
- **CPU-generated, once.** Generation costs roughly 50 ms per set at 256². That is fine for a template and wrong for
  a hundred materials; the fix is a bake step that writes the assets out, which is the same "pipeline" the comparison
  target already has.
- **No compressed output.** The bytes are PNG. The *reader* takes KTX2 now — RGBA8, BGRA8, RGB8, BGR8, R8G8, R8 and
  BC1/BC2/BC3/BC4/BC5 are decoded to RGBA8 at load (`Ktx2` and `BcTexture`) — so a compressed set can be dropped into a
  project today. What is missing is the other direction: nothing here *writes* a KTX2, so the generator still pays for
  its output in PNG bytes and the load still decompresses a block format into RGBA8 in memory. An encoder would make
  the generated sets a quarter of the size and save the decode, and BC6H/BC7 remain unread by design (§ `Ktx2`).
