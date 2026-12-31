using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using OpenTK.Graphics.OpenGL4;
using StbImageSharp;

namespace Overcore.Rendering.OpenTK;

public class OpenTKResourceManager : ResourceManagerBase
{
    private readonly Dictionary<string, ITexture> _textures = [];
    private readonly Dictionary<string, ITexture> _linearTextures = [];
    private readonly Dictionary<string, ITexture> _embeddedTextures = [];
    private readonly Dictionary<string, Skybox> _skyboxes = [];
    private readonly Dictionary<string, AudioClip> _audioClips = [];

    public override void LoadInitialAssets()
    {
        Logger.Info("[OpenTKResourceManager] Initial assets loaded.");
        _meshes.Add("Cube", Mesh.CreateCube());
        _meshes.Add("Plane", Mesh.CreatePlane(20f));
        _meshes.Add("Sphere", Mesh.CreateSphere());
        _meshes.Add("Torus", Mesh.CreateTorus());
        _meshes.Add("Cylinder", Mesh.CreateCylinder());
        _meshes.Add("Capsule", Mesh.CreateCapsule());
        _meshes.Add("Cone", Mesh.CreateCone());
        _meshes.Add("Quad", Mesh.CreateQuad());
        _textures.Add("White", CreateWhiteTexture());
    }

    private static ITexture CreateWhiteTexture()
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        byte[] pixel = { 255, 255, 255, 255 };
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        SetTextureParameters(TextureTarget.Texture2D);
        return new OpenTKTexture(handle);
    }

    public override ITexture GetTexture(string name) => GetTexture(name, TextureColorSpace.Srgb);

    public override ITexture GetTexture(string name, TextureColorSpace colorSpace)
    {
        Dictionary<string, ITexture> cache = colorSpace == TextureColorSpace.Linear ? _linearTextures : _textures;
        if (cache.TryGetValue(name, out var texture))
        {
            return texture;
        }

        var imageData = ImageLoader.LoadFromFile(name);
        if (imageData is null)
        {
            return _textures["White"];
        }

        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        PixelInternalFormat internalFormat = colorSpace == TextureColorSpace.Srgb
            ? PixelInternalFormat.Srgb8Alpha8
            : PixelInternalFormat.Rgba8;
        GL.TexImage2D(TextureTarget.Texture2D, 0, internalFormat,
            imageData.Value.Width, imageData.Value.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, imageData.Value.Data);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        SetTextureParameters(TextureTarget.Texture2D);

        var newTexture = new OpenTKTexture(handle, width: imageData.Value.Width, height: imageData.Value.Height);
        cache.Add(name, newTexture);
        return newTexture;
    }

    public override ITexture GetTexture(ReadOnlyMemory<byte> encodedImage, TextureColorSpace colorSpace)
    {
        string key = $"{colorSpace}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encodedImage.Span))}";
        if (_embeddedTextures.TryGetValue(key, out ITexture? cached))
            return cached;

        ImageData? imageData = ImageLoader.LoadFromMemory(encodedImage);
        if (imageData is null)
            return _textures["White"];

        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        PixelInternalFormat internalFormat = colorSpace == TextureColorSpace.Srgb
            ? PixelInternalFormat.Srgb8Alpha8
            : PixelInternalFormat.Rgba8;
        GL.TexImage2D(TextureTarget.Texture2D, 0, internalFormat,
            imageData.Value.Width, imageData.Value.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, imageData.Value.Data);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        SetTextureParameters(TextureTarget.Texture2D);

        ITexture texture = new OpenTKTexture(handle, width: imageData.Value.Width, height: imageData.Value.Height);
        _embeddedTextures.Add(key, texture);
        return texture;
    }

    private static void SetTextureParameters(TextureTarget target)
    {
        if (target == TextureTarget.Texture2D)
        {
            GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
            GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
            GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
            GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        }
        else if (target == TextureTarget.TextureCubeMap)
        {
            GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(target, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        }
    }

    public override Skybox? GetSkybox(string name)
    {
        if (_skyboxes.TryGetValue(name, out var skybox))
        {
            return skybox;
        }

        // Use the unified loader logic
        var faceImages = SkyboxLoader.LoadSkyboxImages(name);
        if (faceImages is null)
        {
            Logger.Error($"[OpenTKResourceManager] Failed to create skybox '{name}' due to loading errors (see above).");
            return null;
        }

        return UploadSkybox(faceImages, name);
    }

    public override Skybox? GetSkybox(ImageResult[] faces, string name)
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

        return UploadSkybox(faces, name);
    }

    private Skybox UploadSkybox(ImageResult[] faceImages, string name)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, handle);

        for (int i = 0; i < faceImages.Length; i++)
        {
            var image = faceImages[i];
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + i, 0, PixelInternalFormat.Srgb8Alpha8,
                image.Width, image.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, image.Data);
        }

        SetTextureParameters(TextureTarget.TextureCubeMap);
        // Keep the source map's conventional mip chain for background sampling. Reflections use the separately baked
        // GGX-prefiltered map attached below.
        GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter,
            (int)TextureMinFilter.LinearMipmapLinear);

        EnvironmentMapBakeResult baked = EnvironmentMapBaker.Bake(faceImages);
        OpenTKTexture irradiance = EnvironmentMapUploader.Upload(baked.IrradianceFaces, baked.IrradianceSize, mipmapped: false);
        OpenTKTexture prefiltered = EnvironmentMapUploader.Upload(baked.SpecularMips, baked.SpecularSize);
        float maxMipLevel = MathF.Floor(MathF.Log2(Math.Max(faceImages[0].Width, faceImages[0].Height)));
        var newTexture = new OpenTKTexture(handle, TextureTarget.TextureCubeMap, maxMipLevel, irradiance, prefiltered);
        var newSkybox = new Skybox(newTexture, name);
        _skyboxes.Add(name, newSkybox);
        return newSkybox;
    }

    public override AudioClip? GetAudioClip(string name)
    {
        if (_audioClips.TryGetValue(name, out var clip))
        {
            return clip;
        }

        var newClip = AudioLoader.LoadFromFile(name);
        if (newClip is not null)
        {
            _audioClips.Add(name, newClip);
            return newClip;
        }
        return null;
    }

    public override void Dispose()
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
    }
}