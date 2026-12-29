# NekoCapture 开发入门

NekoCapture 是 Windows x64 截图与录制工具。理解一个功能时，沿着「触发来源 → 共享行为入口 → 有序动作及事件出口 → 本次产物」读代码。按键和托盘可以调用同一行为，单个触发的参数覆盖只应用于本次运行副本。

## 首次接手

1. 在仓库根目录运行 `git status --short`，确认正在使用的工作区和已有改动。
2. 使用 Windows x64、.NET 8 与 .NET 10 SDK、PowerShell 7。生成 NativeAOT 发行组件还需要 MSVC x64 工具链和 Windows SDK。
3. 在 PowerShell 7 运行后台验证。第一行构建并运行全部用例，后两行复用该构建。

```powershell
./scripts/test-background.ps1
./scripts/test-background.ps1 -NoBuild -List
./scripts/test-background.ps1 -NoBuild editor-ocr ocr-selection capture-feedback
```

脚本将 Debug 构建与临时文件放在 `test-out/background/`，可保留正在使用的产品实例。测试程序在当前会话创建本次专用的 Win32 桌面，不切换输入桌面、不启动虚拟机。子进程先校验桌面身份，隔离失败立即终止。直接运行测试程序也执行此校验。

默认用例使用合成帧、控件事件和离屏 WPF 渲染，不显示产品窗口、不操作系统键鼠、不写系统剪贴板。每项用例结束后检查可见窗口、键盘焦点与鼠标捕获。设置页的短暂过渡按动画时钟采样，最终状态由实际播放验证。每次运行的设置、临时文件、日志和 PNG 快照位于 `test-out/headless/<运行标识>/`。退出码 `0` 表示通过，`1` 表示用例失败，`2` 表示名称无效，`3` 表示隔离失败或运行超时。

另有两项需单独指定的实测，均使用本轮的合成素材和隔离配置。先用上面的脚本构建，再按需要单独运行。

```powershell
$runner = "./test-out/background/bin/NekoCapture.HeadlessTests/debug/NekoCapture.HeadlessTests.exe"
& $runner --video-export
& $runner --clipboard-station
```

- `--video-export` 需要 MP4 和 WebM 组件或可用的系统 FFmpeg。它从编辑器导出按钮写出 GIF、MP4、WebM，检查容器、失败反馈与重试。需要检查解码帧数和透明度时，对输出文件另运行 ffprobe。
- `--clipboard-station` 需要管理员权限创建单独的命名窗口站。普通的独立桌面仍共享同一窗口站的剪贴板。测试进程和实际工作进程先核对本次随机窗口站与桌面，隔离失败即退出，不回退到交互剪贴板。只在专用窗口站内验证中日韩文字、透明 PNG、4K 位图、录制文件、工作进程退出、竞争读取、取消与队列恢复。预期超时会在本次输出的 `profile/clipboard.log` 留下记录。

需要人工操作界面时，使用 `test-out/background/bin/NekoCapture/debug/NekoCapture.exe`。启动时传入 `--settings --page selection` 可打开「选区与吸附」。独立运行的试用版同时指定隔离目录 `NC_SETTINGS_DIR` 和专用实例名 `NC_RESIDENT_INSTANCE` 时，只向该实例转发二次启动命令。加上 `--pause-toggle` 可在首次启动时暂停全局快捷键。

如果已安装实例占用仓库中的构建目录，构建时添加 `--artifacts-path test-out/dev-artifacts`，并从 `test-out/dev-artifacts/bin` 启动程序或无窗口测试。共用输出目录时，开发构建可能覆盖增量更新所需的发行基线。

## 代码入口

| 任务 | 从这里读 |
| --- | --- |
| 进程启动、原生常驻和命令转发 | [App.xaml.cs](src/NekoCapture/App.xaml.cs)、[ResidentBridge.cs](src/NekoCapture/Services/ResidentBridge.cs)、[ResidentHost.cs](src/Resident/ResidentHost.cs) |
| 组合键与触发时序 | [GestureEngine.cs](src/GestureCore/GestureEngine.cs)、[GestureService.cs](src/NekoCapture/Services/GestureService.cs)、[TriggerExecution.cs](src/NekoCapture/Services/TriggerExecution.cs) |
| 动作目录、事件、预设与参数覆盖 | [GestureActions.cs](src/NekoCapture/Core/GestureActions.cs)、[BehaviorRunner.cs](src/NekoCapture/Core/BehaviorRunner.cs)、[BehaviorPresets.cs](src/NekoCapture/Core/BehaviorPresets.cs)、[BehaviorParameters.cs](src/NekoCapture/Core/BehaviorParameters.cs) |
| 会话选择、选区预热和录制 | [CaptureController.Sessions.cs](src/NekoCapture/Capture/CaptureController.Sessions.cs)、[CaptureController.Warmup.cs](src/NekoCapture/Capture/CaptureController.Warmup.cs)、[PickerWarmth.cs](src/NekoCapture/Capture/PickerWarmth.cs)、[CaptureController.Recording.cs](src/NekoCapture/Capture/CaptureController.Recording.cs) |
| 控件吸附和边框裁切 | [RegionPickerWindow.Input.cs](src/NekoCapture/Overlays/RegionPickerWindow.Input.cs)、[CaptureController.Chain.cs](src/NekoCapture/Capture/CaptureController.Chain.cs)、[ControlBorderCrop.cs](src/NekoCapture/Capture/ControlBorderCrop.cs) |
| 帧仓、合成和导出 | [FrameSpool.cs](src/NekoCapture/Capture/FrameSpool.cs)、[BakedFrameList.cs](src/NekoCapture/Capture/BakedFrameList.cs)、[EditorWindow.Encode.cs](src/NekoCapture/Overlays/EditorWindow.Encode.cs)、[编码模块](src/NekoCapture/Encoding) |
| 设置页、文案、主题与控件 | [设置目录](src/NekoCapture/Overlays/SettingsWindow.Navigation.Catalog.cs)、[双语文案](src/NekoCapture/Core/Strings)、[Theme.cs](src/NekoCapture/Core/Theme.cs)、[Fluent.Ui.cs](src/NekoCapture/Core/Fluent.Ui.cs) |
| OCR、剪贴板和保存 | [OcrService.cs](src/NekoCapture/Core/OcrService.cs)、[选字工具栏](src/NekoCapture/Overlays/OcrSelection.cs)、[编辑器叠加层](src/NekoCapture/Overlays/EditorWindow.Ocr.cs)、[屏幕叠加层](src/NekoCapture/Overlays/OcrResultWindow.cs)、[OCR 工作进程](src/OcrWorker)、[剪贴板队列](src/NekoCapture/Encoding/ClipboardBroker.cs)、[格式准备](src/NekoCapture/Encoding/ClipboardPayload.cs)、[系统提交](src/NekoCapture/Encoding/ClipboardNative.cs)、[保存路径](src/NekoCapture/Services/SaveService.Dialog.cs)、[提交保护](src/NekoCapture/Services/SaveService.Target.cs) |
| 配置、升级和安装 | [AppSettings.cs](src/NekoCapture/Core/AppSettings.cs)、[更新模块](src/NekoCapture/Updates)、[安装器](src/Setup)、[配置迁移](src/ConfigUpgrade) |
| 验证与交付 | [无窗口用例入口](tests/NekoCapture.HeadlessTests/Program.cs)、[官网检查](scripts/check-site.py)、[打包脚本](scripts/publish-release.ps1)、[发行工作流](.github/workflows/release.yml) |

## 改动时保留的行为

- `BehaviorRunner` 等待动作和事件子列表完成后继续同级列表。只选区会保存范围，选区模式决定整条截图或录制分支。停止、保存、复制等动作按实际结果选择出口。
- 并行录制各自拥有后端与面板。再次触发同一入口或松开配对的长按组合键时，定位所属会话。通用停止入口选择最近启动的活动会话。编辑器与导出各自持有帧租约。
- 启动时准备隐藏选区窗和布局。开启快捷键加速后，后台准备一份空白定格缓冲和可复用的 HDR 设备。空闲且内存充足时检查缓冲和程序映像的驻留情况，工作集由系统调度。只有真实选区请求才创建捕获会话、取帧和显示窗口。输入钩子只匹配和投递，常驻配置读取与快捷键转发分别执行。
- 选区窗可在取帧时重置隐藏布局，取得本次画面后再开始交互。仅当下一步从本次定格帧直接裁切完整选区时，跳过遮罩退出等待。
- 剪贴板读写串行复用独立进程。预热只用合成像素。管道等待和退避不占用 STA，WPF 编解码只在有消息循环的线程上运行。仅无界面的剪贴板进程请求禁用输入法关联。设置和标注输入框保留组合输入，在确认候选期间不接管输入法按键。
- 文字、文件和图像在主体授权前准备完整。普通截图分块写入 CF_DIB，窗口截图同时提供透明 PNG 和白底位图。GIF 发布 CF_HDROP、预览位图和 `NekoCapture.Gif` 原始字节。读写都以独立的消息窗口打开剪贴板。一次打开后提交全部格式，只有打开时的竞争会退避，最多约三秒。失败后丢弃工作进程，禁止自动重放写入。录制文件交接结果不确定时由正常过期清理回收。
- 配置目录的 `clipboard.log` 记录操作编号、失败阶段和可用的 HRESULT。持续占用会附带重试次数、等待毫秒数和结束时的占用进程标识。窗口未知时 `holderPid=0`，不能据此确定占用来源。日志不含剪贴板内容、文件名或窗口标题。
- 手动保存使用最终扩展名选择格式，在目标目录准备临时文件。已有文件须确认覆盖，提交前再核对文件版本。目标被其他窗口更改时停止提交，最初不存在的目标只允许新建。
- 空闲时仅保存有变化的最近产物。写入使用独立录制租约，成功后按保存时的代次登记。加速开启时保留最近截图，关闭后按已保存的路径惰性加载。诊断日志由有界队列后台写入。
- 配置结构、行为图和帧仓各自有版本。改结构时沿 `AppSettings`、`ConfigUpgrade` 或对应的读写端核对兼容性。设置默认位于 `%APPDATA%\NekoCapture\settings.json`，测试使用 `NC_SETTINGS_DIR` 指向隔离目录。
- 业务控件使用 `Fluent.Ui` 或现有公共工厂。键位录入集中在「触发」，文案集中在 `Core/Strings`，调用方通过 `K.<界面>.<名字>` 取词。设置与编辑器的 SVG 图标集中在 [图标源](assets/interface-icons.svg)，用 `Fluent.Vector` 接入主题。其他界面的 Segoe Fluent Icons PUA 字形用 GlyphProbe 核对。动效由 `Fluent.Motion` 定义。
- 注释只写当前契约。新增或修改的 `public`、`internal` 成员补齐中文 XML 文档、参数和返回值。单个产品源文件最多 700 行，按职责拆分。

## 选区唤醒计时

在可写的试用目录中，给同目录的主程序和常驻程序放一个空文件 `wake-trace.enabled`，重新启动两者。计时单独写入同目录的 `wake-timing.log`，约 2 MiB 时轮转为 `wake-timing.log.1`，只保留一份轮转文件。移走标记并重启即可关闭。无需设置 `NC_TRACE_FILE` 或开启逐键跟踪。计时日志不含按键、绑定名、窗口标题或画面。

- 按日期和 `id` 归并一次选区。进入选区准备一秒后尚未结束时可先写出 `waiting`。终态为 `render`、`hidden`、`cancelled` 或 `failed`。`render` 指窗口可见后的首次 WPF Rendering 回调，不能测量显示器实际出光。
- `totalMs` 从来源起点计时。真实手势 `hook` 从钩子入口算，`binding` 与 `tray` 从常驻投递算，`ui` 与 `local` 从界面收到请求或本地入口算。`inputAgeMs` 是系统输入时间到钩子入口的粗略毫秒数，单独列出。负值表示没有样本。
- `stagesMs` 下各字段是距上一阶段的毫秒数。`match`、`queue`、`workerReady`、`ipc`、`dispatch` 涵盖手势匹配、常驻排队、等待转发、进程通信和界面调度。重试次数可由发送次数 `attempt` 判断，重试等待计入 `workerReady`。`hdrStartCaptureEnd`、`hdrFirstFrame`、`hdrMapped`、`hdrConverted` 分别对应启动会话、等帧、回读和转换。随后观察 `bitmap`、`uiResume`、`inputHook`、`showBegin` 和 `render`。
- `showMs` 是 Show 完整调用时长。`renderInShow=True` 表示首帧回调早于 Show 返回，此时按首帧时间结算。若较晚，阶段表中还会列出 `showReturn`。隐藏布局 `parallelLayoutMs` 与取帧重叠，它和 `showMs` 都不重复计入总时长。
- `intervalMs` 是同一界面进程两次开框的间隔。`idleSampleAgeMs`、`idleWsMiB`、`paused` 和 `prefetchAgeMs` 表示最近空闲检查距今多久、检查前后的工作集、预热是否暂停及最近预取请求距今多久。`wsMiB`、`availMiB` 是选区准备开始和记录时的进程工作集与系统可用内存。`faults` 含软硬缺页，不能据此推算磁盘读取次数。`gen2` 是同期二代垃圾回收次数。

## 验证与提交

| 改动范围 | 验证方式 |
| --- | --- |
| 触发、录制路由、行为事件 | `trigger-hold`、`hotkey-boost`、`recording-route`、`behavior-presets`、`behavior-events` |
| 空闲保存、慢盘与选区预热 | `resident-idle`、`trace-writes`、`picker-timing`、`picker-startup`、`picker-hdr-snapshot` |
| 配置、帧仓、编码、拼接 | `settings-storage`、`frame-store`、`recording-fps`、`image-output`、`scroll-stitch` |
| 控件吸附、裁切与透明 PNG | `control-border-crop`、`control-matte`、`control-contours`、`pin-interactions` |
| 原图选字、贴图、截图提示与录制面板 | `ocr-result`、`ocr-selection`、`ocr-overlay-layout`、`editor-ocr`、`pin-interactions`、`capture-feedback` |
| 选区、标注、裁剪与时间轴 | `picker-border-drag`、`picker-drag-release`、`editor-gestures`、`editor-crop`、`editor-timeline` |
| 剪贴板协议、格式、进程复用与故障恢复 | `clipboard-wire`、`clipboard-formats` |
| 输入法组合、候选按键和文本标注定位 | `settings-input`、`editor-input`、`ocr-selection` |
| 另存为、文件冲突、取消与历史导出 | `safe-save`、`image-output`、`capture-history`、`hdr-history`、`editor-output-feedback` |
| 马赛克覆盖范围、显示与导出 | `mosaic-privacy`、`editor-gestures`、`editor-crop`、`image-output` |
| 离屏排版 | `settings-search`、`settings-page-motion`、`update-card-layout`、`guide-layout` |
| 宣传页 | `python scripts/check-site.py` |
| 真实屏幕采集、剪贴板、焦点、混合 DPI、安装和 UAC | 实机验收，记录实际覆盖的范围；离屏结果只证明相应的布局或逻辑 |

代理验证禁用 OS 级鼠标自动化。优先向应用自己的消息入口投递测试键，桌面截图和日志只写入仓库的 `test-out/`。检查工作区差异和对应验证后提交。只有明确要求版本或发行操作时才递增版本、创建标签或发布。产品版本以 [主项目](src/NekoCapture/NekoCapture.csproj) 为准。

本地工作区有 `AGENTS.md` 时先按其中的仓库约束执行。详细技术契约在 `DECISIONS.md`，构建与交付约束在 `GOAL.md`，实机步骤在 `UIAUDIT.md`。这些详细文件按仓库约定保存在本地，克隆仓库后可直接使用本页完成入门。
