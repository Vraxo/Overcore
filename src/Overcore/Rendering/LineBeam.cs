using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;
using Veldrid;

namespace Overcore.Components;

/// <summary>
/// A camera-facing ribbon through a list of points — Lootopia's laser-beam/bullet-tracer
/// look. Points are in the beam object's local space; the ribbon rebuilds as the camera or
/// points move so it always presents its face (and therefore its width) to the eye. UV.x
/// runs along the beam in metres, so a repeating streak texture scrolls naturally. The
/// component owns the <see cref="MeshRenderer"/> on its object, like <see cref="SpriteRenderer"/>.
/// </summary>
public class LineBeam : Component
{
    /// <summary>The beam's path, in this object's local space. Fewer than two points draws nothing.</summary>
    public List<Vector3> Points { get; set; } = [];

    /// <summary>Full width of the ribbon in metres.</summary>
    [Range(0f, float.MaxValue, 0.005f)]
    public float Width { get; set; } = 0.1f;

    /// <summary>Per-vertex colour (and alpha) multiplied into the material.</summary>
    [ColorUsage]
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>Optional streak texture; empty draws a flat ribbon.</summary>
    public string TextureName { get; set; } = string.Empty;

    private MeshRenderer? _renderer;
    private Vector3 _lastCameraLocal;
    private bool _hasCamera;
    private float _lastWidth = float.NaN;
    private Vector4 _lastColor = new(float.NaN);
    private string _lastTexture = string.Empty;
    private int _lastPointCount = -1;
    private Vector3 _pointFingerprint;

    /// <summary>One frame of beam work, driven by the scene's billboard step.</summary>
    internal void Step(Camera? camera)
    {
        EnsureRenderer();
        if (_renderer is null || GameObject is null || camera?.GameObject is null)
        {
            return;
        }

        if (!Enabled || Points.Count < 2)
        {
            _renderer.Enabled = false;
            return;
        }

        _renderer.Enabled = true;

        Transform camTransform = camera.GameObject.Transform;
        Vector3 cameraWorld = camTransform.WorldPosition;
        Matrix4x4 model = Transform.GetModelMatrix();
        Vector3 cameraLocal = Matrix4x4.Invert(model, out Matrix4x4 inverse)
            ? Vector3.Transform(cameraWorld, inverse)
            : cameraWorld;

        Vector3 fingerprint = Vector3.Zero;
        foreach (Vector3 point in Points)
        {
            fingerprint += point;
        }

        bool dirty = !Equals(cameraLocal, _lastCameraLocal) || !_hasCamera
            || Width != _lastWidth || Color != _lastColor || TextureName != _lastTexture
            || Points.Count != _lastPointCount || fingerprint != _pointFingerprint;

        if (!dirty)
        {
            return;
        }

        string previousTexture = _lastTexture;
        _lastCameraLocal = cameraLocal;
        _hasCamera = true;
        _lastWidth = Width;
        _lastColor = Color;
        _lastTexture = TextureName;
        _lastPointCount = Points.Count;
        _pointFingerprint = fingerprint;

        _renderer.Mesh = BuildRibbon(Points, Width, cameraLocal, Color);

        if (TextureName != previousTexture || _renderer.Material is null || _renderer.Material.TextureName != TextureName)
        {
            _renderer.Material = new Material(null, TextureName)
            {
                AlphaMode = string.IsNullOrEmpty(TextureName) ? MaterialAlphaMode.Opaque : MaterialAlphaMode.Blend,
                DoubleSided = true,
                RoughnessFactor = 1f,
            };
        }
    }

    /// <summary>
    /// Builds the camera-facing ribbon mesh: two vertices per point, offset perpendicular
    /// to the path toward/away from <paramref name="cameraLocalPosition"/>. Normals face the
    /// camera; each segment's winding is chosen so its geometric normal opposes the
    /// vertex normals, the engine convention, even where the side sense carried over a bend.
    /// UV.x is distance along the beam in metres.
    /// </summary>
    public static Mesh BuildRibbon(IReadOnlyList<Vector3> points, float width, Vector3 cameraLocalPosition, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2)
        {
            return new Mesh([], []);
        }

        float half = width * 0.5f;
        var vertexColor = new RgbaFloat(color.X, color.Y, color.Z, color.W);
        Vertex[] vertices = new Vertex[points.Count * 2];
        uint[] indices = new uint[(points.Count - 1) * 6];

        float along = 0f;
        Vector3 previousSide = Vector3.Zero;
        for (int i = 0; i < points.Count; i++)
        {
            Vector3 point = points[i];
            Vector3 before = points[Math.Max(i - 1, 0)];
            Vector3 after = points[Math.Min(i + 1, points.Count - 1)];
            Vector3 direction = after - before;
            if (direction.LengthSquared() < 1e-12f)
            {
                direction = Vector3.UnitX;
            }
            direction = Vector3.Normalize(direction);

            if (i > 0)
            {
                along += Vector3.Distance(points[i - 1], point);
            }

            Vector3 toCamera = cameraLocalPosition - point;
            Vector3 side = Vector3.Cross(direction, toCamera);
            if (side.LengthSquared() < 1e-12f)
            {
                side = Vector3.Cross(direction, Vector3.UnitY);
            }
            if (side.LengthSquared() < 1e-12f)
            {
                side = Vector3.Cross(direction, Vector3.UnitX);
            }
            side = Vector3.Normalize(side) * half;

            // A bending path can swing the camera-side through zero and out the other
            // side; keep the ribbon untwisted by carrying the previous side's sense.
            if (i > 0 && Vector3.Dot(side, previousSide) < 0f)
            {
                side = -side;
            }

            previousSide = side;

            Vector3 normal = Vector3.Cross(side, direction);
            if (normal.LengthSquared() < 1e-12f)
            {
                normal = Vector3.UnitZ;
            }
            normal = Vector3.Normalize(normal);
            if (Vector3.Dot(normal, toCamera) < 0f)
            {
                normal = -normal;
            }

            vertices[i * 2] = new Vertex(point - side, normal, vertexColor, new Vector2(along, 0f));
            vertices[i * 2 + 1] = new Vertex(point + side, normal, vertexColor, new Vector2(along, 1f));
        }

        // Winding follows the geometry, not a fixed pattern: a segment whose side sense
        // was carried over a bend presents its quad flipped, so each segment picks the
        // triangle order whose geometric normal opposes its (camera-facing) vertex normals.
        for (int i = 0; i < points.Count - 1; i++)
        {
            uint a = (uint)(i * 2);
            uint b = a + 1;
            uint c = a + 2;
            uint d = a + 3;

            Vector3 edge1 = vertices[b].Position - vertices[a].Position;
            Vector3 edge2 = vertices[c].Position - vertices[a].Position;
            Vector3 geometric = Vector3.Cross(edge1, edge2);
            Vector3 facing = vertices[a].Normal + vertices[c].Normal;
            bool reversed = Vector3.Dot(geometric, facing) > 0f;

            int at = i * 6;
            if (reversed)
            {
                indices[at] = a; indices[at + 1] = c; indices[at + 2] = b;
                indices[at + 3] = b; indices[at + 4] = c; indices[at + 5] = d;
            }
            else
            {
                indices[at] = a; indices[at + 1] = b; indices[at + 2] = c;
                indices[at + 3] = b; indices[at + 4] = d; indices[at + 5] = c;
            }
        }

        return new Mesh(vertices, indices);
    }

    private void EnsureRenderer()
    {
        if (_renderer is not null || GameObject is null)
        {
            return;
        }

        _renderer = GameObject.GetComponent<MeshRenderer>()
            ?? GameObject.AddComponent(new MeshRenderer { Mesh = Mesh.CreateQuad(), MeshName = string.Empty });
        _renderer.CastShadows = ShadowCastingMode.Off;
    }
}
