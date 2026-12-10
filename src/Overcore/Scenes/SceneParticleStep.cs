using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>Steps every active particle system in the scene for one frame.</summary>
internal static class SceneParticleStep
{
    internal static void Advance(Scene scene, float deltaTime)
    {
        if (deltaTime <= 0f)
        {
            return;
        }

        int count = scene.GameObjects.Count;
        for (int index = 0; index < count && index < scene.GameObjects.Count; index++)
        {
            GameObject go = scene.GameObjects[index];
            if (!go.ActiveInHierarchy)
            {
                continue;
            }

            foreach (ParticleSystem ps in go.GetComponents<ParticleSystem>().ToList())
            {
                if (ps.IsDestroyed || !ps.Enabled)
                {
                    continue;
                }

                try
                {
                    ps.Step(deltaTime);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in ParticleSystem.Step() on '{go.Name}': {ex.Message}");
                }
            }
        }
    }
}
