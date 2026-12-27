namespace NekoCapture.Core;

/// <summary>OCR 选字层的文案。</summary>
public static partial class K
{
    /// <summary>原图选字与识别全文界面。</summary>
    public static class OcrResult
    {
        /// <summary>文字坐标就绪前的工具栏状态。</summary>
        public static readonly Str Recognizing = new("ocrResult.recognizing", "正在识别…", "Recognizing…");
        /// <summary>等待剪贴板时的简短反馈。</summary>
        public static readonly Str Copying = new("ocrResult.copying", "正在复制…", "Copying…");
        /// <summary>剪贴板未接受本次文字的简短反馈。</summary>
        public static readonly Str CopyFailed = new("ocrResult.copyFailed", "复制失败", "Copy failed");
        /// <summary>识别全文区域的名称。</summary>
        public static readonly Str FullText = new("ocrResult.fullText", "识别全文", "Recognized text");
        /// <summary>切换全文区的按钮。</summary>
        public static readonly Str ToggleText = new("ocrResult.toggleText", "全文", "Full text");
        /// <summary>原图上尚未选字时的提示。</summary>
        public static readonly Str DragToSelect = new("ocrResult.dragToSelect", "拖选文字", "Drag to select");
        /// <summary>退出文字选择并返回原界面。</summary>
        public static readonly Str Exit = new("ocrResult.exit", "退出选字", "Exit text selection");
    }
}
