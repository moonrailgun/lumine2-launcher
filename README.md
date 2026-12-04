# Lumine 2 Launcher

English · [简体中文](README.zh-CN.md)

Run Lumine 2 locally on Windows to control a game with the keyboard and mouse. An in-game overlay shows what the model is doing and lets you change its goal. The overlay stays out of the frames sent to the model.

![Launcher console with game, window and goal selection](docs/launcher.png)

## Requirements

- Windows 10 version 2004 or later (x64), with .NET Framework 4.8.
- An NVIDIA GPU with compute capability 8.9 or higher and a CUDA 13-compatible driver.
- About 18 GiB for model weights, plus space for the runtime.

## Quick start

1. Extract `Lumine2Launcher-Windows-x64.zip` to a writable location and open `Lumine2Launcher.exe` inside the extracted folder. [GitHub Releases](https://github.com/moonrailgun/lumine2-launcher/releases)
2. Open **模型与环境** (Model & runtime). Expand **环境自检** to see GPU compatibility, disk space and how much remains to download. Select **安装环境** to install the runtime and **下载或校验** to download or verify the weights. If you already have both, select their folders.
3. Open your game. In **控制台** (Console), select **加载模型** to load the model. Once it is ready, choose the preset and game window, enter a goal, and select **开始运行** to start.

Presets cover Genshin Impact, Cyberpunk 2077 and Marvel’s Spider-Man 2. For another game, choose its window and supply a UTF-8 prompt file.

To upgrade from v1.0.1 or an earlier release, close the launcher and copy `Lumine2Launcher.exe` from the new ZIP into your existing launcher folder. This keeps your `LumineData` in place. Subsequent updates use the portable ZIP through **检查更新** (Check for updates).

Press **Ctrl+F11** to take over the game. The HUD confirms when the model has released its keys and mouse buttons. Press the shortcut again to resume the current goal from the latest game view. Recording continues during takeover.

With the game in focus, press **F8** or **Ctrl+Alt+Space** to open the goal editor with your Windows input method. Game controls pause while you edit. Confirm any IME candidate first, then press **Enter** to send or **Shift+Enter** for a new line. Press **F8** again to cancel the edit, or **Ctrl+F12** to stop the session.

The top-right HUD has a 65% transparent background and solid text. The goal editor opens above the hotbar with a darker translucent background. Under **模型与环境 → 游戏覆层**, choose game FPS, average frame time and the latest model inference time independently. FPS and frame time use local PresentMon samples from the selected game process. If Windows denies trace access, the overlay marks these metrics unavailable.

Select the game window and click **开始录制** to record an MP4, even before loading a model. The default is H.264 at CQP 23, up to 1080p at 30 fps. File size varies with the scene. **设置** also offers 60 fps and fixed 8, 16, 24 or 40 Mbps targets. Automatic recording is off by default. Videos include the Launcher HUD, including when the game loses focus, and game audio (stereo AAC at 192 kbps). Model frames contain only the game window.

**设置 → 打开录像目录** opens `LumineData/recordings` in the portable folder. Process audio capture requires Windows 11 or Windows build 20348 or newer. Recording uses Windows media codecs and the x64 Visual C++ runtime.

During a session, the console shows available GPU memory and the average and 95th-percentile inference time over the last 20 steps. Compatible engines also report weight offloading or a risk of GPU memory paging.

## Portable data

Open **会话记录 → 最近模型输入输出** to locate `LumineData/logs/sessions/<session>/model-io.jsonl`. Each line pairs one inference request (`input.messages`, including the system prompt and screenshot) with the full API response (`output`). The model’s reply is in `output.choices[0].message.content`. Image URLs point to the exact JPEGs in the adjacent `frames/` folder. Failed or interrupted calls include an `outcome` field. The adjacent `session.jsonl` also records goal changes, actions and links to diagnostic logs.

Downloaded weights are in `LumineData/models/Lumine2/` and recordings in `LumineData/recordings/`.

## Build from source

Run these commands from the repository root in Windows PowerShell.

```powershell
.\package.ps1
```

The release package is `dist/Lumine2Launcher-Windows-x64.zip`.

[Lumine 2 project](https://github.com/LumineResearch/Lumine2) · [Model weights](https://huggingface.co/LumineResearch/Lumine2) · [Credits and licenses](assets/credits.txt)
