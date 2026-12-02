using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace FastDesktop {
    internal static class Program {
        private static readonly JavaScriptSerializer Json = CreateSerializer();
        private static long _totalCalls = 0;
        private static long _totalCallMs = 0;

        private static JavaScriptSerializer CreateSerializer() {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            return s;
        }

        [MTAThread]
        public static int Main(string[] args) {
            try { Console.InputEncoding = new UTF8Encoding(false); } catch {}
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch {}
            Win32.InitDpi();
            Win32.EnableHighResTimer();
            OcrService.WarmupAsync();
            Thread uiaWarm = new Thread(delegate() {
                try { Uia3Service.EnsureInitialized(); } catch {}
            });
            uiaWarm.IsBackground = true;
            uiaWarm.Start();

            try {
                string line;
                while ((line = Console.In.ReadLine()) != null) {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Dictionary<string, object> req = null;
                    try {
                        req = Json.Deserialize<Dictionary<string, object>>(line);
                    } catch {
                        WriteJsonRpcError(null, -32700, "Parse error");
                        continue;
                    }
                    if (req == null) continue;

                    object idObj = null;
                    bool hasId = req.TryGetValue("id", out idObj) && idObj != null;
                    string method = StepRunner.GetString(req, "method");
                    object parmsObj = null;
                    req.TryGetValue("params", out parmsObj);
                    Dictionary<string, object> parms = parmsObj as Dictionary<string, object>;

                    try {
                        if (method == "initialize") {
                            if (hasId) {
                                Dictionary<string, object> serverInfo = new Dictionary<string, object>();
                                serverInfo["name"] = "fast-desktop";
                                serverInfo["version"] = "6.0.0";

                                Dictionary<string, object> caps = new Dictionary<string, object>();
                                caps["tools"] = new Dictionary<string, object>();

                                Dictionary<string, object> initRes = new Dictionary<string, object>();
                                initRes["protocolVersion"] = "2024-11-05";
                                initRes["capabilities"] = caps;
                                initRes["serverInfo"] = serverInfo;
                                WriteJsonRpcResult(idObj, initRes);
                            }
                        } else if (method == "notifications/initialized" || method == "notifications/cancelled") {
                            continue;
                        } else if (method == "ping") {
                            if (hasId) WriteJsonRpcResult(idObj, new Dictionary<string, object>());
                        } else if (method == "tools/list") {
                            if (hasId) {
                                Dictionary<string, object> listRes = new Dictionary<string, object>();
                                listRes["tools"] = BuildToolsList();
                                WriteJsonRpcResult(idObj, listRes);
                            }
                        } else if (method == "tools/call") {
                            string toolName = StepRunner.GetString(parms, "name");
                            object tArgsObj = null;
                            if (parms != null) parms.TryGetValue("arguments", out tArgsObj);
                            Dictionary<string, object> toolArgs = tArgsObj as Dictionary<string, object>;
                            if (toolArgs == null) toolArgs = new Dictionary<string, object>();

                            Stopwatch swCall = Stopwatch.StartNew();
                            Dictionary<string, object> toolOut = DispatchTool(toolName, toolArgs);
                            swCall.Stop();
                            _totalCalls++;
                            _totalCallMs += swCall.ElapsedMilliseconds;

                            bool ok = StepRunner.GetBool(toolOut, "ok", true);
                            if (hasId) WriteToolResult(idObj, toolOut, !ok);
                        } else {
                            if (hasId) WriteJsonRpcError(idObj, -32601, "Method not found: " + method);
                        }
                    } catch (Exception ex) {
                        if (hasId) {
                            Dictionary<string, object> errObj = new Dictionary<string, object>();
                            errObj["ok"] = false;
                            errObj["error"] = "EXCEPTION";
                            errObj["message"] = ex.Message;
                            WriteToolResult(idObj, errObj, true);
                        }
                    }
                }
            } finally {
                CdpBridge.CloseAll();
                Win32.SetKeepAwake(false);
                Win32.ReleaseCaptureCache();
                Win32.DisableHighResTimer();
            }
            return 0;
        }

        private static Dictionary<string, object> DispatchTool(string name, Dictionary<string, object> args) {
            if (name == "fast_list_windows") {
                string proc = StepRunner.GetString(args, "processName");
                bool incHidden = StepRunner.GetBool(args, "includeHidden", false);
                List<WindowInfo> wins = Win32.ListWindows(proc, incHidden);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["count"] = wins.Count;
                res["windows"] = wins;
                return res;
            }
            if (name == "fast_wake_window") {
                WindowInfo w = StepRunner.FindTargetWindow(args, true);
                int tw = StepRunner.GetInt(args, "width", 0);
                int th = StepRunner.GetInt(args, "height", 0);
                bool foreground = StepRunner.GetBool(args, "foreground", false);
                WakeResultInfo wk = foreground ? Win32.WakeWindow(w.hwnd, tw, th) : Win32.WakeWindowBackground(w.hwnd, tw, th);
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["hwnd"] = w.hwnd;
                res["title"] = w.title;
                res["processName"] = w.processName;
                res["origRect"] = wk.origRect;
                res["newRect"] = wk.newRect;
                res["focused"] = wk.focused;
                res["background"] = wk.background;
                res["stoleFocus"] = wk.stoleFocus;
                res["readyForBackground"] = wk.readyForBackground;
                return res;
            }
            if (name == "fast_launch") {
                string path = StepRunner.GetString(args, "path");
                if (string.IsNullOrWhiteSpace(path)) throw new Exception("Missing required parameter: path");
                string procArgs = StepRunner.GetString(args, "args");
                string cwd = StepRunner.GetString(args, "cwd");
                int waitMs = StepRunner.GetInt(args, "waitMs", 4000);
                bool waitReady = StepRunner.GetBool(args, "waitReady", true);
                bool background = StepRunner.GetBool(args, "background", true);
                long prevFg = Win32.GetForegroundHwnd();

                Stopwatch sw = Stopwatch.StartNew();
                ProcessStartInfo psi = new ProcessStartInfo(path);
                if (!string.IsNullOrEmpty(procArgs)) psi.Arguments = procArgs;
                if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
                psi.UseShellExecute = true;
                Process p = Process.Start(psi);

                long hwnd = 0;
                if (p != null && waitReady && waitMs > 0) {
                    try { p.WaitForInputIdle(Math.Min(waitMs, 1500)); } catch {}
                    while (sw.ElapsedMilliseconds < waitMs) {
                        p.Refresh();
                        if (p.MainWindowHandle != IntPtr.Zero) {
                            hwnd = p.MainWindowHandle.ToInt64();
                            break;
                        }
                        Thread.Sleep(6);
                    }
                }
                if (hwnd > 0 && background) {
                    Win32.PushBehindAndRestoreForeground(hwnd, prevFg);
                }
                sw.Stop();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["pid"] = p != null ? p.Id : 0;
                res["hwnd"] = hwnd;
                res["background"] = background;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }
            if (name == "fast_uia_tree") {
                long hwnd = StepRunner.ResolveHwndFast(args);
                int maxNodes = StepRunner.GetInt(args, "maxNodes", 120);
                bool interOnly = StepRunner.GetBool(args, "interactiveOnly", true);
                bool compact = StepRunner.GetBool(args, "compact", false);
                int maxDepth = StepRunner.GetInt(args, "maxDepth", 0);
                int timeBudgetMs = StepRunner.GetInt(args, "timeBudgetMs", 0);
                bool viewportOnly = StepRunner.GetBool(args, "viewportOnly", false);
                return Uia3Service.ReadTree(hwnd, maxNodes, interOnly, compact, maxDepth, timeBudgetMs, viewportOnly);
            }
            if (name == "fast_uia_action") {
                long hwnd = StepRunner.ResolveHwndFast(args);
                return Uia3Service.PerformAction(
                    hwnd,
                    StepRunner.GetString(args, "action"),
                    StepRunner.GetString(args, "name"),
                    StepRunner.GetString(args, "controlType"),
                    StepRunner.GetString(args, "automationId"),
                    StepRunner.GetString(args, "value"),
                    StepRunner.GetBool(args, "exact", false)
                );
            }
            if (name == "fast_ocr_window") {
                long hwnd = StepRunner.ResolveHwndFast(args);
                bool wake = StepRunner.GetBool(args, "wake", false);
                bool fgWake = StepRunner.GetBool(args, "foreground", false);
                IntPtr hwPtr = new IntPtr(hwnd);
                if (wake || !Win32.IsWindowVisible(hwPtr) || Win32.IsIconic(hwPtr)) {
                    if (fgWake) Win32.WakeWindow(hwnd, 0, 0);
                    else Win32.WakeWindowBackground(hwnd, 0, 0);
                    Thread.Sleep(35);
                }
                string lang = StepRunner.GetString(args, "lang") ?? "auto";
                string region = StepRunner.GetString(args, "region");
                string enhance = StepRunner.GetString(args, "enhance") ?? "auto";
                bool noCache = StepRunner.GetBool(args, "noCache", false);
                object roiObj = null;
                if (args != null) args.TryGetValue("roi", out roiObj);

                RectInfo r = Win32.GetRect(hwnd);
                int rx, ry, rw, rh;
                StepRunner.ResolveRoiPixels(r, region, roiObj, out rx, out ry, out rw, out rh);
                OcrResultInfo ocr = OcrService.RecognizeRoi(hwnd, rx, ry, rw, rh, lang, enhance, noCache);

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["hwnd"] = hwnd;
                res["region"] = roiObj != null ? "custom_roi" : (string.IsNullOrEmpty(region) ? "all" : region);
                res["enhanceUsed"] = ocr.enhanceUsed;
                res["scaleUsed"] = ocr.scaleUsed;
                res["avgLuma"] = ocr.avgLuma;
                res["cacheHit"] = ocr.cacheHit;
                res["captureSource"] = ocr.captureSource;
                res["windowRect"] = ocr.windowRect;
                res["lines"] = ocr.lines;
                res["captureMs"] = ocr.captureMs;
                res["ocrMs"] = ocr.ocrMs;
                res["elapsedMs"] = ocr.elapsedMs;
                return res;
            }
            if (name == "fast_smart_click" || name == "fast_ocr_click") {
                string targetText = StepRunner.GetString(args, "text");
                if (string.IsNullOrWhiteSpace(targetText)) throw new Exception("Missing required parameter: text");
                long hwnd = StepRunner.ResolveHwndFast(args);
                string inputMode = (StepRunner.GetString(args, "inputMode") ?? "background").ToLowerInvariant();
                IntPtr hwPtr = new IntPtr(hwnd);
                if (!Win32.IsWindowVisible(hwPtr) || Win32.IsIconic(hwPtr)) {
                    Win32.WakeWindowBackground(hwnd, 0, 0);
                    Thread.Sleep(30);
                }
                object roiObj = null;
                if (args != null) args.TryGetValue("roi", out roiObj);
                return StepRunner.SmartClick(
                    hwnd,
                    targetText,
                    StepRunner.GetString(args, "region"),
                    roiObj,
                    StepRunner.GetString(args, "lang"),
                    StepRunner.GetString(args, "enhance"),
                    StepRunner.GetBool(args, "noCache", false),
                    StepRunner.GetBool(args, "doubleClick", false),
                    StepRunner.GetBool(args, "rightClick", false),
                    inputMode
                );
            }
            if (name == "fast_input") {
                return HandleInput(args);
            }
            if (name == "fast_run_steps") {
                return StepRunner.RunSteps(args);
            }
            if (name == "fast_wechat_send") {
                return StepRunner.WeChatSend(args);
            }
            if (name == "fast_snapshot") {
                return StepRunner.Snapshot(args);
            }
            if (name == "fast_clipboard") {
                return HandleClipboard(args);
            }
            if (name == "fast_tray") {
                return HandleTray(args);
            }
            if (name == "fast_capture_template") {
                long hwnd = StepRunner.ResolveHwndFast(args);
                string savePath = StepRunner.GetString(args, "savePath");
                object roiObj = null;
                if (args != null) args.TryGetValue("roi", out roiObj);
                RectInfo r = Win32.GetRect(hwnd);
                int rx, ry, rw, rh;
                if (roiObj != null || !string.IsNullOrEmpty(StepRunner.GetString(args, "region"))) {
                    StepRunner.ResolveRoiPixels(r, StepRunner.GetString(args, "region"), roiObj, out rx, out ry, out rw, out rh);
                } else if (args.ContainsKey("rx") || args.ContainsKey("ry") || args.ContainsKey("width") || args.ContainsKey("height")) {
                    rx = Math.Max(0, StepRunner.GetInt(args, "rx", 0));
                    ry = Math.Max(0, StepRunner.GetInt(args, "ry", 0));
                    rw = Math.Max(4, StepRunner.GetInt(args, "width", Math.Max(4, r.width - rx)));
                    rh = Math.Max(4, StepRunner.GetInt(args, "height", Math.Max(4, r.height - ry)));
                } else {
                    rx = 0; ry = 0; rw = r.width; rh = r.height;
                }
                return TemplateService.CaptureTemplate(hwnd, rx, ry, rw, rh, savePath);
            }
            if (name == "fast_find_template") {
                long hwnd = StepRunner.ResolveHwndFast(args);
                bool wake = StepRunner.GetBool(args, "wake", false);
                bool fgWake = StepRunner.GetBool(args, "foreground", false);
                string inputMode = (StepRunner.GetString(args, "inputMode") ?? "background").ToLowerInvariant();
                if (wake) {
                    if (fgWake) Win32.WakeWindow(hwnd, 0, 0);
                    else Win32.WakeWindowBackground(hwnd, 0, 0);
                }
                object roiObj = null;
                if (args != null) args.TryGetValue("roi", out roiObj);
                RectInfo r = Win32.GetRect(hwnd);
                int rx, ry, rw, rh;
                StepRunner.ResolveRoiPixels(r, StepRunner.GetString(args, "region"), roiObj, out rx, out ry, out rw, out rh);
                double thr = 0.85;
                if (args.ContainsKey("threshold") && args["threshold"] != null) {
                    thr = Convert.ToDouble(args["threshold"], System.Globalization.CultureInfo.InvariantCulture);
                }
                return TemplateService.FindTemplate(
                    hwnd,
                    StepRunner.GetString(args, "templatePath") ?? StepRunner.GetString(args, "path"),
                    rx, ry, rw, rh, thr,
                    StepRunner.GetBool(args, "click", false),
                    StepRunner.GetBool(args, "doubleClick", false),
                    StepRunner.GetBool(args, "rightClick", false),
                    StepRunner.GetInt(args, "offsetX", 0),
                    StepRunner.GetInt(args, "offsetY", 0),
                    inputMode
                );
            }
            if (name == "fast_cdp") {
                return CdpBridge.HandleCdp(args);
            }
            if (name == "fast_com") {
                return ComBridge.HandleCom(args);
            }
            if (name == "fast_android") {
                return AndroidBridge.HandleAndroid(args);
            }
            if (name == "fast_system_health") {
                string act = (StepRunner.GetString(args, "action") ?? "status").ToLowerInvariant();
                if (act == "keep_awake") {
                    Win32.SetKeepAwake(true);
                } else if (act == "release_awake") {
                    Win32.SetKeepAwake(false);
                } else if (act == "gc") {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                } else if (act == "reset_caches") {
                    Uia3Service.ClearCache();
                    OcrService.ClearCache();
                    TemplateService.ClearCache();
                    CdpBridge.CloseAll();
                    Win32.ClearBufferPools();
                }
                return Win32.GetHealthSnapshot(_totalCalls, _totalCallMs);
            }

            Dictionary<string, object> unk = new Dictionary<string, object>();
            unk["ok"] = false;
            unk["error"] = "UNKNOWN_TOOL";
            unk["message"] = "Unknown tool: " + name;
            return unk;
        }

        private static Dictionary<string, object> HandleClipboard(Dictionary<string, object> args) {
            Stopwatch sw = Stopwatch.StartNew();
            string act = (StepRunner.GetString(args, "action") ?? "get").ToLowerInvariant();
            Dictionary<string, object> res = new Dictionary<string, object>();

            if (act == "get") {
                bool hasText;
                string txt;
                List<string> files;
                Win32.SafeGetClipboardAll(out hasText, out txt, out files);
                sw.Stop();
                res["ok"] = true;
                res["action"] = "get";
                res["hasText"] = hasText;
                if (txt != null) {
                    res["text"] = txt;
                    res["charLength"] = txt.Length;
                }
                if (files != null && files.Count > 0) res["files"] = files;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }
            if (act == "set") {
                string txt = StepRunner.GetString(args, "text");
                string fp = StepRunner.GetString(args, "filePath");
                if (!string.IsNullOrWhiteSpace(fp)) txt = File.ReadAllText(fp, Encoding.UTF8);
                bool ok = Win32.SafeSetClipboardText(txt ?? "");
                sw.Stop();
                res["ok"] = ok;
                res["action"] = "set";
                res["charLength"] = (txt ?? "").Length;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                if (!ok) res["error"] = "CLIPBOARD_SET_FAILED";
                return res;
            }
            if (act == "clear") {
                bool ok = Win32.ClearClipboard();
                sw.Stop();
                res["ok"] = ok;
                res["action"] = "clear";
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }
            if (act == "set_files") {
                object[] raw = StepRunner.GetArray(args, "paths");
                if (raw == null || raw.Length == 0) throw new Exception("Missing paths array for set_files");
                string[] ps = new string[raw.Length];
                for (int i = 0; i < raw.Length; i++) ps[i] = raw[i].ToString();
                bool ok = Win32.SetClipboardFiles(ps);
                sw.Stop();
                res["ok"] = ok;
                res["action"] = "set_files";
                res["fileCount"] = ps.Length;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                if (!ok) res["error"] = "CLIPBOARD_SET_FILES_FAILED";
                return res;
            }
            throw new Exception("Unsupported clipboard action: " + act);
        }

        private static Dictionary<string, object> HandleTray(Dictionary<string, object> args) {
            string act = (StepRunner.GetString(args, "action") ?? "list").ToLowerInvariant();
            if (act == "list") {
                Stopwatch sw = Stopwatch.StartNew();
                List<Dictionary<string, object>> icons = Uia3Service.ListTrayIcons(true);
                sw.Stop();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["count"] = icons.Count;
                res["icons"] = icons;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }
            if (act == "click") {
                return Uia3Service.ClickTrayIcon(
                    StepRunner.GetString(args, "name"),
                    StepRunner.GetBool(args, "doubleClick", false),
                    StepRunner.GetBool(args, "rightClick", false)
                );
            }
            if (act == "expand_overflow") {
                return Uia3Service.ClickTrayIcon("通知", false, false);
            }
            throw new Exception("Unsupported tray action: " + act);
        }

        private static Dictionary<string, object> HandleInput(Dictionary<string, object> args) {
            string action = (StepRunner.GetString(args, "action") ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(action)) throw new Exception("Missing required parameter: action");

            Stopwatch sw = Stopwatch.StartNew();
            bool hasTarget = args.ContainsKey("hwnd") || args.ContainsKey("processName") || args.ContainsKey("title");
            long hwnd = hasTarget ? StepRunner.ResolveHwndFast(args) : 0;
            string inputMode = (StepRunner.GetString(args, "inputMode") ?? (hasTarget ? "background" : "guarded_hardware")).ToLowerInvariant();
            bool restoreCursor = StepRunner.GetBool(args, "restoreCursor", true);
            int waitIdleMs = StepRunner.GetInt(args, "waitIdleMs", 1200);

            if (hwnd > 0) {
                IntPtr hPtr = new IntPtr(hwnd);
                if (!Win32.IsWindowVisible(hPtr) || Win32.IsIconic(hPtr)) {
                    Win32.WakeWindowBackground(hwnd, 0, 0);
                }
            }

            int x = StepRunner.GetInt(args, "x", (action == "scroll" || action == "paste" || action == "type_unicode" || action == "hotkey") ? -1 : 0);
            int y = StepRunner.GetInt(args, "y", (action == "scroll" || action == "paste" || action == "type_unicode" || action == "hotkey") ? -1 : 0);
            if (hwnd > 0 && (args.ContainsKey("rx") || args.ContainsKey("ry"))) {
                RectInfo rect = Win32.GetRect(hwnd);
                if (args.ContainsKey("rx")) x = rect.x + StepRunner.GetInt(args, "rx", 0);
                if (args.ContainsKey("ry")) y = rect.y + StepRunner.GetInt(args, "ry", 0);
            }

            string modeUsed = inputMode;
            bool stoleFocus = false;
            bool movedMouse = false;
            bool cursorRestored = false;
            bool focusRestored = false;
            string methodUsed = null;
            long childHwnd = 0;

            bool useBg = (hwnd > 0 && (inputMode == "background" || inputMode == "auto"));
            if (useBg) {
                modeUsed = "background";
                if (action == "click" || action == "double_click" || action == "right_click") {
                    string btn = action == "right_click" ? "right" : (StepRunner.GetString(args, "button") ?? "left");
                    int cnt = action == "double_click" ? 2 : StepRunner.GetInt(args, "count", 1);
                    Win32.BackgroundClickAt(hwnd, x, y, btn, cnt, out childHwnd);
                } else if (action == "move") {
                    Win32.BackgroundMove(hwnd, x, y);
                } else if (action == "drag") {
                    Win32.BackgroundDrag(hwnd, x, y, StepRunner.GetInt(args, "endX", 0), StepRunner.GetInt(args, "endY", 0), StepRunner.GetInt(args, "steps", 8));
                } else if (action == "scroll") {
                    Win32.BackgroundScroll(hwnd, x, y, StepRunner.GetInt(args, "delta", -360), StepRunner.GetBool(args, "horizontal", false));
                } else if (action == "type_unicode") {
                    Win32.BackgroundTypeUnicode(hwnd, StepRunner.GetString(args, "text") ?? "", x, y, out methodUsed);
                } else if (action == "paste") {
                    string txt = StepRunner.GetString(args, "text");
                    string fp = StepRunner.GetString(args, "filePath");
                    if (!string.IsNullOrWhiteSpace(fp)) txt = File.ReadAllText(fp, Encoding.UTF8);
                    Win32.BackgroundPaste(hwnd, txt ?? "", x, y, StepRunner.GetBool(args, "restoreClipboard", true), out methodUsed);
                } else if (action == "hotkey") {
                    Win32.BackgroundHotkey(hwnd, StepRunner.GetString(args, "combo"), StepRunner.GetBool(args, "force", false), x, y);
                } else {
                    throw new Exception("Unsupported fast_input action: " + action);
                }
            } else if (inputMode == "guarded_hardware") {
                modeUsed = "guarded_hardware";
                bool needFg = (hwnd > 0 && action != "scroll");
                Win32.RunGuardedHardware(hwnd, waitIdleMs, needFg, delegate() {
                    if (action == "click" || action == "double_click" || action == "right_click") {
                        string btn = action == "right_click" ? "right" : (StepRunner.GetString(args, "button") ?? "left");
                        int cnt = action == "double_click" ? 2 : StepRunner.GetInt(args, "count", 1);
                        Win32.ClickAt(x, y, btn, cnt, false);
                        movedMouse = true;
                    } else if (action == "move") {
                        Win32.MoveMouse(x, y);
                        movedMouse = true;
                    } else if (action == "drag") {
                        Win32.Drag(x, y, StepRunner.GetInt(args, "endX", 0), StepRunner.GetInt(args, "endY", 0), StepRunner.GetInt(args, "steps", 8));
                        movedMouse = true;
                    } else if (action == "scroll") {
                        Win32.Scroll(x, y, StepRunner.GetInt(args, "delta", -360), StepRunner.GetBool(args, "horizontal", false));
                        if (x >= 0 && y >= 0) movedMouse = true;
                    } else if (action == "type_unicode") {
                        Win32.TypeUnicode(StepRunner.GetString(args, "text") ?? "");
                    } else if (action == "paste") {
                        string txt = StepRunner.GetString(args, "text");
                        string fp = StepRunner.GetString(args, "filePath");
                        if (!string.IsNullOrWhiteSpace(fp)) txt = File.ReadAllText(fp, Encoding.UTF8);
                        bool restore = StepRunner.GetBool(args, "restoreClipboard", true);
                        bool hadOrig = false;
                        string orig = restore ? Win32.SafeGetClipboardText(out hadOrig) : null;
                        Win32.SafeSetClipboardText(txt ?? "");
                        Thread.Sleep(4);
                        Win32.SendCtrlV();
                        if (restore && hadOrig && orig != null) {
                            Thread.Sleep(15);
                            Win32.SafeSetClipboardText(orig);
                        }
                    } else if (action == "hotkey") {
                        Win32.SendHotkey(StepRunner.GetString(args, "combo"), StepRunner.GetBool(args, "force", false));
                    } else {
                        throw new Exception("Unsupported fast_input action: " + action);
                    }
                }, out cursorRestored, out focusRestored);
            } else {
                modeUsed = "hardware";
                if (hwnd > 0) {
                    WakeResultInfo wk = Win32.WakeWindow(hwnd, 0, 0);
                    stoleFocus = wk.stoleFocus;
                }
                if (action == "click" || action == "double_click" || action == "right_click") {
                    string btn = action == "right_click" ? "right" : (StepRunner.GetString(args, "button") ?? "left");
                    int cnt = action == "double_click" ? 2 : StepRunner.GetInt(args, "count", 1);
                    Win32.ClickAt(x, y, btn, cnt, restoreCursor);
                    movedMouse = true;
                    cursorRestored = restoreCursor;
                } else if (action == "move") {
                    Win32.MoveMouse(x, y);
                    movedMouse = true;
                } else if (action == "drag") {
                    Win32.Drag(x, y, StepRunner.GetInt(args, "endX", 0), StepRunner.GetInt(args, "endY", 0), StepRunner.GetInt(args, "steps", 8));
                    movedMouse = true;
                } else if (action == "scroll") {
                    Win32.Scroll(x, y, StepRunner.GetInt(args, "delta", -360), StepRunner.GetBool(args, "horizontal", false));
                    if (x >= 0 && y >= 0) movedMouse = true;
                } else if (action == "type_unicode") {
                    Win32.TypeUnicode(StepRunner.GetString(args, "text") ?? "");
                } else if (action == "paste") {
                    string txt = StepRunner.GetString(args, "text");
                    string fp = StepRunner.GetString(args, "filePath");
                    if (!string.IsNullOrWhiteSpace(fp)) txt = File.ReadAllText(fp, Encoding.UTF8);
                    bool restore = StepRunner.GetBool(args, "restoreClipboard", true);
                    bool hadOrig = false;
                    string orig = restore ? Win32.SafeGetClipboardText(out hadOrig) : null;
                    Win32.SafeSetClipboardText(txt ?? "");
                    Thread.Sleep(4);
                    Win32.SendCtrlV();
                    if (restore && hadOrig && orig != null) {
                        Thread.Sleep(15);
                        Win32.SafeSetClipboardText(orig);
                    }
                } else if (action == "hotkey") {
                    Win32.SendHotkey(StepRunner.GetString(args, "combo"), StepRunner.GetBool(args, "force", false));
                } else {
                    throw new Exception("Unsupported fast_input action: " + action);
                }
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["action"] = action;
            res["inputModeUsed"] = modeUsed;
            res["stoleFocus"] = stoleFocus;
            res["movedMouse"] = movedMouse;
            if (cursorRestored) res["cursorRestored"] = true;
            if (focusRestored) res["focusRestored"] = true;
            if (methodUsed != null) res["methodUsed"] = methodUsed;
            if (childHwnd != 0) res["targetChildHwnd"] = childHwnd;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        private static List<Dictionary<string, object>> BuildToolsList() {
            List<Dictionary<string, object>> tools = new List<Dictionary<string, object>>();

            tools.Add(MakeTool(
                "fast_list_windows",
                "List desktop top-level windows via Win32 EnumWindows + fast QueryFullProcessImageNameW cache.",
                new string[0],
                new Dictionary<string, object> {
                    { "processName", Prop("string", "Optional case-insensitive process name substring filter.") },
                    { "includeHidden", Prop("boolean", "Include invisible/minimized-to-tray window handles (default false).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_wake_window",
                "Restore/resize a window in background by default (SW_SHOWNOACTIVATE + HWND_BOTTOM, zero focus steal), or pass foreground=true to focus.",
                new string[0],
                new Dictionary<string, object> {
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title exact or substring match.") },
                    { "width", Prop("integer", "Optional target width in pixels.") },
                    { "height", Prop("integer", "Optional target height in pixels.") },
                    { "foreground", Prop("boolean", "Bring window to foreground and focus it (default false for background non-intrusive mode).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_launch",
                "Launch any desktop app, file, or URL (placed behind active foreground window by default) and wait rapidly for its main window handle.",
                new string[] { "path" },
                new Dictionary<string, object> {
                    { "path", Prop("string", "Executable path, command name, file path, or URL.") },
                    { "args", Prop("string", "Optional command line arguments.") },
                    { "cwd", Prop("string", "Optional working directory.") },
                    { "waitReady", Prop("boolean", "Wait until process exposes main window handle (default true).") },
                    { "waitMs", Prop("integer", "Maximum wait time in ms (default 4000).") },
                    { "background", Prop("boolean", "Push launched window behind and keep user foreground focus (default true).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_uia_tree",
                "Single-IPC UIA 3.0 control tree with automatic bounded BFS + viewport pruning for large Electron/Chromium DOMs.",
                new string[0],
                new Dictionary<string, object> {
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "maxNodes", Prop("integer", "Max elements returned (default 120).") },
                    { "interactiveOnly", Prop("boolean", "Only interactive/patterned controls (default true).") },
                    { "compact", Prop("boolean", "Omit verbose width/height/patterns fields (default false).") },
                    { "maxDepth", Prop("integer", "Optional BFS tree depth cap (auto 8 on Chromium/Electron).") },
                    { "timeBudgetMs", Prop("integer", "Optional scan time budget in ms (auto 180ms on Chromium/Electron).") },
                    { "viewportOnly", Prop("boolean", "Only collect elements inside window viewport bounds.") }
                }
            ));

            tools.Add(MakeTool(
                "fast_uia_action",
                "Act directly on native Win32 (SendMessageTimeoutW) or windowless WPF/Electron/UWP UIA 3.0 controls without moving mouse.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "UIA action to perform.", new string[] { "click", "invoke", "set_value", "get_value", "toggle", "select", "expand", "collapse", "focus" }) },
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "name", Prop("string", "Control accessible name.") },
                    { "controlType", Prop("string", "Short ControlType name (Button, Edit, CheckBox, ListItem, etc).") },
                    { "automationId", Prop("string", "AutomationId.") },
                    { "value", Prop("string", "Value string for set_value.") },
                    { "exact", Prop("boolean", "Require exact name match (default false).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_ocr_window",
                "Zero-alloc GDI DIBSection + unsafe bilinear WinRT OCR with custom [rx,ry,rw,rh] ROI, PrintWindow(2) occluded capture, and frame-hash cache.",
                new string[0],
                new Dictionary<string, object> {
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "lang", PropEnum("string", "OCR language (default \"auto\").", new string[] { "auto", "zh-Hant-TW", "zh-Hans-CN" }) },
                    { "region", PropEnum("string", "Preset ROI region (default \"all\").", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region in 0..1 range.") },
                    { "enhance", PropEnum("string", "Image enhancement mode (default \"auto\").", new string[] { "auto", "none", "upscale2x", "invert", "invert_upscale2x" }) },
                    { "noCache", Prop("boolean", "Bypass FNV-1a frame-hash OCR cache (default false).") },
                    { "wake", Prop("boolean", "Restore window in background before capturing (default false).") },
                    { "foreground", Prop("boolean", "Bring window to foreground when waking (default false).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_smart_click",
                "Zero-mouse-steal hybrid click: UIA 3.0 invoke first, auto fallback to PrintWindow(2) WinRT ROI OCR + background PostMessage click.",
                new string[] { "text" },
                new Dictionary<string, object> {
                    { "text", Prop("string", "Target control name or visible text.") },
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "region", PropEnum("string", "Preset ROI region filter (default \"all\").", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region in 0..1 range.") },
                    { "enhance", PropEnum("string", "OCR enhancement mode (default \"auto\").", new string[] { "auto", "none", "upscale2x", "invert", "invert_upscale2x" }) },
                    { "noCache", Prop("boolean", "Bypass OCR frame-hash cache (default false).") },
                    { "doubleClick", Prop("boolean", "Double-click instead of single click.") },
                    { "rightClick", Prop("boolean", "Right-click instead of left click.") },
                    { "lang", PropEnum("string", "OCR language (default \"auto\").", new string[] { "auto", "zh-Hant-TW", "zh-Hans-CN" }) },
                    { "inputMode", PropEnum("string", "Click delivery mode (default \"background\").", new string[] { "background", "auto", "guarded_hardware", "hardware" }) }
                }
            ));

            tools.Add(MakeTool(
                "fast_ocr_click",
                "Alias of fast_smart_click for backward compatibility.",
                new string[] { "text" },
                new Dictionary<string, object> {
                    { "text", Prop("string", "Target visible text to match and click.") },
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "region", PropEnum("string", "Preset ROI region filter (default \"all\").", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region in 0..1 range.") },
                    { "enhance", PropEnum("string", "OCR enhancement mode (default \"auto\").", new string[] { "auto", "none", "upscale2x", "invert", "invert_upscale2x" }) },
                    { "noCache", Prop("boolean", "Bypass OCR frame-hash cache (default false).") },
                    { "doubleClick", Prop("boolean", "Double-click instead of single click.") },
                    { "rightClick", Prop("boolean", "Right-click instead of left click.") },
                    { "lang", PropEnum("string", "OCR language (default \"auto\").", new string[] { "auto", "zh-Hant-TW", "zh-Hans-CN" }) },
                    { "inputMode", PropEnum("string", "Click delivery mode (default \"background\").", new string[] { "background", "auto", "guarded_hardware", "hardware" }) }
                }
            ));

            tools.Add(MakeTool(
                "fast_input",
                "Background-first desktop input (click, double_click, right_click, move, drag, scroll, type_unicode, paste, hotkey) with zero cursor/focus steal when target window is specified, plus guarded hardware fallback.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "Input action.", new string[] { "click", "double_click", "right_click", "move", "drag", "scroll", "type_unicode", "paste", "hotkey" }) },
                    { "hwnd", Prop("integer", "Target window handle (enables zero-steal background delivery).") },
                    { "processName", Prop("string", "Target process name substring.") },
                    { "title", Prop("string", "Target window title match.") },
                    { "inputMode", PropEnum("string", "Delivery mode: background (default when window given), guarded_hardware (idle-wait + restore cursor/focus), or hardware.", new string[] { "background", "auto", "guarded_hardware", "hardware" }) },
                    { "restoreCursor", Prop("boolean", "Restore physical cursor position after hardware click (default true).") },
                    { "waitIdleMs", Prop("integer", "Max ms to wait for user mouse idle in guarded_hardware mode (default 1200).") },
                    { "x", Prop("integer", "Screen X coordinate.") },
                    { "y", Prop("integer", "Screen Y coordinate.") },
                    { "rx", Prop("integer", "Window-relative X offset when hwnd/title/processName is given.") },
                    { "ry", Prop("integer", "Window-relative Y offset when hwnd/title/processName is given.") },
                    { "endX", Prop("integer", "Drag end X.") },
                    { "endY", Prop("integer", "Drag end Y.") },
                    { "steps", Prop("integer", "Drag interpolation steps (default 8).") },
                    { "delta", Prop("integer", "Scroll wheel delta (negative=down, default -360).") },
                    { "horizontal", Prop("boolean", "Horizontal wheel scroll.") },
                    { "button", PropEnum("string", "Mouse button.", new string[] { "left", "right", "middle" }) },
                    { "count", Prop("integer", "Click count (1-3).") },
                    { "text", Prop("string", "Text for type_unicode or paste.") },
                    { "filePath", Prop("string", "Optional UTF-8 file path for paste.") },
                    { "restoreClipboard", Prop("boolean", "Restore previous clipboard text after paste (default true).") },
                    { "combo", Prop("string", "Key combination (e.g. \"ctrl+s\", \"alt+tab\", \"enter\").") },
                    { "force", Prop("boolean", "Allow blocked system hotkeys.") }
                }
            ));

            tools.Add(MakeTool(
                "fast_run_steps",
                "Run up to 256 cross-app desktop workflow steps in 1 MCP call (background zero-mouse-steal by default) with saveAs/{{var}}, if_text/if_uia, repeat, retry, color/pixel waits, clipboard, tray, and JSON checkpoints.",
                new string[] { "steps" },
                new Dictionary<string, object> {
                    { "hwnd", Prop("integer", "Optional initial target window handle.") },
                    { "steps", PropArray("Ordered list of step objects.") },
                    { "vars", PropObject("Optional initial string variables dictionary for {{var}} interpolation.") },
                    { "stopOnError", Prop("boolean", "Halt immediately on first error (default true).") },
                    { "preserveClipboard", Prop("boolean", "Restore user clipboard on exit (default true).") },
                    { "keepAwake", Prop("boolean", "Enable periodic keep-awake timer during batch.") },
                    { "compact", Prop("boolean", "Omit per-step trace array to minimize tokens in 8h runs (default false).") },
                    { "maxTotalMs", Prop("integer", "Wall-clock safety budget in ms (default 120000).") },
                    { "inputMode", PropEnum("string", "Default step input mode (default \"background\").", new string[] { "background", "auto", "guarded_hardware", "hardware" }) },
                    { "waitIdleMs", Prop("integer", "Max ms to wait for user mouse idle in guarded_hardware steps (default 1200).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_wechat_send",
                "WeChat 4.x atomic sender v6: background wake + background click/paste first, with guarded hardware fallback (cursor/focus restore), header ROI check, and verify OCR.",
                new string[] { "target" },
                new Dictionary<string, object> {
                    { "target", Prop("string", "Exact chat recipient name (e.g. \"檔案傳輸\" or \"文件传输助手\").") },
                    { "text", Prop("string", "Full message text to send (optional when filePath is provided).") },
                    { "filePath", Prop("string", "Optional UTF-8 file path whose content will be sent directly.") },
                    { "restoreWindow", Prop("boolean", "Restore original window bounds after sending if expanded (default true).") },
                    { "dryRun", Prop("boolean", "Verify wakeup, switch, and header match without sending (default false).") },
                    { "verify", Prop("boolean", "Run post-send in-memory ROI OCR verification (default true).") },
                    { "inputMode", PropEnum("string", "Input delivery mode (default \"auto\").", new string[] { "auto", "background", "guarded_hardware", "hardware" }) }
                }
            ));

            tools.Add(MakeTool(
                "fast_system_health",
                "Monitor GDI/USER handles, memory, GC, UIA/OCR cache stats, user idle time, keep-awake heartbeat, or reset caches.",
                new string[0],
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "Health or power action (default \"status\").", new string[] { "status", "keep_awake", "release_awake", "gc", "reset_caches" }) }
                }
            ));

            tools.Add(MakeTool(
                "fast_snapshot",
                "One-turn hybrid perception: bounded Electron/UIA 3.0 elements + smart content-blind OCR fallback.",
                new string[0],
                new Dictionary<string, object> {
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "includeOcr", Prop("boolean", "Force OCR readout alongside UIA tree (default false).") },
                    { "ocrFallbackMinNodes", Prop("integer", "Auto-run OCR when content UIA nodes < threshold (default 2).") },
                    { "maxNodes", Prop("integer", "Max UIA elements (default 80).") },
                    { "interactiveOnly", Prop("boolean", "Only interactive UIA controls (default true).") },
                    { "compact", Prop("boolean", "Compact element fields (default true).") },
                    { "maxDepth", Prop("integer", "Optional UIA BFS max depth.") },
                    { "timeBudgetMs", Prop("integer", "Optional UIA scan budget in ms.") },
                    { "viewportOnly", Prop("boolean", "Skip offscreen UIA nodes.") },
                    { "region", PropEnum("string", "Preset OCR region if OCR runs.", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region for OCR.") },
                    { "lang", PropEnum("string", "OCR language (default \"auto\").", new string[] { "auto", "zh-Hant-TW", "zh-Hans-CN" }) },
                    { "enhance", PropEnum("string", "OCR enhancement (default \"auto\").", new string[] { "auto", "none", "upscale2x", "invert", "invert_upscale2x" }) },
                    { "noCache", Prop("boolean", "Bypass OCR cache.") }
                }
            ));

            tools.Add(MakeTool(
                "fast_clipboard",
                "Direct Win32 clipboard operations (<0.5ms from MTAThread): get/set/clear UTF-16 text or set_files CF_HDROP paths.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "Clipboard operation.", new string[] { "get", "set", "clear", "set_files" }) },
                    { "text", Prop("string", "Text for set.") },
                    { "filePath", Prop("string", "Optional UTF-8 file path to read and place on clipboard.") },
                    { "paths", PropStrArray("File paths array for set_files (CF_HDROP).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_tray",
                "Enumerate or click Windows notification area / overflow tray icons via UIA 3.0 to wake tray-minimized apps safely.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "Tray action.", new string[] { "list", "click", "expand_overflow" }) },
                    { "name", Prop("string", "Substring of tray icon tooltip/name to click.") },
                    { "doubleClick", Prop("boolean", "Double-click icon.") },
                    { "rightClick", Prop("boolean", "Right-click icon.") }
                }
            ));

            tools.Add(MakeTool(
                "fast_capture_template",
                "Crop a pixel icon/button snippet from any window DIBSection directly to PNG for reusable template matching.",
                new string[] { "savePath" },
                new Dictionary<string, object> {
                    { "savePath", Prop("string", "Destination .png file path.") },
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "rx", Prop("integer", "Window-relative X pixel offset.") },
                    { "ry", Prop("integer", "Window-relative Y pixel offset.") },
                    { "width", Prop("integer", "Crop width in pixels.") },
                    { "height", Prop("integer", "Crop height in pixels.") },
                    { "region", PropEnum("string", "Preset ROI region.", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region in 0..1 range.") }
                }
            ));

            tools.Add(MakeTool(
                "fast_find_template",
                "Pure in-memory 2-level coarse-to-fine unsafe ZNCC/SAD icon template matcher & optional clicker (~10-20ms) for icon-only UIs.",
                new string[] { "templatePath" },
                new Dictionary<string, object> {
                    { "templatePath", Prop("string", "Path to saved PNG template image.") },
                    { "hwnd", Prop("integer", "Exact window handle.") },
                    { "processName", Prop("string", "Process name substring.") },
                    { "title", Prop("string", "Window title match.") },
                    { "region", PropEnum("string", "Preset ROI region.", new string[] { "all", "left", "right", "top", "bottom" }) },
                    { "roi", PropNumArray("Optional normalized [rx, ry, rw, rh] region in 0..1 range.") },
                    { "threshold", Prop("number", "Minimum similarity score 0..1 (default 0.85).") },
                    { "click", Prop("boolean", "Click center of matched template (default false).") },
                    { "doubleClick", Prop("boolean", "Double-click matched template.") },
                    { "rightClick", Prop("boolean", "Right-click matched template.") },
                    { "offsetX", Prop("integer", "Optional click X offset from center.") },
                    { "offsetY", Prop("integer", "Optional click Y offset from center.") },
                    { "wake", Prop("boolean", "Wake window before capturing (default false).") },
                    { "foreground", Prop("boolean", "Bring window to foreground when waking (default false).") },
                    { "inputMode", PropEnum("string", "Click delivery mode when click=true (default \"background\").", new string[] { "background", "guarded_hardware", "hardware" }) }
                }
            ));

            tools.Add(MakeTool(
                "fast_cdp",
                "Zero-dep .NET WebSocket Chrome DevTools Protocol bridge for Chrome/Edge/Electron/WebView2 apps launched with --remote-debugging-port.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "CDP action.", new string[] { "discover", "eval", "dom_query", "dom_click", "dom_fill", "navigate" }) },
                    { "wsUrl", Prop("string", "Direct webSocketDebuggerUrl.") },
                    { "port", Prop("integer", "Local debugging port (default 9222).") },
                    { "ports", PropNumArray("Ports array for discover.") },
                    { "discoverTimeoutMs", Prop("integer", "Per-port probe timeout in ms (default 120).") },
                    { "title", Prop("string", "Target page title filter.") },
                    { "urlContains", Prop("string", "Target URL substring filter.") },
                    { "expression", Prop("string", "JS expression for eval.") },
                    { "awaitPromise", Prop("boolean", "Await Promise in eval (default true).") },
                    { "selector", Prop("string", "CSS selector for dom_query/dom_click/dom_fill.") },
                    { "text", Prop("string", "Visible text fallback for dom_click or value for dom_fill.") },
                    { "value", Prop("string", "Input value for dom_fill.") },
                    { "url", Prop("string", "Target URL for navigate.") },
                    { "maxNodes", Prop("integer", "Max elements for dom_query (default 60).") },
                    { "timeoutMs", Prop("integer", "CDP command timeout in ms (default 5000).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_com",
                "Zero-GUI Windows COM/ActiveX automation bridge for WPS/Office/AutoCAD/SOLIDWORKS/Shell.Application.",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "COM action.", new string[] { "detect", "call" }) },
                    { "progIds", PropStrArray("Optional custom ProgID list for detect.") },
                    { "progId", Prop("string", "Target COM ProgID (e.g. KWPS.Application, AutoCAD.Application, Shell.Application).") },
                    { "path", Prop("string", "Dot-separated COM member path (e.g. Windows.Count or ActiveDocument.FullName).") },
                    { "invokeKind", PropEnum("string", "Member binding mode (default \"auto\").", new string[] { "auto", "get", "set", "method" }) },
                    { "args", PropStrArray("Positional arguments array for COM call.") },
                    { "value", Prop("string", "Value for invokeKind=set.") },
                    { "createIfNotRunning", Prop("boolean", "Create new COM instance via Activator if not already running (default false).") }
                }
            ));

            tools.Add(MakeTool(
                "fast_android",
                "Auto-discover and drive LDPlayer (ldconsole.exe) and Android ADB devices (ui_dump, tap, swipe, text, shell).",
                new string[] { "action" },
                new Dictionary<string, object> {
                    { "action", PropEnum("string", "Android/Emulator action.", new string[] { "status", "ld_list", "devices", "tap", "swipe", "text", "keyevent", "shell", "ui_dump" }) },
                    { "serial", Prop("string", "Optional ADB device serial.") },
                    { "x", Prop("integer", "Tap X or swipe start X.") },
                    { "y", Prop("integer", "Tap Y or swipe start Y.") },
                    { "x1", Prop("integer", "Swipe start X.") },
                    { "y1", Prop("integer", "Swipe start Y.") },
                    { "x2", Prop("integer", "Swipe end X.") },
                    { "y2", Prop("integer", "Swipe end Y.") },
                    { "durationMs", Prop("integer", "Swipe duration in ms.") },
                    { "text", Prop("string", "Text for ADB input text.") },
                    { "keycode", Prop("string", "Android keycode (e.g. 4=BACK, 3=HOME).") },
                    { "command", Prop("string", "Shell command for action=shell.") },
                    { "refresh", Prop("boolean", "Force re-probe ldconsole/adb paths.") },
                    { "startAdb", Prop("boolean", "Allow status action to cold-start adb daemon if not running.") },
                    { "timeoutMs", Prop("integer", "Command timeout in ms (default 4000).") }
                }
            ));

            return tools;
        }

        private static Dictionary<string, object> Prop(string type, string desc) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = type;
            d["description"] = desc;
            return d;
        }

        private static Dictionary<string, object> PropObject(string desc) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = "object";
            d["description"] = desc;
            return d;
        }

        private static Dictionary<string, object> PropArray(string desc) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = "array";
            d["description"] = desc;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "object";
            d["items"] = item;
            return d;
        }

        private static Dictionary<string, object> PropNumArray(string desc) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = "array";
            d["description"] = desc;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "number";
            d["items"] = item;
            return d;
        }

        private static Dictionary<string, object> PropStrArray(string desc) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = "array";
            d["description"] = desc;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "string";
            d["items"] = item;
            return d;
        }

        private static Dictionary<string, object> PropEnum(string type, string desc, string[] vals) {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["type"] = type;
            d["description"] = desc;
            d["enum"] = vals;
            return d;
        }

        private static Dictionary<string, object> MakeTool(string name, string desc, string[] req, Dictionary<string, object> props) {
            Dictionary<string, object> schema = new Dictionary<string, object>();
            schema["type"] = "object";
            schema["properties"] = props;
            schema["additionalProperties"] = false;
            if (req != null && req.Length > 0) schema["required"] = req;

            Dictionary<string, object> t = new Dictionary<string, object>();
            t["name"] = name;
            t["description"] = desc;
            t["inputSchema"] = schema;
            return t;
        }

        private static void WriteJsonRpcResult(object id, object result) {
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["jsonrpc"] = "2.0";
            resp["id"] = id;
            resp["result"] = result;
            Console.Out.WriteLine(Json.Serialize(resp));
            Console.Out.Flush();
        }

        private static void WriteJsonRpcError(object id, int code, string message) {
            Dictionary<string, object> err = new Dictionary<string, object>();
            err["code"] = code;
            err["message"] = message;
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["jsonrpc"] = "2.0";
            resp["id"] = id;
            resp["error"] = err;
            Console.Out.WriteLine(Json.Serialize(resp));
            Console.Out.Flush();
        }

        private static void WriteToolResult(object id, object data, bool isError) {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "text";
            item["text"] = Json.Serialize(data);

            Dictionary<string, object> res = new Dictionary<string, object>();
            res["content"] = new object[] { item };
            res["isError"] = isError;
            WriteJsonRpcResult(id, res);
        }
    }
}
