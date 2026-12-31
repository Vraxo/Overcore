using System.Numerics;
using System.Reflection;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Serialization;
using Overcore.Utils;

namespace Overcore.Netcode;

/// <summary>What a <see cref="ServerSimulation"/> loads and how fast it runs.</summary>
public sealed class ServerSimulationOptions
{
    /// <summary>The folder holding <c>project.yaml</c>'s scenes and assets.</summary>
    public required string ProjectDirectory { get; init; }

    public string ScenePath { get; init; } = "Scenes/Main.yaml";

    public int TickRate { get; init; } = 60;

    /// <summary>Makes the object a joining player steers. It must carry an <see cref="ICommandDriven"/>.</summary>
    public required Func<int, GameObject> CreatePlayer { get; init; }

    /// <summary>What happens between players each tick, if anything.</summary>
    public IGameRules? Rules { get; init; }
}

/// <summary>
/// The authoritative world: a scene running with no window, advanced one fixed tick at a time, its players steered
/// only by <see cref="PlayerCommand"/>s. Physics, the active scene and the clock are process-wide in Overcore, so
/// run one of these per process.
/// </summary>
public sealed class ServerSimulation : IDisposable
{
    private sealed record Player(GameObject Object, ICommandDriven Pawn, CommandBuffer Commands);

    // Sorted so that every run, and every replay, steps players in the same order.
    private readonly SortedDictionary<int, Player> _players = [];
    private readonly ServerSimulationOptions _options;
    private readonly HeadlessResourceManager _resources = new();
    private readonly SceneManager _scenes;
    private readonly string? _previousProjectRoot;
    private readonly bool _previousRole;
    private readonly bool _previousTerrainPhysics;
    private bool _disposed;

    public ServerSimulation(ServerSimulationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TickRate, 1);
        _options = options;

        _previousRole = RuntimeRole.IsDedicatedServer;
        _previousProjectRoot = ProjectFiles.ProjectRoot;
        _previousTerrainPhysics = global::Overcore.Terrain.TerrainRuntime.PhysicsEnabled;
        RuntimeRole.IsDedicatedServer = true;
        ProjectFiles.ProjectRoot = Path.GetFullPath(options.ProjectDirectory);

        // The dedicated server collides with the same terrain the client renders: generated chunk
        // colliders only enter the physics world while terrain physics is enabled (the client runtime
        // enables it the same way), and the per-tick sync in Step keeps them registered.
        global::Overcore.Terrain.TerrainRuntime.SetPhysicsEnabled(true);

        _scenes = new SceneManager(enableAudioOutput: false);
        try
        {
            Time.Reset();
            _resources.LoadInitialAssets();
            SceneLoader loader = new(_resources);
            _scenes.SceneLoader = loader;
            ComponentDeserializer.RegisterFactories(loader, _resources);
            ScriptableObjectRegistry.RegisterBuiltIns();
            LoadGameScripts(loader, ProjectFiles.ProjectRoot);

            List<GameObject> objects = loader.LoadScene(options.ScenePath);
            if (objects.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Could not load scene '{options.ScenePath}' from '{options.ProjectDirectory}'.");
            }

            foreach (Component component in objects.SelectMany(o => o.Components).Where(c => c is IClientOnly))
            {
                component.Enabled = false;
            }

            _scenes.OpenScene(new Scene(options.ScenePath, objects));
            _scenes.Start();
            _scenes.PhysicsSystem.FixedTimeStep = TickInterval;
        }
        catch
        {
            // The process-wide settings changed above must not outlive a failed load.
            Dispose();
            throw;
        }
    }

    public int TickRate => _options.TickRate;

    public IGameRules? Rules => _options.Rules;

    public float TickInterval => 1f / _options.TickRate;

    /// <summary>The number of ticks simulated.</summary>
    public uint Tick { get; private set; }

    public Scene Scene => _scenes.ActiveScene!;

    public IReadOnlyCollection<int> PlayerIds => _players.Keys;

    /// <summary>Where to write what is simulated, or null not to.</summary>
    public CommandLogWriter? Log { get; set; }

    public GameObject GetPlayer(int playerId) => _players[playerId].Object;

    public ICommandDriven GetPawn(int playerId) => _players[playerId].Pawn;

    /// <summary>The tick of the newest command simulated for a player, or 0 before the first.</summary>
    public uint LastCommandTick(int playerId) => _players[playerId].Commands.LastConsumedTick;

    /// <summary>How many of a player's commands are waiting to be simulated.</summary>
    public int BufferedCommands(int playerId) => _players[playerId].Commands.Count;

    public void AddPlayer(int playerId, Vector3 spawn)
    {
        if (_players.ContainsKey(playerId))
        {
            throw new InvalidOperationException($"Player {playerId} is already in the simulation.");
        }

        GameObject playerObject = _options.CreatePlayer(playerId);
        ICommandDriven pawn = playerObject.Components.OfType<ICommandDriven>().FirstOrDefault()
            ?? throw new InvalidOperationException("A player object needs an ICommandDriven component.");
        playerObject.Transform.Position = spawn;
        Scene.AddGameObject(playerObject);
        _players.Add(playerId, new Player(playerObject, pawn, new CommandBuffer()));
        Log?.Write(new PlayerJoined(playerId, spawn));
    }

    public bool RemovePlayer(int playerId)
    {
        if (!_players.Remove(playerId, out Player? player)) return false;

        Scene.RemoveGameObject(player.Object);
        Log?.Write(new PlayerLeft(playerId));
        return true;
    }

    /// <summary>Queues a player's command for a coming tick.</summary>
    public bool Submit(int playerId, in PlayerCommand command) =>
        _players.TryGetValue(playerId, out Player? player) && player.Commands.Add(command);

    /// <summary>Simulates one tick: each player's next command, then the scene and its physics.</summary>
    public void Step()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Mirror the engine's frame: terrain chunks are appended to the submission list and their
        // colliders synced into the physics world before anything moves, so a pawn settles on the
        // same surface the client draws.
        global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(Scene, Scene.GameObjects);
        global::Overcore.Terrain.TerrainRuntime.SyncDirty();

        foreach ((int id, Player player) in _players)
        {
            PlayerCommand command = player.Commands.Consume();
            Log?.Write(new CommandApplied(id, command));
            player.Pawn.Simulate(command, TickInterval);
        }

        _options.Rules?.AfterPlayers(this, Tick + 1);
        _scenes.Update(TickInterval);

        // Nothing draws here, so draw requests queued by scripts would otherwise pile up forever.
        Graphics.ClearPending();
        Tick++;
        Log?.Write(new TickEnded(Tick, HashState()));
    }

    /// <summary>A hash of the tick count and every player's simulated state.</summary>
    public ulong HashState()
    {
        StateHash hash = default;
        hash.Add(Tick);
        foreach ((int id, Player player) in _players)
        {
            hash.Add(id);
            player.Pawn.HashState(ref hash);
        }

        return hash.Value;
    }

    /// <summary>
    /// Repeats a recorded run in this (fresh) simulation and checks the state after every tick.
    /// </summary>
    /// <returns>The first tick whose state differs, or null when the whole run matches.</returns>
    public uint? Replay(CommandLogReader log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.TickRate != TickRate)
        {
            throw new InvalidOperationException(
                $"The log was recorded at {log.TickRate} Hz; this simulation runs at {TickRate} Hz.");
        }

        foreach (CommandLogEntry entry in log.Read())
        {
            switch (entry)
            {
                case PlayerJoined joined:
                    AddPlayer(joined.PlayerId, joined.Spawn);
                    break;
                case PlayerLeft left:
                    RemovePlayer(left.PlayerId);
                    break;
                case CommandApplied applied:
                    // The buffer is empty before each tick here, so the logged command is the one consumed —
                    // including the ones the server made up for a starved player, which repeat a tick number.
                    ReplaceBuffer(applied.PlayerId, applied.Command);
                    break;
                case TickEnded ended:
                    Step();
                    if (Tick != ended.Tick || HashState() != ended.Hash) return ended.Tick;
                    break;
            }
        }

        return null;
    }

    private void ReplaceBuffer(int playerId, in PlayerCommand command)
    {
        CommandBuffer commands = new();
        commands.Add(command);
        _players[playerId] = _players[playerId] with { Commands = commands };
    }

    private static void LoadGameScripts(SceneLoader loader, string projectRoot)
    {
        string path = Path.Combine(projectRoot, "GameScripts.dll");
        if (!File.Exists(path)) return;

        Assembly assembly = Assembly.LoadFrom(path);
        foreach (Type type in assembly.GetTypes().Where(t => !t.IsAbstract))
        {
            if (typeof(Script).IsAssignableFrom(type))
            {
                loader.RegisterComponentFactory(type.Name, _ => (Component)Activator.CreateInstance(type)!);
            }
            else if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                ScriptableObjectRegistry.Register(type);
            }
        }

        Logger.Info($"[Server] Loaded game scripts from {path}.");
    }

    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _players.Clear();
        _scenes.Dispose();
        _resources.Dispose();
        ProjectFiles.ProjectRoot = _previousProjectRoot;
        RuntimeRole.IsDedicatedServer = _previousRole;
        global::Overcore.Terrain.TerrainRuntime.SetPhysicsEnabled(_previousTerrainPhysics);
    }
}
