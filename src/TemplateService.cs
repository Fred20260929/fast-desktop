using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace FastDesktop {
    internal static class TemplateService {
        private sealed class CachedTemplate {
            public string key;
            public DateTime lastWriteUtc;
            public int w;
            public int h;
            public byte[] gray;
            public double mean;
            public double norm;
            public bool lowVariance;
            public int coarseDiv;
            public int cw;
            public int ch;
            public byte[] coarseGray;
            public double coarseMean;
            public double coarseNorm;
        }

        private sealed class CoarseCandidate {
            public int x;
            public int y;
            public double score;
        }

        private static readonly object _tplLock = new object();
        private static readonly Dictionary<string, CachedTemplate> _tplCache = new Dictionary<string, CachedTemplate>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> _tplOrder = new Queue<string>();

        public static int GetCacheCount() {
            lock (_tplLock) return _tplCache.Count;
        }

        public static void ClearCache() {
            lock (_tplLock) {
                _tplCache.Clear();
                _tplOrder.Clear();
            }
        }

        private static void InvalidatePath(string fullPath) {
            if (string.IsNullOrEmpty(fullPath)) return;
            lock (_tplLock) {
                _tplCache.Remove(fullPath);
            }
        }

        private static unsafe CachedTemplate LoadTemplate(string templatePath) {
            if (string.IsNullOrWhiteSpace(templatePath)) throw new Exception("Missing required parameter: templatePath");
            string fullPath = Path.GetFullPath(templatePath);
            if (!File.Exists(fullPath)) throw new Exception("Template file not found: " + fullPath);
            DateTime mtime = File.GetLastWriteTimeUtc(fullPath);

            lock (_tplLock) {
                CachedTemplate hit;
                if (_tplCache.TryGetValue(fullPath, out hit) && hit.lastWriteUtc == mtime) {
                    return hit;
                }
            }

            CachedTemplate tpl = new CachedTemplate();
            tpl.key = fullPath;
            tpl.lastWriteUtc = mtime;

            using (Bitmap bmp = new Bitmap(fullPath)) {
                int w = bmp.Width;
                int h = bmp.Height;
                if (w < 4 || h < 4) throw new Exception("Template image too small (min 4x4): " + w + "x" + h);
                tpl.w = w;
                tpl.h = h;
                int n = w * h;
                byte[] gray = new byte[n];

                Rectangle rect = new Rectangle(0, 0, w, h);
                BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try {
                    byte* basePtr = (byte*)bd.Scan0.ToPointer();
                    int stride = bd.Stride;
                    long sum = 0;
                    for (int y = 0; y < h; y++) {
                        byte* row = basePtr + y * stride;
                        int dstRow = y * w;
                        for (int x = 0; x < w; x++) {
                            int off = x * 4;
                            byte g = (byte)((row[off] * 29 + row[off + 1] * 150 + row[off + 2] * 77) >> 8);
                            gray[dstRow + x] = g;
                            sum += g;
                        }
                    }
                    double mean = (double)sum / n;
                    double sqSum = 0.0;
                    for (int i = 0; i < n; i++) {
                        double d = gray[i] - mean;
                        sqSum += d * d;
                    }
                    double norm = Math.Sqrt(sqSum);
                    tpl.gray = gray;
                    tpl.mean = mean;
                    tpl.norm = norm;
                    tpl.lowVariance = norm < (2.5 * Math.Sqrt(n));
                } finally {
                    bmp.UnlockBits(bd);
                }

                if (w >= 16 && h >= 16) {
                    int div = (w >= 24 && h >= 24) ? 4 : 2;
                    int cw = w / div;
                    int ch = h / div;
                    int cn = cw * ch;
                    byte[] cGray = new byte[cn];
                    long cSum = 0;
                    int divSq = div * div;
                    for (int cy = 0; cy < ch; cy++) {
                        int dRow = cy * cw;
                        int syBase = cy * div;
                        for (int cx = 0; cx < cw; cx++) {
                            int sxBase = cx * div;
                            int acc = 0;
                            for (int dy = 0; dy < div; dy++) {
                                int sIdx = (syBase + dy) * w + sxBase;
                                for (int dx = 0; dx < div; dx++) acc += tpl.gray[sIdx + dx];
                            }
                            int v = acc / divSq;
                            cGray[dRow + cx] = (byte)v;
                            cSum += v;
                        }
                    }
                    double cMean = (double)cSum / cn;
                    double cSq = 0.0;
                    for (int i = 0; i < cn; i++) {
                        double d = cGray[i] - cMean;
                        cSq += d * d;
                    }
                    tpl.coarseDiv = div;
                    tpl.cw = cw;
                    tpl.ch = ch;
                    tpl.coarseGray = cGray;
                    tpl.coarseMean = cMean;
                    tpl.coarseNorm = Math.Sqrt(cSq);
                }
            }

            lock (_tplLock) {
                if (!_tplCache.ContainsKey(fullPath)) _tplOrder.Enqueue(fullPath);
                _tplCache[fullPath] = tpl;
                while (_tplOrder.Count > 64) {
                    string old = _tplOrder.Dequeue();
                    _tplCache.Remove(old);
                }
            }
            return tpl;
        }

        public static unsafe Dictionary<string, object> CaptureTemplate(long hwnd, int roiX, int roiY, int roiW, int roiH, string savePath) {
            Stopwatch swTotal = Stopwatch.StartNew();
            if (string.IsNullOrWhiteSpace(savePath)) throw new Exception("Missing required parameter: savePath");
            string fullPath = Path.GetFullPath(savePath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            int w, h, capMs;
            string capSrc;
            byte[] copied;
            lock (Win32.CaptureLock) {
                CapturedDibInfo cap = Win32.CaptureWindowToDibLocked(hwnd, roiX, roiY, roiW, roiH);
                w = cap.roiWidth;
                h = cap.roiHeight;
                capMs = cap.captureMs;
                capSrc = cap.captureSource;
                if (w < 4 || h < 4) throw new Exception("Captured ROI too small for template: " + w + "x" + h);

                copied = new byte[w * h * 4];
                byte* srcBase = (byte*)cap.bits.ToPointer() + cap.bufOffY * cap.dibStride + cap.bufOffX * 4;
                int srcStride = cap.dibStride;
                int rowBytes = w * 4;
                fixed (byte* dstBase = copied) {
                    for (int y = 0; y < h; y++) {
                        byte* sr = srcBase + y * srcStride;
                        byte* dr = dstBase + y * rowBytes;
                        Buffer.MemoryCopy(sr, dr, rowBytes, rowBytes);
                        for (int x = 0; x < w; x++) {
                            dr[x * 4 + 3] = 255;
                        }
                    }
                }
            }

            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
                Rectangle rect = new Rectangle(0, 0, w, h);
                BitmapData bd = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try {
                    byte* outBase = (byte*)bd.Scan0.ToPointer();
                    int outStride = bd.Stride;
                    int rowBytes = w * 4;
                    fixed (byte* srcBuf = copied) {
                        for (int y = 0; y < h; y++) {
                            Buffer.MemoryCopy(srcBuf + y * rowBytes, outBase + y * outStride, outStride, rowBytes);
                        }
                    }
                } finally {
                    bmp.UnlockBits(bd);
                }
                bmp.Save(fullPath, ImageFormat.Png);
            }

            InvalidatePath(fullPath);
            swTotal.Stop();

            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["path"] = fullPath;
            res["width"] = w;
            res["height"] = h;
            res["captureSource"] = capSrc;
            res["captureMs"] = capMs;
            res["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
            return res;
        }

        private static double ComputeZnccAt(byte[] roiGray, int rw, int ox, int oy, byte[] tplGray, int tw, int th, double tplMean, double tplNorm) {
            int n = tw * th;
            long sumR = 0;
            for (int y = 0; y < th; y++) {
                int rIdx = (oy + y) * rw + ox;
                for (int x = 0; x < tw; x++) {
                    sumR += roiGray[rIdx + x];
                }
            }
            double rMean = (double)sumR / n;
            double cross = 0.0;
            double rSq = 0.0;
            for (int y = 0; y < th; y++) {
                int rIdx = (oy + y) * rw + ox;
                int tIdx = y * tw;
                for (int x = 0; x < tw; x++) {
                    double dr = roiGray[rIdx + x] - rMean;
                    double dt = tplGray[tIdx + x] - tplMean;
                    cross += dr * dt;
                    rSq += dr * dr;
                }
            }
            if (rSq <= 1e-6 || tplNorm <= 1e-6) return 0.0;
            double denom = Math.Sqrt(rSq) * tplNorm;
            if (denom <= 1e-9) return 0.0;
            double v = cross / denom;
            if (v > 1.0) v = 1.0;
            if (v < -1.0) v = -1.0;
            return v;
        }

        private static double ComputeSadSimAt(byte[] roiGray, int rw, int ox, int oy, byte[] tplGray, int tw, int th) {
            long sad = 0;
            for (int y = 0; y < th; y++) {
                int rIdx = (oy + y) * rw + ox;
                int tIdx = y * tw;
                for (int x = 0; x < tw; x++) {
                    int diff = roiGray[rIdx + x] - tplGray[tIdx + x];
                    if (diff < 0) diff = -diff;
                    sad += diff;
                }
            }
            return 1.0 - (sad / (tw * th * 255.0));
        }

        private static void InsertTopCandidate(List<CoarseCandidate> top, int x, int y, double score) {
            for (int i = 0; i < top.Count; i++) {
                if (Math.Abs(top[i].x - x) <= 3 && Math.Abs(top[i].y - y) <= 3) {
                    if (score > top[i].score) {
                        top[i].x = x;
                        top[i].y = y;
                        top[i].score = score;
                    }
                    return;
                }
            }
            CoarseCandidate cand = new CoarseCandidate();
            cand.x = x;
            cand.y = y;
            cand.score = score;
            if (top.Count < 8) {
                top.Add(cand);
                return;
            }
            int minIdx = 0;
            double minScore = top[0].score;
            for (int i = 1; i < top.Count; i++) {
                if (top[i].score < minScore) {
                    minScore = top[i].score;
                    minIdx = i;
                }
            }
            if (score > minScore) top[minIdx] = cand;
        }

        public static Dictionary<string, object> FindTemplate(
            long hwnd,
            string templatePath,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            double threshold,
            bool doClick,
            bool dblClick,
            bool rightClick,
            int offsetX,
            int offsetY
        ) {
            return FindTemplate(hwnd, templatePath, roiX, roiY, roiW, roiH, threshold, doClick, dblClick, rightClick, offsetX, offsetY, "background");
        }

        public static unsafe Dictionary<string, object> FindTemplate(
            long hwnd,
            string templatePath,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            double threshold,
            bool doClick,
            bool dblClick,
            bool rightClick,
            int offsetX,
            int offsetY,
            string inputMode
        ) {
            Stopwatch swTotal = Stopwatch.StartNew();
            if (threshold <= 0.0 || threshold > 1.0) threshold = 0.85;
            CachedTemplate tpl = LoadTemplate(templatePath);

            RectInfo winRect;
            int actualX, actualY, rw, rh, capMs;
            string capSrc;
            byte[] roiGray;
            byte[] coarseRoiGray = null;
            int crw = 0, crh = 0;

            bool useCoarse = (!tpl.lowVariance && tpl.coarseGray != null && tpl.cw >= 6 && tpl.ch >= 6 && tpl.coarseNorm > 1e-3);

            lock (Win32.CaptureLock) {
                CapturedDibInfo cap = Win32.CaptureWindowToDibLocked(hwnd, roiX, roiY, roiW, roiH);
                winRect = cap.winRect;
                actualX = cap.roiX;
                actualY = cap.roiY;
                rw = cap.roiWidth;
                rh = cap.roiHeight;
                capMs = cap.captureMs;
                capSrc = cap.captureSource;

                if (rw < tpl.w || rh < tpl.h) {
                    swTotal.Stop();
                    Dictionary<string, object> smallRes = new Dictionary<string, object>();
                    smallRes["ok"] = true;
                    smallRes["found"] = false;
                    smallRes["score"] = 0.0;
                    smallRes["reason"] = "TEMPLATE_LARGER_THAN_ROI";
                    smallRes["width"] = tpl.w;
                    smallRes["height"] = tpl.h;
                    smallRes["captureSource"] = capSrc;
                    smallRes["captureMs"] = capMs;
                    smallRes["matchMs"] = 0;
                    smallRes["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
                    return smallRes;
                }

                roiGray = new byte[rw * rh];
                byte* srcBase = (byte*)cap.bits.ToPointer() + cap.bufOffY * cap.dibStride + cap.bufOffX * 4;
                int srcStride = cap.dibStride;
                fixed (byte* gPtr = roiGray) {
                    for (int y = 0; y < rh; y++) {
                        byte* sr = srcBase + y * srcStride;
                        byte* dr = gPtr + y * rw;
                        for (int x = 0; x < rw; x++) {
                            int off = x * 4;
                            dr[x] = (byte)((sr[off] * 29 + sr[off + 1] * 150 + sr[off + 2] * 77) >> 8);
                        }
                    }
                }

                if (useCoarse && rw >= tpl.w && rh >= tpl.h && tpl.coarseDiv > 0) {
                    int div = tpl.coarseDiv;
                    crw = rw / div;
                    crh = rh / div;
                    if (crw >= tpl.cw && crh >= tpl.ch) {
                        coarseRoiGray = new byte[crw * crh];
                        int divSq = div * div;
                        for (int cy = 0; cy < crh; cy++) {
                            int dRow = cy * crw;
                            int syBase = cy * div;
                            for (int cx = 0; cx < crw; cx++) {
                                int sxBase = cx * div;
                                int acc = 0;
                                for (int dy = 0; dy < div; dy++) {
                                    int sIdx = (syBase + dy) * rw + sxBase;
                                    for (int dx = 0; dx < div; dx++) acc += roiGray[sIdx + dx];
                                }
                                coarseRoiGray[dRow + cx] = (byte)(acc / divSq);
                            }
                        }
                    } else {
                        useCoarse = false;
                    }
                }
            }

            Stopwatch swMatch = Stopwatch.StartNew();
            int maxOx = rw - tpl.w;
            int maxOy = rh - tpl.h;
            int bestX = 0;
            int bestY = 0;
            double bestScore = -1.0;

            if (tpl.lowVariance) {
                int bestCx = 0, bestCy = 0;
                for (int y = 0; y <= maxOy; y += 2) {
                    for (int x = 0; x <= maxOx; x += 2) {
                        double sc = ComputeSadSimAt(roiGray, rw, x, y, tpl.gray, tpl.w, tpl.h);
                        if (sc > bestScore) {
                            bestScore = sc;
                            bestCx = x;
                            bestCy = y;
                        }
                    }
                }
                int fx0 = Math.Max(0, bestCx - 2);
                int fx1 = Math.Min(maxOx, bestCx + 2);
                int fy0 = Math.Max(0, bestCy - 2);
                int fy1 = Math.Min(maxOy, bestCy + 2);
                bestX = bestCx;
                bestY = bestCy;
                for (int y = fy0; y <= fy1; y++) {
                    for (int x = fx0; x <= fx1; x++) {
                        double sc = ComputeSadSimAt(roiGray, rw, x, y, tpl.gray, tpl.w, tpl.h);
                        if (sc > bestScore) {
                            bestScore = sc;
                            bestX = x;
                            bestY = y;
                        }
                    }
                }
            } else if (useCoarse && coarseRoiGray != null) {
                List<CoarseCandidate> top = new List<CoarseCandidate>(8);
                int cMaxX = crw - tpl.cw;
                int cMaxY = crh - tpl.ch;
                int cStep = (tpl.coarseDiv == 2) ? 2 : 1;
                for (int cy = 0; cy <= cMaxY; cy += cStep) {
                    for (int cx = 0; cx <= cMaxX; cx += cStep) {
                        double sc = ComputeZnccAt(coarseRoiGray, crw, cx, cy, tpl.coarseGray, tpl.cw, tpl.ch, tpl.coarseMean, tpl.coarseNorm);
                        if (top.Count < 8 || sc > 0.25) {
                            InsertTopCandidate(top, cx, cy, sc);
                        }
                    }
                }
                int fineRad = tpl.coarseDiv + 1;
                for (int i = 0; i < top.Count; i++) {
                    int baseX = top[i].x * tpl.coarseDiv;
                    int baseY = top[i].y * tpl.coarseDiv;
                    int fx0 = Math.Max(0, baseX - fineRad);
                    int fx1 = Math.Min(maxOx, baseX + fineRad);
                    int fy0 = Math.Max(0, baseY - fineRad);
                    int fy1 = Math.Min(maxOy, baseY + fineRad);
                    for (int y = fy0; y <= fy1; y++) {
                        for (int x = fx0; x <= fx1; x++) {
                            double sc = ComputeZnccAt(roiGray, rw, x, y, tpl.gray, tpl.w, tpl.h, tpl.mean, tpl.norm);
                            if (sc > bestScore) {
                                bestScore = sc;
                                bestX = x;
                                bestY = y;
                            }
                        }
                    }
                }
            } else {
                List<CoarseCandidate> top = new List<CoarseCandidate>(8);
                for (int y = 0; y <= maxOy; y += 2) {
                    for (int x = 0; x <= maxOx; x += 2) {
                        double sc = ComputeZnccAt(roiGray, rw, x, y, tpl.gray, tpl.w, tpl.h, tpl.mean, tpl.norm);
                        if (top.Count < 8 || sc > 0.25) {
                            InsertTopCandidate(top, x, y, sc);
                        }
                    }
                }
                for (int i = 0; i < top.Count; i++) {
                    int fx0 = Math.Max(0, top[i].x - 2);
                    int fx1 = Math.Min(maxOx, top[i].x + 2);
                    int fy0 = Math.Max(0, top[i].y - 2);
                    int fy1 = Math.Min(maxOy, top[i].y + 2);
                    for (int y = fy0; y <= fy1; y++) {
                        for (int x = fx0; x <= fx1; x++) {
                            double sc = ComputeZnccAt(roiGray, rw, x, y, tpl.gray, tpl.w, tpl.h, tpl.mean, tpl.norm);
                            if (sc > bestScore) {
                                bestScore = sc;
                                bestX = x;
                                bestY = y;
                            }
                        }
                    }
                }
            }
            swMatch.Stop();

            if (bestScore < 0.0) bestScore = 0.0;
            bool found = bestScore >= threshold;
            int screenX = winRect.x + actualX + bestX;
            int screenY = winRect.y + actualY + bestY;
            int clickX = screenX + (tpl.w / 2) + offsetX;
            int clickY = screenY + (tpl.h / 2) + offsetY;

            bool clicked = false;
            string mode = string.IsNullOrEmpty(inputMode) ? "background" : inputMode.ToLowerInvariant();
            string modeUsed = "none";
            bool stoleFocus = false;
            bool movedMouse = false;
            bool curRestored = false;
            bool fgRestored = false;
            long childHwnd = 0;
            if (found && doClick) {
                string btn = rightClick ? "right" : "left";
                int cnt = dblClick ? 2 : 1;
                if (mode == "guarded_hardware") {
                    Win32.RunGuardedHardware(hwnd, 1200, true, delegate() {
                        Win32.ClickAt(clickX, clickY, btn, cnt, false);
                    }, out curRestored, out fgRestored);
                    modeUsed = "guarded_hardware";
                    movedMouse = true;
                } else if (mode == "hardware") {
                    Win32.ClickAt(clickX, clickY, btn, cnt, true);
                    modeUsed = "hardware";
                    movedMouse = true;
                    curRestored = true;
                } else {
                    Win32.BackgroundClickAt(hwnd, clickX, clickY, btn, cnt, out childHwnd);
                    modeUsed = "background";
                }
                clicked = true;
            }

            swTotal.Stop();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["found"] = found;
            res["score"] = Math.Round(bestScore, 4);
            res["threshold"] = threshold;
            res["x"] = screenX;
            res["y"] = screenY;
            res["cx"] = clickX;
            res["cy"] = clickY;
            res["width"] = tpl.w;
            res["height"] = tpl.h;
            res["clicked"] = clicked;
            res["inputModeUsed"] = modeUsed;
            res["stoleFocus"] = stoleFocus;
            res["movedMouse"] = movedMouse;
            if (curRestored) res["cursorRestored"] = true;
            if (fgRestored) res["focusRestored"] = true;
            if (childHwnd != 0) res["targetChildHwnd"] = childHwnd;
            res["captureSource"] = capSrc;
            res["captureMs"] = capMs;
            res["matchMs"] = (int)swMatch.ElapsedMilliseconds;
            res["elapsedMs"] = (int)swTotal.ElapsedMilliseconds;
            return res;
        }
    }
}
