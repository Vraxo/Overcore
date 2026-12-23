using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;

namespace Overcore.Netcode;

/// <summary>Resources for a process with no graphics context: the built-in meshes, and no textures or audio.</summary>
public sealed class HeadlessResourceManager : ResourceManagerBase
{
    public override void LoadInitialAssets()
    {
        _meshes["Cube"] = Mesh.CreateCube();
        _meshes["Plane"] = Mesh.CreatePlane(20f);
        _meshes["Sphere"] = Mesh.CreateSphere();
        _meshes["Torus"] = Mesh.CreateTorus();
        _meshes["Cylinder"] = Mesh.CreateCylinder();
        _meshes["Capsule"] = Mesh.CreateCapsule();
        _meshes["Cone"] = Mesh.CreateCone();
        _meshes["Quad"] = Mesh.CreateQuad();
    }

    public override ITexture GetTexture(string name) => null!;

    public override Skybox GetSkybox(string name) => null!;

    public override AudioClip GetAudioClip(string name) => null!;

    public override void Dispose()
    {
    }
}
