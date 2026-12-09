using Overcore.Animation;
using System.Numerics;

namespace Overcore.Components;

public partial class Animator
{
    /// <summary>
    /// Advances every layer one frame and writes the combined pose. Called by the scene's animation step.
    /// </summary>
    /// <param name="deltaTime">Seconds since the previous frame, in the unit <see cref="UpdateMode"/> asks for.</param>
    public void Advance(float deltaTime)
    {
        // Last frame's IK wrote the skeleton for its frame; the animation owns it again from the base up.
        RestoreIKFrame();

        AnimatorController? controller = Controller;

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
        _pose.CaptureFrom(Transform);

        // Root motion measures against where the frame's root started and strips back to it after.
        Avatar? rootAvatar = ApplyRootMotion ? Avatar : null;
        string rootPath = string.Empty;
        SkeletonBone rootRow = null!;
        bool tracksRoot = rootAvatar is not null && rootAvatar.TryGetRootMotionBone(out rootPath, out rootRow);

        AnimationPose.BonePose rootBaseline = tracksRoot ? _pose.Get(rootPath) : default;

        for (int index = 0; index < _machines.Count && index < controller.Layers.Count; index++)
        {
            AnimatorLayer layer = controller.Layers[index];

            _machines[index].Advance(layer, step, Speed, ParameterLookup, _pose, _scratch, _sourceScratch, Avatar);
        }

        if (tracksRoot && rootAvatar is not null)
        {
            AdvanceRootMotion(rootAvatar, rootPath, rootRow, rootBaseline, step);
        }

        DispatchAnimatorIK(controller);

        _pose.ApplyTo(Transform, warnOnMissing: false);
        _pose.ApplyBlendShapesTo(Transform, warnOnMissing: false);

        // The IK pass runs on the written pose: goals chase their targets through the two-bone chains, planted
        // feet hold the world, and the twist fields distribute each limb's roll (docs/avatar.md §8).
        ApplyIKPass();

        // Events fire after the pose is written, so a handler reads the frame it was fired for.
        FireEvents(controller);
    }

    /// <summary>Builds one machine per layer, and rebuilds them when the controller's layers change shape.</summary>
    private void EnsureMachines()
    {
        int wanted = Controller?.Layers.Count ?? 0;

        while (_machines.Count > wanted)
        {
            _machines.RemoveAt(_machines.Count - 1);
        }

        while (_machines.Count < wanted)
        {
            int layerIndex = _machines.Count;

            _machines.Add(new LayerMachine(state => StateChanged?.Invoke(layerIndex, null, state)));
        }
    }

    private LayerMachine? Machine(int layer) =>
        layer >= 0 && layer < _machines.Count ? _machines[layer] : null;

}
