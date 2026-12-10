using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using Overcore.Components;
using Overcore.Core.Logging;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Overcore.Core.Physics;

/// <summary>
/// The contacts the solver found in a step, buffered per worker, so the objects behind them can be told once
/// the step is done.
/// </summary>
internal sealed class PhysicsContactStore
{
    private readonly ContactBuffers _buffers = new();

    /// <summary>Records a manifold's contacts, so the objects behind them can be told after the step.</summary>
    /// <param name="workerIndex">The worker that found them, which decides which buffer they go in.</param>
    /// <param name="pair">The collidables that met.</param>
    /// <param name="manifold">Their contacts.</param>
    public void Record<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        List<ContactSample> buffer = _buffers.For(workerIndex);
        int count = Math.Min(manifold.Count, ContactSample.MaxPerPair);

        if (count <= 0)
        {
            return;
        }

        for (int index = 0; index < count; index++)
        {
            manifold.GetContact(index, out Vector3 offset, out Vector3 normal, out float depth, out _);
            buffer.Add(new ContactSample(pair, offset, normal, depth));
        }
    }

    public IEnumerable<ContactSample> Samples() => _buffers.Samples();

    public void Clear() => _buffers.Clear();

    private sealed class ContactBuffers
    {
        // Bepu hands out worker indices from the dispatcher's own count; this leaves room for any of them.
        private const int Capacity = 128;

        private readonly List<ContactSample>[] _buffers = new List<ContactSample>[Capacity];

        public List<ContactSample> For(int workerIndex)
        {
            int index = workerIndex >= 0 && workerIndex < Capacity ? workerIndex : 0;
            return _buffers[index] ??= [];
        }

        public IEnumerable<ContactSample> Samples()
        {
            foreach (List<ContactSample>? buffer in _buffers)
            {
                if (buffer is null)
                {
                    continue;
                }

                foreach (ContactSample sample in buffer)
                {
                    yield return sample;
                }
            }
        }

        public void Clear()
        {
            foreach (List<ContactSample>? buffer in _buffers)
            {
                buffer?.Clear();
            }
        }
    }
}

/// <summary>One contact as the solver found it: an offset from the first collidable, a normal and a depth.</summary>
internal readonly struct ContactSample
{
    public const int MaxPerPair = 4;

    public CollidablePair Pair { get; }
    public Vector3 Offset { get; }
    public Vector3 Normal { get; }
    public float Depth { get; }

    public ContactSample(CollidablePair pair, Vector3 offset, Vector3 normal, float depth)
    {
        Pair = pair;
        Offset = offset;
        Normal = normal;
        Depth = depth;
    }
}
