using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>贴近选区的录制确认与计时面板；等待、录制和关闭拥有独立状态。</summary>
public sealed partial class RecordPanelWindow : Window
{
    static RecordPanelWindow? _current;
    readonly TextBlock _time, _startText, _stopText, _recordStatus;
    readonly Ellipse _dot;
    readonly Button _start, _stop;
    readonly Border _card;
    readonly StackPanel _readyDetails;
    readonly System.Windows.Threading.DispatcherTimer _tick;
    readonly Rect _regionDip, _workDip;
    readonly double _monitorScaleX, _monitorScaleY;
    System.Diagnostics.Stopwatch? _clock;
    Action? _onStart, _onStop;
    bool _armed, _finished;

    /// <summary>当前录制面板；没有时为 null。</summary>
    public static RecordPanelWindow? Current => _current;

    /// <summary>显示已确认的录制范围，等待点击或确认键后起录。</summary>
    /// <param name="region">选中的物理像素区域。</param>
    /// <param name="monitorDevice">区域所在显示器。</param>
    /// <param name="onStart">开始录制的回调。</param>
    /// <param name="onStop">取消或停止的回调。</param>
    /// <returns>独立的录制面板。</returns>
    public static RecordPanelWindow ShowArmed(RectI region, string monitorDevice, Action onStart, Action onStop)
    {
        var window = Create(region, monitorDevice, onStop);
        RegisterPanel(window); window.SetArmed(onStart); window.Show(); return window;
    }

    /// <summary>显示正在录制的时长和停止按钮。</summary>
    /// <param name="region">选中的物理像素区域。</param>
    /// <param name="monitorDevice">区域所在显示器。</param>
    /// <param name="onStop">停止录制的回调。</param>
    /// <returns>独立的录制面板。</returns>
    public static RecordPanelWindow ShowRecording(RectI region, string monitorDevice, Action onStop)
    {
        var window = Create(region, monitorDevice, onStop);
        RegisterPanel(window); window.SwitchToRecording(); window.Show(); return window;
    }

    /// <summary>后端启动期间显示状态，并提供停止入口。</summary>
    /// <param name="region">选中的物理像素区域。</param>
    /// <param name="monitorDevice">区域所在显示器。</param>
    /// <param name="onStop">停止录制的回调。</param>
    /// <returns>独立的录制面板。</returns>
    internal static RecordPanelWindow ShowStarting(RectI region, string monitorDevice, Action onStop)
    {
        var window = Create(region, monitorDevice, onStop);
        RegisterPanel(window);
        window.ShowRunState(Loc.T(K.Capture.RecordStarting), recording: false);
        window.Show();
        return window;
    }

    /// <summary>切到录制状态，释放准备阶段的按键接管并开始计时。</summary>
    public void SwitchToRecording()
    {
        if (_finished || _clock != null) return;
        _clock = System.Diagnostics.Stopwatch.StartNew();
        ShowRunState(RecordingLabel(), recording: true);
        UpdateTime();
        _tick.Start();
    }

    /// <summary>进入等待确认状态，设置起录回调并刷新面板。</summary>
    /// <param name="onStart">确认开始录制的回调。</param>
    internal void SetArmed(Action onStart)
    {
        _armed = true; _onStart = onStart;
        _readyDetails.Visibility = _start.Visibility = Visibility.Visible;
        _recordStatus.Visibility = _dot.Visibility = _time.Visibility = Visibility.Collapsed;
        _stopText.Text = Loc.T(K.Common.Cancel); _stop.ToolTip = Loc.F(K.Capture.RecordCancelKey, _cancelChord);
        RefreshReadyKeys();
        ResizePanel();
    }

    void StartRequested()
    {
        if (!_armed || _finished) return;
        var start = _onStart;
        ShowRunState(Loc.T(K.Capture.RecordStarting), recording: false);
        start?.Invoke();
    }

    void ShowRunState(string status, bool recording)
    {
        _armed = false;
        ReleaseReadyKeys();
        _onStart = null;
        _readyDetails.Visibility = _start.Visibility = Visibility.Collapsed;
        _recordStatus.Text = status;
        _recordStatus.Visibility = Visibility.Visible;
        _dot.Visibility = _time.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        _stopText.Text = Loc.T(K.Actions.RecordStopLabel);
        _stop.ToolTip = _stopText.Text;
        ResizePanel();
    }

    void StopRequested()
    {
        if (_finished) return;
        _finished = true;
        var stop = _onStop; _onStop = null;
        Close(); stop?.Invoke();
    }

    /// <summary>关闭当前面板并停止其计时和会话按键接管。</summary>
    public static void Dismiss()
    {
        var window = _current; _current = null;
        window?.Close();
    }

    static RecordPanelWindow Create(RectI region, string monitorDevice, Action onStop)
    {
        var monitor = Monitors.ByDevice(monitorDevice) ?? Monitors.Nearest(region.X, region.Y);
        var workArea = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == monitor.DeviceName)?.WorkingArea
            ?? new System.Drawing.Rectangle(monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.W, monitor.Bounds.H);
        var work = new RectI(workArea.X, workArea.Y, workArea.Width, workArea.Height);
        var settings = Services.AppHost.Current.Settings?.Current;
        return new RecordPanelWindow(region, work, Monitors.DpiScaleOf(monitor), settings?.PickerConfirmChord,
            settings?.PickerCancelChord, onStop);
    }

    /// <summary>按给定的范围、工作区和键位构造录制面板。</summary>
    /// <param name="region">录制范围，使用物理像素。</param>
    /// <param name="work">显示器工作区，使用物理像素。</param>
    /// <param name="scale">显示器横纵缩放率。</param>
    /// <param name="confirmChord">准备阶段的确认键。</param>
    /// <param name="cancelChord">准备阶段的取消键。</param>
    /// <param name="onStop">取消准备或停止录制的回调。</param>
    internal RecordPanelWindow(RectI region, RectI work, (double Sx, double Sy) scale, string? confirmChord,
        string? cancelChord, Action onStop)
    {
        _onStop = onStop;
        Title = "NekoCapture Record Panel";
        Fluent.BorderlessOverlay(this); SizeToContent = SizeToContent.Manual;
        var (sx, sy) = scale;
        (_monitorScaleX, _monitorScaleY) = scale;
        _workDip = new Rect(work.X / sx, work.Y / sy, work.W / sx, work.H / sy);
        _regionDip = new Rect(region.X / sx, region.Y / sy, region.W / sx, region.H / sy);
        _dot = new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Theme.Danger),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _time = new TextBlock { Text = "0:00.0", FontSize = 13, Foreground = Theme.TextBrush,
            VerticalAlignment = VerticalAlignment.Center, Width = 62 };
        _recordStatus = new TextBlock { Text = Loc.T(K.Capture.RecordActive), FontSize = 11.5,
            Foreground = Theme.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _startText = new TextBlock { Text = Loc.T(K.Common.RecordStartLabel), FontSize = 12.5,
            Foreground = new SolidColorBrush(Fluent.OnAccentColor(Theme.Accent)) };
        _stopText = new TextBlock { FontSize = 12.5, Foreground = Theme.TextBrush };
        _start = PanelButton(_startText, Theme.AccentBrush);
        _stop = PanelButton(_stopText, Theme.RowBgBrush); _stop.Margin = new Thickness(8, 0, 0, 0);
        _start.Click += (_, _) => StartRequested();
        _stop.Click += (_, _) => StopRequested();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _recordStatus, _dot, _time, _start, _stop } };
        _confirmChord = ValidPanelChord(confirmChord, "Enter");
        _cancelChord = ValidPanelChord(cancelChord, "Esc");
        _confirmKey = PanelChord(_confirmChord); _cancelKey = PanelChord(_cancelChord);
        _readyDetails = new StackPanel { MaxWidth = Math.Min(300, _workDip.Width - 40), Margin = new Thickness(0, 0, 0, 10) };
        _readyDetails.Children.Add(new TextBlock { Text = Loc.T(K.Capture.RecordReady), FontSize = 13,
            FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush });
        _readyDetails.Children.Add(new TextBlock { Text = Loc.F(K.Capture.Region, region.W, region.H), FontSize = 11,
            Foreground = Theme.TextBrush, Margin = new Thickness(0, 3, 0, 0) });
        _start.ToolTip = Loc.F(K.Capture.RecordStartKey, _confirmChord);
        _card = new Border { Background = Theme.CardBgBrush, BorderBrush = Fluent.CardEdge(), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9),
            Child = new StackPanel { Children = { _readyDetails, row } } };
        Content = _card;
        _tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += (_, _) => UpdateTime();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            uint style = Native.Win32.GetWindowLongW(hwnd, Native.Win32.GWL_EXSTYLE);
            Native.Win32.SetWindowLongW(hwnd, Native.Win32.GWL_EXSTYLE,
                style | Native.Win32.WS_EX_NOACTIVATE | Native.Win32.WS_EX_TOOLWINDOW);
            Fluent.ExcludeFromCapture(hwnd);
        };
        Closed += (_, _) =>
        {
            _armed = false; _finished = true; ReleaseReadyKeys(); _tick.Stop(); _clock = null;
            _onStart = _onStop = null;
            UnregisterPanel(this);
        };
        Fluent.FadeIn(this, Fluent.Motion.EnterMs, 8, offscreenFirstFrame: true);
    }

    static Button PanelButton(TextBlock text, Brush fill) => Fluent.Ui(new Button
    {
        Content = text, Background = fill, BorderThickness = new Thickness(0),
        Padding = new Thickness(12, 6, 12, 6),
    });

    void UpdateTime()
    {
        if (_clock == null) return;
        var time = _clock.Elapsed;
        _time.Text = $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 100}";
    }
}
