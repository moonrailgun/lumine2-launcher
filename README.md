# Lumine 2 Launcher

在 Windows 上下载并运行 Lumine 2，选择游戏窗口，在游玩过程中查看模型思考或修改目标。启动器使用原生 WPF 界面，首版为 **1.0.0**，发布包为一个 x64 EXE。

![Lumine 2 Launcher 控制台](docs/launcher.png)

[预览三个页面](docs/preview.html) · [Windows 实测记录](docs/verification.md)

## 开始使用

1. 将 `Lumine2Launcher.exe` 放入可写目录，双击打开。
2. 点击左侧「模型与环境」，选择已有的 Lumine2 项目根目录和模型目录。第一次使用时，可点「安装环境」和「下载或校验」。下载模型约 18.0 GiB，支持暂停、续传与 SHA-256 校验。项目根目录包含 `server` 和 `client`，模型目录包含 `config.json` 及权重分片。
3. 返回「控制台」，点击「加载模型」。看到「模型已就绪」后，打开游戏，选择对应预设和目标窗口，填写目标并点击「开始运行」。
4. 悬浮层显示采集、推理和动作执行阶段，以及模型最近一次返回的思考。模型可以只返回动作，完整的思考文本可在「会话记录」回看。停止会话后可以再次开始。点击「卸载」释放服务和显存。

内置《原神》《赛博朋克 2077》《漫威蜘蛛侠 2》的中英文预设。其他游戏可选择已打开的窗口，再通过「使用自定义提示词」选择 UTF-8 文本。简短的玩法说明会沿用键鼠动作格式。完整提示词可用 `<instruction>` 标出当前任务的位置。

## 游戏中修改目标

按 **Ctrl+Alt+Space** 打开不抢焦点的输入框。编辑期间游戏继续执行原目标，按 **Enter** 发送。新目标在动作时间片边界切换，旧推理结果会被丢弃。模型重新观察窗口后继续。

- 中文预设默认启用轻量离线拼音。输入拼音后按空格或数字 1–5 选字，左右方向键翻页。支持常用游戏词组，也可以逐字输入。
- **Tab** 切换拼音和英文。**Ctrl+V** 粘贴任意 Unicode 文本。**Esc** 清除正在输入的拼音，再按一次取消编辑。
- **Ctrl+F12** 停止会话。切到其他窗口时，客户端释放按键并等待目标窗口重新获得焦点。
- 运行时可回到控制台点「查看模型画面」，查看最近一次推理请求实际使用的 JPEG。查看期间目标窗口失去焦点时，游戏输入会等待。

## 便携与系统要求

Windows 10 2004 或更新版本、x64、.NET Framework 4.8。本地推理需要支持该引擎的 NVIDIA GPU 和 CUDA 13 兼容驱动。原生安装器要求计算能力 8.9 或更高，实际显存需求取决于推理配置。

EXE 旁的 `LumineData` 保存配置和按需安装的文件。默认安装复用一个 Python 环境中的推理、采集和输入依赖。外部已有的模型、运行环境直接原地使用。迁移自管安装时，连同整个 `LumineData` 文件夹复制。仅复制 EXE 也可以在新机器首次启动时重新准备依赖。

模型服务只在本机回环地址的临时端口运行。客户端按所选窗口的 HWND 使用 Windows Graphics Capture，悬浮层使用独立窗口并设置捕获排除标记。最近的模型帧保存在会话内存中，程序不默认写入截图或推理对话日志。设置文件会记住最近的目标。

## 从源码构建

在 Windows PowerShell 中运行。构建使用 .NET Framework 自带的 C# 编译器。

```powershell
.\build.ps1
.\dist\Lumine2Launcher.exe
```

测试工程覆盖下载重试、校验、输入切换、多游戏提示词、窗口捕获和真实 GPU 推理。真窗口的叠层像素和系统输入测试需要已解锁并连接的交互式 Windows 桌面。测试使用独立的本地练习窗口。

## 自动更新

启动器打开后在后台检查 GitHub Releases 中比当前版本新的稳定版。左侧版本按钮也可以手动检查。下载完成后会在正常退出时替换 EXE，空闲时点击新版按钮可立即重启更新。替换前会校验 GitHub 提供的 SHA-256、文件大小和程序内部版本。上一个 EXE 保存在 `LumineData/update/previous.exe`，模型与运行环境可继续使用。

发布源由构建参数 `-UpdateRepository owner/repo` 指定。本地构建预设为 `moonrailgun/Lumine2Launcher`。当前本地验证采用测试发布记录，公共更新渠道需要维护者发布首个正式 Release。仓库内的 GitHub Actions 工作流响应 `v1.0.1` 这类稳定版标签，将标签版本编入 EXE，并在该仓库的 Release 中上传同名资产 `Lumine2Launcher.exe`。

发布时先提交改动，在 Git Bash 中进入项目根目录，运行 `bash release.sh`。脚本显示 `origin` 上的最新稳定版本，可选补丁版、次版本、主版本或自定义版本。首次发布选「自定义版本」并输入 `1.0.0`。选定版本后，脚本把当前提交的版本标签推送到 `origin`，构建和上传进度见 GitHub 的 **Actions → Publish Windows launcher**。

## Tianji 使用统计

启动器是原生 WPF 应用，通过 Tianji 的批量 HTTP 接口发送使用统计。默认连接 `https://app.tianji.dev`，应用 ID 为 `cmx6yd0y0i4uj12b9gyrf2a7t`。可在「模型与环境」底部关闭统计，选择会保存在便携目录中。启动器没有账号或群组系统，启动时仅发送平台 Windows 和应用版本。Tianji 根据 HTTP 连接的来源 IP 和 User-Agent 识别会话。[Tianji 官方接口说明](https://tianji.dev/docs/application/tracking)

| 操作 | Tianji 中的记录 | 事件数据 |
| --- | --- | --- |
| 进入控制台、模型与环境、会话记录，或打开画面预览、来源与许可 | `/console`、`/library`、`/history`、`/preview`、`/credits` 页面访问 | 固定路由 |
| 全部权重通过校验，或本地模型就绪 | `ModelVerified`、`ModelLoaded` | 应用版本 |
| 窗口控制会话开始实际执行目标，或会话结束 | `GameStarted`、`GameStopped` | 应用版本 |
| 启动器访问更新、模型文件或推理接口 | `API Request` | 方法、固定路径、HTTP 状态、耗时（毫秒）。连接失败时状态为 0，主动取消的请求跳过 |
| 启动器发生未捕获异常，或推理工作进程异常退出并报告错误 | `App Error` | 异常类型、是否为致命错误 |

上报字段使用固定路由和异常类型。截图、提示词、聊天、窗口标题、本机路径、查询参数和请求正文均不进入统计。启动器切到后台时会立即尝试发送队列，网络发送在后台执行。

验证时打开启动器，切换「模型与环境」和「会话记录」，再最小化窗口。在 Tianji 的 Application 中打开上述应用，选择今天的时间范围，刷新后查看页面访问和事件。校验已有模型、加载模型、运行并停止一个练习窗口，可依次触发上表四个业务事件，展开其数据即可核对版本 `1.0.0`。

构建时可用 `-TianjiApplicationId`、`-TianjiUrl`，或环境变量 / GitHub Actions 仓库变量 `LUMINE_TIANJI_APPLICATION_ID`、`LUMINE_TIANJI_URL` 成对覆盖配置。显式传入两个空字符串可构建离线版。

## 来源

模型和官方标志来自 LumineResearch，Windows 原生安装器固定到 `422444e`。首页旅行者荧为本项目生成的同人插画。左侧菜单底部的「来源与许可」可查看完整素材说明和第三方许可。[Lumine 2](https://github.com/LumineResearch/Lumine2) · [模型权重](https://huggingface.co/LumineResearch/Lumine2) · [Windows 原生运行环境](https://github.com/moonrailgun/Lumine2/tree/422444ecce3da764849d7cf6c861535f0f7d9fc5)

