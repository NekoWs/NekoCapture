using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>触发页的总开关、按键与托盘配置列表及下级设置入口。</summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>快捷键行的容器，重建时清空重铺。</summary>
    StackPanel? _hotList;

    /// <summary>按绑定标识查找详情页的录入框。</summary>
    readonly Dictionary<string, ChordCaptureBox> _hotBoxes = new();


    /// <summary>每行重画「撞车」描边的回调：改组合键、改触发、增删条目之后都要重新比一遍。</summary>
    readonly List<Action> _hotClashSync = new();
    private Dictionary<string, GestureBindingDto> _triggerConflicts = new();

    private void RefreshTriggerState()
    {
        _triggerConflicts = _settings.Current.Gestures.ConflictOwners();
        foreach (var repaint in _hotClashSync) repaint();
    }

    /// <summary>装配触发总开关、有序配置列表和下级设置入口。</summary>
    /// <param name="panel">快捷键概要与下级入口的容器。</param>
    void BuildHotkeys(StackPanel panel)
    {
        var enabled = new StackPanel();
        enabled.Children.Add(ToggleRow("keyboard", Loc.T(K.Hotkeys.EnableHotkeys), Loc.T(K.Hotkeys.OffStepsTheWholeHotkey),
            _settings.Current.Gestures.Enabled, value =>
            {
                _settings.Mutate(s => s.Gestures.Enabled = value);
                AppHost.Current.InstallHotkeys();
                RefreshTriggerState();
            }));
        enabled.Children.Add(ToggleRow("speed", Loc.T(K.Hotkeys.Boost), Loc.T(K.Hotkeys.BoostHint),
            _settings.Current.HotkeyBoost, value => _settings.Mutate(s => s.HotkeyBoost = value)));
        Cardify(enabled); panel.Children.Add(enabled);
        var guide = WorkflowNote(Loc.T(K.Behaviors.LinkHint));
        guide.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(guide);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, SettingsCardGap) };
        var add = TriggerAddButton(K.Hotkeys.AddAHotkey, "settings-add-trigger", AddHotkey, primary: true);
        add.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(add);
        var addOcr = TriggerAddButton(K.Hotkeys.OcrCopyShortcut, "settings-add-ocr-copy", AddOcrCopyHotkey);
        addOcr.IsEnabled = _settings.Current.Gestures.CanAddOcrCopyShortcut;
        addOcr.ToolTip = Loc.T(K.Actions.OcrCopyAllDesc);
        addOcr.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(addOcr, Dock.Right);
        bar.Children.Add(addOcr);
        var title = WorkflowHeading(Loc.T(K.SettingsNavigation.KeyboardTriggers));
        title.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(title);
        panel.Children.Add(bar);

        _hotRecovery = new StackPanel();
        panel.Children.Add(_hotRecovery);
        ShowTriggerRecovery();
        _hotList = new StackPanel();
        panel.Children.Add(_hotList);
        RebuildHotkeys();
    }

    /// <summary>按配置顺序更新按键触发列表及空状态。</summary>
    void RebuildHotkeys()
    {
        if (_hotList == null) return;
        ShowTriggerRecovery();
        _hotList.Children.Clear();
        _hotRows.Clear();
        _hotBoxes.Clear();
        _hotClashSync.Clear();
        _triggerConflicts = _settings.Current.Gestures.ConflictOwners();
        foreach (var b in _settings.Current.Gestures.Bindings.Where(item => item.Source == TriggerSources.Keyboard))
            _hotList.Children.Add(BuildHotkeyOverviewEntry(b));
        ShowEmptyHotkeyList();
        RefreshSettingsBindingDetail();
    }

    void ShowEmptyHotkeyList()
    {
        if (_hotList is { Children.Count: 0 }) _hotList.Children.Add(WorkflowHeading(Loc.T(K.Hotkeys.NoKeyboardTriggers)));
    }

    /// <summary>追加一条待连接行为的快捷键，详情就绪后进入录键态。</summary>
    void AddHotkey()
    {
        var b = new GestureBindingDto
        {
            Id = "user." + Guid.NewGuid().ToString("N")[..8],
            Chord = "",
            Trigger = "Chord",
        };
        _settings.Mutate(s => s.Gestures.Bindings.Add(b));
        ShowAddedHotkey(b);
    }

    void AddOcrCopyHotkey()
    {
        if (!_settings.Current.Gestures.CanAddOcrCopyShortcut) return;
        GestureBindingDto? binding = null;
        _settings.Mutate(s => binding = s.Gestures.AddOcrCopyShortcut());
        if (binding != null) ShowAddedHotkey(binding);
    }

    void ShowAddedHotkey(GestureBindingDto b)
    {
        AppHost.Current.InstallHotkeys();
        OpenShortcutCapture(b);
    }

    void OpenShortcutCapture(GestureBindingDto b)
    {
        _settingsScroll.Remove("binding:" + b.Id);
        OpenSettingsBinding(b, _ =>
        {
            if (IsActive && _hotBoxes.TryGetValue(b.Id, out var box) && box.IsVisible) box.BeginCapture();
        });
    }

    /// <summary>装配详情页录入框，录键期间暂停全局触发匹配。</summary>
    /// <param name="b">这条绑定。</param>
    /// <returns>已接好事件的录入框。</returns>
    ChordCaptureBox NewChordBox(GestureBindingDto b)
    {
        var box = new ChordCaptureBox
        {
            Chord = b.Chord,
            EmptyHint = Loc.T(K.Hotkeys.ClickThenPressAKey),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(10, 0, 0, 0),
        };
        box.Picked += chord => { b.Chord = chord; CommitHotkeys(); };
        return box;
    }

    /// <summary>呈现触发方式及相关的时长选项。</summary>
    /// <param name="b">绑定。</param>
    /// <returns>正文容器。</returns>
    StackPanel KeyboardTriggerOptions(GestureBindingDto b)
    {
        var rows = new StackPanel { Margin = new Thickness(0, 3, 0, 0) };
        var timing = new StackPanel();
        string TimingKind() => b.Trigger switch
        {
            "Tap" or "Hold" or "HoldRelease" or "LongPress" => "hold",
            "Click" or "DoubleClick" or "TripleClick" => "click",
            _ => "",
        };
        string timingKind = TimingKind();
        void RenderTiming()
        {
            timing.Children.Clear();
            if (timingKind == "hold")
                timing.Children.Add(GestureTimingRow(K.Behaviors.HoldMs, b.LongPressMs, 100, 5000, value =>
                {
                    var chord = b.ToBinding()?.Chord;
                    foreach (var peer in _settings.Current.Gestures.Bindings.Where(x => x.ToBinding()?.Chord.Equals(chord) == true))
                        peer.LongPressMs = value;
                    b.LongPressMs = value; CommitHotkeys();
                }));
            if (timingKind == "click")
                timing.Children.Add(GestureTimingRow(K.Behaviors.ClickMs, b.DoubleClickMs, 50, 2000,
                    value => { b.DoubleClickMs = value; CommitHotkeys(); }));
            foreach (var row in timing.Children.OfType<Grid>()) AlignBindingValue(row);
        }
        var trigger = (Grid)TriggerRow(b, () =>
        {
            string next = TimingKind();
            if (next == timingKind) return;
            timingKind = next;
            TransitionContent(timing, RenderTiming);
        });
        AlignBindingValue(trigger);
        rows.Children.Add(trigger);
        rows.Children.Add(timing);
        RenderTiming();
        return rows;
    }

    FrameworkElement GestureTimingRow(Str label, int current, int min, int max, Action<int> save)
    {
        var combo = new SettingsNumberCombo { IsEditable = true, Text = current.ToString(),
            HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Loc.T(K.Behaviors.TimingHint) };
        Fluent.Ui(combo);
        foreach (int value in new[] { 150, 300, 400, 500, 750, 1000 }) combo.Items.Add(value.ToString());
        BindNumericField(combo, () => current, value =>
        {
            current = (int)Math.Clamp(Math.Round(value), min, max); save(current);
        }, text => double.TryParse(text, out double value) ? value : null, value => value.ToString("0"));
        return LabeledRow(Loc.T(label), combo, Loc.T(K.Behaviors.TimingHint));
    }

    /// <summary>触发方式行：同一个组合键配多条不同触发，这一列就是那些变化所在。</summary>
    /// <param name="b">这条绑定。</param>
    /// <param name="changed">更新触发方式对应的子配置，不替换下拉框。</param>
    /// <returns>一行容器。</returns>
    FrameworkElement TriggerRow(GestureBindingDto b, Action changed)
    {
        var combo = Fluent.Ui(new ComboBox { HorizontalAlignment = HorizontalAlignment.Left });
        string[] kinds =
        {
            "Chord", "KeyDown", "KeyUp", "Tap", "Hold", "HoldRelease", "LongPress", "Click", "DoubleClick", "TripleClick",
        };
        foreach (var k in kinds)
            combo.Items.Add(new ComboBoxItem
            {
                Content = k == "Chord" ? Loc.T(K.Hotkeys.Shortcut) : Loc.T(GestureConfig.TriggerLabel(k)),
                Tag = k,
            });
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(kinds, b.Trigger));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string k } && k != b.Trigger)
            {
                b.Trigger = k;
                CommitHotkeys();
                changed();
            }
        };
        return LabeledRow(Loc.T(K.Hotkeys.Trigger), combo,
            Loc.T(K.Hotkeys.OneKeyCombinationCanCarry));
    }

    /// <summary>一行的通用骨架：左侧固定标签 + 右侧内容。</summary>
    /// <param name="label">标签文字。</param>
    /// <param name="content">右侧内容。</param>
    /// <param name="tip">标签 tooltip，写明这一行管的是什么。</param>
    /// <returns>一行容器。</returns>
    static FrameworkElement LabeledRow(string label, FrameworkElement content, string tip)
    {
        var g = Row();
        g.ToolTip = tip;
        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = Theme.TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };
        Grid.SetColumn(content, 1);
        g.Children.Add(lbl);
        g.Children.Add(content);
        g.Margin = new Thickness(0, 5, 0, 5);
        return g;
    }

    /// <summary>动作编辑器的完整目录。</summary>
    /// <returns>按稳定顺序排列的规范动作。</returns>
    static IEnumerable<GestureAction> ActionCatalog() =>
        GestureActions.All;

    /// <summary>优先显示用户名称，其余按来源、行为和方案取当前语言的名称。</summary>
    /// <param name="b">这条绑定。</param>
    /// <returns>显示名。</returns>
    string HotkeyDisplayName(GestureBindingDto b)
    {
        if (!string.IsNullOrWhiteSpace(b.Name)) return b.Name;
        var config = _settings.Current.Gestures;
        if (b.Source != TriggerSources.Keyboard)
        {
            if (config.Graph.Flow(b.EntryId) is { } flow) return config.FlowName(flow);
            return Loc.T(TriggerSources.Label(b.Source));
        }
        if (config.Graph.Flow(b.EntryId)?.Steps is [string nodeId]
            && config.Graph.Node(nodeId)?.Action == GestureActions.OpenHistory)
            return Loc.T(K.Actions.OpenHistoryLabel);
        if (b.Id.StartsWith("user.", StringComparison.Ordinal) && config.Graph.Flow(b.EntryId) is { } linked)
            return config.FlowName(linked);
        return b.Id switch
        {
            "default.capture" => Loc.T(K.Common.Capture),
            "default.record" => Loc.T(K.Common.Recording),
            _ => Loc.T(BehaviorPresets.BindingLabel(b.Id)),
        };
    }

    /// <summary>把当前快捷键配置写盘，并让引擎与键盘钩子当场重载。
    /// 自写盘会被文件 watcher 因 RecentlySelfWritten 跳过，不自己触发就要等下次启动才生效。
    /// 改完顺手重画一遍撞车描边：撞不撞车取决于别的条目现在长什么样，只有整表比一次才知道。</summary>
    void CommitHotkeys()
    {
        var cfg = _settings.Current.Gestures;
        _settings.Mutate(s => s.Gestures = cfg);
        AppHost.Current.InstallHotkeys();
        RefreshTriggerState();
        RefreshSettingsPageTitle();
    }

    /// <summary>事件源是否落在某个正在等键的键位录入框里。窗口的 Esc 关窗挂在前置事件上，
    /// 比录入框先收到按键，据此把「解绑这个键位」那一记让给框。</summary>
    /// <param name="src">事件的 OriginalSource，可能为 null。</param>
    /// <returns>命中正在等键的录入框返回 true。</returns>
    static bool InCapturingBox(DependencyObject? src)
    {
        while (src != null)
        {
            if (src is ChordCaptureBox box && box.Capturing) return true;
            src = VisualTreeHelper.GetParent(src) ?? LogicalTreeHelper.GetParent(src);
        }
        return false;
    }
}
