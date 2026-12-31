using System.Numerics;

namespace Overcore.Networking;

/// <summary>Where a server's match stands.</summary>
public enum LootopiaPhase : byte
{
    /// <summary>Too few players. Anyone may run about, and the eliminated come back.</summary>
    Waiting,

    /// <summary>Enough players; still warming up.</summary>
    Countdown,

    /// <summary>The match proper: a shrinking storm, no coming back, last one standing wins.</summary>
    Running,

    /// <summary>There is a winner, until the next countdown.</summary>
    Over,
}

/// <summary>The match as every player is told of it.</summary>
/// <param name="Seconds">
/// Left of the countdown or of the result, or gone by since the match started.
/// </param>
/// <param name="Alive">Players still standing.</param>
/// <param name="Winner">The winner's id once over, or 0 if nobody survived.</param>
/// <param name="Eliminations">Counts eliminations, wrapping: a change means the two below are news.</param>
/// <param name="Killer">Who eliminated <paramref name="Victim"/>, or 0 for the storm.</param>
/// <param name="Victim">The latest player eliminated.</param>
/// <param name="Watching">
/// Whom the one being told is watching, having been eliminated from a match, or 0.
/// </param>
public readonly record struct LootopiaRound(
    LootopiaPhase Phase, float Seconds, int Alive, int Winner, byte Eliminations, int Killer, int Victim,
    int Watching = 0);

/// <summary>Where players appear: spread over the open middle of the island, clear of the mountains.</summary>
public static class LootopiaSpawns
{
    private const int Places = 100;

    public static Vector3 At(int index)
    {
        int place = ((index % Places) + Places) % Places;
        // A golden-angle spiral from 8 m to 28 m out: the first few are far apart, and a hundred still fit.
        float angle = place * 2.399963f;
        float radius = 8f + (20f * MathF.Sqrt((place + 0.5f) / Places));
        float x = MathF.Sin(angle) * radius;
        float z = MathF.Cos(angle) * radius;

        // On the island surface, not the old flat world: the heightfield stands up to metres proud of
        // y=0 inside the playable disc, and a pawn spawned there starts buried in the terrain mesh.
        return new Vector3(x, LootopiaIsland.HeightAt(x, z), z);
    }
}
