using Overcore.Components;
using Overcore.Core.Logging;
using System.Numerics;

namespace Overcore.Core;

/// <summary>
/// Advances every streaming cell in a started scene for one frame (docs/render-pipeline.md §4.7): measures each
/// cell from the manager's focus, pumps finished loads on this thread, cancels loads the focus has abandoned,
/// spends the manager's per-frame unload/load budgets (farthest out first, nearest in first), and finally
/// switches each impostor to match what the detailed scene is doing. Runs after <c>LateUpdate</c>, so a focus
/// moved by a late script is measured where it ended the frame.
/// </summary>
/// <remarks>
/// Only started scenes stream: the editor viewport ticks unstarted scenes for its gizmos and billboards, and
/// opening or closing additive fragments there would fight the author. A scene with no active
/// <see cref="StreamingManager"/> is skipped whole — cells stay exactly as authored.
/// </remarks>
internal static class SceneStreamingStep
{
    internal static void Advance(Scene scene, float deltaTime)
    {
        if (!scene.IsStarted)
        {
            return;
        }

        StreamingManager? manager = null;
        List<StreamingCell> cells = [];

        // Snapshot the object list: a load finishing during this step opens an additive scene, and an unload
        // closes one; neither may disturb the enumeration of the host scene.
        foreach (GameObject gameObject in scene.GameObjects.ToList())
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            manager ??= gameObject.GetComponents<StreamingManager>()
                .FirstOrDefault(candidate => candidate.Enabled && !candidate.IsDestroyed);

            foreach (StreamingCell cell in gameObject.GetComponents<StreamingCell>().ToList())
            {
                if (cell.Enabled && !cell.IsDestroyed)
                {
                    cells.Add(cell);
                }
            }
        }

        if (manager is null)
        {
            return;
        }

        if (!manager.TryGetFocusPosition(scene, out Vector3 focusPosition))
        {
            // Nowhere to measure from: leave loads in flight and handles open rather than guessing.
            foreach (StreamingCell cell in cells)
            {
                cell.AdvanceClock(deltaTime);
            }

            return;
        }

        var entries = new List<(StreamingCell Cell, float Distance)>(cells.Count);
        foreach (StreamingCell cell in cells)
        {
            try
            {
                cell.AdvanceClock(deltaTime);
                float distance = cell.DistanceTo(focusPosition);
                cell.Pump(distance);
                entries.Add((cell, distance));
            }
            catch (Exception exception)
            {
                Logger.Error($"[Scene] Exception in StreamingCell pump on '{cell.GameObject?.Name}': {exception.Message}");
            }
        }

        // A load whose focus crossed the unload radius mid-flight is abandoned, not adopted.
        foreach ((StreamingCell cell, float distance) in entries)
        {
            if (cell.IsLoading && distance > cell.EffectiveUnloadRadius)
            {
                cell.CancelLoad();
            }
        }

        int unloadBudget = manager.EffectiveMaxUnloadsPerFrame;
        if (unloadBudget > 0)
        {
            foreach ((StreamingCell cell, float distance) in entries
                .Where(static entry => entry.Cell.ShouldUnload(entry.Distance))
                .OrderByDescending(static entry => entry.Distance))
            {
                if (unloadBudget <= 0)
                {
                    break;
                }

                cell.ReleaseDetailed();
                unloadBudget--;
            }
        }

        int loadBudget = manager.EffectiveMaxLoadsPerFrame;
        if (loadBudget > 0)
        {
            foreach ((StreamingCell cell, float distance) in entries
                .Where(static entry => entry.Cell.ShouldLoad(entry.Distance))
                .OrderBy(static entry => entry.Distance))
            {
                if (loadBudget <= 0)
                {
                    break;
                }

                if (cell.BeginLoad(manager.Loader, distance))
                {
                    loadBudget--;
                }
            }
        }

        foreach ((StreamingCell cell, float distance) in entries)
        {
            try
            {
                cell.ApplyImpostorVisibility(distance);
            }
            catch (Exception exception)
            {
                Logger.Error(
                    $"[Scene] Exception in StreamingCell impostor switch on '{cell.GameObject?.Name}': {exception.Message}");
            }
        }
    }
}
