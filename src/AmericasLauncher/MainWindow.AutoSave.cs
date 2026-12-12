// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Auto Save: the save zips of the saves folder in the GitHub repository. Install puts a chosen save into the saves
/// folder of Darner and/or the Victory based runners (data\TITLE_ID\saves). The first Install keeps the current saves
/// folder as saves.old; Re-Save deletes the saves folder and renames saves.old back to saves.
/// </summary>
public partial class MainWindow
{
    // Read a committed manifest from raw.githubusercontent.com instead of listing the directory through
    // api.github.com. The Contents API has a low unauthenticated rate limit shared by launcher users.
    // Keep saves/index.json in sync whenever a ZIP is added or removed from saves/.
    private const string AutoSaveIndexUrl = "https://raw.githubusercontent.com/isaac-btw/AmericasLauncher/main/saves/index.json";
    private const string AutoSaveRawBaseUrl = "https://raw.githubusercontent.com/isaac-btw/AmericasLauncher/main/saves/";
    private const string AutoSaveDarner = "Darner";
    private const string AutoSaveVictory = "VIctory";
    private const string AutoSaveCnf = "CNF";
    private const string AutoSaveVodka = "Vodka";
    private const string AutoSaveCommunity = "Community CNF-Larp";
    private const string AutoSaveAmd = "Larp-AMD";
    private static readonly string[] AutoSaveAllLabels = { AutoSaveDarner, AutoSaveVictory, AutoSaveVodka, AutoSaveCnf, AutoSaveCommunity, AutoSaveAmd };
    private const string AutoSaveBackupName = "saves.old";
    /// <summary>Install and Re-Save move the saves folder they replace to saves.replaced, so nothing is deleted at once.</summary>
    private const string AutoSaveReplacedSuffix = ".replaced";

    /// <summary>One row of the list: the save, and the runners it is installed in.</summary>
    public sealed record AutoSaveItem(string Name, string Url, string InstalledOn);

    private bool _autoSaveBusy;
    private List<(string Name, string Url)> _autoSaveSaves = new();

    /// <summary>The saves folder of a runner (its newest data\TITLE_ID\saves), or null when the game has not made one yet.</summary>
    private static string? AutoSaveSavesFolder(string label)
    {
        if (label == AutoSaveDarner) return FindSavesFolder();
        if (label == AutoSaveVodka) return FindSavesFolderIn(VodkaDataHome());
        if (label == AutoSaveCnf) return FindSavesFolderIn(Path.Combine(CnfOriginalFolder, "data"));
        if (label == AutoSaveCommunity) return FindSavesFolderIn(Path.Combine(CnfCommunityFolder, "data"));
        if (label == AutoSaveAmd) return FindSavesFolderIn(Path.Combine(CnfAmdFolder, "data"));
        return FindSavesFolderIn(Path.Combine(VictoryBasedHome(), "data"));
    }

    private static string AutoSaveBackupPath(string saves) =>
        Path.Combine(Path.GetDirectoryName(saves)!, AutoSaveBackupName);

    /// <summary>True when a runner's saves.old backup exists, so Re-Save has something to bring back.</summary>
    private static bool AutoSaveHasBackup()
    {
        foreach (var label in AutoSaveAllLabels)
        {
            var saves = AutoSaveSavesFolder(label);
            if (saves != null && Directory.Exists(AutoSaveBackupPath(saves))) return true;
        }
        return false;
    }

    /// <summary>Install is off while busy; Re-Save is off while busy or until a saves.old backup exists.</summary>
    private void UpdateAutoSaveButtons()
    {
        if (AutoSaveInstallButton == null) return;
        AutoSaveInstallButton.IsEnabled = !_autoSaveBusy;
        AutoSaveReSaveButton.IsEnabled = !_autoSaveBusy && AutoSaveHasBackup();
        AutoSaveDeleteButton.IsEnabled = !_autoSaveBusy
            && AutoSaveListBox.SelectedItem is AutoSaveItem selected && IsLocalSave(selected);
    }

    private void AutoSaveListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateAutoSaveButtons();

    /// <summary>
    /// Builds the raw download URL with the file name percent-encoded, including literal '%' characters
    /// in names such as "%100 Story.zip".
    /// </summary>
    internal static string BuildAutoSaveDownloadUrl(string fileName, string downloadUrl)
    {
        var queryIndex = downloadUrl.IndexOf('?');
        var pathPart = queryIndex >= 0 ? downloadUrl[..queryIndex] : downloadUrl;
        var queryPart = queryIndex >= 0 ? downloadUrl[queryIndex..] : "";
        var slashIndex = pathPart.LastIndexOf('/');
        if (slashIndex < 0) return downloadUrl;
        return pathPart[..(slashIndex + 1)] + Uri.EscapeDataString(fileName) + queryPart;
    }

    /// <summary>Loads the save list from the repository's static index.</summary>
    private async Task RefreshAutoSaveListAsync()
    {
        if (AutoSaveListBox == null) return;
        AutoSaveInfoText.Text = "Loading saves...";
        try
        {
            using var resp = await ApiHttp.GetAsync(AutoSaveIndexUrl);
            resp.EnsureSuccessStatusCode();
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var list = new List<(string Name, string Url)>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                var file = entry.GetString() ?? "";
                // The index contains file names only; reject paths so it cannot point outside saves/.
                if (file.Length == 0 || Path.GetFileName(file) != file || !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add((Path.GetFileNameWithoutExtension(file), BuildAutoSaveDownloadUrl(file, AutoSaveRawBaseUrl)));
            }
            _autoSaveSaves = list.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            AutoSaveInfoText.Text = _autoSaveSaves.Count == 0 ? "No saves in the list yet." : "";
        }
        catch (Exception ex)
        {
            // Keep the saves that were already loaded: a failed request must not look like "no saves".
            AutoSaveInfoText.Text = "Could not load the saves list: " + ex.Message
                + (_autoSaveSaves.Count > 0 ? " The last loaded list is still shown." : "");
        }
        RebuildAutoSaveList();
    }

    private void RebuildAutoSaveList()
    {
        if (AutoSaveListBox == null) return;
        UpdateAutoSaveButtons();
        var installed = _config.AutoSaveInstalled;
        AutoSaveListBox.ItemsSource = _autoSaveSaves.Concat(LocalSaveItems()).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(save =>
        {
            var runners = new List<string>();
            if (installed.TryGetValue(AutoSaveDarner, out var d) && d == save.Name) runners.Add(AutoSaveDarner);
            if (installed.TryGetValue(AutoSaveVictory, out var v) && v == save.Name) runners.Add(AutoSaveVictory);
            if (installed.TryGetValue(AutoSaveVodka, out var vk) && vk == save.Name) runners.Add(AutoSaveVodka);
            if (installed.TryGetValue(AutoSaveCnf, out var c) && c == save.Name) runners.Add(AutoSaveCnf);
            if (installed.TryGetValue(AutoSaveCommunity, out var cc) && cc == save.Name) runners.Add(AutoSaveCommunity);
            if (installed.TryGetValue(AutoSaveAmd, out var ca) && ca == save.Name) runners.Add(AutoSaveAmd);
            return new AutoSaveItem(save.Name, save.Url, runners.Count == 0 ? "" : "   Installed: " + string.Join(", ", runners));
        }).ToList();
    }

    private async void AutoSaveInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_autoSaveBusy) return;
        if (AutoSaveListBox.SelectedItem is not AutoSaveItem save)
        {
            LocBox.Show("Choose a save in the list first.", "Auto Save", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 1) The first Install keeps the current saves folder of each runner as saves.old. Made only when there is none yet.
        var made = new List<string>();
        try
        {
            foreach (var label in AutoSaveAllLabels)
            {
                var saves = AutoSaveSavesFolder(label);
                if (saves == null) continue;
                var backup = AutoSaveBackupPath(saves);
                if (Directory.Exists(backup)) continue;
                await Task.Run(() => CopyAutoSaveBackup(saves, backup));
                made.Add(label);
            }
        }
        catch (Exception ex)
        {
            LocBox.Show("Could not make the saves.old backup: " + ex.Message, "Auto Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (made.Count > 0)
        {
            LocBox.Show(
                "Your current save was kept in a backup folder called saves.old, next to the saves folder, for: " +
                string.Join(", ", made) + ".\n\n" +
                "This backup stays the same from now on, however often you install. To bring your current save back, press Re-Save.",
                "Auto Save", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // 2) Which runner(s) to install the save into.
        var darnerBox = new CheckBox { Content = "Darner", IsChecked = true, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var victoryBox = new CheckBox { Content = "VIctory Based Runners", IsChecked = false, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        var cnfBox = new CheckBox { Content = "CNF", IsChecked = false, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var communityBox = new CheckBox { Content = "Community CNF-Larp", IsChecked = false, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var amdBox = new CheckBox { Content = "Larp-AMD", IsChecked = false, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var vodkaBox = new CheckBox { Content = "Vodka", IsChecked = false, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary") };
        var win = NewDialog("Install save", 460, 430);
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (darnerBox.IsChecked != true && victoryBox.IsChecked != true && cnfBox.IsChecked != true
                && communityBox.IsChecked != true && amdBox.IsChecked != true && vodkaBox.IsChecked != true)
            {
                LocBox.Show(win, "Choose at least one runner.", "Auto Save", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        win.Content = DialogLayout(new UIElement[]
        {
            Txt("Install \"" + save.Name + "\" into:", 14, "Text.Heading"),
            darnerBox,
            victoryBox,
            cnfBox,
            vodkaBox,
            communityBox,
            amdBox
        }, ok, cancel);
        win.ShowDialog();
        if (!picked) return;

        var targets = new List<string>();
        if (darnerBox.IsChecked == true) targets.Add(AutoSaveDarner);
        if (victoryBox.IsChecked == true) targets.Add(AutoSaveVictory);
        if (vodkaBox.IsChecked == true) targets.Add(AutoSaveVodka);
        if (cnfBox.IsChecked == true) targets.Add(AutoSaveCnf);
        if (communityBox.IsChecked == true) targets.Add(AutoSaveCommunity);
        if (amdBox.IsChecked == true) targets.Add(AutoSaveAmd);
        var missing = targets.Where(t => AutoSaveSavesFolder(t) == null).ToList();
        if (missing.Count > 0)
        {
            LocBox.Show("Start " + string.Join(" and ", missing) + " once first, so its saves folder (data\\<TITLE_ID>\\saves) is created. Nothing was installed there.",
                "Auto Save", MessageBoxButton.OK, MessageBoxImage.Information);
            targets = targets.Except(missing).ToList();
            if (targets.Count == 0) return;
        }

        // 3) Download the zip and put its saves folder in place of the current one.
        _autoSaveBusy = true;
        UpdateAutoSaveButtons();
        var zipPath = Path.Combine(Path.GetTempPath(), "AmericasLauncher-save.zip");
        var done = new List<string>();
        try
        {
            AutoSaveInfoText.Text = "Installing " + save.Name + "...";
            if (save.Url.StartsWith(LocalSaveUrlPrefix, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(LocalSavePath(save.Url), zipPath, true);
            }
            else
            {
                using var resp = await NvidiaHttp.GetAsync(save.Url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                await using var file = File.Create(zipPath);
                await resp.Content.CopyToAsync(file);
            }
            foreach (var label in targets)
            {
                var saves = AutoSaveSavesFolder(label)!;
                await Task.Run(() => ReplaceSavesFolder(zipPath, saves));
                _config.AutoSaveInstalled[label] = save.Name;
                done.Add(label);
            }
            AutoSaveInfoText.Text = "Installed " + save.Name + " into " + string.Join(", ", done) + ".";
        }
        catch (Exception ex)
        {
            LocBox.Show("Install failed: " + ex.Message, "Auto Save", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* the temp file is removed by Windows later */ }
            if (done.Count > 0) _configService.Save(_config);
            _autoSaveBusy = false;
            UpdateAutoSaveButtons();
            RebuildAutoSaveList();
        }
    }

    /// <summary>Asks which runner's saves to bring back. Returns the chosen labels, or null when cancelled.</summary>
    private List<string>? PickReSaveTargets(List<string> labels)
    {
        List<string>? result = null;
        var win = NewDialog("Re-Save", 420, 340);
        var stack = new StackPanel();
        void Add(string text, List<string> chosen)
        {
            var button = new Button
            {
                Content = text,
                Style = (Style)FindResource("SecondaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            button.Click += (_, _) => { result = chosen; win.Close(); };
            stack.Children.Add(button);
        }
        foreach (var label in labels) Add(label, new List<string> { label });
        if (labels.Count > 1) Add("All (" + string.Join(", ", labels) + ")", new List<string>(labels));
        var close = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        win.Content = DialogLayout(new UIElement[] { Txt("Which runner's saves do you want to bring back?", 14, "Text.Heading"), stack }, close);
        win.ShowDialog();
        return result;
    }

    private async void AutoSaveReSave_Click(object sender, RoutedEventArgs e)
    {
        if (_autoSaveBusy) return;
        if (!AutoSaveHasBackup()) { UpdateAutoSaveButtons(); return; }
        var backups = new List<(string Label, string Saves, string Backup)>();
        foreach (var label in AutoSaveAllLabels)
        {
            var saves = AutoSaveSavesFolder(label);
            if (saves == null) continue;
            var backup = AutoSaveBackupPath(saves);
            if (Directory.Exists(backup)) backups.Add((label, saves, backup));
        }
        if (backups.Count == 0)
        {
            LocBox.Show("There is no saves.old backup to bring back yet. A backup is made the first time you press Install.",
                "Re-Save", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (backups.Count > 1)
        {
            var picked = PickReSaveTargets(backups.Select(b => b.Label).ToList());
            if (picked == null) return;
            backups = backups.Where(b => picked.Contains(b.Label)).ToList();
        }
        var names = string.Join(", ", backups.Select(b => b.Label));
        // The backup is made once, at the first Install: say how old it is, so newer saves are not replaced by surprise.
        var oldest = backups.Min(b => Directory.GetLastWriteTime(b.Backup));
        if (LocBox.Show(Localizer.T("Re-Save brings back the saves from before Install for: " + names + ". The current saves folder is deleted. Continue?")
                + "\n\n" + Localizer.T("The backup is from") + " " + oldest.ToString("g") + ". "
                + Localizer.T("The current saves are kept as saves.replaced until the next Install or Re-Save."),
                "Re-Save", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        _autoSaveBusy = true;
        UpdateAutoSaveButtons();
        try
        {
            await Task.Run(() =>
            {
                foreach (var b in backups)
                {
                    FolderSwap.Replace(b.Backup, b.Saves, AutoSaveReplacedSuffix, keepAside: true);
                }
            });
            foreach (var b in backups) _config.AutoSaveInstalled.Remove(b.Label);
            _configService.Save(_config);
            AutoSaveInfoText.Text = "Re-Saved: " + names + ".";
        }
        catch (Exception ex)
        {
            LocBox.Show("Re-Save failed: " + ex.Message, "Re-Save", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _autoSaveBusy = false;
            UpdateAutoSaveButtons();
            RebuildAutoSaveList();
        }
    }

    /// <summary>Copies the saves folder to saves.old. Written under a temporary name first, so a half copy is never taken for a backup.</summary>
    private static void CopyAutoSaveBackup(string saves, string backup)
    {
        var temp = backup + ".tmp";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        foreach (var dir in Directory.EnumerateDirectories(saves, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(temp, Path.GetRelativePath(saves, dir)));
        foreach (var file in Directory.EnumerateFiles(saves, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(temp, Path.GetRelativePath(saves, file)), true);
        Directory.Move(temp, backup);
    }

    /// <summary>
    /// Extracts the "saves" folder of the zip and puts it in place of the given saves folder. The zip is unpacked
    /// beside it first, so a broken zip leaves the current saves folder as it was.
    /// </summary>
    private static void ReplaceSavesFolder(string zipPath, string saves)
    {
        var staging = saves + ".new";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        try
        {
            var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            var files = 0;
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                // Some zips were made on Windows and use backslashes.
                var name = entry.FullName.Replace('\\', '/');
                if (!name.StartsWith("saves/", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = name["saves/".Length..];
                if (relative.Length == 0) continue;
                var target = Path.GetFullPath(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsafe path in the save: " + entry.FullName);
                if (name.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                files++;
            }
            // Never delete the current saves for an empty or wrongly packed zip.
            if (files == 0) throw new InvalidDataException("The save zip has no saves folder.");
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }
        // The saves that were there are kept as saves.replaced until the next Install or Re-Save.
        FolderSwap.Replace(staging, saves, AutoSaveReplacedSuffix, keepAside: true);
    }
}
