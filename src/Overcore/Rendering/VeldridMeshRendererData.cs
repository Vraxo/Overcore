using Overcore.Animation;
using Overcore.Components;
using Overcore.Rendering;
using System.Numerics;
using Veldrid;

namespace Overcore.Core;

/// <summary>GPU buffers shared by every material section of one mesh on the Veldrid backend.</summary>
public sealed class VeldridMeshRendererData : IDisposable
{
    private readonly Dictionary<int, MaterialSlot> _materialSlots = [];
    private readonly Components.Mesh _mesh;
    private readonly Vertex[] _sourceVertices;
    private readonly Vertex[] _skinnedVertices;
    private Matrix4x4[] _skinMatrices = [];
    private Matrix4x4[] _lastSkinMatrices = [];
    private int _lastMorphVersion = -1;
    private bool _wasSkinned;
    public readonly DeviceBuffer VertexBuffer;
    public readonly DeviceBuffer IndexBuffer;
    public readonly uint IndexCount;

    public VeldridMeshRendererData(GraphicsDevice gd, Mesh mesh)
    {
        _mesh = mesh;
        _sourceVertices = mesh.Vertices;
        _skinnedVertices = mesh.Vertices.ToArray();
        ResourceFactory factory = gd.ResourceFactory;
        VertexBuffer = factory.CreateBuffer(new BufferDescription((uint)(Vertex.SizeInBytes * mesh.Vertices.Length), BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        gd.UpdateBuffer(VertexBuffer, 0, _sourceVertices);
        IndexBuffer = factory.CreateBuffer(new BufferDescription((uint)(sizeof(uint) * mesh.Indices.Length), BufferUsage.IndexBuffer));
        gd.UpdateBuffer(IndexBuffer, 0, mesh.Indices);
        IndexCount = (uint)mesh.Indices.Length;
    }

    /// <summary>
    /// Deforms vertices on the CPU so skinned renderers also animate on the Veldrid backend. Morph targets are
    /// applied first — a blend shape moves the modelled vertex — and the bones move what it became.
    /// </summary>
    public void UpdateSkinning(CommandList commandList, SkinnedMesh? skinnedMesh, Matrix4x4 rendererWorld)
    {
        Skeleton? skeleton = skinnedMesh?.Skeleton;
        bool hasSkeleton = skeleton is not null && skeleton.BoneCount > 0;
        bool hasMorphs = _mesh.MorphTargets.Count > 0 && skinnedMesh is { BlendShapeCount: > 0 };
        int morphVersion = skinnedMesh?.BlendShapeVersion ?? -1;

        if (!hasSkeleton && !hasMorphs)
        {
            if (_wasSkinned)
            {
                commandList.UpdateBuffer(VertexBuffer, 0, _sourceVertices);
                _wasSkinned = false;
                _lastSkinMatrices = [];
                _lastMorphVersion = -1;
            }
            return;
        }

        if (hasSkeleton && skeleton is not null)
        {
            if (_skinMatrices.Length != skeleton.BoneCount)
            {
                _skinMatrices = new Matrix4x4[skeleton.BoneCount];
                _lastSkinMatrices = new Matrix4x4[skeleton.BoneCount];
                _wasSkinned = false;
            }
            skeleton.FillJointMatrices(rendererWorld, _skinMatrices);
        }

        if (_wasSkinned
            && (!hasSkeleton || _skinMatrices.AsSpan().SequenceEqual(_lastSkinMatrices))
            && morphVersion == _lastMorphVersion)
            return;

        for (int i = 0; i < _sourceVertices.Length; i++)
        {
            Vertex source = _sourceVertices[i];

            if (hasMorphs && skinnedMesh is not null)
            {
                source.Position = BlendShapes.MorphPosition(
                    source.Position, _mesh.MorphTargets, skinnedMesh.BlendShapeWeights, i);
            }

            if (!hasSkeleton)
            {
                _skinnedVertices[i] = source;
                continue;
            }

            float totalWeight = 0f;
            for (int influence = 0; influence < Vertex.MaxBoneInfluences; influence++)
            {
                int bone = (int)Component(source.BoneIndices, influence);
                float weight = Component(source.BoneWeights, influence);
                if (weight > 0f && bone >= 0 && bone < _skinMatrices.Length)
                    totalWeight += weight;
            }
            if (totalWeight <= 1e-8f)
            {
                _skinnedVertices[i] = source;
                continue;
            }

            Vector3 position = Vector3.Zero;
            Vector3 normal = Vector3.Zero;
            for (int influence = 0; influence < Vertex.MaxBoneInfluences; influence++)
            {
                float weight = Component(source.BoneWeights, influence);
                int bone = (int)Component(source.BoneIndices, influence);
                if (weight <= 0f || bone < 0 || bone >= _skinMatrices.Length)
                    continue;

                Matrix4x4 joint = _skinMatrices[bone];
                position += Vector3.Transform(source.Position, joint) * weight;
                normal += Vector3.TransformNormal(source.Normal, joint) * weight;
            }

            position /= totalWeight;
            normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : source.Normal;
            source.Position = position;
            source.Normal = normal;
            _skinnedVertices[i] = source;
        }

        commandList.UpdateBuffer(VertexBuffer, 0, _skinnedVertices);
        if (hasSkeleton)
            Array.Copy(_skinMatrices, _lastSkinMatrices, _skinMatrices.Length);
        _lastMorphVersion = morphVersion;
        _wasSkinned = true;

        static float Component(Vector4 vector, int index) => index switch
        {
            0 => vector.X,
            1 => vector.Y,
            2 => vector.Z,
            _ => vector.W
        };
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
        EnvironmentProbeParameters environment = default)
    {
        if (!_materialSlots.TryGetValue(slotIndex, out MaterialSlot? slot))
        {
            slot = new MaterialSlot(gd.ResourceFactory, materialLayout);
            _materialSlots.Add(slotIndex, slot);
        }

        slot.Update(gd, commandList, material, textureLayout, sampler, resources, receiveShadows, environment);
        return slot;
    }

    public void Dispose()
    {
        VertexBuffer.Dispose();
        IndexBuffer.Dispose();
        foreach (MaterialSlot slot in _materialSlots.Values)
            slot.Dispose();
        _materialSlots.Clear();
    }

    public sealed class MaterialSlot : IDisposable
    {
        private readonly DeviceBuffer _propertiesBuffer;
        private readonly ResourceSet _propertiesSet;
        private ResourceSet? _textureSet;
        private object[]? _textureHandles;

        internal MaterialSlot(ResourceFactory factory, ResourceLayout materialLayout)
        {
            _propertiesBuffer = factory.CreateBuffer(new BufferDescription(23 * 16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
            _propertiesSet = factory.CreateResourceSet(new ResourceSetDescription(materialLayout, _propertiesBuffer));
        }

        public ResourceSet TextureSet => _textureSet ?? throw new InvalidOperationException("Material textures have not been uploaded.");
        public ResourceSet PropertiesSet => _propertiesSet;

        internal void Update(GraphicsDevice gd, CommandList commandList, Material material, ResourceLayout textureLayout, Sampler sampler, IResourceManager resources, bool receiveShadows, EnvironmentProbeParameters environment)
        {
            bool hasMetallicRoughness = HasTexture(material.MetallicRoughnessTextureData, material.MetallicRoughnessTextureName, material.MetallicRoughnessTexture);
            bool hasNormal = HasTexture(material.NormalTextureData, material.NormalTextureName, material.NormalTexture);
            bool hasOcclusion = HasTexture(material.OcclusionTextureData, material.OcclusionTextureName, material.OcclusionTexture);
            bool hasEmissive = HasTexture(material.EmissiveTextureData, material.EmissiveTextureName, material.EmissiveTexture);
            ITexture[] maps =
            [
                ResolveTexture(material.TextureData, material.TextureName, material.Texture, TextureColorSpace.Srgb, resources),
                ResolveTexture(material.MetallicRoughnessTextureData, material.MetallicRoughnessTextureName, material.MetallicRoughnessTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.NormalTextureData, material.NormalTextureName, material.NormalTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.OcclusionTextureData, material.OcclusionTextureName, material.OcclusionTexture, TextureColorSpace.Linear, resources),
                ResolveTexture(material.EmissiveTextureData, material.EmissiveTextureName, material.EmissiveTexture, TextureColorSpace.Srgb, resources)
            ];
            object[] handles = maps.Select(map => map.GetBackendHandle()).ToArray();
            if (_textureSet is null || _textureHandles is null || !_textureHandles.SequenceEqual(handles))
            {
                _textureSet?.Dispose();
                var bound = new List<BindableResource>(10);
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

            commandList.UpdateBuffer(_propertiesBuffer, 0, BuildProperties(material, hasMetallicRoughness, hasNormal, hasOcclusion, hasEmissive, receiveShadows, environment));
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

        private static Vector4[] BuildProperties(Material material, bool hasMetallicRoughness, bool hasNormal, bool hasOcclusion, bool hasEmissive, bool receiveShadows, EnvironmentProbeParameters environment)
        {
            Vector4[] data = new Vector4[23];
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
