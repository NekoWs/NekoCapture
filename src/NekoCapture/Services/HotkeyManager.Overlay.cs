using GestureCore;
using KeyInterop = System.Windows.Input.KeyInterop;
using WpfModifiers = System.Windows.Input.ModifierKeys;

namespace NekoCapture.Services;

/// <summary>非激活浮窗的单次按键在窗口消失后仍接管连发和抬起，避免向前台重复发送复制。</summary>
public sealed partial class HotkeyManager
{
    readonly HashSet<uint> _overlayKeyUps = new();

    /// <summary>文本控件在界面线程更新键盘焦点，钩子只读取快照，不查询输入法或其他进程。</summary>
    internal static volatile bool TextInputFocused;

    /// <summary>处理浮窗、倒计时与选区的一次性命令，放行无关的输入。</summary>
    /// <param name="key">主键虚拟键码。</param>
    /// <param name="down">按下或连发时为真。</param>
    /// <param name="mods">本次事件的修饰键快照。</param>
    /// <returns>此按键是否已被浮窗接管。</returns>
    internal bool RouteOverlayKey(uint key, bool down, ModifierKeys mods)
    {
        if (_overlayKeyUps.Contains(key))
        {
            if (!down) { _overlayKeyUps.Remove(key); SessionsChanged(); }
            return true;
        }
        if (!down) return false;
        Action? action = null;
        if (key == 0x1B && mods == ModifierKeys.None && ScrollActive) action = ScrollCancel;
        else if (key == 0x1B && mods == ModifierKeys.None && CountdownActive) action = CountdownEsc;
        else if (ToastActive && !TextInputFocused)
        {
            if (mods == ModifierKeys.None && key == 0x0D) action = ToastEnter;
            else if (mods == ModifierKeys.None && key == 0x1B) action = ToastEsc;
            else if (ToastCopy is { } copy && MatchToastCopy(key, mods)) action = copy;
        }
        if (action != null)
        {
            _overlayKeyUps.Add(key);
            action();
            return true;
        }
        if (!PickerActive || PickerKey is not { } picker || !picker(key)) return false;
        _overlayKeyUps.Add(key);
        return true;
    }

    static bool MatchToastCopy(uint key, ModifierKeys mods)
    {
        if (Core.EditorChord.Parse(ToastCopyChord) is not { } chord || KeyInterop.VirtualKeyFromKey(chord.Key) != key)
            return false;
        var expected = ModifierKeys.None;
        if ((chord.Mods & WpfModifiers.Control) != 0) expected |= ModifierKeys.Control;
        if ((chord.Mods & WpfModifiers.Alt) != 0) expected |= ModifierKeys.Alt;
        if ((chord.Mods & WpfModifiers.Shift) != 0) expected |= ModifierKeys.Shift;
        if ((chord.Mods & WpfModifiers.Windows) != 0) expected |= ModifierKeys.Win;
        return mods == expected;
    }
}
