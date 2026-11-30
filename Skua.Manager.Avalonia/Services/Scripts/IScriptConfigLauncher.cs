using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scripts;

public interface IScriptConfigLauncher
{
    Task ConfigureScriptAsync(string? scriptPath, string? overrideStorage = null);
    void OpenScriptRepo();
    void OpenScriptsFolder();
}
