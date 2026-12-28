using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The server's side of Lootopia combat: hits, damage, elimination, respawning and pickups. A shot is judged
/// against where the others were on the shooter's screen when it was fired (lag compensation), by rewinding
/// them along a short history, up to half a second. With <see cref="Rounds"/> it also runs matches.
/// </summary>
public sealed class LootopiaCombat : IGameRules
{
    public const int MaxRewindTicks = 30;
    public const int RespawnTicks = 180;
    public const int PickupReturnTicks = 1800;

    // Beyond this between two ticks a player was moved, not walking; rewinding does not slide them across.
    private const float TeleportDistance = 3f;
    private const int HistoryLength = 64;
    private const float RifleRange = 67f;
    private const float ShotgunRange = 27f;
    // A single ray stands in for the pellets, so it forgives a near miss.
    private const float ShotgunSpread = 0.45f;

    private static readonly (PickupKind Kind, Vector3 Position)[] Pickups =
    [
        (PickupKind.Ammo, new Vector3(0f, 1f, 6f)),
        (PickupKind.Shield, new Vector3(29f, 1f, 18f)),
        (PickupKind.Ammo, new Vector3(-30f, 1f, -20f)),
    ];

    private readonly record struct Sample(uint Tick, Vector3 Position, float Height, bool Alive);

    private readonly Dictionary<int, Sample[]> _history = [];
    private readonly uint[] _pickupReturns = new uint[3];

    private readonly HashSet<int> _known = [];
    private LootopiaPhase _phase;
    // The tick the current phase began on.
    private uint _since;
    private int _matches;
    private int _winner;
    private byte _eliminations;
    private (int Killer, int Victim) _latest;
    // Who eliminated whom in this match, and whom each of the eliminated is watching.
    private readonly Dictionary<int, int> _killers = [];
    private readonly Dictionary<int, int> _watching = [];

    /// <summary>
    /// Play matches: a countdown once two sides have joined, then a shrinking storm with no coming back until one
    /// side is left. Without it, play is an endless deathmatch.
    /// </summary>
    public bool Rounds { get; init; }

    /// <summary>
    /// The playlist the matches are played on, which decides the sides. Solo is a team of one — every player for
    /// themselves — duos pairs players 1–2, 3–4, and squads groups them by four (see <see cref="LootopiaTeams"/>).
    /// Team-mates cannot damage each other, and a match is won by a side rather than by a player.
    /// </summary>
    public LootopiaPlaylist Playlist { get; init; }

    public int CountdownTicks { get; init; } = 600;

    public int ResultTicks { get; init; } = 480;

    /// <summary>Where the player at an index stands when a match starts.</summary>
    public Func<int, Vector3> Spawns { get; init; } = LootopiaSpawns.At;

    public LootopiaPhase Phase => _phase;

    /// <summary>The eliminated are sent what is around the player they watch.</summary>
    public int ViewOf(int playerId) => _watching.GetValueOrDefault(playerId, playerId);

    public void AfterPlayers(ServerSimulation simulation, uint tick)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        List<(int Id, LootopiaPawn Pawn)> players =
            [.. simulation.PlayerIds.Select(id => (id, Pawn: (LootopiaPawn)simulation.GetPawn(id)))];
        Admit(players);
        Record(players, tick);

        foreach ((int id, LootopiaPawn shooter) in players)
        {
            // Once there is a winner, nothing more can happen to anybody.
            if (shooter.FiredThisTick && _phase != LootopiaPhase.Over) Resolve(id, shooter, players, tick);
        }

        if (_phase == LootopiaPhase.Running) Storm(simulation, players, tick);

        foreach ((_, LootopiaPawn pawn) in players)
        {
            if (pawn.State.Dead)
            {
                if (_phase is LootopiaPhase.Waiting or LootopiaPhase.Countdown && tick >= pawn.RespawnAt)
                {
                    pawn.Respawn();
                }

                continue;
            }

            UseItems(pawn, tick);
        }

        if (Rounds) Advance(simulation, players, tick);
        if (_phase == LootopiaPhase.Running && tick == _since) Record(players, tick);

        byte lying = 0;
        for (int i = 0; i < Pickups.Length; i++)
        {
            if (tick >= _pickupReturns[i]) lying |= (byte)(1 << i);
        }

        LootopiaRound round = new(
            _phase, Seconds(simulation, tick), players.Count(p => !p.Pawn.State.Dead), _winner, _eliminations,
            _latest.Killer, _latest.Victim);
        foreach ((_, LootopiaPawn pawn) in players)
        {
            pawn.Vitals.Pickups = lying;
            pawn.Round = round;
        }

        Spectate(players);
    }

    // The eliminated watch whoever eliminated them, then whoever eliminated that one, and so on.
    private void Spectate(List<(int Id, LootopiaPawn Pawn)> players)
    {
        if (_phase is not (LootopiaPhase.Running or LootopiaPhase.Over))
        {
            _watching.Clear();
            return;
        }

        HashSet<int> standing = [.. players.Where(p => !p.Pawn.State.Dead).Select(p => p.Id)];
        foreach ((int id, LootopiaPawn pawn) in players)
        {
            if (!pawn.State.Dead || standing.Count == 0)
            {
                _watching.Remove(id);
                continue;
            }

            // Your own side first: a team-mate still standing is the body you want to watch, and it is the one that can
            // still win the match for you. The killer's chain is for when your side is gone.
            int teamMate = standing
                .Where(other => LootopiaTeams.Together(Playlist, id, other))
                .DefaultIfEmpty(0)
                .Min();
            if (teamMate != 0)
            {
                _watching[id] = teamMate;
                pawn.Round = pawn.Round with { Watching = teamMate };

                continue;
            }

            int watched = _watching.GetValueOrDefault(id, id);
            for (int i = 0; i < _killers.Count && !standing.Contains(watched); i++)
            {
                watched = _killers.GetValueOrDefault(watched, watched);
            }

            // Nobody to follow: the storm did it, or the trail went cold.
            _watching[id] = standing.Contains(watched) ? watched : standing.Min();
            pawn.Round = pawn.Round with { Watching = _watching[id] };
        }
    }

    // Whoever arrives in the middle of a match waits for the next one.
    private void Admit(List<(int Id, LootopiaPawn Pawn)> players)
    {
        _known.IntersectWith(players.Select(p => p.Id));
        foreach ((int id, LootopiaPawn pawn) in players)
        {
            if (_known.Add(id) && _phase is LootopiaPhase.Running or LootopiaPhase.Over) pawn.Eliminate();
        }
    }

    private void Storm(ServerSimulation simulation, List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        if ((tick - _since) % (uint)simulation.TickRate != 0) return;

        float radius = LootopiaMatch.StormRadiusAt(Seconds(simulation, tick));
        foreach ((int id, LootopiaPawn pawn) in players)
        {
            Vector3 position = pawn.State.Position;
            if (new Vector2(position.X, position.Z).Length() > radius
                && pawn.Damage((int)LootopiaMatch.StormDamagePerSecond, tick + RespawnTicks))
            {
                Announce(0, id);
            }
        }
    }

    private void Advance(ServerSimulation simulation, List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        uint elapsed = tick - _since;
        switch (_phase)
        {
            // Two players on the same side are still one side, and one side is no match.
            case LootopiaPhase.Waiting when Sides(players) >= 2:
                Enter(LootopiaPhase.Countdown, tick);
                break;

            case LootopiaPhase.Countdown when Sides(players) < 2:
                Enter(LootopiaPhase.Waiting, tick);
                break;

            case LootopiaPhase.Countdown when elapsed >= CountdownTicks:
                Start(players, tick);
                break;

            case LootopiaPhase.Running:
                List<int> standing = [.. players.Where(p => !p.Pawn.State.Dead).Select(p => p.Id)];
                // Won by a side: in duos the last player standing with a team-mate still up has not won yet.
                if (standing.Select(id => LootopiaTeams.Of(Playlist, id)).Distinct().Count() > 1) break;

                _winner = standing.Count > 0 ? standing.Min() : 0;
                Enter(LootopiaPhase.Over, tick);
                Logger.Info(
                    $"[Match] Over after {elapsed / (uint)simulation.TickRate} s. Winner: {_winner} " +
                    $"(team {LootopiaTeams.Of(Playlist, _winner)} of {LootopiaTeams.Size(Playlist)}).");
                break;

            case LootopiaPhase.Over when elapsed >= ResultTicks:
                // Everybody gets up for the warm-up.
                foreach ((_, LootopiaPawn pawn) in players) pawn.Respawn();
                _winner = 0;
                Enter(Sides(players) >= 2 ? LootopiaPhase.Countdown : LootopiaPhase.Waiting, tick);
                break;
        }
    }

    private void Start(List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        for (int i = 0; i < players.Count; i++)
        {
            // Not the same corner every time.
            players[i].Pawn.Restart(Spawns(i + (_matches * 7)));
        }

        _matches++;
        _killers.Clear();
        Array.Clear(_pickupReturns);
        // Where everyone was before must not be shot at.
        _history.Clear();
        Enter(LootopiaPhase.Running, tick);
        Logger.Info($"[Match] Started with {players.Count} players.");
    }

    private int Sides(List<(int Id, LootopiaPawn Pawn)> players) =>
        LootopiaTeams.Sides(Playlist, players.Select(p => p.Id));

    private void Enter(LootopiaPhase phase, uint tick)
    {
        _phase = phase;
        _since = tick;
    }

    private void Announce(int killer, int victim)
    {
        _eliminations++;
        _killers[victim] = killer;
        _latest = (killer, victim);
    }

    private float Seconds(ServerSimulation simulation, uint tick)
    {
        float elapsed = (tick - _since) / (float)simulation.TickRate;
        return _phase switch
        {
            LootopiaPhase.Countdown => (CountdownTicks / (float)simulation.TickRate) - elapsed,
            LootopiaPhase.Over => (ResultTicks / (float)simulation.TickRate) - elapsed,
            LootopiaPhase.Running => elapsed,
            _ => 0f,
        };
    }

    private void Record(List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        foreach (int gone in _history.Keys.Except(players.Select(p => p.Id)).ToList())
        {
            _history.Remove(gone);
        }

        foreach ((int id, LootopiaPawn pawn) in players)
        {
            if (!_history.TryGetValue(id, out Sample[]? samples)) _history[id] = samples = new Sample[HistoryLength];

            LootopiaMovementState state = pawn.State;
            float height = state.Sliding ? LootopiaMovement.SlideHeight
                : state.Crouched ? LootopiaMovement.CrouchHeight
                : LootopiaMovement.StandHeight;
            samples[tick % HistoryLength] = new Sample(tick, state.Position, height, !state.Dead);
        }
    }

    // Where a player was at a moment between ticks, as a client drawing that moment would have shown them.
    private bool TryRewind(int playerId, double time, out Sample sample)
    {
        sample = default;
        if (!_history.TryGetValue(playerId, out Sample[]? samples)) return false;

        uint from = (uint)time;
        sample = samples[from % HistoryLength];
        if (sample.Tick != from) return false;

        Sample next = samples[(from + 1) % HistoryLength];
        if (next.Tick == from + 1 && Vector3.Distance(sample.Position, next.Position) <= TeleportDistance)
        {
            sample = sample with
            {
                Position = Vector3.Lerp(sample.Position, next.Position, (float)(time - from)),
            };
        }

        return true;
    }

    private void Resolve(int shooterId, LootopiaPawn shooter, List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        LootopiaMovementState state = shooter.State;
        PlayerCommand command = shooter.LastCommand;
        bool shotgun = state.Arsenal.Weapon == 1;
        (Vector3 origin, Vector3 direction) =
            LootopiaWeapons.Ray(state.Position, command.Yaw, command.Pitch, state.Aiming);

        // The client says what it was looking at; how far back that may be is the server's to limit.
        double earliest = Math.Max(1, (double)tick - MaxRewindTicks);
        double view = command.ViewTick == 0 ? tick : Math.Clamp(command.ViewTime, earliest, tick);

        LootopiaPawn? victim = null;
        float nearest = shotgun ? ShotgunRange : RifleRange;
        Vector3 point = default;
        foreach ((int id, LootopiaPawn pawn) in players)
        {
            // Team-mates are not targets: a shot passes through them, as it does through everybody else, because
            // players do not collide.
            if (id == shooterId || LootopiaTeams.Together(Playlist, id, shooterId)) continue;
            if (pawn.State.Dead || !TryRewind(id, view, out Sample then) || !then.Alive) continue;

            float radius = LootopiaMovement.BodyRadius + (shotgun ? ShotgunSpread : 0f);
            float body = LootopiaMovement.BodyRadius;
            ShapeInstance hitbox = new()
            {
                Kind = ShapeKind.Capsule,
                Center = then.Position + new Vector3(0f, then.Height / 2f, 0f),
                Rotation = Quaternion.Identity,
                Radius = radius,
                SegmentA = then.Position + new Vector3(0f, body, 0f),
                SegmentB = then.Position + new Vector3(0f, then.Height - body, 0f),
            };
            if (ColliderGeometry.Raycast(hitbox, origin, direction, nearest, out float distance, out Vector3 at, out _))
            {
                (victim, nearest, point) = (pawn, distance, at);
            }
        }

        // Cover must block both the line of sight and the line from the player's own eyes, or they could shoot
        // over a wall with a camera that sees past it.
        Vector3 eye = state.Position + new Vector3(0f, LootopiaPlayerController.EyeHeight, 0f);
        if (victim is null || Blocked(origin, point) || Blocked(eye, point)) return;

        shooter.Vitals.Hits++;
        float damage = shotgun ? LootopiaMatch.ShotgunDamage : LootopiaMatch.RifleDamage;
        if (!victim.Damage((int)damage, tick + RespawnTicks)) return;

        shooter.Vitals.Elims++;
        Announce(shooterId, players.First(p => p.Pawn == victim).Id);
    }

    private static bool Blocked(Vector3 from, Vector3 to)
    {
        Vector3 line = to - from;
        float length = line.Length();
        return length > 1e-3f && Physics.RaycastAll(from, line / length, length)
            .Any(hit => hit.Collider is not CharacterController);
    }

    private void UseItems(LootopiaPawn pawn, uint tick)
    {
        PlayerCommand command = pawn.LastCommand;
        if (command.Has(PlayerButtons.Fire) && pawn.State.Arsenal.Weapon == 2) pawn.DrinkPotion();
        if (!command.Has(PlayerButtons.Use)) return;

        for (int i = 0; i < Pickups.Length; i++)
        {
            if (tick < _pickupReturns[i]
                || Vector3.Distance(pawn.State.Position, Pickups[i].Position) >= LootopiaMatch.PickupRadius
                || !pawn.TryCollect(Pickups[i].Kind))
            {
                continue;
            }

            _pickupReturns[i] = tick + PickupReturnTicks;
            return;
        }
    }
}
