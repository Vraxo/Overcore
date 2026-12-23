# Custom shaders

A custom shader is a `.glsl` file in your project with up to two functions: `vertex()` moves a mesh's vertices and
`surface()` decides what a surface is made of. Overcore's own stages call them, so skinning, shadows, lighting, fog
and lightmaps keep working around the few lines you write. Put the file's project-relative path in a material's
**Shader Name**, or drag the file there from the Content Browser. **Create Shader** in the Content Browser's context
menu writes a starting point.

```glsl
uniform vec3 tint = vec3(1.0);
uniform float sway = 0.05;

void vertex(inout Vertex v)
{
    vec3 world = (model * vec4(v.position, 1.0)).xyz;
    v.position.x += sin(uTime * 2.0 + world.x + world.z) * sway * max(v.position.y, 0.0);
}

void surface(inout Surface s)
{
    s.albedo *= tint;
}
```

Saving the file updates a running editor within a moment. A shader that does not compile draws solid magenta
and logs the driver's message; in that message, source string `1` is your file and the line numbers are its own.

## `void vertex(inout Vertex v)`

Runs once per vertex, in object space, before the model matrix. For a skinned mesh it sees the posed vertex.

| Field | Type | Meaning |
| --- | --- | --- |
| `v.position` | `vec3` | Position in object space |
| `v.normal` | `vec3` | Normal in object space |
| `v.uv` | `vec2` | UV0, before the material's tiling and offset |
| `v.uv2` | `vec2` | UV1 |
| `v.color` | `vec4` | Vertex colour |
| `v.instanceOrigin` | `vec3` | Where the instance stands, in an instanced draw (`Graphics.DrawMeshInstanced`): the instance matrix's translation. Zero in every other draw, and in the shadow pass, which never instances. |

The shadow pass runs `vertex()` too, so shadows move with what casts them. It has `model`, `uTime` and
`uCameraPosition`, but no `view` or `projection`: a `vertex()` that reads those compiles for the screen and not for
shadows.

Script instances (`Graphics.DrawMeshInstanced`) run `vertex()` per instance with `v.instanceOrigin` set, so a
bend that needs each instance's root — wind over a meadow, parting around a player — reads it there instead of
packing roots into a UV set, as Lootopia's grass once did. Offsets written into `v.position` are in the
instance's local frame, before its matrix; an instance placed with a turn turns them too.

## `void surface(inout Surface s)`

Runs once per pixel, before alpha cutout and lighting. The first five fields describe where the pixel is; the rest
start as the material sets them and can be changed.

| Field | Type | Meaning |
| --- | --- | --- |
| `s.position` | `vec3` | World position (read) |
| `s.uv`, `s.uv2` | `vec2` | UV0 and UV1, as `vertex()` left them (read) |
| `s.tiledUv` | `vec2` | UV after the material's tiling, rotation and offset (read) |
| `s.color` | `vec4` | Vertex colour (read) |
| `s.albedo`, `s.alpha` | `vec3`, `float` | Base colour and opacity, already including the texture, vertex colour and base colour factor |
| `s.emission` | `vec3` | Light the surface gives off |
| `s.normal` | `vec3` | World-space normal, already normal-mapped |
| `s.metallic`, `s.roughness`, `s.occlusion` | `float` | PBR inputs |

`#pragma unlit` draws `albedo` plus `emission`, fogged, without lights, shadows, sky or lightmap.

`s.alpha` takes effect through the material's **Alpha Mode**: `Mask` discards below the cutoff and `Blend`
composites. The shadow pass does not run `surface()`, so a cutout made or changed there does not change the shadow.

## Uniforms

`float`, `int`, `bool`, `vec2`, `vec3`, `vec4` and `sampler2D` uniforms appear in the inspector under
**Shader Parameters** and can be set per material. A value left alone keeps the default written in the file. Arrays
and other types compile but cannot be set.

Two uniforms are always declared for you:

| Uniform | Meaning |
| --- | --- |
| `uTime` | Seconds of scaled game time. In the native editor it also advances outside play mode. |
| `uCameraPosition` | The camera's world position |

Colours are linear values. Textures are sampled as sRGB colour; write `#pragma linear name` for one that holds data,
such as a mask. A texture a material does not set reads as white.

```glsl
uniform sampler2D rockTexture;
uniform float rockScale = 0.25;

void surface(inout Surface s)
{
    vec3 rock = texture(rockTexture, s.position.xz * rockScale).rgb;
    float steep = smoothstep(0.15, 0.35, 1.0 - s.normal.y);
    s.albedo = mix(s.albedo, rock, steep);
}
```

From a script:

```csharp
Material material = GetComponent<MeshRenderer>()!.Material;
material.ShaderName = "shaders/terrain.glsl";
material.SetShaderParameter("rockScale", 0.5f);
material.SetShaderTexture("rockTexture", "Rock");
```

A scene stores them in the material block:

```yaml
Material:
  Texture: Grass
  Shader: shaders/terrain.glsl
  ShaderParameters:
    rockScale: 0.5
  ShaderTextures:
    rockTexture: Rock
```

Materials are shared by reference, as elsewhere in the engine, so setting a parameter changes every renderer that
draws with that material.

## Terrain

`Terrain.Material` is what every chunk is drawn with. The inspector shows its textures, tiling, factors and shader on
the `Terrain` component. UVs run from 0 to 1 across the whole terrain, so **Texture Tiling** is the number of repeats
across it. For detail that should not stretch with the terrain's size, sample by `s.position.xz` as above.

## Helpers, stages and limits

- Helper functions and constants go in the same file. It is compiled into both stages; wrap code only one stage can
  compile in `#ifdef OVERCORE_VERTEX_STAGE` or `#ifdef OVERCORE_FRAGMENT_STAGE`.
- `#version` and `main()` belong to the engine; leave them out. Avoid the names the engine's stages already use, such
  as `ApplyFog` or `FragPos`.
- A material can set up to four textures. The standard lit shading already uses 16 fragment samplers, which is all
  that some drivers allow per stage (macOS among them). There, a **lit** shader that adds textures takes its ambient
  light and reflections from the nearest reflection probe alone, or the sky where there is none, without blending
  between probes. Desktop drivers on Windows and Linux generally allow more, and blend as usual.
- A material with no base-colour texture samples white there rather than black, so its colour is the one its factor
  says. The other four maps keep a black fallback and are read only when the material has one.
- Culling, physics, picking and lightmap baking use the mesh as authored. A `vertex()` that moves a mesh far outside
  its bounds can see it culled while still visible.
- Custom shaders run on the OpenGL renderer, which the editor and built games use. The Veldrid backend ignores them.
