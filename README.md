# UUAutoBoost — UU 自动加速助手

轻量级 Windows 托盘常驻工具：自动检测指定的固定游戏进程是否启动，检测到后自动调用网易 UU 加速器（`uu-cli.exe`）开启对应游戏加速；游戏退出后支持延迟自动停止加速。

## 核心特性

- **极低后台占用**：主窗口按需创建、关闭回收到托盘即销毁视觉树并裁剪工作集，后台托盘常驻物理内存仅 **~4–5 MB**；空闲时采用 Win32 `Toolhelp32` 轻量进程快照，零额外子进程开销。
- **游戏启动自动加速**：自动监测配置的 `.exe` 进程（支持单游戏绑定多个进程名）；若检测到游戏启动时 UU 客户端尚未运行，可自动拉起 UU 并等待服务就绪后开启加速。
- **退出延迟防误停**：游戏退出后默认等待 **15 秒**（可自定义）再停止该游戏的加速，避免重连、切服或启动器切换进程时误断加速。
- **精准单游戏控制**：按游戏 ID 独立控制加速与停速，绝不误停在 UU 客户端中手动加速的其他游戏。
- **内置 UU 游戏与区服检索**：图形界面内直接调用 UU 接口搜索游戏名称、自动关联 ID、可选读取指定区服，并支持从当前运行进程列表或文件管理器一键选取 `.exe`。
- **零外部依赖一键编译**：无需安装 Visual Studio 或新版 .NET SDK，直接使用 Windows 10/11 系统内置的 `.NET Framework 4.8` 编译器即可一键生成单文件 `UUAutoBoost.exe`。

---

## 快速开始

### 前置条件
1. Windows 10 / 11 (x64)
2. 已安装 **网易 UU 加速器** 客户端，并在 **「AI 连接设置」** 中开启授权（确保 `uu-cli.exe` 本地接口可用）。

### 获取与运行
- **方式 A（直接下载运行）**：前往仓库右侧 **[Releases](../../releases)** 下载最新编译好的 `UUAutoBoost.exe` 双击运行。
- **方式 B（从源码一键编译）**：克隆或下载本仓库后，在项目根目录打开 PowerShell 运行：
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\build.ps1
  ```
  约 2 秒即可在根目录生成高清图标与高分屏适配的 `UUAutoBoost.exe`。

### 配置监控游戏
1. 打开 `UUAutoBoost.exe`，点击 **「+ 添加监控游戏」**；
2. 输入游戏关键词点击 **「搜索 UU 游戏」**，选中对应游戏（常见热门游戏会自动预填 `.exe` 进程名）；
3. 确认或补充要监控的 `.exe` 进程名（多个进程名用英文逗号 `,` 分隔），按需选择区服后点击 **「保存监控规则」** 即可。

---

## 项目结构

```text
├── app.manifest               # Per-Monitor V2 高 DPI 清晰渲染清单
├── build.ps1                  # 自动生成多尺寸高清图标并调用内置 csc.exe 编译
└── src/
    ├── Program.cs             # 单实例互斥锁、跨进程唤醒、全局异常兜底与入口参数
    ├── TrayController.cs      # 系统托盘常驻、按需创建/销毁主窗口与内存裁剪调度
    ├── MainWindow.cs          # 深色主题主界面（监控游戏列表 / 自动化与系统设置 / 运行日志）
    ├── AddEditDialog.cs       # UU 游戏搜索、可选区服加载与进程绑定配置弹窗
    ├── ProcessPickerDialog.cs # 当前运行进程实时检索与筛选弹窗
    ├── UiTheme.cs             # UU 风格深色主题色板与自定义圆角 WPF 控件模板
    ├── IconGenerator.cs       # 矢量绘制系统托盘动态图标与窗口图标缓存
    ├── GameMonitor.cs         # 核心后台监控状态机（含后台低频探活与退出倒计时防抖）
    ├── UuCliClient.cs         # uu-cli.exe 异步串行封装（doctor / games / start / stop / status）
    ├── Models.cs              # 配置持久化（防云盘同步锁冲突重试）、规则模型与 JSON 工具
    ├── LogStore.cs            # 独立于窗口生命周期的限长线程安全日志缓冲区
    ├── NativeMethods.cs       # Toolhelp32 原生进程枚举与工作集内存回收
    └── StartupManager.cs      # Windows 当前用户注册表开机自启动管理
```

---

## 命令行参数

- `UUAutoBoost.exe`：正常启动
- `UUAutoBoost.exe --minimized`（或 `-m`）：静默最小化到系统托盘启动（开启「开机自动启动」时默认使用此参数）
- `UUAutoBoost.exe --self-test`：执行内部组件与界面初始化自检
