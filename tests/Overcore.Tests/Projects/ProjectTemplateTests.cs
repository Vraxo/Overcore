using AwesomeAssertions;
using Overcore.Core;
using Overcore.Networking;
using Overcore.Projects;
using Overcore.Rendering;
using Overcore.Serialization;
using Xunit;

namespace Overcore.Tests.Projects;

public sealed class ProjectTemplateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "overcore-templates", Guid.NewGuid().ToString("N"));

    public ProjectTemplateTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Catalog_OffersBlankAndSampleProjects()
    {
        ProjectTemplateCatalog.Templates.Select(template => template.Id)
            .Should().ContainInOrder(ProjectTemplateCatalog.BlankId,
                ProjectTemplateCatalog.ThreeDStarterId, ProjectTemplateCatalog.UiShowcaseId,
                ProjectTemplateCatalog.LootopiaId);
    }

    [Fact]
    public void CreateFromTemplate_CopiesAndRenamesTheThreeDStarter()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "My First Game",
            ProjectTemplateCatalog.ThreeDStarterId);

        ProjectConfig project = ProjectConfig.Load(projectPath);
        project.Name.Should().Be("My First Game");
        project.StartScene.Should().Be("Scenes/Main.yaml");
        File.Exists(project.StartScenePath).Should().BeTrue();
        File.Exists(Path.Combine(projectPath, "README.md")).Should().BeTrue();
        File.ReadAllText(project.StartScenePath).Should().Contain("Mesh: Cube").And.Contain("Name: Sun");
        ProjectWorkspace.Validate(projectPath).Should().Be(projectPath);
    }

    [Fact]
    public void CreateFromTemplate_CreatesALoadableInteractiveUiShowcase()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "UI Copy",
            ProjectTemplateCatalog.UiShowcaseId);
        ProjectConfig project = ProjectConfig.Load(projectPath);
        string yaml = File.ReadAllText(project.StartScenePath);

        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        List<Overcore.Core.GameObject> objects = loader.LoadSceneFromYaml(yaml);

        objects.Select(gameObject => gameObject.Name).Should().Contain("Canvas");
        objects.SelectMany(gameObject => gameObject.GetComponents<Overcore.Components.Text>())
            .Select(text => text.Content).Should().Contain(text => text.Contains("مرحبا", StringComparison.Ordinal));
        objects.Select(gameObject => gameObject.GetComponent<Overcore.Components.Button>())
            .Should().Contain(button => button != null);
        objects.Select(gameObject => gameObject.GetComponent<Overcore.Components.InputField>())
            .Should().Contain(field => field != null);
        ProjectWorkspace.Validate(projectPath).Should().Be(projectPath);
    }

[Fact]
    public void CreateFromTemplate_CreatesALoadableLootopia()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "Lootopia",
            ProjectTemplateCatalog.LootopiaId);

        ProjectConfig project = ProjectConfig.Load(projectPath);
        File.Exists(project.StartScenePath).Should().BeTrue();
        File.Exists(Path.Combine(projectPath, "README.md")).Should().BeTrue();
        File.Exists(Path.Combine(projectPath, "Assets", "ual-armed.glb")).Should().BeTrue();
        File.Exists(Path.Combine(projectPath, "Assets", "ual-mannequin.glb")).Should().BeTrue(
            "the un-armed build source stays: it is what the armed character is generated from");
        File.Exists(Path.Combine(projectPath, "Assets", "UAL-NOTICE.md")).Should().BeTrue();
        CustomShaderSource grass = CustomShaderSource.Parse(
            File.ReadAllText(Path.Combine(projectPath, "Shaders", "grass.glsl")));
        grass.HasVertex.Should().BeTrue();
        grass.HasSurface.Should().BeTrue();
        grass.Unlit.Should().BeTrue();

        // The rig is an engine component now — the unified template ships no project script.
        File.Exists(Path.Combine(projectPath, "Scripts", "LootopiaRigPrototype.cs")).Should().BeFalse();

        // The scene is one Player carrying the island builder + player controller + rigged
        // avatar; the builder constructs the world, HUD and wiring in code at start, and the
        // avatar imports the mannequin over the builder's capsule (builder behaviour is
        // covered by LootopiaIslandTests, the rig's by LootopiaRiggedAvatarTests).
        string yaml = File.ReadAllText(project.StartScenePath);
        yaml.Should().Contain("Name: Player").And.Contain("LootopiaIslandBuilder:")
            .And.Contain("LootopiaPlayerController:").And.Contain("LootopiaRiggedAvatar:")
            .And.Contain("ModelPath: Assets/ual-armed.glb");

        // And the scene actually loads headlessly: the loader's built-in script factories
        // instantiate the engine components by class name (what the web editor's and the
        // standalone runtime's Play path rely on), with scene properties applied.
        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        List<GameObject> objects = loader.LoadSceneFromYaml(yaml);

        objects.Should().HaveCount(1);
        GameObject player = objects[0];
        player.GetComponent<LootopiaIslandBuilder>().Should().NotBeNull();
        player.GetComponent<LootopiaPlayerController>().Should().NotBeNull();
        LootopiaRiggedAvatar avatar = player.GetComponent<LootopiaRiggedAvatar>()!;
        avatar.Should().NotBeNull();
        avatar.ModelPath.Should().Be("Assets/ual-armed.glb");

        // The scene sizes its own lobby: solo is ten bots offline, and the playlist is the mode line the HUD shows.
        LootopiaIslandBuilder builder = player.GetComponent<LootopiaIslandBuilder>()!;
        builder.Playlist.Should().Be(LootopiaPlaylist.Solo);
        builder.Bots.Should().Be(LootopiaPlaylists.BotCount(LootopiaPlaylist.Solo));

        ProjectWorkspace.Validate(projectPath).Should().Be(projectPath);
    }

    [Fact]
    public void CreateFromTemplate_RefusesOverwriteAndUnknownTemplates()
    {
        string existing = Path.Combine(_root, "Taken");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "original");

        Action overwrite = () => ProjectWorkspace.CreateFromTemplate(_root, "Taken",
            ProjectTemplateCatalog.UiShowcaseId);
        Action unknown = () => ProjectWorkspace.CreateFromTemplate(_root, "Fresh", "not-a-template");

        overwrite.Should().Throw<IOException>();
        unknown.Should().Throw<ArgumentException>();
        File.ReadAllText(Path.Combine(existing, "keep.txt")).Should().Be("original");
        Directory.Exists(Path.Combine(_root, "Fresh")).Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
