using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>What a frame draws, given the objects a scene lists.</summary>
public static class DrawList
{
    /// <summary>
    /// The listed objects and everything parented under them, each once. A loaded scene lists its children
    /// itself, but an object parented at run time (by a script, a clone or a model import) is only reached through
    /// its parent.
    /// </summary>
    public static List<GameObject> WithDescendants(IEnumerable<GameObject> listed)
    {
        List<GameObject> objects = [.. listed];
        HashSet<GameObject> seen = [.. objects];

        // The list grows as it is walked, which is how it reaches grandchildren.
        for (int i = 0; i < objects.Count; i++)
        {
            foreach (Transform child in objects[i].Transform.Children)
            {
                if (seen.Add(child.GameObject)) objects.Add(child.GameObject);
            }
        }

        return objects;
    }
}
