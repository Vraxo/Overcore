namespace Overcore.Netcode;

/// <summary>What a server decides between players, such as who shot whom.</summary>
public interface IGameRules
{
    /// <summary>Runs once a tick, after every player has been simulated.</summary>
    /// <param name="tick">The tick just simulated, as snapshots of it will be numbered.</param>
    void AfterPlayers(ServerSimulation simulation, uint tick);
}
