using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace FastDesktop {
    internal static class StepRunner {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static string NormalizeMatch(string s) {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (!char.IsWhiteSpace(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static bool IsTargetMatch(string text, string target) {
            string normLine = NormalizeMatch(text);
            string normTarget = NormalizeMatch(target);
            if (normLine.Length == 0 || normTarget.Length == 0) return false;
            if (normLine.IndexOf(normTarget, StringComparison.Ordinal) >= 0) return true;

            if (normTarget.IndexOf("文件传输", StringComparison.Ordinal) >= 0 ||
                normTarget.IndexOf("檔案傳輸", StringComparison.Ordinal) >= 0 ||
                normTarget.IndexOf("文件傳輸", StringComparison.Ordinal) >= 0) {
                string[] aliases = new string[] {
                    "檔案傳輸", "文件传输助手", "文件传输", "檔傳輸", "檔輸", "檔案傳", "文件傳輸"
                };
                for (int i = 0; i < aliases.Length; i++) {
                    if (normLine.IndexOf(aliases[i], StringComparison.Ordinal) >= 0) return true;
                }
            }
            return false;
        }

        public static OcrLineInfo FindFirstMatch(List<OcrLineInfo> lines, string target) {
            if (lines == null) return null;
            for (int i = 0; i < lines.Count; i++) {
                if (IsTargetMatch(lines[i].text, target)) return lines[i];
            }
            return null;
        }

        public static string JoinLines(List<OcrLineInfo> lines) {
            if (lines == null || lines.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++) {
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i].text);
            }
            return sb.ToString();
        }

        public static void ResolveRoiPixels(RectInfo r, string region, object roiObj, out int rx, out int ry, out int rw, out int rh) {
            object[] arr = ToObjArray(roiObj);
            if (arr != null && arr.Length == 4) {
                double nx = Convert.ToDouble(arr[0], CultureInfo.InvariantCulture);
                double ny = Convert.ToDouble(arr[1], CultureInfo.InvariantCulture);
                double nw = Convert.ToDouble(arr[2], CultureInfo.InvariantCulture);
                double nh = Convert.ToDouble(arr[3], CultureInfo.InvariantCulture);
                rx = Math.Max(0, Math.Min(r.width - 1, (int)Math.Round(nx * r.width)));
                ry = Math.Max(0, Math.Min(r.height - 1, (int)Math.Round(ny * r.height)));
                rw = Math.Max(8, Math.Min(r.width - rx, (int)Math.Round(nw * r.width)));
                rh = Math.Max(8, Math.Min(r.height - ry, (int)Math.Round(nh * r.height)));
                return;
            }
            rx = 0; ry = 0; rw = r.width; rh = r.height;
            string reg = string.IsNullOrEmpty(region) ? "all" : region.ToLowerInvariant();
            if (reg == "left") {
                rw = (int)(r.width * 0.45);
            } else if (reg == "right") {
                rx = (int)(r.width * 0.45);
                rw = r.width - rx;
            } else if (reg == "top") {
                rh = (int)(r.height * 0.35);
            } else if (reg == "bottom") {
                ry = (int)(r.height * 0.65);
                rh = r.height - ry;
            }
        }

        public static long ResolveHwndFast(Dictionary<string, object> args) {
            long hwnd = GetLong(args, "hwnd", 0);
            if (hwnd > 0) {
                if (Win32.IsWindow(new IntPtr(hwnd))) return hwnd;
                throw new Exception("Window hwnd=" + hwnd + " not found");
            }
            return FindTargetWindow(args, true).hwnd;
        }

        public static WindowInfo FindTargetWindow(Dictionary<string, object> args, bool includeHidden) {
            long hwnd = GetLong(args, "hwnd", 0);
            string proc = GetString(args, "processName");
            string title = GetString(args, "title");

            if (hwnd > 0) {
                WindowInfo direct = Win32.GetWindowInfoByHwnd(hwnd);
                if (direct != null) return direct;
                throw new Exception("Window hwnd=" + hwnd + " not found");
            }

            List<WindowInfo> wins = Win32.ListWindows(proc, includeHidden);
            if (!string.IsNullOrEmpty(title)) {
                for (int i = 0; i < wins.Count; i++) {
                    if (wins[i].title == title) return wins[i];
                }
                for (int i = 0; i < wins.Count; i++) {
                    if (!string.IsNullOrEmpty(wins[i].title) &&
                        wins[i].title.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0) {
                        return wins[i];
                    }
                }
            } else {
                for (int i = 0; i < wins.Count; i++) {
                    if (wins[i].visible && wins[i].width > 50 && wins[i].height > 50) return wins[i];
                }
                if (wins.Count > 0) return wins[0];
            }
            throw new Exception("No matching window found");
        }

        public static Dictionary<string, object> SmartClick(long hwnd, string text, string region, object roiObj, string lang, string enhance, bool noCache, bool dblClick, bool rightClick) {
            return SmartClick(hwnd, text, region, roiObj, lang, enhance, noCache, dblClick, rightClick, "background");
        }

        public static Dictionary<string, object> SmartClick(long hwnd, string text, string region, object roiObj, string lang, string enhance, bool noCache, bool dblClick, bool rightClick, string inputMode) {
            Stopwatch sw = Stopwatch.StartNew();
            string reg = string.IsNullOrEmpty(region) ? "all" : region.ToLowerInvariant();
            object[] roiArr = ToObjArray(roiObj);

            if (!dblClick && !rightClick && reg == "all" && roiArr == null) {
                if (Uia3Service.ElementExists(hwnd, text, null, null, false)) {
                    try {
                        Dictionary<string, object> uiaRes = Uia3Service.PerformAction(hwnd, "click", text, null, null, null, false);
                        if (GetBool(uiaRes, "ok", false)) {
                            uiaRes["method"] = "uia3";
                            uiaRes["inputModeUsed"] = "uia3";
                            uiaRes["stoleFocus"] = false;
                            uiaRes["movedMouse"] = false;
                            return uiaRes;
                        }
                    } catch {}
                }
            }

            string useLang = string.IsNullOrEmpty(lang) ? "auto" : lang;
            string useEnh = string.IsNullOrEmpty(enhance) ? "auto" : enhance;
            RectInfo r = Win32.GetRect(hwnd);
            int rx, ry, rw, rh;
            ResolveRoiPixels(r, reg, roiObj, out rx, out ry, out rw, out rh);

            OcrResultInfo ocr = OcrService.RecognizeRoi(hwnd, rx, ry, rw, rh, useLang, useEnh, noCache);
            OcrLineInfo hit = FindFirstMatch(ocr.lines, text);
            if (hit == null && useLang == "auto" && OcrService.HasHans()) {
                OcrResultInfo ocrHans = OcrService.RecognizeRoi(hwnd, rx, ry, rw, rh, "zh-Hans-CN", useEnh, noCache);
                hit = FindFirstMatch(ocrHans.lines, text);
            }

            if (hit == null) {
                Dictionary<string, object> miss = new Dictionary<string, object>();
                miss["ok"] = false;
                miss["error"] = "TARGET_NOT_FOUND";
                miss["method"] = "ocr";
                miss["target"] = text;
                miss["region"] = reg;
                miss["enhanceUsed"] = ocr.enhanceUsed;
                miss["lines"] = ocr.lines;
                miss["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return miss;
            }

            string mode = string.IsNullOrEmpty(inputMode) ? "background" : inputMode.ToLowerInvariant();
            string btn = rightClick ? "right" : "left";
            int cnt = dblClick ? 2 : 1;
            string modeUsed = "background";
            bool movedMouse = false;
            bool curRestored = false;
            bool fgRestored = false;
            long childHwnd = 0;

            if (mode == "guarded_hardware") {
                Win32.RunGuardedHardware(hwnd, 1200, true, delegate() {
                    Win32.ClickAt(hit.cx, hit.cy, btn, cnt, false);
                }, out curRestored, out fgRestored);
                modeUsed = "guarded_hardware";
                movedMouse = true;
            } else if (mode == "hardware") {
                Win32.ClickAt(hit.cx, hit.cy, btn, cnt, true);
                modeUsed = "hardware";
                movedMouse = true;
                curRestored = true;
            } else if (mode == "auto") {
                int vw0, vh0;
                string beforeHash = Win32.ComputeVisualHash(hwnd, out vw0, out vh0);
                Win32.BackgroundClickAt(hwnd, hit.cx, hit.cy, btn, cnt, out childHwnd);
                if (!WaitVisualChangeFast(hwnd, beforeHash, 80)) {
                    Win32.RunGuardedHardware(hwnd, 1200, true, delegate() {
                        Win32.ClickAt(hit.cx, hit.cy, btn, cnt, false);
                    }, out curRestored, out fgRestored);
                    modeUsed = "guarded_hardware";
                    movedMouse = true;
                } else {
                    modeUsed = "background";
                }
            } else {
                Win32.BackgroundClickAt(hwnd, hit.cx, hit.cy, btn, cnt, out childHwnd);
                modeUsed = "background";
            }
            sw.Stop();

            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["method"] = "ocr";
            res["inputModeUsed"] = modeUsed;
            res["stoleFocus"] = false;
            res["movedMouse"] = movedMouse;
            if (curRestored) res["cursorRestored"] = true;
            if (fgRestored) res["focusRestored"] = true;
            if (childHwnd != 0) res["targetChildHwnd"] = childHwnd;
            res["clickedText"] = hit.text;
            res["cx"] = hit.cx;
            res["cy"] = hit.cy;
            res["enhanceUsed"] = ocr.enhanceUsed;
            res["cacheHit"] = ocr.cacheHit;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        public static Dictionary<string, object> Snapshot(Dictionary<string, object> args) {
            Stopwatch sw = Stopwatch.StartNew();
            WindowInfo w = FindTargetWindow(args, true);
            bool includeOcr = GetBool(args, "includeOcr", false);
            int minNodes = GetInt(args, "ocrFallbackMinNodes", 2);
            int maxNodes = GetInt(args, "maxNodes", 80);
            bool interOnly = GetBool(args, "interactiveOnly", true);
            bool compact = GetBool(args, "compact", true);
            int maxDepth = GetInt(args, "maxDepth", 0);
            int timeBudgetMs = GetInt(args, "timeBudgetMs", 0);
            bool viewportOnly = GetBool(args, "viewportOnly", false);

            Dictionary<string, object> uiaTree = null;
            OcrResultInfo ocr = null;
            bool useOcr = includeOcr;
            string ocrReason = includeOcr ? "explicit" : "";
            int contentUiaCount = 0;

            object roiObj = null;
            if (args != null) args.TryGetValue("roi", out roiObj);
            string reqRegion = GetString(args, "region");

            if (includeOcr) {
                RectInfo r = new RectInfo();
                r.x = w.x; r.y = w.y; r.width = w.width; r.height = w.height;
                int rx, ry, rw, rh;
                ResolveRoiPixels(r, reqRegion, roiObj, out rx, out ry, out rw, out rh);
                string oLang = GetString(args, "lang") ?? "auto";
                string oEnh = GetString(args, "enhance") ?? "auto";
                bool oNoCache = GetBool(args, "noCache", false);
                Exception ocrErr = null;
                using (ManualResetEventSlim done = new ManualResetEventSlim(false)) {
                    Thread tOcr = new Thread(delegate() {
                        try {
                            ocr = OcrService.RecognizeRoi(w.hwnd, rx, ry, rw, rh, oLang, oEnh, oNoCache);
                        } catch (Exception ex) {
                            ocrErr = ex;
                        } finally {
                            done.Set();
                        }
                    });
                    tOcr.IsBackground = true;
                    tOcr.Start();
                    uiaTree = Uia3Service.ReadTree(w.hwnd, maxNodes, interOnly, compact, maxDepth, timeBudgetMs, viewportOnly);
                    done.Wait(3500);
                }
                if (ocrErr != null) throw ocrErr;
            } else {
                uiaTree = Uia3Service.ReadTree(w.hwnd, maxNodes, interOnly, compact, maxDepth, timeBudgetMs, viewportOnly);
            }

            int uiaCount = GetInt(uiaTree, "count", 0);
            int chromeCutY = w.y + Math.Min(64, Math.Max(40, w.height / 10));
            object elsObj = null;
            if (uiaTree != null && uiaTree.TryGetValue("elements", out elsObj) && elsObj is List<Dictionary<string, object>>) {
                List<Dictionary<string, object>> els = (List<Dictionary<string, object>>)elsObj;
                for (int i = 0; i < els.Count; i++) {
                    int cy = GetInt(els[i], "cy", 0);
                    if (cy > chromeCutY) contentUiaCount++;
                }
            }

            if (!includeOcr && (uiaCount < minNodes || contentUiaCount < minNodes)) {
                useOcr = true;
                bool contentBlind = (uiaCount >= minNodes && contentUiaCount < minNodes);
                ocrReason = contentBlind ? "content_blind_uia" : "sparse_uia";
                RectInfo r = new RectInfo();
                r.x = w.x; r.y = w.y; r.width = w.width; r.height = w.height;
                int rx, ry, rw, rh;
                if (contentBlind && roiObj == null && string.IsNullOrEmpty(reqRegion)) {
                    rx = 0;
                    ry = Math.Min(48, Math.Max(0, w.height / 12));
                    rw = w.width;
                    rh = Math.Max(16, w.height - ry);
                } else {
                    ResolveRoiPixels(r, reqRegion, roiObj, out rx, out ry, out rw, out rh);
                }
                ocr = OcrService.RecognizeRoi(
                    w.hwnd, rx, ry, rw, rh,
                    GetString(args, "lang") ?? "auto",
                    GetString(args, "enhance") ?? "auto",
                    GetBool(args, "noCache", false)
                );
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["hwnd"] = w.hwnd;
            res["title"] = w.title;
            res["processName"] = w.processName;
            res["className"] = w.className;
            res["visible"] = w.visible;
            res["minimized"] = w.minimized;
            res["isForeground"] = w.isForeground;
            res["rect"] = new Dictionary<string, object> {
                { "x", w.x }, { "y", w.y }, { "width", w.width }, { "height", w.height }
            };
            res["uiaScanMode"] = GetString(uiaTree, "scanMode") ?? "full_descendants";
            res["uiaCount"] = uiaCount;
            res["contentUiaCount"] = contentUiaCount;
            res["uiaElapsedMs"] = GetInt(uiaTree, "elapsedMs", 0);
            res["elements"] = uiaTree["elements"];
            res["ocrUsed"] = useOcr;
            if (useOcr) res["ocrReason"] = ocrReason;
            if (ocr != null) {
                res["ocrLines"] = ocr.lines;
                res["ocrEnhanceUsed"] = ocr.enhanceUsed;
                res["ocrCacheHit"] = ocr.cacheHit;
                res["ocrElapsedMs"] = ocr.elapsedMs;
            }
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        private static string Interpolate(string raw, Dictionary<string, string> vars) {
            if (string.IsNullOrEmpty(raw) || vars == null || vars.Count == 0 || raw.IndexOf("{{") < 0) return raw;
            return Regex.Replace(raw, "\\{\\{([A-Za-z0-9_.-]+)\\}\\}", delegate(Match m) {
                string k = m.Groups[1].Value;
                string v;
                return vars.TryGetValue(k, out v) ? (v ?? "") : m.Value;
            });
        }

        private static string GetStepStr(Dictionary<string, object> step, string key, Dictionary<string, string> vars) {
            return Interpolate(GetString(step, key), vars);
        }

        private static int AdaptiveSleepStep(int pollIdx) {
            if (pollIdx < 3) return 4;
            if (pollIdx < 8) return 8;
            if (pollIdx < 16) return 15;
            return 30;
        }

        private static void ParseHexOrRgb(Dictionary<string, object> step, out int tr, out int tg, out int tb) {
            string hex = GetString(step, "hex");
            if (!string.IsNullOrEmpty(hex)) {
                string h = hex.Trim().TrimStart('#');
                if (h.Length == 6) {
                    tr = int.Parse(h.Substring(0, 2), NumberStyles.HexNumber);
                    tg = int.Parse(h.Substring(2, 2), NumberStyles.HexNumber);
                    tb = int.Parse(h.Substring(4, 2), NumberStyles.HexNumber);
                    return;
                }
            }
            tr = GetInt(step, "r", 0);
            tg = GetInt(step, "g", 0);
            tb = GetInt(step, "b", 0);
        }

        private static void ResolveClickCoords(Dictionary<string, object> step, long curHwnd, out int x, out int y) {
            if (step.ContainsKey("x") && step.ContainsKey("y")) {
                x = GetInt(step, "x", 0);
                y = GetInt(step, "y", 0);
                return;
            }
            if (curHwnd <= 0) throw new Exception("rx/ry relative coordinates require an active hwnd");
            RectInfo r = Win32.GetRect(curHwnd);
            int rx = GetInt(step, "rx", r.width / 2);
            int ry = GetInt(step, "ry", r.height / 2);
            if (rx < 0) rx = r.width + rx;
            if (ry < 0) ry = r.height + ry;
            x = r.x + rx;
            y = r.y + ry;
        }

        public static Dictionary<string, object> RunSteps(Dictionary<string, object> args) {
            Stopwatch swTotal = Stopwatch.StartNew();
            object[] rawSteps = GetArray(args, "steps");
            if (rawSteps == null || rawSteps.Length == 0) throw new Exception("Missing non-empty steps array");
            if (rawSteps.Length > 256) throw new Exception("Max 256 top-level steps per fast_run_steps call");

            long curHwnd = GetLong(args, "hwnd", 0);
            bool stopOnError = GetBool(args, "stopOnError", true);
            bool preserveClipboard = GetBool(args, "preserveClipboard", true);
            bool keepAwake = GetBool(args, "keepAwake", false);
            bool compact = GetBool(args, "compact", false);
            int maxTotalMs = GetInt(args, "maxTotalMs", 120000);
            string batchInputMode = (GetString(args, "inputMode") ?? "background").ToLowerInvariant();
            int waitIdleMs = GetInt(args, "waitIdleMs", 1200);

            Dictionary<string, string> vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object varsObj = null;
            if (args != null && args.TryGetValue("vars", out varsObj) && varsObj is Dictionary<string, object>) {
                Dictionary<string, object> vd = (Dictionary<string, object>)varsObj;
                foreach (KeyValuePair<string, object> kv in vd) {
                    vars[kv.Key] = kv.Value != null ? kv.Value.ToString() : "";
                }
            }

            bool hadOrigClip = false;
            string origClip = null;
            if (preserveClipboard) {
                origClip = Win32.SafeGetClipboardText(out hadOrigClip);
            }
            if (keepAwake) {
                Win32.SetKeepAwake(true);
            }

            List<Dictionary<string, object>> trace = new List<Dictionary<string, object>>();
            bool allOk = true;
            string failedOp = null;
            string failError = null;
            object lastDetail = null;
            int stepCounter = 0;
            int stoleFocusCount = 0;
            int movedMouseCount = 0;

            try {
                allOk = ExecuteStepsBlock(
                    rawSteps, 0, ref curHwnd, swTotal, maxTotalMs, stopOnError,
                    vars, trace, ref stepCounter, ref failedOp, ref failError, ref lastDetail,
                    batchInputMode, waitIdleMs, ref stoleFocusCount, ref movedMouseCount
                );
            } finally {
                if (preserveClipboard && hadOrigClip && origClip != null) {
                    Win32.SafeSetClipboardText(origClip);
                }
            }

            swTotal.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = allOk;
            res["completedSteps"] = stepCounter;
            res["totalSteps"] = rawSteps.Length;
            res["inputMode"] = batchInputMode;
            res["stoleFocusCount"] = stoleFocusCount;
            res["movedMouseCount"] = movedMouseCount;
            if (curHwnd > 0) res["hwnd"] = curHwnd;
            if (vars.Count > 0) res["vars"] = vars;
            if (lastDetail != null) res["lastDetail"] = lastDetail;
            if (!allOk) {
                res["failedOp"] = failedOp;
                res["error"] = failError;
            }
            if (!compact) res["trace"] = trace;
            res["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
            return res;
        }

        private static bool ExecuteStepsBlock(
            object[] steps,
            int depth,
            ref long curHwnd,
            Stopwatch swTotal,
            int maxTotalMs,
            bool stopOnError,
            Dictionary<string, string> vars,
            List<Dictionary<string, object>> trace,
            ref int stepCounter,
            ref string failedOp,
            ref string failError,
            ref object lastDetail,
            string batchInputMode,
            int waitIdleMs,
            ref int stoleFocusCount,
            ref int movedMouseCount
        ) {
            if (depth > 6) throw new Exception("Control-flow nesting depth exceeded (max 6)");
            if (steps == null) return true;

            bool blockOk = true;
            for (int i = 0; i < steps.Length; i++) {
                if (swTotal.ElapsedMilliseconds > maxTotalMs) {
                    failedOp = "budget";
                    failError = "Exceeded maxTotalMs=" + maxTotalMs;
                    return false;
                }

                Dictionary<string, object> step = steps[i] as Dictionary<string, object>;
                if (step == null) throw new Exception("Step " + i + " is not an object");
                string op = GetString(step, "op");
                if (string.IsNullOrEmpty(op)) op = GetString(step, "action");
                if (string.IsNullOrEmpty(op)) throw new Exception("Step " + i + " missing op");

                Stopwatch swStep = Stopwatch.StartNew();
                Dictionary<string, object> stepLog = new Dictionary<string, object>();
                stepLog["idx"] = stepCounter;
                stepLog["op"] = op;
                stepCounter++;

                try {
                    object detail = null;
                    string savedVal = null;
                    string effMode = (GetString(step, "inputMode") ?? batchInputMode ?? "background").ToLowerInvariant();

                    if (op == "launch") {
                        string path = GetStepStr(step, "path", vars);
                        if (string.IsNullOrEmpty(path)) path = GetStepStr(step, "target", vars);
                        string procArgs = GetStepStr(step, "args", vars);
                        string cwd = GetStepStr(step, "cwd", vars);
                        bool bgLaunch = GetBool(step, "background", true);
                        long prevFg = Win32.GetForegroundHwnd();
                        ProcessStartInfo psi = new ProcessStartInfo(path);
                        if (!string.IsNullOrEmpty(procArgs)) psi.Arguments = procArgs;
                        if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
                        psi.UseShellExecute = true;
                        Process p = Process.Start(psi);
                        int waitMs = GetInt(step, "waitMs", 3000);
                        if (p != null && waitMs > 0) {
                            try { p.WaitForInputIdle(Math.Min(waitMs, 1500)); } catch {}
                            long deadline = swTotal.ElapsedMilliseconds + waitMs;
                            int poll = 0;
                            while (swTotal.ElapsedMilliseconds < deadline) {
                                p.Refresh();
                                if (p.MainWindowHandle != IntPtr.Zero) {
                                    curHwnd = p.MainWindowHandle.ToInt64();
                                    break;
                                }
                                Thread.Sleep(AdaptiveSleepStep(poll++));
                            }
                        }
                        if (curHwnd > 0 && bgLaunch) {
                            Win32.PushBehindAndRestoreForeground(curHwnd, prevFg);
                        }
                        savedVal = curHwnd.ToString();
                        detail = "pid=" + (p != null ? p.Id : 0) + ",hwnd=" + curHwnd + ",bg=" + bgLaunch;
                    } else if (op == "wake" || op == "focus") {
                        Dictionary<string, object> wArgs = new Dictionary<string, object>();
                        if (step.ContainsKey("hwnd")) wArgs["hwnd"] = step["hwnd"];
                        else if (curHwnd > 0 && !step.ContainsKey("processName") && !step.ContainsKey("title")) wArgs["hwnd"] = curHwnd;
                        if (step.ContainsKey("processName")) wArgs["processName"] = GetStepStr(step, "processName", vars);
                        if (step.ContainsKey("title")) wArgs["title"] = GetStepStr(step, "title", vars);
                        curHwnd = ResolveHwndFast(wArgs);
                        int tw = GetInt(step, "width", 0);
                        int th = GetInt(step, "height", 0);
                        bool fg = GetBool(step, "foreground", false) || effMode == "hardware";
                        WakeResultInfo wk = fg ? Win32.WakeWindow(curHwnd, tw, th) : Win32.WakeWindowBackground(curHwnd, tw, th);
                        if (wk.stoleFocus) stoleFocusCount++;
                        savedVal = curHwnd.ToString();
                        detail = "hwnd=" + curHwnd + ",bg=" + wk.background + ",focused=" + wk.focused;
                    } else if (op == "resize") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int w = GetInt(step, "width", 0);
                        int h = GetInt(step, "height", 0);
                        Win32.WakeWindowBackground(thwnd, w, h);
                        curHwnd = thwnd;
                        detail = w + "x" + h;
                    } else if (op == "move") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int mx = GetInt(step, "x", 0);
                        int my = GetInt(step, "y", 0);
                        Win32.MoveWindowTo(thwnd, mx, my);
                        detail = mx + "," + my;
                    } else if (op == "minimize") {
                        Win32.MinimizeWindow(GetLong(step, "hwnd", curHwnd));
                    } else if (op == "maximize") {
                        Win32.MaximizeWindow(GetLong(step, "hwnd", curHwnd));
                    } else if (op == "close") {
                        Win32.CloseWindow(GetLong(step, "hwnd", curHwnd));
                    } else if (op == "wait_window") {
                        string proc = GetStepStr(step, "processName", vars);
                        string title = GetStepStr(step, "title", vars);
                        int timeoutMs = GetInt(step, "timeoutMs", 5000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        WindowInfo found = null;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            try {
                                Dictionary<string, object> q = new Dictionary<string, object>();
                                if (!string.IsNullOrEmpty(proc)) q["processName"] = proc;
                                if (!string.IsNullOrEmpty(title)) q["title"] = title;
                                found = FindTargetWindow(q, false);
                                if (found != null && found.visible && found.width > 20) break;
                            } catch { found = null; }
                            Thread.Sleep(AdaptiveSleepStep(poll++));
                        }
                        if (found == null) throw new Exception("wait_window timeout");
                        curHwnd = found.hwnd;
                        savedVal = curHwnd.ToString();
                        detail = "hwnd=" + curHwnd;
                    } else if (op == "wait_window_gone") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int timeoutMs = GetInt(step, "timeoutMs", 5000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        bool gone = false;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            if (!Win32.IsWindow(new IntPtr(thwnd)) || !Win32.IsWindowVisible(new IntPtr(thwnd))) {
                                gone = true; break;
                            }
                            Thread.Sleep(AdaptiveSleepStep(poll++));
                        }
                        if (!gone) throw new Exception("wait_window_gone timeout hwnd=" + thwnd);
                        detail = "gone";
                    } else if (op == "wait_visual_change") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int timeoutMs = GetInt(step, "timeoutMs", 3000);
                        int w0, h0;
                        string hStart = Win32.ComputeVisualHash(thwnd, out w0, out h0);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        bool changed = false;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            Thread.Sleep(AdaptiveSleepStep(poll++));
                            string hNow = Win32.ComputeVisualHash(thwnd, out w0, out h0);
                            if (hNow != hStart) { changed = true; break; }
                        }
                        if (!changed) throw new Exception("wait_visual_change timeout");
                        detail = "changed";
                    } else if (op == "wait_text") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string text = GetStepStr(step, "text", vars);
                        string reg = GetString(step, "region");
                        string lang = GetString(step, "lang");
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        int timeoutMs = GetInt(step, "timeoutMs", 4000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        OcrLineInfo hit = null;
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        ResolveRoiPixels(r, reg, roiObj, out rx, out ry, out rw, out rh);
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            OcrResultInfo o = OcrService.RecognizeRoi(thwnd, rx, ry, rw, rh, lang ?? "auto", "auto", false);
                            hit = FindFirstMatch(o.lines, text);
                            if (hit != null) break;
                            Thread.Sleep(AdaptiveSleepStep(poll++) + 8);
                        }
                        if (hit == null) throw new Exception("wait_text timeout: " + text);
                        savedVal = hit.text;
                        detail = hit.text;
                    } else if (op == "wait_uia") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string name = GetStepStr(step, "name", vars);
                        string ct = GetString(step, "controlType");
                        string aid = GetStepStr(step, "automationId", vars);
                        int timeoutMs = GetInt(step, "timeoutMs", 4000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        bool ok = false;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            if (Uia3Service.ElementExists(thwnd, name, ct, aid, GetBool(step, "exact", false))) {
                                ok = true; break;
                            }
                            Thread.Sleep(AdaptiveSleepStep(poll++));
                        }
                        if (!ok) throw new Exception("wait_uia timeout");
                        detail = aid ?? name ?? "found";
                    } else if (op == "get_pixel") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        Dictionary<string, object> px = Win32.GetPixelColor(thwnd, GetInt(step, "rx", 0), GetInt(step, "ry", 0));
                        savedVal = px["hex"].ToString();
                        detail = px;
                    } else if (op == "wait_pixel") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int pxX = GetInt(step, "rx", 0);
                        int pxY = GetInt(step, "ry", 0);
                        int tr, tg, tb;
                        ParseHexOrRgb(step, out tr, out tg, out tb);
                        int tol = GetInt(step, "tolerance", 18);
                        bool onChange = GetBool(step, "changed", false);
                        string initHex = onChange ? Win32.GetPixelColor(thwnd, pxX, pxY)["hex"].ToString() : null;
                        int timeoutMs = GetInt(step, "timeoutMs", 3000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        Dictionary<string, object> curPx = null;
                        bool matched = false;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            curPx = Win32.GetPixelColor(thwnd, pxX, pxY);
                            if (onChange) {
                                if (curPx["hex"].ToString() != initHex) { matched = true; break; }
                            } else {
                                int cr = (int)curPx["r"], cg = (int)curPx["g"], cb = (int)curPx["b"];
                                if (Math.Abs(cr - tr) <= tol && Math.Abs(cg - tg) <= tol && Math.Abs(cb - tb) <= tol) {
                                    matched = true; break;
                                }
                            }
                            Thread.Sleep(AdaptiveSleepStep(poll++));
                        }
                        if (!matched) throw new Exception("wait_pixel timeout");
                        savedVal = curPx["hex"].ToString();
                        detail = curPx;
                    } else if (op == "find_color") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        int tr, tg, tb;
                        ParseHexOrRgb(step, out tr, out tg, out tb);
                        int tol = GetInt(step, "tolerance", 16);
                        int fx, fy;
                        if (!Win32.FindColorInRoi(thwnd, rx, ry, rw, rh, tr, tg, tb, tol, out fx, out fy)) {
                            throw new Exception("find_color not found");
                        }
                        if (GetBool(step, "click", false)) {
                            if (thwnd > 0 && effMode == "background") {
                                long dummyC;
                                Win32.BackgroundClickAt(thwnd, fx, fy, "left", 1, out dummyC);
                            } else if (effMode == "guarded_hardware") {
                                bool cR, fR;
                                Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                    Win32.ClickAt(fx, fy, "left", 1, false);
                                }, out cR, out fR);
                                movedMouseCount++;
                            } else {
                                Win32.ClickAt(fx, fy, "left", 1, true);
                                movedMouseCount++;
                            }
                        }
                        savedVal = fx + "," + fy;
                        detail = new Dictionary<string, object> { { "x", fx }, { "y", fy } };
                    } else if (op == "uia_click" || op == "uia_set_value" || op == "uia_get_value" ||
                               op == "uia_toggle" || op == "uia_select" || op == "uia_expand" || op == "uia_collapse") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string act = op.Substring(4);
                        string valStr = GetStepStr(step, "value", vars);
                        if (valStr == null) valStr = GetStepStr(step, "text", vars);
                        Dictionary<string, object> ur = Uia3Service.PerformAction(
                            thwnd, act,
                            GetStepStr(step, "name", vars),
                            GetString(step, "controlType"),
                            GetStepStr(step, "automationId", vars),
                            valStr,
                            GetBool(step, "exact", false)
                        );
                        if (!GetBool(ur, "ok", false)) throw new Exception(GetString(ur, "error") ?? "UIA failed");
                        savedVal = GetString(ur, "value") ?? GetString(ur, "elementName");
                        detail = ur;
                    } else if (op == "smart_click") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        Dictionary<string, object> sc = SmartClick(
                            thwnd,
                            GetStepStr(step, "text", vars),
                            GetString(step, "region"),
                            roiObj,
                            GetString(step, "lang"),
                            GetString(step, "enhance"),
                            GetBool(step, "noCache", false),
                            GetBool(step, "doubleClick", false),
                            GetBool(step, "rightClick", false),
                            effMode
                        );
                        if (!GetBool(sc, "ok", false)) throw new Exception(GetString(sc, "error") ?? "smart_click failed");
                        if (GetBool(sc, "stoleFocus", false)) stoleFocusCount++;
                        if (GetBool(sc, "movedMouse", false)) movedMouseCount++;
                        savedVal = GetString(sc, "clickedText") ?? "";
                        detail = sc;
                    } else if (op == "ocr_read") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        OcrResultInfo o = OcrService.RecognizeRoi(
                            thwnd, rx, ry, rw, rh,
                            GetString(step, "lang") ?? "auto",
                            GetString(step, "enhance") ?? "auto",
                            GetBool(step, "noCache", false)
                        );
                        savedVal = JoinLines(o.lines);
                        detail = o;
                    } else if (op == "assert_text") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string text = GetStepStr(step, "text", vars);
                        bool negate = GetBool(step, "negate", false);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        OcrResultInfo o = OcrService.RecognizeRoi(
                            thwnd, rx, ry, rw, rh,
                            GetString(step, "lang") ?? "auto",
                            GetString(step, "enhance") ?? "auto",
                            GetBool(step, "noCache", false)
                        );
                        OcrLineInfo hit = FindFirstMatch(o.lines, text);
                        if (!negate && hit == null) throw new Exception("assert_text failed (not found): " + text);
                        if (negate && hit != null) throw new Exception("assert_text failed (unexpectedly present): " + text);
                        savedVal = hit != null ? hit.text : "";
                        detail = hit != null ? hit.text : "(negate ok)";
                    } else if (op == "click" || op == "double_click" || op == "right_click") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int cx, cy;
                        ResolveClickCoords(step, thwnd, out cx, out cy);
                        string btn = op == "right_click" ? "right" : (GetString(step, "button") ?? "left");
                        int cnt = op == "double_click" ? 2 : GetInt(step, "count", 1);
                        if (thwnd > 0 && effMode == "background") {
                            long dummyC;
                            Win32.BackgroundClickAt(thwnd, cx, cy, btn, cnt, out dummyC);
                        } else if (effMode == "guarded_hardware" || (effMode == "auto" && thwnd > 0)) {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                Win32.ClickAt(cx, cy, btn, cnt, false);
                            }, out cR, out fR);
                            movedMouseCount++;
                        } else {
                            Win32.ClickAt(cx, cy, btn, cnt, GetBool(step, "restoreCursor", true));
                            movedMouseCount++;
                        }
                        detail = cx + "," + cy + " (" + effMode + ")";
                    } else if (op == "drag") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int x1 = GetInt(step, "x1", 0), y1 = GetInt(step, "y1", 0), x2 = GetInt(step, "x2", 0), y2 = GetInt(step, "y2", 0), st = GetInt(step, "steps", 8);
                        if (thwnd > 0 && effMode == "background") {
                            Win32.BackgroundDrag(thwnd, x1, y1, x2, y2, st);
                        } else if (effMode == "guarded_hardware") {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                Win32.Drag(x1, y1, x2, y2, st);
                            }, out cR, out fR);
                            movedMouseCount++;
                        } else {
                            Win32.Drag(x1, y1, x2, y2, st);
                            movedMouseCount++;
                        }
                    } else if (op == "scroll") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        int sx = GetInt(step, "x", -1), sy = GetInt(step, "y", -1), dlt = GetInt(step, "delta", -360);
                        bool hor = GetBool(step, "horizontal", false);
                        if (thwnd > 0 && effMode == "background") {
                            Win32.BackgroundScroll(thwnd, sx, sy, dlt, hor);
                        } else if (effMode == "guarded_hardware") {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, false, delegate() {
                                Win32.Scroll(sx, sy, dlt, hor);
                            }, out cR, out fR);
                            movedMouseCount++;
                        } else {
                            Win32.Scroll(sx, sy, dlt, hor);
                            movedMouseCount++;
                        }
                    } else if (op == "paste") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string txt = GetStepStr(step, "text", vars);
                        string fp = GetStepStr(step, "filePath", vars);
                        if (!string.IsNullOrWhiteSpace(fp)) txt = File.ReadAllText(fp, Encoding.UTF8);
                        if (thwnd > 0 && effMode == "background") {
                            string mUsed;
                            Win32.BackgroundPaste(thwnd, txt ?? "", GetInt(step, "x", -1), GetInt(step, "y", -1), GetBool(step, "restoreClipboard", true), out mUsed);
                            detail = "chars=" + (txt != null ? txt.Length : 0) + ",method=" + mUsed;
                        } else if (effMode == "guarded_hardware") {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                Win32.SafeSetClipboardText(txt ?? "");
                                Thread.Sleep(4);
                                Win32.SendCtrlV();
                            }, out cR, out fR);
                            detail = "chars=" + (txt != null ? txt.Length : 0) + ",method=guarded_paste";
                        } else {
                            Win32.SafeSetClipboardText(txt ?? "");
                            Thread.Sleep(4);
                            Win32.SendCtrlV();
                            detail = "chars=" + (txt != null ? txt.Length : 0);
                        }
                    } else if (op == "type_unicode") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string txt = GetStepStr(step, "text", vars) ?? "";
                        if (thwnd > 0 && effMode == "background") {
                            string mUsed;
                            Win32.BackgroundTypeUnicode(thwnd, txt, GetInt(step, "x", -1), GetInt(step, "y", -1), out mUsed);
                            detail = "chars=" + txt.Length + ",method=" + mUsed;
                        } else if (effMode == "guarded_hardware") {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                Win32.TypeUnicode(txt);
                            }, out cR, out fR);
                            detail = "chars=" + txt.Length + ",method=guarded_type";
                        } else {
                            Win32.TypeUnicode(txt);
                            detail = "chars=" + txt.Length;
                        }
                    } else if (op == "hotkey") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string combo = GetStepStr(step, "combo", vars);
                        bool frc = GetBool(step, "force", false);
                        if (thwnd > 0 && effMode == "background") {
                            Win32.BackgroundHotkey(thwnd, combo, frc, GetInt(step, "x", -1), GetInt(step, "y", -1));
                        } else if (effMode == "guarded_hardware") {
                            bool cR, fR;
                            Win32.RunGuardedHardware(thwnd, waitIdleMs, true, delegate() {
                                Win32.SendHotkey(combo, frc);
                            }, out cR, out fR);
                        } else {
                            Win32.SendHotkey(combo, frc);
                        }
                        detail = combo;
                    } else if (op == "clipboard_get") {
                        bool hasT;
                        string t = Win32.SafeGetClipboardText(out hasT);
                        savedVal = t ?? "";
                        detail = savedVal;
                    } else if (op == "clipboard_set") {
                        string t = GetStepStr(step, "text", vars) ?? "";
                        if (!Win32.SafeSetClipboardText(t)) throw new Exception("clipboard_set failed");
                        savedVal = t;
                        detail = "chars=" + t.Length;
                    } else if (op == "clipboard_clear") {
                        if (!Win32.ClearClipboard()) throw new Exception("clipboard_clear failed");
                        detail = "cleared";
                    } else if (op == "clipboard_set_files") {
                        object[] arr = GetArray(step, "paths");
                        if (arr == null || arr.Length == 0) throw new Exception("Missing paths for clipboard_set_files");
                        string[] ps = new string[arr.Length];
                        for (int k = 0; k < arr.Length; k++) ps[k] = Interpolate(arr[k].ToString(), vars);
                        if (!Win32.SetClipboardFiles(ps)) throw new Exception("clipboard_set_files failed");
                        detail = "files=" + ps.Length;
                    } else if (op == "read_file") {
                        string fp = GetStepStr(step, "path", vars) ?? GetStepStr(step, "filePath", vars);
                        string content = File.ReadAllText(fp, Encoding.UTF8);
                        savedVal = content;
                        detail = "chars=" + content.Length;
                    } else if (op == "write_file") {
                        string fp = GetStepStr(step, "path", vars) ?? GetStepStr(step, "filePath", vars);
                        string content = GetStepStr(step, "content", vars) ?? GetStepStr(step, "text", vars) ?? "";
                        string dir = Path.GetDirectoryName(fp);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(fp, content, new UTF8Encoding(false));
                        detail = fp;
                    } else if (op == "tray_click") {
                        Dictionary<string, object> trRes = Uia3Service.ClickTrayIcon(
                            GetStepStr(step, "name", vars),
                            GetBool(step, "doubleClick", false),
                            GetBool(step, "rightClick", false)
                        );
                        if (!GetBool(trRes, "ok", false)) throw new Exception(GetString(trRes, "error") ?? "tray_click failed");
                        detail = trRes;
                    } else if (op == "checkpoint_save") {
                        string fp = GetStepStr(step, "path", vars) ?? GetStepStr(step, "filePath", vars);
                        Dictionary<string, object> cp = new Dictionary<string, object>();
                        cp["savedAt"] = DateTime.UtcNow.ToString("o");
                        cp["hwnd"] = curHwnd;
                        cp["vars"] = vars;
                        string dir = Path.GetDirectoryName(fp);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(fp, Json.Serialize(cp), new UTF8Encoding(false));
                        detail = fp;
                    } else if (op == "checkpoint_load") {
                        string fp = GetStepStr(step, "path", vars) ?? GetStepStr(step, "filePath", vars);
                        Dictionary<string, object> cp = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                        if (cp != null) {
                            long loadedH = GetLong(cp, "hwnd", 0);
                            if (loadedH > 0 && Win32.IsWindow(new IntPtr(loadedH))) curHwnd = loadedH;
                            object vObj;
                            if (cp.TryGetValue("vars", out vObj) && vObj is Dictionary<string, object>) {
                                foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)vObj) {
                                    vars[kv.Key] = kv.Value != null ? kv.Value.ToString() : "";
                                }
                            }
                        }
                        detail = fp;
                    } else if (op == "if_text") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string text = GetStepStr(step, "text", vars);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        OcrResultInfo o = OcrService.RecognizeRoi(thwnd, rx, ry, rw, rh, GetString(step, "lang") ?? "auto", GetString(step, "enhance") ?? "auto", false);
                        bool condMet = FindFirstMatch(o.lines, text) != null;
                        object[] branch = condMet ? GetArray(step, "then") : GetArray(step, "else");
                        detail = condMet ? "then" : "else";
                        if (branch != null && branch.Length > 0) {
                            bool subOk = ExecuteStepsBlock(branch, depth + 1, ref curHwnd, swTotal, maxTotalMs, stopOnError, vars, trace, ref stepCounter, ref failedOp, ref failError, ref lastDetail, batchInputMode, waitIdleMs, ref stoleFocusCount, ref movedMouseCount);
                            if (!subOk && stopOnError) return false;
                        }
                    } else if (op == "if_uia") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        bool condMet = Uia3Service.ElementExists(
                            thwnd,
                            GetStepStr(step, "name", vars),
                            GetString(step, "controlType"),
                            GetStepStr(step, "automationId", vars),
                            GetBool(step, "exact", false)
                        );
                        object[] branch = condMet ? GetArray(step, "then") : GetArray(step, "else");
                        detail = condMet ? "then" : "else";
                        if (branch != null && branch.Length > 0) {
                            bool subOk = ExecuteStepsBlock(branch, depth + 1, ref curHwnd, swTotal, maxTotalMs, stopOnError, vars, trace, ref stepCounter, ref failedOp, ref failError, ref lastDetail, batchInputMode, waitIdleMs, ref stoleFocusCount, ref movedMouseCount);
                            if (!subOk && stopOnError) return false;
                        }
                    } else if (op == "repeat") {
                        int cnt = Math.Max(1, Math.Min(100, GetInt(step, "count", 1)));
                        object[] sub = GetArray(step, "steps");
                        string untilText = GetStepStr(step, "untilText", vars);
                        string untilUiaAid = GetStepStr(step, "untilUia", vars);
                        int ran = 0;
                        for (int it = 0; it < cnt; it++) {
                            vars["iter"] = it.ToString();
                            ran = it + 1;
                            if (sub != null && sub.Length > 0) {
                                bool subOk = ExecuteStepsBlock(sub, depth + 1, ref curHwnd, swTotal, maxTotalMs, stopOnError, vars, trace, ref stepCounter, ref failedOp, ref failError, ref lastDetail, batchInputMode, waitIdleMs, ref stoleFocusCount, ref movedMouseCount);
                                if (!subOk && stopOnError) return false;
                            }
                            if (!string.IsNullOrEmpty(untilUiaAid) && Uia3Service.ElementExists(curHwnd, null, null, untilUiaAid, false)) break;
                            if (!string.IsNullOrEmpty(untilText)) {
                                RectInfo r = Win32.GetRect(curHwnd);
                                OcrResultInfo o = OcrService.RecognizeRoi(curHwnd, 0, 0, r.width, r.height, "auto", "auto", false);
                                if (FindFirstMatch(o.lines, untilText) != null) break;
                            }
                        }
                        detail = "iters=" + ran;
                    } else if (op == "retry") {
                        int maxAtt = Math.Max(1, Math.Min(10, GetInt(step, "maxAttempts", 3)));
                        int delayMs = Math.Max(0, GetInt(step, "delayMs", 30));
                        object[] sub = GetArray(step, "steps");
                        if (sub == null && step.ContainsKey("step")) sub = new object[] { step["step"] };
                        bool succeeded = false;
                        for (int att = 0; att < maxAtt; att++) {
                            string dummyOp = null, dummyErr = null;
                            object dummyDet = null;
                            if (ExecuteStepsBlock(sub, depth + 1, ref curHwnd, swTotal, maxTotalMs, true, vars, trace, ref stepCounter, ref dummyOp, ref dummyErr, ref dummyDet, batchInputMode, waitIdleMs, ref stoleFocusCount, ref movedMouseCount)) {
                                succeeded = true;
                                detail = "attempt=" + (att + 1);
                                break;
                            }
                            if (att + 1 < maxAtt && delayMs > 0) Thread.Sleep(delayMs);
                        }
                        if (!succeeded) throw new Exception("retry exhausted after " + maxAtt + " attempts");
                    } else if (op == "sleep") {
                        int ms = GetInt(step, "ms", 50);
                        if (ms > 0) Thread.Sleep(ms);
                        detail = ms + "ms";
                    } else if (op == "find_template") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        double thr = step.ContainsKey("threshold") ? Convert.ToDouble(step["threshold"], CultureInfo.InvariantCulture) : 0.85;
                        Dictionary<string, object> tr = TemplateService.FindTemplate(
                            thwnd,
                            GetStepStr(step, "templatePath", vars) ?? GetStepStr(step, "path", vars),
                            rx, ry, rw, rh, thr,
                            GetBool(step, "click", false),
                            GetBool(step, "doubleClick", false),
                            GetBool(step, "rightClick", false),
                            GetInt(step, "offsetX", 0),
                            GetInt(step, "offsetY", 0),
                            effMode
                        );
                        if (GetBool(tr, "movedMouse", false)) movedMouseCount++;
                        bool found = GetBool(tr, "found", false);
                        if (!found && GetBool(step, "required", true)) {
                            throw new Exception("find_template not found (score=" + tr["score"] + ")");
                        }
                        savedVal = found ? (tr["cx"] + "," + tr["cy"]) : "";
                        detail = tr;
                    } else if (op == "wait_template") {
                        long thwnd = GetLong(step, "hwnd", curHwnd);
                        string tplPath = GetStepStr(step, "templatePath", vars) ?? GetStepStr(step, "path", vars);
                        RectInfo r = Win32.GetRect(thwnd);
                        int rx, ry, rw, rh;
                        object roiObj = null;
                        step.TryGetValue("roi", out roiObj);
                        ResolveRoiPixels(r, GetString(step, "region"), roiObj, out rx, out ry, out rw, out rh);
                        double thr = step.ContainsKey("threshold") ? Convert.ToDouble(step["threshold"], CultureInfo.InvariantCulture) : 0.85;
                        int timeoutMs = GetInt(step, "timeoutMs", 4000);
                        long deadline = swTotal.ElapsedMilliseconds + timeoutMs;
                        Dictionary<string, object> tr = null;
                        int poll = 0;
                        while (swTotal.ElapsedMilliseconds <= deadline) {
                            tr = TemplateService.FindTemplate(
                                thwnd, tplPath, rx, ry, rw, rh, thr,
                                GetBool(step, "click", false),
                                GetBool(step, "doubleClick", false),
                                GetBool(step, "rightClick", false),
                                GetInt(step, "offsetX", 0),
                                GetInt(step, "offsetY", 0),
                                effMode
                            );
                            if (GetBool(tr, "found", false)) break;
                            Thread.Sleep(AdaptiveSleepStep(poll++) + 8);
                        }
                        if (tr == null || !GetBool(tr, "found", false)) throw new Exception("wait_template timeout: " + tplPath);
                        if (GetBool(tr, "movedMouse", false)) movedMouseCount++;
                        savedVal = tr["cx"] + "," + tr["cy"];
                        detail = tr;
                    } else if (op == "cdp_eval" || op == "cdp_click" || op == "cdp_fill") {
                        Dictionary<string, object> cdpArgs = new Dictionary<string, object>();
                        cdpArgs["action"] = op == "cdp_eval" ? "eval" : (op == "cdp_click" ? "dom_click" : "dom_fill");
                        if (step.ContainsKey("wsUrl")) cdpArgs["wsUrl"] = GetStepStr(step, "wsUrl", vars);
                        if (step.ContainsKey("port")) cdpArgs["port"] = step["port"];
                        if (step.ContainsKey("title")) cdpArgs["title"] = GetStepStr(step, "title", vars);
                        if (step.ContainsKey("urlContains")) cdpArgs["urlContains"] = GetStepStr(step, "urlContains", vars);
                        if (step.ContainsKey("expression")) cdpArgs["expression"] = GetStepStr(step, "expression", vars);
                        if (step.ContainsKey("selector")) cdpArgs["selector"] = GetStepStr(step, "selector", vars);
                        if (step.ContainsKey("text")) cdpArgs["text"] = GetStepStr(step, "text", vars);
                        if (step.ContainsKey("value")) cdpArgs["value"] = GetStepStr(step, "value", vars);
                        Dictionary<string, object> cr = CdpBridge.HandleCdp(cdpArgs);
                        if (!GetBool(cr, "ok", false)) throw new Exception(GetString(cr, "error") ?? (op + " failed"));
                        object cv;
                        if (cr.TryGetValue("value", out cv) && cv != null) savedVal = (cv is string || cv is int || cv is long || cv is bool || cv is double) ? cv.ToString() : Json.Serialize(cv);
                        detail = cr;
                    } else if (op == "com_call") {
                        Dictionary<string, object> comArgs = new Dictionary<string, object>();
                        comArgs["action"] = "call";
                        comArgs["progId"] = GetStepStr(step, "progId", vars);
                        comArgs["path"] = GetStepStr(step, "path", vars);
                        if (step.ContainsKey("invokeKind")) comArgs["invokeKind"] = GetString(step, "invokeKind");
                        if (step.ContainsKey("createIfNotRunning")) comArgs["createIfNotRunning"] = step["createIfNotRunning"];
                        if (step.ContainsKey("args")) comArgs["args"] = step["args"];
                        if (step.ContainsKey("value")) {
                            object vRaw = step["value"];
                            comArgs["value"] = (vRaw is string) ? Interpolate((string)vRaw, vars) : vRaw;
                        }
                        Dictionary<string, object> comR = ComBridge.Call(comArgs);
                        object cv;
                        if (comR.TryGetValue("value", out cv) && cv != null) savedVal = (cv is string || cv is int || cv is long || cv is bool || cv is double) ? cv.ToString() : Json.Serialize(cv);
                        detail = comR;
                    } else if (op == "android_cmd") {
                        Dictionary<string, object> andArgs = new Dictionary<string, object>(step);
                        andArgs["action"] = GetString(step, "subAction") ?? GetString(step, "cmd") ?? "status";
                        if (step.ContainsKey("text")) andArgs["text"] = GetStepStr(step, "text", vars);
                        if (step.ContainsKey("command")) andArgs["command"] = GetStepStr(step, "command", vars);
                        Dictionary<string, object> ar = AndroidBridge.HandleAndroid(andArgs);
                        if (!GetBool(ar, "ok", false)) throw new Exception(GetString(ar, "error") ?? "android_cmd failed");
                        savedVal = GetString(ar, "output") ?? GetString(ar, "raw") ?? "";
                        detail = ar;
                    } else {
                        throw new Exception("Unsupported step op: " + op);
                    }

                    string saveAs = GetString(step, "saveAs");
                    if (!string.IsNullOrEmpty(saveAs)) {
                        vars[saveAs] = savedVal ?? (detail != null ? detail.ToString() : "");
                    }

                    swStep.Stop();
                    stepLog["ok"] = true;
                    stepLog["ms"] = (int)swStep.ElapsedMilliseconds;
                    if (detail != null) stepLog["detail"] = detail;
                    lastDetail = detail;
                    trace.Add(stepLog);
                } catch (Exception ex) {
                    swStep.Stop();
                    stepLog["ok"] = false;
                    stepLog["ms"] = (int)swStep.ElapsedMilliseconds;
                    stepLog["error"] = ex.Message;
                    trace.Add(stepLog);
                    blockOk = false;
                    failedOp = op;
                    failError = ex.Message;
                    if (stopOnError) return false;
                }
            }
            return blockOk;
        }

        private static bool WaitVisualChangeFast(long hwnd, string prevHash, int maxWaitMs) {
            int w0, h0;
            int elapsed = 0;
            int poll = 0;
            while (elapsed < maxWaitMs) {
                int s = AdaptiveSleepStep(poll++);
                Thread.Sleep(s);
                elapsed += s;
                string nowH = Win32.ComputeVisualHash(hwnd, out w0, out h0);
                if (nowH != prevHash) return true;
            }
            return false;
        }

        public static Dictionary<string, object> WeChatSend(Dictionary<string, object> args) {
            Stopwatch swTotal = Stopwatch.StartNew();
            string target = GetString(args, "target");
            string text = GetString(args, "text");
            string filePath = GetString(args, "filePath");
            bool restoreWindow = GetBool(args, "restoreWindow", true);
            bool dryRun = GetBool(args, "dryRun", false);
            bool verify = GetBool(args, "verify", true);
            string inputMode = (GetString(args, "inputMode") ?? "auto").ToLowerInvariant();
            bool cursorRestored = false;
            bool focusRestored = false;
            string modeUsed = "background";

            if (string.IsNullOrWhiteSpace(target)) throw new Exception("Missing required parameter: target");
            if (!string.IsNullOrWhiteSpace(filePath)) {
                if (!File.Exists(filePath)) throw new Exception("filePath not found: " + filePath);
                text = File.ReadAllText(filePath, Encoding.UTF8);
            }
            if (!dryRun && string.IsNullOrEmpty(text)) throw new Exception("Missing required parameter: text or filePath");

            List<WindowInfo> weixinWins = Win32.ListWindows("Weixin", true);
            WindowInfo mainWin = null;
            for (int i = 0; i < weixinWins.Count; i++) {
                WindowInfo cand = weixinWins[i];
                if (cand.title == "微信") {
                    if (mainWin == null) mainWin = cand;
                    else if (cand.visible && !mainWin.visible) mainWin = cand;
                    else if (cand.visible == mainWin.visible && cand.width > mainWin.width) mainWin = cand;
                }
            }

            if (mainWin == null) {
                Dictionary<string, object> notFound = new Dictionary<string, object>();
                notFound["ok"] = false;
                notFound["error"] = "WECHAT_MAIN_WINDOW_NOT_FOUND";
                notFound["message"] = "未找到标题为'微信'的主窗口（可能被关闭到系统托盘或未启动）。";
                return notFound;
            }

            long hwnd = mainWin.hwnd;

            if (mainWin.visible && mainWin.width > 0 && mainWin.width < 400 && mainWin.height < 450) {
                OcrResultInfo loginOcr = OcrService.RecognizeRoi(hwnd, 0, 0, mainWin.width, mainWin.height, "zh-Hant-TW", "auto", true);
                StringBuilder sbLogin = new StringBuilder();
                for (int i = 0; i < loginOcr.lines.Count; i++) sbLogin.Append(loginOcr.lines[i].text).Append(' ');
                string loginStr = sbLogin.ToString();
                if (Regex.IsMatch(loginStr, "進入微信|進\\s*入\\s*微\\s*信|切換|登錄|登录|掃碼|扫码")) {
                    Dictionary<string, object> loginErr = new Dictionary<string, object>();
                    loginErr["ok"] = false;
                    loginErr["error"] = "LOGIN_REQUIRED";
                    loginErr["message"] = "检测到微信登录/确认界面，按安全规则暂停自动点击，请手动完成登录。";
                    loginErr["ocrText"] = loginStr.Trim();
                    return loginErr;
                }
            }

            Stopwatch swStep = Stopwatch.StartNew();
            WakeResultInfo wake = Win32.WakeWindowBackground(hwnd, 0, 0);
            if (wake.wasHidden || wake.wasMinimized) Thread.Sleep(80);
            int wakeMs = (int)swStep.ElapsedMilliseconds;

            RectInfo origRect = wake.origRect;
            RectInfo curRect = wake.newRect;
            bool resized = false;

            swStep.Restart();
            int hdrX = curRect.width >= 760 ? 290 : 60;
            int hdrW = Math.Max(120, curRect.width - hdrX - 70);
            OcrResultInfo hdrOcr = OcrService.RecognizeRoi(hwnd, hdrX, 12, hdrW, 95, "zh-Hant-TW", "auto", true);
            OcrLineInfo headerMatch = FindFirstMatch(hdrOcr.lines, target);
            if (headerMatch == null && OcrService.HasHans()) {
                OcrResultInfo hdrHans = OcrService.RecognizeRoi(hwnd, hdrX, 12, hdrW, 95, "zh-Hans-CN", "auto", false);
                headerMatch = FindFirstMatch(hdrHans.lines, target);
            }
            int headerOcrMs = (int)swStep.ElapsedMilliseconds;

            swStep.Restart();
            bool switched = false;
            if (headerMatch == null) {
                if (curRect.width < 760) {
                    int w0, h0;
                    string beforeResize = Win32.ComputeVisualHash(hwnd, out w0, out h0);
                    int needH = curRect.height >= 500 ? curRect.height : 652;
                    WakeResultInfo expanded = Win32.WakeWindowBackground(hwnd, 820, needH);
                    curRect = expanded.newRect;
                    resized = true;
                    WaitVisualChangeFast(hwnd, beforeResize, 150);
                }

                OcrResultInfo leftOcr = OcrService.RecognizeRoi(hwnd, 55, 75, 280, Math.Max(200, curRect.height - 95), "zh-Hant-TW", "auto", true);
                OcrLineInfo leftCandidate = FindFirstMatch(leftOcr.lines, target);
                if (leftCandidate == null && OcrService.HasHans()) {
                    OcrResultInfo leftHans = OcrService.RecognizeRoi(hwnd, 55, 75, 280, Math.Max(200, curRect.height - 95), "zh-Hans-CN", "auto", false);
                    leftCandidate = FindFirstMatch(leftHans.lines, target);
                }

                if (leftCandidate == null) {
                    if (resized && restoreWindow) Win32.RestoreRect(hwnd, origRect.x, origRect.y, origRect.width, origRect.height);
                    List<string> leftTexts = new List<string>();
                    for (int i = 0; i < leftOcr.lines.Count; i++) leftTexts.Add(leftOcr.lines[i].text);
                    Dictionary<string, object> miss = new Dictionary<string, object>();
                    miss["ok"] = false;
                    miss["error"] = "TARGET_NOT_VISIBLE_IN_CHAT_LIST";
                    miss["leftLines"] = leftTexts;
                    miss["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
                    return miss;
                }

                int vw0, vh0;
                string beforeSwitch = Win32.ComputeVisualHash(hwnd, out vw0, out vh0);
                bool switchedOk = false;
                if (inputMode != "hardware" && inputMode != "guarded_hardware") {
                    long dummyC;
                    Win32.BackgroundClickAt(hwnd, leftCandidate.cx, leftCandidate.cy, "left", 1, out dummyC);
                    switchedOk = WaitVisualChangeFast(hwnd, beforeSwitch, 180);
                }
                if (!switchedOk && inputMode != "background") {
                    bool c1, f1;
                    Win32.RunGuardedHardware(hwnd, 1200, true, delegate() {
                        Win32.ClickAt(leftCandidate.cx, leftCandidate.cy, "left", 1, false);
                    }, out c1, out f1);
                    if (c1) cursorRestored = true;
                    if (f1) focusRestored = true;
                    modeUsed = "guarded_hardware";
                    WaitVisualChangeFast(hwnd, beforeSwitch, 180);
                }
                switched = true;

                int wideHdrW = Math.Max(150, curRect.width - 360);
                OcrResultInfo postHdr = OcrService.RecognizeRoi(hwnd, 290, 12, wideHdrW, 95, "zh-Hant-TW", "auto", true);
                headerMatch = FindFirstMatch(postHdr.lines, target);
                if (headerMatch == null && OcrService.HasHans()) {
                    OcrResultInfo postHans = OcrService.RecognizeRoi(hwnd, 290, 12, wideHdrW, 95, "zh-Hans-CN", "auto", false);
                    headerMatch = FindFirstMatch(postHans.lines, target);
                }

                if (headerMatch == null) {
                    if (resized && restoreWindow) Win32.RestoreRect(hwnd, origRect.x, origRect.y, origRect.width, origRect.height);
                    Dictionary<string, object> mismatch = new Dictionary<string, object>();
                    mismatch["ok"] = false;
                    mismatch["error"] = "RECIPIENT_MISMATCH";
                    mismatch["message"] = "安全拦截：点击后右侧顶栏未确认为 '" + target + "'，已中止输入与发送。";
                    mismatch["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
                    return mismatch;
                }
            }
            int switchMs = (int)swStep.ElapsedMilliseconds;

            if (dryRun) {
                if (resized && restoreWindow) Win32.RestoreRect(hwnd, origRect.x, origRect.y, origRect.width, origRect.height);
                swTotal.Stop();
                Dictionary<string, object> dryRes = new Dictionary<string, object>();
                dryRes["ok"] = true;
                dryRes["dryRun"] = true;
                dryRes["switched"] = switched;
                dryRes["resized"] = resized;
                dryRes["inputModeUsed"] = modeUsed;
                dryRes["stoleFocus"] = false;
                dryRes["recipientVerified"] = headerMatch.text;
                dryRes["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
                return dryRes;
            }

            swStep.Restart();
            bool hadOrigClip;
            string origClip = Win32.SafeGetClipboardText(out hadOrigClip);

            int wx = curRect.x, wy = curRect.y, curW = curRect.width, curH = curRect.height;
            int inpX = wx + curW - 240;
            int inpY = wy + curH - 82;
            int sendX = wx + curW - 56;
            int sendY = wy + curH - 42;
            int sw0, sh0;
            string beforeSend = Win32.ComputeVisualHash(hwnd, out sw0, out sh0);
            bool sentChanged = false;
            if (inputMode != "hardware" && inputMode != "guarded_hardware") {
                long dummyC1, dummyC2;
                string mUsed;
                Win32.BackgroundClickAt(hwnd, inpX, inpY, "left", 1, out dummyC1);
                Thread.Sleep(20);
                Win32.BackgroundPaste(hwnd, text, inpX, inpY, true, out mUsed);
                Thread.Sleep(45);
                Win32.BackgroundClickAt(hwnd, sendX, sendY, "left", 1, out dummyC2);
                sentChanged = WaitVisualChangeFast(hwnd, beforeSend, 220);
            }
            if (!sentChanged && inputMode != "background") {
                bool c2, f2;
                Win32.RunGuardedHardware(hwnd, 1200, true, delegate() {
                    Win32.SafeSetClipboardText(text);
                    Win32.ClickAt(inpX, inpY, "left", 1, false);
                    Thread.Sleep(20);
                    Win32.SendCtrlV();
                    Thread.Sleep(60);
                    Win32.ClickAt(sendX, sendY, "left", 1, false);
                }, out c2, out f2);
                if (c2) cursorRestored = true;
                if (f2) focusRestored = true;
                modeUsed = "guarded_hardware";
                WaitVisualChangeFast(hwnd, beforeSend, 240);
            }
            int sendMs = (int)swStep.ElapsedMilliseconds;

            swStep.Restart();
            bool verifiedByOcr = false;
            bool inputCleared = false;
            List<string> matchedTokens = new List<string>();
            if (verify) {
                int vX = curW >= 760 ? 290 : 60;
                int vY = Math.Max(95, curH - 360);
                int vW = Math.Max(160, curW - vX - 20);
                int vH = curH - vY - 10;
                OcrResultInfo verifyOcr = OcrService.RecognizeRoi(hwnd, vX, vY, vW, vH, "zh-Hant-TW", "auto", true);

                StringBuilder chatSb = new StringBuilder();
                StringBuilder inputSb = new StringBuilder();
                int inputCutY = wy + curH - 120;
                for (int i = 0; i < verifyOcr.lines.Count; i++) {
                    OcrLineInfo ln = verifyOcr.lines[i];
                    if (ln.cy <= inputCutY) chatSb.Append(NormalizeMatch(ln.text));
                    else inputSb.Append(NormalizeMatch(ln.text));
                }

                string chatNorm = chatSb.ToString();
                string tailSlice = text.Length > 350 ? text.Substring(text.Length - 350) : text;
                List<string> candidates = new List<string>();
                MatchCollection asciiMatches = Regex.Matches(tailSlice, "[A-Za-z]{5,}");
                for (int i = Math.Max(0, asciiMatches.Count - 6); i < asciiMatches.Count; i++) {
                    string tok = asciiMatches[i].Value.ToLowerInvariant();
                    if (!candidates.Contains(tok)) candidates.Add(tok);
                }
                MatchCollection cjkMatches = Regex.Matches(tailSlice, "[\u4e00-\u9fff]{2,5}");
                for (int i = Math.Max(0, cjkMatches.Count - 4); i < cjkMatches.Count; i++) {
                    string tok = cjkMatches[i].Value;
                    if (!candidates.Contains(tok)) candidates.Add(tok);
                }
                for (int i = 0; i < candidates.Count; i++) {
                    if (chatNorm.IndexOf(candidates[i], StringComparison.Ordinal) >= 0) matchedTokens.Add(candidates[i]);
                }
                verifiedByOcr = matchedTokens.Count > 0;
                string inputNorm = inputSb.ToString();
                inputCleared = Regex.IsMatch(inputNorm, "語音|语音|輸入|输入") || inputNorm.Length <= 8;
            }
            int verifyOcrMs = (int)swStep.ElapsedMilliseconds;

            bool restoredClip = false;
            if (hadOrigClip && origClip != null) restoredClip = Win32.SafeSetClipboardText(origClip);

            bool restoredWin = false;
            if (resized && restoreWindow) {
                Win32.RestoreRect(hwnd, origRect.x, origRect.y, origRect.width, origRect.height);
                restoredWin = true;
            }

            swTotal.Stop();
            Dictionary<string, object> timing = new Dictionary<string, object>();
            timing["wakeMs"] = wakeMs;
            timing["headerOcrMs"] = headerOcrMs;
            timing["switchMs"] = switchMs;
            timing["sendMs"] = sendMs;
            timing["verifyOcrMs"] = verifyOcrMs;

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            result["engine"] = "fast-desktop-v6-native";
            result["inputModeUsed"] = modeUsed;
            result["stoleFocus"] = false;
            if (cursorRestored) result["cursorRestored"] = true;
            if (focusRestored) result["focusRestored"] = true;
            result["switched"] = switched;
            result["resized"] = resized;
            result["recipientVerified"] = headerMatch.text;
            result["verifiedByOcr"] = verifiedByOcr;
            result["matchedKeywords"] = matchedTokens;
            result["inputCleared"] = inputCleared;
            result["restoredClipboard"] = restoredClip;
            result["restoredWindow"] = restoredWin;
            result["timing"] = timing;
            result["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
            return result;
        }

        public static string GetString(Dictionary<string, object> d, string key) {
            if (d == null) return null;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return null;
            return v.ToString();
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool defVal) {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            if (v is bool) return (bool)v;
            bool parsed;
            if (bool.TryParse(v.ToString(), out parsed)) return parsed;
            return defVal;
        }

        public static int GetInt(Dictionary<string, object> d, string key, int defVal) {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            try { return Convert.ToInt32(v); } catch { return defVal; }
        }

        public static long GetLong(Dictionary<string, object> d, string key, long defVal) {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            try { return Convert.ToInt64(v); } catch { return defVal; }
        }

        public static object[] ToObjArray(object v) {
            if (v == null) return null;
            if (v is object[]) return (object[])v;
            ArrayList al = v as ArrayList;
            if (al != null) return al.ToArray();
            return null;
        }

        public static object[] GetArray(Dictionary<string, object> d, string key) {
            if (d == null) return null;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return null;
            return ToObjArray(v);
        }
    }
}
