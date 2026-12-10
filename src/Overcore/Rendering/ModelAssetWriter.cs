using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;

namespace Overcore.Rendering;

/// <summary>
/// Persists imported model outputs to disk: skeleton/clip assets and extracted embedded material images.
/// </summary>
public static class ModelAssetWriter
{
    /// <summary>
    /// Writes what the import found as assets next to the model (docs/animation.md §6): the
    /// <c>&lt;Model&gt;.skeletons.yaml</c> skeleton export, then one <c>&lt;Model&gt;@&lt;Clip&gt;.anim</c> per
    /// clip. Re-import overwrites the files and keeps their <c>.meta</c> guids, so a scene that referenced a clip
    /// keeps referencing it.
    /// </summary>
    /// <returns>The files written, in order: the skeletons file first, then the clips by name.</returns>
    public static IReadOnlyList<string> WriteAssets(ImportedModel model, string modelPath)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        List<string> written = [];
        string directory = Path.GetDirectoryName(modelPath) ?? string.Empty;
        string baseName = Path.GetFileNameWithoutExtension(modelPath);
        Dictionary<GameObject, string> paths = ModelHierarchyImporter.InvertPaths(model);

        List<SkeletonData> skeletons = [];

        foreach ((string _, Skeleton skeleton) in model.Skeletons)
        {
            if (skeleton.BoneCount == 0)
            {
                continue;
            }

            skeletons.Add(SkeletonData.From(skeleton, bone => paths.GetValueOrDefault(bone) ?? bone.Name));
        }

        string skeletonsPath = Path.Combine(directory, baseName + ".skeletons.yaml");
        SkeletonAsset.Save(skeletonsPath, skeletons);
        written.Add(skeletonsPath);

        foreach ((string _, AnimationClip clip) in model.Clips)
        {
            string clipPath = Path.Combine(directory, baseName + "@" + clip.Name + ".anim");
            AnimationClipAsset.Save(clipPath, clip);
            written.Add(clipPath);
        }

        return written;
    }

    /// <summary>
    /// Writes embedded PNG/JPEG material images as deterministic, content-addressed files and updates the imported
    /// materials to reference those files instead of carrying base64 payloads. Pass a project-relative directory
    /// (for example <c>Assets/Textures/Imported</c>) to keep scene references portable.
    /// </summary>
    /// <returns>The project-relative paths written, in ordinal order.</returns>
    public static IReadOnlyList<string> ExtractEmbeddedImages(ImportedModel model, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        string absoluteDirectory = Path.GetFullPath(outputDirectory);
        string relativeDirectory = Path.GetRelativePath(Environment.CurrentDirectory, absoluteDirectory)
            .Replace(Path.DirectorySeparatorChar, '/');
        Directory.CreateDirectory(absoluteDirectory);

        HashSet<Material> materials = new(ReferenceEqualityComparer.Instance);
        Stack<GameObject> pending = new(model.Roots.Concat(model.Orphans));
        while (pending.Count > 0)
        {
            GameObject gameObject = pending.Pop();
            foreach (Transform child in gameObject.Transform.Children)
                pending.Push(child.GameObject);

            if (gameObject.GetComponent<MeshRenderer>() is not { } renderer)
                continue;
            materials.Add(renderer.Material);
            foreach (Material material in renderer.Materials)
                materials.Add(material);
        }

        SortedSet<string> extracted = new(StringComparer.Ordinal);
        foreach (Material material in materials)
        {
            Extract(material.TextureData, path => material.TextureName = path, () => material.TextureData = null);
            Extract(material.MetallicRoughnessTextureData, path => material.MetallicRoughnessTextureName = path, () => material.MetallicRoughnessTextureData = null);
            Extract(material.NormalTextureData, path => material.NormalTextureName = path, () => material.NormalTextureData = null);
            Extract(material.OcclusionTextureData, path => material.OcclusionTextureName = path, () => material.OcclusionTextureData = null);
            Extract(material.EmissiveTextureData, path => material.EmissiveTextureName = path, () => material.EmissiveTextureData = null);
        }

        return extracted.ToArray();

        void Extract(byte[]? bytes, Action<string> setPath, Action clearPayload)
        {
            if (bytes is not { Length: > 0 })
                return;

            string extension = GetImageExtension(bytes);
            string fileName = $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()}{extension}";
            string absolutePath = Path.Combine(absoluteDirectory, fileName);
            if (!File.Exists(absolutePath))
                File.WriteAllBytes(absolutePath, bytes);

            string relativePath = $"{relativeDirectory}/{fileName}";
            setPath(relativePath);
            clearPayload();
            extracted.Add(relativePath);
        }
    }

    private static string GetImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ".png";
        if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff)
            return ".jpg";
        throw new InvalidDataException("Only embedded PNG and JPEG material images can be extracted.");
    }
}
