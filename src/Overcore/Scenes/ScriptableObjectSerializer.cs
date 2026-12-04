using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;
using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Overcore.Serialization;

/// <summary>
/// Reads and writes <c>.asset</c> files: one <see cref="ScriptableObject"/> per file, as human-readable
/// YAML with the type, the name, and the non-default properties.
/// </summary>
/// <remarks>
/// <para>
/// The format mirrors scenes and prefabs so the same rules apply everywhere: defaults are omitted,
/// <see cref="HideInInspectorAttribute"/> is never written, references are asset links, and
/// <see cref="LayerMask"/> is a number. A file looks like:
/// </para>
/// <code>
/// Type: ItemData
/// Name: IronSword
/// Properties:
///   Damage: 10
///   Weight: 2.5
/// </code>
/// <para>
/// Properties may reference other assets (another <see cref="ScriptableObject"/>, a
/// <see cref="PrefabAsset"/>). Scene objects cannot be referenced from an asset: an asset is not in
/// a scene, so such a property is skipped with a warning rather than written as a dangling link.
/// </para>
/// </remarks>
public class ScriptableObjectSerializer
{
    private readonly ISerializer _serializer;
    private readonly IDeserializer _deserializer;

    public ScriptableObjectSerializer()
    {
        _serializer = new SerializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .WithTypeConverter(new Vector3YamlTypeConverter())
            .WithTypeConverter(new Vector2YamlTypeConverter())
            .WithTypeConverter(new Vector4YamlTypeConverter())
            .Build();

        _deserializer = new DeserializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .WithTypeConverter(new Vector3YamlTypeConverter())
            .WithTypeConverter(new Vector2YamlTypeConverter())
            .WithTypeConverter(new Vector4YamlTypeConverter())
            .Build();
    }

    /// <summary>Writes an asset to disk and stamps its <c>.meta</c> sidecar.</summary>
    /// <param name="asset">The instance to write.</param>
    /// <param name="filePath">Where the asset is written.</param>
    public void Save(ScriptableObject asset, string filePath)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string yaml = SerializeToString(asset);
        File.WriteAllText(filePath, yaml);
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>Serializes an asset to YAML without touching disk.</summary>
    /// <param name="asset">The instance to serialize.</param>
    /// <returns>The YAML text.</returns>
    public string SerializeToString(ScriptableObject asset)
    {
        ArgumentNullException.ThrowIfNull(asset);

        Dictionary<string, object> root = new()
        {
            ["Type"] = asset.GetType().Name,
            ["Name"] = asset.Name,
            ["Properties"] = SerializeProperties(asset)
        };

        return _serializer.Serialize(root);
    }

    /// <summary>Reads an asset from YAML text.</summary>
    /// <param name="yamlContent">The file's YAML.</param>
    /// <param name="assetGuid">The guid the file's sidecar names, when known.</param>
    /// <param name="assetPath">The project-relative path, when known.</param>
    /// <param name="onInstanceCreated">
    /// Called with the new instance before its references are resolved, so a cyclic asset graph
    /// (A references B, B references A) resolves to the same partially-initialized instance.
    /// </param>
    /// <returns>The loaded instance, or null when the type is unknown.</returns>
    public ScriptableObject? LoadFromString(
        string yamlContent,
        string? assetGuid = null,
        string? assetPath = null,
        Action<ScriptableObject>? onInstanceCreated = null)
    {
        if (string.IsNullOrWhiteSpace(yamlContent))
        {
            return null;
        }

        Dictionary<string, object>? root;
        try
        {
            root = _deserializer.Deserialize<Dictionary<string, object>>(yamlContent);
        }
        catch (Exception exception)
        {
            Logger.Error($"[ScriptableObject] Could not parse asset YAML: {exception.Message}");
            return null;
        }

        if (root is null)
        {
            return null;
        }

        string typeName = ReadString(root, "Type");
        if (string.IsNullOrWhiteSpace(typeName))
        {
            Logger.Error("[ScriptableObject] Asset YAML has no Type line.");
            return null;
        }

        if (!ScriptableObjectRegistry.TryGet(typeName, out Type? type) || type is null)
        {
            Logger.Error($"[ScriptableObject] Unknown type '{typeName}': register it from the compiled game assembly.");
            return null;
        }

        ScriptableObject instance;
        try
        {
            instance = (ScriptableObject)Activator.CreateInstance(type)!;
        }
        catch (Exception exception)
        {
            Logger.Error($"[ScriptableObject] Could not create '{typeName}': {exception.Message}");
            return null;
        }

        string name = ReadString(root, "Name");
        instance.Name = !string.IsNullOrWhiteSpace(name)
            ? name
            : Path.GetFileNameWithoutExtension(assetPath ?? string.Empty);
        instance.AssetGuid = assetGuid?.Trim() ?? string.Empty;
        instance.AssetPath = ScriptableObjectAsset.NormalizePath(assetPath);

        onInstanceCreated?.Invoke(instance);

        Dictionary<object, object>? properties = ReadProperties(root);
        if (properties is not null)
        {
            PopulateProperties(instance, properties);
            ResolveReferences(instance, properties);
        }

        instance.OnEnable();
        instance.OnValidate();

        return instance;
    }

    /// <summary>Reads an asset from a file path, via the virtual file system.</summary>
    /// <param name="filePath">The asset's path.</param>
    /// <returns>The loaded instance, or null.</returns>
    public ScriptableObject? LoadFromFile(string filePath)
    {
        using Stream? stream = ProjectFiles.Open(filePath);
        if (stream is null)
        {
            return null;
        }

        using StreamReader reader = new(stream);
        string yaml = reader.ReadToEnd();

        string guid = string.Empty;
        string? diskPath = ProjectFiles.Find(filePath);
        if (!string.IsNullOrWhiteSpace(diskPath) && File.Exists(diskPath))
        {
            guid = AssetMeta.GetOrCreate(diskPath);
        }

        return LoadFromString(yaml, guid, ScriptableObjectAsset.NormalizePath(filePath));
    }

    private static Dictionary<string, object> SerializeProperties(ScriptableObject asset)
    {
        Dictionary<string, object> propertiesData = [];
        Type type = asset.GetType();

        object? defaultInstance = null;
        try
        {
            defaultInstance = Activator.CreateInstance(type);
        }
        catch
        {
            // No parameterless constructor: write non-null values as-is.
        }

        foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (prop.GetCustomAttribute<HideInInspectorAttribute>() is not null)
            {
                continue;
            }

            // The asset's own identity is the file's, not a property.
            if (prop.Name is nameof(ScriptableObject.Name)
                or nameof(ScriptableObject.AssetGuid)
                or nameof(ScriptableObject.AssetPath)
                or nameof(ScriptableObject.IsAsset))
            {
                continue;
            }

            object? currentValue = prop.GetValue(asset);

            if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
            {
                if (ObjectReferenceResolver.IsSceneObjectReferenceType(prop.PropertyType))
                {
                    if (currentValue is not null)
                    {
                        Logger.Warning(
                            $"[ScriptableObject] '{type.Name}.{prop.Name}' is a scene reference; " +
                            "assets cannot reference scene objects, so it was not written.");
                    }

                    continue;
                }

                Dictionary<string, object>? serializedRef = ObjectReferenceResolver.ToYamlDictionary(
                    currentValue,
                    prefabLocalIds: null,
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
                LayerMask defaultMask = defaultInstance is not null && prop.GetValue(defaultInstance) is LayerMask dm
                    ? dm
                    : default;

                if (defaultInstance is null || currentMask != defaultMask)
                {
                    propertiesData[prop.Name] = currentMask.Value;
                }

                continue;
            }

            if (defaultInstance is not null)
            {
                object? defaultValue = prop.GetValue(defaultInstance);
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

    private static void PopulateProperties(ScriptableObject instance, Dictionary<object, object> properties)
    {
        Type type = instance.GetType();

        foreach ((object key, object value) in properties)
        {
            if (key is not string propName)
            {
                continue;
            }

            PropertyInfo? prop = type.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop is null
                || !prop.CanWrite
                || prop.GetIndexParameters().Length > 0
                || prop.IsDefined(typeof(HideInInspectorAttribute), false)
                || ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
            {
                continue;
            }

            if (ComponentDeserializer.TryConvertPropertyValue(value, prop.PropertyType, out object? converted))
            {
                prop.SetValue(instance, converted);
            }
            else
            {
                Logger.Warning($"[ScriptableObject] Could not set '{propName}' on '{type.Name}'.");
            }
        }
    }

    private static void ResolveReferences(ScriptableObject instance, Dictionary<object, object> properties)
    {
        Type type = instance.GetType();

        foreach ((object key, object value) in properties)
        {
            if (key is not string propName)
            {
                continue;
            }

            PropertyInfo? prop = type.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop is null
                || !prop.CanWrite
                || prop.GetIndexParameters().Length > 0
                || prop.IsDefined(typeof(HideInInspectorAttribute), false)
                || !ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
            {
                continue;
            }

            if (ObjectReferenceResolver.IsSceneObjectReferenceType(prop.PropertyType))
            {
                continue;
            }

            if (ObjectReferenceResolver.TryFromYamlValue(
                    prop.PropertyType,
                    value,
                    objectsByGuid: null,
                    objectsByLocalId: null,
                    ProjectFiles.ProjectRoot,
                    out object? resolved))
            {
                prop.SetValue(instance, resolved);
            }
        }
    }

    private static string ReadString(Dictionary<string, object> root, string key)
    {
        foreach (KeyValuePair<string, object> kvp in root)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value?.ToString() ?? string.Empty;
            }
        }

        return string.Empty;
    }

    private static Dictionary<object, object>? ReadProperties(Dictionary<string, object> root)
    {
        foreach (KeyValuePair<string, object> kvp in root)
        {
            if (string.Equals(kvp.Key, "Properties", StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Value as Dictionary<object, object>;
            }
        }

        return null;
    }
}
