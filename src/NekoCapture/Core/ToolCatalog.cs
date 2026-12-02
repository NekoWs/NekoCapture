namespace NekoCapture.Core;

/// <summary>
/// 绘图工具的快捷键、帮助符号、SVG 图标及说明。
/// </summary>
/// <param name="Key">快捷键字母，也是工具的稳定标识。</param>
/// <param name="Sym">帮助窗键位列显示的普通 Unicode 符号，须非 PUA。</param>
/// <param name="Icon">工具条和帮助卡共用的 SVG 标识。</param>
/// <param name="Tip">工具条悬停提示文案。</param>
/// <param name="Help">帮助窗里该工具的一行说明文案。</param>
public readonly record struct ToolInfo(string Key, string Sym, string Icon, Str Tip, Str Help);

/// <summary>全部绘图工具的静态目录，以及退出绘制态的键位与帮助小节标题。</summary>
public static class ToolCatalog
{
    /// <summary>绘制工具（顺序 = 工具条从左到右；浏览/退出键 X 单列在 ExitKey）。</summary>
    public static readonly ToolInfo[] Tools =
    {
        new("V", "V", "select", K.Tools.SelectTip, K.Tools.SelectHelp),
        new("L", "─", "line", K.Tools.LineTip, K.Tools.LineHelp),
        new("R", "□", "rectangle", K.Tools.RectTip, K.Tools.RectHelp),
        new("O", "○", "ellipse", K.Tools.OvalTip, K.Tools.OvalHelp),
        new("A", "↗", "arrow", K.Tools.ArrowTip, K.Tools.ArrowHelp),
        new("P", "✎", "edit", K.Tools.PenTip, K.Tools.PenHelp),
        new("H", "▨", "highlight", K.Tools.HighlightTip, K.Tools.HighlightHelp),
        new("T", "T", "text", K.Tools.TextTip, K.Tools.TextHelp),
        new("M", "▦", "mosaic", K.Tools.MosaicTip, K.Tools.MosaicHelp),
        new("C", "✂", "crop", K.Editor.Crop2, K.Tools.CropHelp),
        new("N", "①", "numbered-marker", K.Tools.NumberTip, K.Tools.NumberHelp),
    };

    /// <summary>退出绘制态的快捷键。</summary>
    public const string ExitKey = "X";

    /// <summary><see cref="ExitKey"/> 切回的状态名，设置页键位表与帮助窗用。</summary>
    public static readonly Str ExitName = K.Tools.BrowseOrDraw;
}
