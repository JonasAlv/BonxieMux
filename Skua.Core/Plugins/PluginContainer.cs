using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Models;

namespace Skua.Core.Plugins;

public class PluginContainer : IPluginContainer
{
    public IOptionContainer OptionContainer { get; }
    public ISkuaPlugin Plugin { get; }
    public string OptionsFile { get; }

    public PluginContainer(ISkuaPlugin plugin)
    {
        OptionContainer = Ioc.Default.GetRequiredService<IOptionContainer>();
        Plugin = plugin;
        string pluginDir = PluginManager.GetPluginDataDirectory(plugin);
        OptionsFile = Path.Combine(pluginDir, $"{Plugin.OptionsStorage}.cfg");

        string legacyOptions = Path.Combine(ClientFileSources.SkuaPluginsDIR, "options", $"{Plugin.OptionsStorage}.cfg");
        if (!File.Exists(OptionsFile) && File.Exists(legacyOptions))
        {
            try
            {
                File.Move(legacyOptions, OptionsFile);
            }
            catch { }
        }

        if (plugin.Options is not null)
            OptionContainer.Options.AddRange(plugin.Options);
        OptionContainer.OptionsFile = OptionsFile;
    }

    public override string ToString()
    {
        return Plugin.Name;
    }
}