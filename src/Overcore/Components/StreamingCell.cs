using Overcore.Addressables;
using Overcore.Attributes;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>What a <see cref="StreamingCell"/> is doing with its detailed additive scene right now.</summary>
public enum StreamingCellState
{
    /// <summary>No detailed scene is open. If an impostor is assigned and in range, that is what draws.</summary>
    Unloaded,

    /// <summary>An additive load is in flight. The impostor (if any) keeps drawing until the scene arrives.</summary>
    Loading,

    /// <summary>The detailed scene is open and the impostor is hidden.</summary>
    Loaded,

    /// <summary>The last load failed; the cell retries only after <see cref="StreamingCell.RetryDelay"/>.</summary>
    Failed
}

/// <summary>
/// One authored streaming cell (docs/render-pipeline.md §4.7): a persistent placeholder in the host scene for an
/// additive-scene fragment, plus the HLOD impostor to show while that fragment is not loaded. A
/// <see cref="StreamingManager"/> in the host scene drives every cell each frame; without one, cells stay inert
/// and their impostors keep whatever state they were authored with.
/// </summary>
/// <remarks>
/// <para>
/// Distances are measured from the focus point to the closest point of the cell's axis-aligned bounds (the cell
/// object's world position ± <see cref="Size"/>/2), so a large cell loads before the focus reaches its centre.
/// Loading and unloading use separate radii — load at <see cref="LoadRadius"/>, unload only beyond
/// <see cref="UnloadRadius"/> — so oscillating around a boundary does not reload the scene every frame. The
/// impostor draws whenever the detailed scene is absent (unloaded, loading, or waiting to retry) and the focus
/// is within <see cref="ImpostorRadius"/>; when the detailed scene opens, the impostor hides in the same step.
/// </para>
/// <para>
/// The detailed scene is held through the <see cref="AssetService.LoadSceneAsync(string, LoadSceneMode, CancellationToken)"/>
/// handle: disposing it unloads the scene and releases the bundle closure. Load completion is only *observed* on
/// the scene thread (<see cref="Pump(float)"/>, called by the streaming step), so impostor visibility and
/// rejection of a too-late arrival never mutate the scene from a loader continuation.
/// </para>
/// </remarks>
public sealed class StreamingCell : Component
{
    private IDisposable? _detailedHandle;
    private IDisposable? _pendingHandle;
    private CancellationTokenSource? _loadCancellation;
    private Task? _loadTask;
    private Exception? _loadError;
    private bool _isLoading;
    private bool _destroyed;
    private bool _cancelRequested;
    private bool _impostorVisible;
    private float _elapsed;
    private float _nextRetryTime;
    private StreamingCellState _state = StreamingCellState.Unloaded;

    /// <summary>The Addressables address (or path) of the additive scene fragment this cell loads.</summary>
    public string SceneAddress { get; set; } = string.Empty;

    /// <summary>The cell's world-space bounds size; the cell object's position is the bounds centre. Default 64 m
    /// cubed, the terrain chunk manager's default footprint (<c>docs/render-pipeline.md</c> §2).</summary>
    public Vector3 Size { get; set; } = new(64f, 64f, 64f);

    /// <summary>Distance from the focus to the closest point of the cell bounds at which the detailed scene starts
    /// loading. Default 128 m past the cell edge.</summary>
    [Range(0f, 100000f, 1f)]
    public float LoadRadius { get; set; } = 128f;

    /// <summary>Distance beyond which a loaded detailed scene is unloaded. Kept at or above
    /// <see cref="LoadRadius"/> (the effective value is the max of the two), which is what makes the band between
    /// them a hysteresis zone instead of a reload loop. Default 192 m.</summary>
    [Range(0f, 100000f, 1f)]
    public float UnloadRadius { get; set; } = 192f;

    /// <summary>Distance beyond which even the impostor stops drawing. The effective value is at least
    /// <see cref="LoadRadius"/>, so an impostor never vanishes while its detailed scene is still wanted.
    /// Default 512 m.</summary>
    [Range(0f, 100000f, 1f)]
    public float ImpostorRadius { get; set; } = 512f;

    /// <summary>Seconds to wait after a failed load before trying again. Default 2.</summary>
    [Range(0f, 600f, 0.1f)]
    public float RetryDelay { get; set; } = 2f;

    /// <summary>The HLOD impostor's sprite renderer (the §4.7 billboard machinery): its object is switched on
    /// while the detailed scene is absent and in range, and off while the detailed scene is open. Optional —
    /// a cell without one simply shows nothing until its scene loads.</summary>
    public SpriteRenderer? Impostor { get; set; }

    /// <summary>What the cell is doing with its detailed scene right now.</summary>
    [HideInInspector]
    public StreamingCellState State => _state;

    /// <summary>True while the detailed additive scene is open.</summary>
    [HideInInspector]
    public bool IsDetailedLoaded => _detailedHandle is not null;

    /// <summary>True while an additive load is in flight.</summary>
    [HideInInspector]
    public bool IsLoading => _isLoading;

    /// <summary>True when the impostor is actually drawing this frame: asked visible by the last step, its
    /// renderer enabled, and its object active in the hierarchy.</summary>
    [HideInInspector]
    public bool IsImpostorVisible => _impostorVisible
        && Impostor is { Enabled: true }
        && Impostor.GameObject is { IsDestroyed: false, ActiveInHierarchy: true };

    /// <summary>The focus distance the last streaming step measured for this cell (+∞ before the first).</summary>
    [HideInInspector]
    public float DistanceToFocus { get; internal set; } = float.PositiveInfinity;

    internal float EffectiveLoadRadius => Math.Max(0f, LoadRadius);
    internal float EffectiveUnloadRadius => Math.Max(EffectiveLoadRadius, UnloadRadius);
    internal float EffectiveImpostorRadius => Math.Max(EffectiveLoadRadius, ImpostorRadius);
    internal Task? PendingLoadTask => _loadTask;

    /// <summary>The distance from <paramref name="focusPosition"/> to the closest point of this cell's bounds.</summary>
    internal float DistanceTo(Vector3 focusPosition)
    {
        if (GameObject is null)
        {
            return float.PositiveInfinity;
        }

        Vector3 center = GameObject.Transform.WorldPosition;
        Vector3 half = new(MathF.Abs(Size.X) * 0.5f, MathF.Abs(Size.Y) * 0.5f, MathF.Abs(Size.Z) * 0.5f);
        Vector3 closest = Vector3.Clamp(focusPosition, center - half, center + half);
        return Vector3.Distance(focusPosition, closest);
    }

    /// <summary>True when the detailed scene should start loading at the given focus distance: inside the load
    /// radius, nothing loaded or in flight, an address authored, and any failure retry delay elapsed. The load
    /// boundary is inclusive.</summary>
    internal bool ShouldLoad(float distance) => !_destroyed
        && _detailedHandle is null
        && !_isLoading
        && !string.IsNullOrWhiteSpace(SceneAddress)
        && distance <= EffectiveLoadRadius
        && _elapsed >= _nextRetryTime;

    /// <summary>True when a loaded detailed scene should unload at the given focus distance: strictly beyond the
    /// unload radius (the boundary still holds the scene, which is the hysteresis band's whole point).</summary>
    internal bool ShouldUnload(float distance) => _detailedHandle is not null
        && distance > EffectiveUnloadRadius;

    /// <summary>True when the impostor should draw at the given focus distance: detailed scene absent, impostor
    /// assigned and alive, and the focus within the impostor radius (inclusive).</summary>
    internal bool ShouldShowImpostor(float distance) => Impostor is { IsDestroyed: false }
        && Impostor.GameObject is { IsDestroyed: false }
        && _detailedHandle is null
        && distance <= EffectiveImpostorRadius;

    internal void AdvanceClock(float deltaTime)
    {
        if (deltaTime > 0f && float.IsFinite(deltaTime))
        {
            _elapsed += deltaTime;
        }
    }

    /// <summary>Observes a finished load on the scene thread: adopts the handle (hiding the impostor via the
    /// caller's next visibility pass), rejects it by releasing it if the focus has already left past the
    /// unload radius, or records the failure with its retry time. A no-op while the load is still running.</summary>
    internal void Pump(float distanceToFocus)
    {
        DistanceToFocus = distanceToFocus;
        if (_loadTask is not { IsCompleted: true })
        {
            return;
        }

        Task completed = _loadTask;
        _loadTask = null;
        _isLoading = false;
        DisposeLoadCancellation();

        if (_destroyed || _cancelRequested)
        {
            _cancelRequested = false;
            DisposePendingHandle();
            _state = StreamingCellState.Unloaded;
            return;
        }

        if (_loadError is not null || completed.IsFaulted || completed.IsCanceled)
        {
            // LoadAsync captures loader exceptions itself, so the captured error is the honest one; the task
            // state only covers a loader that faulted outside that capture.
            _loadError ??= completed.Exception?.GetBaseException()
                ?? new InvalidOperationException($"Streaming load for '{SceneAddress}' was canceled.");
            _state = StreamingCellState.Failed;
            _nextRetryTime = _elapsed + Math.Max(0f, RetryDelay);
            DisposePendingHandle();
            Logger.Warning(
                $"[StreamingCell] '{GameObject?.Name ?? SceneAddress}' failed to load '{SceneAddress}': {_loadError.Message} " +
                $"(retrying in {Math.Max(0f, RetryDelay):0.0}s).");
            return;
        }

        if (_pendingHandle is null)
        {
            _loadError = new InvalidOperationException(
                $"The loader for '{SceneAddress}' completed without a scene handle.");
            _state = StreamingCellState.Failed;
            _nextRetryTime = _elapsed + Math.Max(0f, RetryDelay);
            Logger.Warning(
                $"[StreamingCell] '{GameObject?.Name ?? SceneAddress}' loader returned no handle for '{SceneAddress}'; " +
                "the cell will retry.");
            return;
        }

        if (distanceToFocus > EffectiveUnloadRadius)
        {
            // The focus crossed the whole hysteresis band while the scene was in flight; opening it now would
            // only be undone next frame, so the arrival is released instead of adopted.
            DisposePendingHandle();
            _loadError = null;
            _state = StreamingCellState.Unloaded;
            return;
        }

        _detailedHandle = _pendingHandle;
        _pendingHandle = null;
        _loadError = null;
        _state = StreamingCellState.Loaded;
    }

    /// <summary>Starts loading the detailed scene through <paramref name="loader"/> if <see cref="ShouldLoad"/>
    /// allows it at this distance. Returns false when the step's budget should not be spent.</summary>
    internal bool BeginLoad(Func<string, CancellationToken, Task<IDisposable?>> loader, float distanceToFocus)
    {
        ArgumentNullException.ThrowIfNull(loader);
        DistanceToFocus = distanceToFocus;
        if (!ShouldLoad(distanceToFocus))
        {
            return false;
        }

        _cancelRequested = false;
        _loadError = null;
        DisposePendingHandle();
        _loadCancellation = new CancellationTokenSource();
        _isLoading = true;
        _state = StreamingCellState.Loading;
        _loadTask = LoadAsync(loader, _loadCancellation.Token);
        return true;
    }

    /// <summary>Asks an in-flight load to stop. The cell stays <see cref="StreamingCellState.Loading"/> until the
    /// loader actually finishes and the step pumps it; a loader that ignores the token and still delivers a
    /// handle has that handle released rather than adopted.</summary>
    internal void CancelLoad()
    {
        _cancelRequested = true;
        try
        {
            _loadCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The pump already retired this load; the cancel simply has nothing left to ask.
        }
    }

    /// <summary>Releases the detailed scene's handle (unloading it). Returns true when a scene was open.</summary>
    internal bool ReleaseDetailed()
    {
        if (_detailedHandle is null)
        {
            return false;
        }

        try
        {
            _detailedHandle.Dispose();
        }
        catch (Exception exception)
        {
            Logger.Error(
                $"[StreamingCell] Releasing '{SceneAddress}' from '{GameObject?.Name ?? "?"}' threw: {exception.Message}");
        }
        finally
        {
            _detailedHandle = null;
            if (!_isLoading)
            {
                _state = StreamingCellState.Unloaded;
            }
        }

        return true;
    }

    /// <summary>Switches the impostor to match <see cref="ShouldShowImpostor"/> at this distance. The impostor's
    /// own object is toggled, unless it is this cell's object — then the sprite component itself toggles, so the
    /// cell's step keeps seeing the cell.</summary>
    internal void ApplyImpostorVisibility(float distance)
    {
        DistanceToFocus = distance;
        bool visible = ShouldShowImpostor(distance);
        _impostorVisible = visible;

        SpriteRenderer? impostor = Impostor;
        GameObject? impostorObject = impostor?.GameObject;
        if (impostor is null || impostorObject is null || impostorObject.IsDestroyed)
        {
            _impostorVisible = false;
            return;
        }

        if (ReferenceEquals(impostorObject, GameObject))
        {
            impostor.Enabled = visible;
        }
        else if (impostorObject.ActiveSelf != visible)
        {
            impostorObject.SetActive(visible);
        }
    }

    public override void OnDestroy()
    {
        _destroyed = true;
        _cancelRequested = true;
        try
        {
            _loadCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already retired by a pump; nothing left to cancel.
        }

        ReleaseDetailed();
        if (_loadTask is { IsCompleted: true })
        {
            DisposePendingHandle();
        }

        _loadTask = null;
        _isLoading = false;
        _state = StreamingCellState.Unloaded;
        DisposeLoadCancellation();
    }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();

        // A clone copies the fields, handles included; it must own none of the original's runtime state. The
        // original keeps its handle and its cancellation source — dropping the references here releases neither.
        _detailedHandle = null;
        _pendingHandle = null;
        _loadCancellation = null;
        _loadTask = null;
        _loadError = null;
        _isLoading = false;
        _destroyed = false;
        _cancelRequested = false;
        _impostorVisible = false;
        _elapsed = 0f;
        _nextRetryTime = 0f;
        _state = StreamingCellState.Unloaded;
        DistanceToFocus = float.PositiveInfinity;
    }

    /// <summary>The production loader: the additive Addressables scene load, whose handle owns the unload.</summary>
    internal static async Task<IDisposable?> LoadSceneWithAddressablesAsync(string address, CancellationToken cancellationToken)
    {
        AssetService service = AssetService.Current
            ?? throw new InvalidOperationException(
                $"StreamingCell cannot load '{address}' because no AssetService is current.");
        return await service.LoadSceneAsync(address, LoadSceneMode.Additive, cancellationToken);
    }

    private async Task LoadAsync(
        Func<string, CancellationToken, Task<IDisposable?>> loader,
        CancellationToken cancellationToken)
    {
        try
        {
            IDisposable? handle = await loader(SceneAddress, cancellationToken);
            if (handle is null)
            {
                return;
            }

            if (_destroyed || _cancelRequested)
            {
                // Nobody will pump this arrival (the cell is gone, or the focus left): release it where it landed
                // instead of leaking an open additive scene.
                handle.Dispose();
                return;
            }

            _pendingHandle = handle;
        }
        catch (OperationCanceledException exception)
        {
            _loadError = exception;
        }
        catch (Exception exception)
        {
            _loadError = exception;
        }
    }

    private void DisposePendingHandle()
    {
        try
        {
            _pendingHandle?.Dispose();
        }
        catch (Exception exception)
        {
            Logger.Error($"[StreamingCell] Releasing a pending load of '{SceneAddress}' threw: {exception.Message}");
        }
        finally
        {
            _pendingHandle = null;
        }
    }

    private void DisposeLoadCancellation()
    {
        _loadCancellation?.Dispose();
        _loadCancellation = null;
    }
}
