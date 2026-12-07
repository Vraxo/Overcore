using Overcore.Components;

namespace Overcore.Core;

/// <summary>
/// The <see cref="ScriptableObject"/> types a project declares, by class name, so a <c>.asset</c>
/// file's <c>Type:</c> line can be turned back into a type. The editor and the runtime fill it from
/// the compiled game assembly (<see cref="Overcore.Scripting.ProjectScriptCompiler"/>); the loader
/// reads it when it instantiates an asset.
/// </summary>
/// <remarks>
/// Names are class names, the way scenes name components: <c>ItemData</c>, not a namespace-qualified
/// name. A type that cannot be read is reported rather than dropped, so a missing registration is a
/// visible failure instead of a silently null asset.
/// </remarks>
public static class ScriptableObjectRegistry
{
    private static readonly Dictionary<string, Type> TypesByName = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>Registers a concrete <see cref="ScriptableObject"/> type under its class name.</summary>
    /// <param name="type">The type to register.</param>
    public static void Register(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!typeof(ScriptableObject).IsAssignableFrom(type) || type.IsAbstract)
        {
            throw new ArgumentException(
                $"'{type.Name}' is not a concrete ScriptableObject type.",
                nameof(type));
        }

        lock (Gate)
        {
            TypesByName[type.Name] = type;
        }
    }

    /// <summary>Registers every concrete <see cref="ScriptableObject"/> type in a collection.</summary>
    /// <param name="types">The types to register.</param>
    public static void RegisterAll(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);

        foreach (Type type in types)
        {
            Register(type);
        }
    }

    /// <summary>Finds the type a <c>.asset</c> file names.</summary>
    /// <param name="typeName">The class name from the file's <c>Type:</c> line.</param>
    /// <param name="type">The registered type, or null.</param>
    /// <returns>True when a type is registered under that name.</returns>
    public static bool TryGet(string? typeName, out Type? type)
    {
        type = null;

        if (string.IsNullOrWhiteSpace(typeName))
        {
            return false;
        }

        lock (Gate)
        {
            return TypesByName.TryGetValue(typeName.Trim(), out type);
        }
    }

    /// <summary>Every registered type, in registration order.</summary>
    public static IReadOnlyList<Type> AllTypes
    {
        get
        {
            lock (Gate)
            {
                return [.. TypesByName.Values];
            }
        }
    }

    /// <summary>Registers the engine's own data assets, e.g. <c>TerrainData</c>, <c>AudioMixer</c>, and <c>AudioRandomContainer</c>.</summary>
    public static void RegisterBuiltIns()
    {
        Register(typeof(Overcore.Audio.AudioMixer));
        Register(typeof(Overcore.Audio.AudioRandomContainer));
        Register(typeof(Overcore.Terrain.TerrainData));
    }

    /// <summary>Forgets every registration. Tests and assembly reloads use this before re-registering.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            TypesByName.Clear();
        }
    }
}
