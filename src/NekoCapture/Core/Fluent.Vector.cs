using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml.Linq;

namespace NekoCapture.Core;

/// <summary>在 WPF 视觉树中绘制内嵌 SVG 符号，笔色来自界面主题。</summary>
public sealed class SvgIcon : FrameworkElement
{
    private const double ViewBox = 24;
    private static readonly Lazy<Dictionary<string, (Geometry Geometry, double StrokeWidth, bool Filled)>> Artwork = new(ReadArtwork);

    /// <summary><see cref="Icon"/> 的依赖属性。</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(SvgIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>SVG 符号的稳定标识。</summary>
    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary><see cref="Size"/> 的依赖属性。</summary>
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(SvgIcon),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>图标画布边长，单位为 DIP。</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    /// <summary><see cref="Foreground"/> 的依赖属性。</summary>
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(SvgIcon),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>描边使用的画刷，可从所在控件继承。</summary>
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private Pen? _pen;

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        if (string.IsNullOrEmpty(Icon) || Foreground is not { } ink) return;
        double edge = Math.Min(Size, Math.Min(RenderSize.Width, RenderSize.Height));
        if (edge <= 0) return;
        if (!Artwork.Value.TryGetValue(Icon, out var symbol)) throw new InvalidOperationException($"Unknown SVG icon: {Icon}");
        if (symbol.StrokeWidth > 0 && (_pen?.Brush != ink || _pen.Thickness != symbol.StrokeWidth))
            _pen = new Pen(ink, symbol.StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        double scale = edge / ViewBox;
        drawingContext.PushTransform(new MatrixTransform(scale, 0, 0, scale,
            (RenderSize.Width - edge) / 2, (RenderSize.Height - edge) / 2));
        drawingContext.DrawGeometry(symbol.Filled ? ink : null, symbol.StrokeWidth > 0 ? _pen : null, symbol.Geometry);
        drawingContext.Pop();
    }

    private static Dictionary<string, (Geometry, double, bool)> ReadArtwork()
    {
        using var stream = typeof(SvgIcon).Assembly.GetManifestResourceStream("NekoCapture.interface-icons.svg")
            ?? throw new InvalidOperationException("SVG icon resource is missing.");
        XElement root = XDocument.Load(stream).Root!;
        XNamespace svg = "http://www.w3.org/2000/svg";
        double width = double.Parse((string)root.Attribute("stroke-width")!, CultureInfo.InvariantCulture);
        var symbols = new Dictionary<string, (Geometry, double, bool)>(StringComparer.Ordinal);
        foreach (var symbol in root.Descendants(svg + "symbol"))
        {
            var geometry = new GeometryGroup();
            foreach (var path in symbol.Elements(svg + "path"))
                geometry.Children.Add(Geometry.Parse((string)path.Attribute("d")!));
            geometry.Freeze();
            double strokeWidth = symbol.Attribute("stroke-width") is { } stroke
                ? double.Parse(stroke.Value, CultureInfo.InvariantCulture) : width;
            if ((string?)symbol.Attribute("stroke") == "none") strokeWidth = 0;
            symbols.Add((string)symbol.Attribute("id")!, (geometry, strokeWidth, (string?)symbol.Attribute("fill") == "currentColor"));
        }
        return symbols;
    }
}

/// <summary>设置与编辑器共用的矢量图标入口。</summary>
public static partial class Fluent
{
    private static string VectorNamespace => "clr-namespace:NekoCapture.Core;assembly=" + typeof(SvgIcon).Assembly.GetName().Name;

    /// <summary>创建使用主题笔色、在槽位内居中的 SVG 图标。</summary>
    /// <param name="icon">SVG 符号标识。</param>
    /// <param name="size">图标画布边长，单位为 DIP。</param>
    /// <param name="foreground">指定笔色，空值继承所在控件的笔色。</param>
    /// <returns>可放入控件内容或布局的图标。</returns>
    internal static SvgIcon Vector(string icon, double size, Brush? foreground = null)
    {
        var visual = new SvgIcon { Icon = icon, Size = size, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        if (foreground != null) visual.Foreground = foreground;
        return visual;
    }
}
