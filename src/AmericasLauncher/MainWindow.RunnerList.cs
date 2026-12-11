// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// The Launch page runner list: Custom Runners that were added, favourites, and the "Add Custom Runner" card.
public partial class MainWindow
{
    /// <summary>True while RebuildLaunchList swaps the list: selection changes then have no side effects.</summary>
    private bool _rebuildingLaunchList;

    /// <summary>Custom runner id -> the name from Data\runners.json, restored when a Custom Runner is removed.</summary>
    private readonly Dictionary<string, string> _defaultCustomNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last entry of the list. It is not a runner and is never selected.</summary>
    private readonly RunnerProfile _addCustomItem = new() { Id = RunnerProfile.AddCustomItemId, Name = "Add Custom Runner" };

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Existing users keep their Custom Runners: a slot with a URL or a name counts as added.</summary>
    private void MigrateAddedCustomRunners()
    {
        var before = string.Join(",", _config.AddedCustomRunners);
        var added = _config.AddedCustomRunners.Where(IsCustomId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (added.Count == 0)
        {
            foreach (var id in CustomIds)
            {
                var named = _config.CustomRunnerNames.TryGetValue(id, out var n) && !string.IsNullOrWhiteSpace(n);
                if (!string.IsNullOrWhiteSpace(CustomUrl(id)) || named) added.Add(id);
            }
        }
        _config.AddedCustomRunners = added;
        if (before != string.Join(",", added)) _configService.Save(_config);
    }

    /// <summary>The runners of the Launch list before favourites are applied: the built-in ones, the page runners, then the added Custom Runners.</summary>
    private IEnumerable<RunnerProfile> LaunchRunnerCandidates()
    {
        foreach (var p in _profiles.Where(p => !p.IsCustom && !p.IsPageRunner && (!IsVodka(p) || _vodkaOnCnf)))
            yield return p;
        foreach (var p in PageRunners())
            yield return p;
        foreach (var id in _config.AddedCustomRunners)
            if (_profiles.FirstOrDefault(p => SameId(p.Id, id)) is { } custom)
                yield return custom;
    }

    /// <summary>
    /// Builds what the Launch list shows: favourites first, then the other runners (each group in its original order), then
    /// the "Add Custom Runner" card while fewer than 3 are added. The previous selection is restored by id without any
    /// side effects; callers that change the selection run <see cref="OnRunnerSelectionChangedAsync"/> themselves.
    /// </summary>
    private void RebuildLaunchList(string? select = null, bool selectFirst = false)
    {
        var wanted = selectFirst ? null : select ?? Selected?.Id ?? _config.SelectedRunnerId;
        _rebuildingLaunchList = true;
        try
        {
            var runners = LaunchRunnerCandidates().ToList();
            foreach (var r in runners) r.IsFavorite = _config.FavoriteRunnerIds.Contains(r.Id, StringComparer.OrdinalIgnoreCase);
            var ordered = runners.Where(r => r.IsFavorite).Concat(runners.Where(r => !r.IsFavorite)).ToList();

            _launchProfiles.Clear();
            _launchProfiles.AddRange(ordered);
            var items = new List<RunnerProfile>(ordered);
            if (_config.AddedCustomRunners.Count < CustomIds.Length) items.Add(_addCustomItem);

            RunnerBox.ItemsSource = items;
            RunnerBox.SelectedItem = ordered.FirstOrDefault(p => SameId(p.Id, wanted)) ?? ordered.FirstOrDefault();
            UpdateCustomRunnerBlocks();
            SyncPageRunnerStates();
        }
        finally { _rebuildingLaunchList = false; }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Localizer.Apply(RunnerBox));   // the new cards' tooltips and label
    }

    private async Task OnRunnerSelectionChangedAsync()
    {
        if (_rebuildingLaunchList) return;
        if (RunnerBox.SelectedItem is RunnerProfile { IsAddItem: true })
        {
            // Not a runner: put the selection back (the card's own button adds a Custom Runner).
            _rebuildingLaunchList = true;
            try { RunnerBox.SelectedItem = _launchProfiles.FirstOrDefault(p => SameId(p.Id, _config.SelectedRunnerId)) ?? _launchProfiles.FirstOrDefault(); }
            finally { _rebuildingLaunchList = false; }
            return;
        }
        if (Selected is { } profile)
        {
            _config.SelectedRunnerId = profile.Id;
            _configService.Save(_config);
        }
        UpdateRunnerLegendAndButtons(Selected);
        await RefreshVersionAsync();
    }

    // ---- Add / remove Custom Runners ------------------------------------------------------------------------------

    private System.Windows.Controls.StackPanel CustomBlock(string id) => id.ToLowerInvariant() switch
    {
        "custom2" => CustomRunnerBlock2,
        "custom3" => CustomRunnerBlock3,
        _ => CustomRunnerBlock1
    };

    /// <summary>Settings > Custom Runners shows a URL block only for added slots (or only <paramref name="only"/>, in the pop-up).</summary>
    private string? _customPopupSlot;   // set while a custom runner's settings pop-up shows its URL block

    private void UpdateCustomRunnerBlocks(string? only = null)
    {
        only ??= _customPopupSlot;
        var first = true;
        foreach (var id in CustomIds)
        {
            var show = only != null ? SameId(id, only) : _config.AddedCustomRunners.Contains(id, StringComparer.OrdinalIgnoreCase);
            var block = CustomBlock(id);
            block.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) continue;
            block.Margin = new Thickness(0, first ? 0 : 16, 0, 0);
            first = false;
        }
        if (only == null) CustomRunnerCard.Visibility = _config.AddedCustomRunners.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddCustomRunner_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var free = CustomIds.FirstOrDefault(id => !_config.AddedCustomRunners.Contains(id, StringComparer.OrdinalIgnoreCase));
        if (free == null || _profiles.FirstOrDefault(p => SameId(p.Id, free)) is not { } profile) return;

        var previousId = Selected?.Id ?? _config.SelectedRunnerId;
        _config.AddedCustomRunners.Add(free);
        _configService.Save(_config);
        RebuildLaunchList(free);
        _ = OnRunnerSelectionChangedAsync();   // the rebuild is silent; the new runner is now the selected one
        var kept = ShowRunnerSettingsPopup(profile, finishSetup: false, isNew: true);   // name and GitHub URL
        if (kept || !string.IsNullOrWhiteSpace(profile.GitUrl)) return;

        // Cancelled (or closed) without a URL: undo the add and go back to the runner that was selected before.
        var (box, status) = CustomUi(free);
        if (box != null) box.Text = "";
        if (status != null) status.Text = "";
        _config.AddedCustomRunners.RemoveAll(x => SameId(x, free));
        _configService.Save(_config);
        RebuildLaunchList(previousId);
        _ = OnRunnerSelectionChangedAsync();
    }

    /// <summary>Takes a Custom Runner off the list: clears its URL and name. Nothing on disk is deleted.</summary>
    private void RemoveCustomRunner(RunnerProfile profile)
    {
        var id = profile.Id;
        SetCustomUrl(id, "");
        profile.GitUrl = "";
        var (box, status) = CustomUi(id);
        if (box != null) box.Text = "";
        if (status != null) status.Text = "";

        _config.CustomRunnerNames.Remove(id);
        if (_defaultCustomNames.TryGetValue(id, out var defaultName)) profile.Name = defaultName;
        _config.AddedCustomRunners.RemoveAll(x => SameId(x, id));
        _config.FavoriteRunnerIds.RemoveAll(x => SameId(x, id));
        profile.IsFavorite = false;
        profile.HealthState = RunnerHealthState.NotInstalled;
        if (SameId(_config.OneClickRunnerId, id))
        {
            _config.OneClickRunnerId = "";
            _oneClickUpdateReady = false;
        }
        _configService.Save(_config);

        RebuildLaunchList(selectFirst: true);
        UpdateOneClickState();
        _ = OnRunnerSelectionChangedAsync();
    }

    // ---- Page runners: Darner, FoxHound, ReVIctory -----------------------------------------------------------------
    // Listed here as well as in the sidebar. Their own pages install, start and set them up: the Launch panel only
    // shows their state and calls those pages' handlers. CNF stays on its own page and is not listed.

    private readonly RunnerProfile _foxHoundItem = new() { Id = "foxhound", Name = "FoxHound", Notes = "Settings on its own page" };
    private readonly RunnerProfile _reVIctoryItem = new() { Id = "revictory", Name = "ReVIctory", Notes = "Settings on its own page" };

    /// <summary>Darner (its entry in Data\runners.json), FoxHound and ReVIctory, in the sidebar's order.</summary>
    private IEnumerable<RunnerProfile> PageRunners()
    {
        if (_profiles?.FirstOrDefault(IsNvidiaProfile) is { } darner) yield return darner;
        yield return _foxHoundItem;
        yield return _reVIctoryItem;
    }

    /// <summary>Installed: Darner / FoxHound / ReVIctory by their page's check, every other runner by its own check.</summary>
    private bool RunnerInstalled(RunnerProfile p) =>
        p.IsPageRunner ? PageRunnerInstalled(p) : _runners.IsInstalled(p);

    private bool PageRunnerInstalled(RunnerProfile p) =>
        IsNvidiaProfile(p) ? NvidiaInstalled : SameId(p.Id, "foxhound") ? FoxHoundInstalled : ReVIctoryInstalled;

    /// <summary>Downloading, checking or unpacking on its page.</summary>
    private bool PageRunnerBusy(RunnerProfile p) =>
        IsNvidiaProfile(p) ? _nvidiaBusy : SameId(p.Id, "foxhound") ? _foxBusy : _reviBusy;

    /// <summary>Darner and ReVIctory run inside the launcher (their log is on their page); FoxHound runs in its own window.</summary>
    private bool PageRunnerRunning(RunnerProfile p) =>
        IsNvidiaProfile(p) ? _nvidiaRunning : !SameId(p.Id, "foxhound") && _reviRunning;

    private (string Exe, string Tag) PageRunnerFiles(RunnerProfile p) =>
        IsNvidiaProfile(p) ? (NvidiaExe, _config.NvidiaTag)
        : SameId(p.Id, "foxhound") ? (FoxHoundExe, _config.FoxHoundTag)
        : (ReVIctoryExe, _config.ReVIctoryTag);

    private RadioButton PageRunnerNavButton(RunnerProfile p) =>
        IsNvidiaProfile(p) ? NvidiaNavButton : SameId(p.Id, "foxhound") ? FoxHoundNavButton : ReVIctoryNavButton;

    /// <summary>
    /// The page runners' cards follow their own installed check (green = installed, dark = not). Called when the list is
    /// built and whenever one of their pages updates its state (after an install, a delete, a start or a stop).
    /// </summary>
    private void SyncPageRunnerStates()
    {
        if (_config == null || _profiles == null) return;   // a page updated its state before the list exists
        foreach (var p in PageRunners())
            p.HealthState = PageRunnerInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
        if (Selected is { IsPageRunner: true }) UpdatePageRunnerUi();
    }

    /// <summary>
    /// Sets the panel's actions for the selected runner. A page runner gets Launch Game (or Install when it is not
    /// installed), Install / Update and Open page; Update Source, Build and GitHub belong to the git runners and are hidden.
    /// Called after every other button update, so it has the last word.
    /// </summary>
    private void UpdatePageRunnerUi()
    {
        if (PageRunnerOpenButton == null) return;
        var review = _config.ReviewBeforeBuild;
        if (Selected is not { IsPageRunner: true } page)
        {
            // Vodka and VIctory-Bogdy: ApplyActionButtons already set their Install / Build / Runtime buttons.
            // The generic lines below would overwrite them, so they stop here.
            if (RunnerService.IsChannelRunner(Selected))
            {
                PageRunnerOpenButton.Visibility = Visibility.Collapsed;
                PageRunnerCheckButton.Visibility = Visibility.Collapsed;
                PageRunnerReleasesButton.Visibility = Visibility.Collapsed;
                PageRunnerNoteText.Visibility = Visibility.Collapsed;
                RunnerGithubButton.Visibility = Visibility.Collapsed;
                VodkaGithubButton.Visibility = Visibility.Visible;
                VodkaCheckButton.Visibility = Visibility.Visible;
                VodkaCheckButton.IsEnabled = true;
                // Launch needs a built vodka.exe; until then it is the dark dock style, like Update Source.
                var built = Selected is { } current && _runners.IsInstalled(current);
                LaunchButton.IsEnabled = built && !Progress.IsIndeterminate;
                LaunchButton.Style = (Style)FindResource(built ? "PatriotRedButton" : "DockButton");
                PageRunnerEmptyState.Visibility = Visibility.Collapsed;
                PlacePageConsoles();
                SyncActionDock(LaunchActionDock);
                return;
            }
            VodkaCheckButton.Visibility = Visibility.Collapsed;
            UpdateSourceButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            InstallButton.Content = review ? "⚙  Build" : "Install / Update";
            InstallButton.Tag = review ? "\uE90F" : "\uE896";   // wrench for Build, download for Install / Update
            InstallButton.ToolTip = review ? "Build the source that is already downloaded. The source is not updated." : null;
            RunnerGithubButton.Visibility = Visibility.Visible;
            VodkaGithubButton.Visibility = Visibility.Collapsed;
            PageRunnerOpenButton.Visibility = Visibility.Collapsed;
            PageRunnerCheckButton.Visibility = Visibility.Collapsed;
            PageRunnerReleasesButton.Visibility = Visibility.Collapsed;
            PageRunnerNoteText.Visibility = Visibility.Collapsed;
            System.Windows.Data.BindingOperations.ClearBinding(RunnerColorLegendText, TextBlock.TextProperty);
            PageRunnerEmptyState.Visibility = Visibility.Collapsed;   // the normal runners' log is back
            PlacePageConsoles();
            VersionText.Visibility = Visibility.Visible;
            if (_launchCts == null) LaunchButton.Content = "▶  Launch Game";
            SyncActionDock(LaunchActionDock);
            return;
        }

        var installed = PageRunnerInstalled(page);
        var busy = PageRunnerBusy(page);
        var running = PageRunnerRunning(page);
        var (exe, tag) = PageRunnerFiles(page);
        var idle = !busy && !running && _launchCts == null;

        UpdateSourceButton.Visibility = Visibility.Collapsed;
        RunnerGithubButton.Visibility = Visibility.Collapsed;
        VodkaGithubButton.Visibility = Visibility.Collapsed;
        PageRunnerOpenButton.Visibility = Visibility.Visible;
        PageRunnerCheckButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        PageRunnerCheckButton.IsEnabled = idle;
        PageRunnerReleasesButton.Visibility = Visibility.Visible;
        // One status line: its page's own (installed path and release, update checks, downloads), shown live.
        PageRunnerNoteText.Visibility = Visibility.Collapsed;
        // Darner and ReVIctory run inside the launcher: while one runs, the primary button stops it.
        VodkaCheckButton.Visibility = Visibility.Collapsed;
        var stoppable = running && !SameId(page.Id, "foxhound");
        LaunchButton.Content = stoppable ? "■  Stop Game" : installed ? "▶  Launch Game" : "Install";
        LaunchButton.IsEnabled = idle || stoppable;
        InstallButton.Content = "Install / Update";
        InstallButton.Tag = "\uE896";
        InstallButton.ToolTip = null;
        InstallButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;   // not installed: the primary button installs
        InstallButton.IsEnabled = idle;

        // Its page fills that line in once the page has been shown; until then a short line of our own stands in.
        RunnerColorLegendText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text))
        {
            Source = PageRunnerStatusText(page),
            Converter = new FallbackText(Localizer.T(installed ? "Installed: {0}" : "Not installed yet. Click Install.").Replace("{0}", exe))
        });
        // Only a real version is worth a line; "not installed" is already said above and "unknown" says nothing.
        var hasVersion = installed && !string.IsNullOrWhiteSpace(tag);
        VersionText.Text = hasVersion ? "Emulator version: " + tag : "";
        VersionText.Visibility = hasVersion ? Visibility.Visible : Visibility.Collapsed;
        PageRunnerEmptyText.Text = string.Format(Localizer.T("Progress and logs for {0} are on its page."), page.Name);
        PlacePageConsoles();
        SyncActionDock(LaunchActionDock);
        if (running) SetStatus("Running...", ThemeBrushes.Get("Accent.Light"));
        else if (busy) SetStatus("Working...", ThemeBrushes.Get("Accent.Light"));
        else if (installed) SetStatus("Installed", ThemeBrushes.Get("Status.SuccessVivid"));
        else SetStatus("Not installed", ThemeBrushes.Get("Text.StatusIdle"));
    }

    /// <summary>
    /// Primary button of a page runner: Install when it is not installed, else start it. Install, Darner and ReVIctory
    /// switch to their page first: the install menu, the progress, the game's log and Stop are there. FoxHound opens
    /// its own window, so the Launch page stays.
    /// </summary>
    private void PageRunnerPrimary(RunnerProfile p)
    {
        if (!PageRunnerInstalled(p)) { PageRunnerInstall(p); return; }
        if (SameId(p.Id, "foxhound")) { FoxHoundOpen_Click(this, new RoutedEventArgs()); return; }
        // Darner and ReVIctory now show their console here, so the game starts (and stops) without leaving Launch.
        if (PageRunnerRunning(p))
        {
            if (IsNvidiaProfile(p)) NvidiaStop_Click(this, new RoutedEventArgs());
            else ReVIctoryStop_Click(this, new RoutedEventArgs());
            return;
        }
        if (IsNvidiaProfile(p)) NvidiaFramegen_Click(this, new RoutedEventArgs());
        else ReVIctoryPlay_Click(this, new RoutedEventArgs());
    }

    /// <summary>Install / Update of a page runner: its page's own Install (the menu with Install last and Install old).</summary>
    private void PageRunnerInstall(RunnerProfile p)
    {
        if (!RequireGamePaths()) return;   // the pages' handlers ask the same; checked here so the page does not open for nothing
        OpenPageRunnerPage(p);
        // The install menu opens under the page's Install button: wait until the page is laid out.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsNvidiaProfile(p)) NvidiaInstall_Click(this, new RoutedEventArgs());
            else if (SameId(p.Id, "foxhound")) FoxHoundInstall_Click(this, new RoutedEventArgs());
            else ReVIctoryInstall_Click(this, new RoutedEventArgs());
        });
    }

    private void OpenPageRunnerPage(RunnerProfile p) => PageRunnerNavButton(p).IsChecked = true;

    /// <summary>Shows the bound text, or the fallback while that text is still empty.</summary>
    private sealed class FallbackText(string fallback) : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) =>
            value is string s && s.Trim().Length > 0 ? s : fallback;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => System.Windows.Data.Binding.DoNothing;
    }

    private void NvidiaGameSettings_Click(object sender, RoutedEventArgs e)
    {
        LoadNvidiaSettings();
        ShowSettingsDialog(NvSettingsExpander, "Darner", "Game Settings");
    }

    private void FoxHoundSettings_Click(object sender, RoutedEventArgs e)
    {
        LoadFoxSettings();
        ShowSettingsDialog(FoxSettingsExpander, "FoxHound", "Settings");
    }

    /// <summary>Opens a page's settings in a pop-up, as CNF's Game Settings does: the expander's controls move into the
    /// window while it is open and go back when it closes, so their handlers and saving stay the same.</summary>
    private void ShowSettingsDialog(Expander host, string runner, string title)
    {
        if (host.Content is not UIElement content) return;
        host.Content = null;
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0), Content = content
        };
        var heading = new TextBlock
        {
            Text = title, FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Display"),
            FontSize = (double)FindResource("Type.Subtitle"), FontWeight = FontWeights.SemiBold, Foreground = Themed("Text.Heading")
        };
        var subtitle = new TextBlock
        {
            Text = runner, FontSize = (double)FindResource("Type.Small"), Foreground = Themed("Text.Muted"), Margin = new Thickness(0, 2, 0, 16)
        };
        var close = new Button { Content = "Close", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(22, 8, 22, 8), IsCancel = true };
        var win = NewDialog($"{runner}: {Localizer.T(title)}", 980, 800);
        win.MinWidth = 700;
        win.MinHeight = 460;
        var grid = new Grid { Margin = new Thickness(24, 20, 20, 20) };
        for (var i = 0; i < 4; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        grid.Children.Add(heading);
        Grid.SetRow(subtitle, 1); grid.Children.Add(subtitle);
        Grid.SetRow(scroller, 2); grid.Children.Add(scroller);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        bar.Children.Add(close);
        Grid.SetRow(bar, 3); grid.Children.Add(bar);
        win.Content = grid;
        close.Click += (_, _) => win.Close();
        win.Closed += (_, _) => { scroller.Content = null; host.Content = content; };
        win.ShowDialog();
    }

    /// <summary>The state pill on a runner page's banner (as on Launch and CNF): a short state, its colour in the dot.</summary>
    private static void SetPagePill(TextBlock pill, System.Windows.Shapes.Ellipse dot, System.Windows.Shapes.Ellipse lineDot,
                                    bool running, bool busy, bool installed)
    {
        var (text, key) = running ? ("Running...", "Accent.Light")
            : busy ? ("Working...", "Accent.Light")
            : installed ? ("Installed", "Status.SuccessVivid")
            : ("Not installed", "Text.StatusIdle");
        pill.Text = text;
        dot.Fill = lineDot.Fill = ThemeBrushes.Get(key);
    }

    /// <summary>A dock with none of its buttons showing would be an empty glass box: hide it then.</summary>
    /// <summary>Vodka / VIctory-Bogdy: checks the release or main against the installed source, and says what it found.</summary>
    private async void VodkaCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } profile || !RunnerService.IsChannelRunner(profile)) return;
        VodkaCheckButton.IsEnabled = false;
        try
        {
            profile.HealthState = await _runners.CheckHealthAsync(profile);
            if (VodkaSource.ReadState(RunnerService.SourceDir(profile)).Channel != VodkaSource.Stable)
            {
                Log($"{profile.Name}: Check for updates looks at the Stable release only. The installed source is not Stable.");
                return;
            }
            Log(profile.HealthState == RunnerHealthState.UpdateAvailable
                ? $"{profile.Name}: a newer version is available. Use Install ▾ to update."
                : $"{profile.Name}: no update.");
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
        }
        finally
        {
            VodkaCheckButton.IsEnabled = true;
            UpdateRunnerLegendAndButtons(profile);
        }
    }

    private static void SyncActionDock(Border dock)
    {
        var any = dock.Child is Panel panel && panel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible);
        dock.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private TextBlock PageRunnerStatusText(RunnerProfile p) =>
        IsNvidiaProfile(p) ? NvidiaStatusText : SameId(p.Id, "foxhound") ? FoxHoundStatusText : ReVIctoryStatusText;

    /// <summary>Check for updates on Launch: its page's own check (the answer shows in the status line under the name).</summary>
    private void PageRunnerCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsPageRunner: true } p) return;
        if (IsNvidiaProfile(p)) NvidiaCheck_Click(sender, e);
        else if (SameId(p.Id, "foxhound")) FoxHoundCheck_Click(sender, e);
        else ReVIctoryCheck_Click(sender, e);
    }

    /// <summary>Releases page on Launch: the same page its own page links to.</summary>
    private void PageRunnerReleases_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsPageRunner: true } p) return;
        if (SameId(p.Id, "foxhound")) { FoxHoundReleases_Click(sender, e); return; }
        if (!IsNvidiaProfile(p)) { ReVIctoryReleases_Click(sender, e); return; }
        NvidiaReleases_Click(sender, e);
    }

    /// <summary>Darner's releases page, like FoxHound's and ReVIctory's own Releases page links.</summary>
    private void NvidiaReleases_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo($"{NvidiaSite}/{NvidiaRepo}/releases") { UseShellExecute = true }); } catch { }
    }

    // ---- Page runner consoles on Launch --------------------------------------------------------------------------

    private Border? _nvidiaConsoleHome, _reviConsoleHome;

    /// <summary>
    /// Darner's and ReVIctory's console (their log and input line) lives on their page. While one of them is selected on
    /// Launch, the same console is moved into Launch's log area, and it goes back when the page itself is shown. It is the
    /// same control either way, so nothing about the log or the input changes: only where it is drawn.
    /// </summary>
    private void PlacePageConsoles()
    {
        if (PageRunnerConsoleHost == null || NvidiaConsole == null || ReVIctoryConsole == null) return;
        _nvidiaConsoleHome ??= NvidiaConsole.Parent as Border;
        _reviConsoleHome ??= ReVIctoryConsole.Parent as Border;
        if (_nvidiaConsoleHome == null || _reviConsoleHome == null) return;

        var onLaunch = LaunchView.Visibility == Visibility.Visible;
        var page = Selected is { IsPageRunner: true } sp ? sp : null;
        Grid? wanted = !onLaunch || page == null || SameId(page.Id, "foxhound") ? null
            : IsNvidiaProfile(page) ? NvidiaConsole : ReVIctoryConsole;

        void Home(Grid console, Border home)
        {
            if (ReferenceEquals(console, wanted) || !ReferenceEquals(console.Parent, PageRunnerConsoleHost)) return;
            PageRunnerConsoleHost.Child = null;
            home.Child = console;
        }
        Home(NvidiaConsole, _nvidiaConsoleHome);
        Home(ReVIctoryConsole, _reviConsoleHome);
        if (wanted != null && !ReferenceEquals(wanted.Parent, PageRunnerConsoleHost))
        {
            ((Border)wanted.Parent).Child = null;
            PageRunnerConsoleHost.Child = wanted;
        }

        PageRunnerConsoleHost.Visibility = wanted != null ? Visibility.Visible : Visibility.Collapsed;
        PageRunnerEmptyState.Visibility = onLaunch && page != null && wanted == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PageRunnerOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsPageRunner: true } p) OpenPageRunnerPage(p);
    }

    // ---- Favourites ----------------------------------------------------------------------------------------------

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // not a click on the card
        if (sender is not System.Windows.Controls.Button { Tag: RunnerProfile profile }) return;

        var nowFavorite = !_config.FavoriteRunnerIds.Contains(profile.Id, StringComparer.OrdinalIgnoreCase);
        _config.FavoriteRunnerIds.RemoveAll(x => SameId(x, profile.Id));
        if (nowFavorite) _config.FavoriteRunnerIds.Add(profile.Id);
        _configService.Save(_config);

        RebuildLaunchList();   // keeps the selection
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (RunnerBox.ItemContainerGenerator.ContainerFromItem(profile) is not DependencyObject container) return;
            if (FindByName<System.Windows.Controls.Button>(container, "StarButton") is not { } star) return;
            star.Focus();   // the card was rebuilt: keep keyboard and controller focus on its star
            if (nowFavorite) PopStar(star);
        });
    }

    /// <summary>A short scale pop on the star that was just filled (skipped when Windows animations are off).</summary>
    private static void PopStar(FrameworkElement star)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var scale = new ScaleTransform(1, 1);
        star.RenderTransformOrigin = new Point(0.5, 0.5);
        star.RenderTransform = scale;
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && fe.Name == name) return fe;
            if (FindByName<T>(child, name) is { } found) return found;
        }
        return null;
    }
}
