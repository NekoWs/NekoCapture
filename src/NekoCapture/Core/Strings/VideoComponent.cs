namespace NekoCapture.Core;

/// <summary>按需视频组件的格式与安装提示。</summary>
public static partial class K
{
    /// <summary>MP4 与 WebM 精简组件的可见状态。</summary>
    public static class VideoComponent
    {
        /// <summary>组件尚未安装时显示的状态与下载大小。</summary>
        public static readonly Str NeedsDownload = new("videocomponent.needsDownload", "未安装 · {0} MiB", "Not installed · {0} MiB");
        /// <summary>组件可用于导出时显示的状态。</summary>
        public static readonly Str Ready = new("videocomponent.ready", "已就绪", "Ready");
        /// <summary>组件安装失败时显示的状态。</summary>
        public static readonly Str InstallFailed = new("videocomponent.installFailed", "安装失败", "Installation failed");
        /// <summary>组件安装失败后重新下载的操作。</summary>
        public static readonly Str Retry = new("videocomponent.retry", "重试", "Retry");
    }
}
