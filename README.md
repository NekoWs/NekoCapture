<div align="center">

<img src="assets/NekoCapture-256.png" width="88" height="88" alt="NekoCapture">

# NekoCapture

**截得干净，用得顺手。**

为 Windows 准备的截图、录制、OCR、标注与贴图工具。

[![最新版本](https://img.shields.io/github/v/release/NekoWs/NekoCapture?label=Release&color=0079bd)](https://github.com/NekoWs/NekoCapture/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0079bd)](https://github.com/NekoWs/NekoCapture/releases/latest)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

[**下载**](https://github.com/NekoWs/NekoCapture/releases/latest) ·
[官网](https://nekows.github.io/NekoCapture/) ·
[English website](https://nekows.github.io/NekoCapture/en/) ·
[反馈问题](https://github.com/NekoWs/NekoCapture/issues)

</div>

---

NekoCapture 将截图、录制和后续处理放在同一套工作流程里。按键与托盘触发连接行为入口，选区上方的按钮决定进入截图还是录制分支，复制、保存、编辑等后续动作都可以自行配置。

[开发入门与代码导航](CONTRIBUTING.md)

## 功能

- **截图与录制**：选择区域或窗口，支持控件吸附、定格选区和可配置帧率。
- **滚动截图**：手动或自动滚动，将长内容拼接成一张图片。
- **标注编辑**：箭头、文字、荧光笔、马赛克、裁剪与撤销重做。
  马赛克默认保留局部色调，每笔随机微调颜色并交换部分相邻色块。遮挡敏感信息时请勾选「完全遮挡」，并检查录制中移动的内容是否始终在框内。原图和历史记录保持不变。
- **录制剪辑**：逐帧查看、设置起止点，导出 GIF、MP4 或 WebM。录制仅包含画面。
- **离线 OCR**：默认使用 Windows 内置引擎，可选下载 PaddleOCR small 或 medium；支持在原图上选字复制。
- **桌面贴图**：将参考图固定在屏幕上，支持拖动、缩放、旋转和透明度调整。
- **可配置触发**：组合键、托盘单击与双击、自定义托盘菜单，连接动作链与事件分支；可按动作覆盖调用参数。
- **桌面集成**：中英文、明暗主题、自启动、可选管理员运行和应用内更新。

## 界面预览

<div align="center">
<img src="site/assets/shots/gesture.png" width="780" alt="NekoCapture 行为配置：选区动作及截图、录制、取消和失败分支">
</div>

<details>
<summary>查看快捷键与预设配置</summary>

<img src="site/assets/shots/settings.png" width="780" alt="NekoCapture 触发设置，显示截图、录制和捕获历史的快捷键">

</details>

更多界面和交互演示见 [官网](https://nekows.github.io/NekoCapture/)。

## 下载与安装

前往 [最新 Release](https://github.com/NekoWs/NekoCapture/releases/latest)，下载 **NekoCapture-Setup-版本号-x64.exe**。

| 项目 | 要求 |
| --- | --- |
| 系统 | Windows 10 2004 及以上，或 Windows 11 |
| 架构 | x64 |
| 运行环境 | .NET 8 或更新的 x64 Desktop Runtime，由安装器检测并按需下载 |

安装器会识别已有安装并进行升级。启动后程序常驻托盘，可以从托盘菜单打开设置。

FrameCapture 客户端可通过原有更新入口升级到 NekoCapture，保留设置与已下载组件。[兼容更新仓库](https://github.com/NekoWs/FrameCapture) 仅用于服务这些客户端。

截图和 GIF 导出无需视频组件。在「设置 → 录制 → 格式与导出」可分别下载 MP4 和 WebM 的精简编码组件，也可直接使用已安装的完整 FFmpeg。视频码率默认为「自动」，按分辨率和帧率分配码率，静止画面通常占用更少空间。需要指定目标码率时，可在同页选择或输入 1–200 Mbps。

PaddleOCR 模型首次使用前需要下载，安装后在本机识别。

## 快速开始

1. 按 `Ctrl+Alt+A` 截图，按 `Ctrl+Alt+R` 录制。进入选区后可以拖框、吸附窗口或切换模式。
2. 默认截图会显示预览。点击预览打开编辑器，点击「复制」可直接粘贴到其他应用。
3. 单击托盘图标打开设置，双击开始捕获。设置概览会列出当前快捷键，点击即可修改。按 `Ctrl+F` 可以搜索组合键、行为名称或「截图后自动复制」等操作。
4. 需要不同的按键组合时，在「设置 → 触发与行为 → 预设方案」选择起点。录入按键时按 `Esc` 会保留原快捷键，点击「清除」可解除绑定。

临时让出按键时，右键点击托盘图标，选择「暂停全局快捷键」。可以在设置窗口顶部点「立即恢复」，也可以回到托盘菜单恢复。

### 三种预设

| 预设 | 使用方式 |
| --- | --- |
| 双键捕获 | 默认 `Ctrl+Alt+A` 进入截图，`Ctrl+Alt+R` 进入录制 |
| 选区与捕获 | 一个快捷键仅保存选区；另一按键轻点截图、按住录制、放开停止 |
| 单键捕获 | 一个入口打开选区，使用上方按钮选择截图或录制分支 |

仅选区得到的范围会持续复用，直到重新选择或主动清除。切换到内置预设时会保留原来的「自定义」方案，编辑内置预设会覆盖这份自定义内容。

### 框选后直接复制文字

在「设置 → 触发与行为 → 触发」点击「选区识别并复制」，录入组合键。按下快捷键并框选文字，识别成功后会直接复制全文，保留换行。取消选区、未识别到文字或识别失败时，剪贴板内容保持不变。

这个快捷键独立于「OCR 选字预览」。开启预览时，从截图卡片、编辑器或贴图识别，仍可在原图上选字。识别期间可按 `Esc` 退出。

### 行为配置

**触发**决定什么时候开始，例如按下快捷键或双击托盘。**行为**决定接下来依次做什么。多个触发可以共用一个行为。把鼠标停在列表项上可预览步骤，点击进入编辑。

#### 让现有截图键自动复制

在设置中按 `Ctrl+F`，搜索「截图后自动复制」。选择带当前快捷键的「修改截图后的动作」，点「添加复制」。默认预览会保留，想去掉预览可以移除「显示提示」。修改自动保存。

也可以从「设置概览 → 行为 → 捕获」进入，在「选区 · 后续动作」中选择「截图」。展开「选区设置」可修改初始模式和模式按钮。

如果只想改某个快捷键，先从「设置概览」打开它，点「仅为此触发创建副本」。副本会保留这个快捷键的单独设置，其他快捷键继续使用原行为。

#### 给新流程分配按键

打开「设置 → 触发与行为 → 行为 → 新建行为」，选择「选区截图并保存」等模板。点「关联快捷键」后录入组合键。还可以从「托盘」页把同一个行为分配给单击、双击或右键菜单。

「截图 → 保存与文件」中的「自动保存副本」会单独保存原图。如果只想让一个快捷键写文件，可以只为它配置「保存捕获结果」。

#### 设置录制或编辑之后的动作

- 在「捕获」的「录制」里，点「修改录制停止后的动作」设置录完要做什么。想改编辑器交出结果之后的操作，可直接点「修改编辑器输出后的动作」。也可以在「查看完整流程」里点选步骤。
- 编辑器保存成功或点击「采用当前修改」后，关窗时会把最后一次交出的结果传给后续动作。录制复制为 GIF。没有保存也没有采用修改时，执行「直接关闭」下的动作。
- 同一层按顺序执行。每一步先处理对应的后续动作，再回到上一层。取消或失败默认停止，可以单独指定是否继续。
- 拖动步骤或聚焦后按 `Alt+←`、`Alt+→` 排序，`Enter` 展开，`Esc` 返回上层。在当前行为编辑页按 `Ctrl+Z` 撤销、`Ctrl+Y` 重做。

### 找回截图和录制

按 `Ctrl+Alt+Shift+H` 打开捕获历史。默认在本机保留最近 **20 张截图和 10 段录制**。可在「截图 → 截图历史」和「录制 → 录制历史」分别关闭或调整数量。关闭后停止添加，调低上限会移除最早的记录。

双击条目或选中后按 `Enter` 编辑，`Ctrl+C` 复制，`Ctrl+S` 另存为。历史保留编辑前的原件，打码不会改变原件。要单独移除一条记录，选中后点「从历史移除」并确认。另存的文件、最近捕获和剪贴板不受影响。

## 更新

打开「设置 → 关于 → 软件更新」可设置启动时自动检查，也可以手动检查。

发现新版后，可更新、取消或跳过该版本。下载显示进度，安装器完成升级后重新启动程序。

## 从源码构建

开发环境：

- Windows x64。
- .NET 8 SDK 和 .NET 10 SDK。
- PowerShell 7。
- 发布 NativeAOT 常驻组件时，需要 MSVC x64 工具链及 Windows SDK，可通过 Visual Studio 的「使用 C++ 的桌面开发」安装。

```powershell
git clone https://github.com/NekoWs/NekoCapture.git
cd NekoCapture
Get-Process NekoCapture -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build NekoCapture.slnx -c Debug -v q --nologo
```

构建主程序位于：

```text
src/NekoCapture/bin/x64/Debug/net8.0-windows10.0.19041.0/NekoCapture.exe
```

### 无窗口测试

构建后在仓库根目录运行。测试程序使用合成输入和像素，不启动 NekoCapture，不显示窗口，也不访问鼠标、系统剪贴板或日常配置。用例索引见 [开发入门](CONTRIBUTING.md#验证与提交)。

```powershell
dotnet run --project tests/NekoCapture.HeadlessTests --no-build
dotnet run --project tests/NekoCapture.HeadlessTests --no-build -- --list
dotnet run --project tests/NekoCapture.HeadlessTests --no-build -- recording-route frame-store
```

测试输出到 `test-out/headless/`。失败时进程返回非零退出码。测试覆盖触发、行为事件、录制路由、配置读写、帧仓、拼接、图像编码、剪贴板协议、OCR 结果、指南离屏排版和启动时选区窗口的隐藏预热。真实屏幕捕获、窗口吸附、焦点、权限和系统剪贴板仍需桌面验证。

### 生成本地安装包

```powershell
pwsh -NoProfile -File scripts/publish-release.ps1 -Flavor fd -NoRestart
```

安装包输出到 `release/`。软件发行与官网部署使用独立的 GitHub Actions 工作流。

## 反馈与贡献

欢迎通过 [Issues](https://github.com/NekoWs/NekoCapture/issues) 提交问题或建议，也欢迎 Pull Request。
报告问题时，请附上软件版本、Windows 版本、复现步骤，以及适用的截图或日志。

## 许可证

本项目采用 [GNU GPL v3.0](LICENSE)。

FFmpeg 为按格式下载的可选组件，精简构建采用 GPLv3，包含许可证和来源说明。对应源码下载地址由 [组件清单](src/NekoCapture/Encoding/FfmpegComponentInfo.cs) 定义，构建入口位于 [scripts/video-components](scripts/video-components)。
