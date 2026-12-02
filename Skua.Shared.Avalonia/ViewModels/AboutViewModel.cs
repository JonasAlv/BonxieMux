namespace Skua.Shared.Avalonia.ViewModels;

public class AboutViewModel : BotControlViewModelBase
{
    private const string AboutMarkdown = @"# BonxieMux
A Linux-native, tabbed multi-client derivative of Skua, engineered for advanced automation, stability, and streamlined multi-account management.

### Key Features
* **Headless Mode:** Reduced framerate and quality viewport for minimal CPU/GPU usage per instance.
* **Autonomous Scheduling:** Built-in queue to schedule scripts at specific dates and times.
* **Unified Tabbed UI:** Native Linux Wayland DMA-BUF interface with tabbed, multi-client management and Army controls.
* **Engine Optimizations:** Powered by Mugetsu (custom Ruffle build) with background connection stability.

### Disclaimer
**Educational & Personal Use Only.** This project is provided ""as-is"" under the MIT License. Use of this software may violate the Terms of Service of the associated game. By using this tool, you acknowledge that you do so entirely at your own risk.";

    public AboutViewModel() : base("About")
    {
    }

    public string MarkdownDoc => AboutMarkdown;
}
