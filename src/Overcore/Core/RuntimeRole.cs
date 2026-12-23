namespace Overcore.Core;

/// <summary>What kind of process the engine is running in.</summary>
public static class RuntimeRole
{
    /// <summary>
    /// True in a dedicated server: no window, no local player. Gameplay code skips cameras-and-HUD work when set.
    /// <see cref="Netcode.ServerSimulation"/> sets it for its lifetime.
    /// </summary>
    public static bool IsDedicatedServer { get; internal set; }
}
