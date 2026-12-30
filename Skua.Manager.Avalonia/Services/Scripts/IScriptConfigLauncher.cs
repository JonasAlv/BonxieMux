using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scripts;

public interface IScriptConfigLauncher
{
    Task ConfigureScriptAsync(string? scriptPath, string? overrideStorage = null);
    Task ConfigureProfileAsync(string scriptPath, string? profileValue, string? copyFromValue = null);
    string? PickScriptFile(string? currentPath = null);
}
