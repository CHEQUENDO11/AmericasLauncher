using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Release Notes page. The notes are still the embedded release-notes/*.md files, unchanged; this only
// reads them more carefully and draws them as a version timeline plus a reading pane:
//  - "Area: text" lines (and the ### headings of older notes) are grouped under their area,
//  - "Fixed:" / "New:" get their own coloured tag,
//  - [text](url) links, **bold** and `code` render as links, bold and code instead of raw markdown,
//  - a "Contributors" section is not shown (parsing stops at it).
public partial class MainWindow
{
    private sealed record ReleaseChange(string Text, List<string> Subs);
    private sealed record ReleaseGroup(string? Area, List<ReleaseChange> Changes);
    private sealed record ReleaseNote(string Tag, Version Version, List<ReleaseGroup> Groups, List<string> Contributors);

    private bool _releaseNotesLoaded;
    private List<ReleaseNote> _releaseNotes = new();

    private static readonly Regex AreaPrefix = new(@"^(?<area>[^:\[\]()`*]{1,34}):\s+(?<text>.+)$", RegexOptions.Compiled);
    private static readonly Regex InlineToken = new(@"\[(?<ltext>[^\]]+)\]\((?<url>https?://[^)\s]+)\)|\*\*(?<bold>.+?)\*\*|`(?<code>[^`]+)`", RegexOptions.Compiled);

    private void LoadReleaseNotes()
    {
        if (_releaseNotesLoaded) return;
        _releaseNotesLoaded = true;
        try
        {
            var asm = typeof(MainWindow).Assembly;
            _releaseNotes = asm.GetManifestResourceNames()
                .Where(n => n.StartsWith("relnotes/", StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                .Select(n =>
                {
                    var tag = System.IO.Path.GetFileNameWithoutExtension(n["relnotes/".Length..]);
                    Version.TryParse(tag.TrimStart('v', 'V'), out var v);
                    using var stream = asm.GetManifestResourceStream(n);
                    var text = stream == null ? "" : new StreamReader(stream).ReadToEnd();
                    return ParseReleaseNote(tag, v ?? new Version(0, 0), text);
                })
                .OrderByDescending(n => n.Version)
                .ToList();

            ReleaseVersionList.Items.Clear();
            var current = LauncherUpdateService.CurrentVersionString.TrimStart('v', 'V');
            for (int i = 0; i < _releaseNotes.Count; i++)
            {
                var note = _releaseNotes[i];
                var line = $"{note.Version.Major}.{note.Version.Minor}";
                if (i == 0 || line != $"{_releaseNotes[i - 1].Version.Major}.{_releaseNotes[i - 1].Version.Minor}")
                    ReleaseVersionList.Items.Add(TimelineHeader(line, _releaseNotes.Count(n => n.Version.Major == note.Version.Major && n.Version.Minor == note.Version.Minor), first: i == 0));
                // Version (and its tag) on the left, the number of changes, quiet, on the right.
                var row = new DockPanel { LastChildFill = true };
                int count = note.Groups.Sum(g => g.Changes.Count);
                var countText = new TextBlock
                {
                    Text = count.ToString(),
                    FontSize = (double)FindResource("Type.Caption"),
                    Foreground = ThemeBrushes.Get("Text.Tertiary"),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"{count} {Localizer.T(count == 1 ? "change" : "changes")}"
                };
                DockPanel.SetDock(countText, Dock.Right);
                row.Children.Add(countText);
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(new TextBlock { Text = note.Tag, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                if (i == 0) left.Children.Add(ReleaseTag(Localizer.T("Latest"), "Accent"));
                else if (note.Tag.TrimStart('v', 'V') == current) left.Children.Add(ReleaseTag(Localizer.T("Installed"), "Neutral"));
                row.Children.Add(left);
                var item = new ListBoxItem { Content = row, Tag = note };
                System.Windows.Automation.AutomationProperties.SetName(item, note.Tag);
                ReleaseVersionList.Items.Add(item);
            }
            if (ReleaseVersionList.Items.Count > 1) ReleaseVersionList.SelectedIndex = 1;
        }
        catch { /* release notes are optional */ }
    }

    private void ReleaseVersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReleaseVersionList.SelectedItem is ListBoxItem { Tag: ReleaseNote note })
        {
            RenderRelease(note, ReferenceEquals(note, _releaseNotes.FirstOrDefault()));
            ReleaseReader.ScrollToTop();
            if (SystemParameters.ClientAreaAnimation)
            {
                // A short rise-and-fade so switching versions reads as a page turn, not a flicker.
                var shift = new TranslateTransform(0, 8);
                ReleaseReaderContent.RenderTransform = shift;
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                var time = TimeSpan.FromMilliseconds(200);
                ReleaseReaderContent.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time) { EasingFunction = ease });
                shift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(8, 0, time) { EasingFunction = ease });
            }
        }
    }

    private static ReleaseNote ParseReleaseNote(string tag, Version version, string text)
    {
        var groups = new List<ReleaseGroup>();
        var contributors = new List<string>();
        string? headingArea = null;
        bool inContributors = false;
        ReleaseChange? last = null;

        ReleaseGroup GroupFor(string? area)
        {
            var g = groups.FirstOrDefault(x => string.Equals(x.Area, area, StringComparison.OrdinalIgnoreCase));
            if (g == null) { g = new ReleaseGroup(area, new List<ReleaseChange>()); groups.Add(g); }
            return g;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            // The Contributors section is not shown in the launcher: it is the last part of a note, so stop there.
            var key = trimmed.TrimStart('#', ' ').TrimEnd(':', ' ', '*');
            if (key.Equals("Contributors", StringComparison.OrdinalIgnoreCase) || key.Equals("Contributor", StringComparison.OrdinalIgnoreCase)) break;
            if (trimmed.StartsWith("Installation:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Disclaimer:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("What's new", StringComparison.OrdinalIgnoreCase)) continue;

            if (trimmed.StartsWith('#'))
            {
                var heading = CleanHeading(trimmed.TrimStart('#'));
                inContributors = heading.StartsWith("Contributor", StringComparison.OrdinalIgnoreCase);
                if (heading.Contains("What's New", StringComparison.OrdinalIgnoreCase)) { headingArea = null; continue; }
                headingArea = inContributors || heading.Length == 0 ? null : heading;
                last = null;
                continue;
            }

            int indent = line.Length - line.TrimStart().Length;
            bool bullet = trimmed.StartsWith("- ") || trimmed.StartsWith("* ");
            var body = bullet ? trimmed[2..].Trim() : trimmed;

            if (inContributors) { if (bullet) contributors.Add(body); continue; }

            if (bullet && indent >= 2 && last != null) { last.Subs.Add(body); continue; }

            string? area = headingArea;
            var m = AreaPrefix.Match(body);
            if (m.Success && !m.Groups["area"].Value.Contains("http", StringComparison.OrdinalIgnoreCase))
            {
                area = m.Groups["area"].Value.Trim();
                body = m.Groups["text"].Value.Trim();
                if (body.Length > 0) body = char.ToUpperInvariant(body[0]) + body[1..];
            }
            area = NormaliseArea(area);
            last = new ReleaseChange(body, new List<string>());
            GroupFor(area).Changes.Add(last);
        }

        // Fixes and new features lead; then the areas in the order the note mentions them; loose lines last.
        int Rank(ReleaseGroup g) => g.Area == "New" ? 0 : g.Area == "Fix" ? 2 : g.Area == null ? 3 : 1;
        var ordered = groups.Select((g, i) => (g, i)).OrderBy(x => Rank(x.g)).ThenBy(x => x.i).Select(x => x.g).ToList();
        return new ReleaseNote(tag, version, ordered, contributors);
    }

    private static string? NormaliseArea(string? area)
    {
        if (string.IsNullOrWhiteSpace(area)) return null;
        var a = area.Trim();
        if (Regex.IsMatch(a, @"^(fix|fixed|fixes|bug ?fix(es)?)$", RegexOptions.IgnoreCase)) return "Fix";
        if (Regex.IsMatch(a, @"^new$", RegexOptions.IgnoreCase)) return "New";
        return a;
    }

    // "### 🏠 Home (Coming Soon)" -> "Home (Coming Soon)": emoji and symbols at the start are dropped.
    private static string CleanHeading(string heading)
    {
        var h = heading.Replace("**", "").Trim();
        int i = 0;
        while (i < h.Length && !char.IsLetterOrDigit(h[i])) i++;
        return h[i..].Trim();
    }

    private void RenderRelease(ReleaseNote note, bool latest)
    {
        ReleaseReaderContent.Children.Clear();

        // Header: the version, big, with its tags; then a one-line map of what the release touches.
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new TextBlock
        {
            Text = note.Tag,
            FontFamily = (FontFamily)FindResource("Font.Display"),
            FontSize = (double)FindResource("Type.Display"),
            FontWeight = FontWeights.Bold,
            Foreground = ThemeBrushes.Get("Text.Heading"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (latest) header.Children.Add(ReleaseTag(Localizer.T("Latest"), "Accent", 12));
        if (note.Tag.TrimStart('v', 'V') == LauncherUpdateService.CurrentVersionString.TrimStart('v', 'V'))
            header.Children.Add(ReleaseTag(Localizer.T("Installed"), "Neutral", 12));
        ReleaseReaderContent.Children.Add(header);

        int total = note.Groups.Sum(g => g.Changes.Count);
        int fixes = note.Groups.Where(g => g.Area == "Fix").Sum(g => g.Changes.Count);
        int areas = note.Groups.Count(g => g.Area is not null and not "Fix" and not "New");
        var summary = $"{total} {Localizer.T(total == 1 ? "change" : "changes")}";
        if (areas > 1) summary += $"  ·  {areas} {Localizer.T("areas")}";
        if (fixes > 0) summary += $"  ·  {fixes} {Localizer.T(fixes == 1 ? "fix" : "fixes")}";
        ReleaseReaderContent.Children.Add(new TextBlock
        {
            Text = summary,
            FontSize = (double)FindResource("Type.Small"),
            Foreground = ThemeBrushes.Get("Text.Tertiary"),
            Margin = new Thickness(0, 6, 0, 24)
        });

        // A hairline closes the header; the body starts below it.
        ReleaseReaderContent.Children.Add(new Border { Height = 1, Background = ThemeBrushes.Get("Border.Divider"), Margin = new Thickness(0, 0, 0, 8) });

        // Body: one block per area. The area sits in a fixed left column, its changes stack beside it,
        // each with a small bullet so several changes in one area read as separate items.
        for (int gi = 0; gi < note.Groups.Count; gi++)
        {
            var g = note.Groups[gi];
            var block = new Grid();
            block.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
            block.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var frame = new Border
            {
                BorderBrush = ThemeBrushes.Get("Border.Subtle"),
                BorderThickness = new Thickness(0, gi == 0 ? 0 : 1, 0, 0),
                Padding = new Thickness(0, 18, 0, 8),
                Child = block
            };

            var (labelBrush, labelText, marked) = g.Area switch
            {
                "Fix" => ("Status.SuccessText", Localizer.T("Fix"), true),
                "New" => ("Accent.Light", Localizer.T("New"), true),
                null => ("Text.Tertiary", Localizer.T("General"), false),
                _ => ("Text.Heading", g.Area, false)
            };
            var label = new DockPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Top };
            if (marked)
            {
                var mark = new Ellipse { Width = 6, Height = 6, Fill = ThemeBrushes.Get(labelBrush), Margin = new Thickness(0, 8, 8, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(mark, Dock.Left);
                label.Children.Add(mark);
            }
            label.Children.Add(new TextBlock
            {
                Text = labelText,
                FontSize = 13,
                LineHeight = 22,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeBrushes.Get(labelBrush)
            });
            block.Children.Add(label);

            var lines = new StackPanel();
            Grid.SetColumn(lines, 1);
            foreach (var c in g.Changes)
            {
                var item = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                item.Children.Add(new Ellipse
                {
                    Width = 4, Height = 4, Fill = ThemeBrushes.Get("Text.Tertiary"),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 10, 0, 0)
                });
                var col = new StackPanel();
                Grid.SetColumn(col, 1);
                col.Children.Add(ReleaseText(c.Text, 14, "Text.Body"));
                foreach (var sub in c.Subs)
                {
                    var subRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                    subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                    subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    subRow.Children.Add(new Border
                    {
                        Width = 7, Height = 1, Background = ThemeBrushes.Get("Text.Tertiary"),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0)
                    });
                    var st = ReleaseText(sub, 13, "Text.Secondary");
                    Grid.SetColumn(st, 1);
                    subRow.Children.Add(st);
                    col.Children.Add(subRow);
                }
                item.Children.Add(col);
                lines.Children.Add(item);
            }
            block.Children.Add(lines);
            ReleaseReaderContent.Children.Add(frame);
        }

        // Contributors: one pill each, under a quiet heading.
        if (note.Contributors.Count > 0)
        {
            var foot = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            foot.Children.Add(new Border { Height = 1, Background = ThemeBrushes.Get("Border.Subtle"), Margin = new Thickness(0, 0, 0, 18) });
            foot.Children.Add(new TextBlock
            {
                Text = Localizer.T("Contributors"),
                FontSize = (double)FindResource("Type.Small"),
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrushes.Get("Text.Tertiary"),
                Margin = new Thickness(0, 0, 0, 10)
            });
            var pills = new WrapPanel();
            foreach (var c in note.Contributors)
            {
                var t = ReleaseText(c, 13, "Text.Secondary");
                t.LineHeight = double.NaN;
                pills.Children.Add(new Border
                {
                    Background = ThemeBrushes.Get("Surface.Elevated"),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(12, 5, 12, 6),
                    Margin = new Thickness(0, 0, 8, 8),
                    Child = t
                });
            }
            foot.Children.Add(pills);
            ReleaseReaderContent.Children.Add(foot);
        }

        // Step to the neighbouring releases without going back to the timeline.
        int index = _releaseNotes.IndexOf(note);
        var nav = new Grid { Margin = new Thickness(0, 28, 0, 0) };
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (index > 0) nav.Children.Add(ReleaseStep(_releaseNotes[index - 1], newer: true));
        if (index >= 0 && index < _releaseNotes.Count - 1)
        {
            var older = ReleaseStep(_releaseNotes[index + 1], newer: false);
            Grid.SetColumn(older, 1);
            nav.Children.Add(older);
        }
        ReleaseReaderContent.Children.Add(nav);
    }

    private Button ReleaseStep(ReleaseNote target, bool newer)
    {
        var caption = new TextBlock
        {
            Text = Localizer.T(newer ? "Newer" : "Older"),
            FontSize = (double)FindResource("Type.Caption"),
            Foreground = ThemeBrushes.Get("Text.Tertiary"),
            HorizontalAlignment = newer ? HorizontalAlignment.Left : HorizontalAlignment.Right
        };
        var title = new TextBlock
        {
            Text = newer ? "\u2190  " + target.Tag : target.Tag + "  \u2192",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrushes.Get("Text.Primary"),
            HorizontalAlignment = newer ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var content = new StackPanel();
        content.Children.Add(caption);
        content.Children.Add(title);
        var button = new Button
        {
            Style = (Style)FindResource("SecondaryButton"),
            Content = content,
            Height = double.NaN,
            Padding = new Thickness(16, 10, 16, 10),
            MinWidth = 150,
            HorizontalAlignment = newer ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            HorizontalContentAlignment = newer ? HorizontalAlignment.Left : HorizontalAlignment.Right
        };
        System.Windows.Automation.AutomationProperties.SetName(button, Localizer.T(newer ? "Newer" : "Older") + " " + target.Tag);
        button.Click += (_, _) =>
        {
            var item = ReleaseVersionList.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, target));
            if (item == null) return;
            ReleaseVersionList.SelectedItem = item;
            ReleaseVersionList.ScrollIntoView(item);
        };
        return button;
    }

    // Group heading between version lines, styled like the sidebar's category labels so it never reads as a
    // clickable version: small grey caption, a hairline running out to the right, and only a faint tick on the thread.
    private static ListBoxItem TimelineHeader(string line, int releases, bool first)
    {
        var tick = new FrameworkElementFactory(typeof(Border));
        tick.SetValue(FrameworkElement.WidthProperty, 5.0);
        tick.SetValue(FrameworkElement.HeightProperty, 1.0);
        tick.SetValue(Border.BackgroundProperty, ThemeBrushes.Get("Border.Strong"));
        tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        tick.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
        tick.SetValue(FrameworkElement.MarginProperty, new Thickness(13, 0, 0, 10));

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextProperty, $"{line}  ·  {releases} {Localizer.T(releases == 1 ? "release" : "releases")}");
        label.SetValue(TextBlock.FontSizeProperty, 11.0);
        label.SetValue(TextBlock.ForegroundProperty, ThemeBrushes.Get("Text.Tertiary"));
        label.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetValue(DockPanel.DockProperty, Dock.Left);

        var rule = new FrameworkElementFactory(typeof(Border));
        rule.SetValue(FrameworkElement.HeightProperty, 1.0);
        rule.SetValue(Border.BackgroundProperty, ThemeBrushes.Get("Border.Divider"));
        rule.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        rule.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 1, 0, 0));

        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
        row.SetValue(FrameworkElement.MarginProperty, new Thickness(38, 0, 8, 4));
        row.AppendChild(label);
        row.AppendChild(rule);

        var root = new FrameworkElementFactory(typeof(Grid));
        root.AppendChild(tick);
        root.AppendChild(row);
        return new ListBoxItem
        {
            Template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = root },
            Height = first ? 24 : 42,
            Focusable = false,
            IsHitTestVisible = false
        };
    }

    private Border ReleaseTag(string text, string kind, double left = 8) => new()
    {
        Background = kind == "Accent" ? (Brush)new BrushConverter().ConvertFromString("#2626BBFF")! : ThemeBrushes.Get("Surface.Elevated"),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 2),
        Margin = new Thickness(left, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = (double)FindResource("Type.Caption"),
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrushes.Get(kind == "Accent" ? "Accent.Light" : "Text.Secondary")
        }
    };

    // One line of note text with its markdown turned into real inlines.
    private TextBlock ReleaseText(string text, double size, string brush)
    {
        var tb = new TextBlock
        {
            FontSize = size,
            LineHeight = size + 8,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrushes.Get(brush)
        };
        int at = 0;
        foreach (Match m in InlineToken.Matches(text))
        {
            if (m.Index > at) tb.Inlines.Add(new Run(text[at..m.Index]));
            if (m.Groups["url"].Success)
            {
                var link = new Hyperlink(new Run(m.Groups["ltext"].Value))
                {
                    NavigateUri = new Uri(m.Groups["url"].Value),
                    Foreground = ThemeBrushes.Get("Text.LinkSoft"),
                    TextDecorations = null,
                    ToolTip = m.Groups["url"].Value
                };
                link.RequestNavigate += (_, e) =>
                {
                    try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                };
                link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
                link.MouseLeave += (_, _) => link.TextDecorations = null;
                tb.Inlines.Add(link);
            }
            else if (m.Groups["bold"].Success)
                tb.Inlines.Add(new Bold(new Run(m.Groups["bold"].Value)) { Foreground = ThemeBrushes.Get("Text.Primary") });
            else
                tb.Inlines.Add(new Run(" " + m.Groups["code"].Value + " ")
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = size - 1,
                    Background = ThemeBrushes.Get("Surface.Elevated"),
                    Foreground = ThemeBrushes.Get("Text.Primary")
                });
            at = m.Index + m.Length;
        }
        if (at < text.Length) tb.Inlines.Add(new Run(text[at..]));
        return tb;
    }
}
