using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

internal static class CboProfileStore
{
    public static string GetProfilePath(string playerName) =>
        Path.Combine(ClientFileSources.SkuaOptionsDIR, $"CBO_Storage({playerName}).txt");

    public static Dictionary<string, string>? TryLoad(string playerName)
    {
        string filePath = GetProfilePath(playerName);
        return File.Exists(filePath) ? ParseLines(File.ReadAllLines(filePath)) : null;
    }

    public static Dictionary<string, string> Save(string playerName, string content)
    {
        string optionsDir = ClientFileSources.SkuaOptionsDIR;
        if (!Directory.Exists(optionsDir))
            Directory.CreateDirectory(optionsDir);

        string filePath = GetProfilePath(playerName);
        File.WriteAllText(filePath, content);
        return ParseLines(File.ReadAllLines(filePath));
    }

    public static Dictionary<string, string> ParseLines(IEnumerable<string> lines)
    {
        Dictionary<string, string> optionsDict = new();
        foreach (string option in lines)
        {
            string[] value = option.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (value.Length == 2)
                optionsDict[value[0]] = value[1];
        }
        return optionsDict;
    }
}
