using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>
/// Packs one frame's local shadow faces into the single atlas texture both backends render into and sample.
/// </summary>
/// <remarks>
/// <para>
/// This replaces the texture-array budget (four lights, six layers per point light, one shared resolution)
/// with a texel budget: one square depth texture, <see cref="Side"/> texels on a side, into which every
/// admitted light's faces are shelved at a per-light tile size. Admission is in two phases so that one
/// light's resolution cannot starve another light out of casting at all: first every candidate is packed
/// at <see cref="MinTile"/>, which always fits within the <see cref="MaxLights"/>/<see cref="MaxFaces"/>
/// caps, and then each light in order tries to grow toward its <see cref="Light.ShadowResolution"/>
/// (clamped to <see cref="MaxTile"/>), keeping the largest size whose repack still fits everybody.
/// Early lights therefore get their resolution and late lights get coverage — the same first-come spirit
/// as the directional light's first-casting rule, without a cliff where the fifth light casts nothing.
/// </para>
/// <para>
/// Packing is a shelf packer over square tiles: shelves run left to right and stack upward, a tile joins
/// the first shelf at least as tall as itself with room for it, and opens a new shelf otherwise. Tiles
/// returned are texel rects (x, y, w, h) with the origin at the atlas's bottom-left — OpenGL's viewport
/// origin — and backends that rasterize from the top-left convert at their own boundary. There is no
/// gutter: both backends sample the atlas NEAREST and the receivers clamp their PCF taps into the tile
/// rect, so a tap can never read a neighbouring tile.
/// </para>
/// <para>
/// One packer serves one frame build; it is deliberately not thread-safe, like the rest of the frame
/// gather. The layout it produces is deterministic for a given candidate order, which is what makes the
/// packing testable without a graphics context.
/// </para>
/// </remarks>
internal sealed class LocalShadowAtlas
{
    /// <summary>The atlas texture's side, in texels. 2048² of depth24 is 12 MB — bounded, unlike the layer count it replaces.</summary>
    public const int Side = 2048;

    /// <summary>At most this many local lights cast in a frame (the receivers' per-light uniform arrays).</summary>
    public const int MaxLights = 16;

    /// <summary>At most this many faces are packed (the matrix/rect data layout's slot count).</summary>
    public const int MaxFaces = 64;

    /// <summary>The smallest tile a light is packed at before upgrades, and the floor it can negotiate to.</summary>
    public const int MinTile = 256;

    /// <summary>The largest tile a light may ask for, whatever its <see cref="Light.ShadowResolution"/> says.</summary>
    public const int MaxTile = 1024;

    /// <summary>One candidate light: how many faces it needs and the tile size it asked for.</summary>
    internal readonly record struct Request(int FaceCount, int RequestedTexels);

    /// <summary>One light's negotiated placement: its tile size and one texel rect (x, y, w, h) per face.</summary>
    internal readonly record struct Placement(int TileTexels, Vector4[] Tiles);

    /// <summary>
    /// Packs every request (at most <see cref="MaxLights"/> lights and <see cref="MaxFaces"/> faces in
    /// total — the caller's caps, which <see cref="ShadowFrame"/> enforces) and returns one
    /// <see cref="Placement"/> per request, in request order. Every request is placed: phase one packs
    /// all at <see cref="MinTile"/>, which fits by construction (64 tiles of 256² exactly fill the atlas),
    /// and phase two only ever replaces a layout with a larger one that still packs everyone.
    /// </summary>
    public Placement[] Resolve(IReadOnlyList<Request> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);

        int[] sizes = new int[requests.Count];
        Array.Fill(sizes, MinTile);
        Vector4[][] layout = Pack(sizes, requests)
            ?? throw new InvalidOperationException("The minimum-size atlas layout must fit within the face cap.");

        // Phase two: grow each light toward its ask, largest fitting size first. A repack that fails
        // leaves the current layout untouched, so an upgrade can never evict another light.
        for (int i = 0; i < requests.Count; i++)
        {
            int ask = Math.Clamp(requests[i].RequestedTexels, MinTile, MaxTile);
            for (int size = ask; size > sizes[i]; size = Math.Max(MinTile, size / 2))
            {
                int[] trial = [.. sizes];
                trial[i] = size;
                if (Pack(trial, requests) is { } grown)
                {
                    sizes = trial;
                    layout = grown;
                    break;
                }
            }
        }

        Placement[] placements = new Placement[requests.Count];
        for (int i = 0; i < requests.Count; i++)
        {
            placements[i] = new Placement(sizes[i], layout[i]);
        }

        return placements;
    }

    /// <summary>
    /// Shelves every face at the given per-light sizes, or returns null when the atlas overflows. Tiles join
    /// the first shelf at least as tall as themselves with width to spare (at the shelf's floor), else open
    /// a new shelf; overflow is purely vertical, since no tile is wider than the atlas.
    /// </summary>
    private static Vector4[][]? Pack(IReadOnlyList<int> sizes, IReadOnlyList<Request> requests)
    {
        List<Shelf> shelves = [];
        int usedHeight = 0;
        Vector4[][] placed = new Vector4[requests.Count][];

        for (int i = 0; i < requests.Count; i++)
        {
            int size = sizes[i];
            Vector4[] tiles = new Vector4[requests[i].FaceCount];
            for (int face = 0; face < tiles.Length; face++)
            {
                int shelfIndex = shelves.FindIndex(shelf => shelf.Height >= size && shelf.X + size <= Side);
                if (shelfIndex < 0)
                {
                    if (usedHeight + size > Side)
                    {
                        return null;
                    }

                    shelves.Add(new Shelf(usedHeight, size, 0));
                    shelfIndex = shelves.Count - 1;
                    usedHeight += size;
                }

                Shelf shelf = shelves[shelfIndex];
                tiles[face] = new Vector4(shelf.X, shelf.Y, size, size);
                shelves[shelfIndex] = shelf with { X = shelf.X + size };
            }

            placed[i] = tiles;
        }

        return placed;
    }

    private readonly record struct Shelf(int Y, int Height, int X);
}
