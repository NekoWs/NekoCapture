using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置页标题用原始文本排版和逐字滚动的临时绘制层。</summary>
public sealed partial class SettingsWindow
{
    private sealed class SettingsTitleVisual : FrameworkElement
    {
        private sealed record Glyph(int Index, DrawingGroup Drawing, TranslateTransform Shift);

        private readonly TextBlock _label;
        private readonly DrawingVisual _visual = new();
        private List<Glyph> _glyphs = new();
        private int _generation;

        /// <summary>建立与标题文本共享布局的绘制层。</summary>
        /// <param name="label">负责排版和辅助技术的标题。</param>
        public SettingsTitleVisual(TextBlock label)
        {
            _label = label;
            IsHitTestVisible = false;
            ClipToBounds = true;
            AddVisualChild(_visual);
            Unloaded += (_, _) => Finish();
        }

        /// <inheritdoc/>
        protected override int VisualChildrenCount => 1;

        /// <inheritdoc/>
        protected override Visual GetVisualChild(int index) => _visual;

        /// <summary>切换标题，接续正在显示的字形位置。</summary>
        /// <param name="title">目标标题。</param>
        /// <param name="animate">是否使用逐字过渡。</param>
        public void SetTitle(string title, bool animate)
        {
            string previous = _label.Text;
            _label.Text = title;
            ++_generation;
            double width = _label.ActualWidth, height = _label.ActualHeight;
            if (!animate || width <= 1 || height <= 1 || previous.Length == 0)
            {
                Finish();
                return;
            }

            var outgoing = _glyphs.Count == 0 ? Shape(previous, width, height)
                : _glyphs.Where(glyph => glyph.Drawing.Opacity > 0.01 && Math.Abs(glyph.Shift.Y) < height).ToList();
            var incoming = Shape(title, width, height);
            _glyphs = [.. outgoing, .. incoming];
            if (_glyphs.Count == 0) { Finish(); return; }
            _label.Opacity = 0;
            using (var drawing = _visual.RenderOpen())
                foreach (var glyph in _glyphs) drawing.DrawDrawing(glyph.Drawing);

            int lastIndex = _glyphs.Max(glyph => glyph.Index);
            double step = Math.Min(Fluent.Motion.TitleCharacterStaggerMs,
                Fluent.CascadeStepMs(lastIndex + 1, Fluent.Motion.EnterMs, Fluent.Motion.EnterMs + Fluent.Motion.QuickMs));
            int generation = _generation;
            var last = _glyphs.Last(glyph => glyph.Index == lastIndex);
            foreach (var glyph in outgoing) Move(glyph, entering: false);
            foreach (var glyph in incoming) Move(glyph, entering: true);

            void Move(Glyph glyph, bool entering)
            {
                double opacity = entering ? 0 : glyph.Drawing.Opacity;
                double toOpacity = entering ? 1 : 0;
                double fromY = entering ? height : glyph.Shift.Y;
                double toY = entering ? 0 : -height;
                var delay = TimeSpan.FromMilliseconds(step * glyph.Index);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                glyph.Drawing.Opacity = toOpacity;
                glyph.Shift.Y = toY;
                var fade = DelayedMotion(opacity, toOpacity, delay, ease);
                if (ReferenceEquals(glyph, last)) fade.Completed += (_, _) => { if (generation == _generation) Finish(); };
                glyph.Drawing.BeginAnimation(DrawingGroup.OpacityProperty, fade);
                glyph.Shift.BeginAnimation(TranslateTransform.YProperty, DelayedMotion(fromY, toY, delay, ease));
            }
        }

        private List<Glyph> Shape(string title, double width, double height)
        {
            var glyphs = new List<Glyph>();
            if (title.Length == 0) return glyphs;
            var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
            var text = new FormattedText(title, _label.Language.GetSpecificCulture(), _label.FlowDirection,
                typeface, _label.FontSize, _label.Foreground, null, TextOptions.GetTextFormattingMode(_label),
                VisualTreeHelper.GetDpi(_label).PixelsPerDip)
            {
                MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            var line = new DrawingGroup();
            double baselineTop = Math.Max(0, (height - text.Height) / 2);
            var origin = new Point(0, baselineTop);
            using (var drawing = line.Open()) drawing.DrawText(text, origin);
            int[] indexes = StringInfo.ParseCombiningCharacters(title);
            for (int index = 0; index < indexes.Length; index++)
            {
                int start = indexes[index];
                int end = index < indexes.Length - 1 ? indexes[index + 1] : title.Length;
                var bounds = text.BuildHighlightGeometry(origin, start, end - start)?.Bounds ?? Rect.Empty;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Left >= width) continue;
                var clip = new RectangleGeometry(new Rect(bounds.Left, 0, Math.Min(bounds.Right, width) - bounds.Left, height));
                var shift = new TranslateTransform();
                var drawing = new DrawingGroup { Transform = shift, ClipGeometry = clip, Children = { line } };
                glyphs.Add(new Glyph(glyphs.Count, drawing, shift));
            }
            return glyphs;
        }

        private void Finish()
        {
            _generation++;
            foreach (var glyph in _glyphs)
            {
                glyph.Drawing.BeginAnimation(DrawingGroup.OpacityProperty, null);
                glyph.Shift.BeginAnimation(TranslateTransform.YProperty, null);
            }
            _glyphs.Clear();
            using (_visual.RenderOpen()) { }
            _label.Opacity = 1;
        }
    }
}
