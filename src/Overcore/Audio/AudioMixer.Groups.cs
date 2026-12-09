using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

public sealed partial class AudioMixer : ScriptableObject
{
    /// <summary>Creates a new child group under <paramref name="parent"/> (defaults to <see cref="MasterGroup"/>).</summary>
    public AudioMixerGroup CreateGroup(string name, AudioMixerGroup? parent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string clean = name.Trim().Replace('/', '_');
        AudioMixerGroup owner = parent ?? MasterGroup;
        if (!ReferenceEquals(owner.Mixer, this))
        {
            throw new InvalidOperationException("Parent group belongs to a different AudioMixer.");
        }

        if (owner.Children.Any(c => c.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A child group named '{clean}' already exists under '{owner.Path}'.");
        }

        AudioMixerGroup group = new(this, clean, owner);
        owner.ChildrenMutable.Add(group);
        _groups.Add(group);
        _topologyDirty = true;
        return group;
    }

    /// <summary>Removes a non-Master group and all of its descendants from this mixer.</summary>
    public bool RemoveGroup(AudioMixerGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.IsMaster || !ReferenceEquals(group.Mixer, this))
        {
            return false;
        }

        List<AudioMixerGroup> subtree = _groups.Where(g => g.IsSelfOrDescendantOf(group)).ToList();
        HashSet<string> removedPaths = new(subtree.Select(g => g.Path), StringComparer.OrdinalIgnoreCase);

        group.Parent?.ChildrenMutable.Remove(group);
        foreach (AudioMixerGroup node in subtree)
        {
            _groups.Remove(node);
            _baselineStates.Remove(node.Path);
        }

        foreach (AudioMixerGroup remaining in _groups)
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

        _topologyDirty = true;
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

        if (!ReferenceEquals(group.Mixer, this) || !ReferenceEquals(newParent.Mixer, this))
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

        _topologyDirty = true;
    }

    /// <summary>Finds a group by exact full path or short name.</summary>
    public AudioMixerGroup? FindGroup(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath))
        {
            return null;
        }

        string trimmed = nameOrPath.Trim().Trim('/');
        AudioMixerGroup? byPath = _groups.FirstOrDefault(g => g.Path.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (byPath is not null) return byPath;

        return _groups.FirstOrDefault(g => g.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Unity-compatible group search returning every group whose path matches or sits underneath
    /// <paramref name="subPath"/> (or whose name matches when no slash is given).
    /// </summary>
    public AudioMixerGroup[] FindMatchingGroups(string? subPath)
    {
        if (string.IsNullOrWhiteSpace(subPath))
        {
            return [.. _groups];
        }

        string query = subPath.Trim().Trim('/');
        if (query.Contains('/'))
        {
            return _groups
                .Where(g => g.Path.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.StartsWith(query + "/", StringComparison.OrdinalIgnoreCase) ||
                            g.Path.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.Contains("/" + query + "/", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        return _groups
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
        if (!_topologyDirty && _cachedOrder.Length == _groups.Count)
        {
            return _cachedOrder;
        }

        _cachedOrder = BuildTopologicalOrder(out _);
        _topologyDirty = false;
        return _cachedOrder;
    }

    internal void ResetForDeserialization()
    {
        _groups.Clear();
        _snapshots.Clear();
        _exposed.Clear();
        _baselineStates.Clear();
        _transitionStart = null;
        _transitionTarget = null;
        _isTransitioning = false;
        CurrentSnapshot = null;

        MasterGroup = new AudioMixerGroup(this, MasterGroupName, parent: null);
        _groups.Add(MasterGroup);
        _topologyDirty = true;
    }

    internal void MarkTopologyDirty() => _topologyDirty = true;

    private bool HasCycle()
    {
        _ = BuildTopologicalOrder(out bool hasCycle);
        return hasCycle;
    }

    private AudioMixerGroup[] BuildTopologicalOrder(out bool hasCycle)
    {
        int n = _groups.Count;
        Dictionary<AudioMixerGroup, int> indexOf = new(n);
        for (int i = 0; i < n; i++) indexOf[_groups[i]] = i;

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
            AudioMixerGroup g = _groups[i];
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
            order.Add(_groups[cur]);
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
                if (!order.Contains(_groups[i])) order.Add(_groups[i]);
            }
        }

        return [.. order];
    }
}
