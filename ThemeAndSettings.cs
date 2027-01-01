using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MacShell
{
    internal sealed class ShellSettings
    {
        public string Theme = "Liquid Glass"; // Liquid Glass, Dark, Light, Midnight
        public string FontFamily = "Segoe UI Variable"; // Segoe UI Variable, Yu Gothic UI, Bahnschrift, Segoe UI
        public bool EnableSpotlight = true;
        public bool HideWindowsTaskbar = true;
        public bool StartWithWindows = false;

        // Menu Bar
        public bool EnableMenuBar = true;
        public string MenuBarStyle = "Classic"; // Classic (authentic macOS full bar), Floating (3 glass pills)
        public string MenuBarHideMode = "Stay"; // Stay, Auto-hide, Intelligent
        public bool ReserveMenuBarSpace = true;
        public bool HideOnFullscreen = true;
        public int MenuBarOpacity = 74;
        public bool ShowSystemStats = false;
        public bool ShowClockSeconds = false;

        // Dock
        public bool EnableDock = true;
        public string DockPosition = "Bottom"; // Bottom, Left, Right
        public string DockHideMode = "Stay";   // Stay, Auto-hide, Intelligent
        public bool DockFullWidth = false;
        public int DockOpacity = 72;
        public int DockIconSize = 48;
        public float DockZoomScale = 1.48f;
        public int DockIconGap = 8;
        public int DockCornerRadius = 20;
        public int DockMargin = 8;
        public bool ShowDockTooltips = true;
        public bool ShowRunningDots = true;

        // Desktop Widgets (macOS Sonoma/Tahoe style: Clock, System Rings, Photo Frame, Quick Notes)
        public bool ShowDesktopWidgets = true;
        public bool LockWidgetPosition = false;
        public int WidgetScale = 100; // 70..135 (%)
        public bool EnableGlassHud = true;
        public bool EnableSmartNotch = true;
        public bool EnableAudioAura = true;
        public string WidgetPhotoFolder = "";
        public int WidgetX = -1;
        public int WidgetY = -1;

        // Hot Corners (opt-in like real macOS; never triggers while dragging mouse or screenshotting)
        public bool EnableHotCorners = false;
        public string HotCornerTL = "Mati";
        public string HotCornerTR = "Mati";
        public string HotCornerBL = "Task View";
        public string HotCornerBR = "Tampilkan Desktop";

        public static readonly string[] Themes = { "Liquid Glass", "Dark", "Light", "Midnight" };
        public static readonly string[] FontFamilies = { "Segoe UI Variable", "Yu Gothic UI", "Bahnschrift", "Segoe UI" };
        public static readonly string[] BarStyles = { "Classic", "Floating" };
        public static readonly string[] HideModes = { "Stay", "Auto-hide", "Intelligent" };
        public static readonly string[] DockPositions = { "Bottom", "Left", "Right" };
        public static readonly string[] HotCornerActions = { "Mati", "Task View", "Tampilkan Desktop", "Spotlight", "Launchpad", "Kunci Layar" };

        public static string DefaultPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini"); }
        }

        public static string NormalizeTheme(string v)
        {
            if (v == "Light" || v == "White") return "Light";
            if (v == "Dark" || v == "Black") return "Dark";
            if (v == "Midnight") return "Midnight";
            return "Liquid Glass";
        }

        public static ShellSettings Load(string path)
        {
            ShellSettings s = new ShellSettings();
            if (!File.Exists(path)) return s;
            try
            {
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    bool b; int i; float f;
                    if (k == "Theme") s.Theme = NormalizeTheme(v);
                    else if (k == "FontFamily") s.FontFamily = ShellFonts.Normalize(v);
                    else if (k == "EnableSpotlight" && bool.TryParse(v, out b)) s.EnableSpotlight = b;
                    else if (k == "HideWindowsTaskbar" && bool.TryParse(v, out b)) s.HideWindowsTaskbar = b;
                    else if (k == "StartWithWindows" && bool.TryParse(v, out b)) s.StartWithWindows = b;
                    else if (k == "EnableMenuBar" && bool.TryParse(v, out b)) s.EnableMenuBar = b;
                    else if (k == "MenuBarStyle") s.MenuBarStyle = (v == "Floating" ? "Floating" : "Classic");
                    else if (k == "MenuBarHideMode") s.MenuBarHideMode = (v == "Auto-hide" || v == "Intelligent") ? v : "Stay";
                    else if (k == "ReserveMenuBarSpace" && bool.TryParse(v, out b)) s.ReserveMenuBarSpace = b;
                    else if (k == "HideOnFullscreen" && bool.TryParse(v, out b)) s.HideOnFullscreen = b;
                    else if (k == "MenuBarOpacity" && int.TryParse(v, out i)) s.MenuBarOpacity = Clamp(i, 40, 96);
                    else if (k == "ShowSystemStats" && bool.TryParse(v, out b)) s.ShowSystemStats = b;
                    else if (k == "ShowClockSeconds" && bool.TryParse(v, out b)) s.ShowClockSeconds = b;
                    else if (k == "EnableDock" && bool.TryParse(v, out b)) s.EnableDock = b;
                    else if (k == "DockPosition") s.DockPosition = (v == "Left" || v == "Right") ? v : "Bottom";
                    else if (k == "DockHideMode") s.DockHideMode = (v == "Auto-hide" || v == "Intelligent") ? v : "Stay";
                    else if (k == "DockFullWidth" && bool.TryParse(v, out b)) s.DockFullWidth = b;
                    else if (k == "DockOpacity" && int.TryParse(v, out i)) s.DockOpacity = Clamp(i, 40, 96);
                    else if (k == "DockIconSize" && int.TryParse(v, out i)) s.DockIconSize = Clamp(i, 32, 76);
                    else if (k == "DockZoomScale" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) s.DockZoomScale = Math.Max(1.0f, Math.Min(1.75f, f));
                    else if (k == "DockIconGap" && int.TryParse(v, out i)) s.DockIconGap = Clamp(i, 4, 16);
                    else if (k == "DockCornerRadius" && int.TryParse(v, out i)) s.DockCornerRadius = Clamp(i, 8, 28);
                    else if (k == "DockMargin" && int.TryParse(v, out i)) s.DockMargin = Clamp(i, 2, 20);
                    else if (k == "ShowDockTooltips" && bool.TryParse(v, out b)) s.ShowDockTooltips = b;
                    else if (k == "ShowRunningDots" && bool.TryParse(v, out b)) s.ShowRunningDots = b;
                    else if (k == "ShowDesktopWidgets" && bool.TryParse(v, out b)) s.ShowDesktopWidgets = b;
                    else if (k == "LockWidgetPosition" && bool.TryParse(v, out b)) s.LockWidgetPosition = b;
                    else if (k == "WidgetScale" && int.TryParse(v, out i)) s.WidgetScale = Clamp(i, 70, 135);
                    else if (k == "EnableGlassHud" && bool.TryParse(v, out b)) s.EnableGlassHud = b;
                    else if (k == "EnableSmartNotch" && bool.TryParse(v, out b)) s.EnableSmartNotch = b;
                    else if (k == "EnableAudioAura" && bool.TryParse(v, out b)) s.EnableAudioAura = b;
                    else if (k == "WidgetPhotoFolder") s.WidgetPhotoFolder = v;
                    else if (k == "WidgetX" && int.TryParse(v, out i)) s.WidgetX = i;
                    else if (k == "WidgetY" && int.TryParse(v, out i)) s.WidgetY = i;
                    else if (k == "EnableHotCorners" && bool.TryParse(v, out b)) s.EnableHotCorners = b;
                    else if (k == "HotCornerTL") s.HotCornerTL = v;
                    else if (k == "HotCornerTR") s.HotCornerTR = v;
                    else if (k == "HotCornerBL") s.HotCornerBL = v;
                    else if (k == "HotCornerBR") s.HotCornerBR = v;
                }
            }
            catch { }
            return s;
        }

        public void Save(string path)
        {
            try
            {
                File.WriteAllLines(path, new[]
                {
                    "# UnoVoid Settings",
                    "Theme=" + Theme,
                    "FontFamily=" + FontFamily,
                    "EnableSpotlight=" + EnableSpotlight,
                    "HideWindowsTaskbar=" + HideWindowsTaskbar,
                    "StartWithWindows=" + StartWithWindows,
                    "EnableMenuBar=" + EnableMenuBar,
                    "MenuBarStyle=" + MenuBarStyle,
                    "MenuBarHideMode=" + MenuBarHideMode,
                    "ReserveMenuBarSpace=" + ReserveMenuBarSpace,
                    "HideOnFullscreen=" + HideOnFullscreen,
                    "MenuBarOpacity=" + MenuBarOpacity,
                    "ShowSystemStats=" + ShowSystemStats,
                    "ShowClockSeconds=" + ShowClockSeconds,
                    "EnableDock=" + EnableDock,
                    "DockPosition=" + DockPosition,
                    "DockHideMode=" + DockHideMode,
                    "DockFullWidth=" + DockFullWidth,
                    "DockOpacity=" + DockOpacity,
                    "DockIconSize=" + DockIconSize,
                    "DockZoomScale=" + DockZoomScale.ToString("0.00", CultureInfo.InvariantCulture),
                    "DockIconGap=" + DockIconGap,
                    "DockCornerRadius=" + DockCornerRadius,
                    "DockMargin=" + DockMargin,
                    "ShowDockTooltips=" + ShowDockTooltips,
                    "ShowRunningDots=" + ShowRunningDots,
                    "ShowDesktopWidgets=" + ShowDesktopWidgets,
                    "LockWidgetPosition=" + LockWidgetPosition,
                    "WidgetScale=" + WidgetScale,
                    "EnableGlassHud=" + EnableGlassHud,
                    "EnableSmartNotch=" + EnableSmartNotch,
                    "EnableAudioAura=" + EnableAudioAura,
                    "WidgetPhotoFolder=" + (WidgetPhotoFolder ?? ""),
                    "WidgetX=" + WidgetX,
                    "WidgetY=" + WidgetY,
                    "EnableHotCorners=" + EnableHotCorners,
                    "HotCornerTL=" + HotCornerTL,
                    "HotCornerTR=" + HotCornerTR,
                    "HotCornerBL=" + HotCornerBL,
                    "HotCornerBR=" + HotCornerBR
                });
            }
            catch { }
        }

        public void ResetDefaults()
        {
            ShellSettings d = new ShellSettings();
            Theme = d.Theme; FontFamily = d.FontFamily; EnableSpotlight = d.EnableSpotlight; HideWindowsTaskbar = d.HideWindowsTaskbar;
            EnableMenuBar = d.EnableMenuBar; MenuBarStyle = d.MenuBarStyle; MenuBarHideMode = d.MenuBarHideMode;
            ReserveMenuBarSpace = d.ReserveMenuBarSpace; HideOnFullscreen = d.HideOnFullscreen;
            MenuBarOpacity = d.MenuBarOpacity; ShowSystemStats = d.ShowSystemStats; ShowClockSeconds = d.ShowClockSeconds;
            EnableDock = d.EnableDock; DockPosition = d.DockPosition; DockHideMode = d.DockHideMode; DockFullWidth = d.DockFullWidth;
            DockOpacity = d.DockOpacity; DockIconSize = d.DockIconSize; DockZoomScale = d.DockZoomScale;
            DockIconGap = d.DockIconGap; DockCornerRadius = d.DockCornerRadius; DockMargin = d.DockMargin;
            ShowDockTooltips = d.ShowDockTooltips; ShowRunningDots = d.ShowRunningDots;
            ShowDesktopWidgets = d.ShowDesktopWidgets; LockWidgetPosition = d.LockWidgetPosition; WidgetScale = d.WidgetScale; EnableGlassHud = d.EnableGlassHud;
            EnableSmartNotch = d.EnableSmartNotch; EnableAudioAura = d.EnableAudioAura;
            WidgetPhotoFolder = d.WidgetPhotoFolder; WidgetX = d.WidgetX; WidgetY = d.WidgetY;
            EnableHotCorners = d.EnableHotCorners; HotCornerTL = d.HotCornerTL; HotCornerTR = d.HotCornerTR;
            HotCornerBL = d.HotCornerBL; HotCornerBR = d.HotCornerBR;
        }

        private static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }
    }

    // Centralized smooth font factory (uses Windows 11 Segoe UI Variable optical Display/Text by default for a silky macOS SF Pro feel).
    internal static class ShellFonts
    {
        public static string Current = "Segoe UI Variable";

        public static string Normalize(string v)
        {
            if (v == "Yu Gothic UI" || v == "Bahnschrift" || v == "Segoe UI") return v;
            return "Segoe UI Variable";
        }

        public static Font Create(float px, bool semiBold = false, bool bold = false, FontStyle extraStyle = FontStyle.Regular)
        {
            string fam = Current;
            FontStyle st = extraStyle;
            if (fam == "Segoe UI Variable")
            {
                bool disp = px >= 18f;
                string name = disp
                    ? ((semiBold || bold) ? "Segoe UI Variable Display Semib" : "Segoe UI Variable Display")
                    : ((semiBold || bold) ? "Segoe UI Variable Text Semibold" : "Segoe UI Variable Text");
                if (bold && !disp) st |= FontStyle.Bold;
                return SafeCreate(name, px, st);
            }
            if (fam == "Yu Gothic UI")
            {
                string name = (semiBold || bold) ? "Yu Gothic UI Semibold" : "Yu Gothic UI";
                if (bold) st |= FontStyle.Bold;
                return SafeCreate(name, px, st);
            }
            if (fam == "Bahnschrift")
            {
                string name = (semiBold || bold) ? "Bahnschrift SemiBold" : "Bahnschrift";
                if (bold) st |= FontStyle.Bold;
                return SafeCreate(name, px, st);
            }
            string defName = (semiBold || bold) ? "Segoe UI Semibold" : "Segoe UI";
            if (bold) st |= FontStyle.Bold;
            return SafeCreate(defName, px, st);
        }

        private static Font SafeCreate(string name, float px, FontStyle st)
        {
            try { return new Font(name, px, st, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI", px, st, GraphicsUnit.Pixel); }
        }
    }

    // Unified clean macOS palette for all popups (polos, crisp, zero wallpaper bleed inside popups).
    internal static class ShellThemePalette
    {
        public static string Current = "Liquid Glass";
        public static bool IsLight { get { return Current == "Light"; } }
        public static bool IsLiquid { get { return Current == "Liquid Glass"; } }
        public static bool IsMidnight { get { return Current == "Midnight"; } }

        public static Color TextMain { get { return IsLight ? Color.FromArgb(24, 26, 34) : Color.White; } }
        public static Color TextMuted { get { return IsLight ? Color.FromArgb(96, 106, 124) : Color.FromArgb(156, 168, 192); } }
        public static Color Accent { get { return Color.FromArgb(0, 122, 255); } }
        public static Color Divider { get { return IsLight ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255); } }
        public static Color HoverOverlay { get { return IsLight ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(38, 255, 255, 255); } }
        public static Color SubtlePillBg { get { return IsLight ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255); } }

        public static Color BgTop
        {
            get
            {
                if (IsLight) return Color.FromArgb(247, 249, 253);
                if (IsMidnight) return Color.FromArgb(20, 30, 56);
                if (IsLiquid) return Color.FromArgb(26, 32, 46);
                return Color.FromArgb(22, 23, 29);
            }
        }
        public static Color BgBottom
        {
            get
            {
                if (IsLight) return Color.FromArgb(236, 240, 248);
                if (IsMidnight) return Color.FromArgb(11, 17, 36);
                if (IsLiquid) return Color.FromArgb(16, 20, 32);
                return Color.FromArgb(14, 15, 20);
            }
        }
        public static Color CardBg
        {
            get
            {
                if (IsLight) return Color.FromArgb(230, 255, 255, 255);
                if (IsMidnight) return Color.FromArgb(185, 30, 44, 76);
                if (IsLiquid) return Color.FromArgb(52, 255, 255, 255);
                return Color.FromArgb(215, 32, 34, 42);
            }
        }
        public static Color CardHoverBg
        {
            get
            {
                if (IsLight) return Color.FromArgb(255, 238, 244, 255);
                if (IsMidnight) return Color.FromArgb(215, 42, 60, 102);
                if (IsLiquid) return Color.FromArgb(88, 255, 255, 255);
                return Color.FromArgb(235, 44, 47, 58);
            }
        }
        public static Color CardBorder
        {
            get
            {
                if (IsLight) return Color.FromArgb(24, 0, 0, 0);
                if (IsMidnight) return Color.FromArgb(58, 130, 185, 255);
                if (IsLiquid) return Color.FromArgb(95, 255, 255, 255);
                return Color.FromArgb(32, 255, 255, 255);
            }
        }
        public static Color PopupBorder
        {
            get
            {
                if (IsLight) return Color.FromArgb(38, 0, 0, 0);
                if (IsMidnight) return Color.FromArgb(74, 128, 180, 255);
                if (IsLiquid) return Color.FromArgb(155, 255, 255, 255);
                return Color.FromArgb(46, 255, 255, 255);
            }
        }

        public static void PaintPopupBackground(Graphics g, int w, int h, Bitmap liveGlass = null)
        {
            if (IsLiquid && liveGlass != null)
            {
                g.DrawImageUnscaled(liveGlass, 0, 0);
                return;
            }
            using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, Math.Max(1, h)), BgTop, BgBottom, LinearGradientMode.Vertical))
                g.FillRectangle(bg, 0, 0, w, h);
            using (Pen b = new Pen(PopupBorder, 1f))
                g.DrawRectangle(b, 0, 0, w - 1, h - 1);
        }
    }

    // True optical Liquid Glass lens renderer for Dock & Menu Bar pills (0.5x wallpaper buffer ~2MB RAM, cached = 0% idle CPU).
    internal static class LiquidGlassEngine
    {
        private static byte[] _wpBgra;
        private static int _wpW, _wpH, _wpVersion;
        private static Rectangle _wpScr;
        private static string _wpPath = "";
        private static long _wpWriteTicks;
        private static DateTime _lastCheckUtc = DateTime.MinValue;
        private static DateTime _lastUseUtc = DateTime.MinValue;
        private static readonly Dictionary<Rectangle, float> _lumCache = new Dictionary<Rectangle, float>();
        private static readonly object _lock = new object();

        public static int WallpaperVersion { get { CheckWallpaperChanged(); return _wpVersion; } }

        // Releases the raw wallpaper pixel buffer when idle >3s (all pills/widgets keep their tiny rendered caches!).
        public static void ReleaseWallpaperBufferIfIdle()
        {
            lock (_lock)
            {
                if (_wpBgra != null && (DateTime.UtcNow - _lastUseUtc).TotalSeconds > 3.0)
                {
                    _wpBgra = null;
                    _wpW = 0; _wpH = 0;
                }
            }
        }

        private static void CheckWallpaperChanged()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastCheckUtc).TotalSeconds < 1.2) return;
            lock (_lock)
            {
                if ((now - _lastCheckUtc).TotalSeconds < 1.2) return;
                _lastCheckUtc = now;
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                string path = ReadWallpaperPath();
                long ticks = 0;
                if (!string.IsNullOrEmpty(path)) { try { ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch { } }
                if (path == _wpPath && ticks == _wpWriteTicks && scr == _wpScr && _wpVersion > 0) return;
                _wpPath = path; _wpWriteTicks = ticks; _wpScr = scr; _wpVersion++;
                _wpBgra = null; _wpW = 0; _wpH = 0;
                _lumCache.Clear();
            }
        }

        public static void InvalidateWallpaper()
        {
            lock (_lock)
            {
                _lastCheckUtc = DateTime.MinValue;
                _wpPath = "";
                _wpWriteTicks = 0;
            }
            EnsureWallpaper();
        }

        private static string ReadWallpaperPath()
        {
            string regPath = "";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", false))
                {
                    string p = k != null ? (k.GetValue("WallPaper") as string) : null;
                    if (!string.IsNullOrEmpty(p) && File.Exists(p)) regPath = p;
                }
            }
            catch { }

            string trans = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            bool hasTrans = false;
            try { hasTrans = File.Exists(trans); } catch { }
            if (hasTrans && !string.IsNullOrEmpty(regPath))
            {
                try { return File.GetLastWriteTimeUtc(trans) >= File.GetLastWriteTimeUtc(regPath) ? trans : regPath; }
                catch { return regPath; }
            }
            return !string.IsNullOrEmpty(regPath) ? regPath : (hasTrans ? trans : "");
        }

        // Windows Photos & Desktop honor EXIF Orientation (tag 0x0112), whereas GDI+ Image.FromStream ignores it!
        internal static void ApplyExifOrientation(Image img)
        {
            if (img == null) return;
            try
            {
                int[] ids = img.PropertyIdList;
                if (ids == null || Array.IndexOf(ids, 0x0112) < 0) return;
                PropertyItem prop = img.GetPropertyItem(0x0112);
                if (prop == null || prop.Value == null || prop.Value.Length < 2) return;
                int ori = BitConverter.ToUInt16(prop.Value, 0);
                RotateFlipType rf = RotateFlipType.RotateNoneFlipNone;
                if (ori == 2) rf = RotateFlipType.RotateNoneFlipX;
                else if (ori == 3) rf = RotateFlipType.Rotate180FlipNone;
                else if (ori == 4) rf = RotateFlipType.Rotate180FlipX;
                else if (ori == 5) rf = RotateFlipType.Rotate90FlipX;
                else if (ori == 6) rf = RotateFlipType.Rotate90FlipNone;
                else if (ori == 7) rf = RotateFlipType.Rotate270FlipX;
                else if (ori == 8) rf = RotateFlipType.Rotate270FlipNone;
                if (rf != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(rf);
            }
            catch { }
        }

        private static void EnsureWallpaper()
        {
            CheckWallpaperChanged();
            lock (_lock)
            {
                _lastUseUtc = DateTime.UtcNow;
                if (_wpBgra != null && _wpW > 0 && _wpH > 0) return;
                Rectangle scr = _wpScr.IsEmpty ? Screen.PrimaryScreen.Bounds : _wpScr;
                string path = string.IsNullOrEmpty(_wpPath) ? ReadWallpaperPath() : _wpPath;

                int tw = Math.Max(480, Math.Min(800, scr.Width / 2)), th = Math.Max(270, Math.Min(450, scr.Height / 2));
                if (!string.IsNullOrEmpty(path))
                {
                    try
                    {
                        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (Image src = Image.FromStream(fs, false, false))
                        {
                            ApplyExifOrientation(src);
                            using (Bitmap scaled = new Bitmap(tw, th, PixelFormat.Format32bppArgb))
                            {
                                using (Graphics g = Graphics.FromImage(scaled))
                                {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.PixelOffsetMode = PixelOffsetMode.Half;
                                    double sc = Math.Max((double)tw / src.Width, (double)th / src.Height);
                                    float dw = (float)(src.Width * sc), dh = (float)(src.Height * sc);
                                    g.DrawImage(src, (tw - dw) * 0.5f, (th - dh) * 0.5f, dw, dh);
                                }
                                byte[] buf = new byte[tw * th * 4];
                                BitmapData bd = scaled.LockBits(new Rectangle(0, 0, tw, th), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                                try { Marshal.Copy(bd.Scan0, buf, 0, buf.Length); }
                                finally { scaled.UnlockBits(bd); }
                                // Ultra-subtle 1px micro-smoothing keeps true crystal-clear Liquid Glass refraction instead of foggy frosted blur
                                BoxBlurBgra(buf, tw, th, 1);
                                _wpBgra = buf; _wpW = tw; _wpH = th;
                                return;
                            }
                        }
                    }
                    catch { }
                }
                _wpBgra = null; _wpW = 0; _wpH = 0;
            }
        }

        // Captures the REAL LIVE SCREEN behind a popup (open windows + wallpaper!), applies silky 2-pass optical glassmorphism,
        // adaptive hue-matched dark crystal veil, vibrancy boost, convex Fresnel refraction, and chromatic prism rim.
        public static Bitmap CaptureAndRenderLiveGlass(Rectangle screenRect, float cornerRadius)
        {
            if (screenRect.Width <= 4 || screenRect.Height <= 4) return null;
            int pad = 20;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Rectangle capRect = Rectangle.Intersect(scr, Rectangle.Inflate(screenRect, pad, pad));
            if (capRect.Width <= 4 || capRect.Height <= 4) return null;

            // 0.55x capture + 2-pass box blur = smoother Gaussian-like optical glass AND ~45% faster than 0.75x single-pass!
            int bw = Math.Max(32, capRect.Width * 11 / 20);
            int bh = Math.Max(32, capRect.Height * 11 / 20);
            byte[] buf = new byte[bw * bh * 4];
            using (Bitmap raw = Native.CaptureScreenRegion(capRect, bw, bh))
            {
                if (raw == null) return null;
                BitmapData bd = raw.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(bd.Scan0, buf, 0, buf.Length); }
                finally { raw.UnlockBits(bd); }
            }

            // 2-pass optical diffusion yields silky frosted liquid glass with zero blocky artifacts
            BoxBlurBgra(buf, bw, bh, 3);
            BoxBlurBgra(buf, bw, bh, 2);

            float avgR, avgG, avgB, avgLum;
            SampleBufferColorAndLum(buf, bw, bh, capRect, screenRect, out avgR, out avgG, out avgB, out avgLum);

            // Adaptive hue-infused dark crystal glass: adapts tint & opacity to bright vs dark windows behind popup
            float tintMix = 0.24f + Math.Max(0f, avgLum - 0.20f) * 0.42f;
            if (tintMix > 0.54f) tintMix = 0.54f;
            int tr = (int)Math.Min(42, 10 + avgR * 0.10f);
            int tg = (int)Math.Min(48, 14 + avgG * 0.11f);
            int tb = (int)Math.Min(64, 24 + avgB * 0.14f);
            Color tintCol = Color.FromArgb(tr, tg, tb);

            return RenderFromBuffer(buf, bw, bh, capRect, screenRect, cornerRadius, 22f, 26f, 3.8f, tintCol, tintMix, true, avgLum, avgR, avgG, avgB);
        }

        // Returns average luminance (0.0 = pitch black, 1.0 = pure white) of the wallpaper behind a screen region
        // so clear Liquid Glass cards & Menu Bar pills automatically switch ink between crisp white and crisp dark!
        public static float GetRegionLuminance(Rectangle screenRect)
        {
            CheckWallpaperChanged();
            lock (_lock)
            {
                float cached;
                if (_lumCache.TryGetValue(screenRect, out cached)) return cached;
            }
            EnsureWallpaper();
            byte[] wp; int wpW, wpH; Rectangle scr;
            lock (_lock) { wp = _wpBgra; wpW = _wpW; wpH = _wpH; scr = _wpScr; }
            if (wp == null || wpW <= 0 || wpH <= 0) return 0.25f;
            float lum = SampleRegionLuminance(wp, wpW, wpH, scr, screenRect);
            lock (_lock)
            {
                if (_lumCache.Count > 64) _lumCache.Clear();
                _lumCache[screenRect] = lum;
            }
            return lum;
        }

        public static Bitmap RenderRefractedPill(Rectangle screenRect, float cornerRadius, float bevelPx, float lensStrength, float dispersionPx, Color tintColor, float tintMix)
        {
            EnsureWallpaper();
            byte[] wp; int wpW, wpH; Rectangle scr;
            lock (_lock) { wp = _wpBgra; wpW = _wpW; wpH = _wpH; scr = _wpScr; }
            if (wp == null || wpW <= 0 || wpH <= 0 || screenRect.Width <= 2 || screenRect.Height <= 2) return null;

            // Sample exact local color & brightness behind this glass pill so tint, vibrancy, and 3D Fresnel rim adapt naturally!
            float avgR, avgG, avgB, avgLum;
            SampleBufferColorAndLum(wp, wpW, wpH, scr, screenRect, out avgR, out avgG, out avgB, out avgLum);
            Color adaptiveTint = avgLum >= 0.56f
                ? Color.FromArgb((int)(228 + avgR * 0.10f), (int)(232 + avgG * 0.08f), (int)(242 + avgB * 0.05f))
                : Color.FromArgb(
                    Math.Min(56, (int)(tintColor.R + avgR * 0.14f)),
                    Math.Min(64, (int)(tintColor.G + avgG * 0.14f)),
                    Math.Min(82, (int)(tintColor.B + avgB * 0.16f)));
            float adaptiveMix = avgLum >= 0.56f ? Math.Max(tintMix, 0.12f) : Math.Max(tintMix, 0.08f + (0.56f - avgLum) * 0.10f);
            return RenderFromBuffer(wp, wpW, wpH, scr, screenRect, cornerRadius, bevelPx, lensStrength, dispersionPx, adaptiveTint, adaptiveMix, false, avgLum, avgR, avgG, avgB);
        }

        private static void SampleBufferColorAndLum(byte[] wp, int wpW, int wpH, Rectangle scr, Rectangle rect, out float avgR, out float avgG, out float avgB, out float avgLum)
        {
            avgR = 40f; avgG = 52f; avgB = 76f; avgLum = 0.3f;
            if (scr.Width <= 0 || scr.Height <= 0) return;
            float sx = (float)wpW / scr.Width, sy = (float)wpH / scr.Height;
            int x0 = Math.Max(0, Math.Min(wpW - 1, (int)((rect.Left - scr.Left) * sx)));
            int y0 = Math.Max(0, Math.Min(wpH - 1, (int)((rect.Top - scr.Top) * sy)));
            int x1 = Math.Max(x0, Math.Min(wpW - 1, (int)((rect.Right - scr.Left) * sx)));
            int y1 = Math.Max(y0, Math.Min(wpH - 1, (int)((rect.Bottom - scr.Top) * sy)));
            int stepX = Math.Max(1, (x1 - x0) / 12), stepY = Math.Max(1, (y1 - y0) / 5);
            long sR = 0, sG = 0, sB = 0, sL = 0; int cnt = 0;
            for (int y = y0; y <= y1; y += stepY)
            {
                int row = y * wpW * 4;
                for (int x = x0; x <= x1; x += stepX)
                {
                    int i = row + x * 4;
                    int b = wp[i], g = wp[i + 1], r = wp[i + 2];
                    sB += b; sG += g; sR += r;
                    sL += (b * 11 + g * 59 + r * 30) / 100;
                    cnt++;
                }
            }
            if (cnt > 0)
            {
                avgR = sR / (float)cnt; avgG = sG / (float)cnt; avgB = sB / (float)cnt;
                avgLum = (sL / (float)cnt) / 255f;
            }
        }

        private static float SampleRegionLuminance(byte[] wp, int wpW, int wpH, Rectangle scr, Rectangle rect)
        {
            float r, g, b, lum;
            SampleBufferColorAndLum(wp, wpW, wpH, scr, rect, out r, out g, out b, out lum);
            return lum;
        }

        private static Bitmap RenderFromBuffer(byte[] wp, int wpW, int wpH, Rectangle bufScr, Rectangle screenRect, float cornerRadius, float bevelPx, float lensStrength, float dispersionPx, Color tintColor, float tintMix, bool opaqueCorners, float bgLum, float bgR, float bgG, float bgB)
        {
            int w = screenRect.Width, h = screenRect.Height;
            float r = Math.Max(1f, Math.Min(cornerRadius, Math.Min(w, h) * 0.5f));
            float hx = w * 0.5f, hy = h * 0.5f;
            float bx = Math.Max(0f, hx - r), by = Math.Max(0f, hy - r);
            float scaleX = (float)wpW / Math.Max(1, bufScr.Width);
            float scaleY = (float)wpH / Math.Max(1, bufScr.Height);
            float baseSx = screenRect.Left - bufScr.Left, baseSy = screenRect.Top - bufScr.Top;

            byte[] dst = new byte[w * h * 4];
            float invTint = 1f - tintMix;
            float tR = tintColor.R * tintMix, tG = tintColor.G * tintMix, tB = tintColor.B * tintMix;

            // Adaptive specular & rim tuning: bright wallpapers get a subtle dark outer contrast edge + crisp white inner rim;
            // dark wallpapers get luminous colored Fresnel highlights infused with the background's own hue.
            bool brightBg = !opaqueCorners && bgLum >= 0.56f;
            float specScale = brightBg ? 0.62f : (0.86f + (1f - bgLum) * 0.24f);
            float hueR = 0.88f + Math.Min(0.18f, bgR / 1400f);
            float hueG = 0.90f + Math.Min(0.16f, bgG / 1400f);
            float hueB = 0.94f + Math.Min(0.18f, bgB / 1200f);
            float topGlowMax = brightBg ? 14f : 11f;

            for (int y = 0; y < h; y++)
            {
                float py = y + 0.5f - hy, ay = py < 0f ? -py : py, qy = ay - by, sgnY = py < 0f ? -1f : 1f;
                int rowOff = y * w * 4;
                float topGlow = y < h * 0.40f ? (1f - y / (h * 0.40f)) * topGlowMax : 0f;
                float botShade = (!brightBg && y > h * 0.72f) ? ((y - h * 0.72f) / (h * 0.28f)) * 7f : 0f;
                for (int x = 0; x < w; x++)
                {
                    float px = x + 0.5f - hx, ax = px < 0f ? -px : px, qx = ax - bx;
                    float ox = qx > 0f ? qx : 0f, oy = qy > 0f ? qy : 0f;
                    float outLen = (float)Math.Sqrt(ox * ox + oy * oy);
                    float maxQ = qx > qy ? qx : qy;
                    float sd = outLen + (maxQ < 0f ? maxQ : 0f) - r;
                    if (!opaqueCorners && sd >= 0.6f) continue;

                    float cov = opaqueCorners ? 1f : (0.6f - sd);
                    if (cov > 1f) cov = 1f;
                    float distIn = sd < 0f ? -sd : 0f;
                    float sx = baseSx + x, sy = baseSy + y;
                    float rCol, gCol, bCol;

                    if (distIn < bevelPx)
                    {
                        float nx, ny;
                        if (qx > 0f && qy > 0f && outLen > 0.0001f)
                        {
                            float sgnX = px < 0f ? -1f : 1f;
                            nx = -(sgnX * qx / outLen); ny = -(sgnY * qy / outLen);
                        }
                        else if (qx > qy) { nx = px < 0f ? 1f : -1f; ny = 0f; }
                        else { nx = 0f; ny = -sgnY; }

                        // Smooth C2 cubic falloff eliminates any inner box seam at distIn == bevelPx
                        float ef = 1f - (distIn / bevelPx);
                        float efSmooth = ef * ef * (3f - 2f * ef);
                        float efPow = efSmooth * efSmooth;
                        float shift = efPow * lensStrength, disp = efPow * dispersionPx;
                        rCol = SampleCh(wp, wpW, wpH, (sx + nx * (shift + disp)) * scaleX, (sy + ny * (shift + disp)) * scaleY, 2);
                        gCol = SampleCh(wp, wpW, wpH, (sx + nx * shift) * scaleX, (sy + ny * shift) * scaleY, 1);
                        bCol = SampleCh(wp, wpW, wpH, (sx + nx * (shift - disp)) * scaleX, (sy + ny * (shift - disp)) * scaleY, 0);

                        // Apple-style vibrancy saturation lift (+15%) keeps refracted colors vivid & crystalline
                        float luma = rCol * 0.299f + gCol * 0.587f + bCol * 0.114f;
                        rCol = luma + (rCol - luma) * 1.15f;
                        gCol = luma + (gCol - luma) * 1.15f;
                        bCol = luma + (bCol - luma) * 1.15f;

                        // Dual-layer 3D Fresnel glass rim + subtle dark contrast hairline on very bright backgrounds
                        float rim = distIn < 2.6f ? (1f - distIn / 2.6f) : 0f;
                        float lightDot = (-nx * 0.42f) + (-ny * 0.90f);
                        float topSpec = lightDot > 0f ? (lightDot * 0.90f + 0.18f) : (0.28f + (-lightDot) * 0.46f);
                        float spec = ((rim * rim * 168f * topSpec) + (efPow * 28f * topSpec)) * specScale;
                        float brightOuterEdge = (brightBg && distIn < 1.25f) ? ((1f - distIn / 1.25f) * 42f) : 0f;
                        rCol = rCol * invTint + tR + topGlow - botShade - brightOuterEdge + spec * hueR;
                        gCol = gCol * invTint + tG + topGlow - botShade - brightOuterEdge + spec * hueG;
                        bCol = bCol * invTint + tB + topGlow * 1.05f - botShade - brightOuterEdge + spec * hueB;
                    }
                    else
                    {
                        SampleRgb(wp, wpW, wpH, sx * scaleX, sy * scaleY, out rCol, out gCol, out bCol);
                        float luma = rCol * 0.299f + gCol * 0.587f + bCol * 0.114f;
                        rCol = (luma + (rCol - luma) * 1.12f) * invTint + tR + topGlow - botShade;
                        gCol = (luma + (gCol - luma) * 1.12f) * invTint + tG + topGlow - botShade;
                        bCol = (luma + (bCol - luma) * 1.12f) * invTint + tB + topGlow * 1.05f - botShade;
                    }

                    int idx = rowOff + x * 4;
                    dst[idx] = ClampB(bCol); dst[idx + 1] = ClampB(gCol); dst[idx + 2] = ClampB(rCol); dst[idx + 3] = ClampB(cov * 255f);
                }
            }

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData outBd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(dst, 0, outBd.Scan0, dst.Length); }
            finally { bmp.UnlockBits(outBd); }
            return bmp;
        }

        private static void BoxBlurBgra(byte[] buf, int w, int h, int radius)
        {
            if (radius < 1 || w < 4 || h < 4) return;
            byte[] tmp = new byte[buf.Length];
            int div = radius * 2 + 1;
            // Horizontal pass
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                int sb = 0, sg = 0, sr = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int cx = k < 0 ? 0 : (k >= w ? w - 1 : k);
                    int i = row + cx * 4;
                    sb += buf[i]; sg += buf[i + 1]; sr += buf[i + 2];
                }
                for (int x = 0; x < w; x++)
                {
                    int o = row + x * 4;
                    tmp[o] = (byte)(sb / div); tmp[o + 1] = (byte)(sg / div); tmp[o + 2] = (byte)(sr / div); tmp[o + 3] = 255;
                    int xAdd = x + radius + 1; if (xAdd >= w) xAdd = w - 1;
                    int xSub = x - radius; if (xSub < 0) xSub = 0;
                    int ia = row + xAdd * 4, isub = row + xSub * 4;
                    sb += buf[ia] - buf[isub]; sg += buf[ia + 1] - buf[isub + 1]; sr += buf[ia + 2] - buf[isub + 2];
                }
            }
            // Vertical pass
            for (int x = 0; x < w; x++)
            {
                int sb = 0, sg = 0, sr = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int cy = k < 0 ? 0 : (k >= h ? h - 1 : k);
                    int i = (cy * w + x) * 4;
                    sb += tmp[i]; sg += tmp[i + 1]; sr += tmp[i + 2];
                }
                for (int y = 0; y < h; y++)
                {
                    int o = (y * w + x) * 4;
                    buf[o] = (byte)(sb / div); buf[o + 1] = (byte)(sg / div); buf[o + 2] = (byte)(sr / div); buf[o + 3] = 255;
                    int yAdd = y + radius + 1; if (yAdd >= h) yAdd = h - 1;
                    int ySub = y - radius; if (ySub < 0) ySub = 0;
                    int ia = (yAdd * w + x) * 4, isub = (ySub * w + x) * 4;
                    sb += tmp[ia] - tmp[isub]; sg += tmp[ia + 1] - tmp[isub + 1]; sr += tmp[ia + 2] - tmp[isub + 2];
                }
            }
        }

        private static byte ClampB(float v) { return v <= 0f ? (byte)0 : (v >= 255f ? (byte)255 : (byte)(v + 0.5f)); }

        private static float SampleCh(byte[] buf, int w, int h, float fx, float fy, int ch)
        {
            if (fx < 0f) fx = 0f; else if (fx > w - 1.001f) fx = w - 1.001f;
            if (fy < 0f) fy = 0f; else if (fy > h - 1.001f) fy = h - 1.001f;
            int x0 = (int)fx, y0 = (int)fy, x1 = x0 + 1, y1 = y0 + 1;
            float tx = fx - x0, ty = fy - y0;
            int i00 = (y0 * w + x0) * 4 + ch, i10 = (y0 * w + x1) * 4 + ch, i01 = (y1 * w + x0) * 4 + ch, i11 = (y1 * w + x1) * 4 + ch;
            return (buf[i00] + (buf[i10] - buf[i00]) * tx) * (1f - ty) + (buf[i01] + (buf[i11] - buf[i01]) * tx) * ty;
        }

        private static void SampleRgb(byte[] buf, int w, int h, float fx, float fy, out float r, out float g, out float b)
        {
            if (fx < 0f) fx = 0f; else if (fx > w - 1.001f) fx = w - 1.001f;
            if (fy < 0f) fy = 0f; else if (fy > h - 1.001f) fy = h - 1.001f;
            int x0 = (int)fx, y0 = (int)fy, x1 = x0 + 1, y1 = y0 + 1;
            float tx = fx - x0, ty = fy - y0;
            int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4, i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
            b = (buf[i00] + (buf[i10] - buf[i00]) * tx) * (1f - ty) + (buf[i01] + (buf[i11] - buf[i01]) * tx) * ty;
            g = (buf[i00 + 1] + (buf[i10 + 1] - buf[i00 + 1]) * tx) * (1f - ty) + (buf[i01 + 1] + (buf[i11 + 1] - buf[i01 + 1]) * tx) * ty;
            r = (buf[i00 + 2] + (buf[i10 + 2] - buf[i00 + 2]) * tx) * (1f - ty) + (buf[i01 + 2] + (buf[i11 + 2] - buf[i01 + 2]) * tx) * ty;
        }
    }
}
