using System.Numerics;
using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Xunit;

namespace Overcore.Tests;

public class VirtualCameraTests
{
    [Fact]
    public void CameraBrain_SelectsHighestPriorityVirtualCamera()
    {
        Scene scene = new("test.yaml", []);

        GameObject camObj = new("MainCamera");
        Camera cam = camObj.AddComponent<Camera>();
        CameraBrain brain = camObj.AddComponent<CameraBrain>();
        brain.DefaultBlendDuration = 0f;
        scene.AddGameObject(camObj);

        GameObject vcamLowObj = new("VCamLow");
        vcamLowObj.Transform.Position = new Vector3(1f, 2f, 3f);
        VirtualCamera vcamLow = vcamLowObj.AddComponent<VirtualCamera>();
        vcamLow.Priority = 5;
        vcamLow.FieldOfView = 50f;
        scene.AddGameObject(vcamLowObj);

        GameObject vcamHighObj = new("VCamHigh");
        vcamHighObj.Transform.Position = new Vector3(10f, 20f, 30f);
        VirtualCamera vcamHigh = vcamHighObj.AddComponent<VirtualCamera>();
        vcamHigh.Priority = 20;
        vcamHigh.FieldOfView = 75f;
        scene.AddGameObject(vcamHighObj);

        brain.LateUpdate(0.016f);

        brain.ActiveVirtualCamera.Should().BeSameAs(vcamHigh);
        camObj.Transform.Position.Should().Be(new Vector3(10f, 20f, 30f));
        cam.FieldOfView.Should().Be(75f);
    }

    [Fact]
    public void CameraBrain_BlendsSmoothlyBetweenVirtualCameras()
    {
        Scene scene = new("test.yaml", []);

        GameObject camObj = new("MainCamera");
        Camera cam = camObj.AddComponent<Camera>();
        CameraBrain brain = camObj.AddComponent<CameraBrain>();
        brain.DefaultBlendDuration = 1f;
        scene.AddGameObject(camObj);

        GameObject vcamAObj = new("VCamA");
        vcamAObj.Transform.Position = Vector3.Zero;
        VirtualCamera vcamA = vcamAObj.AddComponent<VirtualCamera>();
        vcamA.Priority = 10;
        vcamA.FieldOfView = 60f;
        scene.AddGameObject(vcamAObj);

        GameObject vcamBObj = new("VCamB");
        vcamBObj.Transform.Position = new Vector3(10f, 0f, 0f);
        VirtualCamera vcamB = vcamBObj.AddComponent<VirtualCamera>();
        vcamB.Priority = 5;
        vcamB.FieldOfView = 80f;
        scene.AddGameObject(vcamBObj);

        // First frame locks onto VCamA
        brain.LateUpdate(0.016f);
        brain.ActiveVirtualCamera.Should().BeSameAs(vcamA);
        brain.IsBlending.Should().BeFalse();

        // Raise VCamB priority to trigger blend
        vcamB.Priority = 20;
        brain.LateUpdate(0.5f);

        brain.ActiveVirtualCamera.Should().BeSameAs(vcamB);
        brain.IsBlending.Should().BeTrue();
        camObj.Transform.Position.X.Should().BeApproximately(5f, 0.01f);
        cam.FieldOfView.Should().BeApproximately(70f, 0.01f);

        // Finish blend
        brain.LateUpdate(0.5f);
        brain.IsBlending.Should().BeFalse();
        camObj.Transform.Position.X.Should().BeApproximately(10f, 0.01f);
        cam.FieldOfView.Should().BeApproximately(80f, 0.01f);
    }

    [Fact]
    public void VirtualCamera_OrbitalFollow_PositionsAroundTarget()
    {
        GameObject target = new("Player");
        target.Transform.Position = new Vector3(0f, 0f, 0f);

        GameObject vcamObj = new("OrbitCam");
        VirtualCamera vcam = vcamObj.AddComponent<VirtualCamera>();
        vcam.Follow = target;
        vcam.FollowDamping = 0f;
        vcam.UseOrbitalFollow = true;
        vcam.OrbitYaw = 0f;
        vcam.OrbitPitch = 0f;
        vcam.OrbitDistance = 5f;

        CameraPose pose = vcam.Evaluate(0.016f, 0f);
        pose.Position.X.Should().BeApproximately(0f, 0.001f);
        pose.Position.Y.Should().BeApproximately(0f, 0.001f);
        pose.Position.Z.Should().BeApproximately(-5f, 0.001f);
    }

    [Fact]
    public void CameraImpulse_EmitAt_AttenuatesWithDistance()
    {
        CameraImpulse.Clear();

        CameraImpulse.EmitAt(
            sourcePosition: Vector3.Zero,
            listenerPosition: new Vector3(10f, 0f, 0f),
            maxDistance: 5f,
            velocity: new Vector3(1f, 0f, 0f));

        Vector3 outOfRange = CameraImpulse.SampleAndAdvance(0.01f);
        outOfRange.Should().Be(Vector3.Zero);
    }
}
