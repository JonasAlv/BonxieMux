using Avalonia.Media.Imaging;
using Newtonsoft.Json;
using Skua.Core.Models;
using Skua.Plugin.Cosmetics.Models;

namespace Skua.Plugin.Cosmetics.Services;

/// <summary>
/// Atomic JSON persistence for the cosmetics catalog, favorites, and saved sets.
/// </summary>
internal sealed class CosmeticsStorage
{
    public string StorageDir { get; }
    public string CatalogFile { get; }
    public string FavoritesFile { get; }
    public string SetsFile { get; }

    public CosmeticsStorage(string? storageDir = null)
    {
        StorageDir = storageDir ?? Path.Combine(ClientFileSources.SkuaPluginsDIR, "cosmetics");
        Directory.CreateDirectory(StorageDir);
        CatalogFile = Path.Combine(StorageDir, "CosmeticsCatalog.json");
        FavoritesFile = Path.Combine(StorageDir, "FavoritedItems.json");
        SetsFile = Path.Combine(StorageDir, "SavedSets.json");

        if (storageDir == null)
            MigrateLegacyOptionsDir();
    }

    private void MigrateLegacyOptionsDir()
    {
        string legacyDir = Path.Combine(ClientFileSources.SkuaOptionsDIR, "Cosmetics");
        if (!Directory.Exists(legacyDir))
            return;

        try
        {
            foreach (string fileName in new[] { "CosmeticsCatalog.json", "FavoritedItems.json", "SavedSets.json" })
            {
                string src = Path.Combine(legacyDir, fileName);
                string dst = Path.Combine(StorageDir, fileName);
                if (File.Exists(src) && !File.Exists(dst))
                    File.Copy(src, dst);
            }

            string legacyAccounts = Path.Combine(legacyDir, "Accounts");
            string newAccounts = Path.Combine(StorageDir, "Accounts");
            if (Directory.Exists(legacyAccounts) && !Directory.Exists(newAccounts))
                CopyDirectoryRecursive(legacyAccounts, newAccounts);
        }
        catch { }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(targetDir, Path.GetFileName(file));
            if (!File.Exists(destFile))
                File.Copy(file, destFile);
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
            CopyDirectoryRecursive(subDir, Path.Combine(targetDir, Path.GetFileName(subDir)));
    }

    public List<CosmeticItem>? LoadFavorites()
    {
        if (!File.Exists(FavoritesFile))
            return null;

        return JsonConvert.DeserializeObject<List<CosmeticItem>>(File.ReadAllText(FavoritesFile));
    }

    public static string GetAccountKey(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return "default";

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(username.Trim().ToLowerInvariant()
            .Select(ch => invalid.Contains(ch) || ch == Path.DirectorySeparatorChar || ch == Path.AltDirectorySeparatorChar ? '_' : ch)
            .ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "default" : cleaned;
    }

    public string GetAccountDir(string? accountKey) =>
        Path.Combine(StorageDir, "Accounts", GetAccountKey(accountKey));

    public string GetAccountSetsFile(string? accountKey) =>
        Path.Combine(GetAccountDir(accountKey), "SavedSets.json");

    public string GetAccountPreviewsDir(string? accountKey) =>
        Path.Combine(GetAccountDir(accountKey), "Previews");

    public List<CosmeticSet>? LoadSets(string? accountKey = null)
    {
        string accountSetsFile = GetAccountSetsFile(accountKey);
        if (!File.Exists(accountSetsFile))
        {
            if (File.Exists(SetsFile))
            {
                List<CosmeticSet>? legacy = JsonConvert.DeserializeObject<List<CosmeticSet>>(File.ReadAllText(SetsFile));
                if (legacy != null && legacy.Count > 0)
                {
                    EnsureSetIds(legacy);
                    SaveSets(legacy, accountKey);
                }
                return legacy;
            }
            return null;
        }

        List<CosmeticSet>? sets = JsonConvert.DeserializeObject<List<CosmeticSet>>(File.ReadAllText(accountSetsFile));
        if (sets != null && EnsureSetIds(sets))
            SaveSets(sets, accountKey);
        return sets;
    }

    private static bool EnsureSetIds(List<CosmeticSet> sets)
    {
        bool changed = false;
        foreach (CosmeticSet set in sets)
        {
            if (string.IsNullOrWhiteSpace(set.Id))
            {
                set.Id = Guid.NewGuid().ToString("N");
                changed = true;
            }
        }
        return changed;
    }

    public void SaveFavorites(IReadOnlyCollection<CosmeticItem> favorites) =>
        WriteAtomically(FavoritesFile, tempPath =>
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(favorites, Formatting.Indented)));

    public void SaveSets(IReadOnlyCollection<CosmeticSet> sets, string? accountKey = null) =>
        WriteAtomically(GetAccountSetsFile(accountKey), tempPath =>
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(sets, Formatting.Indented)));

    public Bitmap? LoadSetStaticPreview(string? accountKey, string setId)
    {
        if (string.IsNullOrWhiteSpace(setId))
            return null;

        string path = Path.Combine(GetAccountPreviewsDir(accountKey), $"{setId}.png");
        return TryLoadBitmap(path);
    }

    public void SaveSetStaticPreview(string? accountKey, string setId, Bitmap bitmap)
    {
        if (string.IsNullOrWhiteSpace(setId))
            return;

        string path = Path.Combine(GetAccountPreviewsDir(accountKey), $"{setId}.png");
        WriteAtomically(path, tempPath => bitmap.Save(tempPath));
    }

    public IReadOnlyList<Bitmap>? LoadSetAnimationFrames(string? accountKey, string setId)
    {
        if (string.IsNullOrWhiteSpace(setId))
            return null;

        string dir = GetAccountPreviewsDir(accountKey);
        if (!Directory.Exists(dir))
            return null;

        string[] files = Directory.GetFiles(dir, $"{setId}_anim_*.png");
        if (files.Length == 0)
            return null;

        Array.Sort(files, StringComparer.Ordinal);
        List<Bitmap> frames = new(files.Length);
        foreach (string file in files)
        {
            Bitmap? bmp = TryLoadBitmap(file);
            if (bmp != null)
                frames.Add(bmp);
        }

        return frames.Count > 0 ? frames : null;
    }

    public void SaveSetAnimationFrames(string? accountKey, string setId, IReadOnlyList<Bitmap> frames)
    {
        if (string.IsNullOrWhiteSpace(setId) || frames.Count == 0)
            return;

        string dir = GetAccountPreviewsDir(accountKey);
        Directory.CreateDirectory(dir);
        for (int i = 0; i < frames.Count; i++)
        {
            string path = Path.Combine(dir, $"{setId}_anim_{i:D2}.png");
            Bitmap frame = frames[i];
            WriteAtomically(path, tempPath => frame.Save(tempPath));
        }
    }

    public void DeleteSetPreviews(string? accountKey, string setId)
    {
        if (string.IsNullOrWhiteSpace(setId))
            return;

        string dir = GetAccountPreviewsDir(accountKey);
        if (!Directory.Exists(dir))
            return;

        string staticPath = Path.Combine(dir, $"{setId}.png");
        try { if (File.Exists(staticPath)) File.Delete(staticPath); } catch { }

        try
        {
            foreach (string file in Directory.GetFiles(dir, $"{setId}_anim_*.png"))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    private static Bitmap? TryLoadBitmap(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using FileStream fs = File.OpenRead(path);
            return new Bitmap(fs);
        }
        catch
        {
            return null;
        }
    }

    public void SaveCatalog(IReadOnlyCollection<CosmeticItem> items) =>
        WriteAtomically(CatalogFile, tempPath =>
        {
            var serializer = JsonSerializer.CreateDefault();
            using FileStream fileStream = File.Create(tempPath);
            using StreamWriter writer = new(fileStream);
            using JsonTextWriter jsonWriter = new(writer);
            serializer.Serialize(jsonWriter, items);
        });

    private static void WriteAtomically(string targetPath, Action<string> writeTemp)
    {
        string directory = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            writeTemp(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }
}
