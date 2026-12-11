// SPDX-License-Identifier: GPL-2.0-only
using System.Windows.Controls;
using System.Diagnostics;
using System.IO;
using System.Windows;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Save and Mods pages (Darner, and the Victory based runners): they only show a folder and open it. Nothing is changed.
public partial class MainWindow
{
    private const int MaxListedFiles = 500;

    /// <summary>The runner's home folder: VICTORY_HOME if set, else %LOCALAPPDATA%\victory.</summary>
    private static string VictoryHome()
    {
        var overrideHome = Environment.GetEnvironmentVariable("VICTORY_HOME");
        if (!string.IsNullOrWhiteSpace(overrideHome)) return overrideHome;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "darner");
    }

    /// <summary>The Victory based runners' home: %LOCALAPPDATA%\victory (their saves and mods live here).</summary>
    private static string VictoryBasedHome() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory");

    /// <summary>
    /// The saves folder: data\&lt;TITLE_ID&gt;\saves inside the given data folder. The title ID differs per computer and there is
    /// normally just one, so the launcher looks for it (the newest one that has a saves folder).
    /// </summary>
    private static string? FindSavesFolderIn(string data)
    {
        try
        {
            if (!Directory.Exists(data)) return null;
            // A new empty saves folder (a new title ID, a second profile) must not hide an older
            // folder that still holds the saves: a folder with files wins over an empty one.
            return Directory.EnumerateDirectories(data)
                .Select(d => Path.Combine(d, "saves"))
                .Where(Directory.Exists)
                .OrderByDescending(HasFiles)
                .ThenByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>True when the folder has something in it. A folder that cannot be read counts as empty.</summary>
    private static bool HasFiles(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch { return false; }
    }

    private static string? FindSavesFolder()
    {
        var dataOverride = Environment.GetEnvironmentVariable("VICTORY_DATA_DIR");
        return FindSavesFolderIn(string.IsNullOrWhiteSpace(dataOverride) ? Path.Combine(VictoryHome(), "data") : dataOverride);
    }

    private static string FileListText(string root, out int count, bool filesOnly, bool topLevelOnly = false)
    {
        var names = new List<string>();
        count = 0;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", topLevelOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories))
            {
                if (filesOnly && Directory.Exists(entry)) continue;
                count++;
                if (names.Count < MaxListedFiles)
                    names.Add(Path.GetRelativePath(root, entry) + (Directory.Exists(entry) ? "\\" : ""));
            }
        }
        catch { /* a folder that cannot be read is shown as empty */ }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        if (count > names.Count) names.Add($"... and {count - names.Count} more");
        return string.Join(Environment.NewLine, names);
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { LocBox.Show("Could not open the folder: " + ex.Message, "Open folder", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private string? _savesFolder;

    private void RefreshSavePage()
    {
        if (SavePathBox == null) return;
        _savesFolder = FindSavesFolder();
        SaveOpenButton.IsEnabled = _savesFolder != null;
        if (_savesFolder == null)
        {
            SavePathBox.Text = Path.Combine(VictoryHome(), "data", "<TITLE_ID>", "saves");
            SaveInfoText.Text = "No save folder yet. Install the Darner runner and run the game once; the folder is created automatically.";
            SaveInfoText.Visibility = Visibility.Visible;
            return;
        }
        SavePathBox.Text = _savesFolder;
        SaveInfoText.Visibility = Visibility.Collapsed;
    }

    private void SaveRefresh_Click(object sender, RoutedEventArgs e) => RefreshSavePage();

    private void SaveOpen_Click(object sender, RoutedEventArgs e)
    {
        RefreshSavePage();
        if (_savesFolder != null && Directory.Exists(_savesFolder)) OpenFolder(_savesFolder);
        else LocBox.Show("The save folder is gone. Start the runner once, then press Refresh.", "Open save folder", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private string? _modsFolder;

    private void RefreshModsPage()
    {
        if (ModsPathBox == null) return;
        RefreshWorldSmithPanel();
        RefreshMfgPanel();
        // The mods folder is never created here: it appears only when the runner makes it (or on install).
        _modsFolder = Path.Combine(VictoryHome(), "mods");
        ModsPathBox.Text = _modsFolder;
        ModsOpenButton.IsEnabled = Directory.Exists(_modsFolder);
        RefreshVictoryModsPage();
        SetModsBox(ModsVodkaPathBox, ModsVodkaOpenButton, RunnerService.VodkaModsDirectory);
        RefreshCnfModsBoxes();
    }

    private static string CnfCommunityModsPath => Path.Combine(CnfCommunityFolder, "mods");
    private static string CnfAmdModsPath => Path.Combine(CnfAmdFolder, "mods");
    // Gimzzy has no mod loader yet: the row only shows where its mods folder would be.
    private static string CnfGimzzyModsPath => Path.Combine(CnfGimzzyFolder, "mods");

    /// <summary>Shows one mods folder in its box. It is not created here; Open is enabled only when the folder exists.</summary>
    private static void SetModsBox(TextBox? box, Button? open, string folder, bool onlyWhenInstalled = false)
    {
        if (box == null || open == null) return;
        box.Text = folder;
        // A CNF mods folder is made only once its runner is installed; before that the box just shows the path.
        if (onlyWhenInstalled && !CnfRunnerInstalled(Path.GetDirectoryName(folder) ?? ""))
        {
            open.IsEnabled = Directory.Exists(folder);
            return;
        }
        // Never created here: a mods folder that is not there yet stays missing until the runner makes it.
        open.IsEnabled = Directory.Exists(folder);
    }

    /// <summary>Refreshes the CNF mods boxes: Original, Community CNF-Larp, Larp-AMD and Gimzzy.</summary>
    private void RefreshCnfModsBoxes()
    {
        SetModsBox(CnfModsPathBox, CnfModsOpenButton, CnfModsPath, onlyWhenInstalled: true);
        SetModsBox(ModsCommunityPathBox, ModsCommunityOpenButton, CnfCommunityModsPath, onlyWhenInstalled: true);
        SetModsBox(ModsAmdPathBox, ModsAmdOpenButton, CnfAmdModsPath, onlyWhenInstalled: true);
        SetModsBox(ModsGimzzyPathBox, ModsGimzzyOpenButton, CnfGimzzyModsPath, onlyWhenInstalled: true);
    }

    private void CnfModsRefresh_Click(object sender, RoutedEventArgs e) => RefreshCnfModsBoxes();

    private void CnfModsClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(CnfModsPath, "Original CNF", null);

    private void ModsCommunityOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(CnfCommunityModsPath)) OpenFolder(CnfCommunityModsPath);
    }

    private void ModsCommunityRefresh_Click(object sender, RoutedEventArgs e) => RefreshCnfModsBoxes();

    private void ModsCommunityClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(CnfCommunityModsPath, "Larpcity (Community)", () => { _config.WorldSmithInstalled.Remove(WorldSmithKeyCommunity); _config.MfgUnlockerInstalled.Remove(WorldSmithKeyCommunity); });

    private void ModsAmdOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(CnfAmdModsPath)) OpenFolder(CnfAmdModsPath);
    }

    private void ModsAmdRefresh_Click(object sender, RoutedEventArgs e) => RefreshCnfModsBoxes();

    private void ModsAmdClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(CnfAmdModsPath, "Larp-AMD", () => { _config.WorldSmithInstalled.Remove(WorldSmithKeyAmd); _config.MfgUnlockerInstalled.Remove(WorldSmithKeyAmd); });

    private void ModsGimzzyOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(CnfGimzzyModsPath)) OpenFolder(CnfGimzzyModsPath);
    }

    private void ModsGimzzyRefresh_Click(object sender, RoutedEventArgs e) => RefreshCnfModsBoxes();

    private void ModsGimzzyClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(CnfGimzzyModsPath, "Gimzzy", null);

    private void ModsRefresh_Click(object sender, RoutedEventArgs e) => RefreshModsPage();

    private void ModsClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(_modsFolder, "Darner", () => { _config.WorldSmithInstalled.Remove(WorldSmithKeyDarner); _config.MfgUnlockerInstalled.Remove(WorldSmithKeyDarner); });

    private void ModsVodkaOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(RunnerService.VodkaModsDirectory)) OpenFolder(RunnerService.VodkaModsDirectory);
    }

    private void ModsVodkaClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(RunnerService.VodkaModsDirectory, "Vodka", () => _config.WorldSmithInstalled.Remove(WorldSmithKeyVodka));

    private void ModsVicClear_Click(object sender, RoutedEventArgs e) =>
        ClearModsFolder(_vicModsFolder, "VIctory Based Runners", () => { _config.WorldSmithInstalled.Remove(WorldSmithKeyVictory); _config.MfgUnlockerInstalled.Remove(WorldSmithKeyVictory); });

    /// <summary>Deletes everything inside one runner's mods folder (the folder itself stays).</summary>
    private void ClearModsFolder(string? folder, string runner, Action? alsoForget)
    {
        if (folder == null || !Directory.Exists(folder)) return;
        if (LocBox.Show("Delete everything in the mods folder of " + runner + "?\n\n" + folder,
                "Mods", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var errors = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, true);
                else File.Delete(entry);
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(entry) + ": " + ex.Message); }
        }
        alsoForget?.Invoke();
        _configService.Save(_config);
        RefreshModsPage();
        if (errors.Count > 0)
            LocBox.Show("Some files could not be deleted:\n" + string.Join("\n", errors), "Mods", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void ModsOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_modsFolder != null && Directory.Exists(_modsFolder)) OpenFolder(_modsFolder);
    }

    // ---- Victory based runners: %LOCALAPPDATA%\victory\data\<TITLE_ID>\saves and %LOCALAPPDATA%\victory\mods ----

    private string? _vicSavesFolder;

    /// <summary>Vodka's data folder: <Vodka folder>\data (default %LOCALAPPDATA%\larp\data) (its saves are data\TITLE_ID\saves).</summary>
    private static string VodkaDataHome() =>
        Path.Combine(RunnerService.VodkaRootDirectory, "data");

    private string? _vodkaSavesFolder;

    private void RefreshVodkaSavePage()
    {
        if (SaveVodkaPathBox == null) return;
        var data = VodkaDataHome();
        _vodkaSavesFolder = FindSavesFolderIn(data);
        SaveVodkaOpenButton.IsEnabled = _vodkaSavesFolder != null;
        if (_vodkaSavesFolder == null)
        {
            SaveVodkaPathBox.Text = Path.Combine(data, "<TITLE_ID>", "saves");
            SaveVodkaInfoText.Text = "Not found yet. Start Vodka once so its data\\TITLE_ID\\saves folder is created, then press Refresh.";
            SaveVodkaInfoText.Visibility = Visibility.Visible;
            return;
        }
        SaveVodkaPathBox.Text = _vodkaSavesFolder;
        SaveVodkaInfoText.Visibility = Visibility.Collapsed;
    }

    private void SaveVodkaRefresh_Click(object sender, RoutedEventArgs e) => RefreshVodkaSavePage();

    private void SaveVodkaOpen_Click(object sender, RoutedEventArgs e)
    {
        RefreshVodkaSavePage();
        if (_vodkaSavesFolder != null && Directory.Exists(_vodkaSavesFolder)) OpenFolder(_vodkaSavesFolder);
        else LocBox.Show("The save folder is gone. Start Vodka once, then press Refresh.", "Open save folder", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RefreshVictorySavePage()
    {
        if (SaveVicPathBox == null) return;
        var data = Path.Combine(VictoryBasedHome(), "data");
        _vicSavesFolder = FindSavesFolderIn(data);
        SaveVicOpenButton.IsEnabled = _vicSavesFolder != null;
        if (_vicSavesFolder == null)
        {
            SaveVicPathBox.Text = Path.Combine(data, "<TITLE_ID>", "saves");
            SaveVicInfoText.Text = "No save folder yet. Run a Victory-based runner once; the folder is created automatically.";
            SaveVicInfoText.Visibility = Visibility.Visible;
            return;
        }
        SaveVicPathBox.Text = _vicSavesFolder;
        SaveVicInfoText.Visibility = Visibility.Collapsed;
    }

    private void SaveVicRefresh_Click(object sender, RoutedEventArgs e) => RefreshVictorySavePage();

    private void SaveVicOpen_Click(object sender, RoutedEventArgs e)
    {
        RefreshVictorySavePage();
        if (_vicSavesFolder != null && Directory.Exists(_vicSavesFolder)) OpenFolder(_vicSavesFolder);
        else LocBox.Show("The save folder is gone. Start a Victory based runner once, then press Refresh.", "Open save folder", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private string? _vicModsFolder;

    private void RefreshVictoryModsPage()
    {
        if (ModsVicPathBox == null) return;
        _vicModsFolder = Path.Combine(VictoryBasedHome(), "mods");
        // Never created here: the folder appears only when the runner makes it (or on install).
        ModsVicPathBox.Text = _vicModsFolder;
        ModsVicOpenButton.IsEnabled = Directory.Exists(_vicModsFolder);
    }

    private void ModsVicRefresh_Click(object sender, RoutedEventArgs e) => RefreshVictoryModsPage();

    private void ModsVicOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_vicModsFolder != null && Directory.Exists(_vicModsFolder)) OpenFolder(_vicModsFolder);
    }
}
