using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace FastDesktop {
    internal static class CdpBridge {
        private sealed class PooledWs {
            public string wsUrl;
            public ClientWebSocket ws;
            public readonly object ioLock = new object();
            public int nextId = 1;
        }

        private static readonly JavaScriptSerializer Json = CreateSerializer();
        private static readonly object _poolLock = new object();
        private static readonly Dictionary<string, PooledWs> _pool = new Dictionary<string, PooledWs>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> _poolOrder = new Queue<string>();
        private static readonly int[] DefaultPorts = new int[] {
            9222, 9223, 9224, 9225, 9226, 9227, 9228, 9229, 9230, 9231, 9232, 9233, 9234, 9235
        };

        private static JavaScriptSerializer CreateSerializer() {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = int.MaxValue;
            return s;
        }

        public static int GetConnectionCount() {
            lock (_poolLock) return _pool.Count;
        }

        public static void CloseAll() {
            lock (_poolLock) {
                foreach (KeyValuePair<string, PooledWs> kv in _pool) {
                    DisposeWsQuiet(kv.Value);
                }
                _pool.Clear();
                _poolOrder.Clear();
            }
        }

        private static void DisposeWsQuiet(PooledWs p) {
            if (p == null || p.ws == null) return;
            try {
                if (p.ws.State == WebSocketState.Open) {
                    using (CancellationTokenSource cts = new CancellationTokenSource(200)) {
                        p.ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token).Wait(250);
                    }
                }
            } catch {}
            try { p.ws.Dispose(); } catch {}
            p.ws = null;
        }

        private static bool ProbeTcpPort(int port, int timeoutMs) {
            try {
                using (TcpClient tcp = new TcpClient()) {
                    IAsyncResult ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(timeoutMs);
                    if (!ok) return false;
                    tcp.EndConnect(ar);
                    return true;
                }
            } catch {
                return false;
            }
        }

        private static string HttpGetLocal(string url, int timeoutMs) {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8)) {
                return sr.ReadToEnd();
            }
        }

        private static List<Dictionary<string, object>> FetchPortTargets(int port, int timeoutMs) {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (!ProbeTcpPort(port, Math.Max(30, Math.Min(timeoutMs, 150)))) return list;
            try {
                string raw = HttpGetLocal("http://127.0.0.1:" + port + "/json/list", Math.Max(150, timeoutMs));
                ArrayList arr = Json.Deserialize<ArrayList>(raw);
                if (arr == null) return list;
                for (int i = 0; i < arr.Count; i++) {
                    Dictionary<string, object> item = arr[i] as Dictionary<string, object>;
                    if (item == null) continue;
                    string ws = StepRunner.GetString(item, "webSocketDebuggerUrl") ?? "";
                    if (string.IsNullOrEmpty(ws)) continue;
                    Dictionary<string, object> norm = new Dictionary<string, object>();
                    norm["port"] = port;
                    norm["id"] = StepRunner.GetString(item, "id") ?? "";
                    norm["type"] = StepRunner.GetString(item, "type") ?? "";
                    norm["title"] = StepRunner.GetString(item, "title") ?? "";
                    norm["url"] = StepRunner.GetString(item, "url") ?? "";
                    norm["wsUrl"] = ws;
                    list.Add(norm);
                }
            } catch {}
            return list;
        }

        public static Dictionary<string, object> Discover(int[] ports, int timeoutMs) {
            Stopwatch sw = Stopwatch.StartNew();
            if (ports == null || ports.Length == 0) ports = DefaultPorts;
            if (timeoutMs <= 0) timeoutMs = 120;

            List<Dictionary<string, object>>[] perPort = new List<Dictionary<string, object>>[ports.Length];
            int remaining = ports.Length;
            using (ManualResetEvent done = new ManualResetEvent(false)) {
                for (int i = 0; i < ports.Length; i++) {
                    int idx = i;
                    int p = ports[i];
                    Thread t = new Thread(delegate() {
                        try {
                            perPort[idx] = FetchPortTargets(p, timeoutMs);
                        } catch {
                            perPort[idx] = new List<Dictionary<string, object>>();
                        } finally {
                            if (Interlocked.Decrement(ref remaining) == 0) done.Set();
                        }
                    });
                    t.IsBackground = true;
                    t.Start();
                }
                done.WaitOne(Math.Max(600, timeoutMs * 4));
            }

            List<Dictionary<string, object>> all = new List<Dictionary<string, object>>();
            List<int> activePorts = new List<int>();
            for (int i = 0; i < ports.Length; i++) {
                List<Dictionary<string, object>> cur = perPort[i];
                if (cur != null && cur.Count > 0) {
                    activePorts.Add(ports[i]);
                    all.AddRange(cur);
                }
            }

            sw.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["count"] = all.Count;
            res["activePorts"] = activePorts;
            res["scannedPorts"] = ports;
            res["targets"] = all;
            res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
            return res;
        }

        private static string ResolveWsUrl(Dictionary<string, object> args) {
            string explicitWs = StepRunner.GetString(args, "wsUrl");
            if (!string.IsNullOrEmpty(explicitWs)) return explicitWs;

            int port = StepRunner.GetInt(args, "port", 9222);
            string titleFilter = StepRunner.GetString(args, "title");
            string urlFilter = StepRunner.GetString(args, "urlContains");

            List<Dictionary<string, object>> targets = FetchPortTargets(port, 400);
            if (targets.Count == 0 && !args.ContainsKey("port")) {
                Dictionary<string, object> disc = Discover(DefaultPorts, 120);
                object tObj;
                if (disc.TryGetValue("targets", out tObj) && tObj is List<Dictionary<string, object>>) {
                    targets = (List<Dictionary<string, object>>)tObj;
                }
            }
            if (targets.Count == 0) {
                throw new Exception("No debuggable CDP targets found on port " + port + " (launch browser/Electron app with --remote-debugging-port=" + port + ")");
            }

            Dictionary<string, object> best = null;
            for (int i = 0; i < targets.Count; i++) {
                Dictionary<string, object> t = targets[i];
                string tt = StepRunner.GetString(t, "title") ?? "";
                string uu = StepRunner.GetString(t, "url") ?? "";
                string ty = StepRunner.GetString(t, "type") ?? "";
                if (!string.IsNullOrEmpty(titleFilter) && tt.IndexOf(titleFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!string.IsNullOrEmpty(urlFilter) && uu.IndexOf(urlFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (ty == "page") return StepRunner.GetString(t, "wsUrl");
                if (best == null) best = t;
            }
            if (best != null) return StepRunner.GetString(best, "wsUrl");
            throw new Exception("No CDP target matched title/urlContains filter");
        }

        private static PooledWs GetOrConnect(string wsUrl, int timeoutMs) {
            lock (_poolLock) {
                PooledWs existing;
                if (_pool.TryGetValue(wsUrl, out existing)) {
                    if (existing.ws != null && existing.ws.State == WebSocketState.Open) return existing;
                    DisposeWsQuiet(existing);
                    _pool.Remove(wsUrl);
                }
            }

            ClientWebSocket ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            using (CancellationTokenSource cts = new CancellationTokenSource(Math.Max(1500, timeoutMs))) {
                ws.ConnectAsync(new Uri(wsUrl), cts.Token).GetAwaiter().GetResult();
            }

            PooledWs pw = new PooledWs();
            pw.wsUrl = wsUrl;
            pw.ws = ws;

            lock (_poolLock) {
                PooledWs prev;
                if (_pool.TryGetValue(wsUrl, out prev)) {
                    DisposeWsQuiet(prev);
                    _pool.Remove(wsUrl);
                } else {
                    _poolOrder.Enqueue(wsUrl);
                }
                _pool[wsUrl] = pw;
                while (_poolOrder.Count > 8) {
                    string oldUrl = _poolOrder.Dequeue();
                    PooledWs oldPw;
                    if (_pool.TryGetValue(oldUrl, out oldPw)) {
                        DisposeWsQuiet(oldPw);
                        _pool.Remove(oldUrl);
                    }
                }
            }
            return pw;
        }

        private static void DropPooled(string wsUrl) {
            lock (_poolLock) {
                PooledWs pw;
                if (_pool.TryGetValue(wsUrl, out pw)) {
                    DisposeWsQuiet(pw);
                    _pool.Remove(wsUrl);
                }
            }
        }

        public static Dictionary<string, object> SendCdpCommand(string wsUrl, string method, Dictionary<string, object> cmdParams, int timeoutMs) {
            if (timeoutMs <= 0) timeoutMs = 5000;
            PooledWs pw = GetOrConnect(wsUrl, timeoutMs);
            lock (pw.ioLock) {
                if (pw.ws == null || pw.ws.State != WebSocketState.Open) {
                    DropPooled(wsUrl);
                    pw = GetOrConnect(wsUrl, timeoutMs);
                }
                int id = pw.nextId++;
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["id"] = id;
                payload["method"] = method;
                payload["params"] = cmdParams ?? new Dictionary<string, object>();
                byte[] sendBytes = Encoding.UTF8.GetBytes(Json.Serialize(payload));

                try {
                    using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs)) {
                        pw.ws.SendAsync(new ArraySegment<byte>(sendBytes), WebSocketMessageType.Text, true, cts.Token).GetAwaiter().GetResult();

                        byte[] recvBuf = new byte[65536];
                        while (true) {
                            using (MemoryStream ms = new MemoryStream()) {
                                WebSocketReceiveResult r;
                                do {
                                    r = pw.ws.ReceiveAsync(new ArraySegment<byte>(recvBuf), cts.Token).GetAwaiter().GetResult();
                                    if (r.MessageType == WebSocketMessageType.Close) {
                                        throw new Exception("CDP WebSocket closed by target");
                                    }
                                    if (r.Count > 0) ms.Write(recvBuf, 0, r.Count);
                                } while (!r.EndOfMessage);

                                string msgText = Encoding.UTF8.GetString(ms.ToArray());
                                Dictionary<string, object> msg = Json.Deserialize<Dictionary<string, object>>(msgText);
                                if (msg != null && msg.ContainsKey("id")) {
                                    int msgId = StepRunner.GetInt(msg, "id", -1);
                                    if (msgId == id) {
                                        if (msg.ContainsKey("error")) {
                                            Dictionary<string, object> errObj = msg["error"] as Dictionary<string, object>;
                                            string errMsg = errObj != null ? (StepRunner.GetString(errObj, "message") ?? Json.Serialize(errObj)) : "CDP error";
                                            throw new Exception(errMsg);
                                        }
                                        object resObj;
                                        msg.TryGetValue("result", out resObj);
                                        return (resObj as Dictionary<string, object>) ?? new Dictionary<string, object>();
                                    }
                                }
                            }
                        }
                    }
                } catch {
                    DropPooled(wsUrl);
                    throw;
                }
            }
        }

        private static Dictionary<string, object> EvalJs(string wsUrl, string expr, bool awaitPromise, int timeoutMs) {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["expression"] = expr;
            p["returnByValue"] = true;
            p["awaitPromise"] = awaitPromise;
            Dictionary<string, object> raw = SendCdpCommand(wsUrl, "Runtime.evaluate", p, timeoutMs);

            Dictionary<string, object> outRes = new Dictionary<string, object>();
            object excObj;
            if (raw.TryGetValue("exceptionDetails", out excObj) && excObj != null) {
                outRes["ok"] = false;
                outRes["error"] = "CDP_JS_EXCEPTION";
                outRes["exception"] = excObj;
                return outRes;
            }
            outRes["ok"] = true;
            object rObj;
            if (raw.TryGetValue("result", out rObj) && rObj is Dictionary<string, object>) {
                Dictionary<string, object> rd = (Dictionary<string, object>)rObj;
                if (rd.ContainsKey("value")) outRes["value"] = rd["value"];
                else if (rd.ContainsKey("description")) outRes["value"] = rd["description"];
                else outRes["value"] = null;
                outRes["remoteType"] = StepRunner.GetString(rd, "type") ?? "";
            }
            return outRes;
        }

        public static Dictionary<string, object> HandleCdp(Dictionary<string, object> args) {
            Stopwatch sw = Stopwatch.StartNew();
            string act = (StepRunner.GetString(args, "action") ?? "discover").ToLowerInvariant();
            int timeoutMs = StepRunner.GetInt(args, "timeoutMs", 5000);

            if (act == "discover") {
                int[] ports = DefaultPorts;
                object[] rawPorts = StepRunner.GetArray(args, "ports");
                if (rawPorts != null && rawPorts.Length > 0) {
                    ports = new int[rawPorts.Length];
                    for (int i = 0; i < rawPorts.Length; i++) ports[i] = Convert.ToInt32(rawPorts[i]);
                } else if (args != null && args.ContainsKey("port")) {
                    ports = new int[] { StepRunner.GetInt(args, "port", 9222) };
                }
                return Discover(ports, StepRunner.GetInt(args, "discoverTimeoutMs", 120));
            }

            string wsUrl = ResolveWsUrl(args);

            if (act == "eval") {
                string expr = StepRunner.GetString(args, "expression");
                if (string.IsNullOrEmpty(expr)) throw new Exception("Missing required parameter: expression");
                bool awaitP = StepRunner.GetBool(args, "awaitPromise", true);
                Dictionary<string, object> ev = EvalJs(wsUrl, expr, awaitP, timeoutMs);
                sw.Stop();
                ev["action"] = "eval";
                ev["wsUrl"] = wsUrl;
                ev["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return ev;
            }

            if (act == "navigate") {
                string url = StepRunner.GetString(args, "url");
                if (string.IsNullOrEmpty(url)) throw new Exception("Missing required parameter: url");
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["url"] = url;
                Dictionary<string, object> nr = SendCdpCommand(wsUrl, "Page.navigate", p, timeoutMs);
                sw.Stop();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = !nr.ContainsKey("errorText");
                res["action"] = "navigate";
                res["wsUrl"] = wsUrl;
                res["result"] = nr;
                res["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return res;
            }

            if (act == "dom_query") {
                int maxNodes = StepRunner.GetInt(args, "maxNodes", 60);
                string sel = StepRunner.GetString(args, "selector") ?? "a,button,input,textarea,select,[role=button],[role=textbox],[contenteditable=true]";
                string selJson = Json.Serialize(sel);
                string js = "(function(){" +
                    "var els=document.querySelectorAll(" + selJson + ");" +
                    "var out=[];" +
                    "for(var i=0;i<els.length&&out.length<" + maxNodes + ";i++){" +
                    "var e=els[i];var r=e.getBoundingClientRect();" +
                    "if(r.width<=0||r.height<=0)continue;" +
                    "var cs=getComputedStyle(e);if(cs.visibility==='hidden'||cs.display==='none')continue;" +
                    "var id=e.id?('#'+e.id):'';" +
                    "var tag=e.tagName.toLowerCase();" +
                    "var txt=(e.innerText||e.getAttribute('aria-label')||e.placeholder||'').trim().replace(/\\s+/g,' ').slice(0,80);" +
                    "out.push({tag:tag,id:e.id||'',selector:id||(tag+(e.name?('[name=\"'+e.name+'\"]'):'')),text:txt,value:e.value!==undefined?String(e.value).slice(0,80):null,cx:Math.round(r.left+r.width/2),cy:Math.round(r.top+r.height/2),w:Math.round(r.width),h:Math.round(r.height)});" +
                    "}return {count:out.length,url:location.href,title:document.title,elements:out};" +
                    "})()";
                Dictionary<string, object> ev = EvalJs(wsUrl, js, false, timeoutMs);
                sw.Stop();
                ev["action"] = "dom_query";
                ev["wsUrl"] = wsUrl;
                ev["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return ev;
            }

            if (act == "dom_click") {
                string sel = StepRunner.GetString(args, "selector");
                string txt = StepRunner.GetString(args, "text");
                if (string.IsNullOrEmpty(sel) && string.IsNullOrEmpty(txt)) {
                    throw new Exception("dom_click requires selector or text");
                }
                string selJson = Json.Serialize(sel ?? "");
                string txtJson = Json.Serialize(txt ?? "");
                string js = "(function(){" +
                    "var sel=" + selJson + ",txt=" + txtJson + ",el=null;" +
                    "if(sel){el=document.querySelector(sel);}" +
                    "if(!el&&txt){" +
                    "var cand=document.querySelectorAll('button,a,[role=button],input[type=button],input[type=submit],span,div');" +
                    "for(var i=0;i<cand.length;i++){var t=(cand[i].innerText||cand[i].value||cand[i].getAttribute('aria-label')||'').trim();if(t&&t.indexOf(txt)>=0){el=cand[i];break;}}" +
                    "}" +
                    "if(!el)return {found:false};" +
                    "el.scrollIntoView({block:'center',inline:'center'});" +
                    "if(el.focus)el.focus();" +
                    "el.click();" +
                    "var r=el.getBoundingClientRect();" +
                    "return {found:true,tag:el.tagName.toLowerCase(),text:(el.innerText||el.value||'').trim().slice(0,80),cx:Math.round(r.left+r.width/2),cy:Math.round(r.top+r.height/2)};" +
                    "})()";
                Dictionary<string, object> ev = EvalJs(wsUrl, js, false, timeoutMs);
                sw.Stop();
                bool found = false;
                object vObj;
                if (ev.TryGetValue("value", out vObj) && vObj is Dictionary<string, object>) {
                    found = StepRunner.GetBool((Dictionary<string, object>)vObj, "found", false);
                }
                ev["ok"] = StepRunner.GetBool(ev, "ok", false) && found;
                if (!found) ev["error"] = "DOM_ELEMENT_NOT_FOUND";
                ev["action"] = "dom_click";
                ev["wsUrl"] = wsUrl;
                ev["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return ev;
            }

            if (act == "dom_fill") {
                string sel = StepRunner.GetString(args, "selector");
                string val = StepRunner.GetString(args, "value") ?? StepRunner.GetString(args, "text") ?? "";
                if (string.IsNullOrEmpty(sel)) throw new Exception("dom_fill requires selector");
                string selJson = Json.Serialize(sel);
                string valJson = Json.Serialize(val);
                string js = "(function(){" +
                    "var el=document.querySelector(" + selJson + ");" +
                    "if(!el)return {found:false};" +
                    "el.scrollIntoView({block:'center'});" +
                    "if(el.focus)el.focus();" +
                    "var v=" + valJson + ";" +
                    "if(el.tagName==='TEXTAREA'){" +
                    "var d1=Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value');" +
                    "if(d1&&d1.set)d1.set.call(el,v);else el.value=v;" +
                    "}else if(el.tagName==='INPUT'){" +
                    "var d2=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');" +
                    "if(d2&&d2.set)d2.set.call(el,v);else el.value=v;" +
                    "}else if(el.isContentEditable){el.textContent=v;}else{el.value=v;}" +
                    "el.dispatchEvent(new Event('input',{bubbles:true}));" +
                    "el.dispatchEvent(new Event('change',{bubbles:true}));" +
                    "return {found:true,tag:el.tagName.toLowerCase(),length:v.length,value:(el.value!==undefined?el.value:el.textContent)};" +
                    "})()";
                Dictionary<string, object> ev = EvalJs(wsUrl, js, false, timeoutMs);
                sw.Stop();
                bool found = false;
                object vObj;
                if (ev.TryGetValue("value", out vObj) && vObj is Dictionary<string, object>) {
                    found = StepRunner.GetBool((Dictionary<string, object>)vObj, "found", false);
                }
                ev["ok"] = StepRunner.GetBool(ev, "ok", false) && found;
                if (!found) ev["error"] = "DOM_ELEMENT_NOT_FOUND";
                ev["action"] = "dom_fill";
                ev["wsUrl"] = wsUrl;
                ev["elapsedMs"] = (int)sw.ElapsedMilliseconds;
                return ev;
            }

            throw new Exception("Unsupported fast_cdp action: " + act);
        }
    }
}
