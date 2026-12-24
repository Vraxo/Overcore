using Overcore.Attributes;
using Overcore.Core;
using Overcore.Rendering.Lighting;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// The probes a scene is lit by: Unity's <c>LightProbeGroup</c>. Positions are authored here in local space;
/// the radiance fields come from the bake, which writes them to a <c>.lightprobes</c> asset this component
/// names.
/// </summary>
/// <remarks>
/// <para>
/// Probes light what lightmaps cannot: objects that move. A baked wall carries its own irradiance in its
/// texture, but a character walking past it has no texture and, before this component, received only the flat
/// ambient term — the same colour in a shadowed doorway as in the open. A probe cloud samples the same
/// visibility the wall's bake used and gives the character a field that changes as it walks: darker under the
/// roof, warm where the ground is bouncing sun, tinted by whatever is nearby.
/// </para>
/// <para>
/// Authored positions are local to the object, so a group authored at the origin can be moved with the level
/// it sits on. The <b>bake</b> is not: like a lightmap, a probe field is world-space light, so moving the
/// object after a bake leaves the probes where they were. Bake after the level is where it belongs — the same
/// rule <c>docs/lightmapping.md</c> states for static renderers.
/// </para>
/// <para>
/// A scene may have several groups. A point is answered by whichever group's cloud contains it, groups tried
/// in descending <see cref="Priority"/> and then in scene order; a point inside no cloud keeps the flat
/// ambient term, which is the honest answer for "this corner was never probed".
/// </para>
/// </remarks>
public sealed class LightProbeGroup : Component
{
    private LightProbeVolume? _volume;
    private string _loadedPath = string.Empty;

    /// <summary>
    /// Probe positions in the object's local space. A grid of probes every few metres is the usual layout; the
    /// bake is what turns them into light.
    /// </summary>
    public List<Vector3> Probes { get; set; } = [];

    /// <summary>
    /// The baked cloud this group reads, project-relative — <c>Assets/LightProbes/&lt;id&gt;.lightprobes</c> after
    /// a bake. Empty until the scene has been baked.
    /// </summary>
    public string BakedProbes { get; set; } = string.Empty;

    /// <summary>Higher wins when two groups' clouds overlap. Ties keep scene order.</summary>
    [Range(-1000f, 1000f, 1f)]
    public int Priority { get; set; }

    /// <summary>How many authored probes this group has.</summary>
    public int ProbeCount => Probes.Count;

    /// <summary>The loaded cloud, or null before it is loaded or after an unbaked edit.</summary>
    public LightProbeVolume? Volume => _volume;

    /// <summary>Attaches a cloud that was just baked, without a round trip through the asset file.</summary>
    public void SetBakedVolume(LightProbeVolume? volume) => _volume = volume;

    /// <summary>
    /// Loads <see cref="BakedProbes"/> when it is not loaded yet, resolving it against
    /// <paramref name="projectRoot"/>. A missing or malformed asset leaves the group without a cloud rather
    /// than throwing: a project that moved on without its bake should still open.
    /// </summary>
    public LightProbeVolume? EnsureVolume(string projectRoot)
    {
        if (_volume is not null && string.Equals(_loadedPath, BakedProbes, StringComparison.Ordinal))
        {
            return _volume;
        }

        _loadedPath = BakedProbes;
        _volume = null;
        if (string.IsNullOrWhiteSpace(BakedProbes) || string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        string path = Path.Combine(projectRoot, BakedProbes.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (File.Exists(path))
            {
                _volume = LightProbeAsset.LoadVolume(path);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _volume = null;
        }

        return _volume;
    }

    /// <summary>
    /// Replaces <see cref="Probes"/> with a lattice centred on the object's origin — the layout a level
    /// designer's "add probes over this room" button produces: <paramref name="countX"/> ×
    /// <paramref name="countY"/> × <paramref name="countZ"/> probes, <paramref name="spacing"/> apart, with the
    /// whole block centred so the object's position is its middle.
    /// </summary>
    public void GenerateGrid(int countX, int countY, int countZ, Vector3 spacing)
    {
        int x = Math.Max(countX, 0);
        int y = Math.Max(countY, 0);
        int z = Math.Max(countZ, 0);
        Probes.Clear();
        if (x == 0 || y == 0 || z == 0)
        {
            return;
        }

        Vector3 half = new Vector3(x - 1, y - 1, z - 1) * 0.5f;
        for (int ix = 0; ix < x; ix++)
        for (int iy = 0; iy < y; iy++)
        for (int iz = 0; iz < z; iz++)
        {
            Vector3 cell = new Vector3(ix, iy, iz) - half;
            Probes.Add(new Vector3(cell.X * spacing.X, cell.Y * spacing.Y, cell.Z * spacing.Z));
        }
    }

    /// <summary>Clears the authored probes.</summary>
    public void Clear() => Probes.Clear();

    /// <summary>The cloud this group contributes to the scene, in world space: <see cref="Volume"/>, if it loaded.</summary>
    public LightProbeVolume? WorldVolume => _volume;
}
