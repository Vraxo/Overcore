using Overcore.Components;
using Overcore.Core;

namespace Overcore.Audio;

/// <summary>Lifecycle state of a single mixing voice.</summary>
public enum AudioVoiceState
{
    Stopped,
    Scheduled,
    Playing,
    Paused
}

/// <summary>
/// One playing instance of an <see cref="AudioClip"/> inside <see cref="AudioMixerEngine"/>.
/// Powers main <see cref="AudioSource"/> voices, concurrent <c>PlayOneShot</c> voices, and transient
/// <c>PlayClipAtPoint</c> voices, with transparent virtualization, pitch/reverse resampling, sample-accurate
/// DSP scheduling, and per-voice occlusion low-pass filtering.
/// </summary>
internal sealed class AudioVoice : IDisposable
{
    private const int StreamWindowFrames = 2048;
    private const int PromotionFadeFrames = 32;

    private readonly BiquadFilterEffect _occlusionFilter = new(BiquadFilterType.LowPass) { Q = 0.70710678f };
    private IAudioSampleStream? _stream;
    private float[]? _streamBuffer;
    private long _streamWindowStart = -1;
    private int _streamWindowCount;

    private bool _wasVirtual;
    private int _promotionFadeRemaining;
    private bool _disposed;

    public AudioVoice(long id, AudioClip clip, AudioSource? owner, bool isOneShot, AudioRandomContainer? container = null)
    {
        Id = id;
        Clip = clip;
        Owner = owner;
        IsOneShot = isOneShot;
        SourceContainer = container;
        ClipName = clip.Name;
        OwnerName = owner?.GameObject?.Name ?? "OneShot";

        if (clip.LoadType == AudioClipLoadType.Streaming)
        {
            _stream = clip.OpenStream();
            if (_stream is not null)
            {
                _streamBuffer = new float[StreamWindowFrames * clip.Channels];
            }
        }
    }

    public long Id { get; }
    public AudioClip Clip { get; }
    public AudioSource? Owner { get; }
    public AudioRandomContainer? SourceContainer { get; }
    public bool IsOneShot { get; }
    public string ClipName { get; }
    public string OwnerName { get; set; }

    public AudioVoiceState State { get; set; } = AudioVoiceState.Stopped;
    public bool IsVirtual { get; private set; }

    /// <summary>Exact playhead position in clip source frames (may be fractional for resampling).</summary>
    public double SamplePosition { get; set; }

    /// <summary>Source playback pitch multiplier (negative = reverse playback).</summary>
    public float Pitch { get; set; } = 1f;

    /// <summary>Per-voice volume scalar (used for <c>PlayOneShot(clip, volumeScale)</c> and random containers).</summary>
    public float VolumeScale { get; set; } = 1f;

    /// <summary>Per-voice pitch scalar (used for random containers).</summary>
    public float PitchScale { get; set; } = 1f;

    public bool Loop { get; set; }
    public bool Mute { get; set; }
    public bool IgnoreListenerPause { get; set; }
    public bool BypassEffects { get; set; }

    /// <summary>Unity priority: <c>0</c> = highest, <c>128</c> = default, <c>256</c> = lowest.</summary>
    public int Priority { get; set; } = 128;

    /// <summary>Optional sample-accurate start timestamp in engine <c>DspTime</c> seconds (<c>&lt;= 0</c> = immediate).</summary>
    public double ScheduledStartDspTime { get; set; } = -1d;

    /// <summary>Optional sample-accurate stop timestamp in engine <c>DspTime</c> seconds (<c>&lt;= 0</c> = none).</summary>
    public double ScheduledEndDspTime { get; set; } = -1d;

    /// <summary>Optional world position override for <c>AudioSource.PlayClipAtPoint</c> transient voices.</summary>
    public System.Numerics.Vector3 FixedWorldPosition { get; set; }

    /// <summary>Stored base volume for <c>AudioSource.PlayClipAtPoint</c> transient voices.</summary>
    public float FixedWorldVolume { get; set; } = 1f;

    /// <summary>True when this voice belongs to <c>PlayClipAtPoint</c> (no owning <see cref="AudioSource"/>).</summary>
    public bool IsWorldPointVoice => Owner is null;

    /// <summary>Target mixer group resolved for the current frame.</summary>
    public AudioMixerGroup? TargetGroup { get; set; }

    /// <summary>Spatialization result computed for this voice.</summary>
    public AudioSpatialResult Spatial { get; set; }

    /// <summary>Smoothed occlusion strength in <c>[0, 1]</c>.</summary>
    public float OcclusionFactor { get; set; }

    /// <summary>Target low-pass frequency when fully occluded.</summary>
    public float OcclusionLowPassHz { get; set; } = 900f;

    /// <summary>Effective audibility including target mixer bus linear gain, used for virtualization ranking.</summary>
    public float EffectiveAudibility { get; set; }

    public bool IsLive => State is AudioVoiceState.Playing or AudioVoiceState.Scheduled or AudioVoiceState.Paused;

    public bool IsActiveForBudget(bool listenerPaused)
    {
        if (State == AudioVoiceState.Stopped || State == AudioVoiceState.Paused) return false;
        if (listenerPaused && !IgnoreListenerPause) return false;
        return true;
    }

    public void SetVirtual(bool isVirtual)
    {
        if (IsVirtual && !isVirtual && _wasVirtual)
        {
            _promotionFadeRemaining = PromotionFadeFrames;
        }

        _wasVirtual = isVirtual;
        IsVirtual = isVirtual;
    }

    public void PrepareStart(double startDspTime = -1d)
    {
        int totalFrames = Clip.Samples;
        float combinedPitch = Pitch * PitchScale;
        if (combinedPitch < 0f && SamplePosition <= 0.001 && totalFrames > 0)
        {
            SamplePosition = totalFrames - 1;
        }

        ScheduledStartDspTime = startDspTime;
        State = startDspTime > 0d ? AudioVoiceState.Scheduled : AudioVoiceState.Playing;
    }

    /// <summary>
    /// Advances a virtualized voice's playhead without decoding or filtering samples, keeping time/loops exact.
    /// </summary>
    public void AdvanceVirtual(int frames, int outputSampleRate, double blockStartDspTime, float groupPitch)
    {
        if (!ComputeActiveFrameWindow(frames, outputSampleRate, blockStartDspTime, out int startFrame, out int endFrame, out bool hitsEnd))
        {
            return;
        }

        int activeFrames = endFrame - startFrame;
        int totalFrames = Clip.Samples;
        if (activeFrames <= 0 || totalFrames <= 0)
        {
            if (hitsEnd || totalFrames <= 0) State = AudioVoiceState.Stopped;
            return;
        }

        double step = ComputeFrameStep(outputSampleRate, groupPitch);
        SamplePosition += step * activeFrames;

        if (!WrapOrClampPosition(totalFrames, step))
        {
            State = AudioVoiceState.Stopped;
            return;
        }

        if (hitsEnd)
        {
            State = AudioVoiceState.Stopped;
        }
    }

    /// <summary>Renders and mixes this voice into <paramref name="groupBuffer"/> (and optionally <paramref name="reverbBuffer"/>).</summary>
    public void RenderInto(
        Span<float> groupBuffer,
        Span<float> reverbBuffer,
        int frames,
        int outputSampleRate,
        double blockStartDspTime,
        float groupPitch,
        float activeReverbWeight)
    {
        if (!ComputeActiveFrameWindow(frames, outputSampleRate, blockStartDspTime, out int startFrame, out int endFrame, out bool hitsEnd))
        {
            return;
        }

        int totalFrames = Clip.Samples;
        int channels = Clip.Channels;
        if (totalFrames <= 0 || channels <= 0 || !Clip.HasSampleData)
        {
            State = AudioVoiceState.Stopped;
            return;
        }

        double step = ComputeFrameStep(outputSampleRate, groupPitch);
        if (Mute)
        {
            SamplePosition += step * (endFrame - startFrame);
            if (!WrapOrClampPosition(totalFrames, step) || hitsEnd)
            {
                State = AudioVoiceState.Stopped;
            }
            return;
        }

        float volScale = MathF.Max(0f, AudioMath.Sanitize(VolumeScale, 1f));
        AudioSpatialResult sp = Spatial;
        float reverbSend = activeReverbWeight > 1.0e-4f
            ? sp.EffectiveReverbSend * activeReverbWeight
            : 0f;

        float effectiveOcc = Math.Clamp(OcclusionFactor * sp.EffectiveSpatialBlend, 0f, 1f);
        bool applyOcclusionFilter = !BypassEffects && effectiveOcc > 0.002f && OcclusionLowPassHz < 19500f;
        if (applyOcclusionFilter)
        {
            float targetHz = Math.Clamp(OcclusionLowPassHz, 100f, 20000f);
            // Logarithmic perceptual cutoff interpolation from 20 kHz down to targetHz.
            _occlusionFilter.CutoffHz = 20000f * MathF.Pow(targetHz / 20000f, effectiveOcc);
        }

        float[]? raw = Clip.RawSamples;
        bool writeReverb = reverbSend > 1.0e-5f && reverbBuffer.Length >= frames * 2;
        double pos = SamplePosition;

        for (int f = startFrame; f < endFrame; f++)
        {
            if (pos < 0.0 || pos >= totalFrames)
            {
                if (!WrapPosition(ref pos, totalFrames, step))
                {
                    State = AudioVoiceState.Stopped;
                    break;
                }
            }

            long i0 = (long)Math.Floor(pos);
            float frac = (float)(pos - i0);
            long i1 = i0 + 1;
            if (i1 >= totalFrames)
            {
                i1 = Loop ? 0 : totalFrames - 1;
            }

            float outL;
            float outR;

            if (channels == 1)
            {
                float s0 = ReadSample(raw, i0, 0, 1);
                float s1 = ReadSample(raw, i1, 0, 1);
                float sample = s0 + ((s1 - s0) * frac);
                outL = sample * sp.MonoGainL * volScale;
                outR = sample * sp.MonoGainR * volScale;
            }
            else if (channels == 2)
            {
                float l0 = ReadSample(raw, i0, 0, 2);
                float r0 = ReadSample(raw, i0, 1, 2);
                float l1 = ReadSample(raw, i1, 0, 2);
                float r1 = ReadSample(raw, i1, 1, 2);
                float inL = l0 + ((l1 - l0) * frac);
                float inR = r0 + ((r1 - r0) * frac);
                outL = ((inL * sp.GainLL) + (inR * sp.GainRL)) * volScale;
                outR = ((inL * sp.GainLR) + (inR * sp.GainRR)) * volScale;
            }
            else
            {
                ReadDownmixedStereo(raw, i0, channels, out float l0, out float r0);
                ReadDownmixedStereo(raw, i1, channels, out float l1, out float r1);
                float inL = l0 + ((l1 - l0) * frac);
                float inR = r0 + ((r1 - r0) * frac);
                outL = ((inL * sp.GainLL) + (inR * sp.GainRL)) * volScale;
                outR = ((inL * sp.GainLR) + (inR * sp.GainRR)) * volScale;
            }

            if (applyOcclusionFilter)
            {
                _occlusionFilter.ProcessSamplePair(ref outL, ref outR, outputSampleRate);
            }

            if (_promotionFadeRemaining > 0)
            {
                float ramp = 1f - (_promotionFadeRemaining / (float)PromotionFadeFrames);
                outL *= ramp;
                outR *= ramp;
                _promotionFadeRemaining--;
            }

            int dst = f * 2;
            groupBuffer[dst] += outL;
            groupBuffer[dst + 1] += outR;

            if (writeReverb)
            {
                reverbBuffer[dst] += outL * reverbSend;
                reverbBuffer[dst + 1] += outR * reverbSend;
            }

            pos += step;
        }

        SamplePosition = pos;
        if (State == AudioVoiceState.Playing && (pos < 0.0 || pos >= totalFrames))
        {
            if (!WrapOrClampPosition(totalFrames, step))
            {
                State = AudioVoiceState.Stopped;
            }
        }

        if (hitsEnd)
        {
            State = AudioVoiceState.Stopped;
        }
    }

    private bool ComputeActiveFrameWindow(
        int frames,
        int sampleRate,
        double blockStartDspTime,
        out int startFrame,
        out int endFrame,
        out bool hitsScheduledEnd)
    {
        startFrame = 0;
        endFrame = frames;
        hitsScheduledEnd = false;

        if (State is AudioVoiceState.Stopped or AudioVoiceState.Paused)
        {
            return false;
        }

        double blockDuration = frames / (double)sampleRate;
        double blockEndDspTime = blockStartDspTime + blockDuration;

        if (State == AudioVoiceState.Scheduled)
        {
            if (ScheduledStartDspTime >= blockEndDspTime)
            {
                return false;
            }

            if (ScheduledStartDspTime > blockStartDspTime)
            {
                startFrame = Math.Clamp((int)Math.Round((ScheduledStartDspTime - blockStartDspTime) * sampleRate), 0, frames);
            }

            State = AudioVoiceState.Playing;
            ScheduledStartDspTime = -1d;
        }

        if (ScheduledEndDspTime >= 0d)
        {
            if (ScheduledEndDspTime <= blockStartDspTime)
            {
                State = AudioVoiceState.Stopped;
                return false;
            }

            if (ScheduledEndDspTime < blockEndDspTime)
            {
                endFrame = Math.Clamp((int)Math.Round((ScheduledEndDspTime - blockStartDspTime) * sampleRate), startFrame, frames);
                hitsScheduledEnd = true;
            }
        }

        return endFrame > startFrame || hitsScheduledEnd;
    }

    private double ComputeFrameStep(int outputSampleRate, float groupPitch)
    {
        float p = AudioMath.Sanitize(Pitch, 1f) *
                  AudioMath.Sanitize(PitchScale, 1f) *
                  AudioMath.Sanitize(groupPitch, 1f) *
                  MathF.Max(0.05f, AudioMath.Sanitize(Spatial.DopplerPitch, 1f));
        return p * (Clip.Frequency / (double)Math.Max(1, outputSampleRate));
    }

    private bool WrapOrClampPosition(int totalFrames, double step)
    {
        double pos = SamplePosition;
        bool alive = WrapPosition(ref pos, totalFrames, step);
        SamplePosition = pos;
        return alive;
    }

    private bool WrapPosition(ref double pos, int totalFrames, double step)
    {
        if (totalFrames <= 0) return false;
        if (step >= 0.0)
        {
            if (pos < totalFrames) return true;
            if (!Loop)
            {
                pos = totalFrames;
                return false;
            }

            pos %= totalFrames;
            return true;
        }

        if (pos >= 0.0) return true;
        if (!Loop)
        {
            pos = 0.0;
            return false;
        }

        pos = totalFrames + (pos % totalFrames);
        if (pos >= totalFrames) pos -= totalFrames;
        return true;
    }

    private float ReadSample(float[]? raw, long frame, int channel, int channels)
    {
        if (raw is not null)
        {
            long idx = (frame * channels) + channel;
            return (ulong)idx < (ulong)raw.Length ? raw[idx] : 0f;
        }

        if (_stream is null || _streamBuffer is null) return 0f;
        if (frame < _streamWindowStart || frame >= _streamWindowStart + _streamWindowCount)
        {
            RefillStreamWindow(frame);
        }

        long localFrame = frame - _streamWindowStart;
        if (localFrame < 0 || localFrame >= _streamWindowCount) return 0f;
        return _streamBuffer[(localFrame * channels) + channel];
    }

    private void ReadDownmixedStereo(float[]? raw, long frame, int channels, out float left, out float right)
    {
        // Standard fold-down: even channels -> L, odd -> R; for 5.1/7.1 channel 2 (center) feeds both at -3 dB.
        float l = 0f;
        float r = 0f;
        if (channels >= 3)
        {
            l += ReadSample(raw, frame, 0, channels);
            r += ReadSample(raw, frame, 1, channels);
            float center = ReadSample(raw, frame, 2, channels) * 0.70710678f;
            l += center;
            r += center;
            for (int c = 3; c < channels; c++)
            {
                float s = ReadSample(raw, frame, c, channels) * 0.5f;
                if ((c & 1) == 0) l += s; else r += s;
            }

            left = l;
            right = r;
            return;
        }

        left = ReadSample(raw, frame, 0, channels);
        right = channels > 1 ? ReadSample(raw, frame, 1, channels) : left;
    }

    private void RefillStreamWindow(long targetFrame)
    {
        if (_stream is null || _streamBuffer is null) return;
        long start = Math.Clamp(targetFrame, 0, Math.Max(0, _stream.TotalFrames - 1));
        // When scrubbing backwards, align window before targetFrame to prevent thrashing on every sample.
        if (Pitch * PitchScale < 0f && start > 0)
        {
            start = Math.Max(0, start - (StreamWindowFrames - 2));
        }

        _stream.SeekFrame(start);
        _streamWindowStart = start;
        _streamWindowCount = _stream.ReadFrames(_streamBuffer);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream?.Dispose();
        _stream = null;
        _streamBuffer = null;
    }
}
