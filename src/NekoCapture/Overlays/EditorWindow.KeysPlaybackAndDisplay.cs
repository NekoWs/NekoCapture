using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>
/// EditorWindow partial：快捷键分派、播放控制与当前帧显示（位图惰性缓存）。
/// </summary>
public sealed partial class EditorWindow : Window
{

    #region 按键分派与播放/帧显示
    static readonly bool TraceEditorKeys = Environment.GetEnvironmentVariable("NC_TRACE_KEYS") == "1";


    /// <summary>键位 → 命令的分派表，由 <see cref="EditorCommands.BuildMap"/> 按当前设置生成；
    /// null 表示设置改过、下一次按键前重建。</summary>
    Dictionary<(ModifierKeys Mods, Key Key), List<string>>? _keyMap;

    /// <summary>设置变更：丢掉分派表，下一次按键按新键位重建。</summary>
    void Editor_OnKeysChanged()
    {
        _keyMap = null;
        foreach (var (button, command, label, _) in _workspaceButtons)
            if (command != null) button.ToolTip = CommandTip(command, label);
        UpdateEditorStatus();
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_textInput != null || e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        var mods = e.KeyboardDevice.Modifiers;
        // Alt 组合在 WPF 里报成 Key.System，真身在 SystemKey 里，不还原就永远命不中键位表
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.IsRepeat && (key == Key.Escape || key == Key.Enter && _textEnterRepeat)) { e.Handled = true; return; }
        if (key == Key.Enter) _textEnterRepeat = false;
        if (_workspaceMenu is { IsOpen: true }) return;
        if (_colorPop is { IsOpen: true } || _widthPop is { IsOpen: true })
        {
            if (key == Key.Escape) { CloseStep(); e.Handled = true; }
            return;
        }
        if (Keyboard.FocusedElement is System.Windows.Controls.Button or System.Windows.Controls.Border or System.Windows.Controls.CheckBox
            && mods == ModifierKeys.None && key is Key.Enter or Key.Space) return;
        DispatchKey(mods, key, e);
    }

    /// <summary>测试通道：把一次按键直投分派表。编辑器窗未激活时 WPF 不会把 PostMessage 的键
    /// 路由进来，而激活窗口本身就是一次抢前台——键盘焦点与前台在 Win32 里是绑死的。
    /// 修饰键由调用方显式给出：真实键盘状态在测试里不可控。</summary>
    /// <param name="mods">修饰键状态。</param>
    /// <param name="key">WPF 键。</param>
    internal void FeedKeyForTest(ModifierKeys mods, Key key) => DispatchKey(mods, key, null);

    /// <summary>键位 → 命令的分派主体。真实按键与测试直投共用这一条，区别只在有没有可标记的
    /// <see cref="KeyEventArgs"/>。</summary>
    /// <param name="mods">本次按键的修饰键状态。</param>
    /// <param name="key">主键（Alt 组合已由调用方从 SystemKey 还原）。</param>
    /// <param name="e">触发分派的按键事件；测试直投为 null。</param>
    void DispatchKey(ModifierKeys mods, Key key, KeyEventArgs? e)
    {
        if (_textInput != null) return;
        if (TraceEditorKeys) Trace.Log($"editor key={mods}+{key}");
        _keyMap ??= EditorCommands.BuildMap(_settings.Current);
        if (_ocrBar != null)
        {
            if (_ocrSelection?.HandleKey(mods, key, e?.IsRepeat == true) == true || key == Key.Escape)
            {
                if (_ocrSelection == null) ExitOcr();
                if (e != null) e.Handled = true;
                return;
            }
            if (!_keyMap.TryGetValue((mods, key), out var commands)) return;
            if (commands.Contains("ocr") || commands.Contains("close"))
            {
                if (e?.IsRepeat != true) ExitOcr();
            }
            else if (_ocrSelection?.TextPane.IsKeyboardFocusWithin != true &&
                commands.FirstOrDefault(id => id.StartsWith("zoom-", StringComparison.Ordinal)) is { } zoom) Run(zoom, e);
            else return;
            if (e != null) e.Handled = true;
            return;
        }
        if (!_keyMap.TryGetValue((mods, key), out var ids)) return;
        foreach (var id in ids)
            if (Run(id, e)) { if (e != null) e.Handled = true; return; }
    }

    /// <summary>执行一条编辑器命令。命令与键位解耦：键位由设置页配置，这里只认命令 Id。</summary>
    /// <param name="id">命令 Id，取自 <see cref="EditorCommands"/>。</param>
    /// <param name="e">触发本次分派的按键事件；测试直投为 null。</param>
    /// <returns>命令成立并已执行返回真；条件不成立返回假，同一个键位上的下一条命令接着试。</returns>
    bool Run(string id, KeyEventArgs? e)
    {
        // 拖动中画布显示的是预览位置。松手前禁止用旧范围复制或导出。
        if (id != "close" && (_pending?.Kind == Drawing.AnnKind.Mosaic ||
            _moveAnn?.Kind == Drawing.AnnKind.Mosaic || _resizeAnn?.Kind == Drawing.AnnKind.Mosaic)) return true;
        if (_encoding && id is not ("close" or "help" or "zoom-in" or "zoom-out" or "zoom-fit" or "zoom-one")) return true;
        if (!MultiFrame && id is "play-toggle" or "frame-prev" or "frame-next" or "sec-prev" or "sec-next"
            or "speed-up" or "speed-down" or "speed-reset" or "save-recording" or "trim-a" or "trim-b" or "trim-clear") return false;
        if (e?.IsRepeat == true && id is "save-frame" or "copy-frame" or "pin-frame" or "ocr"
            or "save-recording" or "save-afterimage" or "commit" or "play-toggle" or "close") return true;
        switch (id)
        {
            // 选中工具下 Delete/Backspace=删对象：这条只在有选中时成立，落空就交给同键的撤销 / 清裁剪
            case "delete-object":
                if (!(_tool == Tool.Select && _sel != null)) return false;
                DeleteSelected();
                return true;
            case "undo": UndoAnn(); return true;
            case "redo": RedoAnn(); return true;
            case "color-custom": PickCustomColor(); return true;
            case "width-popup": if (_widthMoreBtn == null) return false; ShowWidthPopup(_widthMoreBtn); return true;

            case "save-frame": SaveFrame(); return true;
            case "copy-frame": CopyCurrentFrame(); return true;
            case "pin-frame": PinCurrentFrame(); return true;
            case "ocr": OcrCurrentFrame(); return true;
            case "save-recording": SaveRecording(); return true;
            case "save-afterimage": SaveAfterimage(); return true;

            case "zoom-in": ZoomStep(1.25); return true;
            case "zoom-out": ZoomStep(1 / 1.25); return true;
            case "zoom-fit": ZoomFit(); return true;
            case "zoom-one": ZoomOneToOne(); return true;

            case "play-toggle": TogglePlay(); return true;
            case "frame-prev": Step(-1); return true;
            case "frame-next": Step(+1); return true;
            case "sec-prev": StepSeconds(-1); return true;
            case "sec-next": StepSeconds(1); return true;
            case "speed-up": SetSpeed(_speed * 2); return true;
            case "speed-down": SetSpeed(_speed / 2); return true;
            case "speed-reset": SetSpeed(1.0); return true;

            // 时间轴裁剪：端点=当前帧，钳位保证至少 2 帧
            case "trim-a": SetTrimPoint(true); return true;
            case "trim-b": SetTrimPoint(false); return true;
            case "trim-clear": ResetTrim(); return true;

            case "commit": CopyEditorOutput(); return true;
            case "help": HelpWindow.ShowOrFocus(); return true;
            case "close": return CloseStep();
            default:
                if (id.StartsWith("tool.", StringComparison.Ordinal) && ToolByKey(id[5..]) is { } t)
                {
                    SetTool(t);
                    return true;
                }
                return false;
        }
    }

    /// <summary>工具键位字母 → 工具枚举：目录里的字母与这里的枚举一一对应，加新工具两处都要有。</summary>
    /// <param name="k">键位字母，<c>X</c> 是浏览态。</param>
    /// <returns>对应工具；字母不在表里返回 null。</returns>
    static Tool? ToolByKey(string k) => k switch
    {
        "X" => Tool.Browse, "V" => Tool.Select, "L" => Tool.Line, "R" => Tool.Rect,
        "O" => Tool.Ellipse, "A" => Tool.Arrow, "P" => Tool.Freehand, "H" => Tool.Highlight,
        "T" => Tool.Text, "M" => Tool.Mosaic, "C" => Tool.Crop, "N" => Tool.Number,
        _ => null,
    };

    /// <summary>Esc 的分层语义：弹层 → 导出中 → 有选中 → 绘制态 → 浏览态关闭，逐层落定，
    /// 误触 Esc 绝不丢整次捕获。</summary>
    /// <returns>恒为真：这条命令总会在某一层落定。</returns>
    bool CloseStep()
    {
        // 弹层打开时：Esc 只收弹层（分层语义的第一层）
        if (_colorPop is { IsOpen: true }) { _colorPop.IsOpen = false; return true; }
        if (_workspaceMenu is { IsOpen: true }) { _workspaceMenu.IsOpen = false; return true; }
        if (_widthPop is { IsOpen: true }) { _widthPop.IsOpen = false; return true; }
        if (CancelPendingStroke()) return true;
        switch (EscStep.Select(_encoding, _tool != Tool.Browse, _sel != null))
        {
            case EscAction.CancelEncode: CancelExport(); return true;
            case EscAction.ClearSelection:
                SetSelection(null);
                Trace.Log("editor esc→deselect");
                return true;
            case EscAction.ExitTool:
                SetTool(Tool.Browse);
                Trace.Log("editor esc→browse");
                return true;
            default: RequestEditorClose(); return true;
        }
    }

    void Step(int delta)
    {
        if (_playing) TogglePlay();
        Show(_index + delta);
    }

    void TogglePlay()
    {
        if (!MultiFrame || _encoding && !_playing) return;
        var (a, b) = TrimRange;
        if (!_playing && (_index < a || _index > b)) Show(a);
        _playing = !_playing;
        UpdatePlaybackInterval();
        if (_bPlay != null)
        {
            if (_bPlay.Content is SvgIcon icon) icon.Icon = _playing ? "pause" : "play";
            Fluent.HighlightBtn(_bPlay, _playing);
        }
        Trace.Log($"play={_playing}");
        if (_playing) _playTimer.Start();
        else _playTimer.Stop();
    }

    double _speed = 1.0;

    /// <summary>播放倍速 ×0.25–×8（＋/－ 调整，0 或 × 复位）。</summary>
    void SetSpeed(double s)
    {
        _speed = Math.Clamp(s, 0.25, 8.0);
        UpdatePlaybackInterval();
        Show(_index);
    }

    /// <summary>惰性取帧位图：命中缓存直接给，否则从帧源（内存表或 spool 磁盘）转一张，
    /// 超上限按 FIFO 逐出最久未看的。避免长录制全量驻留 OOM。</summary>
    BitmapSource Bmp(int i)
    {
        if (_bmpCache.TryGetValue(i, out var hit)) return hit;
        var bmp = BgraImage.ToSource(i == _index ? Cur() : _seq.Frames[i]);
        _bmpCache[i] = bmp; _bmpFifo.Enqueue(i);
        while (_bmpFifo.Count > _bmpCacheMax)
        {
            int k = _bmpFifo.Dequeue();
            if (k != i) _bmpCache.Remove(k);
        }
        return bmp;
    }

    void Show(int index)
    {
        int previous = _index;
        _index = Math.Clamp(index, 0, _seq.Frames.Count - 1);
        _view.Source = Bmp(_index);
        if (previous != _index) RefreshMosaics();
        UpdateEditorStatus();
        RefreshToolOptions();
        if (_playing) UpdatePlaybackInterval();
        DrawRange();
    }
    #endregion

}
