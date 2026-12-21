using Overcore.Components;
using Overcore.Core.Logging;

namespace Overcore.Core;

/// <summary>
/// Steps every sprite renderer and line beam in the scene for one frame: billboard
/// orientation and ribbon rebuilds ride the main camera. Runs like the particle step —
/// part of the scene update, so it works in the editor viewport as well as at runtime.
/// </summary>
internal static class SceneBillboardStep
{
    internal static void Advance(Scene scene)
    {
        Camera? camera = scene.MainCamera;

        int count = scene.GameObjects.Count;
        for (int index = 0; index < count && index < scene.GameObjects.Count; index++)
        {
            GameObject go = scene.GameObjects[index];
            if (!go.ActiveInHierarchy)
            {
                continue;
            }

            foreach (SpriteRenderer sprite in go.GetComponents<SpriteRenderer>().ToList())
            {
                if (sprite.IsDestroyed)
                {
                    continue;
                }

                try
                {
                    sprite.Step(camera);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in SpriteRenderer.Step() on '{go.Name}': {ex.Message}");
                }
            }

            foreach (LineBeam beam in go.GetComponents<LineBeam>().ToList())
            {
                if (beam.IsDestroyed)
                {
                    continue;
                }

                try
                {
                    beam.Step(camera);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in LineBeam.Step() on '{go.Name}': {ex.Message}");
                }
            }
        }
    }
}
