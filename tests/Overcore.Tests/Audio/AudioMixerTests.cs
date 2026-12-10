using AwesomeAssertions;
using Overcore.Audio;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using Xunit;

namespace Overcore.Tests.Audio;

[Collection("AudioGlobal")]
public sealed class AudioMixerTests
{
    [Fact]
    public void Topology_RejectsSendDuckAndReparentCycles()
    {
        AudioMixer mixer = new() { Name = "Test" };
        AudioMixerGroup a = mixer.CreateGroup("A");
        AudioMixerGroup b = mixer.CreateGroup("B");
        AudioMixerGroup c = mixer.CreateGroup("C", a);

        mixer.AddSend(a, b, -6f);
        Action cycleSend = () => mixer.AddSend(b, a, -6f);
        cycleSend.Should().Throw<InvalidOperationException>();

        Action selfSend = () => mixer.AddSend(a, a);
        selfSend.Should().Throw<InvalidOperationException>();

        Action duckCycle = () => mixer.SetDuckSource(a, b);
        duckCycle.Should().Throw<InvalidOperationException>();

        Action reparentCycle = () => mixer.ReparentGroup(a, c);
        reparentCycle.Should().Throw<InvalidOperationException>();

        IReadOnlyList<AudioMixerGroup> order = mixer.GetEvaluationOrder();
        IndexOf(order, c).Should().BeLessThan(IndexOf(order, a));
        IndexOf(order, a).Should().BeLessThan(IndexOf(order, b));
        IndexOf(order, b).Should().BeLessThan(IndexOf(order, mixer.MasterGroup));
    }

    [Fact]
    public void FindMatchingGroups_MatchesPathsAndDescendants()
    {
        AudioMixer mixer = new();
        AudioMixerGroup sfx = mixer.CreateGroup("SFX");
        AudioMixerGroup weapons = mixer.CreateGroup("Weapons", sfx);
        _ = mixer.CreateGroup("Music");

        AudioMixerGroup[] matches = mixer.FindMatchingGroups("Master/SFX");
        matches.Should().Contain([sfx, weapons]).And.HaveCount(2);
    }

    [Fact]
    public void MuteAndSoloInPlace_MuteUnrelatedBusesWhileKeepingSoloAncestorsActive()
    {
        AudioMixer mixer = new();
        AudioMixerGroup sfx = mixer.CreateGroup("SFX");
        AudioMixerGroup weapons = mixer.CreateGroup("Weapons", sfx);
        AudioMixerGroup footsteps = mixer.CreateGroup("Footsteps", sfx);
        AudioMixerGroup music = mixer.CreateGroup("Music");

        weapons.Solo = true;
        bool anySolo = mixer.HasAnySolo();
        anySolo.Should().BeTrue();

        mixer.IsGroupEffectivelyMuted(weapons, anySolo).Should().BeFalse();
        mixer.IsGroupEffectivelyMuted(sfx, anySolo).Should().BeFalse("ancestor must carry soloed child");
        mixer.IsGroupEffectivelyMuted(mixer.MasterGroup, anySolo).Should().BeFalse();
        mixer.IsGroupEffectivelyMuted(footsteps, anySolo).Should().BeTrue();
        mixer.IsGroupEffectivelyMuted(music, anySolo).Should().BeTrue();

        weapons.Mute = true;
        mixer.IsGroupEffectivelyMuted(weapons, anySolo).Should().BeTrue("explicit mute wins over solo");
    }

    [Fact]
    public void PreFaderAndPostFaderSends_BehaveDifferentlyWhenSourceFaderIsDown()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink()) { EnableMasterLimiter = false };
        AudioMixer mixer = new() { Name = "SendTest" };
        AudioMixerGroup dry = mixer.CreateGroup("Dry");
        AudioMixerGroup fxReturn = mixer.CreateGroup("Return");
        dry.VolumeDb = AudioMath.MinDecibels; // Fader fully down (-80 dB)

        AudioMixerSend preSend = mixer.AddSend(dry, fxReturn, levelDb: 0f, preFader: true);
        using AudioClip dc = CreateStereoConstant(0.5f, frames: 2048);

        GameObject go = new("Source");
        AudioSource src = go.AddComponent(new AudioSource
        {
            Clip = dc,
            SpatialBlend = 0f,
            Loop = true,
            OutputAudioMixerGroup = dry
        });

        audio.Play(src);
        float[] preOut = audio.RenderOfflineFrames(512);
        AudioMath.ComputePeakAndRms(preOut, out float pL, out _, out _, out _);
        pL.Should().BeApproximately(0.5f, 0.02f, "pre-fader send bypasses source fader attenuation");

        // Switch send to post-fader: output must drop to silence because dry fader is -80 dB.
        preSend.PreFader = false;
        float[] postOut = audio.RenderOfflineFrames(512);
        AudioMath.ComputePeakAndRms(postOut, out float postPeakL, out _, out _, out _);
        postPeakL.Should().BeApproximately(0f, 1e-4f);
    }

    [Fact]
    public void SidechainDucking_AttenuatesMusicWhenVoicePlaysAndUpdatesMeters()
    {
        AudioListener.ResetGlobalState();
        using AudioSystem audio = new(new NullAudioOutputSink()) { EnableMasterLimiter = false };
        AudioMixer mixer = AudioMixer.CreateDefaultGameMixer(duckMusicOnVoice: true);
        AudioMixerGroup music = mixer.FindGroup("Music")!;
        AudioMixerGroup voice = mixer.FindGroup("Voice")!;
        CompressorEffect ducker = (CompressorEffect)music.Effects[0];
        ducker.AttackMs = 1f;
        ducker.Ratio = 10f;
        ducker.ThresholdDb = -24f;

        using AudioClip musicClip = AudioClip.CreateTone("Music", 220f, 1f, 48000, amplitude: 0.4f);
        using AudioClip voiceClip = AudioClip.CreateTone("Voice", 660f, 1f, 48000, amplitude: 0.9f);

        GameObject musicGo = new("Music");
        AudioSource musicSrc = musicGo.AddComponent(new AudioSource { Clip = musicClip, SpatialBlend = 0f, OutputAudioMixerGroup = music });
        GameObject voiceGo = new("Voice");
        AudioSource voiceSrc = voiceGo.AddComponent(new AudioSource { Clip = voiceClip, SpatialBlend = 0f, OutputAudioMixerGroup = voice });

        audio.Play(musicSrc);
        audio.RenderOfflineFrames(2048);
        float unduckedMusicRms = music.Meter.RmsLeft;
        unduckedMusicRms.Should().BeGreaterThan(0.15f);

        audio.Play(voiceSrc);
        audio.RenderOfflineFrames(4096);
        float duckedMusicRms = music.Meter.RmsLeft;
        duckedMusicRms.Should().BeLessThan(unduckedMusicRms * 0.45f, "loud Voice bus must duck Music via sidechain");
        voice.Meter.ActiveVoices.Should().Be(1);
    }

    [Fact]
    public void SnapshotsAndExposedParameters_BlendSmoothlyAndRespectOverrides()
    {
        AudioMixer mixer = AudioMixer.CreateDefaultGameMixer(duckMusicOnVoice: false);
        AudioMixerGroup music = mixer.FindGroup("Music")!;
        AudioMixerSnapshot def = mixer.FindSnapshot("Default")!;
        AudioMixerSnapshot paused = mixer.FindSnapshot("Paused")!; // Music = -12 dB

        mixer.TransitionToSnapshots([(def, 0.5f), (paused, 0.5f)], timeToReach: 0f);
        music.VolumeDb.Should().BeApproximately(-6f, 0.01f);

        // Timed ramp from -6 dB to -12 dB over 1.0s.
        paused.TransitionTo(1.0f);
        mixer.IsTransitioning.Should().BeTrue();
        mixer.AdvanceSnapshotTransition(0.5f);
        music.VolumeDb.Should().BeApproximately(-9f, 0.01f);

        // Exposed parameter override takes precedence over in-progress snapshot blend.
        mixer.SetFloat("MusicVolume", -2f).Should().BeTrue();
        mixer.GetFloat("MusicVolume", out float current).Should().BeTrue();
        current.Should().BeApproximately(-2f, 0.01f);

        mixer.AdvanceSnapshotTransition(0.5f);
        mixer.IsTransitioning.Should().BeFalse();
        music.VolumeDb.Should().BeApproximately(-2f, 0.01f, "exposed override stays active across snapshot completion");

        // Clearing the override restores the underlying finished snapshot value (-12 dB).
        mixer.ClearFloat("MusicVolume").Should().BeTrue();
        music.VolumeDb.Should().BeApproximately(-12f, 0.01f);
    }

    [Fact]
    public void AudioMixer_RoundTripsStandaloneMixerFileAndScriptableObjectAsset()
    {
        AudioMixer original = AudioMixer.CreateDefaultGameMixer("RoundTripMixer", duckMusicOnVoice: true);
        AudioMixerGroup sfx = original.FindGroup("SFX")!;
        AudioMixerGroup reverbReturn = original.CreateGroup("ReverbReturn");
        reverbReturn.AddEffect(new ReverbEffect(AudioReverbPreset.Hallway));
        original.AddSend(sfx, reverbReturn, levelDb: -9f, preFader: true);
        sfx.VolumeDb = -3.5f;

        string dir = Path.Combine(Path.GetTempPath(), $"overcore_mixer_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string mixerPath = Path.Combine(dir, "Main.mixer");
            AudioMixerAsset.Save(original, mixerPath);
            AssetMeta.TryGet(mixerPath, out string metaGuid).Should().BeTrue();
            metaGuid.Should().Be(original.AssetGuid);

            AudioMixerAsset.ClearCache();
            AudioMixer? loaded = AudioMixerAsset.Load(mixerPath, useCache: false);
            loaded.Should().NotBeNull();
            loaded!.Name.Should().Be("RoundTripMixer");
            loaded.AssetGuid.Should().Be(original.AssetGuid);
            loaded.FindGroup("SFX")!.VolumeDb.Should().BeApproximately(-3.5f, 1e-4f);
            loaded.FindGroup("SFX")!.Sends.Should().ContainSingle(s => s.PreFader && MathF.Abs(s.LevelDb - (-9f)) < 1e-4f);
            loaded.FindGroup("Music")!.DuckSourceGroupPath.Should().Be("Master/Voice");
            loaded.FindGroup("ReverbReturn")!.Effects.Should().ContainSingle(e => e.TypeName == "Reverb");
            loaded.FindSnapshot("Paused").Should().NotBeNull();
            loaded.ExposedParameters.Should().ContainKey("MusicVolume");

            // Also verify ScriptableObject .asset round-trip.
            ScriptableObjectRegistry.RegisterBuiltIns();
            ScriptableObjectSerializer assetSerializer = new();
            string assetPath = Path.Combine(dir, "Main.asset");
            assetSerializer.Save(original, assetPath);
            AudioMixer? fromAsset = assetSerializer.LoadFromFile(assetPath) as AudioMixer;
            fromAsset.Should().NotBeNull();
            fromAsset!.FindGroup("SFX")!.VolumeDb.Should().BeApproximately(-3.5f, 1e-4f);
            fromAsset.FindGroup("Music")!.DuckSourceGroupPath.Should().Be("Master/Voice");
        }
        finally
        {
            AudioMixerAsset.ClearCache();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static AudioClip CreateStereoConstant(float value, int frames)
    {
        float[] samples = new float[frames * 2];
        Array.Fill(samples, value);
        return AudioClip.Create("DC", frames, channels: 2, frequency: 48000, interleavedData: samples);
    }

    private static int IndexOf(IReadOnlyList<AudioMixerGroup> list, AudioMixerGroup target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], target)) return i;
        }

        return -1;
    }
}
