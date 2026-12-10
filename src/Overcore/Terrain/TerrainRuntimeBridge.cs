using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

internal sealed class TerrainRuntimeBridge
{
    private readonly Terrain _terrain;
    internal TerrainRuntimeBridge(Terrain terrain) { _terrain = terrain; }

    private bool Enabled => _terrain.Enabled;
    private bool IsDestroyed => _terrain.IsDestroyed;
    private bool HasAwoken => _terrain.HasAwoken;

    internal bool OwnsChunk(GameObject chunk) => _terrain._chunks.Contains(chunk);

    /// <summary>Appends the generated objects that should be submitted for rendering _terrain frame.</summary>
    internal void AppendRenderObjects(List<GameObject> destination)
    {
        foreach (GameObject chunk in _terrain._chunks)
        {
            if (!chunk.IsDestroyed && chunk.ActiveInHierarchy)
            {
                destination.Add(chunk);
            }
        }
    }

    /// <summary>
    /// Builds and registers the runtime objects when an editor shows a scene without starting its components.
    /// Safe to call repeatedly.
    /// </summary>
    internal void EnsureRuntimePresence()
    {
        if (!_terrain.ShouldRender)
        {
            return;
        }

        _terrain.EnsureBuilt();
        TerrainRuntime.Register(_terrain);
    }

    /// <summary>
    /// Removes generated objects when _terrain terrain's authored object has left the active scene. The component is
    /// not destroyed here: an editor may still hold a reference while a scene is being swapped.
    /// </summary>
    internal void SuspendForSceneChange()
    {
        _terrain.ChunkManager.SetChunksActive(false);
        _terrain.ChunkManager.DestroyChunks();
    }

    /// <summary>
    /// Registers or unregisters generated colliders against the physics world that owns them. A collider may have
    /// been registered to a world that has since been replaced (editor play/stop, scene switch), so ownership is
    /// explicit rather than inferred from the current active world.
    /// </summary>
    internal void SyncPhysicsRegistration(PhysicsSystem? world, bool physicsEnabled)
    {
        bool sceneStarted = _terrain.GameObject?.scene?.IsStarted == true;
        bool shouldBeRegistered = world is not null
            && physicsEnabled
            && _terrain._generateCollider
            && _terrain.ShouldRender
            && sceneStarted;

        foreach (GameObject chunkObject in _terrain._chunks)
        {
            if (chunkObject.IsDestroyed)
            {
                continue;
            }

            MeshCollider? collider = chunkObject.GetComponent<MeshCollider>();
            if (collider is null)
            {
                continue;
            }

            bool registeredHere = collider.IsRegistered
                && ReferenceEquals(collider.RegisteredWorld, world);
            bool shouldRun = shouldBeRegistered && chunkObject.ActiveInHierarchy;

            if (!shouldRun || !registeredHere)
            {
                if (collider.IsRegistered)
                {
                    collider.UnregisterFromWorld();
                }

                if (!shouldRun)
                {
                    continue;
                }
            }

            if (!collider.IsRegistered)
            {
                collider.RegisterTo(world!);
            }
        }
    }
}
