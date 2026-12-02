using System.Globalization;
using System.Numerics;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Overcore.Serialization;

/// <summary>
/// Reads and writes a <see cref="Matrix4x4"/> as a flow sequence of its sixteen fields in
/// <c>M11..M44</c> order — the shape <c>BindPoseInverses:</c> carries in a <c>.skeletons.yaml</c> file.
/// </summary>
public class Matrix4x4YamlTypeConverter : IYamlTypeConverter
{
    public bool Accepts(Type type)
    {
        return type == typeof(Matrix4x4);
    }

    // The nestedObjectDeserializer parameter is required by the interface, even if unused here.
    public object ReadYaml(IParser parser, Type type, ObjectDeserializer nestedObjectDeserializer)
    {
        // We are expecting a sequence of sixteen scalars.
        parser.Consume<SequenceStart>();

        Matrix4x4 matrix = default;

        matrix.M11 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M12 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M13 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M14 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M21 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M22 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M23 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M24 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M31 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M32 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M33 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M34 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M41 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M42 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M43 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
        matrix.M44 = float.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);

        parser.Consume<SequenceEnd>();

        return matrix;
    }

    // The nestedObjectSerializer parameter is required by the interface, even if unused here.
    public void WriteYaml(IEmitter emitter, object value, Type type, ObjectSerializer nestedObjectSerializer)
    {
        Matrix4x4 matrix = (Matrix4x4)value;

        emitter.Emit(new SequenceStart(null, null, false, SequenceStyle.Flow));
        emitter.Emit(new Scalar(matrix.M11.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M12.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M13.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M14.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M21.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M22.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M23.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M24.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M31.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M32.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M33.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M34.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M41.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M42.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M43.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new Scalar(matrix.M44.ToString(CultureInfo.InvariantCulture)));
        emitter.Emit(new SequenceEnd());
    }
}
