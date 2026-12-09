using Overcore.Animation;
using Overcore.Core;
using Overcore.Core.Logging;
using System.Reflection;

namespace Overcore.Components;

public partial class Animator
{
    /// <summary>
    /// Calls <c>OnAnimatorMove</c> on the scripts that implement it, and reports whether any did — the signal
    /// that a script owns the delta and the animator must not move the object itself.
    /// </summary>
    private bool DispatchAnimatorMove()
    {
        bool handled = false;

        foreach (Script script in AnimatorScripts())
        {
            if (!Implements(script, nameof(Script.OnAnimatorMove), Type.EmptyTypes))
            {
                continue;
            }

            handled = true;

            try
            {
                script.OnAnimatorMove();
            }
            catch (Exception ex)
            {
                Logger.Error($"[Animator] Exception in OnAnimatorMove on '{script.GameObject?.Name}': {ex.Message}");
            }
        }

        return handled;
    }

    /// <summary>
    /// Calls <c>OnAnimatorIK</c> per controller layer on the scripts that implement it — the hook §8's solvers
    /// run behind. Goals the scripts record are kept for the solvers to chase; until then they are data.
    /// </summary>
    private void DispatchAnimatorIK(AnimatorController controller)
    {
        for (int layer = 0; layer < controller.Layers.Count; layer++)
        {
            foreach (Script script in AnimatorScripts())
            {
                if (!Implements(script, nameof(Script.OnAnimatorIK), [typeof(int)]))
                {
                    continue;
                }

                try
                {
                    script.OnAnimatorIK(layer);
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Animator] Exception in OnAnimatorIK on '{script.GameObject?.Name}': {ex.Message}");
                }
            }
        }
    }

    /// <summary>The scripts this animator's hooks run on: its object's, that are on and unsuspended.</summary>
    private IEnumerable<Script> AnimatorScripts()
    {
        if (GameObject is not { } gameObject)
        {
            yield break;
        }

        foreach (Script script in gameObject.GetComponents<Script>())
        {
            if (script.IsDestroyed || !script.IsActive || !script.Enabled || script.IsSuspended)
            {
                continue;
            }

            yield return script;
        }
    }

    /// <summary>Whether a script's type overrides a hook, rather than inheriting the empty base.</summary>
    private static bool Implements(Script script, string hook, Type[] parameterTypes) =>
        script.GetType().GetMethod(
            hook,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: parameterTypes,
            modifiers: null) is { DeclaringType: { } declaring } && declaring != typeof(Script);

    /// <summary>Fires each layer's clip events for the interval the frame covered.</summary>
    private void FireEvents(AnimatorController controller)
    {
        if (GameObject is null)
        {
            return;
        }

        for (int index = 0; index < _machines.Count && index < controller.Layers.Count; index++)
        {
            _machines[index].FireEvents(_events, GameObject);
        }
    }
}
