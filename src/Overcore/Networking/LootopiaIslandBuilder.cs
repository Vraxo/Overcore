using Overcore.Components;
using Overcore.Core;
using Overcore.Navigation;
using Overcore.Rendering;
using Overcore.Rendering.Lighting;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// Builds the playable Lootopia island around the player object it sits on: flat island disc
/// and ocean, cone mountains (the snowy Frosty Peaks included), deterministic tree/rock
/// scatter, the three Lootopia pickups, the storm wall, match fog, a sun, and the full HUD
/// (bars, ammo, feed, hitmarker, prompt, storm warning, minimap) — then wires the player:
/// capsule body, <see cref="LootopiaMatch"/> +
/// <see cref="LootopiaEffects"/>, an inactive remote-avatar template, and three practice-target dummies for
/// offline fire. Everything is built in <see cref="Start"/> from code, so the template scene
/// is just the player object carrying this builder and the
/// <see cref="LootopiaPlayerController"/>. Distances and colours follow Lootopia's island
/// (88 m radius, pickups at (0, 6) / (29, 18) / (−30, −20), snowy region at (36, −32)).
/// A project that has <see cref="GrassShader"/>, as the template does, also gets a meadow.
/// </summary>
public class LootopiaIslandBuilder : Script
{
    /// <summary>
    /// The "host:port" of an OvercoreServer to join. Empty uses the OVERCORE_SERVER environment variable, and
    /// with neither the match is offline.
    /// </summary>
    public string GameServerAddress { get; set; } = string.Empty;

    /// <summary>Seed for the deterministic tree/rock scatter (same island every run).</summary>
    public int Seed { get; set; } = 4173;

    /// <summary>The project's grass shader. Without the file there is no meadow.</summary>
    public string GrassShader { get; set; } = "Shaders/grass.glsl";

    /// <summary>Which lobby this match is — its mode line, and how many bots fill it (docs/lootopia-gameplay.md).</summary>
    public LootopiaPlaylist Playlist { get; set; } = LootopiaPlaylist.Solo;

    /// <summary>
    /// How many bots to drop on the island, or 0 for none.
    /// </summary>
    /// <remarks>
    /// The template's scene sets <c>LootopiaPlaylists.BotCount</c> (ten in solo), which is what the browser build does.
    /// It is a separate number from <see cref="Playlist"/> because a test that builds an island wants the island: bots
    /// bake a navmesh and run behaviour trees, and neither is something a lighting or HUD test should pay for.
    /// </remarks>
    public int Bots { get; set; }

    private bool _built;
    private Material? _grass;
    private Mesh? _tuft;
    private Matrix4x4[] _tuftPlacements = [];
    private Vector4[] _tuftTints = [];

    public override void Start()
    {
        base.Start();
        if (_built || GameObject is null)
        {
            return;
        }

        _built = true;
        Build();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        // The grass parts around whoever carries this builder, which is the player. The meadow is one
        // instanced draw, re-submitted every frame because script instances are not retained between frames.
        _grass?.SetShaderParameter("playerPosition", Transform.WorldPosition);
        if (_tuft is not null && _grass is not null)
        {
            Graphics.DrawMeshInstanced(_tuft, _grass, _tuftPlacements, _tuftTints);
        }
    }

    private void Build()
    {
        Scene? scene = GameObject!.scene;
        var random = new Random(Seed);

        // A dedicated server builds the world only: no local player, network client, HUD or meadow.
        LootopiaMatch? match = RuntimeRole.IsDedicatedServer ? null : BuildPlayerKit(scene);

        // --- island dressing ---------------------------------------------------
        // Added to the scene once it is complete: a running scene wakes an object's children only as they arrive
        // with it, and a collider that never wakes is not in the physics world.
        GameObject island = new("Island");

        // Surfaces before geometry: four generated tileable PBR sets on a client, flat colours on a dedicated
        // server, which draws nothing and would pay ~a quarter second to generate textures it never samples.
        IslandSurfaces surfaces = BuildSurfaces(textured: !RuntimeRole.IsDedicatedServer);

        MeshActor(island, "Ground", Mesh.CreateCylinder(88f, 4f, radialSegments: 48),
            surfaces.Ground, new Vector3(0f, -2f, 0f));
        MeshActor(island, "Ocean", Mesh.CreatePlane(500f),
            new Material(null, string.Empty)
            {
                BaseColorFactor = new Vector4(0.23f, 0.47f, 0.75f, 0.85f),
                AlphaMode = MaterialAlphaMode.Blend,
            },
            new Vector3(0f, -0.6f, 0f));

        // The walkable top of the island disc, as a box: flat, and past the movement bound on every side.
        Child("GroundCollider", island).AddComponent(
            new BoxCollider
            {
                Size = new Vector3(176f, 4f, 176f), Center = new Vector3(0f, -2f, 0f), IsStationary = true,
            });

        Mountain(island, "FrostyPeaks", new Vector3(36f, 0f, -32f), radius: 13f, height: 14f, surfaces.Snow);
        Mountain(island, "WestPeak", new Vector3(-40f, 0f, -18f), radius: 15f, height: 17f, surfaces.Rock);
        Mountain(island, "SouthPeak", new Vector3(-14f, 0f, 42f), radius: 11f, height: 12f, surfaces.Rock);

        Material trunk = surfaces.Trunk;
        Material leaf = surfaces.Foliage;
        Material leafDark = surfaces.FoliageDark;
        Material rock = surfaces.Rock;

        for (int i = 0; i < 44; i++)
        {
            Vector3 spot = ScatterSpot(random);
            if (spot.Length() < 7f || NearMountain(spot))
            {
                continue;
            }

            GameObject tree = Child("Tree", island);
            tree.Transform.Position = spot;
            tree.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);
            GameObject trunkObject = MeshActor(
                tree, "Trunk", Mesh.CreateCylinder(0.18f, 1.6f, radialSegments: 8), trunk, new Vector3(0f, 0.8f, 0f));
            // Only the trunk is solid; the canopy hangs low enough that colliding with it would snag heads.
            trunkObject.AddComponent(new CapsuleCollider { Radius = 0.18f, Height = 2f, IsStationary = true });
            if (random.NextDouble() < 0.35)
            {
                MeshActor(tree, "Canopy", Mesh.CreateCone(1.2f, 2.6f, radialSegments: 10), leafDark, new Vector3(0f, 2.6f, 0f));
            }
            else
            {
                MeshActor(tree, "Canopy", Mesh.CreateSphere(1.15f, radialSegments: 10, heightSegments: 7),
                    random.NextDouble() < 0.5 ? leaf : leafDark, new Vector3(0f, 2.3f, 0f));
            }
        }

        for (int i = 0; i < 16; i++)
        {
            Vector3 spot = ScatterSpot(random);
            if (spot.Length() < 5f || NearMountain(spot))
            {
                continue;
            }

            float scale = 0.8f + random.NextSingle() * 1.2f;
            GameObject rockObject = MeshActor(island, "Rock", Mesh.CreateSphere(1f, radialSegments: 9, heightSegments: 6),
                rock, spot + new Vector3(0f, scale * 0.3f, 0f));
            rockObject.Transform.Scale = new Vector3(scale, scale * 0.62f, scale * (0.8f + random.NextSingle() * 0.4f));
            rockObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);
            AddMeshCollider(rockObject);
        }

        AddToScene(scene, island);

        if (match is not null)
        {
            BuildMeadow();
        }

        // --- gameplay objects ----------------------------------------------------
        foreach ((PickupKind kind, Vector3 spot) in new[]
        {
            (PickupKind.Ammo, new Vector3(0f, 1f, 6f)),
            (PickupKind.Shield, new Vector3(29f, 1f, 18f)),
            (PickupKind.Ammo, new Vector3(-30f, 1f, -20f)),
        })
        {
            GameObject pickupObject = Root(scene, "Pickup");
            pickupObject.Transform.Position = spot;
            Pickup pickup = pickupObject.AddComponent(new Pickup { Kind = kind });
            match?.Pickups.Add(pickup);
        }

        GameObject stormWallObject = Root(scene, "StormWall");
        stormWallObject.AddComponent(new LootopiaStormWall());

        GameObject fogObject = Root(scene, "Fog");
        fogObject.AddComponent(new SceneFog());

        GameObject sunObject = Root(scene, "Sun");
        sunObject.Transform.Rotation =
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, -30f * MathF.PI / 180f)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -48f * MathF.PI / 180f);
        sunObject.AddComponent(new Light
        {
            Type = LightType.Directional,
            Color = new Vector3(1f, 0.95f, 0.85f),
            Intensity = 2.2f,
            AmbientStrength = 0.45f,

            // The sun stays realtime, so every object — including the player, which no lightmap can follow — keeps
            // its direct light and its shadow. What the static bake adds is the ambient it occludes, which the shader
            // gives up in mixed mode and never counts twice (docs/lightmapping.md).
            ContributeToLightmap = false,
        });
        _grass?.SetShaderParameter("sunDirection", -sunObject.Transform.Forward);

        GameObject cameraObject = Root(scene, "Camera");
        cameraObject.Transform.Position = new Vector3(0f, 2f, -5f);
        cameraObject.AddComponent(new Camera { FieldOfView = 55f });

        foreach ((string id, string name, Vector3 spot, float health) in new[]
        {
            ("dummy-1", "TARGET A", new Vector3(0f, 0f, 12f), 100f),
            ("dummy-2", "TARGET B", new Vector3(2.5f, 0f, 20f), 100f),
            ("dummy-3", "TARGET C", new Vector3(-3.5f, 0f, 28f), 26f),
        })
        {
            GameObject dummy = Root(scene, "Dummy");
            dummy.Transform.Position = spot;
            GameObject dummyBody = Child("Body", dummy);
            dummyBody.Transform.Position = new Vector3(0f, 0.85f, 0f);
            dummyBody.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreateCapsule(0.4f, 0.9f),
                MeshName = string.Empty,
                Material = Solid(new Vector3(0.85f, 0.25f, 0.2f)),
            });
            dummy.AddComponent(new LootopiaTargetDummy
            {
                TargetId = id,
                TargetName = name,
                Health = health,
            });
        }

        BuildBots(scene, match, island);

        // The scene noted its lights and fog before these existed, so it has to look again.
        scene?.FindMainComponents();

        // Probes go last, once the island, the sun and the dummies are all in the scene: the bake reads the sun
        // for its sky and every mesh for occlusion and bounce, so a bake any earlier would light the island
        // against half of itself.
        if (match is not null)
        {
            BuildLightProbes(scene);
        }

        if (match is not null)
        {
            BuildHud(scene, match);
            match.StartMatch();
        }
    }

    /// <summary>The local player's body, match components, network client and remote-avatar template.</summary>
    private LootopiaMatch BuildPlayerKit(Scene? scene)
    {
        GameObject body = Child("Body", GameObject!);
        body.Transform.Position = new Vector3(0f, 0.85f, 0f);
        body.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCapsule(0.4f, 0.9f),
            MeshName = string.Empty,
            Material = Solid(new Vector3(0.25f, 0.45f, 0.9f)),
        });

        GameObject gun = Child("Gun", GameObject!);
        gun.Transform.Position = new Vector3(0.28f, 1.35f, -0.55f);
        gun.Transform.Scale = new Vector3(0.07f, 0.1f, 0.55f);
        gun.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Material = Solid(new Vector3(0.12f, 0.12f, 0.13f)),
        });

        LootopiaMatch match = GameObject.AddComponent(new LootopiaMatch());
        // Offline nobody is on the player's side; online the server plays the sides, and the round result is read here.
        match.Playlist = Playlist;
        LootopiaEffects effects = GameObject.AddComponent(new LootopiaEffects());
        effects.Match = match;

        GameObject avatarTemplate = Root(scene, "RemoteAvatarTemplate");
        GameObject avatarBody = Child("Body", avatarTemplate);
        avatarBody.Transform.Position = new Vector3(0f, 0.85f, 0f);
        avatarBody.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCapsule(0.4f, 0.9f),
            MeshName = string.Empty,
            Material = Solid(new Vector3(0.85f, 0.35f, 0.25f)),
        });

        // Other players wear the same character as this one. The template stays inactive until someone joins, so
        // nothing is imported until there is somebody to show; each avatar that is instantiated from it imports its
        // own copy of the model in Start, which is the price of not sharing a parsed rig between avatars yet.
        GameObject avatarGun = Child("Gun", avatarTemplate);
        avatarGun.Transform.Position = new Vector3(0.28f, 1.35f, -0.55f);
        avatarGun.Transform.Scale = new Vector3(0.07f, 0.1f, 0.55f);
        avatarGun.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Material = Solid(new Vector3(0.12f, 0.12f, 0.13f)),
        });

        avatarTemplate.AddComponent(new LootopiaRemoteActor());
        avatarTemplate.AddComponent(new LootopiaRiggedAvatar());
        avatarTemplate.SetActive(false);

        // Where to join, in the order that should win: the builder's own address, OVERCORE_SERVER, then the
        // directory's entry for this island's playlist. Nothing found means offline, which is the default.
        string address = LootopiaDirectory.Resolve(
            string.IsNullOrWhiteSpace(GameServerAddress)
                ? Environment.GetEnvironmentVariable(LootopiaDirectory.ServerVariable)
                : GameServerAddress,
            Environment.GetEnvironmentVariable(LootopiaDirectory.Variable),
            Playlist) ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(address))
        {
            GameObject.AddComponent(new LootopiaOnline
            {
                Address = address.Trim(),
                AvatarTemplate = avatarTemplate,
                // The room key: everybody who picked this playlist lands in the same match.
                Playlist = Playlist,
            });
        }

        return match;
    }

    /// <summary>
    /// A probe grid over the island, baked the moment the island exists.
    /// </summary>
    /// <remarks>
    /// The template builds its world in code, so there is no edit-time scene for **File &gt; Bake Light Probes** to
    /// see — the bake has to happen here, against the geometry <see cref="Build"/> has just made. It is one pass
    /// of a few thousand rays at start (docs/light-probes.md §4); a project with an authored level bakes to an
    /// asset instead and never pays it. A failure is logged and skipped: the island stays playable without probe
    /// light, which is exactly the light it had before this layer existed.
    /// </remarks>
    private void BuildLightProbes(Scene? scene)
    {
        if (scene is null)
        {
            return;
        }

        try
        {
            GameObject probeObject = Root(scene, "LightProbes");
            // The disc is 88 m across, the probe block 120; the three heights sit above the ground rather than on
            // it, because a probe resting on a surface sees only that surface from below.
            probeObject.Transform.Position = new Vector3(0f, 4f, 0f);
            LightProbeGroup group = probeObject.AddComponent(new LightProbeGroup());
            group.GenerateGrid(4, 3, 4, new Vector3(40f, 3f, 40f));

            SceneLightProbeBakeResult result =
                SceneLightProbeBaker.BakeInMemory(scene, new LightProbeBakeSettings { DirectionCount = 64 });
            Log($"Baked {result.ProbeCount} light probes over {result.GroupCount} group(s).");
        }
        catch (Exception exception)
        {
            Log($"Light probe bake skipped: {exception.Message}");
        }
    }

    /// <summary>
    /// Drops <see cref="Bots"/> bots on the island and bakes the navigation mesh they walk on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the browser build's offline match: ten opponents in solo, twelve in duos, fifteen in squads
    /// (<see cref="LootopiaPlaylists"/>), each one an <see cref="AIController"/> running <see cref="LootopiaBotController"/>'s
    /// behaviour tree, hunting the player, shooting with Lootopia's accuracy curve, and killable because each carries a
    /// <see cref="LootopiaTargetDummy"/> — the same thing the practice dummies carry, which is what makes them targets
    /// the offline match already knows how to shoot.
    /// </para>
    /// <para>
    /// The bake covers the island disc only. The mountains are steeper than the agent's slope limit, the ocean is a
    /// 500 m plane that would bake as the largest walkable surface in the game, and the trees are scenery the movement
    /// rules let a player walk through anyway — a navmesh that agreed with the colliders rather than the rules would
    /// have bots routing around obstacles their target ignores. When the island gains real cover, the bake gains it too.
    /// </para>
    /// <para>
    /// A failure here leaves an island without bots rather than an island without a game: the bake is skipped and
    /// logged, and everything else in the match is unaffected.
    /// </para>
    /// </remarks>
    private void BuildBots(Scene? scene, LootopiaMatch? match, GameObject island)
    {
        if (Bots <= 0 || scene is null || match is null || GameObject is null)
        {
            // A dedicated server has no local player for a bot to hunt, and its matches are other people's.
            return;
        }

        GameObject? ground = island.Transform.Children
            .Select(child => child.GameObject)
            .FirstOrDefault(child => child is { Name: "Ground" });

        if (ground is null)
        {
            return;
        }

        try
        {
            NavMeshSurface surface = Root(scene, "Navigation").AddComponent(new NavMeshSurface
            {
                CellSize = 0.5f,
                AgentRadius = 0.4f,
            });
            surface.BuildNavMesh([ground]);
            Log($"Baked navigation for the island disc ({Bots} bots).");
        }
        catch (Exception exception)
        {
            Log($"Navigation bake skipped, so the island has no bots: {exception.Message}");
            return;
        }

        for (int index = 0; index < Bots; index++)
        {
            Vector3 spot = LootopiaSpawns.At(index + 1);
            GameObject bot = Root(scene, $"BOT {index + 1}");
            bot.Transform.Position = spot;

            GameObject body = Child("Body", bot);
            body.Transform.Position = new Vector3(0f, 0.85f, 0f);
            body.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreateCapsule(0.4f, 0.9f),
                MeshName = string.Empty,
                Material = Solid(new Vector3(0.78f, 0.32f, 0.22f)),
            });

            // The same rifle box the player holds, so the fallback body is armed too — and so the rig has something to
            // re-parent onto the model's weapon_socket once it dresses.
            GameObject gun = Child("Gun", bot);
            gun.Transform.Position = new Vector3(0.28f, 1.35f, -0.55f);
            gun.Transform.Scale = new Vector3(0.07f, 0.1f, 0.55f);
            gun.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreateCube(),
                MeshName = string.Empty,
                Material = Solid(new Vector3(0.12f, 0.12f, 0.13f)),
            });

            bot.AddComponent(new NavMeshAgent { Speed = 3.1f, StoppingDistance = 0.5f });
            bot.AddComponent(new AIController());
            bot.AddComponent(new AIPerception { PerceptionInterval = 0f });
            bot.AddComponent(new LootopiaBotController
            {
                PlayerTarget = GameObject,
                Match = match,

                // A seed per bot: the same island, the same spawn order and the same dice every run, which is what
                // makes an offline match reproducible rather than merely repeatable.
                RandomSeed = index + 1,
            });
            // The character, dressed the first time it is close enough to be looked at: ten of these import the model
            // one per frame rather than ten in the first one (LootopiaAvatarDressing), and the capsule above is what
            // stands in until then.
            bot.AddComponent(new LootopiaRiggedAvatar());

            bot.AddComponent(new LootopiaTargetDummy
            {
                TargetId = $"bot-{index + 1}",
                TargetName = $"BOT {index + 1}",
                Health = 100f,
                HideWhenDowned = true,
            });
        }
    }

    private void BuildMeadow()
    {
        using (Stream? shader = ProjectFiles.Open(GrassShader))
        {
            if (shader is null)
            {
                return;
            }
        }

        // One material for the whole meadow. White, so the per-instance tints are what shows. The tufts draw
        // as script instances from Update; there is no Meadow object to find in the hierarchy.
        _grass = new Material(null, "White") { ShaderName = GrassShader, DoubleSided = true };
        (_tuft, _tuftPlacements, _tuftTints) = LootopiaGrass.Build(Seed, NearMountain);
    }

    private void BuildHud(Scene? scene, LootopiaMatch match)
    {
        GameObject hud = Root(scene, "HUD");
        hud.AddComponent(new Canvas());
        LootopiaHud hudLogic = hud.AddComponent(new LootopiaHud());
        hudLogic.Match = match;

        // Damage vignette (full-stretch, alpha driven by the HUD).
        GameObject flash = Ui(hud, "DamageFlash", new Vector2(0f, 0f), new Vector2(1f, 1f),
            new Vector2(0.5f, 0.5f), Vector2.Zero, Vector2.Zero);
        flash.AddComponent(new Image
        {
            Color = new Vector3(0.8f, 0.1f, 0.1f),
            Alpha = 0f,
            RaycastTarget = false,
        });

        // The mode line, top centre: "SOLO · ZERO BUILD" and its like (matchFlow.ts sets the same string).
        GameObject modeText = Ui(hud, "ModeText", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, -4f), new Vector2(360f, 18f));
        modeText.AddComponent(new Text
        {
            Content = LootopiaPlaylists.Label(Playlist),
            FontSize = 13f,
            Color = new Vector3(0.62f, 0.72f, 0.8f),
            RaycastTarget = false,
        });

        // Feed (top centre).
        GameObject feedLabel = Ui(hud, "FeedLabel", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, -14f), new Vector2(320f, 20f));
        feedLabel.AddComponent(new Text { Content = string.Empty, FontSize = 15f, Color = new Vector3(0.55f, 0.75f, 0.9f), RaycastTarget = false });
        GameObject feedText = Ui(hud, "FeedText", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, -40f), new Vector2(420f, 26f));
        feedText.AddComponent(new Text { Content = string.Empty, FontSize = 22f, RaycastTarget = false });

        GameObject stormWarning = Ui(hud, "StormWarning", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, -74f), new Vector2(360f, 24f));
        stormWarning.AddComponent(new Text
        {
            Content = "STORM — MOVE INTO THE CIRCLE",
            FontSize = 20f,
            Color = new Vector3(0x78 / 255f, 0xD6 / 255f, 0xE8 / 255f),
            Alpha = 0f,
            RaycastTarget = false,
        });

        GameObject crosshair = Ui(hud, "Crosshair", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.Zero, new Vector2(4f, 4f));
        crosshair.AddComponent(new Image { Color = Vector3.One, Alpha = 0.8f, RaycastTarget = false });

        GameObject hitmarker = Ui(hud, "Hitmarker", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.Zero, new Vector2(10f, 10f));
        hitmarker.AddComponent(new Image { Color = Vector3.One, Alpha = 0f, RaycastTarget = false });

        // Health + shield bars (bottom-left).
        Bar(hud, "HealthBar", new Vector2(24f, -24f), new Vector3(0.3f, 0.85f, 0.35f), "HealthBarFill");
        Bar(hud, "ShieldBar", new Vector2(24f, -52f), new Vector3(0.25f, 0.65f, 0.95f), "ShieldBarFill");

        // Ammo (bottom-right).
        GameObject ammo = Ui(hud, "AmmoText", new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-24f, -24f), new Vector2(90f, 44f));
        ammo.AddComponent(new Text { Content = "30", FontSize = 42f, RaycastTarget = false });
        GameObject reserve = Ui(hud, "ReserveText", new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-122f, -30f), new Vector2(70f, 24f));
        reserve.AddComponent(new Text { Content = "90", FontSize = 20f, Color = new Vector3(0.7f, 0.7f, 0.72f), RaycastTarget = false });

        GameObject prompt = Ui(hud, "PromptText", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0.5f, 1f), new Vector2(0f, -96f), new Vector2(340f, 24f));
        prompt.AddComponent(new Text { Content = string.Empty, FontSize = 20f, RaycastTarget = false });

        // Diagnostics (top-left): frame time, what the colour pass drew, and the active debug view, with F2 running
        // a benchmark and F3 cycling the view. This is the native equivalent of a browser build's /?benchmark and
        // &view= channels, and the readout a graphics comparison is actually made with.
        GameObject diagnostics = Ui(hud, "DiagnosticsText", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), new Vector2(16f, -16f), new Vector2(560f, 92f));
        diagnostics.AddComponent(new Text
        {
            Content = string.Empty,
            FontSize = 14f,
            Color = new Vector3(0.75f, 0.85f, 0.95f),
            HorizontalAlignment = HorizontalTextAlignment.Start,
            VerticalAlignment = VerticalTextAlignment.Top,
            Wrap = false,
            RaycastTarget = false,
        });

        // Added after the Text exists, though the script also binds lazily: a component whose Start has already run
        // by the time its sibling is added would otherwise have nowhere to write.
        LootopiaDiagnostics diagnosticsLogic = hud.AddComponent(new LootopiaDiagnostics());

        // Adaptive resolution: hold the frame-rate target by moving the render scale, and let the benchmark freeze it
        // so a reported number is the frame's rather than the adaptation's (docs/adaptive-quality.md).
        AdaptiveQuality adaptive = Root(scene, "AdaptiveQuality").AddComponent(new AdaptiveQuality());
        diagnosticsLogic.Adaptive = adaptive;

        // Minimap (top-right; the storm ring is an authored square border — no ring texture
        // ships with the template, and the minimap scales whatever graphic it finds).
        GameObject minimapObject = Ui(hud, "Minimap", new Vector2(1f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 0f), new Vector2(-16f, -16f), new Vector2(192f, 192f));
        minimapObject.AddComponent(new Image { Color = new Vector3(0.1f, 0.2f, 0.16f), Alpha = 0.9f, RaycastTarget = false });
        minimapObject.AddComponent(new Minimap());

        GameObject ring = Ui(minimapObject, "Storm Ring", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.Zero, new Vector2(10f, 10f));
        StormEdge(ring, "N", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.Zero, new Vector2(0f, 4f));
        StormEdge(ring, "S", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.Zero, new Vector2(0f, 4f));
        StormEdge(ring, "W", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.Zero, new Vector2(4f, 0f));
        StormEdge(ring, "E", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), Vector2.Zero, new Vector2(4f, 0f));

        // Built last, so the menu covers the HUD it pauses rather than sitting under the minimap and diagnostics.
        // Esc menu: a shade over the whole screen and a panel of rows (docs/lootopia-gameplay.md). Hidden until the
        // menu opens — the script owns the panel, this only builds it and names its pieces.
        GameObject pause = Ui(hud, "PausePanel", new Vector2(0f, 0f), new Vector2(1f, 1f),
            new Vector2(0.5f, 0.5f), Vector2.Zero, Vector2.Zero);
        pause.AddComponent(new Image
        {
            Color = new Vector3(0.03f, 0.04f, 0.06f),
            Alpha = 0.88f,
            RaycastTarget = false,
        });

        GameObject brand = Ui(pause, "PauseBrand", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 168f), new Vector2(420f, 22f));
        brand.AddComponent(new Text
        {
            Content = "LOOTOPIA",
            FontSize = 16f,
            Color = new Vector3(0.35f, 0.82f, 0.9f),
            VerticalAlignment = VerticalTextAlignment.Bottom,
            Wrap = false,
            RaycastTarget = false,
        });

        GameObject eyebrow = Ui(pause, "PauseEyebrow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 128f), new Vector2(420f, 20f));
        eyebrow.AddComponent(new Text
        {
            Content = "ISLAND MENU",
            FontSize = 14f,
            Color = new Vector3(0.55f, 0.62f, 0.7f),
            Wrap = false,
            RaycastTarget = false,
        });

        GameObject pauseTitle = Ui(pause, "PauseTitle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 78f), new Vector2(520f, 52f));
        pauseTitle.AddComponent(new Text
        {
            Content = "GAME MENU",
            FontSize = 42f,
            Wrap = false,
            RaycastTarget = false,
        });

        for (int row = 1; row <= 3; row++)
        {
            GameObject rowObject = Ui(pause, $"PauseRow{row}", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, 10f - ((row - 1) * 34f)), new Vector2(420f, 26f));
            rowObject.AddComponent(new Text
            {
                Content = string.Empty,
                FontSize = 22f,
                Color = new Vector3(0.85f, 0.9f, 0.95f),
                Wrap = false,
                RaycastTarget = false,
            });
        }

        GameObject pauseFooter = Ui(pause, "PauseFooter", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -120f), new Vector2(560f, 22f));
        pauseFooter.AddComponent(new Text
        {
            Content = string.Empty,
            FontSize = 13f,
            Color = new Vector3(0.5f, 0.58f, 0.66f),
            Wrap = false,
            RaycastTarget = false,
        });

        pause.SetActive(false);

        LootopiaMenu menu = hud.AddComponent(new LootopiaMenu());
        menu.Player = GameObject.GetComponent<LootopiaPlayerController>();

    }

    private static void Bar(GameObject parent, string name, Vector2 offset, Vector3 fillColor, string fillName)
    {
        GameObject background = Ui(parent, name, new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 1f), offset, new Vector2(220f, 18f));
        background.AddComponent(new Image { Color = new Vector3(0.08f, 0.08f, 0.1f), Alpha = 0.7f, RaycastTarget = false });

        GameObject fill = Ui(background, fillName, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
            new Vector2(0f, 0.5f), Vector2.Zero, new Vector2(220f, 18f));
        fill.AddComponent(new Image { Color = fillColor, RaycastTarget = false });
    }

    private static void StormEdge(GameObject parent, string name, Vector2 anchorMin, Vector2 anchorMax,
        Vector2 pivot, Vector2 offset, Vector2 size)
    {
        GameObject edge = Ui(parent, name, anchorMin, anchorMax, pivot, offset, size);
        edge.AddComponent(new Image
        {
            Color = new Vector3(0x78 / 255f, 0xD6 / 255f, 0xE8 / 255f),
            Alpha = 0.8f,
            RaycastTarget = false,
        });
    }

    private static GameObject Ui(GameObject parent, string name, Vector2 anchorMin, Vector2 anchorMax,
        Vector2 pivot, Vector2 offset, Vector2 size)
    {
        GameObject go = Child(name, parent);
        go.AddComponent(new RectTransform
        {
            AnchorMin = anchorMin,
            AnchorMax = anchorMax,
            Pivot = pivot,
            AnchoredPosition = offset,
            SizeDelta = size,
        });
        return go;
    }

    private static GameObject Mountain(GameObject parent, string name, Vector3 position, float radius, float height, Material material)
    {
        GameObject mountain = MeshActor(parent, name, Mesh.CreateCone(radius, height, radialSegments: 24),
            material, position + new Vector3(0f, height / 2f - 1f, 0f));
        AddMeshCollider(mountain);
        return mountain;
    }

    private static void AddMeshCollider(GameObject solid) =>
        solid.AddComponent(new MeshCollider
        {
            SharedMesh = solid.GetComponent<MeshRenderer>()!.Mesh, Convex = true, IsStationary = true,
        });

    private static bool NearMountain(Vector3 spot) =>
        Vector3.Distance(new Vector3(spot.X, 0f, spot.Z), new Vector3(36f, 0f, -32f)) < 15f
        || Vector3.Distance(new Vector3(spot.X, 0f, spot.Z), new Vector3(-40f, 0f, -18f)) < 17f
        || Vector3.Distance(new Vector3(spot.X, 0f, spot.Z), new Vector3(-14f, 0f, 42f)) < 13f;

    private static Vector3 ScatterSpot(Random random)
    {
        float angle = random.NextSingle() * MathF.Tau;
        float radius = 10f + random.NextSingle() * 68f;
        return new Vector3(MathF.Sin(angle) * radius, 0f, MathF.Cos(angle) * radius);
    }

    /// <summary>The island's materials, so a call site names a surface rather than a colour.</summary>
    private sealed record IslandSurfaces(
        Material Ground, Material Rock, Material Snow, Material Trunk, Material Foliage, Material FoliageDark);

    /// <summary>
    /// The island's materials: generated tileable PBR sets on a client, flat colours on a dedicated server.
    /// </summary>
    /// <remarks>
    /// One height field per surface, at 256², generated deterministically at start (docs/procedural-textures.md):
    /// the template ships no textures and the comparison target is textured, so the tile is derived rather than
    /// loaded. A failure is logged and falls back to the flat colours the island had before — decoration must never
    /// be the reason a world does not build.
    /// </remarks>
    private IslandSurfaces BuildSurfaces(bool textured)
    {
        if (!textured)
        {
            return new IslandSurfaces(
                Ground: Solid(new Vector3(0.36f, 0.55f, 0.25f)),
                Rock: Solid(new Vector3(0.48f, 0.45f, 0.4f)),
                Snow: Solid(new Vector3(0.93f, 0.96f, 0.99f)),
                Trunk: Solid(new Vector3(0.35f, 0.22f, 0.12f)),
                Foliage: Solid(new Vector3(0.2f, 0.45f, 0.18f)),
                FoliageDark: Solid(new Vector3(0.16f, 0.36f, 0.15f)));
        }

        try
        {
            // The ground is a 553 m circumference on a 0..1 UV, so its tiling is what makes a tile about 9 m across.
            SurfaceTextureSet foliage = ProceduralTextures.Build(SurfaceRecipe.Foliage);
            Material foliageDark = foliage.ToMaterial(new Vector2(4f, 4f));
            foliageDark.BaseColorFactor = new Vector4(0.72f, 0.78f, 0.70f, 1f);

            return new IslandSurfaces(
                Ground: ProceduralTextures.Build(SurfaceRecipe.Grass).ToMaterial(new Vector2(48f, 48f)),
                Rock: ProceduralTextures.Build(SurfaceRecipe.Rock).ToMaterial(new Vector2(3f, 3f)),
                Snow: ProceduralTextures.Build(SurfaceRecipe.Snow).ToMaterial(new Vector2(4f, 4f)),
                Trunk: ProceduralTextures.Build(SurfaceRecipe.Wood).ToMaterial(new Vector2(3f, 1f)),
                Foliage: foliage.ToMaterial(new Vector2(4f, 4f)),
                FoliageDark: foliageDark);
        }
        catch (Exception exception)
        {
            Log($"Procedural textures skipped: {exception.Message}");
            return BuildSurfaces(textured: false);
        }
    }

    private static Material Solid(Vector3 color) => new(null, string.Empty)
    {
        BaseColorFactor = new Vector4(color, 1f),
        RoughnessFactor = 0.95f,
    };

    private static GameObject MeshActor(GameObject parent, string name, Mesh mesh, Material material, Vector3 position)
    {
        GameObject go = Child(name, parent);
        go.Transform.Position = position;
        go.AddComponent(new MeshRenderer
        {
            Mesh = mesh,
            MeshName = string.Empty,
            Material = material,
        });
        return go;
    }

    private static GameObject Child(string name, GameObject parent)
    {
        GameObject go = new(name);
        go.Transform.Parent = parent.Transform;
        return go;
    }

    private GameObject Root(Scene? scene, string name)
    {
        GameObject go = new(name);
        AddToScene(scene, go);
        return go;
    }

    private void AddToScene(Scene? scene, GameObject go)
    {
        if (scene is not null)
        {
            scene.AddGameObject(go);
        }
        else
        {
            go.Transform.Parent = GameObject!.Transform;
        }
    }
}
