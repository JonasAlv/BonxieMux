using Skua.Core.Models;
using System;
using System.IO;

namespace Skua.App.Avalonia.Services;

/// <summary>
/// Reads and writes Mugetsu/Ruffle runtime option files in the user's Ruffle config directory.
/// </summary>
public sealed class MugetsuConfigStore
{
    private readonly string _ruffleDir;

    public MugetsuConfigStore(string? ruffleDir = null)
    {
        _ruffleDir = string.IsNullOrWhiteSpace(ruffleDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ruffle")
            : ruffleDir;
    }

    public int ReadPerformanceIndex() => ReadFile("mugetsu-performance.txt").ToLowerInvariant() switch
    {
        "balanced" => 1,
        "fast" => 2,
        _ => 0
    };

    public string WritePerformanceMode(int index)
    {
        string val = index switch { 1 => "balanced", 2 => "fast", _ => "off" };
        WriteFile("mugetsu-performance.txt", val == "off" ? null : val + "\n");
        return val;
    }

    public int ReadGraphicsApiIndex() => ReadFile("mugetsu-graphics.txt").ToLowerInvariant() switch
    {
        "vulkan" => 1,
        "gl" => 2,
        _ => 0
    };

    public void WriteGraphicsApi(int index)
    {
        string? toWrite = index switch
        {
            1 => "vulkan\n",
            2 => "gl\n",
            _ => null
        };
        WriteFile("mugetsu-graphics.txt", toWrite);
    }

    public bool ReadFrameInterpolation() => File.Exists(Path.Combine(_ruffleDir, "mugetsu-interpolation.txt"));

    public void WriteFrameInterpolation(bool on)
        => WriteFile("mugetsu-interpolation.txt", on ? "on\n" : null);

    public int ReadFramePacingIndex() => File.Exists(Path.Combine(_ruffleDir, "mugetsu-uncapped.txt")) ? 1 : 0;

    public void WriteFramePacing(bool uncapped)
        => WriteFile("mugetsu-uncapped.txt", uncapped ? "on\n" : null);

    public int ReadFpsLimitIndex() => ReadFile("mugetsu-fps-limit.txt").ToLowerInvariant() switch
    {
        "screen" => 1,
        "60" => 2,
        "120" => 3,
        "144" => 4,
        "165" => 5,
        "240" => 6,
        "360" => 7,
        _ => 0
    };

    public string WriteFpsLimit(int index)
    {
        string val = index switch
        {
            1 => "screen",
            2 => "60",
            3 => "120",
            4 => "144",
            5 => "165",
            6 => "240",
            7 => "360",
            _ => "off"
        };
        WriteFile("mugetsu-fps-limit.txt", val == "off" ? null : val);
        return val;
    }

    public int ReadMemoryLimitIndex() => ReadFile("mugetsu-memory-limit.txt") switch
    {
        "1024" => 1,
        "2048" => 2,
        "3072" => 3,
        "4096" => 4,
        _ => 0
    };

    public string WriteMemoryLimit(int index)
    {
        string mb = index switch
        {
            1 => "1024",
            2 => "2048",
            3 => "3072",
            4 => "4096",
            _ => "0"
        };
        WriteFile("mugetsu-memory-limit.txt", mb == "0" ? null : mb);
        return mb;
    }

    public bool ReadShowFps() => File.Exists(Path.Combine(_ruffleDir, "mugetsu-show-fps.txt"));

    public void WriteShowFps(bool on)
        => WriteFile("mugetsu-show-fps.txt", on ? "on\n" : null);

    private string ReadFile(string fileName)
    {
        string path = Path.Combine(_ruffleDir, fileName);
        if (!File.Exists(path))
            return string.Empty;
        try { return File.ReadAllText(path).Trim(); } catch { return string.Empty; }
    }

    private void WriteFile(string fileName, string? content)
    {
        try
        {
            string path = Path.Combine(_ruffleDir, fileName);
            if (string.IsNullOrEmpty(content))
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            Directory.CreateDirectory(_ruffleDir);
            ClientFileSources.RestrictDirectoryPermissions(_ruffleDir);
            File.WriteAllText(path, content);
            ClientFileSources.RestrictFilePermissions(path);
        }
        catch { }
    }
}
