using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.OpenTK;

internal class OpenGLSceneRenderer : IDisposable
{
    private readonly record struct TransparentDraw(float ViewDepth, GameObject GameObject, MeshRenderer Renderer, MeshSubmesh Submesh);

    private const int MaxPointLights = 4;
    private const int MaxSpotLights = 4;

    /// <summary>The cascade array's length in the shader, which GLSL 330 requires to be a literal.</summary>
    private const int MaxShadowCascades = 4;

    /// <summary>The bone palette's unit. Away from 0, which the material's diffuse texture owns.</summary>
    private const TextureUnit BoneTextureUnit = TextureUnit.Texture1;

    /// <summary>
    /// The shadow map's unit. Beside the other two rather than inside <c>Program</c>, because the outer class binds and
    /// unbinds it as well as the program that samples it.
    /// </summary>
    private const TextureUnit ShadowMapTextureUnit = TextureUnit.Texture2;
    private const TextureUnit IrradianceTextureUnit = TextureUnit.Texture8;
    private const TextureUnit PrefilteredTextureUnit = TextureUnit.Texture9;
    private const TextureUnit BrdfLutTextureUnit = TextureUnit.Texture10;

    /// <summary>
    /// The local shadow matrix data's unit. Texture 6 was the first one no receiver sampler used: material maps own
    /// 0, 3, 4, 5 and 7, the environment maps own 8 through 15, and the bone palette and shadow maps own 1 and 2.
    /// </summary>
    private const TextureUnit LocalShadowMatrixTextureUnit = TextureUnit.Texture6;

    private const TextureUnit LocalShadowTextureUnit = TextureUnit.Texture11;
    private const TextureUnit GlobalIrradianceTextureUnit = TextureUnit.Texture12;
    private const TextureUnit GlobalPrefilteredTextureUnit = TextureUnit.Texture13;
    private const TextureUnit SecondaryIrradianceTextureUnit = TextureUnit.Texture14;
    private const TextureUnit SecondaryPrefilteredTextureUnit = TextureUnit.Texture15;
    private readonly int _brdfLutHandle;
    private readonly OpenGLLocalShadowMatrixTexture _localShadowMatrixTexture;
    private readonly float[] _localShadowMatrixData = new float[LocalShadowMatrixData.FloatCount];
    private List<GameObject> _frameObjects = [];
    private ViewCuller _culler = ViewCuller.Everything;
    private ITexture? _globalEnvironment;

    /// <summary>
    /// One shader program and the uniform locations that belong to it. Locations are indices into a <em>specific</em>
    /// program, so the static and skinning programs each need their own set: sharing one cache would upload the view
    /// matrix to whatever the other program happens to keep at that index.
    /// </summary>
    private sealed class Program : IDisposable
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

        private struct PointLightUniforms
        {
            public int Position;
            public int Color;
            public int Intensity;
            public int Range;
        }

        private struct SpotLightUniforms
        {
            public int Position;
            public int Direction;
            public int Color;
            public int Intensity;
            public int Range;
            public int InnerCut;
            public int OuterCut;
        }

        private readonly ShaderProgram _shader;
        private readonly MatrixUniforms _matrices;
        private readonly MaterialUniforms _material;
        private readonly DirLightUniforms _dirLight;
        private readonly int _numPointLights;
        private readonly PointLightUniforms[] _pointLights = new PointLightUniforms[MaxPointLights];
        private readonly int _numSpotLights;
        private readonly SpotLightUniforms[] _spotLights = new SpotLightUniforms[MaxSpotLights];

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

        private readonly ShadowUniforms _shadow;
        private readonly int _localShadowMap;
        private readonly int _localShadowMatrices;
        private readonly int _localShadowMeta;
        private readonly int[] _localShadowInfo = new int[4];
        private readonly int[] _localShadowParameters = new int[4];

        /// <summary>One cascade's four matrices, uploaded as one array. Shared, because it is per frame.</summary>
        private readonly float[] _shadowMatrixScratch = new float[MaxShadowCascades * 16];

        public Program(string vertexPath, string fragmentPath, string description)
        {
            _shader = ShaderProgram.FromFiles(vertexPath, fragmentPath)
                     ?? throw new InvalidOperationException(
                         ShaderProgram.DescribeLoadFailure($"Failed to load {description} shaders."));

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

            _numPointLights = Location("uNumPointLights");
            for (int i = 0; i < MaxPointLights; i++)
            {
                string baseName = $"uPointLights[{i}]";

                _pointLights[i] = new PointLightUniforms
                {
                    Position = Location($"{baseName}.position"),
                    Color = Location($"{baseName}.color"),
                    Intensity = Location($"{baseName}.intensity"),
                    Range = Location($"{baseName}.range")
                };
            }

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
            for (int i = 0; i < 4; i++)
            {
                _localShadowInfo[i] = Location($"uLocalShadowInfo[{i}]");
                _localShadowParameters[i] = Location($"uLocalShadowParameters[{i}]");
            }

            _numSpotLights = Location("uNumSpotLights");
            for (int i = 0; i < MaxSpotLights; i++)
            {
                string baseName = $"uSpotLights[{i}]";

                _spotLights[i] = new SpotLightUniforms
                {
                    Position = Location($"{baseName}.position"),
                    Direction = Location($"{baseName}.direction"),
                    Color = Location($"{baseName}.color"),
                    Intensity = Location($"{baseName}.intensity"),
                    Range = Location($"{baseName}.range"),
                    InnerCut = Location($"{baseName}.innerCutOff"),
                    OuterCut = Location($"{baseName}.outerCutOff")
                };
            }
        }

        /// <summary>A uniform location in <em>this</em> program, which is why it is asked here and not anywhere else.</summary>
        public int Location(string name) => _shader.GetUniformLocation(name);

        public void Use() => _shader.Use();

        public void UploadGlobals(Matrix4 view, Matrix4 projection, bool hasEnvironment, float environmentMaxLod)
        {
            GL.Uniform1(_material.Texture, 0);
            GL.Uniform1(_material.MetallicRoughnessTexture, 3);
            GL.Uniform1(_material.NormalTexture, 4);
            GL.Uniform1(_material.OcclusionTexture, 5);
            GL.Uniform1(_material.Irradiance, (int)IrradianceTextureUnit);
            GL.Uniform1(_material.PrefilteredEnvironment, (int)PrefilteredTextureUnit);
            GL.Uniform1(_material.EmissiveTexture, 7);
            GL.Uniform1(_material.HasEnvironment, hasEnvironment ? 1 : 0);
            GL.Uniform1(_material.EnvironmentMaxLod, environmentMaxLod);
            GL.Uniform1(_material.BrdfLut, (int)BrdfLutTextureUnit);
            GL.Uniform1(_material.GlobalIrradiance, (int)GlobalIrradianceTextureUnit);
            GL.Uniform1(_material.GlobalPrefilteredEnvironment, (int)GlobalPrefilteredTextureUnit);
            GL.Uniform1(_material.SecondaryIrradiance, (int)SecondaryIrradianceTextureUnit);
            GL.Uniform1(_material.SecondaryPrefilteredEnvironment, (int)SecondaryPrefilteredTextureUnit);
            GL.UniformMatrix4(_matrices.View, false, ref view);
            GL.UniformMatrix4(_matrices.Projection, false, ref projection);

            var viewPos = view.Inverted().Row3.Xyz;
            GL.Uniform3(_matrices.ViewPosition, viewPos.X, viewPos.Y, viewPos.Z);
        }

        public void UploadLocalShadowData(ShadowFrame frame)
        {
            GL.Uniform1(_localShadowMap, (int)LocalShadowTextureUnit);

            // The matrices live in a data texture, not in the fragment stage's default uniform block. The texture
            // itself is bound and uploaded once per frame by the renderer; both programs sample the same one.
            GL.Uniform1(_localShadowMatrices, (int)LocalShadowMatrixTextureUnit);

            float resolution = Math.Max(1, frame.LocalResolution);
            GL.Uniform4(_localShadowMeta, Math.Min(frame.LocalLights.Count, 4), 1f / resolution, resolution, 0f);
            for (int index = 0; index < 4; index++)
            {
                Vector4 info = Vector4.Zero;
                Vector4 parameters = Vector4.Zero;
                if (index < frame.LocalLights.Count)
                {
                    LocalShadowLight light = frame.LocalLights[index];
                    info = new Vector4(light.Type == LightType.Point ? 0f : 1f,
                        light.LightIndex, light.FirstLayer, light.FaceCount);
                    parameters = new Vector4(light.Strength, light.Bias, light.NormalBias,
                        light.ShadowType == ShadowType.Soft ? 1f : 0f);
                }
                GL.Uniform4(_localShadowInfo[index], info.X, info.Y, info.Z, info.W);
                GL.Uniform4(_localShadowParameters[index], parameters.X, parameters.Y, parameters.Z, parameters.W);
            }
        }

        public void UploadMaterial(Material material, Matrix4 model)
        {
            GL.UniformMatrix4(_matrices.Model, false, ref model);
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
                ((OpenTKTexture)local.DiffuseIrradianceMap).Bind(IrradianceTextureUnit);
                ((OpenTKTexture)local.SpecularPrefilteredMap).Bind(PrefilteredTextureUnit);
            }
            if (secondary is not null)
            {
                ((OpenTKTexture)secondary.DiffuseIrradianceMap).Bind(SecondaryIrradianceTextureUnit);
                ((OpenTKTexture)secondary.SpecularPrefilteredMap).Bind(SecondaryPrefilteredTextureUnit);
            }
            if (global is not null)
            {
                ((OpenTKTexture)global.DiffuseIrradianceMap).Bind(GlobalIrradianceTextureUnit);
                ((OpenTKTexture)global.SpecularPrefilteredMap).Bind(GlobalPrefilteredTextureUnit);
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

            List<Light> points = activeLights.Where(light => light.Type == LightType.Point).Take(MaxPointLights).ToList();
            GL.Uniform1(_numPointLights, points.Count);

            for (int i = 0; i < points.Count; i++)
            {
                Light light = points[i];
                PointLightUniforms u = _pointLights[i];

                GL.Uniform3(u.Position, light.Transform.WorldPosition.ToOpenTK());
                GL.Uniform3(u.Color, light.Color.ToOpenTK());
                GL.Uniform1(u.Intensity, encodeBakeFlags && light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
                GL.Uniform1(u.Range, light.Range);
            }

            List<Light> spots = activeLights.Where(light => light.Type == LightType.Spot).Take(MaxSpotLights).ToList();
            GL.Uniform1(_numSpotLights, spots.Count);

            for (int i = 0; i < spots.Count; i++)
            {
                Light light = spots[i];
                SpotLightUniforms u = _spotLights[i];
                Transform transform = light.GameObject.Transform;

                GL.Uniform3(u.Position, transform.WorldPosition.ToOpenTK());
                GL.Uniform3(u.Direction, transform.Forward.ToOpenTK());
                GL.Uniform3(u.Color, light.Color.ToOpenTK());
                GL.Uniform1(u.Intensity, encodeBakeFlags && light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
                GL.Uniform1(u.Range, light.Range);
                GL.Uniform1(u.InnerCut, MathF.Cos(light.InnerConeAngle * (MathF.PI / 180.0f)));
                GL.Uniform1(u.OuterCut, MathF.Cos(light.OuterConeAngle * (MathF.PI / 180.0f)));
            }
        }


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
            int cascades = Math.Min(frame.Cascades.Count, MaxShadowCascades);

            GL.ActiveTexture(ShadowMapTextureUnit);
            GL.BindTexture(TextureTarget.Texture2DArray, mapTexture);
            GL.Uniform1(_shadow.Map, (int)ShadowMapTextureUnit);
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
                At(far, 0, last),
                At(far, 1, last),
                At(far, 2, last),
                At(far, 3, last));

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
                TexelSizeOf(frame, 0),
                TexelSizeOf(frame, 1),
                TexelSizeOf(frame, 2),
                TexelSizeOf(frame, 3));

            GL.Uniform3(_shadow.CameraForward, cameraForward);

            // Back to the material's unit, so the draw that follows binds its diffuse where it expects to.
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        public void Dispose() => _shader.Dispose();
    }

    private readonly Program _static;
    private readonly Program _skinned;
    private readonly int _boneTextureLocation;

    public OpenGLSceneRenderer()
    {
        _static = new Program("Shaders/scene.vert", "Shaders/scene.frag", "scene");

        // The skinning program: the same lighting, with the bone palette applied in the vertex stage. A second program
        // rather than a branch, because the branch would cost every static vertex a texture fetch it never uses.
        _skinned = new Program("Shaders/skin.vert", "Shaders/skin.frag", "skinning");
        _boneTextureLocation = _skinned.Location("uBoneTexture");
        _brdfLutHandle = CreateBrdfLut();
        _localShadowMatrixTexture = new OpenGLLocalShadowMatrixTexture(LocalShadowMatrixTextureUnit);
    }

    private static int CreateBrdfLut()
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        byte[] data = MemoryMarshal.AsBytes(BrdfIntegrationLut.Data.Span).ToArray();
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rg16f,
            BrdfIntegrationLut.Size, BrdfIntegrationLut.Size, 0, PixelFormat.Rg, PixelType.HalfFloat, data);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return handle;
    }

    /// <summary>One split, or <paramref name="fallback"/> when the list is shorter than the shader's vec4.</summary>
    private static float At(float[] splits, int index, float fallback) =>
        index < splits.Length ? splits[index] : fallback;

    /// <summary>
    /// One cascade's world units per texel, or the last cascade's when the shader's vec4 is longer than the frame —
    /// so an unused slot carries a sane number rather than zero, which would silently disable the normal offset.
    /// </summary>
    private static float TexelSizeOf(ShadowFrame frame, int cascade)
    {
        int count = frame.Cascades.Count;

        if (count == 0)
        {
            return 0f;
        }

        return frame.Cascades[Math.Min(cascade, count - 1)].TexelSize;
    }

    /// <summary>
    /// Draws the scene's lit geometry, sampling the shadow map the depth pass has already rendered.
    /// </summary>
    /// <param name="gameObjects">The scene's objects.</param>
    /// <param name="lights">The scene's lights.</param>
    /// <param name="view">The eye's view matrix.</param>
    /// <param name="projection">The eye's projection matrix.</param>
    /// <param name="shadows">The frame the depth pass drew, or <see cref="ShadowFrame.None"/>.</param>
    /// <param name="shadowTexture">The depth texture, or zero when the pass was skipped.</param>
    public void Render(
        IEnumerable<GameObject> gameObjects,
        IEnumerable<Light> lights,
        Matrix4 view,
        Matrix4 projection,
        ShadowFrame shadows,
        int shadowTexture = 0,
        int localShadowTexture = 0,
        IResourceManager? resourceManager = null,
        ViewCuller? culler = null)
    {
        // Materialised once: each pass walks the list, and the scene's objects are a live collection a script may
        // have added to this frame.
        List<GameObject> objects = [.. gameObjects];
        _frameObjects = objects;
        _culler = culler ?? ViewCuller.Everything;
        List<Light> lit = [.. lights];

        // The eye's forward axis, read off the view matrix rather than from the camera: -Z in view space, so the
        // third row of the rotation part, negated. Row 2 of the matrix's world-inverse is the same axis, and taking it
        // from the view here keeps one source for it.
        Vector3 cameraForward = -Vector3.Normalize(new Vector3(
            view.M13,
            view.M23,
            view.M33));
        OpenTKTexture? environment = objects
            .Where(gameObject => gameObject.ActiveInHierarchy)
            .SelectMany(gameObject => gameObject.GetComponents<Skybox>())
            .Where(skybox => skybox.Enabled)
            .Select(skybox => skybox.CubeMapTexture)
            .OfType<OpenTKTexture>()
            .FirstOrDefault();
        _globalEnvironment = environment;
        if (environment is not null)
        {
            ((OpenTKTexture)environment.DiffuseIrradianceMap).Bind(IrradianceTextureUnit);
            ((OpenTKTexture)environment.SpecularPrefilteredMap).Bind(PrefilteredTextureUnit);
        }
        GL.ActiveTexture(BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _brdfLutHandle);
        GL.ActiveTexture(LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, localShadowTexture);

        // One data texture for both programs, filled once per frame. Packing is done on the CPU because the receiver
        // needs all 24 slots every frame, including the identity-filled ones the frame does not use.
        LocalShadowMatrixData.Pack(shadows, _localShadowMatrixData);
        _localShadowMatrixTexture.Bind();
        _localShadowMatrixTexture.Upload(_localShadowMatrixData);

        // One program per pass. A program's uniforms belong to it, so each is given the frame's matrices and lights
        // itself; the alternative is uploading the view matrix into whatever the other program keeps at that index.
        _static.Use();
        _static.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f);
        _static.UploadLights(lit, encodeBakeFlags: true);
        _static.UploadLocalShadowData(shadows);

        DrawObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);

        _skinned.Use();
        _skinned.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f);
        _skinned.UploadLights(lit);
        _skinned.UploadLocalShadowData(shadows);

        // The palette lives on its own unit, so it is named once for the program rather than per draw.
        GL.Uniform1(_boneTextureLocation, (int)BoneTextureUnit);

        DrawSkinnedObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);
        DrawTransparentObjects(objects, view, shadows, shadowTexture, cameraForward, resourceManager);

        // Nothing is left bound to the receiver's unit, so the next frame's first draw cannot sample a stale map.
        GL.ActiveTexture(ShadowMapTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(IrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(PrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(LocalShadowMatrixTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(GlobalIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(GlobalPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(SecondaryIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(SecondaryPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private void DrawObjects(List<GameObject> objects, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        foreach (GameObject go in objects)
        {
            // A skinned mesh is drawn by the other pass, through the program that reads its bones. A ShadowsOnly
            // caster is drawn by the depth pass alone, which is the entire meaning of that mode. A morph-only mesh
            // has a SkinnedMesh but no skeleton, and draws here with its blend shapes applied.
            if (!ShadowCasters.IsVisible(go)
                || go.GetComponent<SkinnedMesh>()?.Skeleton is not null
                || go.GetComponent<MeshRenderer>() is not { } renderer
                || renderer.Mesh is null
                || !renderer.Enabled
                || !go.ActiveInHierarchy
                || go.GetComponent<Skybox>() is not null
                || !_culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
            {
                continue;
            }

            DrawSingleObject(go, renderer, shadows, shadowTexture, cameraForward, resourceManager);
        }
    }

    /// <summary>
    /// Draws the objects a <see cref="SkinnedMesh"/> marks, through the skinning program. The palette is uploaded only
    /// when the pose moved, so a character standing still costs one draw call and no texture traffic.
    /// </summary>
    private void DrawSkinnedObjects(
        List<GameObject> objects,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        foreach (GameObject go in objects)
        {
            if (!ShadowCasters.IsVisible(go)
                || go.GetComponent<SkinnedMesh>() is not { } skinned
                || skinned.Skeleton is not { } skeleton
                || go.GetComponent<MeshRenderer>() is not { } renderer
                || renderer.Mesh is null
                || !renderer.Enabled
                || !go.ActiveInHierarchy
                || go.GetComponent<Skybox>() is not null
                || !_culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
            {
                continue;
            }

            OpenGLSkinnedMeshData data = GetOrCreateSkinnedData(renderer, skeleton);

            // Blend shapes morph the buffer on the CPU; the palette's shader stage moves what it became.
            data.UpdateBlendShapes(skinned);

            // The skeleton resolves its joint matrices against the renderer's world, which is what puts the palette
            // in the renderer's parent space and lets the vertex take the ordinary model path afterwards.
            data.UpdatePalette(skeleton, go.Transform.GetModelMatrix());
            data.BoneTexture.Bind();

            DrawBound(_skinned, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

            CheckGLError($"Draw skinned '{go.Name}'");
        }
    }

    /// <summary>Alpha-blended submeshes draw back-to-front in camera-space depth with depth writes disabled.</summary>
    private void DrawTransparentObjects(
        List<GameObject> objects,
        Matrix4 view,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        global::OpenTK.Mathematics.Vector3 cameraPosition = view.Inverted().Row3.Xyz;
        System.Numerics.Vector3 forward = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(
            cameraForward.X, cameraForward.Y, cameraForward.Z));
        List<TransparentDraw> transparent = [];

        foreach (GameObject gameObject in objects)
        {
            MeshRenderer? renderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || renderer?.Mesh is null || !renderer.Enabled ||
                !ShadowCasters.IsVisible(gameObject) || gameObject.GetComponent<Skybox>() is not null)
                continue;

            System.Numerics.Matrix4x4 model = gameObject.Transform.GetModelMatrix();
            if (!_culler.IsVisible(gameObject, renderer.Mesh.AABB, model))
                continue;

            foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
            {
                if (renderer.GetMaterial(submesh.MaterialIndex).AlphaMode != MaterialAlphaMode.Blend)
                    continue;

                if (!IsSubmeshVisible(gameObject, renderer.Mesh, submesh, model))
                    continue;

                System.Numerics.Vector3 localCenter = renderer.Mesh.GetSubmeshBoundsCenter(submesh);
                System.Numerics.Vector3 worldCenter = System.Numerics.Vector3.Transform(localCenter, model);
                System.Numerics.Vector3 cameraToCenter = worldCenter - new System.Numerics.Vector3(
                    cameraPosition.X, cameraPosition.Y, cameraPosition.Z);
                transparent.Add(new TransparentDraw(System.Numerics.Vector3.Dot(cameraToCenter, forward),
                    gameObject, renderer, submesh));
            }
        }

        if (transparent.Count == 0)
            return;

        GL.Enable(EnableCap.Blend);
        GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha,
            BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
        GL.DepthMask(false);

        foreach (TransparentDraw item in transparent.OrderByDescending(item => item.ViewDepth))
        {
            GameObject gameObject = item.GameObject;
            MeshRenderer renderer = item.Renderer;
            SkinnedMesh? morphSource = gameObject.GetComponent<SkinnedMesh>();
            if (morphSource?.Skeleton is { } skeleton)
            {
                Program program = _skinned;
                program.Use();
                OpenGLSkinnedMeshData skinnedData = GetOrCreateSkinnedData(renderer, skeleton);
                skinnedData.UpdateBlendShapes(morphSource);
                skinnedData.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix());
                skinnedData.BoneTexture.Bind();
                DrawBound(program, gameObject, renderer, skinnedData.VaoHandle,
                    shadows, shadowTexture, cameraForward, resourceManager, transparentPass: true, submeshOnly: item.Submesh);
            }
            else
            {
                Program program = _static;
                program.Use();
                OpenGLMeshRendererData data = GetOrCreateBackendData(renderer);
                data.UpdateBlendShapes(morphSource);
                DrawBound(program, gameObject, renderer, data.VaoHandle,
                    shadows, shadowTexture, cameraForward, resourceManager, transparentPass: true, submeshOnly: item.Submesh);
            }
        }

        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>
    /// Whether one submesh reaches into the view. Delegates to <see cref="ViewCuller.IsSubmeshVisible"/> with the
    /// submesh's cached local sphere, so the test costs one transform once the mesh has been measured.
    /// </summary>
    private bool IsSubmeshVisible(GameObject gameObject, Mesh mesh, MeshSubmesh submesh,
        System.Numerics.Matrix4x4 worldMatrix)
    {
        SubmeshBounds bounds = mesh.GetSubmeshBounds(submesh);

        return _culler.IsSubmeshVisible(gameObject, bounds.Center, bounds.Radius, worldMatrix);
    }

    private void DrawSingleObject(
        GameObject go,
        MeshRenderer renderer,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        OpenGLMeshRendererData data = GetOrCreateBackendData(renderer);
        data.UpdateBlendShapes(go.GetComponent<SkinnedMesh>());

        DrawBound(_static, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

        CheckGLError($"Draw '{go.Name}'");
    }

    /// <summary>Uploads each submesh material and draws its index range in the appropriate alpha pass.</summary>
    private void DrawBound(
        Program program,
        GameObject go,
        MeshRenderer renderer,
        int vaoHandle,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager,
        bool transparentPass = false,
        MeshSubmesh? submeshOnly = null)
    {
        GL.BindVertexArray(vaoHandle);
        System.Numerics.Matrix4x4 model = go.Transform.GetModelMatrix();
        foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
        {
            if (submeshOnly is { } requested && submesh != requested)
                continue;

            // The object passed the whole-mesh test already; this drops a section that is entirely outside, so a
            // merged mesh draws only the ranges the eye can reach. A per-submesh rejection is a saving, never a
            // correctness requirement, which is why it can use the looser sphere bound.
            if (!IsSubmeshVisible(go, renderer.Mesh, submesh, model))
                continue;

            Material material = renderer.GetMaterial(submesh.MaterialIndex);
            bool isTransparent = material.AlphaMode == MaterialAlphaMode.Blend;
            if (transparentPass != isTransparent)
                continue;

            if (material.DoubleSided)
                GL.Disable(EnableCap.CullFace);
            else
            {
                GL.Enable(EnableCap.CullFace);
                GL.CullFace(CullFaceMode.Back);
            }

            ResolveMaterialTextures(material, resourceManager);
            BindMaterialTexture(material.Texture, TextureUnit.Texture0);
            BindMaterialTexture(material.MetallicRoughnessTexture, TextureUnit.Texture3);
            BindMaterialTexture(material.NormalTexture, TextureUnit.Texture4);
            BindMaterialTexture(material.OcclusionTexture, TextureUnit.Texture5);
            BindMaterialTexture(material.EmissiveTexture, TextureUnit.Texture7);
            if (ReferenceEquals(program, _static))
            {
                bool hasLightmap = !string.IsNullOrWhiteSpace(renderer.LightmapTextureName) && resourceManager is not null;
                ITexture? lightmap = hasLightmap
                    ? resourceManager!.GetTexture(renderer.LightmapTextureName, TextureColorSpace.Linear)
                    : null;
                BindMaterialTexture(lightmap, TextureUnit.Texture1);
                program.UploadLightmap(!hasLightmap ? 0 : renderer.LightmapRealtime ? 2 : 1);
            }
            GL.ActiveTexture(TextureUnit.Texture0);

            program.UploadMaterial(material, ToOpenTKMatrix(model));
            System.Numerics.Vector3 localCenter = renderer.Mesh.GetSubmeshBoundsCenter(submesh);
            System.Numerics.Vector3 worldCenter = System.Numerics.Vector3.Transform(localCenter, go.Transform.GetModelMatrix());
            program.UploadEnvironment(ReflectionProbe.Resolve(_frameObjects, worldCenter, _globalEnvironment, resourceManager));
            program.UploadShadows(shadows, shadowTexture, cameraForward, renderer.ReceiveShadows);

            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
        }
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);
        GL.BindVertexArray(0);
    }

    private static void ResolveMaterialTextures(Material material, IResourceManager? resourceManager)
    {
        if (resourceManager is null)
            return;

        if (material.TextureData is { Length: > 0 } baseColorData)
        {
            if (material.Texture is null)
                material.Texture = resourceManager.GetTexture(baseColorData, TextureColorSpace.Srgb);
        }
        else if (!string.IsNullOrWhiteSpace(material.TextureName))
        {
            material.Texture = resourceManager.GetTexture(material.TextureName);
        }

        if (material.MetallicRoughnessTextureData is { Length: > 0 } metallicRoughnessData)
        {
            if (material.MetallicRoughnessTexture is null)
                material.MetallicRoughnessTexture = resourceManager.GetTexture(metallicRoughnessData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.MetallicRoughnessTextureName))
            material.MetallicRoughnessTexture = resourceManager.GetTexture(material.MetallicRoughnessTextureName, TextureColorSpace.Linear);

        if (material.NormalTextureData is { Length: > 0 } normalData)
        {
            if (material.NormalTexture is null)
                material.NormalTexture = resourceManager.GetTexture(normalData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.NormalTextureName))
            material.NormalTexture = resourceManager.GetTexture(material.NormalTextureName, TextureColorSpace.Linear);

        if (material.OcclusionTextureData is { Length: > 0 } occlusionData)
        {
            if (material.OcclusionTexture is null)
                material.OcclusionTexture = resourceManager.GetTexture(occlusionData, TextureColorSpace.Linear);
        }
        else if (!string.IsNullOrWhiteSpace(material.OcclusionTextureName))
            material.OcclusionTexture = resourceManager.GetTexture(material.OcclusionTextureName, TextureColorSpace.Linear);

        if (material.EmissiveTextureData is { Length: > 0 } emissiveData)
        {
            if (material.EmissiveTexture is null)
                material.EmissiveTexture = resourceManager.GetTexture(emissiveData, TextureColorSpace.Srgb);
        }
        else if (!string.IsNullOrWhiteSpace(material.EmissiveTextureName))
            material.EmissiveTexture = resourceManager.GetTexture(material.EmissiveTextureName, TextureColorSpace.Srgb);
    }

    private static void BindMaterialTexture(ITexture? texture, TextureUnit unit)
    {
        if (texture is OpenTKTexture glTexture)
            glTexture.Bind(unit);
        else
        {
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.Texture2D, 0);
        }
    }

    internal OpenGLSkinnedMeshData GetOrCreateSkinnedData(MeshRenderer renderer, Skeleton skeleton)
    {
        // Keyed off the renderer, like the static data: a clone drops it in OnInstantiated and builds its own.
        if (renderer.SkinnedBackendData is OpenGLSkinnedMeshData existing && existing.BoneCapacity == skeleton.BoneCount)
        {
            return existing;
        }

        (renderer.SkinnedBackendData as IDisposable)?.Dispose();

        OpenGLSkinnedMeshData created = new(renderer.Mesh, skeleton.BoneCount, BoneTextureUnit);
        renderer.SkinnedBackendData = created;

        return created;
    }

    internal OpenGLMeshRendererData GetOrCreateBackendData(MeshRenderer mr)
    {
        if (mr.BackendData is OpenGLMeshRendererData d)
        {
            return d;
        }

        var nd = new OpenGLMeshRendererData(mr.Mesh);
        mr.BackendData = nd;
        return nd;
    }

    private static Matrix4 ToOpenTKMatrix(System.Numerics.Matrix4x4 m)
    {
        return new Matrix4(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44
        );
    }

    [Conditional("DEBUG")]
    private static void CheckGLError(string context)
    {
        var error = GL.GetError();
        while (error != ErrorCode.NoError)
        {
            Console.WriteLine($"[OpenGL Error] After {context}: {error}");
            error = GL.GetError();
        }
    }

    public void Dispose()
    {
        _static.Dispose();
        _skinned.Dispose();
        _localShadowMatrixTexture.Dispose();
        GL.DeleteTexture(_brdfLutHandle);
    }
}

file static class MathExtensions
{
    public static Vector3 ToOpenTK(this System.Numerics.Vector3 v)
    {
        return new(v.X, v.Y, v.Z);
    }

    public static Quaternion ToOpenTK(this System.Numerics.Quaternion q)
    {
        return new(q.X, q.Y, q.Z, q.W);
    }
}