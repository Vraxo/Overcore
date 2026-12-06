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

public sealed class PropertyDrawer
{
    private readonly Editor _editor;
    private readonly EditorTextureManager _textures;
    private readonly HistoryManager _history;

    public PropertyDrawer(Editor editor, EditorTextureManager textures, HistoryManager history)
    {
        _editor = editor;
        _textures = textures;
        _history = history;
    }

    public void Draw(Component component, PropertyInfo prop)
    {
        object currentValue = prop.GetValue(component) ?? CreateDefault(prop.PropertyType);
        bool changed = false;

        ImGui.PushID(prop.Name);

        if (prop.PropertyType == typeof(float))
        {
            changed = DrawFloat(component, prop, (float)currentValue);
        }
        else if (prop.PropertyType == typeof(int))
        {
            changed = DrawInt(component, prop, (int)currentValue);
        }
        else if (prop.PropertyType == typeof(bool))
        {
            changed = DrawBool(component, prop, (bool)currentValue);
        }
        else if (prop.PropertyType == typeof(string))
        {
            changed = DrawString(component, prop, (string)currentValue);
        }
        else if (prop.PropertyType.IsEnum)
        {
            changed = DrawEnum(component, prop, (Enum)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector2))
        {
            changed = DrawVector2(component, prop, (Vector2)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector3))
        {
            changed = DrawVector3(component, prop, (Vector3)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector4))
        {
            changed = DrawVector4(component, prop, (Vector4)currentValue);
        }
        else if (prop.PropertyType == typeof(LayerMask))
        {
            changed = DrawLayerMask(component, prop, (LayerMask)currentValue);
        }
        else if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
        {
            changed = DrawObjectReference(component, prop, currentValue);
        }
        else if (prop.PropertyType == typeof(float[]) || prop.PropertyType == typeof(List<float>))
        {
            changed = DrawNumbers(component, prop, currentValue);
        }
        else if (prop.PropertyType == typeof(ITexture))
        {
            changed = DrawTexture(component, prop, (ITexture)currentValue);
        }

        ImGui.PopID();

        if (changed && ImGui.IsItemDeactivatedAfterEdit())
        {
            RecordUndo(component, prop, currentValue);
        }
    }

    /// <summary>Draws one property of a data asset, for the asset inspector.</summary>
    public void Draw(ScriptableObject asset, PropertyInfo prop)
    {
        object currentValue = prop.GetValue(asset) ?? CreateDefault(prop.PropertyType);
        bool changed = false;

        ImGui.PushID(prop.Name);

        if (prop.PropertyType == typeof(float))
        {
            float value = (float)currentValue;
            var range = prop.GetCustomAttribute<RangeAttribute>();
            float newValue = value;
            changed = range != null
                ? ImGui.SliderFloat("##val", ref newValue, range.Min, range.Max)
                : ImGui.DragFloat("##val", ref newValue, 0.01f);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(int))
        {
            int newValue = (int)currentValue;
            changed = ImGui.DragInt("##val", ref newValue);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(bool))
        {
            bool newValue = (bool)currentValue;
            changed = ImGui.Checkbox("##val", ref newValue);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(string))
        {
            string newValue = (string)currentValue ?? "";
            changed = ImGui.InputText("##val", ref newValue, 256);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType.IsEnum)
        {
            var names = Enum.GetNames(prop.PropertyType);
            int index = Array.IndexOf(names, currentValue.ToString());
            changed = ImGui.Combo("##val", ref index, names, names.Length);
            if (changed)
            {
                prop.SetValue(asset, Enum.Parse(prop.PropertyType, names[index]));
            }
        }
        else if (prop.PropertyType == typeof(Vector2))
        {
            System.Numerics.Vector2 vec = (Vector2)currentValue;
            changed = ImGui.DragFloat2("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(Vector3))
        {
            bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
            System.Numerics.Vector3 vec = (Vector3)currentValue;
            changed = isColor
                ? ImGui.ColorEdit3("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
                : ImGui.DragFloat3("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(Vector4))
        {
            bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
            System.Numerics.Vector4 vec = (Vector4)currentValue;
            changed = isColor
                ? ImGui.ColorEdit4("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
                : ImGui.DragFloat4("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(LayerMask))
        {
            int raw = ((LayerMask)currentValue).Value;
            changed = ImGui.DragInt("##val", ref raw);
            if (changed)
            {
                prop.SetValue(asset, new LayerMask(raw));
            }
        }
        else if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
        {
            changed = DrawAssetObjectReference(asset, prop, currentValue);
        }
        else if (prop.PropertyType == typeof(float[]) || prop.PropertyType == typeof(List<float>))
        {
            changed = DrawAssetNumbers(asset, prop, currentValue);
        }

        ImGui.PopID();

        if (changed && ImGui.IsItemDeactivatedAfterEdit())
        {
            asset.OnValidate();
        }
    }

    private bool DrawFloat(Component component, PropertyInfo prop, float value)
    {
        var range = prop.GetCustomAttribute<RangeAttribute>();
        float newValue = value;

        bool changed = range != null
            ? ImGui.SliderFloat("##val", ref newValue, range.Min, range.Max)
            : ImGui.DragFloat("##val", ref newValue, 0.01f);

        if (changed)
        {
            prop.SetValue(component, newValue);
        }

        return changed;
    }

    private bool DrawInt(Component component, PropertyInfo prop, int value)
    {
        int newValue = value;
        bool changed = ImGui.DragInt("##val", ref newValue);
        if (changed)
        {
            prop.SetValue(component, newValue);
        }

        return changed;
    }

    private bool DrawBool(Component component, PropertyInfo prop, bool value)
    {
        bool newValue = value;
        bool changed = ImGui.Checkbox("##val", ref newValue);
        if (changed)
        {
            prop.SetValue(component, newValue);
        }

        return changed;
    }

    private bool DrawString(Component component, PropertyInfo prop, string value)
    {
        string newValue = value ?? "";
        bool changed = ImGui.InputText("##val", ref newValue, 256);

        if (changed)
        {
            prop.SetValue(component, newValue);

            if (prop.GetCustomAttribute<DragDropTargetAttribute>() is not null
                && prop.Name.EndsWith("Name"))
            {
                SyncResource(component, prop.Name, newValue);
            }
        }

        DrawDragDropTarget(component, prop);
        return changed;
    }

    private bool DrawEnum(Component component, PropertyInfo prop, Enum value)
    {
        var names = Enum.GetNames(value.GetType());
        int index = Array.IndexOf(names, value.ToString());

        bool changed = ImGui.Combo("##val", ref index, names, names.Length);
        if (changed)
        {
            prop.SetValue(component, Enum.Parse(value.GetType(), names[index]));
        }
        return changed;
    }

    private bool DrawVector2(Component component, PropertyInfo prop, Vector2 value)
    {
        System.Numerics.Vector2 vec = value;
        bool changed = ImGui.DragFloat2("##val", ref vec, 0.1f);
        if (changed)
        {
            prop.SetValue(component, vec);
        }

        return changed;
    }

    private bool DrawVector3(Component component, PropertyInfo prop, Vector3 value)
    {
        bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
        System.Numerics.Vector3 vec = value;

        bool changed = isColor
            ? ImGui.ColorEdit3("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
            : ImGui.DragFloat3("##val", ref vec, 0.1f);

        if (changed)
        {
            prop.SetValue(component, vec);
        }

        return changed;
    }

    private bool DrawVector4(Component component, PropertyInfo prop, Vector4 value)
    {
        bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
        System.Numerics.Vector4 vec = value;

        bool changed = isColor
            ? ImGui.ColorEdit4("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
            : ImGui.DragFloat4("##val", ref vec, 0.1f);

        if (changed)
        {
            prop.SetValue(component, vec);
        }

        return changed;
    }

    private bool DrawLayerMask(Component component, PropertyInfo prop, LayerMask value)
    {
        int raw = value.Value;
        bool changed = ImGui.DragInt("##val", ref raw);
        if (changed)
        {
            prop.SetValue(component, new LayerMask(raw));
        }

        return changed;
    }

    private bool DrawObjectReference(Component component, PropertyInfo prop, object? currentValue)
    {
        Type targetType = prop.PropertyType;
        string? projectRoot = _editor.ProjectManager.CurrentProject?.RootPath;
        IEnumerable<GameObject>? sceneObjects = _editor.SceneManager.ActiveScene?.GameObjects;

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
                        prop.SetValue(component, resolved);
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
            changed |= TryAcceptReferenceDrop(component, prop, targetType, sceneObjects, projectRoot);
            ImGui.EndDragDropTarget();
        }

        return changed;
    }

    private static unsafe bool TryAcceptReferenceDrop(
        Component component,
        PropertyInfo prop,
        Type targetType,
        IEnumerable<GameObject>? sceneObjects,
        string? projectRoot)
    {
        if (targetType == typeof(PrefabAsset))
        {
            var payload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.Prefab);
            if (payload.NativePtr != null)
            {
                string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    prop.SetValue(component, PrefabAsset.FromPath(path, projectRoot));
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
                        prop.SetValue(component, ScriptableObjectAsset.FromPath(path, projectRoot));
                        return true;
                    }

                    ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(path, projectRoot);
                    if (asset.Load() is { } loaded && targetType.IsInstanceOfType(loaded))
                    {
                        prop.SetValue(component, loaded);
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
                    prop.SetValue(component, extracted);
                    return true;
                }
            }
        }

        return false;
    }

    private bool DrawNumbers(Component component, PropertyInfo prop, object currentValue)
    {
        IEnumerable<float> elements = currentValue switch
        {
            float[] array => array,
            List<float> list => list,
            _ => []
        };

        string text = String.Join(", ", elements.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
        string newText = text;
        bool changed = ImGui.InputText("##val", ref newText, 256);
        if (changed)
        {
            string[] items = newText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            float[] values = new float[items.Length];
            bool ok = true;
            for (int i = 0; i < items.Length; i++)
            {
                if (!Single.TryParse(items[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                {
                    ok = false;
                    break;
                }
            }

            if (ok)
            {
                prop.SetValue(component, prop.PropertyType == typeof(List<float>) ? new List<float>(values) : values);
            }
        }

        return changed;
    }

    private bool DrawAssetNumbers(ScriptableObject asset, PropertyInfo prop, object currentValue)
    {
        IEnumerable<float> elements = currentValue switch
        {
            float[] array => array,
            List<float> list => list,
            _ => []
        };

        string text = String.Join(", ", elements.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
        string newText = text;
        bool changed = ImGui.InputText("##val", ref newText, 256);
        if (changed)
        {
            string[] items = newText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            float[] values = new float[items.Length];
            bool ok = true;
            for (int i = 0; i < items.Length; i++)
            {
                if (!Single.TryParse(items[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                {
                    ok = false;
                    break;
                }
            }

            if (ok)
            {
                prop.SetValue(asset, prop.PropertyType == typeof(List<float>) ? new List<float>(values) : values);
            }
        }

        return changed;
    }

    private bool DrawAssetObjectReference(ScriptableObject asset, PropertyInfo prop, object? currentValue)
    {
        Type targetType = prop.PropertyType;
        string? projectRoot = _editor.ProjectManager.CurrentProject?.RootPath;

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
                        prop.SetValue(asset, resolved);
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
                            prop.SetValue(asset, ScriptableObjectAsset.FromPath(path, projectRoot));
                            changed = true;
                        }
                        else
                        {
                            ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(path, projectRoot);
                            if (handle.Load() is { } loaded && targetType.IsInstanceOfType(loaded))
                            {
                                prop.SetValue(asset, loaded);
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

    private bool DrawTexture(Component component, PropertyInfo prop, ITexture texture)
    {
        IntPtr handle = ResolveTextureHandle(texture);
        bool changed = false;

        if (ImGui.ImageButton($"tex_{prop.Name}", handle, new(64, 64), new(0, 1), new(1, 0)))
        {
        }

        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload("ASSET_PATH_TEXTURE");
            unsafe
            {
                if (payload.NativePtr != null)
                {
                    string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? "";
                    if (!string.IsNullOrEmpty(path))
                    {
                        string textureName = Path.GetFileNameWithoutExtension(path);
                        var newTexture = _editor.ResourceManager.GetTexture(textureName);
                        if (newTexture is not null)
                        {
                            prop.SetValue(component, newTexture);
                            var nameProp = component.GetType().GetProperty($"{prop.Name}Name");
                            nameProp?.SetValue(component, textureName);
                            changed = true;
                        }
                    }
                }
            }
            ImGui.EndDragDropTarget();
        }

        return changed;
    }

    private IntPtr ResolveTextureHandle(ITexture? texture)
    {
        if (texture?.GetBackendHandle() is int handle && handle != 0)
        {
            return handle;
        }

        return _textures.GetTexture("File");
    }

    private void DrawDragDropTarget(Component component, PropertyInfo prop)
    {
        var attr = prop.GetCustomAttribute<DragDropTargetAttribute>();
        if (attr is null || !ImGui.BeginDragDropTarget())
        {
            return;
        }

        var payload = ImGui.AcceptDragDropPayload(attr.PayloadType);
        unsafe
        {
            if (payload.NativePtr != null)
            {
                string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? "";
                if (!string.IsNullOrEmpty(path))
                {
                    string value;
                    if (String.Equals(attr.PayloadType, EditorConstants.DragDropPayloads.Sprite, StringComparison.Ordinal)
                        || attr.PayloadType == Overcore.InputSystem.InputActionAsset.DragDropPayload)
                    {
                        string projectRoot = _editor.ProjectManager.CurrentProject?.RootPath ?? String.Empty;
                        value = String.IsNullOrEmpty(projectRoot) ? path : Path.GetRelativePath(projectRoot, path);
                        value = value.Replace('\\', '/');
                    }
                    else
                    {
                        value = Path.GetFileNameWithoutExtension(path);
                    }
                    prop.SetValue(component, value);
                    SyncResource(component, prop.Name, value);
                }
            }
        }
        ImGui.EndDragDropTarget();
    }

    private void SyncResource(Component component, string nameProperty, string resourceName)
    {
        if (!nameProperty.EndsWith("Name"))
        {
            return;
        }

        string targetName = nameProperty[..^4];
        var targetProp = component.GetType().GetProperty(targetName);
        if (component is MeshCollider && nameProperty == nameof(MeshCollider.MeshName))
        {
            targetProp = typeof(MeshCollider).GetProperty(nameof(MeshCollider.SharedMesh));
        }

        if (targetProp is null)
        {
            return;
        }

        object? resource = targetProp.PropertyType switch
        {
            Type t when t == typeof(ITexture) => _editor.ResourceManager.GetTexture(resourceName),
            Type t when t == typeof(AudioClip) => _editor.ResourceManager.GetAudioClip(resourceName),
            Type t when t == typeof(Mesh) => _editor.ResourceManager.GetMesh(resourceName),
            _ => null
        };

        if (resource is not null)
        {
            targetProp.SetValue(component, resource);
        }
    }

    private void RecordUndo(Component component, PropertyInfo prop, object oldValue)
    {
        object? newValue = prop.GetValue(component);
        if (newValue is not null && !Equals(oldValue, newValue))
        {
            _history.Execute(new Undo.Commands.ChangePropertyCommand(component, prop, oldValue, newValue));
        }
    }

    private static object CreateDefault(Type type)
    {
        if (type == typeof(string))
        {
            return "";
        }

        if (type == typeof(Vector2))
        {
            return Vector2.Zero;
        }

        if (type == typeof(Vector3))
        {
            return Vector3.Zero;
        }

        return Activator.CreateInstance(type) ?? new object();
    }
}