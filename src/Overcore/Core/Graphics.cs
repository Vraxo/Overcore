using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Rendering.Pipeline;
using System.Numerics;

namespace Overcore.Core;

/// <summary>
/// Script-side immediate draws (§8 increment 6): instances submitted by game code each frame, drawn by
/// every camera through the render list's instanced path — the §4.2 buffer filled by hand, for the
/// grass-tufts-and-props cases that are not worth a scene object each.
/// </summary>
/// <remarks>
/// <para>
/// Calls accumulate until the next <c>RenderFrame</c> consumes them (the drivers clear the queue at
/// frame end), so call from <c>Update</c>-time code, once per frame — instances are not retained.
/// Every camera draws them (main and <see cref="Camera.TargetTexture"/> cameras alike); there is no
/// culling, exactly as with Unity's <c>DrawMeshInstanced</c>: the caller owns placement and count.
/// </para>
/// <para>
/// Only the mesh's first submesh is drawn, with the material supplied here — a mesh needing per-submesh
/// materials belongs on a <see cref="MeshRenderer"/>. The material draws through the instanced program: on
/// OpenGL a custom shader is honoured through its instanced variant, whose <c>vertex()</c> runs per
/// instance with <c>v.instanceOrigin</c> set from the instance matrix's translation (the Veldrid backend
/// ignores custom shaders everywhere, script instances included). Transparent
/// (<see cref="MaterialAlphaMode.Blend"/>) materials are refused with a one-time warning — script instances
/// submit on the opaque path only.
/// </para>
/// </remarks>
public static class Graphics
{
    private static readonly List<ScriptInstance> Pending = [];
    private static bool _warnedTransparent;

    /// <summary>The instances queued for the next frame. Read by the renderers; game code should only append via <see cref="DrawMeshInstanced"/>.</summary>
    public static IReadOnlyList<ScriptInstance> PendingInstances => Pending;

    /// <summary>Queues <paramref name="matrices"/> as instances of <paramref name="mesh"/> under <paramref name="material"/>, tinted white.</summary>
    /// <param name="mesh">The mesh whose first submesh is drawn per instance.</param>
    /// <param name="material">The opaque material every instance draws with.</param>
    /// <param name="matrices">World matrices, one per instance.</param>
    public static void DrawMeshInstanced(Mesh mesh, Material material, ReadOnlySpan<Matrix4x4> matrices)
        => DrawMeshInstanced(mesh, material, matrices, ReadOnlySpan<Vector4>.Empty);

    /// <summary>Queues instances with per-instance tint/state colours (the instanced stages' fifth lane).</summary>
    /// <param name="mesh">The mesh whose first submesh is drawn per instance.</param>
    /// <param name="material">The opaque material every instance draws with.</param>
    /// <param name="matrices">World matrices, one per instance.</param>
    /// <param name="tints">Per-instance tints; empty means white, otherwise one per matrix.</param>
    /// <exception cref="ArgumentException">A non-empty tint span whose length differs from the matrix span.</exception>
    public static void DrawMeshInstanced(Mesh mesh, Material material, ReadOnlySpan<Matrix4x4> matrices, ReadOnlySpan<Vector4> tints)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(material);
        if (!tints.IsEmpty && tints.Length != matrices.Length)
        {
            throw new ArgumentException(
                $"tints has {tints.Length} entries for {matrices.Length} matrices; pass one tint per matrix or none at all.",
                nameof(tints));
        }

        if (material.AlphaMode == MaterialAlphaMode.Blend)
        {
            if (!_warnedTransparent)
            {
                _warnedTransparent = true;
                Logger.Warning("[Graphics] DrawMeshInstanced with a transparent (Blend) material submits nothing: script instances draw on the opaque path only. Use a MeshRenderer for transparent geometry.");
            }

            return;
        }

        for (int i = 0; i < matrices.Length; i++)
        {
            Pending.Add(new ScriptInstance(mesh, material, matrices[i], tints.IsEmpty ? Vector4.One : tints[i]));
        }
    }

    /// <summary>Empties the queue. The renderers call this at frame end; game code should not need to.</summary>
    internal static void ClearPending() => Pending.Clear();
}
