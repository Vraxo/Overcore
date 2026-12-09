using Overcore.Animation;
using Overcore.Core.Logging;

namespace Overcore.Components;

public partial class Animator
{
    // ---------------------------------------------------------------- parameters

    public void SetFloat(string name, float value) => Set(name, value);

    public void SetFloat(int hash, float value) => Set(hash, value);

    public void SetInt(string name, int value) => Set(name, value);

    public void SetInt(int hash, int value) => Set(hash, value);

    public void SetBool(string name, bool value) => Set(name, value ? 1f : 0f);

    public void SetBool(int hash, bool value) => Set(hash, value ? 1f : 0f);

    /// <summary>
    /// Sets a trigger. A trigger is a bool a transition consumes when it fires, so setting it twice before it is read
    /// is still one trigger — which is why this stores a flag rather than counting.
    /// </summary>
    public void SetTrigger(string name) => Set(name, 1f);

    public void SetTrigger(int hash) => Set(hash, 1f);

    /// <summary>Clears a trigger by hand, for a script that wants to cancel a jump before it fires.</summary>
    public void ResetTrigger(string name) => Set(name, 0f);

    public float GetFloat(string name) => Controller?.FindParameter(name)?.FloatValue ?? 0f;

    public int GetInt(string name) => Controller?.FindParameter(name)?.IntValue ?? 0;

    public bool GetBool(string name) => Controller?.FindParameter(name)?.BoolValue ?? false;

    /// <summary>
    /// Moves a float toward a target over time instead of jumping, which is how a locomotion blend stops snapping.
    /// </summary>
    /// <param name="name">The parameter.</param>
    /// <param name="target">Where it is heading.</param>
    /// <param name="dampTime">Seconds to cover the distance; zero or less snaps.</param>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void SetFloat(string name, float target, float dampTime, float deltaTime)
    {
        AnimatorParameter? parameter = Controller?.FindParameter(name);

        if (parameter is null)
        {
            return;
        }

        if (dampTime <= 0f || deltaTime <= 0f)
        {
            parameter.FloatValue = target;
            _velocities.Remove(name);

            return;
        }

        // A critically damped spring, which is what `dampTime` names: the value accelerates from rest, overshoots
        // nothing, and settles — so a locomotion blend eases rather than snapping or decaying unevenly.
        float omega = 2f / dampTime;
        float x = omega * deltaTime;
        float decay = 1f / (1f + x + (0.48f * x * x) + (0.235f * x * x * x));

        float change = parameter.FloatValue - target;
        float temp = (_velocities.GetValueOrDefault(name) + (omega * change)) * deltaTime;
        float velocity = (_velocities.GetValueOrDefault(name) - (omega * temp)) * decay;

        _velocities[name] = velocity;

        parameter.FloatValue = target + ((change + temp) * decay);
    }

    /// <summary>True when a layer's state is the one named — Unity's <c>IsName("Run")</c>.</summary>
    public bool IsInState(string stateName, int layer = 0) =>
        string.Equals(Machine(layer)?.Current?.Name, stateName, StringComparison.Ordinal);

    /// <summary>
    /// Jumps straight to a state at a normalized time, with no transition — what a scrubber or a teleport uses.
    /// </summary>
    public void Play(string stateName, int layer = 0, float normalizedTime = 0f)
    {
        AnimatorState? state = Controller?.FindState(stateName, layer);

        if (state is null)
        {
            Logger.Warning($"[Animator] No state called '{stateName}' on layer {layer}.");

            return;
        }

        LayerMachine? machine = Machine(layer);

        machine?.Enter(state, normalizedTime, notify: true);
    }

    /// <summary>
    /// Writes a parameter, whether it was addressed by name or by hash. A name that is not in the controller is
    /// ignored rather than throwing — a script outliving a renamed parameter should go quiet, not take the frame down.
    /// </summary>
    private void Set(string name, float value)
    {
        AnimatorParameter? parameter = Controller?.FindParameter(name);

        if (parameter is not null)
        {
            Write(parameter, value);
        }
    }

    private void Set(int hash, float value)
    {
        AnimatorParameter? parameter = Controller?.FindParameter(hash);

        if (parameter is not null)
        {
            Write(parameter, value);
        }
    }

    /// <summary>
    /// Stores a value in the field its type actually uses. A caller passing a bool as 1f is not a float parameter
    /// being written by accident — the type on the controller decides which field the value lands in.
    /// </summary>
    private static void Write(AnimatorParameter parameter, float value)
    {
        switch (parameter.Type)
        {
            case AnimatorParameterType.Float:
                parameter.FloatValue = value;
                break;

            case AnimatorParameterType.Int:
                parameter.IntValue = (int)value;
                break;

            case AnimatorParameterType.Bool:
            case AnimatorParameterType.Trigger:
                parameter.BoolValue = value > 0f;
                break;
        }
    }

    /// <summary>A parameter lookup by hash, which is what a condition carries.</summary>
    private AnimatorParameter? ParameterLookup(int hash) => Controller?.FindParameter(hash);
}
