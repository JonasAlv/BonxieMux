using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using System.Diagnostics;

namespace Skua.Core.Options;

public class OptionContainer : ObservableObject, IOptionContainer
{
    private readonly IDialogService _dialogService;

    public List<IOption> Options { get; } = new List<IOption>();

    public Dictionary<string, List<IOption>> MultipleOptions { get; } = new();

    public Dictionary<IOption, string> OptionValues { get; } = new();
    public List<string> ResetOptions { get; } = new();
    public virtual string OptionsFile { get; set; } = string.Empty;

    public OptionContainer(IDialogService dialogService)
    {
        _dialogService = dialogService;
    }

    public void SetDefaults()
    {
        Options.ForEach(o => OptionValues[o] = o.DefaultValue?.ToString() ?? string.Empty);
        foreach (IOption option in MultipleOptions.SelectMany(kvp => kvp.Value))
            OptionValues[option] = option.DefaultValue?.ToString() ?? string.Empty;
    }

    public T? Get<T>(string name) where T : IConvertible
    {
        return Get<T>(Options.Find(o => o.Name == name));
    }

    public T? Get<T>(string category, string name) where T : IConvertible
    {
        if (category == "Options")
            return Get<T>(name);

        return MultipleOptions.TryGetValue(category, out List<IOption>? list)
            ? Get<T>(list.Find(o => o.Name == name))
            : default;
    }

    private static string ToEnumText(string value)
    {
        if (!value.Contains(','))
            return value.Replace(' ', '_');

        string[] parts = value.Split(',');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i].Trim().Replace(' ', '_');
        return string.Join(", ", parts);
    }

    public T? Get<T>(IOption? option) where T : IConvertible
    {
        if (option is null || !OptionValues.TryGetValue(option, out string? value) || string.IsNullOrEmpty(value))
            return default;

        try
        {
            return typeof(T).IsEnum
                ? (T)Enum.Parse(typeof(T), ToEnumText(value))
                : (T)Convert.ChangeType(value, typeof(T));
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            string defaultStr = option.DefaultValue?.ToString() ?? string.Empty;
            OptionValues[option] = defaultStr;
            if (string.IsNullOrEmpty(defaultStr))
                return default;

            try
            {
                return typeof(T).IsEnum
                    ? (T)Enum.Parse(typeof(T), ToEnumText(defaultStr))
                    : (T)Convert.ChangeType(defaultStr, typeof(T));
            }
            catch
            {
                return default;
            }
        }
    }

    public string GetDirect(IOption? option)
    {
        if (option is null)
            return string.Empty;
        if (OptionValues.TryGetValue(option, out string? value) && value is not null)
            return value;
        return option.DefaultValue?.ToString() ?? string.Empty;
    }

    public void Set(string name, object value)
    {
        Set(Options.Find(o => o.Name == name), value);
    }

    public void Set(string category, string name, object value)
    {
        if (category == "Options")
        {
            Set(name, value);
            return;
        }

        if (MultipleOptions.TryGetValue(category, out List<IOption>? list))
            Set(list.Find(o => o.Name == name), value);
    }

    public void Set<T>(IOption? option, T value)
    {
        if (option is null)
            return;
        OptionValues[option] = value?.ToString() ?? string.Empty;
        if (!option.Transient)
            Save();
    }

    public void Configure()
    {
        SetDefaults();
        Load();
        _dialogService.ShowDialog(this, SaveOptions);
    }

    private void SaveOptions(IOptionContainerViewModel vm)
    {
        foreach (IOptionContainerItemViewModel optionViewModel in vm.Options)
        {
            if (optionViewModel.Option is null)
                continue;

            if (optionViewModel.Type.IsEnum)
            {
                string enumStr = ToEnumText(optionViewModel.SelectedValue ?? string.Empty);
                OptionValues[optionViewModel.Option] = enumStr;
            }
            else
            {
                OptionValues[optionViewModel.Option] = optionViewModel.Value?.ToString() ?? string.Empty;
            }
        }
        Save();
    }

    public void Load()
    {
        ResetOptions.Clear();
        if (string.IsNullOrWhiteSpace(OptionsFile) || !File.Exists(OptionsFile))
        {
            return;
        }

        try
        {
            foreach (string rawLine in File.ReadLines(OptionsFile))
            {
                string line = rawLine.TrimEnd('\r', '\n');
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                int equalsIndex = line.IndexOf('=');
                if (equalsIndex <= 0)
                    continue;

                string keyPart = line[..equalsIndex].Trim();
                string value = line[(equalsIndex + 1)..].Replace("\\n", "\n").Replace("\\r", "\r");
                int colonIndex = keyPart.IndexOf(':');
                if (colonIndex > 0)
                {
                    string category = keyPart[..colonIndex];
                    string name = keyPart[(colonIndex + 1)..];
                    IOption? option = category switch
                    {
                        "Options" => Options.Find(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)),
                        _ => MultipleOptions.TryGetValue(category, out var list) ? list.Find(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null,
                    };
                    if (option is not null)
                        OptionValues[option] = value;
                }
                else
                {
                    IOption? option = Options.Find(o => o.Name.Equals(keyPart, StringComparison.OrdinalIgnoreCase));
                    if (option is not null)
                        OptionValues[option] = value;
                }
            }
            ResetInvalidEnumValues();
            OnPropertyChanged(nameof(MultipleOptions));
            OnPropertyChanged(nameof(OptionValues));
            OnPropertyChanged(nameof(Options));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to load options from '{OptionsFile}': {ex.Message}");
        }
    }

    private void ResetInvalidEnumValues()
    {
        foreach (IOption option in Options.Concat(MultipleOptions.SelectMany(kvp => kvp.Value)))
        {
            if (!option.Type.IsEnum
                || !OptionValues.TryGetValue(option, out string? value)
                || string.IsNullOrEmpty(value)
                || Enum.TryParse(option.Type, ToEnumText(value), out _))
                continue;

            string defaultValue = option.DefaultValue?.ToString() ?? string.Empty;
            OptionValues[option] = defaultValue;
            string name = option.Category == "Options" ? option.ToString() : $"{option.Category} > {option}";
            ResetOptions.Add($"{name}: \"{value}\" → \"{defaultValue.Replace('_', ' ')}\"");
        }
    }

    public void Save()
    {
        if (string.IsNullOrWhiteSpace(OptionsFile))
            return;

        try
        {
            string? dir = Path.GetDirectoryName(OptionsFile);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            List<string> linesToSave = new();
            static string EscapeValue(string value) => value.Replace("\r", "\\r").Replace("\n", "\\n");
            linesToSave.AddRange(Options.Where(o => !o.Transient).Select(o => $"Options:{o.Name}={EscapeValue(OptionValues.GetValueOrDefault(o, string.Empty))}"));
            foreach (KeyValuePair<string, List<IOption>> item in MultipleOptions)
                linesToSave.AddRange(item.Value.Where(o => !o.Transient).Select(o => $"{item.Key}:{o.Name}={EscapeValue(OptionValues.GetValueOrDefault(o, string.Empty))}"));
            string tempPath = $"{OptionsFile}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllLines(tempPath, linesToSave);
                File.Move(tempPath, OptionsFile, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to save options to '{OptionsFile}': {ex.Message}");
        }
    }
}