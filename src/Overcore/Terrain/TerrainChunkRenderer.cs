using Overcore.Components;

namespace Overcore.Terrain;

/// <summary>
/// A generated piece of terrain in the scene: a render mesh and, when the owner asks for it, the static mesh
/// collider that goes with it. Never authored and never saved.
/// </summary>
/// <remarks>
/// The object is deliberately <em>not</em> a child of the terrain and is deliberately absent from the scene's
/// object list. It is a runtime implementation detail of <see cref="Terrain"/>. Its world transform is
/// synchronized by the owner, and <see cref="TerrainRuntime"/> submits it to the renderer.
/// </remarks>
internal sealed class TerrainChunkRenderer : Component
{
    private MeshRenderer? _renderer;
    private MeshCollider? _collider;
    private bool _wantShadows = true;

    public required TerrainMeshChunk Chunk { get; init; }

    /// <summary>Whether the chunk renderer writes into the shadow maps.</summary>
    public bool CastShadows
    {
        get => _wantShadows;
        set
        {
            _wantShadows = value;
            if (_renderer is not null)
            {
                _renderer.CastShadows = value ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }
        }
    }

    public override void Awake()
    {
        _renderer = GameObject?.GetComponent<MeshRenderer>();
        _collider = GameObject?.GetComponent<MeshCollider>();
        if (_collider is not null)
        {
            _collider.RegistrationGate = static chunk =>
                chunk.GameObject?.GetComponent<TerrainChunkRenderer>() is { } owner
                && TerrainRuntime.CanRegisterChunk(owner);
            _collider.RefreshRegistration();
        }

        ApplyRendererSettings();
    }

    public override void OnEnable()
    {
        if (_renderer is not null)
        {
            _renderer.Enabled = true;
        }

        if (_collider is not null)
        {
            _collider.Enabled = true;
            _collider.RefreshRegistration();
        }
    }

    public override void OnDisable()
    {
        if (_renderer is not null)
        {
            _renderer.Enabled = false;
        }

        if (_collider is not null)
        {
            _collider.Enabled = false;
            _collider.RefreshRegistration();
        }
    }

    public override void OnDestroy()
    {
        _collider = null;
        _renderer?.Dispose();
        _renderer = null;
    }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _renderer = null;
        _collider = null;
    }

    private void ApplyRendererSettings()
    {
        if (_renderer is not null)
        {
            _renderer.CastShadows = _wantShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }
    }
}
