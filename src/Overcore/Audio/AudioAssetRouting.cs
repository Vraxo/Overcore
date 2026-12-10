using Overcore.Components;
using Overcore.Core;

namespace Overcore.Audio;

/// <summary>Resolves a source's mixer path and random-container path into the objects it plays through.</summary>
internal sealed class AudioAssetRouting
{
    private readonly AudioMixerEngine _engine;

    public AudioAssetRouting(AudioMixerEngine engine) => _engine = engine;

    public void Resolve(AudioSource source)
    {
        if (source.OutputAudioMixerGroup is null && !string.IsNullOrWhiteSpace(source.MixerPath))
        {
            AudioMixer? mixer = AudioMixerAsset.Load(source.MixerPath);
            if (mixer is not null)
            {
                _engine.RegisterMixer(mixer);
                source.OutputAudioMixerGroup = mixer.FindGroup(source.MixerGroupName) ?? mixer.MasterGroup;
            }
        }

        if (source.RandomContainer is null && !string.IsNullOrWhiteSpace(source.ContainerPath))
        {
            ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(source.ContainerPath);
            if (handle.Load() is AudioRandomContainer loaded)
            {
                source.RandomContainer = loaded;
            }
        }
    }
}
