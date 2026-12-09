using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

/// <summary>
/// Shared encoding, YAML representation, lookup, and clone-remapping helpers for serialized scene-object,
/// prefab-asset, and data-asset references (<see cref="GameObject"/>, <see cref="Transform"/>,
/// <see cref="Component"/> subclasses including <see cref="Script"/>, <see cref="PrefabAsset"/>,
/// <see cref="ScriptableObjectAsset"/>, and <see cref="ScriptableObject"/> subclasses).
/// </summary>
public static partial class ObjectReferenceResolver
{
    public const string ObjectPrefix = "obj:";
    public const string PrefabPrefix = "prefab:";
    public const string AssetPrefix = "asset:";

    private const string YamlObjectKey = "Object";
    private const string YamlComponentKey = "Component";
    private const string YamlIndexKey = "Index";
    private const string YamlPrefabKey = "Prefab";
    private const string YamlAssetKey = "Asset";
    private const string YamlPathKey = "Path";
    private const string YamlTypeKey = "Type";

    /// <summary>
    /// True when <paramref name="type"/> is an inspector-editable and YAML-serializable scene object,
    /// prefab asset, or data asset reference (<see cref="GameObject"/>, <see cref="Transform"/>, any
    /// concrete or base <see cref="Component"/>, <see cref="PrefabAsset"/>, <see cref="ScriptableObjectAsset"/>,
    /// or any <see cref="ScriptableObject"/> subclass).
    /// </summary>
    public static bool IsReferenceType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type == typeof(GameObject)
            || type == typeof(Transform)
            || type == typeof(PrefabAsset)
            || type == typeof(ScriptableObjectAsset)
            || typeof(Component).IsAssignableFrom(type)
            || typeof(ScriptableObject).IsAssignableFrom(type)
            || type == typeof(AnimationClip)
            || type == typeof(AnimatorController)
            || type == typeof(Avatar)
            || type == typeof(Skeleton);
    }

    public static bool IsSceneObjectReferenceType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type == typeof(GameObject)
            || type == typeof(Transform)
            || typeof(Component).IsAssignableFrom(type);
    }

    /// <summary>True when <paramref name="type"/> is a data-asset reference (<see cref="ScriptableObjectAsset"/> or a <see cref="ScriptableObject"/> subclass).</summary>
    public static bool IsAssetReferenceType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type == typeof(ScriptableObjectAsset)
            || typeof(ScriptableObject).IsAssignableFrom(type);
    }
}
