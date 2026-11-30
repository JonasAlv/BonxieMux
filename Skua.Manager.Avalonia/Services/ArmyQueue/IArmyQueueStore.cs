using Skua.Core.Models;
using System.Collections.Generic;

namespace Skua.Manager.Avalonia.Services.ArmyQueue;

public interface IArmyQueueStore
{
    Dictionary<string, ArmyQueueConfig> LoadPresets();
    ArmyQueueConfig? GetPreset(string name);
    void SavePreset(ArmyQueueConfig config);
    void DeletePreset(string name);
    ArmyQueueConfig? LoadActiveQueue();
    void SaveActiveQueue(ArmyQueueConfig config);
}
