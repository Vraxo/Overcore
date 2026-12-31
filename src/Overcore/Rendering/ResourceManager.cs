using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Rendering;
using StbImageSharp;
using System.Runtime.InteropServices;
using Veldrid;

namespace Overcore.Core;

public class ResourceManager : IResourceManager
{
    private readonly Dictionary<string, Mesh> _meshes = [];
    private readonly Dictionary<string, ITexture> _textures = [];
    private readonly Dictionary<string, ITexture> _linearTextures = [];
    private readonly Dictionary<string, ITexture> _embeddedTextures = [];
    private readonly Dictionary<string, Skybox> _skyboxes = [];
    private readonly Dictionary<string, AudioClip> _audioClips = [];
    private readonly GraphicsDevice _graphicsDevice;

    public ResourceManager(GraphicsDevice gd)
    {
        _graphicsDevice = gd;
    }

    public void LoadInitialAssets()
    {
        _meshes.Add("Cube", Mesh.CreateCube());
        _meshes.Add("Plane", Mesh.CreatePlane(20f));
        _meshes.Add("Sphere", Mesh.CreateSphere());
        _meshes.Add("Torus", Mesh.CreateTorus());
        _meshes.Add("Cylinder", Mesh.CreateCylinder());
        _meshes.Add("Capsule", Mesh.CreateCapsule());
        _meshes.Add("Cone", Mesh.CreateCone());
        _meshes.Add("Quad", Mesh.CreateQuad());
        _textures.Add("White", CreateWhiteTexture("White"));
    }

    /// <summary>
    /// A mesh by the name a scene uses: a built-in (<c>"Cube"</c>), or a model's mesh by its qualified key
    /// (<c>"Assets/Models/Hero.gltf#Head"</c>) or a bare name an import owns.
    /// </summary>
    /// <remarks>
    /// A model is imported once through <see cref="ModelAssets"/>, which keeps the whole file — hierarchy, skeletons
    /// and clips — and not just the meshes. This method is the mesh half of that import, so a scene saved before the
    /// importer existed still loads by the same keys it wrote.
    /// </remarks>
    public Mesh? GetMesh(string name)
    {
        if (_meshes.TryGetValue(name, out Mesh? mesh))
        {
            return mesh;
        }

        Mesh? imported = ModelAssets.FindMesh(name);

        if (imported is not null)
        {
            _meshes[name] = imported;
        }

        return imported;
    }

    public ITexture GetTexture(string name) => GetTexture(name, TextureColorSpace.Srgb);

    public ITexture GetTexture(string name, TextureColorSpace colorSpace)
    {
        if (string.Equals(name, "White", StringComparison.OrdinalIgnoreCase) && _textures.TryGetValue("White", out ITexture? white))
            return white;

        Dictionary<string, ITexture> cache = colorSpace == TextureColorSpace.Linear ? _linearTextures : _textures;
        if (cache.TryGetValue(name, out ITexture? texture))
            return texture;

        Texture? loadedTexture = TextureLoader.LoadTextureFromFile(_graphicsDevice, name, colorSpace);
        if (loadedTexture is not null)
        {
            cache.Add(name, loadedTexture);
            return loadedTexture;
        }

        Logger.Warning($"[ResourceManager] Texture '{name}' not found. Using default.");
        return _textures["White"];
    }

    public ITexture GetTexture(ReadOnlyMemory<byte> encodedImage, TextureColorSpace colorSpace)
    {
        string key = $"{colorSpace}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encodedImage.Span))}";
        if (_embeddedTextures.TryGetValue(key, out ITexture? texture))
            return texture;

        Texture? loadedTexture = TextureLoader.LoadTextureFromMemory(_graphicsDevice, encodedImage, colorSpace);
        if (loadedTexture is null)
            return _textures["White"];

        _embeddedTextures.Add(key, loadedTexture);
        return loadedTexture;
    }

    public Skybox? GetSkybox(string name)
    {
        if (_skyboxes.TryGetValue(name, out var skybox))
        {
            return skybox;
        }

        ImageResult[]? images = SkyboxLoader.LoadSkyboxImages(name);
        if (images is null)
        {
            return null;
        }

        Texture cubemapTexture = CreateCubemapTexture(images);
        var newSkybox = new Skybox(cubemapTexture, name);

        _skyboxes.Add(name, newSkybox);
        return newSkybox;
    }

    public Skybox? GetSkybox(ImageResult[] faces, string name)
    {
        ArgumentNullException.ThrowIfNull(faces);
        if (_skyboxes.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (faces.Length != 6)
        {
            return null;
        }

        var newSkybox = new Skybox(CreateCubemapTexture(faces), name);
        _skyboxes.Add(name, newSkybox);
        return newSkybox;
    }

    private Texture CreateCubemapTexture(ImageResult[] images)
    {
        ImageResult firstImage = images[0];
        ResourceFactory factory = _graphicsDevice.ResourceFactory;

        uint mipLevels = (uint)Math.Floor(Math.Log(Math.Max(firstImage.Width, firstImage.Height), 2)) + 1;
        TextureDescription textureDescription = TextureDescription.Texture2D(
            (uint)firstImage.Width, (uint)firstImage.Height, mipLevels, (uint)images.Length,
            PixelFormat.R8_G8_B8_A8_UNorm_SRgb, TextureUsage.Cubemap | TextureUsage.Sampled | TextureUsage.GenerateMipmaps);

        Veldrid.Texture cubemap = factory.CreateTexture(textureDescription);

        for (uint i = 0; i < images.Length; i++)
        {
            _graphicsDevice.UpdateTexture(cubemap, images[i].Data, 0, 0, 0, (uint)images[i].Width, (uint)images[i].Height, 1, 0, i);
        }

        CommandList mipCommands = factory.CreateCommandList();
        mipCommands.Begin();
        mipCommands.GenerateMipmaps(cubemap);
        mipCommands.End();
        _graphicsDevice.SubmitCommands(mipCommands);
        _graphicsDevice.WaitForIdle();
        mipCommands.Dispose();

        EnvironmentMapBakeResult baked = EnvironmentMapBaker.Bake(images);
        Texture irradiance = UploadBakedCube(baked.IrradianceFaces, baked.IrradianceSize, 1);
        Texture prefiltered = UploadBakedCube(baked.SpecularMips, baked.SpecularSize);
        TextureView textureView = factory.CreateTextureView(new TextureViewDescription(cubemap));
        return new Texture(cubemap, textureView, irradiance, prefiltered);
    }

    private Texture UploadBakedCube(Half[][] faces, int size, uint mipLevels = 1)
    {
        Veldrid.Texture texture = _graphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)size, (uint)size, mipLevels, 6, PixelFormat.R16_G16_B16_A16_Float,
            TextureUsage.Cubemap | TextureUsage.Sampled));
        for (uint face = 0; face < 6; face++)
        {
            byte[] bytes = MemoryMarshal.AsBytes(faces[face].AsSpan()).ToArray();
            _graphicsDevice.UpdateTexture(texture, bytes, 0, 0, 0, (uint)size, (uint)size, 1, 0, face);
        }
        TextureView view = _graphicsDevice.ResourceFactory.CreateTextureView(new TextureViewDescription(texture));
        return new Texture(texture, view);
    }

    private Texture UploadBakedCube(IReadOnlyList<Half[][]> mips, int baseSize)
    {
        Veldrid.Texture texture = _graphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)baseSize, (uint)baseSize, (uint)mips.Count, 6, PixelFormat.R16_G16_B16_A16_Float,
            TextureUsage.Cubemap | TextureUsage.Sampled));
        for (uint level = 0; level < mips.Count; level++)
        {
            int size = Math.Max(1, baseSize >> (int)level);
            for (uint face = 0; face < 6; face++)
            {
                byte[] bytes = MemoryMarshal.AsBytes(mips[(int)level][(int)face].AsSpan()).ToArray();
                _graphicsDevice.UpdateTexture(texture, bytes, 0, 0, 0, (uint)size, (uint)size, 1, level, face);
            }
        }
        TextureView view = _graphicsDevice.ResourceFactory.CreateTextureView(new TextureViewDescription(texture));
        return new Texture(texture, view);
    }

    public AudioClip? GetAudioClip(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (_audioClips.TryGetValue(name, out AudioClip? cached))
        {
            return cached;
        }

        AudioClip? clip = AudioLoader.LoadFromFile(name);
        if (clip is not null)
        {
            _audioClips[name] = clip;
            return clip;
        }

        return null;
    }

    private Texture CreateWhiteTexture(string name)
    {
        ResourceFactory factory = _graphicsDevice.ResourceFactory;
        Veldrid.Texture veldridTexture = factory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));

        byte[] pixelData = { 255, 255, 255, 255 };
        _graphicsDevice.UpdateTexture(veldridTexture, pixelData, 0, 0, 0, 1, 1, 1, 0, 0);

        TextureView textureView = factory.CreateTextureView(veldridTexture);
        return new Texture(veldridTexture, textureView);
    }

    public void Dispose()
    {
        foreach (var texture in _textures.Values)
        {
            texture.Dispose();
        }

        foreach (var texture in _linearTextures.Values)
        {
            texture.Dispose();
        }

        foreach (var texture in _embeddedTextures.Values)
        {
            texture.Dispose();
        }

        foreach (var skybox in _skyboxes.Values)
        {
            skybox.Dispose();
        }

        foreach (var clip in _audioClips.Values)
        {
            clip.Dispose();
        }
        _audioClips.Clear();
    }
}