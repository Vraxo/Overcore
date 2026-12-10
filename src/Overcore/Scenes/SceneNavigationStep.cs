using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>Steps the scene's NavMesh surfaces, obstacles and agents for one frame.</summary>
internal static class SceneNavigationStep
{
    internal static void Advance(Scene scene, float deltaTime)
    {
        // Only advance NavMesh obstacles & agents when the scene has been started (play mode / runtime).
        if (!scene.IsStarted || deltaTime <= 0f)
        {
            return;
        }

        List<NavMeshSurface> surfaces = [];
        List<NavMeshObstacle> obstacles = [];
        List<NavMeshAgent> agents = [];

        int count = scene.GameObjects.Count;
        for (int index = 0; index < count && index < scene.GameObjects.Count; index++)
        {
            GameObject go = scene.GameObjects[index];
            if (!go.ActiveInHierarchy)
            {
                continue;
            }

            foreach (NavMeshSurface surface in go.GetComponents<NavMeshSurface>())
            {
                if (!surface.IsDestroyed && surface.Enabled)
                {
                    surfaces.Add(surface);
                }
            }

            foreach (NavMeshObstacle obstacle in go.GetComponents<NavMeshObstacle>())
            {
                if (!obstacle.IsDestroyed)
                {
                    obstacles.Add(obstacle);
                }
            }

            foreach (NavMeshAgent agent in go.GetComponents<NavMeshAgent>())
            {
                if (!agent.IsDestroyed && agent.Enabled)
                {
                    agents.Add(agent);
                }
            }
        }

        // If any carving obstacle moved beyond its threshold, rebuild active surfaces so agents replan cleanly.
        bool anyCarveDirty = false;
        foreach (NavMeshObstacle obstacle in obstacles)
        {
            if (obstacle.PollCarveDirty(deltaTime))
            {
                anyCarveDirty = true;
            }
        }

        if (anyCarveDirty)
        {
            foreach (NavMeshSurface surface in surfaces)
            {
                try
                {
                    surface.BuildNavMesh(scene.GameObjects);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in NavMeshSurface.BuildNavMesh() on '{surface.GameObject?.Name}': {ex.Message}");
                }
            }
        }

        foreach (NavMeshAgent agent in agents)
        {
            try
            {
                agent.Step(deltaTime, agents, obstacles);
            }
            catch (Exception ex)
            {
                Logger.Error($"[Scene] Exception in NavMeshAgent.Step() on '{agent.GameObject?.Name}': {ex.Message}");
            }
        }
    }

}
