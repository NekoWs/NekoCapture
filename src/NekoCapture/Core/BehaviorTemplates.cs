namespace NekoCapture.Core;

/// <summary>从空行为创建独立、可继续编辑的常用动作。</summary>
/// <param name="Name">用于选择模板和命名新行为的本地化词条。</param>
/// <param name="Icon">模板图标名称。</param>
/// <param name="Steps">选区确认后或全屏捕获时执行的动作。</param>
internal sealed record BehaviorTemplate(Str Name, string Icon, string[] Steps)
{
    /// <summary>触发页与行为页共用的选区识别模板。</summary>
    internal static readonly BehaviorTemplate OcrCopy = new(K.Hotkeys.OcrCopyShortcut, "recognize-text", [GestureActions.OcrCopyAll]);

    /// <summary>模板内用选区的初始模式决定执行截图或录制。</summary>
    internal static readonly BehaviorTemplate[] All =
    [
        new(K.Behaviors.ShotCopy, "copy", [GestureActions.GrabStill, GestureActions.CopyLast]),
        new(K.Behaviors.ShotSave, "save", [GestureActions.GrabStill, GestureActions.SaveResult]),
        new(K.Behaviors.ShotEdit, "edit", [GestureActions.GrabStill, GestureActions.EditResult]),
        new(K.Behaviors.ShotPin, "pin", [GestureActions.GrabStill, GestureActions.PinSelection]),
        OcrCopy,
        new(K.Behaviors.VideoEdit, "video", [GestureActions.RecordStart, GestureActions.EditLastVideo]),
        new(K.Behaviors.ScreenCopy, "display", [GestureActions.CaptureFrame, GestureActions.CopyLast]),
        new(K.Behaviors.ScrollCopy, "scroll-capture", [GestureActions.ScrollCapture, GestureActions.CopyLast]),
    ];

    /// <summary>在添加任何节点前确认图中有足够空间。</summary>
    /// <param name="graph">当前方案。</param>
    /// <returns>可以完整添加此模板时为真。</returns>
    internal bool Fits(BehaviorGraph graph) =>
        graph.Nodes.Count + Steps.Length + (Steps[0] == GestureActions.CaptureFrame ? 0 : 1) <= BehaviorGraph.MaxNodes;

    /// <summary>填充空入口。全屏直接取图，录制的后续动作等到停止事件。</summary>
    /// <param name="graph">当前方案。</param>
    /// <param name="flow">待填充的行为。</param>
    /// <returns>成功创建动作时为真。</returns>
    internal bool Apply(BehaviorGraph graph, BehaviorFlow flow)
    {
        bool fullScreen = Steps[0] == GestureActions.CaptureFrame;
        if (flow.Steps.Count > 0 || !graph.Flows.Contains(flow) || !Fits(graph)) return false;
        var target = flow.Steps;
        if (!fullScreen)
        {
            var pick = graph.Add(GestureActions.Select);
            target.Add(pick.Id);
            pick.ShowModeSwitch = false;
            pick.RecordMode = Steps[0] == GestureActions.RecordStart;
            pick.ExposedParameters = [];
            target = pick.Branches[pick.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still];
        }
        foreach (string action in Steps)
        {
            var step = graph.Add(action);
            target.Add(step.Id);
            if (action == GestureActions.RecordStart) target = step.Branches[BehaviorPorts.Done];
        }
        if (flow.Name.Length == 0) flow.Name = Loc.T(Name);
        return true;
    }
}
