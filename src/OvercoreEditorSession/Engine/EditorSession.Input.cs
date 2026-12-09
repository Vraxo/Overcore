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
    /// A left click in the viewport selects whatever is under it, and a click on empty space clears the
    /// selection — the behaviour the ImGui editor's viewport has. The press is read from the engine's input
    /// state, which the host fills from the browser before every frame.
    /// </summary>
    private void HandleViewportClick()
    {
        // A captured pointer keeps reporting the position it was captured at, so a click while it is captured has
        // nowhere real to pick at.
        if (Input.IsMouseLocked || !Input.WasMouseButtonPressed(MouseButton.Left))
        {
            return;
        }

        (int width, int height) = _sink.ViewportSize;

        GameObject? picked = ViewportPicker.Pick(
            SceneManager.ActiveScene,
            Input.MousePosition,
            new Vector2(width, height));

        ObjectPicked?.Invoke(picked?.Id);
    }

    /// <summary>
    /// Flies the editor camera: right-drag to look, WASD to move, Q and E down and up, the wheel along the view.
    /// </summary>
    /// <remarks>
    /// Nothing moves while the transport is playing: then the scene's own scripts own the camera, and a second
    /// hand on it would fight them. Paused counts as editing, because nothing is advancing.
    /// </remarks>
    private void UpdateEditorCamera(float deltaTime)
    {
        if (_play.State == EditorPlayState.Playing ||
            SceneManager.MainCamera is not { } camera ||
            camera.GameObject is not { } owner)
        {
            return;
        }

        Transform transform = owner.Transform;

        // The controller follows the camera rather than the other way round: a different camera — another scene, or a
        // script that swapped one in — and a rotation something else put back (stopping play does exactly that) are
        // both adopted before this frame's input is applied, so the next drag carries on from what is on screen.
        if (!ReferenceEquals(_cameraOwner, owner) || transform.Rotation != _cameraRotation)
        {
            _cameraOwner = owner;
            _camera.SyncFrom(camera);
        }

        bool hovered = PointerOverViewport();

        // The drag is taken from the flag the browser sets rather than from the engine's button state, and the button
        // is kept as a fallback: a client that never sends the flag still looks, and a drag whose button state was
        // cleared under it — a capture that moves the focus does that — still turns the camera.
        bool looking = _sink.LookDragging || Input.IsMouseButtonDown(MouseButton.Right);

        _camera.Update(camera, new ViewportCameraInput(
            looking ? Input.MouseDelta : Vector2.Zero,
            hovered ? MoveAxes() : Vector2.Zero,
            hovered ? VerticalAxis() : 0f,
            hovered ? Input.MouseWheelDelta.Y : 0f,
            Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight)), deltaTime);

        _cameraRotation = transform.Rotation;
    }

    /// <summary>True when the last pointer position the browser reported is inside the viewport.</summary>
    private bool PointerOverViewport()
    {
        (int width, int height) = _sink.ViewportSize;
        Vector2 pointer = Input.MousePosition;

        return width > 0 && height > 0 &&
            pointer.X >= 0f && pointer.Y >= 0f && pointer.X <= width && pointer.Y <= height;
    }

    /// <summary>The movement keys as local axes: D right, A left, S back, W forward.</summary>
    private static Vector2 MoveAxes()
    {
        float horizontal = (Input.IsKeyDown(Key.D) ? 1f : 0f) - (Input.IsKeyDown(Key.A) ? 1f : 0f);
        float depth = (Input.IsKeyDown(Key.S) ? 1f : 0f) - (Input.IsKeyDown(Key.W) ? 1f : 0f);

        return new Vector2(horizontal, depth);
    }

    /// <summary>World up or down: E adds, Q subtracts.</summary>
    private static float VerticalAxis() =>
        (Input.IsKeyDown(Key.E) ? 1f : 0f) - (Input.IsKeyDown(Key.Q) ? 1f : 0f);
}
