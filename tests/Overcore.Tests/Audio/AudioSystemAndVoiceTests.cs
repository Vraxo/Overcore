using AwesomeAssertions;
using Overcore.Audio;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Audio;

[Collection("AudioGlobal")]
public sealed class AudioSystemAndVoiceTests
{
    [Fact]
    public void AudioSystem_ConstructAndDisposeWithoutInitialize_IsLightweightAndSafe()
    {
        using AudioSystem audio = new();
        audio.IsOutputRunning.Should().BeFalse();
        audio.DspTime.Should().Be(0.0);
        audio.GetDiagnostics().FormatReport().Should().Contain("Audio Engine");
    }

    [Fact]
    public void RandomContainer_SupportsShuffleNoRepeatSequentialWeightedCooldownAndYaml()
    {
        using AudioClip c0 = AudioClip.CreateTone("Step0", 200f, 0.05f, 16000);
        using AudioClip c1 = AudioClip.CreateTone("Step1", 300f, 0.05f, 16000);
        using AudioClip c2 = AudioClip.CreateTone("Step2", 400f, 0.05f, 16000);

        AudioRandomContainer container = new()
        {
            Name = "Footsteps",
            SelectionMode = AudioRandomSelectionMode.ShuffleNoRepeat,
            AvoidImmediateRepeat = true,
            Seed = 1337,
            VolumeJitterMinDb = -2f,
            VolumeJitterMaxDb = 2f,
            PitchJitterMinSemitones = -1f,
            PitchJitterMaxSemitones = 1f
        };
        container.AddClip(c0);
        container.AddClip(c1);
        container.AddClip(c2);

        int prev = -1;
        HashSet<int> firstBag = [];
        for (int i = 0; i < 12; i++)
        {
            container.TryPick(i, 0, out AudioRandomPick pick).Should().BeTrue();
            pick.EntryIndex.Should().NotBe(prev, "ShuffleNoRepeat + AvoidImmediateRepeat must never repeat consecutively");
            pick.VolumeLinear.Should().BeInRange(AudioMath.DecibelsToLinear(-2f) - 1e-4f, AudioMath.DecibelsToLinear(2f) + 1e-4f);
            pick.PitchRatio.Should().BeInRange(AudioMath.SemitonesToPitchRatio(-1f) - 1e-4f, AudioMath.SemitonesToPitchRatio(1f) + 1e-4f);
            if (i < 3) firstBag.Add(pick.EntryIndex);
            prev = pick.EntryIndex;
        }

        firstBag.Should().BeEquivalentTo([0, 1, 2], "every clip plays once per bag");

        // Sequential order
        container.SelectionMode = AudioRandomSelectionMode.Sequential;
        container.ResetSequence();
        int[] seq = new int[4];
        for (int i = 0; i < 4; i++)
        {
            container.TryPick(i, 0, out AudioRandomPick pick).Should().BeTrue();
            seq[i] = pick.EntryIndex;
        }
        seq.Should().Equal([0, 1, 2, 0]);

        // Cooldown and polyphony cap
        container.CooldownSeconds = 0.5f;
        container.MaxActiveVoices = 2;
        container.ResetSequence();
        container.TryPick(1.0, currentActiveVoices: 0, out _).Should().BeTrue();
        container.TryPick(1.2, currentActiveVoices: 0, out _).Should().BeFalse("inside cooldown window");
        container.TryPick(1.6, currentActiveVoices: 2, out _).Should().BeFalse("at MaxActiveVoices cap");
        container.TryPick(1.6, currentActiveVoices: 1, out _).Should().BeTrue();

        // EntriesYaml round-trip
        AudioRandomContainer yamlSrc = new();
        yamlSrc.AddClipPath("Assets/Audio/step1.wav", weight: 3f, volumeOffsetDb: -1.5f, pitchOffsetSemitones: 2f);
        yamlSrc.AddClipPath("Assets/Audio/step2.wav", weight: 1f);
        string yaml = yamlSrc.EntriesYaml;

        AudioRandomContainer yamlDst = new() { EntriesYaml = yaml };
        yamlDst.Entries.Should().HaveCount(2);
        yamlDst.Entries[0].ClipPath.Should().Be("Assets/Audio/step1.wav");
        yamlDst.Entries[0].Weight.Should().BeApproximately(3f, 1e-4f);
        yamlDst.Entries[0].PitchOffsetSemitones.Should().BeApproximately(2f, 1e-4f);
    }

    [Fact]
    public void AudioSource_SupportsPauseSeekReverseAndPlayOneShotPolyphony()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink(), new AudioConfiguration(8000, 128, 16, 64, AudioSpeakerMode.Stereo))
        {
            EnableMasterLimiter = false
        };

        // Ramp clip: sample[i] = i / 100f
        float[] ramp = new float[100];
        for (int i = 0; i < ramp.Length; i++) ramp[i] = i / 100f;
        using AudioClip rampClip = AudioClip.Create("Ramp", ramp.Length, channels: 1, frequency: 8000, interleavedData: ramp);

        GameObject go = new("Player");
        AudioSource src = go.AddComponent(new AudioSource { Clip = rampClip, SpatialBlend = 0f });

        // Pause preserves sample position
        audio.Play(src);
        audio.RenderOfflineFrames(25);
        src.TimeSamples.Should().Be(25);
        src.Pause();
        src.IsPaused.Should().BeTrue();
        audio.RenderOfflineFrames(30);
        src.TimeSamples.Should().Be(25);
        src.UnPause();
        audio.RenderOfflineFrames(10);
        src.TimeSamples.Should().Be(35);
        src.Stop();

        // Reverse playback (negative pitch) starts at the end of the clip and walks backwards
        src.Pitch = -1f;
        audio.Play(src);
        float[] rev = audio.RenderOfflineFrames(4);
        // Constant-power centered mono gain is sqrt(0.5) ~= 0.7071
        rev[0].Should().BeApproximately(0.99f * 0.70710678f, 0.005f);
        rev[2].Should().BeApproximately(0.98f * 0.70710678f, 0.005f);
        src.Stop();

        // PlayOneShot stacks polyphonically without interrupting the primary voice
        src.Pitch = 1f;
        using AudioClip constant = AudioClip.Create("C", 200, channels: 2, frequency: 8000, interleavedData: Enumerable.Repeat(0.25f, 200 * 2).ToArray());
        src.Clip = constant;
        audio.Play(src);
        src.PlayOneShot(constant, volumeScale: 1.0f);
        src.PlayOneShot(constant, volumeScale: 0.5f);
        float[] poly = audio.RenderOfflineFrames(32);
        poly[0].Should().BeApproximately(0.25f * 2.5f, 0.01f);
        src.StopAll();
        audio.GetDiagnostics().Voices.Should().BeEmpty();
    }

    [Fact]
    public void PlayScheduledAndSetScheduledEndTime_AreSampleAccurate()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink(), new AudioConfiguration(8000, 512, 16, 64, AudioSpeakerMode.Stereo))
        {
            EnableMasterLimiter = false
        };

        float[] stereoOnes = Enumerable.Repeat(0.5f, 800 * 2).ToArray();
        using AudioClip dc = AudioClip.Create("Square", 800, channels: 2, frequency: 8000, interleavedData: stereoOnes);

        GameObject go = new("Beat");
        AudioSource src = go.AddComponent(new AudioSource { Clip = dc, SpatialBlend = 0f });
        src.Initialize(audio);
        src.PlayScheduled(0.030);         // Frame 240 @ 8000 Hz
        src.SetScheduledEndTime(0.060);   // Frame 480 @ 8000 Hz

        float[] rendered = audio.RenderOfflineFrames(600);
        rendered[239 * 2].Should().Be(0f, "silent before scheduled frame 240");
        rendered[240 * 2].Should().BeApproximately(0.5f, 1e-4f, "audible starting on exact frame 240");
        rendered[479 * 2].Should().BeApproximately(0.5f, 1e-4f, "audible through frame 479");
        rendered[480 * 2].Should().Be(0f, "stopped on exact frame 480");
        src.IsPlaying.Should().BeFalse();
    }

    [Fact]
    public void VoiceVirtualizationAndStealing_RespectPriorityAndKeepVirtualPlayheadMoving()
    {
        AudioListener.ResetGlobalState();
        AudioConfiguration cfg = new(SampleRate: 8000, DspBufferSize: 128, NumRealVoices: 2, NumVirtualVoices: 3, AudioSpeakerMode.Stereo);
        using AudioSystem audio = new(new NullAudioOutputSink(), cfg);

        using AudioClip longClip = AudioClip.CreateTone("Loop", 440f, 2f, 8000, amplitude: 0.25f);
        AudioSource MakeSource(string name, int priority)
        {
            GameObject go = new(name);
            AudioSource s = go.AddComponent(new AudioSource { Clip = longClip, SpatialBlend = 0f, Loop = true, Priority = priority });
            audio.Play(s);
            return s;
        }

        AudioSource hero = MakeSource("Hero", priority: 0);
        AudioSource mid = MakeSource("Mid", priority: 64);
        AudioSource bg = MakeSource("Background", priority: 200);

        audio.RenderOfflineFrames(400);
        AudioDiagnosticsSnapshot diag = audio.GetDiagnostics();
        diag.RealVoiceCount.Should().Be(2);
        diag.VirtualVoiceCount.Should().Be(1);
        hero.IsVirtual.Should().BeFalse();
        mid.IsVirtual.Should().BeFalse();
        bg.IsVirtual.Should().BeTrue();
        bg.TimeSamples.Should().Be(400, "virtualized voice keeps advancing its exact playhead");

        // Adding a 4th voice exceeds MaxVirtualVoices (3) and steals the lowest-priority voice (bg).
        AudioSource vip = MakeSource("VIP", priority: 10);
        audio.RenderOfflineFrames(128);
        audio.StolenVoiceCount.Should().Be(1);
        vip.IsVirtual.Should().BeFalse();
        bg.IsPlaying.Should().BeFalse();
    }

    [Fact]
    public void OcclusionProvider_AttenuatesVolumeAndLowPassMufflesHighFrequencies()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink()) { EnableMasterLimiter = false };
        StubOcclusionProvider occlusion = new() { Value = 0f };
        audio.OcclusionProvider = occlusion;

        Scene scene = new("Test", []);
        GameObject ear = new("Ear");
        ear.AddComponent(new AudioListener());
        scene.AddGameObject(ear);

        using AudioClip hiTone = AudioClip.CreateTone("Hi", 8000f, 1f, 48000, amplitude: 0.8f);
        GameObject emitter = new("Emitter");
        emitter.Transform.Position = new Vector3(0f, 0f, -2f);
        AudioSource src = emitter.AddComponent(new AudioSource
        {
            Clip = hiTone,
            SpatialBlend = 1f,
            EnableOcclusion = true,
            OcclusionVolumeFactor = 0.5f,
            OcclusionLowPassHz = 600f,
            OcclusionSmoothingSeconds = 0f,
            Loop = true
        });
        scene.AddGameObject(emitter);

        audio.Update(scene, 0.016f);
        audio.Play(src);
        float[] open = audio.RenderOfflineFrames(2048);
        AudioMath.ComputePeakAndRms(open.AsSpan(1024 * 2), out _, out _, out float openRms, out _);

        occlusion.Value = 1f;
        audio.Update(scene, 0.016f);
        src.CurrentOcclusion.Should().Be(1f);
        float[] blocked = audio.RenderOfflineFrames(2048);
        AudioMath.ComputePeakAndRms(blocked.AsSpan(1024 * 2), out _, out _, out float blockedRms, out _);

        // Volume attenuation alone halves the signal; 600 Hz low-pass crushes 8 kHz far deeper than 0.5x.
        blockedRms.Should().BeLessThan(openRms * 0.1f);
        scene.Dispose();
    }

    [Fact]
    public void ReverbZones_BlendAndGenerateWetTailInOfflineRender()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink()) { EnableMasterLimiter = false };
        Scene scene = new("Cave", []);

        // Note: AudioListener placed on a non-MainCamera GameObject to verify broad listener discovery.
        GameObject ear = new("PlayerHead");
        ear.AddComponent(new AudioListener());
        scene.AddGameObject(ear);

        GameObject zoneGo = new("CaveZone");
        AudioReverbZone zone = zoneGo.AddComponent(new AudioReverbZone
        {
            ReverbPreset = AudioReverbPreset.Cave,
            MinDistance = 5f,
            MaxDistance = 15f
        });
        scene.AddGameObject(zoneGo);

        float[] impulse = new float[256];
        impulse[0] = 1f;
        using AudioClip click = AudioClip.Create("Click", impulse.Length, channels: 1, frequency: 48000, interleavedData: impulse);
        GameObject srcGo = new("Clap");
        AudioSource src = srcGo.AddComponent(new AudioSource { Clip = click, SpatialBlend = 1f, ReverbZoneMix = 1f });
        scene.AddGameObject(srcGo);

        audio.Update(scene, 0.016f);
        audio.GetDiagnostics().ListenerName.Should().Be("PlayerHead");
        audio.GetDiagnostics().ActiveReverbWeight.Should().BeApproximately(1f, 1e-4f);

        audio.Play(src);
        float[] rendered = audio.RenderOfflineFrames(24000);
        // After the 256-frame dry impulse ends, wet reverb tail remains strongly audible.
        AudioMath.ComputePeakAndRms(rendered.AsSpan(4000 * 2, 12000 * 2), out float tailL, out float tailR, out _, out _);
        MathF.Max(tailL, tailR).Should().BeGreaterThan(0.01f);

        // Moving halfway through falloff drops weight to 0.5; beyond MaxDistance drops to 0.
        ear.Transform.Position = new Vector3(10f, 0f, 0f);
        zone.EvaluateWeight(ear.Transform.Position, out _).Should().BeApproximately(0.5f, 1e-4f);
        ear.Transform.Position = new Vector3(20f, 0f, 0f);
        zone.EvaluateWeight(ear.Transform.Position, out _).Should().Be(0f);
        scene.Dispose();
    }

    [Fact]
    public void ListenerPauseOutputDataCatalogAndPlayClipAtPoint_WorkEndToEnd()
    {
        AudioListener.ResetGlobalState();
        try
        {
            using AudioSystem audio = new(new NullAudioOutputSink()) { EnableMasterLimiter = false };
            audio.MakeActive();

            using AudioClip tone = AudioClip.CreateTone("Beep", 440f, 1f, 48000, amplitude: 0.5f);
            GameObject aGo = new("Gameplay");
            AudioSource gameplay = aGo.AddComponent(new AudioSource { Clip = tone, SpatialBlend = 0f, IgnoreListenerPause = false });
            GameObject bGo = new("UiPauseMenu");
            AudioSource ui = bGo.AddComponent(new AudioSource { Clip = tone, SpatialBlend = 0f, IgnoreListenerPause = true });

            AudioListener.Pause = true;
            audio.Update(null, 0.016f);
            audio.Play(gameplay);
            audio.Play(ui);
            audio.RenderOfflineFrames(512);

            gameplay.TimeSamples.Should().Be(0, "paused by AudioListener.Pause");
            ui.TimeSamples.Should().Be(512, "IgnoreListenerPause bypasses global pause");

            float[] captured = new float[128];
            AudioListener.GetOutputData(captured, channel: 0);
            captured.Should().Contain(s => MathF.Abs(s) > 0.05f);

            AudioListener.Pause = false;
            audio.Update(null, 0.016f);
            AudioSource.PlayClipAtPoint(tone, Vector3.Zero, volume: 0.6f);
            audio.GetDiagnostics().Voices.Should().Contain(v => v.OwnerName == "PlayClipAtPoint");

            AudioSettings.DspTime.Should().BeGreaterThan(0.0);
            ComponentCatalog.Find("Audio Reverb Zone")!.ComponentType.Should().Be(typeof(AudioReverbZone));
            ScriptableObjectRegistry.RegisterBuiltIns();
            ScriptableObjectRegistry.TryGet("AudioMixer", out Type? mixerType).Should().BeTrue();
            mixerType.Should().Be(typeof(AudioMixer));
            ScriptableObjectRegistry.TryGet("AudioRandomContainer", out Type? containerType).Should().BeTrue();
            containerType.Should().Be(typeof(AudioRandomContainer));
        }
        finally
        {
            AudioListener.ResetGlobalState();
        }
    }

    private sealed class StubOcclusionProvider : IAudioOcclusionProvider
    {
        public float Value { get; set; }
        public float EvaluateOcclusion(in AudioOcclusionRequest request) => Value;
    }
}
