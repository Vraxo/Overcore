using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;

namespace OvercoreEditorSession.Host;

/// <summary>
/// Builds a ragdoll on a character from its humanoid <see cref="Avatar"/> — the hierarchy's "Create Ragdoll from
/// Avatar" command. A body, capsule and <see cref="CharacterJoint"/> land on each mapped major bone, with the joint
/// limits read from the avatar's muscle ranges (see <see cref="RagdollBuilder.CreateFromAvatar"/>).
/// </summary>
/// <param name="ObjectId">The character root to build under.</param>
/// <remarks>
/// One click is one undo step. The command snapshots the subtree's components before and after the build and records
/// exactly the ones the builder added, so <see cref="Undo"/> takes only those back out and <see cref="Redo"/> puts the
/// same instances back — the same remove/re-add pattern <see cref="AddComponentCommand"/> uses. Bones that already
/// carry a body are left alone, so running it twice adds nothing the second time.
/// </remarks>
public sealed class CreateRagdollCommand(Guid objectId) : IUndoableCommand
{
    private sealed record Added(GameObject Target, Component Component);

    private List<Added>? _added;
    private string _rootName = "object";

    /// <inheritdoc />
    public string Describe => "create ragdoll";

    /// <inheritdoc />
    public string? Execute(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (FindTarget(context.Scene) is not { } target)
        {
            return $"[editor] could not {Describe}: that object is no longer in the scene.";
        }

        _rootName = target.Name;

        Animator? animator = target.GetComponentsInChildren<Animator>(includeInactive: true)
            .FirstOrDefault(candidate => candidate.Avatar is not null);
        if (animator?.Avatar is not { } avatar)
        {
            return $"[editor] could not {Describe}: {target.Name} has no Animator with a human Avatar.";
        }

        HashSet<Component> before = [.. target.GetComponentsInChildren<Component>(includeInactive: true)];
        IReadOnlyList<GameObject> bones = RagdollBuilder.CreateFromAvatar(target, avatar);
        if (bones.Count == 0)
        {
            return $"[editor] could not {Describe}: no mapped humanoid bones were found under {target.Name}.";
        }

        _added = [];
        foreach (Component component in target.GetComponentsInChildren<Component>(includeInactive: true))
        {
            if (!before.Contains(component) && component.GameObject is { } owner)
            {
                _added.Add(new Added(owner, component));
            }
        }

        if (_added.Count == 0)
        {
            return $"[editor] {target.Name} already has a ragdoll.";
        }

        context.Scene.IsDirty = true;
        context.History.Record(this);

        return $"[editor] created a ragdoll on {bones.Count} bones of {target.Name}.";
    }

    /// <inheritdoc />
    public string? Undo(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_added is null)
        {
            return null;
        }

        for (int i = _added.Count - 1; i >= 0; i--)
        {
            _added[i].Target.RemoveComponent(_added[i].Component);
        }

        context.Scene.IsDirty = true;

        return $"[editor] removed the ragdoll from {_rootName}.";
    }

    /// <inheritdoc />
    public string? Redo(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_added is null)
        {
            return null;
        }

        foreach (Added added in _added)
        {
            added.Target.AddComponent(added.Component);
        }

        context.Scene.IsDirty = true;

        return $"[editor] created the ragdoll on {_rootName} again.";
    }

    private GameObject? FindTarget(Scene scene) =>
        scene.GameObjects.FirstOrDefault(gameObject => gameObject.Id == objectId);
}
