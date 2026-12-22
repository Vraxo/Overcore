using Overcore.Core;
using System.Numerics;
using System.Text;

namespace Overcore.AI;

/// <summary>The value kinds a blackboard key can hold — Unreal's typed blackboard entries, minus the editor.</summary>
public enum BlackboardValueType
{
    Float,
    Int,
    Bool,
    Vector3,
    String,
    Object,
}

/// <summary>
/// One typed blackboard entry declaration: a key, its value kind, and the default a fresh
/// blackboard starts from. This is the schema a <see cref="BehaviorTree"/> carries and every
/// instance blackboard is seeded with — the equivalent of Unreal's Blackboard asset keys.
/// </summary>
public sealed class BlackboardEntryDefinition
{
    public BlackboardEntryDefinition(string key, BlackboardValueType type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Type = type;
    }

    public string Key { get; }

    public BlackboardValueType Type { get; }

    public float FloatDefault { get; set; }

    public int IntDefault { get; set; }

    public bool BoolDefault { get; set; }

    public Vector3 VectorDefault { get; set; } = Vector3.Zero;

    public string StringDefault { get; set; } = string.Empty;

    /// <summary>Objects (<see cref="GameObject"/> references) have no serializable default: a fresh target is nobody.</summary>
    public GameObject? ObjectDefault { get; set; }

    public object? DefaultValue => Type switch
    {
        BlackboardValueType.Float => FloatDefault,
        BlackboardValueType.Int => IntDefault,
        BlackboardValueType.Bool => BoolDefault,
        BlackboardValueType.Vector3 => VectorDefault,
        BlackboardValueType.String => StringDefault,
        BlackboardValueType.Object => ObjectDefault,
        _ => null,
    };

    public static BlackboardEntryDefinition Float(string key, float defaultValue = 0f) =>
        new(key, BlackboardValueType.Float) { FloatDefault = defaultValue };

    public static BlackboardEntryDefinition Int(string key, int defaultValue = 0) =>
        new(key, BlackboardValueType.Int) { IntDefault = defaultValue };

    public static BlackboardEntryDefinition Bool(string key, bool defaultValue = false) =>
        new(key, BlackboardValueType.Bool) { BoolDefault = defaultValue };

    public static BlackboardEntryDefinition Vector(string key, Vector3 defaultValue = default) =>
        new(key, BlackboardValueType.Vector3) { VectorDefault = defaultValue };

    public static BlackboardEntryDefinition String(string key, string defaultValue = "") =>
        new(key, BlackboardValueType.String) { StringDefault = defaultValue };

    public static BlackboardEntryDefinition Object(string key) =>
        new(key, BlackboardValueType.Object);
}

/// <summary>
/// The per-instance typed memory a behavior tree runs against — Unreal's <c>UBlackboardComponent</c>,
/// reimplemented as a plain deterministic store. Keys are declared by a schema
/// (<see cref="BlackboardEntryDefinition"/> list, usually the tree asset's) so defaults exist before
/// any script writes; undeclared keys can still be created by writing, because a bot driver in C#
/// should not have to declare every scratch value up front.
/// </summary>
/// <remarks>
/// Values are typed at the accessor: reading a <see cref="BlackboardValueType.Float"/> key through
/// <see cref="GetBool"/> throws rather than silently converting, so a tree that disagrees with its
/// driver script fails loudly on the first tick instead of behaving oddly forever. Writes fire
/// <see cref="ValueChanged"/> only when the value actually changes. Key hashes follow the same
/// FNV-1a the Animator parameters use (<c>docs/animation.md</c> §4.1) — ours, not Unreal's.
/// </remarks>
public sealed class Blackboard
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BlackboardEntryDefinition> _definitions = new(StringComparer.Ordinal);

    public Blackboard()
    {
    }

    public Blackboard(IEnumerable<BlackboardEntryDefinition>? schema)
    {
        if (schema is null)
        {
            return;
        }

        foreach (BlackboardEntryDefinition entry in schema)
        {
            ArgumentNullException.ThrowIfNull(entry);
            _definitions[entry.Key] = entry;
            _values[entry.Key] = entry.DefaultValue;
        }
    }

    /// <summary>The declared schema, by key. Undeclared keys written later do not join it.</summary>
    public IReadOnlyDictionary<string, BlackboardEntryDefinition> Definitions => _definitions;

    /// <summary>Raised with the key whenever a write actually changes a value. Schema seeding never raises it.</summary>
    public event Action<string>? ValueChanged;

    /// <summary>FNV-1a over the key's UTF-8 bytes — the same hash family as Animator parameters.</summary>
    public static int KeyHash(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        uint hash = 2166136261u;
        foreach (byte b in Encoding.UTF8.GetBytes(key))
        {
            hash = (hash ^ b) * 16777619u;
        }

        return unchecked((int)hash);
    }

    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>Drops a value entirely (reads fall back to the type default again). Declared defaults are not restored.</summary>
    public bool Remove(string key)
    {
        bool removed = _values.Remove(key);
        if (removed)
        {
            ValueChanged?.Invoke(key);
        }

        return removed;
    }

    public void Clear()
    {
        _values.Clear();
    }

    // --- typed values ------------------------------------------------ education: one family per kind ---

    public float GetFloat(string key) => GetFloat(key, 0f);

    public float GetFloat(string key, float fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _values.TryGetValue(key, out object? value) ? floatValue(key, value) : fallback;
    }

    public void SetFloat(string key, float value) => Set(key, value);

    public int GetInt(string key) => GetInt(key, 0);

    public int GetInt(string key, int fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_values.TryGetValue(key, out object? value) || value is null)
        {
            return fallback;
        }

        return value switch
        {
            int i => i,
            float f => (int)f,
            _ => throw TypeMismatch(key, BlackboardValueType.Int, value),
        };
    }

    public void SetInt(string key, int value) => Set(key, value);

    public bool GetBool(string key) => GetBool(key, false);

    public bool GetBool(string key, bool fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _values.TryGetValue(key, out object? value) ? boolValue(key, value) : fallback;
    }

    public void SetBool(string key, bool value) => Set(key, value);

    public Vector3 GetVector(string key) => GetVector(key, Vector3.Zero);

    public Vector3 GetVector(string key, Vector3 fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _values.TryGetValue(key, out object? value) ? vectorValue(key, value) : fallback;
    }

    public void SetVector(string key, Vector3 value) => Set(key, value);

    public string GetString(string key) => GetString(key, string.Empty);

    public string GetString(string key, string fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_values.TryGetValue(key, out object? value) || value is null)
        {
            return fallback;
        }

        return value is string s
            ? s
            : throw TypeMismatch(key, BlackboardValueType.String, value);
    }

    public void SetString(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Set(key, value);
    }

    /// <summary>The object stored under <paramref name="key"/>, or null when unset — a perception target, a focus point's owner.</summary>
    public GameObject? GetObject(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_values.TryGetValue(key, out object? value) || value is null)
        {
            return null;
        }

        return value is GameObject go
            ? go
            : throw TypeMismatch(key, BlackboardValueType.Object, value);
    }

    public void SetObject(string key, GameObject? value) => Set(key, value);

    // --- shared-kind helpers ------------------------------------------------

    private void Set(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        bool hadValue = _values.TryGetValue(key, out object? previous);
        _values[key] = value;
        if (!hadValue || !Equals(previous, value))
        {
            ValueChanged?.Invoke(key);
        }
    }

    private static float floatValue(string key, object? value) => value switch
    {
        float f => f,
        int i => i,
        null => 0f,
        _ => throw TypeMismatch(key, BlackboardValueType.Float, value),
    };

    private static bool boolValue(string key, object? value) => value switch
    {
        bool b => b,
        null => false,
        _ => throw TypeMismatch(key, BlackboardValueType.Bool, value),
    };

    private static Vector3 vectorValue(string key, object? value) => value switch
    {
        Vector3 v => v,
        null => Vector3.Zero,
        _ => throw TypeMismatch(key, BlackboardValueType.Vector3, value),
    };

    private static InvalidOperationException TypeMismatch(string key, BlackboardValueType expected, object actual) =>
        new($"Blackboard key '{key}' holds a {actual.GetType().Name} value, not a {expected} one. " +
            "Read/write each key through its own typed accessor.");
}
