using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

internal sealed class AudioMixerGroupGraph
{
    internal readonly AudioMixer _mixer;

    internal AudioMixerGroupGraph(AudioMixer mixer)
    {
        _mixer = mixer;
    }

    /// <summary>Creates a new child group under <paramref name="parent"/> (defaults to <see cref="AudioMixer.MasterGroup"/>).</summary>
    public AudioMixerGroup CreateGroup(string name, AudioMixerGroup? parent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string clean = name.Trim().Replace('/', '_');
        AudioMixerGroup owner = parent ?? _mixer.MasterGroup;
        if (!ReferenceEquals(owner.Mixer, _mixer))
        {
            throw new InvalidOperationException("Parent group belongs to a different AudioMixer.");
        }

        if (owner.Children.Any(c => c.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A child group named '{clean}' already exists under '{owner.Path}'.");
        }

        AudioMixerGroup group = new(_mixer, clean, owner);
        owner.ChildrenMutable.Add(group);
        _mixer._groups.Add(group);
        _mixer._topologyDirty = true;
        return group;
    }

    /// <summary>Removes a non-Master group and all of its descendants from _mixer mixer.</summary>
    public bool RemoveGroup(AudioMixerGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.IsMaster || !ReferenceEquals(group.Mixer, _mixer))
        {
            return false;
        }

        List<AudioMixerGroup> subtree = _mixer._groups.Where(g => g.IsSelfOrDescendantOf(group)).ToList();
        HashSet<string> removedPaths = new(subtree.Select(g => g.Path), StringComparer.OrdinalIgnoreCase);

        group.Parent?.ChildrenMutable.Remove(group);
        foreach (AudioMixerGroup node in subtree)
        {
            _mixer._groups.Remove(node);
            _mixer._baselineStates.Remove(node.Path);
        }

        foreach (AudioMixerGroup remaining in _mixer._groups)
        {
            remaining.SendsMutable.RemoveAll(s =>
            {
                AudioMixerGroup? resolved = FindGroup(s.TargetGroupPath);
                return resolved is null || removedPaths.Contains(s.TargetGroupPath);
            });

            if (!string.IsNullOrEmpty(remaining.DuckSourceGroupPath) && FindGroup(remaining.DuckSourceGroupPath) is null)
            {
                remaining.DuckSourceGroupPath = string.Empty;
            }
        }

        _mixer._topologyDirty = true;
        return true;
    }

    /// <summary>Moves <paramref name="group"/> under <paramref name="newParent"/>, throwing on cycles.</summary>
    public void ReparentGroup(AudioMixerGroup group, AudioMixerGroup newParent)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(newParent);
        if (group.IsMaster)
        {
            throw new InvalidOperationException("Cannot reparent the Master group.");
        }

        if (!ReferenceEquals(group.Mixer, _mixer) || !ReferenceEquals(newParent.Mixer, _mixer))
        {
            throw new InvalidOperationException("Both groups must belong to this AudioMixer.");
        }

        if (newParent.IsSelfOrDescendantOf(group))
        {
            throw new InvalidOperationException($"Reparenting '{group.Path}' under '{newParent.Path}' would create a cycle.");
        }

        AudioMixerGroup? oldParent = group.Parent;
        oldParent?.ChildrenMutable.Remove(group);
        group.Parent = newParent;
        newParent.ChildrenMutable.Add(group);

        if (HasCycle())
        {
            newParent.ChildrenMutable.Remove(group);
            group.Parent = oldParent;
            oldParent?.ChildrenMutable.Add(group);
            throw new InvalidOperationException(
                $"Reparenting '{group.Path}' under '{newParent.Path}' would create a send/duck routing cycle.");
        }

        _mixer._topologyDirty = true;
    }

    /// <summary>Finds a group by exact full path or short name.</summary>
    public AudioMixerGroup? FindGroup(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath))
        {
            return null;
        }

        string trimmed = nameOrPath.Trim().Trim('/');
        AudioMixerGroup? byPath = _mixer._groups.FirstOrDefault(g => g.Path.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (byPath is not null) return byPath;

        return _mixer._groups.FirstOrDefault(g => g.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Unity-compatible group search returning every group whose path matches or sits underneath
    /// <paramref name="subPath"/> (or whose name matches when no slash is given).
    /// </summary>
    public AudioMixerGroup[] FindMatchingGroups(string? subPath)
    {
        if (string.IsNullOrWhiteSpace(subPath))
        {
            return [.. _mixer._groups];
        }

        string query = subPath.Trim().Trim('/');
        if (query.Contains('/'))
        {
            return _mixer._groups
                .Where(g => g.Path.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.StartsWith(query + "/", StringComparison.OrdinalIgnoreCase) ||
                            g.Path.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.Contains("/" + query + "/", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        return _mixer._groups
            .Where(g => g.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                        g.Path.Contains("/" + query + "/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    /// <summary>
    /// Returns a cached bottom-up topological processing order where every child bus, send source, and sidechain
    /// duck key source executes before any bus that consumes its signal.
    /// </summary>
    public IReadOnlyList<AudioMixerGroup> GetEvaluationOrder()
    {
        if (!_mixer._topologyDirty && _mixer._cachedOrder.Length == _mixer._groups.Count)
        {
            return _mixer._cachedOrder;
        }

        _mixer._cachedOrder = BuildTopologicalOrder(out _);
        _mixer._topologyDirty = false;
        return _mixer._cachedOrder;
    }

    internal void ResetForDeserialization()
    {
        _mixer._groups.Clear();
        _mixer._snapshots.Clear();
        _mixer._exposed.Clear();
        _mixer._baselineStates.Clear();
        _mixer._transitionStart = null;
        _mixer._transitionTarget = null;
        _mixer._isTransitioning = false;
        _mixer.CurrentSnapshot = null;

        _mixer.MasterGroup = new AudioMixerGroup(_mixer, AudioMixer.MasterGroupName, parent: null);
        _mixer._groups.Add(_mixer.MasterGroup);
        _mixer._topologyDirty = true;
    }

    internal void MarkTopologyDirty() => _mixer._topologyDirty = true;

    internal bool HasCycle()
    {
        _ = BuildTopologicalOrder(out bool hasCycle);
        return hasCycle;
    }

    internal AudioMixerGroup[] BuildTopologicalOrder(out bool hasCycle)
    {
        int n = _mixer._groups.Count;
        Dictionary<AudioMixerGroup, int> indexOf = new(n);
        for (int i = 0; i < n; i++) indexOf[_mixer._groups[i]] = i;

        List<int>[] outgoing = new List<int>[n];
        int[] inDegree = new int[n];
        for (int i = 0; i < n; i++) outgoing[i] = [];

        void AddEdge(int producer, int consumer)
        {
            if (producer == consumer || outgoing[producer].Contains(consumer)) return;
            outgoing[producer].Add(consumer);
            inDegree[consumer]++;
        }

        for (int i = 0; i < n; i++)
        {
            AudioMixerGroup g = _mixer._groups[i];
            if (g.Parent is not null && indexOf.TryGetValue(g.Parent, out int parentIdx))
            {
                AddEdge(i, parentIdx);
            }

            foreach (AudioMixerSend send in g.Sends)
            {
                AudioMixerGroup? target = FindGroup(send.TargetGroupPath);
                if (target is not null && indexOf.TryGetValue(target, out int targetIdx))
                {
                    AddEdge(i, targetIdx);
                }
            }

            if (!string.IsNullOrEmpty(g.DuckSourceGroupPath))
            {
                AudioMixerGroup? key = FindGroup(g.DuckSourceGroupPath);
                if (key is not null && indexOf.TryGetValue(key, out int keyIdx))
                {
                    AddEdge(keyIdx, i);
                }
            }
        }

        Queue<int> ready = new();
        for (int i = 0; i < n; i++)
        {
            if (inDegree[i] == 0) ready.Enqueue(i);
        }

        List<AudioMixerGroup> order = new(n);
        while (ready.Count > 0)
        {
            int cur = ready.Dequeue();
            order.Add(_mixer._groups[cur]);
            foreach (int next in outgoing[cur])
            {
                if (--inDegree[next] == 0)
                {
                    ready.Enqueue(next);
                }
            }
        }

        hasCycle = order.Count != n;
        if (hasCycle)
        {
            // Fallback append any remaining groups so runtime never drops Master.
            for (int i = 0; i < n; i++)
            {
                if (!order.Contains(_mixer._groups[i])) order.Add(_mixer._groups[i]);
            }
        }

        return [.. order];
    }
}
