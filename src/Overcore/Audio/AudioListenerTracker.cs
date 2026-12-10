using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Audio;

/// <summary>
/// Finds the scene's active <see cref="AudioListener"/>, keeps its pose and effects up to date with the mixer,
/// and blends the <see cref="AudioReverbZone"/> volumes around it.
/// </summary>
internal sealed class AudioListenerTracker
{
    private readonly AudioMixerEngine _engine;

    private AudioListener? _lastListener;
    private Vector3 _lastListenerPos;
    private bool _hasLastListenerPos;

    public AudioListenerTracker(AudioMixerEngine engine) => _engine = engine;

    /// <summary>The listener pose the mix is computed against.</summary>
    public AudioListenerState Current { get; private set; } = AudioListenerState.Default;

    public AudioListener? Find(Scene? scene)
    {
        if (scene is null) return null;

        if (scene.MainCamera?.GameObject is { ActiveInHierarchy: true } mainCamGo &&
            mainCamGo.GetComponent<AudioListener>() is { Enabled: true, IsDestroyed: false } mainListener)
        {
            return mainListener;
        }

        foreach (GameObject go in scene.GameObjects)
        {
            if (!go.ActiveInHierarchy) continue;
            foreach (AudioListener candidate in go.GetComponents<AudioListener>())
            {
                if (candidate.Enabled && !candidate.IsDestroyed)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public void Update(AudioListener? listener, float deltaTime)
    {
        if (listener?.GameObject is null)
        {
            _lastListener = null;
            _hasLastListenerPos = false;
            Current = AudioListenerState.Default with
            {
                Volume = AudioListener.Volume,
                Paused = AudioListener.Pause,
                Name = "None"
            };
            _engine.SetListenerState(Current, []);
            return;
        }

        Transform tr = listener.GameObject.Transform;
        Vector3 worldPos = tr.WorldPosition;
        Vector3 velocity = Vector3.Zero;

        if (ReferenceEquals(_lastListener, listener) && _hasLastListenerPos && deltaTime > 1.0e-5f)
        {
            velocity = (worldPos - _lastListenerPos) / deltaTime;
        }

        _lastListener = listener;
        _lastListenerPos = worldPos;
        _hasLastListenerPos = true;

        Current = new AudioListenerState(
            Position: worldPos,
            Velocity: velocity,
            Forward: tr.Forward,
            Up: tr.Up,
            Right: tr.Right,
            Volume: listener.EffectiveVolume,
            Paused: AudioListener.Pause,
            Name: listener.GameObject.Name);

        IReadOnlyList<IAudioDspEffect> effects = listener.Effects.Count == 0
            ? []
            : [.. listener.Effects];
        _engine.SetListenerState(Current, effects);
    }

    public void UpdateReverbZones(Scene? scene, Vector3 listenerPosition)
    {
        if (scene is null)
        {
            _engine.SetReverbEnvironment(AudioReverbSettings.Off, 0f, []);
            return;
        }

        List<(AudioReverbSettings Settings, float Weight)> active = [];
        List<AudioReverbZoneTelemetry> telemetry = [];

        foreach (GameObject go in scene.GameObjects)
        {
            if (!go.ActiveInHierarchy) continue;
            foreach (AudioReverbZone zone in go.GetComponents<AudioReverbZone>())
            {
                if (!zone.Enabled || zone.IsDestroyed) continue;
                float weight = zone.EvaluateWeight(listenerPosition, out float dist);
                if (weight <= 1.0e-4f) continue;

                active.Add((zone.EffectiveSettings, weight));
                telemetry.Add(new AudioReverbZoneTelemetry(go.Name, zone.ReverbPreset, dist, weight));
            }
        }

        if (active.Count == 0)
        {
            _engine.SetReverbEnvironment(AudioReverbSettings.Off, 0f, []);
            return;
        }

        AudioReverbSettings blended = AudioReverbSettings.Blend(active.ToArray(), out float combinedWeight);
        _engine.SetReverbEnvironment(blended, combinedWeight, telemetry);
    }
}
