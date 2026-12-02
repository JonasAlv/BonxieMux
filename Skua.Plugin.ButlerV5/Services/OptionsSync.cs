using Skua.Core.Interfaces;

namespace ButlerV5;

/// <summary>
/// Watches the shared options file for cross-client edits and keeps the per-account
/// <see cref="ButlerClassType"/> synchronized without clobbering other accounts.
/// </summary>
internal sealed class OptionsSync
{
    private readonly Func<IPluginContainer?> _getContainer;
    private readonly Func<string, ButlerClassType, ButlerClassType> _getOptionEnum;
    private readonly Action<string, string> _log;

    private bool _classTypePushed;
    private ButlerClassType _lastUiClassType;
    private DateTime _lastOptionsFileTime = DateTime.MinValue;

    public OptionsSync(
        Func<IPluginContainer?> getContainer,
        Func<string, ButlerClassType, ButlerClassType> getOptionEnum,
        Action<string, string> log)
    {
        _getContainer = getContainer;
        _getOptionEnum = getOptionEnum;
        _log = log;
    }

    public void Tick(string? ownUsername)
    {
        if (ownUsername != null)
            SyncClassTypeOption(ownUsername);
        else
            _classTypePushed = false;

        CheckOptionsReload();
    }

    private void CheckOptionsReload()
    {
        try
        {
            IPluginContainer? container = _getContainer();
            string? path = container?.OptionsFile;
            if (path == null || !File.Exists(path))
                return;

            DateTime fileTime = File.GetLastWriteTimeUtc(path);
            if (_lastOptionsFileTime == DateTime.MinValue)
            {
                _lastOptionsFileTime = fileTime;
                return;
            }
            if (fileTime <= _lastOptionsFileTime)
                return;
            _lastOptionsFileTime = fileTime;

            container!.OptionContainer.Load();
            if (_classTypePushed)
                SetOptionQuiet("classType", _lastUiClassType.ToString());

            DebugLog.Log("Plugin", "options file changed on disk - reloaded (live settings sync)");
            _log("Settings reloaded (changed from another client).", "Settings reloaded (changed from another client).");
        }
        catch (Exception ex)
        {
            DebugLog.Log("Plugin", $"options reload failed: {ex.Message}");
        }
    }

    private void SyncClassTypeOption(string me)
    {
        try
        {
            if (!_classTypePushed)
            {
                _lastUiClassType = AccountConfig.GetClassType(me);
                SetOptionQuiet("classType", _lastUiClassType.ToString());
                _classTypePushed = true;
                DebugLog.Log("Plugin", $"class type for {me} loaded: {_lastUiClassType}");
                return;
            }

            ButlerClassType ui = _getOptionEnum("classType", _lastUiClassType);
            if (ui != _lastUiClassType)
            {
                _lastUiClassType = ui;
                AccountConfig.SetClassType(me, ui);
                DebugLog.Log("Plugin", $"class type for {me} -> {ui} (changed in options window)");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Log("Plugin", $"class type sync failed: {ex.Message}");
        }
    }

    private void SetOptionQuiet(string name, string value)
    {
        try
        {
            IOptionContainer? oc = _getContainer()?.OptionContainer;
            IOption? option = oc?.Options.FirstOrDefault(o => o.Name == name);
            if (oc != null && option != null)
                oc.OptionValues[option] = value;
        }
        catch (Exception ex)
        {
            DebugLog.Log("Plugin", $"quiet option set failed: {ex.Message}");
        }
    }
}
