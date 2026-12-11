// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// The community runners. Community CNF-Larp (larpcity/larp) installs the FULL builds:
/// Windows NVIDIA builds use -windows-nvidia-FULL.zip or, since v1.2.0, -windows-FULL.zip.
/// Install of the newest release over an installed folder downloads the matching -UPDATE.zip instead.
/// Larp-AMD (iceboerg00/larp-amd) downloads its release zip, skipping update zips.
/// </summary>
public partial class MainWindow
{
    private const string CommunityApi = "https://api.github.com/repos/larpcity/larp";
    private const string CommunityPage = "https://github.com/larpcity/larp";
    private const string AmdApi = "https://api.github.com/repos/iceboerg00/larp-amd";
    private const string AmdPage = "https://github.com/iceboerg00/larp-amd";
    private const string GimzzyApi = "https://git.gtahub.st/api/v1/repos/gimzzy/GimzzyLarp";
    private const string GimzzyPage = "https://git.gtahub.st/gimzzy/GimzzyLarp";

    private static string CommunityPageFor(CnfRunner runner) => runner switch
    {
        CnfRunner.Amd => AmdPage,
        CnfRunner.Gimzzy => GimzzyPage,
        _ => CommunityPage,
    };

    private static async Task<JsonElement> GetCommunityApiAsync(CnfRunner runner, string path)
    {
        var api = runner switch { CnfRunner.Amd => AmdApi, CnfRunner.Gimzzy => GimzzyApi, _ => CommunityApi };
        using var resp = await ApiHttp.GetAsync($"{api}/{path}");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>Prefer the explicit Windows NVIDIA name. Only a manual AMD selection may use a Radeon build.</summary>
    private string SelectedCommunityPlatform => string.IsNullOrWhiteSpace(_config.CnfCommunityPlatform) ? "Windows-Nvidia" : _config.CnfCommunityPlatform;

    private static string CommunityFullUrl(JsonElement release, string platform = "Windows-Nvidia")
    {
        if (string.Equals(platform, "Linux", StringComparison.OrdinalIgnoreCase))
            return CommunityLinuxUrl(release);

        bool amd = string.Equals(platform, "Windows-AMD", StringComparison.OrdinalIgnoreCase);
        bool arc = string.Equals(platform, "Windows-Arc", StringComparison.OrdinalIgnoreCase);
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return "";
        string? windowsFull = null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = JsonText(asset, "name");
            var url = JsonText(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (amd)
            {
                if (name.EndsWith("-windows-amd-FULL.zip", StringComparison.OrdinalIgnoreCase))
                    return url;
                continue;
            }
            if (arc)
            {
                if (name.EndsWith("-windows-arc-FULL.zip", StringComparison.OrdinalIgnoreCase))
                    return url;
                continue;
            }
            if (name.EndsWith("-windows-nvidia-FULL.zip", StringComparison.OrdinalIgnoreCase))
                return url;
            if (name.EndsWith("-windows-FULL.zip", StringComparison.OrdinalIgnoreCase))
                windowsFull ??= url;
        }
        return windowsFull ?? "";
    }

    /// <summary>
    /// The download of a Larp-AMD release: its first zip that is not an update zip; "" when there is none.
    /// </summary>
    private static string AmdZipUrl(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return "";
        foreach (var asset in assets.EnumerateArray())
        {
            var name = JsonText(asset, "name");
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("update", StringComparison.OrdinalIgnoreCase)) continue;
            return JsonText(asset, "browser_download_url");
        }
        return "";
    }

    /// <summary>
    /// The UPDATE zip that belongs to a FULL zip of the same release: the same name ending in -UPDATE.zip.
    /// Null when the release has none.
    /// </summary>
    private static string? CommunityUpdateUrl(JsonElement release, string fullUrl)
    {
        const string full = "-FULL.zip";
        var fullName = CommunityFileName(fullUrl);
        if (!fullName.EndsWith(full, StringComparison.OrdinalIgnoreCase)) return null;
        var updateName = fullName[..^full.Length] + "-UPDATE.zip";
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var url = JsonText(asset, "browser_download_url");
            if (url.Length > 0 && string.Equals(JsonText(asset, "name"), updateName, StringComparison.OrdinalIgnoreCase))
                return url;
        }
        return null;
    }

    /// <summary>
    /// True when the folder holds an install that the Windows NVIDIA UPDATE zip can go over: bin\larp.exe, the files
    /// only the FULL zip carries (bin\dlss, bin\fsr and bin\D3D12), and a BUILD.txt that names a Windows NVIDIA build.
    /// Install old can put an AMD or Linux build in this folder, also under a tag without a suffix (v1.2.1 has all
    /// three), so the build is read from BUILD.txt, which every zip replaces, and not from the tag.
    /// </summary>
    private static bool CommunityCanUpdate(string folder, string platform = "Windows-Nvidia")
    {
        if (string.Equals(platform, "Windows-AMD", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? "";
                return first.Contains("AMD", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(folder, "bin", "larp.exe"));
            }
            catch { return false; }
        }
        if (string.Equals(platform, "Windows-Arc", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? "";
                return first.Contains("Arc", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(folder, "bin", "larp.exe"));
            }
            catch { return false; }
        }
        if (string.Equals(platform, "Linux", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? "";
                return first.Contains("Linux", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        if (!CommunityIsNvidiaBuild(folder)) return false;
        var bin = Path.Combine(folder, "bin");
        if (!File.Exists(Path.Combine(bin, "larp.exe"))) return false;
        foreach (var name in new[] { "dlss", "fsr", "D3D12" })
        {
            var dir = Path.Combine(bin, name);
            if (!Directory.Exists(dir) || !Directory.EnumerateFiles(dir, "*.dll").Any()) return false;
        }
        return true;
    }

    /// <summary>
    /// True when the first line of BUILD.txt names a Windows NVIDIA build, for example
    /// "LARP v1.2.3 (FULL - Windows NVIDIA (main))". False for AMD and Linux builds and when there is no BUILD.txt.
    /// </summary>
    private static bool CommunityIsNvidiaBuild(string folder)
    {
        try
        {
            var first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? "";
            return first.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                && !first.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                && !first.Contains("Linux", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The download that Install uses for a release of the given community runner.</summary>
    private static string CommunityDownloadUrl(CnfRunner runner, JsonElement release, string platform = "Windows-Nvidia") =>
        runner switch
        {
            CnfRunner.Amd => AmdZipUrl(release),
            CnfRunner.Gimzzy => GimzzyZipUrl(release),
            _ => CommunityFullUrl(release, platform),
        };

    /// <summary>The download of a Gimzzy release: its GimzzyLarp*.zip asset; "" when there is none.</summary>
    private static string GimzzyZipUrl(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return "";
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = JsonText(asset, "name");
            var url = JsonText(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (name.StartsWith("GimzzyLarp", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return url;
        }
        return "";
    }

    /// <summary>The Linux FULL zip of a Community CNF-Larp release, "" when there is none.</summary>
    private static string CommunityLinuxUrl(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return "";
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = JsonText(asset, "name");
            var url = JsonText(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (name.Contains("linux", StringComparison.OrdinalIgnoreCase) && name.EndsWith("FULL.zip", StringComparison.OrdinalIgnoreCase))
                return url;
        }
        return "";
    }

    /// <summary>
    /// Install old for Community CNF-Larp: one entry per build and zip kind of a release, as on its release page:
    /// "Windows FULL", "Windows UPDATE", "Linux FULL", "Linux UPDATE", "Windows AMD FULL" and "Windows AMD UPDATE".
    /// An UPDATE entry is only listed when the release has that zip. Builds the release does not have are left out.
    /// </summary>
    private static List<(string Label, string Url)> CommunityBuilds(JsonElement release, string platform = "Windows-Nvidia")
    {
        var builds = new List<(string Label, string Url)>();
        void Add(string label, string fullUrl)
        {
            if (fullUrl.Length == 0) return;
            builds.Add((label + " FULL", fullUrl));
            var update = CommunityUpdateUrl(release, fullUrl);
            if (!string.IsNullOrEmpty(update)) builds.Add((label + " UPDATE", update));
        }
        if (string.Equals(platform, "Windows-AMD", StringComparison.OrdinalIgnoreCase))
            Add("Windows AMD", CommunityFullUrl(release, "Windows-AMD"));
        else if (string.Equals(platform, "Windows-Arc", StringComparison.OrdinalIgnoreCase))
            Add("Windows Arc", CommunityFullUrl(release, "Windows-Arc"));
        else if (string.Equals(platform, "Linux", StringComparison.OrdinalIgnoreCase))
            Add("Linux", CommunityFullUrl(release, "Linux"));
        else
            Add("Windows", CommunityFullUrl(release, "Windows-Nvidia"));
        return builds;
    }

    /// <summary>
    /// Finds the newest stable release that has a downloadable zip and keeps its tag and download.
    /// Prereleases (release candidates, test builds) are skipped, so Install last and the update dot never offer one;
    /// Install old still lists them. Only when no stable release has a zip is the newest prerelease used.
    /// </summary>
    private async Task<bool> CommunityFetchLatestAsync()
    {
        try
        {
            var releases = await GetCommunityApiAsync(CnfActive, "releases?per_page=30");
            if (releases.ValueKind == JsonValueKind.Array)
            {
                JsonElement? chosen = null;
                var chosenUrl = "";
                foreach (var release in releases.EnumerateArray())
                {
                    var url = CommunityDownloadUrl(CnfActive, release, SelectedCommunityPlatform);
                    if (url.Length == 0) continue;
                    var pre = release.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
                    if (!pre)
                    {
                        chosen = release;
                        chosenUrl = url;
                        break;
                    }
                    if (chosen == null)
                    {
                        chosen = release;
                        chosenUrl = url;
                    }
                }
                if (chosen is { } found)
                {
                    _cnfLatestTag = JsonText(found, "tag_name");
                    _cnfLatestUrl = chosenUrl;
                    _cnfLatestUpdateUrl = CnfActive == CnfRunner.Community ? CommunityUpdateUrl(found, chosenUrl) : null;
                    _cnfUnreachable = false;
                    return true;
                }
            }
            throw new InvalidOperationException("no release has a downloadable zip.");
        }
        catch (Exception ex)
        {
            _cnfLatestTag = null;
            _cnfLatestUrl = null;
            _cnfLatestUpdateUrl = null;
            _cnfUnreachable = IsNetworkError(ex);
            _cnfNote = CnfReadError("Could not read the community releases", ex,
                CnfActive == CnfRunner.Amd ? AmdApi : CnfActive == CnfRunner.Gimzzy ? GimzzyApi : CommunityApi);
            return false;
        }
    }

    /// <summary>The name of the file behind a download link, kept as it is for the downloaded copy.</summary>
    private static string CommunityFileName(string url) =>
        Uri.UnescapeDataString(Path.GetFileName(new Uri(url).LocalPath));

    private static string CnfEntryName(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// The folder that holds bin\larp.exe inside an update zip, as a prefix such as "Larp/" (or "" when bin is at the root).
    /// The zip may keep bin in a folder and have other files beside it; only the folder that holds bin is used.
    /// </summary>
    private static string CnfZipBase(ZipArchive zip)
    {
        string? best = null;
        var bestDepth = int.MaxValue;
        var ambiguous = false;
        foreach (var entry in zip.Entries)
        {
            var name = CnfEntryName(entry);
            if (!name.EndsWith("bin/larp.exe", StringComparison.OrdinalIgnoreCase)) continue;
            var baseDir = name[..^"bin/larp.exe".Length];
            if (baseDir.Length > 0 && !baseDir.EndsWith('/')) continue;
            var depth = baseDir.Count(c => c == '/');
            if (depth < bestDepth) { best = baseDir; bestDepth = depth; ambiguous = false; }
            else if (depth == bestDepth && !string.Equals(best, baseDir, StringComparison.OrdinalIgnoreCase)) ambiguous = true;
        }
        if (best == null) throw new InvalidDataException("the update zip has no bin\\larp.exe.");
        if (ambiguous) throw new InvalidDataException("the update zip has more than one bin\\larp.exe.");
        return best;
    }

    /// <summary>
    /// Extracts an update zip into the CNF folder. A wrapper folder is removed, so Larp\bin\larp.exe lands in bin\larp.exe.
    /// The zip must contain bin\larp.exe; it is checked before anything is written and compared again after extraction.
    /// </summary>
    private static int CnfExtractUpdate(string zipPath, string folder)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var prefix = CnfZipBase(zip);
        var larp = zip.Entries.First(e => string.Equals(CnfEntryName(e), prefix + "bin/larp.exe", StringComparison.OrdinalIgnoreCase));

        Directory.CreateDirectory(folder);
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var count = 0;
        foreach (var entry in zip.Entries)
        {
            var name = CnfEntryName(entry);
            if (prefix.Length > 0)
            {
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                name = name[prefix.Length..];
            }
            if (name.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("unsafe path in the zip: " + entry.FullName);
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (CnfIsKeptFile(name) && File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            count++;
        }

        var placed = Path.Combine(folder, "bin", "larp.exe");
        using (var es = larp.Open())
        using (var ms = new MemoryStream())
        {
            es.CopyTo(ms);
            if (!ms.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(placed)))
                throw new IOException("bin\\larp.exe was not replaced.");
        }
        return count;
    }
}
