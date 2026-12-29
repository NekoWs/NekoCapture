namespace NekoCapture.Core;

/// <summary>
/// 文案 · 动作词汇表的短名与它做什么。一行一句：稳定 id、中文原文、英文译名。
/// id 定下来就不动——改文案只改后面两列，目录与取词点不用跟着改。
/// </summary>
public static partial class K
{
    /// <summary>动作词汇表的短名与它做什么。</summary>
    public static partial class Actions
    {
        public static readonly Str CaptureFrameDesc = new("actions.captureFrameDesc", "立即截取光标所在屏幕，不打开选区", "Capture the screen under the cursor without opening selection.");
        public static readonly Str CaptureFrameLabel = new("actions.captureFrameLabel", "全屏即时截图", "Instant Full-screen Capture");
        /// <summary>说明截图使用的屏幕范围。</summary>
        public static readonly Str CaptureStoredDesc = new("actions.captureStoredDesc", "截取选定区域。未选区时截取光标所在屏幕。", "Take a screenshot of the selection or, without a selection, the screen under the cursor.");
        /// <summary>复制时按内容类型选择剪贴板格式。</summary>
        public static readonly Str CopyLastDesc = new("actions.copyLastDesc", "复制文字、截图或 GIF 录制。单独使用时复制上次截图。", "Copy text, a screenshot or a recording as a GIF. On its own, copy the last screenshot.");
        public static readonly Str CopyLastLabel = new("actions.copyLastLabel", "复制到剪贴板", "Copy to Clipboard");
        public static readonly Str DelayedCaptureDesc = new("actions.delayedCaptureDesc", "倒数数秒后截当前范围，用来抓一点就消失的菜单和悬停", "Counts down a few seconds, then captures the current region — for menus and tooltips that vanish the moment you touch them");
        public static readonly Str EditLastStillDesc = new("actions.editLastStillDesc", "打开标注编辑器编辑上一次静图", "Opens the annotation editor on the last still image");
        /// <summary>录制编辑器使用本次或最近的视频。</summary>
        public static readonly Str EditLastVideoDesc = new("actions.editLastVideoDesc", "停止录制后打开编辑器。单独使用时打开上次录制。", "Open the editor after recording stops. On its own, open the last recording.");
        public static readonly Str EditLastVideoLabel = new("actions.editLastVideoLabel", "编辑录制", "Edit recording");
        public static readonly Str HelpOpenDesc = new("actions.helpOpenDesc", "打开使用说明窗口", "Opens the usage guide window");
        public static readonly Str HelpOpenLabel = new("actions.helpOpenLabel", "打开帮助", "Open Help");
        public static readonly Str OpenHistoryDesc = new("actions.openHistoryDesc", "打开捕获历史窗口", "Opens the capture history window");
        public static readonly Str OpenHistoryLabel = new("actions.openHistoryLabel", "捕获历史", "Capture History");
        /// <summary>截图提示可以打开编辑器。</summary>
        public static readonly Str NotifyToastDesc = new("actions.notifyToastDesc", "有截图时显示预览浮窗，取消或失败时显示相应提示。", "Show a screenshot preview or a status message for cancellation or failure.");
        /// <summary>捕获提示动作。</summary>
        public static readonly Str NotifyToastLabel = new("actions.notifyToastLabel", "显示提示", "Show preview or notice");
        /// <summary>直接复制全文动作的名称。</summary>
        public static readonly Str OcrCopyAllLabel = new("actions.ocrCopyAllLabel", "识别并复制全文", "Recognize and Copy All Text");
        /// <summary>直接复制全文动作的说明。</summary>
        public static readonly Str OcrCopyAllDesc = new("actions.ocrCopyAllDesc", "识别本次截图或选区，跳过预览并复制全文", "Recognize text in this screenshot or selection and copy all text without preview.");
        public static readonly Str OcrSelectionDesc = new("actions.ocrSelectionDesc", "识别当前范围的文字，预览或直接复制", "Recognize text in the region; preview or copy it.");
        public static readonly Str PinSelectionDesc = new("actions.pinSelectionDesc", "把当前范围钉在屏幕上", "Pins the current region on screen");
        public static readonly Str RecordStartDesc = new("actions.recordStartDesc", "录制当前区域，分别配置开始、取消与停止后的动作", "Record the region; configure actions after starting, cancelling, and stopping.");
        public static readonly Str RecordStopDesc = new("actions.recordStopDesc", "停止录制并保留产物，不自动进编辑器", "Stop and keep the result without opening the editor.");
        public static readonly Str RecordStopLabel = new("actions.recordStopLabel", "停止录制", "Stop Recording");
        public static readonly Str RecordToggleDesc = new("actions.recordToggleDesc", "空闲起录，再次触发停止；不自动进编辑器", "Start when idle or stop when recording, without opening the editor.");
        public static readonly Str RecordToggleLabel = new("actions.recordToggleLabel", "开始/停止录制", "Start/Stop Recording");
        public static readonly Str ScopeSelectDesc = new("actions.scopeSelectDesc", "选择区域，上方模式按钮决定截图或录制分支", "Select a region; the mode switch chooses the screenshot or recording branch");
        public static readonly Str ScopeSelectLabel = new("actions.scopeSelectLabel", "选区", "Selection");
        public static readonly Str ScrollCaptureDesc = new("actions.scrollCaptureDesc", "对当前范围做滚动长截图", "Takes a scrolling long capture of the current region");
        public static readonly Str SettingsOpenDesc = new("actions.settingsOpenDesc", "打开设置窗口", "Opens the settings window");
        public static readonly Str SettingsOpenLabel = new("actions.settingsOpenLabel", "打开设置", "Open Settings");
    }
}
