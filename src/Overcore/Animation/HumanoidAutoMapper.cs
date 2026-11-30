using System.Text;

namespace Overcore.Animation;

/// <summary>
/// A best guess at a <see cref="HumanDescription"/>, made from bone names alone — the desk job Unity's
/// <c>HumanDescription.m_Human</c> importer does behind "Auto-map", minus the shoulders of carrying on.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Propose"/> fills only the <c>Human</c> list; the <c>Skeleton</c> rows arrive exactly as given, and
/// every limit is the default. The guess knows the naming conventions that actually circulate: Mixamo and 3ds Max
/// Biped mixamorig:/Bip001_ prefixes, Unreal-style spine_01/02/03 ordinals, camelCase and underscored words, and
/// L/R or left/right side markers. It deliberately stays conservative where a name can mean two things: a
/// side-less "Arm" maps to neither arm, and fingers are left to the user entirely.
/// </para>
/// <para>
/// Spine-family names are the interesting case. Spine, Chest and Torso all mean "the vertebra chain", so matches
/// are collected and filled down Spine, Chest, UpperChest in ordinal order — spine_01/spine_02/spine_03 becomes
/// Spine/Chest/UpperChest, a lone "Spine" becomes Spine.
/// </para>
/// <para>
/// The proposal is a guess; <see cref="Avatar.Build"/> is the check. A guess whose hierarchy breaks the chain rule
/// fails there, with the reasons — that is the safety net, not the guess refusing to guess.
/// </para>
/// </remarks>
public static class HumanoidAutoMapper
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "mixamorig", "mixamo", "bip", "bip001", "bone", "joint", "jnt", "rig", "armature",
        "def", "org", "ctrl", "master", "root", "char", "character", "model", "skel", "skeleton", "node", "bn",
    };

    private static readonly HashSet<string> SpineAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "spine", "chest", "torso",
    };

    private static readonly Dictionary<string, HumanBodyBones> CenterAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hips"] = HumanBodyBones.Hips,
        ["pelvis"] = HumanBodyBones.Hips,
        ["hip"] = HumanBodyBones.Hips,
        ["neck"] = HumanBodyBones.Neck,
        ["cervical"] = HumanBodyBones.Neck,
        ["head"] = HumanBodyBones.Head,
        ["skull"] = HumanBodyBones.Head,
    };

    private static readonly Dictionary<string, (HumanBodyBones Left, HumanBodyBones Right)> SideAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shoulder"] = (HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder),
        ["clavicle"] = (HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder),
        ["collar"] = (HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder),
        ["collarbone"] = (HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder),
        ["scapula"] = (HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder),
        ["upperarm"] = (HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm),
        ["uparm"] = (HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm),
        ["arm"] = (HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm),
        ["lowerarm"] = (HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm),
        ["loarm"] = (HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm),
        ["forearm"] = (HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm),
        ["elbow"] = (HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm),
        ["hand"] = (HumanBodyBones.LeftHand, HumanBodyBones.RightHand),
        ["wrist"] = (HumanBodyBones.LeftHand, HumanBodyBones.RightHand),
        ["upperleg"] = (HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg),
        ["upleg"] = (HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg),
        ["thigh"] = (HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg),
        ["lowerleg"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["loleg"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["leg"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["calf"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["shin"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["knee"] = (HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg),
        ["foot"] = (HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot),
        ["ankle"] = (HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot),
        ["toe"] = (HumanBodyBones.LeftToes, HumanBodyBones.RightToes),
        ["toes"] = (HumanBodyBones.LeftToes, HumanBodyBones.RightToes),
        ["toebase"] = (HumanBodyBones.LeftToes, HumanBodyBones.RightToes),
        ["ball"] = (HumanBodyBones.LeftToes, HumanBodyBones.RightToes),
    };

    /// <summary>
    /// Proposes a human description for a rig whose T-pose rows are <paramref name="tPose"/>. The rows' names are
    /// matched by convention and the rows are carried into the skeleton unchanged.
    /// </summary>
    public static HumanDescription Propose(IReadOnlyList<SkeletonBone> tPose)
    {
        ArgumentNullException.ThrowIfNull(tPose);

        Dictionary<HumanBodyBones, HumanBone> mapped = [];
        List<(HumanBodyBones Bone, int Ordinal, int Row)> spineFamily = [];

        for (int row = 0; row < tPose.Count; row++)
        {
            SkeletonBone skeletonBone = tPose[row];
            (List<string> tokens, int ordinal, bool sideLeft, bool sideRight) = Classify(LeafOf(skeletonBone.Name));

            if (tokens.Count == 0)
            {
                continue;
            }

            string baseName = string.Join(string.Empty, tokens);

            if (SpineAliases.Contains(baseName))
            {
                spineFamily.Add((HumanBodyBones.Spine, ordinal, row));
                continue;
            }

            if (!sideLeft && !sideRight && CenterAliases.TryGetValue(baseName, out HumanBodyBones center))
            {
                mapped.TryAdd(center, MakeHumanBone(center, skeletonBone.Name));
                continue;
            }

            if ((sideLeft || sideRight) && SideAliases.TryGetValue(baseName, out (HumanBodyBones Left, HumanBodyBones Right) pair))
            {
                HumanBodyBones bone = sideLeft ? pair.Left : pair.Right;
                mapped.TryAdd(bone, MakeHumanBone(bone, skeletonBone.Name));
            }
        }

        // Spine-family matches fill Spine, Chest, UpperChest down the ordinal order, ties broken by row order.
        spineFamily.Sort((a, b) =>
        {
            int byOrdinal = a.Ordinal.CompareTo(b.Ordinal);
            return byOrdinal != 0 ? byOrdinal : a.Row.CompareTo(b.Row);
        });

        HumanBodyBones[] spineSlots = [HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest];

        for (int i = 0; i < spineFamily.Count && i < spineSlots.Length; i++)
        {
            HumanBodyBones slot = spineSlots[i];
            mapped.TryAdd(slot, MakeHumanBone(slot, tPose[spineFamily[i].Row].Name));
        }

        HumanDescription description = new();
        description.Skeleton.AddRange(tPose);

        foreach (HumanBodyBones bone in Enum.GetValues<HumanBodyBones>())
        {
            if (bone == HumanBodyBones.LastBone)
            {
                continue;
            }

            if (mapped.TryGetValue(bone, out HumanBone? humanBone))
            {
                description.Human.Add(humanBone);
            }
        }

        return description;
    }

    private static HumanBone MakeHumanBone(HumanBodyBones bone, string name) => new()
    {
        HumanName = bone,
        BoneName = name,
        Limit = new HumanLimit(),
    };

    /// <summary>The last path segment — the name the conventions actually speak in.</summary>
    private static string LeafOf(string name)
    {
        int cut = name.LastIndexOfAny(['/', '\\']);

        return cut < 0 ? name : name[(cut + 1)..];
    }

    private static (List<string> Tokens, int Ordinal, bool SideLeft, bool SideRight) Classify(string name)
    {
        List<string> raw = Tokenize(name);

        // Rig prefixes and middle numbering are noise: "Bip001_Pelvis" is a pelvis. A trailing number is kept —
        // it is an ordinal, not a name: "spine_01" is spine number 1.
        List<string> tokens = [];

        for (int i = 0; i < raw.Count; i++)
        {
            string token = raw[i];
            bool trailingNumber = IsNumeric(token) && i == raw.Count - 1;

            if (Noise.Contains(token) || (IsNumeric(token) && !trailingNumber))
            {
                continue;
            }

            tokens.Add(token);
        }

        int ordinal = 0;

        if (tokens.Count > 1 && IsNumeric(tokens[^1]))
        {
            ordinal = int.Parse(tokens[^1]);
            tokens.RemoveAt(tokens.Count - 1);
        }

        // Side markers are consumed at either end. A side-less match on a one-sided bone is left unmapped.
        bool sideLeft = false;
        bool sideRight = false;

        if (tokens.Count > 1 && IsSide(tokens[0], out sideLeft, out sideRight))
        {
            tokens.RemoveAt(0);
        }
        else if (tokens.Count > 1 && IsSide(tokens[^1], out sideLeft, out sideRight))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        return (tokens, ordinal, sideLeft, sideRight);
    }

    private static bool IsSide(string token, out bool left, out bool right)
    {
        switch (token.ToLowerInvariant())
        {
            case "l":
            case "left":
                left = true;
                right = false;
                return true;
            case "r":
            case "right":
                left = false;
                right = true;
                return true;
            default:
                left = false;
                right = false;
                return false;
        }
    }

    private static bool IsNumeric(string token)
    {
        foreach (char c in token)
        {
            if (!char.IsDigit(c))
            {
                return false;
            }
        }

        return token.Length > 0;
    }

    private static List<string> Tokenize(string name)
    {
        List<string> tokens = [];
        StringBuilder current = new();

        foreach (char c in name)
        {
            if (c is '_' or '-' or '.' or ':' or '|' or '/' or '\\' or ' ')
            {
                Flush(current, tokens);
                continue;
            }

            if (current.Length > 0)
            {
                char previous = current[^1];

                // Break at camel humps and letter/digit seams: "Spine01" and "Bip001Spine" both split up.
                bool seam = (char.IsLower(previous) && char.IsUpper(c))
                    || (char.IsLetter(previous) && char.IsDigit(c))
                    || (char.IsDigit(previous) && char.IsLetter(c));

                if (seam)
                {
                    Flush(current, tokens);
                }
            }

            current.Append(c);
        }

        Flush(current, tokens);
        return tokens;
    }

    private static void Flush(StringBuilder current, List<string> tokens)
    {
        if (current.Length == 0)
        {
            return;
        }

        tokens.Add(current.ToString());
        current.Clear();
    }
}
