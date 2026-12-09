using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

internal static class ObjectReferenceTokens
{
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
                return $"{ObjectReferenceResolver.ObjectPrefix}{go.Id:D}";

            case Transform transform when transform.GameObject is { } owner:
                return $"{ObjectReferenceResolver.ObjectPrefix}{owner.Id:D}";

            case Component component when component.GameObject is { } owner:
            {
                int index = ObjectReferenceRemap.IndexOfSameType(owner, component);
                return index > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{ObjectReferenceResolver.ObjectPrefix}{owner.Id:D}:{component.GetType().Name}:{index}")
                    : $"{ObjectReferenceResolver.ObjectPrefix}{owner.Id:D}:{component.GetType().Name}";
            }

            case PrefabAsset prefab:
                return $"{ObjectReferenceResolver.PrefabPrefix}{prefab.AssetGuid}|{prefab.AssetPath}";

            case ScriptableObjectAsset asset:
                return $"{ObjectReferenceResolver.AssetPrefix}{asset.AssetGuid}|{asset.AssetPath}|{asset.TypeName}";

            case ScriptableObject data when data.IsAsset:
                return $"{ObjectReferenceResolver.AssetPrefix}{data.AssetGuid}|{data.AssetPath}|{data.GetType().Name}";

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

    /// <summary>The <c>asset:</c> token form of an animation asset link, or empty when the value has no file.</summary>
    internal static string AnimationAssetToken(string assetGuid, string assetPath, string typeName) =>
        string.IsNullOrWhiteSpace(assetGuid) && string.IsNullOrWhiteSpace(assetPath)
            ? string.Empty
            : $"{ObjectReferenceResolver.AssetPrefix}{assetGuid}|{assetPath}|{typeName}";

    internal static string AnimationAssetLabel(string name, string assetPath) =>
        !string.IsNullOrWhiteSpace(assetPath) ? $"{name} ({assetPath})" : name;
}
