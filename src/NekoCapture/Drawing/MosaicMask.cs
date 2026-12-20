using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using NekoCapture.Core;

namespace NekoCapture.Drawing;

/// <summary>已裁到帧内的马赛克。普通模式保留局部色调，完全遮挡模式不取底图像素。</summary>
internal readonly struct MosaicMask
{
    private readonly Guid _salt;
    private readonly bool _hideSource;

    /// <summary>实际覆盖的像素范围，右边和下边不包含在内。</summary>
    internal Rectangle Bounds { get; }

    /// <summary>方块边长，单位为帧像素。</summary>
    internal int Block { get; }

    /// <summary>在帧内指定像素区域创建一张不透明遮罩。</summary>
    /// <param name="bounds">已与画布相交的像素范围。</param>
    /// <param name="block">色块边长，至少为一个像素。</param>
    /// <param name="salt">一笔标注在预览、撤销和导出中共享的随机盐。</param>
    /// <param name="hideSource">是否完全放弃底图颜色。</param>
    internal MosaicMask(Rectangle bounds, int block, Guid salt, bool hideSource = false)
    {
        Bounds = bounds;
        Block = Math.Max(1, block);
        _salt = salt;
        _hideSource = hideSource;
    }

    /// <summary>按两个对角点向外取整，覆盖与拖框相交的全部像素。</summary>
    /// <param name="annotation">使用全帧归一化坐标的马赛克标注。</param>
    /// <param name="width">帧宽，单位为像素。</param>
    /// <param name="height">帧高，单位为像素。</param>
    /// <returns>可直接用于预览或写入帧的遮罩，空选区返回空矩形。</returns>
    internal static MosaicMask From(Annotation annotation, int width, int height)
    {
        if (annotation.Points.Count < 2) return default;
        var a = annotation.Points[0];
        var b = annotation.Points[1];
        if (a.X == b.X || a.Y == b.Y) return default;
        int left = (int)MathF.Floor(Math.Clamp(Math.Min(a.X, b.X), 0, 1) * width);
        int top = (int)MathF.Floor(Math.Clamp(Math.Min(a.Y, b.Y), 0, 1) * height);
        int right = (int)MathF.Ceiling(Math.Clamp(Math.Max(a.X, b.X), 0, 1) * width);
        int bottom = (int)MathF.Ceiling(Math.Clamp(Math.Max(a.Y, b.Y), 0, 1) * height);
        if (left >= right || top >= bottom) return default;
        return new MosaicMask(Rectangle.FromLTRB(left, top, right, bottom),
            MosaicBlock.Px(annotation.Thickness, width, height), annotation.MosaicSalt, annotation.HideMosaicSource);
    }

    /// <summary>仅从标注盐和局部网格坐标取不透明灰蓝色，同一笔在播放中保持静止。</summary>
    /// <param name="column">从零开始的色块列。</param>
    /// <param name="row">从零开始的色块行。</param>
    /// <returns>按小端 BGRA 排列的像素。</returns>
    private uint Pixel(int column, int row)
    {
        uint step = (uint)(HashCode.Combine(_salt, column, row) & 15);
        return 0xff485361u + step * 0x070707u;
    }

    /// <summary>预览和导出共用每块一个像素的色表。极小区域不直接传出单个像素的颜色。</summary>
    /// <param name="bgra">标注之前的紧凑帧，完全遮挡时不读取。</param>
    /// <param name="width">原帧行宽，单位为像素。</param>
    /// <returns>按行排列的不透明色块。</returns>
    internal uint[] Palette(byte[] bgra, int width)
    {
        if (Bounds.IsEmpty) return [];
        int columns = (Bounds.Width - 1) / Block + 1;
        int rows = (Bounds.Height - 1) / Block + 1;
        var colors = new uint[columns * rows];
        if (!_hideSource && (long)Bounds.Width * Bounds.Height >= 16)
            MosaicPalette.Sample(bgra, width, Bounds, Block, _salt, colors, columns, rows);
        else
            for (int row = 0; row < rows; row++)
            for (int col = 0; col < columns; col++)
                colors[row * columns + col] = Pixel(col, row);
        return colors;
    }

    /// <summary>先固定色表，再按行完整替换全部四个通道。</summary>
    /// <param name="bgra">紧凑的 BGRA 画布。</param>
    /// <param name="width">画布像素宽度。</param>
    internal void Fill(byte[] bgra, int width)
    {
        if (Bounds.IsEmpty) return;
        var colors = Palette(bgra, width);
        int index = 0;
        var pixels = MemoryMarshal.Cast<byte, uint>(bgra.AsSpan());
        for (int y = 0; y < Bounds.Height;)
        {
            var line = pixels.Slice((Bounds.Y + y) * width + Bounds.X, Bounds.Width);
            for (int x = 0; x < line.Length;)
            {
                int length = Math.Min(Block, line.Length - x);
                line.Slice(x, length).Fill(colors[index++]);
                x += length;
            }
            int rows = Math.Min(Block, Bounds.Height - y);
            for (int dy = 1; dy < rows; dy++)
                line.CopyTo(pixels.Slice((Bounds.Y + y + dy) * width + Bounds.X, Bounds.Width));
            y += rows;
        }
    }

    /// <summary>在没有可读像素源的独立 GDI+ 画布上采用完全遮挡。</summary>
    /// <param name="graphics">按帧像素定位的绘图上下文。</param>
    internal void Render(Graphics graphics)
    {
        if (Bounds.IsEmpty) return;
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using var brush = new SolidBrush(Color.Black);
            for (int y = 0; y < Bounds.Height; y += Block)
            for (int x = 0; x < Bounds.Width; x += Block)
            {
                brush.Color = Color.FromArgb(unchecked((int)Pixel(x / Block, y / Block)));
                graphics.FillRectangle(brush, Bounds.X + x, Bounds.Y + y,
                    Math.Min(Block, Bounds.Width - x), Math.Min(Block, Bounds.Height - y));
            }
        }
        finally { graphics.Restore(state); }
    }
}
