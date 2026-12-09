using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

public sealed partial class AudioMixer : ScriptableObject
{
    /// <summary>Creates a standard game-ready mixer preset (Master → Music, SFX, Voice, Ambience, UI + Default/Paused snapshots).</summary>
    public static AudioMixer CreateDefaultGameMixer(string name = "MainMixer", bool duckMusicOnVoice = true)
    {
        AudioMixer mixer = new() { Name = name };
        AudioMixerGroup music = mixer.CreateGroup("Music");
        AudioMixerGroup sfx = mixer.CreateGroup("SFX");
        AudioMixerGroup voice = mixer.CreateGroup("Voice");
        AudioMixerGroup ambience = mixer.CreateGroup("Ambience");
        AudioMixerGroup ui = mixer.CreateGroup("UI");

        if (duckMusicOnVoice)
        {
            music.AddEffect(new CompressorEffect
            {
                Name = "Voice Duck",
                ThresholdDb = -24f,
                Ratio = 5f,
                AttackMs = 15f,
                ReleaseMs = 250f,
                KneeDb = 6f,
                UseSidechain = true
            });
            mixer.SetDuckSource(music, voice);
        }

        mixer.ExposeParameter("MasterVolume", mixer.MasterGroup, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("MusicVolume", music, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("SfxVolume", sfx, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("VoiceVolume", voice, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("AmbienceVolume", ambience, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("UiVolume", ui, AudioMixerParameterKind.GroupVolumeDb);

        AudioMixerSnapshot def = mixer.CreateSnapshot("Default", captureCurrent: true);
        AudioMixerSnapshot paused = mixer.CreateSnapshot("Paused", captureCurrent: true);
        paused.SetGroupVolumeDb(music, -12f);
        paused.SetGroupVolumeDb(sfx, -24f);
        paused.SetGroupVolumeDb(ambience, -24f);
        mixer.CurrentSnapshot = def;
        return mixer;
    }
}
