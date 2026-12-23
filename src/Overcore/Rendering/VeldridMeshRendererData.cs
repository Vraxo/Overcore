using Overcore.Animation;
using Overcore.Components;
using Overcore.Rendering;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;

namespace Overcore.Core;

/// <summary>GPU buffers shared by every material section of one mesh on the Veldrid backend.</summary>
public sealed class VeldridMeshRendererData : IDisposable
{
    private readonly Dictionary<int, MaterialSlot> _materialSlots = [];
    private readonly Components.Mesh _mesh;
    private readonly Vertex[] _sourceVertices;
    private readonly Vertex[] _drawnVertices;
    private int _lastMorphVersion = int.MinValue;
    private bool _bufferHoldsDrawn;

    // The joint palette: BonePalette's packing on a texture the skinning shaders fetch, uploaded only when a
    // joint actually moved — the same guard OpenGLSkinnedMeshData has.
    private Veldrid.Texture? _boneTexture;
    private TextureView? _boneView;
    private ResourceSet? _boneSet;
    private Sampler? _boneSampler;
    private float[] _palette = [];
    private Matrix4x4[] _lastUploadedPalette = [];
    private int _paletteBones;

    public readonly DeviceBuffer VertexBuffer;
    public readonly DeviceBuffer IndexBuffer;
    public readonly uint IndexCount;

    public VeldridMeshRendererData(GraphicsDevice gd, Mesh mesh)
    {
        _mesh = mesh;
        _sourceVertices = mesh.Vertices;
        _drawnVertices = mesh.Vertices.ToArray();
        ResourceFactory factory = gd.ResourceFactory;
        VertexBuffer = factory.CreateBuffer(new BufferDescription((uint)(Vertex.SizeInBytes * mesh.Vertices.Length), BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        gd.UpdateBuffer(VertexBuffer, 0, _sourceVertices);
        IndexBuffer = factory.CreateBuffer(new BufferDescription((uint)(sizeof(uint) * mesh.Indices.Length), BufferUsage.IndexBuffer));
        gd.UpdateBuffer(IndexBuffer, 0, mesh.Indices);
        IndexCount = (uint)mesh.Indices.Length;
    }

    /// <summary>
    /// The one CPU deformation left: blend shapes. A morph target moves the modelled vertex on the CPU; the
    /// bones then move what it became on the GPU, so the buffer carries the morphed bind pose and the skinning
    /// shader does the rest. The upload is guarded by <see cref="SkinnedMesh.BlendShapeVersion"/> — a frame with
    /// unchanged weights does not touch the buffer.
    /// </summary>
    public void UpdateBlendShapes(CommandList commandList, SkinnedMesh? skinnedMesh)
    {
        bool hasMorphs = _mesh.MorphTargets.Count > 0 && skinnedMesh is { BlendShapeCount: > 0 };
        int morphVersion = skinnedMesh?.BlendShapeVersion ?? int.MinValue;

        if (!hasMorphs)
        {
            if (_bufferHoldsDrawn)
            {
                commandList.UpdateBuffer(VertexBuffer, 0, _sourceVertices);
                _bufferHoldsDrawn = false;
                _lastMorphVersion = int.MinValue;
            }

            return;
        }

        if (_bufferHoldsDrawn && morphVersion == _lastMorphVersion)
            return;

        for (int i = 0; i < _sourceVertices.Length; i++)
        {
            Vertex source = _sourceVertices[i];
            source.Position = BlendShapes.MorphPosition(source.Position, _mesh.MorphTargets, skinnedMesh!.BlendShapeWeights, i);
            _drawnVertices[i] = source;
        }

        commandList.UpdateBuffer(VertexBuffer, 0, _drawnVertices);
        _lastMorphVersion = morphVersion;
        _bufferHoldsDrawn = true;
    }

    /// <summary>
    /// Rebuilds the joint palette and uploads it when the pose moved, mirroring OpenGLSkinnedMeshData's guard —
    /// the same matrices as last frame are not re-uploaded. The matrices cancel the renderer's world matrix, so
    /// the skinning shader applies the model transform afterwards; <paramref name="rendererWorld"/> must be the
    /// same matrix the draw multiplies in.
    /// </summary>
    /// <returns>True when a palette was uploaded.</returns>
    public bool UpdatePalette(Skeleton skeleton, Matrix4x4 rendererWorld, GraphicsDevice gd)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        int boneCount = skeleton.BoneCount;

        if (_boneTexture is null || boneCount != _paletteBones)
        {
            _paletteBones = boneCount;
            _palette = new float[BonePalette.TexelCount(boneCount) * BonePalette.ComponentsPerTexel];
            _lastUploadedPalette = [];
            BonePalette.PackIdentity(boneCount, _palette);
            EnsureBoneTexture(gd, BonePalette.TextureWidth(boneCount));
            UploadPalette(gd);
            return true;
        }

        Matrix4x4[] jointMatrices = new Matrix4x4[boneCount];
        skeleton.FillJointMatrices(rendererWorld, jointMatrices);

        if (_lastUploadedPalette.Length == jointMatrices.Length &&
            jointMatrices.AsSpan().SequenceEqual(_lastUploadedPalette))
            return false;

        BonePalette.Pack(jointMatrices, _palette);
        UploadPalette(gd);
        _lastUploadedPalette = jointMatrices;
        return true;
    }

    /// <summary>The resource set binding the palette texture, for the skinned pipelines' last slot.</summary>
    public ResourceSet GetBoneSet(ResourceFactory factory, ResourceLayout boneLayout)
    {
        if (_boneSet is null)
        {
            _boneSampler ??= factory.CreateSampler(new SamplerDescription
            {
                AddressModeU = SamplerAddressMode.Clamp,
                AddressModeV = SamplerAddressMode.Clamp,
                AddressModeW = SamplerAddressMode.Clamp,
                Filter = SamplerFilter.MinPoint_MagPoint_MipPoint
            });

            if (_boneTexture is null)
                throw new InvalidOperationException("The joint palette has not been uploaded yet.");

            _boneSet = factory.CreateResourceSet(new ResourceSetDescription(boneLayout, _boneTexture, _boneSampler));
        }

        return _boneSet;
    }

    private void EnsureBoneTexture(GraphicsDevice gd, int width)
    {
        if (_boneTexture is not null && _boneTexture.Width == (uint)width)
            return;

        _boneSet?.Dispose();
        _boneSet = null;
        _boneView?.Dispose();
        _boneTexture?.Dispose();
        _boneTexture = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, 1, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Sampled));
        _boneView = gd.ResourceFactory.CreateTextureView(_boneTexture);
    }

    private void UploadPalette(GraphicsDevice gd)
    {
        gd.UpdateTexture(_boneTexture!, MemoryMarshal.AsBytes(_palette.AsSpan()).ToArray(),
            0, 0, 0, _boneTexture!.Width, 1, 1, 0, 0);
    }


    public MaterialSlot GetMaterialSlot(
        GraphicsDevice gd,
        CommandList commandList,
        int slotIndex,
        Material material,
        ResourceLayout textureLayout,
        ResourceLayout materialLayout,
        Sampler sampler,
        IResourceManager resources,
        bool receiveShadows = true,
        EnvironmentProbeParameters environment = default,
        string lightmapTextureName = "",
        bool lightmapRealtime = false)
    {
        if (!_materialSlots.TryGetValue(slotIndex, out MaterialSlot? slot))
        {
            slot = new MaterialSlot(gd.ResourceFactory, materialLayout);
            _materialSlots.Add(slotIndex, slot);
        }

        slot.Update(gd, commandList, material, textureLayout, sampler, resources, receiveShadows, environment, lightmapTextureName, lightmapRealtime);
        return slot;
    }

    public void Dispose()
    {
        VertexBuffer.Dispose();
        IndexBuffer.Dispose();
        _boneSet?.Dispose();
        _boneSampler?.Dispose();
        _boneView?.Dispose();
        _boneTexture?.Dispose();
        foreach (MaterialSlot slot in _materialSlots.Values)
            slot.Dispose();
        _materialSlots.Clear();
    }

    public sealed class MaterialSlot : IDisposable
    {
        private readonly DeviceBuffer _propertiesBuffer;
        private readonly ResourceSet _propertiesSet;
        private readonly MaterialPropertiesCache _propertiesCache = new();
        private ResourceSet? _textureSet;
        private object[]? _textureHandles;

        internal MaterialSlot(ResourceFactory factory, ResourceLayout materialLayout)
        {
            _propertiesBuffer = factory.CreateBuffer(new BufferDescription(24 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
            _propertiesSet = factory.CreateResourceSet(new ResourceSetDescription(materialLayout, _propertiesBuffer));
        }

        public ResourceSet TextureSet => _textureSet ?? throw new InvalidOperationException("Material textures have not been uploaded.");
        public ResourceSet PropertiesSet => _propertiesSet;

        internal void Update(GraphicsDevice gd, CommandList commandList, Material material, ResourceLayout textureLayout, Sampler sampler, IResourceManager resources, bool receiveShadows, EnvironmentProbeParameters environment, string lightmapTextureName, bool lightmapRealtime)
        {
            bool hasMetallicRoughness = HasTexture(material.MetallicRoughnessTextureData, material.MetallicRoughnessTextureName, material.MetallicRoughnessTexture);
            bool hasNormal = HasTexture(material.NormalTextureData, material.NormalTextureName, material.NormalTexture);
            bool hasOcclusion = HasTexture(material.OcclusionTextureData, material.OcclusionTextureName, material.OcclusionTexture);
            bool hasEmissive = HasTexture(material.EmissiveTextureData, material.EmissiveTextureName, material.EmissiveTexture);
            bool hasLightmap = !string.IsNullOrWhiteSpace(lightmapTextureName);
            ITexture[] maps =
            [
                ResolveTexture(material.TextureData, material.TextureName, material.Texture, TextureColorSpace.Srgb, resources),
                ResolveTexture(material.MetallicRoughnessTextureData, material.MetallicRoughnessTextureName, material.MetallicRoughnessTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.NormalTextureData, material.NormalTextureName, material.NormalTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.OcclusionTextureData, material.OcclusionTextureName, material.OcclusionTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.EmissiveTextureData, material.EmissiveTextureName, material.EmissiveTexture, TextureColorSpace.Srgb, resources),
                ResolveTexture(null, lightmapTextureName, null, TextureColorSpace.Linear, resources)
            ];
            object[] handles = maps.Select(map => map.GetBackendHandle()).ToArray();
            if (_textureSet is null || _textureHandles is null || !_textureHandles.SequenceEqual(handles))
            {
                _textureSet?.Dispose();
                var bound = new List<BindableResource>(12);
                foreach (ITexture map in maps)
                {
                    if (map.GetBackendHandle() is not Texture texture)
                        throw new InvalidOperationException("The Veldrid renderer received a texture from a different graphics backend.");
                    bound.Add(texture.VeldridTextureView);
                    bound.Add(sampler);
                }
                _textureSet = gd.ResourceFactory.CreateResourceSet(new ResourceSetDescription(textureLayout, bound.ToArray()));
                _textureHandles = handles;
            }

            Vector4[] properties = BuildProperties(material, hasMetallicRoughness, hasNormal, hasOcclusion, hasEmissive, receiveShadows, environment, hasLightmap, lightmapRealtime);

            // The once-per-frame half of material batching (docs/render-pipeline.md §4.2): a slot whose built
            // properties are unchanged since its last upload re-uploads nothing. The buffer already holds them —
            // skip the transfer, don't rebuild the set.
            if (_propertiesCache.ShouldUpload(properties))
            {
                commandList.UpdateBuffer(_propertiesBuffer, 0, properties);
            }
        }

        private static bool HasTexture(byte[]? data, string name, ITexture? texture) =>
            data is { Length: > 0 } || !string.IsNullOrWhiteSpace(name) || texture?.GetBackendHandle() is Texture;

        private static ITexture ResolveTexture(
            byte[]? embeddedData,
            string name,
            ITexture? existing,
            TextureColorSpace colorSpace,
            IResourceManager resources)
        {
            if (embeddedData is { Length: > 0 })
                return resources.GetTexture(embeddedData, colorSpace);
            if (!string.IsNullOrWhiteSpace(name))
                return resources.GetTexture(name, colorSpace);
            if (existing?.GetBackendHandle() is Texture)
                return existing;
            return resources.GetTexture("White", colorSpace);
        }

        private static Vector4[] BuildProperties(Material material, bool hasMetallicRoughness, bool hasNormal, bool hasOcclusion, bool hasEmissive, bool receiveShadows, EnvironmentProbeParameters environment, bool hasLightmap, bool lightmapRealtime)
        {
            Vector4[] data = new Vector4[24];
            data[0] = material.BaseColorFactor;
            data[1] = new Vector4(material.MetallicFactor, material.RoughnessFactor, material.NormalScale, material.OcclusionStrength);
            data[2] = new Vector4(material.EmissiveColor, material.EmissiveStrength);
            data[3] = PackUvTransform(material.TextureTiling, material.TextureOffset);
            data[4] = new Vector4(material.TextureRotation, material.TextureCoordinate, material.AlphaCutoff, (float)material.AlphaMode);
            data[5] = PackUvTransform(material.MetallicRoughnessTextureTiling, material.MetallicRoughnessTextureOffset);
            data[6] = new Vector4(material.MetallicRoughnessTextureRotation, material.MetallicRoughnessTextureCoordinate,
                hasMetallicRoughness ? 1f : 0f,
                material.DoubleSided ? 1f : 0f);
            data[7] = PackUvTransform(material.NormalTextureTiling, material.NormalTextureOffset);
            data[8] = new Vector4(material.NormalTextureRotation, material.NormalTextureCoordinate,
                hasNormal ? 1f : 0f, 0f);
            data[9] = PackUvTransform(material.OcclusionTextureTiling, material.OcclusionTextureOffset);
            data[10] = new Vector4(material.OcclusionTextureRotation, material.OcclusionTextureCoordinate,
                hasOcclusion ? 1f : 0f, 0f);
            data[11] = PackUvTransform(material.EmissiveTextureTiling, material.EmissiveTextureOffset);
            data[12] = new Vector4(material.EmissiveTextureRotation, material.EmissiveTextureCoordinate,
                hasEmissive ? 1f : 0f, 0f);
            data[13] = new Vector4(material.AlphaMode == MaterialAlphaMode.Blend ? 1f : 0f, receiveShadows ? 1f : 0f, 0f, 0f);
            data[14] = environment.EnvironmentSettings;
            data[15] = environment.ProbeCenter;
            data[16] = environment.ProbeMin;
            data[17] = environment.ProbeMax;
            data[18] = environment.SecondaryProbeCenter;
            data[19] = environment.SecondaryProbeMin;
            data[20] = environment.SecondaryProbeMax;
            data[21] = environment.ProbeWeights;
            data[22] = environment.SecondaryProbeLod;
            data[23] = new Vector4(hasLightmap ? 1f : 0f, hasLightmap && lightmapRealtime ? 1f : 0f, 0f, 0f);
            return data;
        }

        private static Vector4 PackUvTransform(Vector2 tiling, Vector2 offset) =>
            new(tiling.X, tiling.Y, offset.X, offset.Y);

        public void Dispose()
        {
            _textureSet?.Dispose();
            _propertiesSet.Dispose();
            _propertiesBuffer.Dispose();
        }
    }
}

/// <summary>
/// Remembers the last property block uploaded into one material slot, so an unchanged rebuild uploads nothing
/// (docs/render-pipeline.md §4.2's batching gate, Veldrid side). The comparison is over the built values, not the
/// material reference, because this buffer mixes per-material constants with per-draw state (probe environment,
/// receive-shadows, lightmap mode): identical blocks skip the transfer whatever produced them, and any change —
/// a mutated material, a different probe resolution — uploads again. Deliberately no frame reset: a uniform
/// buffer, like a GL uniform, keeps its contents until overwritten, so "unchanged since last upload" is the
/// whole correctness condition, across frames as within one.
/// </summary>
internal sealed class MaterialPropertiesCache
{
    private Vector4[]? _lastUploaded;

    /// <summary>Transfers actually performed — the count a batching test reads.</summary>
    public int UploadCount { get; private set; }

    /// <summary>True when <paramref name="properties"/> differ from the last block this cache approved.</summary>
    public bool ShouldUpload(Vector4[] properties)
    {
        ArgumentNullException.ThrowIfNull(properties);

        if (_lastUploaded is not null && _lastUploaded.AsSpan().SequenceEqual(properties))
        {
            return false;
        }

        // BuildProperties allocates a fresh array per call and nothing mutates it afterwards, so keeping the
        // reference is keeping the values.
        _lastUploaded = properties;
        UploadCount++;
        return true;
    }
}
