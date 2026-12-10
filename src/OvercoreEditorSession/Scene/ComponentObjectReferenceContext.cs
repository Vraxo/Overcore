using Overcore.Components;
using Overcore.Core;

namespace OvercoreEditorSession;

/// <summary>Finds scene objects available to component object-reference properties.</summary>
internal static class ComponentObjectReferenceContext
{
    internal static IEnumerable<GameObject>? CollectCandidateObjects(Component component)
    {
        if (component.GameObject?.scene is { } ownerScene)
        {
            return ownerScene.GameObjects;
        }

        if (component.GameObject is { } looseOwner)
        {
            Transform root = looseOwner.Transform;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            List<GameObject> hierarchy = [];
            CollectHierarchy(root.GameObject, hierarchy);
            return hierarchy;
        }

        return Scene.Active?.GameObjects;
    }

    private static void CollectHierarchy(GameObject go, List<GameObject> into)
    {
        into.Add(go);
        foreach (Transform child in go.Transform.Children)
        {
            CollectHierarchy(child.GameObject, into);
        }
    }
}
