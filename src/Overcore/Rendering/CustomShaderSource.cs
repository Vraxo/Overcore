using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Overcore.Rendering;

/// <summary>Which half of a program a custom shader is being compiled into.</summary>
public enum ShaderStageKind
{
    Vertex,
    Fragment
}

/// <summary>The kinds of uniform a material can set on a custom shader.</summary>
public enum ShaderPropertyType
{
    Float,
    Int,
    Bool,
    Vector2,
    Vector3,
    Vector4,
    Texture
}

/// <summary>
/// A uniform a custom shader declares, which a material can set.
/// </summary>
/// <param name="Name">The uniform's name.</param>
/// <param name="Type">Its GLSL type, as the engine sets it.</param>
/// <param name="Default">
/// The declared default, one number per component, for an inspector to show. Zeros where the initializer is not a
/// plain literal or constructor; the renderer asks the compiled program, which knows either way.
/// </param>
/// <param name="Linear">For a texture: sampled as data rather than as sRGB colour (<c>#pragma linear name</c>).</param>
public sealed record ShaderProperty(string Name, ShaderPropertyType Type, float[] Default, bool Linear);

/// <summary>
/// A project's custom shader: a <c>.glsl</c> file with an optional <c>void vertex(inout Vertex v)</c>, an optional
/// <c>void surface(inout Surface s)</c> and the uniforms they use. The engine's own vertex and fragment stages call
/// them, so skinning, shadows, lighting, fog and lightmaps keep working around the few lines an author writes.
/// See <c>docs/shaders.md</c>.
/// </summary>
public sealed partial class CustomShaderSource
{
    /// <summary>What "Create Shader" writes: one example of each hook.</summary>
    public const string Template =
        """
        // A custom shader. Put its path in a material's Shader Name; saving this file updates a running editor.
        // docs/shaders.md lists what vertex() and surface() can read and change.
        uniform vec3 tint = vec3(1.0);
        uniform float sway = 0.05;

        // Moves vertices, in object space. The shadow pass runs it too, so shadows follow.
        void vertex(inout Vertex v)
        {
            vec3 world = (model * vec4(v.position, 1.0)).xyz;
            v.position.x += sin(uTime * 2.0 + world.x + world.z) * sway * max(v.position.y, 0.0);
        }

        // Decides what the surface is made of, before lighting. Add "#pragma unlit" above to skip the lighting.
        void surface(inout Surface s)
        {
            s.albedo *= tint;
        }

        """;

    /// <summary>The engine supplies these, in every stage, whether or not the file declares them.</summary>
    private static readonly string[] EngineUniforms = ["uTime", "uCameraPosition"];

    /// <summary>What a material draws with when its shader cannot be read or compiled.</summary>
    public static CustomShaderSource Error { get; } = Parse(
        "#pragma unlit\n" +
        "void surface(inout Surface s)\n" +
        "{\n" +
        "    s.albedo = vec3(1.0, 0.0, 1.0);\n" +
        "    s.alpha = 1.0;\n" +
        "    s.emission = vec3(0.0);\n" +
        "}\n");

    private readonly string _vertexCode;
    private readonly string _fragmentCode;
    private readonly HashSet<string> _declared;

    private CustomShaderSource(
        string vertexCode,
        string fragmentCode,
        bool hasVertex,
        bool hasSurface,
        bool unlit,
        IReadOnlyList<ShaderProperty> properties,
        HashSet<string> declared)
    {
        _vertexCode = vertexCode;
        _fragmentCode = fragmentCode;
        HasVertex = hasVertex;
        HasSurface = hasSurface;
        Unlit = unlit;
        Properties = properties;
        _declared = declared;
    }

    /// <summary>Whether the file defines <c>vertex()</c>, which the colour and shadow passes then both run.</summary>
    public bool HasVertex { get; }

    /// <summary>Whether the file defines <c>surface()</c>.</summary>
    public bool HasSurface { get; }

    /// <summary><c>#pragma unlit</c>: the surface's colour and emission are drawn as they are, without lighting.</summary>
    public bool Unlit { get; }

    /// <summary>The uniforms a material can set, in declaration order.</summary>
    public IReadOnlyList<ShaderProperty> Properties { get; }

    public static CustomShaderSource Parse(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        string text = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        // Comments become spaces and newlines stay, so every index and line number below is the file's own.
        string masked = MaskComments(text);

        bool unlit = false;
        HashSet<string> linear = new(StringComparer.Ordinal);
        foreach (Match pragma in Pragma().Matches(masked))
        {
            string[] words = pragma.Groups[1].Value.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }

            if (words[0] == "unlit")
            {
                unlit = true;
            }
            else if (words[0] == "linear")
            {
                linear.UnionWith(words.Skip(1));
            }
        }

        masked = MaskDirectives(masked);

        // Each stage gets the file without the other stage's function, which may use what only that stage has
        // (discard and derivatives in surface(), gl_VertexID in vertex()).
        char[] vertexCode = text.ToCharArray();
        char[] fragmentCode = text.ToCharArray();
        bool hasVertex = false;
        bool hasSurface = false;

        foreach (Match function in EntryFunction().Matches(masked))
        {
            if (Depth(masked, function.Index) != 0)
            {
                continue;
            }

            int parameters = Closing(masked, function.Index + function.Length - 1, '(', ')');
            if (parameters < 0)
            {
                continue;
            }

            int next = parameters + 1;
            while (next < masked.Length && char.IsWhiteSpace(masked[next]))
            {
                next++;
            }

            if (next >= masked.Length || (masked[next] != '{' && masked[next] != ';'))
            {
                continue;
            }

            bool isDefinition = masked[next] == '{';
            int end = isDefinition ? Closing(masked, next, '{', '}') : next;

            // An unbalanced body is left to the compiler, which says where it went wrong.
            if (end < 0)
            {
                end = masked.Length - 1;
            }

            bool isVertex = function.Groups[1].Value == "vertex";
            Blank(isVertex ? fragmentCode : vertexCode, function.Index, end + 1);
            hasVertex |= isVertex && isDefinition;
            hasSurface |= !isVertex && isDefinition;
        }

        List<ShaderProperty> properties = [];
        HashSet<string> declared = new(StringComparer.Ordinal);

        foreach (Match uniform in UniformDeclaration().Matches(masked))
        {
            if (Depth(masked, uniform.Index) != 0)
            {
                continue;
            }

            ShaderPropertyType? type = uniform.Groups[1].Value switch
            {
                "float" => ShaderPropertyType.Float,
                "int" => ShaderPropertyType.Int,
                "bool" => ShaderPropertyType.Bool,
                "vec2" => ShaderPropertyType.Vector2,
                "vec3" => ShaderPropertyType.Vector3,
                "vec4" => ShaderPropertyType.Vector4,
                "sampler2D" => ShaderPropertyType.Texture,
                _ => null
            };

            foreach (string declarator in SplitDeclarators(uniform.Groups[2].Value))
            {
                Match name = Declarator().Match(declarator);
                if (!name.Success)
                {
                    continue;
                }

                string identifier = name.Groups[1].Value;
                bool isNew = declared.Add(identifier);

                // Arrays and other types compile like any uniform, but a material has no way to set them.
                if (isNew && type is { } known && !name.Groups[2].Success && !EngineUniforms.Contains(identifier))
                {
                    int equals = declarator.IndexOf('=');
                    float[] value = ParseDefault(equals < 0 ? null : declarator[(equals + 1)..], known);
                    properties.Add(new ShaderProperty(identifier, known, value, linear.Contains(identifier)));
                }
            }
        }

        return new CustomShaderSource(
            new string(vertexCode),
            new string(fragmentCode),
            hasVertex,
            hasSurface,
            unlit,
            properties,
            declared);
    }

    /// <summary>
    /// One of the engine's stages with this shader compiled into it: the switches that turn its hooks on go after
    /// <c>#version</c>, and the file goes at the end, numbered as source string 1 so a compile error names the file's
    /// own line.
    /// </summary>
    /// <param name="singleProbe">Shade from one reflection probe, which leaves room for the shader's textures.</param>
    public string Compose(string stageSource, ShaderStageKind stage, bool singleProbe = false)
    {
        ArgumentNullException.ThrowIfNull(stageSource);
        string source = stageSource.Replace("\r\n", "\n", StringComparison.Ordinal);

        int version = source.IndexOf("#version", StringComparison.Ordinal);
        if (version < 0)
        {
            throw new InvalidOperationException("A shader stage has to start with #version.");
        }

        int split = source.IndexOf('\n', version) + 1;
        if (split <= 0)
        {
            split = source.Length;
        }

        bool vertex = stage == ShaderStageKind.Vertex;
        StringBuilder composed = new();
        composed.Append(source, 0, split);
        composed.Append(vertex ? "#define OVERCORE_VERTEX_STAGE\n" : "#define OVERCORE_FRAGMENT_STAGE\n");

        if (vertex && HasVertex)
        {
            composed.Append("#define OVERCORE_VERTEX\n");
        }

        if (!vertex && HasSurface)
        {
            composed.Append("#define OVERCORE_SURFACE\n");
        }

        if (!vertex && Unlit)
        {
            composed.Append("#define OVERCORE_UNLIT\n");
        }

        if (!vertex && singleProbe)
        {
            composed.Append("#define OVERCORE_SINGLE_PROBE\n");
        }

        if (!_declared.Contains("uTime"))
        {
            composed.Append("uniform float uTime;\n");
        }

        if (!_declared.Contains("uCameraPosition"))
        {
            composed.Append("uniform vec3 uCameraPosition;\n");
        }

        int nextLine = source.AsSpan(0, split).Count('\n') + 1;
        composed.Append("#line ").Append(nextLine.ToString(CultureInfo.InvariantCulture)).Append('\n');
        composed.Append(source, split, source.Length - split);
        composed.Append("\n#line 1 1\n");
        composed.Append(vertex ? _vertexCode : _fragmentCode);
        composed.Append('\n');
        return composed.ToString();
    }

    private static float[] ParseDefault(string? initializer, ShaderPropertyType type)
    {
        int count = type switch
        {
            ShaderPropertyType.Vector2 => 2,
            ShaderPropertyType.Vector3 => 3,
            ShaderPropertyType.Vector4 => 4,
            ShaderPropertyType.Texture => 0,
            _ => 1
        };
        float[] value = new float[count];
        if (initializer is null || count == 0)
        {
            return value;
        }

        string text = initializer.Trim();
        if (count > 1)
        {
            string constructor = $"vec{count}(";
            if (!text.StartsWith(constructor, StringComparison.Ordinal) || !text.EndsWith(')'))
            {
                return value;
            }

            text = text[constructor.Length..^1];
        }

        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        float[] parsed = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] is "true" or "false")
            {
                parsed[i] = parts[i] == "true" ? 1f : 0f;
            }
            else if (!float.TryParse(parts[i].TrimEnd('f', 'F'), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]))
            {
                return value;
            }
        }

        // One argument fills every component, as GLSL's constructors do.
        if (parts.Length == 1 || parts.Length == count)
        {
            for (int i = 0; i < count; i++)
            {
                value[i] = parsed[parts.Length == 1 ? 0 : i];
            }
        }

        return value;
    }

    private static string MaskComments(string code)
    {
        char[] masked = code.ToCharArray();
        int index = 0;

        while (index < masked.Length)
        {
            if (code.AsSpan(index).StartsWith("//"))
            {
                while (index < masked.Length && masked[index] != '\n')
                {
                    masked[index++] = ' ';
                }
            }
            else if (code.AsSpan(index).StartsWith("/*"))
            {
                int close = code.IndexOf("*/", index + 2, StringComparison.Ordinal);
                int end = close < 0 ? code.Length : close + 2;
                Blank(masked, index, end);
                index = end;
            }
            else
            {
                index++;
            }
        }

        return new string(masked);
    }

    /// <summary>Preprocessor lines, continuations included, so their brackets do not count.</summary>
    private static string MaskDirectives(string code)
    {
        string[] lines = code.Split('\n');
        bool continued = false;

        for (int i = 0; i < lines.Length; i++)
        {
            if (continued || lines[i].TrimStart().StartsWith('#'))
            {
                continued = lines[i].TrimEnd().EndsWith('\\');
                lines[i] = new string(' ', lines[i].Length);
            }
        }

        return string.Join('\n', lines);
    }

    private static void Blank(char[] code, int start, int end)
    {
        for (int i = start; i < end && i < code.Length; i++)
        {
            if (code[i] != '\n')
            {
                code[i] = ' ';
            }
        }
    }

    private static int Depth(string code, int index)
    {
        int depth = 0;
        for (int i = 0; i < index; i++)
        {
            depth += code[i] switch { '{' => 1, '}' => -1, _ => 0 };
        }

        return depth;
    }

    private static int Closing(string code, int open, char opening, char closing)
    {
        int depth = 0;
        for (int i = open; i < code.Length; i++)
        {
            if (code[i] == opening)
            {
                depth++;
            }
            else if (code[i] == closing && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Splits <c>a = vec2(1.0, 2.0), b</c> at the commas between declarators only.</summary>
    private static IEnumerable<string> SplitDeclarators(string list)
    {
        int depth = 0;
        int start = 0;
        for (int i = 0; i < list.Length; i++)
        {
            depth += list[i] switch { '(' or '[' => 1, ')' or ']' => -1, _ => 0 };
            if (list[i] == ',' && depth == 0)
            {
                yield return list[start..i];
                start = i + 1;
            }
        }

        yield return list[start..];
    }

    [GeneratedRegex(@"^[ \t]*#[ \t]*pragma[ \t]+([^\n]*)$", RegexOptions.Multiline)]
    private static partial Regex Pragma();

    [GeneratedRegex(@"\bvoid\s+(vertex|surface)\s*\(")]
    private static partial Regex EntryFunction();

    [GeneratedRegex(@"\buniform\s+(?:(?:lowp|mediump|highp)\s+)?(\w+)\s+([^;{}]+);")]
    private static partial Regex UniformDeclaration();

    [GeneratedRegex(@"^\s*([A-Za-z_]\w*)\s*(\[)?")]
    private static partial Regex Declarator();
}
