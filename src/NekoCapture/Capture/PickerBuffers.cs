namespace NekoCapture.Capture;

/// <summary>为下一次定格准备一份空白像素。取走后归本次捕获独占，后续预热不会覆盖已交付的帧。</summary>
internal sealed class PickerBuffers
{
    private CapturedFrame? _spare;

    /// <summary>后台提前分配并写入内存页，超大桌面按实际请求分配。</summary>
    /// <param name="width">目标物理宽度。</param>
    /// <param name="height">目标物理高度。</param>
    /// <param name="hdr">是否同时准备 FP16 像素。</param>
    internal void Prepare(int width, int height, bool hdr)
    {
        if (Matches(Volatile.Read(ref _spare), width, height, hdr)) return;
        Interlocked.Exchange(ref _spare, null);
        if (width < 2 || height < 2 || (long)width * height > (128L << 20) / (hdr ? 12 : 4)) return;
        int length = width * height * 4;
        var pixels = new CapturedFrame
        {
            W = width, H = height,
            Bgra = GC.AllocateUninitializedArray<byte>(length),
            Hdr = hdr ? new HdrImage(GC.AllocateUninitializedArray<short>(length)) : null
        };
        Array.Clear(pixels.Bgra);
        if (pixels.Hdr != null) Array.Clear(pixels.Hdr.Rgba);
        Volatile.Write(ref _spare, pixels);
    }

    /// <summary>领取尺寸与动态范围均匹配的一份空白像素。取帧线程不等待后台分配。</summary>
    /// <param name="width">实际物理宽度。</param>
    /// <param name="height">实际物理高度。</param>
    /// <param name="hdr">是否需要 FP16 像素。</param>
    /// <returns>独占的空白帧，未命中时为空。</returns>
    internal CapturedFrame? Take(int width, int height, bool hdr)
    {
        var pixels = Interlocked.Exchange(ref _spare, null);
        return Matches(pixels, width, height, hdr) ? pixels : null;
    }

    /// <summary>只读访问空白缓冲的每个内存页。领取方不加锁也不必等待后台刷新结束。</summary>
    internal void RefreshPages()
    {
        var pixels = Volatile.Read(ref _spare);
        if (pixels == null) return;
        int step = Environment.SystemPageSize;
        var bgra = pixels.Bgra;
        for (int i = 0; i < bgra.Length; i += step)
        {
            if (Volatile.Read(ref _spare) != pixels || Volatile.Read(ref bgra[i]) != 0) return;
        }
        if (pixels.Hdr?.Rgba is not { } rgba) return;
        for (int i = 0; i < rgba.Length; i += step / sizeof(short))
        {
            if (Volatile.Read(ref _spare) != pixels || Volatile.Read(ref rgba[i]) != 0) return;
        }
    }

    private static bool Matches(CapturedFrame? frame, int width, int height, bool hdr)
        => frame != null && frame.W == width && frame.H == height && (frame.Hdr != null) == hdr;
}
