using NekoCapture.Capture;

namespace NekoCapture.Encoding;

/// <summary>将实际捕获时间映射到恒定帧率的输出位置。</summary>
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
    internal static List<Run>? Create(IReadOnlyList<CapturedFrame> frames, double fps)
    {
        if (frames.Count < 2) return null;
        double first = FrameMetadata.TimeAt(frames, 0);
        double previous = first;
        double slotsPerMs = fps / 1000;
        int start = 0, source = 0;
        List<Run>? runs = null;
        for (int i = 1; i < frames.Count; i++)
        {
            double time = FrameMetadata.TimeAt(frames, i);
            double offset = (time - first) * slotsPerMs;
            if (!double.IsFinite(offset) || time < previous || offset >= int.MaxValue - 1)
                return null;
            int slot = (int)(offset + 0.5);
            if (runs == null && slot != i)
            {
                runs = new List<Run>(frames.Count);
                for (int j = 0; j < source; j++) runs.Add(new(j, 1));
            }
            if (slot > start)
            {
                runs?.Add(new(source, slot - start));
                start = slot;
            }
            source = i;
            previous = time;
        }
        if (previous <= first) return null;
        runs?.Add(new(source, 1));
        return runs;
    }
}
