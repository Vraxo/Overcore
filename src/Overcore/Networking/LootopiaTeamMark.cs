using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The colours a side is drawn in, everywhere a side is drawn: the minimap's markers, a team-mate's body, the marker
/// over their head.
/// </summary>
/// <remarks>
/// One place rather than three, because a marker that is cyan on the minimap and mint over a head is a bug the player
/// reads as two different things. The same three colours the browser build's HUD uses: cyan for yours, red for theirs,
/// grey for somebody who has left.
/// </remarks>
public static class LootopiaSideColours
{
    /// <summary>Yours — a team-mate on the minimap, on their body, over their head.</summary>
    public static readonly Vector3 TeamMate = new(0.35f, 0.9f, 1f);

    /// <summary>Theirs.</summary>
    public static readonly Vector3 Enemy = new(1f, 0.45f, 0.35f);

    /// <summary>Somebody who has left the match.</summary>
    public static readonly Vector3 Left = new(0.45f, 0.45f, 0.45f);

    /// <summary>Mixes a surface's own colour toward a side's, keeping its alpha.</summary>
    /// <param name="baseColour">The material's colour, as authored or imported.</param>
    /// <param name="side">The colour the side is drawn in.</param>
    /// <param name="strength">How much of the way to go: zero leaves the surface alone, one replaces its colour.</param>
    /// <remarks>
    /// Part of the way rather than all of it: a character painted flat cyan loses the trousers, the boots and the
    /// shading that make it a character rather than a silhouette, and the tint's job is to answer "is that one of mine"
    /// from across the island, not to hide whose skin it is.
    /// </remarks>
    public static Vector4 Tint(Vector4 baseColour, Vector3 side, float strength)
    {
        float amount = Math.Clamp(strength, 0f, 1f);

        return new Vector4(
            baseColour.X + ((side.X - baseColour.X) * amount),
            baseColour.Y + ((side.Y - baseColour.Y) * amount),
            baseColour.Z + ((side.Z - baseColour.Z) * amount),
            baseColour.W);
    }
}

/// <summary>
/// Two things that say which side a body is on: its materials are tinted toward the side's colour, and a dot of that
/// colour floats over its head.
/// </summary>
/// <remarks>
/// <para>
/// The HUD already answers this on the minimap. In the world it did not: every remote avatar is a clone of one template
/// and the clone shares the template's materials, so recolouring one would have recoloured every player on the island
/// including the ones you are supposed to shoot. This component clones the materials it touches
/// (<see cref="Material.Clone"/>) before tinting them, which is what makes the colour per avatar.
/// </para>
/// <para>
/// It runs on the client and only on somebody else: the player's own body is never marked, because a dot over your own
/// head is a dot in the middle of your screen. Offline there are no sides at all — every bot is against you — so a
/// <see cref="SelfId"/> of zero turns the whole thing off, which is also what an unjoined client gets.
/// </para>
/// <para>
/// A deferred avatar (<see cref="LootopiaRiggedAvatar.DressWithin"/>) is tinted twice: once as the capsule it stands in
/// as, and again when the character it becomes has imported, because those are different materials. The capsule's tint
/// stays on a body nobody can see; the alternative is a team-mate who is cyan at 100 m and untinted at 10.
/// </para>
/// </remarks>
public sealed class LootopiaTeamMark : Script
{
    /// <summary>Name of the marker object this component adds, so it is recognisable in a hierarchy dump.</summary>
    public const string MarkerName = "TeamMarker";

    /// <summary>The match's playlist, which is what decides who is with whom.</summary>
    public LootopiaPlaylist Playlist { get; set; } = LootopiaPlaylist.Solo;

    /// <summary>The server's id for the player looking; zero means "no sides", which is the offline island.</summary>
    public int SelfId { get; set; }

    /// <summary>The server's id for the player this body belongs to.</summary>
    public int PlayerId { get; set; }

    /// <summary>How far the tint goes toward <see cref="LootopiaSideColours.TeamMate"/>; zero leaves the body alone.</summary>
    [Range(0f, 1f, 0.05f)]
    public float TintStrength { get; set; } = 0.45f;

    /// <summary>Height of the marker over the body's origin, in metres — over the head of a 1.8 m character.</summary>
    [Range(0.5f, 5f, 0.05f)]
    public float MarkerHeight { get; set; } = 2.2f;

    /// <summary>Radius of the marker sphere in metres.</summary>
    [Range(0.01f, 1f, 0.005f)]
    public float MarkerRadius { get; set; } = 0.075f;

    // One sphere for every marker on the island, and one material per marker (the tint belongs to the side, and a
    // marker is created once per team-mate, so this is a handful of materials rather than one per frame).
    private static readonly Mesh s_markerMesh = Mesh.CreateSphere(0.5f, radialSegments: 10, heightSegments: 8);

    private bool _mine;
    private bool _decided;
    private bool _tintedCapsule;
    private bool _tintedCharacter;
    private GameObject? _marker;

    /// <summary>Whether the body this component is on is a team-mate's — false for your own, an enemy's, or a whole offline island.</summary>
    public bool IsTeamMate => _decided && _mine;

    /// <summary>Whether the marker over the head exists yet.</summary>
    public bool HasMarker => _marker is not null;

    /// <summary>Whether two players are on the same side, with zero meaning "there are no sides".</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="selfId">The looking player's id, or zero for an offline or unjoined client.</param>
    /// <param name="otherId">The other player's id.</param>
    public static bool IsOnMySide(LootopiaPlaylist playlist, int selfId, int otherId) =>
        selfId > 0 && otherId > 0 && otherId != selfId && LootopiaTeams.Together(playlist, selfId, otherId);

    public override void Start()
    {
        base.Start();
        _decided = true;
        _mine = IsOnMySide(Playlist, SelfId, PlayerId);

        if (_mine)
        {
            Tint();
            BuildMarker();
        }
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (!_decided)
        {
            // The mark was switched on after the scene started, which the engine allows: decide now rather than never.
            Start();
        }

        if (!_mine)
        {
            return;
        }

        if (!_tintedCapsule || (!_tintedCharacter && IsCharacterDressed()))
        {
            Tint();
        }

        if (_marker is null)
        {
            BuildMarker();
        }
    }

    /// <summary>Whether the body has become the imported character rather than the capsule it starts as.</summary>
    private bool IsCharacterDressed() =>
        GameObject?.GetComponent<LootopiaRiggedAvatar>() is { IsRigged: true };

    /// <summary>
    /// Clones and tints every material under this body, once as the capsule and once as the character.
    /// </summary>
    /// <returns>How many renderers were recoloured.</returns>
    private int Tint()
    {
        if (!_tintedCapsule)
        {
            _tintedCapsule = true;
        }
        else
        {
            _tintedCharacter = true;
        }

        int tinted = 0;
        foreach (MeshRenderer renderer in Renderers(Transform))
        {
            if (renderer.Materials.Count == 0)
            {
                if (renderer.Material is { } single)
                {
                    renderer.Material = Tinted(single);
                    tinted++;
                }

                continue;
            }

            List<Material> copies = new(renderer.Materials.Count);
            foreach (Material material in renderer.Materials)
            {
                copies.Add(Tinted(material));
            }

            renderer.Materials = copies;
            tinted++;
        }

        return tinted;
    }

    private Material Tinted(Material material)
    {
        Material copy = material.Clone();
        copy.BaseColorFactor = LootopiaSideColours.Tint(copy.BaseColorFactor, LootopiaSideColours.TeamMate, TintStrength);

        return copy;
    }

    /// <summary>Every renderer under this body except the marker's own, which is already the right colour.</summary>
    private IEnumerable<MeshRenderer> Renderers(Transform root)
    {
        foreach (Transform child in root.Children)
        {
            if (child.GameObject is not { } childObject || ReferenceEquals(childObject, _marker))
            {
                continue;
            }

            if (childObject.GetComponent<MeshRenderer>() is { } renderer)
            {
                yield return renderer;
            }

            foreach (MeshRenderer nested in Renderers(child))
            {
                yield return nested;
            }
        }
    }

    private void BuildMarker()
    {
        if (_marker is not null || GameObject is null || MarkerRadius <= 0f)
        {
            return;
        }

        GameObject marker = new(MarkerName);
        marker.AddComponent(new MeshRenderer
        {
            Mesh = s_markerMesh,
            MeshName = string.Empty,
            Material = new Material(null, string.Empty)
            {
                BaseColorFactor = new Vector4(LootopiaSideColours.TeamMate, 1f),
                EmissiveColor = LootopiaSideColours.TeamMate,
                EmissiveStrength = 1.6f,
                RoughnessFactor = 1f,
            },
            CastShadows = ShadowCastingMode.Off,
        });

        marker.Transform.SetParent(Transform, worldPositionStays: false);
        marker.Transform.Position = new Vector3(0f, MarkerHeight, 0f);
        marker.Transform.Scale = new Vector3(MarkerRadius * 2f);

        _marker = marker;
    }
}
