namespace Overcore.Attributes;

/// <summary>
/// Marks a <see cref="Overcore.Components.ScriptableObject"/> subclass as creatable from the editor's
/// Create menu, Unity's <c>CreateAssetMenu</c>: the menu path it appears under, the file name a new
/// asset starts with, and where it sorts among its siblings.
/// </summary>
/// <remarks>
/// <para>
/// The attribute is data, not behaviour: the editor reads it when it builds the Create menu (Content
/// Browser right-click, <c>Create &gt; ScriptableObject &gt; …</c>) and when it writes a new
/// <c>.asset</c> file. A type without the attribute can still be created in code with
/// <see cref="Overcore.Core.ScriptableObjectAsset.Create{T}"/>; it just does not appear in the menu.
/// </para>
/// <para>
/// <c>MenuName</c> is a path (<c>"Items/Weapon"</c>); <c>FileName</c> is the asset's file name without
/// extension (<c>"NewWeapon"</c>); <c>Order</c> sorts entries sharing a folder, lower first.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class CreateAssetMenuAttribute : Attribute
{
    /// <summary>The menu path, e.g. <c>"Items/Weapon"</c>.</summary>
    public string MenuName { get; }

    /// <summary>The file name a new asset starts with, without extension.</summary>
    public string FileName { get; }

    /// <summary>Sort order among entries in the same menu folder; lower comes first.</summary>
    public int Order { get; }

    public CreateAssetMenuAttribute(string menuName = "", string fileName = "", int order = 0)
    {
        MenuName = menuName?.Trim() ?? string.Empty;
        FileName = fileName?.Trim() ?? string.Empty;
        Order = order;
    }
}
