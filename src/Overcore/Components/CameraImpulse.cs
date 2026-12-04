using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Lightweight camera impulse/shake system consumed by <see cref="CameraBrain"/>.
/// </summary>
public static class CameraImpulse
{
    private sealed class ActiveImpulse
    {
        public Vector3 Velocity;
        public float Duration;
        public float Frequency;
        public float Elapsed;
    }

    private static readonly List<ActiveImpulse> s_impulses = [];
    private static readonly object s_lock = new();

    /// <summary>Emits a global camera impulse shake.</summary>
    public static void Emit(Vector3 velocity, float duration = 0.35f, float frequency = 18f)
    {
        if (duration <= 0f || velocity.LengthSquared() <= 1e-8f)
        {
            return;
        }

        lock (s_lock)
        {
            s_impulses.Add(new ActiveImpulse
            {
                Velocity = velocity,
                Duration = duration,
                Frequency = MathF.Max(0.1f, frequency),
                Elapsed = 0f
            });
        }
    }

    /// <summary>Emits a distance-attenuated camera impulse shake.</summary>
    public static void EmitAt(
        Vector3 sourcePosition,
        Vector3 listenerPosition,
        float maxDistance,
        Vector3 velocity,
        float duration = 0.35f,
        float frequency = 18f)
    {
        if (maxDistance <= 0f)
        {
            return;
        }

        float dist = Vector3.Distance(sourcePosition, listenerPosition);
        if (dist >= maxDistance)
        {
            return;
        }

        float attenuation = 1f - (dist / maxDistance);
        Emit(velocity * (attenuation * attenuation), duration, frequency);
    }

    /// <summary>Clears all active impulses.</summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_impulses.Clear();
        }
    }

    internal static Vector3 SampleAndAdvance(float deltaTime)
    {
        if (deltaTime < 0f)
        {
            deltaTime = 0f;
        }

        Vector3 totalOffset = Vector3.Zero;

        lock (s_lock)
        {
            for (int i = s_impulses.Count - 1; i >= 0; i--)
            {
                ActiveImpulse imp = s_impulses[i];
                imp.Elapsed += deltaTime;

                if (imp.Elapsed >= imp.Duration)
                {
                    s_impulses.RemoveAt(i);
                    continue;
                }

                float progress = imp.Elapsed / imp.Duration;
                float envelope = 1f - progress;
                envelope *= envelope;

                float wave = MathF.Sin(imp.Elapsed * imp.Frequency * MathF.Tau);
                totalOffset += imp.Velocity * (wave * envelope);
            }
        }

        return totalOffset;
    }
}
