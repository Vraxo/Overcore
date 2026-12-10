using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Serialization;
using OvercoreEditor.Undo;
using ImGuiNET;
using System.Numerics;
using System.Reflection;

namespace OvercoreEditor.Inspectors;

/// <summary>
/// An object-reference property: its combo box, the payloads it accepts, and the object it resolves to.
/// </summary>
internal sealed class ObjectReferenceField
{
    /// <summary>The combo, its drop target and the resolved object it reports back.</summary>
    internal bool DrawComponent(
        Type targetType,
        object? currentValue,
        IEnumerable<GameObject>? sceneObjects,
        string? projectRoot,
        Action<object?> apply)
    {

        (IReadOnlyList<string> tokens, IReadOnlyList<string> labels) =
            ObjectReferenceResolver.BuildChoices(targetType, sceneObjects, projectRoot);

        string currentToken = ObjectReferenceResolver.FormatToken(currentValue);
        string currentLabel = ObjectReferenceResolver.FormatDisplayLabel(currentValue, targetType);

        int selectedIndex = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (string.Equals(tokens[i], currentToken, StringComparison.Ordinal))
            {
                selectedIndex = i;
                break;
            }
        }

        bool changed = false;
        string preview = selectedIndex > 0 ? labels[selectedIndex] : currentLabel;

        if (ImGui.BeginCombo("##ref", preview))
        {
            for (int i = 0; i < labels.Count; i++)
            {
                bool isSelected = i == selectedIndex;
                if (ImGui.Selectable(labels[i], isSelected))
                {
                    if (ObjectReferenceResolver.TryResolveToken(
                            targetType,
                            tokens[i],
                            sceneObjects,
                            projectRoot,
                            out object? resolved,
                            out _))
                    {
                        apply(resolved);
                        changed = true;
                    }
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        if (ImGui.BeginDragDropTarget())
        {
            changed |= TryAcceptDrop(targetType, sceneObjects, projectRoot, apply);
            ImGui.EndDragDropTarget();
        }

        return changed;
    }

    private static unsafe bool TryAcceptDrop(
        Type targetType,
        IEnumerable<GameObject>? sceneObjects,
        string? projectRoot,
        Action<object?> apply)
    {
        if (targetType == typeof(PrefabAsset))
        {
            var payload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.Prefab);
            if (payload.NativePtr != null)
            {
                string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    apply(PrefabAsset.FromPath(path, projectRoot));
                    return true;
                }
            }

            return false;
        }

        if (targetType == typeof(ScriptableObjectAsset) || typeof(ScriptableObject).IsAssignableFrom(targetType))
        {
            var payload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.Asset);
            if (payload.NativePtr != null)
            {
                string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    if (targetType == typeof(ScriptableObjectAsset))
                    {
                        apply(ScriptableObjectAsset.FromPath(path, projectRoot));
                        return true;
                    }

                    ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(path, projectRoot);
                    if (asset.Load() is { } loaded && targetType.IsInstanceOfType(loaded))
                    {
                        apply(loaded);
                        return true;
                    }
                }
            }

            return false;
        }

        var goPayload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.GameObjectId);
        if (goPayload.NativePtr != null)
        {
            string idText = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(goPayload.Data) ?? string.Empty;
            if (Guid.TryParse(idText, out Guid objectId) && sceneObjects is not null)
            {
                GameObject? targetGo = sceneObjects.FirstOrDefault(go => go.Id == objectId);
                if (targetGo is not null
                    && ObjectReferenceResolver.TryExtractTargetFromGameObject(targetType, targetGo, null, 0, out object? extracted))
                {
                    apply(extracted);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The asset variant of the combo: project assets only, no scene objects.</summary>
    internal bool DrawAsset(
        Type targetType,
        object? currentValue,
        string? projectRoot,
        Action<object?> apply)
    {

        (IReadOnlyList<string> tokens, IReadOnlyList<string> labels) =
            ObjectReferenceResolver.BuildChoices(targetType, sceneObjects: null, projectRoot);

        string currentToken = ObjectReferenceResolver.FormatToken(currentValue);
        string currentLabel = ObjectReferenceResolver.FormatDisplayLabel(currentValue, targetType);

        int selectedIndex = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (string.Equals(tokens[i], currentToken, StringComparison.Ordinal))
            {
                selectedIndex = i;
                break;
            }
        }

        bool changed = false;
        string preview = selectedIndex > 0 ? labels[selectedIndex] : currentLabel;

        if (ImGui.BeginCombo("##ref", preview))
        {
            for (int i = 0; i < labels.Count; i++)
            {
                bool isSelected = i == selectedIndex;
                if (ImGui.Selectable(labels[i], isSelected))
                {
                    if (ObjectReferenceResolver.TryResolveToken(
                            targetType,
                            tokens[i],
                            candidates: null,
                            projectRoot,
                            out object? resolved,
                            out _))
                    {
                        apply(resolved);
                        changed = true;
                    }
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.Asset);
            unsafe
            {
                if (payload.NativePtr != null)
                {
                    string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        if (targetType == typeof(ScriptableObjectAsset))
                        {
                            apply(ScriptableObjectAsset.FromPath(path, projectRoot));
                            changed = true;
                        }
                        else
                        {
                            ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(path, projectRoot);
                            if (handle.Load() is { } loaded && targetType.IsInstanceOfType(loaded))
                            {
                                apply(loaded);
                                changed = true;
                            }
                        }
                    }
                }
            }

            ImGui.EndDragDropTarget();
        }

        return changed;
    }
}
