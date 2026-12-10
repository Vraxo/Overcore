using Overcore.Animation;
using SharpGLTF.Schema2;
using System.Numerics;

namespace Overcore.Rendering;

/// <summary>
/// Imports glTF animations into engine <see cref="AnimationClip"/> curves, including node transforms and morph weights.
/// </summary>
internal static class ModelAnimationImporter
{
    /// <summary>Turns the file's animations into clips, one per animation, addressed by node path.</summary>
    internal static void ImportClips(ModelRoot model, ImportedModel result)
    {
        foreach (SharpGLTF.Schema2.Animation animation in model.LogicalAnimations)
        {
            string name = string.IsNullOrWhiteSpace(animation.Name)
                ? $"Animation {animation.LogicalIndex}"
                : animation.Name;

            AnimationClip clip = new(name) { SourcePath = result.SourcePath };

            foreach (AnimationChannel channel in animation.Channels)
            {
                Node? target = channel.TargetNode;

                if (target is null)
                {
                    continue;
                }

                // The path a clip drives must be the path the hierarchy registered the node under, not the node's own
                // name: an importer walk starts at a root and the clip has to agree with it, or nothing binds.
                string? bonePath = ModelHierarchyImporter.PathOfNode(target);

                if (bonePath is null)
                {
                    result.Warnings.Add($"Clip '{name}' animates a node the imported scene does not contain.");
                    continue;
                }

                if (channel.TargetNodePath == PropertyPath.weights)
                {
                    AddMorphCurves(channel, bonePath, target, clip, result, name);
                    continue;
                }

                AddChannelCurves(channel, bonePath, clip);
            }

            if (clip.IsEmpty)
            {
                continue;
            }

            // Length is the last key of the longest curve the clip actually took. A channel whose keys went nowhere
            // (a node the scene lacks) must not stretch the clip past its content.
            clip.Length = MathF.Max(clip.Length, 0f);
            result.Clips[name] = clip;
        }
    }

    /// <summary>One curve per morph target from a glTF <c>weights</c> channel: each key carries every weight.</summary>
    private static void AddMorphCurves(
        AnimationChannel channel,
        string bonePath,
        Node target,
        AnimationClip clip,
        ImportedModel result,
        string clipName)
    {
        if (target.Mesh is null)
        {
            result.Warnings.Add($"Clip '{clipName}' animates morph weights on '{bonePath}', whose node has no mesh.");
            return;
        }

        if (channel.GetMorphSampler() is not { } sampler)
        {
            result.Warnings.Add(
                $"Clip '{clipName}' animates morph weights on '{bonePath}' with a sparse sampler, which is not supported.");
            return;
        }

        string[] names = ModelMeshImporter.MorphTargetNames(target.Mesh);
        AnimationInterpolation interpolation = InterpolationOf(sampler.InterpolationMode);
        AnimationCurve[] curves = new AnimationCurve[names.Length];

        for (int index = 0; index < names.Length; index++)
        {
            curves[index] = new AnimationCurve(bonePath, AnimationProperty.BlendShape, AnimationAxis.X, names[index])
            {
                Interpolation = interpolation
            };
        }

        if (sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
        {
            foreach ((float time, (float[] tangentIn, float[] value, float[] tangentOut)) in sampler.GetCubicKeys())
            {
                for (int index = 0; index < curves.Length && index < value.Length; index++)
                {
                    curves[index].AddKey(new AnimationKey(
                        time,
                        value[index],
                        index < tangentIn.Length ? tangentIn[index] : 0f,
                        index < tangentOut.Length ? tangentOut[index] : 0f));
                }
            }
        }
        else
        {
            foreach ((float time, float[] value) in sampler.GetLinearKeys())
            {
                for (int index = 0; index < curves.Length && index < value.Length; index++)
                {
                    curves[index].AddKey(time, value[index]);
                }
            }
        }

        foreach (AnimationCurve curve in curves)
        {
            if (curve.Keys.Count > 0)
            {
                clip.AddCurve(curve);
            }
        }
    }

    /// <summary>Copies one channel's keys into the clip as per-axis curves.</summary>
    private static void AddChannelCurves(AnimationChannel channel, string bonePath, AnimationClip clip)
    {
        switch (channel.TargetNodePath)
        {
            case PropertyPath.translation:
                if (channel.GetTranslationSampler() is { } translation)
                {
                    AddVectorCurves(translation, bonePath, AnimationProperty.LocalPosition, clip);
                }

                break;

            case PropertyPath.rotation:
                if (channel.GetRotationSampler() is { } rotation)
                {
                    AddRotationCurves(rotation, bonePath, clip);
                }

                break;

            case PropertyPath.scale:
                if (channel.GetScaleSampler() is { } scale)
                {
                    AddVectorCurves(scale, bonePath, AnimationProperty.LocalScale, clip);
                }

                break;
        }
    }

    /// <summary>
    /// Copies a translation or scale sampler into three component curves. A glTF sampler is either linear/step (one
    /// value per key) or cubic (a tangent, a value and a tangent per key); both are read, so a curve keeps the shape
    /// the file gave it rather than being flattened to linear on the way in.
    /// </summary>
    private static void AddVectorCurves(
        IAnimationSampler<Vector3> sampler,
        string bonePath,
        AnimationProperty property,
        AnimationClip clip)
    {
        AnimationInterpolation interpolation = InterpolationOf(sampler.InterpolationMode);

        AnimationCurve x = new(bonePath, property, AnimationAxis.X) { Interpolation = interpolation };
        AnimationCurve y = new(bonePath, property, AnimationAxis.Y) { Interpolation = interpolation };
        AnimationCurve z = new(bonePath, property, AnimationAxis.Z) { Interpolation = interpolation };

        if (sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
        {
            foreach ((float time, (Vector3 tangentIn, Vector3 value, Vector3 tangentOut)) in sampler.GetCubicKeys())
            {
                x.AddKey(new AnimationKey(time, value.X, tangentIn.X, tangentOut.X));
                y.AddKey(new AnimationKey(time, value.Y, tangentIn.Y, tangentOut.Y));
                z.AddKey(new AnimationKey(time, value.Z, tangentIn.Z, tangentOut.Z));
            }
        }
        else
        {
            foreach ((float time, Vector3 value) in sampler.GetLinearKeys())
            {
                x.AddKey(time, value.X);
                y.AddKey(time, value.Y);
                z.AddKey(time, value.Z);
            }
        }

        clip.AddCurve(x);
        clip.AddCurve(y);
        clip.AddCurve(z);
    }

    /// <summary>Copies a rotation sampler into four component curves, made continuous before they are stored.</summary>
    private static void AddRotationCurves(IAnimationSampler<Quaternion> sampler, string bonePath, AnimationClip clip)
    {
        AnimationInterpolation interpolation = InterpolationOf(sampler.InterpolationMode);

        AnimationCurve x = new(bonePath, AnimationProperty.LocalRotation, AnimationAxis.X) { Interpolation = interpolation };
        AnimationCurve y = new(bonePath, AnimationProperty.LocalRotation, AnimationAxis.Y) { Interpolation = interpolation };
        AnimationCurve z = new(bonePath, AnimationProperty.LocalRotation, AnimationAxis.Z) { Interpolation = interpolation };
        AnimationCurve w = new(bonePath, AnimationProperty.LocalRotation, AnimationAxis.W) { Interpolation = interpolation };

        Quaternion previous = Quaternion.Identity;
        bool first = true;

        if (sampler.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE)
        {
            foreach ((float time, (Quaternion inTangent, Quaternion value, Quaternion outTangent)) in sampler.GetCubicKeys())
            {
                Quaternion key = Continuous(value, ref previous, ref first);

                x.AddKey(new AnimationKey(time, key.X, inTangent.X, outTangent.X));
                y.AddKey(new AnimationKey(time, key.Y, inTangent.Y, outTangent.Y));
                z.AddKey(new AnimationKey(time, key.Z, inTangent.Z, outTangent.Z));
                w.AddKey(new AnimationKey(time, key.W, inTangent.W, outTangent.W));
            }
        }
        else
        {
            foreach ((float time, Quaternion value) in sampler.GetLinearKeys())
            {
                Quaternion key = Continuous(value, ref previous, ref first);

                x.AddKey(time, key.X);
                y.AddKey(time, key.Y);
                z.AddKey(time, key.Z);
                w.AddKey(time, key.W);
            }
        }

        clip.AddCurve(x);
        clip.AddCurve(y);
        clip.AddCurve(z);
        clip.AddCurve(w);
    }

    /// <summary>
    /// Maps glTF's sampler mode onto the engine's. <c>STEP</c> is the important one to carry: a stepped channel is how
    /// a file says "this does not move between keys", and sampling it linearly would smooth away the jump it means.
    /// </summary>
    private static AnimationInterpolation InterpolationOf(AnimationInterpolationMode mode) => mode switch
    {
        AnimationInterpolationMode.STEP => AnimationInterpolation.Constant,
        AnimationInterpolationMode.CUBICSPLINE => AnimationInterpolation.Cubic,
        _ => AnimationInterpolation.Linear
    };

    /// <summary>
    /// Flips a key that is more than a half turn from its predecessor. <c>q</c> and <c>-q</c> are the same
    /// orientation but opposite corners of the same component curve, so without this a component-wise blend spins the
    /// long way round halfway through a clip.
    /// </summary>
    private static Quaternion Continuous(Quaternion value, ref Quaternion previous, ref bool first)
    {
        Quaternion normalized = value.Length() <= 0f ? Quaternion.Identity : Quaternion.Normalize(value);

        if (!first && Quaternion.Dot(previous, normalized) < 0f)
        {
            normalized = Quaternion.Negate(normalized);
        }

        previous = normalized;
        first = false;

        return normalized;
    }
}
