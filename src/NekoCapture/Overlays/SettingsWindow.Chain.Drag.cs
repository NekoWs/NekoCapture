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

/// <summary>动作卡片的装饰层拖动、占位与弹性落入。</summary>
public sealed partial class SettingsWindow
{
    sealed partial class ChainEditor
    {
        /// <summary>拖动进行中：越过起拖阈值才把芯片抬起来，之后它跟着光标走，落点占位随光标换格。</summary>
        /// <param name="at">光标在 Root 里的坐标。</param>
        void DragMove(Point at)
        {
            if (_drag is not { } chip) return;
            double far = Math.Abs(at.X - _pressAt.X) + Math.Abs(at.Y - _pressAt.Y);
            if (!_dragging && (far < SystemParameters.MinimumHorizontalDragDistance * 2 || !BeginDrag(chip))) return;
            Lift(at);
            int want = SlotAt(at);
            if (want != _target) ShiftTo(want);
        }

        /// <summary>把动作卡片放到装饰层并在原位留下同尺寸的占位框。</summary>
        /// <param name="chip">动作行中已完成布局的卡片。</param>
        /// <returns>成功放入装饰层时为真。</returns>
        internal bool BeginDrag(Border chip)
        {
            int index = _chips.Children.IndexOf(chip);
            var size = chip.RenderSize;
            if (index < 0 || ReferenceEquals(chip, _add) || size.Width <= 0 || size.Height <= 0
                || AdornerLayer.GetAdornerLayer(_chips) is not { } layer) return false;
            var margin = chip.Margin;
            var footprint = LayoutInformation.GetLayoutSlot(chip).Size;
            bool layoutRounding = chip.UseLayoutRounding, snapToPixels = chip.SnapsToDevicePixels;
            _drag = chip;
            _dragFrom = index;
            _dragging = true;
            Snapshot();
            // WrapPanel 的行高计入实际卡片高度，装饰层也用脱离布局前的尺寸。
            _chips.Children.Remove(chip);
            var (shift, scale) = RowTransforms(chip);
            shift.BeginAnimation(TranslateTransform.XProperty, null); shift.X = 0;
            shift.BeginAnimation(TranslateTransform.YProperty, null); shift.Y = 0;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); scale.ScaleX = 1;
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null); scale.ScaleY = 1;
            _lift = new DragAdorner(_chips, chip, footprint)
            {
                UseLayoutRounding = layoutRounding,
                SnapsToDevicePixels = snapToPixels,
            };
            layer.Add(_lift);
            chip.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 };
            _chips.UpdateLayout();
            MeasureSlots();
            // 占位框底色取主题强调色的淡层：深色底下黑色淡层看不见，浅色底下又太脏
            var ac = Theme.Accent;
            _ghost = new Border
            {
                Width = size.Width, Height = size.Height, Margin = margin,
                VerticalAlignment = chip.VerticalAlignment, HorizontalAlignment = chip.HorizontalAlignment,
                CornerRadius = chip.CornerRadius,
                BorderBrush = Theme.AccentBrush,
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromArgb(0x2E, ac.R, ac.G, ac.B)),
            };
            _target = Math.Clamp(_dragFrom, 0, _slots.Count);
            _chips.Children.Insert(_target, _ghost);
            _chips.UpdateLayout();
            return true;
        }

        /// <summary>把拖起的芯片按光标摆好：按住的那一点落在光标上，芯片不会在手里跳。</summary>
        /// <param name="at">光标在 Root 里的坐标。</param>
        void Lift(Point at)
        {
            var chip = _drag;
            if (chip == null) return;
            var (shift, _) = RowTransforms(chip);
            var anchor = chip.TranslatePoint(_grab, Root);
            shift.X += at.X - anchor.X;
            shift.Y += at.Y - anchor.Y;
        }

        /// <summary>落点换格：占位框移到新位置，其余芯片把排版差值动画回 0，看起来就是它们让开了。</summary>
        /// <param name="want">新的落点下标。</param>
        void ShiftTo(int want)
        {
            if (_ghost == null) return;
            _chips.Children.Remove(_ghost);
            int to = Math.Clamp(want, 0, _slots.Count);
            _chips.Children.Insert(to, _ghost);
            _target = to;
            _chips.UpdateLayout();
            PlayShift();
        }

        /// <summary>记下当前每枚芯片在 Root 里的位置。</summary>
        void Snapshot()
        {
            _before.Clear();
            foreach (UIElement c in _chips.Children)
                _before[c] = c.TranslatePoint(new Point(0, 0), Root);
        }

        /// <summary>重排之后：每个元素从上一个位置滑到新位置。换行与不换行同一条路径，
        /// 不必按 WrapPanel 的换行细节算位移。上一次滑动可能还没跑完，起点要带上残余位移，
        /// 否则连换两格时元素会先跳回原位再走。</summary>
        void PlayShift()
        {
            foreach (UIElement c in _chips.Children)
            {
                if (ReferenceEquals(c, _drag)) continue;
                var now = c.TranslatePoint(new Point(0, 0), Root);
                var tt = RowTransforms(c);
                var old = _before.TryGetValue(c, out var p) ? p : now;
                double dx = old.X + tt.Item1.X - now.X;
                double dy = old.Y + tt.Item1.Y - now.Y;
                _before[c] = now;
                if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;
                tt.Item1.X = dx;
                tt.Item1.Y = dy;
                var d = new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.StateMs));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.Item1.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, d) { EasingFunction = ease });
                tt.Item1.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, d) { EasingFunction = ease });
            }
        }

        /// <summary>量一次落点尺子：按「被拖那枚已摘掉、占位框也不摆」时这一行的样子，
        /// 记下每枚芯片的中线。落点跟这把尺子比，不跟占位框摆好之后的实时位置比——
        /// 占位框一挪别的芯片就跟着挪，拿挪完的位置反查落点，指针停在原地也会来回换格。</summary>
        void MeasureSlots()
        {
            _slots.Clear();
            foreach (UIElement c in _chips.Children)
            {
                if (ReferenceEquals(c, _ghost) || ReferenceEquals(c, _add) || ReferenceEquals(c, _drag)) continue;
                var p = c.TranslatePoint(new Point(0, 0), Root);
                _slots.Add(new Slot(_slots.Count, p.X + c.RenderSize.Width / 2, p.Y, c.RenderSize.Height));
            }
        }

        /// <summary>光标此刻落在哪一格：与起拖那一刻定格的尺子比，光标在某枚芯片中线左侧就是它那一格。</summary>
        /// <param name="at">光标在 Root 里的坐标。</param>
        /// <returns>落点下标。</returns>
        int SlotAt(Point at)
        {
            int end = -1;   // 这一行上被光标越过的那一枚之后就是落点；-1 表示光标不在任何一行上
            foreach (var s in _slots)
            {
                if (at.Y < s.Top || at.Y > s.Top + s.Height) continue;
                if (at.X < s.CenterX) return s.Index;
                end = s.Index + 1;
            }
            // 光标不在任何一枚芯片所在的那一行上：保持当前落点，别一路跳到行尾
            return end < 0 ? Math.Clamp(_target, 0, _slots.Count) : end;
        }

        /// <summary>把芯片从装饰层摘回：投影与缩放一并清掉。重铺会造新的芯片，这里只保证不留残影。</summary>
        void DetachLift()
        {
            if (_lift != null)
            {
                AdornerLayer.GetAdornerLayer(_chips)?.Remove(_lift);
                _lift = null;
            }
            if (_drag is not { } chip) return;
            chip.Effect = null;
            chip.RenderTransform = null;
        }

        /// <summary>起拖那一刻定格的一格：落点下标与它在 Root 里的中线、上下边界。</summary>
        /// <param name="Index">这一格在序列里的下标。</param>
        /// <param name="CenterX">芯片中线在 Root 里的横坐标。</param>
        /// <param name="Top">芯片上边界在 Root 里的纵坐标。</param>
        /// <param name="Height">芯片高度。</param>
        readonly record struct Slot(int Index, double CenterX, double Top, double Height);

        /// <summary>拖起期间托着芯片的那一层。装饰层不参与排版：芯片按自己的尺寸画，
        /// 于是它既能跟着光标走，又不在芯片行里占位。</summary>
        sealed class DragAdorner : Adorner
        {
            readonly UIElement _child;
            readonly Size _footprint;

            /// <summary>装配一层。</summary>
            /// <param name="adorned">被装饰的元素，也就是芯片行——这一层跟着它走，也随它一起滚。</param>
            /// <param name="child">拖起的那枚芯片，已从芯片行里摘出来交到这里。</param>
            /// <param name="footprint">卡片原有的布局尺寸，包含外边距。</param>
            public DragAdorner(UIElement adorned, UIElement child, Size footprint) : base(adorned)
            {
                IsHitTestVisible = false;   // 卡片压在谁身上都不抢点击
                _child = child;
                _footprint = footprint;
                AddVisualChild(child);
                AddLogicalChild(child);
            }

            /// <summary>这一层只有一个可视子。</summary>
            /// <returns>恒为 1。</returns>
            protected override int VisualChildrenCount => 1;

            /// <summary>取可视子。</summary>
            /// <param name="index">子下标。</param>
            /// <returns>手上那枚芯片。</returns>
            protected override Visual GetVisualChild(int index) => _child;

            /// <summary>按卡片起拖时的尺寸测量。</summary>
            /// <param name="constraint">装饰层给的约束，不参与。</param>
            /// <returns>恒为 0×0：这一层不为芯片向行要地方。</returns>
            protected override Size MeasureOverride(Size constraint)
            {
                _child.Measure(_footprint);
                return new Size(0, 0);
            }

            /// <summary>以卡片行原点为基准，保留卡片起拖时的占位尺寸。</summary>
            /// <param name="finalSize">装饰层给的矩形，不参与。</param>
            /// <returns>原样返回。</returns>
            protected override Size ArrangeOverride(Size finalSize)
            {
                // 装饰层把这层摆在哪儿由装饰层自己定，芯片的基准必须以芯片行的原点为准：
                // 否则编辑器给的位移是相对装饰层算的，芯片整层偏掉一截，看着就不在光标底下。
                var origin = AdornedElement?.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
                _child.Arrange(new Rect(origin, _footprint));
                return finalSize;
            }
        }

        /// <summary>松手：芯片落进占位框占的那一格，序列按新顺序写回。</summary>
        /// <param name="at">松手处光标在 Root 里的坐标。</param>
        void Drop(Point at)
        {
            if (_drag == null) return;
            Root.ReleaseMouseCapture();
            DetachLift();
            _drag = null;
            if (!_dragging) { _openNode?.Invoke(_dragFrom); return; }
            _dragging = false;
            int from = _dragFrom, to = _target;
            // 落点尺子量的就是「被拖那枚已摘掉」之后的那一行，下标直接就是它在剩余序列里的位置
            var list = _get().ToList();
            if (from >= list.Count) { Render(); return; }
            var moved = list[from];
            list.RemoveAt(from);
            to = Math.Clamp(to, 0, list.Count);
            list.Insert(to, moved);
            _set(list.ToArray());
            Render();
            _ghost = null;
            // 落入：新芯片从松手处滑进它刚在预览里占的那一格，落点与预览必须一致
            _chips.UpdateLayout();
            if (to < _chips.Children.Count && _chips.Children[to] is FrameworkElement landed)
            {
                var slot = landed.TranslatePoint(new Point(0, 0), Root);
                var tt = RowTransforms(landed);
                tt.Item1.X = at.X - _grab.X - slot.X;
                tt.Item1.Y = at.Y - _grab.Y - slot.Y;
                var d = new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.SpringMs));
                var ease = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
                tt.Item1.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(tt.Item1.X, 0, d) { EasingFunction = ease });
                tt.Item1.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(tt.Item1.Y, 0, d) { EasingFunction = ease });
            }
        }

    }
}
