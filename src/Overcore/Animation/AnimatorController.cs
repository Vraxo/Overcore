using System.Numerics;
using System.Text;

namespace Overcore.Animation;

/// <summary>What a parameter holds — Unity's four <c>AnimatorControllerParameterType</c> values.</summary>
public enum AnimatorParameterType
{
    Float,
    Int,
    Bool,

    /// <summary>A bool a transition consumes when it fires: set it, let the transition be taken, and it is false again.</summary>
    Trigger
}

/// <summary>How a transition's condition compares a parameter to a value.</summary>
public enum AnimatorConditionMode
{
    If,
    IfNot,
    Greater,
    Less,
    Equals,
    NotEqual
}

/// <summary>How a layer's pose combines with the layers below it.</summary>
public enum AnimatorLayerBlendMode
{
    /// <summary>The layer's pose replaces the lower layers by its weight.</summary>
    Override,

    /// <summary>The layer's pose is added on top of the lower ones, as a delta from its reference pose.</summary>
    Additive
}

/// <summary>Which phase of the frame an <see cref="Animator"/> evaluates in.</summary>
public enum AnimatorUpdateMode
{
    Normal,
    AnimatePhysics,
    UnscaledTime
}

/// <summary>One parameter of a controller, by name and by hash.</summary>
public sealed class AnimatorParameter
{
    public AnimatorParameter(string name, AnimatorParameterType type)
    {
        Name = name ?? string.Empty;
        Type = type;
        Hash = AnimatorController.StringToHash(Name);
    }

    public string Name { get; }

    public AnimatorParameterType Type { get; }

    /// <summary>
    /// The name's FNV-1a hash. Stable across runs and platforms, and deliberately **not** interchangeable with a hash
    /// Unity's editor bakes — see <see cref="AnimatorController.StringToHash"/>.
    /// </summary>
    public int Hash { get; }

    public float FloatValue { get; set; }

    public int IntValue { get; set; }

    public bool BoolValue { get; set; }

    /// <summary>Clears every value back to its type's zero, which is what a fresh controller starts from.</summary>
    public void Reset()
    {
        FloatValue = 0f;
        IntValue = 0;
        BoolValue = false;
    }
}

/// <summary>One term of a transition: a parameter compared against a threshold.</summary>
public readonly record struct AnimatorCondition(int ParameterHash, AnimatorConditionMode Mode, float Threshold)
{
    /// <summary>
    /// Whether this condition passes for a parameter. A condition whose parameter is absent fails, rather than
    /// throwing: a controller that outlives a renamed parameter should stall, not take the frame down.
    /// </summary>
    public bool IsMetBy(AnimatorParameter? parameter)
    {
        if (parameter is null)
        {
            return false;
        }

        return parameter.Type switch
        {
            AnimatorParameterType.Bool or AnimatorParameterType.Trigger =>
                Mode switch
                {
                    AnimatorConditionMode.If => parameter.BoolValue,
                    AnimatorConditionMode.IfNot => !parameter.BoolValue,

                    // A threshold comparison against a bool is meaningless; treat it as unmet instead of guessing.
                    _ => false
                },

            AnimatorParameterType.Int => Mode switch
            {
                AnimatorConditionMode.Greater => parameter.IntValue > Threshold,
                AnimatorConditionMode.Less => parameter.IntValue < Threshold,
                AnimatorConditionMode.Equals => parameter.IntValue == Threshold,
                AnimatorConditionMode.NotEqual => parameter.IntValue != Threshold,

                // A bare If/IfNot against a number means "non-zero", which is how Unity reads it.
                AnimatorConditionMode.If => parameter.IntValue != 0,
                AnimatorConditionMode.IfNot => parameter.IntValue == 0,
                _ => false
            },

            _ => Mode switch
            {
                AnimatorConditionMode.Greater => parameter.FloatValue > Threshold,
                AnimatorConditionMode.Less => parameter.FloatValue < Threshold,
                AnimatorConditionMode.Equals => parameter.FloatValue == Threshold,
                AnimatorConditionMode.NotEqual => parameter.FloatValue != Threshold,
                AnimatorConditionMode.If => parameter.FloatValue != 0f,
                AnimatorConditionMode.IfNot => parameter.FloatValue == 0f,
                _ => false
            }
        };
    }
}

/// <summary>
/// A transition between two states: how long it takes, when it may start, and the conditions that must all pass.
/// </summary>
public sealed class AnimatorTransition
{
    public AnimatorTransition(AnimatorState destination)
    {
        Destination = destination ?? throw new ArgumentNullException(nameof(destination));
    }

    public AnimatorState Destination { get; }

    /// <summary>Seconds the blend takes. Zero is an instant switch.</summary>
    public float Duration { get; set; }

    /// <summary>Normalized time the transition is allowed to start at, honoured when <see cref="HasExitTime"/>.</summary>
    public float ExitTime { get; set; } = 1f;

    public bool HasExitTime { get; set; }

    /// <summary>Normalized offset into the destination the transition lands at, for a clip that is not at its start.</summary>
    public float TransitionOffset { get; set; }

    /// <summary>The conditions, ANDed. An empty list means the transition is unconditional — a "go" the moment it may.</summary>
    public List<AnimatorCondition> Conditions { get; } = [];

    /// <summary>Adds a condition and returns this transition, so a controller can be written as one expression.</summary>
    public AnimatorTransition When(int parameterHash, AnimatorConditionMode mode, float threshold = 0f)
    {
        Conditions.Add(new AnimatorCondition(parameterHash, mode, threshold));

        return this;
    }

    /// <summary>True when every condition passes; an unconditional transition is always true.</summary>
    public bool AreConditionsMet(Func<int, AnimatorParameter?> lookup)
    {
        foreach (AnimatorCondition condition in Conditions)
        {
            if (!condition.IsMetBy(lookup(condition.ParameterHash)))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The motion a state plays: one clip, or a set of clips blended by a single parameter.</summary>
public abstract class AnimatorMotion
{
    /// <summary>True when the motion has nothing to sample, so a state built on it writes no pose.</summary>
    public abstract bool IsEmpty { get; }

    /// <summary>
    /// Samples the motion at a normalized time, into a pose at a weight. The caller owns the pose and the blending.
    /// </summary>
    /// <param name="normalizedTime">Position in the motion, <c>0..1</c>.</param>
    /// <param name="pose">Where to blend the result.</param>
    /// <param name="weight">How much of it to take.</param>
    /// <param name="parameter">The controller's parameter lookup, which a blend tree needs and a clip ignores.</param>
    public abstract void Sample(float normalizedTime, AnimationPose pose, float weight, Func<int, AnimatorParameter?> parameter);
}

/// <summary>One clip, played straight — the overwhelmingly common case.</summary>
public sealed class ClipMotion : AnimatorMotion
{
    public ClipMotion(AnimationClip clip)
    {
        Clip = clip ?? throw new ArgumentNullException(nameof(clip));
    }

    public AnimationClip Clip { get; }

    public override bool IsEmpty => Clip.IsEmpty;

    public override void Sample(float normalizedTime, AnimationPose pose, float weight, Func<int, AnimatorParameter?> parameter)
    {
        // Sampling goes through the clip's own wrap arithmetic, so a looping clip plays a cycle and a clamping one
        // holds its last frame; normalized time is multiplied out here because a state knows its own speed.
        Clip.Sample(normalizedTime * Clip.Length, pose, weight);
    }
}

/// <summary>
/// A 1D blend tree: two or more clips at thresholds, interpolating the pair whose thresholds bracket the parameter.
/// This is what a Speed-driven walk/run looks like, and it covers the overwhelming majority of locomotion.
/// </summary>
/// <remarks>
/// Thresholds are sorted on first use, so a controller may list its motions in any order. A parameter outside the
/// range clamps to the nearest motion; a parameter exactly on a threshold plays that motion alone.
/// </remarks>
public sealed class BlendTree1D : AnimatorMotion
{
    public BlendTree1D(int parameterHash)
    {
        ParameterHash = parameterHash;
    }

    /// <summary>The parameter that drives the blend.</summary>
    public int ParameterHash { get; }

    /// <summary>The motions and the threshold each one sits at.</summary>
    public List<BlendTreeEntry> Entries { get; } = [];

    public override bool IsEmpty => Entries.Count == 0;

    /// <summary>
    /// The longest clip in the tree, in seconds, which is the tree's cycle: every entry is sampled at the same
    /// normalized time, so the tree runs at the pace of its slowest motion.
    /// </summary>
    public float Length => Entries.Count == 0 ? 0f : Entries.Max(entry => entry.Clip.Length);

    /// <summary>Adds a motion at a threshold, returning this tree so it can be built as one expression.</summary>
    public BlendTree1D Add(AnimationClip clip, float threshold)
    {
        Entries.Add(new BlendTreeEntry(clip, threshold));

        return this;
    }

    public override void Sample(float normalizedTime, AnimationPose pose, float weight, Func<int, AnimatorParameter?> parameter)
    {
        if (Entries.Count == 0)
        {
            return;
        }

        List<BlendTreeEntry> sorted = [.. Entries];
        sorted.Sort((left, right) => left.Threshold.CompareTo(right.Threshold));

        if (sorted.Count == 1)
        {
            SampleClip(sorted[0].Clip, normalizedTime, pose, weight);

            return;
        }

        float value = parameter(ParameterHash)?.FloatValue ?? 0f;

        // Outside the range there is nothing to blend with, so the nearest motion plays alone rather than fading
        // toward a weight the tree does not hold.
        if (value <= sorted[0].Threshold)
        {
            SampleClip(sorted[0].Clip, normalizedTime, pose, weight);

            return;
        }

        if (value >= sorted[^1].Threshold)
        {
            SampleClip(sorted[^1].Clip, normalizedTime, pose, weight);

            return;
        }

        for (int index = 0; index < sorted.Count - 1; index++)
        {
            BlendTreeEntry lower = sorted[index];
            BlendTreeEntry upper = sorted[index + 1];

            if (value < lower.Threshold || value > upper.Threshold)
            {
                continue;
            }

            float span = upper.Threshold - lower.Threshold;

            if (span <= 0f)
            {
                SampleClip(lower.Clip, normalizedTime, pose, weight);

                return;
            }

            float t = (value - lower.Threshold) / span;

            // The far clip is faded in over the near one rather than both being sampled at a fraction: blending two
            // poses at partial weights against an empty pose would mix them with the identity.
            SampleClip(lower.Clip, normalizedTime, pose, weight * (1f - t));
            SampleClip(upper.Clip, normalizedTime, pose, weight * t);

            return;
        }
    }

    private static void SampleClip(AnimationClip clip, float normalizedTime, AnimationPose pose, float weight) =>
        clip.Sample(normalizedTime * clip.Length, pose, weight);
}

/// <summary>One motion of a blend tree, at the threshold it is reached at.</summary>
public sealed class BlendTreeEntry
{
    public BlendTreeEntry(AnimationClip clip, float threshold)
    {
        Clip = clip ?? throw new ArgumentNullException(nameof(clip));
        Threshold = threshold;
    }

    public AnimationClip Clip { get; }

    public float Threshold { get; }
}

/// <summary>How a <see cref="BlendTree2D"/> turns its two parameters into clip weights — Unity's four <c>BlendTreeType</c> values.</summary>
public enum BlendTree2DType
{
    /// <summary>Only direction matters: the two motions whose positions bracket the input's angle share the blend by angle.</summary>
    SimpleDirectional2D,

    /// <summary>Direction and magnitude both matter: the bracketing pair shares the blend by where the input point falls on the chord between their positions.</summary>
    FreeformDirectional2D,

    /// <summary>Motions anywhere in the plane: the input's barycentric weights inside the Delaunay triangle that holds it, clamped to the hull outside.</summary>
    FreeformCartesian2D,

    /// <summary>No positions: every motion is blended by its own parameter, which the tree reads directly.</summary>
    Direct2D,
}

/// <summary>
/// One motion of a <see cref="BlendTree2D"/>, at the <c>(X, Y)</c> position the tree's parameters are
/// measured against. In a <see cref="BlendTree2DType.Direct2D"/> tree the position is unused and
/// <see cref="DirectParameterHash"/> — set by <see cref="BlendTree2D.AddDirect"/> — carries the weight.
/// </summary>
public sealed class BlendTree2DEntry
{
    public BlendTree2DEntry(AnimationClip clip, float x, float y)
    {
        Clip = clip ?? throw new ArgumentNullException(nameof(clip));
        X = x;
        Y = y;
    }

    /// <summary>The motion.</summary>
    public AnimationClip Clip { get; }

    /// <summary>The entry's position on the tree's X axis.</summary>
    public float X { get; }

    /// <summary>The entry's position on the tree's Y axis.</summary>
    public float Y { get; }

    /// <summary>
    /// The parameter that drives this entry's weight in a Direct tree, or zero when the entry has none.
    /// </summary>
    public int DirectParameterHash { get; internal set; }
}

/// <summary>
/// A 2D blend tree: clips placed at <c>(X, Y)</c> positions, blended by where a two-parameter point
/// falls among them. This is the directional-locomotion shape — eight walk cycles around the circle
/// and a fabricated input of (strafe, forward) velocity, so the gait follows where the character
/// actually moves instead of snapping between sector states. Unity's four blend modes are
/// <see cref="BlendTree2DType"/>; the semantics are stated there and in <c>docs/animation.md</c>.
/// </summary>
/// <remarks>
/// Like the 1D tree, entries may be listed in any order — directional modes sort by angle, the
/// cartesian mode triangulates. Every entry is sampled at the same normalized time through its own
/// cycle, and the tree's length (the state's clock) is its longest clip. In the directional modes an
/// entry sitting on the origin belongs to no sector: put an idle there in a cartesian tree, or give
/// it its own state, as Unity requires.
/// </remarks>
public sealed class BlendTree2D : AnimatorMotion
{
    public BlendTree2D(int parameterXHash, int parameterYHash, BlendTree2DType type = BlendTree2DType.FreeformDirectional2D)
    {
        ParameterXHash = parameterXHash;
        ParameterYHash = parameterYHash;
        Type = type;
    }

    /// <summary>The parameter that drives the blend's X coordinate.</summary>
    public int ParameterXHash { get; }

    /// <summary>The parameter that drives the blend's Y coordinate.</summary>
    public int ParameterYHash { get; }

    /// <summary>How the input point becomes weights.</summary>
    public BlendTree2DType Type { get; set; }

    /// <summary>The motions and the positions each one sits at.</summary>
    public List<BlendTree2DEntry> Entries { get; } = [];

    public override bool IsEmpty => Entries.Count == 0;

    /// <summary>The longest clip in the tree, in seconds — the tree's cycle, as on the 1D tree.</summary>
    public float Length => Entries.Count == 0 ? 0f : Entries.Max(entry => entry.Clip.Length);

    /// <summary>Adds a motion at a position, returning this tree so it can be built as one expression.</summary>
    public BlendTree2D Add(AnimationClip clip, float x, float y)
    {
        Entries.Add(new BlendTree2DEntry(clip, x, y));

        return this;
    }

    /// <summary>
    /// Adds a motion driven by its own parameter (Direct trees), returning this tree. The entry's
    /// position is unused in that mode.
    /// </summary>
    public BlendTree2D AddDirect(AnimationClip clip, int directParameterHash)
    {
        BlendTree2DEntry entry = new(clip, 0f, 0f) { DirectParameterHash = directParameterHash };
        Entries.Add(entry);

        return this;
    }

    public override void Sample(float normalizedTime, AnimationPose pose, float weight, Func<int, AnimatorParameter?> parameter)
    {
        if (Entries.Count == 0 || weight == 0f)
        {
            return;
        }

        foreach ((BlendTree2DEntry entry, float entryWeight) in Weights(parameter))
        {
            if (entryWeight > 0f)
            {
                entry.Clip.Sample(normalizedTime * entry.Clip.Length, pose, weight * entryWeight);
            }
        }
    }

    /// <summary>The (entry, weight) pairs the input parameters select under this tree's blend mode.</summary>
    private List<(BlendTree2DEntry Entry, float Weight)> Weights(Func<int, AnimatorParameter?> parameter)
    {
        if (Type == BlendTree2DType.Direct2D)
        {
            return DirectWeights(parameter);
        }

        Vector2 point = new(
            FiniteOrZero(parameter(ParameterXHash)?.FloatValue ?? 0f),
            FiniteOrZero(parameter(ParameterYHash)?.FloatValue ?? 0f));

        return Type == BlendTree2DType.FreeformCartesian2D
            ? CartesianWeights(point)
            : DirectionalWeights(point, freeform: Type == BlendTree2DType.FreeformDirectional2D);
    }

    private static float FiniteOrZero(float value) => float.IsFinite(value) ? value : 0f;

    // ------------------------------------------------------------------ direct

    private List<(BlendTree2DEntry Entry, float Weight)> DirectWeights(Func<int, AnimatorParameter?> parameter)
    {
        List<(BlendTree2DEntry, float)> weights = [];
        foreach (BlendTree2DEntry entry in Entries)
        {
            if (entry.DirectParameterHash == 0)
            {
                continue;
            }

            float value = FiniteOrZero(parameter(entry.DirectParameterHash)?.FloatValue ?? 0f);
            if (value > 0f)
            {
                weights.Add((entry, Math.Clamp(value, 0f, 1f)));
            }
        }

        return weights;
    }

    // ------------------------------------------------------------------ directional

    private List<(BlendTree2DEntry Entry, float Weight)> DirectionalWeights(Vector2 point, bool freeform)
    {
        List<BlendTree2DEntry> ring = [];
        foreach (BlendTree2DEntry entry in Entries)
        {
            if (entry.X * entry.X + entry.Y * entry.Y > 1e-12f)
            {
                ring.Add(entry);
            }
        }

        if (ring.Count == 0)
        {
            return [NearestToOrigin()];
        }

        if (ring.Count == 1)
        {
            return [(ring[0], 1f)];
        }

        // At (nearly) the origin there is no direction to blend by: the entry nearest the origin —
        // the idle, when the tree carries one — plays alone.
        if (point.LengthSquared() < 1e-12f)
        {
            return [NearestToOrigin()];
        }

        ring.Sort((left, right) => MathF.Atan2(left.Y, left.X).CompareTo(MathF.Atan2(right.Y, right.X)));

        float theta = MathF.Atan2(point.Y, point.X);
        for (int index = 0; index < ring.Count; index++)
        {
            BlendTree2DEntry lower = ring[index];
            BlendTree2DEntry upper = ring[(index + 1) % ring.Count];
            float start = MathF.Atan2(lower.Y, lower.X);
            float span = MathF.Atan2(upper.Y, upper.X) - start;
            if (span <= 0f)
            {
                span += MathF.Tau;
            }

            float unwrapped = theta;
            while (unwrapped < start)
            {
                unwrapped += MathF.Tau;
            }

            if (unwrapped > start + span)
            {
                continue;
            }

            float t;
            if (freeform)
            {
                // Where the input falls on the chord between the pair: at an entry's own position
                // that entry plays alone, past it the blend clamps to it, and the magnitude between
                // the origin and the ring read as depth inside the sector.
                Vector2 from = new(lower.X, lower.Y);
                Vector2 edge = new(upper.X - lower.X, upper.Y - lower.Y);
                float lengthSquared = edge.LengthSquared();
                t = lengthSquared > 1e-12f
                    ? Math.Clamp(Vector2.Dot(point - from, edge) / lengthSquared, 0f, 1f)
                    : 0f;
            }
            else
            {
                t = span > 1e-9f ? Math.Clamp((unwrapped - start) / span, 0f, 1f) : 0f;
            }

            return [(lower, 1f - t), (upper, t)];
        }

        // Unreachable for a ring sorted by angle (every direction falls in some sector), but a
        // duplicate-angle ring can skip its only sector; the first entry is as good a lie as any.
        return [(ring[0], 1f)];
    }

    private (BlendTree2DEntry Entry, float Weight) NearestToOrigin()
    {
        BlendTree2DEntry nearest = Entries[0];
        float nearestDistance = nearest.X * nearest.X + nearest.Y * nearest.Y;
        foreach (BlendTree2DEntry entry in Entries)
        {
            float distance = entry.X * entry.X + entry.Y * entry.Y;
            if (distance < nearestDistance)
            {
                nearest = entry;
                nearestDistance = distance;
            }
        }

        return (nearest, 1f);
    }

    // ------------------------------------------------------------------ cartesian

    private List<Vector2>? _triangulationPoints;
    private List<int>? _triangulationOwners;
    private List<(int A, int B, int C)> _triangles = [];

    private List<(BlendTree2DEntry Entry, float Weight)> CartesianWeights(Vector2 point)
    {
        if (Entries.Count == 1)
        {
            return [(Entries[0], 1f)];
        }

        EnsureTriangulation();
        List<Vector2> points = _triangulationPoints!;
        List<int> owners = _triangulationOwners!;

        if (_triangles.Count == 0)
        {
            // One or two distinct positions (or all collinear): the closest point on the segment
            // through them, or the nearest entry when even a segment is degenerate.
            if (points.Count == 2)
            {
                Vector2 edge = points[1] - points[0];
                float lengthSquared = edge.LengthSquared();
                float t = lengthSquared > 1e-12f
                    ? Math.Clamp(Vector2.Dot(point - points[0], edge) / lengthSquared, 0f, 1f)
                    : 0f;
                return [(Entries[owners[0]], 1f - t), (Entries[owners[1]], t)];
            }

            return [NearestEntry(point)];
        }

        (float W0, float W1, float W2)? bestClamped = null;
        float bestDistanceSquared = float.MaxValue;
        int[] bestTriangle = [];

        foreach ((int a, int b, int c) in _triangles)
        {
            if (Barycentric(point, points[a], points[b], points[c]) is not { } barycentric)
            {
                continue;
            }

            float w0 = barycentric.W0, w1 = barycentric.W1, w2 = barycentric.W2;
            if (w0 >= -1e-6f && w1 >= -1e-6f && w2 >= -1e-6f)
            {
                return WeightedTriangle([(a, Math.Clamp(w0, 0f, 1f)), (b, Math.Clamp(w1, 0f, 1f)), (c, Math.Clamp(w2, 0f, 1f))]);
            }

            // Outside the hull: this triangle's clamped weights are a candidate, judged by how far
            // the point they reconstruct sits from the input.
            float c0 = Math.Max(w0, 0f), c1 = Math.Max(w1, 0f), c2 = Math.Max(w2, 0f);
            float sum = c0 + c1 + c2;
            if (sum <= 1e-12f)
            {
                continue;
            }

            c0 /= sum;
            c1 /= sum;
            c2 /= sum;
            Vector2 reconstructed = (points[a] * c0) + (points[b] * c1) + (points[c] * c2);
            float distanceSquared = (point - reconstructed).LengthSquared();
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                bestClamped = (c0, c1, c2);
                bestTriangle = [a, b, c];
            }
        }

        if (bestClamped is { } clamped)
        {
            return WeightedTriangle([
                (bestTriangle[0], clamped.W0),
                (bestTriangle[1], clamped.W1),
                (bestTriangle[2], clamped.W2),
            ]);
        }

        return [NearestEntry(point)];
    }

    private List<(BlendTree2DEntry Entry, float Weight)> WeightedTriangle(List<(int Point, float Weight)> parts)
    {
        List<(BlendTree2DEntry, float)> weights = [];
        foreach ((int pointIndex, float weight) in parts)
        {
            if (weight > 0f)
            {
                weights.Add((Entries[_triangulationOwners![pointIndex]], weight));
            }
        }

        return weights;
    }

    private (BlendTree2DEntry Entry, float Weight) NearestEntry(Vector2 point)
    {
        BlendTree2DEntry nearest = Entries[0];
        float nearestDistance = (point - new Vector2(nearest.X, nearest.Y)).LengthSquared();
        foreach (BlendTree2DEntry entry in Entries)
        {
            float distance = (point - new Vector2(entry.X, entry.Y)).LengthSquared();
            if (distance < nearestDistance)
            {
                nearest = entry;
                nearestDistance = distance;
            }
        }

        return (nearest, 1f);
    }

    /// <summary>
    /// Barycentric weights of <paramref name="point"/> in a triangle, or null for a degenerate one.
    /// </summary>
    private static (float W0, float W1, float W2)? Barycentric(Vector2 point, Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 edge0 = b - a;
        Vector2 edge1 = c - a;
        Vector2 delta = point - a;
        float denominator = (edge0.X * edge1.Y) - (edge1.X * edge0.Y);
        if (MathF.Abs(denominator) < 1e-12f)
        {
            return null;
        }

        float w1 = ((delta.X * edge1.Y) - (edge1.X * delta.Y)) / denominator;
        float w2 = ((edge0.X * delta.Y) - (delta.X * edge0.Y)) / denominator;
        return (1f - w1 - w2, w1, w2);
    }

    /// <summary>
    /// (Re)builds the Delaunay triangulation of the entry positions when they changed. Duplicate
    /// positions are triangulated once, under their first entry; a tree that lists the same position
    /// twice reads the first one's clip there.
    /// </summary>
    private void EnsureTriangulation()
    {
        List<Vector2> points = [];
        List<int> owners = [];
        foreach (BlendTree2DEntry entry in Entries)
        {
            Vector2 position = new(entry.X, entry.Y);
            if (!points.Contains(position))
            {
                points.Add(position);
                owners.Add(Entries.IndexOf(entry));
            }
        }

        if (_triangulationPoints is not null && _triangulationPoints.SequenceEqual(points))
        {
            return;
        }

        _triangulationPoints = points;
        _triangulationOwners = owners;
        _triangles = points.Count < 3 ? [] : Delaunay(points);
    }

    /// <summary>Bowyer–Watson Delaunay triangulation over a supertriangle, super-vertex triangles stripped.</summary>
    private static List<(int A, int B, int C)> Delaunay(List<Vector2> points)
    {
        float minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
        float minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        float span = MathF.Max(MathF.Max(maxX - minX, maxY - minY), 1f);
        Vector2 center = new((minX + maxX) / 2f, (minY + maxY) / 2f);
        float reach = span * 64f + 16f;

        List<Vector2> all = [.. points, new(center.X - reach, center.Y - reach * 0.5f), new(center.X + reach, center.Y - reach * 0.5f), new(center.X, center.Y + reach)];
        int super0 = points.Count, super1 = points.Count + 1, super2 = points.Count + 2;
        List<(int A, int B, int C)> triangles = [(super0, super1, super2)];

        for (int index = 0; index < points.Count; index++)
        {
            List<(int A, int B, int C)> bad = [];
            foreach ((int a, int b, int c) in triangles)
            {
                if (CircumcircleContains(all[a], all[b], all[c], points[index]))
                {
                    bad.Add((a, b, c));
                }
            }

            if (bad.Count == 0)
            {
                continue;
            }

            // Boundary edges are those the bad triangles do not share with each other.
            Dictionary<(int, int), int> edgeUses = [];
            foreach ((int a, int b, int c) in bad)
            {
                foreach ((int u, int v) in new[] { (a, b), (b, c), (c, a) })
                {
                    (int, int) key = u < v ? (u, v) : (v, u);
                    edgeUses[key] = edgeUses.TryGetValue(key, out int uses) ? uses + 1 : 1;
                }
            }

            triangles.RemoveAll(triangle => bad.Contains(triangle));
            foreach (((int u, int v), int uses) in edgeUses)
            {
                if (uses == 1)
                {
                    triangles.Add((u, v, index));
                }
            }
        }

        return triangles
            .Where(triangle => triangle.A < points.Count && triangle.B < points.Count && triangle.C < points.Count)
            .ToList();
    }

    /// <summary>Whether a point lies strictly inside a triangle's circumcircle (degenerate triangles contain nothing).</summary>
    private static bool CircumcircleContains(Vector2 a, Vector2 b, Vector2 c, Vector2 point)
    {
        float d = 2f * ((a.X * (b.Y - c.Y)) + (b.X * (c.Y - a.Y)) + (c.X * (a.Y - b.Y)));
        if (MathF.Abs(d) < 1e-12f)
        {
            return false;
        }

        float aSquared = (a.X * a.X) + (a.Y * a.Y);
        float bSquared = (b.X * b.X) + (b.Y * b.Y);
        float cSquared = (c.X * c.X) + (c.Y * c.Y);
        Vector2 circumcenter = new(
            ((aSquared * (b.Y - c.Y)) + (bSquared * (c.Y - a.Y)) + (cSquared * (a.Y - b.Y))) / d,
            ((aSquared * (c.X - b.X)) + (bSquared * (a.X - c.X)) + (cSquared * (b.X - a.X))) / d);
        float radiusSquared = (circumcenter - a).LengthSquared();
        return (circumcenter - point).LengthSquared() < radiusSquared - 1e-9f;
    }
}

/// <summary>A state: a motion, how fast it plays, and the transitions leaving it.</summary>
public sealed class AnimatorState
{
    public AnimatorState(string name, AnimatorMotion? motion = null)
    {
        Name = name ?? string.Empty;
        Motion = motion;
        Hash = AnimatorController.StringToHash(Name);
    }

    public string Name { get; }

    public int Hash { get; }

    public AnimatorMotion? Motion { get; set; }

    /// <summary>Playback rate; negative plays the motion backwards.</summary>
    public float Speed { get; set; } = 1f;

    /// <summary>Normalized position the state starts at, so a cycle can begin part-way through.</summary>
    public float CycleOffset { get; set; }

    /// <summary>The transitions leaving this state, in the order they are tried.</summary>
    public List<AnimatorTransition> Transitions { get; } = [];

    /// <summary>Adds a transition to another state and returns it, so conditions can be chained onto it.</summary>
    public AnimatorTransition TransitionTo(AnimatorState destination)
    {
        AnimatorTransition transition = new(destination);
        Transitions.Add(transition);

        return transition;
    }
}

/// <summary>A layer: a state machine with a weight, blended over the layers beneath it.</summary>
public sealed class AnimatorLayer
{
    public AnimatorLayer(string name)
    {
        Name = name ?? string.Empty;
    }

    public string Name { get; }

    public float Weight { get; set; } = 1f;

    public AnimatorLayerBlendMode BlendMode { get; set; } = AnimatorLayerBlendMode.Override;

    /// <summary>The states, by name, in the order they were added.</summary>
    public Dictionary<string, AnimatorState> States { get; } = new(StringComparer.Ordinal);

    /// <summary>The state the layer starts in. The first state added becomes it when none is set.</summary>
    public AnimatorState? DefaultState { get; set; }

    /// <summary>
    /// Transitions that may fire from any state — Unity's "Any State". Tried before the current state's own
    /// transitions, so a hit reaction interrupts whatever is playing.
    /// </summary>
    public List<AnimatorTransition> AnyStateTransitions { get; } = [];

    /// <summary>The reference pose an additive layer adds its delta to; null means the identity.</summary>
    public AnimationPose? AdditiveReferencePose { get; set; }

    /// <summary>
    /// Which human bones this layer may drive, or null for all of them — Unity's <c>AnimatorLayerMask</c> in the
    /// humanoid form. The mask names human bones and resolves against the animator's avatar at play time, so one
    /// controller can drive differently named rigs. A mask with no avatar to resolve against drives no bones
    /// rather than all of them.
    /// </summary>
    public AvatarMask? Mask { get; set; }

    /// <summary>Adds a state under a name and returns it, so a controller can be written as one expression.</summary>
    public AnimatorState AddState(string name, AnimatorMotion? motion = null)
    {
        AnimatorState state = new(name, motion);
        States[name] = state;
        DefaultState ??= state;

        return state;
    }

    /// <summary>Adds a state that plays one clip.</summary>
    public AnimatorState AddState(string name, AnimationClip clip) => AddState(name, new ClipMotion(clip));

    /// <summary>Adds an Any State transition and returns it, so conditions can be chained onto it.</summary>
    public AnimatorTransition AnyState(AnimatorState destination)
    {
        AnimatorTransition transition = new(destination);
        AnyStateTransitions.Add(transition);

        return transition;
    }
}

/// <summary>
/// A controller asset: the parameters, the layers, and the hashing that ties a parameter's name to its number.
/// This is Unity's <c>AnimatorController</c>, and the shape the <c>.controller</c> file of §6 will carry.
/// </summary>
/// <remarks>
/// <para>
/// Parameters can be addressed by name or by the int <see cref="AnimatorController.StringToHash"/> produces. The hash
/// is FNV-1a over the name's UTF-8 bytes: stable across runs and platforms, and deliberately **not** interchangeable
/// with a hash Unity's editor bakes, whose algorithm is not published. Anything that persists a hash must persist the
/// name next to it.
/// </para>
/// <para>
/// The controller is data only — no clock, no pose, no scene — so a state machine can be built and reasoned about
/// without any of the machinery that plays it. <see cref="Animator"/> is what turns it into motion.
/// </para>
/// </remarks>
public class AnimatorController
{
    private readonly List<AnimatorParameter> _parameters = [];
    private readonly Dictionary<int, AnimatorParameter> _byHash = [];
    private readonly Dictionary<string, AnimatorParameter> _byName = new(StringComparer.Ordinal);

    public AnimatorController(string name = "Controller")
    {
        Name = name ?? string.Empty;
    }

    public string Name { get; set; }

    /// <summary>
    /// The guid of the <c>.controller</c> asset this controller was loaded from (or saved to), or empty for one
    /// with no file. A scene links an Animator's controller by this guid — see <c>docs/animation.md</c> §6.
    /// </summary>
    public string AssetGuid { get; set; } = string.Empty;

    /// <summary>Where the <c>.controller</c> file lives, as the writer knew it; empty for a controller with no file.</summary>
    public string AssetPath { get; set; } = string.Empty;

    public IReadOnlyList<AnimatorLayer> Layers => _layers;

    private readonly List<AnimatorLayer> _layers = [];

    public IReadOnlyList<AnimatorParameter> Parameters => _parameters;

    /// <summary>
    /// FNV-1a over the name's UTF-8 bytes — the engine's stand-in for Unity's unpublished
    /// <c>Animator.StringToHash</c>.
    /// </summary>
    /// <remarks>
    /// FNV-1a is chosen because it is a handful of lines, has no table, and is defined by a published constant, so two
    /// builds of this engine in two languages agree. It is **not** Unity's algorithm: a number baked by Unity's editor
    /// will not match, which is why every place that stores a hash stores the name as well.
    /// </remarks>
    /// <param name="name">The parameter or state name.</param>
    /// <returns>A stable 32-bit hash.</returns>
    public static int StringToHash(string name)
    {
        // FNV-1a, 32-bit: offset basis 2166136261, prime 16777619.
        const uint offsetBasis = 2166136261;
        const uint prime = 16777619;

        uint hash = offsetBasis;

        foreach (byte value in Encoding.UTF8.GetBytes(name ?? string.Empty))
        {
            hash ^= value;
            hash *= prime;
        }

        return unchecked((int)hash);
    }

    /// <summary>Adds a layer and returns it, so a controller can be written as one expression.</summary>
    public AnimatorLayer AddLayer(string name)
    {
        AnimatorLayer layer = new(name);
        _layers.Add(layer);

        return layer;
    }

    /// <summary>Adds a parameter and returns it, so a controller can be written as one expression.</summary>
    public AnimatorParameter AddParameter(string name, AnimatorParameterType type)
    {
        AnimatorParameter parameter = new(name, type);

        // A name is one parameter: re-adding the same name with a different type replaces the old one rather than
        // leaving two entries with the same hash and different behaviour.
        if (_byHash.TryGetValue(parameter.Hash, out AnimatorParameter? existing))
        {
            _parameters.Remove(existing);
        }

        if (_byName.TryGetValue(parameter.Name, out AnimatorParameter? named))
        {
            _parameters.Remove(named);
        }

        _parameters.Add(parameter);
        _byHash[parameter.Hash] = parameter;
        _byName[parameter.Name] = parameter;

        return parameter;
    }

    /// <summary>Finds a parameter by name, or null.</summary>
    public AnimatorParameter? FindParameter(string name) =>
        _byName.GetValueOrDefault(name ?? string.Empty);

    /// <summary>Finds a parameter by hash, or null. The hash is the only thing a baked condition carries.</summary>
    public AnimatorParameter? FindParameter(int hash) => _byHash.GetValueOrDefault(hash);

    /// <summary>Finds a state by name in a layer.</summary>
    public AnimatorState? FindState(string stateName, int layer = 0) =>
        layer >= 0 && layer < _layers.Count ? _layers[layer].States.GetValueOrDefault(stateName) : null;

    /// <summary>
    /// Every state name a layer declares, which is what a state-machine inspector lists and what a state change
    /// animation targets.
    /// </summary>
    public IEnumerable<string> StateNames(int layer = 0) =>
        layer >= 0 && layer < _layers.Count ? _layers[layer].States.Keys : [];

    /// <summary>Clears every parameter back to its type's zero, as a controller does when a scene reloads.</summary>
    public void ResetParameters()
    {
        foreach (AnimatorParameter parameter in _parameters)
        {
            parameter.Reset();
        }
    }
}
