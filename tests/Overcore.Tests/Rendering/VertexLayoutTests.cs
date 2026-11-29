using AwesomeAssertions;
using System.Runtime.InteropServices;
using Xunit;

namespace Overcore.Tests.Rendering;

public class VertexLayoutTests
{
    [Fact]
    public void VertexStrideAndFieldOffsetsMatchTheOpenGlAndVeldridLayouts()
    {
        Marshal.SizeOf<Vertex>().Should().Be((int)Vertex.SizeInBytes);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.Position)).ToInt32().Should().Be(0);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.Normal)).ToInt32().Should().Be(12);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.Color)).ToInt32().Should().Be(24);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.TexCoord)).ToInt32().Should().Be(40);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.TexCoord1)).ToInt32().Should().Be(48);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.BoneIndices)).ToInt32().Should().Be(56);
        Marshal.OffsetOf<Vertex>(nameof(Vertex.BoneWeights)).ToInt32().Should().Be(72);
        Vertex.SizeInBytes.Should().Be(88u);
    }
}
