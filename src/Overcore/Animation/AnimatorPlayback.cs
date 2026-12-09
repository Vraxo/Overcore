using Overcore.Animation;
using System.Numerics;

namespace Overcore.Components;

internal sealed class AnimatorPlayback
{
    private readonly Animator _animator;
    internal AnimatorPlayback(Animator animator) { _animator = animator; }

    private GameObject? GameObject => _animator.GameObject;
    private bool Enabled => _animator.Enabled;
    private bool IsActive => _animator.IsActive;
    private bool IsDestroyed => _animator.IsDestroyed;
    private bool HasAwoken => _animator.HasAwoken;

    /// <summary>
    /// Advances every layer one frame and writes the combined pose. Called by the scene's animation step.
    /// </summary>
    /// <param name="deltaTime">Seconds since the previous frame, in the unit <see cref="_animator.UpdateMode"/> asks for.</param>
    public void Advance(float deltaTime)
    {
        // Last frame's IK wrote the skeleton for its frame; the animation owns it again from the base up.
        _animator.IKService.RestoreIKFrame();

        AnimatorController? controller = _animator.Controller;

        if (controller is null || GameObject is null || !IsActive || !Enabled)
        {
            return;
        }

        if (controller.Layers.Count == 0)
        {
            return;
        }

        float step = deltaTime > 0f && float.IsFinite(deltaTime) ? deltaTime : 0f;

        EnsureMachines();

        // The base pose is whatever the hierarchy holds, so a layer that addresses a bone and a lower one that does
        // not compose rather than the second wiping out the first.
        _animator._pose.CaptureFrom(_animator.Transform);

        // Root motion measures against where the frame's root started and strips back to it after.
        _animator.Avatar? rootAvatar = _animator.ApplyRootMotion ? _animator.Avatar : null;
        string rootPath = string.Empty;
        SkeletonBone rootRow = null!;
        bool tracksRoot = rootAvatar is not null && rootAvatar.TryGetRootMotionBone(out rootPath, out rootRow);

        AnimationPose.BonePose rootBaseline = tracksRoot ? _animator._pose.Get(rootPath) : default;

        for (int index = 0; index < _animator._machines.Count && index < controller.Layers.Count; index++)
        {
            AnimatorLayer layer = controller.Layers[index];

            _animator._machines[index].Advance(layer, step, _animator.Speed, ParameterLookup, _animator._pose, _animator._scratch, _animator._sourceScratch, _animator.Avatar);
        }

        if (tracksRoot && rootAvatar is not null)
        {
            _animator.RootMotionService.AdvanceRootMotion(rootAvatar, rootPath, rootRow, rootBaseline, step);
        }

        _animator.ScriptHooksService.DispatchAnimatorIK(controller);

        _animator._pose.ApplyTo(_animator.Transform, warnOnMissing: false);
        _animator._pose.ApplyBlendShapesTo(_animator.Transform, warnOnMissing: false);

        // The IK pass runs on the written pose: goals chase their targets through the two-bone chains, planted
        // feet hold the world, and the twist fields distribute each limb's roll (docs/avatar.md §8).
        _animator.IKService.ApplyIKPass();

        // _animator.Events fire after the pose is written, so a handler reads the frame it was fired for.
        _animator.ScriptHooksService.FireEvents(controller);
    }

    /// <summary>Builds one machine per layer, and rebuilds them when the controller's layers change shape.</summary>
    internal void EnsureMachines()
    {
        int wanted = _animator.Controller?.Layers.Count ?? 0;

        while (_animator._machines.Count > wanted)
        {
            _animator._machines.RemoveAt(_animator._machines.Count - 1);
        }

        while (_animator._machines.Count < wanted)
        {
            int layerIndex = _animator._machines.Count;

            _animator._machines.Add(new LayerMachine(state => _animator.RaiseStateChanged(layerIndex, null, state)));
        }
    }

    internal LayerMachine? Machine(int layer) =>
        layer >= 0 && layer < _animator._machines.Count ? _animator._machines[layer] : null;

}
