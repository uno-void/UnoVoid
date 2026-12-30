using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace MacShell
{
    internal static class Native
    {
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WM_HOTKEY = 0x0312;
        public const int WM_APPBAR = 0x0400 + 77;
        public const int WM_DOCK_APPBAR = 0x0400 + 78;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WH_KEYBOARD_LL = 13;
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;
        public const int VK_LSHIFT = 0xA0;
        public const int VK_RSHIFT = 0xA1;
        public const int VK_SPACE = 0x20;
        public const int MOD_ALT = 0x0001;
        public const int SW_HIDE = 0;
        public const int SW_SHOWNORMAL = 1;
        public const int SW_SHOW = 5;
        public const int SW_RESTORE = 9;
        public const int ULW_ALPHA = 2;
        public const byte AC_SRC_OVER = 0;
        public const byte AC_SRC_ALPHA = 1;

        public const int ABM_NEW = 0x00000000;
        public const int ABM_REMOVE = 0x00000001;
        public const int ABM_QUERYPOS = 0x00000002;
        public const int ABM_SETPOS = 0x00000003;
        public const int ABM_GETSTATE = 0x00000004;
        public const int ABM_GETTASKBARPOS = 0x00000005;
        public const int ABE_LEFT = 0;
        public const int ABE_TOP = 1;
        public const int ABE_RIGHT = 2;
        public const int ABE_BOTTOM = 3;
        public const int ABN_POSCHANGED = 0x00000001;
        public const int ABN_FULLSCREENAPP = 0x00000002;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_FRAMECHANGED = 0x0020;

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd;
            public POINT ptMinPosition, ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode, scanCode, flags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uCallbackMessage;
            public int uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        private static readonly Guid IID_IShellItemImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
        private static readonly string SelfProcName = Process.GetCurrentProcess().ProcessName;
        private static ulong _prevIdle, _prevKernel, _prevUser;

        public static bool IsSelfProcess(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            return string.Equals(proc, SelfProcName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(proc, "UnoVoid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(proc, "MacShell", StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string lpString);
        public static readonly int WM_MACSHELL_WAKE = RegisterWindowMessage("MacShell_V2_WakeUp");

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowArranged(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll", ExactSpelling = true)] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll", ExactSpelling = true)] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true)] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] public static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, IntPtr lpvBits, ref BITMAPINFOHEADER lpbmi, uint uUsage);
        [DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT attrValue, int attrSize);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr hProc, ref uint len, StringBuilder aumid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);
        [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")] private static extern bool K32EmptyWorkingSet(IntPtr hProcess);
        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(int dwMessage, ref APPBARDATA pData);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        public sealed class OpenWindowInfo
        {
            public IntPtr Hwnd;
            public string Title;
            public string ProcessName;
            public string ExePath;
            public string Aumid;
            public bool Minimized;
        }

        public static bool IsWindowCloaked(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try { int c; return DwmGetWindowAttribute(hwnd, 14, out c, sizeof(int)) == 0 && c != 0; }
            catch { return false; }
        }

        public static void EnableRoundedCorners(IntPtr hwnd, int preference)
        {
            if (hwnd == IntPtr.Zero) return;
            try { DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int)); } catch { }
        }

        public static void EnableDarkTitleBar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try { int on = 1; DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }
        }

        public static bool IsTaskbarVisible()
        {
            IntPtr h = FindWindow("Shell_TrayWnd", null);
            return h != IntPtr.Zero && IsWindowVisible(h);
        }

        public static void SetTaskbarVisible(bool visible)
        {
            int cmd = visible ? SW_SHOW : SW_HIDE;
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) ShowWindow(main, cmd);
            IntPtr sec = FindWindow("Shell_SecondaryTrayWnd", null);
            if (sec != IntPtr.Zero) ShowWindow(sec, cmd);
        }

        public static bool ForceFocusWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
            try
            {
                if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                SwitchToThisWindow(hwnd, true);
                IntPtr fg = GetForegroundWindow();
                uint curTid = GetCurrentThreadId();
                uint unused;
                uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out unused) : 0;
                uint tgtTid = GetWindowThreadProcessId(hwnd, out unused);
                bool aFg = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
                bool aTgt = tgtTid != 0 && tgtTid != curTid && tgtTid != fgTid && AttachThreadInput(curTid, tgtTid, true);
                try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); }
                finally
                {
                    if (aTgt) AttachThreadInput(curTid, tgtTid, false);
                    if (aFg) AttachThreadInput(curTid, fgTid, false);
                }
                return true;
            }
            catch { return false; }
        }

        private static void GetInvisibleBorderPadding(IntPtr hwnd, out int padL, out int padT, out int padR, out int padB)
        {
            padL = 0; padT = 0; padR = 0; padB = 0;
            RECT winRc, extRc;
            if (GetWindowRect(hwnd, out winRc) && DwmGetWindowAttribute(hwnd, 9, out extRc, Marshal.SizeOf(typeof(RECT))) == 0)
            {
                padL = Math.Max(0, Math.Min(16, extRc.Left - winRc.Left));
                padT = Math.Max(0, Math.Min(16, extRc.Top - winRc.Top));
                padR = Math.Max(0, Math.Min(16, winRc.Right - extRc.Right));
                padB = Math.Max(0, Math.Min(16, winRc.Bottom - extRc.Bottom));
            }
        }

        private const int MacWinMarginX = 5;
        private const int MacWinMarginY = 5;
        private const int MacSplitGap = 6;

        public static int MenuBarVisualInsetTop;
        public static int DockVisualInsetBottom;
        public static int DockVisualInsetLeft;
        public static int DockVisualInsetRight;

        // Measures pixels already reserved by a non-autohide Windows Taskbar on the given edge so DockAppBarHost NEVER double-stacks above it!
        public static int GetTaskbarReservedEdge(string pos, Rectangle scr)
        {
            try
            {
                APPBARDATA abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
                uint state = (uint)SHAppBarMessage(ABM_GETSTATE, ref abd);
                if ((state & 1u) != 0u) return 0; // ABS_AUTOHIDE enabled -> taskbar reserves 0px
                if (SHAppBarMessage(ABM_GETTASKBARPOS, ref abd) == IntPtr.Zero) return 0;
                int px = 0;
                if (pos == "Bottom" && abd.uEdge == ABE_BOTTOM) px = scr.Bottom - abd.rc.Top;
                else if (pos == "Left" && abd.uEdge == ABE_LEFT) px = abd.rc.Right - scr.Left;
                else if (pos == "Right" && abd.uEdge == ABE_RIGHT) px = scr.Right - abd.rc.Left;
                return (px > 0 && px < 180) ? px : 0;
            }
            catch { return 0; }
        }

        // Exact visual desktop work area directly between Menu Bar and Dock (immune to hidden Windows Taskbar double-reservation on any laptop/DPI).
        public static Rectangle GetMacSafeWorkArea(IntPtr hwnd)
        {
            System.Windows.Forms.Screen scrObj = System.Windows.Forms.Screen.FromHandle(hwnd);
            if (!scrObj.Primary) return scrObj.WorkingArea;
            Rectangle b = scrObj.Bounds;
            int l = b.Left + Math.Max(0, DockVisualInsetLeft);
            int t = b.Top + Math.Max(0, MenuBarVisualInsetTop);
            int r = b.Right - Math.Max(0, DockVisualInsetRight);
            int bt = b.Bottom - Math.Max(0, DockVisualInsetBottom);
            if (r - l < 400 || bt - t < 300) return scrObj.WorkingArea;
            return new Rectangle(l, t, r - l, bt - t);
        }

        // Forces DWM & UWP ApplicationFrameHost to rebuild the rounded corner clip geometry (fixes square-corner lock after leaving Snap/Maximize).
        private static void SetRoundedBoundsWithRefresh(IntPtr hwnd, int x, int y, int w, int h, bool noActivate)
        {
            uint flags = SWP_NOZORDER | SWP_FRAMECHANGED | (noActivate ? SWP_NOACTIVATE : 0u);
            EnableRoundedCorners(hwnd, 0);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, Math.Max(100, w - 1), h, flags);
            EnableRoundedCorners(hwnd, 2);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, flags);
        }

        // Places the window's VISIBLE frame (DWMWA_EXTENDED_FRAME_BOUNDS) at exact screen coords [visL, visT, visR, visB].
        // Runs a post-restore DWM feedback pass so invisible border growth after leaving Snap/Maximize NEVER creates extra gaps on any DPI!
        private static void SetRoundedBoundsExactVisible(IntPtr hwnd, int visL, int visT, int visR, int visB, bool noActivate)
        {
            int visW = Math.Max(200, visR - visL);
            int visH = Math.Max(140, visB - visT);
            int pL, pT, pR, pB;
            GetInvisibleBorderPadding(hwnd, out pL, out pT, out pR, out pB);
            SetRoundedBoundsWithRefresh(hwnd, visL - pL, visT - pT, visW + pL + pR, visH + pT + pB, noActivate);

            RECT curWin, actualExt;
            if (GetWindowRect(hwnd, out curWin) && DwmGetWindowAttribute(hwnd, 9, out actualExt, Marshal.SizeOf(typeof(RECT))) == 0)
            {
                int dL = visL - actualExt.Left;
                int dT = visT - actualExt.Top;
                int dR = visR - actualExt.Right;
                int dB = visB - actualExt.Bottom;
                if ((Math.Abs(dL) >= 2 || Math.Abs(dT) >= 2 || Math.Abs(dR) >= 2 || Math.Abs(dB) >= 2)
                    && Math.Abs(dL) <= 28 && Math.Abs(dT) <= 28 && Math.Abs(dR) <= 28 && Math.Abs(dB) <= 28)
                {
                    uint flags = SWP_NOZORDER | SWP_FRAMECHANGED | (noActivate ? SWP_NOACTIVATE : 0u);
                    SetWindowPos(hwnd, IntPtr.Zero, curWin.Left + dL, curWin.Top + dT,
                        Math.Max(200, curWin.Width - dL + dR), Math.Max(140, curWin.Height - dT + dB), flags);
                }
            }
        }

        public static void TileForegroundWindow(int mode) // 0=Left, 1=Right, 2=Full, 3=Center
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindow(fg)) return;
            string pName = GetProcessNameForWindow(fg);
            if (IsSelfProcess(pName) || string.Equals(pName, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                List<OpenWindowInfo> wins = GetOpenAppWindows();
                if (wins.Count == 0) return;
                fg = wins[0].Hwnd;
            }
            if (IsIconic(fg) || IsZoomed(fg) || IsWindowArranged(fg)) ShowWindow(fg, SW_RESTORE);
            Rectangle safe = GetMacSafeWorkArea(fg);
            int halfW = (safe.Width - MacWinMarginX * 2 - MacSplitGap) / 2;
            int visT = safe.Top + MacWinMarginY;
            int visB = safe.Bottom - MacWinMarginY;
            if (mode == 0) SetRoundedBoundsExactVisible(fg, safe.Left + MacWinMarginX, visT, safe.Left + MacWinMarginX + halfW, visB, false);
            else if (mode == 1) SetRoundedBoundsExactVisible(fg, safe.Left + MacWinMarginX + halfW + MacSplitGap, visT, safe.Right - MacWinMarginX, visB, false);
            else if (mode == 2) SetRoundedBoundsExactVisible(fg, safe.Left + MacWinMarginX, visT, safe.Right - MacWinMarginX, visB, false);
            else SetRoundedBoundsExactVisible(fg, safe.Left + safe.Width / 8, safe.Top + safe.Height / 10, safe.Right - safe.Width / 8, safe.Bottom - safe.Height / 10, false);
            ForceFocusWindow(fg);
        }

        public static bool IsScreenCaptureOverlay(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            string proc = GetProcessNameForWindow(hwnd);
            if (!string.IsNullOrEmpty(proc) &&
                (string.Equals(proc, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(proc, "SnippingTool", StringComparison.OrdinalIgnoreCase)))
                return true;
            string title = GetWindowTitle(hwnd);
            if (!string.IsNullOrEmpty(title) &&
                (title.IndexOf("Screen Snipping", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 title.IndexOf("Snipping Tool", StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            return false;
        }

        public static bool IsSnapAssistOrShellOverlayActive()
        {
            bool active = false;
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && IsShellOverlayClass(fg)) return true;
            EnumWindows(delegate(IntPtr hwnd, IntPtr lp)
            {
                if (!IsWindowVisible(hwnd) || IsWindowCloaked(hwnd)) return true;
                if (IsShellOverlayClass(hwnd))
                {
                    RECT rc;
                    if (GetWindowRect(hwnd, out rc) && rc.Width >= 240 && rc.Height >= 160)
                    {
                        active = true;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return active;
        }

        private static bool IsShellOverlayClass(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            StringBuilder sb = new StringBuilder(64);
            GetClassName(hwnd, sb, sb.Capacity);
            string cn = sb.ToString();
            return cn == "MultitaskingViewFrame"
                || cn == "XamlExplorerHostIslandWindow"
                || cn == "ForegroundStaging"
                || cn == "TaskListThumbnailWnd"
                || cn == "Windows.UI.Core.CoreWindow";
        }

        // Converts a newly maximized window into a cleanly framed macOS-style rounded window so all 4 rounded corners stay clearly visible.
        public static bool ApplyMacRoundedFullWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || !IsZoomed(hwnd) || IsScreenCaptureOverlay(hwnd) || IsShellOverlayClass(hwnd)) return false;
            if (IsSnapAssistOrShellOverlayActive()) return false;
            int style = GetWindowLong(hwnd, -16); // GWL_STYLE
            if ((style & 0x00C00000) == 0) return false; // skip borderless fullscreen games/videos
            string proc = GetProcessNameForWindow(hwnd);
            if (string.IsNullOrEmpty(proc) || IsSelfProcess(proc)) return false;
            Rectangle scr = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            Rectangle safe = GetMacSafeWorkArea(hwnd);
            if (safe.Width < 400 || safe.Height < 300 || safe == scr) return false;

            ShowWindow(hwnd, SW_RESTORE);
            SetRoundedBoundsExactVisible(hwnd, safe.Left + MacWinMarginX, safe.Top + MacWinMarginY, safe.Right - MacWinMarginX, safe.Bottom - MacWinMarginY, false);
            return true;
        }

        private static bool _snapBarModified;
        private static bool _snapBarHadOrig;
        private static object _snapBarOrigVal;

        // Disables Windows 11 top-of-screen black Snap Bar ONLY while MacShell is running, restoring original state on exit.
        public static void SetWindowsSnapBarDisabled(bool disable, bool forceRestore = false)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", true))
                {
                    if (key == null) return;
                    if (disable)
                    {
                        if (!_snapBarModified)
                        {
                            _snapBarOrigVal = key.GetValue("EnableSnapBar");
                            _snapBarHadOrig = _snapBarOrigVal != null;
                            _snapBarModified = true;
                        }
                        key.SetValue("EnableSnapBar", 0, RegistryValueKind.DWord);
                    }
                    else if (_snapBarModified)
                    {
                        if (_snapBarHadOrig && _snapBarOrigVal != null)
                            key.SetValue("EnableSnapBar", _snapBarOrigVal, RegistryValueKind.DWord);
                        else if (key.GetValue("EnableSnapBar") != null)
                            key.DeleteValue("EnableSnapBar", false);
                        _snapBarModified = false;
                    }
                    else if (forceRestore)
                    {
                        key.SetValue("EnableSnapBar", 1, RegistryValueKind.DWord);
                    }
                    else return;
                }
                IntPtr res;
                SendMessageTimeout(HWND_BROADCAST, 0x001A, IntPtr.Zero, "TraySettings", 0x0002, 400, out res);
                SendMessageTimeout(HWND_BROADCAST, 0x001A, IntPtr.Zero, null, 0x0002, 400, out res);
            }
            catch { }
        }

        // Detects ANY Windows-snapped split-screen window via official IsWindowArranged() (supports 50/50, 60/40, 32/68, 3-col, 4-corner),
        // clears Windows DWM's square-corner Snap/Arranged state via SetWindowPlacement, and keeps its exact split ratio with crisp macOS rounded corners.
        // Safely pauses whenever Windows 11 Snap Assist / Snap Layouts / Task View is open so Snap Assist never freezes!
        public static bool ApplyMacRoundedSplitWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsZoomed(hwnd) || IsIconic(hwnd)) return false;
            if (!IsWindowArranged(hwnd)) return false; // fast-path exit before any DWM/OpenProcess calls!
            if (IsWindowCloaked(hwnd) || IsScreenCaptureOverlay(hwnd) || IsShellOverlayClass(hwnd)) return false;
            int style = GetWindowLong(hwnd, -16);
            if ((style & 0x00C00000) == 0 || (style & 0x00040000) == 0) return false; // requires caption + resizable (WS_THICKFRAME)
            if ((GetWindowLong(hwnd, -20) & WS_EX_TOOLWINDOW) != 0) return false;
            string proc = GetProcessNameForWindow(hwnd);
            if (string.IsNullOrEmpty(proc) || IsSelfProcess(proc)) return false;

            RECT extRc;
            if (DwmGetWindowAttribute(hwnd, 9, out extRc, Marshal.SizeOf(typeof(RECT))) != 0)
                if (!GetWindowRect(hwnd, out extRc)) return false;
            Rectangle wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            Rectangle safe = GetMacSafeWorkArea(hwnd);
            if (safe.Width < 600 || safe.Height < 300) return false;

            int halfGap = MacSplitGap / 2;
            int midX = safe.Left + safe.Width / 2;
            int midY = safe.Top + safe.Height / 2;
            bool flushLeft = Math.Abs(extRc.Left - safe.Left) <= 12 || Math.Abs(extRc.Left - wa.Left) <= 12;
            bool flushRight = Math.Abs(extRc.Right - safe.Right) <= 12 || Math.Abs(extRc.Right - wa.Right) <= 12;
            bool flushTop = Math.Abs(extRc.Top - safe.Top) <= 12 || Math.Abs(extRc.Top - wa.Top) <= 12;
            bool flushBottom = Math.Abs(extRc.Bottom - safe.Bottom) <= 16 || Math.Abs(extRc.Bottom - wa.Bottom) <= 16;

            int newL = flushLeft ? (safe.Left + MacWinMarginX)
                : (Math.Abs(extRc.Left - midX) <= 16 ? (midX + (MacSplitGap - halfGap)) : (extRc.Left + halfGap));
            int newR = flushRight ? (safe.Right - MacWinMarginX)
                : (Math.Abs(extRc.Right - midX) <= 16 ? (midX - halfGap) : (extRc.Right - halfGap));
            int newT = flushTop ? (safe.Top + MacWinMarginY)
                : (Math.Abs(extRc.Top - midY) <= 16 ? (midY + (MacSplitGap - halfGap)) : (extRc.Top + halfGap));
            int newB = flushBottom ? (safe.Bottom - MacWinMarginY)
                : (Math.Abs(extRc.Bottom - midY) <= 16 ? (midY - halfGap) : (extRc.Bottom - halfGap));
            if (newR - newL < 220 || newB - newT < 160) return false;

            // Clearing DWM's Arranged/Snapped state is REQUIRED on Windows 11 before DWM will draw rounded corners!
            WINDOWPLACEMENT wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (GetWindowPlacement(hwnd, ref wp))
            {
                wp.rcNormalPosition = new RECT
                {
                    Left = newL - wa.Left,
                    Top = newT - wa.Top,
                    Right = newR - wa.Left,
                    Bottom = newB - wa.Top
                };
                wp.showCmd = SW_SHOWNORMAL;
                SetWindowPlacement(hwnd, ref wp);
            }
            if (IsWindowArranged(hwnd))
                ShowWindow(hwnd, SW_RESTORE);
            SetRoundedBoundsExactVisible(hwnd, newL, newT, newR, newB, true);
            return true;
        }

        // Aligns ALL visible Windows-snapped split-screen windows (both left and right halves, even the unfocused half!),
        // automatically yielding whenever Windows 11 Snap Assist / Task View / Snap Layouts overlay is active.
        public static void ApplyMacRoundedSplitWindowsAll()
        {
            if (IsSnapAssistOrShellOverlayActive()) return;
            EnumWindows(delegate(IntPtr hwnd, IntPtr lp)
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsZoomed(hwnd)) return true;
                if (GetWindow(hwnd, 4) != IntPtr.Zero) return true;
                if ((GetWindowLong(hwnd, -20) & WS_EX_TOOLWINDOW) != 0) return true;
                ApplyMacRoundedSplitWindow(hwnd);
                return true;
            }, IntPtr.Zero);
        }

        public static void SendKeyCombo(params byte[] vks)
        {
            for (int i = 0; i < vks.Length; i++) keybd_event(vks[i], 0, 0, UIntPtr.Zero);
            for (int i = vks.Length - 1; i >= 0; i--) keybd_event(vks[i], 0, 2, UIntPtr.Zero);
        }

        public static void OpenNativeTaskView() { SendKeyCombo(0x5B, 0x09); }
        public static void TriggerScreenshotSnip() { SendKeyCombo(0x5B, 0xA0, 0x53); }
        public static void MediaPlayPause() { SendKeyCombo(0xB3); }
        public static void MediaNext() { SendKeyCombo(0xB0); }
        public static void MediaPrev() { SendKeyCombo(0xB1); }

        public static void ToggleDesktop()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Type t = Type.GetTypeFromProgID("Shell.Application");
                    object o = Activator.CreateInstance(t);
                    t.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, o, null);
                }
                catch { }
            });
        }

        public static void OpenUri(string uri)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
            });
        }

        public static void SetDisplayProjectMode(string arg)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe");
                    Process.Start(new ProcessStartInfo { FileName = File.Exists(exe) ? exe : "DisplaySwitch.exe", Arguments = arg ?? "", UseShellExecute = false, CreateNoWindow = true });
                }
                catch { }
            });
        }

        public static void MoveToRecycleBin(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    SHFILEOPSTRUCT op = new SHFILEOPSTRUCT { wFunc = 0x0003, pFrom = path + "\0\0", fFlags = 0x0040 | 0x0010 | 0x0004 };
                    SHFileOperation(ref op);
                }
                catch { }
            });
        }

        public static int DetectCorner(int x, int y, Rectangle scr, int tol)
        {
            bool l = x <= scr.Left + tol, r = x >= scr.Right - 1 - tol;
            bool t = y <= scr.Top + tol, b = y >= scr.Bottom - 1 - tol;
            if (l && t) return 1;
            if (r && t) return 2;
            if (l && b) return 3;
            if (r && b) return 4;
            return 0;
        }

        public static string GetWindowTitle(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessInfoForWindow(IntPtr hwnd, out string exePath)
        {
            string unused;
            return GetProcessInfoForWindow(hwnd, out exePath, out unused);
        }

        private static string QueryProcessInfoByPid(uint pid, out string exePath, out string aumid)
        {
            exePath = "";
            aumid = "";
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(0x1000, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    uint aLen = 256;
                    StringBuilder asb = new StringBuilder((int)aLen);
                    if (GetApplicationUserModelId(hProc, ref aLen, asb) == 0)
                        aumid = asb.ToString();

                    StringBuilder sb = new StringBuilder(512);
                    int cap = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref cap))
                    {
                        exePath = sb.ToString();
                        return Path.GetFileNameWithoutExtension(exePath);
                    }
                }
                finally { CloseHandle(hProc); }
            }
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName; }
            catch { return ""; }
        }

        public static string GetProcessInfoForWindow(IntPtr hwnd, out string exePath, out string aumid)
        {
            exePath = "";
            aumid = "";
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return "";
            string proc = QueryProcessInfoByPid(pid, out exePath, out aumid);

            // Windows 10/11 hosts UWP apps (Settings, Calculator, Store, Clock, etc.) inside ApplicationFrameHost.exe.
            // Unwrap the child CoreWindow to get the REAL app process & AUMID so Settings matches the pinned icon and UWP apps get real HD icons!
            if (string.Equals(proc, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                uint realPid = 0;
                EnumChildWindows(hwnd, delegate(IntPtr child, IntPtr lp)
                {
                    uint cpid;
                    GetWindowThreadProcessId(child, out cpid);
                    if (cpid != 0 && cpid != pid)
                    {
                        realPid = cpid;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                if (realPid == 0) return ""; // ghost/suspended UWP frame without an active app
                return QueryProcessInfoByPid(realPid, out exePath, out aumid);
            }
            return proc;
        }

        public static string GetProcessNameForWindow(IntPtr hwnd)
        {
            string unused;
            return GetProcessInfoForWindow(hwnd, out unused);
        }

        public static string GetActiveAppName()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return "File Explorer";
            string name = GetProcessNameForWindow(fg);
            if (string.IsNullOrEmpty(name) ||
                IsSelfProcess(name) ||
                string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase))
                return "File Explorer";
            if (string.Equals(name, "Code", StringComparison.OrdinalIgnoreCase)) return "VS Code";
            if (string.Equals(name, "WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return "Terminal";
            if (string.Equals(name, "SystemSettings", StringComparison.OrdinalIgnoreCase)) return "Pengaturan";
            if (string.Equals(name, "CalculatorApp", StringComparison.OrdinalIgnoreCase)) return "Calculator";
            if (string.Equals(name, "WinStore.App", StringComparison.OrdinalIgnoreCase)) return "Microsoft Store";
            return char.ToUpper(name[0]) + name.Substring(1);
        }

        public static List<OpenWindowInfo> GetOpenAppWindows()
        {
            List<OpenWindowInfo> list = new List<OpenWindowInfo>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr lp)
            {
                if (!IsWindowVisible(hwnd) || IsWindowCloaked(hwnd)) return true;
                if (GetWindow(hwnd, 4) != IntPtr.Zero) return true;
                if ((GetWindowLong(hwnd, -20) & WS_EX_TOOLWINDOW) != 0) return true;
                string title = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title)) return true;
                string exePath, aumid;
                string proc = GetProcessInfoForWindow(hwnd, out exePath, out aumid);
                if (string.IsNullOrEmpty(proc) ||
                    IsSelfProcess(proc) ||
                    string.Equals(proc, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase) && title == "Program Manager"))
                    return true;
                list.Add(new OpenWindowInfo { Hwnd = hwnd, Title = title, ProcessName = proc, ExePath = exePath, Aumid = aumid, Minimized = IsIconic(hwnd) });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static bool ShouldIntelligentHide(Rectangle winRect, Rectangle scr, bool isZoomed)
        {
            if (isZoomed) return true;
            if (winRect.Width <= 0 || winRect.Height <= 0) return false;
            bool touchesBottom = winRect.Bottom >= scr.Bottom - 84;
            bool tallEnough = winRect.Height >= (int)(scr.Height * 0.72);
            bool wideEnough = winRect.Width >= (int)(scr.Width * 0.45);
            return touchesBottom && tallEnough && wideEnough;
        }

        public static bool IsWindowTrueFullscreen(Rectangle extRc, Rectangle scr, Rectangle wa, int style, string className)
        {
            if (scr.Width < 320 || scr.Height < 200) return false;
            bool coversScreen = extRc.Left <= scr.Left + 2 && extRc.Top <= scr.Top + 2
                && extRc.Right >= scr.Right - 2 && extRc.Bottom >= scr.Bottom - 2;
            if (!coversScreen) return false;
            if ((style & 0x00C00000) != 0x00C00000) return true; // borderless fullscreen (YouTube/Chrome/Edge/Brave/Firefox F11, VLC, games, slides)
            return className == "ApplicationFrameWindow" && wa != scr; // UWP fullscreen covering AppBars (Media Player, Netflix, Photos)
        }

        public static bool IsForegroundTrueFullscreen()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindow(fg) || !IsWindowVisible(fg) || IsIconic(fg)) return false;
            StringBuilder cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            string cn = cls.ToString();
            if (cn == "Progman" || cn == "WorkerW" || cn == "Shell_TrayWnd" || cn == "Shell_SecondaryTrayWnd"
                || IsShellOverlayClass(fg))
                return false;
            if (IsScreenCaptureOverlay(fg)) return false;
            string proc = GetProcessNameForWindow(fg);
            if (string.IsNullOrEmpty(proc) || IsSelfProcess(proc)) return false;

            System.Windows.Forms.Screen scrObj = System.Windows.Forms.Screen.FromHandle(fg);
            if (!scrObj.Primary) return false;

            RECT rc;
            if (DwmGetWindowAttribute(fg, 9, out rc, Marshal.SizeOf(typeof(RECT))) != 0)
                if (!GetWindowRect(fg, out rc)) return false;
            return IsWindowTrueFullscreen(new Rectangle(rc.Left, rc.Top, rc.Width, rc.Height), scrObj.Bounds, scrObj.WorkingArea, GetWindowLong(fg, -16), cn);
        }

        public static bool IsForegroundHalfOrFullscreen()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindowVisible(fg) || IsIconic(fg)) return false;
            StringBuilder cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            string cn = cls.ToString();
            if (cn == "Progman" || cn == "WorkerW" || cn == "Shell_TrayWnd" || cn == "Shell_SecondaryTrayWnd")
                return false;
            string proc = GetProcessNameForWindow(fg);
            if (string.IsNullOrEmpty(proc) ||
                IsSelfProcess(proc) ||
                (string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(GetWindowTitle(fg))))
                return false;
            RECT rc;
            if (!GetWindowRect(fg, out rc)) return false;
            Rectangle scr = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            return ShouldIntelligentHide(new Rectangle(rc.Left, rc.Top, rc.Width, rc.Height), scr, IsZoomed(fg));
        }

        public static Bitmap ExtractHighResIconBitmap(string path, int size)
        {
            if (string.IsNullOrEmpty(path)) return null;
            IShellItemImageFactory factory = null;
            IntPtr hBmp = IntPtr.Zero;
            try
            {
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, IID_IShellItemImageFactory, out factory) != 0 || factory == null)
                    return null;
                SIZE sz = new SIZE { cx = size, cy = size };
                if (factory.GetImage(sz, 0x05, out hBmp) != 0 || hBmp == IntPtr.Zero) return null;

                Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                BitmapData bd = result.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                IntPtr hdc = GetDC(IntPtr.Zero);
                try
                {
                    BITMAPINFOHEADER bmi = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                        biWidth = size,
                        biHeight = -size,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    };
                    if (GetDIBits(hdc, hBmp, 0, (uint)size, bd.Scan0, ref bmi, 0) == 0)
                    {
                        result.UnlockBits(bd);
                        result.Dispose();
                        return null;
                    }
                }
                finally { ReleaseDC(IntPtr.Zero, hdc); }
                result.UnlockBits(bd);
                return result;
            }
            catch { return null; }
            finally
            {
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                if (factory != null) { try { Marshal.ReleaseComObject(factory); } catch { } }
            }
        }

        public static int GetCpuPercent()
        {
            FILETIME idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            ulong i = ((ulong)idle.dwHighDateTime << 32) | idle.dwLowDateTime;
            ulong k = ((ulong)kernel.dwHighDateTime << 32) | kernel.dwLowDateTime;
            ulong u = ((ulong)user.dwHighDateTime << 32) | user.dwLowDateTime;
            if (_prevKernel == 0 && _prevUser == 0) { _prevIdle = i; _prevKernel = k; _prevUser = u; return 0; }
            ulong dIdle = i - _prevIdle, dTotal = (k - _prevKernel) + (u - _prevUser);
            _prevIdle = i; _prevKernel = k; _prevUser = u;
            if (dTotal == 0) return 0;
            return Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (dTotal - dIdle) / dTotal)));
        }

        public static int GetSystemRamPercent()
        {
            MEMORYSTATUSEX ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            return GlobalMemoryStatusEx(ref ms) ? (int)ms.dwMemoryLoad : 0;
        }

        public static bool SetStartWithWindows(bool enable)
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                if (enable)
                {
                    using (RegistryKey ser = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize"))
                        if (ser != null) ser.SetValue("StartupDelayInMSec", 0, RegistryValueKind.DWord);
                }
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return false;
                    if (key.GetValue("MacShell") != null) key.DeleteValue("MacShell", false);
                    if (enable) key.SetValue("UnoVoid", "\"" + exe + "\"");
                    else if (key.GetValue("UnoVoid") != null) key.DeleteValue("UnoVoid", false);
                }
                return true;
            }
            catch { return false; }
        }

        public static bool HasLegacyStartupEntry()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                    return key != null && key.GetValue("MacShell") != null;
            }
            catch { return false; }
        }

        public static bool GetStartWithWindows()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    string val = key.GetValue("UnoVoid") as string;
                    if (string.IsNullOrWhiteSpace(val)) return false;
                    string clean = val.Trim().Trim('"');
                    return File.Exists(clean) && string.Equals(clean, exe, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static void TrimMemory()
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                IntPtr h = GetCurrentProcess();
                K32EmptyWorkingSet(h);
                SetProcessWorkingSetSize(h, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }

        // Low-latency periodic trim: releases unused managed objects & pages without stalling active animations.
        public static void TrimMemorySoft()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                IntPtr h = GetCurrentProcess();
                K32EmptyWorkingSet(h);
                SetProcessWorkingSetSize(h, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }

        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0.5f) { path.AddRectangle(rect); return path; }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Bitmap CaptureScreenRegion(Rectangle srcRect, int dstW, int dstH)
        {
            if (srcRect.Width <= 0 || srcRect.Height <= 0 || dstW <= 0 || dstH <= 0) return null;
            Bitmap bmp = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr dstDc = g.GetHdc();
                    try
                    {
                        SetStretchBltMode(dstDc, 4); // HALFTONE
                        StretchBlt(dstDc, 0, 0, dstW, dstH, screenDc, srcRect.Left, srcRect.Top, srcRect.Width, srcRect.Height, 0x00CC0020);
                    }
                    finally { g.ReleaseHdc(dstDc); }
                }
            }
            catch { bmp.Dispose(); return null; }
            finally { ReleaseDC(IntPtr.Zero, screenDc); }
            return bmp;
        }

        public static void CloseWindowGraceful(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero && IsWindow(hwnd))
                PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
        }

        // Reads Windows 11 Virtual Desktop index (1-based) and total count directly from Explorer's official registry state.
        public static bool GetVirtualDesktopInfo(out int currentIndex, out int totalCount)
        {
            currentIndex = 1; totalCount = 1;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops", false))
                {
                    if (k == null) return false;
                    byte[] ids = k.GetValue("VirtualDesktopIDs") as byte[];
                    byte[] cur = k.GetValue("CurrentVirtualDesktop") as byte[];
                    if (ids == null || ids.Length < 16) return false;
                    totalCount = ids.Length / 16;
                    if (cur != null && cur.Length == 16)
                    {
                        for (int i = 0; i < totalCount; i++)
                        {
                            bool match = true;
                            int off = i * 16;
                            for (int j = 0; j < 16; j++)
                                if (ids[off + j] != cur[j]) { match = false; break; }
                            if (match) { currentIndex = i + 1; break; }
                        }
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        public static void BlitLayeredBitmap(IntPtr hwnd, Bitmap bmp, int x, int y)
        {
            BlitLayeredBitmapAlpha(hwnd, bmp, x, y, 255);
        }

        public static void BlitLayeredBitmapAlpha(IntPtr hwnd, Bitmap bmp, int x, int y, byte alpha)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                SIZE size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                POINT src = new POINT { X = 0, Y = 0 };
                POINT dst = new POINT { X = x, Y = y };
                BLENDFUNCTION blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = AC_SRC_ALPHA };
                UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero) { SelectObject(memDc, oldBitmap); DeleteObject(hBitmap); }
                DeleteDC(memDc);
            }
        }
    }

    // Zero-copy persistent 32-bit premultiplied DIB section for layered windows (eliminates per-frame GetHbitmap() churn).
    internal sealed class LayeredSurface : IDisposable
    {
        private IntPtr _memDc;
        private IntPtr _hBmp;
        private IntPtr _oldBmp;
        private IntPtr _bits;
        private Bitmap _bitmap;
        private int _w, _h;

        public int Width { get { return _w; } }
        public int Height { get { return _h; } }
        public Bitmap Bitmap { get { return _bitmap; } }

        public bool EnsureSize(int w, int h)
        {
            if (w <= 0 || h <= 0) return false;
            if (_bitmap != null && _w == w && _h == h) return true;
            Release();

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                _memDc = Native.CreateCompatibleDC(screenDc);
                Native.BITMAPINFOHEADER bmi = new Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER)),
                    biWidth = w,
                    biHeight = -h, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                };
                _hBmp = Native.CreateDIBSection(_memDc, ref bmi, 0, out _bits, IntPtr.Zero, 0);
                if (_hBmp == IntPtr.Zero || _bits == IntPtr.Zero)
                {
                    Release();
                    return false;
                }
                _oldBmp = Native.SelectObject(_memDc, _hBmp);
                _bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _bits);
                _w = w; _h = h;
                return true;
            }
            catch
            {
                Release();
                return false;
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screenDc); }
        }

        public void Blit(IntPtr hwnd, int x, int y, byte alpha = 255)
        {
            if (_memDc == IntPtr.Zero || _hBmp == IntPtr.Zero || hwnd == IntPtr.Zero) return;
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                Native.SIZE size = new Native.SIZE { cx = _w, cy = _h };
                Native.POINT src = new Native.POINT { X = 0, Y = 0 };
                Native.POINT dst = new Native.POINT { X = x, Y = y };
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = alpha,
                    AlphaFormat = Native.AC_SRC_ALPHA
                };
                Native.UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screenDc); }
        }

        public void Release()
        {
            if (_bitmap != null) { _bitmap.Dispose(); _bitmap = null; }
            if (_memDc != IntPtr.Zero)
            {
                if (_oldBmp != IntPtr.Zero) { Native.SelectObject(_memDc, _oldBmp); _oldBmp = IntPtr.Zero; }
                if (_hBmp != IntPtr.Zero) { Native.DeleteObject(_hBmp); _hBmp = IntPtr.Zero; }
                Native.DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            else if (_hBmp != IntPtr.Zero)
            {
                Native.DeleteObject(_hBmp);
                _hBmp = IntPtr.Zero;
            }
            _bits = IntPtr.Zero;
            _w = 0; _h = 0;
        }

        public void Dispose() { Release(); }
    }

    // Core Audio master volume + WMI laptop brightness controller (zero external dependencies).
    internal sealed class SystemAudioBrightness : IDisposable
    {
        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        private static readonly Guid IID_IAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private IMMDeviceEnumerator _enumerator;
        private IAudioMeterInformation _masterMeter;

        private IMMDeviceEnumerator GetEnum()
        {
            if (_enumerator != null) return _enumerator;
            try { Type t = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator); if (t != null) _enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(t); }
            catch { }
            return _enumerator;
        }

        public bool GetMasterVolume(out int percent, out bool muted)
        {
            percent = 50; muted = false;
            IMMDeviceEnumerator en = GetEnum();
            if (en == null) return false;
            IMMDevice dev = null; object obj = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return false;
                Guid iid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return false;
                IAudioEndpointVolume vol = obj as IAudioEndpointVolume;
                if (vol == null) return false;
                float s; vol.GetMasterVolumeLevelScalar(out s); vol.GetMute(out muted);
                percent = Math.Max(0, Math.Min(100, (int)Math.Round(s * 100f)));
                return true;
            }
            catch { return false; }
            finally { if (obj != null) Marshal.ReleaseComObject(obj); if (dev != null) Marshal.ReleaseComObject(dev); }
        }

        public bool SetMasterVolume(int percent)
        {
            IMMDeviceEnumerator en = GetEnum();
            if (en == null) return false;
            IMMDevice dev = null; object obj = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return false;
                Guid iid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return false;
                IAudioEndpointVolume vol = obj as IAudioEndpointVolume;
                if (vol == null) return false;
                Guid ctx = Guid.Empty;
                int clamped = Math.Max(0, Math.Min(100, percent));
                vol.SetMute(clamped == 0, ref ctx);
                vol.SetMasterVolumeLevelScalar(clamped / 100f, ref ctx);
                return true;
            }
            catch { return false; }
            finally { if (obj != null) Marshal.ReleaseComObject(obj); if (dev != null) Marshal.ReleaseComObject(dev); }
        }

        public bool ToggleMasterMute(out int percent, out bool muted)
        {
            percent = 50; muted = false;
            IMMDeviceEnumerator en = GetEnum();
            if (en == null) return false;
            IMMDevice dev = null; object obj = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return false;
                Guid iid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return false;
                IAudioEndpointVolume vol = obj as IAudioEndpointVolume;
                if (vol == null) return false;
                bool cur; vol.GetMute(out cur);
                Guid ctx = Guid.Empty;
                vol.SetMute(!cur, ref ctx);
                muted = !cur;
                float s; vol.GetMasterVolumeLevelScalar(out s);
                percent = Math.Max(0, Math.Min(100, (int)Math.Round(s * 100f)));
                return true;
            }
            catch { return false; }
            finally { if (obj != null) Marshal.ReleaseComObject(obj); if (dev != null) Marshal.ReleaseComObject(dev); }
        }

        public static int ReadLaptopBrightness()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                using (ManagementObjectCollection c = s.Get())
                    foreach (ManagementObject o in c) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return -1;
        }

        public static void SetLaptopBrightness(int percent)
        {
            try
            {
                byte val = (byte)Math.Max(0, Math.Min(100, percent));
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (ManagementObjectCollection c = s.Get())
                    foreach (ManagementObject o in c) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, val });
            }
            catch { }
        }

        // Detects real live playing audio (YouTube/Chrome/Edge/Spotify/VLC) using Windows Core Audio Peak Meter so Play/Pause state is 100% accurate!
        public bool TryGetActiveAudioMedia(out string title, out string sourceApp, out IntPtr hwnd)
        {
            title = ""; sourceApp = ""; hwnd = IntPtr.Zero;
            IMMDeviceEnumerator en = GetEnum();
            if (en == null) return false;
            IMMDevice dev = null; object mgrObj = null; IAudioSessionEnumerator sEnum = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return false;
                Guid iid = IID_IAudioSessionManager2;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) return false;
                IAudioSessionManager2 mgr = mgrObj as IAudioSessionManager2;
                if (mgr == null || mgr.GetSessionEnumerator(out sEnum) != 0 || sEnum == null) return false;

                int count;
                if (sEnum.GetCount(out count) != 0 || count <= 0) return false;

                uint bestPid = 0;
                float bestPeak = 0.0012f;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctrl = null;
                    try
                    {
                        if (sEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                        int state;
                        if (ctrl.GetState(out state) != 0 || state != 1) continue; // 1 = AudioSessionStateActive
                        IAudioMeterInformation meter = ctrl as IAudioMeterInformation;
                        float peak = 0f;
                        if (meter != null) meter.GetPeakValue(out peak);
                        if (peak > bestPeak)
                        {
                            IAudioSessionControl2 c2 = ctrl as IAudioSessionControl2;
                            if (c2 != null)
                            {
                                uint pid;
                                if (c2.GetProcessId(out pid) == 0 && pid != 0)
                                {
                                    bestPeak = peak;
                                    bestPid = pid;
                                }
                            }
                        }
                    }
                    catch { }
                    finally { if (ctrl != null) Marshal.ReleaseComObject(ctrl); }
                }

                if (bestPid == 0) return false;

                string procName = "";
                try { using (Process p = Process.GetProcessById((int)bestPid)) procName = p.ProcessName; }
                catch { }
                if (string.IsNullOrEmpty(procName)) return false;

                List<Native.OpenWindowInfo> wins = Native.GetOpenAppWindows();
                Native.OpenWindowInfo bestWin = null;
                foreach (Native.OpenWindowInfo w in wins)
                {
                    if (!string.Equals(w.ProcessName, procName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (bestWin == null) bestWin = w;
                    if (w.Title != null &&
                        (w.Title.IndexOf("YouTube", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         w.Title.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         w.Title.IndexOf("SoundCloud", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         w.Title.IndexOf("Netflix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         w.Title.IndexOf("Twitch", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        bestWin = w;
                        break;
                    }
                }

                string rawTitle = bestWin != null ? (bestWin.Title ?? "") : procName;
                hwnd = bestWin != null ? bestWin.Hwnd : IntPtr.Zero;
                sourceApp = FormatSourceApp(rawTitle, procName);
                title = CleanMediaTitle(rawTitle, procName);
                return !string.IsNullOrEmpty(title);
            }
            catch { return false; }
            finally
            {
                if (sEnum != null) Marshal.ReleaseComObject(sEnum);
                if (mgrObj != null) Marshal.ReleaseComObject(mgrObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }

        private static string FormatSourceApp(string rawTitle, string procName)
        {
            if (rawTitle.IndexOf("YouTube Music", StringComparison.OrdinalIgnoreCase) >= 0) return "YouTube Music";
            if (rawTitle.IndexOf("YouTube", StringComparison.OrdinalIgnoreCase) >= 0) return "YouTube";
            if (rawTitle.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0 || string.Equals(procName, "Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
            if (string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
            if (string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
            return procName.Length > 0 ? char.ToUpper(procName[0]) + procName.Substring(1) : "Media";
        }

        private static string CleanMediaTitle(string raw, string procName)
        {
            string s = (raw ?? "").Trim();
            string[] suffixes =
            {
                " - YouTube - Google Chrome",
                " - YouTube Music - Google Chrome",
                " - YouTube - Microsoft​ Edge",
                " - YouTube - Microsoft Edge",
                " - YouTube - Personal - Microsoft​ Edge",
                " - YouTube - Personal - Microsoft Edge",
                " - Google Chrome",
                " - Personal - Microsoft​ Edge",
                " - Personal - Microsoft Edge",
                " - Microsoft​ Edge",
                " - Microsoft Edge",
                " - YouTube"
            };
            foreach (string suf in suffixes)
            {
                if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suf.Length).Trim();
                    break;
                }
            }
            // Strip notification counter prefix like "(2) Song Title"
            if (s.StartsWith("("))
            {
                int close = s.IndexOf(')');
                if (close > 1 && close <= 5)
                {
                    int num;
                    if (int.TryParse(s.Substring(1, close - 1), out num))
                        s = s.Substring(close + 1).Trim();
                }
            }
            return string.IsNullOrEmpty(s) ? procName : s;
        }

        // Ultra-fast master output audio peak level (0.0 .. 1.0) for Audio-Reactive Glass Aura (<0.02ms, cached COM meter).
        public float GetMasterPeakLevel()
        {
            try
            {
                if (_masterMeter == null)
                {
                    IMMDeviceEnumerator en = GetEnum();
                    if (en == null) return 0f;
                    IMMDevice dev = null; object obj = null;
                    try
                    {
                        if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return 0f;
                        Guid iid = IID_IAudioMeterInformation;
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return 0f;
                        _masterMeter = obj as IAudioMeterInformation;
                    }
                    finally { if (dev != null) Marshal.ReleaseComObject(dev); }
                }
                if (_masterMeter == null) return 0f;
                float peak;
                if (_masterMeter.GetPeakValue(out peak) == 0)
                    return peak < 0f ? 0f : (peak > 1f ? 1f : peak);
                Marshal.ReleaseComObject(_masterMeter);
                _masterMeter = null;
            }
            catch
            {
                if (_masterMeter != null) { try { Marshal.ReleaseComObject(_masterMeter); } catch { } _masterMeter = null; }
            }
            return 0f;
        }

        public void Dispose()
        {
            if (_masterMeter != null) { try { Marshal.ReleaseComObject(_masterMeter); } catch { } _masterMeter = null; }
            if (_enumerator != null) { try { Marshal.ReleaseComObject(_enumerator); } catch { } _enumerator = null; }
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int NotImpl1(); int NotImpl2();
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int pRetVal);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5();
            int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9(); int NotImpl10();
            int NotImpl11();
            [PreserveSig] int GetProcessId(out uint pRetVal);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
        }
    }

    // Dedicated-thread WH_KEYBOARD_LL interceptor so UI work never triggers Windows 300ms hook timeout.
    internal sealed class WinKeyInterceptor : IDisposable
    {
        private readonly Action _onLoneWin;
        private readonly Action _onWinP;
        private readonly Action _onWinS;
        private readonly Action _onSpaceKey;
        private readonly Native.LowLevelKeyboardProc _proc;
        private IntPtr _hook = IntPtr.Zero;
        private Thread _thread;
        private uint _threadId;
        private volatile bool _enabled = true;
        private bool _winDown;
        private bool _otherPressed;
        private bool _swallowed;

        public WinKeyInterceptor(Action onLoneWin, Action onWinP, Action onWinS, Action onSpaceKey = null)
        {
            _onLoneWin = onLoneWin;
            _onWinP = onWinP;
            _onWinS = onWinS;
            _onSpaceKey = onSpaceKey;
            _proc = HookCallback;
            _thread = new Thread(RunLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "MacShell_KeyHook" };
            _thread.Start();
        }

        public void SetEnabled(bool enabled) { _enabled = enabled; }

        public static bool IsPlainWinCombo(bool winDown, uint vk, uint targetVk, bool shiftDown, bool ctrlDown, bool altDown)
        {
            return winDown && vk == targetVk && !shiftDown && !ctrlDown && !altDown;
        }

        private void RunLoop()
        {
            _threadId = Native.GetCurrentThreadId();
            _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
            if (_hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _enabled)
            {
                int msg = wParam.ToInt32();
                Native.KBDLLHOOKSTRUCT info = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                if ((info.flags & 0x10) == 0) // ignore injected keys
                {
                    bool isWin = info.vkCode == Native.VK_LWIN || info.vkCode == Native.VK_RWIN;
                    bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                    bool isUp = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;

                    if (isWin && isDown)
                    {
                        if (!_winDown) { _winDown = true; _otherPressed = false; _swallowed = false; }
                    }
                    else if (isWin && isUp)
                    {
                        bool fireLone = _winDown && !_otherPressed && !_swallowed;
                        bool suppressWin = fireLone || _swallowed;
                        _winDown = false; _otherPressed = false; _swallowed = false;
                        if (suppressWin)
                        {
                            Native.keybd_event(0xFF, 0, 0, UIntPtr.Zero);
                            Native.keybd_event(0xFF, 0, 2, UIntPtr.Zero);
                            if (fireLone && _onLoneWin != null) _onLoneWin();
                        }
                    }
                    else if (_winDown && isDown)
                    {
                        bool shift = (Native.GetAsyncKeyState(Native.VK_LSHIFT) & 0x8000) != 0 || (Native.GetAsyncKeyState(Native.VK_RSHIFT) & 0x8000) != 0;
                        bool ctrl = (Native.GetAsyncKeyState(0xA2) & 0x8000) != 0 || (Native.GetAsyncKeyState(0xA3) & 0x8000) != 0;
                        bool alt = (Native.GetAsyncKeyState(0xA4) & 0x8000) != 0 || (Native.GetAsyncKeyState(0xA5) & 0x8000) != 0;

                        if (IsPlainWinCombo(true, info.vkCode, 0x50, shift, ctrl, alt)) // Win+P
                        {
                            _swallowed = true; _otherPressed = true;
                            if (_onWinP != null) ThreadPool.QueueUserWorkItem(delegate { _onWinP(); });
                            return (IntPtr)1;
                        }
                        if (IsPlainWinCombo(true, info.vkCode, 0x53, shift, ctrl, alt)) // Win+S (preserves Win+Shift+S!)
                        {
                            _swallowed = true; _otherPressed = true;
                            if (_onWinS != null) ThreadPool.QueueUserWorkItem(delegate { _onWinS(); });
                            return (IntPtr)1;
                        }
                        if (ctrl && !alt && !shift && (info.vkCode == 0x25 || info.vkCode == 0x27 || info.vkCode == 0x44 || info.vkCode == 0x73)) // Win+Ctrl+Left/Right/D/F4 (Virtual Desktops)
                        {
                            if (_onSpaceKey != null) ThreadPool.QueueUserWorkItem(delegate { _onSpaceKey(); });
                        }
                        _otherPressed = true;
                    }
                }
            }
            return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            _enabled = false;
            if (_threadId != 0) Native.PostThreadMessage(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        }
    }
}
