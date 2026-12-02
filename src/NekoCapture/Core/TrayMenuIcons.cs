namespace NekoCapture.Core;

/// <summary>托盘菜单可选图标。</summary>
/// <param name="Id">保存到配置的稳定标识。</param>
/// <param name="Icon">菜单与设置预览共用的 SVG 标识。</param>
/// <param name="Label">图标名称。</param>
public sealed record TrayMenuIcon(string Id, string Icon, Str Label);

/// <summary>托盘菜单与设置预览共享的图标目录。</summary>
public static class TrayMenuIcons
{
    /// <summary>按用途排列的可选图标。</summary>
    public static IReadOnlyList<TrayMenuIcon> All { get; } = Array.AsReadOnly(new[]
    {
        new TrayMenuIcon("capture", "crop", K.Common.Capture),
        new TrayMenuIcon("record", "video", K.Common.Recording),
        new TrayMenuIcon("scroll", "scroll-capture", K.Common.ScrollingCapture),
        new TrayMenuIcon("delay", "timer", K.Common.DelayedCapture),
        new TrayMenuIcon("pin", "pin", K.Common.Pin),
        new TrayMenuIcon("copy", "copy", K.Common.Copy),
        new TrayMenuIcon("edit", "edit", K.Common.Edit),
        new TrayMenuIcon("save", "save", K.Common.Save),
        new TrayMenuIcon("folder", "folder", K.Triggers.FolderIcon),
        new TrayMenuIcon("star", "star", K.Triggers.StarIcon),
        new TrayMenuIcon("settings", "settings", K.Common.Settings),
    });

    /// <summary>选择用户指定的图标；空值或未知标识按行为自动选择。</summary>
    /// <param name="config">当前共享行为配置。</param>
    /// <param name="binding">托盘菜单配置。</param>
    /// <returns>菜单与预览使用的 SVG 标识。</returns>
    public static string Resolve(GestureConfig config, GestureBindingDto binding)
    {
        if (All.FirstOrDefault(icon => icon.Id == binding.MenuIcon) is { } selected) return selected.Icon;
        var actions = config.FlowActions(binding.EntryId).ToHashSet();
        return actions.Contains(GestureActions.ScrollCapture) ? "scroll-capture"
            : actions.Contains(GestureActions.DelayedCapture) ? "timer"
            : actions.Contains(GestureActions.ReadClipboardImage) ? "pin"
            : actions.Contains(GestureActions.Select) ? "crop"
            : actions.Contains(GestureActions.RecordStart) || actions.Contains(GestureActions.RecordToggle) ? "video"
            : actions.Contains(GestureActions.PinSelection) ? "pin"
            : actions.Contains(GestureActions.SaveResult) ? "save"
            : actions.Contains(GestureActions.CopyLast) ? "copy"
            : actions.Contains(GestureActions.EditResult) || actions.Contains(GestureActions.EditLastVideo) ? "edit" : "crop";
    }
}
