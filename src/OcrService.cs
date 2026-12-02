using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace FastDesktop {
    public class OcrLineInfo {
        public string text;
        public int x;
        public int y;
        public int width;
        public int height;
        public int cx;
        public int cy;
    }

    public class OcrResultInfo {
        public RectInfo windowRect;
        public List<OcrLineInfo> lines;
        public string enhanceUsed;
        public int scaleUsed;
        public double avgLuma;
        public bool cacheHit;
        public string captureSource;
        public int captureMs;
        public int ocrMs;
        public int elapsedMs;
    }

    internal static class OcrService {
        private static readonly object InitLock = new object();
        private static bool _initialized = false;
        private static OcrEngine _ocrHant = null;
        private static OcrEngine _ocrHans = null;
        private static OcrEngine _ocrDefault = null;

        private sealed class CachedOcrFrame {
            public string key;
            public ulong hash;
            public int winX;
            public int winY;
            public RectInfo winRect;
            public List<OcrLineInfo> lines;
            public string enhanceUsed;
            public int scaleUsed;
            public double avgLuma;
        }

        private static readonly object _ocrCacheLock = new object();
        private static readonly Dictionary<string, CachedOcrFrame> _ocrCache = new Dictionary<string, CachedOcrFrame>();
        private static readonly Queue<string> _ocrCacheOrder = new Queue<string>();
        private static long _ocrCacheHits = 0;

        public static void EnsureInitialized() {
            if (_initialized) return;
            lock (InitLock) {
                if (_initialized) return;
                try {
                    IReadOnlyList<Language> langs = OcrEngine.AvailableRecognizerLanguages;
                    for (int i = 0; i < langs.Count; i++) {
                        Language lang = langs[i];
                        string tag = lang.LanguageTag;
                        if (_ocrHant == null && tag != null && tag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)) {
                            _ocrHant = OcrEngine.TryCreateFromLanguage(lang);
                        } else if (_ocrHans == null && tag != null && tag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) {
                            _ocrHans = OcrEngine.TryCreateFromLanguage(lang);
                        }
                    }
                    _ocrDefault = OcrEngine.TryCreateFromUserProfileLanguages();
                    WarmupOcrEngine(_ocrHant);
                    if (_ocrHans != null && !object.ReferenceEquals(_ocrHans, _ocrHant)) WarmupOcrEngine(_ocrHans);
                } catch (Exception ex) {
                    Console.Error.WriteLine("[fast-desktop-v5] OCR init warning: " + ex.Message);
                }
                _initialized = true;
            }
        }

        private static void WarmupOcrEngine(OcrEngine eng) {
            if (eng == null) return;
            try {
                byte[] blank = new byte[32 * 32 * 4];
                IBuffer ibuf = CryptographicBuffer.CreateFromByteArray(blank);
                using (SoftwareBitmap sb = SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, 32, 32, BitmapAlphaMode.Ignore)) {
                    Windows.Foundation.IAsyncOperation<OcrResult> op = eng.RecognizeAsync(sb);
                    using (ManualResetEventSlim evt = new ManualResetEventSlim(false)) {
                        op.Completed = delegate(Windows.Foundation.IAsyncOperation<OcrResult> a, Windows.Foundation.AsyncStatus s) { evt.Set(); };
                        if (op.Status == Windows.Foundation.AsyncStatus.Started) evt.Wait(2000);
                    }
                    if (op.Status == Windows.Foundation.AsyncStatus.Completed) op.GetResults();
                }
            } catch {}
        }

        public static void WarmupAsync() {
            Thread t = new Thread(new ThreadStart(EnsureInitialized));
            t.IsBackground = true;
            t.Start();
        }

        public static bool HasHant() { EnsureInitialized(); return _ocrHant != null; }
        public static bool HasHans() { EnsureInitialized(); return _ocrHans != null; }

        public static int GetCacheCount() {
            lock (_ocrCacheLock) return _ocrCache.Count;
        }

        public static long GetCacheHits() {
            return Interlocked.Read(ref _ocrCacheHits);
        }

        public static void ClearCache() {
            lock (_ocrCacheLock) {
                _ocrCache.Clear();
                _ocrCacheOrder.Clear();
            }
        }

        public static OcrEngine PickEngine(string lang) {
            EnsureInitialized();
            if (lang == "zh-Hans-CN" && _ocrHans != null) return _ocrHans;
            if (lang == "zh-Hant-TW" && _ocrHant != null) return _ocrHant;
            if (_ocrHant != null) return _ocrHant;
            if (_ocrHans != null) return _ocrHans;
            return _ocrDefault;
        }

        private static unsafe double EstimateAvgLumaUnsafe(CapturedDibInfo cap) {
            byte* basePtr = (byte*)cap.bits.ToPointer();
            int w = cap.roiWidth;
            int h = cap.roiHeight;
            int stepX = Math.Max(1, w / 16);
            int stepY = Math.Max(1, h / 16);
            long sum = 0;
            int samples = 0;
            for (int y = 0; y < h; y += stepY) {
                byte* row = basePtr + (cap.bufOffY + y) * cap.dibStride + cap.bufOffX * 4;
                for (int x = 0; x < w; x += stepX) {
                    int off = x * 4;
                    sum += (row[off + 2] * 299 + row[off + 1] * 587 + row[off] * 114) / 1000;
                    samples++;
                }
            }
            return samples > 0 ? (double)sum / samples : 255.0;
        }

        private static unsafe byte[] BuildEnhancedFromDibUnsafe(CapturedDibInfo cap, string mode, out int outW, out int outH, out int scale) {
            bool doInvert = (mode == "invert" || mode == "invert_upscale2x");
            bool doUpscale = (mode == "upscale2x" || mode == "invert_upscale2x");
            scale = doUpscale ? 2 : 1;
            int w = cap.roiWidth;
            int h = cap.roiHeight;
            outW = w * scale;
            outH = h * scale;
            int needed = outW * outH * 4;
            byte[] dst = Win32.GetExactWorkBuffer(needed);

            byte* srcBase = (byte*)cap.bits.ToPointer() + cap.bufOffY * cap.dibStride + cap.bufOffX * 4;
            int srcStride = cap.dibStride;
            int dstStride = outW * 4;

            fixed (byte* dstBase = dst) {
                if (!doUpscale) {
                    if (!doInvert) {
                        for (int y = 0; y < h; y++) {
                            System.Buffer.MemoryCopy(srcBase + y * srcStride, dstBase + y * dstStride, dstStride, dstStride);
                        }
                    } else {
                        for (int y = 0; y < h; y++) {
                            byte* sRow = srcBase + y * srcStride;
                            byte* dRow = dstBase + y * dstStride;
                            for (int x = 0; x < w; x++) {
                                int off = x * 4;
                                dRow[off] = (byte)(255 - sRow[off]);
                                dRow[off + 1] = (byte)(255 - sRow[off + 1]);
                                dRow[off + 2] = (byte)(255 - sRow[off + 2]);
                                dRow[off + 3] = 255;
                            }
                        }
                    }
                    return dst;
                }

                // Branch-hoisted bilinear 2x pointer kernels (zero inner-loop branches)
                if (!doInvert) {
                    for (int y = 0; y < h; y++) {
                        int yNext = (y + 1 < h) ? (y + 1) : y;
                        byte* r0 = srcBase + y * srcStride;
                        byte* r1 = srcBase + yNext * srcStride;
                        byte* d0 = dstBase + (y * 2) * dstStride;
                        byte* d1 = d0 + dstStride;

                        for (int x = 0; x < w; x++) {
                            int xNext = (x + 1 < w) ? (x + 1) : x;
                            byte* p00 = r0 + x * 4;
                            byte* p10 = r0 + xNext * 4;
                            byte* p01 = r1 + x * 4;
                            byte* p11 = r1 + xNext * 4;

                            byte b00 = p00[0], g00 = p00[1], rr00 = p00[2];
                            byte b10 = p10[0], g10 = p10[1], rr10 = p10[2];
                            byte b01 = p01[0], g01 = p01[1], rr01 = p01[2];
                            byte b11 = p11[0], g11 = p11[1], rr11 = p11[2];

                            int dx = x * 8;
                            d0[dx] = b00; d0[dx + 1] = g00; d0[dx + 2] = rr00; d0[dx + 3] = 255;
                            d0[dx + 4] = (byte)((b00 + b10) >> 1);
                            d0[dx + 5] = (byte)((g00 + g10) >> 1);
                            d0[dx + 6] = (byte)((rr00 + rr10) >> 1);
                            d0[dx + 7] = 255;

                            d1[dx] = (byte)((b00 + b01) >> 1);
                            d1[dx + 1] = (byte)((g00 + g01) >> 1);
                            d1[dx + 2] = (byte)((rr00 + rr01) >> 1);
                            d1[dx + 3] = 255;
                            d1[dx + 4] = (byte)((b00 + b10 + b01 + b11) >> 2);
                            d1[dx + 5] = (byte)((g00 + g10 + g01 + g11) >> 2);
                            d1[dx + 6] = (byte)((rr00 + rr10 + rr01 + rr11) >> 2);
                            d1[dx + 7] = 255;
                        }
                    }
                } else {
                    for (int y = 0; y < h; y++) {
                        int yNext = (y + 1 < h) ? (y + 1) : y;
                        byte* r0 = srcBase + y * srcStride;
                        byte* r1 = srcBase + yNext * srcStride;
                        byte* d0 = dstBase + (y * 2) * dstStride;
                        byte* d1 = d0 + dstStride;

                        for (int x = 0; x < w; x++) {
                            int xNext = (x + 1 < w) ? (x + 1) : x;
                            byte* p00 = r0 + x * 4;
                            byte* p10 = r0 + xNext * 4;
                            byte* p01 = r1 + x * 4;
                            byte* p11 = r1 + xNext * 4;

                            int b00 = 255 - p00[0], g00 = 255 - p00[1], rr00 = 255 - p00[2];
                            int b10 = 255 - p10[0], g10 = 255 - p10[1], rr10 = 255 - p10[2];
                            int b01 = 255 - p01[0], g01 = 255 - p01[1], rr01 = 255 - p01[2];
                            int b11 = 255 - p11[0], g11 = 255 - p11[1], rr11 = 255 - p11[2];

                            int dx = x * 8;
                            d0[dx] = (byte)b00; d0[dx + 1] = (byte)g00; d0[dx + 2] = (byte)rr00; d0[dx + 3] = 255;
                            d0[dx + 4] = (byte)((b00 + b10) >> 1);
                            d0[dx + 5] = (byte)((g00 + g10) >> 1);
                            d0[dx + 6] = (byte)((rr00 + rr10) >> 1);
                            d0[dx + 7] = 255;

                            d1[dx] = (byte)((b00 + b01) >> 1);
                            d1[dx + 1] = (byte)((g00 + g01) >> 1);
                            d1[dx + 2] = (byte)((rr00 + rr01) >> 1);
                            d1[dx + 3] = 255;
                            d1[dx + 4] = (byte)((b00 + b10 + b01 + b11) >> 2);
                            d1[dx + 5] = (byte)((g00 + g10 + g01 + g11) >> 2);
                            d1[dx + 6] = (byte)((rr00 + rr10 + rr01 + rr11) >> 2);
                            d1[dx + 7] = 255;
                        }
                    }
                }
            }
            return dst;
        }

        private static List<OcrLineInfo> RunWinRtOcr(OcrEngine engine, byte[] exactPixels, int w, int h, int scale, RectInfo winRect, int roiX, int roiY) {
            IBuffer ibuf = CryptographicBuffer.CreateFromByteArray(exactPixels);
            List<OcrLineInfo> lines = new List<OcrLineInfo>();
            using (SoftwareBitmap sb = SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore)) {
                Windows.Foundation.IAsyncOperation<OcrResult> op = engine.RecognizeAsync(sb);
                using (ManualResetEventSlim doneEvt = new ManualResetEventSlim(false)) {
                    op.Completed = delegate(Windows.Foundation.IAsyncOperation<OcrResult> asyncInfo, Windows.Foundation.AsyncStatus status) {
                        doneEvt.Set();
                    };
                    if (op.Status == Windows.Foundation.AsyncStatus.Started) {
                        if (!doneEvt.Wait(3000)) {
                            throw new Exception("WinRT OCR timeout (3000ms)");
                        }
                    }
                }
                if (op.Status == Windows.Foundation.AsyncStatus.Error) {
                    throw op.ErrorCode;
                }
                OcrResult ocrRes = op.GetResults();
                if (ocrRes != null && ocrRes.Lines != null) {
                    for (int i = 0; i < ocrRes.Lines.Count; i++) {
                        OcrLine line = ocrRes.Lines[i];
                        if (line.Words == null || line.Words.Count == 0) continue;

                        double minX = double.MaxValue;
                        double minY = double.MaxValue;
                        double maxR = double.MinValue;
                        double maxB = double.MinValue;
                        for (int j = 0; j < line.Words.Count; j++) {
                            Windows.Foundation.Rect wr = line.Words[j].BoundingRect;
                            if (wr.X < minX) minX = wr.X;
                            if (wr.Y < minY) minY = wr.Y;
                            if (wr.X + wr.Width > maxR) maxR = wr.X + wr.Width;
                            if (wr.Y + wr.Height > maxB) maxB = wr.Y + wr.Height;
                        }

                        string clean = StripControlChars(line.Text).Trim();
                        if (clean.Length == 0) continue;

                        double invScale = 1.0 / scale;
                        int relX = (int)Math.Round(minX * invScale);
                        int relY = (int)Math.Round(minY * invScale);
                        OcrLineInfo info = new OcrLineInfo();
                        info.text = clean;
                        info.x = winRect.x + roiX + relX;
                        info.y = winRect.y + roiY + relY;
                        info.width = (int)Math.Round((maxR - minX) * invScale);
                        info.height = (int)Math.Round((maxB - minY) * invScale);
                        info.cx = winRect.x + roiX + (int)Math.Round(((minX + maxR) * 0.5) * invScale);
                        info.cy = winRect.y + roiY + (int)Math.Round(((minY + maxB) * 0.5) * invScale);
                        lines.Add(info);
                    }
                }
            }
            return lines;
        }

        private static List<OcrLineInfo> TranslateCachedLines(List<OcrLineInfo> src, int dx, int dy) {
            List<OcrLineInfo> outList = new List<OcrLineInfo>(src.Count);
            for (int i = 0; i < src.Count; i++) {
                OcrLineInfo s = src[i];
                OcrLineInfo c = new OcrLineInfo();
                c.text = s.text;
                c.x = s.x + dx;
                c.y = s.y + dy;
                c.width = s.width;
                c.height = s.height;
                c.cx = s.cx + dx;
                c.cy = s.cy + dy;
                outList.Add(c);
            }
            return outList;
        }

        public static OcrResultInfo RecognizeRoi(long hwnd, int roiX, int roiY, int roiW, int roiH, string lang, string enhance, bool noCache) {
            Stopwatch swTotal = Stopwatch.StartNew();
            OcrEngine engine = PickEngine(lang);
            if (engine == null) throw new Exception("No Windows OCR engine available");

            string reqMode = string.IsNullOrEmpty(enhance) ? "auto" : enhance.ToLowerInvariant();
            string useLang = string.IsNullOrEmpty(lang) ? "auto" : lang;

            RectInfo winRect;
            int actualX, actualY, actualW, actualH, capMs;
            string capSource;
            double avgLuma;
            string actualMode = reqMode;
            ulong roiHash;
            int outW, outH, scale;
            byte[] exactBuf;

            lock (Win32.CaptureLock) {
                CapturedDibInfo cap = Win32.CaptureWindowToDibLocked(hwnd, roiX, roiY, roiW, roiH);
                winRect = cap.winRect;
                actualX = cap.roiX;
                actualY = cap.roiY;
                actualW = cap.roiWidth;
                actualH = cap.roiHeight;
                capMs = cap.captureMs;
                capSource = cap.captureSource;
                roiHash = Win32.ComputeRoiHashUnsafe(cap);

                string cacheKey = hwnd.ToString() + "|" + actualX + "|" + actualY + "|" + actualW + "|" + actualH + "|" + useLang + "|" + reqMode;
                if (!noCache) {
                    CachedOcrFrame cached = null;
                    lock (_ocrCacheLock) {
                        if (_ocrCache.TryGetValue(cacheKey, out cached) && cached.hash == roiHash) {
                            Interlocked.Increment(ref _ocrCacheHits);
                            swTotal.Stop();
                            OcrResultInfo hitRes = new OcrResultInfo();
                            hitRes.windowRect = winRect;
                            hitRes.lines = TranslateCachedLines(cached.lines, winRect.x - cached.winX, winRect.y - cached.winY);
                            hitRes.enhanceUsed = cached.enhanceUsed;
                            hitRes.scaleUsed = cached.scaleUsed;
                            hitRes.avgLuma = cached.avgLuma;
                            hitRes.cacheHit = true;
                            hitRes.captureSource = capSource;
                            hitRes.captureMs = capMs;
                            hitRes.ocrMs = 0;
                            hitRes.elapsedMs = (int)swTotal.ElapsedMilliseconds;
                            return hitRes;
                        }
                    }
                }

                avgLuma = EstimateAvgLumaUnsafe(cap);
                int roiArea = actualW * actualH;
                bool allowUpscaleArea = (roiArea <= 450000 && actualW <= 960 && actualH <= 800);
                if (reqMode == "auto") {
                    if (avgLuma < 100.0) {
                        actualMode = allowUpscaleArea ? "invert_upscale2x" : "invert";
                    } else if (actualH <= 160 || allowUpscaleArea) {
                        actualMode = "upscale2x";
                    } else {
                        actualMode = "none";
                    }
                }
                exactBuf = BuildEnhancedFromDibUnsafe(cap, actualMode, out outW, out outH, out scale);
            }

            Stopwatch swOcr = Stopwatch.StartNew();
            List<OcrLineInfo> lines = RunWinRtOcr(engine, exactBuf, outW, outH, scale, winRect, actualX, actualY);

            if (reqMode == "auto" && actualMode == "none" && lines.Count == 0 && actualW <= 1200 && actualH <= 800) {
                lock (Win32.CaptureLock) {
                    CapturedDibInfo cap2 = Win32.CaptureWindowToDibLocked(hwnd, roiX, roiY, roiW, roiH);
                    actualMode = "upscale2x";
                    exactBuf = BuildEnhancedFromDibUnsafe(cap2, actualMode, out outW, out outH, out scale);
                }
                lines = RunWinRtOcr(engine, exactBuf, outW, outH, scale, winRect, actualX, actualY);
            }

            swOcr.Stop();
            swTotal.Stop();

            string storeKey = hwnd.ToString() + "|" + actualX + "|" + actualY + "|" + actualW + "|" + actualH + "|" + useLang + "|" + reqMode;
            CachedOcrFrame frame = new CachedOcrFrame();
            frame.key = storeKey;
            frame.hash = roiHash;
            frame.winX = winRect.x;
            frame.winY = winRect.y;
            frame.winRect = winRect;
            frame.lines = lines;
            frame.enhanceUsed = actualMode;
            frame.scaleUsed = scale;
            frame.avgLuma = Math.Round(avgLuma, 1);

            lock (_ocrCacheLock) {
                if (!_ocrCache.ContainsKey(storeKey)) _ocrCacheOrder.Enqueue(storeKey);
                _ocrCache[storeKey] = frame;
                while (_ocrCacheOrder.Count > 32) {
                    _ocrCache.Remove(_ocrCacheOrder.Dequeue());
                }
            }

            OcrResultInfo res = new OcrResultInfo();
            res.windowRect = winRect;
            res.lines = lines;
            res.enhanceUsed = actualMode;
            res.scaleUsed = scale;
            res.avgLuma = frame.avgLuma;
            res.cacheHit = false;
            res.captureSource = capSource;
            res.captureMs = capMs;
            res.ocrMs = (int)swOcr.ElapsedMilliseconds;
            res.elapsedMs = (int)swTotal.ElapsedMilliseconds;
            return res;
        }

        private static string StripControlChars(string s) {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c >= 0x20 || c == '\t') sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
