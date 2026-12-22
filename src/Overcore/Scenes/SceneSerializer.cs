using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Shadows;
using Overcore.Utils;
using System.Numerics;
using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Overcore.Serialization;

public class SceneSerializer
{
    private readonly ISerializer _serializer;

    public SceneSerializer()
    {
        _serializer = new SerializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .WithTypeConverter(new Vector3YamlTypeConverter())
            .WithTypeConverter(new Vector2YamlTypeConverter())
            .WithTypeConverter(new Vector4YamlTypeConverter())
            .Build();
    }

    /// <summary>Writes one subtree as a prefab asset. See <see cref="SavePrefab(IEnumerable{GameObject}, string)"/>.</summary>
    /// <param name="rootGo">The subtree's root.</param>
    /// <param name="filePath">Where the asset is written.</param>
    /// <returns>The written objects, root first.</returns>
    public List<GameObject> SavePrefab(GameObject rootGo, string filePath) =>
        SavePrefab([rootGo], filePath);

    /// <summary>
    /// Writes objects as a prefab asset and stamps every one of them with its link to it. File ids are
    /// stable: an object already linked to this asset keeps its id for ever, and only objects new to the
    /// asset are numbered — so applying an override never renumbers the asset out from under an instance.
    /// </summary>
    /// <param name="roots">The subtrees to write; a prefab usually has exactly one.</param>
    /// <param name="filePath">Where the asset is written.</param>
    /// <returns>The written objects, roots first, in the file's order.</returns>
    public List<GameObject> SavePrefab(IEnumerable<GameObject> roots, string filePath)
    {
        List<GameObject> hierarchy = [];

        foreach (GameObject rootGo in roots)
        {
            GetHierarchy(rootGo, hierarchy);
        }

        string guid = AssetMeta.GetOrCreate(filePath);
        Dictionary<GameObject, int> fileIds = [];
        HashSet<int> taken = [];

        // Ids the asset already gave out are kept; a second object claiming the same one is treated as new.
        foreach (GameObject gameObject in hierarchy)
        {
            if (gameObject.PrefabSource is { } source
                && source.AssetGuid == guid
                && source.FileId > 0
                && taken.Add(source.FileId))
            {
                fileIds[gameObject] = source.FileId;
            }
        }

        int next = 1;

        foreach (GameObject gameObject in hierarchy)
        {
            if (!fileIds.ContainsKey(gameObject))
            {
                while (!taken.Add(next))
                {
                    next++;
                }

                fileIds[gameObject] = next;
            }
        }

        List<Dictionary<string, object>> gameObjectsData = [];

        foreach (GameObject gameObject in hierarchy)
        {
            gameObject.PrefabSource = new PrefabSource(guid, fileIds[gameObject]);

            Dictionary<string, object> goData = new()
            {
                ["Id"] = gameObject.Id.ToString(),
                ["Name"] = gameObject.Name,
                ["File"] = fileIds[gameObject]
            };

            // Only save parent if it's part of the prefab hierarchy
            if (gameObject.Transform.Parent is not null && hierarchy.Contains(gameObject.Transform.Parent.GameObject))
            {
                goData["Parent"] = gameObject.Transform.Parent.GameObject.Id.ToString();
            }

            Dictionary<string, object> componentsData = SerializeGameObjectComponents(gameObject, fileIds);
            goData["Components"] = componentsData;
            gameObjectsData.Add(goData);
        }

        Dictionary<string, object> root = new()
        {
            ["GameObjects"] = gameObjectsData
        };

        string yaml = _serializer.Serialize(root);
        File.WriteAllText(filePath, yaml);

        return hierarchy;
    }

    public void SaveScene(IEnumerable<GameObject> gameObjects, string filePath)
    {
        string yaml = SerializeSceneToString(gameObjects);
        File.WriteAllText(filePath, yaml);
    }

    public string SerializeSceneToString(IEnumerable<GameObject> gameObjects)
    {
        List<Dictionary<string, object>> gameObjectsData = [];

        foreach (GameObject gameObject in gameObjects)
        {
            Dictionary<string, object> goData = new()
            {
                ["Id"] = gameObject.Id.ToString(),
                ["Name"] = gameObject.Name
            };

            if (gameObject.Transform.Parent is not null)
            {
                goData["Parent"] = gameObject.Transform.Parent.GameObject.Id.ToString();
            }

            // An object of a prefab instance says where in which asset it lives, so the link survives a save.
            if (gameObject.PrefabSource is { } source)
            {
                goData["Prefab"] = new Dictionary<string, object>
                {
                    ["Asset"] = source.AssetGuid,
                    ["File"] = source.FileId
                };
            }

            Dictionary<string, object> componentsData = SerializeGameObjectComponents(gameObject);
            goData["Components"] = componentsData;
            gameObjectsData.Add(goData);
        }

        Dictionary<string, object> root = new()
        {
            ["GameObjects"] = gameObjectsData
        };

        return _serializer.Serialize(root);
    }

    private static Dictionary<string, object> SerializeGameObjectComponents(
        GameObject gameObject,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null)
    {
        Dictionary<string, object> componentsData = [];

        Dictionary<string, object> transformData = new()
        {
            ["Position"] = gameObject.Transform.Position
        };

        Vector3 eulerDegrees = EngineMath.ToEulerAngles(gameObject.Transform.Rotation) * (180.0f / MathF.PI);
        transformData["Rotation"] = eulerDegrees;
        transformData["Scale"] = gameObject.Transform.Scale;
        componentsData["Transform"] = transformData;

        foreach (Component component in gameObject.Components)
        {
            // The editor controller should not be serialized.
            if (component.GetType().Name == "EditorController")
            {
                continue;
            }

            Dictionary<string, object> data = component switch
            {
                // MeshRenderer requires special handling for its nested Material object.
                MeshRenderer mr => SerializeMeshRenderer(mr),

                // MeshCollider quotes its mesh by asset key under Unity's familiar `Mesh` field; the runtime mesh and
                // native cooking data never enter YAML.
                MeshCollider meshCollider => SerializeMeshCollider(meshCollider, prefabLocalIds),

                // Named properties rather than reflection, and only the script's own: the editor's hold on it
                // (Script.IsSuspended) is never written, so it cannot disable the script in a saved scene or a
                // play-mode snapshot. The author's toggle is written below, with everyone else's.
                LanguageScript languageScript => new Dictionary<string, object>
                {
                    [nameof(LanguageScript.Language)] = languageScript.Language,
                    [nameof(LanguageScript.SourcePath)] = languageScript.SourcePath
                },

                // A list, which is the one shape the generic path cannot compare: its "does this differ from a fresh
                // instance" test is object.Equals, and a float[] is compared by reference, so a clean list would be
                // written on every save and a hand edit would be written indistinguishably from a default.
                Overcore.Rendering.Shadows.Shadows shadows => SerializeShadows(shadows, prefabLocalIds),

                ParticleSystem particleSystem => SerializeParticleSystem(particleSystem, prefabLocalIds),

                // Its material is written as one block, the way a MeshRenderer writes one.
                global::Overcore.Terrain.Terrain terrain => SerializeTerrain(terrain, prefabLocalIds),

                // All other components can be serialized generically using reflection.
                _ => SerializeComponentProperties(component, prefabLocalIds)
            };

            if (component is PlayerInput player && player.CaptureAssetGuid() is { Length: > 0 } actionsGuid)
            {
                data[nameof(PlayerInput.ActionsGuid)] = actionsGuid;
                data[nameof(PlayerInput.ActionsPath)] = player.ActionsPath;
            }

            // The loader reads the enable toggle back for every component, whatever its factory (SceneLoader),
            // so it is written here once for all of them. Like every other default, "on" is left out.
            if (!component.Enabled)
            {
                data["Enabled"] = false;
            }

            componentsData[component.GetType().Name] = data;
        }
        return componentsData;
    }

    /// <summary>
    /// A <see cref="Shadows"/> component: the scalars, and its split list only when a hand edit has made it differ
    /// from the one <see cref="Shadows.Cascades"/> derives.
    /// </summary>
    /// <remarks>
    /// <see cref="Shadows.Splits"/> is written as a plain float array, which the YAML serializer turns into a flow
    /// sequence, and `ComponentDeserializer.TryConvertFromList` converts a YAML sequence of numbers into a `float[]`
    /// on the way back in. What it must not do is write the list unconditionally: every derived list would then appear
    /// in every scene file, which makes a default look like a decision and hides the one case the list exists for.
    /// </remarks>
    private static Dictionary<string, object> SerializeShadows(
        Overcore.Rendering.Shadows.Shadows shadows,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null)
    {
        Dictionary<string, object> data = SerializeComponentProperties(shadows, prefabLocalIds);

        float[] derived = CascadeSplits.Derive(shadows.Cascades);
        float[] stored = shadows.Splits;

        bool same = stored is not null
            && stored.Length == derived.Length
            && stored.SequenceEqual(derived);

        if (same || stored is null || stored.Length == 0)
        {
            // A one-cascade component has no boundaries to record, so its (empty) list says nothing either.
            data.Remove(nameof(Shadows.Splits));
        }
        else
        {
            data[nameof(Shadows.Splits)] = stored;
        }

        return data;
    }

    private static Dictionary<string, object> SerializeParticleSystem(
        ParticleSystem ps,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null)
    {
        Dictionary<string, object> data = SerializeComponentProperties(ps, prefabLocalIds);

        if (ps.Bursts.Count > 0)
        {
            List<Dictionary<string, object>> burstsData = [];
            foreach (ParticleBurst b in ps.Bursts)
            {
                burstsData.Add(new Dictionary<string, object>
                {
                    ["Time"] = b.Time,
                    ["MinCount"] = b.MinCount,
                    ["MaxCount"] = b.MaxCount,
                    ["CycleCount"] = b.CycleCount,
                    ["RepeatInterval"] = b.RepeatInterval,
                    ["Probability"] = b.Probability
                });
            }

            data["Bursts"] = burstsData;
        }

        return data;
    }

    private static Dictionary<string, object> SerializeMeshCollider(
        MeshCollider collider,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds)
    {
        Dictionary<string, object> data = SerializeComponentProperties(collider, prefabLocalIds);
        data.Remove(nameof(MeshCollider.MeshName));
        if (!string.IsNullOrWhiteSpace(collider.MeshName))
        {
            data["Mesh"] = collider.MeshName;
        }

        return data;
    }

    /// <summary>
    /// A terrain's own settings, then its material. The inspector's material fields are views of that block and are
    /// not written a second time.
    /// </summary>
    private static Dictionary<string, object> SerializeTerrain(
        global::Overcore.Terrain.Terrain terrain,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds)
    {
        Dictionary<string, object> data = SerializeComponentProperties(terrain, prefabLocalIds);
        foreach (string view in global::Overcore.Terrain.Terrain.MaterialViewNames)
            data.Remove(view);

        // An untouched material says only that it is white, and is left out like any other default.
        Dictionary<string, object> material = SerializeMaterial(terrain.Material);
        if (material.Count > 1 || terrain.Material.TextureName != "White")
            data["Material"] = material;

        return data;
    }

    private static Dictionary<string, object> SerializeMeshRenderer(MeshRenderer mr)
    {
        Dictionary<string, object> meshRendererData = new() { ["Mesh"] = mr.MeshName };
        meshRendererData["Material"] = SerializeMaterial(mr.Material);

        // The first slot stays under the original key for old scenes; subsequent slots are appended in primitive order.
        if (mr.Materials.Count > 1)
        {
            List<Dictionary<string, object>> additionalMaterials = mr.Materials.Skip(1)
                .Select(SerializeMaterial)
                .ToList();
            meshRendererData["Materials"] = additionalMaterials;
        }

        if (mr.CastShadows != ShadowCastingMode.On)
            meshRendererData["CastShadows"] = mr.CastShadows;

        if (!mr.ReceiveShadows)
            meshRendererData["ReceiveShadows"] = false;
        if (mr.LightmapStatic)
            meshRendererData[nameof(MeshRenderer.LightmapStatic)] = true;
        if (mr.LightmapRealtime)
            meshRendererData[nameof(MeshRenderer.LightmapRealtime)] = true;
        if (!string.IsNullOrWhiteSpace(mr.LightmapTextureName))
            meshRendererData[nameof(MeshRenderer.LightmapTextureName)] = mr.LightmapTextureName;
        if (!string.IsNullOrWhiteSpace(mr.LightmapUvData))
            meshRendererData[nameof(MeshRenderer.LightmapUvData)] = mr.LightmapUvData;

        return meshRendererData;
    }

    private static Dictionary<string, object> SerializeMaterial(Material material)
    {
        Dictionary<string, object> data = new() { ["Texture"] = material.TextureName };

        AddEncodedImage(data, "TextureData", material.TextureData);
        AddEncodedImage(data, "MetallicRoughnessTextureData", material.MetallicRoughnessTextureData);
        AddEncodedImage(data, "NormalTextureData", material.NormalTextureData);
        AddEncodedImage(data, "OcclusionTextureData", material.OcclusionTextureData);
        AddEncodedImage(data, "EmissiveTextureData", material.EmissiveTextureData);

        if (material.AlphaMode != MaterialAlphaMode.Opaque)
            data["AlphaMode"] = material.AlphaMode;
        if (material.DoubleSided)
            data["DoubleSided"] = true;
        if (material.BaseColorFactor != Vector4.One)
            data["BaseColorFactor"] = material.BaseColorFactor;
        if (Math.Abs(material.MetallicFactor) > 0.001f)
            data["MetallicFactor"] = material.MetallicFactor;
        if (Math.Abs(material.RoughnessFactor - 0.5f) > 0.001f)
            data["RoughnessFactor"] = material.RoughnessFactor;
        if (!string.IsNullOrWhiteSpace(material.MetallicRoughnessTextureName))
            data["MetallicRoughnessTexture"] = material.MetallicRoughnessTextureName;
        if (!string.IsNullOrWhiteSpace(material.NormalTextureName))
            data["NormalTexture"] = material.NormalTextureName;
        if (!string.IsNullOrWhiteSpace(material.OcclusionTextureName))
            data["OcclusionTexture"] = material.OcclusionTextureName;
        if (!string.IsNullOrWhiteSpace(material.EmissiveTextureName))
            data["EmissiveTexture"] = material.EmissiveTextureName;
        if (Math.Abs(material.NormalScale - 1f) > 0.001f)
            data["NormalScale"] = material.NormalScale;
        if (Math.Abs(material.OcclusionStrength - 1f) > 0.001f)
            data["OcclusionStrength"] = material.OcclusionStrength;
        if (material.TextureTiling != Vector2.One)
            data["TextureTiling"] = material.TextureTiling;
        if (material.TextureOffset != Vector2.Zero)
            data["TextureOffset"] = material.TextureOffset;
        if (Math.Abs(material.TextureRotation) > 0.001f)
            data["TextureRotation"] = material.TextureRotation;
        if (material.TextureCoordinate != 0)
            data["TextureCoordinate"] = material.TextureCoordinate;
        AddTextureTransform(data, "MetallicRoughnessTexture", material.MetallicRoughnessTextureTiling,
            material.MetallicRoughnessTextureOffset, material.MetallicRoughnessTextureRotation, material.MetallicRoughnessTextureCoordinate);
        AddTextureTransform(data, "NormalTexture", material.NormalTextureTiling,
            material.NormalTextureOffset, material.NormalTextureRotation, material.NormalTextureCoordinate);
        AddTextureTransform(data, "OcclusionTexture", material.OcclusionTextureTiling,
            material.OcclusionTextureOffset, material.OcclusionTextureRotation, material.OcclusionTextureCoordinate);
        AddTextureTransform(data, "EmissiveTexture", material.EmissiveTextureTiling,
            material.EmissiveTextureOffset, material.EmissiveTextureRotation, material.EmissiveTextureCoordinate);
        if (material.EmissiveColor != Vector3.Zero)
            data["EmissiveColor"] = material.EmissiveColor;
        if (Math.Abs(material.EmissiveStrength - 1f) > 0.001f)
            data["EmissiveStrength"] = material.EmissiveStrength;
        if (Math.Abs(material.SpecularIntensity - 0.5f) > 0.001f)
            data["SpecularIntensity"] = material.SpecularIntensity;
        if (Math.Abs(material.Shininess - 32.0f) > 0.001f)
            data["Shininess"] = material.Shininess;

        // Retain an explicit zero for Mask mode: on reload it is a deliberate choice, not an absent value that should
        // receive Mask's 0.5 default.
        if (material.AlphaCutoff > 0f || material.AlphaMode == MaterialAlphaMode.Mask)
            data["AlphaCutoff"] = material.AlphaCutoff;

        AddCustomShader(data, material);

        return data;
    }

    /// <summary>A material's custom shader and the values it gives it, in name order so a save is stable.</summary>
    internal static void AddCustomShader(Dictionary<string, object> data, Material material)
    {
        if (!string.IsNullOrWhiteSpace(material.ShaderName))
            data["Shader"] = material.ShaderName;
        if (material.ShaderParameters.Count > 0)
            data["ShaderParameters"] = material.ShaderParameters
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Length == 1 ? (object)pair.Value[0] : pair.Value);
        if (material.ShaderTextures.Count > 0)
            data["ShaderTextures"] = material.ShaderTextures
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private static void AddEncodedImage(Dictionary<string, object> data, string key, byte[]? image)
    {
        if (image is { Length: > 0 })
            data[key] = Convert.ToBase64String(image);
    }

    private static void AddTextureTransform(Dictionary<string, object> data, string prefix, Vector2 tiling, Vector2 offset, float rotation, int textureCoordinate)
    {
        if (tiling != Vector2.One)
            data[$"{prefix}Tiling"] = tiling;
        if (offset != Vector2.Zero)
            data[$"{prefix}Offset"] = offset;
        if (Math.Abs(rotation) > 0.001f)
            data[$"{prefix}Rotation"] = rotation;
        if (textureCoordinate != 0)
            data[$"{prefix}Coordinate"] = textureCoordinate;
    }

    private static void GetHierarchy(GameObject go, List<GameObject> list)
    {
        list.Add(go);

        foreach (Transform child in go.Transform.Children)
        {
            GetHierarchy(child.GameObject, list);
        }
    }

    private static Dictionary<string, object> SerializeComponentProperties(
        Component component,
        IReadOnlyDictionary<GameObject, int>? prefabLocalIds = null)
    {
        Dictionary<string, object> propertiesData = [];
        var properties = component.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead
                && p.CanWrite
                && p.GetIndexParameters().Length == 0
                && p.GetCustomAttribute<HideInInspectorAttribute>() is null);

        // This handles components like Camera that have no public properties to serialize.
        if (!properties.Any())
        {
            return [];
        }

        object? defaultComponent = null;
        try
        {
            defaultComponent = Activator.CreateInstance(component.GetType());
        }
        catch
        {
            // No parameterless constructor: serialize non-null values as-is.
        }

        foreach (PropertyInfo prop in properties)
        {
            object? currentValue = prop.GetValue(component);

            if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
            {
                Dictionary<string, object>? serializedRef = ObjectReferenceResolver.ToYamlDictionary(
                    currentValue,
                    prefabLocalIds,
                    ProjectFiles.ProjectRoot);

                if (serializedRef is not null)
                {
                    propertiesData[prop.Name] = serializedRef;
                }

                continue;
            }

            if (prop.PropertyType == typeof(LayerMask))
            {
                LayerMask currentMask = currentValue is LayerMask lm ? lm : default;
                LayerMask defaultMask = defaultComponent is not null && prop.GetValue(defaultComponent) is LayerMask dm
                    ? dm
                    : default;

                if (defaultComponent is null || currentMask != defaultMask)
                {
                    propertiesData[prop.Name] = currentMask.Value;
                }

                continue;
            }

            // Skip default values for cleaner YAML output.
            if (defaultComponent is not null)
            {
                object? defaultValue = prop.GetValue(defaultComponent);
                if (currentValue is not null && !currentValue.Equals(defaultValue))
                {
                    propertiesData[prop.Name] = currentValue;
                }
            }
            else if (currentValue is not null)
            {
                propertiesData[prop.Name] = currentValue;
            }
        }

        return propertiesData;
    }
}