using NekoCapture.Core;
using GC = GestureCore;

namespace NekoCapture.Services;

/// <summary>将行为入口或动作链投递到 UI 线程，输入钩子内只做受理判定。</summary>
sealed class GestureInvoker : GC.IChainInvoker
{
    readonly AppHost _host;

    /// <summary>绑定应用宿主。</summary>
    /// <param name="host">提供捕获控制器的宿主。</param>
    public GestureInvoker(AppHost host) => _host = host;

    /// <inheritdoc/>
    public void BeginBinding(GC.GestureBinding binding) { }

    /// <inheritdoc/>
    public bool InvokeChain(GC.GestureBinding binding)
    {
        if (binding.Actions.Count == 0) return false;
        long posted = System.Diagnostics.Stopwatch.GetTimestamp();
        Post(() => Capture.PickerTiming.Dispatch([], posted, () => RunOnUi(_host, binding)));
        return true;
    }

    /// <summary>在已投递的 UI 回调内解析并启动绑定，常驻入口直接使用已验证的配置。</summary>
    /// <param name="host">当前应用宿主。</param>
    /// <param name="binding">手势引擎匹配的绑定。</param>
    /// <param name="dto">常驻命令对应的当前配置，单进程入口按组合键核对。</param>
    internal static void RunOnUi(AppHost host, GC.GestureBinding binding, GestureBindingDto? dto = null)
    {
        if (binding.Actions.Count == 0) return;
        var settings = host.Settings.Current;
        using var priority = new HotkeyPriority(settings.HotkeyBoost);
        var config = settings.Gestures;
        if (!config.Enabled) return;
        dto ??= config.Bindings.FirstOrDefault(b => b.Enabled && b.Id == binding.Id
            && string.Equals(b.Trigger, binding.Trigger.ToString(), StringComparison.OrdinalIgnoreCase)
            && b.ToBinding()?.Chord.Equals(binding.Chord) == true);
        if (dto is { EntryId.Length: > 0 })
        {
            var hold = binding.Trigger == GC.TriggerKind.Hold ? binding.Chord : null;
            var release = binding.Trigger == GC.TriggerKind.HoldRelease && config.HasHoldBinding(binding.Chord)
                ? binding.Chord : null;
            host.Controller.BeginBehavior(config.BindingGraph(dto), dto.EntryId, dto.Id, hold, release);
            return;
        }
        if (dto == null) return;
        var chain = binding.Actions.Concat(binding.OnComplete).Select(GestureActions.Canonical).ToArray();
        host.Controller.BeginChain(chain, binding.OnFail.ToArray(), binding.Fallback);
    }

    /// <summary>把单步动作作为动作链投递。</summary>
    /// <param name="actionName">动作名。</param>
    /// <returns>动作名是否可识别。</returns>
    public bool Invoke(string actionName)
    {
        if (!GestureActions.IsValid(actionName)) return false;
        Post(() => _host.Controller.BeginChain(new[] { GestureActions.Canonical(actionName) }, Array.Empty<string>()));
        return true;
    }

    static void Post(Action action)
    {
        var app = System.Windows.Application.Current;
        if (app == null) { action(); return; }
        app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, action);
    }
}
