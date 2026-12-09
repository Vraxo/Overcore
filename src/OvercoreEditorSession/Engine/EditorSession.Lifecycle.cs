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

public sealed partial class EditorSession : Engine, IDisposable
{

    /// <summary>
    /// Asks the render loop to clean up GL resources and stop. Safe to call from any thread; the loop
    /// notices on its next update.
    /// </summary>
    public void RequestStop()
    {
        _stopRequested = true;
    }
    /// <inheritdoc />
    public void Dispose()
    {
        // Before anything else: the watcher calls in from a worker thread, and a request that arrives after the
        // session has torn itself down would be the one race this class cannot make harmless.
        _scriptWatcher?.Dispose();

        _capture?.Dispose();
        _capture = null;
    }
}
