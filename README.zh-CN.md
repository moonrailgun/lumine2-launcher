# Lumine 2 Launcher

[English](README.md) · 简体中文

在 Windows 本地运行 Lumine 2，让模型通过键盘和鼠标操作游戏。游戏内悬浮层会显示模型正在做什么，也可以随时修改目标。发给模型的画面会排除悬浮层。

![启动器控制台，可选择游戏预设、窗口和目标](docs/launcher.png)

## 系统要求

- Windows 10 2004 或更新版本（x64），已安装 .NET Framework 4.8。
- NVIDIA GPU，计算能力 8.9 或更高，驱动兼容 CUDA 13。
- 模型权重约占 18 GiB，运行环境需要额外空间。

## 快速开始

1. 将 `Lumine2Launcher.exe` 放在可写目录中并打开。可以从发布页获取已发布的 EXE，也可以按下方命令自行构建。[GitHub Releases](https://github.com/moonrailgun/lumine2-launcher/releases)
2. 打开**模型与环境**，展开**环境自检**查看显卡兼容性、磁盘空间和剩余下载量。点击**安装环境**和**下载或校验**。已有运行环境和模型权重时，直接选择对应目录。
3. 打开游戏，在**控制台**点击**加载模型**。模型就绪后，选择游戏预设和目标窗口，填写目标，点击**开始运行**。

内置《原神》《赛博朋克 2077》和《漫威蜘蛛侠 2》预设。其他游戏可以选择对应窗口并指定 UTF-8 提示词文件。

按 **Ctrl+Alt+Space** 修改目标，编辑期间游戏会继续执行原目标。按 **Enter** 发送，按 **Ctrl+F12** 停止会话。

在「模型与环境 → 游戏覆层」中可分别开关游戏 FPS、平均帧耗时和最近一次模型推理耗时。目标编辑框在游戏画面下方打开，底部为快捷栏留出空间。游戏帧率和帧耗时由 PresentMon 在本机采集所选进程的呈现事件；系统拒绝采集权限时，对应指标显示「不可用」。

会话期间，控制台显示可用显存，以及最近 20 步推理耗时的平均值和第 95 百分位数。引擎支持时，还会提示权重卸载或显存换页风险。

## 从源码构建

在项目根目录打开 Windows PowerShell，运行以下命令。

```powershell
.\build.ps1 -UpdateRepository moonrailgun/lumine2-launcher
.\dist\Lumine2Launcher.exe
```

[Lumine 2 项目](https://github.com/LumineResearch/Lumine2) · [模型权重](https://huggingface.co/LumineResearch/Lumine2) · [素材来源与许可](assets/credits.txt)
