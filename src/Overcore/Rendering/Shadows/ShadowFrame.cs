using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>
/// Directional cascades and local point/spot shadow views gathered once and handed to the renderer.
/// </summary>
/// <remarks>
/// <para>
/// A parameter object rather than three nullable arguments on
/// <see cref="Overcore.Rendering.IRenderer.RenderFrame"/>, because those three travel together and a signature that grew
/// by three more parameters is the signature nobody updates consistently in both backends.
/// </para>
/// <para>
/// <see cref="None"/> is a fully-formed "no shadows this frame": both backends can skip their depth pass and receiver
/// work without branching on several nullable values or accidentally using a stale shadow map.
/// </para>
/// </remarks>
public sealed class ShadowFrame
{
    private Vector3[] _corners = [];
    private CascadeFit[] _fits = [];
    private CascadeRange[] _ranges = [];

    /// <summary>Whether anything should be drawn into a depth map this frame.</summary>
    public bool Enabled { get; private set; }

    /// <summary>What per-scene settings were in force, for the numbers a receiver needs.</summary>
    public Shadows Settings { get; private set; } = new();

    /// <summary>The light casting, or null when nothing does.</summary>
    public Light? Light { get; private set; }

    /// <summary>The direction the light travels, which is the negated direction to it.</summary>
    public Vector3 LightDirection { get; private set; } = -Vector3.UnitY;

    /// <summary>The shadow map's side, in texels.</summary>
    public int Resolution { get; private set; } = Shadows.DefaultResolution;

    /// <summary>One per cascade: the eye, the matrices, the extent and the texel size.</summary>
    public IReadOnlyList<CascadeFit> Cascades => _fits;

    /// <summary>One per cascade: the depth range it covers, in world units of camera view depth.</summary>
    public IReadOnlyList<CascadeRange> Ranges => _ranges;

    /// <summary>Point and spot shadow views, each with its tiles in the local shadow atlas.</summary>
    public IReadOnlyList<LocalShadowLight> LocalLights { get; private set; } = [];

    /// <summary>Side length of the local-light shadow atlas; independent from the directional cascade target.</summary>
    public int LocalAtlasSide { get; private set; } = LocalShadowAtlas.Side;

    /// <summary>The camera's eight slice corners for each cascade, world space, laid out one cascade at a time.</summary>
    /// <remarks>
    /// Computed once per frame and handed to the depth pass so it can skip a caster that no cascade can see. Culling is
    /// not in <c>docs/shadows.md</c> §8's "what this is not" list for no reason: a shadow pass that draws every caster
    /// into every cascade costs five draws a frame where two would do.
    /// </remarks>
    public IReadOnlyList<Vector3> SliceCorners => _corners;

    /// <summary>
    /// The camera's culling policy this frame, or null when the frame was built without one. The depth pass applies it
    /// before any slice test — a caster the camera's mask or layer distance drops casts no shadow either, so a hidden
    /// layer's shadow cannot be left on the floor.
    /// </summary>
    public ViewCuller? Culler { get; private set; }

    /// <summary>No shadows: the value a backend without a depth pass draws with.</summary>
    public static ShadowFrame None { get; } = new();

    /// <summary>
    /// Gathers directional cascades and local point/spot views. Returns <see cref="None"/> when there is no camera or
    /// no enabled light configured to cast shadows.
    /// </summary>
    /// <param name="gameObjects">The scene's objects, which is where the settings and the light are found.</param>
    /// <param name="camera">The camera being drawn through.</param>
    /// <param name="aspect">Viewport width over height.</param>
    /// <param name="resolution">
    /// The shadow map's side. Zero or fewer means "ask the light", which is its <see cref="Light.ShadowResolution"/>
    /// spelled in texels; an explicit number overrides it.
    /// </param>
    /// <param name="lights">
    /// Optional ordered light list used by the color pass. Supplying it keeps local-shadow array indices aligned with
    /// the point and spot lights actually uploaded to that pass.
    /// </param>
    /// <param name="viewCuller">
    /// The camera's culling policy, so the depth pass drops the casters the colour pass does. Null — the shape every
    /// existing caller and test uses — leaves the depth pass exactly as it was.
    /// </param>
    public static ShadowFrame Build(
        IEnumerable<GameObject>? gameObjects,
        Camera? camera,
        float aspect,
        int resolution = 0,
        IEnumerable<Light>? lights = null,
        ViewCuller? viewCuller = null)
    {
        if (gameObjects is null || camera is null || camera.GameObject is null)
        {
            return None;
        }

        // Walked twice — once for the settings, once for the light — and a scene's collection is live enough for a
        // script to have added to it this frame, so it is read once into a list.
        List<GameObject> objects = [.. gameObjects];

        Shadows settings = Shadows.Resolve(objects);
        Light[] orderedLights = (lights ?? objects.SelectMany(gameObject => gameObject.GetComponents<Light>())).ToArray();
        Light? directional = FirstCastingLight(orderedLights);
        List<LocalShadowLight> localLights = BuildLocalLights(orderedLights);
        if (directional is null && localLights.Count == 0)
            return None;

        int side = directional is null
            ? Shadows.DefaultResolution
            : resolution > 0 ? resolution : Shadows.TexelsOf(directional.ShadowResolution);
        CascadeRange[] ranges = directional is null ? [] : settings.Ranges(camera.NearClipPlane);
        CascadeFit[] fits = new CascadeFit[ranges.Length];
        Vector3[] corners = new Vector3[ranges.Length * 8];
        Vector3 directionToLight = directional is null
            ? Vector3.UnitY
            : LightSpaceFit.DirectionToLight(directional.Transform.WorldRotation);

        if (directional is not null)
        {
            Matrix4x4 cameraWorld = camera.GameObject.Transform.GetModelMatrix();
            for (int i = 0; i < ranges.Length; i++)
            {
                SliceGeometry geometry = new(aspect, camera.FieldOfViewRadians, ranges[i].Near, ranges[i].Far);
                fits[i] = LightSpaceFit.Fit(geometry, cameraWorld, directionToLight, side);
                Vector3[] sliceCorners = geometry.Corners();
                for (int corner = 0; corner < sliceCorners.Length; corner++)
                    corners[i * 8 + corner] = Vector3.Transform(sliceCorners[corner], cameraWorld);
            }
        }

        return new ShadowFrame
        {
            Enabled = true,
            Settings = settings,
            Light = directional,
            LightDirection = directional is null ? -Vector3.UnitY : -directionToLight,
            Resolution = side,
            LocalAtlasSide = LocalShadowAtlas.Side,
            LocalLights = localLights,
            _fits = fits,
            _ranges = ranges,
            _corners = corners,
            Culler = viewCuller
        };
    }

    private static List<LocalShadowLight> BuildLocalLights(IEnumerable<Light> lights)
    {
        // Candidates first, in document order: who is in the room is this loop's only decision (the caps
        // are counts — lights and faces, the receivers' array sizes), and how big each one's shadow may be
        // is the atlas's (see LocalShadowAtlas). Keeping the two apart is what lets a late light cast at
        // a negotiated size instead of not casting at all.
        List<(Light Light, LightType Type, int LightIndex, int FaceCount)> candidates = [];
        Dictionary<LightType, int> typeIndices = new()
        {
            [LightType.Point] = 0,
            [LightType.Spot] = 0
        };
        int candidateFaces = 0;
        foreach (Light light in lights)
        {
            if (!light.Enabled || light.GameObject is not { ActiveInHierarchy: true })
                continue;
            LightType type = light.Type;
            if (type != LightType.Point && type != LightType.Spot)
                continue;

            // The index within the type is the identity the tiled table and the receivers match on, and it
            // counts every enabled light of the type — casting or not — so a shadowless neighbour cannot
            // shift a caster's slot between the gather and the table.
            int lightIndex = typeIndices[type]++;
            if (light.Shadows == ShadowType.None)
                continue;

            int faceCount = type == LightType.Point ? 6 : 1;
            if (candidates.Count >= LocalShadowAtlas.MaxLights
                || candidateFaces + faceCount > LocalShadowAtlas.MaxFaces)
            {
                continue;
            }

            candidates.Add((light, type, lightIndex, faceCount));
            candidateFaces += faceCount;
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        LocalShadowAtlas.Placement[] placements = new LocalShadowAtlas().Resolve(
            [.. candidates.Select(candidate => new LocalShadowAtlas.Request(
                candidate.FaceCount, Shadows.TexelsOf(candidate.Light.ShadowResolution)))]);

        List<LocalShadowLight> result = [];
        int nextSlot = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            (Light light, LightType type, int lightIndex, int faceCount) = candidates[i];
            LocalShadowAtlas.Placement placement = placements[i];
            Matrix4x4[] matrices = CreateLocalViewProjections(light, type, faceCount);
            result.Add(new LocalShadowLight(light, type, lightIndex, nextSlot, faceCount, matrices,
                placement.Tiles, placement.TileTexels,
                light.Transform.WorldPosition, NormalizeDirection(light.Transform.Forward),
                Math.Max(light.Range, 0.02f), Math.Clamp(light.ShadowStrength, 0f, 1f),
                Math.Max(light.ShadowBias, 0f), Math.Max(light.ShadowNormalBias, 0f), light.Shadows));
            nextSlot += faceCount;
        }
        return result;
    }

    private static Matrix4x4[] CreateLocalViewProjections(Light light, LightType type, int faceCount)
    {
        Vector3 position = light.Transform.WorldPosition;
        float near = Math.Clamp(light.ShadowNearPlane, 0.01f, Math.Max(0.01f, light.Range - 0.01f));
        float far = Math.Max(light.Range, near + 0.01f);
        Matrix4x4[] result = new Matrix4x4[faceCount];
        if (type == LightType.Spot)
        {
            Vector3 forward = NormalizeDirection(light.Transform.Forward);
            Vector3 up = MathF.Abs(Vector3.Dot(forward, Vector3.UnitY)) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            float fov = Math.Clamp(light.OuterConeAngle * 2f, 1f, 178f) * MathF.PI / 180f;
            result[0] = Matrix4x4.CreateLookAt(position, position + forward, up) *
                Matrix4x4.CreatePerspectiveFieldOfView(fov, 1f, near, far);
            return result;
        }

        Vector3[] directions = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        Vector3[] upVectors = [Vector3.UnitY, Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitY, Vector3.UnitY];
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1f, near, far);
        for (int face = 0; face < 6; face++)
            result[face] = Matrix4x4.CreateLookAt(position, position + directions[face], upVectors[face]) * projection;
        return result;
    }

    private static Vector3 NormalizeDirection(Vector3 direction) =>
        direction.LengthSquared() > 1e-10f && float.IsFinite(direction.LengthSquared())
            ? Vector3.Normalize(direction)
            : -Vector3.UnitZ;

    /// <summary>
    /// The light the frame shades from, if it casts. The first enabled directional light on an active object — the same
    /// one <c>OpenGLSceneRenderer</c> picks with <c>FirstOrDefault</c>, so a scene with two directional lights still
    /// shades and shadows from the first and the second's setting is inert rather than half-honoured.
    /// </summary>
    private static Light? FirstCastingLight(IEnumerable<Light> lights)
    {
        foreach (Light light in lights)
        {
            if (!light.Enabled || light.GameObject is not { ActiveInHierarchy: true } || light.Type != LightType.Directional)
                continue;
            return light.Shadows == ShadowType.None ? null : light;
        }
        return null;
    }
}
