using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

internal static class ObjectReferenceChoices
{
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
                        tokens.Add(ObjectReferenceTokens.FormatToken(asset));
                        labels.Add(ObjectReferenceTokens.FormatDisplayLabel(asset, targetType));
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

                        tokens.Add(ObjectReferenceTokens.FormatToken(asset));
                        labels.Add(ObjectReferenceTokens.FormatDisplayLabel(asset, targetType));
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
                        tokens.Add($"{ObjectReferenceResolver.AssetPrefix}{guid}|{file}|{targetType.Name}");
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
                tokens.Add(ObjectReferenceTokens.FormatToken(go));
                labels.Add(go.Name);
            }
            else if (targetType == typeof(Transform))
            {
                tokens.Add(ObjectReferenceTokens.FormatToken(go.Transform));
                labels.Add($"{go.Name} (Transform)");
            }
            else if (typeof(Component).IsAssignableFrom(targetType))
            {
                foreach (Component comp in go.Components)
                {
                    if (targetType.IsInstanceOfType(comp))
                    {
                        tokens.Add(ObjectReferenceTokens.FormatToken(comp));
                        labels.Add($"{go.Name} ({comp.GetType().Name})");
                    }
                }
            }
        }

        return (tokens, labels);
    }
}
