using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Models;
using Skua.Core.Models.GitHub;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;

namespace Skua.Shared.Avalonia.Services.Scripts;

/// <summary>
/// Deep catalog indexer owning local script scanning, custom folder/file tracking,
/// pin persistence, metadata normalization, and search/sort ranking for <see cref="ScriptRepoViewModel"/>.
/// </summary>
public sealed class ScriptCatalogIndex
{
    private readonly ISettingsService _settingsService;
    private readonly ICustomScriptService _customScripts;

    public ScriptCatalogIndex(ISettingsService settingsService, ICustomScriptService customScripts)
    {
        _settingsService = settingsService;
        _customScripts = customScripts;
    }

    public HashSet<string> LoadPinnedKeys()
    {
        _settingsService.ReloadSettings();
        StringCollection? pinnedList = _settingsService.Get<StringCollection>("UserPinnedScripts");
        return new HashSet<string>(
            pinnedList?.Cast<string>()
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Replace('\\', '/').Trim()) ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
    }

    public void SetPinned(string scriptKey, bool isPinned)
    {
        StringCollection pinnedList = _settingsService.Get<StringCollection>("UserPinnedScripts") ?? new StringCollection();
        for (int i = pinnedList.Count - 1; i >= 0; i--)
        {
            if (string.Equals(pinnedList[i]?.Replace('\\', '/').Trim(), scriptKey, StringComparison.OrdinalIgnoreCase))
                pinnedList.RemoveAt(i);
        }

        if (isPinned)
            pinnedList.Add(scriptKey);

        _settingsService.Set("UserPinnedScripts", pinnedList);
    }

    public void SetCustomFolder(string folder)
    {
        _settingsService.Set("UserCustomScriptsFolder", folder);
        _customScripts.SetCustomFolder(folder);
    }

    public void AddCustomScriptFile(string path)
    {
        StringCollection list = _settingsService.Get<StringCollection>("UserCustomScriptsList") ?? new StringCollection();
        if (!list.Contains(path))
        {
            list.Add(path);
            _settingsService.Set("UserCustomScriptsList", list);
            _customScripts.AddCustomFile(path);
        }
    }

    public void RemoveCustomScriptFile(string filePath)
    {
        StringCollection? list = _settingsService.Get<StringCollection>("UserCustomScriptsList");
        if (list != null && list.Contains(filePath))
        {
            list.Remove(filePath);
            _settingsService.Set("UserCustomScriptsList", list);
        }
    }

    public List<ScriptInfoViewModel> BuildCatalog(
        IEnumerable<ScriptInfo>? repoScripts,
        string filterBy,
        bool sortByDate,
        bool sortDescending,
        string? scriptsDir = null)
    {
        HashSet<string> pinnedSet = LoadPinnedKeys();
        string resolvedScriptsDir = string.IsNullOrEmpty(scriptsDir) ? ClientFileSources.SkuaScriptsDIR : scriptsDir;
        Dictionary<string, long> existingLocalFiles = IndexLocalScripts(resolvedScriptsDir);

        List<ScriptInfoViewModel> viewModels = new();
        bool isAllFilter = string.Equals(filterBy, "All", StringComparison.OrdinalIgnoreCase);
        bool isPinnedFilter = string.Equals(filterBy, "Pinned", StringComparison.OrdinalIgnoreCase);
        bool isLocalFilter = string.Equals(filterBy, "Local", StringComparison.OrdinalIgnoreCase);

        if (!isLocalFilter && repoScripts != null)
        {
            foreach (ScriptInfo script in repoScripts)
            {
                string repoKey = script.FilePath.Replace('\\', '/').Trim();
                bool isPinned = pinnedSet.Contains(repoKey) || pinnedSet.Contains(script.LocalFile.Replace('\\', '/').Trim());

                if (isPinnedFilter)
                {
                    if (!isPinned) continue;
                }
                else if (!isAllFilter && !MatchesCategoryFilter(script.FilePath, filterBy))
                {
                    continue;
                }

                NormalizeMetadata(script);
                string localPath = Path.GetFullPath(script.LocalFile);
                bool downloaded = existingLocalFiles.TryGetValue(localPath, out long size)
                    || (existingLocalFiles.Count == 0 && File.Exists(localPath));
                int localSize = downloaded
                    ? (int)(size > 0 ? size : (File.Exists(localPath) ? new FileInfo(localPath).Length : 0))
                    : 0;
                script.CachedDownloaded = downloaded;
                script.CachedLocalSize = localSize;

                viewModels.Add(new ScriptInfoViewModel(script, null, false, downloaded, localSize, isPinned));
            }
        }

        if (isAllFilter || isLocalFilter || isPinnedFilter)
            AppendCustomScripts(viewModels, pinnedSet, isPinnedFilter);

        viewModels.Sort((a, b) => CompareScripts(a, b, sortByDate, sortDescending));
        return viewModels;
    }

    public static int CompareScripts(ScriptInfoViewModel a, ScriptInfoViewModel b, bool byDate, bool descending)
    {
        if (a.IsPinned != b.IsPinned)
            return a.IsPinned ? -1 : 1;

        if (byDate)
        {
            if (a.HasCreationDate != b.HasCreationDate)
                return a.HasCreationDate ? -1 : 1;

            int dateCmp = a.HasCreationDate
                ? a.Info.CreationDate!.Value.ToUniversalTime().CompareTo(b.Info.CreationDate!.Value.ToUniversalTime())
                : 0;
            if (dateCmp != 0)
                return descending ? -dateCmp : dateCmp;

            return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
        }

        int cmp = string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
        return descending ? -cmp : cmp;
    }

    public static List<ScriptInfoViewModel> FilterMatches(IReadOnlyList<ScriptInfoViewModel> scripts, string? text, string scope)
    {
        string query = (text ?? string.Empty).Trim();
        if (query.Length == 0)
            return scripts.ToList();

        return scripts.Select(s => (Script: s, Rank: s.SearchRank(query, scope)))
            .Where(m => m.Rank.HasValue)
            .OrderBy(m => m.Rank)
            .Select(m => m.Script)
            .ToList();
    }

    private static Dictionary<string, long> IndexLocalScripts(string scriptsDir)
    {
        Dictionary<string, long> files = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(scriptsDir))
                return files;

            foreach (string filePath in Directory.EnumerateFiles(scriptsDir, "*.cs", SearchOption.AllDirectories))
            {
                try { files[Path.GetFullPath(filePath)] = new FileInfo(filePath).Length; }
                catch { files[Path.GetFullPath(filePath)] = 0; }
            }
        }
        catch { }

        return files;
    }

    private static bool MatchesCategoryFilter(string filePath, string filter)
    {
        string[] parts = filePath.Split('/', '\\');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void NormalizeMetadata(ScriptInfo script)
    {
        if (string.IsNullOrWhiteSpace(script.Name) || script.Name.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            script.Name = !string.IsNullOrWhiteSpace(script.FileName) && !script.FileName.Equals("null", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(script.FileName)
                : Path.GetFileNameWithoutExtension(script.FilePath);
        }

        if (string.IsNullOrWhiteSpace(script.Description) || script.Description.Equals("null", StringComparison.OrdinalIgnoreCase))
            script.Description = "No description provided.";

        if (script.Tags == null || script.Tags.Length == 0 || (script.Tags.Length == 1 && script.Tags[0] == "null"))
            script.Tags = new[] { "no-tags" };
    }

    private void AppendCustomScripts(List<ScriptInfoViewModel> viewModels, HashSet<string> pinnedSet, bool isPinnedFilter)
    {
        try
        {
            string? localFolder = _settingsService.Get<string>("UserCustomScriptsFolder");
            if (string.IsNullOrWhiteSpace(localFolder))
                localFolder = _customScripts.GetSearchRoots()?.FirstOrDefault();

            if (!string.IsNullOrEmpty(localFolder) && Directory.Exists(localFolder))
            {
                foreach (string filePath in Directory.EnumerateFiles(localFolder, "*.cs", SearchOption.AllDirectories))
                {
                    string customKey = Path.GetFullPath(filePath).Replace('\\', '/').Trim();
                    bool isPinned = pinnedSet.Contains(customKey);
                    if (isPinnedFilter && !isPinned) continue;

                    viewModels.Add(CreateLocalScriptVm(filePath, "Local Custom Script", new[] { "Local" }, isPinned));
                }
            }

            StringCollection? scriptList = _settingsService.Get<StringCollection>("UserCustomScriptsList");
            if (scriptList is null || scriptList.Count == 0)
                return;

            HashSet<string> seenPaths = new(viewModels.Select(v => v.LocalFile), StringComparer.OrdinalIgnoreCase);
            foreach (string? filePath in scriptList)
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath) || seenPaths.Contains(filePath))
                    continue;

                string singleKey = filePath.Replace('\\', '/').Trim();
                bool isPinned = pinnedSet.Contains(singleKey);
                if (isPinnedFilter && !isPinned) continue;

                seenPaths.Add(filePath);
                viewModels.Add(CreateLocalScriptVm(filePath, "Local Single Script", new[] { "Local", "Single" }, isPinned));
            }
        }
        catch { }
    }

    private static ScriptInfoViewModel CreateLocalScriptVm(string filePath, string description, string[] tags, bool isPinned)
    {
        FileInfo file = new(filePath);
        ScriptInfo info = new()
        {
            Name = Path.GetFileNameWithoutExtension(file.Name),
            FileName = file.Name,
            FilePath = file.FullName,
            Description = description,
            Tags = tags,
            CreationDate = file.CreationTime,
            Size = (int)file.Length,
            Sha256 = null,
            CachedDownloaded = true,
            CachedLocalSize = (int)file.Length
        };
        return new ScriptInfoViewModel(info, file.FullName, isCustom: true, isDownloaded: true, localSize: (int)file.Length, isPinned: isPinned);
    }
}
