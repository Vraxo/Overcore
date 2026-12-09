using Overcore.Animation;
using Overcore.Core;
using Overcore.Core.Logging;
using System.Numerics;

namespace Overcore.Components;

public partial class Animator
{
    /// <summary>A value folded into <c>0..1</c>, so a clock running past a state's end wraps rather than overshoots.</summary>
    private static float Wrap01(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        float wrapped = value % 1f;

        return wrapped < 0f ? wrapped + 1f : wrapped;
    }

    /// <summary>How long a motion runs, in seconds. A state with no motion has no length to divide by.</summary>
    private static float LengthOf(AnimatorMotion? motion)
    {
        if (motion is ClipMotion clip)
        {
            return MathF.Max(clip.Clip.Length, 0f);
        }

        if (motion is BlendTree1D tree)
        {
            return MathF.Max(tree.Length, 0f);
        }

        return 0f;
    }

    /// <summary>A state's clock in seconds, as a position through its motion. A motion of no length is at its start.</summary>
    private static float Normalize(float seconds, AnimatorState state)
    {
        float length = LengthOf(state.Motion);

        return length > 0f ? seconds / length : 0f;
    }

    /// <summary>Moves a value toward a target by at most one step, without overshooting it.</summary>
    private static float MoveTowards(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta)
        {
            return target;
        }

        return current + (MathF.Sign(target - current) * maxDelta);
    }

    /// <summary>
    /// One layer's state machine: the state it is in, the transition it is taking, and the two clocks that keep a
    /// cross-fade from snapping when it lands.
    /// </summary>
    private sealed class LayerMachine
    {
        private readonly Action<AnimatorState> _entered;

        private AnimatorState? _current;
        private AnimatorState? _transitionSource;
        private AnimatorTransition? _transition;
        private float _transitionTime;
        private float _stateTime;
        private float _destinationTime;
        private float _normalizedTime;
        private float _previousNormalizedTime;

        private bool _warnedMaskWithoutAvatar;

        /// <summary>
        /// Normalized time since the state was entered, without wrapping. Exit time is a threshold within the state's
        /// stay, so checking it against the wrapped clock would make <c>exitTime = 1</c> unreachable on a looping
        /// clip: the clock hits the end, wraps to near zero, and the check never sees the crossing.
        /// </summary>
        private float _elapsedNormalized;

        public LayerMachine(Action<AnimatorState> entered) => _entered = entered;

        public AnimatorState? Current => _current;

        public float NormalizedTime => _normalizedTime;

        public bool IsInTransition => _transition is not null;

        /// <summary>Enters a state outright, resetting its clock and dropping any transition in flight.</summary>
        public void Enter(AnimatorState state, float normalizedTime, bool notify)
        {
            _current = state;

            // The clock is seconds, so the normalized time a caller names is multiplied out by the motion's length.
            _stateTime = Math.Clamp(normalizedTime, 0f, 1f) * LengthOf(state.Motion);
            _normalizedTime = Wrap01(Normalize(_stateTime, state) + state.CycleOffset);
            _previousNormalizedTime = _normalizedTime;
            _elapsedNormalized = 0f;
            _transition = null;
            _transitionSource = null;
            _transitionTime = 0f;
            _destinationTime = 0f;

            if (notify)
            {
                _entered(state);
            }
        }

        /// <summary>Advances the machine one frame and blends this layer's contribution into the pose.</summary>
        public void Advance(
            AnimatorLayer layer,
            float deltaTime,
            float speedScale,
            Func<int, AnimatorParameter?> parameter,
            AnimationPose pose,
            AnimationPose scratch,
            AnimationPose sourceScratch,
            Avatar? avatar)
        {
            if (_current is null)
            {
                if (layer.DefaultState is null)
                {
                    return;
                }

                Enter(layer.DefaultState, 0f, notify: false);
            }

            _previousNormalizedTime = _normalizedTime;

            AdvanceClock(deltaTime, speedScale);
            AdvanceTransition(layer, deltaTime, speedScale, parameter);

            // A mask gates this layer's writes to the bones it names. It resolves against the animator's avatar
            // each frame; without an avatar it resolves to nothing, so an armed mask never falls open.
            IReadOnlySet<string>? allowed = layer.Mask?.Resolve(avatar);

            if (layer.Mask is not null && avatar is null && !_warnedMaskWithoutAvatar)
            {
                _warnedMaskWithoutAvatar = true;
                Logger.Warning($"[Animator] Layer mask '{layer.Mask.Name}' has no avatar to resolve against; the layer drives no bones.");
            }

            Sample(layer, pose, scratch, sourceScratch, allowed, parameter);
        }

        /// <summary>Fires the events of whichever clips this layer played this frame.</summary>
        public void FireEvents(AnimationEventDispatch events, GameObject root)
        {
            if (_current?.Motion is not ClipMotion clipMotion)
            {
                return;
            }

            events.Fire(
                clipMotion.Clip,
                root,
                _previousNormalizedTime * clipMotion.Clip.Length,
                _normalizedTime * clipMotion.Clip.Length,
                _normalizedTime < _previousNormalizedTime);
        }

        private void AdvanceTransition(
            AnimatorLayer layer,
            float deltaTime,
            float speedScale,
            Func<int, AnimatorParameter?> parameter)
        {
            if (_transition is null)
            {
                // No transition in flight: this is the one place a frame may start one, which is what stops a
                // controller from chaining through its whole graph in a single tick.
                TryTakeTransition(layer, parameter);

                if (_transition is null)
                {
                    return;
                }

                // A transition that begins now still owes this frame its time, or a cut would sit in flight until
                // the next tick for no reason the author asked for.
            }

            // The two states each run on their own clock, so neither jumps when the other starts.
            _destinationTime += deltaTime * _transition!.Destination.Speed * speedScale;
            _transitionTime += deltaTime;

            if (_transition.Duration > 0f && _transitionTime < _transition.Duration)
            {
                return;
            }

            // Landing is not a cut: the destination becomes current carrying the clock it accrued, so the blend holds
            // its final frame instead of snapping to the start.
            AnimatorState destination = _transition.Destination;

            _current = destination;
            _stateTime = _destinationTime;
            _normalizedTime = Wrap01(Normalize(_stateTime, destination) + destination.CycleOffset);
            _previousNormalizedTime = _normalizedTime;
            _elapsedNormalized = 0f;
            _transition = null;
            _transitionSource = null;
            _transitionTime = 0f;
            _destinationTime = 0f;

            _entered(destination);
        }

        private void TryTakeTransition(AnimatorLayer layer, Func<int, AnimatorParameter?> parameter)
        {
            if (_current is null)
            {
                return;
            }

            // Any State first, so an interrupt wins over the current state's own exits.
            if (TryFind(layer.AnyStateTransitions, source: null, parameter, out AnimatorTransition? interrupt))
            {
                Begin(interrupt, parameter);

                return;
            }

            if (TryFind(_current.Transitions, _current, parameter, out AnimatorTransition? transition))
            {
                Begin(transition, parameter);
            }
        }

        private bool TryFind(
            List<AnimatorTransition> transitions,
            AnimatorState? source,
            Func<int, AnimatorParameter?> parameter,
            out AnimatorTransition transition)
        {
            foreach (AnimatorTransition candidate in transitions)
            {
                // A transition with an exit time may not start until the state has reached it; one without may start
                // the moment its conditions pass.
                if (candidate.HasExitTime && source is not null && _elapsedNormalized < candidate.ExitTime)
                {
                    continue;
                }

                if (!candidate.AreConditionsMet(parameter))
                {
                    continue;
                }

                transition = candidate;

                return true;
            }

            transition = null!;

            return false;
        }

        private void Begin(AnimatorTransition transition, Func<int, AnimatorParameter?> parameter)
        {
            _transitionSource = _current;
            _transition = transition;
            _transitionTime = 0f;
            _destinationTime = Math.Clamp(transition.TransitionOffset, 0f, 1f) * LengthOf(_current?.Motion);

            // A trigger is consumed by the transition that read it, so a second jump press does not fire twice.
            foreach (AnimatorCondition condition in transition.Conditions)
            {
                AnimatorParameter? consumed = parameter(condition.ParameterHash);

                if (consumed?.Type == AnimatorParameterType.Trigger)
                {
                    consumed.BoolValue = false;
                }
            }
        }

        private void AdvanceClock(float deltaTime, float speedScale)
        {
            if (_current?.Motion is null || _current.Motion.IsEmpty)
            {
                return;
            }

            // The source keeps playing underneath a transition, so a cross-fade does not freeze the pose it leaves.
            float advance = deltaTime * _current.Speed * speedScale;

            _stateTime += advance;
            _normalizedTime = Wrap01(Normalize(_stateTime, _current) + _current.CycleOffset);

            // A negative speed plays a clip backwards, which still spends time in the state, so progress is unsigned.
            float length = LengthOf(_current.Motion);

            _elapsedNormalized += length > 0f ? MathF.Abs(advance) / length : 0f;
        }

        private void Sample(
            AnimatorLayer layer,
            AnimationPose pose,
            AnimationPose scratch,
            AnimationPose sourceScratch,
            IReadOnlySet<string>? allowed,
            Func<int, AnimatorParameter?> parameter)
        {
            if (_current?.Motion is null || _current.Motion.IsEmpty)
            {
                return;
            }

            float weight = Math.Clamp(layer.Weight, 0f, 1f);

            if (weight <= 0f)
            {
                return;
            }

            if (_transition is null || _transitionSource is null)
            {
                if (allowed is null)
                {
                    _current.Motion.Sample(_normalizedTime, pose, weight, parameter);

                    return;
                }

                // A masked layer samples over the frame's pose and gates the write bone by bone: inside the mask
                // the bones land exactly where an unmasked layer would put them, and outside it nothing moves.
                scratch.CopyFrom(pose);
                _current.Motion.Sample(_normalizedTime, scratch, weight, parameter);
                pose.Blend(scratch, 1f, allowed);

                return;
            }

            // Mid-transition: the destination is sampled over a copy of the frame's pose and faded in by how far the
            // transition has run, so the result lands exactly on the destination at the end.
            float progress = _transition.Duration <= 0f
                ? 1f
                : Math.Clamp(_transitionTime / _transition.Duration, 0f, 1f);

            scratch.CopyFrom(pose);

            _transition.Destination.Motion?.Sample(
                Wrap01(Normalize(_destinationTime, _transition.Destination) + _transition.Destination.CycleOffset),
                scratch,
                1f,
                parameter);

            if (allowed is null)
            {
                _current.Motion.Sample(_normalizedTime, pose, weight * (1f - progress), parameter);

                if (layer.BlendMode == AnimatorLayerBlendMode.Additive)
                {
                    // An additive layer contributes only the difference from its reference pose, which is what lets one
                    // layer nod a head on top of whatever the base layer is doing with the body.
                    ApplyDelta(scratch, layer.AdditiveReferencePose, pose, weight * progress);

                    return;
                }

                pose.Blend(scratch, weight * progress);

                return;
            }

            // Masked transition: the source side gates through its own scratch and the destination fade gates at
            // the blend — the unmasked numbers, per bone, inside the mask.
            sourceScratch.CopyFrom(pose);
            _current.Motion.Sample(_normalizedTime, sourceScratch, weight * (1f - progress), parameter);
            pose.Blend(sourceScratch, 1f, allowed);

            if (layer.BlendMode == AnimatorLayerBlendMode.Additive)
            {
                ApplyDelta(scratch, layer.AdditiveReferencePose, pose, weight * progress, allowed);

                return;
            }

            pose.Blend(scratch, weight * progress, allowed);
        }

        /// <summary>Adds a pose's difference from a reference pose onto the accumulated pose.</summary>
        private static void ApplyDelta(
            AnimationPose posed,
            AnimationPose? reference,
            AnimationPose target,
            float weight,
            IReadOnlySet<string>? allowed = null)
        {
            foreach (string path in posed.BonePaths)
            {
                if (allowed is not null && !allowed.Contains(path))
                {
                    continue;
                }

                AnimationPose.BonePose bone = posed.Get(path);

                AnimationPose.BonePose basePose = reference?.Get(path) ?? AnimationPose.BonePose.Identity;

                Vector3 position = basePose.Position + ((bone.Position - basePose.Position) * weight);
                Vector3 scale = basePose.Scale + ((bone.Scale - basePose.Scale) * weight);

                // A rotation delta is a quaternion proportion: slerping from the identity by the weight applies that
                // fraction of the turn, which a component-wise scale of the quaternion would not.
                Quaternion delta = Quaternion.Normalize(Quaternion.Multiply(
                    Quaternion.Inverse(basePose.Rotation),
                    bone.Rotation));

                Quaternion applied = Quaternion.Slerp(Quaternion.Identity, delta, weight);

                target.Set(path, position, Quaternion.Multiply(basePose.Rotation, applied), scale);
            }
        }
    }
}
