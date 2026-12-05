using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;

namespace OvercoreEditor.Undo.Commands;

/// <summary>
/// Builds a ragdoll on a character from its humanoid <see cref="Avatar"/> — the ImGui hierarchy's "Create Ragdoll
/// from Avatar" command. A body, capsule and <see cref="CharacterJoint"/> land on each mapped major bone, with the
/// joint limits read from the avatar's muscle ranges (see <see cref="RagdollBuilder.CreateFromAvatar"/>).
/// </summary>
/// <remarks>
/// The ImGui <see cref="HistoryManager"/> re-runs <see cref="Execute"/> on redo, so the first run snapshots the
/// components the builder added and later runs re-add those same instances; <see cref="Undo"/> takes only them back
/// out. Bones that already carry a body are left alone, so a second build adds nothing.
/// </remarks>
public class CreateRagdollCommand : ICommand
{
    private readonly GameObject _root;
    private readonly Avatar _avatar;
    private List<(GameObject Target, Component Component)>? _added;

    public CreateRagdollCommand(GameObject root, Avatar avatar)
    {
        _root = root;
        _avatar = avatar;
    }

    public void Execute()
    {
        // Redo: put the same components back rather than rebuilding.
        if (_added is not null)
        {
            foreach ((GameObject target, Component component) in _added)
            {
                target.AddComponent(component);
            }

            return;
        }

        HashSet<Component> before = [.. _root.GetComponentsInChildren<Component>(includeInactive: true)];
        RagdollBuilder.CreateFromAvatar(_root, _avatar);

        _added = [];
        foreach (Component component in _root.GetComponentsInChildren<Component>(includeInactive: true))
        {
            if (!before.Contains(component) && component.GameObject is { } owner)
            {
                _added.Add((owner, component));
            }
        }
    }

    public void Undo()
    {
        if (_added is null)
        {
            return;
        }

        for (int i = _added.Count - 1; i >= 0; i--)
        {
            _added[i].Target.RemoveComponent(_added[i].Component);
        }
    }
}
