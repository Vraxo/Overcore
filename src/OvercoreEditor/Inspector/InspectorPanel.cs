using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using OvercoreEditor.Inspectors;
using OvercoreEditor.UI.Inspector;
using OvercoreEditor.Undo;
using ImGuiNET;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace OvercoreEditor.UI;

internal class InspectorPanel
{
    private readonly Editor _editor;
    private readonly EditorTextureManager _textureManager;
    private readonly DefaultInspector _defaultInspector;
    private readonly TransformInspector _transformInspector;
    private readonly ComponentAdderPresenter _componentAdder;
    private readonly PropertyDrawer _propertyDrawer;

    public InspectorPanel(Editor editor, EditorTextureManager textureManager, HistoryManager history)
    {
        _editor = editor;
        _textureManager = textureManager;
        _defaultInspector = new DefaultInspector(editor, textureManager, history);
        _transformInspector = new TransformInspector(textureManager, history);
        _propertyDrawer = new PropertyDrawer(editor, textureManager, history);

        var menuBuilder = new ComponentTypeMenuBuilder();
        _componentAdder = new ComponentAdderPresenter(menuBuilder, editor.SceneManager, editor.ScriptManager);
        ConfigureMenuBuilder(editor, menuBuilder);
    }

    private void ConfigureMenuBuilder(Editor editor, ComponentTypeMenuBuilder builder)
    {
        builder.IsInEditMode = editor.State == EditorState.Editing;
        builder.ScriptCreator = editor.CreateAndCompileScript;
    }

    public void DrawInspectorPanel()
    {
        ImGui.Begin("Inspector");

        if (_editor.SelectedScriptableObject is { } asset)
        {
            DrawScriptableObjectProperties(asset);
        }
        else if (_editor.GetSelectedGameObject() is { } selectedObject)
        {
            DrawGameObjectProperties(selectedObject);
        }
        else
        {
            ImGui.Text("No object selected.");
        }

        ImGui.End();
    }

    private void DrawScriptableObjectProperties(ScriptableObject asset)
    {
        string name = asset.Name;
        if (ImGui.InputText("##AssetName", ref name, 256, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            asset.Name = name;
        }

        ImGui.TextDisabled($"{asset.GetType().Name} — {_editor.SelectedAssetPath ?? asset.AssetPath}");

        if (ImGui.Button("Save Asset"))
        {
            string? path = _editor.SelectedAssetPath ?? asset.AssetPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                string fullPath = Path.IsPathRooted(path)
                    ? path
                    : Path.Combine(_editor.ProjectManager.CurrentProject?.RootPath ?? string.Empty, path);
                new ScriptableObjectSerializer().Save(asset, fullPath);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Close"))
        {
            _editor.ClearAssetSelection();
        }

        ImGui.Separator();

        if (!ImGui.BeginTable($"{asset.GetType().Name}Table", 3))
        {
            return;
        }

        ImGui.TableSetupColumn("Property", ImGuiTableColumnFlags.WidthStretch, 0.475f);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.475f);
        ImGui.TableSetupColumn("##Reset", ImGuiTableColumnFlags.WidthStretch, 0.05f);

        IEnumerable<PropertyInfo> properties = asset.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && !p.IsDefined(typeof(HideInInspectorAttribute), false))
            .Where(p => p.Name is not nameof(ScriptableObject.Name)
                and not nameof(ScriptableObject.AssetGuid)
                and not nameof(ScriptableObject.AssetPath)
                and not nameof(ScriptableObject.IsAsset));

        foreach (PropertyInfo prop in properties)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Text(Regex.Replace(prop.Name, "(?<!^)([A-Z])", " $1"));
            ImGui.TableSetColumnIndex(1);
            ImGui.PushItemWidth(-1);
            _propertyDrawer.Draw(asset, prop);
            ImGui.PopItemWidth();
            ImGui.TableSetColumnIndex(2);
        }

        ImGui.EndTable();
    }

    private void DrawGameObjectProperties(GameObject go)
    {
        DrawNameField(go);
        ImGui.Separator();

        DrawTransform(go);
        DrawComponents(go);
        DrawAddComponent(go);
    }

    private void DrawNameField(GameObject go)
    {
        string name = go.Name;
        if (ImGui.InputText("##GameObjectName", ref name, 256, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            go.Name = name;
            _editor.SceneManager.ActiveScene!.IsDirty = true;
        }
    }

    private void DrawTransform(GameObject go)
    {
        ImGui.PushID("TransformComponent");
        IntPtr transformIcon = _textureManager.GetTexture("Component_Transform");

        if (DrawComponentHeader("Transform", transformIcon, out _, out float propertyIndent))
        {
            if (propertyIndent > 0) ImGui.Indent(propertyIndent);
            _transformInspector.Draw(go.Transform);
            if (propertyIndent > 0) ImGui.Unindent(propertyIndent);
        }

        ImGui.PopID();
    }

    private void DrawComponents(GameObject go)
    {
        foreach (var component in go.Components.ToList())
        {
            if (component is Transform)
            {
                continue;
            }

            ImGui.Separator();
            DrawComponent(go, component);
        }
    }

    private void DrawComponent(GameObject go, Component component)
    {
        ImGui.PushID(component.GetHashCode());

        string componentName = SplitPascalCase(component.GetType().Name);
        IntPtr icon = ResolveComponentIcon(component);

        if (DrawComponentHeader(componentName, icon, out _, out float propertyIndent, component))
        {
            if (propertyIndent > 0) ImGui.Indent(propertyIndent);
            if (_defaultInspector.Draw(component))
            {
                _editor.SceneManager.ActiveScene!.IsDirty = true;
            }
            if (propertyIndent > 0) ImGui.Unindent(propertyIndent);
        }

        DrawComponentContextMenu(go, component);
        ImGui.PopID();
    }

    private IntPtr ResolveComponentIcon(Component component)
    {
        string textureKey = $"Component_{component.GetType().Name}";

        if (component is Light)
        {
            textureKey = "Component_Light";
        }
        else if (component is AudioSource or AudioListener or AudioReverbZone)
        {
            textureKey = "Component_AudioSource";
        }
        else if (component is Script)
        {
            textureKey = "Component_Script";
        }

        IntPtr icon = _textureManager.GetTexture(textureKey);
        if (icon == IntPtr.Zero && component is Script)
        {
            icon = _textureManager.GetTexture("Component_Script");
        }

        return icon == IntPtr.Zero ? _textureManager.GetTexture("File") : icon;
    }

    private void DrawComponentContextMenu(GameObject go, Component component)
    {
        if (!ImGui.BeginPopupContextItem("ComponentContextMenu"))
        {
            return;
        }

        if (ImGui.MenuItem("Remove Component"))
        {
            go.RemoveComponent(component);
            _editor.SceneManager.ActiveScene!.IsDirty = true;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawAddComponent(GameObject go)
    {
        _componentAdder.Draw(go);
    }

    /// <summary>Draw a component header with its enable checkbox on the right.</summary>
    /// <param name="propertyIndent">Indent that aligns table labels with the title.</param>
    /// <param name="component">The component the toggle switches, or null for the Transform.</param>
    private bool DrawComponentHeader(string title, IntPtr icon, out bool isOpen, out float propertyIndent, Component? component = null)
    {
        const float iconSize = 20.0f;
        float frameHeight = ImGui.GetFrameHeight();
        float headerX = ImGui.GetCursorPosX();

        ImGui.BeginGroup();

        // NoTreePushOnOpen keeps the properties at their usual indentation and gives the foldout its own hit area.
        isOpen = ImGui.TreeNodeEx("##fold", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.NoTreePushOnOpen);
        ImGui.SameLine();

        IntPtr displayIcon = icon != IntPtr.Zero ? icon : _textureManager.GetTexture("File");
        ImGui.Image(displayIcon, new Vector2(iconSize, iconSize));
        ImGui.SameLine();

        // Reserve the right edge for the checkbox; long names are clipped before they can overlap it.
        float titleX = ImGui.GetCursorPosX();
        // Tables add cell padding before their first label; subtract it to match the title exactly.
        propertyIndent = Math.Max(0, titleX - headerX - ImGui.GetStyle().CellPadding.X);
        float toggleX = Math.Max(titleX, titleX + ImGui.GetContentRegionAvail().X - frameHeight);
        ImGui.AlignTextToFramePadding();
        if (component is not null)
        {
            Vector2 titleStart = ImGui.GetCursorScreenPos();
            float clipRight = Math.Max(titleStart.X, ImGui.GetWindowPos().X + toggleX - ImGui.GetStyle().ItemSpacing.X);
            ImGui.PushClipRect(titleStart, new Vector2(clipRight, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight()), true);
        }
        ImGui.TextUnformatted(title);
        if (ImGui.IsItemClicked())
        {
            // Match the previous collapsing header: clicking its title also opens or closes it.
            isOpen = !isOpen;
            ImGui.GetStateStorage().SetInt(ImGui.GetID("##fold"), isOpen ? 1 : 0);
        }
        if (component is not null)
        {
            ImGui.PopClipRect();
            ImGui.SameLine();
            ImGui.SetCursorPosX(toggleX);
            bool enabled = component.Enabled;
            if (ImGui.Checkbox("##enabled", ref enabled))
            {
                component.Enabled = enabled;

                if (_editor.SceneManager.ActiveScene is { } scene)
                {
                    scene.FindMainComponents();
                    scene.IsDirty = true;
                }
            }
        }

        ImGui.EndGroup();
        return isOpen;
    }

    private static string SplitPascalCase(string input)
    {
        return Regex.Replace(input, "(?<!^)([A-Z])", " $1");
    }
}