using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using Overcore.Projects;
using Overcore.Rendering;
using System;
using System.IO;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// Other players, as a viewer sees them. The snapshot says where a player is and which pose flags are set — it does
/// not say how fast they are going — so <see cref="LootopiaRemoteActor"/> reads the movement off the positions the
/// avatar is drawn at and keeps it apart from a respawn, which is the same position changing by a lot.
/// </summary>
public class LootopiaRemoteActorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "overcore-lootopia-remote", Guid.NewGuid().ToString("N"));

    public LootopiaRemoteActorTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void ShowState_TakesTheFlagsAndNothingElse()
    {
        LootopiaRemoteActor actor = new();
        LootopiaMovementState state = new()
        {
            Grounded = false,
            Crouched = true,
            Sliding = true,
            Aiming = true,
            Dead = false,
        };

        actor.Show(state);

        actor.Airborne.Should().BeTrue("Grounded is the flag, and it is negative");
        actor.Crouched.Should().BeTrue();
        actor.Sliding.Should().BeTrue();
        actor.Aiming.Should().BeTrue();
        actor.Dead.Should().BeFalse();
        actor.Speed.Should().Be(0f, "a state read off the wire carries no movement");
    }

    [Fact]
    public void ShowPosition_MeasuresTheStepAsSpeed()
    {
        LootopiaRemoteActor actor = new();

        actor.ShowPosition(Vector3.Zero, 1f / 60f);
        actor.Speed.Should().Be(0f, "one position is where somebody is, not how fast they are going");

        // 0.1 m in a sixtieth of a second is 6 m/s.
        actor.ShowPosition(new Vector3(0.1f, 0f, 0f), 1f / 60f);

        actor.Speed.Should().BeApproximately(6f, 0.001f);
        actor.Direction.X.Should().BeApproximately(1f, 1e-5f);
        actor.Direction.Y.Should().BeApproximately(0f, 1e-5f);
    }

    [Fact]
    public void ShowPosition_IgnoresTheVertical()
    {
        // A jump is not horizontal movement: the avatar rises, and the walk cycle must not speed up for it.
        LootopiaRemoteActor actor = new();
        actor.ShowPosition(Vector3.Zero, 1f / 60f);

        actor.ShowPosition(new Vector3(0f, 0.5f, 0f), 1f / 60f);

        actor.Speed.Should().Be(0f);
        actor.Direction.Should().Be(Vector2.Zero);
    }

    [Fact]
    public void ShowPosition_RefusesAResignesqueJumpAsMovement()
    {
        // A respawn moves the avatar five metres between two frames; read as speed that is 300 m/s, and the sprint
        // cycle would flash on every respawn.
        LootopiaRemoteActor actor = new();
        actor.ShowPosition(Vector3.Zero, 1f / 60f);

        actor.ShowPosition(new Vector3(5f, 0f, 0f), 1f / 60f);

        actor.Speed.Should().Be(0f);
        actor.Direction.Should().Be(Vector2.Zero);
        actor.ShowPosition(new Vector3(5.05f, 0f, 0f), 1f / 60f);
        actor.Speed.Should().BeApproximately(3f, 0.001f, "the measurement resumes from where the avatar now is");
    }

    [Fact]
    public void ShowPosition_WithNoElapsedTime_LeavesTheMeasurementAlone()
    {
        LootopiaRemoteActor actor = new();
        actor.ShowPosition(Vector3.Zero, 1f / 60f);
        actor.ShowPosition(new Vector3(0.1f, 0f, 0f), 1f / 60f);
        float measured = actor.Speed;

        actor.ShowPosition(new Vector3(0.2f, 0f, 0f), 0f);

        actor.Speed.Should().Be(measured, "dividing a step by no time is not a speed");
    }

    [Fact]
    public void ForgetPosition_StartsTheMeasurementOver()
    {
        LootopiaRemoteActor actor = new();
        actor.ShowPosition(Vector3.Zero, 1f / 60f);
        actor.ShowPosition(new Vector3(0.1f, 0f, 0f), 1f / 60f);

        actor.ForgetPosition();
        actor.ShowPosition(new Vector3(20f, 0f, 0f), 1f / 60f);

        actor.Speed.Should().Be(0f, "the first position after a reset is a place, not a step");
    }

    [Fact]
    public void ARemoteAvatar_PlaysThePoseItsStateAndMovementSelect()
    {
        GameObject avatar = new("Player 7");
        LootopiaRemoteActor actor = avatar.AddComponent(new LootopiaRemoteActor());
        LootopiaRiggedAvatar rig = avatar.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        rig.Start();
        rig.IsRigged.Should().BeTrue();

        // Nothing heard yet: a character standing still, which is what an avatar with no movement looks like.
        rig.Update(1f / 60f);
        rig.Pose.Should().Be(LootopiaAvatarPose.Idle);

        // Their state says crouched, and the clip that follows is the crouched idle.
        actor.Show(new LootopiaMovementState { Grounded = true, Crouched = true });
        rig.Update(1f / 60f);
        rig.Pose.Should().Be(LootopiaAvatarPose.CrouchIdle);

        // Off the ground for longer than a hop is a fall, not a jump.
        actor.Show(new LootopiaMovementState { Grounded = false });
        rig.Update(0.4f);
        rig.Pose.Should().Be(LootopiaAvatarPose.Fall);

        // A slide interrupts the fall as soon as they are back on the ground in one.
        actor.Show(new LootopiaMovementState { Grounded = true, Sliding = true });
        rig.Update(1f / 60f);
        rig.Pose.Should().Be(LootopiaAvatarPose.Slide);

        // Sprinting is read off the drawn movement, since the wire carries no velocity.
        actor.Show(new LootopiaMovementState { Grounded = true });
        actor.ShowPosition(Vector3.Zero, 1f / 60f);
        actor.ShowPosition(new Vector3(0f, 0f, 0.23f), 1f / 60f);
        rig.Update(1f / 60f);
        rig.Pose.Should().Be(LootopiaAvatarPose.Sprint);
    }

    [Fact]
    public void TheIslandShipsARemoteAvatarThatWearsTheCharacter()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        GameObject template = scene.GameObjects.First(go => go.Name == "RemoteAvatarTemplate");
        template.ActiveSelf.Should().BeFalse("nothing is imported until somebody joins");
        template.GetComponent<LootopiaRemoteActor>().Should().NotBeNull();
        template.GetComponent<LootopiaRiggedAvatar>().Should().NotBeNull();
        template.GetComponent<LootopiaRiggedAvatar>()!.ModelPath.Should().Be("Assets/ual-armed.glb");
    }

    [Fact]
    public void ASnapshotGivesTheAvatarItsState()
    {
        // The online client is the only thing that stamps a remote avatar, so this is the seam between the two.
        GameObject template = new("RemoteAvatarTemplate");
        template.AddComponent(new LootopiaRemoteActor());
        template.SetActive(false);

        GameObject host = new("Player");
        LootopiaOnline online = host.AddComponent(new LootopiaOnline { AvatarTemplate = template });
        _ = new Scene("Test.scene", [host]);

        byte[] payload = new byte[LootopiaStateCodec.Size];
        LootopiaStateCodec.Write(
            new LootopiaMovementState { Position = new Vector3(1f, 0f, 2f), Grounded = true, Sliding = true },
            0.5f,
            payload);
        ServerSnapshot snapshot = new(10u, 0u, 0, [new PlayerSnapshot(7, payload)]);

        online.Apply(snapshot, ownId: 1);

        GameObject avatar = online.Others[7];
        avatar.Name.Should().Be("Player 7");
        LootopiaRemoteActor actor = avatar.GetComponent<LootopiaRemoteActor>()!;
        actor.Sliding.Should().BeTrue("the slide came out of the snapshot");
        avatar.Transform.WorldPosition.X.Should().BeApproximately(1f, 0.02f);
    }

    private string TemplateModelPath()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(
            _root, "Remote" + Guid.NewGuid().ToString("N"), ProjectTemplateCatalog.LootopiaId);

        return Path.Combine(projectPath, "Assets", "ual-armed.glb");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
