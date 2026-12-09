namespace Overcore.Audio;

/// <summary>
/// Built-in environmental reverb presets matching Unity's <c>AudioReverbPreset</c>.
/// </summary>
public enum AudioReverbPreset
{
    Off,
    Generic,
    PaddedCell,
    Room,
    Bathroom,
    Livingroom,
    Stoneroom,
    Auditorium,
    Concerthall,
    Cave,
    Arena,
    Hangar,
    CarpetedHallway,
    Hallway,
    StoneCorridor,
    Alley,
    Forest,
    City,
    Mountains,
    Quarry,
    Plain,
    ParkingLot,
    SewerPipe,
    Underwater,
    User
}

/// <summary>
/// Normalized parameters driving the algorithmic stereo reverb DSP and <see cref="Components.AudioReverbZone"/> blending.
/// </summary>
public readonly record struct AudioReverbSettings(
    float RoomSize,
    float DecayTime,
    float Damping,
    float WetLevelDb,
    float DryLevelDb,
    float PreDelayMs,
    float HighFrequencyCutHz,
    float Diffusion,
    float StereoWidth)
{
    /// <summary>Silent reverb configuration (<see cref="AudioReverbPreset.Off"/>).</summary>
    public static AudioReverbSettings Off { get; } = new(
        RoomSize: 0.0f,
        DecayTime: 0.1f,
        Damping: 0.9f,
        WetLevelDb: AudioMath.MinDecibels,
        DryLevelDb: 0f,
        PreDelayMs: 0f,
        HighFrequencyCutHz: 5000f,
        Diffusion: 0.5f,
        StereoWidth: 1.0f);

    /// <summary>Clamps every parameter into a numerically safe operating range.</summary>
    public AudioReverbSettings Clamped() => new(
        RoomSize: Math.Clamp(AudioMath.Sanitize(RoomSize, 0.5f), 0f, 1f),
        DecayTime: Math.Clamp(AudioMath.Sanitize(DecayTime, 1.5f), 0.1f, 20f),
        Damping: Math.Clamp(AudioMath.Sanitize(Damping, 0.5f), 0f, 1f),
        WetLevelDb: Math.Clamp(AudioMath.Sanitize(WetLevelDb, -10f), AudioMath.MinDecibels, 6f),
        DryLevelDb: Math.Clamp(AudioMath.Sanitize(DryLevelDb, 0f), AudioMath.MinDecibels, 6f),
        PreDelayMs: Math.Clamp(AudioMath.Sanitize(PreDelayMs, 20f), 0f, 200f),
        HighFrequencyCutHz: Math.Clamp(AudioMath.Sanitize(HighFrequencyCutHz, 6000f), 400f, 20000f),
        Diffusion: Math.Clamp(AudioMath.Sanitize(Diffusion, 0.8f), 0f, 1f),
        StereoWidth: Math.Clamp(AudioMath.Sanitize(StereoWidth, 1f), 0f, 1f));

    /// <summary>Linearly interpolates two reverb configurations.</summary>
    public static AudioReverbSettings Lerp(AudioReverbSettings a, AudioReverbSettings b, float t)
    {
        float u = Math.Clamp(AudioMath.Sanitize(t), 0f, 1f);
        float inv = 1f - u;
        return new AudioReverbSettings(
            RoomSize: (a.RoomSize * inv) + (b.RoomSize * u),
            DecayTime: (a.DecayTime * inv) + (b.DecayTime * u),
            Damping: (a.Damping * inv) + (b.Damping * u),
            WetLevelDb: (a.WetLevelDb * inv) + (b.WetLevelDb * u),
            DryLevelDb: (a.DryLevelDb * inv) + (b.DryLevelDb * u),
            PreDelayMs: (a.PreDelayMs * inv) + (b.PreDelayMs * u),
            HighFrequencyCutHz: (a.HighFrequencyCutHz * inv) + (b.HighFrequencyCutHz * u),
            Diffusion: (a.Diffusion * inv) + (b.Diffusion * u),
            StereoWidth: (a.StereoWidth * inv) + (b.StereoWidth * u));
    }

    /// <summary>
    /// Computes a normalized weighted average across active reverb zones, plus the overall wet presence in <c>[0, 1]</c>.
    /// </summary>
    public static AudioReverbSettings Blend(
        ReadOnlySpan<(AudioReverbSettings Settings, float Weight)> zones,
        out float combinedWeight)
    {
        float totalWeight = 0f;
        float maxWeight = 0f;
        foreach ((_, float w) in zones)
        {
            if (!float.IsFinite(w) || w <= 0f) continue;
            totalWeight += w;
            if (w > maxWeight) maxWeight = w;
        }

        if (totalWeight <= 1.0e-5f)
        {
            combinedWeight = 0f;
            return Off;
        }

        float inv = 1f / totalWeight;
        float room = 0f, decay = 0f, damp = 0f, wetLin = 0f, dryLin = 0f, pre = 0f, hf = 0f, diff = 0f, width = 0f;
        foreach ((AudioReverbSettings raw, float w) in zones)
        {
            if (!float.IsFinite(w) || w <= 0f) continue;
            AudioReverbSettings s = raw.Clamped();
            float n = w * inv;
            room += s.RoomSize * n;
            decay += s.DecayTime * n;
            damp += s.Damping * n;
            wetLin += AudioMath.DecibelsToLinear(s.WetLevelDb) * n;
            dryLin += AudioMath.DecibelsToLinear(s.DryLevelDb) * n;
            pre += s.PreDelayMs * n;
            hf += s.HighFrequencyCutHz * n;
            diff += s.Diffusion * n;
            width += s.StereoWidth * n;
        }

        combinedWeight = Math.Clamp(maxWeight, 0f, 1f);
        return new AudioReverbSettings(
            room,
            decay,
            damp,
            AudioMath.LinearToDecibels(wetLin),
            AudioMath.LinearToDecibels(dryLin),
            pre,
            hf,
            diff,
            width).Clamped();
    }

    /// <summary>Returns canonical acoustic parameters for a Unity <see cref="AudioReverbPreset"/>.</summary>
    public static AudioReverbSettings FromPreset(AudioReverbPreset preset) => preset switch
    {
        AudioReverbPreset.Off => Off,
        AudioReverbPreset.Generic => new(0.55f, 1.49f, 0.42f, -8f, 0f, 11f, 7500f, 0.85f, 1.0f),
        AudioReverbPreset.PaddedCell => new(0.18f, 0.17f, 0.92f, -12f, 0f, 2f, 2400f, 0.65f, 0.6f),
        AudioReverbPreset.Room => new(0.32f, 0.40f, 0.58f, -11f, 0f, 3f, 6200f, 0.80f, 0.85f),
        AudioReverbPreset.Bathroom => new(0.45f, 1.49f, 0.22f, -4f, 0f, 11f, 9500f, 0.90f, 0.9f),
        AudioReverbPreset.Livingroom => new(0.38f, 0.50f, 0.78f, -14f, 0f, 4f, 3600f, 0.78f, 0.8f),
        AudioReverbPreset.Stoneroom => new(0.66f, 2.31f, 0.28f, -6f, 0f, 17f, 8200f, 0.88f, 0.95f),
        AudioReverbPreset.Auditorium => new(0.78f, 4.32f, 0.48f, -7f, 0f, 30f, 6000f, 0.92f, 1.0f),
        AudioReverbPreset.Concerthall => new(0.84f, 3.92f, 0.36f, -5f, 0f, 29f, 7000f, 0.96f, 1.0f),
        AudioReverbPreset.Cave => new(0.90f, 2.91f, 0.15f, -2f, 0f, 22f, 10500f, 0.94f, 1.0f),
        AudioReverbPreset.Arena => new(0.92f, 7.24f, 0.54f, -6f, 0f, 45f, 5200f, 0.95f, 1.0f),
        AudioReverbPreset.Hangar => new(0.95f, 10.05f, 0.62f, -4f, 0f, 52f, 4800f, 0.95f, 1.0f),
        AudioReverbPreset.CarpetedHallway => new(0.28f, 0.30f, 0.88f, -16f, 0f, 8f, 2800f, 0.70f, 0.7f),
        AudioReverbPreset.Hallway => new(0.56f, 1.49f, 0.45f, -8f, 0f, 14f, 6800f, 0.85f, 0.9f),
        AudioReverbPreset.StoneCorridor => new(0.68f, 2.70f, 0.25f, -5f, 0f, 20f, 8800f, 0.88f, 0.95f),
        AudioReverbPreset.Alley => new(0.52f, 1.49f, 0.38f, -9f, 0f, 16f, 7200f, 0.75f, 0.85f),
        AudioReverbPreset.Forest => new(0.60f, 1.49f, 0.76f, -14f, 0f, 36f, 3200f, 0.60f, 1.0f),
        AudioReverbPreset.City => new(0.64f, 1.49f, 0.52f, -13f, 0f, 32f, 5400f, 0.65f, 1.0f),
        AudioReverbPreset.Mountains => new(0.88f, 1.90f, 0.68f, -10f, 0f, 100f, 4000f, 0.55f, 1.0f),
        AudioReverbPreset.Quarry => new(0.80f, 1.49f, 0.30f, -6f, 0f, 48f, 8000f, 0.80f, 1.0f),
        AudioReverbPreset.Plain => new(0.42f, 1.49f, 0.82f, -20f, 0f, 55f, 3000f, 0.45f, 0.9f),
        AudioReverbPreset.ParkingLot => new(0.62f, 1.65f, 0.20f, -6f, 0f, 18f, 9200f, 0.85f, 0.95f),
        AudioReverbPreset.SewerPipe => new(0.74f, 2.81f, 0.32f, -1f, 0f, 21f, 6400f, 0.80f, 0.75f),
        AudioReverbPreset.Underwater => new(0.72f, 1.49f, 0.95f, -2f, -4f, 11f, 750f, 0.95f, 0.85f),
        _ => new(0.55f, 1.49f, 0.42f, -8f, 0f, 11f, 7500f, 0.85f, 1.0f)
    };
}
