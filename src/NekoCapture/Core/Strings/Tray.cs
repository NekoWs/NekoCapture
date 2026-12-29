namespace NekoCapture.Core;

/// <summary>
/// 文案 · 托盘与进程入口。一行一句：稳定 id、中文原文、英文译名。
/// id 定下来就不动——改文案只改后面两列，取词点不用跟着改。
/// </summary>
public static partial class K
{
    /// <summary>托盘与进程入口的文案。</summary>
    public static partial class Tray
    {
        public static readonly Str CaptureNow = new("tray.captureNow", "立即捕获", "Capture Now");
        public static readonly Str Exit = new("tray.exit", "退出", "Exit");
        public static readonly Str NekoCaptureGestures = new(
            "tray.framecaptureGestures",
            "NekoCapture\n触发 {0} 项 · {1}",
            "NekoCapture\n{0} triggers · {1}");
        public static readonly Str NekoCapturePausedHotkeysReleased = new(
            "tray.framecapturePausedHotkeysReleased",
            "NekoCapture · 已暂停，热键让位其他软件",
            "NekoCapture · paused, hotkeys released to other apps");
        public static readonly Str Title = new("tray.title", "托盘", "Tray");
        public static readonly Str ClickSection = new("tray.clickSection", "点击托盘图标", "Tray icon clicks");
        public static readonly Str MenuSection = new("tray.menuSection", "右键菜单", "Right-click menu");
        public static readonly Str Help = new("tray.help", "帮助", "Help");
        public static readonly Str NoImageOnTheClipboard = new(
            "tray.noImageOnTheClipboard",
            "剪贴板里没有图片——先复制一张截图、图片或网页图再试",
            "No image on the clipboard. Copy a screenshot, a picture, or a web image first.");
        public static readonly Str NoRegionDoubleClick = new(
            "tray.noRegionDoubleClick",
            "未保存选区",
            "No saved region");
        /// <summary>主动暂停全局快捷键的反馈。</summary>
        public static readonly Str PausedCaptureHotkeysAreReleased = new("tray.pausedCaptureHotkeysAreReleased", "快捷键已暂停，可在设置窗口或托盘右键菜单中恢复。", "Shortcuts paused. Resume them in Settings or the tray menu.");
        /// <summary>托盘暂停入口。</summary>
        internal static readonly Str PauseKeys = new("tray.pauseKeys", "暂停全局快捷键", "Pause global shortcuts");
        /// <summary>托盘恢复入口。</summary>
        internal static readonly Str ResumeKeys = new("tray.resumeKeys", "恢复全局快捷键", "Resume global shortcuts");
        /// <summary>设置窗口的运行状态。</summary>
        internal static readonly Str PauseStatus = new("tray.pauseStatus", "全局快捷键已暂停", "Global shortcuts paused");
        /// <summary>设置窗口的全局快捷键恢复操作。</summary>
        internal static readonly Str Resume = new("tray.resume", "立即恢复", "Resume");
        public static readonly Str PinFromClipboard = new("tray.pinFromClipboard", "从剪贴板贴图", "Pin From Clipboard");
        public static readonly Str RegionFps = new(
            "tray.regionFps",
            "范围 {0}×{1} · {2}fps",
            "Region {0}×{1} · {2} fps");
        /// <summary>主动恢复全局快捷键的反馈。</summary>
        public static readonly Str ResumedCaptureHotkeysAreActive = new("tray.resumedCaptureHotkeysAreActive", "已恢复全局快捷键", "Global shortcuts resumed");
        /// <summary>托盘菜单编辑提示。</summary>
        internal static readonly Str EditHint = new("tray.editHint", "拖动菜单项调整顺序。点击右箭头可编辑动作、开关和单独设置。", "Drag items to reorder. Use the arrow to edit actions, enable an item or customize its settings.");
    }
}
