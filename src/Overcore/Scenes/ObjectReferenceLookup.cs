using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

internal static class ObjectReferenceLookup
{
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
            if (trimmed.StartsWith(ObjectReferenceResolver.PrefabPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[ObjectReferenceResolver.PrefabPrefix.Length..];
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
            if (trimmed.StartsWith(ObjectReferenceResolver.AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[ObjectReferenceResolver.AssetPrefix.Length..];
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
            if (trimmed.StartsWith(ObjectReferenceResolver.AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[ObjectReferenceResolver.AssetPrefix.Length..];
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
            if (trimmed.StartsWith(ObjectReferenceResolver.AssetPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed[ObjectReferenceResolver.AssetPrefix.Length..];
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

        if (!ObjectReferenceResolver.IsSceneObjectReferenceType(targetType))
        {
            error = $"unsupported reference type {targetType.Name}";
            return false;
        }

        string body = trimmed.StartsWith(ObjectReferenceResolver.ObjectPrefix, StringComparison.Ordinal)
            ? trimmed[ObjectReferenceResolver.ObjectPrefix.Length..]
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

    /// <summary>Loads an animation asset by guid (found under the project root) or path, stamping its identity.</summary>
    internal static object? LoadAnimationAsset(Type targetType, string? guid, string? path, string? projectRoot)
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

    /// <summary>A file path that exists as written, or under the project root; null when neither does.</summary>
    internal static string? ResolveExistingFile(string path, string? projectRoot)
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

    internal static GameObject? FindGameObject(Guid id, IEnumerable<GameObject>? candidates)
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

    internal static IEnumerable<GameObject>? EnumerateDistinctObjects(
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
}
