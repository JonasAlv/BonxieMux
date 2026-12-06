using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Skills;
using System.Text.Json;

namespace Skua.Core.Skills;

public class AdvancedSkillContainer : ObservableRecipient, IAdvancedSkillContainer, IDisposable
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private List<AdvancedSkill> _loadedSkills = new();
    private readonly string _defaultSkillsSetsPath;
    private readonly string _userSkillsSetsPath;
    private CancellationTokenSource? _saveCts;
    private readonly List<Task> _inFlightIoTasks = new();
    private string? _loadedFilePath;

    public List<AdvancedSkill> LoadedSkills
    {
        get => Volatile.Read(ref _loadedSkills);
        set => SetProperty(ref _loadedSkills, value, true);
    }

    public AdvancedSkillContainer()
    {
        _defaultSkillsSetsPath = ClientFileSources.SkuaAdvancedSkillsFile;
        _userSkillsSetsPath = Path.Combine(ClientFileSources.SkuaDIR, "UserAdvancedSkills.json");

        string rootDefaultSkills = Path.Combine(AppContext.BaseDirectory, "AdvancedSkills.json");
        if (File.Exists(rootDefaultSkills) && !File.Exists(_defaultSkillsSetsPath))
        {
            File.Copy(rootDefaultSkills, _defaultSkillsSetsPath, true);
        }
        LoadSkills();
    }

    public void Add(AdvancedSkill skill)
    {
        lock (_sync)
        {
            var next = new List<AdvancedSkill>(_loadedSkills) { skill };
            Volatile.Write(ref _loadedSkills, next);
        }
        Save();
    }

    public void Remove(AdvancedSkill skill)
    {
        lock (_sync)
        {
            var next = new List<AdvancedSkill>(_loadedSkills);
            next.Remove(skill);
            Volatile.Write(ref _loadedSkills, next);
        }
        Save();
    }

    public void TryOverride(AdvancedSkill skill)
    {
        lock (_sync)
        {
            var next = new List<AdvancedSkill>(_loadedSkills);
            int index = next.IndexOf(skill);
            if (index < 0)
                next.Add(skill);
            else
                next[index] = skill;
            Volatile.Write(ref _loadedSkills, next);
        }
        Save();
    }

    private void _CopyDefaultSkills()
    {
        IGetScriptsService getScripts = Ioc.Default.GetRequiredService<IGetScriptsService>();
        if (!File.Exists(_defaultSkillsSetsPath))
            Task.Run(() => getScripts.UpdateSkillSetsFile()).GetAwaiter().GetResult();

        if (File.Exists(_userSkillsSetsPath))
            File.Delete(_userSkillsSetsPath);

        if (File.Exists(_defaultSkillsSetsPath))
            File.Copy(_defaultSkillsSetsPath, _userSkillsSetsPath, true);
    }

    public void SyncSkills()
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (_disposed)
                return;
            _saveCts?.Cancel();
            cts = new CancellationTokenSource();
            _saveCts = cts;
            TrackIoTask(Task.Run(() => RunSerializedAsync(ct =>
            {
                _CopyDefaultSkills();
                LoadSkillsInternal(ct, notify: false, acquireGate: false);
                return Task.CompletedTask;
            }, cts, notifyAfterGate: true)));
        }
    }

    public void LoadSkills() => LoadSkillsInternal(CancellationToken.None, notify: true, acquireGate: true);

    private void LoadSkillsInternal(CancellationToken ct, bool notify, bool acquireGate)
    {
        if (ct.IsCancellationRequested)
            return;

        bool acquired = false;
        try
        {
            if (acquireGate)
            {
                _ioGate.Wait(ct);
                acquired = true;
            }

            _loadedFilePath = _userSkillsSetsPath;

            if (!File.Exists(_userSkillsSetsPath))
                _CopyDefaultSkills();

            if (File.Exists(_userSkillsSetsPath))
            {
                string fileContent = File.ReadAllText(_userSkillsSetsPath);
                LoadFromJson(fileContent);
            }
            else
            {
                lock (_sync)
                {
                    Volatile.Write(ref _loadedSkills, new List<AdvancedSkill>());
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (acquired)
            {
                try { _ioGate.Release(); } catch (ObjectDisposedException) { }
            }
        }

        if (notify)
            NotifyLoadedSkillsChanged();
    }

    private void NotifyLoadedSkillsChanged()
    {
        OnPropertyChanged(nameof(LoadedSkills));
        Broadcast(new(), Volatile.Read(ref _loadedSkills), nameof(LoadedSkills));
    }

    private void LoadFromJson(string jsonContent)
    {
        try
        {
            AdvancedSkillsConfigJson? parsed = JsonSerializer.Deserialize<AdvancedSkillsConfigJson>(jsonContent);
            if (parsed == null)
                return;

            List<AdvancedSkill> loadedList = new();
            foreach (KeyValuePair<string, Dictionary<string, SkillModeJson>> classEntry in parsed)
            {
                string className = classEntry.Key;
                foreach (KeyValuePair<string, SkillModeJson> modeEntry in classEntry.Value)
                {
                    string classUseMode = modeEntry.Key;
                    SkillModeJson skillMode = modeEntry.Value;

                    string skillsStr = ConvertSkillsToString(skillMode.Skills);

                    AdvancedSkill loaded = new(
                        className,
                        skillsStr,
                        skillMode.SkillTimeout,
                        classUseMode,
                        skillMode.SkillUseMode == "UseIfAvailable" ? SkillUseMode.UseIfAvailable : SkillUseMode.WaitForCooldown,
                        skillMode.ResetComboOnTargetChange
                    );
                    if (skillMode.SkillTimeoutMs is int timeoutMs)
                        loaded.SkillTimeoutMs = timeoutMs;
                    loadedList.Add(loaded);
                }
            }

            lock (_sync)
            {
                Volatile.Write(ref _loadedSkills, loadedList);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"AdvancedSkillContainer.LoadFromJson: {ex.Message}");
        }
    }

    private string ConvertSkillsToString(List<AdvancedSkillJson> skills)
    {
        List<string> parts = new();
        foreach (AdvancedSkillJson skill in skills)
        {
            string skillStr = skill.SkillId.ToString();
            if (skill.Rules?.Count > 0)
            {
                skillStr += " " + ConvertRulesToString(skill.Rules, skill.MultiAura, skill.MultiAuraOperator, skill.RuleOperator == "OR");
            }
            if (skill.SkipOnMatch)
            {
                skillStr += "S";
            }
            parts.Add(skillStr);
        }
        return string.Join(" | ", parts);
    }

    /// <summary>
    /// The rule text of one step. With <paramref name="matchAny"/> the conditions are joined by " OR " (a multi-aura group counts as one), otherwise by spaces.
    /// </summary>
    private string ConvertRulesToString(List<SkillRuleJson> rules, bool isMultiAura, string? multiAuraOperator, bool matchAny = false)
    {
        List<string> ruleParts = new();
        List<SkillRuleJson> multiAuraRules = new();
        List<SkillRuleJson> singleAuraRules = new();
        List<SkillRuleJson> otherRules = new();

        foreach (SkillRuleJson rule in rules)
        {
            if (isMultiAura && rule.Type == "MultiAura")
                multiAuraRules.Add(rule);
            else if (!isMultiAura && rule.Type == "Aura")
                singleAuraRules.Add(rule);
            else if (rule.Type is not "MultiAura" and not "Aura" and not "Skip")
                otherRules.Add(rule);
        }

        foreach (SkillRuleJson? rule in otherRules)
        {
            string percentIndicator = (rule.IsPercentage ?? true) ? "%" : "#";
            switch (rule.Type)
            {
                case "Health":
                    ruleParts.Add($"H{(rule.Comparison == "greater" ? ">" : "<")}{rule.Value}{percentIndicator}");
                    break;

                case "Mana":
                    ruleParts.Add($"M{(rule.Comparison == "greater" ? ">" : "<")}{rule.Value}{percentIndicator}");
                    break;

                case "PartyHealth":
                    ruleParts.Add($"PH{(rule.Comparison == "greater" ? ">" : "<")}{rule.Value}{percentIndicator}");
                    break;

                case "Wait":
                    ruleParts.Add($"WW{rule.Timeout}");
                    break;
            }
        }

        if (isMultiAura && multiAuraRules.Count > 0)
        {
            string opChar = "&";
            if (!string.IsNullOrEmpty(multiAuraOperator))
            {
                opChar = multiAuraOperator switch
                {
                    "OR" => ":",
                    _ => "&"
                };
            }

            List<string> group = new();
            for (int i = 0; i < multiAuraRules.Count; i++)
            {
                SkillRuleJson rule = multiAuraRules[i];
                string suffix = i < multiAuraRules.Count - 1 ? opChar : "";
                group.Add($"MA{(rule.Comparison == "greater" ? ">" : "<")}\"{rule.AuraName}\" {rule.Value}{(rule.AuraTarget == "target" ? " TARGET" : "")}{suffix}");
            }
            ruleParts.Add(string.Join(" ", group));
        }
        else if (singleAuraRules.Count > 1)
        {
            // Separate aura rules become one multi-aura group: joined like the step's other conditions, so with OR
            // any one of them is enough (":"), otherwise all of them (as before, "&").
            string opChar = matchAny ? ":" : "&";
            List<string> group = new();
            for (int i = 0; i < singleAuraRules.Count; i++)
            {
                SkillRuleJson rule = singleAuraRules[i];
                string suffix = i < singleAuraRules.Count - 1 ? opChar : "";
                group.Add($"MA{(rule.Comparison == "greater" ? ">" : "<")}\"{rule.AuraName}\" {rule.Value}{(rule.AuraTarget == "target" ? " TARGET" : "")}{suffix}");
            }
            ruleParts.Add(string.Join(" ", group));
        }
        else if (singleAuraRules.Count == 1)
        {
            SkillRuleJson rule = singleAuraRules[0];
            ruleParts.Add($"A{(rule.Comparison == "greater" ? ">" : "<")}\"{rule.AuraName}\" {rule.Value}{(rule.AuraTarget == "target" ? " TARGET" : "")}");
        }

        return string.Join(matchAny ? " OR " : " ", ruleParts);
    }

    public Dictionary<string, List<string>> GetAvailableClassModes()
    {
        lock (_sync)
        {
            Dictionary<string, List<string>> result = new();
            foreach (AdvancedSkill skill in _loadedSkills)
            {
                if (!result.TryGetValue(skill.ClassName, out List<string>? modes))
                {
                    modes = new List<string>();
                    result[skill.ClassName] = modes;
                }

                string mode = skill.ClassUseMode.ToString();
                if (!modes.Contains(mode))
                    modes.Add(mode);
            }
            return result;
        }
    }

    public AdvancedSkill? GetClassModeSkills(string className, string mode)
    {
        lock (_sync)
        {
            return _loadedSkills.FirstOrDefault(s => s.ClassName == className && s.ClassUseMode.ToString() == mode);
        }
    }

    public void ResetSkillsSets()
    {
        SyncSkills();
    }

    public void Save()
    {
        CancellationTokenSource cts;
        List<AdvancedSkill> snapshot;
        string jsonPath;
        lock (_sync)
        {
            if (_disposed)
                return;
            _saveCts?.Cancel();
            cts = new CancellationTokenSource();
            _saveCts = cts;
            snapshot = new List<AdvancedSkill>(_loadedSkills);
            jsonPath = _loadedFilePath ?? Path.ChangeExtension(_userSkillsSetsPath, ".json");
            if (!jsonPath.EndsWith(".json"))
                jsonPath = Path.ChangeExtension(jsonPath, ".json");

            TrackIoTask(Task.Run(() => RunSerializedAsync(ct =>
            {
                SaveToJson(jsonPath, snapshot);
                return Task.CompletedTask;
            }, cts, notifyAfterGate: false)));
        }
    }

    private void TrackIoTask(Task task)
    {
        _inFlightIoTasks.RemoveAll(static t => t.IsCompleted);
        _inFlightIoTasks.Add(task);
    }

    private async Task RunSerializedAsync(Func<CancellationToken, Task> work, CancellationTokenSource cts, bool notifyAfterGate)
    {
        bool acquired = false;
        bool completed = false;
        try
        {
            await _ioGate.WaitAsync(cts.Token).ConfigureAwait(false);
            acquired = true;
            if (!cts.IsCancellationRequested)
            {
                await work(cts.Token).ConfigureAwait(false);
                completed = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"AdvancedSkillContainer: {ex.Message}");
        }
        finally
        {
            if (acquired)
            {
                try { _ioGate.Release(); } catch (ObjectDisposedException) { }
            }
            lock (_sync)
            {
                if (ReferenceEquals(_saveCts, cts))
                    _saveCts = null;
            }
            cts.Dispose();
        }

        if (completed && notifyAfterGate && !_disposed)
            NotifyLoadedSkillsChanged();
    }

    private static void SaveToJson(string filePath, List<AdvancedSkill> skills)
    {
        AdvancedSkillsConfigJson config = new();

        foreach (AdvancedSkill skill in skills)
        {
            if (!config.ContainsKey(skill.ClassName))
                config[skill.ClassName] = new Dictionary<string, SkillModeJson>();

            SkillModeJson skillMode = new()
            {
                SkillUseMode = skill.SkillUseMode == SkillUseMode.UseIfAvailable ? "UseIfAvailable" : "WaitForCooldown",
                SkillTimeout = skill.SkillTimeout,
                // Only when the ticks can't hold it exactly, so files stay as older versions write them.
                SkillTimeoutMs = skill.SkillTimeoutMs > 0 && skill.SkillTimeoutMs % AdvancedSkill.TickMs != 0 ? skill.SkillTimeoutMs : null,
                ResetComboOnTargetChange = skill.ResetComboOnTargetChange,
                Skills = AdvancedSkillsParser.ParseSkillString(skill.Skills)
            };

            config[skill.ClassName][skill.ClassUseMode.ToString()] = skillMode;
        }

        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        string json = JsonSerializer.Serialize(config, options);
        string tmp = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, filePath, overwrite: true);
            tmp = string.Empty;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    private bool _disposed = false;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            CancellationTokenSource? cts;
            Task[] pendingTasks;
            lock (_sync)
            {
                _disposed = true;
                cts = _saveCts;
                pendingTasks = _inFlightIoTasks.Where(static t => !t.IsCompleted).ToArray();
            }

            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
            try
            {
                if (pendingTasks.Length > 0)
                    Task.WhenAll(pendingTasks).Wait(2000);
            }
            catch { }
            _ioGate.Dispose();
            lock (_sync)
            {
                Volatile.Write(ref _loadedSkills, new List<AdvancedSkill>());
            }
        }
        else
        {
            _disposed = true;
        }
    }
}