using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Scenes;

/// <summary>
/// Streaming cells (increment 7, docs/render-pipeline.md §4.7): the distance/boundary maths, the load/unload
/// hysteresis band, the per-frame budgets, the impostor swap (visible exactly while the detailed scene is
/// absent and in range), failure retry spacing, and the additive-load rule that a guest scene never dethrones
/// the host. Loads run through a fake loader returning disposable handles, so the tests pin the state machine
/// without Addressables files or a GPU; the production loader is the additive
/// <c>AssetService.LoadSceneAsync</c> the cell defaults to.
/// </summary>
public class StreamingCellTests
{
    private sealed class FakeHandle : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeLoader
    {
        private readonly Dictionary<string, TaskCompletionSource<IDisposable?>> _pending = new();

        public List<string> Started { get; } = [];

        public Func<string, CancellationToken, Task<IDisposable?>> Handler => (address, token) =>
        {
            Started.Add(address);
            var completion = new TaskCompletionSource<IDisposable?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[address] = completion;
            token.Register(() => completion.TrySetCanceled(token));
            return completion.Task;
        };

        public FakeHandle Complete(string address)
        {
            var handle = new FakeHandle();
            _pending[address].SetResult(handle);
            return handle;
        }
    }

    /// <summary>A cell root at <paramref name="position"/> with an impostor child carrying a sprite renderer.</summary>
    private static (GameObject Root, StreamingCell Cell, GameObject ImpostorObject) CellAt(
        string name,
        Vector3 position,
        string address,
        float loadRadius = 100f,
        float unloadRadius = 200f,
        float impostorRadius = 512f)
    {
        var root = new GameObject(name);
        root.Transform.Position = position;

        var impostorObject = new GameObject(name + ".Impostor");
        impostorObject.Transform.Parent = root.Transform;
        var impostor = new SpriteRenderer { TextureName = name + ".ImpostorTexture" };
        impostorObject.AddComponent(impostor);

        var cell = new StreamingCell
        {
            SceneAddress = address,
            Size = new Vector3(10f, 10f, 10f),
            LoadRadius = loadRadius,
            UnloadRadius = unloadRadius,
            ImpostorRadius = impostorRadius,
            Impostor = impostor
        };
        root.AddComponent(cell);
        return (root, cell, impostorObject);
    }

    private static GameObject FocusAt(string name, Vector3 position)
    {
        var focus = new GameObject(name);
        focus.Transform.Position = position;
        return focus;
    }

    /// <summary>Opens the objects as a started host scene (the streaming step only runs in started scenes).</summary>
    private static Scene StartHost(SceneManager scenes, params GameObject[] objects)
    {
        var scene = new Scene("Host.yaml", objects.ToList());
        scenes.OpenScene(scene);
        scenes.Start();
        return scene;
    }

    private static (GameObject Root, StreamingManager Manager) ManagerFor(GameObject? focus, int loads = 1, int unloads = 1)
    {
        var root = new GameObject("Streaming");
        var manager = new StreamingManager
        {
            Focus = focus,
            MaxLoadsPerFrame = loads,
            MaxUnloadsPerFrame = unloads
        };
        root.AddComponent(manager);
        return (root, manager);
    }

    [Fact]
    public void DistanceToIsMeasuredToTheClosestPointOfTheCellBounds()
    {
        var (_, cell, _) = CellAt("Cell", Vector3.Zero, "Cells/Cell.yaml");

        cell.DistanceTo(new Vector3(0f, 0f, 0f)).Should().Be(0f, "the focus is inside the cell");
        cell.DistanceTo(new Vector3(5f, 0f, 0f)).Should().Be(0f, "exactly on the face is still inside");
        cell.DistanceTo(new Vector3(16f, 0f, 0f)).Should().BeApproximately(11f, 1e-5f);
        // Closest point is (5, 5, 0): dx 95, dy 25 → √(95² + 25²) ≈ 98.23.
        cell.DistanceTo(new Vector3(100f, 30f, 0f)).Should().BeApproximately(98.23f, 0.01f);
    }

    [Fact]
    public async Task BoundariesAreInclusiveForLoadAndImpostorAndExclusiveForUnload()
    {
        var (_, cell, _) = CellAt("Cell", Vector3.Zero, "Cells/Cell.yaml",
            loadRadius: 128f, unloadRadius: 192f, impostorRadius: 512f);

        cell.ShouldLoad(128f).Should().BeTrue("exactly at the load radius the finer representation is wanted");
        cell.ShouldLoad(128.1f).Should().BeFalse();
        cell.ShouldShowImpostor(512f).Should().BeTrue("exactly at the impostor radius it still draws");
        cell.ShouldShowImpostor(512.1f).Should().BeFalse();

        // Radii are clamped into a sane ladder: unload never inside load, impostor never inside load.
        cell.UnloadRadius = 10f;
        cell.ImpostorRadius = 10f;
        cell.EffectiveUnloadRadius.Should().Be(128f);
        cell.EffectiveImpostorRadius.Should().Be(128f);

        cell.UnloadRadius = 192f;
        var loader = new FakeLoader();
        cell.BeginLoad(loader.Handler, 0f).Should().BeTrue();
        loader.Complete("Cells/Cell.yaml");
        await cell.PendingLoadTask!;
        cell.Pump(0f);
        cell.State.Should().Be(StreamingCellState.Loaded);

        cell.ShouldUnload(192f).Should().BeFalse("at the unload radius the scene still holds — the hysteresis band");
        cell.ShouldUnload(192.1f).Should().BeTrue();
        cell.ShouldShowImpostor(0f).Should().BeFalse("a loaded detailed scene replaces the impostor everywhere");
    }

    [Fact]
    public async Task StepStartsNearestLoadWithinBudgetThenSwapsImpostorForTheDetailedScene()
    {
        using var scenes = new SceneManager();
        GameObject focus = FocusAt("Focus", Vector3.Zero);
        (GameObject managerRoot, StreamingManager manager) = ManagerFor(focus, loads: 1, unloads: 10);
        var loader = new FakeLoader();
        manager.SceneLoaderOverride = loader.Handler;

        var (nearRoot, near, nearImpostor) = CellAt("Near", new Vector3(60f, 0f, 0f), "Cells/Near.yaml");
        var (farRoot, far, farImpostor) = CellAt("Far", new Vector3(90f, 0f, 0f), "Cells/Far.yaml");
        Scene scene = StartHost(scenes, managerRoot, focus, nearRoot, farRoot);

        SceneStreamingStep.Advance(scene, 0.016f);
        loader.Started.Should().Equal("Cells/Near.yaml"); // one load per frame, nearest first
        near.State.Should().Be(StreamingCellState.Loading);
        nearImpostor.ActiveSelf.Should().BeTrue("the impostor covers the flight");
        farImpostor.ActiveSelf.Should().BeTrue();

        loader.Complete("Cells/Near.yaml");
        await near.PendingLoadTask!;

        SceneStreamingStep.Advance(scene, 0.016f);
        near.State.Should().Be(StreamingCellState.Loaded);
        nearImpostor.ActiveSelf.Should().BeFalse("the detailed scene replaces its impostor in the same step");
        far.State.Should().Be(StreamingCellState.Loading, "the next frame's budget starts the next cell");
        loader.Started.Should().Equal("Cells/Near.yaml", "Cells/Far.yaml");
        farImpostor.ActiveSelf.Should().BeTrue();
    }

    [Fact]
    public async Task LoadedCellHoldsThroughTheHysteresisBandAndUnloadsBeyondTheUnloadRadiusWithinBudget()
    {
        using var scenes = new SceneManager();
        GameObject focus = FocusAt("Focus", Vector3.Zero);
        (GameObject managerRoot, StreamingManager manager) = ManagerFor(focus, loads: 10, unloads: 0);
        var loader = new FakeLoader();
        manager.SceneLoaderOverride = loader.Handler;

        var (cellRoot, cell, impostorObject) = CellAt("Cell", new Vector3(60f, 0f, 0f), "Cells/Cell.yaml",
            loadRadius: 100f, unloadRadius: 200f);
        Scene scene = StartHost(scenes, managerRoot, focus, cellRoot);

        SceneStreamingStep.Advance(scene, 0.016f);
        FakeHandle handle = loader.Complete("Cells/Cell.yaml");
        await cell.PendingLoadTask!;
        SceneStreamingStep.Advance(scene, 0.016f);
        cell.State.Should().Be(StreamingCellState.Loaded);

        // Focus at x=200 → distance 135: past the load radius, inside the unload radius. Nothing changes.
        focus.Transform.Position = new Vector3(200f, 0f, 0f);
        SceneStreamingStep.Advance(scene, 0.016f);
        cell.State.Should().Be(StreamingCellState.Loaded, "the band between the radii is hysteresis, not a trigger");
        handle.Disposed.Should().BeFalse();
        impostorObject.ActiveSelf.Should().BeFalse();

        // Focus at x=300 → distance 235 > 200: unload is wanted, but the budget is 0 this frame.
        focus.Transform.Position = new Vector3(300f, 0f, 0f);
        SceneStreamingStep.Advance(scene, 0.016f);
        cell.State.Should().Be(StreamingCellState.Loaded, "an unload budget of 0 keeps the scene");
        handle.Disposed.Should().BeFalse();

        manager.MaxUnloadsPerFrame = 1;
        SceneStreamingStep.Advance(scene, 0.016f);
        cell.State.Should().Be(StreamingCellState.Unloaded);
        handle.Disposed.Should().BeTrue("releasing the handle unloads the additive scene");
        impostorObject.ActiveSelf.Should().BeTrue("the impostor takes the cell back over in the same step");
        cell.IsImpostorVisible.Should().BeTrue();
    }

    [Fact]
    public void ImpostorDrawsOnlyInsideItsRadiusAndTheSceneStepRunsFromSceneUpdate()
    {
        using var scenes = new SceneManager();
        GameObject focus = FocusAt("Focus", new Vector3(1000f, 0f, 0f));
        (GameObject managerRoot, _) = ManagerFor(focus, loads: 10, unloads: 10);
        var (cellRoot, cell, impostorObject) = CellAt("Cell", Vector3.Zero, "Cells/Cell.yaml",
            loadRadius: 10f, unloadRadius: 20f, impostorRadius: 512f);
        Scene scene = StartHost(scenes, managerRoot, focus, cellRoot);

        // Driven through Scene.Update itself: the step is wired into the frame after LateUpdate.
        scene.Update(0.016f);
        impostorObject.ActiveSelf.Should().BeFalse("995 m out, even the impostor is beyond its radius");
        cell.IsImpostorVisible.Should().BeFalse();
        cell.State.Should().Be(StreamingCellState.Unloaded, "outside the load radius nothing starts");

        focus.Transform.Position = new Vector3(100f, 0f, 0f);
        scene.Update(0.016f);
        impostorObject.ActiveSelf.Should().BeTrue("95 m out is inside the impostor radius but outside the load radius");
        cell.IsImpostorVisible.Should().BeTrue();
        cell.State.Should().Be(StreamingCellState.Unloaded);
    }

    [Fact]
    public async Task FailedLoadWaitsOutTheRetryDelayBeforeTryingAgain()
    {
        using var scenes = new SceneManager();
        GameObject focus = FocusAt("Focus", Vector3.Zero);
        (GameObject managerRoot, StreamingManager manager) = ManagerFor(focus, loads: 10, unloads: 10);
        int attempts = 0;
        var secondAttempt = new TaskCompletionSource<IDisposable?>();
        manager.SceneLoaderOverride = (address, token) =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromException<IDisposable?>(new InvalidOperationException("bundle missing"))
                : secondAttempt.Task;
        };

        var (cellRoot, cell, impostorObject) = CellAt("Cell", new Vector3(60f, 0f, 0f), "Cells/Cell.yaml");
        cell.RetryDelay = 0.5f;
        Scene scene = StartHost(scenes, managerRoot, focus, cellRoot);

        SceneStreamingStep.Advance(scene, 0.1f);
        attempts.Should().Be(1);
        await cell.PendingLoadTask!;

        SceneStreamingStep.Advance(scene, 0.1f);
        cell.State.Should().Be(StreamingCellState.Failed);
        impostorObject.ActiveSelf.Should().BeTrue("a failed cell still shows its impostor");

        SceneStreamingStep.Advance(scene, 0.4f);
        attempts.Should().Be(1, "the retry delay has not elapsed yet");

        SceneStreamingStep.Advance(scene, 0.2f);
        attempts.Should().Be(2, "past the delay the cell tries again");
        cell.State.Should().Be(StreamingCellState.Loading);
    }

    [Fact]
    public void StreamingComponentsRoundTripThroughSceneYaml()
    {
        GameObject focus = FocusAt("Focus", new Vector3(10f, 0f, 0f));
        (GameObject managerRoot, StreamingManager manager) = ManagerFor(focus, loads: 2, unloads: 3);
        var (cellRoot, cell, impostorObject) = CellAt("Cell", new Vector3(100f, 0f, 0f), "Cells/Cell.yaml",
            loadRadius: 64f, unloadRadius: 96f, impostorRadius: 384f);
        cell.RetryDelay = 1.5f;

        string yaml = new SceneSerializer().SerializeSceneToString([focus, managerRoot, cellRoot, impostorObject]);

        var loader = new SceneLoader(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        List<GameObject> loaded = loader.LoadSceneFromYaml(yaml);

        StreamingManager loadedManager = loaded.Select(go => go.GetComponent<StreamingManager>())
            .First(candidate => candidate is not null)!;
        loadedManager.MaxLoadsPerFrame.Should().Be(2);
        loadedManager.MaxUnloadsPerFrame.Should().Be(3);
        loadedManager.Focus.Should().NotBeNull();
        loadedManager.Focus!.Name.Should().Be("Focus");

        StreamingCell loadedCell = loaded.Select(go => go.GetComponent<StreamingCell>())
            .First(candidate => candidate is not null)!;
        loadedCell.SceneAddress.Should().Be("Cells/Cell.yaml");
        loadedCell.Size.Should().Be(new Vector3(10f, 10f, 10f));
        loadedCell.LoadRadius.Should().Be(64f);
        loadedCell.UnloadRadius.Should().Be(96f);
        loadedCell.ImpostorRadius.Should().Be(384f);
        loadedCell.RetryDelay.Should().Be(1.5f);

        GameObject loadedImpostor = loadedCell.GameObject.Transform.Children
            .Single(child => child.GameObject.Name == "Cell.Impostor").GameObject;
        loadedCell.Impostor.Should().NotBeNull("the impostor is the sprite on the cell's child object");
        loadedCell.Impostor!.GameObject.Should().BeSameAs(loadedImpostor);
        loadedImpostor.GetComponent<SpriteRenderer>()!.TextureName.Should().Be("Cell.ImpostorTexture");
    }

    [Fact]
    public async Task AdditiveSceneLoadDoesNotReplaceTheActiveScene()
    {
        using var scenes = new SceneManager { SceneLoader = new SceneLoader(null!) };
        ComponentDeserializer.RegisterFactories(scenes.SceneLoader!, null!);

        var host = new Scene("Host.yaml", [new GameObject("Host")]);
        scenes.OpenScene(host);
        scenes.Start();

        Scene? cellScene = await scenes.LoadSceneFromYamlAsync(
            "Cell.yaml", "GameObjects:\n- Name: CellObject\n", LoadSceneMode.Additive);

        cellScene.Should().NotBeNull();
        cellScene!.IsStarted.Should().BeTrue("additive fragments start with the world");
        scenes.OpenScenes.Should().HaveCount(2);
        scenes.ActiveScene.Should().BeSameAs(host, "a streaming fragment is a guest, not the new world");
        Scene.Active.Should().BeSameAs(host);

        scenes.UnloadScene(cellScene).Should().BeTrue();
        scenes.ActiveScene.Should().BeSameAs(host);
        cellScene.GameObjects.Should().BeEmpty("unloading destroys the fragment's objects");
    }

    [Fact]
    public void CatalogOffersTheStreamingComponents()
    {
        ComponentCatalog.Find("Streaming Manager")!.ComponentType.Should().Be(typeof(StreamingManager));
        ComponentCatalog.Find("Streaming Cell")!.ComponentType.Should().Be(typeof(StreamingCell));
    }
}
