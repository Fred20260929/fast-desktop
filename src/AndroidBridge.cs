using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FastDesktop {
    internal static class AndroidBridge {
        private static readonly object _probeLock = new object();
        private static bool _probed = false;
        private static string _ldConsolePath = null;
        private static string _adbPath = null;

        private static void AddCandidateDir(List<string> dirs, string dir) {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string clean = dir.Trim().Trim('"');
            if (File.Exists(clean)) clean = Path.GetDirectoryName(clean);
            if (!string.IsNullOrEmpty(clean) && !dirs.Contains(clean)) dirs.Add(clean);
        }

        private static void CheckRegDir(List<string> dirs, RegistryKey hive, string subKey, string[] valueNames) {
            try {
                using (RegistryKey k = hive.OpenSubKey(subKey, false)) {
                    if (k == null) return;
                    for (int i = 0; i < valueNames.Length; i++) {
                        object v = k.GetValue(valueNames[i]);
                        if (v != null) AddCandidateDir(dirs, v.ToString());
                    }
                }
            } catch {}
        }

        private static void EnsurePathsProbed(bool forceRefresh) {
            lock (_probeLock) {
                if (_probed && !forceRefresh) return;
                _ldConsolePath = null;
                _adbPath = null;

                List<string> ldDirs = new List<string>();
                string[] knownLd = new string[] {
                    @"C:\leidian\LDPlayer9",
                    @"D:\leidian\LDPlayer9",
                    @"E:\leidian\LDPlayer9",
                    @"C:\leidian\LDPlayer14",
                    @"D:\leidian\LDPlayer14",
                    @"E:\leidian\LDPlayer14",
                    @"C:\leidian\LDPlayer4.0",
                    @"D:\leidian\LDPlayer4.0",
                    @"C:\LDPlayer\LDPlayer9",
                    @"D:\LDPlayer\LDPlayer9",
                    @"E:\LDPlayer\LDPlayer9",
                    @"C:\Program Files\LDPlayer\LDPlayer9",
                    @"D:\Program Files\LDPlayer\LDPlayer9"
                };
                for (int i = 0; i < knownLd.Length; i++) AddCandidateDir(ldDirs, knownLd[i]);

                CheckRegDir(ldDirs, Registry.CurrentUser, @"Software\leidian\LDPlayer9", new string[] { "InstallDir", "InstallLocation" });
                CheckRegDir(ldDirs, Registry.CurrentUser, @"Software\leidian\LDPlayer14", new string[] { "InstallDir", "InstallLocation" });
                CheckRegDir(ldDirs, Registry.CurrentUser, @"Software\ChangZhi\dnplayer2", new string[] { "InstallDir" });
                CheckRegDir(ldDirs, Registry.LocalMachine, @"SOFTWARE\leidian\LDPlayer9", new string[] { "InstallDir" });
                CheckRegDir(ldDirs, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\leidian\LDPlayer9", new string[] { "InstallDir" });

                string[] pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < pathDirs.Length; i++) AddCandidateDir(ldDirs, pathDirs[i]);

                for (int i = 0; i < ldDirs.Count; i++) {
                    string d = ldDirs[i];
                    if (_ldConsolePath == null) {
                        string c1 = Path.Combine(d, "ldconsole.exe");
                        string c2 = Path.Combine(d, "dnconsole.exe");
                        if (File.Exists(c1)) _ldConsolePath = c1;
                        else if (File.Exists(c2)) _ldConsolePath = c2;
                    }
                    if (_adbPath == null) {
                        string a1 = Path.Combine(d, "adb.exe");
                        if (File.Exists(a1)) _adbPath = a1;
                    }
                }

                if (_adbPath == null) {
                    string[] adbKnown = new string[] {
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Android\Sdk\platform-tools\adb.exe"),
                        @"C:\Android\platform-tools\adb.exe",
                        @"D:\Android\platform-tools\adb.exe"
                    };
                    for (int i = 0; i < adbKnown.Length; i++) {
                        if (File.Exists(adbKnown[i])) { _adbPath = adbKnown[i]; break; }
                    }
                }

                _probed = true;
            }
        }

        private static string RunProcessFast(string exe, string arguments, int timeoutMs, out int exitCode) {
            if (timeoutMs <= 0) timeoutMs = 4000;
            ProcessStartInfo psi = new ProcessStartInfo(exe, arguments ?? "");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            StringBuilder errSb = new StringBuilder();
            using (Process p = new Process()) {
                p.StartInfo = psi;
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) {
                    if (e.Data != null) errSb.AppendLine(e.Data);
                };
                p.Start();
                p.BeginErrorReadLine();
                string stdout = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) {
                    try { p.Kill(); } catch {}
                    throw new Exception("Command timed out after " + timeoutMs + "ms: " + Path.GetFileName(exe) + " " + arguments);
                }
                exitCode = p.ExitCode;
                if (string.IsNullOrEmpty(stdout) && errSb.Length > 0) return errSb.ToString().Trim();
                return (stdout ?? "").Trim();
            }
        }

        private static string BuildAdbPrefix(string serial) {
            if (!string.IsNullOrWhiteSpace(serial)) return "-s \"" + serial.Trim() + "\" ";
            return "";
        }

        private static bool IsAdbDaemonListening() {
            try {
                using (TcpClient tcp = new TcpClient()) {
                    IAsyncResult ar = tcp.BeginConnect("127.0.0.1", 5037, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(20);
                    if (!ok) return false;
                    tcp.EndConnect(ar);
                    return true;
                }
            } catch {
                return false;
            }
        }

        public static Dictionary<string, object> HandleAndroid(Dictionary<string, object> args) {
            Stopwatch sw = Stopwatch.StartNew();
            string act = (StepRunner.GetString(args, "action") ?? "status").ToLowerInvariant();
            bool refresh = StepRunner.GetBool(args, "refresh", false);
            bool startAdb = StepRunner.GetBool(args, "startAdb", false);
            int timeoutMs = StepRunner.GetInt(args, "timeoutMs", 4000);
            string serial = StepRunner.GetString(args, "serial");

            EnsurePathsProbed(refresh);

            if (act == "status") {
                bool adbDaemonUp = IsAdbDaemonListening();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["action"] = "status";
                res["ldconsoleFound"] = !string.IsNullOrEmpty(_ldConsolePath);
                res["ldconsolePath"] = _ldConsolePath ?? "";
                res["adbFound"] = !string.IsNullOrEmpty(_adbPath);
                res["adbPath"] = _adbPath ?? "";
                res["adbDaemonListening"] = adbDaemonUp;
                if (!string.IsNullOrEmpty(_ldConsolePath)) {
                    try {
                        int ec;
                        string ldOut = RunProcessFast(_ldConsolePath, "list2", 1500, out ec);
                        res["ldList"] = ldOut;
                    } catch (Exception ex) {
                        res["ldListError"] = ex.Message;
                    }
                }
                if (!string.IsNullOrEmpty(_adbPath) && (adbDaemonUp || startAdb)) {
                    try {
                        int ec;
                        string devOut = RunProcessFast(_adbPath, "devices", 1500, out ec);
                        res["adbDevicesRaw"] = devOut;
                    } catch (Exception ex) {
                        res["adbError"] = ex.Message;
                    }
                }
                sw.Stop();
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }

            if (act == "ld_list") {
                if (string.IsNullOrEmpty(_ldConsolePath)) {
                    return new Dictionary<string, object> {
                        { "ok", false },
                        { "error", "LDCONSOLE_NOT_FOUND" },
                        { "message", "未检测到雷电模拟器 ldconsole.exe / dnconsole.exe" },
                        { "elapsedMs", (int)sw.ElapsedMilliseconds }
                    };
                }
                int ec;
                string raw = RunProcessFast(_ldConsolePath, "list2", timeoutMs, out ec);
                string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                List<Dictionary<string, object>> instances = new List<Dictionary<string, object>>();
                for (int i = 0; i < lines.Length; i++) {
                    string[] cols = lines[i].Split(',');
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["raw"] = lines[i];
                    if (cols.Length >= 5) {
                        row["index"] = cols[0];
                        row["title"] = cols[1];
                        row["topHwnd"] = cols[2];
                        row["bindHwnd"] = cols[3];
                        row["running"] = (cols[4] == "1");
                    }
                    instances.Add(row);
                }
                sw.Stop();
                return new Dictionary<string, object> {
                    { "ok", true },
                    { "action", "ld_list" },
                    { "count", instances.Count },
                    { "instances", instances },
                    { "elapsedMs", (int)sw.ElapsedMilliseconds }
                };
            }

            if (string.IsNullOrEmpty(_adbPath)) {
                sw.Stop();
                return new Dictionary<string, object> {
                    { "ok", false },
                    { "error", "ADB_NOT_FOUND" },
                    { "message", "未检测到 adb.exe（如未启动雷电或未安装 platform-tools）" },
                    { "elapsedMs", (int)sw.ElapsedMilliseconds }
                };
            }

            if (act == "devices") {
                int ec;
                string raw = RunProcessFast(_adbPath, "devices -l", timeoutMs, out ec);
                List<string> devs = new List<string>();
                string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < lines.Length; i++) devs.Add(lines[i].Trim());
                sw.Stop();
                return new Dictionary<string, object> {
                    { "ok", true },
                    { "action", "devices" },
                    { "devices", devs },
                    { "raw", raw },
                    { "elapsedMs", (int)sw.ElapsedMilliseconds }
                };
            }

            string prefix = BuildAdbPrefix(serial);
            string adbCmd = null;
            if (act == "tap") {
                int x = StepRunner.GetInt(args, "x", 0);
                int y = StepRunner.GetInt(args, "y", 0);
                adbCmd = prefix + "shell input tap " + x + " " + y;
            } else if (act == "swipe") {
                int x1 = StepRunner.GetInt(args, "x1", 0);
                int y1 = StepRunner.GetInt(args, "y1", 0);
                int x2 = StepRunner.GetInt(args, "x2", 0);
                int y2 = StepRunner.GetInt(args, "y2", 0);
                int dur = StepRunner.GetInt(args, "durationMs", 200);
                adbCmd = prefix + "shell input swipe " + x1 + " " + y1 + " " + x2 + " " + y2 + " " + dur;
            } else if (act == "text") {
                string txt = StepRunner.GetString(args, "text") ?? "";
                string safe = txt.Replace(" ", "%s").Replace("\"", "\\\"");
                adbCmd = prefix + "shell input text \"" + safe + "\"";
            } else if (act == "keyevent") {
                string kc = StepRunner.GetString(args, "keycode") ?? StepRunner.GetString(args, "key") ?? "4";
                adbCmd = prefix + "shell input keyevent " + kc;
            } else if (act == "shell") {
                string cmd = StepRunner.GetString(args, "command");
                if (string.IsNullOrWhiteSpace(cmd)) throw new Exception("android shell requires command");
                adbCmd = prefix + "shell " + cmd;
            } else if (act == "ui_dump") {
                int ec;
                string xml = RunProcessFast(_adbPath, prefix + "shell uiautomator dump /sdcard/_fd_ui.xml && " + Path.GetFileName(_adbPath) + " " + prefix + "shell cat /sdcard/_fd_ui.xml", timeoutMs, out ec);
                if (xml.IndexOf("<node", StringComparison.OrdinalIgnoreCase) < 0) {
                    RunProcessFast(_adbPath, prefix + "shell uiautomator dump /sdcard/_fd_ui.xml", timeoutMs, out ec);
                    xml = RunProcessFast(_adbPath, prefix + "shell cat /sdcard/_fd_ui.xml", timeoutMs, out ec);
                }
                List<Dictionary<string, object>> nodes = new List<Dictionary<string, object>>();
                MatchCollection mc = Regex.Matches(xml, "<node\\b([^>]*)>");
                for (int i = 0; i < mc.Count && nodes.Count < 80; i++) {
                    string attrs = mc[i].Groups[1].Value;
                    string txt = ExtractAttr(attrs, "text");
                    string desc = ExtractAttr(attrs, "content-desc");
                    string rid = ExtractAttr(attrs, "resource-id");
                    string clk = ExtractAttr(attrs, "clickable");
                    string bnd = ExtractAttr(attrs, "bounds");
                    if (string.IsNullOrEmpty(txt) && string.IsNullOrEmpty(desc) && clk != "true") continue;
                    int x1, y1, x2, y2;
                    if (!ParseBounds(bnd, out x1, out y1, out x2, out y2)) continue;
                    Dictionary<string, object> n = new Dictionary<string, object>();
                    if (!string.IsNullOrEmpty(txt)) n["text"] = txt;
                    if (!string.IsNullOrEmpty(desc)) n["desc"] = desc;
                    if (!string.IsNullOrEmpty(rid)) n["resourceId"] = rid;
                    n["clickable"] = (clk == "true");
                    n["cx"] = (x1 + x2) / 2;
                    n["cy"] = (y1 + y2) / 2;
                    nodes.Add(n);
                }
                sw.Stop();
                return new Dictionary<string, object> {
                    { "ok", true },
                    { "action", "ui_dump" },
                    { "count", nodes.Count },
                    { "elements", nodes },
                    { "elapsedMs", (int)sw.ElapsedMilliseconds }
                };
            } else {
                throw new Exception("Unsupported fast_android action: " + act);
            }

            int code;
            string output = RunProcessFast(_adbPath, adbCmd, timeoutMs, out code);
            sw.Stop();
            return new Dictionary<string, object> {
                { "ok", code == 0 },
                { "action", act },
                { "exitCode", code },
                { "output", output },
                { "elapsedMs", (int)sw.ElapsedMilliseconds }
            };
        }

        private static string ExtractAttr(string attrs, string name) {
            Match m = Regex.Match(attrs, "\\b" + Regex.Escape(name) + "=\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static bool ParseBounds(string bnd, out int x1, out int y1, out int x2, out int y2) {
            x1 = y1 = x2 = y2 = 0;
            Match m = Regex.Match(bnd ?? "", "\\[(\\d+),(\\d+)\\]\\[(\\d+),(\\d+)\\]");
            if (!m.Success) return false;
            x1 = int.Parse(m.Groups[1].Value);
            y1 = int.Parse(m.Groups[2].Value);
            x2 = int.Parse(m.Groups[3].Value);
            y2 = int.Parse(m.Groups[4].Value);
            return x2 > x1 && y2 > y1;
        }
    }
}
