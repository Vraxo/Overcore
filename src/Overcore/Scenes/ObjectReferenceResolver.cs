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
public static class ObjectReferenceResolver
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

    /// <summary>
    /// Formats a live reference value into a deterministic token used by snapshots, undo commands, play-mode
    /// capture/restore, and prefab override diffs. Empty string means <c>null</c> (<c>None</c>).
    /// </summary>
    public static string FormatToken(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;

            case GameObject go:
                return $"{ObjectPrefix}{go.Id:D}";

            case Transform transform when transform.GameObject is { } owner:
                return $"{ObjectPrefix}{owner.Id:D}";

            case Component component when component.GameObject is { } owner:
            {
                int index = IndexOfSameType(owner, component);
                return index > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{ObjectPrefix}{owner.Id:D}:{component.GetType().Name}:{index}")
                    : $"{ObjectPrefix}{owner.Id:D}:{component.GetType().Name}";
            }

            case PrefabAsset prefab:
                return $"{PrefabPrefix}{prefab.AssetGuid}|{prefab.AssetPath}";

            case ScriptableObjectAsset asset:
                return $"{AssetPrefix}{asset.AssetGuid}|{asset.AssetPath}|{asset.TypeName}";

            case ScriptableObject data when data.IsAsset:
                return $"{AssetPrefix}{data.AssetGuid}|{data.AssetPath}|{data.GetType().Name}";

            case AnimationClip clip:
                return AnimationAssetToken(clip.AssetGuid, clip.AssetPath, nameof(AnimationClip));

            case AnimatorController controller:
                return AnimationAssetToken(controller.AssetGuid, controller.AssetPath, nameof(AnimatorController));

            case Avatar avatar:
                return AnimationAssetToken(avatar.AssetGuid, avatar.AssetPath, nameof(Avatar));

            case Skeleton skeleton:
                return $"skeleton:{skeleton.Name}";

            default:
                return string.Empty;
        }
    }

    /// <summary>Human-readable label for an assigned reference or <c>None (&lt;TypeName&gt;)</c> when unassigned.</summary>
    public static string FormatDisplayLabel(object? value, Type declaredType)
    {
        ArgumentNullException.ThrowIfNull(declaredType);

        return value switch
        {
            GameObject go => go.Name,
            Transform { GameObject: { } owner } => $"{owner.Name} (Transform)",
            Component { GameObject: { } owner } component => $"{owner.Name} ({component.GetType().Name})",
            PrefabAsset prefab => !string.IsNullOrWhiteSpace(prefab.AssetPath)
                ? $"{prefab.Name} ({prefab.AssetPath})"
                : prefab.Name,
            ScriptableObjectAsset asset => !string.IsNullOrWhiteSpace(asset.AssetPath)
                ? $"{asset.Name} ({asset.AssetPath})"
                : asset.Name,
            ScriptableObject data => !string.IsNullOrWhiteSpace(data.AssetPath)
                ? $"{data.Name} ({data.AssetPath})"
                : data.Name,
            AnimationClip clip => AnimationAssetLabel(clip.Name, clip.AssetPath),
            AnimatorController controller => AnimationAssetLabel(controller.Name, controller.AssetPath),
            Avatar avatar => AnimationAssetLabel(avatar.Name, avatar.AssetPath),
            Skeleton skeleton => $"{skeleton.Name} (Skeleton)",
            _ => $"None ({declaredType.Name})"
        };
    }

    /// <summary>
    /// Resolves a string token (or bare GUID / prefab path) against <paramref name="candidates"/> and/or
    /// <paramref name="projectRoot"/> into an instance assignable to <paramref name="targetType"/>.
    /// </summary>
    public static bool TryResolveToken(
        Type targetType,
        string? text,
        IEnumerable<GameObject>? candidates,
        string? projectRoot,
        out object? resolved,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(targetType);

        resolved = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), "null", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string trimmed = text.Trim();

        if (targetType == typeof(PrefabAsset))
        {
            if (trimmed.StartsWith(PrefabPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[PrefabPrefix.Length..];
                int pipe = payload.IndexOf('|');
                string guid = pipe >= 0 ? payload[..pipe] : payload;
                string path = pipe >= 0 ? payload[(pipe + 1)..] : string.Empty;

                PrefabAsset? asset = PrefabAsset.FromGuidOrPath(guid, path, projectRoot);
                if (asset is null)
                {
                    error = $"expected a prefab reference, got '{text}'";
                    return false;
                }

                resolved = asset;
                return true;
            }

            if (trimmed.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                resolved = PrefabAsset.FromPath(trimmed, projectRoot);
                return true;
            }

            error = $"expected a prefab reference for {targetType.Name}, got '{text}'";
            return false;
        }

        if (targetType == typeof(ScriptableObjectAsset))
        {
            if (trimmed.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[AssetPrefix.Length..];
                string[] assetParts = payload.Split('|');
                string guid = assetParts.Length >= 1 ? assetParts[0] : string.Empty;
                string path = assetParts.Length >= 2 ? assetParts[1] : string.Empty;

                ScriptableObjectAsset? asset = ScriptableObjectAsset.FromGuidOrPath(guid, path, projectRoot);
                if (asset is null)
                {
                    error = $"expected a data asset reference, got '{text}'";
                    return false;
                }

                resolved = asset;
                return true;
            }

            if (trimmed.EndsWith(ScriptableObjectAsset.Extension, StringComparison.OrdinalIgnoreCase))
            {
                resolved = ScriptableObjectAsset.FromPath(trimmed, projectRoot);
                return true;
            }

            error = $"expected a data asset reference for {targetType.Name}, got '{text}'";
            return false;
        }

        if (typeof(ScriptableObject).IsAssignableFrom(targetType))
        {
            if (trimmed.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[AssetPrefix.Length..];
                string[] assetParts = payload.Split('|');
                string guid = assetParts.Length >= 1 ? assetParts[0] : string.Empty;
                string path = assetParts.Length >= 2 ? assetParts[1] : string.Empty;

                ScriptableObjectAsset? asset = ScriptableObjectAsset.FromGuidOrPath(guid, path, projectRoot);
                if (asset is null)
                {
                    error = $"expected a data asset reference, got '{text}'";
                    return false;
                }

                ScriptableObject? loaded = asset.Load();
                if (loaded is null)
                {
                    error = $"could not load data asset '{path}'";
                    return false;
                }

                if (!targetType.IsInstanceOfType(loaded))
                {
                    error = $"'{loaded.Name}' is a {loaded.GetType().Name}, not a {targetType.Name}";
                    return false;
                }

                resolved = loaded;
                return true;
            }

            if (trimmed.EndsWith(ScriptableObjectAsset.Extension, StringComparison.OrdinalIgnoreCase))
            {
                ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(trimmed, projectRoot);
                ScriptableObject? loaded = asset.Load();
                if (loaded is null || !targetType.IsInstanceOfType(loaded))
                {
                    error = $"could not load a {targetType.Name} from '{text}'";
                    return false;
                }

                resolved = loaded;
                return true;
            }

            error = $"expected a data asset reference for {targetType.Name}, got '{text}'";
            return false;
        }

        if (targetType == typeof(AnimationClip)
            || targetType == typeof(AnimatorController)
            || targetType == typeof(Avatar))
        {
            if (trimmed.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[AssetPrefix.Length..];
                string[] assetParts = payload.Split('|');
                string guid = assetParts.Length >= 1 ? assetParts[0] : string.Empty;
                string path = assetParts.Length >= 2 ? assetParts[1] : string.Empty;

                resolved = LoadAnimationAsset(targetType, guid, path, projectRoot);
                return true;
            }

            // A bare path: the file itself is the reference.
            resolved = LoadAnimationAsset(targetType, null, trimmed, projectRoot);
            return true;
        }

        if (!IsSceneObjectReferenceType(targetType))
        {
            error = $"unsupported reference type {targetType.Name}";
            return false;
        }

        string body = trimmed.StartsWith(ObjectPrefix, StringComparison.Ordinal)
            ? trimmed[ObjectPrefix.Length..]
            : trimmed;

        string[] parts = body.Split(':');
        if (parts.Length == 0 || !Guid.TryParse(parts[0], out Guid objectId))
        {
            error = $"expected an object reference GUID for {targetType.Name}, got '{text}'";
            return false;
        }

        string? componentTypeName = parts.Length >= 2 && parts[1].Length > 0 ? parts[1] : null;
        int index = parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedIdx)
            ? parsedIdx
            : 0;

        GameObject? targetObject = FindGameObject(objectId, candidates);
        if (targetObject is null)
        {
            // Missing scene target (e.g. referenced object was deleted or belongs to an unloaded scene):
            // leave unassigned without failing hard when restoring, unless no candidates exist at all.
            if (candidates is null)
            {
                error = $"no scene context available to resolve '{text}'";
                return false;
            }

            error = $"object '{objectId}' is not in the scene";
            return false;
        }

        if (!TryExtractTargetFromGameObject(targetType, targetObject, componentTypeName, index, out resolved))
        {
            error = $"'{targetObject.Name}' has no {targetType.Name} component";
            return false;
        }

        return true;
    }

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
                    [YamlObjectKey] = FormatObjectIdentity(go, prefabLocalIds)
                };

            case Transform { GameObject: { } owner }:
                return new Dictionary<string, object>
                {
                    [YamlObjectKey] = FormatObjectIdentity(owner, prefabLocalIds),
                    [YamlComponentKey] = nameof(Transform)
                };

            case Component { GameObject: { } owner } component:
            {
                Dictionary<string, object> map = new()
                {
                    [YamlObjectKey] = FormatObjectIdentity(owner, prefabLocalIds),
                    [YamlComponentKey] = component.GetType().Name
                };

                int index = IndexOfSameType(owner, component);
                if (index > 0)
                {
                    map[YamlIndexKey] = index;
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
                    map[YamlPrefabKey] = guid;
                }

                if (!string.IsNullOrWhiteSpace(path))
                {
                    map[YamlPathKey] = path;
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
                    map[YamlAssetKey] = guid;
                }

                if (!string.IsNullOrWhiteSpace(path))
                {
                    map[YamlPathKey] = path;
                }

                if (!string.IsNullOrWhiteSpace(asset.TypeName))
                {
                    map[YamlTypeKey] = asset.TypeName;
                }

                return map.Count > 0 ? map : null;
            }

            case ScriptableObject data when data.IsAsset:
            {
                Dictionary<string, object> map = [];
                if (!string.IsNullOrWhiteSpace(data.AssetGuid))
                {
                    map[YamlAssetKey] = data.AssetGuid;
                }

                if (!string.IsNullOrWhiteSpace(data.AssetPath))
                {
                    map[YamlPathKey] = data.AssetPath;
                }

                map[YamlTypeKey] = data.GetType().Name;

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

            IEnumerable<GameObject>? allObjects = EnumerateDistinctObjects(objectsByGuid, objectsByLocalId);
            if (TryResolveToken(targetType, scalar, allObjects, projectRoot, out resolved, out _))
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
            string? guid = ReadDictString(rawDict, YamlPrefabKey);
            string? path = ReadDictString(rawDict, YamlPathKey);
            resolved = PrefabAsset.FromGuidOrPath(guid, path, projectRoot);
            return true;
        }

        if (targetType == typeof(ScriptableObjectAsset))
        {
            string? guid = ReadDictString(rawDict, YamlAssetKey) ?? ReadDictString(rawDict, YamlPrefabKey);
            string? path = ReadDictString(rawDict, YamlPathKey);
            resolved = ScriptableObjectAsset.FromGuidOrPath(guid, path, projectRoot);
            return true;
        }

        if (typeof(ScriptableObject).IsAssignableFrom(targetType))
        {
            string? guid = ReadDictString(rawDict, YamlAssetKey) ?? ReadDictString(rawDict, YamlPrefabKey);
            string? path = ReadDictString(rawDict, YamlPathKey);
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
            string? guid = ReadDictString(rawDict, YamlAssetKey) ?? ReadDictString(rawDict, YamlPrefabKey);
            string? path = ReadDictString(rawDict, YamlPathKey);
            resolved = LoadAnimationAsset(targetType, guid, path, projectRoot);
            return true;
        }

        if (targetType == typeof(Skeleton))
        {
            resolved = SkeletonFromYaml(rawDict, objectsByGuid, objectsByLocalId);
            return true;
        }

        if (!IsSceneObjectReferenceType(targetType))
        {
            return false;
        }

        string? objectKey = ReadDictString(rawDict, YamlObjectKey);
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

        string? componentName = ReadDictString(rawDict, YamlComponentKey);
        int index = 0;
        if (ReadDictString(rawDict, YamlIndexKey) is { } indexText
            && int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            index = parsed;
        }

        TryExtractTargetFromGameObject(targetType, targetObject, componentName, index, out resolved);
        return true;
    }

    /// <summary>The <c>asset:</c> token form of an animation asset link, or empty when the value has no file.</summary>
    private static string AnimationAssetToken(string assetGuid, string assetPath, string typeName) =>
        string.IsNullOrWhiteSpace(assetGuid) && string.IsNullOrWhiteSpace(assetPath)
            ? string.Empty
            : $"{AssetPrefix}{assetGuid}|{assetPath}|{typeName}";

    private static string AnimationAssetLabel(string name, string assetPath) =>
        !string.IsNullOrWhiteSpace(assetPath) ? $"{name} ({assetPath})" : name;

    /// <summary>
    /// The YAML shape of an animation asset link: the file's guid and path, plus the type name so a hand edit
    /// says what it points at. A value with no file has no link — see <c>docs/animation.md</c> §6.
    /// </summary>
    private static Dictionary<string, object>? AnimationAssetDictionary(
        string assetGuid,
        string assetPath,
        string typeName,
        string? projectRoot)
    {
        string guid = assetGuid ?? string.Empty;
        string path = assetPath ?? string.Empty;

        if (string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(path))
        {
            string? existing = ResolveExistingFile(path, projectRoot);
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
            map[YamlAssetKey] = guid;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            map[YamlPathKey] = path;
        }

        map[YamlTypeKey] = typeName;

        return map;
    }

    /// <summary>A file path that exists as written, or under the project root; null when neither does.</summary>
    private static string? ResolveExistingFile(string path, string? projectRoot)
    {
        if (File.Exists(path))
        {
            return path;
        }

        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            string combined = Path.Combine(projectRoot, path);
            if (File.Exists(combined))
            {
                return combined;
            }
        }

        return null;
    }

    /// <summary>
    /// The YAML shape of a skeleton link: its name and bind matrices inline, its bones and root by scene object
    /// id — the "bone lists serialize by the scene's own object Id" contract of <c>docs/animation.md</c> §6.
    /// </summary>
    private static Dictionary<string, object> SkeletonToYaml(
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

    /// <summary>Loads an animation asset by guid (found under the project root) or path, stamping its identity.</summary>
    private static object? LoadAnimationAsset(Type targetType, string? guid, string? path, string? projectRoot)
    {
        string? filePath = null;

        if (!string.IsNullOrWhiteSpace(guid))
        {
            string root = !string.IsNullOrWhiteSpace(projectRoot)
                ? projectRoot
                : ProjectFiles.ProjectRoot ?? string.Empty;
            filePath = AssetMeta.FindByGuid(root, guid);
        }

        if (string.IsNullOrWhiteSpace(filePath) && !string.IsNullOrWhiteSpace(path))
        {
            filePath = ResolveExistingFile(path, projectRoot);
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        if (targetType == typeof(AnimationClip))
        {
            return AnimationClipAsset.Load(filePath);
        }

        if (targetType == typeof(AnimatorController))
        {
            return AnimatorControllerAsset.Load(filePath);
        }

        HumanDescription description = AvatarAsset.Load(filePath);
        AvatarBuildResult result = Avatar.BuildHumanAvatar(description, Path.GetFileNameWithoutExtension(filePath));

        if (result.Avatar is { } avatar)
        {
            avatar.AssetPath = filePath;
            avatar.AssetGuid = !string.IsNullOrWhiteSpace(guid)
                ? guid
                : AssetMeta.TryGet(filePath, out string found) ? found : string.Empty;
        }

        return result.Avatar;
    }

    /// <summary>Rebuilds a skeleton from its YAML shape: bones by object id, bind matrices inline.</summary>
    private static Skeleton? SkeletonFromYaml(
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
                || !TryFindObject(ReadDictString(boneDict, YamlObjectKey), objectsByGuid, objectsByLocalId, out GameObject? bone)
                || bone is null
                || !TryReadMatrix(inverseValues[index], out Matrix4x4 bindPoseInverse))
            {
                return null;
            }

            skeleton.AddBone(bone, bindPoseInverse);
        }

        if (ReadDictValue(rawDict, nameof(Skeleton.RootBone)) is IDictionary<object, object> rootDict
            && TryFindObject(ReadDictString(rootDict, YamlObjectKey), objectsByGuid, objectsByLocalId, out GameObject? root)
            && root is not null)
        {
            skeleton.RootBone = root;
        }

        return skeleton;
    }

    private static bool TryFindObject(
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
    private static bool TryReadMatrix(object? value, out Matrix4x4 matrix)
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

    private static object? ReadDictValue(IDictionary<object, object> dict, string key)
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

    /// <summary>
    /// Remaps any serialized scene-object references on cloned components so internal references within an
    /// instantiated hierarchy point at the corresponding cloned <see cref="GameObject"/> / <see cref="Transform"/> /
    /// <see cref="Component"/> rather than the original template, while external scene references remain intact.
    /// </summary>
    public static void RemapClonedHierarchy(IReadOnlyDictionary<GameObject, GameObject> originalToClone)
    {
        ArgumentNullException.ThrowIfNull(originalToClone);

        if (originalToClone.Count == 0)
        {
            return;
        }

        foreach ((_, GameObject cloneGo) in originalToClone)
        {
            foreach (Component cloneComp in cloneGo.Components)
            {
                RemapComponentReferences(cloneComp, originalToClone);
            }
        }
    }

    /// <summary>
    /// Collects candidate <c>(Token, Label)</c> options for an inspector picker targeting <paramref name="targetType"/>.
    /// </summary>
    public static (IReadOnlyList<string> Tokens, IReadOnlyList<string> Labels) BuildChoices(
        Type targetType,
        IEnumerable<GameObject>? sceneObjects,
        string? projectRoot)
    {
        ArgumentNullException.ThrowIfNull(targetType);

        List<string> tokens = [string.Empty];
        List<string> labels = [$"None ({targetType.Name})"];

        if (targetType == typeof(PrefabAsset))
        {
            string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*.prefab", SearchOption.AllDirectories)
                                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        PrefabAsset asset = PrefabAsset.FromPath(file, root);
                        tokens.Add(FormatToken(asset));
                        labels.Add(FormatDisplayLabel(asset, targetType));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unreadable directory: leave None only.
                }
            }

            return (tokens, labels);
        }

        if (targetType == typeof(ScriptableObjectAsset) || typeof(ScriptableObject).IsAssignableFrom(targetType))
        {
            string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*" + ScriptableObjectAsset.Extension, SearchOption.AllDirectories)
                                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(file, root);

                        // A typed field only offers assets of a compatible type; the handle offers everything.
                        if (targetType != typeof(ScriptableObjectAsset))
                        {
                            if (!string.IsNullOrWhiteSpace(asset.TypeName)
                                && ScriptableObjectRegistry.TryGet(asset.TypeName, out Type? assetType)
                                && assetType is not null
                                && !targetType.IsAssignableFrom(assetType))
                            {
                                continue;
                            }
                        }

                        tokens.Add(FormatToken(asset));
                        labels.Add(FormatDisplayLabel(asset, targetType));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unreadable directory: leave None only.
                }
            }

            return (tokens, labels);
        }

        if (targetType == typeof(AnimationClip)
            || targetType == typeof(AnimatorController)
            || targetType == typeof(Avatar))
        {
            string extension = targetType == typeof(AnimationClip)
                ? ".anim"
                : targetType == typeof(AnimatorController) ? ".controller" : ".avatar";
            string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;

            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*" + extension, SearchOption.AllDirectories)
                                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        string guid = AssetMeta.TryGet(file, out string found) ? found : string.Empty;
                        tokens.Add($"{AssetPrefix}{guid}|{file}|{targetType.Name}");
                        labels.Add(Path.GetFileName(file));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unreadable directory: leave None only.
                }
            }

            return (tokens, labels);
        }

        if (sceneObjects is null)
        {
            return (tokens, labels);
        }

        foreach (GameObject go in sceneObjects)
        {
            if (targetType == typeof(GameObject))
            {
                tokens.Add(FormatToken(go));
                labels.Add(go.Name);
            }
            else if (targetType == typeof(Transform))
            {
                tokens.Add(FormatToken(go.Transform));
                labels.Add($"{go.Name} (Transform)");
            }
            else if (typeof(Component).IsAssignableFrom(targetType))
            {
                foreach (Component comp in go.Components)
                {
                    if (targetType.IsInstanceOfType(comp))
                    {
                        tokens.Add(FormatToken(comp));
                        labels.Add($"{go.Name} ({comp.GetType().Name})");
                    }
                }
            }
        }

        return (tokens, labels);
    }

    /// <summary>
    /// Extracts an assignable value of <paramref name="targetType"/> from a dropped <see cref="GameObject"/>
    /// (for example when dragging a hierarchy node onto a <c>Transform</c>, <c>Light</c>, or <c>Script</c> field).
    /// </summary>
    public static bool TryExtractTargetFromGameObject(
        Type targetType,
        GameObject targetObject,
        string? preferredComponentTypeName,
        int index,
        out object? resolved)
    {
        resolved = null;

        if (targetType == typeof(GameObject))
        {
            resolved = targetObject;
            return true;
        }

        if (targetType == typeof(Transform))
        {
            resolved = targetObject.Transform;
            return true;
        }

        if (typeof(Component).IsAssignableFrom(targetType))
        {
            List<Component> matches = targetObject.Components
                .Where(comp => targetType.IsInstanceOfType(comp)
                    && (string.IsNullOrWhiteSpace(preferredComponentTypeName)
                        || string.Equals(comp.GetType().Name, preferredComponentTypeName, StringComparison.Ordinal)))
                .ToList();

            if (matches.Count == 0 && !string.IsNullOrWhiteSpace(preferredComponentTypeName))
            {
                // Fallback if a base type or renamed subclass still matches targetType.
                matches = targetObject.Components.Where(targetType.IsInstanceOfType).ToList();
            }

            if (matches.Count == 0)
            {
                return false;
            }

            int clamped = Math.Clamp(index, 0, matches.Count - 1);
            resolved = matches[clamped];
            return true;
        }

        return false;
    }

    private static void RemapComponentReferences(
        Component cloneComponent,
        IReadOnlyDictionary<GameObject, GameObject> originalToClone)
    {
        PropertyInfo[] properties = cloneComponent.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (PropertyInfo prop in properties)
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (prop.GetCustomAttribute<HideInInspectorAttribute>() is not null)
            {
                continue;
            }

            if (!IsSceneObjectReferenceType(prop.PropertyType))
            {
                continue;
            }

            object? current = prop.GetValue(cloneComponent);
            if (current is null)
            {
                continue;
            }

            switch (current)
            {
                case GameObject origGo when originalToClone.TryGetValue(origGo, out GameObject? mappedGo):
                    prop.SetValue(cloneComponent, mappedGo);
                    break;

                case Transform { GameObject: { } origTransformOwner }
                    when originalToClone.TryGetValue(origTransformOwner, out GameObject? mappedTransformOwner):
                    prop.SetValue(cloneComponent, mappedTransformOwner.Transform);
                    break;

                case Component { GameObject: { } origCompOwner } origComp
                    when originalToClone.TryGetValue(origCompOwner, out GameObject? mappedCompOwner):
                {
                    int idx = IndexOfSameType(origCompOwner, origComp);
                    if (TryExtractTargetFromGameObject(
                            prop.PropertyType,
                            mappedCompOwner,
                            origComp.GetType().Name,
                            idx,
                            out object? mappedComp)
                        && mappedComp is not null)
                    {
                        prop.SetValue(cloneComponent, mappedComp);
                    }

                    break;
                }
            }
        }
    }

    private static int IndexOfSameType(GameObject owner, Component target)
    {
        int index = 0;
        Type exactType = target.GetType();

        foreach (Component comp in owner.Components)
        {
            if (ReferenceEquals(comp, target))
            {
                return index;
            }

            if (comp.GetType() == exactType)
            {
                index++;
            }
        }

        return 0;
    }

    private static object FormatObjectIdentity(
        GameObject target,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds)
    {
        if (prefabLocalIds is not null && prefabLocalIds.TryGetValue(target, out int localId))
        {
            return localId;
        }

        return target.Id.ToString("D");
    }

    private static GameObject? FindGameObject(Guid id, IEnumerable<GameObject>? candidates)
    {
        if (candidates is not null)
        {
            foreach (GameObject go in candidates)
            {
                if (go.Id == id)
                {
                    return go;
                }
            }
        }

        if (Scene.Active is { } active)
        {
            foreach (GameObject go in active.GameObjects)
            {
                if (go.Id == id)
                {
                    return go;
                }
            }
        }

        return null;
    }

    private static IEnumerable<GameObject>? EnumerateDistinctObjects(
        IReadOnlyDictionary<Guid, GameObject>? byGuid,
        IReadOnlyDictionary<int, GameObject>? byLocalId)
    {
        if (byGuid is null && byLocalId is null)
        {
            return Scene.Active?.GameObjects;
        }

        HashSet<GameObject> set = [];
        if (byGuid is not null)
        {
            foreach (GameObject go in byGuid.Values)
            {
                set.Add(go);
            }
        }

        if (byLocalId is not null)
        {
            foreach (GameObject go in byLocalId.Values)
            {
                set.Add(go);
            }
        }

        return set;
    }

    private static string? ReadDictString(IDictionary<object, object> dict, string key)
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
}
