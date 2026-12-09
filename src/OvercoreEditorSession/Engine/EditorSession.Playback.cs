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
    /// Queues a transport action. Safe to call from any thread; the render loop carries it out at the top of
    /// its next frame, which is the only place the scene may change.
    /// </summary>
    /// <returns>False when the host is already shutting down and the action will be ignored.</returns>
    public bool RequestPlayback(PlaybackRequest request)
    {
        if (_stopRequested)
        {
            return false;
        }

        Volatile.Write(ref _playRequest, (int)request);

        return true;
    }

    /// <summary>What the transport is doing; written by the render thread, read by the UI.</summary>
    public EditorPlayState PlayState => (EditorPlayState)Volatile.Read(ref _playState);
    /// <summary>Carries out the transport action the UI queued, if any.</summary>
    private void ApplyPlaybackRequest()
    {
        int request = Interlocked.Exchange(ref _playRequest, NoPlayRequest);

        if (request == NoPlayRequest)
        {
            return;
        }

        PlaybackRequest action = (PlaybackRequest)request;

        if (!_play.Apply(action))
        {
            return;
        }

        Volatile.Write(ref _playState, (int)_play.State);

        // Stop and restart put the authored rotation back, so the demo's spin starts over from it too.
        if (action is PlaybackRequest.Stop or PlaybackRequest.Restart)
        {
            _spinAngle = 0f;
        }
    }

}
