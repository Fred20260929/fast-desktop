# fast-desktop v6

**Windows 整机全生态、默认后台零抢占（Background-First）的极速桌面自动化 MCP Server。**

> A zero-dependency, background-first Windows MCP server for ultra-fast desktop, UIA3, occluded-window OCR, ZNCC icon template matching, CDP, COM/ActiveX, and Android/LDPlayer automation — compiled directly with built-in Windows .NET `csc.exe`.

---

## 核心特性

- **后台零抢占（Background-First）**：默认走 `PostMessageW` / `EM_REPLACESEL` / `WM_CHAR` 与 `UI Automation 3.0`（`AutoSetFocus=0`）直投，不移动鼠标、不切走用户当前前台焦点；被其他窗口遮挡时，自动无缝切换 `PrintWindow(2)` 内存抓图识别并点击。
- **礼貌硬件回退（Guarded Hardware）**：仅在极少数自绘控件明确拒绝后台消息时，等待用户鼠标空闲后短暂触发硬件输入，并在毫秒级自动归位光标与原前台窗口。
- **零外部编译依赖**：纯 C#（.NET Framework 4.x + WinRT WinMD），无需安装 Visual Studio、Node 构建链或第三方原生 DLL。一行 PowerShell 即可利用系统自带 `csc.exe` 与 `UIAutomationCore.dll` 自动生成 Interop 并编译出单个 `fast-desktop-v6.exe`。
- **6 层全生态直驱架构**：
  1. **COM / ActiveX 零 GUI 直驱**（`fast_com`）：直接调用运行中的 WPS Office / MS Office / AutoCAD / SOLIDWORKS / Shell 对象模型。
  2. **Chromium / Electron CDP 直驱**（`fast_cdp`）：原生 WebSocket 直连 Chrome、Edge、Electron、WebView2 的 `--remote-debugging-port`。
  3. **Android / 模拟器直驱**（`fast_android`）：自动发现 `adb.exe` 与雷电模拟器 `ldconsole.exe`，支持 `ui_dump`、`tap`、`swipe`、`text`、`shell`。
  4. **UIA 3.0 + 有界 BFS**（`fast_uia_tree` / `fast_uia_action` / `fast_snapshot`）：Chromium/Electron 窗口自动启用 depth-8 + 视口剪枝与时间预算控制，避免全 DOM 卡死；内置 `contentUiaCount` 自动识别 WebView 壳体盲区。
  5. **纯图标模板匹配 + 遮挡 WinRT OCR**（`fast_capture_template` / `fast_find_template` / `fast_ocr_window` / `fast_smart_click`）：4×/2× 粗到精金字塔 ZNCC/SAD 内存模板匹配 + `BitBlt`/`PrintWindow(2)` 双模式抓图 + 2× 双线性放大 WinRT OCR。
  6. **256 步跨生态微工作流**（`fast_run_steps`）与 **8 小时巡检防休眠**（`fast_system_health`）。

---

## 环境要求

- **操作系统**：Windows 10 / Windows 11（x64）
- **编译器**：系统内置 `.NET Framework 4.x`（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）与 `Windows.winmd`（`C:\Windows\System32\WinMetadata\`）
- **运行基准测试（可选）**：Node.js（仅运行 `bench/run-bench-v6.js` 时需要）

---

## 快速开始（零依赖一键编译）

```powershell
git clone https://github.com/Fred20260929/fast-desktop.git
cd fast-desktop
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` 会自动完成以下步骤：
1. 调用系统 `C:\Windows\System32\UIAutomationCore.dll` 自动生成 `Interop.UIAutomationCore.dll`；
2. 编译 `src/` 下全部 9 个 C# 源文件，在仓库根目录生成 `fast-desktop-v6.exe`；
3. 编译 `bench/TestApp.exe` 与 `bench/WpfTestApp.exe` 测试程序。

> 可选参数：
> - `-GenInteropOnly`：仅生成 `Interop.UIAutomationCore.dll`
> - `-BuildBenchOnly`：仅编译 `bench/` 测试程序

---

## MCP 客户端接入配置

本服务使用标准 **MCP stdio（JSON-RPC 2.0）** 协议，启动参数固定为 `--v6`。参考 [`examples/mcp_config.example.json`](examples/mcp_config.example.json)，将以下片段合并到你的客户端配置文件中（例如 Antigravity 的 `%USERPROFILE%\.gemini\config\mcp_config.json`、Claude Desktop、Cursor 等）：

```json
{
  "mcpServers": {
    "fast-desktop": {
      "command": "C:\\path\\to\\fast-desktop\\fast-desktop-v6.exe",
      "args": [
        "--v6"
      ]
    }
  }
}
```

### 安装配套 Agent Skill（可选）

如果你使用支持 Agent Skills 的客户端（如 Antigravity），可将 [`skills/fast-desktop-ops`](skills/fast-desktop-ops/SKILL.md) 复制或链接到你的技能目录（例如 `%USERPROFILE%\.gemini\config\skills\fast-desktop-ops`），让模型自动掌握 20 个工具的最佳路由策略。

---

## 20 个 MCP 工具一览

| 分类 | 工具名 | 说明 |
| :--- | :--- | :--- |
| **混合感知** | `fast_snapshot` | 单回合智能感知（UIA 有界 BFS + 壳体盲区检测 + 自动遮挡 OCR） |
| **UIA 3.0** | `fast_uia_tree` | UIA 3.0 控件树扫描（支持 `compact` / `interactiveOnly` / 视口剪枝） |
| **UIA 3.0** | `fast_uia_action` | 无鼠标直驱控件（`click`/`invoke`/`set_value`/`get_value`/`toggle`/`select` 等） |
| **图标匹配** | `fast_capture_template` | 从任意窗口（含被遮挡窗口）截取按钮/图标 PNG 模板 |
| **图标匹配** | `fast_find_template` | 纯内存 4×/2× 金字塔 ZNCC/SAD 图标识别与后台直投点击 |
| **OCR** | `fast_ocr_window` | `BitBlt` / `PrintWindow(2)` 内存抓图 + WinRT OCR 文本行与坐标识别 |
| **OCR** | `fast_smart_click` | UIA 优先、未命中自动降级遮挡 OCR + 后台点击（别名：`fast_ocr_click`） |
| **跨生态** | `fast_cdp` | 零依赖 WebSocket 直驱开启调试端口的 Chrome/Edge/Electron 页面 |
| **跨生态** | `fast_com` | 零 GUI COM/ActiveX 直驱 WPS/MS Office/AutoCAD/SOLIDWORKS |
| **跨生态** | `fast_android` | 自动发现 `adb` 与雷电模拟器 `ldconsole`，直驱安卓界面与输入 |
| **窗口管理** | `fast_list_windows` | 枚举可见或隐藏窗口句柄（`hwnd`）、进程名与标题 |
| **窗口管理** | `fast_wake_window` | 默认无抢占恢复/调整窗口位置大小（`SW_SHOWNOACTIVATE + HWND_BOTTOM`） |
| **窗口管理** | `fast_launch` | 启动程序/文件/URL，默认压后保持当前用户前台焦点 |
| **系统剪贴板** | `fast_clipboard` | `[MTAThread]` 原生剪贴板文本读写与 `CF_HDROP` 文件队列写入 |
| **系统托盘** | `fast_tray` | 通过 UIA 3.0 枚举并点击 Windows 系统托盘图标 |
| **键鼠原语** | `fast_input` | 后台优先点击/输入/快捷键/粘贴，必要时安全回退 `guarded_hardware` |
| **工作流** | `fast_run_steps` | 单次调用最多顺序执行 256 步（混编 UIA/OCR/图标/CDP/COM/ADB/循环分支） |
| **场景特化** | `fast_wechat_send` | 微信 4.x 桌面端原子发信（唤醒、目标核验、后台尝试、安全回退与校验） |
| **运维健康** | `fast_system_health` | 查询 GDI/USER 句柄、内存与缓存状态，控制防休眠 `keep_awake` |

---

## 仓库结构

```text
fast-desktop/
├── src/
│   ├── Program.cs           # MCP JSON-RPC 2.0 入口与 20 工具 Schema/路由
│   ├── NativeWin32.cs       # Win32 抓图、后台直投、键鼠原语与系统监控
│   ├── Uia3Service.cs       # UIA 3.0 控件树、有界 BFS 与控件动作
│   ├── OcrService.cs        # WinRT OCR 引擎与 2x 放大/缓存
│   ├── TemplateService.cs   # 4x/2x 金字塔 ZNCC/SAD 内存模板匹配
│   ├── CdpBridge.cs         # 纯原生 WebSocket CDP 客户端
│   ├── ComBridge.cs         # Office/WPS/CAD COM 反射直驱
│   ├── AndroidBridge.cs     # ADB / LDPlayer 桥接
│   └── StepRunner.cs        # 256 步工作流引擎与微信原子发信逻辑
├── bench/
│   ├── run-bench-v6.js      # 16 项功能与后台零抢占回归基准脚本
│   ├── TestApp.cs           # WinForms 测试靶场应用
│   └── WpfTestApp.cs        # WPF 测试靶场应用
├── examples/
│   └── mcp_config.example.json
├── skills/
│   └── fast-desktop-ops/
│       └── SKILL.md
├── build.ps1
├── .gitignore
└── LICENSE
```

---

## 运行基准测试

先运行 `.\build.ps1` 完成编译，再执行：

```powershell
node .\bench\run-bench-v6.js
```

> 说明：基准脚本中包含部分针对真实桌面应用的只读探针与后台测试，请根据本机已安装软件情况按需调整测试项。

---

## 安全与使用边界

- 请勿用于绕过反作弊、图形验证码、系统 UAC 弹窗、支付确认或未授权的自动化操作。
- 涉及发送消息、删除数据、提交表单或资金操作的自动化流程，建议开启校验并在人工确认后执行。

---

## License

本项目基于 [MIT License](LICENSE) 开源。
