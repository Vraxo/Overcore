using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>
/// Runs the scene's scripts: start-on-first-tick, update, coroutines and invokes, late update, and the fixed step.
/// </summary>
internal sealed class SceneScriptTicker
{
    private readonly Scene _scene;

    public SceneScriptTicker(Scene scene) => _scene = scene;

    /// <summary>
    /// Runs Start() on a script, once: a rigid body gets its physics body first. A throw is logged and holds the
    /// script back (<see cref="Script.IsSuspended"/>), so it is not thrown again every frame.
    /// </summary>
    internal static void StartScript(GameObject gameObject, Script script, PhysicsSystem physicsSystem)
    {
        script.HasStarted = true;
        Logger.Info($"[Scene] Initializing script '{script.GetType().Name}' on '{gameObject.Name}'");

        if (script is RigidBody rb)
        {
            try
            {
                rb.Initialize(physicsSystem);
            }
            catch (Exception ex)
            {
                Logger.Error($"[Scene] Failed to initialize RigidBody on '{gameObject.Name}': {ex.Message}");
            }
        }

        try
        {
            script.Start();
        }
        catch (Exception ex)
        {
            Logger.Error($"[Scene] Exception in {script.GetType().Name}.Start() on '{gameObject.Name}': {ex.Message}\n{ex.StackTrace}");
            script.IsSuspended = true;
        }
    }

    internal void TickUpdate(GameObject gameObject, Script script, float deltaTime)
    {
        if (script.IsDestroyed || !script.Enabled || script.IsSuspended)
        {
            return;
        }

        // Switched on after the scene was started, or off when it was: Start() runs now, before the first tick. A
        // scene that was never started — the desktop editor's edit mode — starts nothing here.
        if (!script.HasStarted && _scene.PhysicsWorld is { } physicsSystem)
        {
            if (!script.IsActive)
            {
                script.AwakeComponent();
            }

            if (!script.IsActive)
            {
                return;
            }

            StartScript(gameObject, script, physicsSystem);

            if (script.IsSuspended || !script.IsActive)
            {
                return;
            }
        }

        try
        {
            script.Update(deltaTime);
        }
        catch (Exception ex)
        {
            Logger.Error($"[Scene] Exception in {script.GetType().Name}.Update() on '{gameObject.Name}': {ex.Message}");
            script.IsSuspended = true;
        }
    }

    internal void AdvanceCoroutines(CoroutinePhase phase, float deltaTime)
    {
        int count = _scene.GameObjects.Count;

        for (int index = 0; index < count && index < _scene.GameObjects.Count; index++)
        {
            GameObject gameObject = _scene.GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Script script in gameObject.GetComponents<Script>().ToList())
            {
                if (script.IsDestroyed || !script.IsActive || script.IsSuspended)
                {
                    continue;
                }

                if (phase == CoroutinePhase.Update && deltaTime > 0.0f)
                {
                    script.TickInvokes(deltaTime);
                }

                try
                {
                    script.TickCoroutines(phase, _scene.Clock);
                }
                catch (Exception ex)
                {
                    Logger.Error(
                        $"[Scene] Exception in a {script.GetType().Name} coroutine on '{gameObject.Name}': {ex.Message}");
                    script.IsSuspended = true;
                }
            }
        }
    }

    internal void AdvanceLateUpdate()
    {
        int count = _scene.GameObjects.Count;

        for (int index = 0; index < count && index < _scene.GameObjects.Count; index++)
        {
            GameObject gameObject = _scene.GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Script script in gameObject.GetComponents<Script>().ToList())
            {
                if (script.IsDestroyed || !script.IsActive || script.IsSuspended)
                {
                    continue;
                }

                try
                {
                    script.LateUpdate();
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in {script.GetType().Name}.LateUpdate() on '{gameObject.Name}': {ex.Message}");
                    script.IsSuspended = true;
                }
            }
        }
    }

    /// <summary>
    /// Runs <see cref="Script.FixedUpdate"/> on every active script, and the coroutines waiting for a step. The
    /// physics world raises this before each step it simulates.
    /// </summary>
    /// <param name="step">The step's length in seconds.</param>
    internal void OnFixedStep(float step)
    {
        int count = _scene.GameObjects.Count;

        for (int index = 0; index < count && index < _scene.GameObjects.Count; index++)
        {
            GameObject gameObject = _scene.GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Script script in gameObject.GetComponents<Script>().ToList())
            {
                if (script.IsDestroyed || !script.IsActive || script.IsSuspended)
                {
                    continue;
                }

                try
                {
                    script.FixedUpdate();
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in {script.GetType().Name}.FixedUpdate() on '{gameObject.Name}': {ex.Message}");
                    script.IsSuspended = true;
                }

                try
                {
                    script.TickCoroutines(CoroutinePhase.Fixed, _scene.Clock);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Scene] Exception in a {script.GetType().Name} coroutine on '{gameObject.Name}': {ex.Message}");
                    script.IsSuspended = true;
                }
            }
        }

        SceneAnimationStep.AdvanceFixed(_scene, step);

        _ = step;
    }
}
