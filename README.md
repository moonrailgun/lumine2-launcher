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

With the game in focus, press **F8** or **Ctrl+Alt+Space** to open the goal editor with your Windows input method. Game controls pause while you edit. Confirm any IME candidate first, then press **Enter** to send or **Shift+Enter** for a new line. Press **F8** again to cancel the edit, or **Ctrl+F12** to stop the session.

The top-right HUD has a 65% transparent background and solid text. The goal editor opens above the hotbar with a darker translucent background. Under **模型与环境 → 游戏覆层**, choose game FPS, average frame time and the latest model inference time independently. FPS and frame time use local PresentMon samples from the selected game process. If Windows denies trace access, the overlay marks these metrics unavailable.

Select the game window and click **开始录制** to record an MP4, even before loading a model. Under **设置**, enable automatic recording to start and save a video with each game session. The default is up to 1080p at 60 fps with a 16 Mbps video target. Choose 30 or 60 fps and 8, 16, 24 or 40 Mbps. Videos include the visible Launcher HUD and the game process tree's audio (stereo AAC at 192 kbps). Model frames contain only the game window.

**设置 → 打开录像目录** opens `LumineData/recordings` in the portable folder. Process audio capture requires Windows 11 or Windows build 20348 or newer. Recording uses Windows media codecs and the x64 Visual C++ runtime.

During a session, the console shows available GPU memory and the average and 95th-percentile inference time over the last 20 steps. Compatible engines also report weight offloading or a risk of GPU memory paging.

## Build from source

Run these commands from the repository root in Windows PowerShell.

```powershell
.\build.ps1 -UpdateRepository moonrailgun/lumine2-launcher
.\dist\Lumine2Launcher.exe
```

[Lumine 2 project](https://github.com/LumineResearch/Lumine2) · [Model weights](https://huggingface.co/LumineResearch/Lumine2) · [Credits and licenses](assets/credits.txt)
