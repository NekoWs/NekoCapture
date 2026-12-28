using NekoCapture.Capture;

namespace NekoCapture.Encoding;

/// <summary>按源索引生成带时间戳输入和固定帧率输入各自需要的帧序列。</summary>
internal static class VideoFrameTimeline
{
    /// <summary>同一捕获帧连续占用的输出位置。</summary>
    /// <param name="SourceIndex">捕获帧的下标。</param>
    /// <param name="Count">连续显示的输出帧数。</param>
    internal readonly record struct Run(int SourceIndex, int Count);

    /// <summary>将帧对齐到最近的输出位置，空缺沿用上一帧。</summary>
    /// <param name="frames">具有捕获时间戳的源序列。</param>
    /// <param name="fps">输出帧率。</param>
    /// <returns>按输出顺序排列的帧和保持帧数；已有等间距帧时返回 null。</returns>
    internal static List<Run>? Create(IReadOnlyList<CapturedFrame> frames, double fps) =>
        Create(frames, fps, out _);

    /// <summary>一次扫描索引，分别处理固定帧率补帧和带时间戳输入的静止段。</summary>
    /// <param name="frames">具有捕获时间戳的源序列。</param>
    /// <param name="fps">目标帧率。</param>
    /// <param name="distinct">带时间戳输入保留的源帧；无需跳过重复画面时为空。</param>
    /// <returns>固定帧率输入使用的帧及保持次数；无需映射时为空。</returns>
    internal static List<Run>? Create(IReadOnlyList<CapturedFrame> frames, double fps, out List<Run>? distinct)
    {
        distinct = null;
        if (frames.Count < 2) return null;
        var previous = FrameMetadata.At(frames, 0);
        double first = previous.TimeMs;
        double slotsPerMs = fps / 1000;
        int start = 0, source = 0;
        List<Run>? runs = null;
        for (int i = 1; i < frames.Count; i++)
        {
            var current = FrameMetadata.At(frames, i);
            double offset = (current.TimeMs - first) * slotsPerMs;
            if (!double.IsFinite(offset) || current.TimeMs < previous.TimeMs || offset >= int.MaxValue - 1)
            {
                distinct = null;
                return null;
            }
            // 偏移为零的内存帧没有复用凭据。末帧即使相同也要写入，以确定停录时刻。
            if (i < frames.Count - 1 && current.Offset > 0 && current.Offset == previous.Offset
                && current.W == previous.W && current.H == previous.H && current.Len == previous.Len)
                distinct ??= Prefix(i);
            else
                distinct?.Add(new(i, 1));

            int slot = (int)(offset + 0.5);
            if (runs == null && slot != i) runs = Prefix(source);
            if (slot > start)
            {
                runs?.Add(new(source, slot - start));
                start = slot;
            }
            source = i;
            previous = current;
        }
        if (previous.TimeMs <= first)
        {
            distinct = null;
            return null;
        }
        runs?.Add(new(source, 1));
        return runs;

        static List<Run> Prefix(int count)
        {
            var prefix = new List<Run>(count);
            for (int i = 0; i < count; i++) prefix.Add(new(i, 1));
            return prefix;
        }
    }
}
