using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>逐字滚动标题的绘制层，保留标签自身的布局和无障碍语义。</summary>
internal sealed class RollingTitle : FrameworkElement
{
    private readonly TextBlock _label;
    private readonly DrawingVisual _visual = new();
    private readonly Dictionary<string, DrawingGroup> _layers = new();
    private DrawingGroup? _active;
    private int _generation;

    /// <summary>建立与标题共享布局的绘制层。</summary>
    /// <param name="label">负责标题排版和无障碍文本的控件。</param>
    internal RollingTitle(TextBlock label)
    {
        _label = label;
        IsHitTestVisible = false;
        ClipToBounds = true;
        AddVisualChild(_visual);
        Unloaded += (_, _) => Finish();
        SizeChanged += (_, _) =>
        {
            if (_active != null) DrawTitle(_label.Text, _active);
        };
    }

    /// <summary>装配静态标题，并在首次布局完成后入场。</summary>
    /// <param name="label">负责标题排版和无障碍文本的控件。</param>
    /// <returns>跟随标题尺寸的单行容器。</returns>
    internal static Grid WithEntrance(TextBlock label)
    {
        var roll = new RollingTitle(label);
        var host = new Grid { Children = { label, roll } };
        host.Loaded += EnterOnLoad;
        return host;

        void EnterOnLoad(object sender, RoutedEventArgs args)
        {
            host.Loaded -= EnterOnLoad;
            roll.Enter();
        }
    }

    /// <inheritdoc/>
    protected override int VisualChildrenCount => 1;

    /// <inheritdoc/>
    protected override Visual GetVisualChild(int index) => _visual;

    /// <summary>设置目标标题，将正在显示的标题接续到新标题。</summary>
    /// <param name="title">目标标题。</param>
    /// <param name="animate">是否播放过渡。</param>
    internal void SetTitle(string title, bool animate)
    {
        string previous = _label.Text;
        if (title == previous) return;
        _label.Text = title;
        if (!animate || !CanAnimate(title)) { Finish(); return; }
        if (_layers.Count == 0 && previous.Length > 0)
            _layers.Add(previous, _active = CreateLayer(previous, 1, 0));
        RollIn(title, Fluent.Motion.TitleEntranceDelayMs);
    }

    /// <summary>播放窗口首次打开时的标题入场。</summary>
    internal void Enter()
    {
        if (CanAnimate(_label.Text)) RollIn(_label.Text, 0);
    }

    private bool CanAnimate(string title) => SystemParameters.ClientAreaAnimation && title.Length > 0
        && _label.ActualWidth > 1 && _label.ActualHeight > 1;

    private void RollIn(string title, int leadMs)
    {
        int generation = ++_generation;
        double lineHeight = _label.ActualHeight;
        if (!_layers.TryGetValue(title, out var incoming))
            _layers.Add(title, incoming = CreateLayer(title, 0, lineHeight));
        var glyphs = incoming.Children.OfType<DrawingGroup>().ToArray();
        double layerOpacity = incoming.Opacity;
        double layerY = Shift(incoming).Y;
        double exitY = layerOpacity > 0 && glyphs.Any(glyph => glyph.Opacity > 0 && Shift(glyph).Y + layerY < 0)
            ? lineHeight : -lineHeight;
        if (_active != null && _active != incoming) RollOut(_active, exitY);
        _active = incoming;
        foreach (var item in _layers.ToArray())
            if (item.Value != incoming && item.Value.Opacity <= 0) _layers.Remove(item.Key);

        SetPose(incoming, 1, 0);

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
            double opacity = layerOpacity * glyph.Opacity;
            double delay = opacity > 0 ? 0 : leadMs + i * step;
            double fromY = opacity > 0 ? shift.Y + layerY : lineHeight;
            var roll = Start(shift, TranslateTransform.YProperty, Roll(fromY, 0, durationMs, delay));
            Start(glyph, DrawingGroup.OpacityProperty, Roll(opacity, 1, Fluent.Motion.QuickMs, delay));
            if (delay < lastDelay) continue;
            lastDelay = delay;
            lastRoll = roll;
        }
        if (lastRoll != null)
            lastRoll.Completed += (_, _) => { if (generation == _generation) Finish(); };
    }

    private static void RollOut(DrawingGroup layer, double exitY)
    {
        var glyphs = layer.Children.OfType<DrawingGroup>().ToArray();
        if (glyphs.All(glyph => glyph.Opacity <= 0))
        {
            layer.Opacity = 0;
            return;
        }
        // 位移与透明度在退出前归入一张标题层，以两个时钟继续当前画面。
        foreach (var glyph in glyphs) SetPose(glyph, glyph.Opacity, Shift(glyph).Y);
        var fade = new DoubleAnimation(layer.Opacity, 0, TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs))
        { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
        Start(layer, DrawingGroup.OpacityProperty, fade);
        var shift = Shift(layer);
        Start(shift, TranslateTransform.YProperty, Roll(shift.Y, exitY, Fluent.Motion.PageEntranceMs, 0));
    }

    private static void SetPose(DrawingGroup layer, double opacity, double y)
    {
        var shift = Shift(layer);
        layer.BeginAnimation(DrawingGroup.OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        layer.Opacity = opacity;
        shift.Y = y;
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
        var layer = new DrawingGroup { Transform = new TranslateTransform() };
        DrawTitle(title, layer, opacity, rise);
        return layer;
    }

    private void DrawTitle(string title, DrawingGroup layer, double opacity = 1, double rise = 0)
    {
        double width = Math.Max(1, _label.ActualWidth);
        double height = Math.Max(1, _label.ActualHeight);
        var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch);
        var ink = _label.Foreground.CloneCurrentValue();
        var text = new FormattedText(title, _label.Language.GetSpecificCulture(), _label.FlowDirection,
            typeface, _label.FontSize, ink, null, TextOptions.GetTextFormattingMode(_label),
            VisualTreeHelper.GetDpi(_label).PixelsPerDip)
        {
            MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        double baseline = _label.BaselineOffset;
        var origin = new Point(0, double.IsNaN(baseline) ? Math.Max(0, (height - text.Height) / 2) : baseline - text.Baseline);
        var line = new DrawingGroup();
        using (var drawing = line.Open()) drawing.DrawText(text, origin);
        if (line.CanFreeze) line.Freeze();

        // 共用完整排版的字形，只分割绘制区域，保留连字、组合字符和省略号的位置。
        var starts = new SortedSet<double>();
        int[] elements = StringInfo.ParseCombiningCharacters(title);
        for (int i = 0; i < elements.Length; i++)
        {
            int start = elements[i];
            int end = i + 1 < elements.Length ? elements[i + 1] : title.Length;
            if (string.IsNullOrWhiteSpace(title.Substring(start, end - start))) continue;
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
        _active = null;
        using (_visual.RenderOpen()) { }
        _label.Opacity = 1;
    }
}
