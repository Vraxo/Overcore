// SDK-free validation substitutes. These are NOT linked into any engine or test project.
// Real input, components, layout, rounded-rectangle geometry, text layout, headless window, protocol and YAML
// sources are compiled. Only scene ownership/lifecycle orchestration, texture decoding and native APIs are isolated.
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;

namespace Overcore.Core
{
    public sealed class GameObject
    {
        private readonly List<Overcore.Components.Component> _components = [];
        public bool ActiveInHierarchy { get; set; } = true;
        public string Name { get; set; }
        public Transform Transform { get; }
        public GameObject(string name = "Test") { Name = name; Transform = new(this); }
        public T AddComponent<T>(T component) where T : Overcore.Components.Component
        { _components.Add(component); component.GameObject = this; return component; }
        public T? GetComponent<T>() where T : Overcore.Components.Component => _components.OfType<T>().FirstOrDefault();
        public IEnumerable<T> GetComponents<T>() where T : Overcore.Components.Component => _components.OfType<T>();
    }
    public sealed class Transform(GameObject gameObject)
    {
        private Transform? _parent;
        public GameObject GameObject { get; } = gameObject;
        public List<Transform> Children { get; } = [];
        public Transform? Parent
        {
            get => _parent;
            set { _parent?.Children.Remove(this); _parent = value; _parent?.Children.Add(this); }
        }
    }
    public static class ImageLoader
    {
        // Selected UI regressions exercise rounded geometry, not texture-alpha masks or image decoding.
        public static ImageData? LoadFromFile(string path, bool flipVertical = true) => null;
    }
}
