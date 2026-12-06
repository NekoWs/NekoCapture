namespace NekoCapture.Runtime;

/// <summary>在双击判定完成后提交互斥的托盘单击与双击。</summary>
internal sealed class TrayClickGate
{
    private string _single = "", _double = "";
    private bool _ignoreRelease;
    /// <summary>单击正在等待双击判定。</summary>
    internal bool Pending { get; private set; }

    /// <summary>应用可执行触发标识并清除未完成判定。</summary>
    /// <param name="single">单击标识；空值不执行。</param>
    /// <param name="doubleClick">双击标识；空值不执行。</param>
    internal void Configure(string single, string doubleClick)
    {
        if (_single == single && _double == doubleClick) return;
        _single = single;
        _double = doubleClick;
        Pending = false;
    }

    /// <summary>新一轮按下时清除上一轮双击可能遗留的释放抑制。</summary>
    internal void Press() => _ignoreRelease = false;

    /// <summary>处理左键释放。</summary>
    /// <returns>立即执行的触发标识；空值表示忽略或等待。</returns>
    internal string Release()
    {
        if (_ignoreRelease) { _ignoreRelease = false; return ""; }
        if (_double.Length == 0) return _single;
        Pending = _single.Length > 0;
        return "";
    }

    /// <summary>处理系统确认的左键双击，取消待定单击。</summary>
    /// <returns>应执行的双击标识；未配置时为空。</returns>
    internal string DoubleClick()
    {
        Pending = false;
        _ignoreRelease = true;
        return _double;
    }

    /// <summary>双击窗口结束后提交待定单击。</summary>
    /// <returns>应执行的单击标识；没有待定单击时为空。</returns>
    internal string Flush()
    { bool pending = Pending; Pending = false; return pending ? _single : ""; }
}
