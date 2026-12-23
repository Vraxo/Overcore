using Overcore.Rendering.Shadows;
using Overcore.Terrain;
using Overcore.Networking;
using System.Reflection;

namespace Overcore.Components;

/// <summary>
/// The components an editor can add to an object, in the order the Add Component menu shows them.
/// </summary>
/// <remarks>
/// Lives with the components themselves rather than in an editor, because both front ends offer the same
/// list: the ImGui inspector builds its menu from <see cref="BuiltIn"/> and the Photino inspector queues an
/// <c>AddComponentCommand</c> naming one of these entries. Adding an entry here is what makes a component
/// appendable in either window.
/// </remarks>
public static class ComponentCatalog
{
    /// <summary>One menu entry: the name to show and the type it creates.</summary>
    /// <param name="DisplayName">Name in the menu, and the name a command quotes back.</param>
    /// <param name="ComponentType">A concrete <see cref="Component"/> type with a parameterless constructor.</param>
    public sealed record Entry(string DisplayName, Type ComponentType)
    {
        /// <summary>Creates an instance for <see cref="Overcore.Core.GameObject.AddComponent{T}"/>.</summary>
        public Component Create()
        {
            return (Component)Activator.CreateInstance(ComponentType)!;
        }
    }

    /// <summary>The built-in components, in menu order.</summary>
    public static IReadOnlyList<Entry> BuiltIn { get; } =
    [
        new Entry("Player Input", typeof(PlayerInput)),
        new Entry("Network Manager", typeof(NetworkManager)),
        new Entry("Network Object", typeof(NetworkObject)),
        new Entry("Network Transform", typeof(NetworkTransform)),
        new Entry("Lootopia Session", typeof(LootopiaSession)),
        new Entry("Lootopia Remote Avatar", typeof(LootopiaRemoteAvatar)),
        new Entry("Input System UI Input Module", typeof(InputSystemUIInputModule)),
        new Entry("Camera", typeof(Camera)),
        new Entry("Camera Brain", typeof(CameraBrain)),
        new Entry("Virtual Camera", typeof(VirtualCamera)),
        new Entry("Canvas", typeof(Canvas)),
        new Entry("Rect Transform", typeof(RectTransform)),
        new Entry("Rect Mask 2D", typeof(RectMask2D)),
        new Entry("Horizontal Layout Group", typeof(HorizontalLayoutGroup)),
        new Entry("Vertical Layout Group", typeof(VerticalLayoutGroup)),
        new Entry("Image", typeof(Image)),
        new Entry("Text", typeof(Text)),
        new Entry("Button", typeof(Button)),
        new Entry("Toggle", typeof(Toggle)),
        new Entry("Slider", typeof(Slider)),
        new Entry("Input Field", typeof(InputField)),
        new Entry("Light", typeof(Light)),
        new Entry("Scene Fog", typeof(SceneFog)),
        new Entry("Sprite Renderer", typeof(SpriteRenderer)),
        new Entry("Line Beam", typeof(LineBeam)),
        new Entry("Minimap", typeof(Minimap)),
        new Entry("Lootopia Match", typeof(LootopiaMatch)),
        new Entry("Lootopia Effects", typeof(LootopiaEffects)),
        new Entry("Lootopia HUD", typeof(LootopiaHud)),
        new Entry("Pickup", typeof(Pickup)),
        new Entry("Lootopia Storm Wall", typeof(LootopiaStormWall)),
        new Entry("Lootopia Target Dummy", typeof(LootopiaTargetDummy)),
        new Entry("Lootopia Island Builder", typeof(LootopiaIslandBuilder)),
        new Entry("Lootopia Player Controller", typeof(LootopiaPlayerController)),
        new Entry("Lootopia Rigged Avatar", typeof(LootopiaRiggedAvatar)),

        // The scene's shadow settings. Ordering it beside the light is deliberate: a scene has one of these, and it is
        // the counterpart of the light that casts.
        new Entry("Shadows", typeof(Shadows)),

        // The scene's finish (docs/render-pipeline.md §4.5): sits with Shadows because both are scene-scope,
        // first-enabled-wins settings components the renderers resolve before their composite/depth work.
        new Entry("Volume", typeof(Volume)),
        new Entry("Reflection Probe", typeof(ReflectionProbe)),
        new Entry("Rigid Body", typeof(RigidBody)),
        new Entry("Character Controller", typeof(CharacterController)),
        new Entry("Box Collider", typeof(BoxCollider)),
        new Entry("Sphere Collider", typeof(SphereCollider)),
        new Entry("Capsule Collider", typeof(CapsuleCollider)),
        new Entry("Mesh Collider", typeof(MeshCollider)),
        new Entry("Fixed Joint", typeof(FixedJoint)),
        new Entry("Hinge Joint", typeof(HingeJoint)),
        new Entry("Spring Joint", typeof(SpringJoint)),
        new Entry("Character Joint", typeof(CharacterJoint)),
        new Entry("Configurable Joint", typeof(ConfigurableJoint)),
        new Entry("Audio Source", typeof(AudioSource)),
        new Entry("Audio Listener", typeof(AudioListener)),
        new Entry("Audio Reverb Zone", typeof(AudioReverbZone)),
        new Entry("Skinned Mesh", typeof(SkinnedMesh)),
        new Entry("LOD Group", typeof(LODGroup)),
        new Entry("Streaming Manager", typeof(StreamingManager)),
        new Entry("Streaming Cell", typeof(StreamingCell)),
        new Entry("Rig Builder", typeof(RigBuilder)),
        new Entry("Rig", typeof(Rig)),
        new Entry("Two Bone IK Constraint", typeof(TwoBoneIKConstraint)),
        new Entry("Multi Aim Constraint", typeof(MultiAimConstraint)),
        new Entry("Chain IK Constraint", typeof(ChainIKConstraint)),
        new Entry("Particle System", typeof(ParticleSystem)),
        new Entry("Nav Mesh Surface", typeof(NavMeshSurface)),
        new Entry("Nav Mesh Agent", typeof(NavMeshAgent)),
        new Entry("Nav Mesh Obstacle", typeof(NavMeshObstacle)),
        new Entry("AI Controller", typeof(AIController)),
        new Entry("AI Perception", typeof(AIPerception)),
        new Entry("AI Aim Target", typeof(AIAimTarget)),
        new Entry("Terrain", typeof(global::Overcore.Terrain.Terrain))
    ];

    /// <summary>
    /// Menu entries for a project's C# script types, named the way the ImGui inspector names them: a class name
    /// split into words, so <c>PlayerController</c> reads as "Player Controller".
    /// </summary>
    /// <remarks>
    /// These are not in <see cref="BuiltIn"/>, because they only exist once a project's scripts have been
    /// compiled — a catalog cannot know them ahead of time. The entries are otherwise the same thing, so a command
    /// quoted a display name does not care which half of the menu it came from.
    /// </remarks>
    /// <param name="scriptTypes">Types from a compiled project; anything not a concrete script is ignored.</param>
    public static IReadOnlyList<Entry> ForScriptTypes(IEnumerable<Type> scriptTypes)
    {
        ArgumentNullException.ThrowIfNull(scriptTypes);

        return
        [
            .. scriptTypes
                .Where(type => typeof(Script).IsAssignableFrom(type) && !type.IsAbstract)
                .Select(type => new Entry(SplitWords(type.Name), type))
                .OrderBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>Finds an entry by the name the menu shows.</summary>
    /// <param name="displayName">Name as shown, case-sensitive.</param>
    public static Entry? Find(string? displayName)
    {
        return String.IsNullOrWhiteSpace(displayName)
            ? null
            : BuiltIn.FirstOrDefault(entry => String.Equals(entry.DisplayName, displayName, StringComparison.Ordinal));
    }

    /// <summary><c>PlayerController</c> becomes <c>Player Controller</c>.</summary>
    private static string SplitWords(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, "(?<!^)([A-Z])", " $1");
}

/// <summary>
/// The data-asset types an editor can create from the Create menu, Unity's <c>CreateAssetMenu</c>:
/// one entry per concrete <see cref="ScriptableObject"/> subclass, named by its menu path.
/// </summary>
/// <remarks>
/// Lives beside <see cref="ComponentCatalog"/> for the same reason: both front ends build their
/// Create menu from the same list, so a type appears in the same place in either window.
/// </remarks>
public static class ScriptableObjectCatalog
{
    /// <summary>One Create-menu entry: where it appears, what file it starts with, and the type it creates.</summary>
    /// <param name="MenuPath">The menu path, e.g. <c>"Items/Weapon"</c>, or the class name split into words.</param>
    /// <param name="FileName">The file name a new asset starts with, without extension.</param>
    /// <param name="Order">Sort order among entries sharing a folder; lower comes first.</param>
    /// <param name="AssetType">A concrete <see cref="ScriptableObject"/> type with a parameterless constructor.</param>
    public sealed record Entry(string MenuPath, string FileName, int Order, Type AssetType);

    /// <summary>Data assets shipped by the engine, available in every project.</summary>
    public static IReadOnlyList<Entry> BuiltIn { get; } =
    [
        new Entry("Audio/Audio Mixer", "NewAudioMixer", 0, typeof(Overcore.Audio.AudioMixer)),
        new Entry("Audio/Audio Random Container", "NewAudioRandomContainer", 1, typeof(Overcore.Audio.AudioRandomContainer)),
        new Entry("Terrain/Terrain Data", "NewTerrainData", 0, typeof(Overcore.Terrain.TerrainData)),
        new Entry("Rendering/Render Texture", "NewRenderTexture", 0, typeof(Overcore.Rendering.RenderTexture))
    ];

    /// <summary>
    /// Menu entries for a project's data-asset types plus the built-ins, sorted by path then order.
    /// </summary>
    /// <param name="assetTypes">Types from a compiled project; anything not a concrete data asset is ignored.</param>
    public static IReadOnlyList<Entry> ForAssetTypes(IEnumerable<Type> assetTypes)
    {
        ArgumentNullException.ThrowIfNull(assetTypes);

        IEnumerable<Entry> projectEntries = assetTypes
            .Where(type => typeof(ScriptableObject).IsAssignableFrom(type) && !type.IsAbstract)
            .Select(type =>
            {
                Overcore.Attributes.CreateAssetMenuAttribute? menu =
                    type.GetCustomAttribute<Overcore.Attributes.CreateAssetMenuAttribute>();

                string path = !string.IsNullOrWhiteSpace(menu?.MenuName)
                    ? menu!.MenuName
                    : System.Text.RegularExpressions.Regex.Replace(type.Name, "(?<!^)([A-Z])", " $1");
                string fileName = !string.IsNullOrWhiteSpace(menu?.FileName) ? menu!.FileName : $"New{type.Name}";
                int order = menu?.Order ?? 0;

                return new Entry(path, fileName, order, type);
            });

        return
        [
            .. projectEntries
                .Concat(BuiltIn)
                .GroupBy(entry => entry.AssetType)
                .Select(group => group.First())
                .OrderBy(entry => entry.MenuPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Order)
                .ThenBy(entry => entry.AssetType.Name, StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>Finds an entry by its menu path, case-sensitive.</summary>
    /// <param name="menuPath">The path as shown, e.g. <c>"Items/Weapon"</c>.</param>
    /// <param name="assetTypes">The types to search.</param>
    public static Entry? Find(string? menuPath, IEnumerable<Type> assetTypes)
    {
        if (string.IsNullOrWhiteSpace(menuPath))
        {
            return null;
        }

        return ForAssetTypes(assetTypes)
            .FirstOrDefault(entry => String.Equals(entry.MenuPath, menuPath, StringComparison.Ordinal));
    }
}
