using Overcore.Components;
using System.Numerics;
using Veldrid;

namespace Overcore.Rendering;

/// <summary>Which way a billboarded quad faces.</summary>
public enum BillboardMode
{
    /// <summary>Faces the camera fully, holding world up as best it can (icons, particles).</summary>
    Spherical,

    /// <summary>Only yaws toward the camera, so the sprite's top stays at world height (trees, banners, characters).</summary>
    Cylindrical,
}

/// <summary>
/// Camera-facing quad geometry and orientation maths — the shared core of the
/// <see cref="SpriteRenderer"/> component. Quads are y-up in world space (the sprite's top
/// edge is its highest Y), pivot-anchored, facing +Z with the engine's reversed-winding
/// convention (geometric normals oppose the vertex normals, like the cube and
/// <see cref="Mesh.CreateQuad"/>).
/// </summary>
public static class BillboardSprite
{
    /// <summary>
    /// Builds the quad for a loaded sprite: sized by its pixels-per-unit, shifted so its
    /// pivot sits on the origin, UVs spanning the sprite's rect (flipped on request).
    /// </summary>
    public static Mesh BuildQuad(SpriteMetadata sprite, bool flipX = false, bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(sprite);

        float width = sprite.Rect.Width / sprite.PixelsPerUnit;
        float height = sprite.Rect.Height / sprite.PixelsPerUnit;
        float left = -sprite.Pivot.X / sprite.PixelsPerUnit;
        float top = sprite.Pivot.Y / sprite.PixelsPerUnit;
        return Build(left, top - height, width, height, sprite.UVMin, sprite.UVMax, flipX, flipY);
    }

    /// <summary>
    /// Builds a unit quad (1×1, centred on the origin) sampling the given UV rectangle —
    /// the plain-texture sprite, scaled by the object's transform.
    /// </summary>
    public static Mesh BuildQuad(Vector2 uvMin, Vector2 uvMax, bool flipX = false, bool flipY = false) =>
        Build(-0.5f, -0.5f, 1f, 1f, uvMin, uvMax, flipX, flipY);

    private static Mesh Build(float left, float bottom, float width, float height, Vector2 uvMin, Vector2 uvMax, bool flipX, bool flipY)
    {
        Vector2 bl = new(flipX ? uvMax.X : uvMin.X, flipY ? uvMax.Y : uvMin.Y);
        Vector2 tr = new(flipX ? uvMin.X : uvMax.X, flipY ? uvMin.Y : uvMax.Y);
        Vector3 normal = Vector3.UnitZ;

        // Bottom-left, bottom-right, top-right, top-left — matching CreateQuad's layout.
        Vertex[] vertices =
        [
            new(new Vector3(left, bottom, 0f), normal, RgbaFloat.White, bl),
            new(new Vector3(left + width, bottom, 0f), normal, RgbaFloat.White, new Vector2(tr.X, bl.Y)),
            new(new Vector3(left + width, bottom + height, 0f), normal, RgbaFloat.White, tr),
            new(new Vector3(left, bottom + height, 0f), normal, RgbaFloat.White, new Vector2(bl.X, tr.Y)),
        ];

        uint[] indices = { 0, 2, 1, 0, 3, 2 };
        return new Mesh(vertices, indices);
    }

    /// <summary>
    /// The world orientation that turns a sprite's +Z toward the camera at
    /// <paramref name="cameraPosition"/>: spherical holds <paramref name="cameraUp"/>,
    /// cylindrical holds world up and ignores pitch. Degenerate cases (camera on top of the
    /// sprite, looking straight down its up axis) fall back gracefully.
    /// </summary>
    public static Quaternion Facing(Vector3 objectPosition, Vector3 cameraPosition, Vector3 cameraUp, BillboardMode mode)
    {
        Vector3 toCamera = cameraPosition - objectPosition;
        if (toCamera.LengthSquared() < 1e-10f)
        {
            return Quaternion.Identity;
        }

        Vector3 forward = Vector3.Normalize(toCamera);
        if (mode == BillboardMode.Cylindrical)
        {
            // Yaw-only: project the gaze onto the ground plane first (a camera directly
            // overhead has no yaw to take, so keep the sprite unturned).
            forward.Y = 0f;
            if (forward.LengthSquared() < 1e-10f)
            {
                return Quaternion.Identity;
            }

            forward = Vector3.Normalize(forward);
        }

        Vector3 up = mode == BillboardMode.Cylindrical ? Vector3.UnitY : cameraUp;

        Vector3 right = Vector3.Cross(up, forward);
        if (right.LengthSquared() < 1e-10f)
        {
            right = Vector3.Cross(Vector3.UnitY, forward);
        }

        if (right.LengthSquared() < 1e-10f || float.IsNaN(right.X))
        {
            return Quaternion.Identity;
        }

        right = Vector3.Normalize(right);
        Vector3 trueUp = Vector3.Cross(forward, right);

        Matrix4x4 rotation = new(
            right.X, right.Y, right.Z, 0f,
            trueUp.X, trueUp.Y, trueUp.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.CreateFromRotationMatrix(rotation);
    }
}
