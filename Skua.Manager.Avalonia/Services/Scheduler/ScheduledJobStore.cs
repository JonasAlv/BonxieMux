using Skua.Core.Models;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scheduler;

/// <summary>
/// Persistence module for scheduled tasks (<c>scheduler_tasks.json</c>) and temporary
/// pipeline playlists stored under <see cref="ClientFileSources.ManagerDIR"/>.
/// </summary>
public sealed class ScheduledJobStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };
    private readonly string _tasksPath;
    private readonly string _tempPlaylistsDir;

    public ScheduledJobStore(string? skuaDir = null, string? managerDir = null)
    {
        string resolvedSkuaDir = string.IsNullOrEmpty(skuaDir) ? ClientFileSources.SkuaDIR : skuaDir;
        string resolvedManagerDir = string.IsNullOrEmpty(managerDir) ? ClientFileSources.ManagerDIR : managerDir;
        _tasksPath = Path.Combine(resolvedSkuaDir, "scheduler_tasks.json");
        _tempPlaylistsDir = Path.Combine(resolvedManagerDir, "TempPlaylists");
    }

    public List<ScheduledJob> LoadJobs()
    {
        try
        {
            if (!File.Exists(_tasksPath))
                return new List<ScheduledJob>();

            string json = File.ReadAllText(_tasksPath);
            return JsonSerializer.Deserialize<List<ScheduledJob>>(json) ?? new List<ScheduledJob>();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ScheduledJobStore] Failed to load jobs: {ex.Message}");
            return new List<ScheduledJob>();
        }
    }

    public void SaveJobs(IEnumerable<ScheduledJob> jobs)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_tasksPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(jobs.ToList(), s_jsonOptions);
            File.WriteAllText(_tasksPath, json);
            ClientFileSources.RestrictFilePermissions(_tasksPath);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ScheduledJobStore] Failed to save jobs: {ex.Message}");
        }
    }

    public static ScheduledJob DuplicateJob(ScheduledJob job)
    {
        string json = JsonSerializer.Serialize(job);
        ScheduledJob copy = JsonSerializer.Deserialize<ScheduledJob>(json) ?? new ScheduledJob();
        copy.Id = Guid.NewGuid();
        copy.Name = $"{job.Name} (Copy)";
        copy.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(copy.Trigger, DateTime.Now);
        copy.History = new List<ScheduleExecutionRecord>();
        copy.LastRunTime = null;
        copy.LastDuration = null;
        copy.LastResult = null;
        return copy;
    }

    public async Task<List<ScheduleScriptStep>> ResolvePipelineStepsAsync(SchedulePipelineConfig pipeline, CancellationToken token)
    {
        if (pipeline.PipelineMode == SchedulePipelineMode.CustomSteps)
            return pipeline.Steps.ToList();

        if (pipeline.PipelineMode == SchedulePipelineMode.PlaylistFile && !string.IsNullOrWhiteSpace(pipeline.PlaylistPath))
        {
            if (!File.Exists(pipeline.PlaylistPath))
                throw new FileNotFoundException($"Playlist file not found: {pipeline.PlaylistPath}");

            string json = await File.ReadAllTextAsync(pipeline.PlaylistPath, token);
            List<Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry>? items =
                JsonSerializer.Deserialize<List<Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry>>(json);
            if (items is null || items.Count == 0)
                return new List<ScheduleScriptStep>();

            return items.Select(item => new ScheduleScriptStep
            {
                Id = item.Id,
                Name = !string.IsNullOrWhiteSpace(item.Name) ? item.Name : Path.GetFileNameWithoutExtension(item.Path),
                ScriptPath = item.Path,
                Storage = GetStepStorageName(item.Path, item.Id),
                OptionsProfile = item.OptionsProfile
            }).ToList();
        }

        return new List<ScheduleScriptStep>();
    }

    public static string GetStepStorageName(string scriptPath, Guid id)
        => $"Queue_{Path.GetFileNameWithoutExtension(scriptPath)}_{id}";

    public async Task<(string Path, bool IsTemp)> PreparePlaylistFileAsync(ScheduledJob job, CancellationToken token)
    {
        SchedulePipelineConfig pipeline = job.Pipeline;
        if (pipeline.PipelineMode == SchedulePipelineMode.PlaylistFile && !string.IsNullOrWhiteSpace(pipeline.PlaylistPath))
        {
            if (!File.Exists(pipeline.PlaylistPath))
                throw new FileNotFoundException($"Playlist file not found: {pipeline.PlaylistPath}");
            return (pipeline.PlaylistPath, false);
        }

        if (pipeline.Steps.Count == 0)
            throw new InvalidOperationException("No scripts configured in pipeline.");

        Directory.CreateDirectory(_tempPlaylistsDir);
        ClientFileSources.RestrictDirectoryPermissions(_tempPlaylistsDir);
        string tempFile = Path.Combine(_tempPlaylistsDir, $"playlist_{job.Id:N}_{DateTime.Now.Ticks}.json");

        List<Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry> playlistItems = pipeline.Steps.Select(s => new Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry
        {
            Id = s.Id,
            Name = !string.IsNullOrWhiteSpace(s.Name) ? s.Name : Path.GetFileNameWithoutExtension(s.ScriptPath),
            Path = s.ScriptPath
        }).ToList();

        string json = JsonSerializer.Serialize(playlistItems, s_jsonOptions);
        await File.WriteAllTextAsync(tempFile, json, token);
        ClientFileSources.RestrictFilePermissions(tempFile);
        return (tempFile, true);
    }
}
