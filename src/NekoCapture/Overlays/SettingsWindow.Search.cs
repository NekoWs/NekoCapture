using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>本地双语设置搜索、近义词匹配与定位反馈。</summary>
public sealed partial class SettingsWindow
{
    private sealed record SettingsSearchItem(string Page, Str Title, string SearchTitle, string[] Aliases,
        string Location, string SearchLocation, string? ItemId = null, string? Display = null);
    private readonly List<SettingsSearchItem> _settingsSearchIndex = new();
    private bool _settingsSearchSync;
    private IDisposable? _settingsSearchPause;
    private string? _settingsSearchReturn;
    private string _settingsSearchResultSignature = "";
    private bool SettingsSearchActive => !string.IsNullOrWhiteSpace(_settingsSearchBox?.Text);

    private FrameworkElement BuildSettingsSearchBox()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Fluent.Vector("search", 14, Theme.TextDimBrush); icon.Margin = new Thickness(0, 0, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(icon);
        var field = new Grid { ClipToBounds = true, Margin = new Thickness(0, 0, 3, 0) }; Grid.SetColumn(field, 1); grid.Children.Add(field);
        _settingsSearchBox = Fluent.Ui(new TextBox { Background = Brushes.Transparent, Foreground = Theme.TextBrush,
            CaretBrush = Theme.TextBrush, SelectionBrush = Theme.AccentBrush, SelectionOpacity = 0.3, SelectionTextBrush = Theme.TextBrush,
            BorderThickness = new Thickness(0), FontSize = 12, Padding = new Thickness(0, 3, 0, 3), VerticalContentAlignment = VerticalAlignment.Center });
        InputMethod.SetIsInputMethodEnabled(_settingsSearchBox, true);
        TrackSettingsComposition(_settingsSearchBox);
        System.Windows.Automation.AutomationProperties.SetName(_settingsSearchBox, Loc.T(K.SettingsNavigation.Search));
        var placeholder = new TextBlock { Text = Loc.T(K.SettingsNavigation.Search), Foreground = Theme.TextDimBrush,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        field.Children.Add(_settingsSearchBox); field.Children.Add(placeholder);
        var clear = AboutButton(K.SettingsNavigation.ClearSearch); clear.Content = Fluent.Vector("close", 11, Theme.TextDimBrush);
        clear.Padding = new Thickness(4); clear.ToolTip = Loc.T(K.SettingsNavigation.ClearSearch);
        System.Windows.Automation.AutomationProperties.SetName(clear, Loc.T(K.SettingsNavigation.ClearSearch));
        var clearHost = new Border { Child = clear, ClipToBounds = true, Width = 0, Opacity = 0, Visibility = Visibility.Collapsed };
        Grid.SetColumn(clearHost, 2); grid.Children.Add(clearHost);
        var frame = new Border { Child = grid, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 6, 6), Margin = new Thickness(0, 12, 0, 12), Tag = "settings-search-field",
            ToolTip = Loc.T(K.SettingsNavigation.SearchShortcut) };
        var showTextActions = WireSettingsSearchMotion(frame, icon, placeholder, clearHost);
        frame.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!SettingsInputContains(clear, e.OriginalSource as DependencyObject)) _settingsSearchBox.Focus();
        };
        clear.Click += (_, _) => { _settingsSearchBox.Clear(); _settingsSearchBox.Focus(); };
        void ReleaseSearchKeys()
        {
            _settingsSearchPause?.Dispose();
            _settingsSearchPause = null;
        }
        frame.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (frame.IsKeyboardFocusWithin) _settingsSearchPause ??= HotkeyManager.PauseForInput();
            else ReleaseSearchKeys();
        };
        Closed += (_, _) => ReleaseSearchKeys();
        _settingsSearchBox.TextChanged += (_, _) =>
        {
            showTextActions(_settingsSearchBox.Text.Length > 0);
            if (!_settingsSearchSync) RenderSettingsSearch();
        };
        _settingsSearchBox.PreviewKeyDown += (_, e) =>
        {
            if (SettingsCompositionOwnsKey(e)) return;
            if (e.Key == Key.Escape)
            {
                if (!e.IsRepeat)
                {
                    if (_settingsSearchBox.Text.Length > 0) _settingsSearchBox.Clear();
                    else _settingsHeader.Focus();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SettingsSearchActive)
            {
                var item = FindSettingsMatches().FirstOrDefault();
                if (item != null) OpenSettingsSearchResult(item);
                e.Handled = true;
            }
            else if (e.Key == Key.Down && SettingsSearchActive && e.KeyboardDevice.Modifiers == ModifierKeys.None)
            {
                FocusSearchRow(0);
                e.Handled = true;
            }
        };
        return frame;
    }

    /// <summary>查找搜索列表中要聚焦的项目，第一项上方回到查询框。</summary>
    /// <param name="index">从零开始的结果索引，负值表示查询框。</param>
    /// <returns>可用的输入或结果控件，搜索未显示、越过末尾或结果为空时返回空。</returns>
    internal Control? SearchTarget(int index)
    {
        if (_displayedSettingsBody is not { Tag: "search" } results) return null;
        if (index < 0) return _settingsSearchBox;
        return index < results.Children.Count ? results.Children[index] as Button : null;
    }

    void FocusSearchRow(int index)
    {
        if (SearchTarget(index) is not { } target) return;
        target.Focus();
        if (target == _settingsSearchBox)
        {
            _settingsSearchBox.CaretIndex = _settingsSearchBox.Text.Length;
        }
        else target.BringIntoView();
    }

    private void ClearSettingsSearchText()
    {
        _settingsSearchSync = true;
        try { _settingsSearchBox?.Clear(); }
        finally { _settingsSearchSync = false; }
    }

    private static string NormalizeSettingsQuery(string text)
        => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private IEnumerable<SettingsSearchItem> FindSettingsMatches()
    {
        string raw = FoldFullWidth(_settingsSearchBox.Text.Trim());
        foreach (string verb in K.SettingsNavigation.SearchVerbs.Zh.Split(' '))
            if (raw.StartsWith(verb, StringComparison.Ordinal) && raw.Length > verb.Length)
            { raw = raw[verb.Length..].TrimStart(); break; }
        foreach (string verb in K.SettingsNavigation.SearchVerbs.En.Split('|'))
            if (raw.StartsWith(verb + " ", StringComparison.OrdinalIgnoreCase))
            { raw = raw[verb.Length..].TrimStart(); break; }
        string[] queries = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeSettingsQuery).Where(q => q.Length > 0).ToArray();
        if (queries.Length == 0) return Array.Empty<SettingsSearchItem>();
        int Score(SettingsSearchItem item)
        {
            int total = 0;
            foreach (string query in queries)
            {
                if (item.SearchTitle.Contains(query, StringComparison.Ordinal)) total += 100;
                else if (item.Aliases.Any(alias => alias.Contains(query, StringComparison.Ordinal)))
                    total += item.Page == "flow" && queries.Length > 1 ? 100 : 70;
                else if (item.SearchLocation.Contains(query, StringComparison.Ordinal)) total += 25;
                else return 0;
            }
            return total;
        }
        return _settingsSearchIndex.Concat(_workflowSearch).Select(item => (Item: item, Score: Score(item))).Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.Item.Page == "flow" && (queries.Length > 1 || queries[0].Length > 3))
            .Select(item => item.Item).DistinctBy(item => (item.Page, item.Title.Id, item.ItemId)).Take(60);
    }

    private void RenderSettingsSearch()
    {
        if (!SettingsSearchActive)
        {
            if (_currentSettingsPage == "search") NavigateSettings(_settingsSearchReturn ?? "overview", true);
            return;
        }
        bool entering = _currentSettingsPage != "search";
        if (entering)
        {
            _settingsSearchReturn = _currentSettingsPage;
            BuildWorkflowSearch();
            SaveSettingsScroll();
            CloseSettingsPopups();
            _settingsPages["search"] = new("search", null, "search", K.SettingsNavigation.Search, Str.Empty, "search", _cat, _ => { });
        }
        var body = GetSettingsBody("search");
        var matches = FindSettingsMatches().ToArray();
        string signature = string.Join("|", matches.Select(item => item.Page + ":" + item.Title.Id + ":" + item.ItemId));
        if (!entering && signature == _settingsSearchResultSignature) return;
        _settingsSearchResultSignature = signature;
        body.Children.Clear();
        foreach (var item in matches)
        {
            var page = _settingsPages[item.Page];
            var result = SettingsEntry(item.Display ?? Loc.T(item.Title), item.Location, page.Icon, () => OpenSettingsSearchResult(item));
            if (item.Page == "new-behavior") result.Tag = "search:template:" + item.Title.Id;
            else if (item.ItemId != null) result.Tag = "search:" + item.Page + ":" + item.ItemId;
            int index = body.Children.Count;
            result.PreviewKeyDown += (_, e) =>
            {
                if (e.KeyboardDevice.Modifiers != ModifierKeys.None || e.Key is not (Key.Up or Key.Down)) return;
                FocusSearchRow(index + (e.Key == Key.Up ? -1 : 1));
                e.Handled = true;
            };
            body.Children.Add(result);
        }
        if (matches.Length == 0)
        {
            body.Children.Add(SectionHeader(Loc.T(K.SettingsNavigation.NoResults)));
            body.Children.Add(UiNote(Loc.T(K.SettingsNavigation.TryAnother)));
        }
        if (!entering)
        {
            if (body.IsVisible) _settingsScroller.ScrollToTop();
            return;
        }
        _currentSettingsPage = "search";
        PaintSettingsNavigation();
        SwitchSettingsPage(_settingsPages["search"], true, () => body);
    }

    private void OpenSettingsSearchResult(SettingsSearchItem item)
    {
        if (item.Title == K.Behaviors.Templates)
        {
            AddSettingsBehavior();
            return;
        }
        if (item.ItemId != null)
        {
            if (item.Page == "behaviors") OpenSettingsFlow(item.ItemId);
            else if (_settings.Current.Gestures.Bindings.FirstOrDefault(binding => binding.Id == item.ItemId) is { } binding)
            {
                if (item.Page == "flow") OpenCaptureBranch(binding);
                else OpenSettingsBinding(binding);
            }
            _settingsHeader.Focus();
            return;
        }
        if (item.Page == "new-behavior")
        {
            _flowReturnPage = "behaviors";
            _settingsScroll.Remove(item.Page);
        }
        NavigateSettings(item.Page, true, body =>
        {
            string title = Loc.T(item.Title);
            TextBlock? Find(DependencyObject node)
            {
                if (node is UIElement { IsVisible: false }) return null;
                if (node is TextBlock text && text.Text == title) return text;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (Find(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
                return null;
            }
            if (Find(body) is not { } label) return;
            label.BringIntoView();
            var foreground = label.Foreground;
            var brush = new SolidColorBrush(Theme.Accent); label.Foreground = brush;
            var fade = new ColorAnimation(Theme.Accent, (foreground as SolidColorBrush)?.Color ?? Theme.Text,
                TimeSpan.FromMilliseconds(Fluent.Motion.StateMs * 5))
                { EasingFunction = Fluent.Motion.ElegantEase() };
            fade.Completed += (_, _) => { if (ReferenceEquals(label.Foreground, brush)) label.Foreground = foreground; };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        });
        _settingsHeader.Focus();
    }
}
