using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>Advances the scene's animators and players on their update or physics clocks.</summary>
/// <remarks>
/// Rig builders bracket both clocks: they restore last frame's driven bones before any pose is
/// sampled (so the animation's baseline never inherits the rig's bend) and evaluate after the pose
/// is written, which is the Animation Rigging placement relative to <c>Update</c> and
/// <c>LateUpdate</c> in Unity. See <c>docs/rigging.md</c>.
/// </remarks>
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
        List<RigBuilder> rigs = Builders(scene);
        RestoreRigs(rigs);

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

        EvaluateRigs(rigs);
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
        List<RigBuilder> rigs = Builders(scene);
        RestoreRigs(rigs);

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

        EvaluateRigs(rigs);
    }

    /// <summary>The active rig builders in the scene, in scene order.</summary>
    private static List<RigBuilder> Builders(Scene scene)
    {
        List<RigBuilder> builders = [];
        foreach (GameObject gameObject in scene.GameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (RigBuilder builder in gameObject.GetComponents<RigBuilder>().ToList())
            {
                if (!builder.IsDestroyed)
                {
                    builders.Add(builder);
                }
            }
        }

        return builders;
    }

    /// <summary>
    /// Hands every driven bone back to the animation before this step samples anything, so a frame's
    /// baseline is the clip's pose and never the rig's last bend — the restore half of the rig's
    /// frame hygiene (docs/rigging.md).
    /// </summary>
    private static void RestoreRigs(List<RigBuilder> builders)
    {
        foreach (RigBuilder builder in builders)
        {
            try
            {
                builder.RestoreFrame();
            }
            catch (Exception ex)
            {
                Logger.Error(
                    $"[Scene] Exception in RigBuilder.RestoreFrame() on '{builder.GameObject?.Name}': {ex.Message}");
            }
        }
    }

    /// <summary>Evaluates every rig on the pose this step just wrote.</summary>
    private static void EvaluateRigs(List<RigBuilder> builders)
    {
        foreach (RigBuilder builder in builders)
        {
            if (builder.IsDestroyed)
            {
                continue;
            }

            try
            {
                builder.Evaluate();
            }
            catch (Exception ex)
            {
                Logger.Error(
                    $"[Scene] Exception in RigBuilder.Evaluate() on '{builder.GameObject?.Name}': {ex.Message}");
            }
        }
    }
}
