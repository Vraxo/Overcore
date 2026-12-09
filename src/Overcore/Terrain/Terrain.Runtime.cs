using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

public sealed partial class Terrain : Component
{
    internal bool OwnsChunk(GameObject chunk) => _chunks.Contains(chunk);

    /// <summary>Appends the generated objects that should be submitted for rendering this frame.</summary>
    internal void AppendRenderObjects(List<GameObject> destination)
    {
        foreach (GameObject chunk in _chunks)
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
        if (!ShouldRender)
        {
            return;
        }

        EnsureBuilt();
        TerrainRuntime.Register(this);
    }

    /// <summary>
    /// Removes generated objects when this terrain's authored object has left the active scene. The component is
    /// not destroyed here: an editor may still hold a reference while a scene is being swapped.
    /// </summary>
    internal void SuspendForSceneChange()
    {
        SetChunksActive(false);
        DestroyChunks();
    }

    /// <summary>
    /// Registers or unregisters generated colliders against the physics world that owns them. A collider may have
    /// been registered to a world that has since been replaced (editor play/stop, scene switch), so ownership is
    /// explicit rather than inferred from the current active world.
    /// </summary>
    internal void SyncPhysicsRegistration(PhysicsSystem? world, bool physicsEnabled)
    {
        bool sceneStarted = GameObject?.scene?.IsStarted == true;
        bool shouldBeRegistered = world is not null
            && physicsEnabled
            && _generateCollider
            && ShouldRender
            && sceneStarted;

        foreach (GameObject chunkObject in _chunks)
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
