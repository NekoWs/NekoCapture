using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>设置页的自动保存目录输入与文件夹选择。</summary>
public sealed partial class SettingsWindow
{
    /// <summary>自动保存位置行：路径是可直接编辑的输入框，右侧一枚图标按钮弹系统文件夹选择器。
    /// 空着就跟随默认「图片\NekoCapture」；回车或走开落定，Esc 作废。</summary>
    FrameworkElement PathRow()
    {
        var body = new StackPanel();
        var g = Row();
        body.Children.Add(g);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 图标按钮列
        g.Children.Add(SettingIcon("folder", Loc.T(K.Settings.SaveFolderAutoSavedCopies)));

        var box = Fluent.Ui(new TextBox
        {
            Tag = "settings-save-folder", FontSize = 12,
            Foreground = Theme.TextBrush,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CaretBrush = Theme.TextBrush,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            ToolTip = Loc.T(K.Settings.SaveFolderAutoSavedCopies),
        });
        // 整窗关了输入法（避免拼音拦快捷键），但这是一个要打字的框：文件夹名可能是中文，
        // 只给这个框把输入法放回来——键位录入框不是文本控件，不受影响。
        InputMethod.SetIsInputMethodEnabled(box, true);
        AutomationProperties.SetName(box, Loc.T(K.Settings.SaveFolderAutoSavedCopies));
        AutomationProperties.SetHelpText(box, Loc.T(K.SettingsNavigation.FolderHelp));
        // 空路径不是「没设置」，是「跟随默认」：占位文字把默认位置直接写出来，不必点开才知道存到哪
        var hint = new TextBlock
        {
            Text = Loc.T(K.Settings.PicturesNekoCaptureDefaultLocation),
            FontSize = 12,
            Foreground = Theme.TextDimBrush,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var inner = new Grid();
        inner.Children.Add(box);
        inner.Children.Add(hint);
        // 圆角底 + 描边：TextBox 自己没有圆角；聚焦时描边转强调色，与取色器的输入框同一套
        var field = new Border
        {
            Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.TrackBgBrush,
            BorderBrush = Theme.StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(0, 0, 6, 0),
            Child = inner,
        };
        Grid.SetColumn(field, 1);
        g.Children.Add(field);
        var browse = Fluent.VectorButton("folder-open", Loc.T(K.SettingsNavigation.BrowseFolder), 30, 14);
        Grid.SetColumn(browse, 2);
        g.Children.Add(browse);
        body.Children.Add(UiNote(Loc.T(K.SettingsNavigation.FolderHelp)));
        var buttons = new WrapPanel { Margin = new Thickness(32, 8, 0, 6) };
        var open = AboutButton(K.SettingsNavigation.OpenOutput);
        open.Tag = "settings-open-folder";
        var reset = AboutButton(K.SettingsNavigation.RestoreLocation);
        reset.Tag = "settings-reset-folder";
        reset.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(open);
        buttons.Children.Add(reset);
        body.Children.Add(buttons);
        var problem = UiNote(Loc.T(K.SettingsNavigation.MissingFolder));
        problem.Visibility = Visibility.Collapsed;
        body.Children.Add(problem);

        void PaintHint() =>
            // 聚焦时收起：光标会压在提示文字上，两串字叠在一起谁都读不清
            hint.Visibility = box.Text.Length == 0 && !box.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;

        void Refresh()
        {
            var p = _settings.Current.AutoSavePath;
            box.Text = string.IsNullOrWhiteSpace(p) ? "" : p;
            PaintHint();
            reset.IsEnabled = box.Text.Length != 0;
            open.ToolTip = box.Text.Length == 0 ? SaveService.DefaultFolder : box.Text;
            problem.Visibility = Visibility.Collapsed;
        }

        void Commit()
        {
            var raw = box.Text.Trim().Trim('"');
            if (raw.Length > 0)
            {
                // 用户从别处粘来的路径常带 %USERPROFILE% 这类变量，展开成真路径才存得住
                try { raw = Environment.ExpandEnvironmentVariables(raw); } catch { }
                if (raw.Length > 3) raw = raw.TrimEnd('\\', '/');   // 盘根 "C:\" 保留，别把冒号后那一个也吃掉
            }
            if (raw != (_settings.Current.AutoSavePath ?? "")) _ = _settings.MutateAsync(s => s.AutoSavePath = raw);
            Refresh();
        }

        box.GotKeyboardFocus += (_, _) => { field.BorderBrush = Theme.AccentBrush; PaintHint(); };
        box.LostKeyboardFocus += (_, _) => { field.BorderBrush = Theme.StrokeFieldBrush; Commit(); };
        box.TextChanged += (_, _) => PaintHint();
        TrackSettingsComposition(box);
        box.PreviewKeyDown += (_, e) =>
        {
            if (SettingsCompositionOwnsKey(e)) return;
            if (e.Key == Key.Enter) { Commit(); box.SelectAll(); e.Handled = true; }
            // Esc 作废：把框里的字放回当前配置，设置一个字都不动
            else if (e.Key == Key.Escape) { Refresh(); e.Handled = true; }
        };

        reset.Click += (_, _) => { box.Clear(); Commit(); };
        open.Click += async (_, _) =>
        {
            if (!open.IsEnabled) return;
            open.IsEnabled = false;
            string current = box.Text;
            try
            {
                // 仅打开已有目录，不因查看位置创建文件夹，也不在界面线程等待断开的网络盘。
                string? target = await Task.Run(() =>
                {
                    string path = current.Length == 0 ? SaveService.DefaultFolder : Path.GetFullPath(current);
                    return Directory.Exists(path) ? path : null;
                }).WaitAsync(TimeSpan.FromSeconds(2));
                if (!IsActive || !open.IsVisible || box.Text != current) return;
                if (target == null) { problem.Visibility = Visibility.Visible; return; }
                var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                    { UseShellExecute = false, ArgumentList = { target } };
                using var process = Process.Start(start);
                problem.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or TimeoutException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or NotSupportedException or InvalidOperationException)
            {
                if (box.Text == current) problem.Visibility = Visibility.Visible;
            }
            finally { open.IsEnabled = true; }
        };

        browse.Click += async (_, _) =>
        {
            if (!browse.IsEnabled) return;
            browse.IsEnabled = false;
            try
            {
                var current = _settings.Current.AutoSavePath;
                string displayedPath = box.Text;
                bool known = false;
                if (!string.IsNullOrWhiteSpace(current))
                {
                    // 断开的网络盘可能长期阻塞存在性检查。仅放弃初始位置，不改用户的保存目录。
                    try { known = await Task.Run(() => System.IO.Directory.Exists(current)).WaitAsync(TimeSpan.FromSeconds(1)); }
                    catch (TimeoutException) { }
                }
                if (!IsActive || !browse.IsVisible || current != _settings.Current.AutoSavePath || displayedPath != box.Text) return;
                using var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = Loc.T(K.Settings.ChooseTheSaveFolderAuto),
                    UseDescriptionForTitle = true,
                };
                if (known) dialog.SelectedPath = current;
                var owner = new Win32.WndOwner(new System.Windows.Interop.WindowInteropHelper(this).Handle);
                if (dialog.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK)
                {
                    string picked = dialog.SelectedPath;
                    _ = _settings.MutateAsync(s => s.AutoSavePath = picked);
                }
                Refresh();
            }
            finally { browse.IsEnabled = true; }
        };
        Refresh();
        return body;
    }
}
