using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities;

namespace Overcore.Components;

/// <summary>
/// The solver objects one joint owns: the two body handles it constrains, the constraint handles its type built,
/// and the kinematic proxy that stands in when the far side is a world point or a static body.
/// Owns nothing about configuration — when to bind, rebuild or drop these is the joint's decision.
/// </summary>
internal sealed class JointSolverBinding
{
    /// <summary>The constraints the joint's type built, with the impulse layout of each.</summary>
    public List<(ConstraintHandle Handle, ImpulseShape Shape)> Constraints { get; } = [];

    /// <summary>The handle of the body the joint is on.</summary>
    public BodyHandle A { get; set; }

    /// <summary>The handle of the body — or proxy — on the far side.</summary>
    public BodyHandle B { get; set; }

    /// <summary>The kinematic anchor body, when the far side is not a simulated body.</summary>
    public BodyHandle? Proxy { get; private set; }

    /// <summary>
    /// Adds the proxy body, or re-poses the existing one so a static anchor's proxy follows its body every step.
    /// A kinematic body with no shape: infinite mass, no collisions, just an anchor to constrain against.
    /// </summary>
    public void EnsureProxy(Simulation simulation, in RigidPose pose)
    {
        if (Proxy is { } existing)
        {
            BodyReference body = simulation.Bodies.GetBodyReference(existing);
            if (body.Exists)
            {
                body.Pose = pose;
                return;
            }

            Proxy = null;
        }

        BodyDescription description = BodyDescription.CreateKinematic(
            pose,
            new CollidableDescription(default, 0.1f),
            new BodyActivityDescription(0.01f));
        Proxy = simulation.Bodies.Add(description);
    }

    /// <summary>Removes the proxy body, if there is one and it still exists.</summary>
    public void RemoveProxy(Simulation? simulation)
    {
        if (simulation is not null && Proxy is { } proxy && simulation.Bodies.BodyExists(proxy))
        {
            simulation.Bodies.Remove(proxy);
        }

        Proxy = null;
    }

    /// <summary>
    /// True when the solver has dropped one of the joint's constraints. Bepu removes a body's constraints when the
    /// body is removed, and a rebuilt body can reuse the same handle value — so a geometry hash alone would not
    /// notice. Detecting the missing constraint lets the joint re-attach instead of staying silently broken.
    /// </summary>
    public bool ConstraintsWereRemoved(Simulation simulation)
    {
        foreach ((ConstraintHandle handle, _) in Constraints)
        {
            if (!simulation.Solver.ConstraintExists(handle))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes the joint's constraints from the solver and empties the list.</summary>
    public void RemoveConstraints(Simulation? simulation)
    {
        if (simulation is not null)
        {
            foreach ((ConstraintHandle handle, _) in Constraints)
            {
                if (simulation.Solver.ConstraintExists(handle))
                {
                    simulation.Solver.Remove(handle);
                }
            }
        }

        Constraints.Clear();
    }

    /// <summary>Forgets every handle without touching the world, for a clone that must not share them.</summary>
    public void Clear()
    {
        Constraints.Clear();
        A = default;
        B = default;
        Proxy = null;
    }
}
