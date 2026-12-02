# fast-desktop v6

**面向 Antigravity 与 Windows 生态的「后台零抢占」极速桌面自动化 MCP 插件。**

普通桌面自动化工具往往靠“全局截图 + 移动真实鼠标 + 抢占前台窗口”来操作电脑，AI 一干活你就没法正常打字或看网页。  
**`fast-desktop` v6** 专为 Windows 实战打磨，默认采用 **Background-First（后台直投、零抢鼠标、不切前台）** 架构：你在前台正常写代码、看视频，AI 可以在后台静默读写文件、点按钮、查微信、操作 WPS/CAD 甚至控制雷电模拟器——而且**全套源码只用 Windows 系统自带 `.NET` 编译，零第三方依赖，一行命令就能部署到 Antigravity。**

---

## 核心亮点

- **真正不抢鼠标、不抢焦点**：默认通过 `PostMessageW` / `EM_REPLACESEL` / `WM_CHAR` 与 `UI Automation 3.0`（`AutoSetFocus=0`）向目标窗口后台直投指令。
- **窗口被挡住也能识别与点击**：当目标软件被浏览器或编辑器完全遮挡时，自动切换 `PrintWindow(2)` 后台内存抓图，结合 **WinRT OCR** 与 **4× 金字塔 ZNCC 图标匹配**，照样精准点中无文字纯图标按钮。
- **专治国产自绘与复杂软件**：
  - **微信 4.x / 小程序**：内置繁体/简体双语目标核验、托盘安全唤醒与 `contentUiaCount` 壳体盲区兜底；
  - **剪映专业版 / 网盘 / 播放器**：支持无文字纯图标模板截取与 `<20 ms` 内存识别点击；
  - **WPS / MS Office / AutoCAD / SOLIDWORKS**：通过 COM/ActiveX 零界面直驱对象模型；
  - **Electron / Chrome / Edge / WebView2**：自动启用有界 BFS 防卡死，开启调试端口后可走纯原生 WebSocket CDP 直驱；
  - **雷电模拟器 / 安卓设备**：自动发现 `ldconsole.exe` 与 `adb.exe`，直接读取 Android 节点坐标并执行点击滑动。
- **礼貌硬件回退（Guarded Hardware）**：仅在极少数自绘软件明确拒绝后台消息时，才会等待用户鼠标空闲，完成动作后毫秒级自动归位光标与原前台窗口。
- **单次 256 步跨生态工作流**：把 UIA、OCR、图标匹配、CDP、COM、ADB、循环分支打包成一次工具调用，并支持 8 小时无人值守防休眠（`keep_awake`）与 GDI/USER 句柄巡检。
- **零环境折腾**：不依赖 Visual Studio、Python 或 Node 构建链，直接使用 Windows 10/11 内置的 `csc.exe` 与 `UIAutomationCore.dll` 自动生成 Interop 并编译出单个 `fast-desktop-v6.exe`。

---

## 部署到 Antigravity（推荐）

### 方式一：直接发给你的 Antigravity，让 AI 一句话自动装好

把下面这段话直接发给你的 **Antigravity**：

> 请帮我从 `https://github.com/Fred20260929/fast-desktop` 克隆或下载 `fast-desktop` 仓库到本地合适目录，运行其中的 `install-antigravity.ps1` 完成编译和 Antigravity MCP + Skill 配置（保留我现有的其他 MCP 服务），完成后提示我重启生效。

---

### 方式二：一行命令一键部署（最省心）

在 Windows PowerShell 中依次执行：

```powershell
git clone https://github.com/Fred20260929/fast-desktop.git
cd fast-desktop
powershell -ExecutionPolicy Bypass -File .\install-antigravity.ps1
```

`install-antigravity.ps1` 会自动完成以下 4 件事（**安全无损，不会覆盖你现有的其他 MCP 插件**）：
1. 自动调用 `build.ps1`，从系统生成 `Interop.UIAutomationCore.dll` 并编译出 `fast-desktop-v6.exe`；
2. 自动备份你现有的 `%USERPROFILE%\.gemini\config\mcp_config.json`（生成 `.bak` 备份）；
3. 以 UTF-8（无 BOM）格式将 `"fast-desktop"` 安全合并写入 `%USERPROFILE%\.gemini\config\mcp_config.json`；
4. 将配套指南 [`skills/fast-desktop-ops/SKILL.md`](skills/fast-desktop-ops/SKILL.md) 安装到 `%USERPROFILE%\.gemini\config\skills\fast-desktop-ops\SKILL.md`。

> **常用可选参数**：
> - `-SkipBuild`：跳过编译（若已提前运行过 `.\build.ps1`）
> - `-NoSkill`：只写入 MCP 配置，不安装配套 Skill
> - `-DryRun`：演练模式，仅预览即将写入的配置路径与内容，不修改任何文件
> - `-ConfigRoot <路径>`：指定自定义的 Antigravity 配置目录（默认 `%USERPROFILE%\.gemini\config`）

---

### 方式三：手动编译与配置

如果你想自己控制路径，可以先运行零依赖编译脚本：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

然后参考 [`examples/mcp_config.example.json`](examples/mcp_config.example.json)，将以下条目合并进 `%USERPROFILE%\.gemini\config\mcp_config.json` 的 `"mcpServers"` 中（注意替换为你自己的实际路径）：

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

（可选）把 `skills/fast-desktop-ops/SKILL.md` 复制到 `%USERPROFILE%\.gemini\config\skills\fast-desktop-ops\SKILL.md`，让 Antigravity 自动掌握 20 个工具的 6 层路由策略。

---

## 重启后快速验证

部署完成后，**完全重启 Antigravity IDE 或 `agy`**，然后直接对它说下面任意一句即可验证：

1. **只读测试（最安全）**：  
   > 用 `fast-desktop` 列出当前电脑上所有可见窗口，并检查系统健康状态。
2. **后台零抢占测试**：  
   > 用 `fast-desktop` 在后台打开记事本并输入一行测试文字，过程中不要抢占我当前正在看的窗口焦点。

---

## 6 层混合路由架构

```text
  [1] 零界面直驱层 ──► fast_com (WPS/Office/CAD) | fast_cdp (浏览器/Electron) | fast_android (雷电/ADB)
          │
  [2] 单回合混合感知 ─► fast_snapshot (Electron 有界 BFS + contentUiaCount 盲区识别 + 自动遮挡 OCR)
          │
  [3] 原生控件直驱 ──► fast_uia_tree / fast_uia_action (SendMessageTimeoutW / UIA3 AutoSetFocus=0)
          │
  [4] 图标与遮挡识别 ─► fast_find_template (4x/2x 金字塔 ZNCC) / fast_ocr_window (PrintWindow(2) + WinRT OCR)
          │
  [5] 256 步工作流 ──► fast_run_steps (跨生态编排/变量/循环分支) + fast_system_health (8h 防休眠)
          │
  [6] 礼貌硬件回退 ──► fast_input (仅在自绘拒绝后台消息时等鼠标空闲动作并瞬时归位)
```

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

## 兼容其他 MCP 客户端

本服务遵循标准 **MCP stdio（JSON-RPC 2.0）** 协议（启动参数固定为 `--v6`），除 Antigravity 外，同样可直接接入 **Claude Desktop、Cursor、Codex、Cherry Studio** 等任意支持 stdio MCP 的 Windows 客户端。配置格式完全一致，详见 [`examples/mcp_config.example.json`](examples/mcp_config.example.json)。

---

## 环境要求与仓库结构

- **运行与编译环境**：Windows 10 / Windows 11（x64），使用系统自带 `.NET Framework 4.x`（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）与 `Windows.winmd`（`C:\Windows\System32\WinMetadata\`）。
- **回归测试（可选）**：如需运行 `node .\bench\run-bench-v6.js`，需安装 Node.js。

```text
fast-desktop/
├── src/
│   ├── Program.cs                 # MCP JSON-RPC 2.0 入口与 20 工具 Schema/路由
│   ├── NativeWin32.cs             # Win32 抓图、后台直投、键鼠原语与系统监控
│   ├── Uia3Service.cs             # UIA 3.0 控件树、有界 BFS 与控件动作
│   ├── OcrService.cs              # WinRT OCR 引擎与 2x 放大/缓存
│   ├── TemplateService.cs         # 4x/2x 金字塔 ZNCC/SAD 内存模板匹配
│   ├── CdpBridge.cs               # 纯原生 WebSocket CDP 客户端
│   ├── ComBridge.cs               # Office/WPS/CAD COM 反射直驱
│   ├── AndroidBridge.cs           # ADB / LDPlayer 桥接
│   └── StepRunner.cs              # 256 步工作流引擎与微信原子发信逻辑
├── bench/
│   ├── run-bench-v6.js            # 16 项功能与后台零抢占回归基准脚本
│   ├── TestApp.cs                 # WinForms 测试靶场应用
│   └── WpfTestApp.cs              # WPF 测试靶场应用
├── examples/
│   └── mcp_config.example.json    # 通用 MCP 配置示例
├── skills/
│   └── fast-desktop-ops/
│       └── SKILL.md               # Antigravity 配套操作技能指南
├── build.ps1                      # 零依赖一键编译脚本
├── install-antigravity.ps1        # Antigravity 一键编译+配置+技能部署脚本
├── .gitignore
└── LICENSE
```

---

## 常见问题（FAQ）

1. **执行 PowerShell 脚本报权限策略拦截怎么办？**  
   请确保命令中包含 `-ExecutionPolicy Bypass`：`powershell -ExecutionPolicy Bypass -File .\install-antigravity.ps1`。
2. **改完 `mcp_config.json` 后 Antigravity 里看不到工具？**  
   MCP 服务只在客户端启动时加载，请**完全退出并重启 Antigravity IDE / `agy`**。
3. **WinRT OCR 识别不到中文怎么办？**  
   请确认 Windows 系统语言设置中已安装对应的中文语言包（`zh-Hans-CN` / `zh-Hant-TW` OCR 组件）。
4. **能否直接发给 AI 让他不要修改我的其他 MCP？**  
   可以。`install-antigravity.ps1` 只会新增或更新 `mcpServers` 下的 `"fast-desktop"` 键，保留原有全部配置，并自动生成 `.bak` 备份文件。

---

## 安全与使用边界

- 请勿用于绕过反作弊、图形验证码、系统 UAC 弹窗、支付确认或未授权的自动化操作。
- 涉及发送消息、删除数据、提交表单或资金操作的自动化流程，建议开启校验并在人工确认后执行。

---

## License

本项目基于 [MIT License](LICENSE) 开源。
