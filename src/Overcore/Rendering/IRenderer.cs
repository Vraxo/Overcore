using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

public interface IRenderer : IDisposable
{
    bool ShowGrid { get; set; }
    bool ShowPhysicsColliders { get; set; }
    void OnWindowResized();
    void RenderFrame(Camera mainCamera, Skybox skybox, SceneFog? fog, IEnumerable<GameObject> gameObjects, IEnumerable<Light> lights, GameObject selectedObject, float windowWidth, float windowHeight, float exposure, SceneStorm? storm = null, ProceduralSky? proceduralSky = null);
    void RequestSnapshot(string path);
    void ProcessSnapshot();
}