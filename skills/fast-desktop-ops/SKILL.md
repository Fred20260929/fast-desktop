---
name: fast-desktop-ops
description: "Windows 整机全第三方软件极速桌面自动化（fast-desktop v6 后台零抢占版）操作指南：默认不抢鼠标/不抢前台的后台直投（PostMessage/EM_REPLACESEL/WM_CHAR + PrintWindow(2) 遮挡识别）、礼貌硬件回退（guarded_hardware）、20 工具参数速查、Electron Bounded-BFS、4× ZNCC 图标匹配、CDP/COM/ADB 直驱及 256 步工作流。"
---

# `fast-desktop` v6 全生态后台零抢占桌面自动化技能

`fast-desktop` v6（可执行文件 `fast-desktop-v6.exe`，启动参数 `--v6`）提供 **20 个原生 MCP 工具** 与 **6 层控制架构**，默认交互采用 **Background-First（零抢鼠标、零抢前台、抗遮挡）**，确保 AI 后台操作软件时不影响用户正常使用电脑。

## 1. 20 个核心工具速查（v6 后台优先）

| 工具名 | 核心用途 | 关键参数 |
| :--- | :--- | :--- |
| `fast_snapshot` | **单回合智能混合感知**：Chromium/Electron 自动走有界 BFS；计算 `contentUiaCount` 防壳体漏识，遮挡下自动 `PrintWindow(2)` + 高清 OCR | `hwnd`/`processName`/`title`, `includeOcr`, `ocrFallbackMinNodes`, `maxNodes`, `interactiveOnly`, `compact`, `maxDepth`, `timeBudgetMs`, `viewportOnly`, `region`, `roi`, `lang`, `enhance`, `noCache` |
| `fast_uia_tree` | UIA 3.0 控件树扫描与 256 槽预热；Web/Electron 窗口自动开启有界 BFS | `hwnd`/`processName`/`title`, `maxNodes`, `interactiveOnly`, `compact`, `maxDepth`, `timeBudgetMs`, `viewportOnly` |
| `fast_uia_action` | 无鼠标直驱控件（Win32 `SendMessageTimeoutW` / WPF&Electron `CUIAutomation8 AutoSetFocus=0`，坐标兜底亦走 `BackgroundClickAt`） | `action`（`click`/`invoke`/`set_value`/`get_value`/`toggle`/`select`/`expand`/`collapse`/`focus`）, `hwnd`/`processName`/`title`, `name`, `controlType`, `automationId`, `value`, `exact` |
| `fast_capture_template` | 从任意窗口 DIBSection 截取无文字纯图标/按钮为 PNG 模板（支持被遮挡窗口） | `savePath`（必填）, `hwnd`/`processName`/`title`, `rx`, `ry`, `width`, `height`, `region`, `roi` |
| `fast_find_template` | 纯内存 `unsafe` 4×/2× 金字塔 ZNCC/SAD 纯图标识别与默认后台点击（`<20 ms`，零动鼠标） | `templatePath`（必填）, `hwnd`/`processName`/`title`, `region`, `roi`, `threshold`, `click`, `doubleClick`, `rightClick`, `offsetX`, `offsetY`, `wake`, `foreground`, `inputMode` |
| `fast_cdp` | 零依赖 WebSocket 直驱任何开启 `--remote-debugging-port` 的 Chrome/Edge/Electron/WebView2 页面（天然后台） | `action`（`discover`/`eval`/`dom_query`/`dom_click`/`dom_fill`/`navigate`）, `wsUrl`, `port`, `ports`, `discoverTimeoutMs`, `title`, `urlContains`, `expression`, `awaitPromise`, `selector`, `text`, `value`, `url`, `maxNodes`, `timeoutMs` |
| `fast_com` | 零 GUI COM/ActiveX 直驱 WPS/Office/AutoCAD/SOLIDWORKS/Windows Shell（天然后台） | `action`（`detect`/`call`）, `progIds`, `progId`, `path`, `invokeKind`, `args`, `value`, `createIfNotRunning` |
| `fast_android` | 自动定位 `ldconsole.exe`/`adb.exe` 直驱雷电模拟器与安卓设备（天然后台，带 5037 秒探） | `action`（`status`/`ld_list`/`devices`/`tap`/`swipe`/`text`/`keyevent`/`shell`/`ui_dump`）, `serial`, `x`, `y`, `x1`, `y1`, `x2`, `y2`, `durationMs`, `text`, `keycode`, `command`, `refresh`, `startAdb`, `timeoutMs` |
| `fast_ocr_window` | 双模式内存抓图（`BitBlt` `<1 ms` / 遮挡自动 `PrintWindow(2)`）+ 45 万像素 2× 双线性 WinRT OCR + FNV-1a 缓存 | `hwnd`/`processName`/`title`, `lang`, `region`, `roi`, `enhance`, `noCache`, `wake`, `foreground` |
| `fast_smart_click` | 零抢鼠标混合点击（UIA 3.0 优先，未命中自动 `PrintWindow(2)` OCR + 默认 `background` 后台 `PostMessageW` 点击） | `text`（必填）, `hwnd`/`processName`/`title`, `region`, `roi`, `enhance`, `noCache`, `doubleClick`, `rightClick`, `lang`, `inputMode` |
| `fast_ocr_click` | `fast_smart_click` 兼容别名 | 同 `fast_smart_click` |
| `fast_list_windows` | Win32 `EnumWindows` + `QueryFullProcessImageNameW` 缓存快速枚举窗口 | `processName`, `includeHidden` |
| `fast_wake_window` | 默认后台恢复/调整窗口（`SW_SHOWNOACTIVATE + HWND_BOTTOM`，零抢焦点）；需强制切前台才传 `foreground: true` | `hwnd`/`processName`/`title`, `width`, `height`, `foreground` |
| `fast_launch` | 启动程序/文件/URL 并默认 `background: true` 压后保住用户当前前台焦点 | `path`（必填）, `args`, `cwd`, `waitReady`, `waitMs`, `background` |
| `fast_clipboard` | `[MTAThread]` 原生 Win32 剪贴板读写与 `CF_HDROP` 文件复制队列 | `action`（`get`/`set`/`clear`/`set_files`）, `text`, `filePath`, `paths` |
| `fast_tray` | 通过 UIA 3.0 枚举/点击系统托盘图标（礼貌等待空闲后瞬时归位光标） | `action`（`list`/`click`/`expand_overflow`）, `name`, `doubleClick`, `rightClick` |
| `fast_input` | **后台优先键鼠与粘贴原语**：指定目标窗时默认 `background`（`PostMessageW`/`EM_REPLACESEL`/`WM_CHAR` 零抢鼠标零碰剪贴板）；无目标或自绘拒绝后台消息时走 `guarded_hardware`（让位空闲+毫秒归位光标与焦点） | `action`, `hwnd`/`processName`/`title`, `inputMode`, `restoreCursor`, `waitIdleMs`, `x`, `y`, `rx`, `ry`, `endX`, `endY`, `steps`, `delta`, `horizontal`, `button`, `count`, `text`, `filePath`, `restoreClipboard`, `combo`, `force` |
| `fast_run_steps` | **单调用最多 256 步跨生态微工作流**（默认 `inputMode: "background"`，返回 `stoleFocusCount`/`movedMouseCount`） | `steps`（必填数组）, `hwnd`, `vars`, `stopOnError`, `preserveClipboard`, `keepAwake`, `compact`, `maxTotalMs`, `inputMode`, `waitIdleMs` |
| `fast_wechat_send` | 微信 4.x 原子发信 v6（后台唤醒 + 先试后台点击粘贴，未变化再安全回退 `guarded_hardware` 瞬时归位光标与焦点） | `target`（必填）, `text`, `filePath`, `restoreWindow`, `dryRun`, `verify`, `inputMode` |
| `fast_system_health` | GDI/USER 句柄、内存、GC、UIA/OCR/Template/CDP 缓存、`cursorX/cursorY`、`foregroundHwnd`、`defaultInputMode`、`keep_awake` 监控 | `action`（`status`/`keep_awake`/`release_awake`/`gc`/`reset_caches`） |

## 2. 第三方全软件极速匹配策略

1. **办公与 CAD/工业类（WPS Writer/ET/WPP、MS Office、AutoCAD、SOLIDWORKS）**：
   - 先调用 `fast_com(action: "detect")` 检查运行中 COM 实例；命中后全程用 `fast_com(action: "call", ...)` 读写文档/表格/图纸模型（`< 15 ms`），无需点菜单或 OCR。
2. **Electron / Tauri / 内嵌浏览器（VS Code、Cherry Studio、Comfy Desktop、Edge/Chrome 等）**：
   - **若应用支持/已开启 `--remote-debugging-port`**：直接用 `fast_cdp`（`discover` -> `dom_fill` / `dom_click` / `eval`）。
   - **未开调试端口的 Electron 桌面窗**：直接调用 `fast_snapshot`（自动走 `bounded_bfs` depth-8 + viewport pruning，避免全 DOM 扫描卡顿）再走 `fast_uia_action`。
3. **无文字纯图标/媒体剪辑/网盘自绘应用（剪映专业版、PotPlayer、百度网盘、QQ 等）**：
   - 先用 `fast_capture_template` 采集关键工具栏图标（一次保存长期复用），运行期用 `fast_find_template(click: true)` 在内存完成 4× 金字塔 ZNCC 匹配，搭配 `fast_ocr_window` 与快捷键组合完成工作流。
4. **微信 4.x / 微信小程序（`Weixin` / `WeChatAppEx`）**：
   - `Weixin`：发信优先 `fast_wechat_send`；读界面走 `fast_snapshot`（中等自绘窗自动触发 `upscale2x`）；托盘唤醒用 `fast_tray(action: "click", name: "微信")`。
   - `WeChatAppEx`：尽管外壳标题栏会暴露少数按钮，`contentUiaCount` 检测会自动识别正文盲区并触发正文 OCR，无需手动反复重抓。
5. **雷电模拟器 / 安卓 App（LDPlayer / ADB）**：
   - 优先走 `fast_android`（`ld_list` 查实例 -> `ui_dump` 拿可点击 Android 节点中心坐标 -> `tap`/`swipe`/`text`），绕过桌面窗口截图识别。

## 3. `fast_run_steps` 跨生态步骤扩展

在保留基础窗口/UIA/OCR/色彩/剪贴板/文件/`if_*`/`repeat`/`retry`/`checkpoint_*` 的基础上，支持 7 个跨生态步骤 `op`：
- `find_template` / `wait_template`：图标模板定位、等待与点击（`templatePath`, `threshold`, `click`, `required`, `timeoutMs`）
- `cdp_eval` / `cdp_click` / `cdp_fill`：步骤流内直插 CDP Web DOM 操作（支持 `{{var}}` 与 `saveAs`）
- `com_call`：步骤流内直调 WPS/Office/CAD COM 成员
- `android_cmd`：步骤流内执行 Android `subAction`（`tap`/`swipe`/`text`/`ui_dump`/`shell`）

## 4. 源码与构建目录结构

- C# 源码目录：`src/`
- 零依赖一键构建脚本：`build.ps1`（自动生成 `Interop.UIAutomationCore.dll` 并编译生成 `fast-desktop-v6.exe`）
- 基准测试脚本与测试窗体：`bench/run-bench-v6.js`、`bench/TestApp.cs`、`bench/WpfTestApp.cs`
