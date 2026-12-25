using Overcore.Components;

namespace Overcore.Networking;

/// <summary>
/// A shootable practice target for offline play: keeps a <see cref="LootopiaTarget"/> synced
/// to this object's position so <see cref="LootopiaMatch.TryFire"/> can predict hits against
/// it. Set <see cref="TargetId"/>/<see cref="TargetName"/>/<see cref="Health"/> before play;
/// the match mutates <see cref="Target"/> as damage lands.
/// </summary>
public class LootopiaTargetDummy : Script
{
    public string TargetId { get; set; } = "dummy";

    public string TargetName { get; set; } = "TARGET";

    public float Health { get; set; } = 100f;

    /// <summary>
    /// Whether the object leaves the world when its health runs out.
    /// </summary>
    /// <remarks>
    /// A practice dummy stays where it is: it is scenery that can be shot, and a match that hid it would take the
    /// practice away. A bot does not — it was somebody, and the honest thing for somebody who has been eliminated is to
    /// stop standing there. The whole object is deactivated, so a bot's AI stops with it.
    /// </remarks>
    public bool HideWhenDowned { get; set; }

    public LootopiaTarget Target { get; } = new() { Id = string.Empty, Name = string.Empty };

    public override void Start()
    {
        base.Start();
        Target.Id = TargetId;
        Target.Name = TargetName;
        Target.Health = Health;
        Sync();
    }

    public override void Update(float deltaTime) => Sync();

    private void Sync()
    {
        Target.Position = GameObject?.Transform.WorldPosition ?? System.Numerics.Vector3.Zero;
        if (Target.Health <= 0f)
        {
            Target.Alive = false;

            if (HideWhenDowned && GameObject is { ActiveSelf: true } downed)
            {
                downed.SetActive(false);
            }
        }
    }
}
