using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering.Shadows;
using Overcore.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// Where one program keeps a custom shader's uniforms, and how a material fills them. A uniform the material does not
/// set gets the default the shader declares, so one material's values never leak into the next one drawn.
/// </summary>
internal sealed class OpenGLCustomUniforms
{
    /// <summary>Units 0 to 15 belong to the standard shading's own samplers.</summary>
    private const int FirstTextureUnit = 16;

    private const int MaxTextures = 4;

    private readonly record struct Binding(ShaderProperty Property, int Location, float[] Default, int Unit);

    private readonly List<Binding> _bindings = [];
    private readonly int _time;
    private readonly int _cameraPosition;

    public OpenGLCustomUniforms(int program, CustomShaderSource source)
    {
        _time = GL.GetUniformLocation(program, "uTime");
        _cameraPosition = GL.GetUniformLocation(program, "uCameraPosition");
        int textures = 0;

        foreach (ShaderProperty property in source.Properties)
        {
            // Negative when neither of this program's stages uses it: a surface() uniform in a depth program, say.
            int location = GL.GetUniformLocation(program, property.Name);
            if (location < 0)
            {
                continue;
            }

            if (property.Type != ShaderPropertyType.Texture)
            {
                _bindings.Add(new Binding(property, location, ReadDefault(program, location, property.Type), 0));
            }
            else if (textures < MaxTextures)
            {
                _bindings.Add(new Binding(property, location, [], FirstTextureUnit + textures++));
            }
            else
            {
                Logger.Warning($"[Shader] Only {MaxTextures} textures can be set; '{property.Name}' is ignored.");
            }
        }
    }

    /// <summary>Uploads the engine's values and the material's. The program must be in use.</summary>
    public void Upload(
        Material material,
        IResourceManager? resources,
        float time,
        System.Numerics.Vector3 cameraPosition,
        int whiteTexture)
    {
        GL.Uniform1(_time, time);
        GL.Uniform3(_cameraPosition, cameraPosition.X, cameraPosition.Y, cameraPosition.Z);

        foreach (Binding binding in _bindings)
        {
            if (binding.Property.Type == ShaderPropertyType.Texture)
            {
                Bind(binding, material, resources, whiteTexture);
                continue;
            }

            material.ShaderParameters.TryGetValue(binding.Property.Name, out float[]? set);
            float At(int index) => set is not null && index < set.Length ? set[index] : binding.Default[index];

            switch (binding.Property.Type)
            {
                case ShaderPropertyType.Float:
                    GL.Uniform1(binding.Location, At(0));
                    break;
                case ShaderPropertyType.Int:
                case ShaderPropertyType.Bool:
                    GL.Uniform1(binding.Location, (int)At(0));
                    break;
                case ShaderPropertyType.Vector2:
                    GL.Uniform2(binding.Location, At(0), At(1));
                    break;
                case ShaderPropertyType.Vector3:
                    GL.Uniform3(binding.Location, At(0), At(1), At(2));
                    break;
                case ShaderPropertyType.Vector4:
                    GL.Uniform4(binding.Location, At(0), At(1), At(2), At(3));
                    break;
            }
        }

        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>The source of one of the engine's stages, which a variant is composed from.</summary>
    internal static string ReadStage(string path) =>
        File.ReadAllText(EditorResources.Find(path)
            ?? throw new InvalidOperationException($"Engine shader '{path}' is missing."));

    /// <summary>One white texel, for a shader texture the material leaves unset.</summary>
    internal static int CreateWhiteTexture()
    {
        int handle = GL.GenTexture();
        byte[] pixel = [255, 255, 255, 255];
        GL.BindTexture(TextureTarget.Texture2D, handle);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return handle;
    }

    private static void Bind(in Binding binding, Material material, IResourceManager? resources, int whiteTexture)
    {
        GL.Uniform1(binding.Location, binding.Unit);

        ITexture? texture = material.ShaderTextures.TryGetValue(binding.Property.Name, out string? asset)
            && !string.IsNullOrWhiteSpace(asset)
                ? resources?.GetTexture(asset, binding.Property.Linear ? TextureColorSpace.Linear : TextureColorSpace.Srgb)
                : null;

        TextureUnit unit = TextureUnit.Texture0 + binding.Unit;
        if (texture is OpenTKTexture glTexture)
        {
            glTexture.Bind(unit);
        }
        else
        {
            GL.ActiveTexture(unit);
            GL.BindTexture(TextureTarget.Texture2D, whiteTexture);
        }
    }

    private static float[] ReadDefault(int program, int location, ShaderPropertyType type)
    {
        if (type is ShaderPropertyType.Int or ShaderPropertyType.Bool)
        {
            int[] integer = new int[1];
            GL.GetUniform(program, location, integer);
            return [integer[0]];
        }

        float[] values = new float[type switch
        {
            ShaderPropertyType.Vector2 => 2,
            ShaderPropertyType.Vector3 => 3,
            ShaderPropertyType.Vector4 => 4,
            _ => 1
        }];
        GL.GetUniform(program, location, values);
        return values;
    }
}

/// <summary>
/// One compiled variant per custom shader file, rebuilt when the file changes. A shader that does not compile is
/// replaced by the magenta error shader when <paramref name="errorFallback"/> is set, and otherwise by nothing.
/// </summary>
internal sealed class OpenGLShaderVariantCache<T>(Func<CustomShaderSource, T?> build, bool errorFallback) : IDisposable
    where T : class, IDisposable
{
    private readonly Dictionary<string, (int Version, T? Program)> _entries = new(StringComparer.Ordinal);

    /// <summary>The variant for a shader file, or null when the standard program should draw instead.</summary>
    public T? Get(string shaderName)
    {
        LoadedShader shader = CustomShaderLibrary.Load(shaderName);
        if (_entries.TryGetValue(shaderName, out (int Version, T? Program) entry) && entry.Version == shader.Version)
        {
            return entry.Program;
        }

        entry.Program?.Dispose();
        T? program = TryBuild(shader.Source, shaderName, out bool failed);
        if (failed && errorFallback)
        {
            program = TryBuild(CustomShaderSource.Error, shaderName, out _);
        }

        _entries[shaderName] = (shader.Version, program);
        return program;
    }

    public void Dispose()
    {
        foreach ((int _, T? program) in _entries.Values)
        {
            program?.Dispose();
        }

        _entries.Clear();
    }

    private T? TryBuild(CustomShaderSource source, string shaderName, out bool failed)
    {
        failed = false;
        try
        {
            return build(source);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            failed = true;
            Logger.Error($"[Shader] '{shaderName}' did not compile (source 1 is the file itself): {exception.Message}");
            return null;
        }
    }
}

/// <summary>A colour-pass program with a custom shader compiled in.</summary>
internal sealed class OpenGLSceneVariant : IDisposable
{
    public OpenGLSceneVariant(OpenGLSceneProgram program, CustomShaderSource source)
    {
        Program = program;
        Uniforms = new OpenGLCustomUniforms(program.Handle, source);
        BoneTexture = program.Location("uBoneTexture");
    }

    public OpenGLSceneProgram Program { get; }

    public OpenGLCustomUniforms Uniforms { get; }

    /// <summary>The bone palette's sampler, in a variant of the skinning program.</summary>
    public int BoneTexture { get; }

    /// <summary>The frame this program was last given the view, the lights and the fog for.</summary>
    public long Frame { get; set; } = -1;

    public void Dispose() => Program.Dispose();
}

/// <summary>What every colour program is given once a frame, kept so a variant can have it on first use.</summary>
internal sealed record OpenGLSceneFrame(
    long Number,
    Matrix4 View,
    Matrix4 Projection,
    bool HasEnvironment,
    float EnvironmentMaxLod,
    SceneFog? Fog,
    SceneStorm? Storm,
    IReadOnlyList<Light> Lights,
    ShadowFrame Shadows,
    System.Numerics.Vector3 CameraPosition,
    float Time,
    System.Numerics.Vector4 TiledLightHeader);
