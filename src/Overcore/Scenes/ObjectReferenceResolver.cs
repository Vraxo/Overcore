using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

/// <summary>
/// Stable facade for object-reference encoding, lookup, YAML conversion, remap, and editor choice building.
/// </summary>
public static class ObjectReferenceResolver
{
    public const string ObjectPrefix = "obj:";
    public const string PrefabPrefix = "prefab:";
    public const string AssetPrefix = "asset:";

    internal const string YamlObjectKey = "Object";
    internal const string YamlComponentKey = "Component";
    internal const string YamlIndexKey = "Index";
    internal const string YamlPrefabKey = "Prefab";
    internal const string YamlAssetKey = "Asset";
    internal const string YamlPathKey = "Path";
    internal const string YamlTypeKey = "Type";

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

    public static string FormatToken(object? value) => ObjectReferenceTokens.FormatToken(value);

    public static string FormatDisplayLabel(object? value, Type declaredType) =>
        ObjectReferenceTokens.FormatDisplayLabel(value, declaredType);

    public static bool TryResolveToken(
        Type targetType,
        string? text,
        IEnumerable<GameObject>? candidates,
        string? projectRoot,
        out object? resolved,
        out string? error) =>
        ObjectReferenceLookup.TryResolveToken(targetType, text, candidates, projectRoot, out resolved, out error);

    public static Dictionary<string, object>? ToYamlDictionary(
        object? value,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null,
        string? projectRoot = null) =>
        ObjectReferenceYaml.ToYamlDictionary(value, prefabLocalIds, projectRoot);

    public static bool TryFromYamlValue(
        Type targetType,
        object? yamlValue,
        IReadOnlyDictionary<Guid, GameObject>? objectsByGuid,
        IReadOnlyDictionary<int, GameObject>? objectsByLocalId,
        string? projectRoot,
        out object? resolved) =>
        ObjectReferenceYaml.TryFromYamlValue(targetType, yamlValue, objectsByGuid, objectsByLocalId, projectRoot, out resolved);

    public static void RemapClonedHierarchy(IReadOnlyDictionary<GameObject, GameObject> originalToClone) =>
        ObjectReferenceRemap.RemapClonedHierarchy(originalToClone);

    public static (IReadOnlyList<string> Tokens, IReadOnlyList<string> Labels) BuildChoices(
        Type targetType,
        IEnumerable<GameObject>? sceneObjects,
        string? projectRoot) =>
        ObjectReferenceChoices.BuildChoices(targetType, sceneObjects, projectRoot);

    public static bool TryExtractTargetFromGameObject(
        Type targetType,
        GameObject targetObject,
        string? preferredComponentTypeName,
        int index,
        out object? resolved) =>
        ObjectReferenceLookup.TryExtractTargetFromGameObject(targetType, targetObject, preferredComponentTypeName, index, out resolved);
}
