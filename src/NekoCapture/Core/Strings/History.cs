namespace NekoCapture.Core;

public static partial class K
{
    /// <summary>捕获查询窗口的文字。</summary>
    internal static class History
    {
        /// <summary>取消类型筛选。</summary>
        internal static readonly Str AllTypes = new("history.allTypes", "全部类型", "All types");
        /// <summary>列表筛选控件名称。</summary>
        internal static readonly Str Filter = new("history.filter", "按捕获类型筛选", "Filter by capture type");
        /// <summary>目录刚开始读取的状态。</summary>
        internal static readonly Str Loading = new("history.loading", "正在加载捕获记录…", "Loading captures…");
        /// <summary>无查询结果。</summary>
        internal static readonly Str Empty = new("history.empty", "没有可显示的捕获记录", "No captures to display");
        /// <summary>首次使用时的设置说明。</summary>
        internal static readonly Str EnableHint = new("history.enableHint", "在设置中开启截图或录制历史后，新捕获会显示在这里。", "Enable screenshot or recording history in Settings to see new captures here.");
        /// <summary>媒体未能读取。</summary>
        internal static readonly Str ReadFailed = new("history.readFailed", "无法读取这条捕获记录", "Could not read this capture");
        /// <summary>打开选中项的编辑器。</summary>
        internal static readonly Str OpenEditor = new("history.openEditor", "在编辑器中打开", "Open in editor");
        /// <summary>编辑器未能打开。</summary>
        internal static readonly Str EditFailed = new("history.editFailed", "无法打开编辑器", "Could not open the editor");
        /// <summary>录制正在编码成可粘贴动图。</summary>
        internal static readonly Str PreparingCopy = new("history.preparingCopy", "正在准备复制…", "Preparing to copy…");
        /// <summary>输入的文件扩展名与支持的格式不符。</summary>
        internal static readonly Str ExtensionMismatch = new("history.extensionMismatch", "请选择支持的文件格式和扩展名", "Choose a supported file format and extension");
        /// <summary>导出或复制已取消。</summary>
        internal static readonly Str OperationCancelled = new("history.operationCancelled", "已取消当前操作", "Operation canceled");
    }
}
