using System.Numerics;

namespace Overcore.InputSystem;

public sealed class InputBindingPart
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Null uses the authored path. Empty deliberately unbinds this part.</summary>
    public string? OverridePath { get; internal set; }
    public string EffectivePath => OverridePath ?? Path;
    internal InputBindingPart Clone() => (InputBindingPart)MemberwiseClone();
}

/// <summary>A simple binding, 1D/2D composite or modifier chord. IDs survive edits, cloning and rebinding.</summary>
public sealed class InputBinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string Groups { get; set; } = "";
    public InputCompositeType Composite { get; set; }
    public bool NormalizeComposite { get; set; } = true;
    public List<InputBindingPart> Parts { get; set; } = [];
    public List<InputProcessor> Processors { get; set; } = [];
    /// <summary>Null uses the authored path. Empty deliberately unbinds this binding.</summary>
    public string? OverridePath { get; internal set; }
    public string EffectivePath => OverridePath ?? Path;

    public InputBinding With(string part, string path)
    {
        if (Composite == InputCompositeType.None) throw new InvalidOperationException("Only composites have parts.");
        Parts.Add(new InputBindingPart { Name = part, Path = InputControlPath.Normalize(path) });
        return this;
    }

    public InputBinding WithProcessor(InputProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        Processors.Add(processor);
        return this;
    }

    internal bool MatchesGroup(string? group) => string.IsNullOrEmpty(group) || string.IsNullOrEmpty(Groups)
        || Groups.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(group, StringComparer.OrdinalIgnoreCase);

    internal (Vector2 Value, InputControl? Control) Read(InputAction action)
    {
        Vector2 value;
        InputControl? control;
        if (Composite == InputCompositeType.None)
        {
            (value, control) = action.Runtime!.ReadBinding(EffectivePath, action.Map);
        }
        else
        {
            InputControl? driving = null;
            float strongest = 0;
            float Part(string name)
            {
                float result = 0;
                foreach (InputBindingPart part in Parts.Where(part => string.Equals(part.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    (Vector2 partValue, InputControl? source) = action.Runtime!.ReadBinding(part.EffectivePath, action.Map);
                    if (MathF.Abs(partValue.X) > MathF.Abs(result)) result = partValue.X;
                    if (partValue.LengthSquared() > strongest)
                    {
                        driving = source;
                        strongest = partValue.LengthSquared();
                    }
                }
                return result;
            }
            if (Composite == InputCompositeType.Modifier)
            {
                bool modifier = Part("Modifier") >= action.PressPoint;
                value = modifier ? new Vector2(Part("Binding"), 0) : Vector2.Zero;
            }
            else if (Composite == InputCompositeType.Axis)
            {
                value = new Vector2(Part("Positive") - Part("Negative"), 0);
            }
            else
            {
                float x = Part("Right") - Part("Left");
                float y = Part("Up") - Part("Down");
                value = new Vector2(x, y);
                if (NormalizeComposite && value.LengthSquared() > 1) value = Vector2.Normalize(value);
            }
            control = driving;
        }

        if (action.ValueType == InputValueType.Axis) value.Y = 0;
        foreach (InputProcessor processor in Processors) value = processor.Process(value, action.ValueType);
        return (InputValues.IsFinite(value) ? value : Vector2.Zero, control);
    }

    internal InputBinding Clone() => new()
    {
        Id = Id, Path = Path, Groups = Groups, Composite = Composite, NormalizeComposite = NormalizeComposite,
        Parts = Parts.Select(part => part.Clone()).ToList(),
        Processors = Processors.Select(processor => processor.Clone()).ToList(), OverridePath = OverridePath
    };
}
