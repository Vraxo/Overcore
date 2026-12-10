using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>Advances the scene's animators and players on their update or physics clocks.</summary>
internal static class SceneAnimationStep
{
    /// <summary>
    /// Advances every <see cref="AnimationPlayer"/> and writes its pose, between <c>Update</c> and <c>LateUpdate</c>.
    /// </summary>
    /// <remarks>
    /// That placement is Unity's and it matters: a script that moves a bone in <c>Update</c> is overridden by the clip
    /// that drives it, and a script that wants the final pose reads it in <c>LateUpdate</c>. An <see cref="AnimationPlayer"/>
    /// whose clock is paused still applies its pose, so a scrubber needs no playback.
    /// </remarks>
    /// <param name="deltaTime">Seconds since the previous frame, in scaled time.</param>
    internal static void Advance(Scene scene, float deltaTime)
    {
        int count = scene.GameObjects.Count;

        for (int index = 0; index < count && index < scene.GameObjects.Count; index++)
        {
            GameObject gameObject = scene.GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (AnimationPlayer animation in gameObject.GetComponents<AnimationPlayer>().ToList())
            {
                if (animation.IsDestroyed || !animation.IsActive)
                {
                    continue;
                }

                try
                {
                    animation.Advance(animation.UseUnscaledTime
                        ? Time.UnscaledDeltaTime
                        : deltaTime);
                }
                catch (Exception ex)
                {
                    Logger.Error(
                        $"[Scene] Exception in AnimationPlayer.Advance() on '{gameObject.Name}': {ex.Message}");
                }
            }

            // An Animator that asked for the physics phase is stepped by OnFixedStep instead, so it is skipped here
            // rather than advanced twice in one frame.
            foreach (Animator animator in gameObject.GetComponents<Animator>().ToList())
            {
                if (animator.IsDestroyed || !animator.IsActive ||
                    animator.UpdateMode == AnimatorUpdateMode.AnimatePhysics)
                {
                    continue;
                }

                try
                {
                    animator.Advance(animator.UpdateMode == AnimatorUpdateMode.UnscaledTime
                        ? Time.UnscaledDeltaTime
                        : deltaTime);
                }
                catch (Exception ex)
                {
                    Logger.Error(
                        $"[Scene] Exception in Animator.Advance() on '{gameObject.Name}': {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Advances the animators that asked for the physics phase, once per fixed step and after the step's physics.
    /// </summary>
    /// <remarks>
    /// This is what a pose that drives colliders needs: an AnimationMode of <c>AnimatePhysics</c> means the pose is
    /// computed on the fixed clock, so a hitbox moved by a clip lands on the same schedule the solver runs on.
    /// </remarks>
    /// <param name="step">The step's length in seconds.</param>
    internal static void AdvanceFixed(Scene scene, float step)
    {
        int count = scene.GameObjects.Count;

        for (int index = 0; index < count && index < scene.GameObjects.Count; index++)
        {
            GameObject gameObject = scene.GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Animator animator in gameObject.GetComponents<Animator>().ToList())
            {
                if (animator.IsDestroyed || !animator.IsActive ||
                    animator.UpdateMode != AnimatorUpdateMode.AnimatePhysics)
                {
                    continue;
                }

                try
                {
                    animator.Advance(step);
                }
                catch (Exception ex)
                {
                    Logger.Error(
                        $"[Scene] Exception in Animator.Advance() on '{gameObject.Name}': {ex.Message}");
                }
            }
        }
    }
}
