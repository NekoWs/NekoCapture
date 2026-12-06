namespace NekoCapture.Capture;

/// <summary>读取帧索引的时间与尺寸，不物化磁盘或烘焙帧的像素。</summary>
internal static class FrameMetadata
{
    /// <summary>读取指定帧的时间戳。</summary>
    /// <param name="frames">只读帧序列。</param>
    /// <param name="index">帧下标。</param>
    /// <returns>相对捕获开始的毫秒数。</returns>
    internal static double TimeAt(IReadOnlyList<CapturedFrame> frames, int index) => At(frames, index).TimeMs;

    /// <summary>读取指定帧的元数据。</summary>
    /// <param name="frames">只读帧序列。</param>
    /// <param name="index">帧下标。</param>
    /// <returns>时间戳、尺寸与字节数；非磁盘帧的偏移为零。</returns>
    internal static FrameSpoolList.Entry At(IReadOnlyList<CapturedFrame> frames, int index)
    {
        if (frames is FrameSpoolList spool) return spool.Meta(index);
        if (frames is BakedFrameList baked) return baked.Meta(index);
        var frame = frames[index];
        return new(0, frame.TimeMs, frame.W, frame.H, frame.Bgra.Length);
    }

    /// <summary>从时间戳取 GIF 延迟，使用帧率补上末帧。编辑器限制大间隔以便连贯播放。</summary>
    /// <param name="frames">只读帧序列。</param>
    /// <param name="fps">末帧使用的回退帧率。</param>
    /// <param name="editorTiming">是否按编辑器的播放规则限制间隔。</param>
    /// <returns>与输入帧一一对应的毫秒延迟。</returns>
    internal static int[] GifDelays(IReadOnlyList<CapturedFrame> frames, int fps, bool editorTiming)
    {
        int fallback = 1000 / Math.Max(1, fps);
        var delays = new int[frames.Count];
        if (delays.Length == 0) return delays;
        double previous = TimeAt(frames, 0);
        for (int i = 0; i < delays.Length - 1; i++)
        {
            double next = TimeAt(frames, i + 1);
            int delta = (int)(next - previous);
            delays[i] = editorTiming
                ? (delta > 0 && delta < 250 ? Math.Clamp(delta, 10, 200) : fallback)
                : Math.Max(10, delta);
            previous = next;
        }
        delays[^1] = editorTiming ? fallback : Math.Max(10, fallback);
        return delays;
    }
}
