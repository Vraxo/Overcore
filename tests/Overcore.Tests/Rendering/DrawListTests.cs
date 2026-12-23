using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

public sealed class DrawListTests
{
    [Fact]
    public void ReachesWhatIsOnlyParented_AndDrawsNothingTwice()
    {
        GameObject root = new("root");
        GameObject child = new("child");
        GameObject grandchild = new("grandchild");
        GameObject other = new("other");
        child.Transform.Parent = root.Transform;
        grandchild.Transform.Parent = child.Transform;

        // A loaded scene lists a child beside its parent.
        DrawList.WithDescendants([root, other, child]).Should().Equal(root, other, child, grandchild);
    }
}
