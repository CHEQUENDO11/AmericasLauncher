// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Microsoft.Win32;

namespace AmericasLauncher;

// Folders page: one section per runner with the folder it uses, Add local folder and Move folder.
// Move folder is only enabled when the folder exists. Adding a folder makes it the place updates and saves use from then on.
public partial class MainWindow
{
    private void RefreshFoldersPage()
    {
        if (FoldersPanel == null) return;
        FoldersPanel.Children.Clear();

        var cnfRunners = new[]
        {
            (CnfRunner.Original, "Original CNF"),
            (CnfRunner.Community, "Larpcity (Community)"),
            (CnfRunner.Amd, "Larp-AMD"),
            (CnfRunner.Gimzzy, "Gimzzy"),
        };
        foreach (var (runner, title) in cnfRunners)
        {
            var r = runner;
            var folder = CnfFolderOf(r);
            AddFolderSection(title, folder, CnfBuildInfo(folder),
                () => { CnfActive = r; UpdateCnfState(); CnfCheckFolder_Click(this, new RoutedEventArgs()); Refresh(); },
                () => { CnfActive = r; UpdateCnfState(); CnfMoveFolder_Click(this, new RoutedEventArgs()); Refresh(); });
        }

        // Darner's base is the darner folder that appears in %LOCALAPPDATA% once darner has run.
        AddFolderSection("Darner", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "darner"), null,
            () => { NvidiaChangeFolder_Click(this, new RoutedEventArgs()); Refresh(); },
            () => MoveRunnerExe(_config.NvidiaFolder, "darner.exe", f => _config.NvidiaFolder = f));

        // Vodka: its folder (%LOCALAPPDATA%\larp by default). Add local folder is shown but not active yet.
        AddFolderSection("Vodka", RunnerService.VodkaRootDirectory, null, null, MoveVodkaCache, addEnabled: false);

        AddFolderSection("FoxHound", FoxHoundRoot, null,
            () =>
            {
                var picked = PickFolder("Choose the folder for FoxHound", FoxHoundRoot);
                if (picked == null) return;
                FoxHoundFolderOverride = picked;
                _config.FoxHoundFolder = picked;
                _configService.Save(_config);
                UpdateFoxHoundState();
                Refresh();
            },
            MoveFoxHoundFolder);

        AddFolderSection("ReVIctory", _config.ReVIctoryFolder, null,
            () =>
            {
                var picked = PickFolder("Choose the folder with your game files and victory.exe", _config.ReVIctoryFolder);
                if (picked == null) return;
                _config.ReVIctoryFolder = picked;
                _configService.Save(_config);
                UpdateReVIctoryState();
                Refresh();
            },
            () => MoveRunnerExe(_config.ReVIctoryFolder, "victory.exe", f => _config.ReVIctoryFolder = f));

        void Refresh() => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(RefreshFoldersPage));
    }

    private void FoldersRefresh_Click(object sender, RoutedEventArgs e) => RefreshFoldersPage();

    /// <summary>The folder a CNF runner uses: its override, or its default folder.</summary>
    private static string CnfFolderOf(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => CnfCommunityFolder,
        CnfRunner.Amd => CnfAmdFolder,
        CnfRunner.Gimzzy => CnfGimzzyFolder,
        _ => string.IsNullOrWhiteSpace(CnfFolderOverride) ? CnfDefaultFolder : CnfFolderOverride,
    };

    /// <summary>True when the game files of a CNF runner are in the folder (the same check as Installed).</summary>
    private static bool CnfRunnerInstalled(string folder) =>
        Directory.Exists(folder)
        && File.Exists(Path.Combine(folder, "bin", "larp.exe"))
        && (File.Exists(Path.Combine(folder, "series-s.cmd")) || File.Exists(Path.Combine(folder, "series-x.cmd")));

    /// <summary>"Build: vX.Y.Z" from the version on the first line of BUILD.txt; "Not installed" when the runner is not there.</summary>
    private static string CnfBuildInfo(string folder)
    {
        if (!CnfRunnerInstalled(folder)) return "Not installed";
        string first;
        try { first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? ""; }
        catch { first = ""; }
        var m = System.Text.RegularExpressions.Regex.Match(first, @"v?\d+(?:\.\d+)+");
        return "Build: " + (m.Success ? m.Value : "unknown");
    }

    private void AddFolderSection(string title, string folder, string? info, Action? add, Action move, bool addEnabled = true)
    {
        var exists = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);

        // Left: a status dot, the runner and its build, then the folder path (mono, selectable) or "Folder not found".
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("FolderRowTitle"), FontSize = 14 });
        if (!string.IsNullOrEmpty(info))
            head.Children.Add(new Border
            {
                Background = ThemeBrushes.Get("Surface.Elevated"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = info, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Secondary") }
            });

        var card = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        card.Children.Add(head);
        if (exists)
            card.Children.Add(new TextBox { Text = folder, FlowDirection = FlowDirection.LeftToRight, Style = (Style)FindResource("FolderPathBox"), Margin = new Thickness(0, 4, 0, 0) });
        else
            card.Children.Add(new TextBlock { Text = "Folder not found", FontSize = 12, Foreground = ThemeBrushes.Get("Status.Attention"), Margin = new Thickness(0, 4, 0, 0) });

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 6, 14, 0), VerticalAlignment = VerticalAlignment.Top,
            Fill = ThemeBrushes.Get(exists ? "Status.SuccessVivid" : "Status.Attention")
        };

        // Right: the three actions as flat icon + label buttons (the runner pages' dock buttons, without the dock).
        Button DockButton(string text, string glyph, bool enabled, Action? onClick)
        {
            var b = new Button { Content = Localizer.T(text), Tag = glyph, Style = (Style)FindResource("DockButton"), IsEnabled = enabled };
            b.Click += (_, _) => onClick?.Invoke();
            return b;
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(DockButton("Add local folder", "\uE8F4", addEnabled, add));
        actions.Children.Add(DockButton("Move folder", "\uE8DE", exists, move));
        actions.Children.Add(DockButton("Open folder", "\uE838", exists, () =>
        {
            // The folder may have been deleted since this page was drawn: check again, never start a missing path.
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                LocBox.Show("The folder is gone. Start the runner once, then reopen this page.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try { Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true }); }
            catch (Exception ex) { LocBox.Show("Could not open the folder: " + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        }));
        var buttons = new Border { Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = actions };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(card, 1);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(dot);
        row.Children.Add(card);
        row.Children.Add(buttons);

        // A hairline above every row but the first.
        FoldersPanel.Children.Add(new Border
        {
            BorderBrush = ThemeBrushes.Get("Border.Divider"),
            BorderThickness = new Thickness(0, FoldersPanel.Children.Count == 0 ? 0 : 1, 0, 0),
            Padding = new Thickness(22, 16, 16, 16),
            Child = row
        });
    }

    private static string? PickFolder(string title, string current)
    {
        var dlg = new OpenFolderDialog
        {
            Title = Localizer.T(title),
            InitialDirectory = Directory.Exists(current) ? current : ""
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return null;
        return dlg.FolderName;
    }

    /// <summary>Moves one runner exe (darner.exe, victory.exe) to a folder the user picks. Other game files stay where they are.</summary>
    private void MoveRunnerExe(string source, string exeName, Action<string> setFolder)
    {
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source)) return;
        var target = PickFolder("Choose the new folder", source);
        if (target == null || string.Equals(target.TrimEnd('\\'), source.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        var from = Path.Combine(source, exeName);
        var to = Path.Combine(target, exeName);
        try
        {
            if (File.Exists(from))
            {
                if (File.Exists(to))
                {
                    LocBox.Show($"{exeName} already exists in that folder. Remove it or pick another folder.", "Folders", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                File.Move(from, to);
            }
        }
        catch (Exception ex)
        {
            LocBox.Show("Could not move the file: " + ex.Message, "Folders", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        setFolder(target);
        _configService.Save(_config);
        UpdateNvidiaState();
        UpdateReVIctoryState();
        RefreshFoldersPage();
    }

    /// <summary>Vodka's pipeline / shader cache: the cache folder inside the Vodka folder.</summary>
    private static string VodkaCacheDir() => Path.Combine(RunnerService.VodkaRootDirectory, "cache");

    /// <summary>
    /// Moves Vodka's cache folder to a folder the user picks and makes that folder the Vodka folder. Vodka's
    /// data and cache then start from there (LARP_DATA_DIR / LARP_CACHE_DIR). Installed Vodka stays where it is.
    /// </summary>
    private void MoveVodkaCache()
    {
        var root = RunnerService.VodkaRootDirectory;
        var source = Path.Combine(root, "cache");
        var picked = PickFolder("Choose the new folder for the Vodka pipeline / shader cache", root);
        if (picked == null || string.Equals(picked.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        var target = Path.Combine(picked, "cache");
        try
        {
            if (Directory.Exists(source))
            {
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                {
                    LocBox.Show("The cache folder in that location is not empty. Pick another folder.", "Folders", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Directory.CreateDirectory(picked);
                if (Directory.Exists(target)) Directory.Delete(target);
                Directory.Move(source, target);
            }
        }
        catch (Exception ex)
        {
            LocBox.Show("Could not move the cache: " + ex.Message, "Folders", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _config.VodkaRoot = picked;
        RunnerService.VodkaRoot = picked;
        _configService.Save(_config);
        RefreshVodkaSavePage();
        RefreshFoldersPage();
    }

    /// <summary>Moves everything in FoxHound's folder (its exe and files) to a folder the user picks.</summary>
    private void MoveFoxHoundFolder()
    {
        if (_foxBusy) return;
        var source = FoxHoundRoot;
        if (!Directory.Exists(source)) return;
        var target = PickFolder("Choose the new folder for FoxHound", source);
        if (target == null || string.Equals(target.TrimEnd('\\'), source.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            foreach (var file in Directory.GetFiles(source))
                File.Move(file, Path.Combine(target, Path.GetFileName(file)));
            foreach (var dir in Directory.GetDirectories(source))
                Directory.Move(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
        catch (Exception ex)
        {
            LocBox.Show("Could not move everything: " + ex.Message, "Folders", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        FoxHoundFolderOverride = target;
        _config.FoxHoundFolder = target;
        _configService.Save(_config);
        UpdateFoxHoundState();
        RefreshFoldersPage();
    }
}
