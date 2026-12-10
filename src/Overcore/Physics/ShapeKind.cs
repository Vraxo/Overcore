using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;


/// <summary>Which of the three shapes a collider is.</summary>
internal enum ShapeKind
{
    Box,
    Sphere,
    Capsule,
    Mesh
}
