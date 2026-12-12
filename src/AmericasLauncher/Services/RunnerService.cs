// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public enum UpdateStatus { NotInstalled, UpToDate, UpdateAvailable, Unknown }

/// <summary>Installs requirements, downloads the runner's source with git and builds it.</summary>
public sealed class RunnerService
{
    private readonly DependencyService _dependencies = new();

    public static string CustomRunnersRoot { get; set; } = "";
    public static string CustomCacheRoot { get; set; } = "";

    /// <summary>Vodka's folder: the chosen one, or %LOCALAPPDATA%\larp. Its cache is root\cache, its data root\data.</summary>
    public static string VodkaRoot { get; set; } = "";
    public static string VodkaRootDirectory => string.IsNullOrWhiteSpace(VodkaRoot)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "larp")
        : VodkaRoot;

    /// <summary>Vodka's mods folder: root\mods. Vodka is started with LARP_MODS_DIR set to it (LaunchService).</summary>
    public static string VodkaModsDirectory => Path.Combine(VodkaRootDirectory, "mods");

    public static string EffectiveRunnersRoot =>
        !string.IsNullOrWhiteSpace(CustomRunnersRoot) ? CustomRunnersRoot : Paths.Root;

    public static string SourceDir(RunnerProfile p) => Path.Combine(EffectiveRunnersRoot, "sources", p.Id);
    /// <summary>
    /// The runner's exe. A build that produced a different file name (larp.exe, a custom name) is remembered in a
    /// small marker file in the source folder, so the name is found again on the next start.
    /// </summary>
    public static string ExePath(RunnerProfile p)
    {
        var rel = p.Exe;
        try
        {
            var marker = ExeMarkerPath(p);
            if (File.Exists(marker))
            {
                var text = File.ReadAllText(marker).Trim();
                if (text.Length > 0) rel = text;
            }
        }
        catch { /* unreadable marker: use the exe from the runner profile */ }
        return Path.Combine(SourceDir(p), rel);
    }

    private static string ExeMarkerPath(RunnerProfile p) => Path.Combine(SourceDir(p), ".al-exe.txt");

    /// <summary>
    /// The newest .exe that a build wrote into the folder of the profile's exe (for example target\release).
    /// Returns its path relative to the source folder, or null when the build wrote none.
    /// </summary>
    private static string? DetectBuiltExe(RunnerProfile p, DateTime since, Action<string> log)
    {
        var rel = Path.GetDirectoryName(p.Exe) ?? "";
        var dir = Path.Combine(SourceDir(p), rel);
        if (!Directory.Exists(dir)) return null;
        var candidates = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
            .Where(f => File.GetLastWriteTimeUtc(f) >= since.AddSeconds(-2))
            .OrderByDescending(f => new FileInfo(f).Length)
            .ToList();
        if (candidates.Count == 0) return null;
        if (candidates.Count > 1)
            log("[..] The build wrote more than one exe: " + string.Join(", ", candidates.Select(Path.GetFileName)) +
                ". Using the largest one.");
        return Path.Combine(rel, Path.GetFileName(candidates[0]));
    }
    public static string PipelineCacheDir =>
        !string.IsNullOrWhiteSpace(CustomCacheRoot)
            ? CustomCacheRoot
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "victory",
                "cache");

    public static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { /* ignore locked/inaccessible files */ }
            }
        }
        catch { /* ignore */ }
        return total;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var idx = 0;
        while (size >= 1024 && idx < units.Length - 1)
        {
            size /= 1024;
            idx++;
        }
        return $"{size:0.##} {units[idx]}";
    }

    public static void DeleteDirectorySafe(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(path, recursive: true);
    }

    public bool IsInstalled(RunnerProfile p) => File.Exists(ExePath(p));

    /// <summary>
    /// Stops every running process that was started from this runner's own built exe
    /// (e.g. a leftover victory.exe in the background). Processes with the same name that live
    /// somewhere else, such as another runner's victory.exe, are not touched.
    /// Returns how many processes were stopped.
    /// </summary>
    public static int KillRunnerProcesses(RunnerProfile p)
    {
        var killed = 0;
        foreach (var proc in FindRunnerProcesses(p))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
                killed++;
            }
            catch { /* the process already exited */ }
            finally { proc.Dispose(); }
        }

        return killed;
    }

    /// <summary>
    /// Total CPU time used so far by the running processes of this runner's own exe,
    /// and how many such processes there are. Used to show how busy the runner is.
    /// </summary>
    public static (TimeSpan Cpu, int Count) GetRunnerCpuTime(RunnerProfile p)
    {
        var total = TimeSpan.Zero;
        var count = 0;
        foreach (var proc in FindRunnerProcesses(p))
        {
            try
            {
                total += proc.TotalProcessorTime;
                count++;
            }
            catch { /* the process exited while we were reading it */ }
            finally { proc.Dispose(); }
        }

        return (total, count);
    }

    /// <summary>Running processes that were started from this runner's own built exe. The caller disposes them.</summary>
    private static List<Process> FindRunnerProcesses(RunnerProfile p)
    {
        var exePath = Path.GetFullPath(ExePath(p));
        var found = new List<Process>();

        foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
        {
            try
            {
                var path = proc.MainModule?.FileName;
                if (path != null && string.Equals(Path.GetFullPath(path), exePath, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(proc);
                    continue;
                }
            }
            catch { /* access denied, or the process already exited */ }

            proc.Dispose();
        }

        return found;
    }

    /// <summary>Short git revision of the installed source, or "" if unknown.</summary>
    public async Task<string> GetInstalledVersionAsync(RunnerProfile p, CancellationToken ct = default)
    {
        var dir = SourceDir(p);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return "";
        try { return await GetHeadAsync(dir, ct); }
        catch { return ""; }
    }

    /// <summary>Compares the installed revision with the remote default branch (needs internet).</summary>
    public async Task<UpdateStatus> CheckForUpdateAsync(RunnerProfile p, CancellationToken ct = default, bool sourceOnly = false)
    {
        if (IsChannelRunner(p))
        {
            try { return await CheckVodkaAsync(p, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return UpdateStatus.Unknown; }
        }

        // sourceOnly: runners without a built exe (Nvidia page) count as installed when the git clone exists.
        if (sourceOnly ? !HasSource(p) : !IsInstalled(p)) return UpdateStatus.NotInstalled;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));

            var local = await GetHeadAsync(SourceDir(p), cts.Token, full: true);
            if (local == "") return UpdateStatus.Unknown;

            var lines = new List<string>();
            var code = await ProcessRunner.RunAsync(
                "git", $"ls-remote \"{p.GitUrl}\" HEAD", null,
                s => { lock (lines) lines.Add(s); }, cts.Token);
            if (code != 0) return UpdateStatus.Unknown;

            string remote;
            lock (lines)
            {
                remote = lines.Select(l => l.Trim())
                    .FirstOrDefault(l => l.Length >= 40 && l[..40].All(Uri.IsHexDigit))?[..40] ?? "";
            }
            if (remote == "") return UpdateStatus.Unknown;

            return string.Equals(local, remote, StringComparison.OrdinalIgnoreCase)
                ? UpdateStatus.UpToDate
                : UpdateStatus.UpdateAvailable;
        }
        catch
        {
            return UpdateStatus.Unknown;   // offline, git missing, timeout ...
        }
    }

    public async Task<RunnerHealthState> CheckHealthAsync(RunnerProfile p, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));

            var lines = new List<string>();
            var code = await ProcessRunner.RunAsync(
                "git", $"ls-remote \"{p.GitUrl}\" HEAD", null,
                s => { lock (lines) lines.Add(s); }, cts.Token);

            if (code != 0)
            {
                // Only an answer that says the repository is gone makes it Broken. No internet, a blocked site or a
                // server that is down says nothing about the repository: the runner keeps the state its files give.
                bool gone;
                lock (lines) gone = lines.Any(IsRepositoryGoneLine);
                if (gone) return RunnerHealthState.Broken;
                return IsInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
            }

            if (!IsInstalled(p))
                return RunnerHealthState.NotInstalled;

            if (IsChannelRunner(p))
            {
                var vodkaStatus = await CheckVodkaAsync(p, cts.Token);
                return vodkaStatus == UpdateStatus.UpdateAvailable
                    ? RunnerHealthState.UpdateAvailable
                    : RunnerHealthState.UpToDate;
            }

            var local = await GetHeadAsync(SourceDir(p), cts.Token, full: true);
            string remote;
            lock (lines)
            {
                remote = lines.Select(l => l.Trim())
                    .FirstOrDefault(l => l.Length >= 40 && l[..40].All(Uri.IsHexDigit))?[..40] ?? "";
            }

            if (local != "" && remote != "" && !string.Equals(local, remote, StringComparison.OrdinalIgnoreCase))
                return RunnerHealthState.UpdateAvailable;

            return RunnerHealthState.UpToDate;
        }
        catch
        {
            return IsInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
        }
    }

    /// <summary>
    /// Vodka: the update rule follows the channel. Stable: a new release is an update. Experimental: the build is
    /// meant to be ahead of the release, so only a release that appeared after it was downloaded counts.
    /// </summary>
    private async Task<UpdateStatus> CheckVodkaAsync(RunnerProfile p, CancellationToken ct)
    {
        if (!HasSource(p)) return UpdateStatus.NotInstalled;
        var state = VodkaSource.ReadState(SourceDir(p));
        if (state.Channel != VodkaSource.Stable) return UpdateStatus.UpToDate;   // Check for updates looks at Stable only
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        // Select Version compares against the newest release of any kind; a pre-release with nothing newer is "no update".
        var latest = state.Channel == VodkaSource.Version
            ? (await VodkaSource.ReleaseTagsAsync(p.GitUrl, cts.Token)).FirstOrDefault()?.Tag
            : await VodkaSource.LatestReleaseTagAsync(p.GitUrl, cts.Token);
        if (string.IsNullOrEmpty(latest)) return UpdateStatus.UpToDate;   // no release published yet
        var seen = state.Channel == VodkaSource.Stable ? state.Tag : state.StableSeen;
        return string.Equals(seen, latest, StringComparison.OrdinalIgnoreCase)
            ? UpdateStatus.UpToDate
            : UpdateStatus.UpdateAvailable;
    }

    /// <summary>
    /// Vodka: installs or updates the source on the Stable (commit of the latest release) or Experimental
    /// (main) channel. Nothing is built. Returns true when the source is there and on the chosen commit.
    /// </summary>
    public async Task<bool> UpdateVodkaSourceAsync(
        RunnerProfile p, string channel, Action<string> log, CancellationToken ct = default, string? version = null)
    {
        log($"=== {p.Name}: checking git ===");
        foreach (var dependency in p.Dependencies.Where(d =>
                     string.Equals(d.Check, "command:git", StringComparison.OrdinalIgnoreCase)))
        {
            if (!await _dependencies.EnsureAsync(dependency, log, ct)) return false;
        }

        var dir = SourceDir(p);
        var previous = VodkaSource.ReadState(dir);   // read before anything is deleted

        string? latest;
        try
        {
            // Select Version: the newest release of any kind, so a pre-release counts as "newer" too.
            latest = channel == VodkaSource.Version
                ? (await VodkaSource.ReleaseTagsAsync(p.GitUrl, ct)).FirstOrDefault()?.Tag
                : await VodkaSource.LatestReleaseTagAsync(p.GitUrl, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log("[!!] Could not read the latest release from GitHub: " + ex.Message);
            return false;
        }

        string? tag = null;
        if (channel == VodkaSource.Stable)
        {
            if (string.IsNullOrEmpty(latest))
            {
                log("[!!] Vodka has no published release yet. Use Experimental instead.");
                return false;
            }
            tag = latest;
            log($"=== Downloading Vodka release {tag} (Stable) ===");
        }
        else if (channel == VodkaSource.Version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                log("[!!] No version was selected.");
                return false;
            }
            tag = version;
            log($"=== Downloading Vodka {tag} (selected version) ===");
        }
        else
        {
            log("=== Downloading Vodka main (Experimental) ===");
        }

        var before = HasSource(p) ? await GetHeadAsync(dir, ct, full: true) : "";
        if (HasSource(p))
        {
            if (await ProcessRunner.RunAsync("git", "fetch --tags --force --prune origin", dir, log, ct) != 0)
            {
                log("[!!] git fetch failed.");
                return false;
            }
            var target = channel is VodkaSource.Stable or VodkaSource.Version ? $"refs/tags/{tag}"
                : string.IsNullOrWhiteSpace(p.Branch) ? "origin/HEAD" : $"origin/{p.Branch}";
            if (await ProcessRunner.RunAsync("git", $"reset --hard {target}", dir, log, ct) != 0)
            {
                log("[!!] git reset failed.");
                return false;
            }
        }
        else
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);   // leftover from a failed clone
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            var branch = channel is VodkaSource.Stable or VodkaSource.Version ? tag : p.Branch;
            var branchArg = string.IsNullOrWhiteSpace(branch) ? "" : $"--branch \"{branch}\" ";
            if (await ProcessRunner.RunAsync("git", $"clone --depth 1 {branchArg}\"{p.GitUrl}\" \"{dir}\"", null, log, ct) != 0)
            {
                log("[!!] git clone failed.");
                return false;
            }
        }

        var after = await GetHeadAsync(dir, ct, full: true);
        VodkaSource.WriteState(dir, new VodkaSource.State(
            Channel: channel,
            Tag: tag ?? "",
            StableSeen: latest ?? "",
            Head: after,
            Built: previous.Built));

        var shortAfter = after.Length > 7 ? after[..7] : after;
        log(string.Equals(before, after, StringComparison.OrdinalIgnoreCase)
            ? $"[ok] Vodka source is already at {shortAfter}. Nothing new was downloaded."
            : $"[ok] Vodka source is at {shortAfter} ({(channel is VodkaSource.Stable or VodkaSource.Version ? "release " + tag : "Experimental")}). Nothing was built. Click Build.");
        return true;
    }

    /// <summary>Runners that use the Stable / Experimental source channels (Vodka and VIctory-Bogdy).</summary>
    public static bool IsChannelRunner(RunnerProfile? p) => p?.Id is "vodka" or "victory-bogdy";

    /// <summary>
    /// True for the lines git prints when the server answered that the repository does not exist (or, for a deleted or
    /// private one, asked for a sign-in that the launcher never gives).
    /// </summary>
    private static bool IsRepositoryGoneLine(string line) =>
        line.Contains("not found", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase)
        || line.Contains("could not read Username", StringComparison.OrdinalIgnoreCase)
        || line.Contains("does not appear to be a git repository", StringComparison.OrdinalIgnoreCase);

    public static bool HasSource(RunnerProfile p) => Directory.Exists(Path.Combine(SourceDir(p), ".git"));

    /// <summary>Short git revision of the downloaded source, or "" if there is none.</summary>
    public async Task<string> GetSourceVersionAsync(RunnerProfile p, CancellationToken ct = default)
    {
        if (!HasSource(p)) return "";
        try { return await GetHeadAsync(SourceDir(p), ct); }
        catch { return ""; }
    }

    /// <summary>
    /// Downloads or updates the runner's source with git only. Nothing from the runner is built or run,
    /// so the new code can be reviewed before <see cref="BuildAsync"/> is clicked.
    /// Returns true when the source is there and current.
    /// </summary>
    public async Task<bool> UpdateSourceAsync(
        RunnerProfile p, Action<string> log, bool reviewStep = true, CancellationToken ct = default)
    {
        // With Review Before Build off this is only the first half of Install / Update: say nothing about reviewing.
        var notBuilt = reviewStep ? " Nothing was built." : "";
        // Only git is needed here; the build tools are installed by BuildAsync.
        log($"=== {p.Name}: checking git ===");
        foreach (var dependency in p.Dependencies.Where(d =>
                     string.Equals(d.Check, "command:git", StringComparison.OrdinalIgnoreCase)))
        {
            if (!await _dependencies.EnsureAsync(dependency, log, ct)) return false;
        }

        var dir = SourceDir(p);
        var before = "";
        if (HasSource(p))
        {
            before = await GetHeadAsync(dir, ct, full: true);
            log(reviewStep ? "=== Updating source (download only, nothing is built) ===" : "=== Updating source ===");
            // Fetch then reset hard so diverging/rebased upstream branches never block the update.
            // Runner source dirs are never modified by the launcher, so discarding local state is safe.
            if (await ProcessRunner.RunAsync("git", "fetch --prune origin", dir, log, ct) != 0)
            {
                log("[!!] git fetch failed.");
                return false;
            }
            // Determine the upstream tracking branch (e.g. origin/main or origin/master)
            var trackResult = await ProcessRunner.RunAndCaptureAsync("git", "rev-parse --abbrev-ref --symbolic-full-name @{u}", dir, ct);
            var upstream = string.IsNullOrWhiteSpace(trackResult) ? "origin/HEAD" : trackResult.Trim();
            if (await ProcessRunner.RunAsync("git", $"reset --hard {upstream}", dir, log, ct) != 0)
            {
                log("[!!] git reset failed.");
                return false;
            }
        }
        else
        {
            log(reviewStep ? "=== Downloading source (nothing is built) ===" : "=== Downloading source ===");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);   // leftover from a failed clone
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            var branchArg = string.IsNullOrWhiteSpace(p.Branch) ? "" : $"--branch \"{p.Branch}\" ";
            if (await ProcessRunner.RunAsync("git", $"clone --depth 1 {branchArg}\"{p.GitUrl}\" \"{dir}\"", null, log, ct) != 0)
            {
                log("[!!] git clone failed.");
                log("If it says the repository was not found, the runner may have been deleted or the URL is wrong " +
                    "(for a Custom Runner, check the GitHub URL in Settings). The launcher never asks for a GitHub login.");
                return false;
            }
        }

        var after = await GetHeadAsync(dir, ct, full: true);
        var shortAfter = after.Length > 7 ? after[..7] : after;
        if (before == "")
        {
            log($"[ok] Source downloaded ({shortAfter}).{notBuilt}");
        }
        else if (string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
        {
            log($"[ok] Source is already up to date ({shortAfter}). Nothing new was downloaded.");
            return true;
        }
        else
        {
            var shortBefore = before.Length > 7 ? before[..7] : before;
            log($"[ok] Source updated {shortBefore} -> {shortAfter}.{notBuilt} New commits:");
            var commits = await ProcessRunner.RunAndCaptureAsync(
                "git", $"log --oneline --no-decorate -n 30 {before}..{after}", dir, ct);
            foreach (var line in commits.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                log("    " + line.TrimEnd());
            var stat = await ProcessRunner.RunAndCaptureAsync("git", $"diff --shortstat {before} {after}", dir, ct);
            if (!string.IsNullOrWhiteSpace(stat)) log("   " + stat.Trim());
        }

        if (reviewStep) log($"Review the source in {dir}, then click 'Build'.");
        return true;
    }

    /// <summary>
    /// "Install / Update" (Review Before Build off): downloads or updates the source, then builds it.
    /// Returns true when the runner is built and ready to launch.
    /// </summary>
    public async Task<bool> InstallOrUpdateAsync(
        RunnerProfile p, AppConfig config, Action<string> log, CancellationToken ct = default) =>
        await UpdateSourceAsync(p, log, reviewStep: false, ct) && await BuildAsync(p, config, log, ct);

    /// <summary>
    /// Builds the source that is already on disk. The runner's source is not updated here
    /// (use <see cref="UpdateSourceAsync"/>), so only code that could be reviewed beforehand is built.
    /// Returns true when the runner is built and ready to launch.
    /// </summary>
    public async Task<bool> BuildAsync(
        RunnerProfile p, AppConfig config, Action<string> log, CancellationToken ct = default)
    {
        if (!HasSource(p))
        {
            log($"[!!] {p.Name} has no source yet. Click 'Update Source' first.");
            return false;
        }

        // 1) Requirements (git, build tools, rust ...)
        log($"=== {p.Name}: checking requirements ===");
        foreach (var dependency in p.Dependencies)
        {
            if (!await _dependencies.EnsureAsync(dependency, log, ct)) return false;
        }
        // Rust needs the MSVC linker AND the Windows SDK libraries; Build Tools installed by hand often lack the SDK.
        if (p.Dependencies.Any(d => d.Check == "vsbuildtools") && !await DependencyService.EnsureWindowsSdkAsync(log, ct))
            return false;

        var dir = SourceDir(p);
        var after = await GetHeadAsync(dir, ct);
        // Windows 10: a runner built before the launcher added the Agility SDK exports is built
        // again, though its source did not change (AgilityService).
        var missingWindows10Support = AgilityService.Needed && IsInstalled(p) && !AgilityService.HasExports(ExePath(p));
        if (IsInstalled(p) && !missingWindows10Support &&
            config.InstalledVersions.TryGetValue(p.Id, out var built) &&
            string.Equals(built, after, StringComparison.OrdinalIgnoreCase))
        {
            log($"Already built from this source ({after}).");
            // (A failed download is said in the log; the launch tries again.)
            await AgilityService.EnsureRuntimeAsync(ExePath(p), log, ct);
            return true;
        }
        if (missingWindows10Support)
            log("Windows 10: this runner was built without the D3D12 Agility SDK; building it again.");

        // 2) Build
        log($"=== Building {after} from the local source (this can take several minutes) ===");
        var buildStart = DateTime.UtcNow;
        var buildEnv = await AgilityService.BuildEnvironmentAsync(log, dir, ct);
        var vcvars = await DependencyService.FindVcvars64Async(ct) ?? FindVcvars64();
        // No vcvars64.bat (a Visual Studio layout that lacks it): LIB and INCLUDE are set from the MSVC and Windows SDK folders.
        var manualEnv = vcvars == null ? DependencyService.FindMsvcEnvironment() : null;
        if (vcvars == null && manualEnv == null)
            log("[!!] vcvars64.bat was not found and the MSVC / Windows SDK folders could not be used: the build may fail to find link.exe or msvcrt.lib.");
        else if (manualEnv != null)
            log("[..] vcvars64.bat was not found: using the MSVC and Windows SDK folders directly.");
        if (ProcessRunner.QuotedPathEntries() is var quoted and > 0)
            log($"[..] {quoted} entries of your PATH have stray quote marks (an installer wrote them wrong). They break vcvars64.bat, so they are left out for this build. Windows' own PATH is not changed.");
        var buildScript = Path.Combine(Path.GetTempPath(), "AmericasLauncher-build.cmd");
        // Vodka and VIctory-Bogdy both compile the same replacement HLSL shaders, which name a variable 'matrix'
        // (a reserved word in HLSL) and need a dxc that accepts -HV 2021.
        var isVodka = p.Id is "vodka" or "victory-bogdy";
        if (isVodka) VodkaShaderFix.Apply(dir, log);
        // Vodka's shader build needs a dxc that accepts -HV 2021. Name one for the build (unless DXC is already set).
        string? dxcLine = null;
        if (isVodka && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DXC")))
        {
            var dxc = await DxcService.FindCompatibleAsync(log, ct);
            // Always named, also when it is "dxc" from PATH: build.rs would otherwise pick the newest Windows Kits dxc,
            // which may not accept -HV 2021.
            if (dxc != null) dxcLine = $"set \"DXC={dxc}\"";
        }
        foreach (var command in p.BuildCommands)
        {
            log($"> {command}");
            // Run through a script file instead of one long "cmd /c" line: no quoting surprises with "(x86)" paths,
            // vcvars' own noise ("The system cannot find the file specified.") is hidden, and a missing LIB is reported.
            var lines = new List<string> { "@echo off", "chcp 65001 >NUL" };
            if (dxcLine != null) lines.Add(dxcLine);
            if (vcvars != null)
            {
                lines.Add("set \"VSCMD_SKIP_SENDTELEMETRY=1\"");
                lines.Add($"call \"{vcvars}\" >NUL 2>&1");
                lines.Add("if not defined LIB echo [!!] vcvars did not set LIB: the Windows SDK or C++ tools are not installed correctly.");
            }
            if (manualEnv is { } env)
            {
                lines.Add($"set \"LIB={env.Lib};%LIB%\"");
                lines.Add($"set \"INCLUDE={env.Include};%INCLUDE%\"");
            }
            // The build commands use "rustup" and "cargo +toolchain", which only rustup's proxies understand. Put
            // rustup's bin folder first so another cargo on PATH (Chocolatey, MSYS2, a standalone Rust) is not used.
            lines.Add("set \"AL_CARGO_BIN=%USERPROFILE%\\.cargo\\bin\"");
            lines.Add("if defined CARGO_HOME set \"AL_CARGO_BIN=%CARGO_HOME%\\bin\"");
            lines.Add("if exist \"%AL_CARGO_BIN%\\rustup.exe\" set \"PATH=%AL_CARGO_BIN%;%PATH%\"");
            // libmimalloc-sys writes a UTF-8 #include with an absolute Cargo registry path and no BOM.
            if (isVodka) lines.Add("set \"CL=%CL% /source-charset:utf-8\"");
            // vcvars64.bat can leave a non-zero ERRORLEVEL behind. A command such as "set" does not reset it, so the
            // script would report that old error as a failed build. "ver" sets ERRORLEVEL back to 0 first.
            lines.Add("ver >NUL");
            lines.Add(command);
            lines.Add("exit /b %ERRORLEVEL%");
            await File.WriteAllLinesAsync(buildScript, lines, new System.Text.UTF8Encoding(false), ct);

            var duplicateSymbols = false;
            void BuildLog(string line)
            {
                if (line.Contains("LNK2005", StringComparison.Ordinal) || line.Contains("LNK1169", StringComparison.Ordinal))
                    duplicateSymbols = true;
                log(line);
            }

            var code = await ProcessRunner.RunAsync("cmd.exe", $"/d /c \"\"{buildScript}\"\"", dir, BuildLog, ct, buildEnv);
            if (code != 0 && duplicateSymbols && buildEnv != null)
            {
                // The runner already defines the Agility SDK symbols (its source was not recognised): link without
                // the launcher's exports object and use the runner's own runtime version.
                log("[!!] Duplicate D3D12SDKVersion / D3D12SDKPath symbols: the runner exports them itself. Building again without the launcher's exports.");
                buildEnv = null;
                code = await ProcessRunner.RunAsync("cmd.exe", $"/d /c \"\"{buildScript}\"\"", dir, log, ct, null);
            }
            if (code != 0)
            {
                log($"[!!] Command failed with exit code {code}.");
                if (code == 1181 || !DependencyService.HasWindowsSdk())
                    log("[!!] LNK1181 means the linker cannot find a system library. Install \"Windows 11 SDK\" (or Windows 10 SDK) " +
                        "with the Visual Studio Installer (Modify on Build Tools), then run Install / Update (or Build) again.");
                return false;
            }
        }

        if (!IsInstalled(p))
        {
            // The build may have made the exe under another name (larp.exe, a custom name): use the new one.
            if (DetectBuiltExe(p, buildStart, log) is { } detected)
            {
                File.WriteAllText(ExeMarkerPath(p), detected);
                log($"[ok] Found the built exe: {detected}. It is used from now on.");
            }
        }
        if (!IsInstalled(p))
        {
            log($"[!!] Build finished, but '{p.Exe}' was not found.");
            return false;
        }

        if (AgilityService.Needed)
        {
            if (AgilityService.HasExports(ExePath(p)))
                await AgilityService.EnsureRuntimeAsync(ExePath(p), log, ct);
            else
                log("[!!] Windows 10: the built runner has no D3D12 Agility SDK exports; it may fail with " +
                    "\"the device supports SM 0x65 only\" (not a Rust/cargo runner?).");
        }

        config.InstalledVersions[p.Id] = after;
        log($"[ok] {p.Name} is ready ({after}).");
        return true;
    }

    private static async Task<string> GetHeadAsync(string dir, CancellationToken ct, bool full = false)
    {
        var lines = new List<string>();
        var code = await ProcessRunner.RunAsync(
            "git", full ? "rev-parse HEAD" : "rev-parse --short HEAD", dir, s => { lock (lines) lines.Add(s); }, ct);

        lock (lines) return code == 0 ? (lines.FirstOrDefault()?.Trim() ?? "") : "";
    }

    private static string? FindVcvars64()
    {
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] roots = [pf86, pf];
        string[] years = ["2022", "2019", "18"];
        string[] editions = ["BuildTools", "Community", "Professional", "Enterprise"];

        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (var year in years)
            {
                foreach (var ed in editions)
                {
                    var candidate = Path.Combine(root, "Microsoft Visual Studio", year, ed, "VC", "Auxiliary", "Build", "vcvars64.bat");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        return null;
    }
}
