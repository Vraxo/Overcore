using Overcore.Components;
using Overcore.Rendering.Pipeline;
using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// One mesh's instanced VAO: the same vertex/index buffers as <see cref="OpenGLMeshRendererData"/>, plus the
/// per-instance buffer the instanced stage reads at locations 7–11.
/// </summary>
/// <remarks>
/// A separate VAO is not duplication for its own sake: attribute divisors are VAO state in OpenGL, so the
/// instanced layout cannot share the static VAO without changing every non-instanced draw through it. The
/// vertex and index data are therefore uploaded once per mesh here as well — the same trade the skinned data
/// makes with its own buffers — and the instance buffer streams: capacity starts where the particle renderer's
/// does and doubles, because a run's instance count is a scene's choice, not a constant anyone can guess.
/// </remarks>
internal sealed class OpenGLInstancedMeshData : IDisposable
{
    private const int InitialInstanceCapacity = 256;

    public readonly int VaoHandle;

    private readonly int _vboHandle;
    private readonly int _eboHandle;
    private readonly int _instanceVboHandle;
    private InstanceData[] _instanceScratch = new InstanceData[InitialInstanceCapacity];
    private int _instanceCapacity = InitialInstanceCapacity;
    private bool _disposed;

    public OpenGLInstancedMeshData(Mesh mesh)
    {
        VaoHandle = GL.GenVertexArray();
        GL.BindVertexArray(VaoHandle);

        _vboHandle = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vboHandle);
        GL.BufferData(BufferTarget.ArrayBuffer, (IntPtr)(Vertex.SizeInBytes * mesh.Vertices.Length), mesh.Vertices, BufferUsageHint.StaticDraw);

        _eboHandle = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _eboHandle);
        GL.BufferData(BufferTarget.ElementArrayBuffer, (IntPtr)(sizeof(uint) * mesh.Indices.Length), mesh.Indices, BufferUsageHint.StaticDraw);

        // The per-vertex attribs, at the same locations and offsets OpenGLMeshRendererData sets: one layout, two
        // VAOs, so a mesh's vertices mean the same in both.
        const int posBytes = 3 * 4;
        const int normalBytes = 3 * 4;
        const int colorBytes = 4 * 4;
        const int texCoordBytes = 2 * 4;
        const int boneIndicesBytes = 4 * 4;

        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes);
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes);
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes + colorBytes);
        GL.EnableVertexAttribArray(6);
        GL.VertexAttribPointer(6, 2, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes + colorBytes + texCoordBytes);
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes + colorBytes + (2 * texCoordBytes));
        GL.EnableVertexAttribArray(5);
        GL.VertexAttribPointer(5, 4, VertexAttribPointerType.Float, false, (int)Vertex.SizeInBytes, posBytes + normalBytes + colorBytes + (2 * texCoordBytes) + boneIndicesBytes);

        _instanceVboHandle = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVboHandle);
        GL.BufferData(BufferTarget.ArrayBuffer, (IntPtr)(InstanceData.SizeInBytes * _instanceCapacity), IntPtr.Zero, BufferUsageHint.StreamDraw);

        // One column per location, advancing once per instance: locations 7–10 are the matrix the shader builds
        // with mat4(...), 11 the tint lane. Offsets are columns of 16 bytes each — see InstanceData.
        for (int column = 0; column < 4; column++)
        {
            int location = 7 + column;
            GL.EnableVertexAttribArray(location);
            GL.VertexAttribPointer(location, 4, VertexAttribPointerType.Float, false, InstanceData.SizeInBytes, column * 4 * sizeof(float));
            GL.VertexAttribDivisor(location, 1);
        }

        GL.EnableVertexAttribArray(11);
        GL.VertexAttribPointer(11, 4, VertexAttribPointerType.Float, false, InstanceData.SizeInBytes, 4 * 4 * sizeof(float));
        GL.VertexAttribDivisor(11, 1);

        GL.BindVertexArray(0);
    }

    /// <summary>Uploads one run's instances — the caller has this VAO's program in use and the VAO bound here.</summary>
    public void UploadInstances(IReadOnlyList<RenderInstance> instances)
    {
        EnsureCapacity(instances.Count);

        for (int i = 0; i < instances.Count; i++)
        {
            RenderInstance instance = instances[i];
            _instanceScratch[i] = InstanceData.FromMatrix(instance.Model, instance.Tint);
        }

        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVboHandle);
        GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero,
            (IntPtr)(InstanceData.SizeInBytes * instances.Count), _instanceScratch);
    }

    /// <summary>
    /// Uploads one script run's instances (§8 increment 6) — the same packing as the object runs, from
    /// matrices the caller placed by hand.
    /// </summary>
    public void UploadInstances(IReadOnlyList<ScriptInstance> instances)
    {
        EnsureCapacity(instances.Count);

        for (int i = 0; i < instances.Count; i++)
        {
            ScriptInstance instance = instances[i];
            _instanceScratch[i] = InstanceData.FromMatrix(instance.Model, instance.Tint);
        }

        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVboHandle);
        GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero,
            (IntPtr)(InstanceData.SizeInBytes * instances.Count), _instanceScratch);
    }

    private void EnsureCapacity(int count)
    {
        if (count <= _instanceCapacity)
        {
            return;
        }

        while (_instanceCapacity < count)
        {
            _instanceCapacity *= 2;
        }

        _instanceScratch = new InstanceData[_instanceCapacity];
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVboHandle);
        GL.BufferData(BufferTarget.ArrayBuffer, (IntPtr)(InstanceData.SizeInBytes * _instanceCapacity), IntPtr.Zero, BufferUsageHint.StreamDraw);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            GL.DeleteBuffer(_instanceVboHandle);
            GL.DeleteBuffer(_vboHandle);
            GL.DeleteBuffer(_eboHandle);
            GL.DeleteVertexArray(VaoHandle);
            _disposed = true;
        }
    }
}
