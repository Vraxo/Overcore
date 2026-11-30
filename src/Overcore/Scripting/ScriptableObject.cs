using Overcore.Utils;
using System.Reflection;

namespace Overcore.Components;

/// <summary>
/// A data asset that lives outside the scene hierarchy, Unity's <c>ScriptableObject</c>: a plain C#
/// object with serialized fields, stored as a <c>.asset</c> YAML file, referenced from scripts and
/// components, and shared by every instance that points at it.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="ScriptableObject"/> is not a <see cref="Component"/>: it has no <see cref="GameObject"/>,
/// no <see cref="Transform"/>, and no tick. It is data — an item, a weapon, a level config, a dialogue
/// node — that designers edit in the inspector and scripts read at run time. The same asset instance is
/// shared by everyone who references it; use <see cref="Instantiate{T}(T)"/> for a per-instance copy.
/// </para>
/// <para>
/// Public read/write properties are serialized to <c>.asset</c> YAML exactly like component properties
/// (defaults omitted, <see cref="HideInInspectorAttribute"/> skipped, references written as asset
/// links), and are editable in the inspector through the same property bridge components use. A
/// subclass marked with <see cref="Overcore.Attributes.CreateAssetMenuAttribute"/> appears in the
/// editor's Create menu.
/// </para>
/// <para>
/// An instance loaded from disk carries its <see cref="AssetGuid"/> and <see cref="AssetPath"/> so
/// scenes can reference it by link. An instance from <see cref="CreateInstance{T}"/> is transient: it
/// has no asset identity and is not written when a scene referencing it is saved — save it with
/// <see cref="Overcore.Core.ScriptableObjectAsset.Create{T}"/> first if it must survive.
/// </para>
/// </remarks>
public abstract class ScriptableObject
{
    /// <summary>The asset's display name, Unity's <c>Object.name</c>: the file name without extension when loaded.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The 32-character lowercase hex GUID from the asset's <c>.meta</c> sidecar, when this instance came from disk.</summary>
    [HideInInspector]
    public string AssetGuid { get; internal set; } = string.Empty;

    /// <summary>The project-relative path of the <c>.asset</c> file, normalized to forward slashes, when this instance came from disk.</summary>
    [HideInInspector]
    public string AssetPath { get; internal set; } = string.Empty;

    /// <summary>True when this instance is backed by an asset file and can be referenced from a scene.</summary>
    [HideInInspector]
    public bool IsAsset => !string.IsNullOrWhiteSpace(AssetGuid) || !string.IsNullOrWhiteSpace(AssetPath);

    /// <summary>Runs once when the asset is loaded or created, Unity's <c>OnEnable</c>.</summary>
    public virtual void OnEnable() { }

    /// <summary>Runs after the inspector changes a value or the asset is loaded, Unity's <c>OnValidate</c>.</summary>
    public virtual void OnValidate() { }

    /// <summary>Runs when a new asset is created from the Create menu, so the subclass can set its defaults.</summary>
    public virtual void Reset() { }

    /// <summary>Creates a transient instance with default values, Unity's <c>CreateInstance</c>.</summary>
    /// <typeparam name="T">The concrete data type to create.</typeparam>
    /// <returns>A new instance, not backed by any asset file.</returns>
    public static T CreateInstance<T>() where T : ScriptableObject, new()
    {
        T instance = new();
        instance.OnEnable();
        return instance;
    }

    /// <summary>Creates a transient instance of the given type, Unity's non-generic <c>CreateInstance</c>.</summary>
    /// <param name="type">A concrete <see cref="ScriptableObject"/> subclass with a parameterless constructor.</param>
    /// <returns>A new instance, not backed by any asset file.</returns>
    public static ScriptableObject CreateInstance(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!typeof(ScriptableObject).IsAssignableFrom(type) || type.IsAbstract)
        {
            throw new ArgumentException(
                $"'{type.Name}' is not a concrete ScriptableObject type.",
                nameof(type));
        }

        ScriptableObject instance = (ScriptableObject)Activator.CreateInstance(type)!;
        instance.OnEnable();
        return instance;
    }

    /// <summary>Clones an asset instance, Unity's <c>Instantiate</c>: a new object carrying the original's values.</summary>
    /// <typeparam name="T">The data type.</typeparam>
    /// <param name="original">The instance to copy.</param>
    /// <returns>A clone with its own identity; asset-backed clones keep no asset link.</returns>
    public static T Instantiate<T>(T original) where T : ScriptableObject
    {
        ArgumentNullException.ThrowIfNull(original);

        T clone = (T)Clone(original);
        clone.OnInstantiated();
        clone.OnEnable();
        return clone;
    }

    /// <summary>Clones an asset instance without a type parameter.</summary>
    /// <param name="original">The instance to copy.</param>
    /// <returns>A clone with its own identity; asset-backed clones keep no asset link.</returns>
    public static ScriptableObject Instantiate(ScriptableObject original)
    {
        ArgumentNullException.ThrowIfNull(original);

        ScriptableObject clone = Clone(original);
        clone.OnInstantiated();
        clone.OnEnable();
        return clone;
    }

    /// <summary>Forgets the asset identity a clone would otherwise share with its original.</summary>
    internal virtual void OnInstantiated()
    {
        AssetGuid = string.Empty;
        AssetPath = string.Empty;
    }

    private static readonly MethodInfo MemberwiseCloneMethod =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static ScriptableObject Clone(ScriptableObject source) =>
        (ScriptableObject)MemberwiseCloneMethod.Invoke(source, null)!;
}
