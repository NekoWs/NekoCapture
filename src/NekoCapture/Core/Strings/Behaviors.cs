namespace NekoCapture.Core;

/// <summary>行为入口与事件分支文案。</summary>
public static partial class K
{
    /// <summary>行为页与图校验文案。</summary>
    public static partial class Behaviors
    {
        public static readonly Str Title = new("behaviors.title", "行为", "Behaviors");
        public static readonly Str CaptureFlow = new("behaviors.captureFlow", "捕获", "Capture");
        public static readonly Str EditStill = new("behaviors.editStill", "编辑截图", "Edit screenshot");
        public static readonly Str Add = new("behaviors.add", "新建行为", "New behavior");
        /// <summary>尚无动作且未命名的行为。</summary>
        public static readonly Str NewName = new("behaviors.newName", "新行为", "New behavior");
        public static readonly Str Delete = new("behaviors.delete", "删除行为", "Delete behavior");
        /// <summary>动作列表为空时的状态。</summary>
        public static readonly Str NoActions = new("behaviors.noActions", "尚未添加动作", "No actions yet");
        /// <summary>新增动作的按钮。</summary>
        public static readonly Str AddAction = new("behaviors.addAction", "添加动作", "Add action");
        /// <summary>动作选择器的搜索框。</summary>
        public static readonly Str SearchActions = new("behaviors.searchActions", "搜索动作或用途", "Search actions or descriptions");
        /// <summary>动作搜索没有匹配时的状态。</summary>
        public static readonly Str NoMatchingActions = new("behaviors.noMatchingActions", "找不到匹配的动作", "No matching actions");
        /// <summary>设置哪些动作参数可以由触发覆盖。</summary>
        public static readonly Str ExposeToTriggers = new("behaviors.exposeToTriggers", "哪些设置可单独调整", "Customize per trigger");
        /// <summary>选中动作的事件分支标题。</summary>
        public static readonly Str Events = new("behaviors.events", "后续动作", "Follow-up actions");
        /// <summary>编辑行为名称的按钮。</summary>
        public static readonly Str Rename = new("behaviors.rename", "重命名行为", "Rename behavior");
        /// <summary>调用行为的目标选择。</summary>
        public static readonly Str Entry = new("behaviors.entry", "要执行的行为", "Behavior to run");
        public static readonly Str InitialMode = new("behaviors.initialMode", "初始模式", "Initial mode");
        public static readonly Str NodeDefault = new("behaviors.nodeDefault", "使用行为设置", "Use behavior setting");
        public static readonly Str SelectOnly = new("behaviors.selectOnly", "仅选区", "Select region only");
        public static readonly Str SelectOnlyDesc = new("behaviors.selectOnlyDesc", "保存并复用选区，隐藏模式按钮", "Store and reuse the region; hide the mode switch.");
        public static readonly Str ClearRegion = new("behaviors.clearRegion", "清除选区", "Clear stored region");
        public static readonly Str ClearRegionDesc = new("behaviors.clearRegionDesc", "清除持续保存的区域与范围轮廓", "Clear the stored region and its outline");
        public static readonly Str StoredRequired = new("behaviors.storedRequired", "使用已选区域", "Use selected region");
        public static readonly Str StoredRequiredDesc = new("behaviors.storedRequiredDesc", "复用已选区域；无选区时执行失败分支", "Reuse the selected region; run the failure branch if none exists.");
        public static readonly Str SaveResult = new("behaviors.saveResult", "保存捕获结果", "Save capture result");
        /// <summary>将当前捕获输出到保存位置。</summary>
        public static readonly Str SaveResultDesc = new("behaviors.saveResultDesc", "将本次截图或录制写入设置的保存目录。", "Save this screenshot or recording to the capture folder.");
        public static readonly Str Call = new("behaviors.call", "调用行为", "Call behavior");
        public static readonly Str CallDesc = new("behaviors.callDesc", "执行所选行为，完成后继续", "Run the selected behavior, then continue.");
        public static readonly Str Done = new("behaviors.done", "完成后", "After completion");
        public static readonly Str Cancel = new("behaviors.cancel", "取消后", "After cancellation");
        /// <summary>关闭编辑器时已有保存或采用的结果。</summary>
        public static readonly Str Saved = new("behaviors.saved", "保存或采用后", "Saved or applied");
        /// <summary>编辑器未输出时的关闭事件。</summary>
        public static readonly Str Closed = new("behaviors.closed", "直接关闭", "Closed without output");
        public static readonly Str Stopped = new("behaviors.stopped", "停止后", "After stopping");
        public static readonly Str Started = new("behaviors.started", "开始后", "After starting");
        public static readonly Str ShowSwitch = new("behaviors.showSwitch", "显示模式按钮", "Show mode switch");
        /// <summary>处理失败或取消后是否继续同级步骤。</summary>
        public static readonly Str Continue = new("behaviors.continue", "继续执行下一步", "Continue with the next step");
        /// <summary>动作选择与排序的操作提示。</summary>
        public static readonly Str Description = new("behaviors.description", "点击编辑后续动作，拖动或按 Alt+方向键排序", "Select to edit follow-ups. Drag or use Alt+Left or Alt+Right to reorder.");
        public static readonly Str Invalid = new("behaviors.invalid", "行为连接无效或存在循环", "Invalid behavior connection or cycle");
        public static readonly Str Empty = new("behaviors.empty", "未连接行为", "No behavior connected");
        public static readonly Str HoldMs = new("behaviors.holdMs", "长按阈值", "Hold threshold");
        public static readonly Str ClickMs = new("behaviors.clickMs", "连击间隔", "Multi-click interval");
        public static readonly Str TimingHint = new("behaviors.timingHint", "单位为毫秒；同键手势共用长按阈值", "Milliseconds; gestures on the same key share a hold threshold.");
        public static readonly Str RecordingReady = new("behaviors.recordingReady", "录制完成", "Recording complete");
        public static readonly Str ActionDone = new("behaviors.actionDone", "行为已完成", "Behavior completed");
        public static readonly Str ActionFailed = new("behaviors.actionFailed", "行为执行失败", "Behavior failed");
        public static readonly Str ActionCancelled = new("behaviors.actionCancelled", "行为已取消", "Behavior cancelled");
    }
}
