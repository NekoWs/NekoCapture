using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置标题逐字滚入，排版与无障碍文本即时更新。</summary>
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
            RollIn(title, Fluent.Motion.TitleEntranceDelayMs);
        }

        /// <summary>播放窗口首次打开时的标题入场。</summary>
        public void Enter()
        {
            if (CanAnimate(_label.Text)) RollIn(_label.Text, 0);
        }

        private bool CanAnimate(string title) => title.Length > 0 && _label.ActualWidth > 1 && _label.ActualHeight > 1;

        private void RollIn(string title, int leadMs)
        {
            int generation = ++_generation;
            double lineHeight = _label.ActualHeight;
            if (!_layers.TryGetValue(title, out var incoming))
                _layers.Add(title, incoming = CreateLayer(title, 0, lineHeight));
            var glyphs = incoming.Children.OfType<DrawingGroup>().ToArray();
            double exitY = glyphs.Any(glyph => glyph.Opacity > 0 && Shift(glyph).Y < 0) ? lineHeight : -lineHeight;
            foreach (var (name, layer) in _layers.ToArray())
            {
                if (layer == incoming) continue;
                var outgoing = layer.Children.OfType<DrawingGroup>().ToArray();
                if (outgoing.All(glyph => glyph.Opacity <= 0))
                {
                    _layers.Remove(name);
                    continue;
                }
                foreach (var glyph in outgoing)
                {
                    var fadeOut = new DoubleAnimation(glyph.Opacity, 0, TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs))
                    { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
                    Start(glyph, DrawingGroup.OpacityProperty, fadeOut);
                    var shift = Shift(glyph);
                    Start(shift, TranslateTransform.YProperty, Roll(shift.Y, exitY, Fluent.Motion.PageEntranceMs, 0));
                }
            }

            _label.Opacity = 0;
            using (var drawing = _visual.RenderOpen())
            {
                foreach (var layer in _layers.Values)
                    if (layer != incoming) drawing.DrawDrawing(layer);
                drawing.DrawDrawing(incoming);
            }

            const int durationMs = Fluent.Motion.EnterMs;
            double step = Fluent.CascadeStepMs(glyphs.Length, durationMs, durationMs + Fluent.Motion.CascadeSpreadMs);
            double lastDelay = -1;
            AnimationClock? lastRoll = null;
            for (int i = 0; i < glyphs.Length; i++)
            {
                var glyph = glyphs[i];
                var shift = Shift(glyph);
                double opacity = glyph.Opacity;
                double delay = opacity > 0 ? 0 : leadMs + i * step;
                double fromY = opacity > 0 ? shift.Y : lineHeight;
                var roll = Start(shift, TranslateTransform.YProperty, Roll(fromY, 0, durationMs, delay));
                Start(glyph, DrawingGroup.OpacityProperty, Roll(opacity, 1, Fluent.Motion.QuickMs, delay));
                if (delay < lastDelay) continue;
                lastDelay = delay;
                lastRoll = roll;
            }
            if (lastRoll != null)
                lastRoll.Completed += (_, _) => { if (generation == _generation) Finish(); };
        }

        private static TranslateTransform Shift(DrawingGroup glyph) => (TranslateTransform)glyph.Transform;

        private static DoubleAnimationUsingKeyFrames Roll(double from, double to, int durationMs, double delayMs)
        {
            var motion = Fluent.NavigationMotion(from, to, durationMs, delayMs);
            motion.FillBehavior = FillBehavior.HoldEnd;
            return motion;
        }

        private static AnimationClock Start(Animatable target, DependencyProperty property, AnimationTimeline motion)
        {
            var clock = motion.CreateClock();
            target.ApplyAnimationClock(property, clock);
            clock.Controller?.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
            return clock;
        }

        private DrawingGroup CreateLayer(string title, double opacity, double rise)
        {
            var layer = new DrawingGroup();
            DrawTitle(title, layer, opacity, rise);
            return layer;
        }

        private void DrawTitle(string title, DrawingGroup layer, double opacity = 1, double rise = 0)
        {
            double width = Math.Max(1, _label.ActualWidth);
            double height = Math.Max(1, _label.ActualHeight);
            var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            var text = new FormattedText(title, _label.Language.GetSpecificCulture(), _label.FlowDirection,
                typeface, _label.FontSize, _label.Foreground, null, TextOptions.GetTextFormattingMode(_label),
                VisualTreeHelper.GetDpi(_label).PixelsPerDip)
            {
                MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            var origin = new Point(0, Math.Max(0, (height - text.Height) / 2));
            var line = new DrawingGroup();
            using (var drawing = line.Open()) drawing.DrawText(text, origin);

            // 共用完整排版的字形，只分割绘制区域，保留连字、组合字符和省略号的位置。
            var starts = new SortedSet<double>();
            int[] elements = StringInfo.ParseCombiningCharacters(title);
            for (int i = 0; i < elements.Length; i++)
            {
                int start = elements[i];
                int end = i + 1 < elements.Length ? elements[i + 1] : title.Length;
                if (title.AsSpan(start, end - start).Trim().IsEmpty) continue;
                var bounds = text.BuildHighlightGeometry(origin, start, end - start)?.Bounds ?? Rect.Empty;
                if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Left < width)
                    starts.Add(Math.Max(0, bounds.Left));
            }
            double[] edges = [0, .. starts.Skip(1), width];
            int count = edges.Length - 1;
            if (layer.Children.Count == 0)
                for (int i = 0; i < count; i++)
                    layer.Children.Add(new DrawingGroup { Opacity = opacity, Transform = new TranslateTransform(0, rise) });

            int visible = Math.Min(count, layer.Children.Count);
            for (int i = 0; i < layer.Children.Count; i++)
            {
                var glyph = (DrawingGroup)layer.Children[i];
                double right = i + 1 < visible ? edges[i + 1] : width;
                glyph.ClipGeometry = i < visible ? new RectangleGeometry(new Rect(edges[i], 0, right - edges[i], height)) : Geometry.Empty;
                glyph.Children.Clear();
                glyph.Children.Add(line);
            }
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
