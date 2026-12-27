using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>数值候选在 WPF 完成选择同步后提交，文本输入独立提交。</summary>
public sealed partial class SettingsWindow
{
    private sealed class SettingsNumberCombo : ComboBox
    {
        /// <summary>在原生可编辑下拉框处理键位前识别数值提交和撤销。</summary>
        internal event Action<KeyEventArgs>? PreviewNumberKey;

        /// <inheritdoc />
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (SettingsCompositionOwnsKey(e)) return;
            PreviewNumberKey?.Invoke(e);
            if (!e.Handled) base.OnPreviewKeyDown(e);
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!SettingsCompositionOwnsKey(e)) base.OnKeyDown(e);
        }
    }

    private Action BindNumericField(SettingsNumberCombo combo, Func<double> read, Action<double> save,
        Func<string, double?> parse, Func<double, string> format, Action<double>? painted = null)
    {
        bool syncing = false, browsing = false;
        double? pending = null;
        int generation = 0;
        double? Choice(object? item) => item is ComboBoxItem { Tag: double value } ? value
            : parse((item is ComboBoxItem choice ? choice.Content : item)?.ToString() ?? "");
        void Show()
        {
            syncing = true;
            double value = read();
            combo.SelectedItem = combo.Items.Cast<object>().FirstOrDefault(item => Choice(item) is double candidate && Math.Abs(candidate - value) < 0.0001);
            combo.Text = format(value); painted?.Invoke(value);
            syncing = false;
        }
        void Typed()
        {
            if (syncing || pending != null || combo.IsDropDownOpen) return;
            string input = FoldFullWidth(combo.Text).Replace('。', '.');
            if (parse(input) is double value && double.IsFinite(value) && Math.Abs(value - read()) > 0.0001) save(value);
            Show();
        }
        void FinishAfterSelection()
        {
            if (syncing || pending != null) return;
            int request = generation;
            bool acceptText = !browsing;
            // WPF 接受键盘候选时先关闭列表，再更新 SelectedItem。
            combo.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (request != generation || combo.IsDropDownOpen) return;
                if (acceptText) Typed();
                else Show();
            });
        }
        InputMethod.SetIsInputMethodEnabled(combo, true);
        TrackSettingsComposition(combo);
        combo.DropDownOpened += (_, _) => browsing = false;
        combo.SelectionChanged += (_, e) =>
        {
            if (syncing || e.OriginalSource != combo || Choice(combo.SelectedItem) is not double value) return;
            pending = value;
            Fluent.PrepareComboNumber(combo);
            int request = ++generation;
            string previous = format(read());
            combo.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (request != generation || pending is not double selected) return;
                pending = null;
                if (Math.Abs(selected - read()) > 0.0001) save(selected);
                Show(); Fluent.RollComboNumber(combo, previous, format(read()));
            });
        };
        combo.DropDownClosed += (_, _) => FinishAfterSelection();
        combo.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is System.Windows.DependencyObject target && SettingsInputContains(combo, target)) return;
            FinishAfterSelection();
        };
        combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => browsing = false));
        combo.PreviewTextInput += (_, _) =>
        {
            generation++; pending = null;
            Fluent.FinishComboNumberAnimation(combo);
        };
        combo.PreviewNumberKey += e =>
        {
            if (e.Key == Key.Escape)
            {
                generation++; pending = null;
                Fluent.FinishComboNumberAnimation(combo);
                syncing = true;
                combo.IsDropDownOpen = false;
                Show();
                e.Handled = true;
            }
            else if (combo.IsDropDownOpen && e.KeyboardDevice.Modifiers == ModifierKeys.None
                && e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
            {
                browsing = true;
            }
            else if (e.Key == Key.Enter && (!combo.IsDropDownOpen || !browsing && combo.Text != format(read())))
            {
                combo.IsDropDownOpen = false;
                Typed();
                e.Handled = true;
            }
        };
        Show(); return Show;
    }
}
