using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FastDesktop {
    public class WindowInfo {
        public long hwnd;
        public int pid;
        public string processName;
        public string title;
        public string className;
        public bool visible;
        public bool minimized;
        public bool isForeground;
        public int x;
        public int y;
        public int width;
        public int height;
    }

    public class RectInfo {
        public int x;
        public int y;
        public int width;
        public int height;
    }

    public class WakeResultInfo {
        public bool wasHidden;
        public bool wasMinimized;
        public RectInfo origRect;
        public RectInfo newRect;
        public bool focused;
        public bool background;
        public bool stoleFocus;
        public bool readyForBackground;
    }

    internal sealed class CapturedDibInfo {
        public RectInfo winRect;
        public IntPtr bits;
        public int dibStride;
        public int bufOffX;
        public int bufOffY;
        public int roiX;
        public int roiY;
        public int roiWidth;
        public int roiHeight;
        public int captureMs;
        public string captureSource;
    }

    internal static class Win32 {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO {
            public uint cbSize;
            public uint dwTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT {
            public uint type;
            public INPUTUNION U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref Point lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr ChildWindowFromPointEx(IntPtr hwndParent, Point pt, uint uFlags);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, StringBuilder lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("user32.dll")]
        private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder lpszFile, uint cch);

        private const uint ES_CONTINUOUS = 0x80000000u;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001u;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002u;
        private const uint CF_UNICODETEXT = 13u;
        private const uint CF_HDROP = 15u;
        private const uint GMEM_MOVEABLE = 0x0002u;
        private const uint GMEM_ZEROINIT = 0x0040u;

        private const uint WM_SETTEXT = 0x000Cu;
        private const uint WM_GETTEXT = 0x000Du;
        private const uint WM_GETTEXTLENGTH = 0x000Eu;
        private const uint BM_CLICK = 0x00F5u;
        private const uint SMTO_ABORTIFHUNG = 0x0002u;

        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001u;
        private const uint SWP_NOMOVE = 0x0002u;
        private const uint SWP_NOZORDER = 0x0004u;
        private const uint SWP_NOACTIVATE = 0x0010u;
        private const uint SWP_SHOWWINDOW = 0x0040u;

        private const uint WM_KEYDOWN = 0x0100u;
        private const uint WM_KEYUP = 0x0101u;
        private const uint WM_CHAR = 0x0102u;
        private const uint WM_SYSKEYDOWN = 0x0104u;
        private const uint WM_SYSKEYUP = 0x0105u;
        private const uint WM_MOUSEMOVE = 0x0200u;
        private const uint WM_LBUTTONDOWN = 0x0201u;
        private const uint WM_LBUTTONUP = 0x0202u;
        private const uint WM_LBUTTONDBLCLK = 0x0203u;
        private const uint WM_RBUTTONDOWN = 0x0204u;
        private const uint WM_RBUTTONUP = 0x0205u;
        private const uint WM_RBUTTONDBLCLK = 0x0206u;
        private const uint WM_MBUTTONDOWN = 0x0207u;
        private const uint WM_MBUTTONUP = 0x0208u;
        private const uint WM_MBUTTONDBLCLK = 0x0209u;
        private const uint WM_MOUSEWHEEL = 0x020Au;
        private const uint WM_MOUSEHWHEEL = 0x020Eu;
        private const uint WM_PASTE = 0x0302u;
        private const uint EM_REPLACESEL = 0x00C2u;

        private static IntPtr MakeLParam(int x, int y) {
            return new IntPtr(unchecked((long)(uint)(((y & 0xFFFF) << 16) | (x & 0xFFFF))));
        }

        private static bool _keepAwake = false;
        private static long _keepAwakeHeartbeats = 0;
        private static System.Threading.Timer _awakeTimer = null;
        private static readonly object _awakeLock = new object();
        private static readonly DateTime _startUtc = DateTime.UtcNow;

        // Reusable exact byte[] pools for WinRT CryptographicBuffer (eliminates LOH/Gen2 GC pressure)
        private static readonly object _poolLock = new object();
        private static readonly Dictionary<int, byte[]> _exactPool = new Dictionary<int, byte[]>();

        // Reusable top-down GDI DIBSection for zero-allocation PrintWindow capture
        public static readonly object CaptureLock = new object();
        private static IntPtr _memDc = IntPtr.Zero;
        private static IntPtr _hBitmap = IntPtr.Zero;
        private static IntPtr _oldObj = IntPtr.Zero;
        private static IntPtr _dibBits = IntPtr.Zero;
        private static int _dibW = 0;
        private static int _dibH = 0;

        // Fast QueryFullProcessImageNameW cache (replaces 18ms Process.GetProcessById)
        private sealed class ProcCacheItem {
            public string name;
            public long tickMs;
        }
        private static readonly object _procLock = new object();
        private static readonly Dictionary<uint, ProcCacheItem> _procCache = new Dictionary<uint, ProcCacheItem>();
        private static readonly Queue<uint> _procOrder = new Queue<uint>();

        public static string GetProcessNameFast(uint pid) {
            if (pid == 0) return "";
            long nowTick = Environment.TickCount;
            lock (_procLock) {
                ProcCacheItem hit;
                if (_procCache.TryGetValue(pid, out hit)) {
                    if (unchecked(nowTick - hit.tickMs) < 10000) {
                        return hit.name;
                    }
                }
            }
            string name = "";
            IntPtr hProc = OpenProcess(0x1000u, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (hProc != IntPtr.Zero) {
                try {
                    StringBuilder sb = new StringBuilder(260);
                    int cap = sb.Capacity;
                    if (QueryFullProcessImageNameW(hProc, 0u, sb, ref cap) && cap > 0) {
                        name = Path.GetFileNameWithoutExtension(sb.ToString(0, cap)) ?? "";
                    }
                } finally {
                    CloseHandle(hProc);
                }
            } else {
                try {
                    using (Process p = Process.GetProcessById((int)pid)) {
                        name = p.ProcessName ?? "";
                    }
                } catch {
                    name = "";
                }
            }
            lock (_procLock) {
                if (!_procCache.ContainsKey(pid)) _procOrder.Enqueue(pid);
                ProcCacheItem item = new ProcCacheItem();
                item.name = name;
                item.tickMs = nowTick;
                _procCache[pid] = item;
                while (_procOrder.Count > 256) {
                    _procCache.Remove(_procOrder.Dequeue());
                }
            }
            return name;
        }

        public static byte[] GetExactWorkBuffer(int needed) {
            lock (_poolLock) {
                byte[] buf;
                if (_exactPool.TryGetValue(needed, out buf)) return buf;
                if (_exactPool.Count >= 16) _exactPool.Clear();
                buf = new byte[needed];
                _exactPool[needed] = buf;
                return buf;
            }
        }

        public static void ClearBufferPools() {
            lock (_poolLock) {
                _exactPool.Clear();
            }
            lock (_procLock) {
                _procCache.Clear();
                _procOrder.Clear();
            }
        }

        public static void ReleaseCaptureCache() {
            lock (CaptureLock) {
                if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero) {
                    SelectObject(_memDc, _oldObj);
                    _oldObj = IntPtr.Zero;
                }
                if (_hBitmap != IntPtr.Zero) {
                    DeleteObject(_hBitmap);
                    _hBitmap = IntPtr.Zero;
                }
                if (_memDc != IntPtr.Zero) {
                    DeleteDC(_memDc);
                    _memDc = IntPtr.Zero;
                }
                _dibBits = IntPtr.Zero;
                _dibW = 0;
                _dibH = 0;
            }
        }

        private static void EnsureDibLocked(int minW, int minH) {
            if (_memDc == IntPtr.Zero) {
                _memDc = CreateCompatibleDC(IntPtr.Zero);
                if (_memDc == IntPtr.Zero) throw new Exception("CreateCompatibleDC failed");
            }
            if (_hBitmap != IntPtr.Zero && _dibW >= minW && _dibH >= minH) {
                return;
            }
            if (_oldObj != IntPtr.Zero) {
                SelectObject(_memDc, _oldObj);
                _oldObj = IntPtr.Zero;
            }
            if (_hBitmap != IntPtr.Zero) {
                DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
                _dibBits = IntPtr.Zero;
            }

            int allocW = Math.Max(minW, Math.Max(_dibW, 64));
            int allocH = Math.Max(minH, Math.Max(_dibH, 64));

            BITMAPINFO bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = 40u;
            bmi.bmiHeader.biWidth = allocW;
            bmi.bmiHeader.biHeight = -allocH; // Top-down 32bpp BGRA
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0u; // BI_RGB

            IntPtr bits;
            IntPtr hBmp = CreateDIBSection(_memDc, ref bmi, 0u, out bits, IntPtr.Zero, 0u);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero) {
                throw new Exception("CreateDIBSection failed for " + allocW + "x" + allocH);
            }
            _oldObj = SelectObject(_memDc, hBmp);
            _hBitmap = hBmp;
            _dibBits = bits;
            _dibW = allocW;
            _dibH = allocH;
        }

        private static bool _highResTimer = false;

        public static void EnableHighResTimer() {
            if (!_highResTimer) {
                try { timeBeginPeriod(1u); _highResTimer = true; } catch {}
            }
        }

        public static void DisableHighResTimer() {
            if (_highResTimer) {
                try { timeEndPeriod(1u); } catch {}
                _highResTimer = false;
            }
        }

        private static string CheckRoiUnobscured(IntPtr h, RECT r, int x0, int y0, int w0, int h0) {
            if (!IsWindowVisible(h) || IsIconic(h) || w0 < 8 || h0 < 8) return "hidden_or_tiny";
            int sx = r.Left + x0;
            int sy = r.Top + y0;
            int vx = GetSystemMetrics(76);
            int vy = GetSystemMetrics(77);
            int vw = GetSystemMetrics(78);
            int vh = GetSystemMetrics(79);
            if (vw > 0 && vh > 0) {
                if (sx < vx || sy < vy || (sx + w0) > (vx + vw) || (sy + h0) > (vy + vh)) return "offscreen";
            }
            // Stay strictly inside Windows 10 invisible 8px DWM resize shadow border
            int safeL = Math.Max(sx + 2, r.Left + 10);
            int safeR = Math.Min(sx + w0 - 3, r.Right - 11);
            int safeT = Math.Max(sy + 2, r.Top + 10);
            int safeB = Math.Min(sy + h0 - 3, r.Bottom - 11);
            if (safeR <= safeL) { safeL = (sx + sx + w0) >> 1; safeR = safeL; }
            if (safeB <= safeT) { safeT = (sy + sy + h0) >> 1; safeB = safeT; }
            int midX = (safeL + safeR) >> 1;
            int midY = (safeT + safeB) >> 1;
            int[] px = new int[] { safeL, safeR, safeL, safeR, midX };
            int[] py = new int[] { safeT, safeT, safeB, safeB, midY };
            for (int i = 0; i < 5; i++) {
                IntPtr hit = WindowFromPoint(new Point(px[i], py[i]));
                if (hit == IntPtr.Zero) return "pt_zero_" + i;
                if (hit != h && GetAncestor(hit, 2u) != h && !IsChild(h, hit)) {
                    StringBuilder cls = new StringBuilder(64);
                    GetClassName(hit, cls, 64);
                    return "covered_" + i + "_" + cls.ToString();
                }
            }
            return null;
        }

        // Caller MUST hold Win32.CaptureLock!
        public static CapturedDibInfo CaptureWindowToDibLocked(long hwnd, int roiX, int roiY, int roiW, int roiH) {
            Stopwatch sw = Stopwatch.StartNew();
            IntPtr h = new IntPtr(hwnd);
            RECT r;
            if (!GetWindowRect(h, out r)) {
                throw new Exception("GetWindowRect failed for hwnd=" + hwnd);
            }
            int w = r.Right - r.Left;
            int hPx = r.Bottom - r.Top;
            if (w <= 0 || hPx <= 0) {
                throw new Exception("Window has zero size hwnd=" + hwnd);
            }

            int x0 = Math.Max(0, roiX);
            int y0 = Math.Max(0, roiY);
            int w0 = roiW <= 0 ? (w - x0) : Math.Min(roiW, w - x0);
            int h0 = roiH <= 0 ? (hPx - y0) : Math.Min(roiH, hPx - y0);
            if (w0 <= 4 || h0 <= 4 || x0 >= w || y0 >= hPx) {
                x0 = 0; y0 = 0; w0 = w; h0 = hPx;
            }

            int bufOffX = 0;
            int bufOffY = 0;
            bool captured = false;
            string capSrc = "bitblt";

            string obscuredReason = CheckRoiUnobscured(h, r, x0, y0, w0, h0);
            if (obscuredReason == null) {
                EnsureDibLocked(w0, h0);
                IntPtr scrDc = GetDC(IntPtr.Zero);
                if (scrDc != IntPtr.Zero) {
                    try {
                        captured = BitBlt(_memDc, 0, 0, w0, h0, scrDc, r.Left + x0, r.Top + y0, 0x00CC0020u);
                    } finally {
                        ReleaseDC(IntPtr.Zero, scrDc);
                    }
                }
                if (!captured) capSrc = "pw2:bitblt_fail";
            } else {
                capSrc = "pw2:" + obscuredReason;
            }

            if (!captured) {
                EnsureDibLocked(w, hPx);
                bool printed = PrintWindow(h, _memDc, 2u);
                if (!printed) {
                    IntPtr scrDc = GetDC(IntPtr.Zero);
                    if (scrDc != IntPtr.Zero) {
                        try {
                            BitBlt(_memDc, 0, 0, w, hPx, scrDc, r.Left, r.Top, 0x00CC0020u);
                            capSrc = "bitblt_fallback";
                        } finally {
                            ReleaseDC(IntPtr.Zero, scrDc);
                        }
                    }
                }
                bufOffX = x0;
                bufOffY = y0;
            }

            sw.Stop();
            RectInfo wr = new RectInfo();
            wr.x = r.Left;
            wr.y = r.Top;
            wr.width = w;
            wr.height = hPx;

            CapturedDibInfo cap = new CapturedDibInfo();
            cap.winRect = wr;
            cap.bits = _dibBits;
            cap.dibStride = _dibW * 4;
            cap.bufOffX = bufOffX;
            cap.bufOffY = bufOffY;
            cap.roiX = x0;
            cap.roiY = y0;
            cap.roiWidth = w0;
            cap.roiHeight = h0;
            cap.captureMs = (int)sw.ElapsedMilliseconds;
            cap.captureSource = capSrc;
            return cap;
        }

        public static unsafe ulong ComputeRoiHashUnsafe(CapturedDibInfo cap) {
            byte* basePtr = (byte*)cap.bits.ToPointer();
            ulong hash = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            int grid = 12;
            int stride = cap.dibStride;
            for (int gy = 0; gy < grid; gy++) {
                int py = cap.bufOffY + (int)((gy + 0.5) * cap.roiHeight / grid);
                if (py >= cap.bufOffY + cap.roiHeight) py = cap.bufOffY + cap.roiHeight - 1;
                byte* rowPtr = basePtr + py * stride;
                for (int gx = 0; gx < grid; gx++) {
                    int px = cap.bufOffX + (int)((gx + 0.5) * cap.roiWidth / grid);
                    if (px >= cap.bufOffX + cap.roiWidth) px = cap.bufOffX + cap.roiWidth - 1;
                    int off = px * 4;
                    hash ^= rowPtr[off];     hash *= prime;
                    hash ^= rowPtr[off + 1]; hash *= prime;
                    hash ^= rowPtr[off + 2]; hash *= prime;
                }
            }
            return hash;
        }

        public static string ComputeVisualHash(long hwnd, out int wOut, out int hOut) {
            lock (CaptureLock) {
                CapturedDibInfo cap = CaptureWindowToDibLocked(hwnd, 0, 0, 0, 0);
                wOut = cap.roiWidth;
                hOut = cap.roiHeight;
                return ComputeRoiHashUnsafe(cap).ToString("x16");
            }
        }

        public static unsafe Dictionary<string, object> GetPixelColor(long hwnd, int rx, int ry) {
            lock (CaptureLock) {
                CapturedDibInfo cap = CaptureWindowToDibLocked(hwnd, 0, 0, 0, 0);
                if (rx < 0) rx = cap.winRect.width + rx;
                if (ry < 0) ry = cap.winRect.height + ry;
                if (rx < 0) rx = 0;
                if (ry < 0) ry = 0;
                if (rx >= cap.winRect.width) rx = cap.winRect.width - 1;
                if (ry >= cap.winRect.height) ry = cap.winRect.height - 1;
                byte* p = (byte*)cap.bits.ToPointer() + (cap.bufOffY + ry) * cap.dibStride + (cap.bufOffX + rx) * 4;
                byte b = p[0], g = p[1], r = p[2];
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["rx"] = rx;
                res["ry"] = ry;
                res["x"] = cap.winRect.x + rx;
                res["y"] = cap.winRect.y + ry;
                res["r"] = (int)r;
                res["g"] = (int)g;
                res["b"] = (int)b;
                res["hex"] = string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
                return res;
            }
        }

        public static unsafe bool FindColorInRoi(long hwnd, int roiX, int roiY, int roiW, int roiH, int tr, int tg, int tb, int tol, out int foundX, out int foundY) {
            foundX = 0;
            foundY = 0;
            lock (CaptureLock) {
                CapturedDibInfo cap = CaptureWindowToDibLocked(hwnd, roiX, roiY, roiW, roiH);
                byte* basePtr = (byte*)cap.bits.ToPointer();
                for (int y = 0; y < cap.roiHeight; y += 2) {
                    byte* row = basePtr + (cap.bufOffY + y) * cap.dibStride + cap.bufOffX * 4;
                    for (int x = 0; x < cap.roiWidth; x += 2) {
                        int off = x * 4;
                        int db = Math.Abs(row[off] - tb);
                        if (db > tol) continue;
                        int dg = Math.Abs(row[off + 1] - tg);
                        if (dg > tol) continue;
                        int dr = Math.Abs(row[off + 2] - tr);
                        if (dr <= tol) {
                            foundX = cap.winRect.x + cap.roiX + x;
                            foundY = cap.winRect.y + cap.roiY + y;
                            return true;
                        }
                    }
                }
                return false;
            }
        }

        public static void InitDpi() {
            try {
                SetProcessDpiAwarenessContext(new IntPtr(-4));
            } catch {
            }
        }

        public static long GetForegroundHwnd() {
            return GetForegroundWindow().ToInt64();
        }

        public static WindowInfo GetWindowInfoByHwnd(long hwnd) {
            if (hwnd <= 0) return null;
            IntPtr h = new IntPtr(hwnd);
            if (!IsWindow(h)) return null;

            int len = GetWindowTextLength(h);
            StringBuilder titleSb = new StringBuilder(len + 1);
            if (len > 0) GetWindowText(h, titleSb, titleSb.Capacity);

            uint pid = 0;
            GetWindowThreadProcessId(h, out pid);
            string pName = GetProcessNameFast(pid);

            StringBuilder clsSb = new StringBuilder(256);
            GetClassName(h, clsSb, clsSb.Capacity);

            RECT r;
            if (!GetWindowRect(h, out r)) r = new RECT();

            WindowInfo info = new WindowInfo();
            info.hwnd = hwnd;
            info.pid = (int)pid;
            info.processName = pName;
            info.title = titleSb.ToString();
            info.className = clsSb.ToString();
            info.visible = IsWindowVisible(h);
            info.minimized = IsIconic(h);
            info.isForeground = (GetForegroundWindow() == h);
            info.x = r.Left;
            info.y = r.Top;
            info.width = r.Right - r.Left;
            info.height = r.Bottom - r.Top;
            return info;
        }

        public static List<WindowInfo> ListWindows(string processFilter, bool includeHidden) {
            List<WindowInfo> list = new List<WindowInfo>();
            string filterLower = string.IsNullOrEmpty(processFilter) ? null : processFilter.ToLowerInvariant();
            IntPtr fg = GetForegroundWindow();

            bool ok = EnumWindows(delegate(IntPtr hWnd, IntPtr lParam) {
                bool vis = IsWindowVisible(hWnd);
                if (!includeHidden && !vis) return true;

                int len = GetWindowTextLength(hWnd);
                StringBuilder titleSb = new StringBuilder(len + 1);
                if (len > 0) GetWindowText(hWnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString();

                if (!includeHidden && string.IsNullOrEmpty(title)) return true;

                uint pid = 0;
                GetWindowThreadProcessId(hWnd, out pid);
                string pName = GetProcessNameFast(pid);

                if (filterLower != null && (pName == null || pName.ToLowerInvariant().IndexOf(filterLower) < 0)) {
                    return true;
                }

                StringBuilder clsSb = new StringBuilder(256);
                GetClassName(hWnd, clsSb, clsSb.Capacity);

                RECT r;
                if (!GetWindowRect(hWnd, out r)) r = new RECT();

                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (!includeHidden && (w <= 0 || h <= 0)) return true;

                WindowInfo info = new WindowInfo();
                info.hwnd = hWnd.ToInt64();
                info.pid = (int)pid;
                info.processName = pName;
                info.title = title;
                info.className = clsSb.ToString();
                info.visible = vis;
                info.minimized = IsIconic(hWnd);
                info.isForeground = (hWnd == fg);
                info.x = r.Left;
                info.y = r.Top;
                info.width = w;
                info.height = h;
                list.Add(info);
                return true;
            }, IntPtr.Zero);

            if (!ok) return new List<WindowInfo>();
            return list;
        }

        public static RectInfo GetRect(long hwnd) {
            RECT r;
            GetWindowRect(new IntPtr(hwnd), out r);
            RectInfo ri = new RectInfo();
            ri.x = r.Left;
            ri.y = r.Top;
            ri.width = r.Right - r.Left;
            ri.height = r.Bottom - r.Top;
            return ri;
        }

        private static void AltTap() {
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
        }

        public static WakeResultInfo WakeWindow(long hwnd, int targetW, int targetH) {
            IntPtr h = new IntPtr(hwnd);
            WakeResultInfo res = new WakeResultInfo();
            res.wasHidden = !IsWindowVisible(h);
            res.wasMinimized = IsIconic(h);
            res.origRect = GetRect(hwnd);

            bool alreadyFg = (GetForegroundWindow() == h);
            if (alreadyFg && !res.wasHidden && !res.wasMinimized && targetW <= 0 && targetH <= 0) {
                res.newRect = res.origRect;
                res.focused = true;
                return res;
            }

            if (res.wasHidden) ShowWindow(h, 5);
            if (res.wasMinimized) ShowWindow(h, 9);

            if (!alreadyFg || res.wasHidden || res.wasMinimized) {
                try { AllowSetForegroundWindow(-1); } catch {}
                IntPtr fg = GetForegroundWindow();
                uint fgPid;
                uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out fgPid) : 0u;
                uint curTid = GetCurrentThreadId();
                bool attached = false;
                if (fgTid != 0u && fgTid != curTid) {
                    attached = AttachThreadInput(curTid, fgTid, true);
                }
                bool setFgOk = false;
                try {
                    BringWindowToTop(h);
                    setFgOk = SetForegroundWindow(h);
                } finally {
                    if (attached) AttachThreadInput(curTid, fgTid, false);
                }

                for (int i = 0; i < 4; i++) {
                    IntPtr curFg = GetForegroundWindow();
                    if (curFg == h) break;
                    if (curFg == IntPtr.Zero && setFgOk && IsWindowVisible(h) && !IsIconic(h)) break;
                    Thread.Sleep(2);
                }

                IntPtr fgAfter = GetForegroundWindow();
                if (fgAfter != h && !(fgAfter == IntPtr.Zero && setFgOk)) {
                    AltTap();
                    BringWindowToTop(h);
                    setFgOk = SetForegroundWindow(h) || setFgOk;
                    for (int i = 0; i < 3; i++) {
                        if (GetForegroundWindow() == h) break;
                        Thread.Sleep(2);
                    }
                }
            }

            if (targetW > 0 && targetH > 0) {
                RECT r;
                GetWindowRect(h, out r);
                int curX = r.Left;
                int curY = r.Top;
                if (curX < -10000 || curY < -10000) {
                    curX = 200;
                    curY = 120;
                }
                Rectangle work = Screen.PrimaryScreen.WorkingArea;
                if (curX + targetW > work.Right) curX = Math.Max(work.Left, work.Right - targetW - 8);
                if (curY + targetH > work.Bottom) curY = Math.Max(work.Top, work.Bottom - targetH - 8);
                MoveWindow(h, curX, curY, targetW, targetH, true);
            }

            res.newRect = GetRect(hwnd);
            IntPtr finalFg = GetForegroundWindow();
            res.focused = (finalFg == h) || (finalFg == IntPtr.Zero && IsWindowVisible(h) && !IsIconic(h));
            res.background = false;
            res.stoleFocus = !alreadyFg && res.focused;
            res.readyForBackground = IsWindowVisible(h) && !IsIconic(h);
            return res;
        }

        public static WakeResultInfo WakeWindowBackground(long hwnd, int targetW, int targetH) {
            IntPtr h = new IntPtr(hwnd);
            WakeResultInfo res = new WakeResultInfo();
            res.wasHidden = !IsWindowVisible(h);
            res.wasMinimized = IsIconic(h);
            res.origRect = GetRect(hwnd);

            IntPtr fgBefore = GetForegroundWindow();
            if (res.wasHidden || res.wasMinimized) {
                ShowWindow(h, 4); // SW_SHOWNOACTIVATE
                SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                if (IsIconic(h)) {
                    ShowWindow(h, 9); // SW_RESTORE fallback
                    SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    if (fgBefore != IntPtr.Zero && fgBefore != h) {
                        try { AllowSetForegroundWindow(-1); } catch {}
                        SetForegroundWindow(fgBefore);
                    }
                }
            }

            if (targetW > 0 && targetH > 0) {
                RECT r;
                GetWindowRect(h, out r);
                int curX = r.Left;
                int curY = r.Top;
                if (curX < -10000 || curY < -10000) {
                    curX = 200;
                    curY = 120;
                }
                Rectangle work = Screen.PrimaryScreen.WorkingArea;
                if (curX + targetW > work.Right) curX = Math.Max(work.Left, work.Right - targetW - 8);
                if (curY + targetH > work.Bottom) curY = Math.Max(work.Top, work.Bottom - targetH - 8);
                SetWindowPos(h, IntPtr.Zero, curX, curY, targetW, targetH, SWP_NOZORDER | SWP_NOACTIVATE);
            }

            res.newRect = GetRect(hwnd);
            IntPtr fgAfter = GetForegroundWindow();
            res.focused = (fgAfter == h);
            res.background = true;
            res.stoleFocus = (fgBefore != h && fgAfter == h);
            res.readyForBackground = IsWindowVisible(h) && !IsIconic(h);
            return res;
        }

        public static void PushBehindAndRestoreForeground(long hwnd, long prevFgHwnd) {
            IntPtr h = new IntPtr(hwnd);
            if (!IsWindow(h)) return;
            SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            IntPtr prev = new IntPtr(prevFgHwnd);
            if (prev != IntPtr.Zero && prev != h && IsWindow(prev)) {
                IntPtr fg = GetForegroundWindow();
                if (fg != prev) {
                    try { AllowSetForegroundWindow(-1); } catch {}
                    SetForegroundWindow(prev);
                    SetWindowPos(h, prev, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
            }
        }

        public static void RestoreRect(long hwnd, int x, int y, int w, int h) {
            if (w <= 0 || h <= 0 || x < -10000 || y < -10000) return;
            SetWindowPos(new IntPtr(hwnd), IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        }

        public static void MoveWindowTo(long hwnd, int x, int y) {
            RectInfo r = GetRect(hwnd);
            if (r.width <= 0 || r.height <= 0) return;
            SetWindowPos(new IntPtr(hwnd), IntPtr.Zero, x, y, r.width, r.height, SWP_NOZORDER | SWP_NOACTIVATE);
        }

        public static void MinimizeWindow(long hwnd) {
            ShowWindow(new IntPtr(hwnd), 6);
        }

        public static void MaximizeWindow(long hwnd) {
            ShowWindow(new IntPtr(hwnd), 3);
        }

        public static void CloseWindow(long hwnd) {
            PostMessageW(new IntPtr(hwnd), 0x0010u, IntPtr.Zero, IntPtr.Zero);
        }

        private static INPUT MakeMouse(uint flags, int mouseData) {
            INPUT inp = new INPUT();
            inp.type = 0;
            inp.U.mi.dwFlags = flags;
            inp.U.mi.mouseData = unchecked((uint)mouseData);
            return inp;
        }

        private static INPUT MakeKey(ushort vk, ushort scan, uint flags) {
            INPUT inp = new INPUT();
            inp.type = 1;
            inp.U.ki.wVk = vk;
            inp.U.ki.wScan = scan;
            inp.U.ki.dwFlags = flags;
            return inp;
        }

        public static void MoveMouse(int x, int y) {
            SetCursorPos(x, y);
        }

        public static void ClickAt(int x, int y, string button, int count) {
            ClickAt(x, y, button, count, false);
        }

        public static void ClickAt(int x, int y, string button, int count, bool restoreCursor) {
            Point savedCursor = Point.Empty;
            bool hadSaved = restoreCursor && GetCursorPos(out savedCursor);
            Point cur;
            if (!GetCursorPos(out cur) || cur.X != x || cur.Y != y) {
                SetCursorPos(x, y);
                Thread.Sleep(2);
            }
            string b = string.IsNullOrEmpty(button) ? "left" : button.ToLowerInvariant();
            uint downFlag = 0x0002u;
            uint upFlag = 0x0004u;
            if (b == "right") {
                downFlag = 0x0008u;
                upFlag = 0x0010u;
            } else if (b == "middle") {
                downFlag = 0x0020u;
                upFlag = 0x0040u;
            }
            int clicks = count <= 0 ? 1 : (count > 3 ? 3 : count);
            INPUT[] pair = new INPUT[] { MakeMouse(downFlag, 0), MakeMouse(upFlag, 0) };
            for (int i = 0; i < clicks; i++) {
                SendInput(2, pair, Marshal.SizeOf(typeof(INPUT)));
                if (i + 1 < clicks) Thread.Sleep(35);
            }
            if (hadSaved) {
                Thread.Sleep(2);
                SetCursorPos(savedCursor.X, savedCursor.Y);
            }
        }

        public static long GetUserIdleMs() {
            LASTINPUTINFO lii = new LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            if (GetLastInputInfo(ref lii)) {
                uint nowTick = unchecked((uint)Environment.TickCount);
                return unchecked(nowTick - lii.dwTime);
            }
            return 0;
        }

        public static Point GetCursorPosPoint() {
            Point pt;
            if (GetCursorPos(out pt)) return pt;
            return Point.Empty;
        }

        public static void WaitForBriefUserIdle(int maxWaitMs) {
            int cap = maxWaitMs < 0 ? 0 : (maxWaitMs > 5000 ? 5000 : maxWaitMs);
            if (cap == 0) return;
            Stopwatch sw = Stopwatch.StartNew();
            Point p1 = GetCursorPosPoint();
            if (GetUserIdleMs() >= 150) {
                Thread.Sleep(20);
                Point p2 = GetCursorPosPoint();
                if (Math.Abs(p2.X - p1.X) <= 1 && Math.Abs(p2.Y - p1.Y) <= 1) return;
            }
            while (sw.ElapsedMilliseconds < cap) {
                Point pa = GetCursorPosPoint();
                Thread.Sleep(35);
                Point pb = GetCursorPosPoint();
                bool mouseStill = Math.Abs(pb.X - pa.X) <= 1 && Math.Abs(pb.Y - pa.Y) <= 1;
                if (mouseStill && GetUserIdleMs() >= 120) break;
            }
        }

        public static void RunGuardedHardware(long hwnd, int waitIdleMs, bool needForeground, Action action, out bool cursorRestored, out bool focusRestored) {
            cursorRestored = false;
            focusRestored = false;
            WaitForBriefUserIdle(waitIdleMs);
            Point savedCursor;
            bool hasCursor = GetCursorPos(out savedCursor);
            IntPtr savedFg = GetForegroundWindow();
            IntPtr target = new IntPtr(hwnd);
            bool needRestoreFg = needForeground && hwnd > 0 && savedFg != IntPtr.Zero && savedFg != target && IsWindow(savedFg);
            if (needForeground && hwnd > 0 && savedFg != target) {
                WakeWindow(hwnd, 0, 0);
                Thread.Sleep(15);
            }
            try {
                if (action != null) action();
            } finally {
                if (hasCursor) {
                    Thread.Sleep(4);
                    cursorRestored = SetCursorPos(savedCursor.X, savedCursor.Y);
                }
                if (needRestoreFg && IsWindow(savedFg)) {
                    Thread.Sleep(4);
                    if (IsWindow(target)) {
                        SetWindowPos(target, savedFg, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    }
                    try { AllowSetForegroundWindow(-1); } catch {}
                    focusRestored = SetForegroundWindow(savedFg);
                }
            }
        }

        public static IntPtr ResolveDeepChildAtScreenPoint(IntPtr rootHwnd, int screenX, int screenY, out Point clientPt) {
            IntPtr cur = rootHwnd;
            for (int depth = 0; depth < 16; depth++) {
                Point pt = new Point(screenX, screenY);
                if (!ScreenToClient(cur, ref pt)) break;
                IntPtr child = ChildWindowFromPointEx(cur, pt, 0x0001u | 0x0002u | 0x0004u);
                if (child == IntPtr.Zero || child == cur) break;
                cur = child;
            }
            clientPt = new Point(screenX, screenY);
            ScreenToClient(cur, ref clientPt);
            return cur;
        }

        public static IntPtr FindEditableChildHwnd(IntPtr rootHwnd) {
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd)) return rootHwnd;
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(rootHwnd, delegate(IntPtr ch, IntPtr lp) {
                if (!IsWindowVisible(ch) || !IsWindowEnabled(ch)) return true;
                StringBuilder cls = new StringBuilder(128);
                GetClassName(ch, cls, cls.Capacity);
                string c = cls.ToString();
                if (string.Equals(c, "Edit", StringComparison.OrdinalIgnoreCase) ||
                    c.IndexOf("RichEdit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.IndexOf("Scintilla", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.IndexOf("Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.IndexOf("MMUIRenderSubWindowHW", StringComparison.OrdinalIgnoreCase) >= 0) {
                    found = ch;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found != IntPtr.Zero ? found : rootHwnd;
        }

        public static void BackgroundClickAt(long hwnd, int screenX, int screenY, string button, int count, out long targetChildHwnd) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background click: " + hwnd);
            Point cp;
            IntPtr target = ResolveDeepChildAtScreenPoint(root, screenX, screenY, out cp);
            targetChildHwnd = target.ToInt64();
            IntPtr lp = MakeLParam(cp.X, cp.Y);
            string b = string.IsNullOrEmpty(button) ? "left" : button.ToLowerInvariant();

            uint downMsg = WM_LBUTTONDOWN;
            uint upMsg = WM_LBUTTONUP;
            uint dblMsg = WM_LBUTTONDBLCLK;
            IntPtr downWp = new IntPtr(0x0001);
            if (b == "right") {
                downMsg = WM_RBUTTONDOWN;
                upMsg = WM_RBUTTONUP;
                dblMsg = WM_RBUTTONDBLCLK;
                downWp = new IntPtr(0x0002);
            } else if (b == "middle") {
                downMsg = WM_MBUTTONDOWN;
                upMsg = WM_MBUTTONUP;
                dblMsg = WM_MBUTTONDBLCLK;
                downWp = new IntPtr(0x0010);
            }

            PostMessageW(target, WM_MOUSEMOVE, IntPtr.Zero, lp);
            int clicks = count <= 0 ? 1 : (count > 3 ? 3 : count);
            for (int i = 0; i < clicks; i++) {
                uint dMsg = (i == 1) ? dblMsg : downMsg;
                PostMessageW(target, dMsg, downWp, lp);
                Thread.Sleep(8);
                PostMessageW(target, upMsg, IntPtr.Zero, lp);
                if (i + 1 < clicks) Thread.Sleep(12);
            }
        }

        public static void BackgroundMove(long hwnd, int screenX, int screenY) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background move: " + hwnd);
            Point cp;
            IntPtr target = ResolveDeepChildAtScreenPoint(root, screenX, screenY, out cp);
            PostMessageW(target, WM_MOUSEMOVE, IntPtr.Zero, MakeLParam(cp.X, cp.Y));
        }

        public static void BackgroundDrag(long hwnd, int x1, int y1, int x2, int y2, int steps) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background drag: " + hwnd);
            int n = steps < 2 ? 8 : (steps > 40 ? 40 : steps);
            Point p1;
            IntPtr target = ResolveDeepChildAtScreenPoint(root, x1, y1, out p1);
            Point p2 = new Point(x2, y2);
            ScreenToClient(target, ref p2);

            IntPtr mkL = new IntPtr(0x0001);
            PostMessageW(target, WM_MOUSEMOVE, IntPtr.Zero, MakeLParam(p1.X, p1.Y));
            PostMessageW(target, WM_LBUTTONDOWN, mkL, MakeLParam(p1.X, p1.Y));
            for (int i = 1; i <= n; i++) {
                int cx = p1.X + (int)Math.Round((double)(p2.X - p1.X) * i / n);
                int cy = p1.Y + (int)Math.Round((double)(p2.Y - p1.Y) * i / n);
                PostMessageW(target, WM_MOUSEMOVE, mkL, MakeLParam(cx, cy));
                Thread.Sleep(5);
            }
            PostMessageW(target, WM_LBUTTONUP, IntPtr.Zero, MakeLParam(p2.X, p2.Y));
        }

        public static void BackgroundScroll(long hwnd, int screenX, int screenY, int delta, bool horizontal) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background scroll: " + hwnd);
            int sx = screenX;
            int sy = screenY;
            IntPtr target = root;
            if (sx < 0 || sy < 0) {
                RectInfo r = GetRect(hwnd);
                sx = r.x + r.width / 2;
                sy = r.y + r.height / 2;
            }
            Point cp;
            target = ResolveDeepChildAtScreenPoint(root, sx, sy, out cp);
            uint msg = horizontal ? WM_MOUSEHWHEEL : WM_MOUSEWHEEL;
            IntPtr wp = new IntPtr(unchecked((long)(uint)((delta << 16) & 0xFFFF0000)));
            PostMessageW(target, msg, wp, MakeLParam(sx, sy));
        }

        public static void BackgroundTypeUnicode(long hwnd, string text, int screenX, int screenY, out string methodUsed) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background type: " + hwnd);
            IntPtr target;
            if (screenX >= 0 && screenY >= 0) {
                Point cp;
                target = ResolveDeepChildAtScreenPoint(root, screenX, screenY, out cp);
            } else {
                target = FindEditableChildHwnd(root);
            }
            methodUsed = "WM_CHAR";
            if (string.IsNullOrEmpty(text)) return;
            string normalized = text.Replace("\r\n", "\n");
            for (int i = 0; i < normalized.Length; i++) {
                char ch = normalized[i];
                if (ch == '\n') {
                    PostMessageW(target, WM_KEYDOWN, new IntPtr(0x0D), new IntPtr(1));
                    PostMessageW(target, WM_CHAR, new IntPtr(0x0D), new IntPtr(1));
                    PostMessageW(target, WM_KEYUP, new IntPtr(0x0D), new IntPtr(unchecked((long)0xC0000001u)));
                } else {
                    PostMessageW(target, WM_CHAR, new IntPtr((int)ch), new IntPtr(1));
                }
                if ((i & 31) == 31) Thread.Sleep(1);
            }
        }

        public static void BackgroundPaste(long hwnd, string text, int screenX, int screenY, bool restoreClipboard, out string methodUsed) {
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background paste: " + hwnd);
            IntPtr target;
            if (screenX >= 0 && screenY >= 0) {
                Point cp;
                target = ResolveDeepChildAtScreenPoint(root, screenX, screenY, out cp);
            } else {
                target = FindEditableChildHwnd(root);
            }

            StringBuilder cls = new StringBuilder(128);
            GetClassName(target, cls, cls.Capacity);
            string c = cls.ToString();
            string payload = text ?? "";
            if (string.Equals(c, "Edit", StringComparison.OrdinalIgnoreCase) ||
                c.IndexOf("RichEdit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                c.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0) {
                IntPtr res;
                IntPtr ok = SendMessageTimeoutW(target, EM_REPLACESEL, new IntPtr(1), payload, SMTO_ABORTIFHUNG, 500u, out res);
                if (ok != IntPtr.Zero) {
                    methodUsed = "EM_REPLACESEL";
                    return;
                }
            }

            if (payload.Length <= 2000) {
                BackgroundTypeUnicode(target.ToInt64(), payload, -1, -1, out methodUsed);
                return;
            }

            bool hadOrig = false;
            string orig = restoreClipboard ? SafeGetClipboardText(out hadOrig) : null;
            SafeSetClipboardText(payload);
            Thread.Sleep(4);
            PostMessageW(target, WM_PASTE, IntPtr.Zero, IntPtr.Zero);
            if (restoreClipboard && hadOrig && orig != null) {
                Thread.Sleep(15);
                SafeSetClipboardText(orig);
            }
            methodUsed = "WM_PASTE";
        }

        public static void BackgroundHotkey(long hwnd, string combo, bool force, int screenX, int screenY) {
            if (string.IsNullOrWhiteSpace(combo)) throw new Exception("Empty hotkey combo");
            string norm = combo.Trim().ToLowerInvariant().Replace(" ", "");
            if (!force && (norm == "ctrl+alt+del" || norm == "ctrl+alt+delete" || norm == "win+l" || norm == "alt+f4")) {
                throw new Exception("Blocked unsafe hotkey '" + combo + "' unless force=true");
            }
            IntPtr root = new IntPtr(hwnd);
            if (!IsWindow(root)) throw new Exception("Invalid hwnd for background hotkey: " + hwnd);
            IntPtr target = root;
            if (screenX >= 0 && screenY >= 0) {
                Point cp;
                target = ResolveDeepChildAtScreenPoint(root, screenX, screenY, out cp);
            } else {
                IntPtr ed = FindEditableChildHwnd(root);
                if (ed != IntPtr.Zero) target = ed;
            }

            string[] parts = combo.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            List<ushort> vks = new List<ushort>();
            bool hasAlt = false;
            for (int i = 0; i < parts.Length; i++) {
                ushort vk = ResolveKeyVk(parts[i]);
                if (vk == 0) throw new Exception("Unknown key token in hotkey: " + parts[i]);
                if (vk == 0x12) hasAlt = true;
                vks.Add(vk);
            }
            for (int i = 0; i < vks.Count; i++) {
                uint sc = MapVirtualKeyW(vks[i], 0u);
                uint downLp = 1u | (sc << 16);
                uint msg = (hasAlt && (vks[i] == 0x12 || i == vks.Count - 1)) ? WM_SYSKEYDOWN : WM_KEYDOWN;
                PostMessageW(target, msg, new IntPtr(vks[i]), new IntPtr(unchecked((long)downLp)));
            }
            Thread.Sleep(4);
            for (int i = vks.Count - 1; i >= 0; i--) {
                uint sc = MapVirtualKeyW(vks[i], 0u);
                uint upLp = 1u | (sc << 16) | (1u << 30) | (1u << 31);
                uint msg = (hasAlt && (vks[i] == 0x12 || i == vks.Count - 1)) ? WM_SYSKEYUP : WM_KEYUP;
                PostMessageW(target, msg, new IntPtr(vks[i]), new IntPtr(unchecked((long)upLp)));
            }
        }

        public static void Drag(int x1, int y1, int x2, int y2, int steps) {
            int n = steps < 2 ? 8 : (steps > 40 ? 40 : steps);
            SetCursorPos(x1, y1);
            Thread.Sleep(8);
            INPUT[] down = new INPUT[] { MakeMouse(0x0002u, 0) };
            SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
            for (int i = 1; i <= n; i++) {
                int cx = x1 + (int)Math.Round((double)(x2 - x1) * i / n);
                int cy = y1 + (int)Math.Round((double)(y2 - y1) * i / n);
                SetCursorPos(cx, cy);
                Thread.Sleep(6);
            }
            INPUT[] up = new INPUT[] { MakeMouse(0x0004u, 0) };
            SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void Scroll(int x, int y, int delta, bool horizontal) {
            if (x >= 0 && y >= 0) {
                SetCursorPos(x, y);
                Thread.Sleep(4);
            }
            uint flag = horizontal ? 0x1000u : 0x0800u;
            INPUT[] inp = new INPUT[] { MakeMouse(flag, delta) };
            SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void TypeUnicode(string text) {
            if (string.IsNullOrEmpty(text)) return;
            string normalized = text.Replace("\r\n", "\n");
            List<INPUT> batch = new List<INPUT>(128);
            int cb = Marshal.SizeOf(typeof(INPUT));

            for (int i = 0; i < normalized.Length; i++) {
                char ch = normalized[i];
                if (ch == '\n') {
                    batch.Add(MakeKey(0x0D, 0, 0u));
                    batch.Add(MakeKey(0x0D, 0, 0x0002u));
                } else {
                    batch.Add(MakeKey(0, (ushort)ch, 0x0004u));
                    batch.Add(MakeKey(0, (ushort)ch, 0x0004u | 0x0002u));
                }
                if (batch.Count >= 64) {
                    SendInput((uint)batch.Count, batch.ToArray(), cb);
                    batch.Clear();
                    Thread.Sleep(2);
                }
            }
            if (batch.Count > 0) {
                SendInput((uint)batch.Count, batch.ToArray(), cb);
            }
        }

        public static void SendCtrlV() {
            INPUT[] inputs = new INPUT[] {
                MakeKey(0x11, 0, 0u),
                MakeKey(0x56, 0, 0u),
                MakeKey(0x56, 0, 0x0002u),
                MakeKey(0x11, 0, 0x0002u)
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static ushort ResolveKeyVk(string tok) {
            string t = tok.Trim().ToLowerInvariant();
            if (t == "ctrl" || t == "control") return 0x11;
            if (t == "alt" || t == "menu") return 0x12;
            if (t == "shift") return 0x10;
            if (t == "win" || t == "lwin") return 0x5B;
            if (t == "enter" || t == "return") return 0x0D;
            if (t == "tab") return 0x09;
            if (t == "esc" || t == "escape") return 0x1B;
            if (t == "space") return 0x20;
            if (t == "backspace" || t == "back") return 0x08;
            if (t == "delete" || t == "del") return 0x2E;
            if (t == "home") return 0x24;
            if (t == "end") return 0x23;
            if (t == "pgup" || t == "pageup") return 0x21;
            if (t == "pgdn" || t == "pagedown") return 0x22;
            if (t == "left") return 0x25;
            if (t == "up") return 0x26;
            if (t == "right") return 0x27;
            if (t == "down") return 0x28;
            if (t == "f1") return 0x70;
            if (t == "f2") return 0x71;
            if (t == "f3") return 0x72;
            if (t == "f4") return 0x73;
            if (t == "f5") return 0x74;
            if (t == "f6") return 0x75;
            if (t == "f7") return 0x76;
            if (t == "f8") return 0x77;
            if (t == "f9") return 0x78;
            if (t == "f10") return 0x79;
            if (t == "f11") return 0x7A;
            if (t == "f12") return 0x7B;
            if (t.Length == 1) {
                char c = char.ToUpperInvariant(t[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (ushort)c;
            }
            return 0;
        }

        public static void SendHotkey(string combo, bool force) {
            if (string.IsNullOrWhiteSpace(combo)) throw new Exception("Empty hotkey combo");
            string norm = combo.Trim().ToLowerInvariant().Replace(" ", "");
            if (!force && (norm == "ctrl+alt+del" || norm == "ctrl+alt+delete" || norm == "win+l" || norm == "alt+f4")) {
                throw new Exception("Blocked unsafe hotkey '" + combo + "' unless force=true");
            }
            string[] parts = combo.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            List<ushort> vks = new List<ushort>();
            for (int i = 0; i < parts.Length; i++) {
                ushort vk = ResolveKeyVk(parts[i]);
                if (vk == 0) throw new Exception("Unknown key token in hotkey: " + parts[i]);
                vks.Add(vk);
            }
            List<INPUT> seq = new List<INPUT>();
            for (int i = 0; i < vks.Count; i++) seq.Add(MakeKey(vks[i], 0, 0u));
            for (int i = vks.Count - 1; i >= 0; i--) seq.Add(MakeKey(vks[i], 0, 0x0002u));
            SendInput((uint)seq.Count, seq.ToArray(), Marshal.SizeOf(typeof(INPUT)));
        }

        // Zero-hop native Win32 clipboard operations directly safe from [MTAThread]
        private static bool TryOpenClipboardWithRetry() {
            for (int i = 0; i < 6; i++) {
                if (OpenClipboard(IntPtr.Zero)) return true;
                Thread.Sleep(3);
            }
            return false;
        }

        public static string SafeGetClipboardText(out bool hasText) {
            hasText = false;
            if (!TryOpenClipboardWithRetry()) return null;
            try {
                if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
                IntPtr hData = GetClipboardData(CF_UNICODETEXT);
                if (hData == IntPtr.Zero) return null;
                IntPtr ptr = GlobalLock(hData);
                if (ptr == IntPtr.Zero) return null;
                try {
                    string s = Marshal.PtrToStringUni(ptr);
                    if (s != null) {
                        hasText = true;
                        return s;
                    }
                    return null;
                } finally {
                    GlobalUnlock(hData);
                }
            } finally {
                CloseClipboard();
            }
        }

        public static List<string> SafeGetClipboardFiles() {
            List<string> files = new List<string>();
            if (!TryOpenClipboardWithRetry()) return files;
            try {
                if (!IsClipboardFormatAvailable(CF_HDROP)) return files;
                IntPtr hDrop = GetClipboardData(CF_HDROP);
                if (hDrop == IntPtr.Zero) return files;
                uint count = DragQueryFileW(hDrop, 0xFFFFFFFFu, null, 0u);
                for (uint i = 0; i < count && i < 256u; i++) {
                    uint len = DragQueryFileW(hDrop, i, null, 0u);
                    StringBuilder sb = new StringBuilder((int)len + 2);
                    DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity);
                    files.Add(sb.ToString());
                }
                return files;
            } finally {
                CloseClipboard();
            }
        }

        public static void SafeGetClipboardAll(out bool hasText, out string text, out List<string> files) {
            hasText = false;
            text = null;
            files = null;
            if (!TryOpenClipboardWithRetry()) return;
            try {
                if (IsClipboardFormatAvailable(CF_UNICODETEXT)) {
                    IntPtr hData = GetClipboardData(CF_UNICODETEXT);
                    if (hData != IntPtr.Zero) {
                        IntPtr ptr = GlobalLock(hData);
                        if (ptr != IntPtr.Zero) {
                            try {
                                text = Marshal.PtrToStringUni(ptr);
                                if (text != null) hasText = true;
                            } finally {
                                GlobalUnlock(hData);
                            }
                        }
                    }
                }
                if (IsClipboardFormatAvailable(CF_HDROP)) {
                    IntPtr hDrop = GetClipboardData(CF_HDROP);
                    if (hDrop != IntPtr.Zero) {
                        uint count = DragQueryFileW(hDrop, 0xFFFFFFFFu, null, 0u);
                        files = new List<string>((int)Math.Min(count, 256u));
                        for (uint i = 0; i < count && i < 256u; i++) {
                            uint len = DragQueryFileW(hDrop, i, null, 0u);
                            StringBuilder sb = new StringBuilder((int)len + 2);
                            DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity);
                            files.Add(sb.ToString());
                        }
                    }
                }
            } finally {
                CloseClipboard();
            }
        }

        public static unsafe bool SafeSetClipboardText(string text) {
            if (!TryOpenClipboardWithRetry()) return false;
            try {
                if (!EmptyClipboard()) return false;
                string payload = text ?? "";
                int bytes = (payload.Length + 1) * 2;
                IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, new UIntPtr((uint)bytes));
                if (hGlobal == IntPtr.Zero) return false;
                IntPtr ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero) {
                    GlobalFree(hGlobal);
                    return false;
                }
                try {
                    byte* dst = (byte*)ptr.ToPointer();
                    if (payload.Length > 0) {
                        fixed (char* src = payload) {
                            System.Buffer.MemoryCopy(src, dst, bytes, payload.Length * 2L);
                        }
                    }
                    *((short*)(dst + payload.Length * 2)) = 0;
                } finally {
                    GlobalUnlock(hGlobal);
                }
                if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero) {
                    GlobalFree(hGlobal);
                    return false;
                }
                return true;
            } finally {
                CloseClipboard();
            }
        }

        public static bool ClearClipboard() {
            if (!TryOpenClipboardWithRetry()) return false;
            try {
                return EmptyClipboard();
            } finally {
                CloseClipboard();
            }
        }

        public static bool SetClipboardFiles(string[] paths) {
            if (paths == null || paths.Length == 0) return false;
            List<string> full = new List<string>(paths.Length);
            int charSum = 1; // trailing double-null
            for (int i = 0; i < paths.Length; i++) {
                if (string.IsNullOrWhiteSpace(paths[i])) continue;
                string p = Path.GetFullPath(paths[i]);
                full.Add(p);
                charSum += p.Length + 1;
            }
            if (full.Count == 0) return false;

            if (!TryOpenClipboardWithRetry()) return false;
            try {
                if (!EmptyClipboard()) return false;
                int totalBytes = 20 + charSum * 2;
                IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, new UIntPtr((uint)totalBytes));
                if (hGlobal == IntPtr.Zero) return false;
                IntPtr ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero) {
                    GlobalFree(hGlobal);
                    return false;
                }
                try {
                    // DROPFILES header: pFiles=20, pt=(0,0), fNC=0, fWide=1
                    Marshal.WriteInt32(ptr, 0, 20);
                    Marshal.WriteInt32(ptr, 16, 1);
                    int byteOff = 20;
                    for (int i = 0; i < full.Count; i++) {
                        char[] c = full[i].ToCharArray();
                        Marshal.Copy(c, 0, new IntPtr(ptr.ToInt64() + byteOff), c.Length);
                        byteOff += c.Length * 2;
                        Marshal.WriteInt16(ptr, byteOff, 0);
                        byteOff += 2;
                    }
                    Marshal.WriteInt16(ptr, byteOff, 0);
                } finally {
                    GlobalUnlock(hGlobal);
                }
                if (SetClipboardData(CF_HDROP, hGlobal) == IntPtr.Zero) {
                    GlobalFree(hGlobal);
                    return false;
                }
                return true;
            } finally {
                CloseClipboard();
            }
        }

        public static void SetKeepAwake(bool enabled) {
            lock (_awakeLock) {
                if (enabled) {
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
                    _keepAwake = true;
                    if (_awakeTimer == null) {
                        _awakeTimer = new System.Threading.Timer(delegate(object state) {
                            lock (_awakeLock) {
                                if (_keepAwake) {
                                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
                                    _keepAwakeHeartbeats++;
                                }
                            }
                        }, null, 30000, 30000);
                    }
                } else {
                    _keepAwake = false;
                    if (_awakeTimer != null) {
                        _awakeTimer.Dispose();
                        _awakeTimer = null;
                    }
                    SetThreadExecutionState(ES_CONTINUOUS);
                }
            }
        }

        public static bool IsChildWindow(long parentHwnd, int childHwnd) {
            if (parentHwnd == 0 || childHwnd == 0) return false;
            IntPtr ch = new IntPtr(childHwnd);
            return IsWindow(ch) && IsChild(new IntPtr(parentHwnd), ch);
        }

        public static bool TrySetNativeText(int nativeHwnd, string text) {
            if (nativeHwnd == 0) return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeoutW(new IntPtr(nativeHwnd), WM_SETTEXT, IntPtr.Zero, text ?? "", SMTO_ABORTIFHUNG, 500u, out res);
            return ok != IntPtr.Zero && res != IntPtr.Zero;
        }

        public static bool TryNativeButtonClick(int nativeHwnd) {
            if (nativeHwnd == 0) return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeoutW(new IntPtr(nativeHwnd), BM_CLICK, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500u, out res);
            return ok != IntPtr.Zero;
        }

        public static bool TryGetNativeText(int nativeHwnd, out string text) {
            text = null;
            if (nativeHwnd == 0) return false;
            IntPtr ch = new IntPtr(nativeHwnd);
            IntPtr lenRes;
            IntPtr okLen = SendMessageTimeoutW(ch, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500u, out lenRes);
            if (okLen == IntPtr.Zero) return false;
            long rawLen = lenRes.ToInt64();
            if (rawLen <= 0) {
                text = "";
                return true;
            }
            int cap = (int)Math.Min(rawLen + 2L, 65538L);
            StringBuilder sb = new StringBuilder(cap);
            IntPtr getRes;
            IntPtr okGet = SendMessageTimeoutW(ch, WM_GETTEXT, new IntPtr(cap), sb, SMTO_ABORTIFHUNG, 500u, out getRes);
            if (okGet == IntPtr.Zero) return false;
            text = sb.ToString();
            return true;
        }

        public static Dictionary<string, object> GetHealthSnapshot(long totalCalls, long totalCallMs) {
            Process proc = Process.GetCurrentProcess();
            proc.Refresh();
            IntPtr hProc = proc.Handle;
            uint gdi = GetGuiResources(hProc, 0);
            uint usr = GetGuiResources(hProc, 1);

            LASTINPUTINFO lii = new LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            long idleMs = 0;
            if (GetLastInputInfo(ref lii)) {
                uint nowTick = unchecked((uint)Environment.TickCount);
                idleMs = unchecked(nowTick - lii.dwTime);
            }

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = true;
            d["pid"] = proc.Id;
            d["gdiObjects"] = (int)gdi;
            d["userObjects"] = (int)usr;
            d["handleCount"] = proc.HandleCount;
            d["workingSetMb"] = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 2);
            d["privateMb"] = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 2);
            d["gcGen0"] = GC.CollectionCount(0);
            d["gcGen1"] = GC.CollectionCount(1);
            d["gcGen2"] = GC.CollectionCount(2);
            d["userIdleMs"] = idleMs;
            d["keepAwake"] = _keepAwake;
            d["keepAwakeHeartbeats"] = Interlocked.Read(ref _keepAwakeHeartbeats);
            d["uptimeSec"] = Math.Round((DateTime.UtcNow - _startUtc).TotalSeconds, 1);
            d["totalCalls"] = totalCalls;
            d["avgCallMs"] = totalCalls > 0 ? Math.Round((double)totalCallMs / totalCalls, 2) : 0.0;
            d["uiaCacheCount"] = Uia3Service.GetCacheCount();
            d["uiaCacheHits"] = Uia3Service.GetCacheHits();
            d["ocrCacheCount"] = OcrService.GetCacheCount();
            d["ocrCacheHits"] = OcrService.GetCacheHits();
            d["templateCacheCount"] = TemplateService.GetCacheCount();
            d["cdpConnections"] = CdpBridge.GetConnectionCount();
            Point curPt = GetCursorPosPoint();
            d["cursorX"] = curPt.X;
            d["cursorY"] = curPt.Y;
            d["foregroundHwnd"] = GetForegroundHwnd();
            d["defaultInputMode"] = "background";
            d["version"] = "6.0.0";
            return d;
        }
    }
}
