using Overcore.Components;
using Overcore.Core;
using Overcore.Navigation;
using Overcore.Rendering;
using Overcore.Rendering.Lighting;
using Overcore.Terrain;
using Overcore.Utils;
using System.Numerics;
using Veldrid;

namespace Overcore.Networking;

/// <summary>
/// Builds the playable Lootopia island around the player object it sits on: the heightfield
/// island (POI pads, graded trails, the scenic road, cottages, meadow, shore) and ocean,
/// deterministic tree/rock scatter, the three Lootopia pickups, the storm wall, match fog, a sun, and the full HUD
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

    private const string TerrainShader = "Shaders/terrain.glsl";
    private const string RoadShader = "Shaders/road.glsl";

    private bool _built;
    private global::Overcore.Terrain.Terrain? _terrain;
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

        // Surfaces before geometry: the shipped terrain splat and prop sets on a client, flat colours on a
        // dedicated server, which draws nothing.
        IslandSurfaces surfaces = BuildSurfaces(textured: !RuntimeRole.IsDedicatedServer);

        // The island itself: Lootopia's height field (POI pads, graded trails, the road bed, rolling
        // meadow, shore and scenery) sampled into the lattice that placement below also reads, so
        // everything sits on the rendered surface.
        _terrain = BuildTerrain(island, surfaces.Terrain);
        MeshActor(island, "Ocean", Mesh.CreatePlane(1600f), surfaces.Ocean,
            new Vector3(0f, LootopiaIsland.SeaLevel, 0f));
        BuildRoad(island, surfaces);
        BuildFences(island, surfaces);
        BuildVegetation(island, surfaces, random);
        BuildCottages(island, surfaces, random);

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
            pickupObject.Transform.Position = new Vector3(spot.X, GroundHeight(spot.X, spot.Z) + 1f, spot.Z);
            Pickup pickup = pickupObject.AddComponent(new Pickup { Kind = kind });
            match?.Pickups.Add(pickup);
        }

        GameObject stormWallObject = Root(scene, "StormWall");
        stormWallObject.AddComponent(new LootopiaStormWall());

        GameObject fogObject = Root(scene, "Fog");
        fogObject.AddComponent(new SceneFog());

        // The painted sky (gradient, sun, cloud deck) and the storm volume the shaders grade the
        // island through; the player controller keeps the storm's eye on the match's shrinking circle.
        GameObject skyObject = Root(scene, "Sky");
        ProceduralSky proceduralSky = skyObject.AddComponent(new ProceduralSky
        {
            CloudTextureName = "Textures/clouds_l.png",
        });

        GameObject stormObject = Root(scene, "Storm");
        stormObject.AddComponent(new SceneStorm { EyeRadius = LootopiaMatch.StormRadiusStart });

        BuildPostProcess(scene);

        GameObject sunObject = Root(scene, "Sun");
        sunObject.Transform.Rotation = QuaternionFromUnitVectors(
            new Vector3(0f, 0f, -1f), -proceduralSky.SunDirection);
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
            dummy.Transform.Position = new Vector3(spot.X, GroundHeight(spot.X, spot.Z), spot.Z);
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

        BuildBots(scene, match);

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
            // The probe block spans the island's middle; the three heights sit above the ground rather than on
            // it, because a probe resting on a surface sees only that surface from below.
            probeObject.Transform.Position = new Vector3(0f, 6f, 0f);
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
    private void BuildBots(Scene? scene, LootopiaMatch? match)
    {
        if (Bots <= 0 || scene is null || match is null || GameObject is null || _terrain is null)
        {
            // A dedicated server has no local player for a bot to hunt, and its matches are other people's.
            return;
        }

        // The bake reads the terrain's generated chunks directly: they live outside the scene graph (the
        // runtime bridge appends them per frame), and only the centre ones are walkable island — the outer
        // chunks are scenery and shore the slope limit would mostly reject anyway.
        List<GameObject> bakeObjects = [];
        Vector3 localCentre = new(LootopiaIsland.WorldSize * 0.5f, 0f, LootopiaIsland.WorldSize * 0.5f);
        foreach (GameObject chunk in _terrain.ChunkObjects)
        {
            MeshRenderer? renderer = chunk.GetComponent<MeshRenderer>();
            if (renderer?.Mesh is not { } mesh)
            {
                continue;
            }

            Vector3 centre = ((mesh.AABB.Min + mesh.AABB.Max) * 0.5f) - localCentre;
            if (MathF.Sqrt((centre.X * centre.X) + (centre.Z * centre.Z)) < 118f)
            {
                bakeObjects.Add(chunk);
            }
        }

        if (bakeObjects.Count == 0)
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
            surface.BuildNavMesh(bakeObjects);
            Log($"Baked navigation for the island ({Bots} bots).");
        }
        catch (Exception exception)
        {
            Log($"Navigation bake skipped, so the island has no bots: {exception.Message}");
            return;
        }

        for (int index = 0; index < Bots; index++)
        {
            Vector3 spawn = LootopiaSpawns.At(index + 1);
            GameObject bot = Root(scene, $"BOT {index + 1}");
            bot.Transform.Position = new Vector3(spawn.X, GroundHeight(spawn.X, spawn.Z), spawn.Z);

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
        (_tuft, _tuftPlacements, _tuftTints) = LootopiaGrass.Build(Seed, static _ => false);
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

    /// <summary>The rendered island surface's height at (x, z) — the same lattice the terrain mesh is built from.</summary>
    private static float GroundHeight(float x, float z) => LootopiaIsland.HeightAt(x, z);

    /// <summary>The rotation that turns <paramref name="from"/> into <paramref name="to"/> (both unit length).</summary>
    private static Quaternion QuaternionFromUnitVectors(Vector3 from, Vector3 to)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.9999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.9999f)
        {
            Vector3 axis = Math.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        Vector3 rotationAxis = Vector3.Normalize(Vector3.Cross(from, to));
        return Quaternion.CreateFromAxisAngle(rotationAxis, MathF.Acos(dot));
    }

    /// <summary>
    /// The heightfield terrain: LootopiaIsland's lattice in a <see cref="TerrainData"/> (corner-origin
    /// local space, heights normalized into the terrain's range), offset so the lattice sits centred on
    /// the island origin. Chunks carry colliders, so the player's capsule settles on the rendered surface.
    /// </summary>
    private global::Overcore.Terrain.Terrain BuildTerrain(GameObject island, Material material)
    {
        GameObject terrainObject = Child("Terrain", island);
        global::Overcore.Terrain.Terrain terrain = terrainObject.AddComponent(new global::Overcore.Terrain.Terrain
        {
            ChunkSize = 64f,
            GenerateCollider = true,
        });

        TerrainData data = new()
        {
            Width = LootopiaIsland.Samples,
            Length = LootopiaIsland.Samples,
            WorldSize = new Vector3(LootopiaIsland.WorldSize, LootopiaIsland.HeightRange, LootopiaIsland.WorldSize),
        };
        float[] grid = LootopiaIsland.HeightGrid;
        float[] normalized = new float[grid.Length];
        for (int i = 0; i < grid.Length; i++)
        {
            normalized[i] = Math.Clamp(
                (grid[i] - LootopiaIsland.HeightOffset) / LootopiaIsland.HeightRange, 0f, 1f);
        }

        data.SetHeights(normalized);
        terrain.TerrainData = data;
        terrain.Material = material;
        terrainObject.Transform.Position = new Vector3(
            -LootopiaIsland.WorldSize * 0.5f, LootopiaIsland.HeightOffset, -LootopiaIsland.WorldSize * 0.5f);
        terrain.Rebuild();
        return terrain;
    }

    /// <summary>The cambered asphalt ribbon, graded into the terrain a couple of centimetres proud of the bed.</summary>
    private void BuildRoad(GameObject island, IslandSurfaces surfaces)
    {
        GameObject road = MeshActor(island, "Road", BuildRoadRibbon(), surfaces.Road, Vector3.Zero);
        road.GetComponent<MeshRenderer>()!.CastShadows = ShadowCastingMode.Off;
    }

    private static Mesh BuildRoadRibbon()
    {
        Vector2[] samples = LootopiaIsland.RoadSamplesAt(480);
        int count = samples.Length;
        const float half = 3.05f;
        const int across = 12;

        float total = 0f;
        for (int i = 0; i < count; i++)
        {
            Vector2 a = samples[i];
            Vector2 b = samples[(i + 1) % count];
            total += Vector2.Distance(a, b);
        }

        // Whole number of dash periods so the loop closes without a jump in the markings.
        float stretch = (MathF.Round(total / 5.6f) * 5.6f) / total;

        Vertex[] vertices = new Vertex[(count + 1) * (across + 1)];
        uint[] indices = new uint[count * across * 6];
        float along = 0f;
        for (int i = 0; i <= count; i++)
        {
            Vector2 prev = samples[(i - 1 + count) % count];
            Vector2 curr = samples[i % count];
            Vector2 next = samples[(i + 1) % count];
            if (i > 0)
            {
                along += Vector2.Distance(curr, prev) * stretch;
            }

            Vector2 tangent = next - prev;
            float tangentLength = tangent.Length();
            float inverse = tangentLength > 0f ? 1f / tangentLength : 1f;
            Vector2 normal2 = new(-tangent.Y * inverse, tangent.X * inverse);

            for (int j = 0; j <= across; j++)
            {
                float lat = -half + ((2f * half * j) / across);
                float x = curr.X + (normal2.X * lat);
                float z = curr.Y + (normal2.Y * lat);
                float camber = 0.034f * Math.Max(0f, 1f - ((lat / 2.7f) * (lat / 2.7f)));
                float y = GroundHeight(x, z) + 0.02f + camber;
                vertices[(i * (across + 1)) + j] = new Vertex(
                    new Vector3(x, y, z),
                    LootopiaIsland.NormalAt(x, z),
                    RgbaFloat.White,
                    new Vector2(lat, along));
            }

            if (i < count)
            {
                for (int j = 0; j < across; j++)
                {
                    uint a = (uint)((i * (across + 1)) + j);
                    uint c = a + (uint)(across + 1);
                    int t = ((i * across) + j) * 6;
                    indices[t] = a;
                    indices[t + 1] = c;
                    indices[t + 2] = a + 1;
                    indices[t + 3] = a + 1;
                    indices[t + 4] = c;
                    indices[t + 5] = c + 1;
                }
            }
        }

        return new Mesh(vertices, indices);
    }

    /// <summary>Split-rail fences along the scenic road's intermittent runs, after roads.ts.</summary>
    private void BuildFences(GameObject island, IslandSurfaces surfaces)
    {
        Vector2[] samples = LootopiaIsland.RoadSamplesAt(240);
        int count = samples.Length;
        Random rng = new(5150);
        Mesh postMesh = Mesh.CreateCylinder(0.055f, 1.52f, radialSegments: 7);
        Mesh railMesh = Mesh.CreateCylinder(0.05f, 1f, radialSegments: 7);
        (int Start, int End)[] runs = [(12, 34), (52, 74), (98, 122), (142, 166), (188, 214)];
        float offset = LootopiaIsland.RoadWidth * 0.84f;

        foreach ((int start, int end) in runs)
        {
            Vector3? previousPoint = null;
            for (int i = start; i <= end; i += 4)
            {
                int index = i % count;
                Vector2 prevSample = samples[(index - 1 + count) % count];
                Vector2 curr = samples[index];
                Vector2 next = samples[(index + 1) % count];
                Vector2 tangent = next - prevSample;
                float tangentLength = tangent.Length() > 0f ? tangent.Length() : 1f;
                Vector2 side = new(-tangent.Y / tangentLength, tangent.X / tangentLength);
                float fx = curr.X + (side.X * offset);
                float fz = curr.Y + (side.Y * offset);

                // Skip posts that clip trails or the snow pond.
                if (LootopiaIsland.TrailDistance(fx, fz) < 2.2f || LootopiaIsland.SnowFactor(fx, fz) > 0.3f)
                {
                    previousPoint = null;
                    continue;
                }

                float fy = GroundHeight(fx, fz);
                float yaw = MathF.Atan2(tangent.X, tangent.Y) + ((rng.NextSingle() - 0.5f) * 0.3f);
                GameObject post = MeshActor(island, "FencePost", postMesh, surfaces.Wood,
                    new Vector3(fx, fy + 0.38f, fz));
                post.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

                Vector3 currentPoint = new(fx, fy, fz);
                if (previousPoint is { } prevPoint)
                {
                    Vector3 delta = currentPoint - prevPoint;
                    float segmentLength = delta.Length();
                    if (segmentLength > 0.5f && segmentLength < 6.5f)
                    {
                        float segmentYaw = MathF.Atan2(delta.X, delta.Z);
                        foreach (float level in new[] { 0.36f, 0.68f, 1.0f })
                        {
                            Vector3 a = prevPoint + new Vector3(0f, level + ((rng.NextSingle() - 0.5f) * 0.09f), 0f);
                            Vector3 b = currentPoint + new Vector3(0f, level + ((rng.NextSingle() - 0.5f) * 0.09f), 0f);
                            Vector3 dir = b - a;
                            float len = dir.Length();
                            dir /= len;
                            // Rails overlap past the posts, staggered to alternating faces.
                            float lateral = (level == 0.68f ? 0.05f : -0.035f) + ((rng.NextSingle() - 0.5f) * 0.02f);
                            Vector3 sideOffset = new(MathF.Cos(segmentYaw) * lateral, 0f, -MathF.Sin(segmentYaw) * lateral);
                            Vector3 centre = a + (dir * (len * 0.5f)) + sideOffset;
                            GameObject rail = MeshActor(island, "FenceRail", railMesh, surfaces.Wood, centre);
                            rail.Transform.Rotation = QuaternionFromUnitVectors(Vector3.UnitY, dir);
                            rail.Transform.Scale = new Vector3(1f, len + 0.32f, 1f);
                        }

                        float midY = (currentPoint.Y + prevPoint.Y) * 0.5f;
                        GameObject colliderObject = Child("FenceCollider", island);
                        colliderObject.Transform.Position = new Vector3(
                            (currentPoint.X + prevPoint.X) * 0.5f, midY, (currentPoint.Z + prevPoint.Z) * 0.5f);
                        colliderObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(
                            Vector3.UnitY, segmentYaw);
                        colliderObject.AddComponent(new BoxCollider
                        {
                            Size = new Vector3(0.28f, 1.15f, segmentLength),
                            Center = new Vector3(0f, 0.475f, 0f),
                            IsStationary = true,
                        });
                    }
                }

                previousPoint = currentPoint;
            }
        }
    }

    /// <summary>
    /// Deterministic scatter: groves follow the woodland field and species the conifer field,
    /// rocks favour steep ground — the ecology masks the splat and the meadow read as well.
    /// </summary>
    private void BuildVegetation(GameObject island, IslandSurfaces surfaces, Random random)
    {
        Mesh oakTrunk = Mesh.CreateCylinder(0.17f, 2.1f, radialSegments: 8);
        Mesh birchTrunk = Mesh.CreateCylinder(0.13f, 2.4f, radialSegments: 8);
        Mesh pineTrunk = Mesh.CreateCylinder(0.15f, 2.8f, radialSegments: 8);
        Mesh canopyBall = Mesh.CreateSphere(1.15f, radialSegments: 10, heightSegments: 7);
        Mesh canopyCone = Mesh.CreateCone(1.3f, 2.2f, radialSegments: 10);
        Mesh[] rockMeshes = [DisplacedRockMesh(11), DisplacedRockMesh(37), DisplacedRockMesh(71)];

        int trees = 0;
        for (int attempt = 0; attempt < 1600 && trees < 150; attempt++)
        {
            float angle = random.NextSingle() * MathF.Tau;
            float radius = MathF.Sqrt(random.NextSingle()) * 112f;
            if (radius < 7f)
            {
                continue;
            }

            float x = MathF.Sin(angle) * radius;
            float z = MathF.Cos(angle) * radius;
            float groundY = GroundHeight(x, z);
            if (groundY < 0.15f || LootopiaIsland.NormalAt(x, z).Y < 0.72f)
            {
                continue;
            }

            float woodland = LootopiaIsland.WoodlandFactor(x, z);
            if (random.NextSingle() > 0.16f + (woodland * 0.84f))
            {
                continue;
            }

            if (LootopiaIsland.RoadDistance(x, z) < 4.3f
                || LootopiaIsland.TrailDistance(x, z) < 1.8f
                || LootopiaIsland.PoiYardFactor(x, z) > 0.35f)
            {
                continue;
            }

            bool snowy = LootopiaIsland.SnowFactor(x, z) > 0.35f;
            bool conifer = snowy || random.NextSingle() < LootopiaIsland.ConiferFactor(x, z);
            GameObject tree = Child("Tree", island);
            tree.Transform.Position = new Vector3(x, groundY - 0.08f, z);
            tree.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);
            float scale = 0.85f + (random.NextSingle() * 0.5f);
            tree.Transform.Scale = new Vector3(scale, scale * (0.9f + (random.NextSingle() * 0.35f)), scale);

            if (conifer)
            {
                GameObject trunkObject = MeshActor(tree, "Trunk", pineTrunk, surfaces.BarkPine, new Vector3(0f, 1.4f, 0f));
                // Only the trunk is solid; the canopy hangs clear of the wayfinding eye line.
                trunkObject.AddComponent(new CapsuleCollider { Radius = 0.16f, Height = 2.6f, IsStationary = true });
                MeshActor(tree, "Canopy", canopyCone, surfaces.FoliageDark, new Vector3(0f, 2.3f, 0f));
                MeshActor(tree, "Canopy", canopyCone, surfaces.FoliageDark, new Vector3(0f, 3.3f, 0f))
                    .Transform.Scale = new Vector3(0.72f, 0.85f, 0.72f);
                MeshActor(tree, "Canopy", canopyCone, surfaces.FoliageDark, new Vector3(0f, 4.2f, 0f))
                    .Transform.Scale = new Vector3(0.45f, 0.7f, 0.45f);
            }
            else
            {
                bool birch = random.NextDouble() < 0.18;
                GameObject trunkObject = MeshActor(tree, "Trunk", birch ? birchTrunk : oakTrunk,
                    birch ? surfaces.BarkBirch : surfaces.BarkOak,
                    new Vector3(0f, birch ? 1.2f : 1.05f, 0f));
                trunkObject.AddComponent(new CapsuleCollider { Radius = 0.17f, Height = 2.2f, IsStationary = true });
                Material leaf = birch || random.NextDouble() < 0.5 ? surfaces.Foliage : surfaces.FoliageDark;
                MeshActor(tree, "Canopy", canopyBall, leaf, new Vector3(0f, 2.7f, 0f));
                MeshActor(tree, "Canopy", canopyBall, leaf, new Vector3(0.65f, 2.2f, 0.3f))
                    .Transform.Scale = new Vector3(0.68f, 0.6f, 0.68f);
            }

            trees++;
        }

        int rocks = 0;
        for (int attempt = 0; attempt < 800 && rocks < 44; attempt++)
        {
            float angle = random.NextSingle() * MathF.Tau;
            float radius = 5f + (MathF.Sqrt(random.NextSingle()) * 145f);
            float x = MathF.Sin(angle) * radius;
            float z = MathF.Cos(angle) * radius;
            float groundY = GroundHeight(x, z);
            if (groundY < -1.2f)
            {
                continue;
            }

            bool steep = LootopiaIsland.NormalAt(x, z).Y < 0.86f;
            if (!steep && random.NextDouble() > 0.3)
            {
                continue;
            }

            if (LootopiaIsland.RoadDistance(x, z) < 3.8f
                || LootopiaIsland.TrailDistance(x, z) < 1.5f
                || LootopiaIsland.PoiYardFactor(x, z) > 0.5f)
            {
                continue;
            }

            float rockScale = 0.5f + (random.NextSingle() * random.NextSingle() * 2.4f);
            GameObject rockObject = MeshActor(island, "Rock", rockMeshes[random.Next(3)], surfaces.Rock,
                new Vector3(x, groundY + (rockScale * 0.22f), z));
            rockObject.Transform.Scale = new Vector3(
                rockScale,
                rockScale * (0.65f + (random.NextSingle() * 0.4f)),
                rockScale * (0.8f + (random.NextSingle() * 0.4f)));
            rockObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);
            AddMeshCollider(rockObject);
            rocks++;
        }
    }

    /// <summary>A sphere crumpled by two sine fields, flat-shaded from its own faces — three variants, shared.</summary>
    private static Mesh DisplacedRockMesh(int seed)
    {
        Mesh source = Mesh.CreateSphere(1f, radialSegments: 11, heightSegments: 8);
        Vertex[] vertices = new Vertex[source.Vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vertex v = source.Vertices[i];
            Vector3 p = v.Position;
            float n = MathF.Sin((p.X * 3.1f) + seed) * MathF.Sin((p.Y * 2.7f) + (seed * 1.7f))
                * MathF.Sin((p.Z * 3.4f) - seed);
            float n2 = MathF.Sin((p.X * 7.3f) - (seed * 0.6f)) * MathF.Sin((p.Z * 6.1f) + seed);
            p *= 1f + (0.26f * n) + (0.1f * n2);
            vertices[i] = new Vertex(p, v.Normal, v.Color, v.TexCoord);
        }

        // Recompute smooth normals from the displaced faces, pointing away from the rock's centre.
        Vector3[] normals = new Vector3[vertices.Length];
        uint[] indices = source.Indices;
        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 a = vertices[indices[i]].Position;
            Vector3 b = vertices[indices[i + 1]].Position;
            Vector3 c = vertices[indices[i + 2]].Position;
            Vector3 face = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(face, (a + b + c) / 3f) < 0f)
            {
                face = -face;
            }

            normals[indices[i]] += face;
            normals[indices[i + 1]] += face;
            normals[indices[i + 2]] += face;
        }

        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 normal = normals[i];
            vertices[i] = new Vertex(
                vertices[i].Position,
                normal.LengthSquared() > 0f ? Vector3.Normalize(normal) : Vector3.UnitY,
                vertices[i].Color,
                vertices[i].TexCoord);
        }

        return new Mesh(vertices, indices);
    }

    /// <summary>The five POI cottages, on their flattened pads, facing the island centre.</summary>
    private void BuildCottages(GameObject island, IslandSurfaces surfaces, Random random)
    {
        Material glass = Solid(new Vector3(0.10f, 0.16f, 0.24f));
        glass.RoughnessFactor = 0.25f;
        Material doorWood = Solid(new Vector3(0.30f, 0.19f, 0.10f));
        foreach (Vector2 center in LootopiaIsland.PoiCenters)
        {
            BuildCottage(island, center, surfaces, glass, doorWood, random);
        }
    }

    private void BuildCottage(
        GameObject island, Vector2 center, IslandSurfaces surfaces, Material glass, Material doorWood, Random random)
    {
        GameObject cottage = Child("Cottage", island);
        cottage.Transform.Position = new Vector3(center.X, GroundHeight(center.X, center.Y) - 0.12f, center.Y);
        float yaw = MathF.Atan2(-center.X, -center.Y) + ((random.NextSingle() - 0.5f) * 0.35f);
        cottage.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        MeshActor(cottage, "Plinth", Mesh.CreateCube(), surfaces.Fieldstone, new Vector3(0f, 0.35f, 0f))
            .Transform.Scale = new Vector3(5.2f, 0.7f, 4.2f);
        MeshActor(cottage, "Walls", Mesh.CreateCube(), surfaces.Paint, new Vector3(0f, 1.8f, 0f))
            .Transform.Scale = new Vector3(4.6f, 2.2f, 3.6f);
        MeshActor(cottage, "Roof", PrismMesh(5.4f, 1.8f, 4.4f), surfaces.Shingles, new Vector3(0f, 2.9f, 0f));
        MeshActor(cottage, "Door", Mesh.CreateCube(), doorWood, new Vector3(0f, 1.6f, 1.82f))
            .Transform.Scale = new Vector3(0.95f, 1.9f, 0.1f);
        foreach (float windowX in new[] { -1.45f, 1.45f })
        {
            MeshActor(cottage, "Window", Mesh.CreateCube(), glass, new Vector3(windowX, 2.0f, 1.82f))
                .Transform.Scale = new Vector3(0.85f, 0.95f, 0.08f);
        }

        MeshActor(cottage, "Window", Mesh.CreateCube(), glass, new Vector3(2.32f, 2.0f, 0f))
            .Transform.Scale = new Vector3(0.08f, 0.95f, 0.85f);
        MeshActor(cottage, "Chimney", Mesh.CreateCube(), surfaces.Fieldstone, new Vector3(1.35f, 4.15f, 0f))
            .Transform.Scale = new Vector3(0.55f, 1.5f, 0.55f);

        // The clutter of a lived-in yard: a barrel and a crate by the door.
        MeshActor(cottage, "Barrel", Mesh.CreateCylinder(0.32f, 0.85f, radialSegments: 10), surfaces.Wood,
            new Vector3(2.9f, 0.55f, 1.5f));
        GameObject crate = MeshActor(cottage, "Crate", Mesh.CreateCube(), surfaces.Wood, new Vector3(-2.9f, 0.45f, 1.3f));
        crate.Transform.Scale = new Vector3(0.75f, 0.75f, 0.75f);
        crate.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);

        cottage.AddComponent(new BoxCollider
        {
            Size = new Vector3(4.6f, 3.6f, 3.6f), Center = new Vector3(0f, 2.2f, 0f), IsStationary = true,
        });
    }

    /// <summary>
    /// A pitched-roof prism: ridge along Z, triangular gables at both ends, flat normals. One
    /// material dresses the whole prism, shingles included.
    /// </summary>
    private static Mesh PrismMesh(float width, float height, float depth)
    {
        float hw = width * 0.5f;
        float hd = depth * 0.5f;
        Vector3 backLeft = new(-hw, 0f, -hd);
        Vector3 backRight = new(hw, 0f, -hd);
        Vector3 backTop = new(0f, height, -hd);
        Vector3 frontLeft = new(-hw, 0f, hd);
        Vector3 frontRight = new(hw, 0f, hd);
        Vector3 frontTop = new(0f, height, hd);

        List<Vertex> vertices = [];
        List<uint> indices = [];

        void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, bool quad)
        {
            Vector3 centre = (a + b + c + (quad ? d : Vector3.Zero)) / (quad ? 4f : 3f);
            Vector3 outward = new(centre.X, centre.Y - (height * 0.4f), centre.Z);
            if (quad && Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0f)
            {
                (b, d) = (d, b);
            }
            else if (!quad && Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0f)
            {
                (b, c) = (c, b);
            }

            Vector3 normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            uint first = (uint)vertices.Count;
            vertices.Add(new Vertex(a, normal, RgbaFloat.White, new Vector2(0f, 0f)));
            vertices.Add(new Vertex(b, normal, RgbaFloat.White, new Vector2(1f, 0f)));
            vertices.Add(new Vertex(c, normal, RgbaFloat.White, new Vector2(1f, 1f)));
            if (quad)
            {
                vertices.Add(new Vertex(d, normal, RgbaFloat.White, new Vector2(0f, 1f)));
                indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            }
            else
            {
                indices.AddRange([first, first + 1, first + 2]);
            }
        }

        Face(backLeft, backTop, frontTop, frontLeft, quad: true);    // left slope
        Face(frontTop, backTop, backRight, frontRight, quad: true);  // right slope
        Face(backLeft, backRight, backTop, default, quad: false);    // back gable
        Face(frontRight, frontLeft, frontTop, default, quad: false); // front gable
        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>
    /// Lootopia's display-referred grade over the island (docs/lootopia-gameplay.md and the browser
    /// build's post): AgX, a touch of bloom on the sun and storm crackle, vibrance with warm
    /// highlights over cool shadows, contrast-adaptive sharpening, and GTAO to seat the dressing.
    /// </summary>
    private void BuildPostProcess(Scene? scene)
    {
        GameObject postObject = Root(scene, "PostProcess");
        postObject.AddComponent(new Volume
        {
            TonemapperOverride = true,
            Tonemapper = TonemapperMode.AgX,
            ExposureOverride = true,
            Exposure = 1.1f,
            BloomThresholdOverride = true,
            BloomThreshold = 1.15f,
            BloomIntensityOverride = true,
            BloomIntensity = 0.16f,
            ContrastOverride = true,
            Contrast = 1.22f,
            VibranceOverride = true,
            Vibrance = 0.42f,
            SharpnessOverride = true,
            Sharpness = 0.34f,
            SplitToneOverride = true,
            ShadowTint = new Vector3(0.90f, 0.97f, 1.08f),
            HighlightTint = new Vector3(1.08f, 1.0f, 0.88f),
            AmbientOcclusionOverride = true,
            AmbientOcclusion = 0.6f,
            VignetteOverride = true,
            VignetteIntensity = 0.18f,
            VignetteSmoothness = 0.5f,
        });
    }

    private static void AddMeshCollider(GameObject solid) =>
        solid.AddComponent(new MeshCollider
        {
            SharedMesh = solid.GetComponent<MeshRenderer>()!.Mesh, Convex = true, IsStationary = true,
        });

    /// <summary>The island's materials, so a call site names a surface rather than a colour.</summary>
    private sealed record IslandSurfaces(
        Material Terrain, Material Road, Material Ocean,
        Material BarkOak, Material BarkBirch, Material BarkPine,
        Material Foliage, Material FoliageDark, Material Rock,
        Material Wood, Material Shingles, Material Paint, Material Fieldstone);

    private static Material OceanMaterial() => new(null, string.Empty)
    {
        BaseColorFactor = new Vector4(0.16f, 0.38f, 0.62f, 0.88f),
        AlphaMode = MaterialAlphaMode.Blend,
        RoughnessFactor = 0.18f,
    };

    /// <summary>
    /// The island's materials by shipped texture name on a client (the template's Textures folder,
    /// atlas-packed for the terrain), flat colours on a dedicated server, which draws nothing.
    /// </summary>
    /// <remarks>
    /// A shipped set is albedo JPG + normal PNG + ORM PNG (R occlusion, G roughness, B height).
    /// The engine's metallic-roughness slot reads G as roughness and multiplies B by the metallic
    /// factor, so with <see cref="Material.MetallicFactor"/> at zero the height in B never shines.
    /// </remarks>
    private IslandSurfaces BuildSurfaces(bool textured)
    {
        if (!textured)
        {
            return new IslandSurfaces(
                Terrain: Solid(new Vector3(0.36f, 0.55f, 0.25f)),
                Road: Solid(new Vector3(0.16f, 0.16f, 0.17f)),
                Ocean: OceanMaterial(),
                BarkOak: Solid(new Vector3(0.35f, 0.22f, 0.12f)),
                BarkBirch: Solid(new Vector3(0.82f, 0.80f, 0.75f)),
                BarkPine: Solid(new Vector3(0.30f, 0.19f, 0.11f)),
                Foliage: Solid(new Vector3(0.20f, 0.45f, 0.18f)),
                FoliageDark: Solid(new Vector3(0.13f, 0.32f, 0.13f)),
                Rock: Solid(new Vector3(0.48f, 0.45f, 0.40f)),
                Wood: Solid(new Vector3(0.45f, 0.32f, 0.18f)),
                Shingles: Solid(new Vector3(0.38f, 0.24f, 0.16f)),
                Paint: Solid(new Vector3(0.88f, 0.84f, 0.74f)),
                Fieldstone: Solid(new Vector3(0.55f, 0.52f, 0.48f)));
        }

        Material terrain = new(null, string.Empty) { ShaderName = TerrainShader, RoughnessFactor = 1f };
        terrain.SetShaderTexture("terrainAlbedo", "Textures/terrain_albedo.jpg");
        terrain.SetShaderTexture("terrainNormal", "Textures/terrain_normal.png");
        terrain.SetShaderTexture("terrainOrm", "Textures/terrain_orm.png");
        terrain.SetShaderTexture("terrainControl", "Textures/terrain_control.png");

        Material road = new(null, string.Empty)
        {
            ShaderName = RoadShader,
            AlphaMode = MaterialAlphaMode.Mask,
            DoubleSided = true,
        };
        road.SetShaderTexture("roadAlbedo", "Textures/asphalt_a.jpg");
        road.SetShaderTexture("roadNormal", "Textures/asphalt_n.png");
        road.SetShaderTexture("roadOrm", "Textures/asphalt_r.png");

        Material foliageDark = Textured("foliage", new Vector2(2f, 2f));
        foliageDark.BaseColorFactor = new Vector4(0.62f, 0.72f, 0.58f, 1f);

        return new IslandSurfaces(
            Terrain: terrain,
            Road: road,
            Ocean: OceanMaterial(),
            BarkOak: Textured("bark_oak", new Vector2(2f, 1f)),
            BarkBirch: Textured("bark_birch", new Vector2(2f, 1f)),
            BarkPine: Textured("bark_pine", new Vector2(2f, 1f)),
            Foliage: Textured("foliage", new Vector2(2f, 2f)),
            FoliageDark: foliageDark,
            Rock: Textured("rock", new Vector2(2f, 2f)),
            Wood: Textured("wood", new Vector2(1f, 1f)),
            Shingles: Textured("shingles", new Vector2(3f, 3f)),
            Paint: Textured("paint", new Vector2(2f, 1f)),
            Fieldstone: Textured("fieldstone", new Vector2(2f, 1f)));
    }

    /// <summary>One shipped PBR set (albedo/normal/ORM) by asset name, tiled by the call site's judgement.</summary>
    private static Material Textured(string name, Vector2 tiling) => new(null, string.Empty)
    {
        TextureName = $"Textures/{name}_a.jpg",
        NormalTextureName = $"Textures/{name}_n.png",
        MetallicRoughnessTextureName = $"Textures/{name}_r.png",
        OcclusionTextureName = $"Textures/{name}_r.png",
        TextureTiling = tiling,
        NormalTextureTiling = tiling,
        MetallicRoughnessTextureTiling = tiling,
        OcclusionTextureTiling = tiling,
        MetallicFactor = 0f,
        RoughnessFactor = 1f,
    };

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
