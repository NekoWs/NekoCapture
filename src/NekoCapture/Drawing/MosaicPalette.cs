using System.Drawing;

namespace NekoCapture.Drawing;

/// <summary>保留局部色调的马赛克。随机扰动用于弱化细节，不能替代完全遮挡。</summary>
internal static class MosaicPalette
{
    /// <summary>计算色块的平均颜色，轻微扰动后在相邻块之间做局部交换。</summary>
    /// <param name="source">标注之前的 BGRA 像素。</param>
    /// <param name="stride">画布每行的像素数。</param>
    /// <param name="area">已与画布相交的马赛克范围。</param>
    /// <param name="block">每块边长，单位为像素。</param>
    /// <param name="salt">仅由当前标注决定的随机盐。</param>
    /// <param name="colors">按行接收不透明色块。</param>
    /// <param name="columns">色表列数。</param>
    /// <param name="rows">色表行数。</param>
    internal static void Sample(byte[] source, int stride, Rectangle area, int block, Guid salt,
        uint[] colors, int columns, int rows)
    {
        // 末行末列不足一块时向内扩展采样区，避免窄边直接暴露原始像素。
        int w = Math.Min(block, area.Width), h = Math.Min(block, area.Height);
        for (int row = 0; row < rows; row++)
        for (int column = 0; column < columns; column++)
        {
            int x = Math.Min(area.Left + column * block, area.Right - w);
            int y = Math.Min(area.Top + row * block, area.Bottom - h);
            uint noise = unchecked((uint)HashCode.Combine(salt, column, row));
            colors[row * columns + column] = Average(source, stride, x, y, w, h, noise);
        }

        // 每个 2×2 小组最多交换一对水平或垂直邻块。盐与坐标都不随帧号或底图变化。
        for (int row = 0; row < rows; row += 2)
        for (int column = 0; column < columns; column += 2)
        {
            int choice = HashCode.Combine(salt, column, row, 1) & 7;
            if (choice >= 5) continue;
            bool across = (choice & 1) == 0;
            int x = column, y = row;
            if ((choice & 2) != 0)
            {
                if (across && row + 1 < rows) y++;
                if (!across && column + 1 < columns) x++;
            }
            if (across ? x + 1 >= columns : y + 1 >= rows) continue;
            int i = y * columns + x, j = i + (across ? 1 : columns);
            (colors[i], colors[j]) = (colors[j], colors[i]);
        }
    }

    private static uint Average(byte[] source, int stride, int x, int y, int w, int h, uint noise)
    {
        long b = 0, g = 0, r = 0;
        for (int row = y; row < y + h; row++)
        {
            int i = (row * stride + x) * 4;
            for (int end = i + w * 4; i < end; i += 4)
            {
                int a = source[i + 3];
                int white = (255 - a) * 255;
                b += source[i] * a + white;
                g += source[i + 1] * a + white;
                r += source[i + 2] * a + white;
            }
        }

        // 先按白底合成，再将通道均值分档。三个通道共享主要亮度扰动，只保留轻微色差。
        long divisor = 255L * 255 * w * h;
        int light = (int)(noise % 25) - 12;
        uint Channel(long sum, int shift)
        {
            int level = (int)((sum * 30 + divisor / 2) / divisor);
            int tint = (int)((noise >> shift) % 5) - 2;
            return (uint)Math.Clamp(7 + level * 8 + light + tint, 0, 255);
        }
        return 0xff000000u | Channel(r, 8) << 16 | Channel(g, 16) << 8 | Channel(b, 24);
    }
}
