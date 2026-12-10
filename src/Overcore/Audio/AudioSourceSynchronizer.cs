using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Audio;

/// <summary>
/// Keeps every <see cref="AudioSource"/> in the scene in step with its object: start-on-play, velocity,
/// occlusion smoothing, and automatic random-container triggering.
/// </summary>
internal sealed class AudioSourceSynchronizer
{
    private readonly AudioMixerEngine _engine;
    private readonly AudioSystem _system;
    private readonly Func<AudioSource, AudioRandomContainer, float, bool> _playOneShot;

    public AudioSourceSynchronizer(
        AudioMixerEngine engine,
        AudioSystem system,
        Func<AudioSource, AudioRandomContainer, float, bool> playOneShot)
    {
        _engine = engine;
        _system = system;
        _playOneShot = playOneShot;
    }

    public void Sync(Scene scene, GameObject? listenerObject, float deltaTime, AudioListenerState listenerState)
    {
        foreach (GameObject go in scene.GameObjects)
        {
            bool goActive = go.ActiveInHierarchy;
            foreach (AudioSource source in go.GetComponents<AudioSource>())
            {
                source.Initialize(_system);

                if (source.IsDestroyed || !source.Enabled || !goActive)
                {
                    if (source.PrimaryVoice is { IsLive: true })
                    {
                        _engine.StopVoicesForSource(source, includeOneShots: false);
                        source.PrimaryVoice = null;
                    }

                    source.HasPreviousWorldPosition = false;
                    source.CurrentWorldVelocity = Vector3.Zero;
                    continue;
                }

                if (!source.HasStarted && scene.IsStarted)
                {
                    source.Start();
                }

                Vector3 worldPos = go.Transform.WorldPosition;
                if (source.HasPreviousWorldPosition && deltaTime > 1.0e-5f)
                {
                    source.CurrentWorldVelocity = (worldPos - source.PreviousWorldPosition) / deltaTime;
                }
                else
                {
                    source.CurrentWorldVelocity = Vector3.Zero;
                }

                source.PreviousWorldPosition = worldPos;
                source.HasPreviousWorldPosition = true;

                // Evaluate and smooth optional physics occlusion.
                float targetOcclusion = 0f;
                if (source.EnableOcclusion && source.SpatialBlend > 1.0e-4f)
                {
                    AudioOcclusionRequest req = new(
                        ListenerPosition: listenerState.Position,
                        SourcePosition: worldPos,
                        LayerMask: source.OcclusionLayerMask,
                        ListenerObject: listenerObject,
                        SourceObject: go,
                        PerObstacleFactor: source.OcclusionPerObstacleFactor);
                    targetOcclusion = Math.Clamp(_system.OcclusionProvider.EvaluateOcclusion(req), 0f, 1f);
                }

                if (deltaTime <= 0f || source.OcclusionSmoothingSeconds <= 1.0e-5f)
                {
                    source.SmoothedOcclusion = targetOcclusion;
                }
                else
                {
                    float alpha = AudioMath.SmoothingAlpha(deltaTime, source.OcclusionSmoothingSeconds);
                    source.SmoothedOcclusion += (targetOcclusion - source.SmoothedOcclusion) * alpha;
                }

                // Automatic ambient random-container triggering.
                if (scene.IsStarted &&
                    source.RandomContainer is { TriggerMode: AudioRandomTriggerMode.Automatic } container &&
                    deltaTime > 0f)
                {
                    if (source.AutoTriggerCountdown < 0f)
                    {
                        source.AutoTriggerCountdown = container.NextAutoTriggerDelay();
                    }

                    source.AutoTriggerCountdown -= deltaTime;
                    if (source.AutoTriggerCountdown <= 0f)
                    {
                        _ = _playOneShot(source, container, 1f);
                        source.AutoTriggerCountdown = container.NextAutoTriggerDelay();
                    }
                }
            }
        }
    }
}
