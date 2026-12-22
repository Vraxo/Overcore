using Overcore.Components;
using Overcore.Core;

namespace Overcore.Networking;

/// <summary>
/// Drives one remote player's avatar from its <see cref="LootopiaPeerReplica"/>: the replicated
/// movement sector and speed become the Animator's <c>MoveX</c>/<c>MoveY</c> (the
/// freeform-directional BlendTree2D ring <see cref="LootopiaRiggedAvatar"/> builds), and the replicated
/// pose flags become same-named bool parameters. Parameters the avatar's controller does not
/// declare are ignored by the Animator, so a locomotion-only controller needs just MoveX/MoveY.
/// The session adds and binds this component to template clones; added by hand in the editor, it
/// finds its replica by <see cref="PeerId"/> in the active <see cref="LootopiaSession"/>.
/// Dead peers hide, as Lootopia hides eliminated actors. Aim posing beyond locomotion is
/// the avatar rig's own business: <see cref="LootopiaRiggedAvatar"/> on the same object
/// poses its hip-fire floor ahead of facing (or follows an AIAimTarget); replica-driven
/// aim direction is left to the avatar — see docs/networking.md.
/// </summary>
public sealed class LootopiaRemoteAvatar : Script
{
    private const float WalkSpeedThreshold = 0.3f;
    private const float RingSpeed = 8f;

    private LootopiaPeerReplica? _replica;
    private Animator? _animator;

    /// <summary>The server id whose replica this avatar wears. Set by the session on spawn.</summary>
    public string PeerId { get; set; } = string.Empty;

    internal void Bind(LootopiaPeerReplica replica)
    {
        _replica = replica;
        PeerId = replica.Id;
        _animator = GameObject?.GetComponent<Animator>();
    }

    public override void Start()
    {
        _animator = GameObject?.GetComponent<Animator>();
        if (_replica is null && LootopiaSession.Instance is { } session
            && session.Peers.TryGetValue(PeerId, out LootopiaPeerReplica? replica))
        {
            _replica = replica;
        }
    }

    public override void Update(float deltaTime)
    {
        if (_replica is null)
        {
            return;
        }

        LootopiaPeerState latest = _replica.Latest;
        if (GameObject is { } owner && owner.ActiveSelf != latest.Alive)
        {
            owner.SetActive(latest.Alive);
        }

        if (_animator is null)
        {
            _animator = GameObject?.GetComponent<Animator>();
            if (_animator is null)
            {
                return;
            }
        }

        // Directional walk: the sector is a ring direction, speed is the depth into the ring —
        // exactly the blend the prototype's BlendTree2D was built for.
        float magnitude = latest.Speed > WalkSpeedThreshold
            ? Math.Clamp(latest.Speed / RingSpeed, 0f, 1f)
            : 0f;
        (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(latest.Dir);
        _animator.SetFloat("MoveX", directionX * magnitude, 0.12f, deltaTime);
        _animator.SetFloat("MoveY", directionY * magnitude, 0.12f, deltaTime);
        _animator.SetBool("Aiming", latest.Aiming);
        _animator.SetBool("Crouched", latest.Crouched);
        _animator.SetBool("Sliding", latest.Sliding);
        _animator.SetBool("Airborne", latest.Airborne);
    }
}
