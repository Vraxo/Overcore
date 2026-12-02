using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// Which property of a bone a curve drives — the three glTF paths, plus a morph target's weight
/// (<see cref="BlendShape"/>), which glTF animates through its <c>weights</c> channels.
/// </summary>
public enum AnimationProperty
{
    LocalPosition,
    LocalRotation,
    LocalScale,
    BlendShape
}

/// <summary>Which component of that property a curve drives. Component curves are how a glTF channel is stored.</summary>
public enum AnimationAxis
{
    X,
    Y,
    Z,
    W
}

/// <summary>How the values between two keys are produced. A clip carries one mode for all of its curves.</summary>
public enum AnimationInterpolation
{
    /// <summary>Straight lines, or slerp for rotations.</summary>
    Linear,

    /// <summary>Hold the earlier key until the next one's exact time.</summary>
    Constant,

    /// <summary>Hermite segments whose tangents come from the asset (glTF <c>CUBICSPLINE</c>).</summary>
    Cubic
}

/// <summary>One key: a time in seconds, the value there, and the tangents a cubic segment needs.</summary>
public readonly record struct AnimationKey
{
    public AnimationKey(float time, float value) : this(time, value, 0f, 0f)
    {
    }

    public AnimationKey(float time, float value, float inTangent, float outTangent)
    {
        Time = time;
        Value = value;
        InTangent = inTangent;
        OutTangent = outTangent;
    }

    /// <summary>Seconds from the clip's start.</summary>
    public float Time { get; init; }

    /// <summary>The value at <see cref="Time"/>.</summary>
    public float Value { get; init; }

    /// <summary>Derivative arriving at the key, for <see cref="AnimationInterpolation.Cubic"/>.</summary>
    public float InTangent { get; init; }

    /// <summary>Derivative leaving the key, for <see cref="AnimationInterpolation.Cubic"/>.</summary>
    public float OutTangent { get; init; }
}

/// <summary>
/// One property of one bone, sampled over time: Unity's <c>AnimationCurve</c> inside an <c>AnimationClip</c>, and
/// one glTF animation channel.
/// </summary>
/// <remarks>
/// <para>
/// A curve is identified by the path of the bone it drives and the property/axis it drives there. The path is the
/// hierarchy path from the clip's root (<c>"Hips/Spine/Chest"</c>), with the empty string meaning the root itself —
/// the same addressing glTF channels and Unity bindings use.
/// </para>
/// <para>
/// Keys are kept sorted by time, because sampling is a bracketing search. Adding a key out of order sorts on the
/// next sample rather than throwing: an importer reads a file's keys in file order, which is not always sorted.
/// </para>
/// </remarks>
public class AnimationCurve
{
    private readonly List<AnimationKey> _keys = [];

    /// <param name="bonePath">Hierarchy path from the clip's root; empty for the root.</param>
    /// <param name="property">Which transform property is driven.</param>
    /// <param name="axis">Which component of it is driven.</param>
    /// <param name="target">
    /// The morph target's name when <paramref name="property"/> is <see cref="AnimationProperty.BlendShape"/>;
    /// empty otherwise. A blend-shape curve drives one scalar — its <paramref name="axis"/> is X by convention and
    /// carries no meaning.
    /// </param>
    public AnimationCurve(string bonePath, AnimationProperty property, AnimationAxis axis, string target = "")
    {
        BonePath = bonePath ?? string.Empty;
        Property = property;
        Axis = axis;
        Target = target ?? string.Empty;
    }

    /// <summary>Creates a standalone scalar curve (used by VFX, UI, or gameplay curves not bound to a glTF bone).</summary>
    public AnimationCurve()
        : this(string.Empty, AnimationProperty.LocalScale, AnimationAxis.X)
    {
    }

    /// <summary>Creates a linear two-key scalar curve from <paramref name="valueStart"/> to <paramref name="valueEnd"/>.</summary>
    public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
    {
        AnimationCurve curve = new()
        {
            Interpolation = AnimationInterpolation.Linear
        };
        curve.AddKey(timeStart, valueStart);
        curve.AddKey(timeEnd, valueEnd);
        return curve;
    }

    /// <summary>Hierarchy path from the clip's root, <c>"Hips/Spine"</c>, or empty for the root.</summary>
    public string BonePath { get; }

    public AnimationProperty Property { get; }

    public AnimationAxis Axis { get; }

    /// <summary>
    /// The morph target's name for a <see cref="AnimationProperty.BlendShape"/> curve, empty for transform curves.
    /// </summary>
    public string Target { get; }

    /// <summary>
    /// How this curve's keys are interpolated. glTF puts the mode on the sampler, so it travels with the channel: one
    /// clip can hold a stepped visibility track and a cubic limb at the same time. A hand-built curve defaults to
    /// linear, which is also the clip-wide default.
    /// </summary>
    public AnimationInterpolation Interpolation { get; set; } = AnimationInterpolation.Linear;

    /// <summary>The keys, in time order.</summary>
    public IReadOnlyList<AnimationKey> Keys => _keys;

    /// <summary>The time of the first key, or zero when the curve is empty.</summary>
    public float StartTime => _keys.Count == 0 ? 0f : _keys[0].Time;

    /// <summary>The time of the last key, or zero when the curve is empty.</summary>
    public float EndTime => _keys.Count == 0 ? 0f : _keys[^1].Time;

    public void AddKey(float time, float value) => AddKey(new AnimationKey(time, value));

    /// <summary>Evaluates the curve at <paramref name="time"/> using its own <see cref="Interpolation"/> mode.</summary>
    public float Evaluate(float time) => Evaluate(time, Interpolation);

    /// <summary>Adds a key, keeping the list sorted if the time is not past the last one.</summary>
    public void AddKey(AnimationKey key)
    {
        if (!float.IsFinite(key.Time))
        {
            return;
        }

        if (_keys.Count == 0 || key.Time >= _keys[^1].Time)
        {
            _keys.Add(key);
            return;
        }

        int index = _keys.FindIndex(existing => existing.Time > key.Time);
        _keys.Insert(index < 0 ? _keys.Count : index, key);
    }

    /// <summary>
    /// The curve's value at <paramref name="time"/>, by <paramref name="interpolation"/>. Times outside the keys
    /// clamp to the first or last value — wrapping is the clip's job, not the curve's.
    /// </summary>
    public float Evaluate(float time, AnimationInterpolation interpolation)
    {
        if (_keys.Count == 0)
        {
            return 0f;
        }

        if (_keys.Count == 1 || time <= _keys[0].Time)
        {
            return _keys[0].Value;
        }

        if (time >= _keys[^1].Time)
        {
            return _keys[^1].Value;
        }

        int right = _keys.FindIndex(key => key.Time > time);
        int left = right - 1;

        AnimationKey from = _keys[left];
        AnimationKey to = _keys[right];

        float span = to.Time - from.Time;

        if (span <= 0f || interpolation == AnimationInterpolation.Constant)
        {
            return from.Value;
        }

        float t = (time - from.Time) / span;

        return interpolation == AnimationInterpolation.Cubic
            ? EvaluateCubic(from, to, span, t)
            : from.Value + ((to.Value - from.Value) * t);
    }

    /// <summary>
    /// The two keys that bracket <paramref name="time"/> and how far between them it sits, which is what a rotation
    /// needs to slerp: four component curves cannot be slerped axis by axis, so the pair has to be picked once for the
    /// quaternion they make up together.
    /// </summary>
    /// <param name="time">A time within the curve's range.</param>
    /// <param name="from">The key at or before the time.</param>
    /// <param name="to">The key after it, or the same key when there is no segment.</param>
    /// <param name="t">How far from <paramref name="from"/> to <paramref name="to"/>, in <c>0..1</c>.</param>
    /// <returns>True when a real segment was found; false when the time is outside the keys or nothing brackets it.</returns>
    public bool TryGetSegment(float time, out AnimationKey from, out AnimationKey to, out float t)
    {
        from = default;
        to = default;
        t = 0f;

        if (_keys.Count < 2)
        {
            return false;
        }

        if (time <= _keys[0].Time)
        {
            from = _keys[0];
            to = _keys[0];

            return false;
        }

        if (time >= _keys[^1].Time)
        {
            from = _keys[^1];
            to = _keys[^1];

            return false;
        }

        int right = _keys.FindIndex(key => key.Time > time);

        from = _keys[right - 1];
        to = _keys[right];

        float span = to.Time - from.Time;

        if (span <= 0f)
        {
            to = from;

            return false;
        }

        t = (time - from.Time) / span;

        return true;
    }

    /// <summary>
    /// The Hermite segment between two keys. glTF stores tangents as derivatives in value-per-second, so they are
    /// scaled by the segment's length before entering the standard basis polynomials.
    /// </summary>
    private static float EvaluateCubic(AnimationKey from, AnimationKey to, float span, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;

        float m0 = from.OutTangent * span;
        float m1 = to.InTangent * span;

        return (((2f * t3) - (3f * t2) + 1f) * from.Value)
             + ((t3 - (2f * t2) + t) * m0)
             + (((-2f * t3) + (3f * t2)) * to.Value)
             + ((t3 - t2) * m1);
    }
}
