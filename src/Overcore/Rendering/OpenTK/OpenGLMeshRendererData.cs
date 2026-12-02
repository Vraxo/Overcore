using Overcore.Components;
using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

internal class OpenGLMeshRendererData : IDisposable
{
    public readonly int VaoHandle;
    public readonly int VboHandle;
    public readonly int EboHandle;
    public readonly int IndexCount;

    private readonly Mesh _mesh;
    private readonly Vertex[] _sourceVertices;
    private readonly Vertex[] _drawnVertices;
    private int _lastMorphVersion = int.MinValue;
    private bool _bufferHoldsDrawn;
    private bool _disposed;

    public OpenGLMeshRendererData(Mesh mesh)
    {
        _mesh = mesh;
        _sourceVertices = mesh.Vertices;
        _drawnVertices = mesh.Vertices.ToArray();
        IndexCount = mesh.Indices.Length;

        VaoHandle = GL.GenVertexArray();
        GL.BindVertexArray(VaoHandle);

        VboHandle = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, VboHandle);
        GL.BufferData(BufferTarget.ArrayBuffer, (IntPtr)(Vertex.SizeInBytes * mesh.Vertices.Length), mesh.Vertices, BufferUsageHint.StaticDraw);

        EboHandle = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, EboHandle);
        // 32-bit indices: a skinned character passes 65,535 vertices and a ushort index wraps there.
        GL.BufferData(BufferTarget.ElementArrayBuffer, (IntPtr)(sizeof(uint) * mesh.Indices.Length), mesh.Indices, BufferUsageHint.StaticDraw);

        const int posBytes = 3 * 4;
        const int normalBytes = 3 * 4;
        const int colorBytes = 4 * 4;
        const int texCoordBytes = 2 * 4;
        const int boneIndicesBytes = 4 * 4;
        const int boneWeightsBytes = 4 * 4;

        // Position (location = 0)
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, 0);

        // Normal (location = 1)
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes);

        // Color (location = 2)
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes);

        // TexCoord (location = 3)
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes + colorBytes);

        // TEXCOORD_1 (location = 6), for materials selecting the second glTF coordinate set.
        GL.EnableVertexAttribArray(6);
        GL.VertexAttribPointer(6, 2, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes,
            posBytes + normalBytes + colorBytes + texCoordBytes);

        // Bone indices and weights (locations 4 and 5). The scene shader does not declare them, so they cost the
        // static pipeline nothing, and the skinning shader reads them where they are.
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribPointer(
            4, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes,
            posBytes + normalBytes + colorBytes + (2 * texCoordBytes));

        GL.EnableVertexAttribArray(5);
        GL.VertexAttribPointer(
            5, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes,
            posBytes + normalBytes + colorBytes + (2 * texCoordBytes) + boneIndicesBytes);

        GL.BindVertexArray(0);
    }

    /// <summary>
    /// The one CPU deformation: blend shapes. A morph target moves the modelled vertex on the CPU and the bones
    /// move what it became on the GPU, so the buffer carries the morphed bind pose. The upload is guarded by
    /// <see cref="SkinnedMesh.BlendShapeVersion"/> — a frame with unchanged weights does not touch the buffer —
    /// and a mesh that loses its morphs gets its bind pose back rather than keeping the last deformed buffer.
    /// </summary>
    public void UpdateBlendShapes(SkinnedMesh? skinnedMesh)
    {
        bool hasMorphs = _mesh.MorphTargets.Count > 0 && skinnedMesh is { BlendShapeCount: > 0 };
        int morphVersion = skinnedMesh?.BlendShapeVersion ?? int.MinValue;

        if (!hasMorphs)
        {
            if (_bufferHoldsDrawn)
            {
                Upload(_sourceVertices);
                _bufferHoldsDrawn = false;
                _lastMorphVersion = int.MinValue;
            }

            return;
        }

        if (_bufferHoldsDrawn && morphVersion == _lastMorphVersion)
        {
            return;
        }

        for (int i = 0; i < _sourceVertices.Length; i++)
        {
            Vertex source = _sourceVertices[i];
            source.Position = BlendShapes.MorphPosition(source.Position, _mesh.MorphTargets, skinnedMesh!.BlendShapeWeights, i);
            _drawnVertices[i] = source;
        }

        Upload(_drawnVertices);
        _lastMorphVersion = morphVersion;
        _bufferHoldsDrawn = true;
    }

    private void Upload(Vertex[] vertices)
    {
        GL.BindBuffer(BufferTarget.ArrayBuffer, VboHandle);
        GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero,
            (IntPtr)(Vertex.SizeInBytes * vertices.Length), vertices);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            GL.DeleteBuffer(VboHandle);
            GL.DeleteBuffer(EboHandle);
            GL.DeleteVertexArray(VaoHandle);
            _disposed = true;
        }
    }
}