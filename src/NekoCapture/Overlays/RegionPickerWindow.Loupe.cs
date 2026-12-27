using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NekoCapture.Capture;
using NekoCapture.Native;
using Loc = NekoCapture.Core.Loc;
using K = NekoCapture.Core.K;

namespace NekoCapture.Overlays;

/// <summary>
/// RegionPickerWindow partial：放大镜与读数——loupe 绘制与刷新、坐标/尺寸读数、取色与格式切换、
/// 全局钩子代收的选区窗按键、选区高亮与命中判定。
/// 本 partial 内所有坐标字段都成对出现：DIP（WPF 布局用）与物理像素（虚拟桌面绝对坐标，捕获/吸附用）。
/// </summary>
public sealed partial class RegionPickerWindow : Window
{
    private Core.ColorCopyFormat _colorFormat; // 按 C 复制颜色时的文本形式；按 F 可循环切换（Hex→RGB→HSL）
    // 钩子只快照按键瞬间已经显示的像素。三通道与其后一次取样不能交叉读取。
    private sealed record LoupePixel(int R, int G, int B);
    private volatile LoupePixel? _loupePixel;
    private Border? _loupe;
    private Image? _loupeImg;
    private Rectangle? _loupeMarker;
    private Border? _loupeSwatch;
    private TextBlock? _loupeHex;
    private TextBlock? _loupeInfo;
    private int _colorCopyRequest;
    private const int LoupeSpan = 15;   // 放大镜取源边长（源像素）
    private const double LoupeSize = 150; // 放大镜显示边长（DIP）
    private Rectangle _spotStroke = null!;
    private Border _badge = null!;
    private TextBlock _badgeText = null!;

    #region 选区交互：按键代收、放大镜、命中与收尾（非激活窗收不到键）
    /// <summary>由 HotkeyManager 全局低级键盘钩子在 PickerActive 时调用。返回 true=本键归选区窗处理（吞掉，前台收不到）。
    /// 只接管无 Ctrl/Alt/Win 的裸键：Ctrl+C 等留给前台，Ctrl+Esc 是开始菜单，含修饰键的组合放行给手势层。
    /// 动作经 Dispatcher.BeginInvoke 投递到干净的 dispatcher 轮次执行（与浮窗/滚动同款，避免在输入链里做重活）。</summary>
    /// <param name="vk">虚拟键码。</param>
    /// <param name="session">注册键盘回调时的选区会话。</param>
    /// <returns>本次按键由选区窗处理时为真。</returns>
    private bool OnPickerKey(uint vk, long session)
    {
        // 确认/取消用设置里配的键位（默认 Enter / Esc），先判它们：调整态也要管用
        var pickerSettings = Services.AppHost.Current?.Settings.Current;
        if (pickerSettings != null && MatchesChord(pickerSettings.PickerCancelChord, vk))
        {
            PostPickerInput(session, () => Finish(null));
            return true;
        }
        if (pickerSettings != null && MatchesChord(pickerSettings.PickerConfirmChord, vk))
        {
            if (_sel != null) { PostPickerInput(session, () => ConfirmSelection()); return true; }
            if (_existing == null) return false;
            PostPickerInput(session, ConfirmPreviousSelection);
            return true;
        }
        if (Win32.IsKeyDown(Win32.VK_CONTROL) || Win32.IsKeyDown(Win32.VK_MENU)
            || Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN)) return false;
        switch (vk)
        {
            case 0x1B: // Esc 取消
                PostPickerInput(session, () => Finish(null));
                return true;
            case 0x0D: // Enter 确认上次选区
                if (_existing == null) return false;
                PostPickerInput(session, ConfirmPreviousSelection);
                return true;
            case 0x43: // C 复制光标下像素色
                if (_loupePixel is not { } picked) return false;
                PostPickerInput(session, () => CopyLoupeColor(session, picked));
                return true;
            case 0x46: // F 循环取色复制格式 Hex→RGB→HSL
                PostPickerInput(session, CycleColorFormat);
                return true;
            case 0x09: // Tab 上钻控件层级
                if (_curElem == null) return false;
                PostPickerInput(session, DrillUpElement);
                return true;
            default: return false;
        }
    }

    private async void CopyLoupeColor(long session, LoupePixel picked)
    {
        var format = _colorFormat;
        string text = Core.ColorFormat.Format(picked.R, picked.G, picked.B, format);
        int request = ++_colorCopyRequest;
        // 取色记录和写入剪贴板相互独立，钩子线程只投递按键。
        var copy = Encoding.ClipboardService.SetTextAsync(text);
        if (Services.AppHost.Current?.Settings is { } settings)
            _ = settings.MutateAsync(s => s.CustomColors = Core.CustomPick.RememberColor(
                s.CustomColors, Core.ColorFormat.Format(picked.R, picked.G, picked.B, Core.ColorCopyFormat.Hex)));
        bool copied = await copy;
        if (!_sessionActive || _finished || session != _sessionVersion || request != _colorCopyRequest
            || _loupeHex == null || _loupePixel != picked || _colorFormat != format) return;
        _loupeHex.Text = copied ? Loc.T(K.Capture.Copied) + text : Loc.T(K.Common.ClipboardUnavailable);
    }

    private void ConfirmPreviousSelection()
    {
        if (_existing is { } existing) Finish(existing);
    }

    /// <summary>钩子给来的虚拟键是否正是这个组合键：主键与修饰键逐位一致才算。</summary>
    /// <param name="chord">组合键串，如 <c>Enter</c> / <c>Ctrl+Enter</c>；空串或解析失败返回 false。</param>
    /// <param name="vk">钩子给来的虚拟键码。</param>
    /// <returns>完全匹配返回 true。</returns>
    private static bool MatchesChord(string? chord, uint vk)
    {
        if (string.IsNullOrWhiteSpace(chord)) return false;
        if (Core.EditorChord.Parse(chord) is not { } ch) return false;
        if (System.Windows.Input.KeyInterop.VirtualKeyFromKey(ch.Key) != vk) return false;
        var mods = ch.Mods;
        bool ctrl = (mods & System.Windows.Input.ModifierKeys.Control) != 0;
        bool alt = (mods & System.Windows.Input.ModifierKeys.Alt) != 0;
        bool shift = (mods & System.Windows.Input.ModifierKeys.Shift) != 0;
        bool win = (mods & System.Windows.Input.ModifierKeys.Windows) != 0;
        return Win32.IsKeyDown(Win32.VK_CONTROL) == ctrl
            && Win32.IsKeyDown(Win32.VK_MENU) == alt
            && Win32.IsKeyDown(Win32.VK_SHIFT) == shift
            && (Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN)) == win;
    }
    // 循环取色复制格式 Hex→RGB→HSL，就地刷新放大镜读数并持久化（下次捕获/设置窗同步）
    private void CycleColorFormat()
    {
        _colorFormat = (Core.ColorCopyFormat)(((int)_colorFormat + 1) % 3);
        if (_loupePixel is { } c && _loupeHex != null)
            _loupeHex.Text = Core.ColorFormat.Format(c.R, c.G, c.B, _colorFormat);
        var next = Core.ColorFormat.ToSetting(_colorFormat);
        _ = Services.AppHost.Current.Settings.MutateAsync(s => s.ColorCopyFormat = next);
    }

    // Tab 上钻控件层级：输入框 → 表单容器 → … → 整窗。锁定结果，光标微动不会被 hover 抢回子控件。
    private async void DrillUpElement()
    {
        if (_curElem is not { } current) return;
        CancelProbe();
        long generation = _probeGeneration;
        Core.ElementHit? up;
        try { up = await Core.ElementProbe.Query(() => Core.ElementSnap.Parent(current)).WaitAsync(TimeSpan.FromMilliseconds(750)); }
        catch (TimeoutException) { return; }
        if (!_finished && generation == _probeGeneration && !_dragging && _sel == null && up != null)
        {
            _curElem = up;
            _drillLock = true;
            _drillAnchor = Mouse.GetPosition(this);
            ShowHoverOutline(_drillAnchor, WindowPosToPhys(_drillAnchor), up.Rect);
        }
    }

    /// <summary>物理矩形 → 本窗内的 DIP 矩形：先减显示器原点，再按可视树 DPI 缩放。</summary>
    /// <param name="phys">物理像素、虚拟桌面绝对坐标；原点不在本显示器上时会得到负坐标。</param>
    /// <returns>相对本窗左上角的 DIP 矩形，可直接喂 Canvas.SetLeft/Top。</returns>
    private Rect ToDip(RectI phys)
    {
        var tr = VisualTreeHelper.GetDpi(this);
        return new Rect(
            (phys.X - _monitorPhys.X) / tr.DpiScaleX,
            (phys.Y - _monitorPhys.Y) / tr.DpiScaleY,
            phys.W / tr.DpiScaleX,
            phys.H / tr.DpiScaleY);
    }

    /// <summary>本窗内 DIP 光标位置 → 物理像素、虚拟桌面绝对坐标（加显示器原点 + DPI 缩放，四舍五入）。</summary>
    /// <param name="dipInWindow">相对本窗左上角的 DIP 位置；本窗铺满整个显示器，故等价于屏内 DIP。</param>
    /// <returns>取整后的物理坐标、虚拟桌面绝对坐标；不做越界钳制，光标贴边时可能落在显示器之外。</returns>
    private (int X, int Y) WindowPosToPhys(Point dipInWindow)
    {
        var tr = VisualTreeHelper.GetDpi(this);
        return (
            _monitorPhys.X + (int)Math.Round(dipInWindow.X * tr.DpiScaleX),
            _monitorPhys.Y + (int)Math.Round(dipInWindow.Y * tr.DpiScaleY));
    }

    /// <summary>遮罩几何：外框 + 可选洞，靠 EvenOdd 填充规则让洞内透明、洞外压暗。</summary>
    /// <param name="outer">遮罩外框（DIP，通常 = 整窗）。</param>
    /// <param name="hole">要挖亮的选区（DIP）；null = 整屏均匀压暗，不挖洞。</param>
    /// <returns>可直接赋给 <c>Path.Data</c> 的几何；洞与外框不相交时等价于不挖洞。</returns>
    private static Geometry BuildMask(Rect outer, Rect? hole)
    {
        var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
        g.Children.Add(new RectangleGeometry(outer));
        if (hole != null) g.Children.Add(new RectangleGeometry(hole.Value));
        return g;
    }

    /// <summary>更新放大镜：定格模式读定格快照；实时模式每次移动实时重抓光标周围小区域（跟画面）。
    /// 标记光标正下方像素，读数显示坐标(+选区尺寸)与像素色。</summary>
    private void UpdateLoupe(Point dip, (int X, int Y) phys, RectI? sel)
    {
        if (!_magnifier || _loupe == null || _loupeImg == null || _loupeMarker == null || _loupeInfo == null) return;
        int sx = phys.X - _monitorPhys.X, sy = phys.Y - _monitorPhys.Y;

        // 取源：定格读定格快照；实时每次移动重抓光标周围小区域，放大镜因此始终跟画面变
        byte[]? srcBgra; int srcW, cx, cy, size, px, py;
        if (_freeze)
        {
            if (_snap == null) return; // 定格帧还没到位
            (cx, cy, size) = Core.MagnifierMath.Crop(sx, sy, _snap.PixelWidth, _snap.PixelHeight, LoupeSpan);
            _loupeImg.Source = new System.Windows.Media.Imaging.CroppedBitmap(_snap, new Int32Rect(cx, cy, size, size));
            srcBgra = _snapBgra; srcW = _snapW; px = sx; py = sy; // 取色用整幅快照坐标
        }
        else
        {
            (cx, cy, size) = Core.MagnifierMath.Crop(sx, sy, _monitorPhys.W, _monitorPhys.H, LoupeSpan);
            if (size < 2) return;
            var g = LiveCapture.Grab(new RectI(_monitorPhys.X + cx, _monitorPhys.Y + cy, size, size));
            if (g == null) return;
            _loupeImg.Source = Services.BgraImage.ToSource(g);
            srcBgra = g.Bgra; srcW = g.W; px = sx - cx; py = sy - cy; // 取色用裁片内坐标
        }

        double cell = LoupeSize / size;
        _loupeMarker.Width = _loupeMarker.Height = cell;
        Canvas.SetLeft(_loupeMarker, (sx - cx) * cell);
        Canvas.SetTop(_loupeMarker, (sy - cy) * cell);
        _loupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (lx, ly) = Core.MagnifierMath.Place(dip.X, dip.Y, _loupe.DesiredSize.Width, _loupe.DesiredSize.Height, Width, Height, 18);
        Canvas.SetLeft(_loupe, lx); Canvas.SetTop(_loupe, ly);
        _loupeInfo.Text = sel != null ? $"{phys.X}, {phys.Y}   {sel.Value.W}×{sel.Value.H}" : $"{phys.X}, {phys.Y}";
        if (srcBgra != null && _loupeSwatch != null && _loupeHex != null)
        {
            var (r, g, b) = Core.MagnifierMath.PixelRgb(srcBgra, srcW, px, py);
            if (_loupePixel is not { } sample || sample.R != r || sample.G != g || sample.B != b)
            {
                _loupeSwatch.Background = new SolidColorBrush(Color.FromRgb((byte)r, (byte)g, (byte)b));
                _loupeHex.Text = Core.ColorFormat.Format(r, g, b, _colorFormat);
                _loupePixel = new LoupePixel(r, g, b);
            }
        }
        _loupe.Visibility = Visibility.Visible;
    }

    private RectI[]? _hoverWindows;
    private long _hoverWindowsUntil;
    private (IntPtr Hwnd, RectI Bounds)[] _hoverTargets = Array.Empty<(IntPtr, RectI)>();
    private IntPtr _probeWindow;

    private RectI? SnapWindowAt((int X, int Y) p, bool fresh = false)
    {
        if (fresh || _hoverWindows == null || Environment.TickCount64 >= _hoverWindowsUntil)
        {
            var self = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var windows = WindowEnum.ListTopmostCandidates(self);
            _hoverWindows = windows.Select(t => t.Bounds).ToArray();
            _hoverTargets = windows.Select(t => (t.Hwnd, t.Bounds)).ToArray();
            _hoverWindowsUntil = Environment.TickCount64 + 160;
        }
        if (_snapContent)
        {
            var target = _hoverTargets.FirstOrDefault(t => t.Bounds.Contains(p.X, p.Y)).Hwnd;
            if (target != _probeWindow) { _probeWindow = target; Core.UiaSnap.Warm(target); }
        }
        return Core.SnapPick.Pick(_hoverWindows, p.X, p.Y);
    }

    private void ShowSpot(RectI? phys)
    {
        // 放大镜元素是懒搭的，没搭出来就没有可画的目标；取成局部量，守卫才覆盖得住后面整段
        var path = _spotPath; var hole = _holeFill;
        if (path == null) return;
        if (phys == null)
        {
            _spotStroke.Visibility = Visibility.Collapsed;
            _badge.Visibility = Visibility.Collapsed;
            path.Data = BuildMask(new Rect(0, 0, Width, Height), null);
            if (hole != null) hole.Data = null;
            return;
        }
        var r = ToDip(phys.Value);
        _spotStroke.Visibility = Visibility.Visible;
        Canvas.SetLeft(_spotStroke, r.X); Canvas.SetTop(_spotStroke, r.Y);
        _spotStroke.Width = r.Width; _spotStroke.Height = r.Height;
        path.Data = BuildMask(new Rect(0, 0, Width, Height), r);
        if (hole != null) hole.Data = new RectangleGeometry(r);
        // 尺寸徽标：贴选区左上角外侧；顶部空间不足时贴入内侧
        _badgeText.Text = $"{phys.Value.W} × {phys.Value.H}";
        _badge.Visibility = Visibility.Visible;
        _badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = _badge.DesiredSize.Width, bh = _badge.DesiredSize.Height;
        double bx = r.X - 2 < 0 ? r.X + r.Width - bw - 2 : Math.Min(r.X - 2, Width - bw - 4);
        double by = r.Y - bh - 6 < 0 ? Math.Min(r.Y + 4, Height - bh - 4) : r.Y - bh - 6;
        Canvas.SetLeft(_badge, bx); Canvas.SetTop(_badge, by);
    }

    private void Finish(RectI? region) => Finish(region, IntPtr.Zero);

    private void Finish(RectI? region, IntPtr windowHwnd)
    {
        if (_finished) return;
        var result = Result;
        Result = null;
        _finished = true;
        result?.Invoke(region, windowHwnd);
        Dismiss();
    }

    /// <summary>按点击点与 Z 序选择完整窗口，使用 DWM 外框并保留句柄；窗口其他部分被遮挡不影响本体捕获。</summary>
    /// <param name="p">虚拟桌面的物理像素点。</param>
    /// <returns>点击点命中的窗口及其完整外框，没有候选时为空。</returns>
    private (IntPtr Hwnd, RectI Bounds)? WindowHitForCapture((int X, int Y) p)
    {
        var self = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        return Core.SnapPick.PickWindow(
            WindowEnum.ListTopmostCandidates(self, skipIconic: true).Select(t => (t.Hwnd, t.Bounds)), p.X, p.Y);
    }
    #endregion

}
