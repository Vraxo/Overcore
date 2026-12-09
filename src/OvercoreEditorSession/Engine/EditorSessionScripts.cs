using Overcore;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Projects;
using Overcore.Rendering.Headless;
using Overcore.Rendering.OpenTK;
using Overcore.Scripting;
using Overcore.Utils;
using OvercoreEditorSession.Host;
using OpenTK.Graphics.OpenGL4;
using System.Numerics;
using System.Runtime.Loader;

namespace OvercoreEditorSession;

internal sealed class EditorSessionScripts
{
    private readonly EditorSession _session;
    internal EditorSessionScripts(EditorSession session) { _session = session; }

    /// <summary>
    /// The project's C# script types, compiled when the session opened: the types a scene may name, and the ones an
    /// inspector can offer. Empty when the project has no <c>Scripts/</c> folder or nothing in it compiled.
    /// </summary>
    public IReadOnlyList<Type> ScriptTypes => _session._scriptTypes;

    /// <summary>The project's data-asset types, compiled with the scripts: the types a <c>.asset</c> file may name.</summary>
    public IReadOnlyList<Type> ScriptableObjectTypes => _session._scriptableObjectTypes;

    /// <summary>
    /// The same types as Add Component menu entries, named the way the menu names them. Empty until a session has
    /// compiled the project's scripts.
    /// </summary>
    public IReadOnlyList<ComponentCatalog.Entry> ScriptComponents => _session._scriptComponents;

    /// <summary>
    /// Asks the render thread to compile the project's C# scripts again at the top of its next frame, and returns
    /// false when the session is already shutting down. Safe from any thread.
    /// </summary>
    /// <remarks>
    /// This is what makes a script created from the UI attachable without reopening the project. The compile happens
    /// on the render thread because that is the thread the scene and its factories belong to.
    /// </remarks>
    public bool RequestScriptReload()
    {
        if (_session._stopRequested)
        {
            return false;
        }

        Volatile.Write(ref _session._scriptReloadRequested, 1);

        return true;
    }

    /// <summary>
    /// Compiles the project's C# scripts into a fresh load context and returns the entries they make now.
    /// </summary>
    /// <remarks>
    /// The old context is not unloaded here, only dropped: a script already attached to an object still refers to
    /// its types, and those keep working for as long as something holds them. What changes is the catalog and the
    /// factories — from now on the scene names the new types — which is the rebuild-or-lose trade the transport
    /// makes on purpose rather than leaving a stale type registered.
    /// </remarks>
    /// <returns>The Add Component entries for the types the project declares.</returns>
    public IReadOnlyList<ComponentCatalog.Entry> ReloadProjectScripts()
    {
        _session._scriptTypes.Clear();
        _session._scriptableObjectTypes.Clear();
        ScriptableObjectRegistry.Clear();
        ScriptableObjectAsset.ClearCache();
        _session._scriptComponents = [];
        _session._scriptContext = NewScriptContext();
        ScriptableObjectRegistry.RegisterBuiltIns();

        bool compiled = LoadProjectScripts();

        if (_session._scene.ProjectRoot is null)
        {
            return _session._scriptComponents;
        }

        // Said out loud, because a reload only changes what the scene loader and the menu know: an object that already
        // has the component keeps the instance it was given, and there is no honest way to swap that code under a live
        // object.
        _session.Logger.Info(compiled
            ? "[web-editor] Scripts reloaded: the menu and the scene loader use the new types from now on. A component " +
                "that is already attached keeps the code it was created with until its scene is opened again."
            : "[web-editor] The scripts did not compile, so nothing new can be attached; the errors above say why.");

        return _session._scriptComponents;
    }

    internal static AssemblyLoadContext NewScriptContext() =>
        new("EditorScripts", isCollectible: true);

    /// <summary>
    /// What the watcher says when the project's scripts no longer match the ones _session session compiled.
    /// </summary>
    internal void OnScriptsChangedOnDisk()
    {
        if (!RequestScriptReload())
        {
            return;
        }

        _session.Logger.Info("[web-editor] The project's scripts changed on disk; compiling at the top of the next frame.");
    }

    /// <summary>Runs a reload the UI asked for, once, at the top of a frame.</summary>
    internal void ApplyScriptReload()
    {
        if (Interlocked.Exchange(ref _session._scriptReloadRequested, 0) == 0)
        {
            return;
        }

        ReloadProjectScripts();
    }

    /// <summary>
    /// Compiles the project's C# scripts and registers them, so a scene that names one of those types gets the
    /// component instead of a warning about an unknown one.
    /// </summary>
    /// <remarks>
    /// A failure is reported, not thrown: a project whose scripts do not compile still opens, and the editor is the
    /// only place the error can be shown. The session keeps running with whatever the scene's built-in components
    /// are, which is what lets the mistake be fixed and the project reopened.
    /// </remarks>
    /// <returns>True when the project compiled — including a project with no scripts at all; false when the folder
    /// could not be compiled or is not there.</returns>
    internal bool LoadProjectScripts()
    {
        if (_session._scene.ProjectRoot is not { } projectRoot)
        {
            return false;
        }

        ScriptCompileResult result = ProjectScriptCompiler.Compile(projectRoot, _session._scriptContext);

        if (!result.Succeeded)
        {
            _session.Logger.Error($"[web-editor] {result.Errors.Count} error(s) compiling the project's C# scripts:");

            foreach (string error in result.Errors)
            {
                _session.Logger.Error($"  {error}");
            }

            return false;
        }

        foreach (Type type in result.ScriptTypes)
        {
            // The name the scene file carries: the class name, exactly as the ImGui editor registers it.
            SceneLoader.RegisterComponentFactory(type.Name, _ => (Component)Activator.CreateInstance(type)!);
            _session._scriptTypes.Add(type);
        }

        foreach (Type type in result.ScriptableObjectTypes ?? [])
        {
            ScriptableObjectRegistry.Register(type);
            _session._scriptableObjectTypes.Add(type);
        }

        if (_session._scriptTypes.Count == 0 && _session._scriptableObjectTypes.Count == 0)
        {
            return true;
        }

        // The inspector's menu and the command that follows a click both need these: the menu to offer them, the
        // command to turn the name it was quoted back into the type it creates.
        _session._scriptComponents = ComponentCatalog.ForScriptTypes(_session._scriptTypes);

        if (_session._commands is not null)
        {
            _session._commands.ScriptComponents = _session._scriptComponents;
        }

        _session.Logger.Info($"[web-editor] Compiled {_session._scriptTypes.Count} C# script(s) from the project's Scripts folder.");

        return true;
    }
}
