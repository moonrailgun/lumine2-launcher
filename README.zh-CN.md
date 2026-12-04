# Lumine 2 Launcher

[English](README.md) · 简体中文

在 Windows 本地运行 Lumine 2，让模型通过键盘和鼠标操作游戏。游戏内悬浮层会显示模型正在做什么，也可以随时修改目标。发给模型的画面会排除悬浮层。

![启动器控制台，可选择游戏预设、窗口和目标](docs/launcher.png)

## 系统要求

- Windows 10 2004 或更新版本（x64），已安装 .NET Framework 4.8。
- NVIDIA GPU，计算能力 8.9 或更高，驱动兼容 CUDA 13。
- 模型权重约占 18 GiB，运行环境需要额外空间。

## 快速开始

1. 将 `Lumine2Launcher-Windows-x64.zip` 解压到可写目录，打开文件夹中的 `Lumine2Launcher.exe`。[GitHub Releases](https://github.com/moonrailgun/lumine2-launcher/releases)
2. 打开**模型与环境**，展开**环境自检**查看显卡兼容性、磁盘空间和剩余下载量。点击**安装环境**和**下载或校验**。已有运行环境和模型权重时，直接选择对应目录。
3. 打开游戏，在**控制台**点击**加载模型**。模型就绪后，选择游戏预设和目标窗口，填写目标，点击**开始运行**。

内置《原神》《赛博朋克 2077》和《漫威蜘蛛侠 2》预设。其他游戏可以选择对应窗口并指定 UTF-8 提示词文件。

从 v1.0.1 或更早的发布版升级时，请关闭启动器，将新版 ZIP 内的 `Lumine2Launcher.exe` 复制到原启动器目录。这样会沿用已有的 `LumineData`。之后可通过「检查更新」直接从便携 ZIP 升级。

按 **Ctrl+F11** 暂停。覆层显示「已暂停 · 手动接管」后即可接手键鼠，再按一次，模型会根据当前画面继续目标。接管期间录像继续。

游戏位于前台时，按 **F8** 或 **Ctrl+Alt+Space** 打开目标编辑框，使用 Windows 输入法。编辑期间暂停游戏操作。选字上屏后按 **Enter** 发送，**Shift+Enter** 换行，再按 **F8** 取消并继续原目标，按 **Ctrl+F12** 停止会话。

右上角的状态层使用约 65% 透明的背景，文字保持实色。目标编辑框在游戏画面下方打开，背景较深，底部为快捷栏留出空间。在「模型与环境 → 游戏覆层」中可分别开关游戏 FPS、平均帧耗时和最近一次模型推理耗时。游戏帧率和帧耗时由 PresentMon 在本机采集所选进程的呈现事件；系统拒绝采集权限时，对应指标显示「不可用」。

在控制台选择游戏窗口，点击「开始录制」即可录制 MP4，模型加载前也可手动录制。默认使用 H.264 CQP 23，最高 1080p、30 fps，文件大小随画面复杂度变化。「设置」里也可选 60 fps 或固定 8、16、24、40 Mbps。随会话自动录制默认关闭。手动录制和会话录像都会写入覆层，游戏退到后台也保留录制标记和游戏声音，音轨为 AAC 立体声 192 kbps。模型截图保持为游戏原画面。

「设置 → 打开录像目录」会打开便携目录下的 `LumineData/recordings`。游戏进程录音需要 Windows 11 或 Windows 内部版本 20348 及以上。录像使用系统媒体编码器和 x64 Visual C++ 运行库。

会话期间，控制台显示可用显存，以及最近 20 步推理耗时的平均值和第 95 百分位数。引擎支持时，还会提示权重卸载或显存换页风险。

## 便携目录

从「会话记录 → 最近模型输入输出」可定位 `LumineData/logs/sessions/<会话>/model-io.jsonl`。每行对应一次推理，`input.messages` 包含实际发送的系统提示词和截图引用，`output` 保存完整接口回复，模型原文在 `output.choices[0].message.content`。截图引用指向同目录 `frames/` 下实际发送的 JPEG。请求失败或中断时可查看 `outcome`。同目录的 `session.jsonl` 还记录目标变更、键鼠动作和诊断日志路径。

下载的权重保存在 `LumineData/models/Lumine2/`，录像保存在 `LumineData/recordings/`。

## 从源码构建

在项目根目录打开 Windows PowerShell，运行以下命令。

```powershell
.\package.ps1
```

发布包位于 `dist/Lumine2Launcher-Windows-x64.zip`。

[Lumine 2 项目](https://github.com/LumineResearch/Lumine2) · [模型权重](https://huggingface.co/LumineResearch/Lumine2) · [素材来源与许可](assets/credits.txt)
