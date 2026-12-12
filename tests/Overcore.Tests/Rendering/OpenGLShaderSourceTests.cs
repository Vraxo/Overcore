using System.Text;
using Overcore.Rendering.OpenTK;
using Xunit;

namespace Overcore.Tests.Rendering;

public class OpenGLShaderSourceTests
{
    [Theory]
    [InlineData("void main() {}", 14)]
    [InlineData("// — ×\nvoid main() {}", 24)]
    [InlineData("// 😀\nvoid main() {}", 22)]
    public void SourceLengthIsUtf8ByteCount(string source, int expected)
    {
        Assert.Equal(expected, ShaderProgram.ShaderSourceByteCount(source));
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void SceneSourcesAreNotTruncatedByUnicodeComments(string name)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName,
                   "src/OvercoreEditor/EditorResources/Shaders", name)))
            directory = directory.Parent;

        Assert.NotNull(directory);
        string source = File.ReadAllText(Path.Combine(directory.FullName,
            "src/OvercoreEditor/EditorResources/Shaders", name));
        int byteCount = ShaderProgram.ShaderSourceByteCount(source);
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        Assert.Equal(bytes.Length, byteCount);
        Assert.True(byteCount > source.Length);
        Assert.EndsWith("}", Encoding.UTF8.GetString(bytes, 0, byteCount).TrimEnd());
    }
}
