using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

// 本 partial 职责：外观分组——主题三档行、界面语言行，以及换语言后的原地重建。
/// <summary>
/// 设置窗的外观分组部分：主题三档改的是全局调色板，本窗颜色挂在 <see cref="Theme"/> 的共享画刷上，当场跟上；
/// 界面语言改的是文案，文案在构造期取值，只有它需要 <c>RebuildInPlace</c> 换窗。
/// 两者都再跟一次 <c>Fluent.ApplyGlobalStyles</c>——ToolTip / 滚动条 / 菜单的颜色烤在生成的 XAML 里。
/// 强调色与逐枚配色的编辑在 <c>SettingsWindow.Palette.cs</c>：颜色都归「配色」那一页。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>
    /// 界面语言变更后原地重建：新窗在原位置淡入，本窗同时淡出后关闭，两者节拍非对称。
    /// 只有文案跟着换的语言才需要重建——颜色挂在 <see cref="Theme"/> 的共享画刷上，换色不必换窗。
    /// 必须在 UI 线程调用；重建期间两个实例短暂共存。
    /// </summary>
    void RebuildInPlace()
    {
        var oldw = this;
        var nw = new SettingsWindow(_settings, animateEntrance: false);
        nw._behaviorFlow = oldw._behaviorFlow;
        nw._behaviorPath.AddRange(oldw._behaviorPath);
        foreach (var pair in oldw._settingsLastTab) nw._settingsLastTab[pair.Key] = pair.Value;
        oldw.SaveSettingsScroll();
        foreach (var pair in oldw._settingsScroll) nw._settingsScroll[pair.Key] = pair.Value;
        nw.Build(oldw._currentSettingsPage);
        // 构造里是 CenterScreen，Show 时会覆盖下面手设的 Left/Top，窗口会弹回屏幕中心。
        // 重建必须走 Manual，才尊重原位置。
        nw.WindowStartupLocation = WindowStartupLocation.Manual;
        nw.Left = oldw.Left; nw.Top = oldw.Top;
        nw.Width = oldw.ActualWidth; nw.Height = oldw.ActualHeight;
        nw.Opacity = 0;
        nw.Show();
        var fo = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Fluent.Motion.ExitMs))
            { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
        fo.Completed += (_, _) => oldw.Close();
        oldw.BeginAnimation(OpacityProperty, fo);
        nw.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Fluent.Motion.ThemeMs))
            { EasingFunction = Fluent.Motion.ElegantEase() });
    }

    /// <summary>上一次看到的深浅档：只有深浅互换才需要幕布，逐枚改色不必挡视线。</summary>
    bool _maskDark = Theme.IsDark;

    /// <summary>换色那一刻画面上的窗口底：幕布拿它当退场色，落新调色板之后就取不到了。</summary>
    Color _maskFrom = Theme.WindowBgSolid;
    bool _refreshingTheme;

    /// <summary>主题切换前保存退场颜色。</summary>
    /// <param name="dark">重算之后的深浅档。</param>
    void OnPaletteChanging(bool dark)
    {
        if (dark != _maskDark) _maskFrom = Theme.WindowBgSolid;
    }

    /// <summary>调色板变更：深浅档换了就整片盖一层退场色再淡开，铺完自己摘；逐枚改色直接落色。</summary>
    void OnPaletteChanged()
    {
        bool dark = Theme.IsDark;
        if (dark != _maskDark) Fluent.MaskFade(this, _maskFrom);
        _maskDark = dark;
        foreach (var (id, card) in _presetCards)
        {
            TintPresetCard(card, id == _settings.Current.Gestures.ActivePreset);
            card.Resources["preset-hover"] = new SolidColorBrush(Theme.Hover);
        }
        foreach (var paint in _hotClashSync) paint();
        _refreshingTheme = true;
        try { _behaviorFlowTabs = null; RenderBehaviors(); }
        finally { _refreshingTheme = false; }
    }

    /// <summary>切换界面语言，使用新语言在原位置重建设置窗。</summary>
    /// <returns>语言选择行。</returns>
    FrameworkElement LanguageRow()
    {
        var row = ChipRow("language", Loc.T(K.Settings.Language), Loc.T(K.Settings.Language));
        var choices = new (string, object, string?)[]
        {
            (Loc.PrefSystem, Loc.T(K.Settings.System2), null),
            (Loc.PrefZh, "中文", null), // copyok 语言名用本语言自称
            (Loc.PrefEn, "English", null),
        };
        var (rail, refresh) = Fluent.Segments(choices, () => _settings.Current.UiLanguage,
            id =>
            {
                _settings.Mutate(s => s.UiLanguage = id);
                Loc.Apply(id);
                RebuildInPlace();
            });
        Grid.SetColumn(rail, 2);
        row.Children.Add(rail);
        _repaint.Add(refresh);
        return row;
    }

    #region 主题

    FrameworkElement ThemeRow()
    {
        var row = ChipRow("sun", Loc.T(K.Settings.Theme), Loc.T(K.Settings.AppearanceTheme));
        var choices = new (string, object, string?)[]
        {
            ("system", Fluent.Vector("display", 15), Loc.T(K.Settings.FollowSystem)),
            ("light", Fluent.Vector("sun", 15), Loc.T(K.Settings.Light)),
            ("dark", Fluent.Vector("moon", 15), Loc.T(K.Settings.Dark)),
        };
        var (rail, refresh) = Fluent.Segments(choices, () => _settings.Current.Theme,
            id =>
            {
                _settings.Mutate(s => s.Theme = id);
                Theme.Apply(id, _settings.Current.Accent);
                Fluent.ApplyGlobalStyles();
            }, minWidth: 36);
        Grid.SetColumn(rail, 2);
        row.Children.Add(rail);
        _repaint.Add(refresh);
        return row;
    }
    #endregion

}
