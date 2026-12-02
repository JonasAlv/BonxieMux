namespace Skua.Manager.Avalonia.Services.Scripts;

public interface IScriptTargetCoordinator
{
    bool HasPendingArmyQueueTarget { get; set; }
}

public sealed class ScriptTargetCoordinator : IScriptTargetCoordinator
{
    public bool HasPendingArmyQueueTarget { get; set; }
}
