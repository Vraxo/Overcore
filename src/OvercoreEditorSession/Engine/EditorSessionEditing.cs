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

internal sealed class EditorSessionEditing
{
    private readonly EditorSession _session;
    internal EditorSessionEditing(EditorSession session) { _session = session; }

    /// <summary>
    /// Raised on the render thread when a click in the viewport picked an object, or null when it landed on empty
    /// space. The host hands it to the UI's selection; nothing here knows what a selection is.
    /// </summary>
    public event Action<Guid?>? ObjectPicked;
    /// <summary>
    /// Raises <see cref="ObjectPicked"/>. The input service knows when a pick happened; only this class —
    /// which owns the event — can raise it, because C# events fire from their declaring type alone.
    /// </summary>
    internal void RaiseObjectPicked(Guid? id) => ObjectPicked?.Invoke(id);
    /// <summary>
    /// Renderer, vendor and GL version of the context in use, captured once it is current. Null until the
    /// first frame; it is the quickest proof that the driver gave us the GL 3.3+ context the shaders need.
    /// </summary>
    public string? RendererInfo => _session._rendererInfo;

    /// <summary>
    /// Something the user should know about the scene that was opened — an empty file, a camera the editor had
    /// to add, a file that is not a scene at all — or null when it opened exactly as it is on disk.
    /// </summary>
    /// <remarks>
    /// The hierarchy shows the <em>session</em> and the content browser previews the <em>file</em>, so the two can
    /// honestly differ. This is how the difference is said out loud instead of being left for the user to
    /// work out.
    /// </remarks>
    public string? SceneNotice => _session._sceneNotice;

    /// <summary>Runs the UI's pending edits against the active scene.</summary>
    internal void ExecuteCommands()
    {
        if (_session._commands is null || _session._commands.Pending == 0 || _session.SceneManager.ActiveScene is not { } scene)
        {
            return;
        }

        _session._commands.Drain(scene, Logger.Info);
    }

    /// <inheritdoc />
}
