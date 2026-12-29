using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

// 本 partial 职责：动作序列的芯片编辑器——动作链与失败链共用控件。
/// <summary>
/// 设置窗里编辑动作序列的那部分。
/// 芯片按顺序排开，末尾一枚加号：加号在右侧点开一张候选卡，选中即追加到末尾。
/// 芯片可拖动或通过箭头改序，叉号删除，数据徽标显示前置值与产出。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>
    /// 一条动作序列的芯片编辑器：横向芯片，末尾一枚加号。
    /// </summary>
    internal sealed partial class ChainEditor
    {
        readonly Func<string[]> _get;
        readonly Func<int, IEnumerable<GestureAction>> _candidates;
        readonly Action<string[]> _set;
        readonly Func<string, string>? _nodeLabel;
        readonly Action<int>? _openNode;
        readonly Func<string, bool>? _isSelected;
        readonly Func<string[]>? _suggest;
        readonly Str? _addLabel;
        readonly WrapPanel _chips = new();
        readonly Popup _pop = new() { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Right };
        Border _add = null!;
        string[] _paintedIds = Array.Empty<string>();
        int _chipMotionGeneration, _pickerGeneration;
        bool _pickerClosing;

        /// <summary>芯片与加号统一的行高：两者都按它取最小高度，一行里只剩加号时高度不会掉下来。</summary>
        const double ChipHeight = 27;

        /// <summary>正在拖的那枚芯片；null 表示没在拖。</summary>
        Border? _drag;

        /// <summary>落点占位框：虚线框出现在哪，松手就落在哪。</summary>
        Border? _ghost;

        /// <summary>拖起前各芯片在 Root 里的位置，重排后据此把差值动画回 0。</summary>
        readonly Dictionary<UIElement, Point> _before = new();

        /// <summary>拖起期间托着芯片的装饰层宿主。松手、异常、重铺都得摘掉，否则芯片挂在层上不走。</summary>
        DragAdorner? _lift;

        /// <summary>起拖那一刻定格的落点尺子，见 <see cref="MeasureSlots"/>。</summary>
        readonly List<Slot> _slots = new();

        int _dragFrom = -1, _target = -1;
        Point _pressAt, _grab;

        /// <summary>候选卡开着时盯着的宿主窗：切到别的应用是窗口级的事，卡在自己的视觉树里收不到。</summary>
        Window? _hostWin;

        bool _dragging;

        /// <summary>装配动作目录中的有序链。</summary>
        /// <param name="get">读取动作名。</param>
        /// <param name="candidates">可添加的动作。</param>
        /// <param name="set">保存顺序。</param>
        public ChainEditor(Func<string[]> get, Func<int, IEnumerable<GestureAction>> candidates, Action<string[]> set)
            : this(get, candidates, set, null, null, null) { }

        /// <summary>装配一个序列编辑器。</summary>
        /// <param name="get">取当前序列。</param>
        /// <param name="candidates">给定插入位返回可挑的动作。</param>
        /// <param name="set">改定后的写回动作，内部负责落盘。</param>
        /// <param name="nodeLabel">图节点的显示名称；为空时按动作目录显示。</param>
        /// <param name="openNode">点击未拖动的节点时进入其事件出口。</param>
        /// <param name="isSelected">节点是否位于当前编辑路径。</param>
        /// <param name="addLabel">当前列表的添加按钮文案。</param>
        /// <param name="suggest">按优先级排列的推荐动作标识。</param>
        public ChainEditor(Func<string[]> get, Func<int, IEnumerable<GestureAction>> candidates, Action<string[]> set,
            Func<string, string>? nodeLabel = null, Action<int>? openNode = null, Func<string, bool>? isSelected = null,
            Func<string[]>? suggest = null, Str? addLabel = null)
        {
            _addLabel = addLabel;
            _suggest = suggest;
            _get = get;
            _candidates = candidates;
            _set = set;
            _nodeLabel = nodeLabel; _openNode = openNode; _isSelected = isSelected;
            Root = new StackPanel { Background = Brushes.Transparent };
            Root.Children.Add(_chips);
            // 拖动中的移动与松手挂在 Root 上：它全程待在视觉树里，芯片抬起来、挂上装饰层都影响不到它。
            // 挂在这两种地方之外都会断线——芯片一离开这一行就再也收不到鼠标事件。
            Root.MouseMove += (_, e) => DragMove(e.GetPosition(Root));
            Root.MouseLeftButtonUp += (_, e) => Drop(e.GetPosition(Root));
            Root.Unloaded += (_, _) =>
            {
                ClosePicker(); DetachLift(); Root.ReleaseMouseCapture();
                _chipMotionGeneration++; Root.BeginAnimation(HeightProperty, null); Root.Height = double.NaN;
            };
            Root.IsVisibleChanged += (_, _) => { if (!Root.IsVisible) ClosePicker(); };
            Render();
        }

        /// <summary>编辑器的根控件。</summary>
        /// <value>挂进设置行即可用。</value>
        public StackPanel Root { get; }

        /// <summary>按当前序列重铺芯片。写回之后由编辑器自己调用，外部可在绑定内容变化后调用。</summary>
        public void Render()
        {
            var list = _get().ToList();
            var previous = CaptureChipLayout(list);
            double oldHeight = Root.ActualHeight;
            // 重铺清空芯片行，而正在手里的那枚早已不在行里：不先从装饰层摘掉，它会悬在屏幕上不走
            DetachLift();
            _drag = null;
            _dragging = false;
            _ghost = null;
            // 重铺之后手上那枚已经不存在了，捕获留在 Root 上会把之后的鼠标事件都吸过来
            Root.ReleaseMouseCapture();
            _chips.Children.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                int idx = i;
                var chip = StepChip(_nodeLabel?.Invoke(list[i]) ?? GestureActions.LabelOf(list[i]), () =>
                {
                    bool restoreFocus = _chips.IsKeyboardFocusWithin;
                    var now = _get().ToList();
                    if (idx < now.Count) now.RemoveAt(idx);
                    _set(now.ToArray());
                    Render();
                    if (restoreFocus) (_add.Child as Button)?.Focus();
                }, idx);
                if (_nodeLabel == null) DecorateChip(chip, list, idx);
                else
                {
                    chip.ToolTip = Loc.T(K.Behaviors.Description);
                    var body = (StackPanel)chip.Child;
                    var order = new TextBlock { Text = (i + 1).ToString(), Foreground = Theme.TextBrush,
                        FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0) };
                    body.Children.Insert(0, order);
                    var arrow = Fluent.Vector("chevron-right", 11, Theme.TextBrush);
                    arrow.Margin = new Thickness(7, 0, 0, 0);
                    body.Children.Insert(2, arrow);
                    chip.BorderThickness = new Thickness(1);
                    bool selected = _isSelected?.Invoke(list[i]) == true;
                    chip.BorderBrush = selected ? Theme.AccentBrush : Theme.StrokeSoftBrush;
                    if (selected) chip.Background = new SolidColorBrush(Fluent.AccentOn(Theme.CardBg, 0.16));
                }
                _chips.Children.Add(chip);
            }
            _add = AddChip(list.Count == 0);
            _chips.Children.Add(_add);
            PlayChipChanges(previous, list, oldHeight);
            _paintedIds = list.ToArray();
        }

        /// <summary>一枚已选步骤的芯片：动作短名 + 一个删掉这一步的叉。芯片本体是拖动手柄。</summary>
        /// <param name="text">动作短名。</param>
        /// <param name="remove">点叉时要跑的删除动作。</param>
        /// <param name="index">这一步在序列里的位置，拖动排序据此起算。</param>
        /// <returns>已接好删除、悬停与拖动的芯片。</returns>
        Border StepChip(string text, Action remove, int index)
        {
            var close = SettingsListAction("close", K.Settings.DeleteAction, remove);
            close.Width = close.Height = 24;
            close.Margin = new Thickness(8, 0, 1, 0);
            var body = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = text,
                        FontSize = 13,
                        Foreground = Theme.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    close,
                },
            };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                MinHeight = ChipHeight,
                Padding = new Thickness(10, 1.5, 8, 1.5),
                Margin = new Thickness(2),
                Background = Theme.RowBgBrush,
                Cursor = Cursors.Hand,
                Child = body,
                ToolTip = Loc.T(K.Hotkeys.RunsInOrderDragToReorder),
                Focusable = _openNode != null,
                Tag = _openNode != null ? "behavior-step:" + index : null,
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, text);
            chip.KeyDown += (_, e) =>
            {
                if (_openNode == null || SettingsInputContains(close, e.OriginalSource as DependencyObject)) return;
                if (e.Key == Key.System && e.SystemKey is Key.Left or Key.Right && e.KeyboardDevice.Modifiers == ModifierKeys.Alt)
                {
                    int offset = e.SystemKey == Key.Left ? -1 : 1;
                    e.Handled = true;
                    if (index + offset >= 0 && index + offset < _get().Length)
                    {
                        Move(index, offset);
                        _chips.Children[index + offset].Focus();
                    }
                    return;
                }
                if (e.Key == Key.Delete) { e.Handled = true; if (!e.IsRepeat) remove(); return; }
                if (e.Key is not (Key.Enter or Key.Space)) return;
                e.Handled = true;
                _openNode(index);
            };
            Fluent.ApplyKeyboardFocus(chip);
            Fluent.ChipHover(chip);
            chip.MouseLeftButtonDown += (_, e) =>
            {
                // 点叉号那一下归叉号：不做起拖，也不去抢 Root 的捕获
                if (IsInside(close, e.OriginalSource as DependencyObject)) return;
                _drag = chip; _dragFrom = index; _target = index;
                _pressAt = e.GetPosition(Root);
                _grab = e.GetPosition(chip);
                _dragging = false;
                // 捕获握在 Root 上而不是芯片上：芯片抬起来就离开这一行，
                // 离开视觉树的那一刻它手上的捕获会被收回，卡片从此收不到移动，钉在抬起处不动。
                Root.CaptureMouse();
            };
            return chip;
        }

        /// <summary>通过当前列表的同一个保存入口添加步骤，保留拖动动画与焦点。</summary>
        /// <param name="action">动作目录标识。</param>
        internal void Append(string action)
        {
            _set([.. _get(), action]);
            Render();
            if (Root.IsVisible) (_add.Child as Button)?.Focus();
        }

        /// <summary>序列末尾打开动作选择器的按钮。</summary>
        /// <param name="empty">是否为当前层的首个动作。</param>
        /// <returns>按钮与弹层定位容器。</returns>
        Border AddChip(bool empty)
        {
            var button = TriggerAddButton(_addLabel ?? K.Behaviors.AddAction, "settings-add-action", () =>
            { if (_pop.IsOpen && !_pickerClosing) ClosePicker(); else OpenPicker(); }, primary: empty);
            button.Margin = new Thickness(0);
            return new Border { Child = button, Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>在加号右侧点开候选卡：卡片先就位，条目再从右逐条滑进来。</summary>
        void OpenPicker()
        {
            int generation = ++_pickerGeneration; _pickerClosing = false;
            var list = new StackPanel { Margin = new Thickness(4) };
            var filter = Fluent.Ui(new TextBox { FontSize = 13, Padding = new Thickness(9, 7, 9, 7),
                Background = Theme.CardBgBrush, Foreground = Theme.TextBrush, BorderThickness = new Thickness(1),
                BorderBrush = Theme.StrokeFieldBrush, MinWidth = 204 });
            InputMethod.SetIsInputMethodEnabled(filter, true);
            TrackSettingsComposition(filter);
            filter.IsKeyboardFocusWithinChanged += (_, _) =>
                filter.BorderBrush = filter.IsKeyboardFocusWithin ? Theme.AccentBrush : Theme.StrokeFieldBrush;
            System.Windows.Automation.AutomationProperties.SetName(filter, Loc.T(K.Behaviors.SearchActions));
            var placeholder = new TextBlock { Text = Loc.T(K.Behaviors.SearchActions), Foreground = Theme.TextBrush,
                FontSize = 13, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false };
            var field = new Grid { Margin = new Thickness(6, 6, 6, 1) };
            field.Children.Add(filter);
            field.Children.Add(placeholder);
            void Pick(GestureAction action)
            {
                if (_pickerClosing) return;
                ClosePicker();
                Append(action.Name);
            }
            var scroll = new ScrollViewer { MaxHeight = 342, Padding = new Thickness(2),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
            Fluent.OverlayScroll(scroll);
            GestureAction[] matches = [];
            void RenderChoices()
            {
                matches = ShowChoices(list, filter.Text.Trim(), Pick);
                placeholder.Visibility = filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                scroll.ScrollToTop();
            }
            filter.TextChanged += (_, _) => RenderChoices();
            filter.PreviewKeyDown += (_, e) =>
            {
                if (SettingsCompositionOwnsKey(e)) return;
                if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(filter.Text) && matches.Length > 0)
                { e.Handled = true; Pick(matches[0]); }
                else if (e.Key == Key.Down && list.Children.OfType<Button>().FirstOrDefault() is { } first)
                { e.Handled = true; first.Focus(); }
            };
            RenderChoices();
            var body = new DockPanel();
            DockPanel.SetDock(field, Dock.Top);
            body.Children.Add(field);
            body.Children.Add(scroll);
            var card = new Border
            {
                Focusable = true,
                Tag = "settings-action-picker", Width = 338,
                CornerRadius = new CornerRadius(6),
                BorderBrush = Theme.StrokeBrush,
                BorderThickness = new Thickness(1),
                Background = Theme.PanelBgBrush,
                Child = body,
            };
            Fluent.ApplyKeyboardFocus(card);
            StyleSettingsCard(card, outerSpacing: false);
            // 焦点离开这张卡就是「不挑了」：卡是独立视觉树，Esc 与点击都先落在卡里，
            // 设置窗那道 Esc 关窗的闸收不到这一记。
            card.PreviewLostKeyboardFocus += (_, e) =>
            {
                if (!_pop.IsOpen || generation != _pickerGeneration || !ReferenceEquals(_pop.Child, card)
                    || IsInside(card, e.NewFocus as DependencyObject)) return;
                ClosePicker();
            };
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            card.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Up or Key.Down && e.OriginalSource is Button current && !SettingsCompositionOwnsKey(e))
                {
                    var buttons = list.Children.OfType<Button>().ToList();
                    int index = buttons.IndexOf(current) + (e.Key == Key.Up ? -1 : 1);
                    if (index < 0) filter.Focus();
                    else if (index < buttons.Count) buttons[index].Focus();
                    e.Handled = true;
                    return;
                }
                if (e.Key != Key.Escape || SettingsCompositionOwnsKey(e)) return;
                e.Handled = true;
                if (e.IsRepeat) return;
                ClosePicker();
                (_add.Child as Button)?.Focus();
            };
            _pop.Child = card;
            _pop.PlacementTarget = _add;
            _pop.HorizontalOffset = 6;
            _pop.IsOpen = true;
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            card.Width = Math.Ceiling(card.DesiredSize.Width);
            card.Height = Math.Ceiling(card.DesiredSize.Height);
            PlayPopIn(card, list);
            filter.Focus();
            // 切到别的应用不是「挑好了」，是用户已经不在这一窗了。候选卡在自己的视觉树里，
            // 设置窗那道失焦收不到这一记，只能由宿主窗盯着去激活与窗外的点击。
            _hostWin = Window.GetWindow(Root);
            if (_hostWin != null)
            {
                _hostWin.Deactivated += OnHostGone;
                _hostWin.PreviewMouseDown += OnHostPressedOutside;
            }
        }

        /// <summary>宿主窗去了后台：带着候选卡走没意义，收。</summary>
        /// <param name="s">事件源。</param>
        /// <param name="e">事件参数。</param>
        void OnHostGone(object? s, EventArgs e) { if (_pop.IsOpen) ClosePicker(); }

        /// <summary>按在设置窗里的别处：卡是 <c>StaysOpen</c> 的弹层，窗外点击它自己不收，这里替它收。
        /// 加号自己那一按交给它的开关逻辑，别在这里抢着关掉再被它重新打开。</summary>
        /// <param name="s">事件源。</param>
        /// <param name="e">鼠标事件，取命中的那个元素。</param>
        void OnHostPressedOutside(object? s, MouseButtonEventArgs e)
        {
            if (!_pop.IsOpen || _pop.Child is not Border card) return;
            var src = e.OriginalSource as DependencyObject;
            if (IsInside(card, src) || IsInside(_add, src)) return;
            ClosePicker();
        }

        /// <summary>命中的元素是否落在给定容器之内（含它自己）。</summary>
        /// <param name="host">容器。</param>
        /// <param name="src">命中的元素，可为空。</param>
        /// <returns>在容器里为 true。</returns>
        static bool IsInside(DependencyObject host, DependencyObject? src)
            => SettingsInputContains(host, src);

        /// <summary>候选卡入场：整张卡做一次缩放，条目随后从右逐条滑进来。</summary>
        /// <param name="card">卡片。</param>
        /// <param name="list">条目面板。</param>
        static void PlayPopIn(Border card, Panel list)
        {
            card.RenderTransformOrigin = new Point(0, 0);
            var st = new ScaleTransform(0.9, 0.9);
            card.RenderTransform = st;
            var grow = new DoubleAnimation(0.9, 1.0, new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.EnterMs)))
            { EasingFunction = Fluent.Motion.ElegantEase() };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            int i = 0;
            foreach (UIElement c in list.Children)
            {
                var tt = new TranslateTransform(18, 0);
                c.RenderTransform = tt;
                c.Opacity = 0;
                var begin = TimeSpan.FromMilliseconds(Math.Min(Fluent.Motion.CascadeSpreadMs, i * RowStep.TotalMilliseconds));
                c.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1,
                    new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs)))
                    { BeginTime = begin, EasingFunction = Fluent.Motion.ElegantEase() });
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0,
                    new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.EnterMs)))
                { BeginTime = begin, EasingFunction = Fluent.Motion.ElegantEase() });
                i++;
            }
        }

        /// <summary>收候选卡：条目先往右退出，卡片再淡掉，走完才真的关掉弹层。</summary>
        void ClosePicker()
        {
            if (_hostWin != null)
            {
                _hostWin.Deactivated -= OnHostGone;
                _hostWin.PreviewMouseDown -= OnHostPressedOutside;
                _hostWin = null;
            }
            if (!_pop.IsOpen || _pop.Child is not Border card) { _pop.IsOpen = false; return; }
            if (_pickerClosing) return;
            _pickerClosing = true;
            card.IsHitTestVisible = false;
            int generation = ++_pickerGeneration;
            if (card.Child is ScrollViewer sv && sv.Content is Panel list)
            {
                int i = 0;
                foreach (UIElement c in list.Children)
                {
                    if (c.RenderTransform is not TranslateTransform tt) continue;
                    var begin = TimeSpan.FromMilliseconds(i * (RowStep.TotalMilliseconds / 2));
                    c.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0,
                        new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs)))
                        { BeginTime = begin, EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) });
                    tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(tt.X, 18,
                        new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs)))
                    { BeginTime = begin, EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) });
                    i++;
                }
            }
            var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.ExitMs)))
            { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
            fade.Completed += (_, _) =>
            {
                if (generation != _pickerGeneration || !ReferenceEquals(_pop.Child, card)) return;
                _pop.IsOpen = false; _pop.Child = null; _pickerClosing = false;
            };
            card.BeginAnimation(OpacityProperty, fade);
        }

        /// <summary>候选卡里的一条：动作短名在上，说明在下，整条可点。</summary>
        /// <param name="a">这个动作。</param>
        /// <param name="apply">选中要跑的动作。</param>
        /// <returns>已接事件的条目。</returns>
        static Button PickerItem(GestureAction a, Action apply)
        {
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = a.Label, Foreground = Theme.TextBrush, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap });
            var description = WorkflowNote(a.Description);
            description.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(description);
            var button = Fluent.Ui(new Button
            {
                Content = info,
                FontSize = 13, Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(1),
                Background = Theme.PanelBgBrush, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
            System.Windows.Automation.AutomationProperties.SetName(button, a.Label);
            button.Click += (_, _) => apply();
            return button;
        }
    }
}
