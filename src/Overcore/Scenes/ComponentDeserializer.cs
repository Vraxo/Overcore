using Overcore.Audio;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Rendering.Shadows;
using Overcore.Terrain;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

public static class ComponentDeserializer
{
    public static void EnsureRegistered(SceneLoader sceneLoader, IResourceManager resourceManager)
    {
        RegisterFactories(sceneLoader, resourceManager);
    }

    public static void RegisterFactories(SceneLoader sceneLoader, IResourceManager resourceManager)
    {
        sceneLoader.RegisterComponentFactory("MeshRenderer", props => CreateMeshRendererComponent(props, resourceManager));
        sceneLoader.RegisterComponentFactory("PlayerInput", properties =>
        {
            PlayerInput player = CreateAndPopulateComponent<PlayerInput>(properties);
            if (properties is Dictionary<object, object> data && data.TryGetValue("ActionsGuid", out object? guid))
                player.RestoreAssetGuid(guid?.ToString() ?? "");
            return player;
        });
        sceneLoader.RegisterComponentFactory("InputSystemUIInputModule", CreateAndPopulateComponent<InputSystemUIInputModule>);
        sceneLoader.RegisterComponentFactory("Camera", CreateAndPopulateComponent<Camera>);
        sceneLoader.RegisterComponentFactory("Canvas", CreateAndPopulateComponent<Canvas>);
        sceneLoader.RegisterComponentFactory("RectTransform", CreateAndPopulateComponent<RectTransform>);
        sceneLoader.RegisterComponentFactory("RectMask2D", CreateAndPopulateComponent<RectMask2D>);
        sceneLoader.RegisterComponentFactory("HorizontalLayoutGroup", CreateAndPopulateComponent<HorizontalLayoutGroup>);
        sceneLoader.RegisterComponentFactory("VerticalLayoutGroup", CreateAndPopulateComponent<VerticalLayoutGroup>);
        sceneLoader.RegisterComponentFactory("Image", CreateAndPopulateComponent<Image>);
        sceneLoader.RegisterComponentFactory("Text", CreateAndPopulateComponent<Text>);
        sceneLoader.RegisterComponentFactory("Button", CreateAndPopulateComponent<Button>);
        sceneLoader.RegisterComponentFactory("Toggle", CreateAndPopulateComponent<Toggle>);
        sceneLoader.RegisterComponentFactory("Slider", CreateAndPopulateComponent<Slider>);
        sceneLoader.RegisterComponentFactory("InputField", CreateAndPopulateComponent<InputField>);
        sceneLoader.RegisterComponentFactory("Skybox", props => CreateSkyboxComponent(props, resourceManager));
        sceneLoader.RegisterComponentFactory("ReflectionProbe", props => CreateReflectionProbeComponent(props, resourceManager));
        sceneLoader.RegisterComponentFactory("Light", CreateAndPopulateComponent<Light>);

        // Registered rather than left to a root-level block in the scene file: SceneLoader parses the document as
        // Dictionary<string, List<...>> and looks up "GameObjects", so a sibling mapping would fail the whole load.
        sceneLoader.RegisterComponentFactory("Shadows", props => CreateShadowsComponent(props));
        sceneLoader.RegisterComponentFactory("RigidBody", CreateAndPopulateComponent<RigidBody>);
        sceneLoader.RegisterComponentFactory("CharacterController", CreateAndPopulateComponent<CharacterController>);
        sceneLoader.RegisterComponentFactory("BoxCollider", CreateAndPopulateComponent<BoxCollider>);
        sceneLoader.RegisterComponentFactory("SphereCollider", CreateAndPopulateComponent<SphereCollider>);
        sceneLoader.RegisterComponentFactory("CapsuleCollider", CreateAndPopulateComponent<CapsuleCollider>);
        sceneLoader.RegisterComponentFactory("MeshCollider", props => CreateMeshColliderComponent(props, resourceManager));

        // Joints load as ordinary generic components: their flat fields are primitives, enums and Vector3, and the
        // ConnectedBody reference is resolved by the loader's deferred reference pass (docs/joints.md §1).
        sceneLoader.RegisterComponentFactory("FixedJoint", CreateAndPopulateComponent<FixedJoint>);
        sceneLoader.RegisterComponentFactory("HingeJoint", CreateAndPopulateComponent<HingeJoint>);
        sceneLoader.RegisterComponentFactory("SpringJoint", CreateAndPopulateComponent<SpringJoint>);
        sceneLoader.RegisterComponentFactory("CharacterJoint", CreateAndPopulateComponent<CharacterJoint>);
        sceneLoader.RegisterComponentFactory("ConfigurableJoint", CreateAndPopulateComponent<ConfigurableJoint>);
        sceneLoader.RegisterComponentFactory("LanguageScript", _ => new LanguageScript());
        sceneLoader.RegisterComponentFactory("AudioSource", props => CreateAudioSourceComponent(props, resourceManager));
        sceneLoader.RegisterComponentFactory("AudioListener", CreateAndPopulateComponent<AudioListener>);
        sceneLoader.RegisterComponentFactory("AudioReverbZone", CreateAndPopulateComponent<AudioReverbZone>);
        sceneLoader.RegisterComponentFactory("ParticleSystem", props => CreateParticleSystemComponent(props, resourceManager));
        sceneLoader.RegisterComponentFactory("NavMeshSurface", CreateAndPopulateComponent<NavMeshSurface>);
        sceneLoader.RegisterComponentFactory("NavMeshAgent", CreateAndPopulateComponent<NavMeshAgent>);
        sceneLoader.RegisterComponentFactory("NavMeshObstacle", CreateAndPopulateComponent<NavMeshObstacle>);
        sceneLoader.RegisterComponentFactory("Terrain", props => CreateTerrainComponent(props, resourceManager));

        // The animation layer: these carry references the deferred pass resolves (a clip/controller/avatar by
        // asset guid, a skeleton's bones by object id), so they load as ordinary generic components.
        sceneLoader.RegisterComponentFactory("AnimationPlayer", CreateAndPopulateComponent<AnimationPlayer>);
        sceneLoader.RegisterComponentFactory("Animator", CreateAndPopulateComponent<Animator>);
        sceneLoader.RegisterComponentFactory("SkinnedMesh", CreateAndPopulateComponent<SkinnedMesh>);

        // Streaming cells (docs/render-pipeline.md §4.7) and the sprite impostors they swap to: ordinary
        // generic components whose references (focus object, impostor sprite) the loader's deferred pass
        // resolves. SpriteRenderer needs its factory for the same reason — a cell's impostor is authored with
        // one, and without it the sprite would silently drop out of the loaded scene.
        sceneLoader.RegisterComponentFactory("SpriteRenderer", CreateAndPopulateComponent<SpriteRenderer>);
        sceneLoader.RegisterComponentFactory("StreamingManager", CreateAndPopulateComponent<StreamingManager>);
        sceneLoader.RegisterComponentFactory("StreamingCell", CreateAndPopulateComponent<StreamingCell>);

        RegisterBuiltInScriptFactories(sceneLoader);
    }

    // Every concrete Script type in the engine assembly, discovered once: scenes carry built-in
    // script components by class name (the Lootopia kit, the AI layer), and hosts that load
    // scenes without the native editor's own registration scan — the Engine-based web editor
    // session and the standalone runtime — still need factories for them. Registered only
    // where the name is free, so the explicit factories above and any project script of the
    // same name keep winning.
    private static readonly Type[] s_builtInScriptTypes = DiscoverBuiltInScriptTypes();

    private static void RegisterBuiltInScriptFactories(SceneLoader sceneLoader)
    {
        foreach (Type type in s_builtInScriptTypes)
        {
            sceneLoader.RegisterComponentFactoryIfAbsent(
                type.Name,
                _ => (Component)Activator.CreateInstance(type)!);
        }
    }

    private static Type[] DiscoverBuiltInScriptTypes()
    {
        try
        {
            return typeof(Script).Assembly.GetTypes()
                .Where(IsBuiltInScriptType)
                .ToArray();
        }
        catch (ReflectionTypeLoadException exception)
        {
            // A few types failed to load; register the ones that did rather than none at all.
            Logger.Warning(
                $"[ComponentDeserializer] Some engine types failed to load while scanning for built-in scripts: {exception.Message}");
            return exception.Types
                .OfType<Type>()
                .Where(IsBuiltInScriptType)
                .ToArray();
        }
        catch (Exception exception)
        {
            Logger.Error($"[ComponentDeserializer] Built-in script scan failed: {exception.Message}");
            return [];
        }
    }

    private static bool IsBuiltInScriptType(Type type) =>
        typeof(Script).IsAssignableFrom(type)
        && !type.IsAbstract
        && !type.IsGenericType
        && type != typeof(Script)
        && type.GetConstructor(Type.EmptyTypes) is not null;

    private static MeshRenderer? CreateMeshRendererComponent(object properties, IResourceManager resourceManager)
    {
        if (properties is not Dictionary<object, object> propsDict)
        {
            return null;
        }

        propsDict.TryGetValue("Mesh", out var meshNameObj);
        string? meshName = meshNameObj as string;

        Mesh? mesh = resourceManager.GetMesh(meshName);

        if (mesh is null)
        {
            return null;
        }

        Material material = CreateMaterialFromProperties(propsDict, resourceManager);
        List<Material> materialSlots = [material];
        if (propsDict.TryGetValue("Materials", out object? materialsObject) && materialsObject is List<object> materialList)
        {
            foreach (object materialProperties in materialList)
            {
                if (materialProperties is Dictionary<object, object> materialDictionary)
                    materialSlots.Add(CreateMaterialFromProperties(materialDictionary, resourceManager));
            }
        }

        MeshRenderer renderer = new()
        {
            Mesh = mesh,
            Material = material,
            Materials = materialSlots,
            MeshName = meshName
        };

        // Mesh and Material come from nested blocks that the generic path cannot express, so the rest of the component
        // is populated here. Without this a scene's cast/receive choice would serialise and then be dropped on load —
        // the file would say one thing and the running scene would do another.
        //
        // The two exclusions are not a optimisation: the generic path would overwrite the material just built with a
        // null from a block it cannot parse, and would try to convert a mesh name into a Mesh.
        PopulateComponentProperties(renderer, propsDict, nameof(MeshRenderer.Material), nameof(MeshRenderer.Mesh));
        renderer.LightmapUvData = GetString(propsDict, nameof(MeshRenderer.LightmapUvData), string.Empty);
        if (!string.IsNullOrWhiteSpace(renderer.LightmapUvData))
        {
            if (LightmapUvLayout.TryDecode(renderer.LightmapUvData, mesh.Indices.Length, out Vector2[] uv))
                renderer.Mesh = LightmapUvLayout.Expand(mesh, uv);
            else
            {
                renderer.LightmapUvData = string.Empty;
                Logger.Warning($"[SceneLoader] Ignoring invalid lightmap UV data on '{renderer.MeshName}'.");
            }
        }

        return renderer;
    }

    private static MeshCollider CreateMeshColliderComponent(object properties, IResourceManager resourceManager)
    {
        MeshCollider collider = CreateAndPopulateComponent<MeshCollider>(properties);
        if (properties is not Dictionary<object, object> props)
        {
            return collider;
        }

        string meshName = GetString(props, "Mesh", GetString(props, nameof(MeshCollider.MeshName), collider.MeshName));
        collider.MeshName = meshName;
        if (!string.IsNullOrWhiteSpace(meshName) && resourceManager is not null)
        {
            collider.SharedMesh = resourceManager.GetMesh(meshName);
        }

        return collider;
    }

    private static AudioSource CreateAudioSourceComponent(object properties, IResourceManager resourceManager)
    {
        AudioSource audioSource = new();

        if (properties is not Dictionary<object, object> propsDict)
        {
            return audioSource;
        }

        PopulateComponentProperties(audioSource, propsDict);

        if (propsDict.TryGetValue("ClipName", out var clipNameObj) && clipNameObj is string clipName && !string.IsNullOrEmpty(clipName))
        {
            audioSource.Clip = resourceManager?.GetAudioClip(clipName);
        }

        if (!string.IsNullOrWhiteSpace(audioSource.MixerPath))
        {
            AudioMixer? mixer = AudioMixerAsset.Load(audioSource.MixerPath);
            if (mixer is not null)
            {
                audioSource.OutputAudioMixerGroup = mixer.FindGroup(audioSource.MixerGroupName) ?? mixer.MasterGroup;
            }
        }

        if (!string.IsNullOrWhiteSpace(audioSource.ContainerPath))
        {
            ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(audioSource.ContainerPath);
            if (handle.Load() is AudioRandomContainer container)
            {
                audioSource.RandomContainer = container;
            }
        }

        return audioSource;
    }

    private static ParticleSystem CreateParticleSystemComponent(object properties, IResourceManager resourceManager)
    {
        ParticleSystem ps = new();

        if (properties is not Dictionary<object, object> propsDict)
        {
            return ps;
        }

        PopulateComponentProperties(ps, propsDict, "Bursts");

        if (!string.IsNullOrWhiteSpace(ps.TextureName) && resourceManager is not null)
        {
            ps.Texture = resourceManager.GetTexture(ps.TextureName);
        }

        if (propsDict.TryGetValue("Bursts", out var burstsObj) && burstsObj is List<object> burstList)
        {
            List<ParticleBurst> bursts = [];
            foreach (object item in burstList)
            {
                if (item is Dictionary<object, object> bDict)
                {
                    float time = GetFloat(bDict, "Time", 0f);
                    int minCount = bDict.TryGetValue("MinCount", out var minObj)
                        ? Convert.ToInt32(minObj, CultureInfo.InvariantCulture)
                        : 10;
                    int maxCount = bDict.TryGetValue("MaxCount", out var maxObj)
                        ? Convert.ToInt32(maxObj, CultureInfo.InvariantCulture)
                        : minCount;
                    int cycleCount = bDict.TryGetValue("CycleCount", out var cycObj)
                        ? Convert.ToInt32(cycObj, CultureInfo.InvariantCulture)
                        : 1;
                    float repeatInterval = GetFloat(bDict, "RepeatInterval", 0.01f);
                    float probability = GetFloat(bDict, "Probability", 1f);

                    bursts.Add(new ParticleBurst(time, minCount, maxCount, cycleCount, repeatInterval, probability));
                }
            }

            ps.SetBursts(bursts);
        }

        return ps;
    }

    private static Material CreateMaterialFromProperties(IReadOnlyDictionary<object, object> componentProps, IResourceManager resourceManager)
    {
        _ = componentProps.TryGetValue("Material", out var materialObj);
        var matProps = materialObj as Dictionary<object, object> ?? (Dictionary<object, object>)componentProps;

        _ = matProps.TryGetValue("Texture", out var textureNameObj);
        var textureName = textureNameObj as string ?? "White";
        byte[]? baseColorData = GetByteArray(matProps, "TextureData");
        var texture = baseColorData is { Length: > 0 }
            ? resourceManager.GetTexture(baseColorData, TextureColorSpace.Srgb)
            : resourceManager.GetTexture(textureName);

        var material = new Material(texture, textureName)
        {
            AlphaMode = GetEnum(matProps, "AlphaMode", MaterialAlphaMode.Opaque),
            DoubleSided = GetBool(matProps, "DoubleSided", false),
            TextureTiling = GetVector2(matProps, "TextureTiling", Vector2.One),
            TextureOffset = GetVector2(matProps, "TextureOffset", Vector2.Zero),
            TextureRotation = GetFloat(matProps, "TextureRotation", 0f),
            TextureCoordinate = GetInt(matProps, "TextureCoordinate", 0),
            TextureData = GetByteArray(matProps, "TextureData"),
            MetallicRoughnessTextureData = GetByteArray(matProps, "MetallicRoughnessTextureData"),
            NormalTextureData = GetByteArray(matProps, "NormalTextureData"),
            OcclusionTextureData = GetByteArray(matProps, "OcclusionTextureData"),
            EmissiveTextureData = GetByteArray(matProps, "EmissiveTextureData"),
            MetallicRoughnessTextureTiling = GetVector2(matProps, "MetallicRoughnessTextureTiling", Vector2.One),
            MetallicRoughnessTextureOffset = GetVector2(matProps, "MetallicRoughnessTextureOffset", Vector2.Zero),
            MetallicRoughnessTextureRotation = GetFloat(matProps, "MetallicRoughnessTextureRotation", 0f),
            MetallicRoughnessTextureCoordinate = GetInt(matProps, "MetallicRoughnessTextureCoordinate", 0),
            NormalTextureTiling = GetVector2(matProps, "NormalTextureTiling", Vector2.One),
            NormalTextureOffset = GetVector2(matProps, "NormalTextureOffset", Vector2.Zero),
            NormalTextureRotation = GetFloat(matProps, "NormalTextureRotation", 0f),
            NormalTextureCoordinate = GetInt(matProps, "NormalTextureCoordinate", 0),
            OcclusionTextureTiling = GetVector2(matProps, "OcclusionTextureTiling", Vector2.One),
            OcclusionTextureOffset = GetVector2(matProps, "OcclusionTextureOffset", Vector2.Zero),
            OcclusionTextureRotation = GetFloat(matProps, "OcclusionTextureRotation", 0f),
            OcclusionTextureCoordinate = GetInt(matProps, "OcclusionTextureCoordinate", 0),
            EmissiveTextureTiling = GetVector2(matProps, "EmissiveTextureTiling", Vector2.One),
            EmissiveTextureOffset = GetVector2(matProps, "EmissiveTextureOffset", Vector2.Zero),
            EmissiveTextureRotation = GetFloat(matProps, "EmissiveTextureRotation", 0f),
            EmissiveTextureCoordinate = GetInt(matProps, "EmissiveTextureCoordinate", 0),
            BaseColorFactor = GetVector4(matProps, "BaseColorFactor", Vector4.One),
            MetallicFactor = GetFloat(matProps, "MetallicFactor", 0f),
            RoughnessFactor = GetFloat(matProps, "RoughnessFactor", 0.5f),
            MetallicRoughnessTextureName = GetString(matProps, "MetallicRoughnessTexture", string.Empty),
            NormalTextureName = GetString(matProps, "NormalTexture", string.Empty),
            OcclusionTextureName = GetString(matProps, "OcclusionTexture", string.Empty),
            EmissiveTextureName = GetString(matProps, "EmissiveTexture", string.Empty),
            NormalScale = GetFloat(matProps, "NormalScale", 1f),
            OcclusionStrength = GetFloat(matProps, "OcclusionStrength", 1f),
            EmissiveColor = GetVector3(matProps, "EmissiveColor", Vector3.Zero),
            EmissiveStrength = GetFloat(matProps, "EmissiveStrength", 1f),
            SpecularIntensity = GetFloat(matProps, "SpecularIntensity", 0.5f),
            Shininess = GetFloat(matProps, "Shininess", 32.0f)
        };

        if (matProps.ContainsKey("AlphaCutoff"))
            material.AlphaCutoff = GetFloat(matProps, "AlphaCutoff", material.AlphaCutoff);

        if (material.MetallicRoughnessTextureData is { Length: > 0 } metallicRoughnessData)
            material.MetallicRoughnessTexture = resourceManager.GetTexture(metallicRoughnessData, TextureColorSpace.Linear);
        else if (!string.IsNullOrWhiteSpace(material.MetallicRoughnessTextureName))
            material.MetallicRoughnessTexture = resourceManager.GetTexture(material.MetallicRoughnessTextureName, TextureColorSpace.Linear);
        if (material.NormalTextureData is { Length: > 0 } normalData)
            material.NormalTexture = resourceManager.GetTexture(normalData, TextureColorSpace.Linear);
        else if (!string.IsNullOrWhiteSpace(material.NormalTextureName))
            material.NormalTexture = resourceManager.GetTexture(material.NormalTextureName, TextureColorSpace.Linear);
        if (material.OcclusionTextureData is { Length: > 0 } occlusionData)
            material.OcclusionTexture = resourceManager.GetTexture(occlusionData, TextureColorSpace.Linear);
        else if (!string.IsNullOrWhiteSpace(material.OcclusionTextureName))
            material.OcclusionTexture = resourceManager.GetTexture(material.OcclusionTextureName, TextureColorSpace.Linear);
        if (material.EmissiveTextureData is { Length: > 0 } emissiveData)
            material.EmissiveTexture = resourceManager.GetTexture(emissiveData, TextureColorSpace.Srgb);
        else if (!string.IsNullOrWhiteSpace(material.EmissiveTextureName))
            material.EmissiveTexture = resourceManager.GetTexture(material.EmissiveTextureName, TextureColorSpace.Srgb);

        ReadCustomShader(material, matProps);

        return material;
    }

    /// <summary>
    /// The shader a material names and the values it gives it. A value is a number, a boolean or a list of one to four
    /// numbers, so a hand-written <c>tint: [1, 0.5, 0]</c> and <c>strength: 0.2</c> both load.
    /// </summary>
    private static void ReadCustomShader(Material material, IReadOnlyDictionary<object, object> matProps)
    {
        material.ShaderName = GetString(matProps, "Shader", string.Empty);

        if (matProps.TryGetValue("ShaderParameters", out object? parameters)
            && parameters is IDictionary<object, object> values)
        {
            foreach ((object key, object value) in values)
            {
                if (key is string name && ReadShaderValue(value) is { } components)
                    material.ShaderParameters[name] = components;
                else
                    Logger.Warning($"[Serialization] Shader parameter '{key}' is not a number or a list of up to four.");
            }
        }

        if (matProps.TryGetValue("ShaderTextures", out object? textures) && textures is IDictionary<object, object> names)
        {
            foreach ((object key, object value) in names)
            {
                if (key is string name && value is string texture)
                    material.ShaderTextures[name] = texture;
            }
        }
    }

    private static float[]? ReadShaderValue(object value)
    {
        List<object> items = value as List<object> ?? [value];
        if (items.Count is 0 or > 4)
            return null;

        float[] components = new float[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is string text && bool.TryParse(text, out bool flag))
                components[i] = flag ? 1f : 0f;
            else if (items[i] is string number
                     && float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                components[i] = parsed;
            else if (items[i] is IConvertible convertible and not string)
                components[i] = convertible.ToSingle(CultureInfo.InvariantCulture);
            else
                return null;
        }

        return components;
    }

    private static Skybox? CreateSkyboxComponent(object properties, IResourceManager resourceManager)
    {
        return properties is Dictionary<object, object> propsDict &&
            propsDict.TryGetValue("CubeMap", out var cubemapNameObj) &&
            cubemapNameObj is string cubemapName
            ? resourceManager.GetSkybox(cubemapName)
            : null;
    }

    private static ReflectionProbe? CreateReflectionProbeComponent(object properties, IResourceManager resourceManager)
    {
        ReflectionProbe probe = CreateAndPopulateComponent<ReflectionProbe>(properties);
        if (!string.IsNullOrWhiteSpace(probe.Cubemap))
            probe.SetEnvironment(resourceManager.GetSkybox(probe.Cubemap)?.CubeMapTexture);
        return probe;
    }

    private static global::Overcore.Terrain.Terrain CreateTerrainComponent(object properties, IResourceManager resourceManager)
    {
        global::Overcore.Terrain.Terrain terrain = CreateAndPopulateComponent<global::Overcore.Terrain.Terrain>(properties);
        if (properties is Dictionary<object, object> props && props.ContainsKey("Material"))
            terrain.Material = CreateMaterialFromProperties(props, resourceManager);
        return terrain;
    }

    public static T CreateAndPopulateComponent<T>(object properties) where T : Component, new()
    {
        var component = new T();
        PopulateComponentProperties(component, properties as Dictionary<object, object>);
        return component;
    }

    /// <summary>
    /// A <see cref="Shadows"/> component, with <see cref="Shadows.Cascades"/> applied before
    /// <see cref="Shadows.Splits"/>.
    /// </summary>
    /// <remarks>
    /// The order is not a detail. The <c>Cascades</c> setter re-derives <c>Splits</c> — which is what makes a fresh
    /// instance compare equal to a loaded one — so a hand-tuned split applied first would be overwritten by the count,
    /// and the file would load with the split the author did not choose. The property order in a YAML mapping is
    /// whatever the writer emitted, so the load path states the dependency rather than trusting the file to.
    /// </remarks>
    private static Shadows CreateShadowsComponent(object properties)
    {
        Shadows component = new();

        if (properties is not Dictionary<object, object> propsDict)
        {
            return component;
        }

        PopulateComponentProperties(component, propsDict, nameof(Shadows.Splits));
        PopulateComponentProperties(component, propsDict);

        return component;
    }

    private static void PopulateComponentProperties(
        Component component,
        IReadOnlyDictionary<object, object> propsDict,
        params string[] skip)
    {
        if (propsDict is null)
        {
            return;
        }

        var componentType = component.GetType();
        foreach (var (key, value) in propsDict)
        {
            if (key is not string propName || skip.Contains(propName))
            {
                continue;
            }

            var propertyInfo = componentType.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (propertyInfo is null
                || !IsPropertyDeserializable(propertyInfo)
                || ObjectReferenceResolver.IsReferenceType(propertyInfo.PropertyType))
            {
                continue;
            }

            if (TryConvertValue(value, propertyInfo.PropertyType, out object convertedValue))
            {
                propertyInfo.SetValue(component, convertedValue);
            }
            else
            {
                LogPropertyValueConversionWarning(propName, componentType.Name);
            }
        }
    }

    private static bool IsPropertyDeserializable(PropertyInfo propertyInfo)
    {
        return propertyInfo.CanWrite
            && propertyInfo.GetIndexParameters().Length == 0
            && !propertyInfo.IsDefined(typeof(HideInInspectorAttribute), false);
    }

    internal static bool TryConvertPropertyValue(object yamlValue, Type targetType, out object? convertedValue) =>
        TryConvertValue(yamlValue, targetType, out convertedValue);

    private static bool TryConvertValue(object yamlValue, Type targetType, out object? convertedValue)
    {
        convertedValue = null;
        try
        {
            if (yamlValue is List<object> list)
            {
                return TryConvertFromList(list, targetType, out convertedValue);
            }
            if (targetType == typeof(LayerMask))
            {
                convertedValue = new LayerMask(Convert.ToInt32(yamlValue, CultureInfo.InvariantCulture));
                return true;
            }
            if (targetType.IsEnum)
            {
                convertedValue = Enum.Parse(targetType, yamlValue.ToString()!, true);
                return true;
            }
            convertedValue = Convert.ChangeType(yamlValue, targetType, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryConvertFromList(IReadOnlyList<object> list, Type targetType, out object? convertedValue)
    {
        convertedValue = null;
        if (targetType == typeof(Vector2) && list.Count == 2)
        {
            convertedValue = new Vector2(ToSingle(list[0]), ToSingle(list[1]));
            return true;
        }
        if (targetType == typeof(Vector3) && list.Count == 3)
        {
            convertedValue = new Vector3(ToSingle(list[0]), ToSingle(list[1]), ToSingle(list[2]));
            return true;
        }
        if (targetType == typeof(Vector4) && list.Count == 4)
        {
            convertedValue = new Vector4(ToSingle(list[0]), ToSingle(list[1]), ToSingle(list[2]), ToSingle(list[3]));
            return true;
        }

        // A list of floats, of any length: `Shadows.Splits` is `n - 1` numbers whose count is data rather than a
        // type, so it gets a general conversion rather than a third fixed arity. An empty sequence is a legitimate
        // value here — one cascade has no boundaries — and converts to an empty array.
        if (targetType == typeof(float[]) || targetType == typeof(List<float>))
        {
            float[] numbers = new float[list.Count];

            for (int index = 0; index < list.Count; index++)
            {
                numbers[index] = ToSingle(list[index]);
            }

            convertedValue = targetType == typeof(List<float>) ? new List<float>(numbers) : numbers;
            return true;
        }

        return false;
    }

    private static TEnum GetEnum<TEnum>(IReadOnlyDictionary<object, object> props, string key, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        return props.TryGetValue(key, out var value)
            && value is string text
            && Enum.TryParse(text, ignoreCase: true, out TEnum parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : defaultValue;
    }

    private static string GetString(IReadOnlyDictionary<object, object> props, string key, string defaultValue)
    {
        return props.TryGetValue(key, out var value) && value is string text ? text : defaultValue;
    }

    private static byte[]? GetByteArray(IReadOnlyDictionary<object, object> props, string key)
    {
        if (!props.TryGetValue(key, out object? value) || value is not string encoded || encoded.Length == 0)
            return null;
        try { return Convert.FromBase64String(encoded); }
        catch (FormatException) { return null; }
    }

    private static bool GetBool(IReadOnlyDictionary<object, object> props, string key, bool defaultValue)
    {
        if (!props.TryGetValue(key, out object? value))
            return defaultValue;
        if (value is bool boolean)
            return boolean;
        return value is string text && bool.TryParse(text, out bool parsed) ? parsed : defaultValue;
    }

    private static Vector4 GetVector4(IReadOnlyDictionary<object, object> props, string key, Vector4 defaultValue)
    {
        if (props.TryGetValue(key, out var value) && value is List<object> list && list.Count == 4)
        {
            try { return new Vector4(ToSingle(list[0]), ToSingle(list[1]), ToSingle(list[2]), ToSingle(list[3])); }
            catch { }
        }
        return defaultValue;
    }

    private static Vector2 GetVector2(IReadOnlyDictionary<object, object> props, string key, Vector2 defaultValue)
    {
        if (props.TryGetValue(key, out var value) && value is List<object> list && list.Count == 2)
        {
            try { return new Vector2(ToSingle(list[0]), ToSingle(list[1])); }
            catch { }
        }
        return defaultValue;
    }

    private static Vector3 GetVector3(IReadOnlyDictionary<object, object> props, string key, Vector3 defaultValue)
    {
        if (props.TryGetValue(key, out var value) && value is List<object> list && list.Count == 3)
        {
            try { return new Vector3(ToSingle(list[0]), ToSingle(list[1]), ToSingle(list[2])); }
            catch { }
        }
        return defaultValue;
    }

    private static int GetInt(IReadOnlyDictionary<object, object> props, string key, int defaultValue)
    {
        if (!props.TryGetValue(key, out object? value))
            return defaultValue;
        try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
        catch { return defaultValue; }
    }

    private static float GetFloat(IReadOnlyDictionary<object, object> props, string key, float defaultValue)
    {
        if (!props.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        try
        {
            return ToSingle(value);
        }

        catch { }
        return defaultValue;
    }

    private static float ToSingle(object value)
    {
        return Convert.ToSingle(value, CultureInfo.InvariantCulture);
    }

    private static void LogPropertyValueConversionWarning(string propertyName, string componentName)
    {
        Logger.Warning($"[Deserializer] Warning: Could not set property '{propertyName}' on component '{componentName}'.");
    }
}