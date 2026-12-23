using Overcore.Core;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// The once-per-frame half of material batching (docs/render-pipeline.md §4.2): which materials have already had
/// their constants uploaded to one program this frame.
/// </summary>
/// <remarks>
/// GL uniforms are per-program-object state that outlives the draw that set them, so a material's constants need
/// uploading at most once per program until something resets the frame — the same reason Unity's SRP Batcher can
/// upload a per-material block once and let every draw of that material ride on it. The cache is deliberately
/// this dull: reference identity in, frame reset out, and a count of what actually uploaded, because the
/// increment's gate is "uploads stop scaling with object count" and a count is how a test says so. Materials are
/// mutable objects; the frame reset is what bounds the staleness — a property changed mid-frame lands at the next
/// frame's first draw of that material, never later, exactly the SRP Batcher's dirty rules.
/// </remarks>
internal sealed class MaterialConstantCache
{
    private readonly HashSet<Material> _uploaded = new(ReferenceEqualityComparer.Instance);

    /// <summary>Uploads actually performed since the last <see cref="ResetFrame"/> — distinct materials drawn.</summary>
    public int UploadsThisFrame { get; private set; }

    /// <summary>True the first time <paramref name="material"/> is drawn through this cache in a frame.</summary>
    public bool ShouldUpload(Material material)
    {
        ArgumentNullException.ThrowIfNull(material);

        if (!_uploaded.Add(material))
        {
            return false;
        }

        UploadsThisFrame++;
        return true;
    }

    /// <summary>Ends the frame: every material is uploadable again on its next draw.</summary>
    public void ResetFrame()
    {
        _uploaded.Clear();
        UploadsThisFrame = 0;
    }
}
