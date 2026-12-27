namespace NekoCapture.Core;

/// <summary>通用保存提示的界面文案。</summary>
public static partial class K
{
    /// <summary>通用保存提示。</summary>
    public static partial class Common
    {
        /// <summary>输入的文件扩展名与支持的格式不符。</summary>
        internal static readonly Str ExtensionMismatch = new("history.extensionMismatch", "请选择支持的文件格式和扩展名", "Choose a supported file format and extension");
    }

    /// <summary>文件保存对话框的文字。</summary>
    internal static class Save
    {
        /// <summary>等待路径和可用录制格式时的提示。</summary>
        internal static readonly Str Preparing = new("save.preparing", "正在准备保存…", "Preparing to save…");
        /// <summary>复制菜单正检查本机组件。</summary>
        internal static readonly Str CheckingVideo = new("save.checkingVideo", "正在检查视频组件…", "Checking video components…");
        /// <summary>目标在用户确认之后被其他写入更改。</summary>
        internal static readonly Str Changed = new("save.changed", "目标文件已变化，请重新选择保存位置", "The destination changed. Choose where to save again.");
        /// <summary>确认替换指定完整路径的已有文件。</summary>
        internal static readonly Str ConfirmReplace = new("save.confirmReplace", "文件已存在。要替换此文件吗？\n\n{0}", "This file already exists. Replace it?\n\n{0}");
    }
}
