namespace Overcore.Audio;

/// <summary>
/// Real-time stereo float32 audio DSP effect node attached to an <see cref="AudioMixerGroup"/> or
/// <see cref="Components.AudioListener"/>. Game scripts can implement this interface directly in C#
/// and optionally register custom types with <see cref="AudioDspEffectFactory.Register"/>.
/// </summary>
public interface IAudioDspEffect
{
    /// <summary>Stable serialization type key (e.g. <c>"LowPass"</c>, <c>"Compressor"</c>, <c>"Reverb"</c>).</summary>
    string TypeName { get; }

    /// <summary>Display name inside the mixer group strip.</summary>
    string Name { get; set; }

    /// <summary>When true, audio passes through untouched.</summary>
    bool Bypass { get; set; }

    /// <summary>
    /// Processes <paramref name="frames"/> interleaved stereo frames in place.
    /// <paramref name="sidechainStereo"/> is populated when another bus ducks/keys this effect.
    /// </summary>
    void Process(
        Span<float> interleavedStereo,
        int frames,
        int sampleRate,
        ReadOnlySpan<float> sidechainStereo = default);

    /// <summary>Clears internal delay lines and filter states.</summary>
    void Reset();

    /// <summary>Sets a named numeric parameter, returning false if the parameter does not exist.</summary>
    bool TrySetParameter(string name, float value);

    /// <summary>Reads a named numeric parameter, returning false if the parameter does not exist.</summary>
    bool TryGetParameter(string name, out float value);

    /// <summary>Returns a snapshot of all serializable parameter names and current values.</summary>
    IReadOnlyDictionary<string, float> GetParameters();

    /// <summary>Creates a fresh copy with identical parameters and cleared DSP state.</summary>
    IAudioDspEffect Clone();
}

/// <summary>Creates built-in and user-registered <see cref="IAudioDspEffect"/> nodes by <see cref="IAudioDspEffect.TypeName"/>.</summary>
public static class AudioDspEffectFactory
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Func<IAudioDspEffect>> Custom = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string typeName, Func<IAudioDspEffect> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentNullException.ThrowIfNull(factory);
        lock (Gate)
        {
            Custom[typeName.Trim()] = factory;
        }
    }

    public static bool Unregister(string typeName)
    {
        lock (Gate)
        {
            return Custom.Remove(typeName);
        }
    }

    public static IAudioDspEffect? Create(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        string key = typeName.Trim();
        lock (Gate)
        {
            if (Custom.TryGetValue(key, out Func<IAudioDspEffect>? customFactory))
            {
                return customFactory();
            }
        }

        return key.ToLowerInvariant() switch
        {
            "biquad" or "biquadfilter" or "lowpass" => new BiquadFilterEffect(BiquadFilterType.LowPass),
            "highpass" => new BiquadFilterEffect(BiquadFilterType.HighPass),
            "bandpass" => new BiquadFilterEffect(BiquadFilterType.BandPass),
            "notch" => new BiquadFilterEffect(BiquadFilterType.Notch),
            "lowshelf" => new BiquadFilterEffect(BiquadFilterType.LowShelf),
            "highshelf" => new BiquadFilterEffect(BiquadFilterType.HighShelf),
            "peakingeq" => new BiquadFilterEffect(BiquadFilterType.PeakingEq),
            "parametriceq" or "eq" => new ParametricEqEffect(),
            "compressor" or "duckvolume" => new CompressorEffect(),
            "limiter" => new LimiterEffect(),
            "distortion" => new DistortionEffect(),
            "delay" or "echo" => new DelayEffect(),
            "chorus" => new ChorusEffect(),
            "reverb" => new ReverbEffect(),
            _ => null
        };
    }
}
