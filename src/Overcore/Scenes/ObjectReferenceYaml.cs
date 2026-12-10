using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

internal static class ObjectReferenceYaml
{
    /// <summary>
    /// Converts a live reference value into a YAML-serializable dictionary, or <c>null</c> when unassigned.
    /// When <paramref name="prefabLocalIds"/> is provided (saving a <c>.prefab</c> asset) and the referenced
    /// object lives inside the prefab hierarchy, its stable integer file ID is written so prefab assets stay
    /// self-contained across reloads.
    /// </summary>
    public static Dictionary<string, object>? ToYamlDictionary(
        object? value,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null,
        string? projectRoot = null)
    {
        switch (value)
        {
            case null:
                return null;

            case GameObject go:
                return new Dictionary<string, object>
                {
                    [ObjectReferenceResolver.YamlObjectKey] = FormatObjectIdentity(go, prefabLocalIds)
                };

            case Transform { GameObject: { } owner }:
                return new Dictionary<string, object>
                {
                    [ObjectReferenceResolver.YamlObjectKey] = FormatObjectIdentity(owner, prefabLocalIds),
                    [ObjectReferenceResolver.YamlComponentKey] = nameof(Transform)
                };

            case Component { GameObject: { } owner } component:
            {
                Dictionary<string, object> map = new()
                {
                    [ObjectReferenceResolver.YamlObjectKey] = FormatObjectIdentity(owner, prefabLocalIds),
                    [ObjectReferenceResolver.YamlComponentKey] = component.GetType().Name
                };

                int index = ObjectReferenceRemap.IndexOfSameType(owner, component);
                if (index > 0)
                {
                    map[ObjectReferenceResolver.YamlIndexKey] = index;
                }

                return map;
            }

            case PrefabAsset prefab:
            {
                string guid = prefab.AssetGuid;
                string path = prefab.AssetPath;

                if (string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(path))
                {
                    string? existing = prefab.ResolveExistingFilePath(projectRoot);
                    if (!string.IsNullOrWhiteSpace(existing))
                    {
                        guid = AssetMeta.GetOrCreate(existing);
                    }
                }

                Dictionary<string, object> map = [];
                if (!string.IsNullOrWhiteSpace(guid))
                {
                    map[ObjectReferenceResolver.YamlPrefabKey] = guid;
                }

                if (!string.IsNullOrWhiteSpace(path))
                {
                    map[ObjectReferenceResolver.YamlPathKey] = path;
                }

                return map.Count > 0 ? map : null;
            }

            case ScriptableObjectAsset asset:
            {
                string guid = asset.AssetGuid;
                string path = asset.AssetPath;

                if (string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(path))
                {
                    string? existing = asset.ResolveExistingFilePath(projectRoot);
                    if (!string.IsNullOrWhiteSpace(existing))
                    {
                        guid = AssetMeta.GetOrCreate(existing);
                    }
                }

                Dictionary<string, object> map = [];
                if (!string.IsNullOrWhiteSpace(guid))
                {
                    map[ObjectReferenceResolver.YamlAssetKey] = guid;
                }

                if (!string.IsNullOrWhiteSpace(path))
                {
                    map[ObjectReferenceResolver.YamlPathKey] = path;
                }

                if (!string.IsNullOrWhiteSpace(asset.TypeName))
                {
                    map[ObjectReferenceResolver.YamlTypeKey] = asset.TypeName;
                }

                return map.Count > 0 ? map : null;
            }

            case ScriptableObject data when data.IsAsset:
            {
                Dictionary<string, object> map = [];
                if (!string.IsNullOrWhiteSpace(data.AssetGuid))
                {
                    map[ObjectReferenceResolver.YamlAssetKey] = data.AssetGuid;
                }

                if (!string.IsNullOrWhiteSpace(data.AssetPath))
                {
                    map[ObjectReferenceResolver.YamlPathKey] = data.AssetPath;
                }

                map[ObjectReferenceResolver.YamlTypeKey] = data.GetType().Name;

                return map;
            }

            case AnimationClip clip:
                return AnimationAssetDictionary(clip.AssetGuid, clip.AssetPath, nameof(AnimationClip), projectRoot);

            case AnimatorController controller:
                return AnimationAssetDictionary(controller.AssetGuid, controller.AssetPath, nameof(AnimatorController), projectRoot);

            case Avatar avatar:
                return AnimationAssetDictionary(avatar.AssetGuid, avatar.AssetPath, nameof(Avatar), projectRoot);

            case Skeleton skeleton:
                return SkeletonToYaml(skeleton, prefabLocalIds);

            default:
                return null;
        }
    }

    /// <summary>
    /// Resolves a YAML scalar or mapping node into an instance assignable to <paramref name="targetType"/>.
    /// Returns <c>true</c> when the YAML node had the shape of a reference (including <c>null</c> or an
    /// unresolvable missing reference, which resolves to <c>null</c>).
    /// </summary>
    public static bool TryFromYamlValue(
        Type targetType,
        object? yamlValue,
        IReadOnlyDictionary<Guid, GameObject>? objectsByGuid,
        IReadOnlyDictionary<int, GameObject>? objectsByLocalId,
        string? projectRoot,
        out object? resolved)
    {
        ArgumentNullException.ThrowIfNull(targetType);

        resolved = null;

        if (yamlValue is null)
        {
            return true;
        }

        if (yamlValue is string scalar)
        {
            if (string.IsNullOrWhiteSpace(scalar) || string.Equals(scalar, "null", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            IEnumerable<GameObject>? allObjects = ObjectReferenceLookup.EnumerateDistinctObjects(objectsByGuid, objectsByLocalId);
            if (ObjectReferenceLookup.TryResolveToken(targetType, scalar, allObjects, projectRoot, out resolved, out _))
            {
                return true;
            }

            if (targetType == typeof(PrefabAsset))
            {
                resolved = PrefabAsset.FromGuidOrPath(null, scalar, projectRoot);
                return true;
            }

            if (targetType == typeof(ScriptableObjectAsset))
            {
                resolved = ScriptableObjectAsset.FromGuidOrPath(null, scalar, projectRoot);
                return true;
            }

            return false;
        }

        if (yamlValue is not IDictionary<object, object> rawDict)
        {
            return false;
        }

        if (targetType == typeof(PrefabAsset))
        {
            string? guid = ReadDictString(rawDict, ObjectReferenceResolver.YamlPrefabKey);
            string? path = ReadDictString(rawDict, ObjectReferenceResolver.YamlPathKey);
            resolved = PrefabAsset.FromGuidOrPath(guid, path, projectRoot);
            return true;
        }

        if (targetType == typeof(ScriptableObjectAsset))
        {
            string? guid = ReadDictString(rawDict, ObjectReferenceResolver.YamlAssetKey) ?? ReadDictString(rawDict, ObjectReferenceResolver.YamlPrefabKey);
            string? path = ReadDictString(rawDict, ObjectReferenceResolver.YamlPathKey);
            resolved = ScriptableObjectAsset.FromGuidOrPath(guid, path, projectRoot);
            return true;
        }

        if (typeof(ScriptableObject).IsAssignableFrom(targetType))
        {
            string? guid = ReadDictString(rawDict, ObjectReferenceResolver.YamlAssetKey) ?? ReadDictString(rawDict, ObjectReferenceResolver.YamlPrefabKey);
            string? path = ReadDictString(rawDict, ObjectReferenceResolver.YamlPathKey);
            ScriptableObjectAsset? asset = ScriptableObjectAsset.FromGuidOrPath(guid, path, projectRoot);
            if (asset is null)
            {
                return true;
            }

            ScriptableObject? loaded = asset.Load();
            resolved = loaded is not null && targetType.IsInstanceOfType(loaded) ? loaded : null;
            return true;
        }

        if (targetType == typeof(AnimationClip)
            || targetType == typeof(AnimatorController)
            || targetType == typeof(Avatar))
        {
            string? guid = ReadDictString(rawDict, ObjectReferenceResolver.YamlAssetKey) ?? ReadDictString(rawDict, ObjectReferenceResolver.YamlPrefabKey);
            string? path = ReadDictString(rawDict, ObjectReferenceResolver.YamlPathKey);
            resolved = ObjectReferenceLookup.LoadAnimationAsset(targetType, guid, path, projectRoot);
            return true;
        }

        if (targetType == typeof(Skeleton))
        {
            resolved = SkeletonFromYaml(rawDict, objectsByGuid, objectsByLocalId);
            return true;
        }

        if (!ObjectReferenceResolver.IsSceneObjectReferenceType(targetType))
        {
            return false;
        }

        string? objectKey = ReadDictString(rawDict, ObjectReferenceResolver.YamlObjectKey);
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return true;
        }

        GameObject? targetObject = null;
        if (Guid.TryParse(objectKey, out Guid guidId) && objectsByGuid is not null)
        {
            objectsByGuid.TryGetValue(guidId, out targetObject);
        }
        else if (int.TryParse(objectKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int localId)
                 && objectsByLocalId is not null)
        {
            objectsByLocalId.TryGetValue(localId, out targetObject);
        }

        if (targetObject is null)
        {
            return true;
        }

        string? componentName = ReadDictString(rawDict, ObjectReferenceResolver.YamlComponentKey);
        int index = 0;
        if (ReadDictString(rawDict, ObjectReferenceResolver.YamlIndexKey) is { } indexText
            && int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            index = parsed;
        }

        ObjectReferenceLookup.TryExtractTargetFromGameObject(targetType, targetObject, componentName, index, out resolved);
        return true;
    }


    /// <summary>
    /// The YAML shape of an animation asset link: the file's guid and path, plus the type name so a hand edit
    /// says what it points at. A value with no file has no link — see <c>docs/animation.md</c> §6.
    /// </summary>
    internal static Dictionary<string, object>? AnimationAssetDictionary(
        string assetGuid,
        string assetPath,
        string typeName,
        string? projectRoot)
    {
        string guid = assetGuid ?? string.Empty;
        string path = assetPath ?? string.Empty;

        if (string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(path))
        {
            string? existing = ObjectReferenceLookup.ResolveExistingFile(path, projectRoot);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                guid = AssetMeta.GetOrCreate(existing);
            }
        }

        if (string.IsNullOrWhiteSpace(guid) && string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        Dictionary<string, object> map = [];
        if (!string.IsNullOrWhiteSpace(guid))
        {
            map[ObjectReferenceResolver.YamlAssetKey] = guid;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            map[ObjectReferenceResolver.YamlPathKey] = path;
        }

        map[ObjectReferenceResolver.YamlTypeKey] = typeName;

        return map;
    }

    /// <summary>
    /// The YAML shape of a skeleton link: its name and bind matrices inline, its bones and root by scene object
    /// id — the "bone lists serialize by the scene's own object Id" contract of <c>docs/animation.md</c> §6.
    /// </summary>
    internal static Dictionary<string, object> SkeletonToYaml(
        Skeleton skeleton,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds)
    {
        Dictionary<string, object> map = new()
        {
            [nameof(Skeleton.Name)] = skeleton.Name
        };

        if (skeleton.RootBone is { } root)
        {
            map[nameof(Skeleton.RootBone)] = ToYamlDictionary(root, prefabLocalIds, null)!;
        }

        List<Dictionary<string, object>> bones = [];
        foreach (GameObject bone in skeleton.Bones)
        {
            bones.Add(ToYamlDictionary(bone, prefabLocalIds, null)!);
        }

        map[nameof(Skeleton.Bones)] = bones;

        List<float[]> bindPoseInverses = [];
        foreach (Matrix4x4 matrix in skeleton.BindPoseInverses)
        {
            bindPoseInverses.Add(
            [
                matrix.M11, matrix.M12, matrix.M13, matrix.M14,
                matrix.M21, matrix.M22, matrix.M23, matrix.M24,
                matrix.M31, matrix.M32, matrix.M33, matrix.M34,
                matrix.M41, matrix.M42, matrix.M43, matrix.M44
            ]);
        }

        map[nameof(Skeleton.BindPoseInverses)] = bindPoseInverses;

        return map;
    }

    /// <summary>Rebuilds a skeleton from its YAML shape: bones by object id, bind matrices inline.</summary>
    internal static Skeleton? SkeletonFromYaml(
        IDictionary<object, object> rawDict,
        IReadOnlyDictionary<Guid, GameObject>? objectsByGuid,
        IReadOnlyDictionary<int, GameObject>? objectsByLocalId)
    {
        if (ReadDictValue(rawDict, nameof(Skeleton.Bones)) is not IReadOnlyList<object> boneValues
            || ReadDictValue(rawDict, nameof(Skeleton.BindPoseInverses)) is not IReadOnlyList<object> inverseValues
            || boneValues.Count != inverseValues.Count)
        {
            return null;
        }

        Skeleton skeleton = new()
        {
            Name = ReadDictString(rawDict, nameof(Skeleton.Name)) ?? "Skeleton"
        };

        for (int index = 0; index < boneValues.Count; index++)
        {
            if (boneValues[index] is not IDictionary<object, object> boneDict
                || !TryFindObject(ReadDictString(boneDict, ObjectReferenceResolver.YamlObjectKey), objectsByGuid, objectsByLocalId, out GameObject? bone)
                || bone is null
                || !TryReadMatrix(inverseValues[index], out Matrix4x4 bindPoseInverse))
            {
                return null;
            }

            skeleton.AddBone(bone, bindPoseInverse);
        }

        if (ReadDictValue(rawDict, nameof(Skeleton.RootBone)) is IDictionary<object, object> rootDict
            && TryFindObject(ReadDictString(rootDict, ObjectReferenceResolver.YamlObjectKey), objectsByGuid, objectsByLocalId, out GameObject? root)
            && root is not null)
        {
            skeleton.RootBone = root;
        }

        return skeleton;
    }

    internal static bool TryFindObject(
        string? objectKey,
        IReadOnlyDictionary<Guid, GameObject>? objectsByGuid,
        IReadOnlyDictionary<int, GameObject>? objectsByLocalId,
        out GameObject? found)
    {
        found = null;

        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return false;
        }

        if (Guid.TryParse(objectKey, out Guid guidId) && objectsByGuid is not null)
        {
            objectsByGuid.TryGetValue(guidId, out found);
        }
        else if (int.TryParse(objectKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int localId)
                 && objectsByLocalId is not null)
        {
            objectsByLocalId.TryGetValue(localId, out found);
        }

        return found is not null;
    }

    /// <summary>One bind-pose inverse: a YAML sequence of 16 floats in M11..M44 order.</summary>
    internal static bool TryReadMatrix(object? value, out Matrix4x4 matrix)
    {
        matrix = default;

        if (value is not IReadOnlyList<object> values || values.Count != 16)
        {
            return false;
        }

        float[] floats = new float[16];
        for (int index = 0; index < 16; index++)
        {
            if (values[index] is null or not IConvertible)
            {
                return false;
            }

            floats[index] = Convert.ToSingle(values[index], CultureInfo.InvariantCulture);
        }

        matrix = new Matrix4x4(
            floats[0], floats[1], floats[2], floats[3],
            floats[4], floats[5], floats[6], floats[7],
            floats[8], floats[9], floats[10], floats[11],
            floats[12], floats[13], floats[14], floats[15]);

        return true;
    }

    internal static object? ReadDictValue(IDictionary<object, object> dict, string key)
    {
        foreach (KeyValuePair<object, object> kvp in dict)
        {
            if (string.Equals(kvp.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value;
            }
        }

        return null;
    }

    internal static string? ReadDictString(IDictionary<object, object> dict, string key)
    {
        foreach (KeyValuePair<object, object> kvp in dict)
        {
            if (string.Equals(kvp.Key?.ToString(), key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value?.ToString();
            }
        }

        return null;
    }
    internal static object FormatObjectIdentity(
        GameObject target,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds)
    {
        if (prefabLocalIds is not null && prefabLocalIds.TryGetValue(target, out int localId))
        {
            return localId;
        }

        return target.Id.ToString("D");
    }
}
