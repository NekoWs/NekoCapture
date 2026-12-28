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

<img src="site/assets/shots/settings.png" width="780" alt="NekoCapture 快捷键配置：三种预设、自定义方案和按键设置">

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

1. 打开「设置 → 触发 → 预设方案」，选择一个预设。
2. 按快捷键进入选区，拖动选框或吸附窗口。
3. 双快捷键和单快捷键预设可通过选区上方的按钮切换截图或录制。「选区与捕获」预设先保存范围，再用另一键截图或录制。
4. 默认截图完成后会显示预览，点击预览打开编辑器。打开「设置 → 触发 → 行为」可配置复制、编辑或保存，用 `Ctrl+F` 可在设置内搜索。

### 三种预设

| 预设 | 使用方式 |
| --- | --- |
| 双快捷键 | 默认 `Ctrl+Alt+A` 进入截图，`Ctrl+Alt+R` 进入录制 |
| 选区与捕获 | 一个快捷键仅保存选区；另一按键轻点截图、按住录制、放开停止 |
| 单快捷键 | 一个入口打开选区，使用上方按钮选择截图或录制分支 |

修改预设后会自动保存到「自定义」方案。仅选区得到的范围会持续复用，直到重新选择或主动清除。

### 框选后直接复制文字

在「设置 → 触发」点击「选区识别并复制」，录入组合键。按下快捷键并框选文字，识别成功后会直接复制全文，保留换行。取消选区、未识别到文字或识别失败时，剪贴板内容保持不变。

这个快捷键独立于「OCR 选字预览」。开启预览时，从截图卡片、编辑器或贴图识别，仍可在原图上选字。识别期间可按 `Esc` 退出。

### 行为配置

快捷键负责决定从哪里开始，行为负责决定接下来做什么。

- 拖动动作卡片调整顺序，添加或删除动作。
- 分别配置截图、录制、取消和失败等事件的后续处理。
- 为录制准备、开始、停止，以及编辑器保存、关闭等事件配置动作。
- 在一个流程中组合多个捕获与处理步骤，共享行为可以被多个入口复用。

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
