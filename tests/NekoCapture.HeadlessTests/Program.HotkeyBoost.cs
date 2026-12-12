using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

/// <summary>验证快捷键提级、恢复和触发页开关。</summary>
static partial class Program
{
    [DllImport("kernel32.dll")]
    private static extern int GetThreadPriority(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    private static void TestHotkeyBoost()
    {
        int before = GetThreadPriority(GetCurrentThread());
        using (new HotkeyPriority(false))
            Require(!HotkeyPriority.Active && GetThreadPriority(GetCurrentThread()) == before, "关闭加速时应沿用原优先级。");
        try
        {
            using var outer = new HotkeyPriority(true);
            using (new HotkeyPriority(true))
                Require(HotkeyPriority.Active && GetThreadPriority(GetCurrentThread()) == 15, "应使用非实时进程内的最高线程优先级。");
            Require(HotkeyPriority.Active && GetThreadPriority(GetCurrentThread()) == 15, "嵌套调用不能提前恢复外层优先级。");
            Require(Task.Run(() => !HotkeyPriority.Active).GetAwaiter().GetResult(), "后台任务不能继承界面线程的提级状态。");
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { }
        Require(!HotkeyPriority.Active && GetThreadPriority(GetCurrentThread()) == before, "取消操作后应恢复调用线程的原优先级。");
        try
        {
            Require(SetThreadPriority(GetCurrentThread(), 15), "测试线程无法设置初始优先级。");
            using (new HotkeyPriority(true))
                Require(HotkeyPriority.Active, "已经处于最高优先级的界面线程仍应启用后台取帧加速。");
            Require(!HotkeyPriority.Active && GetThreadPriority(GetCurrentThread()) == 15, "退出时应保留外部设置的优先级。");
        }
        finally { SetThreadPriority(GetCurrentThread(), before); }

        var service = new SettingsService();
        var window = new SettingsWindow(service, animateEntrance: false);
        try
        {
            window.Build("hotkeys");
            var root = (FrameworkElement)window.Content;
            RenderIcons(root, 820, 660);
            var row = VisualChildren(root).OfType<Grid>().Single(item => Equals(item.ToolTip, Loc.T(K.Hotkeys.BoostHint)));
            bool initial = service.Current.HotkeyBoost;
            foreach (bool expected in new[] { !initial, initial })
            {
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Require(service.Current.HotkeyBoost == expected, "触发页开关应立即更新快捷键呼出加速设置。");
            }
        }
        finally { window.Close(); }
    }
}
