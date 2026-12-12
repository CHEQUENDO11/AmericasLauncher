using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace AmericasLauncher.Services;

/// <summary>
/// Runtime files of a runner (Data\runtimes.json, built into the exe): each file's path inside the runner's
/// folder and the SHA-256 of the exact version the runner needs. A file counts as downloaded only when it exists
/// and its SHA-256 matches; a different version with the same name does not count.
/// </summary>
public static class RuntimeCheck
{
    public sealed record RuntimeFile(string Path, string Sha256);
    public sealed record RuntimeSet(string Runner, List<RuntimeFile> Files);
    public sealed record RuntimeResult(int Ok, int Total, List<string> Missing);

    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, bool Ok)> _cache = new();

    /// <summary>The manifest from the exe; an empty list when it cannot be read.</summary>
    public static Dictionary<string, RuntimeSet> Manifest()
    {
        try
        {
            using var stream = typeof(RuntimeCheck).Assembly.GetManifestResourceStream("Data/runtimes.json");
            if (stream == null) return new();
            var list = JsonSerializer.Deserialize<List<RuntimeSet>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return (list ?? new()).ToDictionary(s => s.Runner, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or NotSupportedException) { return new(); }
    }

    /// <summary>Checks every file of the set under folder. Hashes are cached per file, by size and write time.</summary>
    public static async Task<RuntimeResult> VerifyAsync(RuntimeSet set, string folder)
    {
        var missing = new List<string>();
        int ok = 0;
        foreach (var file in set.Files)
        {
            var full = Path.Combine(folder, file.Path);
            if (await MatchesAsync(full, file.Sha256)) ok++;
            else missing.Add(file.Path);
        }
        return new RuntimeResult(ok, set.Files.Count, missing);
    }

    private static async Task<bool> MatchesAsync(string full, string expected)
    {
        var info = new FileInfo(full);
        if (!info.Exists) return false;
        var key = full + "|" + expected;
        if (_cache.TryGetValue(key, out var hit) && hit.Length == info.Length && hit.Ticks == info.LastWriteTimeUtc.Ticks)
            return hit.Ok;
        bool ok;
        try
        {
            await using var fs = File.OpenRead(full);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs));
            ok = string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        _cache[key] = (info.Length, info.LastWriteTimeUtc.Ticks, ok);
        return ok;
    }
}
