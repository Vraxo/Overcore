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

/// <summary>Draws one property of a <see cref="Component"/> and writes the edited value back.</summary>
internal sealed class ComponentValueDrawer
{
    private readonly Editor _editor;
    private readonly EditorTextureManager _textures;
    private readonly ObjectReferenceField _references;

    public ComponentValueDrawer(Editor editor, EditorTextureManager textures, ObjectReferenceField references)
    {
        _editor = editor;
        _textures = textures;
        _references = references;
    }

    internal bool DrawFloat(Component component, PropertyInfo prop, float value)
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

    internal bool DrawInt(Component component, PropertyInfo prop, int value)
    {
        int newValue = value;
        bool changed = ImGui.DragInt("##val", ref newValue);
        if (changed)
        {
            prop.SetValue(component, newValue);
        }

        return changed;
    }

    internal bool DrawBool(Component component, PropertyInfo prop, bool value)
    {
        bool newValue = value;
        bool changed = ImGui.Checkbox("##val", ref newValue);
        if (changed)
        {
            prop.SetValue(component, newValue);
        }

        return changed;
    }

    internal bool DrawString(Component component, PropertyInfo prop, string value)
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

    internal bool DrawEnum(Component component, PropertyInfo prop, Enum value)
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

    internal bool DrawVector2(Component component, PropertyInfo prop, Vector2 value)
    {
        System.Numerics.Vector2 vec = value;
        bool changed = ImGui.DragFloat2("##val", ref vec, 0.1f);
        if (changed)
        {
            prop.SetValue(component, vec);
        }

        return changed;
    }

    internal bool DrawVector3(Component component, PropertyInfo prop, Vector3 value)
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

    internal bool DrawVector4(Component component, PropertyInfo prop, Vector4 value)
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

    internal bool DrawLayerMask(Component component, PropertyInfo prop, LayerMask value)
    {
        int raw = value.Value;
        bool changed = ImGui.DragInt("##val", ref raw);
        if (changed)
        {
            prop.SetValue(component, new LayerMask(raw));
        }

        return changed;
    }


    /// <summary>An object-reference property, drawn and resolved by the shared reference field.</summary>
    internal bool DrawObjectReference(Component component, PropertyInfo prop, object? currentValue) =>
        _references.DrawComponent(
            prop.PropertyType,
            currentValue,
            _editor.SceneManager.ActiveScene?.GameObjects,
            _editor.ProjectManager.CurrentProject?.RootPath,
            value => prop.SetValue(component, value));

    internal bool DrawNumbers(Component component, PropertyInfo prop, object currentValue)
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


    internal bool DrawTexture(Component component, PropertyInfo prop, ITexture texture)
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
                        || attr.PayloadType == EditorConstants.DragDropPayloads.Shader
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

}
