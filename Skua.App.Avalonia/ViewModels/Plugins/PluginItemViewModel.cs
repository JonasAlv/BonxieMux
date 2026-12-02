using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;

namespace Skua.App.Avalonia.ViewModels.Plugins;

public partial class PluginItemViewModel : ObservableObject
{
    private readonly IPluginManager _pluginManager;

    public PluginItemViewModel(IPluginContainer container, bool hasOptions, IPluginManager pluginManager)
    {
        Container = container;
        HasOptions = hasOptions;
        _pluginManager = pluginManager;
    }

    public IPluginContainer Container { get; }
    public bool HasOptions { get; }
    public string Author => Container.Plugin.Author;
    public string Description => Container.Plugin.Description;

    [RelayCommand]
    private void EditPluginOptions()
    {
        Container.OptionContainer.Configure();
    }

    [RelayCommand]
    private void Unload()
    {
        _pluginManager.Unload(Container.Plugin);
    }
}
