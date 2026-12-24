using System.Numerics;
using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// A renderer's view of the scene's probe clouds: the coverage is snapshotted once per frame, and an object's
/// field is looked up once and remembered for the rest of that frame, so a pass asks per object instead of per
/// submesh.
/// </summary>
/// <remarks>
/// <para>
/// The reason this is per frame rather than per draw is the bake: a cloud is static light, but the list of
/// groups and whether each has a loaded volume are scene state that changes when a scene loads, a group is
/// added, or a bake completes. Snapshotting once per frame costs a walk over the scene's groups — a handful —
/// and makes the draw path a dictionary lookup plus a linear scan over the cells of whichever cloud contains
/// the point.
/// </para>
/// <para>
/// The memo is keyed by object, not by position: a long object sampled at its centre that moves will be re-asked
/// next frame anyway, and two objects at the same position are rare enough that the extra slot is not worth the
/// bookkeeping. It is cleared every frame, so a baked scene starts answering correctly the frame after the bake
/// without anything having to say so.
/// </para>
/// </remarks>
public sealed class SceneProbeSampler
{
    private readonly Dictionary<GameObject, SphericalHarmonicsL2?> _memo = [];

    private LightProbeVolume[] _volumes = [];

    /// <summary>Whether any cloud is loaded: the switch a renderer reads before it binds probe uniforms.</summary>
    public bool HasCoverage => _volumes.Length > 0;

    /// <summary>How many clouds this frame is drawing from.</summary>
    public int VolumeCount => _volumes.Length;

    /// <summary>
    /// Snapshots <paramref name="scene"/>'s loaded clouds and clears the per-object memo. Call once per frame,
    /// before the colour pass.
    /// </summary>
    public void BeginFrame(Scene? scene)
    {
        _memo.Clear();

        if (scene is null)
        {
            _volumes = [];
            return;
        }

        List<LightProbeVolume> volumes = [];
        foreach (LightProbeGroup group in LightProbes.Groups(scene))
        {
            if (group.Volume is { ProbeCount: > 0 } volume)
            {
                volumes.Add(volume);
            }
        }

        _volumes = [.. volumes];
    }

    /// <summary>
    /// The field at <paramref name="worldPosition"/>, or null when no cloud covers it — in which case the draw
    /// keeps the flat ambient term. Passing the <paramref name="owner"/> enables the per-frame memo; a draw that
    /// has no single owner (an instanced run, a script instance batch) samples once and passes null.
    /// </summary>
    /// <remarks>
    /// A second call for the same <paramref name="owner"/> in the same frame returns the first answer, whatever
    /// position it asks about: the position is read on the first call only. That is the memo's whole contract —
    /// one object is resolved once however many submeshes and passes it is drawn in — and the reason a caller
    /// that wants a position answered rather than an object passes null.
    /// </remarks>
    public SphericalHarmonicsL2? Sample(GameObject? owner, Vector3 worldPosition)
    {
        if (_volumes.Length == 0)
        {
            return null;
        }

        if (owner is not null && _memo.TryGetValue(owner, out SphericalHarmonicsL2? remembered))
        {
            return remembered;
        }

        SphericalHarmonicsL2? field = null;
        foreach (LightProbeVolume volume in _volumes)
        {
            // The first cloud whose bounds hold the point answers it, matching LightProbes.TrySample: bounds are a
            // box, and the volume clamps to its nearest cell outside the hull.
            if (volume.BoundsContain(worldPosition))
            {
                field = volume.Sample(worldPosition);
                break;
            }
        }

        if (owner is not null)
        {
            _memo[owner] = field;
        }

        return field;
    }
}
