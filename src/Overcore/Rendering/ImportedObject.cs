using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>One imported object: the handle a caller needs to place, and to link, what the file described.</summary>
/// <param name="GameObject">The object built for a glTF node.</param>
/// <param name="Node">Its array index in the file's <c>nodes</c>, for diagnostics.</param>
public readonly record struct ImportedObject(GameObject GameObject, int Node);
