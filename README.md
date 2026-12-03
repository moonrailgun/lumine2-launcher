# Lumine 2 Launcher

English · [简体中文](README.zh-CN.md)

Run Lumine 2 locally on Windows to control a game with the keyboard and mouse. An in-game overlay shows what the model is doing and lets you change its goal. The overlay stays out of the frames sent to the model.

![Launcher console with game, window and goal selection](docs/launcher.png)

## Requirements

- Windows 10 version 2004 or later (x64), with .NET Framework 4.8.
- An NVIDIA GPU with compute capability 8.9 or higher and a CUDA 13-compatible driver.
- About 18 GiB for model weights, plus space for the runtime.

## Quick start

1. Open `Lumine2Launcher.exe` in a writable folder. You can get the executable from a published release or build it with the command below. [GitHub Releases](https://github.com/moonrailgun/lumine2-launcher/releases)
2. Open **模型与环境** (Model & runtime). Expand **环境自检** to see GPU compatibility, disk space and how much remains to download. Select **安装环境** to install the runtime and **下载或校验** to download or verify the weights. If you already have both, select their folders.
3. Open your game. In **控制台** (Console), select **加载模型** to load the model. Once it is ready, choose the preset and game window, enter a goal, and select **开始运行** to start.

Presets cover Genshin Impact, Cyberpunk 2077 and Marvel’s Spider-Man 2. For another game, choose its window and supply a UTF-8 prompt file.

Press **Ctrl+Alt+Space** to edit the goal while the game continues. Press **Enter** to send it or **Ctrl+F12** to stop the session.

Under **模型与环境 → 游戏覆层**, choose game FPS, average frame time and the latest model inference time independently. The editor opens near the bottom of the game window, above the hotbar. FPS and frame time use local PresentMon samples from the selected game process. If Windows denies trace access, the overlay marks these metrics unavailable.

During a session, the console shows available GPU memory and the average and 95th-percentile inference time over the last 20 steps. Compatible engines also report weight offloading or a risk of GPU memory paging.

## Build from source

Run these commands from the repository root in Windows PowerShell.

```powershell
.\build.ps1 -UpdateRepository moonrailgun/lumine2-launcher
.\dist\Lumine2Launcher.exe
```

[Lumine 2 project](https://github.com/LumineResearch/Lumine2) · [Model weights](https://huggingface.co/LumineResearch/Lumine2) · [Credits and licenses](assets/credits.txt)
