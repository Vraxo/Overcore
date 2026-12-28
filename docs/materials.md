# Physically based materials

Overcore's built-in scene material uses the glTF metallic-roughness workflow and a Cook–Torrance BRDF in the OpenGL static/skinned shaders and the Veldrid scene shader. Existing scene YAML remains compatible: the old `Texture`, `TextureTiling`, `EmissiveColor`, `SpecularIntensity`, `Shininess`, and `AlphaCutoff` fields still load. Legacy specular fields remain serialized for old projects; new lighting uses the PBR inputs.

## Material inputs

| Input | Meaning |
| --- | --- |
| `Texture` / `TextureTiling` / `TextureOffset` / `TextureRotation` / `TextureCoordinate` | Base-color (albedo) map, UV transform (scale, offset, rotation in radians), and selected UV set. Base color is sampled as sRGB. |
| `MetallicRoughnessTexture*`, `NormalTexture*`, `OcclusionTexture*`, `EmissiveTexture*` fields | Each data/emissive map can have its own path, UV set, scale, offset, and rotation. These are applied independently from the base-color transform. Both renderers support `TEXCOORD_0` and `TEXCOORD_1`. |
| `BaseColorFactor` | RGBA multiplier applied to the base-color map and vertex color. |
| `MetallicFactor` | Scalar metalness in `[0, 1]`. |
| `RoughnessFactor` | Scalar perceptual roughness; clamped to `[0.04, 1]` in the shader. |
| `MetallicRoughnessTexture` | glTF-style packed map: roughness in green, metallic in blue. Sampled as linear data. |
| `NormalTexture` / `NormalScale` | Tangent-space normal map and intensity. The shader builds a per-fragment tangent frame from position and UV derivatives, so imported meshes do not need an extra tangent vertex stream. Sampled as linear data. |
| `OcclusionTexture` / `OcclusionStrength` | Ambient occlusion in the red channel and its blend strength. Sampled as linear data. |
| `EmissiveTexture` / `EmissiveColor` / `EmissiveStrength` | sRGB emissive map multiplied by an HDR-capable color factor and strength; glTF `KHR_materials_emissive_strength` is imported. |
| `DoubleSided` | Renders both front and back faces and flips the geometric normal on back faces, matching glTF double-sided materials. |
| `AlphaMode` | `Opaque`, `Mask` (cutout), or `Blend` (straight-alpha compositing). Transparent submeshes are sorted back-to-front by camera-space depth of their own bounds centers, with depth writes disabled; they do not cast their own shadows. Opaque or masked sections on the same renderer still cast. |
| `AlphaCutoff` | Cutout threshold. Base-color texture alpha, material alpha, and vertex alpha are applied consistently in color and shadow passes. Existing scenes with a non-zero cutoff retain cutout behavior. |

The editor exposes a material-slot selector plus the selected slot's PBR factors, UV transforms, and map paths on `MeshRenderer`; maps can be assigned by entering their project-relative paths or using the existing texture asset drag-and-drop target. Embedded PNG/JPEG images are decoded directly from glTF/GLB payloads; by default, scene saves keep those bytes as base64 in the material block. Projects that prefer separate assets can call `ModelImporter.ExtractEmbeddedImages(model, "Assets/Textures/Imported")`, which writes content-addressed PNG/JPEG files, updates each material's texture path, and clears the inline payload. Scene serialization stores the first slot in the existing inline `Material` block and additional glTF primitive slots in `Materials`, preserving compatibility with existing scenes and prefabs. Imported mesh sections retain their source index ranges and material slot indices, so meshes with multiple primitive materials draw with the right surface rather than collapsing to the first material.

## Lighting and texture color space

Directional, point, and spot direct lighting use a GGX normal distribution, Smith geometry term, and Schlick Fresnel, with diffuse energy reduced by metalness. A scene skybox supplies split-sum image-based lighting: a cosine-weighted diffuse irradiance cubemap, GGX-prefiltered specular mip chain, and generated BRDF integration LUT are baked from the six source faces when the skybox loads. Local `ReflectionProbe` components can override and blend this environment by priority and box influence. Both resource managers load base-color and emissive maps with sRGB sampling and metallic-roughness, normal, and occlusion maps as linear data. Metallic-roughness uses the glTF channel convention (G = roughness, B = metalness).

Local `ReflectionProbe` components load a baked cubemap by asset name, provide an axis-aligned influence box, priority, and an outside blend shell, and blend diffuse/specular IBL against the scene skybox. Specular lookup uses box-projected parallax correction. The two highest-ranked probes at each indexed submesh-bounds center are blended per fragment against the global skybox; lower-priority probes are excluded. Probe cubemaps are static; runtime capture is not implemented. Transparent sorting is per-submesh camera-space depth of bounds centers in both backends; it still cannot correctly order intersecting transparent geometry. Embedded-image extraction is opt-in through `ModelImporter.ExtractEmbeddedImages`. glTF alpha mode, double-sided state, base-color and metallic-roughness scalar factors are imported; independent KHR_texture_transform values and texture-coordinate selection are imported for all five PBR maps. Both renderers support UV sets 0 and 1; when a material requests a higher set, import reports a warning and rendering falls back to UV0. The Veldrid scene path samples the same five PBR maps, applies per-map transforms and UV0/UV1 selection, evaluates GGX/Smith/Schlick direct lighting for directional, point, and spot lights, and uses baked skybox or local-probe irradiance and GGX-prefiltered maps with the shared BRDF LUT. Both backends now cast and receive directional cascades plus local point (six-face) and spot (perspective) shadows; the current local-shadow budget is four casting local lights at up to 1024 texels per side. Veldrid also CPU-deforms skinned meshes. These paths still require a .NET build, automated tests, and graphics-context validation. Transparent blend factors, per-submesh sorting, depth testing, and disabled depth writes are aligned across backends; intersecting geometry still requires an order-independent transparency technique. OpenGL uses the GPU skinning palette.

## Texture files

Map paths take PNG, JPEG and KTX2. The first two go through StbImage; a KTX2 is recognised by its twelve-byte
identifier rather than by its extension, so a renamed file is still read as what it is. `ImageLoader` decodes it to
RGBA8 and the rest of the pipeline — mip generation, wrap modes, sRGB binding, the lightmap baker, the UI — never learns
otherwise.

| Accepted | Notes |
| --- | --- |
| `VK_FORMAT_R8G8B8A8_*`, `B8G8R8A8_*` | Copied, with BGRA put back into RGBA order. |
| `VK_FORMAT_R8G8B8_*`, `B8G8R8_*` | Alpha filled with 255. |
| `VK_FORMAT_R8G8_*` | Read as red and green, the two channels of a tangent-space normal; blue is left at 0. |
| `VK_FORMAT_R8_*` | Read as grey, which is what a mask or a height map wants. |
| `VK_FORMAT_BC1_RGB/RGBA`, `BC2`, `BC3`, `BC4_UNORM`, `BC5_UNORM` | Unpacked by `BcTexture`. BC1_RGBA keeps its transparent index; BC1_RGB's fourth colour is opaque black. |

A `_SRGB` format is decoded the same way and bound as sRGB by whichever slot names it, because the renderers take their
colour space from the material rather than from the file.

Refused, with a message naming the reason rather than a guess: BasisLZ and Zstandard supercompression (both need a
transcoder this build does not carry), BC6H and BC7 (their decode needs the specification's subset-pattern tables), ETC2
and ASTC (mobile formats neither renderer uploads), BCn `_SNORM`, cubemaps (the cubemap loader takes six files), texture
arrays. `Ktx2.Supported` lists what is taken, for the message a project sees when it is not.

Only the largest level of a file's mip chain is decoded; `TextureLoader` generates mips from it like it does for a PNG.
That trades a little load time for the property that every texture in the engine has been through one code path.
