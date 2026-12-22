using Overcore.Core.Logging;
using Overcore.Utils;
using OpenTK.Graphics.OpenGL4;
using System.Text;

namespace Overcore.Rendering.OpenTK;

public class ShaderProgram : IDisposable
{
    /// <summary>
    /// Why the most recent <see cref="FromFiles"/> call failed, or null after a successful load. Renderers include
    /// this in the exception they throw: a null return alone reports only "shaders failed", while the useful part
    /// is whether the files were missing or the driver rejected the program.
    /// </summary>
    public static string? LastLoadError { get; private set; }

    /// <summary>
    /// The detail a renderer can append to a failed-load exception: the paths, the driver info log, or the read
    /// error. Kept in one place so every shader-owning renderer reports the same cause.
    /// </summary>
    public static string DescribeLoadFailure(string fallback)
    {
        string? detail = LastLoadError;

        return string.IsNullOrWhiteSpace(detail) ? fallback : $"{fallback} {detail}";
    }

    public readonly int Handle;
    private bool _disposed;

    /// <summary>
    /// Whether <see cref="GetUniformLocation"/> logs a uniform it cannot find. A custom shader's variant turns this
    /// off: an unlit one legitimately optimizes every lighting uniform away.
    /// </summary>
    public bool WarnOnMissingUniforms { get; set; } = true;

    public ShaderProgram(string vertexSource, string fragmentSource)
    {
        int vertexShader = CompileShader(ShaderType.VertexShader, vertexSource);
        int fragmentShader;

        try
        {
            fragmentShader = CompileShader(ShaderType.FragmentShader, fragmentSource);
        }
        catch
        {
            GL.DeleteShader(vertexShader);
            throw;
        }

        Handle = GL.CreateProgram();
        GL.AttachShader(Handle, vertexShader);
        GL.AttachShader(Handle, fragmentShader);
        GL.LinkProgram(Handle);

        GL.GetProgram(Handle, GetProgramParameterName.LinkStatus, out int linkStatus);

        if (linkStatus == 0)
        {
            string info = GL.GetProgramInfoLog(Handle);
            GL.DeleteProgram(Handle);
            GL.DeleteShader(vertexShader);
            GL.DeleteShader(fragmentShader);
            throw new InvalidOperationException($"Program linking failed: {info}");
        }

        GL.DetachShader(Handle, vertexShader);
        GL.DetachShader(Handle, fragmentShader);
        GL.DeleteShader(vertexShader);
        GL.DeleteShader(fragmentShader);
    }

    public static ShaderProgram? FromFiles(string vertexPath, string fragmentPath)
    {
        LastLoadError = null;

        string? vertSourcePath = EditorResources.Find(vertexPath);
        string? fragSourcePath = EditorResources.Find(fragmentPath);

        if (vertSourcePath is null || fragSourcePath is null)
        {
            LastLoadError =
                $"shader files were not found under '{Path.Combine(AppContext.BaseDirectory, "EditorResources")}': " +
                $"{vertexPath} ({(vertSourcePath is null ? "missing" : "found")}), " +
                $"{fragmentPath} ({(fragSourcePath is null ? "missing" : "found")})";
            Logger.Error($"[ShaderProgram] {LastLoadError}");
            return null;
        }

        try
        {
            string vertSource = File.ReadAllText(vertSourcePath);
            string fragSource = File.ReadAllText(fragSourcePath);
            return new ShaderProgram(vertSource, fragSource);
        }
        catch (Exception ex)
        {
            LastLoadError = $"{vertexPath} + {fragmentPath}: {ex.Message}";
            Logger.Error($"[ShaderProgram] {LastLoadError}");
            return null;
        }
    }

    // OpenTK's two-argument overload passes string.Length as the GL byte count. GLSL source is
    // marshalled as UTF-8, so non-ASCII comments otherwise truncate the end of the shader.
    internal static int ShaderSourceByteCount(string source) => Encoding.UTF8.GetByteCount(source);

    internal static unsafe void SetShaderSource(int shader, string source)
    {
        int length = ShaderSourceByteCount(source);
        GL.ShaderSource((uint)shader, 1, new[] { source }, &length);
    }

    private static int CompileShader(ShaderType type, string source)
    {
        int shader = GL.CreateShader(type);
        SetShaderSource(shader, source);
        GL.CompileShader(shader);

        GL.GetShader(shader, ShaderParameter.CompileStatus, out int compileStatus);

        if (compileStatus == 0)
        {
            string info = GL.GetShaderInfoLog(shader);
            GL.DeleteShader(shader);
            throw new InvalidOperationException($"{type} compilation failed: {info}");
        }

        return shader;
    }

    public void Use()
    {
        GL.UseProgram(Handle);
    }

    public int GetUniformLocation(string name)
    {
        int location = GL.GetUniformLocation(Handle, name);
        if (location == -1 && WarnOnMissingUniforms)
        {
            Logger.Warning($"[ShaderProgram] Uniform '{name}' not found or optimized out.");
        }
        return location;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        GL.DeleteProgram(Handle);
        _disposed = true;
    }
}