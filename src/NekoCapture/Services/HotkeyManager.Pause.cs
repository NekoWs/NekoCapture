namespace NekoCapture.Services;

/// <summary>用户主动暂停与界面输入期间的临时暂停分别管理，已打开的捕获窗口仍可确认或取消。</summary>
public sealed partial class HotkeyManager
{
    private static int _inputScopes;

    /// <summary>用户在托盘或命令行切换的全局快捷键暂停状态。</summary>
    public static bool Paused
    {
        get => _paused;
        set
        {
            bool changed = _paused != value;
            _paused = value;
            // 界面进程重启时也要让常驻端结束上一个窗口的临时暂停。
            PublishInputState();
            if (changed) PauseChanged?.Invoke();
        }
    }

    /// <summary>全局手势引擎需要暂时放行输入时为真。</summary>
    internal static bool GestureInputPaused => _paused || Volatile.Read(ref _inputScopes) > 0;

    /// <summary>只通知主动暂停或恢复。输入框的焦点变化不改变菜单和托盘图标。</summary>
    internal static event Action? PauseChanged;

    private static void PublishInputState()
    {
        bool paused = GestureInputPaused;
        if (paused) AppHost.Current.Gestures?.ResetInput();
        ResidentBridge.PublishPause(paused, Paused);
    }

    /// <summary>临时放行全局手势，录入框和搜索框可在焦点交接时重叠持有。</summary>
    /// <returns>离开输入框时释放，重复释放没有影响。</returns>
    internal static IDisposable PauseForInput()
    {
        if (Interlocked.Increment(ref _inputScopes) == 1) PublishInputState();
        return new InputScope();
    }

    private sealed class InputScope : IDisposable
    {
        private int _released;

        /// <summary>结束本次临时暂停，保留用户当前选择。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0 && Interlocked.Decrement(ref _inputScopes) == 0)
                PublishInputState();
        }
    }
}
