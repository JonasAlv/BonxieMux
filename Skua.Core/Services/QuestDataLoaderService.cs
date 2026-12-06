using Newtonsoft.Json;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Quests;
using System.Collections.Concurrent;
using System.Dynamic;

namespace Skua.Core.Services;

public class QuestDataLoaderService : IQuestDataLoaderService
{
    public QuestDataLoaderService(IScriptQuest quests, IScriptPlayer player, IFlashUtil flash, IScriptWait wait)
    {
        _quests = quests;
        _flash = flash;
        _player = player;
        _wait = wait;
    }

    private readonly IScriptQuest _quests;
    private readonly IFlashUtil _flash;
    private readonly IScriptPlayer _player;
    private readonly IScriptWait _wait;
    private readonly ConcurrentDictionary<string, List<QuestData>?> _cachedQuests = new();

    public void ClearCache()
    {
        _cachedQuests.Clear();
    }

    public async Task<List<QuestData>> GetFromFileAsync(string fileName)
    {
        fileName = Path.Combine(ClientFileSources.SkuaDIR, fileName);
        if (!File.Exists(fileName))
            return new();

        string key = $"CachedQuests_{fileName}";
        if (_cachedQuests.TryGetValue(key, out List<QuestData>? quests))
            return quests ?? new();

        string text = await File.ReadAllTextAsync(fileName);
        quests = JsonConvert.DeserializeObject<List<QuestData>>(text);
        _cachedQuests[key] = quests;
        return quests ?? new();
    }

    private async Task<List<QuestData>> LoadQuestRangeAsync(int startId, int endId, IProgress<string>? progress, CancellationToken token)
    {
        List<QuestData> quests = new();
        for (int i = startId; i <= endId; i += 29)
        {
            if (token.IsCancellationRequested)
                break;

            _flash.SetGameObject("world.questTree", new ExpandoObject());
            int questCount = Math.Min(29, endId - i + 1);
            int rangeEnd = i + questCount - 1;
            progress?.Report($"Loading Quests {i}-{rangeEnd}...");

            _quests.Load(Enumerable.Range(i, questCount).ToArray());

            if (!_wait.ForQuestLoad(i, rangeEnd, 100))
            {
                progress?.Report("No more quests found.");
                break;
            }

            List<Quest> loadedQuests = _quests.Tree.Where(q => q.ID >= i && q.ID <= rangeEnd).ToList();
            if (loadedQuests.Count == 0)
            {
                progress?.Report("No more quests found.");
                break;
            }

            quests.AddRange(loadedQuests.Select(q => ConvertToQuestData(q)));
            if (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1500, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        return quests;
    }

    public async Task<List<QuestData>> UpdateAsync(string fileName, bool all, IProgress<string>? progress, CancellationToken token)
    {
        return await Task.Run(async () =>
        {
            if (!_player.LoggedIn)
                return _quests.Cached = await GetFromFileAsync(fileName);

            string fullPath = Path.Combine(ClientFileSources.SkuaDIR, fileName);
            string cacheKey = $"CachedQuests_{fullPath}";
            _cachedQuests.TryRemove(cacheKey, out _);

            List<QuestData> existingQuestData = await GetFromFileAsync(fileName);
            _quests.Cached = all ? new List<QuestData>() : existingQuestData;

            int start = 1;
            if (!all && (_quests.Cached.Count > 0))
                start = _quests.Cached.Last().ID + 1;

            List<QuestData> quests = await LoadQuestRangeAsync(start, 12999, progress, token);

            if (!all)
            {
                quests.AddRange(_quests.Cached);
            }
            else if (token.IsCancellationRequested)
            {
                if (quests.Count == 0)
                {
                    if (existingQuestData.Count > 0)
                    {
                        progress?.Report("Update cancelled - keeping existing quest data");
                        return _quests.Cached = existingQuestData;
                    }
                }
                else
                {
                    int maxNewId = quests.Max(q => q.ID);
                    quests.AddRange(existingQuestData.Where(q => q.ID > maxNewId));
                    progress?.Report($"Update cancelled - saved {quests.Count} quests (partial data + existing)");
                }
            }

            HashSet<int> existingQuestIds = quests.Select(q => q.ID).ToHashSet();
            quests.AddRange(_quests.Cached.Where(q => !existingQuestIds.Contains(q.ID)));

            CancellationToken writeToken = token.IsCancellationRequested ? CancellationToken.None : token;
            await WriteJsonAtomicAsync(
                fullPath,
                JsonConvert.SerializeObject(quests.DistinctBy(q => q.ID).OrderBy(q => q.ID), Formatting.Indented),
                writeToken);
            progress?.Report($"Getting quests from file {fileName}");

            _cachedQuests.TryRemove(cacheKey, out _);
            return _quests.Cached = await GetFromFileAsync(fileName);
        });
    }

    public async Task<List<QuestData>> UpdateRangeAsync(string fileName, int startId, int endId, IProgress<string>? progress, CancellationToken token)
    {
        return await Task.Run(async () =>
        {
            if (!_player.LoggedIn)
                return _quests.Cached = await GetFromFileAsync(fileName);

            _quests.Cached = await GetFromFileAsync(fileName);
            List<QuestData> quests = await LoadQuestRangeAsync(startId, endId, progress, token);

            HashSet<int> existingQuestIds = quests.Select(q => q.ID).ToHashSet();
            quests.AddRange(_quests.Cached.Where(q => !existingQuestIds.Contains(q.ID)));

            string fullPath = Path.Combine(ClientFileSources.SkuaDIR, fileName);
            CancellationToken writeToken = token.IsCancellationRequested ? CancellationToken.None : token;
            await WriteJsonAtomicAsync(
                fullPath,
                JsonConvert.SerializeObject(quests.DistinctBy(q => q.ID).OrderBy(q => q.ID), Formatting.Indented),
                writeToken);
            progress?.Report($"Getting quests from file {fileName}");

            _cachedQuests.TryRemove($"CachedQuests_{fullPath}", out _);

            return _quests.Cached = await GetFromFileAsync(fileName);
        });
    }

    private static async Task WriteJsonAtomicAsync(string destinationPath, string content, CancellationToken token)
    {
        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{destinationPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, token).ConfigureAwait(false);
            File.Move(tempPath, destinationPath, overwrite: true);
            tempPath = string.Empty;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private QuestData ConvertToQuestData(Quest q)
    {
        return new()
        {
            ID = q.ID,
            Name = q.Name,
            AcceptRequirements = q.AcceptRequirements,
            Field = q.Field,
            Gold = q.Gold,
            Index = q.Index,
            Level = q.Level,
            Once = q.Once,
            RequiredClassID = q.RequiredClassID,
            RequiredClassPoints = q.RequiredClassPoints,
            RequiredFactionId = q.RequiredFactionId,
            RequiredFactionRep = q.RequiredFactionRep,
            Requirements = q.Requirements,
            Rewards = q.Rewards,
            SimpleRewards = q.SimpleRewards,
            Slot = q.Slot,
            Upgrade = q.Upgrade,
            Value = q.Value,
            XP = q.XP
        };
    }
}
