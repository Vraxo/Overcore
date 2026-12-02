# Mesh colliders and collision-mesh cooking

Overcore's `MeshCollider` is Unity's free-form collider reimplemented against BepuPhysics: a render mesh or a
separate collision mesh becomes a concave triangle surface or a convex rigid-body shape. The component is only the
public face. The contract includes cooking, asset loading, the rigid-body pose, and every query path — a mesh that
stops a rigid body but not a ray or the character controller is not a working mesh collider.

## Component contract

```csharp
var collider = gameObject.AddComponent(new MeshCollider
{
    SharedMesh = collisionMesh,             // or MeshName for a serialized asset reference
    Convex = false,                        // concave environment surface
    CookingOptions = MeshColliderCookingOptions.Everything,
    SubmeshMask = ~0                       // every submesh
});
```

- `SharedMesh` is the runtime mesh. It is hidden from serialization because a scene writes its stable key as `Mesh`;
  `MeshName` exposes that key in code and the inspector and accepts the same qualified key used by `MeshRenderer`
  (`Assets/Level.glb#Architecture` or a bare import name). Loading also accepts the legacy/inline `MeshName` key.
- `UseRenderMesh` defaults to true. With no explicit `SharedMesh`, a co-located `MeshRenderer.Mesh` is used. Set an
  explicit mesh to decouple simplified collision geometry from detailed rendering; set `UseRenderMesh` false when an
  unassigned collider must stay empty even beside a renderer.
- `Convex = false` builds a Bepu triangle `Mesh`. It is the environment path: static colliders and kinematic bodies.
  A non-kinematic, non-static `RigidBody` rejects a concave mesh with a readable error, as Unity does.
- `Convex = true` builds a Bepu `ConvexHull` from the cooked points. It can move dynamically and collide with other
  convex shapes. Bepu recenters a hull around its computed center; the physics pose includes that center offset so
  collision and rendering remain coincident.
- `SubmeshMask` includes submesh *ordinal* `n` when bit `n` is set. `~0` cooks all of them. Source triangle numbers
  still refer to the original mesh's index buffer, not the compacted cooked buffer.
- `IsTrigger`, friction, bounciness, layers, center, enable/disable, prefab cloning and scene persistence use the
  existing `Collider` behavior.

`MeshColliderCookingOptions` uses Unity's flag names and values. `EnableMeshCleaning` removes degenerate triangles;
`WeldColocatedVertices` shares exactly co-located points. Invalid indices and non-finite positions are always rejected
because they are malformed input rather than a performance choice. Bepu owns the native midphase, so
`CookForFasterSimulation` and `UseFastMidphase` are compatibility hints rather than promises to reproduce PhysX's
private data structures. Overcore always builds an acceleration structure for its own queries.

`Physics.BakeMesh(mesh, convex, options, submeshMask)` prepares the shared CPU cooking result before play or during a
loading screen. `MeshCollider.Recook()` invalidates a procedural mesh's cached result after its arrays are edited in
place and rebuilds every live collider sharing that mesh. Assigning another mesh or changing cooking settings
invalidates the component automatically.

## One geometry, every consumer

Cooking produces immutable, shared CPU data: cleaned points, source-mapped triangles, local bounds, topology
information, and a triangle BVH. A `ConditionalWeakTable` shares that result between components using the same `Mesh`
instance, options, submesh selection and convexity without keeping an otherwise-unused asset alive. Convex cooking uses
Bepu to generate the hull, copies its faces into this managed geometry, and releases the temporary native pool. Queries
therefore test the hull rather than hidden source-mesh concavities. Native Bepu buffers belong to each registered shape
and are returned to that shape's `BufferPool` by the existing removal path.

The BVH is not an editor-only accelerator. It is used by:

- `Physics.Raycast` and `RaycastAll`, including closest-hit ordering and `RaycastHit.TriangleIndex`;
- sphere, oriented-box and capsule casts;
- sphere, box, capsule and mesh overlap checks, including trigger dispatch;
- `CharacterController.Move`, its downward probes, step attempts and spawn-overlap recovery;
- `Collider.Bounds`, `ClosestPoint` and `ContainsPoint` for closed meshes.

Rays use Bepu's one-sided triangle test. Casts use segment–triangle distance and conservative advancement: the
current separation is always a safe maximum travel distance, so a fast capsule cannot step over a thin triangle.
Sphere casts are the degenerate one-point form of the same capsule path rather than an AABB approximation. Overlap
broad phases transform the query's world bounds into mesh-local space before walking the BVH; narrow phases test the
posed triangles in world space, which keeps rotated and non-uniformly scaled meshes consistent.

Non-mesh colliders retain their existing query implementations. A hit on any primitive reports `TriangleIndex == -1`.
Concave mesh hits report the original source triangle; generated convex-hull faces report `-1` because they need not
correspond to any single source triangle. Closed meshes also handle volumes wholly contained inside them, where no
surface triangle crosses the query.

## Lifecycle and limits

- Empty meshes, empty submesh selections and meshes with no usable triangles register as queryable components but do
  not create a Bepu shape. They collide with nothing.
- Scale is applied by Bepu and by the query pose rather than destructive vertex baking. Zero scale components are
  clamped to a tiny magnitude to keep inverse transforms finite. Negative scale uses inverse-transpose normals and,
  for an odd number of reflected axes, reverses one-sided winding just as the posed Bepu triangles do.
- Convex hulls need a non-degenerate three-dimensional point set. A planar or point-like hull is rejected with a
  warning rather than handing Bepu invalid inertia.
- Concave moving triangle soup is deliberately not a dynamic-body feature. Use convex pieces or compound primitive
  bodies. Concave mesh–mesh dynamic collision is not implied by static environment support.
- `ContainsPoint` reports containment only when cooking found a closed edge-manifold surface. An open floor, wall or
  triangle soup has a surface but no mathematically defined inside.
- Editing a mesh's position/index arrays in place is explicit invalidation territory: call `Recook()`. Replacing
  `SharedMesh` needs no manual step. Cooked data is shared; mutable source arrays are not copied back or rewritten.
- There is no binary PhysX cooked-data compatibility claim. The cooked format is Overcore/Bepu data, and runtime
  serialization stores the mesh asset reference and cooking settings, not native pointers.

## Editor and import integration

**Add Component → Mesh Collider** creates the component. Its inspector exposes the asset key, convex/cooking/submesh
settings, a **Recook Mesh** action, source/degenerate/closed-surface diagnostics, and warnings for dynamic concavity or
skinned bind-pose geometry. Dropping a mesh asset onto `MeshName` resolves `SharedMesh`. The viewport's physics
wireframes draw the posed cooked triangles rather than renderer bounds.

`ModelImporter.Import(path, generateColliders: true)` opts each imported render node into mesh collision;
`convexColliders: true` selects hulls instead. `GenerateMeshColliders(importedModel)` applies the same operation after
import and is idempotent for objects that already have a `MeshCollider`. Skinned meshes remain bind-pose collision;
they do not automatically follow animation.

## Acceptance coverage

`tests/Overcore.Tests/World/MeshColliderTests.cs` pins the contract with generated meshes and a real `PhysicsSystem`:
cooking and source indices, transformed rays, backfaces, convex dynamics, concave-body rejection, sphere/capsule
casts, overlaps and triggers, character grounding and stepping, shared cooked data, native-shape independence after
one instance is disabled, catalog registration, and YAML asset-reference round trips.
