using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Skua.Backend.Ipc;

public enum HostOptionKind
{
    LagKiller = 0,
    HidePlayers = 2,
    DisableFX = 3,
    InfiniteRange = 4,
    Magnetise = 5,
    SkipCutscenes = 6,
    UseFunctionBasedSkills = 7,
    StreamerMode = 8,
    AggroMonsters = 9,
    ShowCharNameInDetachedTitle = 10,
    ToggleScriptRun = 11,
    AutoAntiLag = 12,
    AutoHeadless = 13
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(JumpMapMessage), "jump_map")]
[JsonDerivedType(typeof(JumpPlayerMessage), "jump_player")]
[JsonDerivedType(typeof(ChangeServerMessage), "change_server")]
[JsonDerivedType(typeof(LoadScriptBusMessage), "load_script")]
[JsonDerivedType(typeof(ArmyPlaylistMessage), "army_playlist")]
[JsonDerivedType(typeof(AcceptQuestMessage), "accept_quest")]
[JsonDerivedType(typeof(SetHostOptionMessage), "set_option")]
[JsonDerivedType(typeof(ExportScriptLogsMessage), "export_script_logs")]
public abstract record HostToChildMessage;

public sealed record JumpMapMessage(string Map, string Cell, string Pad) : HostToChildMessage;
public sealed record JumpPlayerMessage(string PlayerName) : HostToChildMessage;
public sealed record ChangeServerMessage(string ServerName) : HostToChildMessage;
public sealed record LoadScriptBusMessage(string ScriptPath) : HostToChildMessage;
public sealed record ArmyPlaylistMessage(string PlaylistJson) : HostToChildMessage;
public sealed record AcceptQuestMessage(int QuestId, int RewardId) : HostToChildMessage;
public sealed record SetHostOptionMessage(HostOptionKind Option, bool Value) : HostToChildMessage;
public sealed record ExportScriptLogsMessage(int Token, int Position) : HostToChildMessage;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(HeadlessStateMessage), "headless_state")]
[JsonDerivedType(typeof(ScriptStateMessage), "script_state")]
[JsonDerivedType(typeof(AutoStateMessage), "auto_state")]
[JsonDerivedType(typeof(JumpStateMessage), "jump_state")]
[JsonDerivedType(typeof(MugetsuSettingMessage), "mugetsu_setting")]
[JsonDerivedType(typeof(GlobalOptionMessage), "global_opt")]
[JsonDerivedType(typeof(DockRequestMessage), "dock")]
[JsonDerivedType(typeof(FullscreenToggleMessage), "fullscreen")]
[JsonDerivedType(typeof(GameOnlyToggleMessage), "game_only")]
[JsonDerivedType(typeof(QuickLaunchRequestMessage), "quick_launch")]
[JsonDerivedType(typeof(ArtworkSyncMessage), "artwork")]
[JsonDerivedType(typeof(ThemeSyncMessage), "theme")]
[JsonDerivedType(typeof(QueueScriptBusMessage), "queue_script")]
public abstract record ChildToHostMessage;

public sealed record HeadlessStateMessage(int ChildPid, bool Auto, long Seq) : ChildToHostMessage;
public sealed record ScriptStateMessage(int ChildPid, bool IsRunning, bool IsPaused, string ScriptName) : ChildToHostMessage;
public sealed record AutoStateMessage(int ChildPid, string PayloadJson) : ChildToHostMessage;
public sealed record JumpStateMessage(int ChildPid, string PayloadJson) : ChildToHostMessage;
public sealed record MugetsuSettingMessage(string Name, string Value) : ChildToHostMessage;
public sealed record GlobalOptionMessage(string Name, string Value) : ChildToHostMessage;
public sealed record DockRequestMessage(int ChildPid) : ChildToHostMessage;
public sealed record FullscreenToggleMessage() : ChildToHostMessage;
public sealed record GameOnlyToggleMessage() : ChildToHostMessage;
public sealed record QuickLaunchRequestMessage() : ChildToHostMessage;
public sealed record ArtworkSyncMessage(string? ArtworkPath) : ChildToHostMessage;
public sealed record QueueScriptBusMessage(string ScriptPath) : ChildToHostMessage;
public sealed record ThemeSyncMessage(
    bool IsDark,
    string PrimaryHex,
    string ForegroundHex,
    string? ActiveThemeName,
    bool? IsComfortableDensity) : ChildToHostMessage;

/// <summary>
/// Typed bidirectional control bus between the TabbedHostWindow and child client processes.
/// Owns wire framing, polymorphic JSON serialization, and queued child-to-host pipe delivery.
/// </summary>
public static class HostChildBus
{
    public const string WirePrefix = "BUS|";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly ConcurrentDictionary<string, Channel<string>> s_hostQueues = new(StringComparer.Ordinal);

    public static string Encode(HostToChildMessage message) =>
        WirePrefix + JsonSerializer.Serialize<HostToChildMessage>(message, s_jsonOptions);

    public static string Encode(ChildToHostMessage message) =>
        WirePrefix + JsonSerializer.Serialize<ChildToHostMessage>(message, s_jsonOptions);

    public static bool TryDecodeHostToChild(string line, out HostToChildMessage? message)
    {
        message = null;
        if (string.IsNullOrEmpty(line) || !line.StartsWith(WirePrefix, StringComparison.Ordinal))
            return false;

        try
        {
            message = JsonSerializer.Deserialize<HostToChildMessage>(line.AsSpan(WirePrefix.Length), s_jsonOptions);
            return message is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryDecodeChildToHost(string line, out ChildToHostMessage? message)
    {
        message = null;
        if (string.IsNullOrEmpty(line) || !line.StartsWith(WirePrefix, StringComparison.Ordinal))
            return false;

        try
        {
            message = JsonSerializer.Deserialize<ChildToHostMessage>(line.AsSpan(WirePrefix.Length), s_jsonOptions);
            return message is not null;
        }
        catch
        {
            return false;
        }
    }

    public static void SendToHost(string hostPipeName, ChildToHostMessage message)
    {
        if (string.IsNullOrWhiteSpace(hostPipeName))
            return;

        string encoded = Encode(message);
        Channel<string> channel = s_hostQueues.GetOrAdd(hostPipeName, pipe =>
        {
            Channel<string> ch = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            Task.Run(() => DrainHostQueueAsync(pipe, ch.Reader));
            return ch;
        });

        channel.Writer.TryWrite(encoded);
    }

    private static async Task DrainHostQueueAsync(string hostPipeName, ChannelReader<string> reader)
    {
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out string? encoded))
                {
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            using NamedPipeClientStream pipe = new(".", hostPipeName, PipeDirection.Out);
                            await pipe.ConnectAsync(500).ConfigureAwait(false);
                            using StreamWriter writer = new(pipe) { AutoFlush = true };
                            await writer.WriteLineAsync(encoded).ConfigureAwait(false);
                            break;
                        }
                        catch
                        {
                            if (attempt < 4)
                                await Task.Delay(100).ConfigureAwait(false);
                        }
                    }
                }
            }
        }
        catch
        {
        }
    }
}
