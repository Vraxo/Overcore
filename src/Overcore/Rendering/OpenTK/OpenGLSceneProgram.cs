using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Lighting;
using Overcore.Rendering.Shadows;
using Overcore.Rendering;
using Overcore.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.OpenTK;

internal sealed class OpenGLSceneProgram : IDisposable
{
    private struct MatrixUniforms
    {
        public int Model;
        public int View;
        public int Projection;
        public int ViewPosition;
    }

    private struct MaterialUniforms
    {
        public int Texture;
        public int MetallicRoughnessTexture;
        public int NormalTexture;
        public int OcclusionTexture;
        public int EmissiveTexture;
        public int Lightmap;
        public int HasLightmap;
        public int Tiling;
        public int TextureOffset;
        public int TextureRotation;
        public int TextureCoordinate;
        public int Emissive;
        public int EmissiveStrength;
        public int AlphaCutoff;
        public int AlphaMode;
        public int DoubleSided;
        public int BaseColorFactor;
        public int MetallicFactor;
        public int RoughnessFactor;
        public int HasMetallicRoughnessMap;
        public int HasNormalMap;
        public int HasOcclusionMap;
        public int HasEmissiveMap;
        public int NormalScale;
        public int OcclusionStrength;
        public int Irradiance;
        public int PrefilteredEnvironment;
        public int HasEnvironment;
        public int EnvironmentMaxLod;
        public int BrdfLut;
        public int GlobalIrradiance;
        public int GlobalPrefilteredEnvironment;
        public int SecondaryIrradiance;
        public int SecondaryPrefilteredEnvironment;
        public int LocalProbeWeight;
        public int SecondaryProbeWeight;
        public int GlobalEnvironmentMaxLod;
        public int SecondaryEnvironmentMaxLod;
        public int ProbeCenter;
        public int ProbeBoxMin;
        public int ProbeBoxMax;
        public int SecondaryProbeCenter;
        public int SecondaryProbeBoxMin;
        public int SecondaryProbeBoxMax;
        public int MetallicRoughnessTiling;
        public int MetallicRoughnessOffset;
        public int MetallicRoughnessRotation;
        public int MetallicRoughnessCoordinate;
        public int NormalTiling;
        public int NormalOffset;
        public int NormalRotation;
        public int NormalCoordinate;
        public int OcclusionTiling;
        public int OcclusionOffset;
        public int OcclusionRotation;
        public int OcclusionCoordinate;
        public int EmissiveTiling;
        public int EmissiveOffset;
        public int EmissiveRotation;
        public int EmissiveCoordinate;
    }

    private struct DirLightUniforms
    {
        public int HasLight;
        public int ContributesToLightmap;
        public int Direction;
        public int Color;
        public int Intensity;
        public int Ambient;
    }

    private readonly ShaderProgram _shader;
    private readonly MatrixUniforms _matrices;
    private readonly MaterialUniforms _material;
    private readonly MaterialConstantCache _materialConstants = new();
    private readonly DirLightUniforms _dirLight;

    /// <summary>
    /// The probe uniforms: one flag and the nine coefficients, uploaded per object rather than per frame — two
    /// objects a street apart are lit by different probes, which is the whole point of the layer.
    /// </summary>
    private readonly int _probeLighting;
    private readonly int[] _probeSH = new int[SphericalHarmonicsL2.CoefficientCount];

    /// <summary>The debug channel uniform; -1 in a program whose source has no channels, which uploads ignore.</summary>
    private readonly int _debugView;

    /// <summary>The Forward+ light table's sampler and header uniforms (tile grid, table size — see
    /// <see cref="OpenGLTiledLightTexture"/>). Locations, fetched once like every other uniform here; a custom
    /// shader's fragment stage has neither, and uniform uploads to location −1 are ignored by GL.</summary>
    private readonly int _tiledLightTexture;
    private readonly int _tiledLightHeader;

    /// <summary>
    /// The receiver's uniforms. A struct rather than a block of locals so each program keeps its own indices: the
    /// static and skinning programs happen to agree today and are not required to.
    /// </summary>
    /// <remarks>
    /// The settings type is written out in full wherever it is named in this file. A bare <c>Shadows</c> in
    /// <c>Overcore.Rendering.OpenTK</c> binds to the <c>Overcore.Rendering.Shadows</c> <em>namespace</em>, not to the
    /// component inside it, so <c>Shadows.PcfTexels</c> would be a member lookup on a namespace.
    /// </remarks>
    private struct ShadowUniforms
    {
        public int Map;
        public int Matrices;
        public int Splits;
        public int Count;
        public int Distance;
        public int NearPlane;
        public int Bias;
        public int NormalBias;
        public int Strength;
        public int Softness;
        public int BlendBand;
        public int TexelSize;
        public int Receive;
        public int CameraForward;
    }

    private struct FogUniforms
    {
        public int ColorDensity;
        public int Parameters;
        public int Storm;
        public int StormColor;
        public int StormCenter;
    }

    private readonly FogUniforms _fog;
    private readonly ShadowUniforms _shadow;
    private readonly int _localShadowMap;
    private readonly int _localShadowMatrices;
    private readonly int _localShadowMeta;
    private readonly int[] _localShadowInfo = new int[LocalShadowAtlas.MaxLights];
    private readonly int[] _localShadowParameters = new int[LocalShadowAtlas.MaxLights];

    /// <summary>One cascade's four matrices, uploaded as one array. Shared, because it is per frame.</summary>
    private readonly float[] _shadowMatrixScratch = new float[OpenGLSceneRenderer.MaxShadowCascades * 16];

    /// <summary>The stage files this program was built from, which a custom shader's variant is composed from.</summary>
    private readonly string _vertexPath;
    private readonly string _fragmentPath;

    public OpenGLSceneProgram(string vertexPath, string fragmentPath, string description)
        : this(
            LoadStandardProgram(vertexPath, fragmentPath, description),
            vertexPath,
            fragmentPath)
    {
    }

    /// <summary>
    /// The standard stages as shipped, with <c>OVERCORE_TILED_LIGHTS</c> defined when the driver exposes a
    /// seventeenth fragment texture unit. The lit stages already declare sixteen samplers — all some drivers
    /// (macOS) allow — so the tiled table's sampler exists only where it fits; elsewhere the assignment and
    /// table are still built (and the texture never created), but no program declares the table and the tile
    /// loops compile out. Null-on-missing-files keeps <see cref="ShaderProgram.FromFiles"/>' error path.
    /// </summary>
    private static ShaderProgram LoadStandardProgram(string vertexPath, string fragmentPath, string description)
    {
        string? resolvedVertex = EditorResources.Find(vertexPath);
        string? resolvedFragment = EditorResources.Find(fragmentPath);
        if (resolvedVertex is null || resolvedFragment is null
            || GL.GetInteger(GetPName.MaxTextureImageUnits) <= 16)
        {
            return ShaderProgram.FromFiles(vertexPath, fragmentPath)
                ?? throw new InvalidOperationException(
                    ShaderProgram.DescribeLoadFailure($"Failed to load {description} shaders."));
        }

        string vertex = File.ReadAllText(resolvedVertex);
        string fragment = WithDefineAfterVersion(
            File.ReadAllText(resolvedFragment), "OVERCORE_TILED_LIGHTS");
        return new ShaderProgram(vertex, fragment);
    }

    private OpenGLSceneProgram(ShaderProgram shader, string vertexPath, string fragmentPath)
    {
        _shader = shader;
        _vertexPath = vertexPath;
        _fragmentPath = fragmentPath;

        _fog = new()
        {
            ColorDensity = Location("uFogColorDensity"),
            Parameters = Location("uFogParameters"),
            Storm = Location("uStorm"),
            StormColor = Location("uStormColor"),
            StormCenter = Location("uStormCenter"),
        };

        _matrices = new()
        {
            Model = Location("model"),
            View = Location("view"),
            Projection = Location("projection"),
            ViewPosition = Location("uViewPos")
        };

        _material = new()
        {
            Texture = Location("uMaterial.texture_diffuse"),
            MetallicRoughnessTexture = Location("uMaterial.metallicRoughness"),
            NormalTexture = Location("uMaterial.normalMap"),
            OcclusionTexture = Location("uMaterial.occlusionMap"),
            EmissiveTexture = Location("uMaterial.emissiveMap"),
            Lightmap = Location("uLightmap"),
            HasLightmap = Location("uHasLightmap"),
            Tiling = Location("uTiling"),
            TextureOffset = Location("uTextureOffset"),
            TextureRotation = Location("uTextureRotation"),
            TextureCoordinate = Location("uTextureCoordinate"),
            Emissive = Location("uEmissive"),
            EmissiveStrength = Location("uEmissiveStrength"),
            AlphaCutoff = Location("uAlphaCutoff"),
            AlphaMode = Location("uAlphaMode"),
            DoubleSided = Location("uDoubleSided"),
            BaseColorFactor = Location("uBaseColorFactor"),
            MetallicFactor = Location("uMetallicFactor"),
            RoughnessFactor = Location("uRoughnessFactor"),
            HasMetallicRoughnessMap = Location("uHasMetallicRoughnessMap"),
            HasNormalMap = Location("uHasNormalMap"),
            HasOcclusionMap = Location("uHasOcclusionMap"),
            HasEmissiveMap = Location("uHasEmissiveMap"),
            NormalScale = Location("uNormalScale"),
            OcclusionStrength = Location("uOcclusionStrength"),
            Irradiance = Location("uIrradianceMap"),
            PrefilteredEnvironment = Location("uPrefilteredEnvironment"),
            HasEnvironment = Location("uHasEnvironment"),
            EnvironmentMaxLod = Location("uPrefilteredMaxLod"),
            BrdfLut = Location("uBrdfLut"),
            GlobalIrradiance = Location("uGlobalIrradianceMap"),
            GlobalPrefilteredEnvironment = Location("uGlobalPrefilteredEnvironment"),
            SecondaryIrradiance = Location("uSecondaryIrradianceMap"),
            SecondaryPrefilteredEnvironment = Location("uSecondaryPrefilteredEnvironment"),
            LocalProbeWeight = Location("uLocalProbeWeight"),
            SecondaryProbeWeight = Location("uSecondaryProbeWeight"),
            GlobalEnvironmentMaxLod = Location("uGlobalPrefilteredMaxLod"),
            SecondaryEnvironmentMaxLod = Location("uSecondaryPrefilteredMaxLod"),
            ProbeCenter = Location("uProbeCenter"),
            ProbeBoxMin = Location("uProbeBoxMin"),
            ProbeBoxMax = Location("uProbeBoxMax"),
            SecondaryProbeCenter = Location("uSecondaryProbeCenter"),
            SecondaryProbeBoxMin = Location("uSecondaryProbeBoxMin"),
            SecondaryProbeBoxMax = Location("uSecondaryProbeBoxMax"),
            MetallicRoughnessTiling = Location("uMetallicRoughnessTiling"),
            MetallicRoughnessOffset = Location("uMetallicRoughnessOffset"),
            MetallicRoughnessRotation = Location("uMetallicRoughnessRotation"),
            MetallicRoughnessCoordinate = Location("uMetallicRoughnessCoordinate"),
            NormalTiling = Location("uNormalTiling"),
            NormalOffset = Location("uNormalOffset"),
            NormalRotation = Location("uNormalRotation"),
            NormalCoordinate = Location("uNormalCoordinate"),
            OcclusionTiling = Location("uOcclusionTiling"),
            OcclusionOffset = Location("uOcclusionOffset"),
            OcclusionRotation = Location("uOcclusionRotation"),
            OcclusionCoordinate = Location("uOcclusionCoordinate"),
            EmissiveTiling = Location("uEmissiveTiling"),
            EmissiveOffset = Location("uEmissiveOffset"),
            EmissiveRotation = Location("uEmissiveRotation"),
            EmissiveCoordinate = Location("uEmissiveCoordinate")
        };

        _dirLight = new()
        {
            HasLight = Location("uHasDirLight"),
            ContributesToLightmap = Location("uDirectionalBaked"),
            Direction = Location("uDirLight.direction"),
            Color = Location("uDirLight.color"),
            Intensity = Location("uDirLight.intensity"),
            Ambient = Location("uDirLight.ambientStrength")
        };

        _debugView = Location("uDebugView");
        _probeLighting = Location("uProbeLighting");
        for (int coefficient = 0; coefficient < _probeSH.Length; coefficient++)
        {
            // One location per array element: glUniform3fv with a count would work too, but asking for each
            // element's location is what an implementation guarantees for an array of non-array uniforms, and a
            // uniform a program dropped reads back as -1, which every upload below then ignores.
            _probeSH[coefficient] = Location($"uProbeSH[{coefficient}]");
        }

        _tiledLightTexture = Location("uTiledLightTexture");
        _tiledLightHeader = Location("uTiledLights");

        _shadow = new()
        {
            Map = Location("uShadowMap"),
            Matrices = Location("uShadowMatrices"),
            Splits = Location("uCascadeSplits"),
            Count = Location("uCascadeCount"),
            Distance = Location("uShadowDistance"),
            NearPlane = Location("uShadowNearPlane"),
            Bias = Location("uShadowBias"),
            NormalBias = Location("uShadowNormalBias"),
            Strength = Location("uShadowStrength"),
            Softness = Location("uShadowSoftness"),
            BlendBand = Location("uShadowBlendBand"),
            TexelSize = Location("uShadowTexelSize"),
            Receive = Location("uReceiveShadows"),
            CameraForward = Location("uCameraForward")
        };
        _localShadowMap = Location("uLocalShadowMap");
        _localShadowMatrices = Location("uLocalShadowMatrices");
        _localShadowMeta = Location("uLocalShadowMeta");
        for (int i = 0; i < LocalShadowAtlas.MaxLights; i++)
        {
            _localShadowInfo[i] = Location($"uLocalShadowInfo[{i}]");
            _localShadowParameters[i] = Location($"uLocalShadowParameters[{i}]");
        }

    }

    /// <summary>
    /// This program with a custom shader compiled into both stages. Throws when the result does not compile or link,
    /// with the driver's log.
    /// </summary>
    public OpenGLSceneProgram Variant(CustomShaderSource custom) =>
        Variant(custom, GL.GetInteger(GetPName.MaxTextureImageUnits));

    /// <summary>
    /// The instanced twin's variant of <paramref name="custom"/>: the same shader composed into the vertex
    /// stage with <c>OVERCORE_INSTANCED</c> defined, so <c>vertex()</c> runs and sees the per-instance lanes
    /// (locations 7–11 are pinned in the stage source, so the variant reads the instance buffer the standard
    /// instanced program does, and <c>v.instanceOrigin</c> carries each instance's translation).
    /// </summary>
    internal OpenGLSceneProgram Variant(CustomShaderSource custom, bool instanced) =>
        Variant(custom, GL.GetInteger(GetPName.MaxTextureImageUnits), instanced);

    /// <param name="fragmentSamplers">How many samplers a fragment stage may use.</param>
    internal OpenGLSceneProgram Variant(CustomShaderSource custom, int fragmentSamplers, bool instanced = false)
    {
        // The lit stages use up to 16 samplers, which is all that some drivers (macOS) allow — plus the tiled
        // table's, where a seventeenth unit exists. A lit shader that adds textures there blends no probes,
        // which frees four.
        int textures = custom.Properties.Count(property => property.Type == ShaderPropertyType.Texture);
        int baseSamplers = fragmentSamplers > 16 ? 17 : 16;
        bool singleProbe = !custom.Unlit && textures > 0 && baseSamplers + textures > fragmentSamplers;

        string fragment = custom.Compose(
            OpenGLCustomUniforms.ReadStage(_fragmentPath), ShaderStageKind.Fragment, singleProbe);
        if (!custom.Unlit && fragmentSamplers > 16)
        {
            fragment = WithDefineAfterVersion(fragment, "OVERCORE_TILED_LIGHTS");
        }

        string vertex = custom.Compose(OpenGLCustomUniforms.ReadStage(_vertexPath), ShaderStageKind.Vertex);
        if (instanced)
        {
            vertex = WithDefineAfterVersion(vertex, "OVERCORE_INSTANCED");
        }

        ShaderProgram shader = new(
            vertex,
            fragment)
        {
            // An unlit variant drops the lighting uniforms, and every one of them would be reported as missing.
            WarnOnMissingUniforms = false
        };

        return new OpenGLSceneProgram(shader, _vertexPath, _fragmentPath);
    }

    /// <summary>
    /// The instanced twin of the static program: the same stages with <c>OVERCORE_INSTANCED</c> defined after
    /// <c>#version</c> (the same insertion <see cref="CustomShaderSource.Compose"/> makes for custom shaders), so
    /// the vertex stage reads per-instance attributes instead of the model uniform. Built from the files rather
    /// than copies of them, so the two programs cannot drift apart in the lighting they share.
    /// </summary>
    internal static OpenGLSceneProgram CreateInstanced(string vertexPath, string fragmentPath)
    {
        string vertex = WithDefineAfterVersion(OpenGLCustomUniforms.ReadStage(vertexPath), "OVERCORE_INSTANCED");
        string fragment = OpenGLCustomUniforms.ReadStage(fragmentPath);
        if (GL.GetInteger(GetPName.MaxTextureImageUnits) > 16)
        {
            fragment = WithDefineAfterVersion(fragment, "OVERCORE_TILED_LIGHTS");
        }
        return new OpenGLSceneProgram(new ShaderProgram(vertex, fragment), vertexPath, fragmentPath);
    }

    /// <summary>
    /// One §4.4 prepass program: a scene vertex stage (static, its instanced twin, or the skinning stage)
    /// over the depth/normal fragment stage, built from the same files as the lit programs so the transforms
    /// cannot drift. Null when the prepass stage is missing or fails to link — GTAO/DOF then degrade to off
    /// for the frame instead of taking the renderer down with them.
    /// </summary>
    internal static ShaderProgram? CreatePrepassProgram(string vertexPath, string fragmentPath, bool instanced)
    {
        try
        {
            string vertex = OpenGLCustomUniforms.ReadStage(vertexPath);
            if (instanced)
            {
                vertex = WithDefineAfterVersion(vertex, "OVERCORE_INSTANCED");
            }

            string fragment = OpenGLCustomUniforms.ReadStage(fragmentPath);
            var program = new ShaderProgram(vertex, fragment);
            if (program.Handle == 0)
            {
                program.Dispose();
                return null;
            }

            return program;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string WithDefineAfterVersion(string source, string define)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);

        int version = normalized.IndexOf("#version", StringComparison.Ordinal);
        if (version < 0)
        {
            throw new InvalidOperationException("A shader stage has to start with #version.");
        }

        int split = normalized.IndexOf('\n', version) + 1;
        if (split <= 0)
        {
            split = normalized.Length;
        }

        return normalized[..split] + $"#define {define}\n" + normalized[split..];
    }

    public int Handle => _shader.Handle;

    /// <summary>A uniform location in <em>this</em> program, which is why it is asked here and not anywhere else.</summary>
    public int Location(string name) => _shader.GetUniformLocation(name);

    public void Use() => _shader.Use();

    /// <summary>Material-constant uploads this program actually performed this frame — distinct materials drawn,
    /// not draws. The render-pipeline increment-2 gate, readable by a GPU test.</summary>
    internal int MaterialConstantUploadsThisFrame => _materialConstants.UploadsThisFrame;

    public void UploadGlobals(Matrix4 view, Matrix4 projection, bool hasEnvironment, float environmentMaxLod, SceneFog? fog = null, SceneStorm? storm = null, float stormTime = 0f)
    {
        // UploadGlobals is each program's once-per-frame door (the frame upload in Render, PrepareVariant for
        // custom-shader variants), so the material cache's frame ends here: from the next draw, each material's
        // constants upload once again, and no later.
        _materialConstants.ResetFrame();
        GL.Uniform1(_material.Texture, 0);
        GL.Uniform1(_material.MetallicRoughnessTexture, 3);
        GL.Uniform1(_material.NormalTexture, 4);
        GL.Uniform1(_material.OcclusionTexture, 5);
        GL.Uniform1(_material.Irradiance, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.IrradianceTextureUnit));
        GL.Uniform1(_material.PrefilteredEnvironment, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.PrefilteredTextureUnit));
        GL.Uniform1(_material.EmissiveTexture, 7);
        // Named even in a frame without shadows: a shadow sampler left on unit 0 beside the diffuse sampler is a
        // draw error, and a variant built in such a frame has never had it set.
        GL.Uniform1(_shadow.Map, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.ShadowMapTextureUnit));
        GL.Uniform1(_material.HasEnvironment, hasEnvironment ? 1 : 0);
        GL.Uniform1(_material.EnvironmentMaxLod, environmentMaxLod);
        GL.Uniform1(_material.BrdfLut, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.BrdfLutTextureUnit));
        GL.Uniform1(_material.GlobalIrradiance, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.GlobalIrradianceTextureUnit));
        GL.Uniform1(_material.GlobalPrefilteredEnvironment, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.GlobalPrefilteredTextureUnit));
        GL.Uniform1(_material.SecondaryIrradiance, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.SecondaryIrradianceTextureUnit));
        GL.Uniform1(_material.SecondaryPrefilteredEnvironment, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.SecondaryPrefilteredTextureUnit));
        // The tiled-light table's sampler, named every frame for the same variant reason as the shadow map's.
        GL.Uniform1(_tiledLightTexture, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.TiledLightTextureUnit));
        GL.UniformMatrix4(_matrices.View, false, ref view);
        GL.UniformMatrix4(_matrices.Projection, false, ref projection);

        var viewPos = view.Inverted().Row3.Xyz;
        GL.Uniform3(_matrices.ViewPosition, viewPos.X, viewPos.Y, viewPos.Z);

        // Fog packs as colour+density and (linear start, linear end, mode, enabled) — the same
        // layout the Veldrid backend uploads into its lighting buffer.
        if (fog is not null)
        {
            GL.Uniform4(_fog.ColorDensity, fog.Color.X, fog.Color.Y, fog.Color.Z, fog.Density);
            GL.Uniform4(_fog.Parameters, fog.StartDistance, fog.EndDistance, (float)fog.Mode, 1f);
        }
        else
        {
            GL.Uniform4(_fog.ColorDensity, 0f, 0f, 0f, 0f);
            GL.Uniform4(_fog.Parameters, 0f, 0f, 0f, 0f);
        }

        // The storm rides beside the fog: eye radius, haze per metre, max haze, and the crackle clock.
        if (storm is { IsActive: true })
        {
            GL.Uniform4(_fog.Storm, storm.EyeRadius, storm.Density, storm.MaxHaze, stormTime);
            GL.Uniform3(_fog.StormColor, storm.Color.X, storm.Color.Y, storm.Color.Z);
            GL.Uniform2(_fog.StormCenter, storm.Center.X, storm.Center.Y);
        }
        else
        {
            GL.Uniform4(_fog.Storm, 0f, 0f, 0f, stormTime);
            GL.Uniform3(_fog.StormColor, 0f, 0f, 0f);
            GL.Uniform2(_fog.StormCenter, 0f, 0f);
        }
    }

    public void UploadLocalShadowData(ShadowFrame frame)
    {
        GL.Uniform1(_localShadowMap, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.LocalShadowTextureUnit));

        // The matrices live in a data texture, not in the fragment stage's default uniform block. The texture
        // itself is bound and uploaded once per frame by the renderer; both programs sample the same one.
        GL.Uniform1(_localShadowMatrices, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.LocalShadowMatrixTextureUnit));

        // Meta: (casting count, one atlas texel in UV — the PCF tap step, rect-texel row start in the data
        // texture, 0). The per-light texel size the normal offset scales by travels in info.w instead,
        // because atlas tiles negotiate their own resolutions.
        float atlasSide = Math.Max(1, frame.LocalAtlasSide);
        GL.Uniform4(_localShadowMeta, Math.Min(frame.LocalLights.Count, LocalShadowAtlas.MaxLights),
            1f / atlasSide, LocalShadowMatrixData.RectTexelOffset, 0f);
        for (int index = 0; index < LocalShadowAtlas.MaxLights; index++)
        {
            Vector4 info = Vector4.Zero;
            Vector4 parameters = Vector4.Zero;
            if (index < frame.LocalLights.Count)
            {
                LocalShadowLight light = frame.LocalLights[index];
                info = new Vector4(light.Type == LightType.Point ? 0f : 1f,
                    light.LightIndex, light.FirstSlot, 1f / Math.Max(1, light.TileTexels));
                parameters = new Vector4(light.Strength, light.Bias, light.NormalBias,
                    light.ShadowType == ShadowType.Soft ? 1f : 0f);
            }
            GL.Uniform4(_localShadowInfo[index], info.X, info.Y, info.Z, info.W);
            GL.Uniform4(_localShadowParameters[index], parameters.X, parameters.Y, parameters.Z, parameters.W);
        }
    }

    public void UploadMaterial(Material material, Matrix4 model)
    {
        // The model is per-draw and always uploads; everything below it is per-material and uploads once per
        // frame per program (MaterialConstantCache — docs/render-pipeline.md §4.2's batching gate: uploads then
        // count distinct materials, never objects). A sorted run of same-material draws pays one upload total.
        GL.UniformMatrix4(_matrices.Model, false, ref model);
        if (!_materialConstants.ShouldUpload(material))
        {
            return;
        }
        GL.Uniform2(_material.Tiling, material.TextureTiling.X, material.TextureTiling.Y);
        GL.Uniform2(_material.TextureOffset, material.TextureOffset.X, material.TextureOffset.Y);
        GL.Uniform1(_material.TextureRotation, material.TextureRotation);
        GL.Uniform1(_material.TextureCoordinate, material.TextureCoordinate);
        GL.Uniform2(_material.MetallicRoughnessTiling, material.MetallicRoughnessTextureTiling.X, material.MetallicRoughnessTextureTiling.Y);
        GL.Uniform2(_material.MetallicRoughnessOffset, material.MetallicRoughnessTextureOffset.X, material.MetallicRoughnessTextureOffset.Y);
        GL.Uniform1(_material.MetallicRoughnessRotation, material.MetallicRoughnessTextureRotation);
        GL.Uniform1(_material.MetallicRoughnessCoordinate, material.MetallicRoughnessTextureCoordinate);
        GL.Uniform2(_material.NormalTiling, material.NormalTextureTiling.X, material.NormalTextureTiling.Y);
        GL.Uniform2(_material.NormalOffset, material.NormalTextureOffset.X, material.NormalTextureOffset.Y);
        GL.Uniform1(_material.NormalRotation, material.NormalTextureRotation);
        GL.Uniform1(_material.NormalCoordinate, material.NormalTextureCoordinate);
        GL.Uniform2(_material.OcclusionTiling, material.OcclusionTextureTiling.X, material.OcclusionTextureTiling.Y);
        GL.Uniform2(_material.OcclusionOffset, material.OcclusionTextureOffset.X, material.OcclusionTextureOffset.Y);
        GL.Uniform1(_material.OcclusionRotation, material.OcclusionTextureRotation);
        GL.Uniform1(_material.OcclusionCoordinate, material.OcclusionTextureCoordinate);
        GL.Uniform2(_material.EmissiveTiling, material.EmissiveTextureTiling.X, material.EmissiveTextureTiling.Y);
        GL.Uniform2(_material.EmissiveOffset, material.EmissiveTextureOffset.X, material.EmissiveTextureOffset.Y);
        GL.Uniform1(_material.EmissiveRotation, material.EmissiveTextureRotation);
        GL.Uniform1(_material.EmissiveCoordinate, material.EmissiveTextureCoordinate);
        GL.Uniform3(_material.Emissive, material.EmissiveColor.X, material.EmissiveColor.Y, material.EmissiveColor.Z);
        GL.Uniform1(_material.EmissiveStrength, material.EmissiveStrength);
        // One value, two passes: the depth pass uploads the same number for the same material, which is what keeps
        // a cutout object's shadow the shape of its holes rather than the shape of its quad.
        GL.Uniform1(_material.AlphaCutoff, material.AlphaCutoff);
        GL.Uniform1(_material.AlphaMode, (int)material.AlphaMode);
        GL.Uniform1(_material.DoubleSided, material.DoubleSided ? 1 : 0);
        GL.Uniform4(_material.BaseColorFactor, material.BaseColorFactor.X, material.BaseColorFactor.Y,
            material.BaseColorFactor.Z, material.BaseColorFactor.W);
        GL.Uniform1(_material.MetallicFactor, material.MetallicFactor);
        GL.Uniform1(_material.RoughnessFactor, material.RoughnessFactor);
        GL.Uniform1(_material.HasMetallicRoughnessMap, material.MetallicRoughnessTexture is null ? 0 : 1);
        GL.Uniform1(_material.HasNormalMap, material.NormalTexture is null ? 0 : 1);
        GL.Uniform1(_material.HasOcclusionMap, material.OcclusionTexture is null ? 0 : 1);
        GL.Uniform1(_material.HasEmissiveMap, material.EmissiveTexture is null ? 0 : 1);
        GL.Uniform1(_material.NormalScale, material.NormalScale);
        GL.Uniform1(_material.OcclusionStrength, material.OcclusionStrength);
    }

    public void UploadLightmap(int mode)
    {
        GL.Uniform1(_material.Lightmap, 1); // texture unit 1 is free in the static material shader
        GL.Uniform1(_material.HasLightmap, mode);
    }

    public void UploadEnvironment(EnvironmentProbeBinding binding)
    {
        ITexture? localTexture = binding.Local ?? binding.Global;
        ITexture? secondaryTexture = binding.Secondary ?? localTexture;
        ITexture? globalTexture = binding.Global ?? localTexture;
        IBakedEnvironmentMap? local = localTexture as IBakedEnvironmentMap;
        IBakedEnvironmentMap? secondary = secondaryTexture as IBakedEnvironmentMap;
        IBakedEnvironmentMap? global = globalTexture as IBakedEnvironmentMap;
        if (local is not null)
        {
            ((OpenTKTexture)local.DiffuseIrradianceMap).Bind(OpenGLSceneRenderer.IrradianceTextureUnit);
            ((OpenTKTexture)local.SpecularPrefilteredMap).Bind(OpenGLSceneRenderer.PrefilteredTextureUnit);
        }
        if (secondary is not null)
        {
            ((OpenTKTexture)secondary.DiffuseIrradianceMap).Bind(OpenGLSceneRenderer.SecondaryIrradianceTextureUnit);
            ((OpenTKTexture)secondary.SpecularPrefilteredMap).Bind(OpenGLSceneRenderer.SecondaryPrefilteredTextureUnit);
        }
        if (global is not null)
        {
            ((OpenTKTexture)global.DiffuseIrradianceMap).Bind(OpenGLSceneRenderer.GlobalIrradianceTextureUnit);
            ((OpenTKTexture)global.SpecularPrefilteredMap).Bind(OpenGLSceneRenderer.GlobalPrefilteredTextureUnit);
        }
        GL.Uniform1(_material.HasEnvironment, local is not null || secondary is not null || global is not null ? 1 : 0);
        GL.Uniform1(_material.EnvironmentMaxLod, local?.SpecularMaxLod ?? 0f);
        GL.Uniform1(_material.SecondaryEnvironmentMaxLod, secondary?.SpecularMaxLod ?? 0f);
        GL.Uniform1(_material.GlobalEnvironmentMaxLod, global?.SpecularMaxLod ?? 0f);
        GL.Uniform1(_material.LocalProbeWeight, binding.Parameters.ProbeWeights.X);
        GL.Uniform1(_material.SecondaryProbeWeight, binding.Parameters.ProbeWeights.Y);
        Vector3 center = new(binding.Parameters.ProbeCenter.X, binding.Parameters.ProbeCenter.Y, binding.Parameters.ProbeCenter.Z);
        Vector3 secondaryCenter = new(binding.Parameters.SecondaryProbeCenter.X,
            binding.Parameters.SecondaryProbeCenter.Y, binding.Parameters.SecondaryProbeCenter.Z);
        System.Numerics.Vector4 min = binding.Parameters.ProbeMin;
        System.Numerics.Vector4 max = binding.Parameters.ProbeMax;
        System.Numerics.Vector4 secondaryMin = binding.Parameters.SecondaryProbeMin;
        System.Numerics.Vector4 secondaryMax = binding.Parameters.SecondaryProbeMax;
        GL.Uniform3(_material.ProbeCenter, center);
        GL.Uniform4(_material.ProbeBoxMin, min.X, min.Y, min.Z, min.W);
        GL.Uniform4(_material.ProbeBoxMax, max.X, max.Y, max.Z, max.W);
        GL.Uniform3(_material.SecondaryProbeCenter, secondaryCenter);
        GL.Uniform4(_material.SecondaryProbeBoxMin, secondaryMin.X, secondaryMin.Y, secondaryMin.Z, secondaryMin.W);
        GL.Uniform4(_material.SecondaryProbeBoxMax, secondaryMax.X, secondaryMax.Y, secondaryMax.Z, secondaryMax.W);
    }

    public void UploadLights(IReadOnlyList<Light> lights, bool encodeBakeFlags = false)
    {
        Light[] activeLights = lights.Where(light => light.Enabled && light.GameObject is { ActiveInHierarchy: true }).ToArray();
        Light? dirLight = activeLights.FirstOrDefault(light => light.Type == LightType.Directional);

        if (dirLight is not null)
        {
            GL.Uniform1(_dirLight.HasLight, 1);
            GL.Uniform1(_dirLight.ContributesToLightmap, dirLight.ContributeToLightmap ? 1 : 0);

            Vector3 dir = dirLight.Transform.Forward.ToOpenTK();

            GL.Uniform3(_dirLight.Direction, -dir); // Direction *to* light
            GL.Uniform3(_dirLight.Color, dirLight.Color.ToOpenTK());
            GL.Uniform1(_dirLight.Intensity, dirLight.Intensity);
            GL.Uniform1(_dirLight.Ambient, dirLight.AmbientStrength);
        }
        else
        {
            GL.Uniform1(_dirLight.HasLight, 0);
            GL.Uniform1(_dirLight.ContributesToLightmap, 0);
        }

        // Point and spot lights no longer travel as uniforms at all: they are assigned to screen tiles on the CPU
        // and read from the tiled-light texture (UploadTiledLights), so neither type has a per-program cap left.
    }

    /// <summary>
    /// Points this program's tile loops at the frame's tiled-light texture contents: the header
    /// <see cref="OpenGLTiledLightTexture.Upload"/> returned (tile columns, tile rows, table texel count). The
    /// texture itself is bound once per frame by the renderer; this only names where its regions start. A zero
    /// header (no surviving lights, or no seventeenth texture unit) leaves both loops empty.
    /// </summary>
    public void UploadTiledLights(System.Numerics.Vector4 header)
    {
        GL.Uniform4(_tiledLightHeader, header.X, header.Y, header.Z, header.W);
    }


    /// <summary>
    /// Uploads one object's probe lighting, or turns it off for that object.
    /// </summary>
    /// <param name="field">
    /// The field interpolated at the object's centre, or null where no probe cloud covers it — the fragment stage
    /// then keeps the flat ambient term, exactly as a scene with no probes draws.
    /// </param>
    /// <remarks>
    /// The nine coefficients are uploaded one element at a time. They are the same nine
    /// <see cref="SphericalHarmonicsL2.Evaluate"/> reconstructs on the CPU, and the shader's
    /// <c>ProbeIrradiance</c> is the mirror of that method, so an object's lit colour can be compared between the
    /// two without a tolerance that hides a band weighting.
    /// </remarks>
    public void UploadProbeLighting(SphericalHarmonicsL2? field)
    {
        if (field is not { } harmonics)
        {
            GL.Uniform1(_probeLighting, 0);
            return;
        }

        GL.Uniform1(_probeLighting, 1);
        for (int coefficient = 0; coefficient < _probeSH.Length; coefficient++)
        {
            System.Numerics.Vector3 value = harmonics[coefficient];
            GL.Uniform3(_probeSH[coefficient], value.X, value.Y, value.Z);
        }
    }

    /// <summary>
    /// Selects the channel this program draws: the lit frame, or one of its inputs
    /// (<see cref="DebugView"/>). Uploaded once per frame per program, because one screen has one view.
    /// </summary>
    public void UploadDebugView(DebugView view) => GL.Uniform1(_debugView, (int)view);

    /// <summary>
    /// Uploads everything the fragment stage needs to sample the depth map, for one frame.
    /// </summary>
    /// <param name="frame">The frame the depth pass just rendered, or <see cref="ShadowFrame.None"/>.</param>
    /// <param name="mapTexture">The depth texture the pass wrote, or zero for none.</param>
    /// <param name="cameraForward">The eye's forward axis, for turning a world position into a view depth.</param>
    /// <param name="receive">Whether the surface being drawn receives shadows at all.</param>
    public void UploadShadows(ShadowFrame frame, int mapTexture, Vector3 cameraForward, bool receive)
    {
        GL.Uniform1(_shadow.Receive, receive && frame.Enabled ? 1 : 0);
        if (!receive || !frame.Enabled || frame.Light is null || frame.Cascades.Count == 0 || mapTexture == 0)
        {
            GL.Uniform1(_shadow.Count, 0);
            GL.ActiveTexture(TextureUnit.Texture0);
            return;
        }

        Overcore.Rendering.Shadows.Shadows settings = frame.Settings;
        Light light = frame.Light;
        int cascades = Math.Min(frame.Cascades.Count, OpenGLSceneRenderer.MaxShadowCascades);

        GL.ActiveTexture(OpenGLSceneRenderer.ShadowMapTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, mapTexture);
        GL.Uniform1(_shadow.Map, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.ShadowMapTextureUnit));
        GL.Uniform1(_shadow.Receive, 1);

        // The array is uploaded whole and in column-major order, which is what glUniformMatrix4fv expects and what
        // a System.Numerics matrix is not: that type is row-vector, so its fields are already in the order a
        // column-major upload wants and each row of sixteen writes one cascade.
        for (int cascade = 0; cascade < cascades; cascade++)
        {
            System.Numerics.Matrix4x4 m = frame.Cascades[cascade].LightViewProjection;
            int o = cascade * 16;

            _shadowMatrixScratch[o + 0] = m.M11;
            _shadowMatrixScratch[o + 1] = m.M12;
            _shadowMatrixScratch[o + 2] = m.M13;
            _shadowMatrixScratch[o + 3] = m.M14;
            _shadowMatrixScratch[o + 4] = m.M21;
            _shadowMatrixScratch[o + 5] = m.M22;
            _shadowMatrixScratch[o + 6] = m.M23;
            _shadowMatrixScratch[o + 7] = m.M24;
            _shadowMatrixScratch[o + 8] = m.M31;
            _shadowMatrixScratch[o + 9] = m.M32;
            _shadowMatrixScratch[o + 10] = m.M33;
            _shadowMatrixScratch[o + 11] = m.M34;
            _shadowMatrixScratch[o + 12] = m.M41;
            _shadowMatrixScratch[o + 13] = m.M42;
            _shadowMatrixScratch[o + 14] = m.M43;
            _shadowMatrixScratch[o + 15] = m.M44;
        }

        GL.UniformMatrix4(_shadow.Matrices, cascades, false, _shadowMatrixScratch);

        // Splits as absolute depths, not fractions: the shader compares against a world-space view depth, and a
        // fraction would have to be multiplied by the distance in the shader with no way to tell if it had been.
        // A cascade beyond the count repeats the last split, so the vec4 is always fully initialised.
        float[] far = settings.FarDepths();
        float last = far.Length > 0 ? far[^1] : settings.Distance;

        GL.Uniform4(
            _shadow.Splits,
            OpenGLSceneRenderer.At(far, 0, last),
            OpenGLSceneRenderer.At(far, 1, last),
            OpenGLSceneRenderer.At(far, 2, last),
            OpenGLSceneRenderer.At(far, 3, last));

        GL.Uniform1(_shadow.Count, cascades);
        GL.Uniform1(_shadow.Distance, cascades > 0 ? far[cascades - 1] : settings.Distance);

        // A *view* depth, so this is the camera's near plane and not CascadeFit.NearPlane — that one is a distance
        // along the light's forward axis, and comparing a camera depth against it would discard fragments for no
        // reason anybody could see. Read from the light rather than from frame.Ranges[0].Near, which was the bug
        // this replaced: the light's setting was declared, serialized, drawn in the inspector, and never uploaded.
        GL.Uniform1(_shadow.NearPlane, light.ShadowNearPlane);

        GL.Uniform1(_shadow.Bias, light.ShadowBias);
        GL.Uniform1(_shadow.NormalBias, light.ShadowNormalBias);
        GL.Uniform1(_shadow.Strength, light.ShadowStrength);

        // Soft: a 3x3 tent, one texel wide. Hard: one fetch. That is the whole difference between the two modes,
        // which is the honest amount of difference a filter this size can claim. The tent's width is a constant
        // rather than a scene setting (§6.2), and it is in *texels*, so a smaller map is both coarser and softer —
        // the penumbra's width in world units follows the texel size, which is the behaviour a reader would expect
        // and the one an earlier comment here described backwards.
        GL.Uniform1(_shadow.Softness, light.Shadows == ShadowType.Soft ? Overcore.Rendering.Shadows.Shadows.PcfTexels : 0f);
        GL.Uniform1(_shadow.BlendBand, light.Shadows == ShadowType.Soft ? Overcore.Rendering.Shadows.Shadows.BlendBand : 0f);

        // Texel size in world units, one per cascade. All four, not just the first: the offset is scaled by the
        // cascade's own texel, and one texel is 0.0125 m in the innermost cascade against 0.177 m in the outermost,
        // so reusing the first value there makes the outer cascades acne-prone by a factor of fourteen.
        GL.Uniform4(
            _shadow.TexelSize,
            OpenGLSceneRenderer.TexelSizeOf(frame, 0),
            OpenGLSceneRenderer.TexelSizeOf(frame, 1),
            OpenGLSceneRenderer.TexelSizeOf(frame, 2),
            OpenGLSceneRenderer.TexelSizeOf(frame, 3));

        GL.Uniform3(_shadow.CameraForward, cameraForward);

        // Back to the material's unit, so the draw that follows binds its diffuse where it expects to.
        GL.ActiveTexture(TextureUnit.Texture0);
    }
    public void Dispose() => _shader.Dispose();
}
