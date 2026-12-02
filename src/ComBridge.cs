using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FastDesktop {
    internal static class ComBridge {
        private static readonly string[] DefaultProgIds = new string[] {
            "KWPS.Application",
            "KET.Application",
            "KWPP.Application",
            "Word.Application",
            "Excel.Application",
            "PowerPoint.Application",
            "AutoCAD.Application",
            "SldWorks.Application",
            "Shell.Application",
            "WScript.Shell",
            "Scripting.FileSystemObject"
        };

        public static Dictionary<string, object> Detect(string[] customProgIds) {
            Stopwatch sw = Stopwatch.StartNew();
            string[] list = (customProgIds != null && customProgIds.Length > 0) ? customProgIds : DefaultProgIds;
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>(list.Length);
            int regCount = 0;
            int runCount = 0;

            for (int i = 0; i < list.Length; i++) {
                string pid = list[i];
                if (string.IsNullOrWhiteSpace(pid)) continue;
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["progId"] = pid;
                bool registered = false;
                string clsid = "";
                try {
                    Type t = Type.GetTypeFromProgID(pid, false);
                    if (t != null) {
                        registered = true;
                        clsid = t.GUID.ToString();
                        regCount++;
                    }
                } catch {}

                bool running = false;
                if (registered) {
                    object active = null;
                    try {
                        active = Marshal.GetActiveObject(pid);
                        if (active != null) {
                            running = true;
                            runCount++;
                        }
                    } catch {
                        running = false;
                    } finally {
                        if (active != null && Marshal.IsComObject(active)) {
                            try { Marshal.ReleaseComObject(active); } catch {}
                        }
                    }
                }

                item["registered"] = registered;
                if (!string.IsNullOrEmpty(clsid)) item["clsid"] = clsid;
                item["running"] = running;
                items.Add(item);
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["count"] = items.Count;
            res["registeredCount"] = regCount;
            res["runningCount"] = runCount;
            res["items"] = items;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        private static object SafeConvertValue(object val) {
            if (val == null || val == DBNull.Value) return null;
            if (val is string || val is bool || val is int || val is long || val is double || val is float || val is decimal || val is short || val is byte) {
                return val;
            }
            if (val is DateTime) return ((DateTime)val).ToString("o");
            if (Marshal.IsComObject(val)) {
                Dictionary<string, object> comSummary = new Dictionary<string, object>();
                comSummary["isComObject"] = true;
                try {
                    object cnt = val.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, val, null);
                    comSummary["count"] = cnt;
                } catch {}
                try {
                    object nm = val.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, val, null);
                    if (nm != null) comSummary["name"] = nm.ToString();
                } catch {}
                return comSummary;
            }
            if (val is Array || val is IEnumerable) {
                List<object> list = new List<object>();
                IEnumerable en = (IEnumerable)val;
                int n = 0;
                foreach (object item in en) {
                    if (n++ >= 50) break;
                    list.Add(SafeConvertValue(item));
                }
                return list;
            }
            return val.ToString();
        }

        public static Dictionary<string, object> Call(Dictionary<string, object> args) {
            Stopwatch sw = Stopwatch.StartNew();
            string progId = StepRunner.GetString(args, "progId");
            string path = StepRunner.GetString(args, "path");
            if (string.IsNullOrWhiteSpace(progId)) throw new Exception("Missing required parameter: progId");
            if (string.IsNullOrWhiteSpace(path)) throw new Exception("Missing required parameter: path");

            string invokeKind = (StepRunner.GetString(args, "invokeKind") ?? "auto").ToLowerInvariant();
            bool createIfNotRunning = StepRunner.GetBool(args, "createIfNotRunning", false);
            object[] rawCallArgs = StepRunner.GetArray(args, "args");
            object setValue = null;
            bool hasSetVal = (args != null && args.TryGetValue("value", out setValue));

            Type comType = Type.GetTypeFromProgID(progId, false);
            if (comType == null) throw new Exception("COM ProgID not registered: " + progId);

            object rootObj = null;
            bool createdNew = false;
            try {
                rootObj = Marshal.GetActiveObject(progId);
            } catch {
                rootObj = null;
            }

            if (rootObj == null) {
                if (!createIfNotRunning) {
                    throw new Exception("No active running instance for COM ProgID '" + progId + "' (pass createIfNotRunning=true to instantiate)");
                }
                rootObj = Activator.CreateInstance(comType);
                createdNew = true;
            }

            List<object> intermediates = new List<object>();
            object finalResult = null;
            try {
                string[] parts = path.Split(new char[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) throw new Exception("Invalid COM member path: " + path);

                object cur = rootObj;
                for (int i = 0; i < parts.Length - 1; i++) {
                    string seg = parts[i].Trim();
                    object next = cur.GetType().InvokeMember(
                        seg,
                        BindingFlags.GetProperty | BindingFlags.InvokeMethod | BindingFlags.OptionalParamBinding,
                        null,
                        cur,
                        null
                    );
                    if (next == null) throw new Exception("Intermediate COM member returned null at: " + seg);
                    if (!object.ReferenceEquals(next, rootObj) && Marshal.IsComObject(next)) {
                        intermediates.Add(next);
                    }
                    cur = next;
                }

                string leaf = parts[parts.Length - 1].Trim();
                if (invokeKind == "set") {
                    object[] sv = hasSetVal ? new object[] { setValue } : rawCallArgs;
                    cur.GetType().InvokeMember(
                        leaf,
                        BindingFlags.SetProperty | BindingFlags.PutDispProperty | BindingFlags.OptionalParamBinding,
                        null,
                        cur,
                        sv
                    );
                    finalResult = hasSetVal ? setValue : null;
                } else if (invokeKind == "get") {
                    finalResult = cur.GetType().InvokeMember(
                        leaf,
                        BindingFlags.GetProperty | BindingFlags.OptionalParamBinding,
                        null,
                        cur,
                        rawCallArgs
                    );
                } else if (invokeKind == "method") {
                    finalResult = cur.GetType().InvokeMember(
                        leaf,
                        BindingFlags.InvokeMethod | BindingFlags.OptionalParamBinding,
                        null,
                        cur,
                        rawCallArgs
                    );
                } else {
                    if (rawCallArgs != null && rawCallArgs.Length > 0) {
                        finalResult = cur.GetType().InvokeMember(
                            leaf,
                            BindingFlags.InvokeMethod | BindingFlags.GetProperty | BindingFlags.OptionalParamBinding,
                            null,
                            cur,
                            rawCallArgs
                        );
                    } else {
                        try {
                            finalResult = cur.GetType().InvokeMember(
                                leaf,
                                BindingFlags.GetProperty | BindingFlags.OptionalParamBinding,
                                null,
                                cur,
                                null
                            );
                        } catch {
                            finalResult = cur.GetType().InvokeMember(
                                leaf,
                                BindingFlags.InvokeMethod | BindingFlags.OptionalParamBinding,
                                null,
                                cur,
                                null
                            );
                        }
                    }
                }

                if (finalResult != null && !object.ReferenceEquals(finalResult, rootObj) && Marshal.IsComObject(finalResult)) {
                    intermediates.Add(finalResult);
                }

                object safeVal = SafeConvertValue(finalResult);
                sw.Stop();

                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["action"] = "call";
                res["progId"] = progId;
                res["path"] = path;
                res["createdNew"] = createdNew;
                res["value"] = safeVal;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            } finally {
                for (int i = intermediates.Count - 1; i >= 0; i--) {
                    object obj = intermediates[i];
                    if (obj != null && Marshal.IsComObject(obj)) {
                        try { Marshal.ReleaseComObject(obj); } catch {}
                    }
                }
                if (createdNew && rootObj != null && Marshal.IsComObject(rootObj)) {
                    try { Marshal.ReleaseComObject(rootObj); } catch {}
                } else if (!createdNew && rootObj != null && Marshal.IsComObject(rootObj)) {
                    // Release our RCW reference cleanly; never shuts down user's active instance
                    try { Marshal.ReleaseComObject(rootObj); } catch {}
                }
            }
        }

        public static Dictionary<string, object> HandleCom(Dictionary<string, object> args) {
            string act = (StepRunner.GetString(args, "action") ?? "detect").ToLowerInvariant();
            if (act == "detect") {
                string[] custom = null;
                object[] raw = StepRunner.GetArray(args, "progIds");
                if (raw != null && raw.Length > 0) {
                    custom = new string[raw.Length];
                    for (int i = 0; i < raw.Length; i++) custom[i] = raw[i].ToString();
                }
                return Detect(custom);
            }
            if (act == "call") {
                return Call(args);
            }
            throw new Exception("Unsupported fast_com action: " + act);
        }
    }
}
