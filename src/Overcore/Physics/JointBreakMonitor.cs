using BepuPhysics;
using BepuPhysics.Constraints;
using BepuUtilities;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Reads the solver's accumulated impulses for a joint's constraints and splits them into the linear force and
/// angular torque the joint has applied — see <c>docs/joints.md</c> §4.
/// </summary>
internal static class JointBreakMonitor
{
    /// <summary>The force and torque, in newtons and newton-metres, that the last step's impulses amount to.</summary>
    public static (float Force, float Torque) Evaluate(
        Simulation simulation,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> constraints,
        float step)
    {
        float linearSquared = 0.0f;
        float angularSquared = 0.0f;
        ImpulseCollector collector = new();

        foreach ((ConstraintHandle handle, ImpulseShape shape) in constraints)
        {
            if (!simulation.Solver.ConstraintExists(handle))
            {
                continue;
            }

            collector.Count = 0;
            simulation.Solver.EnumerateAccumulatedImpulses(handle, ref collector);
            AccumulateImpulses(shape, in collector, ref linearSquared, ref angularSquared);
        }

        float inverseStep = 1.0f / step;
        return (MathF.Sqrt(linearSquared) * inverseStep, MathF.Sqrt(angularSquared) * inverseStep);
    }

    /// <summary>Splits a constraint's accumulated impulses into linear and angular squared magnitudes by layout.</summary>
    private static void AccumulateImpulses(ImpulseShape shape, in ImpulseCollector c, ref float linear, ref float angular)
    {
        switch (shape)
        {
            case ImpulseShape.Weld:
                // Orientation (angular) first, then offset (linear).
                angular += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                linear += c.V3 * c.V3 + c.V4 * c.V4 + c.V5 * c.V5;
                break;

            case ImpulseShape.Hinge:
                // Ball socket (linear) first, then hinge (angular).
                linear += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                angular += c.V3 * c.V3 + c.V4 * c.V4;
                break;

            case ImpulseShape.BallSocket:
                linear += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                break;

            case ImpulseShape.Twist:
            case ImpulseShape.Swing:
                angular += c.V0 * c.V0;
                break;

            case ImpulseShape.Distance:
                linear += c.V0 * c.V0;
                break;

            case ImpulseShape.AngularServo:
                angular += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                break;
        }
    }

    /// <summary>
    /// Collects a constraint's accumulated impulses, one float per degree of freedom, without allocating. The
    /// widest constraint (Weld) has six.
    /// </summary>
    private struct ImpulseCollector : IForEach<float>
    {
        public float V0;
        public float V1;
        public float V2;
        public float V3;
        public float V4;
        public float V5;
        public int Count;

        public void LoopBody(float item)
        {
            switch (Count)
            {
                case 0: V0 = item; break;
                case 1: V1 = item; break;
                case 2: V2 = item; break;
                case 3: V3 = item; break;
                case 4: V4 = item; break;
                case 5: V5 = item; break;
            }

            Count++;
        }
    }
}
