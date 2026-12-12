// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public static class Paths
{
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher");

    public static string ConfigFile => Path.Combine(Root, "config.json");
}

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>config.json as it was before the last save: read when config.json itself cannot be.</summary>
    private static string BackupFile => Paths.ConfigFile + ".bak";

    /// <summary>
    /// Reads config.json. A file that cannot be read (cut off by a crash or a full disk, or edited by hand) is kept as
    /// config.json.corrupt and the copy from before the last save is used; only without one do the defaults apply.
    /// </summary>
    public AppConfig Load()
    {
        if (TryRead(Paths.ConfigFile) is { } config) return config;
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                File.Copy(Paths.ConfigFile, Paths.ConfigFile + ".corrupt", overwrite: true);
                File.Delete(Paths.ConfigFile);   // else the next save would keep the unreadable file as the .bak
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the copy is only a help */ }
        return TryRead(BackupFile) ?? new AppConfig();
    }

    private static AppConfig? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Raised when config.json cannot be written. The settings stay in memory for this session.</summary>
    public event Action<Exception>? SaveFailed;

    /// <summary>
    /// Writes config.json through a temporary file, so a crash while saving never leaves half a file, and keeps the
    /// file it replaces as config.json.bak.
    /// </summary>
    public void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(Paths.Root);
            var temp = Paths.ConfigFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));
            if (File.Exists(Paths.ConfigFile)) File.Replace(temp, Paths.ConfigFile, BackupFile, ignoreMetadataErrors: true);
            else File.Move(temp, Paths.ConfigFile);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            SaveFailed?.Invoke(ex);
        }
    }

    /// <summary>
    /// The runner list. It is read from Data\runners.json next to the exe; if that file is missing, unreadable or
    /// broken, the copy built into the exe is used and written back, so the launcher still starts (and repairs itself).
    /// </summary>
    public static List<RunnerProfile> LoadProfiles()
    {
        var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
        var path = Path.Combine(dataDir, "runners.json");
        // The copy built into this exe is the one that matches it: a Data\runners.json left from an older build
        // (its notes, names and links) is replaced by it, so the list always shows this version's text.
        var embedded = ReadEmbeddedRunners();
        try
        {
            var onDisk = File.ReadAllText(path);
            if (onDisk == embedded)
            {
                var list = JsonSerializer.Deserialize<List<RunnerProfile>>(onDisk);
                if (list is { Count: > 0 }) return list;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }

        try
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(path, embedded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            return JsonSerializer.Deserialize<List<RunnerProfile>>(embedded) ?? new();
        }
        catch (JsonException) { return new(); }
    }

    private static string ReadEmbeddedRunners()
    {
        using var stream = typeof(ConfigService).Assembly.GetManifestResourceStream("Data/runners.json");
        if (stream == null) return "[]";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
