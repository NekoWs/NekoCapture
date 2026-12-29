namespace NekoCapture.Core;

/// <summary>设置界面的行为编辑文案。</summary>
public static partial class K
{
    /// <summary>流程预览、模板、触发关联与编辑反馈。</summary>
    public static partial class Behaviors
    {
        /// <summary>行为列表的编辑入口说明。</summary>
        internal static readonly Str Intro = new("behaviors.intro", "触发决定何时开始，行为决定接下来做什么。多个快捷键或托盘项可以共用一个行为。", "A trigger starts a behavior. Its actions run in order. Shortcuts and tray items can share the same behavior.");
        /// <summary>行为关联的触发与调用方。</summary>
        internal static readonly Str Uses = new("behaviors.uses", "关联 · {0}", "Used by {0}");
        /// <summary>说明编辑对其他入口的影响。</summary>
        internal static readonly Str Shared = new("behaviors.shared", "以下入口共用这个行为。修改会一起生效。", "Changes apply to all of these triggers and behaviors.");
        /// <summary>未使用的行为。</summary>
        internal static readonly Str Unlinked = new("behaviors.unlinked", "尚未关联快捷键或托盘项", "No shortcuts or tray items linked");
        /// <summary>从当前行为新建快捷键。</summary>
        internal static readonly Str LinkKey = new("behaviors.linkKey", "关联快捷键", "Link shortcut");
        /// <summary>独立行为的初始名称。</summary>
        internal static readonly Str CopyName = new("behaviors.copyName", "{0} 的副本", "{0} copy");
        /// <summary>复制行为和事件列表。</summary>
        internal static readonly Str Duplicate = new("behaviors.duplicate", "创建副本", "Duplicate behavior");
        /// <summary>替换单个触发的连接。</summary>
        internal static readonly Str UseCopy = new("behaviors.useCopy", "仅为此触发创建副本", "Make a copy for this trigger");
        /// <summary>副本边界。</summary>
        internal static readonly Str CopyHint = new("behaviors.copyHint", "副本保留此触发的设置。调用的其他行为仍然共享。", "Keep this trigger’s settings. Calls to other behaviors stay linked.");
        /// <summary>删除未引用行为的二次确认。</summary>
        internal static readonly Str RemoveCheck = new("behaviors.removeCheck", "删除“{0}”及其动作？此操作无法撤销。", "Delete “{0}” and its actions? This cannot be undone.");
        /// <summary>受引用的行为不能直接删除。</summary>
        internal static readonly Str InUse = new("behaviors.inUse", "此行为仍在使用。请先在下列入口中选择其他行为或取消关联。", "This behavior is in use. Choose a different behavior or unlink it in the entries below first.");
        /// <summary>行为编辑撤销。</summary>
        internal static readonly Str UndoEdit = new("behaviors.undoEdit", "撤销行为修改 · Ctrl+Z", "Undo behavior edit · Ctrl+Z");
        /// <summary>行为编辑重做。</summary>
        internal static readonly Str RedoEdit = new("behaviors.redoEdit", "重做行为修改 · Ctrl+Y", "Redo behavior edit · Ctrl+Y");
        /// <summary>编辑保存方式。</summary>
        internal static readonly Str SavedLive = new("behaviors.savedLive", "修改自动保存", "Changes save automatically");
        /// <summary>主列表操作说明。</summary>
        internal static readonly Str OrderHint = new("behaviors.orderHint", "点步骤看后续动作，拖动可排序。主步骤会等前一步的后续动作完成后再执行。", "Select an action to edit what follows. Drag to reorder. Each step waits for the previous step and its follow-ups.");
        /// <summary>展开可定位的执行顺序。</summary>
        internal static readonly Str ShowMap = new("behaviors.showMap", "查看完整流程", "View full sequence");
        /// <summary>折叠执行顺序。</summary>
        internal static readonly Str HideMap = new("behaviors.hideMap", "收起流程", "Hide sequence");
        /// <summary>流程图阅读方式。</summary>
        internal static readonly Str MapHint = new("behaviors.mapHint", "点击任一步骤即可编辑。缩进的步骤只在对应情况发生时执行，完成后返回上一层。", "Select a step to edit it. Indented actions run for the indicated outcome, then return to the parent list.");
        /// <summary>长流程预览上限。</summary>
        internal static readonly Str More = new("behaviors.more", "其余步骤请在对应动作中查看。", "Open the relevant action to see more steps.");
        /// <summary>选区模式决定的后续步骤。</summary>
        internal static readonly Str AfterPick = new("behaviors.afterPick", "只在选区确认“{0}”时执行下列动作。", "Run these actions only when you confirm the selection in {0} mode.");
        /// <summary>固定模式下的非默认分支。</summary>
        internal static readonly Str InactiveMode = new("behaviors.inactiveMode", "模式按钮已隐藏。只有初始模式为“{0}”的触发会走这里。", "With the switch hidden, only triggers that start in {0} mode use these steps.");
        /// <summary>取消处理次序。</summary>
        internal static readonly Str AfterCancel = new("behaviors.afterCancel", "取消时先执行下列动作。默认在这里结束。", "Run these actions on cancellation. By default, the behavior ends here.");
        /// <summary>失败处理次序。</summary>
        internal static readonly Str AfterFail = new("behaviors.afterFail", "失败时先执行下列动作。默认在这里结束。", "Run these actions on failure. By default, the behavior ends here.");
        /// <summary>录制开始事件。</summary>
        internal static readonly Str During = new("behaviors.during", "录制刚开始时执行，视频要等到停止后才能使用。", "Run when recording starts. The video is available after it stops.");
        /// <summary>录制停止事件。</summary>
        internal static readonly Str Recorded = new("behaviors.recorded", "录制结束后执行，可在这里编辑、复制或保存视频。", "Run once the recording is ready. Edit, copy or save the video here.");
        /// <summary>编辑结果交接。</summary>
        internal static readonly Str EditorSaved = new("behaviors.editorSaved", "关闭编辑器后，用最后一次成功保存或点击“采用当前修改”时的结果执行下列动作。", "When the editor closes, use the last result you saved or confirmed with “Use current edits”.");
        /// <summary>编辑器直接关闭。</summary>
        internal static readonly Str EditorClosed = new("behaviors.editorClosed", "关闭编辑器时，既没有保存也没有点击“采用当前修改”，才执行下列动作。", "Run only if you close the editor without saving or choosing “Use current edits”.");
        /// <summary>成功分支的返回顺序。</summary>
        internal static readonly Str Then = new("behaviors.then", "“{0}”成功后执行，再回到上一级继续。", "Run after “{0}” succeeds, then continue in the parent list.");
        /// <summary>取消和失败恢复开关。</summary>
        internal static readonly Str ContinueHint = new("behaviors.continueHint", "勾选后，处理完这里的动作会接着执行原列表中的下一步。", "When enabled, resume the original list after these actions finish.");
        /// <summary>缺少调用对象的就地提示。</summary>
        internal static readonly Str ChooseCall = new("behaviors.chooseCall", "请选择要执行的行为，或删除这一步。", "Choose a behavior to run or remove this step.");
        /// <summary>循环调用的禁用理由。</summary>
        internal static readonly Str CallLoop = new("behaviors.callLoop", "此选项会产生循环调用。", "This would create a circular call.");
        /// <summary>行为图容量提示。</summary>
        internal static readonly Str TooLarge = new("behaviors.tooLarge", "已达到行为数量、步骤数或嵌套深度的上限。", "The limit for behaviors, steps or nesting depth has been reached.");
        /// <summary>空行为的模板区域。</summary>
        internal static readonly Str Templates = new("behaviors.templates", "从常用流程开始", "Start with a template");
        /// <summary>空行为说明。</summary>
        internal static readonly Str TemplateHint = new("behaviors.templateHint", "选择一项填入动作，再按需要调整。也可以直接添加第一个动作。", "Choose a starting point and customize it, or add your own first action.");
        /// <summary>选区复制模板。</summary>
        internal static readonly Str ShotCopy = new("behaviors.shotCopy", "选区截图并复制", "Capture and copy");
        /// <summary>选区保存模板。</summary>
        internal static readonly Str ShotSave = new("behaviors.shotSave", "选区截图并保存", "Capture and save");
        /// <summary>截图编辑模板。</summary>
        internal static readonly Str ShotEdit = new("behaviors.shotEdit", "截图后标注", "Capture and annotate");
        /// <summary>贴图模板。</summary>
        internal static readonly Str ShotPin = new("behaviors.shotPin", "选区后贴图", "Pin a selection");
        /// <summary>录制编辑模板。</summary>
        internal static readonly Str VideoEdit = new("behaviors.videoEdit", "录制后编辑", "Record and edit");
        /// <summary>全屏模板。</summary>
        internal static readonly Str ScreenCopy = new("behaviors.screenCopy", "全屏截图并复制", "Copy full screen");
        /// <summary>滚动截图模板。</summary>
        internal static readonly Str ScrollCopy = new("behaviors.scrollCopy", "滚动截图并复制", "Scroll and copy");
        /// <summary>关闭开放项的影响。</summary>
        internal static readonly Str ResetWarning = new("behaviors.resetWarning", "取消勾选会清除此项在各触发中的单独设置，可在本页撤销。", "Unchecking an option removes its custom values from triggers. You can undo this here.");
        /// <summary>触发单独设置。</summary>
        internal static readonly Str PerTrigger = new("behaviors.perTrigger", "以下设置只影响此触发，点击还原按钮可跟随行为设置。", "These settings apply only to this trigger. Reset an option to use the shared value.");
        /// <summary>新触发无行为时的指引。</summary>
        internal static readonly Str NoConnection = new("behaviors.noConnection", "选择一个已有行为，或新建行为来设置触发后要做的事。", "Choose an existing behavior or create one to decide what this trigger does.");
        /// <summary>空行为的触发提示。</summary>
        internal static readonly Str NoSteps = new("behaviors.noSteps", "行为里还没有动作。请打开行为并添加第一步。", "This behavior has no actions yet. Open it to add the first step.");
        /// <summary>冲突触发的提示。</summary>
        internal static readonly Str Conflict = new("behaviors.conflict", "与“{0}”重复，当前触发不会执行。请换键或更改触发方式。", "Conflicts with “{0}”. Change the shortcut or trigger type to make this one work.");
        /// <summary>触发总开关关闭。</summary>
        internal static readonly Str Paused = new("behaviors.paused", "触发已暂停，快捷键和托盘行为均不会执行。", "Triggers are paused. Shortcuts and tray actions will not run.");
        /// <summary>缺少键位时的说明。</summary>
        internal static readonly Str MissingKey = new("behaviors.missingKey", "先录入快捷键", "Set a shortcut first");
        /// <summary>单条触发关闭。</summary>
        internal static readonly Str Disabled = new("behaviors.disabled", "已停用", "Disabled");
        /// <summary>当前入口初始模式。</summary>
        internal static readonly Str SummaryMode = new("behaviors.summaryMode", "{0}模式", "{0} mode");
        /// <summary>根据当前动作推荐的分组。</summary>
        internal static readonly Str Recommend = new("behaviors.recommend", "常用下一步", "Suggested next steps");
        /// <summary>区域类动作。</summary>
        internal static readonly Str PickRegion = new("behaviors.pickRegion", "范围与截图", "Regions and screenshots");
        /// <summary>录制动作。</summary>
        internal static readonly Str PickRecord = new("behaviors.pickRecord", "视频录制", "Video recording");
        /// <summary>处理动作。</summary>
        internal static readonly Str PickProcess = new("behaviors.pickProcess", "编辑与识别", "Editing and OCR");
        /// <summary>输出动作。</summary>
        internal static readonly Str PickOutput = new("behaviors.pickOutput", "保存与分享", "Saving and sharing");
        /// <summary>系统类动作。</summary>
        internal static readonly Str PickTools = new("behaviors.pickTools", "其他操作", "Other actions");
        /// <summary>区域依赖。</summary>
        internal static readonly Str NeedRegion = new("behaviors.needRegion", "通常先添加“选区”或“使用已选区域”。", "Usually follows a selection or a stored region.");
        /// <summary>图片依赖。</summary>
        internal static readonly Str NeedStill = new("behaviors.needStill", "通常先添加“截图”或“读取剪贴板图片”。", "Usually follows a screenshot or a clipboard image.");
        /// <summary>保存结果前置条件。</summary>
        internal static readonly Str NeedResult = new("behaviors.needResult", "请先截图或录制，再保存本次结果。", "Capture a screenshot or video before saving the result.");
        /// <summary>文字动作的附加搜索词。</summary>
        internal static readonly Str MatchOcr = new("behaviors.matchOcr", "OCR 提取文字 文字识别 识字", "OCR extract text recognition");
        /// <summary>录制动作的附加搜索词。</summary>
        internal static readonly Str MatchVideo = new("behaviors.matchVideo", "录屏 录像 视频", "screen recording video");
        /// <summary>保存动作的附加搜索词。</summary>
        internal static readonly Str MatchSave = new("behaviors.matchSave", "另存 文件 存图", "file save output");
        /// <summary>贴图动作的附加搜索词。</summary>
        internal static readonly Str MatchPin = new("behaviors.matchPin", "置顶 钉住", "pin on top");
        /// <summary>主列表添加。</summary>
        internal static readonly Str AddMain = new("behaviors.addMain", "追加主步骤", "Add main step");
        /// <summary>事件列表添加。</summary>
        internal static readonly Str AddFollow = new("behaviors.addFollow", "添加后续动作", "Add follow-up");
        /// <summary>共享行为提示。</summary>
        internal static readonly Str SharedCount = new("behaviors.sharedCount", "另有 {0} 个入口共用。只改这里可先创建副本。", "Shared with {0} other entries. Make a copy to edit only this trigger.");
        /// <summary>概览当前快捷键区域。</summary>
        internal static readonly Str ReadySteps = new("behaviors.readySteps", "常用快捷键", "Your shortcuts");
        /// <summary>无按键时的快捷入口。</summary>
        internal static readonly Str ConfigureKeys = new("behaviors.configureKeys", "设置快捷键", "Set up shortcuts");
        /// <summary>说明触发和行为的区别。</summary>
        internal static readonly Str LinkHint = new("behaviors.linkHint", "选择快捷键设置按键和触发方式。在「行为」中指定触发后执行哪些操作。", "Choose a shortcut to set its keys and timing. Use Behaviors to choose what happens next.");
        /// <summary>常用流程检索。</summary>
        internal static readonly Str ShortcutSearch = new("behaviors.shortcutSearch", "流程 工作流 截图后 录制后", "workflow automation after capture copy screenshot capture and copy auto copy");
        /// <summary>移除触发后的恢复入口。</summary>
        internal static readonly Str RemovedTrigger = new("behaviors.removedTrigger", "已移除“{0}”。关联的行为仍保留。", "Removed “{0}”. The behavior is still available.");
        /// <summary>恢复移除的触发。</summary>
        internal static readonly Str RestoreTrigger = new("behaviors.restoreTrigger", "撤销移除", "Undo removal");
        /// <summary>切换前说明影响。</summary>
        internal static readonly Str SwitchWarning = new("behaviors.switchWarning", "切换会替换快捷键、托盘设置和行为。可选「自定义」恢复，编辑内置方案会覆盖自定义内容。", "Switching replaces your shortcuts, tray settings and behaviors. Select Custom to restore them. Editing a preset overwrites Custom.");
        /// <summary>确认切换方案。</summary>
        internal static readonly Str ChoosePreset = new("behaviors.choosePreset", "应用此方案", "Apply preset");
        /// <summary>进入空行为编辑。</summary>
        internal static readonly Str Blank = new("behaviors.blank", "从空白开始", "Start from scratch");
        /// <summary>选择模板说明。</summary>
        internal static readonly Str CreateHint = new("behaviors.createHint", "选一个起点，之后可以调整每一步。", "Pick a starting point. You can edit every step afterward.");
        /// <summary>节点共用提示。</summary>
        internal static readonly Str SharedAction = new("behaviors.sharedAction", "这个动作也在其他位置使用。修改它的设置或后续动作会同时生效。", "This step is used in more than one place. Changes to its settings and follow-ups apply everywhere it appears.");
        /// <summary>覆盖行为默认值的说明。</summary>
        internal static readonly Str ModeOverride = new("behaviors.modeOverride", "各入口的单独设置优先。", "Trigger settings take priority.");
        /// <summary>添加截图复制动作。</summary>
        internal static readonly Str AddCopy = new("behaviors.addCopy", "添加复制", "Add copy");
        /// <summary>添加自动写入文件动作。</summary>
        internal static readonly Str AddSave = new("behaviors.addSave", "添加保存", "Add save");
        /// <summary>添加后续编辑动作。</summary>
        internal static readonly Str AddEdit = new("behaviors.addEdit", "添加编辑", "Add editor");
        /// <summary>添加后续贴图动作。</summary>
        internal static readonly Str AddPin = new("behaviors.addPin", "添加贴图", "Add pin");
        /// <summary>选区动作中初始模式和触发参数的折叠入口。</summary>
        internal static readonly Str SelectionOptions = new("behaviors.selectionOptions", "选区设置", "Selection settings");
        /// <summary>添加常用动作的行名。</summary>
        internal static readonly Str Suggestions = new("behaviors.suggestions", "快捷添加", "Quick add");
        /// <summary>选区确认后紧接截图的执行摘要。</summary>
        internal static readonly Str ShotRegion = new("behaviors.shotRegion", "选区截图", "Capture a region");
        /// <summary>选区确认后紧接录制的执行摘要。</summary>
        internal static readonly Str RecordRegion = new("behaviors.recordRegion", "选区录制", "Record a region");
        /// <summary>行为使用者中未绑定按键的触发。</summary>
        internal static readonly Str UnnamedKey = new("behaviors.unnamedKey", "{0} · 待录入按键", "{0} · No shortcut yet");
        /// <summary>多入口行为的使用范围。</summary>
        internal static readonly Str SharedUses = new("behaviors.sharedUses", "共用 · {0}", "Shared by {0}");
        /// <summary>未关联行为的下一步。</summary>
        internal static readonly Str UnlinkedHint = new("behaviors.unlinkedHint", "下一步可以关联快捷键，或在托盘页选择这个行为。", "Link a shortcut or select this behavior on the Tray page.");
        /// <summary>尚未录入按键时的操作引导。</summary>
        internal static readonly Str AddKeyTip = new("behaviors.addKeyTip", "点击上方的组合键框，再按下想用的快捷键。", "Select the shortcut field above and press the keys you want to use.");
        /// <summary>已有快捷键时继续添加触发。</summary>
        internal static readonly Str AddKeyAgain = new("behaviors.addKeyAgain", "再关联快捷键", "Link another shortcut");
        /// <summary>已有未录入按键的触发时继续编辑。</summary>
        internal static readonly Str WaitingKey = new("behaviors.waitingKey", "继续设置快捷键", "Finish linking shortcut");
        /// <summary>强调所选模式没有执行结果。</summary>
        internal static readonly Str UnusedMode = new("behaviors.unusedMode", "“{0}”下还没有动作。", "No actions in {0} mode yet.");
        /// <summary>空行为的主要操作。</summary>
        internal static readonly Str AddFirst = new("behaviors.addFirst", "添加第一步", "Add first step");
        /// <summary>新建空白行为时选择起点。</summary>
        internal static readonly Str FirstHint = new("behaviors.firstHint", "先选择一个动作。需要框选范围时选「选区」，想直接截取整个屏幕时选「全屏即时截图」。", "Choose Selection to draw a region or Instant Full-screen Capture to skip selection.");
        /// <summary>同时具有两种模式时说明主步骤作用。</summary>
        internal static readonly Str PickOrder = new("behaviors.pickOrder", "在下方分别设置截图和录制。追加的主步骤会在任一模式的后续动作完成后运行。", "Set up Capture and Recording below. An additional main step runs after either mode’s follow-up actions.");
        /// <summary>空白入口展开模板。</summary>
        internal static readonly Str UseStarter = new("behaviors.useStarter", "改用模板", "Use a template");
        /// <summary>没有启用且配置完整的按键。</summary>
        internal static readonly Str NoRunnable = new("behaviors.noRunnable", "尚未设置可用的快捷键", "No active shortcuts configured");
        /// <summary>托盘冲突时的具体处理建议。</summary>
        internal static readonly Str TrayConflict = new("behaviors.trayConflict", "“{0}”已经使用此托盘操作，将优先执行。可以停用该项或更换来源。", "“{0}” takes precedence for this tray action. Disable that entry or choose another source.");
        /// <summary>自动保存与手动保存可能重复。</summary>
        internal static readonly Str AutoCopyWarning = new("behaviors.autoCopyWarning", "已开启自动保存副本。对同一张截图再执行保存动作，可能会生成两份文件。", "Auto-save is on. Saving the same screenshot here may create a second file.");
        /// <summary>搜索截图复制模板。</summary>
        internal static readonly Str FindCopy = new("behaviors.findCopy", "自动复制 截图后复制 截图复制 截图后自动复制 截图自动复制 截图并复制到剪贴板", "auto copy screenshot clipboard");
        /// <summary>搜索截图保存模板。</summary>
        internal static readonly Str FindSave = new("behaviors.findSave", "自动保存截图 截图保存 截图后保存 截图自动保存 截图后自动保存 存成文件", "automatic save screenshot file");
        /// <summary>搜索截图标注模板。</summary>
        internal static readonly Str FindEdit = new("behaviors.findEdit", "截图编辑 截图后编辑 截图标注 截图后打开编辑器", "edit mark annotate screenshot");
        /// <summary>搜索录制后编辑模板。</summary>
        internal static readonly Str FindRecording = new("behaviors.findRecording", "录屏后编辑 录完编辑 录制结束后编辑 录制后打开编辑器", "record video edit");
        /// <summary>仅当前入口使用的行为编辑操作。</summary>
        internal static readonly Str EditOwn = new("behaviors.editOwn", "编辑行为", "Edit behavior");
        /// <summary>切换目标前已设置单独参数时的恢复提示。</summary>
        internal static readonly Str SwapHint = new("behaviors.swapHint", "在本页切回原行为可恢复它的单独设置。", "Switch back before leaving this page to restore the trigger’s custom options.");
        /// <summary>从搜索直达现有快捷键的截图分支。</summary>
        internal static readonly Str EditAfterShot = new("behaviors.editAfterShot", "修改截图后的动作", "Edit actions after capture");
        /// <summary>直达录制完成时的后续动作。</summary>
        internal static readonly Str EditAfterStop = new("behaviors.editAfterStop", "修改录制停止后的动作", "Edit actions after recording");
        /// <summary>直达编辑器交付结果时的后续动作。</summary>
        internal static readonly Str EditAfterOutput = new("behaviors.editAfterOutput", "修改编辑器输出后的动作", "Edit actions after using edits");
        /// <summary>搜索录制结束后的复制或保存。</summary>
        internal static readonly Str FindAfterStop = new("behaviors.findAfterStop", "录制后复制 录屏后复制 录制后自动复制 录屏后自动复制 录完复制 录制后保存 录制后自动保存 录屏后自动保存 录制自动保存 录像结束 保存录像 停止录制后", "after recording save video auto copy clip");
        /// <summary>搜索截图后执行的操作。</summary>
        internal static readonly Str FindAfterShot = new("behaviors.findAfterShot", "截图后贴图 截图后提示 截图后不显示提示 关闭截图提示 截图后做什么", "after screenshot pin preview notification");
    }
}
