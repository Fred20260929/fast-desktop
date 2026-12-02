using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UiaCore;

namespace FastDesktop {
    internal static class Uia3Service {
        private const int Prop_BoundingRectangle = 30001;
        private const int Prop_ControlType = 30003;
        private const int Prop_Name = 30005;
        private const int Prop_IsEnabled = 30010;
        private const int Prop_AutomationId = 30011;
        private const int Prop_NativeWindowHandle = 30020;
        private const int Prop_IsExpandCollapsePatternAvailable = 30028;
        private const int Prop_IsInvokePatternAvailable = 30031;
        private const int Prop_IsSelectionItemPatternAvailable = 30036;
        private const int Prop_IsTextPatternAvailable = 30040;
        private const int Prop_IsTogglePatternAvailable = 30041;
        private const int Prop_IsValuePatternAvailable = 30043;
        private const int Prop_ValueValue = 30045;
        private const int Prop_ValueIsReadOnly = 30046;
        private const int Prop_ToggleState = 30086;

        private const int Pat_Invoke = 10000;
        private const int Pat_Value = 10002;
        private const int Pat_RangeValue = 10003;
        private const int Pat_ExpandCollapse = 10005;
        private const int Pat_SelectionItem = 10010;
        private const int Pat_Text = 10014;
        private const int Pat_Toggle = 10015;

        private const int CT_Button = 50000;
        private const int CT_CheckBox = 50002;
        private const int CT_ComboBox = 50003;
        private const int CT_Edit = 50004;
        private const int CT_Hyperlink = 50005;
        private const int CT_ListItem = 50007;
        private const int CT_List = 50008;
        private const int CT_MenuItem = 50011;
        private const int CT_RadioButton = 50013;
        private const int CT_TabItem = 50019;
        private const int CT_Text = 50020;
        private const int CT_ToolBar = 50021;
        private const int CT_TreeItem = 50024;
        private const int CT_Document = 50030;
        private const int CT_Window = 50032;
        private const int CT_Pane = 50033;

        private static readonly object _initLock = new object();
        private static IUIAutomation2 _uia = null;
        private static IUIAutomationCacheRequest _baseCacheReq = null;
        private static IUIAutomationCacheRequest _treeCacheReq = null;
        private static IUIAutomationCondition _interactiveCond = null;

        private sealed class CachedUiaTarget {
            public long hwnd;
            public string key;
            public IUIAutomationElement element;
            public int nativeHwnd;
            public string elementName;
            public string shortType;
            public bool hasValuePattern;
            public bool isReadOnly;
            public IUIAutomationInvokePattern invokePat;
            public IUIAutomationValuePattern valuePat;
            public IUIAutomationTogglePattern togglePat;
            public IUIAutomationSelectionItemPattern selectPat;
            public IUIAutomationExpandCollapsePattern expandPat;
            public DateTime cachedUtc;
        }

        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, CachedUiaTarget> _cache = new Dictionary<string, CachedUiaTarget>();
        private static readonly Queue<string> _cacheOrder = new Queue<string>();
        private static long _cacheHits = 0;

        public static void EnsureInitialized() {
            if (_uia != null) return;
            lock (_initLock) {
                if (_uia != null) return;
                CUIAutomation8 com = new CUIAutomation8();
                IUIAutomation2 u2 = (IUIAutomation2)com;
                u2.ConnectionTimeout = 1500u;
                u2.TransactionTimeout = 2500u;
                u2.AutoSetFocus = 0;

                IUIAutomationCacheRequest cr = u2.CreateCacheRequest();
                cr.TreeScope = TreeScope.TreeScope_Element;
                cr.AddProperty(Prop_Name);
                cr.AddProperty(Prop_ControlType);
                cr.AddProperty(Prop_AutomationId);
                cr.AddProperty(Prop_NativeWindowHandle);
                cr.AddProperty(Prop_IsEnabled);
                cr.AddProperty(Prop_BoundingRectangle);
                cr.AddProperty(Prop_IsValuePatternAvailable);
                cr.AddProperty(Prop_ValueIsReadOnly);
                cr.AddProperty(Prop_IsInvokePatternAvailable);
                cr.AddProperty(Prop_IsTogglePatternAvailable);
                cr.AddProperty(Prop_IsSelectionItemPatternAvailable);
                cr.AddProperty(Prop_IsExpandCollapsePatternAvailable);
                cr.AddProperty(Prop_IsTextPatternAvailable);
                cr.AddPattern(Pat_Invoke);
                cr.AddPattern(Pat_Value);
                cr.AddPattern(Pat_Toggle);
                cr.AddPattern(Pat_SelectionItem);
                cr.AddPattern(Pat_ExpandCollapse);

                IUIAutomationCacheRequest tcr = cr.Clone();
                tcr.AddProperty(Prop_ValueValue);
                tcr.AddProperty(Prop_ToggleState);

                IUIAutomationCondition[] conds = new IUIAutomationCondition[] {
                    u2.CreatePropertyCondition(Prop_IsInvokePatternAvailable, true),
                    u2.CreatePropertyCondition(Prop_IsValuePatternAvailable, true),
                    u2.CreatePropertyCondition(Prop_IsTogglePatternAvailable, true),
                    u2.CreatePropertyCondition(Prop_IsSelectionItemPatternAvailable, true),
                    u2.CreatePropertyCondition(Prop_IsExpandCollapsePatternAvailable, true),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_Button),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_Edit),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_CheckBox),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_ComboBox),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_ListItem),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_MenuItem),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_TabItem),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_Hyperlink),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_RadioButton),
                    u2.CreatePropertyCondition(Prop_ControlType, CT_Document)
                };
                _interactiveCond = u2.CreateOrConditionFromArray(conds);
                _baseCacheReq = cr;
                _treeCacheReq = tcr;
                _uia = u2;
            }
        }

        public static int GetCacheCount() {
            lock (_cacheLock) return _cache.Count;
        }

        public static long GetCacheHits() {
            return Interlocked.Read(ref _cacheHits);
        }

        public static void ClearCache() {
            lock (_cacheLock) {
                _cache.Clear();
                _cacheOrder.Clear();
            }
        }

        private static string ShortControlType(int ct) {
            if (ct == CT_Button) return "Button";
            if (ct == CT_CheckBox) return "CheckBox";
            if (ct == CT_ComboBox) return "ComboBox";
            if (ct == CT_Edit) return "Edit";
            if (ct == CT_Hyperlink) return "Hyperlink";
            if (ct == CT_ListItem) return "ListItem";
            if (ct == CT_List) return "List";
            if (ct == CT_MenuItem) return "MenuItem";
            if (ct == CT_RadioButton) return "RadioButton";
            if (ct == CT_TabItem) return "TabItem";
            if (ct == CT_Text) return "Text";
            if (ct == CT_ToolBar) return "ToolBar";
            if (ct == CT_TreeItem) return "TreeItem";
            if (ct == CT_Document) return "Document";
            if (ct == CT_Window) return "Window";
            if (ct == CT_Pane) return "Pane";
            return "Control_" + ct;
        }

        private static int ParseControlTypeId(string ct) {
            if (string.IsNullOrEmpty(ct)) return 0;
            string s = ct.Trim().ToLowerInvariant();
            if (s == "button") return CT_Button;
            if (s == "checkbox") return CT_CheckBox;
            if (s == "combobox") return CT_ComboBox;
            if (s == "edit") return CT_Edit;
            if (s == "hyperlink") return CT_Hyperlink;
            if (s == "listitem") return CT_ListItem;
            if (s == "list") return CT_List;
            if (s == "menuitem") return CT_MenuItem;
            if (s == "radiobutton") return CT_RadioButton;
            if (s == "tabitem") return CT_TabItem;
            if (s == "text") return CT_Text;
            if (s == "toolbar") return CT_ToolBar;
            if (s == "treeitem") return CT_TreeItem;
            if (s == "document") return CT_Document;
            if (s == "window") return CT_Window;
            if (s == "pane") return CT_Pane;
            return 0;
        }

        private static bool AsBool(object v, bool def) {
            if (v == null) return def;
            if (v is bool) return (bool)v;
            if (v is int) return ((int)v) != 0;
            bool b;
            if (bool.TryParse(v.ToString(), out b)) return b;
            return def;
        }

        private static string ToggleToString(ToggleState ts) {
            if (ts == ToggleState.ToggleState_On) return "On";
            if (ts == ToggleState.ToggleState_Off) return "Off";
            return "Indeterminate";
        }

        private static string BuildKey(long hwnd, string name, string controlType, string automationId, bool exact) {
            return hwnd.ToString() + "\n" + (automationId ?? "") + "\n" + (controlType ?? "") + "\n" + (name ?? "") + "\n" + (exact ? "1" : "0");
        }

        private static CachedUiaTarget BuildTargetFromCachedEl(long hwnd, string key, IUIAutomationElement el) {
            CachedUiaTarget t = new CachedUiaTarget();
            t.hwnd = hwnd;
            t.key = key;
            t.element = el;
            t.cachedUtc = DateTime.UtcNow;
            try { t.nativeHwnd = el.CachedNativeWindowHandle.ToInt32(); } catch { t.nativeHwnd = 0; }
            try { t.elementName = el.CachedName ?? ""; } catch { t.elementName = ""; }
            try { t.shortType = ShortControlType(el.CachedControlType); } catch { t.shortType = "Unknown"; }
            try { t.hasValuePattern = AsBool(el.GetCachedPropertyValue(Prop_IsValuePatternAvailable), false); } catch { t.hasValuePattern = false; }
            try { t.isReadOnly = AsBool(el.GetCachedPropertyValue(Prop_ValueIsReadOnly), false); } catch { t.isReadOnly = false; }
            try { t.invokePat = el.GetCachedPattern(Pat_Invoke) as IUIAutomationInvokePattern; } catch { t.invokePat = null; }
            try { t.valuePat = el.GetCachedPattern(Pat_Value) as IUIAutomationValuePattern; } catch { t.valuePat = null; }
            try { t.togglePat = el.GetCachedPattern(Pat_Toggle) as IUIAutomationTogglePattern; } catch { t.togglePat = null; }
            try { t.selectPat = el.GetCachedPattern(Pat_SelectionItem) as IUIAutomationSelectionItemPattern; } catch { t.selectPat = null; }
            try { t.expandPat = el.GetCachedPattern(Pat_ExpandCollapse) as IUIAutomationExpandCollapsePattern; } catch { t.expandPat = null; }
            if (t.valuePat != null) t.hasValuePattern = true;
            return t;
        }

        private static void StoreTarget(string key, CachedUiaTarget entry) {
            lock (_cacheLock) {
                if (!_cache.ContainsKey(key)) _cacheOrder.Enqueue(key);
                _cache[key] = entry;
                while (_cacheOrder.Count > 256) {
                    string old = _cacheOrder.Dequeue();
                    _cache.Remove(old);
                }
            }
        }

        private static void InvalidateKey(string key) {
            if (string.IsNullOrEmpty(key)) return;
            lock (_cacheLock) _cache.Remove(key);
        }

        private static CachedUiaTarget TryGetCached(long hwnd, string key, string name, string automationId, bool exact) {
            CachedUiaTarget entry;
            lock (_cacheLock) {
                if (!_cache.TryGetValue(key, out entry)) return null;
            }
            if (entry.nativeHwnd != 0) {
                if (!Win32.IsChildWindow(hwnd, entry.nativeHwnd)) {
                    InvalidateKey(key);
                    return null;
                }
                if (string.IsNullOrEmpty(automationId) && !string.IsNullOrEmpty(name)) {
                    string txt;
                    if (!Win32.TryGetNativeText(entry.nativeHwnd, out txt)) {
                        InvalidateKey(key);
                        return null;
                    }
                    bool m = exact
                        ? string.Equals(txt ?? "", name, StringComparison.OrdinalIgnoreCase)
                        : (txt ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!m) {
                        InvalidateKey(key);
                        return null;
                    }
                }
                Interlocked.Increment(ref _cacheHits);
                return entry;
            }
            // Windowless WPF/Electron/UWP element: 15s TTL + single lightweight bounding rect check
            if ((DateTime.UtcNow - entry.cachedUtc).TotalMilliseconds > 15000.0) {
                InvalidateKey(key);
                return null;
            }
            try {
                tagRECT rc = entry.element.CurrentBoundingRectangle;
                if (rc.right <= rc.left && rc.bottom <= rc.top) {
                    InvalidateKey(key);
                    return null;
                }
                if (string.IsNullOrEmpty(automationId) && !string.IsNullOrEmpty(name)) {
                    string cn = entry.element.CurrentName ?? "";
                    bool m = exact
                        ? string.Equals(cn, name, StringComparison.OrdinalIgnoreCase)
                        : cn.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!m) {
                        InvalidateKey(key);
                        return null;
                    }
                }
                Interlocked.Increment(ref _cacheHits);
                return entry;
            } catch {
                InvalidateKey(key);
                return null;
            }
        }

        private static bool IsHeavyWebWindowClass(string cls) {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase) ||
                   cls.StartsWith("CefBrowserWindow", StringComparison.OrdinalIgnoreCase) ||
                   cls.StartsWith("MozillaWindowClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.StartsWith("Intermediate D3D Window", StringComparison.OrdinalIgnoreCase);
        }

        private static void TryCollectCachedElement(
            long hwnd,
            IUIAutomationElement el,
            bool interactiveOnly,
            bool compact,
            int maxNodes,
            bool viewportOnly,
            WindowInfo winRect,
            List<Dictionary<string, object>> nodes,
            out int cxOut,
            out int cyOut,
            out int wOut,
            out int hOut,
            out int ctOut
        ) {
            cxOut = 0; cyOut = 0; wOut = 0; hOut = 0; ctOut = 0;
            string elName = "";
            try { elName = el.CachedName ?? ""; } catch {}
            string aid = "";
            try { aid = el.CachedAutomationId ?? ""; } catch {}
            int ctId = 0;
            try { ctId = el.CachedControlType; } catch {}
            ctOut = ctId;
            string ctName = ShortControlType(ctId);

            tagRECT br = new tagRECT();
            try { br = el.CachedBoundingRectangle; } catch {}
            int w = Math.Max(0, br.right - br.left);
            int h = Math.Max(0, br.bottom - br.top);
            wOut = w; hOut = h;
            cxOut = br.left + w / 2;
            cyOut = br.top + h / 2;

            if (!string.IsNullOrEmpty(aid)) {
                string k1 = BuildKey(hwnd, null, null, aid, false);
                StoreTarget(k1, BuildTargetFromCachedEl(hwnd, k1, el));
            }

            if (nodes.Count >= maxNodes) return;

            if (viewportOnly && winRect != null && winRect.width > 0 && winRect.height > 0) {
                if (w <= 0 || h <= 0) return;
                if (br.right < winRect.x || br.left > winRect.x + winRect.width ||
                    br.bottom < winRect.y || br.top > winRect.y + winRect.height) {
                    return;
                }
            }

            bool hasInv = AsBool(el.GetCachedPropertyValue(Prop_IsInvokePatternAvailable), false);
            bool hasVal = AsBool(el.GetCachedPropertyValue(Prop_IsValuePatternAvailable), false);
            bool hasTog = AsBool(el.GetCachedPropertyValue(Prop_IsTogglePatternAvailable), false);
            bool hasSel = AsBool(el.GetCachedPropertyValue(Prop_IsSelectionItemPatternAvailable), false);
            bool hasExp = AsBool(el.GetCachedPropertyValue(Prop_IsExpandCollapsePatternAvailable), false);

            bool isInter = hasInv || hasVal || hasTog || hasSel || hasExp ||
                           ctId == CT_Button || ctId == CT_Edit || ctId == CT_CheckBox ||
                           ctId == CT_ComboBox || ctId == CT_ListItem || ctId == CT_MenuItem ||
                           ctId == CT_TabItem || ctId == CT_Hyperlink || ctId == CT_RadioButton ||
                           ctId == CT_Document || ctId == CT_TreeItem;
            if (interactiveOnly && !isInter) return;

            Dictionary<string, object> n = new Dictionary<string, object>();
            n["controlType"] = ctName;
            n["name"] = elName;
            if (aid.Length > 0) n["automationId"] = aid;

            string val = null;
            if (hasVal) {
                object vv = el.GetCachedPropertyValue(Prop_ValueValue);
                if (vv != null && !(vv is COMException)) val = vv.ToString();
            } else if (hasTog) {
                object ts = el.GetCachedPropertyValue(Prop_ToggleState);
                if (ts is ToggleState) val = ToggleToString((ToggleState)ts);
                else if (ts is int) val = ToggleToString((ToggleState)(int)ts);
            }
            if (val != null) n["value"] = val;

            n["cx"] = cxOut;
            n["cy"] = cyOut;

            if (!compact) {
                n["enabled"] = (el.CachedIsEnabled != 0);
                try { n["nativeHwnd"] = el.CachedNativeWindowHandle.ToInt32(); } catch {}
                n["w"] = w;
                n["h"] = h;
                List<string> pats = new List<string>();
                if (hasInv) pats.Add("Invoke");
                if (hasVal) pats.Add("Value");
                if (hasTog) pats.Add("Toggle");
                if (hasSel) pats.Add("Select");
                if (hasExp) pats.Add("ExpandCollapse");
                n["patterns"] = pats;
            }
            nodes.Add(n);
        }

        private sealed class BfsQueueItem {
            public IUIAutomationElement el;
            public int depth;
        }

        private static Dictionary<string, object> ReadTreeBoundedBfs(
            long hwnd,
            WindowInfo winRect,
            IUIAutomationElement root,
            int maxNodes,
            bool interactiveOnly,
            bool compact,
            int maxDepth,
            int timeBudgetMs,
            bool viewportOnly,
            Stopwatch sw
        ) {
            List<Dictionary<string, object>> nodes = new List<Dictionary<string, object>>(Math.Min(maxNodes, 120));
            Queue<BfsQueueItem> q = new Queue<BfsQueueItem>();
            BfsQueueItem start = new BfsQueueItem();
            start.el = root;
            start.depth = 0;
            q.Enqueue(start);

            int visitedContainers = 0;
            int totalSeen = 0;
            bool budgetHit = false;

            while (q.Count > 0) {
                if (nodes.Count >= maxNodes) break;
                if (sw.ElapsedMilliseconds >= timeBudgetMs) {
                    budgetHit = true;
                    break;
                }

                BfsQueueItem cur = q.Dequeue();
                if (cur.depth >= maxDepth) continue;
                visitedContainers++;

                IUIAutomationElementArray children = null;
                try {
                    children = cur.el.FindAllBuildCache(TreeScope.TreeScope_Children, _uia.ControlViewCondition, _treeCacheReq);
                } catch {
                    continue;
                }
                if (children == null) continue;

                int cLen = children.Length;
                int childCap = Math.Min(cLen, 160);
                for (int i = 0; i < childCap; i++) {
                    if (nodes.Count >= maxNodes) break;
                    if (sw.ElapsedMilliseconds >= timeBudgetMs) {
                        budgetHit = true;
                        break;
                    }
                    try {
                        IUIAutomationElement child = children.GetElement(i);
                        totalSeen++;
                        int cx, cy, w, h, ctId;
                        TryCollectCachedElement(hwnd, child, interactiveOnly, compact, maxNodes, viewportOnly, winRect, nodes, out cx, out cy, out w, out h, out ctId);

                        if (cur.depth + 1 < maxDepth && nodes.Count < maxNodes) {
                            bool inViewportOrWrapper = (!viewportOnly || winRect == null || winRect.width <= 0) ||
                                                       (w > 0 && h > 0 && cx >= winRect.x - 40 && cx <= winRect.x + winRect.width + 40 && cy >= winRect.y - 40 && cy <= winRect.y + winRect.height + 40) ||
                                                       (w == 0 && h == 0 && cur.depth <= 3 && (ctId == CT_Pane || ctId == CT_Document || ctId == CT_Window || ctId == 50026));
                            bool containerType = (ctId == CT_Pane || ctId == CT_Document || ctId == CT_Window ||
                                                  ctId == CT_ToolBar || ctId == CT_List || ctId == 50026 ||
                                                  ctId == 50018 || ctId == 50009 || ctId == 50023);
                            if (inViewportOrWrapper && (containerType || w >= 60 || h >= 30 || cur.depth <= 2)) {
                                BfsQueueItem nxt = new BfsQueueItem();
                                nxt.el = child;
                                nxt.depth = cur.depth + 1;
                                q.Enqueue(nxt);
                            }
                        }
                    } catch {}
                }
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["hwnd"] = hwnd;
            res["scanMode"] = "bounded_bfs";
            res["maxDepth"] = maxDepth;
            res["budgetHit"] = budgetHit;
            res["visitedContainers"] = visitedContainers;
            res["count"] = nodes.Count;
            res["totalMatched"] = totalSeen;
            res["elements"] = nodes;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        public static Dictionary<string, object> ReadTree(long hwnd, int maxNodes, bool interactiveOnly, bool compact) {
            return ReadTree(hwnd, maxNodes, interactiveOnly, compact, 0, 0, false);
        }

        public static Dictionary<string, object> ReadTree(long hwnd, int maxNodes, bool interactiveOnly, bool compact, int maxDepth, int timeBudgetMs, bool viewportOnly) {
            Stopwatch sw = Stopwatch.StartNew();
            EnsureInitialized();
            if (maxNodes <= 0) maxNodes = 120;

            WindowInfo winInfo = Win32.GetWindowInfoByHwnd(hwnd);
            IUIAutomationElement root = _uia.ElementFromHandle(new IntPtr(hwnd));
            if (root == null) throw new Exception("UIA3 root not found for hwnd=" + hwnd);

            bool isHeavyWeb = (winInfo != null && IsHeavyWebWindowClass(winInfo.className));
            if (maxDepth > 0 || timeBudgetMs > 0 || viewportOnly || isHeavyWeb) {
                int effDepth = maxDepth > 0 ? maxDepth : 8;
                int effBudget = timeBudgetMs > 0 ? timeBudgetMs : 180;
                bool effViewport = viewportOnly || isHeavyWeb;
                return ReadTreeBoundedBfs(hwnd, winInfo, root, maxNodes, interactiveOnly, compact, effDepth, effBudget, effViewport, sw);
            }

            // ControlViewCondition single-predicate scan (6x faster than 15-branch OrCondition across COM)
            IUIAutomationElementArray arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, _uia.ControlViewCondition, _treeCacheReq);

            int totalFound = arr != null ? arr.Length : 0;
            int scanCap = Math.Min(totalFound, 1000);
            List<Dictionary<string, object>> nodes = new List<Dictionary<string, object>>(Math.Min(scanCap, maxNodes));

            for (int i = 0; i < scanCap; i++) {
                try {
                    IUIAutomationElement el = arr.GetElement(i);
                    int cx, cy, w, h, ctId;
                    TryCollectCachedElement(hwnd, el, interactiveOnly, compact, maxNodes, false, winInfo, nodes, out cx, out cy, out w, out h, out ctId);
                } catch {
                }
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["hwnd"] = hwnd;
            res["scanMode"] = "full_descendants";
            res["count"] = nodes.Count;
            res["totalMatched"] = totalFound;
            res["elements"] = nodes;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        private static CachedUiaTarget FindTarget(long hwnd, string name, string controlType, string automationId, bool exact, bool bypassCache, out bool fromCache) {
            fromCache = false;
            EnsureInitialized();
            string key = BuildKey(hwnd, name, controlType, automationId, exact);
            if (!bypassCache) {
                CachedUiaTarget hit = TryGetCached(hwnd, key, name, automationId, exact);
                if (hit != null) {
                    fromCache = true;
                    return hit;
                }
            }

            IUIAutomationElement root = _uia.ElementFromHandle(new IntPtr(hwnd));
            if (root == null) return null;

            List<IUIAutomationCondition> parts = new List<IUIAutomationCondition>();
            if (!string.IsNullOrEmpty(automationId)) {
                parts.Add(_uia.CreatePropertyConditionEx(Prop_AutomationId, automationId, PropertyConditionFlags.PropertyConditionFlags_IgnoreCase));
            }
            int ctId = ParseControlTypeId(controlType);
            if (ctId != 0) {
                parts.Add(_uia.CreatePropertyCondition(Prop_ControlType, ctId));
            }
            if (!string.IsNullOrEmpty(name)) {
                PropertyConditionFlags flags = exact
                    ? PropertyConditionFlags.PropertyConditionFlags_IgnoreCase
                    : (PropertyConditionFlags.PropertyConditionFlags_IgnoreCase | PropertyConditionFlags.PropertyConditionFlags_MatchSubstring);
                parts.Add(_uia.CreatePropertyConditionEx(Prop_Name, name, flags));
            }

            IUIAutomationCondition cond = null;
            if (parts.Count == 1) cond = parts[0];
            else if (parts.Count > 1) cond = _uia.CreateAndConditionFromArray(parts.ToArray());

            if (cond != null) {
                IUIAutomationElement found = root.FindFirstBuildCache(TreeScope.TreeScope_Descendants, cond, _baseCacheReq);
                if (found != null) {
                    CachedUiaTarget t = BuildTargetFromCachedEl(hwnd, key, found);
                    StoreTarget(key, t);
                    return t;
                }
                return null;
            }
            return null;
        }

        public static bool ElementExists(long hwnd, string name, string controlType, string automationId, bool exact) {
            bool dummy;
            return FindTarget(hwnd, name, controlType, automationId, exact, false, out dummy) != null;
        }

        private static string ReadElementValueFast(CachedUiaTarget target) {
            if (target.nativeHwnd != 0 && (target.shortType == "Edit" || target.shortType == "Text" || target.shortType == "Document" || target.shortType == "Button")) {
                string nativeTxt;
                if (Win32.TryGetNativeText(target.nativeHwnd, out nativeTxt)) {
                    return nativeTxt;
                }
                if (Win32.IsWindow(new IntPtr(target.nativeHwnd))) {
                    throw new Exception("Target window hung (WM_GETTEXT timeout)");
                }
            }
            if (target.valuePat != null) {
                return target.valuePat.CurrentValue ?? "";
            }
            if (target.togglePat != null) {
                return ToggleToString(target.togglePat.CurrentToggleState);
            }
            try {
                object patObj = target.element.GetCurrentPattern(Pat_Value);
                if (patObj is IUIAutomationValuePattern) {
                    target.valuePat = (IUIAutomationValuePattern)patObj;
                    return target.valuePat.CurrentValue ?? "";
                }
            } catch {}
            try {
                object textObj = target.element.GetCurrentPattern(Pat_Text);
                if (textObj is IUIAutomationTextPattern) {
                    IUIAutomationTextRange dr = ((IUIAutomationTextPattern)textObj).DocumentRange;
                    if (dr != null) return dr.GetText(-1) ?? "";
                }
            } catch {}
            return target.element.CurrentName ?? "";
        }

        private static void ExecuteAction(CachedUiaTarget target, string act, string value, out string usedPattern, out string outValue) {
            usedPattern = "";
            outValue = null;
            IUIAutomationElement el = target.element;

            if (act == "click" || act == "invoke") {
                if (target.nativeHwnd != 0 && (target.shortType == "Button" || target.shortType == "CheckBox" || target.shortType == "RadioButton")) {
                    if (Win32.TryNativeButtonClick(target.nativeHwnd)) {
                        usedPattern = "Win32.BM_CLICK";
                        return;
                    }
                }
                if (target.invokePat != null) {
                    target.invokePat.Invoke();
                    usedPattern = "UIA3.Invoke";
                } else if (target.selectPat != null) {
                    target.selectPat.Select();
                    usedPattern = "UIA3.Select";
                } else if (target.togglePat != null) {
                    target.togglePat.Toggle();
                    usedPattern = "UIA3.Toggle";
                } else if (target.expandPat != null) {
                    if (target.expandPat.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Collapsed) target.expandPat.Expand();
                    else target.expandPat.Collapse();
                    usedPattern = "UIA3.ExpandCollapse";
                } else {
                    tagRECT br = el.CurrentBoundingRectangle;
                    int cx = (br.left + br.right) / 2;
                    int cy = (br.top + br.bottom) / 2;
                    Win32.ClickAt(cx, cy, "left", 1);
                    usedPattern = "BoundingClick";
                }
            } else if (act == "set_value") {
                if (!target.hasValuePattern) {
                    throw new Exception("Element does not support ValuePattern");
                }
                if (target.isReadOnly) {
                    throw new Exception("Element ValuePattern is read-only");
                }
                if (target.nativeHwnd != 0 && Win32.TrySetNativeText(target.nativeHwnd, value ?? "")) {
                    usedPattern = "Win32.WM_SETTEXT";
                    outValue = value ?? "";
                    return;
                }
                IUIAutomationValuePattern vp = target.valuePat;
                if (vp == null) {
                    vp = el.GetCurrentPattern(Pat_Value) as IUIAutomationValuePattern;
                    target.valuePat = vp;
                }
                if (vp == null) throw new Exception("Element does not support IUIAutomationValuePattern");
                vp.SetValue(value ?? "");
                usedPattern = "UIA3.Value.SetValue";
                outValue = value ?? "";
            } else if (act == "get_value") {
                outValue = ReadElementValueFast(target);
                usedPattern = (target.nativeHwnd != 0 && (target.shortType == "Edit" || target.shortType == "Text" || target.shortType == "Document" || target.shortType == "Button"))
                    ? "Win32.WM_GETTEXT"
                    : "UIA3.ReadValue";
            } else if (act == "toggle") {
                if (target.nativeHwnd != 0 && target.shortType == "CheckBox" && Win32.TryNativeButtonClick(target.nativeHwnd)) {
                    usedPattern = "Win32.BM_CLICK";
                    if (target.togglePat != null) outValue = ToggleToString(target.togglePat.CurrentToggleState);
                    return;
                }
                IUIAutomationTogglePattern tp = target.togglePat;
                if (tp == null) {
                    tp = el.GetCurrentPattern(Pat_Toggle) as IUIAutomationTogglePattern;
                    target.togglePat = tp;
                }
                if (tp == null) throw new Exception("Element does not support IUIAutomationTogglePattern");
                tp.Toggle();
                usedPattern = "UIA3.Toggle";
                outValue = ToggleToString(tp.CurrentToggleState);
            } else if (act == "select") {
                IUIAutomationSelectionItemPattern sp = target.selectPat;
                if (sp == null) {
                    sp = el.GetCurrentPattern(Pat_SelectionItem) as IUIAutomationSelectionItemPattern;
                    target.selectPat = sp;
                }
                if (sp == null) throw new Exception("Element does not support SelectionItemPattern");
                sp.Select();
                usedPattern = "UIA3.Select";
            } else if (act == "expand" || act == "collapse") {
                IUIAutomationExpandCollapsePattern ep = target.expandPat;
                if (ep == null) {
                    ep = el.GetCurrentPattern(Pat_ExpandCollapse) as IUIAutomationExpandCollapsePattern;
                    target.expandPat = ep;
                }
                if (ep == null) throw new Exception("Element does not support ExpandCollapsePattern");
                if (act == "expand") ep.Expand(); else ep.Collapse();
                usedPattern = "UIA3." + act;
            } else if (act == "focus") {
                el.SetFocus();
                usedPattern = "UIA3.SetFocus";
            } else {
                throw new Exception("Unknown UIA action: " + act);
            }
        }

        public static Dictionary<string, object> PerformAction(long hwnd, string action, string name, string controlType, string automationId, string value, bool exact) {
            Stopwatch sw = Stopwatch.StartNew();
            bool fromCache;
            CachedUiaTarget target = FindTarget(hwnd, name, controlType, automationId, exact, false, out fromCache);
            if (target == null) {
                Dictionary<string, object> miss = new Dictionary<string, object>();
                miss["ok"] = false;
                miss["error"] = "UIA_ELEMENT_NOT_FOUND";
                miss["name"] = name ?? "";
                miss["automationId"] = automationId ?? "";
                miss["controlType"] = controlType ?? "";
                miss["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return miss;
            }

            string act = string.IsNullOrEmpty(action) ? "click" : action.ToLowerInvariant();
            string usedPattern;
            string outValue;

            try {
                ExecuteAction(target, act, value, out usedPattern, out outValue);
            } catch (Exception ex) {
                if (!fromCache || sw.ElapsedMilliseconds >= 400 || (ex.Message != null && ex.Message.IndexOf("hung", StringComparison.OrdinalIgnoreCase) >= 0)) throw;
                InvalidateKey(target.key);
                bool dummy;
                target = FindTarget(hwnd, name, controlType, automationId, exact, true, out dummy);
                if (target == null) throw ex;
                ExecuteAction(target, act, value, out usedPattern, out outValue);
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["action"] = act;
            res["elementName"] = (act == "get_value" && outValue != null) ? outValue : target.elementName;
            res["controlType"] = target.shortType;
            res["usedPattern"] = usedPattern;
            res["cached"] = fromCache;
            if (outValue != null) res["value"] = outValue;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        public static List<Dictionary<string, object>> ListTrayIcons(bool includeOverflow) {
            EnsureInitialized();
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            List<WindowInfo> trayWins = Win32.ListWindows("explorer", true);
            for (int w = 0; w < trayWins.Count; w++) {
                WindowInfo tw = trayWins[w];
                if (tw.className == "Shell_TrayWnd" || (includeOverflow && tw.className == "NotifyIconOverflowWindow")) {
                    IUIAutomationElement root = _uia.ElementFromHandle(new IntPtr(tw.hwnd));
                    if (root == null) continue;
                    IUIAutomationCondition btnCond = _uia.CreatePropertyCondition(Prop_ControlType, CT_Button);
                    IUIAutomationElementArray arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, btnCond, _baseCacheReq);
                    if (arr == null) continue;
                    int len = Math.Min(arr.Length, 80);
                    for (int i = 0; i < len; i++) {
                        try {
                            IUIAutomationElement el = arr.GetElement(i);
                            string n = el.CachedName ?? "";
                            if (string.IsNullOrWhiteSpace(n)) continue;
                            tagRECT br = el.CachedBoundingRectangle;
                            int bw = Math.Max(0, br.right - br.left);
                            int bh = Math.Max(0, br.bottom - br.top);
                            if (bw <= 0 || bh <= 0) continue;
                            Dictionary<string, object> it = new Dictionary<string, object>();
                            it["name"] = n;
                            it["source"] = tw.className;
                            it["cx"] = br.left + bw / 2;
                            it["cy"] = br.top + bh / 2;
                            it["w"] = bw;
                            it["h"] = bh;
                            items.Add(it);
                        } catch {}
                    }
                }
            }
            return items;
        }

        public static Dictionary<string, object> ClickTrayIcon(string name, bool dblClick, bool rightClick) {
            Stopwatch sw = Stopwatch.StartNew();
            if (string.IsNullOrWhiteSpace(name)) throw new Exception("Missing tray icon name");
            List<Dictionary<string, object>> icons = ListTrayIcons(true);
            for (int i = 0; i < icons.Count; i++) {
                string n = icons[i]["name"].ToString();
                if (n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) {
                    int cx = (int)icons[i]["cx"];
                    int cy = (int)icons[i]["cy"];
                    bool curRes, fgRes;
                    Win32.RunGuardedHardware(0, 600, false, delegate() {
                        Win32.ClickAt(cx, cy, rightClick ? "right" : "left", dblClick ? 2 : 1, false);
                    }, out curRes, out fgRes);
                    sw.Stop();
                    Dictionary<string, object> ok = new Dictionary<string, object>();
                    ok["ok"] = true;
                    ok["clickedName"] = n;
                    ok["cx"] = cx;
                    ok["cy"] = cy;
                    ok["cursorRestored"] = curRes;
                    ok["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                    return ok;
                }
            }
            // Try expanding notification chevron once if icon wasn't visible yet
            for (int i = 0; i < icons.Count; i++) {
                string n = icons[i]["name"].ToString();
                if (n.IndexOf("通知", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("chevron", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("overflow", StringComparison.OrdinalIgnoreCase) >= 0) {
                    int ovX = (int)icons[i]["cx"];
                    int ovY = (int)icons[i]["cy"];
                    bool c1, f1;
                    Win32.RunGuardedHardware(0, 600, false, delegate() {
                        Win32.ClickAt(ovX, ovY, "left", 1, false);
                    }, out c1, out f1);
                    Thread.Sleep(120);
                    List<Dictionary<string, object>> after = ListTrayIcons(true);
                    for (int j = 0; j < after.Count; j++) {
                        string n2 = after[j]["name"].ToString();
                        if (n2.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) {
                            int cx = (int)after[j]["cx"];
                            int cy = (int)after[j]["cy"];
                            bool c2, f2;
                            Win32.RunGuardedHardware(0, 600, false, delegate() {
                                Win32.ClickAt(cx, cy, rightClick ? "right" : "left", dblClick ? 2 : 1, false);
                            }, out c2, out f2);
                            sw.Stop();
                            Dictionary<string, object> ok2 = new Dictionary<string, object>();
                            ok2["ok"] = true;
                            ok2["clickedName"] = n2;
                            ok2["expandedOverflow"] = true;
                            ok2["cx"] = cx;
                            ok2["cy"] = cy;
                            ok2["cursorRestored"] = c2;
                            ok2["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                            return ok2;
                        }
                    }
                    break;
                }
            }
            sw.Stop();
            Dictionary<string, object> miss = new Dictionary<string, object>();
            miss["ok"] = false;
            miss["error"] = "TRAY_ICON_NOT_FOUND";
            miss["target"] = name;
            miss["icons"] = icons;
            miss["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return miss;
        }
    }
}
