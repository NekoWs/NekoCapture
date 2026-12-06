using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置标题保留文本布局，以绘制层错峰淡入可见字形。</summary>
public sealed partial class SettingsWindow
{
    private sealed class SettingsTitleVisual : FrameworkElement
    {
        private readonly TextBlock _label;
        private readonly DrawingVisual _visual = new();
        private readonly List<DrawingGroup> _layers = new();
        private int _generation;

        /// <summary>建立与标题共享布局的绘制层。</summary>
        /// <param name="label">负责标题排版和无障碍文本的控件。</param>
        public SettingsTitleVisual(TextBlock label)
        {
            _label = label;
            IsHitTestVisible = false;
            ClipToBounds = true;
            AddVisualChild(_visual);
            Unloaded += (_, _) => Finish();
            SizeChanged += (_, args) => { if (args.WidthChanged && _layers.Count > 0) Finish(); };
        }

        /// <inheritdoc/>
        protected override int VisualChildrenCount => 1;

        /// <inheritdoc/>
        protected override Visual GetVisualChild(int index) => _visual;

        /// <summary>更新实际标题，绘制可中断的字形入场。</summary>
        /// <param name="title">目标标题。</param>
        /// <param name="animate">是否使用入场动效。</param>
        public void SetTitle(string title, bool animate)
        {
            _label.Text = title;
            Finish();
            double width = _label.ActualWidth, height = _label.ActualHeight;
            if (!animate || width <= 1 || height <= 1 || title.Length == 0) return;

            var (text, line, origin) = Format(title, width, height);
            var incoming = new List<DrawingGroup>();
            int[] indexes = StringInfo.ParseCombiningCharacters(title);
            for (int i = 0; i < indexes.Length; i++)
            {
                int start = indexes[i];
                int end = i + 1 < indexes.Length ? indexes[i + 1] : title.Length;
                var bounds = text.BuildHighlightGeometry(origin, start, end - start)?.Bounds ?? Rect.Empty;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Left >= width) continue;
                incoming.Add(new DrawingGroup
                {
                    ClipGeometry = new RectangleGeometry(new Rect(bounds.Left, 0, Math.Min(bounds.Right, width) - bounds.Left, height)),
                    Children = { line },
                });
            }
            if (incoming.Count == 0) return;

            _label.Opacity = 0;
            _layers.AddRange(incoming);
            using (var drawing = _visual.RenderOpen())
                foreach (var glyph in incoming) drawing.DrawDrawing(glyph);

            double step = Math.Min(Fluent.Motion.PageStaggerMs * 0.2, Fluent.Motion.PageStaggerMs / (double)Math.Max(1, incoming.Count - 1));
            int generation = _generation;
            for (int i = 0; i < incoming.Count; i++)
            {
                var clock = Fade(incoming[i], 0.74, 1, Fluent.Motion.TabSelectionMs, step * i);
                if (i == incoming.Count - 1)
                    clock.Completed += (_, _) => { if (generation == _generation) Finish(); };
            }
        }

        private static AnimationClock Fade(DrawingGroup layer, double from, double to, int ms, double delay)
        {
            layer.Opacity = to;
            var clock = Fluent.NavigationMotion(from, to, ms, delay).CreateClock();
            layer.ApplyAnimationClock(DrawingGroup.OpacityProperty, clock);
            clock.Controller?.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
            return clock;
        }

        private (FormattedText Text, DrawingGroup Line, Point Origin) Format(string title, double width, double height)
        {
            var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            var text = new FormattedText(title, _label.Language.GetSpecificCulture(), _label.FlowDirection,
                typeface, _label.FontSize, _label.Foreground, null, TextOptions.GetTextFormattingMode(_label),
                VisualTreeHelper.GetDpi(_label).PixelsPerDip)
            {
                MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            var line = new DrawingGroup();
            var origin = new Point(0, Math.Max(0, (height - text.Height) / 2));
            using (var drawing = line.Open()) drawing.DrawText(text, origin);
            return (text, line, origin);
        }

        private void Finish()
        {
            _generation++;
            foreach (var layer in _layers) layer.BeginAnimation(DrawingGroup.OpacityProperty, null);
            _layers.Clear();
            using (_visual.RenderOpen()) { }
            _label.Opacity = 1;
        }
    }
}
