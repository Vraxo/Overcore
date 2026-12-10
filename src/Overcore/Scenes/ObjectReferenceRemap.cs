using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Overcore.Serialization;

internal static class ObjectReferenceRemap
{
    /// <summary>
    /// Remaps any serialized scene-object references on cloned components so internal references within an
    /// instantiated hierarchy point at the corresponding cloned <see cref="GameObject"/> / <see cref="Transform"/> /
    /// <see cref="Component"/> rather than the original template, while external scene references remain intact.
    /// </summary>
    public static void RemapClonedHierarchy(IReadOnlyDictionary<GameObject, GameObject> originalToClone)
    {
        ArgumentNullException.ThrowIfNull(originalToClone);

        if (originalToClone.Count == 0)
        {
            return;
        }

        foreach ((_, GameObject cloneGo) in originalToClone)
        {
            foreach (Component cloneComp in cloneGo.Components)
            {
                RemapComponentReferences(cloneComp, originalToClone);
            }
        }
    }

    internal static void RemapComponentReferences(
        Component cloneComponent,
        IReadOnlyDictionary<GameObject, GameObject> originalToClone)
    {
        PropertyInfo[] properties = cloneComponent.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (PropertyInfo prop in properties)
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (prop.GetCustomAttribute<HideInInspectorAttribute>() is not null)
            {
                continue;
            }

            if (!ObjectReferenceResolver.IsSceneObjectReferenceType(prop.PropertyType))
            {
                continue;
            }

            object? current = prop.GetValue(cloneComponent);
            if (current is null)
            {
                continue;
            }

            switch (current)
            {
                case GameObject origGo when originalToClone.TryGetValue(origGo, out GameObject? mappedGo):
                    prop.SetValue(cloneComponent, mappedGo);
                    break;

                case Transform { GameObject: { } origTransformOwner }
                    when originalToClone.TryGetValue(origTransformOwner, out GameObject? mappedTransformOwner):
                    prop.SetValue(cloneComponent, mappedTransformOwner.Transform);
                    break;

                case Component { GameObject: { } origCompOwner } origComp
                    when originalToClone.TryGetValue(origCompOwner, out GameObject? mappedCompOwner):
                {
                    int idx = IndexOfSameType(origCompOwner, origComp);
                    if (ObjectReferenceLookup.TryExtractTargetFromGameObject(
                            prop.PropertyType,
                            mappedCompOwner,
                            origComp.GetType().Name,
                            idx,
                            out object? mappedComp)
                        && mappedComp is not null)
                    {
                        prop.SetValue(cloneComponent, mappedComp);
                    }

                    break;
                }
            }
        }
    }

    internal static int IndexOfSameType(GameObject owner, Component target)
    {
        int index = 0;
        Type exactType = target.GetType();

        foreach (Component comp in owner.Components)
        {
            if (ReferenceEquals(comp, target))
            {
                return index;
            }

            if (comp.GetType() == exactType)
            {
                index++;
            }
        }

        return 0;
    }
}
