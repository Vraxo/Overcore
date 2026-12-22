using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>What a shadow pass does with one object, decided without a GPU so a test can pin it.</summary>
public enum CasterRole
{
    /// <summary>Drawn into the depth map only: <see cref="ShadowCastingMode.ShadowsOnly"/>.</summary>
    Caster,

    /// <summary>Drawn into the depth map and in the colour pass.</summary>
    CasterAndVisible,

    /// <summary>In the colour pass only, so it receives a shadow without casting one.</summary>
    NotACaster
}

/// <summary>
/// Which objects a shadow pass draws, and which side of the culling it takes them from.
/// </summary>
/// <remarks>
/// <para>
/// Kept out of the draw loop and out of the renderer because it is a decision, not a draw call: every rule below is the
/// kind that looks obviously right in a loop and is wrong in one of six ways. A test can pin all six; a green frame
/// cannot pin any of them.
/// </para>
/// <para>
/// The exclusion that is easiest to lose in a fourth copy of the draw loop is the <see cref="Skybox"/>: the sky is a
/// source of light, not an occluder, and a depth map that contains it is a depth map with nothing in the world outside
/// the sky's silhouette.
/// </para>
/// </remarks>
public static class ShadowCasters
{
    /// <summary>
    /// What the shadow pass does with <paramref name="gameObject"/>: nothing, draw it in depth only, or draw it in both
    /// passes. A renderer with no mesh, a disabled renderer, an inactive object and a skybox are all
    /// <see cref="CasterRole.NotACaster"/>.
    /// </summary>
    public static CasterRole RoleOf(GameObject gameObject)
    {
        if (gameObject is null || !gameObject.ActiveInHierarchy)
        {
            return CasterRole.NotACaster;
        }

        MeshRenderer? renderer = gameObject.GetComponent<MeshRenderer>();

        if (renderer is null || renderer.Mesh is null || !renderer.Enabled)
        {
            return CasterRole.NotACaster;
        }

        // Blended surfaces are sorted and depth-tested in the color pass, but do not write a single opaque shadow
        // silhouette. Mask/opaque submesh slots still cast independently in the depth renderer.
        bool onlyBlended = renderer.Mesh.Submeshes.Count > 0
            ? renderer.Mesh.Submeshes.All(submesh => renderer.GetMaterial(submesh.MaterialIndex)?.AlphaMode == MaterialAlphaMode.Blend)
            : renderer.Material?.AlphaMode == MaterialAlphaMode.Blend;
        if (onlyBlended)
        {
            return CasterRole.NotACaster;
        }

        // The sky is lit by the scene, not by the scene's shadows, and it occludes nothing.
        if (gameObject.GetComponent<Skybox>() is not null)
        {
            return CasterRole.NotACaster;
        }

        return renderer.CastShadows switch
        {
            ShadowCastingMode.Off => CasterRole.NotACaster,
            ShadowCastingMode.ShadowsOnly => CasterRole.Caster,
            _ => CasterRole.CasterAndVisible
        };
    }

    /// <summary>Whether the depth pass draws this object: everything but <see cref="CasterRole.NotACaster"/>.</summary>
    public static bool IsCaster(GameObject gameObject) => RoleOf(gameObject) != CasterRole.NotACaster;

    /// <summary>
    /// Whether the casting light reaches this object's layer. Unity's rule: a light's <c>cullingMask</c> filters both
    /// what it lights and what it shadows, so a caster on a layer the casting light does not list is absent from that
    /// light's depth map while another light still lights it. A directional light set to see only the world casts no
    /// shadow of the player, because the mask decides what the light sees — and it does not see the player.
    /// </summary>
    /// <param name="gameObject">The caster.</param>
    /// <param name="light">The light whose depth map is being drawn, or null when the mask is asked for nothing.</param>
    public static bool IsVisibleToLight(GameObject gameObject, Light? light) =>
        light is null || light.LightsLayer(gameObject.Layer);

    /// <summary>
    /// Whether the colour pass draws this object. Everything except a <see cref="ShadowCastingMode.ShadowsOnly"/>
    /// caster, which is the whole point of that mode.
    /// </summary>
    public static bool IsVisible(GameObject gameObject) =>
        gameObject?.GetComponent<MeshRenderer>()?.CastShadows != ShadowCastingMode.ShadowsOnly;

    /// <summary>
    /// Whether the depth pass may cull front faces for this object. Only <see cref="ShadowCastingMode.TwoSided"/> turns
    /// culling off, because a foliage card or a two-sided wall has no front face to cull to.
    /// </summary>
    public static bool CullsFrontFaces(GameObject gameObject)
    {
        return gameObject?.GetComponent<MeshRenderer>()?.CastShadows != ShadowCastingMode.TwoSided;
    }

    /// <summary>
    /// Conservatively rejects a caster that cannot shadow the camera slice for one cascade: in the light's space, its
    /// bounding sphere misses the slice sideways, or lies wholly beyond it. Standing outside the slice, towards the
    /// light, is how most casters shadow it, so that is never a reason to reject.
    /// </summary>
    public static bool IsVisibleToCascade(GameObject gameObject, int layer, ShadowFrame frame) =>
        IsVisibleToCascade(gameObject, layer, frame, culler: null);

    /// <summary>
    /// The same test, with the frame's view culler applied first: an object the camera's mask or layer distance drops
    /// is also gone from every shadow map. That is the rule that keeps a hidden layer's shadow off the floor, which is
    /// the bug every engine has shipped once — the colour pass honours the mask and the depth pass never learns about
    /// it.
    /// </summary>
    /// <param name="gameObject">The caster.</param>
    /// <param name="layer">The cascade layer, or null for a local light's face where no slice culling applies.</param>
    /// <param name="frame">The frame the pass draws.</param>
    /// <param name="culler">The camera's culler, or null when the frame was built without one.</param>
    public static bool IsVisibleToCascade(GameObject gameObject, int? layer, ShadowFrame frame, ViewCuller? culler)
    {
        if (culler is not null && !culler.IsOnVisibleLayer(gameObject))
            return false;

        if (layer is not { } cascade)
            return true;

        return IsVisibleToCascadeSlice(gameObject, cascade, frame);
    }

    private static bool IsVisibleToCascadeSlice(GameObject gameObject, int layer, ShadowFrame frame)
    {
        IReadOnlyList<Vector3> corners = frame.SliceCorners;
        if (layer < 0 || corners.Count < (layer + 1) * 8)
            return true;

        // In the light's view a shadow falls straight down -z.
        Matrix4x4 lightView = frame.Cascades[layer].LightView;
        int start = layer * 8;
        Vector3 sliceMin = Vector3.Transform(corners[start], lightView);
        Vector3 sliceMax = sliceMin;
        for (int corner = start + 1; corner < start + 8; corner++)
            Include(corners[corner]);

        // The receiver blends the end of the previous cascade into this one, so that stretch needs its casters too.
        // A slice's corners are its four near ones and then its four far ones.
        if (layer > 0)
        {
            for (int corner = start - 8; corner < start - 4; corner++)
                Include(Vector3.Lerp(corners[corner + 4], corners[corner], Shadows.BlendBand));
        }

        BoundingBox bounds = gameObject.GetWorldSpaceAABB();
        Vector3 center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, lightView);
        float radius = (bounds.Max - bounds.Min).Length() * 0.5f;

        return center.X + radius >= sliceMin.X && center.X - radius <= sliceMax.X
            && center.Y + radius >= sliceMin.Y && center.Y - radius <= sliceMax.Y
            && center.Z + radius >= sliceMin.Z;

        void Include(Vector3 worldPoint)
        {
            Vector3 point = Vector3.Transform(worldPoint, lightView);
            sliceMin = Vector3.Min(sliceMin, point);
            sliceMax = Vector3.Max(sliceMax, point);
        }
    }

    /// <summary>The objects the depth pass draws, in scene order.</summary>
    public static IEnumerable<GameObject> Collect(IEnumerable<GameObject>? gameObjects)
    {
        if (gameObjects is null)
        {
            yield break;
        }

        foreach (GameObject gameObject in gameObjects)
        {
            if (IsCaster(gameObject))
            {
                yield return gameObject;
            }
        }
    }
}
