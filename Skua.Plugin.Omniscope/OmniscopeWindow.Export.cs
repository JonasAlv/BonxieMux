using Avalonia.Interactivity;
using Skua.Plugin.Omniscope.Services;

namespace Skua.Plugin.Omniscope;

public partial class OmniscopeWindow
{
    private async void ExportData_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            string exportPath = await OmniscopeCatalogService.ExportCatalogAsync(_dataSnapshot, _mapSnapshot);
            DataStatusText.Text = $"Exported {_dataSnapshot.Count:N0} Game Records + {_mapSnapshot.Count:N0} Map References  /  {exportPath}";
        }
        catch (Exception ex)
        {
            DataStatusText.Text = $"Catalog Export Failed  /  {ex.Message}";
        }
    }
}
