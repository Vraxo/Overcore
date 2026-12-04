namespace Overcore.Core;

/// <summary>
/// The scene's authored object list. It is still a <see cref="List{T}"/> for every existing caller, but mutations
/// made by editor commands (including direct insert/remove for undo) notify the systems that cannot put their
/// runtime objects in the scene, such as <see cref="Overcore.Terrain.TerrainRuntime"/>.
/// </summary>
/// <remarks>
/// The scene's own add/remove methods are not the only writers: web editor undo restores objects by inserting them
/// directly at their old index. A plain list would leave generated runtime objects from the previous scene alive
/// until the next engine frame. Routing every list mutation through the same notification makes those paths agree.
/// </remarks>
public sealed class SceneObjectList : List<GameObject>
{
    private readonly Scene _scene;

    internal SceneObjectList(Scene scene)
    {
        _scene = scene;
    }

    /// <summary>
    /// Adds initial objects without waking runtime systems. The scene still assigns ownership, then announces
    /// itself once it is built.
    /// </summary>
    internal void AddRangeSilently(IEnumerable<GameObject> gameObjects)
    {
        foreach (GameObject gameObject in gameObjects)
        {
            gameObject.AssignScene(_scene);
            base.Add(gameObject);
        }
    }

    private void Changed() => _scene.NotifyGameObjectsChanged();

    public new void Add(GameObject item)
    {
        base.Add(item);
        Changed();
    }

    public new void AddRange(IEnumerable<GameObject> collection)
    {
        base.AddRange(collection);
        Changed();
    }

    public new void Insert(int index, GameObject item)
    {
        base.Insert(index, item);
        Changed();
    }

    public new void InsertRange(int index, IEnumerable<GameObject> collection)
    {
        base.InsertRange(index, collection);
        Changed();
    }

    public new bool Remove(GameObject item)
    {
        bool removed = base.Remove(item);
        if (removed)
        {
            if (item.scene == _scene)
            {
                item.AssignScene(null);
            }

            Changed();
        }

        return removed;
    }

    public new void RemoveAt(int index)
    {
        GameObject removed = base[index];
        base.RemoveAt(index);
        if (removed.scene == _scene)
        {
            removed.AssignScene(null);
        }

        Changed();
    }

    public new int RemoveAll(Predicate<GameObject> match)
    {
        List<GameObject> removed = [.. base.FindAll(match)];
        int count = base.RemoveAll(match);
        if (count > 0)
        {
            foreach (GameObject gameObject in removed)
            {
                if (gameObject.scene == _scene)
                {
                    gameObject.AssignScene(null);
                }
            }

            Changed();
        }

        return count;
    }

    public new void RemoveRange(int index, int count)
    {
        List<GameObject> removed = base.GetRange(index, count);
        base.RemoveRange(index, count);
        foreach (GameObject gameObject in removed)
        {
            if (gameObject.scene == _scene)
            {
                gameObject.AssignScene(null);
            }
        }

        Changed();
    }

    public new void Clear()
    {
        if (Count == 0)
        {
            return;
        }

        GameObject[] removed = [.. this];
        base.Clear();
        foreach (GameObject gameObject in removed)
        {
            if (gameObject.scene == _scene)
            {
                gameObject.AssignScene(null);
            }
        }

        Changed();
    }

    public new void Reverse()
    {
        base.Reverse();
        Changed();
    }

    public new void Reverse(int index, int count)
    {
        base.Reverse(index, count);
        Changed();
    }

    public new void Sort()
    {
        base.Sort();
        Changed();
    }

    public new void Sort(Comparison<GameObject> comparison)
    {
        base.Sort(comparison);
        Changed();
    }

    public new void Sort(IComparer<GameObject>? comparer)
    {
        base.Sort(comparer);
        Changed();
    }

    public new void Sort(int index, int count, IComparer<GameObject>? comparer)
    {
        base.Sort(index, count, comparer);
        Changed();
    }

    public new GameObject this[int index]
    {
        get => base[index];
        set
        {
            GameObject previous = base[index];
            base[index] = value;
            if (previous.scene == _scene)
            {
                previous.AssignScene(null);
            }

            Changed();
        }
    }
}