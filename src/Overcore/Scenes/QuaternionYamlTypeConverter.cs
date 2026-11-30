using System.Globalization;
using System.Numerics;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Overcore.Serialization;

/// <summary>
/// Serializes a <see cref="Quaternion"/> as a flow sequence <c>[x, y, z, w]</c>, the shape the asset YAML uses for
/// rotations — the same convention as <see cref="Vector3YamlTypeConverter"/>.
/// </summary>
public class QuaternionYamlTypeConverter : IYamlTypeConverter
{
    public bool Accepts(Type type)
    {
        return type == typeof(Quaternion);
    }

    // The nestedObjectDeserializer parameter is required by the interface, even if unused here.
    public object ReadYaml(IParser parser, Type type, ObjectDeserializer nestedObjectDeserializer)
    {
        parser.Consume<SequenceStart>();

        float x = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        float y = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        float z = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        float w = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);

        parser.Consume<SequenceEnd>();

        return Quaternion.Normalize(new Quaternion(x, y, z, w));
    }

    // The nestedObjectSerializer parameter is required by the interface, even if unused here.
    public void WriteYaml(IEmitter emitter, object value, Type type, ObjectSerializer nestedObjectSerializer)
    {
        Quaternion rotation = (Quaternion)value;
        emitter.Emit(new SequenceStart(null, null, false, SequenceStyle.Flow));
        emitter.Emit(new Scalar(rotation.X.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(rotation.Y.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(rotation.Z.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(rotation.W.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new SequenceEnd());
    }
}
