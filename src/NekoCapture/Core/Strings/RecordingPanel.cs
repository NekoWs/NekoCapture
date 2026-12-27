namespace NekoCapture.Core;

/// <summary>录制面板的界面文案。</summary>
public static partial class K
{
    /// <summary>录制面板。</summary>
    public static partial class Capture
    {
        /// <summary>后端正在启动时录制面板显示的状态。</summary>
        public static readonly Str RecordStarting = new("capture.recordStarting", "正在启动录制…", "Starting recording…");
        /// <summary>录制未能成功启动时的提示。</summary>
        public static readonly Str RecordStartFailed = new("capture.recordStartFailed", "录制启动失败", "Could not start recording");
        /// <summary>结束录制但未取得产物时的提示。</summary>
        public static readonly Str RecordFinishFailed = new("capture.recordFinishFailed", "无法完成录制", "Could not finish recording");
    }
}
