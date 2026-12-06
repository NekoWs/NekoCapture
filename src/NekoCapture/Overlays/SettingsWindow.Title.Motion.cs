using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置标题沿同一基线滑动交接，排版与无障碍文本即时更新。</summary>
public sealed partial class SettingsWindow
{
    private sealed class SettingsTitleVisual : FrameworkElement
    {
        private readonly TextBlock _label;
        private readonly DrawingVisual _visual = new();
        private readonly Dictionary<string, DrawingGroup> _layers = new();
        private int _generation;

        /// <summary>建立与标题共享布局的绘制层。</summary>
        /// <param name="label">负责标题排版和无障碍文本的控件。</param>
        public SettingsTitleVisual(TextBlock label)
        {
            _label = label;
            IsHitTestVisible = false;
            ClipToBounds = true;
            var feather = new LinearGradientBrush(new GradientStopCollection
            {
                new(Colors.Transparent, 0), new(Colors.White, 0.10),
                new(Colors.White, 0.90), new(Colors.Transparent, 1),
            }, new Point(0.5, 0), new Point(0.5, 1));
            feather.Freeze();
            OpacityMask = feather;
            AddVisualChild(_visual);
            Unloaded += (_, _) => Finish();
            SizeChanged += (_, _) =>
            {
                foreach (var (title, layer) in _layers) DrawTitle(title, layer);
            };
        }

        /// <inheritdoc/>
        protected override int VisualChildrenCount => 1;

        /// <inheritdoc/>
        protected override Visual GetVisualChild(int index) => _visual;

        /// <summary>设置目标标题，将正在显示的标题接续到新标题。</summary>
        /// <param name="title">目标标题。</param>
        /// <param name="animate">是否播放过渡。</param>
        public void SetTitle(string title, bool animate)
        {
            string previous = _label.Text;
            _label.Text = title;
            if (!animate || !CanAnimate(title)) { Finish(); return; }
            if (_layers.Count == 0 && previous.Length > 0)
                _layers.Add(previous, CreateLayer(previous, 1, 0));
            Play(title, Fluent.Motion.TitleEntranceDelayMs);
        }

        /// <summary>播放窗口首次打开时的标题入场。</summary>
        public void Enter()
        {
            if (CanAnimate(_label.Text)) Play(_label.Text, 0);
        }

        private bool CanAnimate(string title) => title.Length > 0 && _label.ActualWidth > 1 && _label.ActualHeight > 1;

        private void Play(string title, int delayMs)
        {
            int generation = ++_generation;
            double lineHeight = _label.ActualHeight;
            if (!_layers.TryGetValue(title, out var incoming))
                _layers.Add(title, incoming = CreateLayer(title, 0, lineHeight));
            var slide = (TranslateTransform)incoming.Transform;
            double exitY = slide.Y < 0 ? lineHeight : -lineHeight;
            foreach (var (name, layer) in _layers.ToArray())
            {
                if (layer == incoming) continue;
                if (layer.Opacity <= 0)
                {
                    _layers.Remove(name);
                    continue;
                }
                var shift = (TranslateTransform)layer.Transform;
                var fadeOut = new DoubleAnimation(layer.Opacity, 0, TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs))
                { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
                Start(layer, DrawingGroup.OpacityProperty, fadeOut);
                var moveOut = Fluent.NavigationMotion(shift.Y, exitY, Fluent.Motion.PageEntranceMs);
                moveOut.FillBehavior = FillBehavior.HoldEnd;
                Start(shift, TranslateTransform.YProperty, moveOut);
            }

            _label.Opacity = 0;
            using (var drawing = _visual.RenderOpen())
            {
                foreach (var layer in _layers.Values)
                    if (layer != incoming) drawing.DrawDrawing(layer);
                drawing.DrawDrawing(incoming);
            }

            double opacity = incoming.Opacity;
            int delay = opacity > 0 ? 0 : delayMs;
            Start(slide, TranslateTransform.YProperty, Fluent.NavigationMotion(slide.Y, 0, Fluent.Motion.PageEntranceMs, delay));
            var fade = Fluent.NavigationMotion(opacity, 1, Fluent.Motion.PageEntranceMs, delay);
            fade.Completed += (_, _) => { if (generation == _generation) Finish(); };
            Start(incoming, DrawingGroup.OpacityProperty, fade);
        }

        private static void Start(Animatable target, DependencyProperty property, AnimationTimeline motion)
        {
            var clock = motion.CreateClock();
            target.ApplyAnimationClock(property, clock);
            clock.Controller?.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        }

        private DrawingGroup CreateLayer(string title, double opacity, double rise)
        {
            var layer = new DrawingGroup { Opacity = opacity, Transform = new TranslateTransform(0, rise) };
            DrawTitle(title, layer);
            return layer;
        }

        private void DrawTitle(string title, DrawingGroup layer)
        {
            var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            var text = new FormattedText(title, _label.Language.GetSpecificCulture(), _label.FlowDirection,
                typeface, _label.FontSize, _label.Foreground, null, TextOptions.GetTextFormattingMode(_label),
                VisualTreeHelper.GetDpi(_label).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, _label.ActualWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            using var drawing = layer.Open();
            drawing.DrawText(text, new Point(0, Math.Max(0, (_label.ActualHeight - text.Height) / 2)));
        }

        private void Finish()
        {
            _generation++;
            _layers.Clear();
            using (_visual.RenderOpen()) { }
            _label.Opacity = 1;
        }
    }
}
