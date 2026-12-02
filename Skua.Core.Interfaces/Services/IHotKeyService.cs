using Skua.Core.Models;

namespace Skua.Core.Interfaces;

public interface IHotKeyService
{
    void Reload();

    List<T> GetHotKeys<T>()
        where T : IHotKey, new();

    List<string> GetAvailableHotKeyBindings() => new List<string>();

    IReadOnlyDictionary<string, string> GetGestureMap() => new Dictionary<string, string>();

    HotKey? ParseToHotKey(string keyGesture);
}