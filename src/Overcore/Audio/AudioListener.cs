using Overcore.Attributes;
using Overcore.Audio;
using Overcore.Core;
using Overcore.Utils;

namespace Overcore.Components;

/// <summary>
/// Represents the active ear in the scene (Unity's <c>AudioListener</c>).
/// Unlike the legacy stub, <see cref="AudioSystem"/> discovers any active enabled listener in the scene
/// (preferring one on <see cref="Scene.MainCamera"/> when multiple exist), tracks its world velocity for
/// Doppler, supports global <see cref="Volume"/> and <see cref="Pause"/>, listener insert DSP effects, and
/// live PCM capture via <see cref="GetOutputData"/>.
/// </summary>
public class AudioListener : Component
{
    private static float _globalVolume = 1.0f;
    private float _gain = 1.0f;
    private readonly List<IAudioDspEffect> _effects = [];

    /// <summary>Global master listener volume multiplier (Unity's <c>AudioListener.volume</c>).</summary>
    public static float Volume
    {
        get => _globalVolume;
        set => _globalVolume = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 4f);
    }

    /// <summary>
    /// Pauses all active voices except those marked <see cref="AudioSource.IgnoreListenerPause"/>
    /// (Unity's <c>AudioListener.pause</c>).
    /// </summary>
    public static bool Pause { get; set; }

    /// <summary>Per-listener local gain multiplier applied on top of <see cref="Volume"/>.</summary>
    [Range(0f, 2f, 0.01f)]
    public float Gain
    {
        get => _gain;
        set => _gain = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 2f);
    }

    /// <summary>How Doppler velocity is measured for this listener.</summary>
    public AudioVelocityUpdateMode VelocityUpdateMode { get; set; } = AudioVelocityUpdateMode.Auto;

    /// <summary>Optional post-mix DSP effect chain applied at the listener stage before the master limiter.</summary>
    [HideInInspector]
    public IList<IAudioDspEffect> Effects => _effects;

    /// <summary>Effective combined listener gain (<see cref="Volume"/> * <see cref="Gain"/>).</summary>
    [HideInInspector]
    public float EffectiveVolume => _globalVolume * _gain;

    /// <summary>
    /// Copies recent rendered output samples for <paramref name="channel"/> (<c>0</c> = left, <c>1</c> = right)
    /// into <paramref name="samples"/> (Unity's <c>AudioListener.GetOutputData</c>).
    /// </summary>
    public static void GetOutputData(float[] samples, int channel = 0)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (AudioSystem.Active is { } system)
        {
            system.GetOutputData(samples, channel);
        }
        else
        {
            Array.Clear(samples);
        }
    }

    /// <summary>Resets global static listener state back to defaults (useful for test isolation).</summary>
    public static void ResetGlobalState()
    {
        _globalVolume = 1.0f;
        Pause = false;
    }
}
