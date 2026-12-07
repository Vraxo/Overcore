using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Audio;

/// <summary>Inputs for querying how strongly world geometry blocks a sound from reaching the listener.</summary>
public readonly record struct AudioOcclusionRequest(
    Vector3 ListenerPosition,
    Vector3 SourcePosition,
    LayerMask LayerMask,
    GameObject? ListenerObject = null,
    GameObject? SourceObject = null,
    float PerObstacleFactor = 1.0f);

/// <summary>
/// Evaluates acoustic occlusion between an <see cref="Components.AudioListener"/> and an
/// <see cref="Components.AudioSource"/>, returning <c>0</c> for clear line-of-sight and <c>1</c> for full occlusion.
/// </summary>
public interface IAudioOcclusionProvider
{
    /// <summary>Returns occlusion strength in <c>[0, 1]</c>.</summary>
    float EvaluateOcclusion(in AudioOcclusionRequest request);
}

/// <summary>Inert occlusion provider that always reports unobstructed line-of-sight.</summary>
public sealed class NullAudioOcclusionProvider : IAudioOcclusionProvider
{
    public static NullAudioOcclusionProvider Instance { get; } = new();

    public float EvaluateOcclusion(in AudioOcclusionRequest request) => 0f;
}

/// <summary>
/// Physics-backed audio occlusion provider using Overcore's <see cref="Physics.RaycastAll"/>.
/// Triggers, the listener's own colliders, and the source's own colliders are ignored automatically.
/// When <see cref="AudioOcclusionRequest.PerObstacleFactor"/> is below 1, multiple walls accumulate smoothly
/// via <c>1 - (1 - factor)^hits</c>.
/// </summary>
public sealed class PhysicsAudioOcclusionProvider : IAudioOcclusionProvider
{
    public static PhysicsAudioOcclusionProvider Instance { get; } = new();

    public float EvaluateOcclusion(in AudioOcclusionRequest request)
    {
        if (request.LayerMask.Value == 0)
        {
            return 0f;
        }

        Vector3 delta = request.SourcePosition - request.ListenerPosition;
        float distance = delta.Length();
        if (distance <= 1.0e-3f)
        {
            return 0f;
        }

        Vector3 direction = delta / distance;
        RaycastHit[] hits = Physics.RaycastAll(
            request.ListenerPosition,
            direction,
            distance,
            request.LayerMask.Value,
            QueryTriggerInteraction.Ignore);

        if (hits.Length == 0)
        {
            return 0f;
        }

        int blockingHits = 0;
        for (int i = 0; i < hits.Length; i++)
        {
            GameObject? hitObject = hits[i].Collider?.GameObject;
            if (hitObject is null)
            {
                continue;
            }

            if (ReferenceEquals(hitObject, request.ListenerObject) ||
                ReferenceEquals(hitObject, request.SourceObject))
            {
                continue;
            }

            blockingHits++;
        }

        if (blockingHits == 0)
        {
            return 0f;
        }

        float perWall = Math.Clamp(AudioMath.Sanitize(request.PerObstacleFactor, 1f), 0f, 1f);
        if (perWall >= 0.9999f)
        {
            return 1f;
        }

        return Math.Clamp(1f - MathF.Pow(1f - perWall, blockingHits), 0f, 1f);
    }
}
