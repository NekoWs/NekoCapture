namespace NekoCapture.Core;

/// <summary>OCR 结果窗口的文案。</summary>
public static partial class K
{
    /// <summary>原图选字与识别全文界面。</summary>
    public static class OcrResult
    {
        /// <summary>识别全文区域的名称。</summary>
        public static readonly Str FullText = new("ocrResult.fullText", "识别全文", "Recognized text");
    }
}
