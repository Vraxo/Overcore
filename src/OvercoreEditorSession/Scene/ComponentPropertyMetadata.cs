using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;

namespace OvercoreEditorSession;

internal static class ComponentPropertyMetadata
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;

    // The scene is snapshotted every frame, so the reflection walk is done once per type rather than per frame.
    // A component's editable properties do not change at runtime: the attributes are on the type.
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> EditableCache = new();
    /// <summary>The properties the inspector shows for a component type, in declaration order.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    internal static IReadOnlyList<PropertyInfo> Editable(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        return EditableCache.GetOrAdd(componentType, static type => type.GetProperties(Flags)
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
            .Where(property => !property.IsDefined(typeof(HideInInspectorAttribute), false))
            .Where(property => KindOf(property.PropertyType) is not null)
            .ToArray());
    }
    internal static PropertyKind? KindOf(Type type)
    {
        if (type == typeof(string))
        {
            return PropertyKind.Text;
        }

        if (type == typeof(bool))
        {
            return PropertyKind.Boolean;
        }

        if (type == typeof(int) || type == typeof(LayerMask))
        {
            return PropertyKind.Integer;
        }

        if (type == typeof(float))
        {
            return PropertyKind.Number;
        }

        if (type.IsEnum)
        {
            return PropertyKind.Choice;
        }

        if (type == typeof(Vector2))
        {
            return PropertyKind.Vector2;
        }

        if (type == typeof(Vector3))
        {
            return PropertyKind.Vector3;
        }

        if (type == typeof(Vector4))
        {
            return PropertyKind.Vector4;
        }

        if (ObjectReferenceResolver.IsReferenceType(type))
        {
            return PropertyKind.ObjectReference;
        }

        return IsFloatList(type) ? PropertyKind.Numbers : null;
    }

    /// <summary>Whether a type is the list-of-floats shape <see cref="PropertyKind.Numbers"/> draws.</summary>
    /// <remarks>
    /// Arrays and <c>List&lt;float&gt;</c>, because a component may store either and neither is more correct; the
    /// inspector writes back whichever the property declared. Any other element type is left alone rather than
    /// rendered as something it is not.
    /// </remarks>
    private static bool IsFloatList(Type type)
    {
        return type == typeof(float[]) || type == typeof(List<float>);
    }
}
