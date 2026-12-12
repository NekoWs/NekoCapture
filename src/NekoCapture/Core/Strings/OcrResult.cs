namespace NekoCapture.Core;

/// <summary>OCR 选字层的文案。</summary>
public static partial class K
{
    /// <summary>原图选字与识别全文界面。</summary>
    public static class OcrResult
    {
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
