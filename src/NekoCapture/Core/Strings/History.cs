namespace NekoCapture.Core;

/// <summary>捕获记录界面文案。</summary>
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
        /// <summary>两类历史均已关闭时的设置说明。</summary>
        internal static readonly Str EnableHint = new("history.enableHint", "在设置中开启截图或录制历史后，新捕获会显示在这里。", "Enable screenshot or recording history in Settings to see new captures here.");
        /// <summary>媒体未能读取。</summary>
        internal static readonly Str ReadFailed = new("history.readFailed", "无法读取这条捕获记录", "Could not read this capture");
        /// <summary>打开选中项的编辑器。</summary>
        internal static readonly Str OpenEditor = new("history.openEditor", "在编辑器中打开", "Open in editor");
        /// <summary>编辑器未能打开。</summary>
        internal static readonly Str EditFailed = new("history.editFailed", "无法打开编辑器", "Could not open the editor");
        /// <summary>录制正在编码成可粘贴动图。</summary>
        internal static readonly Str PreparingCopy = new("history.preparingCopy", "正在准备复制…", "Preparing to copy…");
        /// <summary>导出或复制已取消。</summary>
        internal static readonly Str OperationCancelled = new("history.operationCancelled", "已取消当前操作", "Operation canceled");
        /// <summary>空档案的收集设置。</summary>
        internal static readonly Str Setup = new("history.setup", "管理捕获历史", "Manage capture history");
        /// <summary>截图筛选无记录时的入口。</summary>
        internal static readonly Str NoShots = new("history.noShots", "截图历史未开启。可在截图历史设置中开启收集。", "Screenshot history is off. Enable it in screenshot history settings.");
        /// <summary>录制筛选无记录时的入口。</summary>
        internal static readonly Str NoClips = new("history.noClips", "录制历史未开启。可在录制历史设置中开启收集。", "Recording history is off. Enable it in recording history settings.");
        /// <summary>开启后暂无捕获。</summary>
        internal static readonly Str Awaiting = new("history.awaiting", "完成捕获后，记录会显示在这里。", "New captures will appear here.");
        /// <summary>两类历史的当前保留上限。</summary>
        internal static readonly Str BothLimits = new("history.bothLimits", "本机保留截图 {0} 张、录制 {1} 段。", "Local history limits · Screenshots {0} · Recordings {1}");
        /// <summary>截图历史的当前上限。</summary>
        internal static readonly Str StillLimit = new("history.stillLimit", "本机历史最多保留 {0} 张截图。", "Local screenshot history limit · {0}.");
        /// <summary>录制历史的当前上限。</summary>
        internal static readonly Str VideoLimit = new("history.videoLimit", "本机历史最多保留 {0} 段录制。", "Local recording history limit · {0}.");
        /// <summary>首次启动时说明可调整的历史选项。</summary>
        internal static readonly Str Manage = new("history.manage", "可在设置中调整数量或关闭历史。", "Change limits or turn history off in Settings.");
        /// <summary>只移除所选历史条目。</summary>
        internal static readonly Str Remove = new("history.remove", "从历史移除", "Remove from history");
        /// <summary>确认移除当前显示的历史条目。</summary>
        internal static readonly Str Confirm = new("history.confirm", "确认移除", "Confirm removal");
        /// <summary>确认中显示目标时间与影响范围。</summary>
        internal static readonly Str ConfirmText = new("history.confirmText", "要移除 {0} 的这条历史吗？此操作无法撤销。另存的文件、最近捕获和剪贴板不受影响。", "Remove the entry from {0}? This cannot be undone. Saved files, the last capture and the clipboard are unaffected.");
        /// <summary>移除失败时保留选择。</summary>
        internal static readonly Str RemoveFailed = new("history.removeFailed", "未能移除这条历史。请稍后重试。", "Could not remove this entry. Try again later.");
        /// <summary>后台移除进度。</summary>
        internal static readonly Str Removing = new("history.removing", "正在移除这条历史…", "Removing this entry…");
        /// <summary>历史收集设置的搜索词。</summary>
        internal static readonly Str Search = new("history.search", "不保存历史 关闭历史 历史设置 保留记录 隐私", "disable history turn off retention privacy");
        /// <summary>单独调整截图历史的常见查询。</summary>
        internal static readonly Str SearchShots = new("history.searchShots", "关闭截图历史 不保留截图 截图记录", "screenshots");
        /// <summary>单独调整录制历史的常见查询。</summary>
        internal static readonly Str SearchRecordings = new("history.searchRecordings", "关闭录制历史 不保留录制 录屏历史 录制记录", "recordings");
        /// <summary>捕获档案键鼠提示。</summary>
        internal static readonly Str Shortcuts = new("history.shortcuts", "双击或按 Enter 编辑，Ctrl+C 复制，Ctrl+S 另存为", "Double-click or Enter to edit · Ctrl+C copy · Ctrl+S save");
    }
}
