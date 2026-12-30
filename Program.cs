using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MacShell
{
    internal static class Program
    {
        private static bool _taskbarHiddenByUs;

        [STAThread]
        private static int Main(string[] args)
        {
            Native.SetProcessDPIAware();

            if (args.Length > 0)
            {
                if (string.Equals(args[0], "--restore-taskbar", StringComparison.OrdinalIgnoreCase))
                {
                    Native.SetTaskbarVisible(true);
                    Native.SetWindowsSnapBarDisabled(false, true);
                    return 0;
                }
                if (string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
                    return RunSelfTest();
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Global\MacShell_V2_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    Native.PostMessage(Native.HWND_BROADCAST, Native.WM_MACSHELL_WAKE, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"), DateTime.Now + " " + e.Exception + "\r\n"); } catch { }
                };

                AppDomain.CurrentDomain.ProcessExit += delegate { RestoreTaskbar(); };
                Application.ApplicationExit += delegate { RestoreTaskbar(); };

                try { RunShell(); }
                finally { RestoreTaskbar(); }
            }
            return 0;
        }

        private static void RestoreTaskbar()
        {
            if (_taskbarHiddenByUs)
            {
                Native.SetTaskbarVisible(true);
                _taskbarHiddenByUs = false;
            }
            Native.SetWindowsSnapBarDisabled(false);
        }

        private static void RunShell()
        {
            ShellSettings settings = ShellSettings.Load(ShellSettings.DefaultPath);
            ShellThemePalette.Current = settings.Theme;
            ShellFonts.Current = ShellFonts.Normalize(settings.FontFamily);
            Native.SetWindowsSnapBarDisabled(true);

            if (settings.HideWindowsTaskbar && Native.IsTaskbarVisible())
            {
                Native.SetTaskbarVisible(false);
                _taskbarHiddenByUs = true;
            }
            // Auto-migrate legacy MacShell startup key or repair moved UnoVoid.exe path so auto-startup ALWAYS works after shutdown/reboot!
            if (settings.StartWithWindows || Native.HasLegacyStartupEntry())
            {
                settings.StartWithWindows = true;
                if (!Native.GetStartWithWindows() || Native.HasLegacyStartupEntry())
                    Native.SetStartWithWindows(true);
            }
            else
            {
                settings.StartWithWindows = Native.GetStartWithWindows();
            }

            SpotlightForm spotlight = null;
            SettingsForm settingsForm = null;
            DockForm dock = null;
            MenuBarForm menuBar = null;
            WidgetsForm widgets = null;
            GlassHudForm glassHud = null;
            SmartNotchForm smartNotch = null;
            HotkeyHost hotkey = null;
            WinKeyInterceptor winKey = null;
            NotifyIcon tray = null;
            System.Windows.Forms.Timer taskbarGuard = null;
            bool isFullscreen = false;

            Action applySettings = null;
            Action exitApp = null;

            Action openSettings = delegate
            {
                if (settingsForm == null || settingsForm.IsDisposed)
                {
                    settingsForm = new SettingsForm(settings, dock, applySettings, exitApp);
                    settingsForm.FormClosed += delegate { settingsForm = null; Native.TrimMemory(); };
                }
                settingsForm.SyncFromSettings();
                settingsForm.Show();
                if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
                settingsForm.Activate();
            };

            Action launchAi = delegate { LaunchAntigravityAi(); };
            Action toggleSpotlight = delegate
            {
                if (!settings.EnableSpotlight) return;
                if (spotlight == null) spotlight = new SpotlightForm(openSettings);
                spotlight.Toggle();
            };
            Action toggleLaunchpad = delegate
            {
                if (menuBar != null && menuBar.IsHandleCreated) menuBar.ToggleAppDrawer();
            };

            exitApp = delegate
            {
                if (taskbarGuard != null) taskbarGuard.Stop();
                if (winKey != null) winKey.SetEnabled(false);
                if (menuBar != null) menuBar.UnregisterAppBar();
                if (dock != null) dock.UnregisterAppBar();
                RestoreTaskbar();
                if (tray != null) tray.Visible = false;
                Application.Exit();
            };

            Action<bool> onFullscreen = delegate(bool fs)
            {
                isFullscreen = fs;
                if (!settings.HideOnFullscreen) return;
                if (menuBar != null && settings.EnableMenuBar) menuBar.SetFullscreenHidden(fs);
                if (dock != null && settings.EnableDock) dock.SetFullscreenHidden(fs);
                if (widgets != null) widgets.SetFullscreenHidden(fs);
                if (smartNotch != null) smartNotch.SetFullscreenHidden(fs);
            };

            applySettings = delegate
            {
                ShellThemePalette.Current = settings.Theme;
                bool fontChanged = ShellFonts.Current != ShellFonts.Normalize(settings.FontFamily);
                ShellFonts.Current = ShellFonts.Normalize(settings.FontFamily);
                if (fontChanged)
                {
                    if (menuBar != null) menuBar.ReloadFonts();
                    if (dock != null) dock.ReloadFonts();
                    if (widgets != null) widgets.ReloadFonts();
                    if (smartNotch != null) smartNotch.ReloadFonts();
                    if (glassHud != null) glassHud.ReloadFonts();
                }
                if (settings.HideWindowsTaskbar)
                {
                    if (Native.IsTaskbarVisible()) Native.SetTaskbarVisible(false);
                    _taskbarHiddenByUs = true;
                }
                else if (_taskbarHiddenByUs || !Native.IsTaskbarVisible())
                {
                    Native.SetTaskbarVisible(true);
                    _taskbarHiddenByUs = false;
                }
                if (taskbarGuard != null) taskbarGuard.Enabled = settings.HideWindowsTaskbar || (settings.EnableDock && settings.DockHideMode == "Stay") || settings.HideOnFullscreen;
                if (!settings.HideOnFullscreen && isFullscreen)
                {
                    isFullscreen = false;
                    if (menuBar != null && settings.EnableMenuBar) menuBar.SetFullscreenHidden(false);
                    if (dock != null && settings.EnableDock) dock.SetFullscreenHidden(false);
                    if (widgets != null) widgets.SetFullscreenHidden(false);
                    if (smartNotch != null) smartNotch.SetFullscreenHidden(false);
                }

                if (menuBar != null)
                {
                    menuBar.ApplySettings(settings, settings.EnableMenuBar);
                    if (settings.EnableMenuBar && isFullscreen && settings.HideOnFullscreen) menuBar.SetFullscreenHidden(true);
                }

                if (dock != null)
                {
                    dock.ApplySettings(settings);
                    if (settings.EnableDock)
                    {
                        if (!dock.Visible) dock.Show();
                        dock.SetFullscreenHidden(isFullscreen && settings.HideOnFullscreen);
                    }
                    else
                    {
                        dock.UnregisterAppBar();
                        if (dock.Visible) dock.Hide();
                    }
                }

                if (widgets != null) widgets.ApplySettings(settings);
                if (glassHud != null) glassHud.SetEnabled(settings.EnableGlassHud);
                if (smartNotch != null) smartNotch.SetEnabled(settings.EnableSmartNotch);

                if (hotkey != null) hotkey.SetEnabled(settings.EnableSpotlight, true);
                if (!settings.EnableSpotlight && spotlight != null) spotlight.HideSpotlight();
                if (winKey != null) winKey.SetEnabled(settings.EnableMenuBar);
                if (Native.GetStartWithWindows() != settings.StartWithWindows)
                    Native.SetStartWithWindows(settings.StartWithWindows);
            };

            menuBar = new MenuBarForm(toggleSpotlight, launchAi, openSettings, delegate { if (dock != null) dock.PinNewApp(); }, exitApp, onFullscreen, openSettings);
            if (settings.EnableMenuBar) menuBar.ApplySettings(settings, true);

            dock = new DockForm(AppCatalog.LoadDockItems(), toggleSpotlight, toggleLaunchpad, openSettings, exitApp);
            widgets = new WidgetsForm(settings, openSettings, delegate
            {
                settings.ShowDesktopWidgets = false;
                settings.Save(ShellSettings.DefaultPath);
                applySettings();
            });
            glassHud = new GlassHudForm();
            smartNotch = new SmartNotchForm();

            IntPtr lastRoundedHwnd = IntPtr.Zero;
            int lastRoundedTick = 0;
            int splitScanTick = 0;
            taskbarGuard = new System.Windows.Forms.Timer { Interval = 240 };
            taskbarGuard.Tick += delegate
            {
                if (settings.HideWindowsTaskbar && Native.IsTaskbarVisible())
                    Native.SetTaskbarVisible(false);

                // Reliable fullscreen detection for YouTube HTML5 / Chrome / Edge / VLC / Games (ABN_FULLSCREENAPP often misses browser fullscreen on Win11).
                if (settings.HideOnFullscreen)
                {
                    bool nowFs = Native.IsForegroundTrueFullscreen();
                    if (nowFs != isFullscreen) onFullscreen(nowFs);
                }

                // When Dock is in "Stay" mode, keep full windows & BOTH halves of split-screen windows cleanly aligned & rounded (skip while dragging mouse).
                bool lmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                if (settings.EnableDock && settings.DockHideMode == "Stay" && !isFullscreen && !lmbDown)
                {
                    IntPtr fg = Native.GetForegroundWindow();
                    if (fg != IntPtr.Zero && Native.IsZoomed(fg))
                    {
                        int nowTick = Environment.TickCount;
                        if (fg != lastRoundedHwnd || unchecked(nowTick - lastRoundedTick) > 600)
                        {
                            if (Native.ApplyMacRoundedFullWindow(fg))
                            {
                                lastRoundedHwnd = fg;
                                lastRoundedTick = nowTick;
                            }
                        }
                    }
                    else if (!SmartNotchForm.IsAnimating && ++splitScanTick >= 4)
                    {
                        splitScanTick = 0;
                        Native.ApplyMacRoundedSplitWindowsAll();
                    }
                }
            };

            ContextMenuStrip trayMenu = MenuBarForm.CreateStyledMenu();
            ToolStripMenuItem tSet = new ToolStripMenuItem("Pengaturan UnoVoid..."); tSet.Click += delegate { openSettings(); };
            ToolStripMenuItem tSpot = new ToolStripMenuItem("Spotlight Search (Alt+Spasi)"); tSpot.Click += delegate { toggleSpotlight(); };
            ToolStripMenuItem tAi = new ToolStripMenuItem("Buka Antigravity AI (Alt+A)"); tAi.Click += delegate { launchAi(); };
            ToolStripMenuItem tEx = new ToolStripMenuItem("Keluar UnoVoid"); tEx.Click += delegate { exitApp(); };
            trayMenu.Items.AddRange(new ToolStripItem[] { tSet, tSpot, tAi, new ToolStripSeparator(), tEx });

            tray = new NotifyIcon { Icon = CreateTrayIcon(), Text = "UnoVoid (Klik 2x untuk Pengaturan)", Visible = true, ContextMenuStrip = trayMenu };
            tray.DoubleClick += delegate { openSettings(); };

            using (hotkey = new HotkeyHost(toggleSpotlight, launchAi))
            using (winKey = new WinKeyInterceptor(
                delegate { if (menuBar != null && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { menuBar.ToggleAppDrawer(); }); },
                delegate { if (menuBar != null && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { menuBar.ToggleProjectPopup(); }); },
                delegate { if (settings.EnableSpotlight && menuBar != null && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { toggleSpotlight(); }); },
                delegate { if (glassHud != null && !glassHud.IsDisposed && menuBar != null && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { glassHud.NotifySpaceKey(); }); }))
            {
                applySettings();

                // Periodic non-blocking memory trim: keeps RAM lean even while audio plays or Settings is open (skips only during drag/morph).
                System.Windows.Forms.Timer trimTimer = new System.Windows.Forms.Timer { Interval = 3000 };
                trimTimer.Tick += delegate
                {
                    trimTimer.Interval = 12000;
                    LiquidGlassEngine.ReleaseWallpaperBufferIfIdle();
                    bool lmbDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
                    if (!lmbDown && !SmartNotchForm.IsAnimating)
                        Native.TrimMemorySoft();
                };
                trimTimer.Start();

                System.Windows.Forms.Timer stTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                stTimer.Tick += delegate { ScreenTimeTracker.SampleSeconds(5); };
                stTimer.Start();

                int hcActive = 0, hcTicks = 0; bool hcFired = false;
                int hcCooldownUntil = 0;
                System.Windows.Forms.Timer hcTimer = new System.Windows.Forms.Timer { Interval = 90 };
                hcTimer.Tick += delegate
                {
                    if (!settings.EnableHotCorners || isFullscreen)
                    {
                        hcActive = 0; hcTicks = 0; hcFired = false; return;
                    }
                    // Latch hcFired + 1.8s cooldown whenever mouse button is held or Snipping Tool is open,
                    // so releasing a Win+Shift+S screenshot drag at a corner NEVER triggers Show Desktop!
                    bool mouseDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;
                    if (mouseDown || Native.IsScreenCaptureOverlay(Native.GetForegroundWindow()))
                    {
                        hcActive = 0; hcTicks = 0; hcFired = true;
                        hcCooldownUntil = unchecked(Environment.TickCount + 1800);
                        return;
                    }
                    if (unchecked(hcCooldownUntil - Environment.TickCount) > 0)
                    {
                        hcActive = 0; hcTicks = 0; return;
                    }
                    Native.POINT pt; if (!Native.GetCursorPos(out pt)) return;
                    Rectangle scr = Screen.PrimaryScreen.Bounds;
                    int corner = Native.DetectCorner(pt.X, pt.Y, scr, 4);
                    if (corner == 0) { if (hcFired && Native.DetectCorner(pt.X, pt.Y, scr, 28) == 0) hcFired = false; hcActive = 0; hcTicks = 0; return; }
                    if (hcFired) return;
                    if (corner != hcActive) { hcActive = corner; hcTicks = 1; return; }
                    if (++hcTicks < 3) return;
                    hcFired = true;
                    string act = corner == 1 ? settings.HotCornerTL : (corner == 2 ? settings.HotCornerTR : (corner == 3 ? settings.HotCornerBL : settings.HotCornerBR));
                    if (act == "Task View") Native.OpenNativeTaskView();
                    else if (act == "Tampilkan Desktop") Native.ToggleDesktop();
                    else if (act == "Spotlight") toggleSpotlight();
                    else if (act == "Launchpad") toggleLaunchpad();
                    else if (act == "Kunci Layar") { try { Process.Start("rundll32.exe", "user32.dll,LockWorkStation"); } catch { } }
                };
                hcTimer.Start();

                EventHandler onDisplay = delegate
                {
                    try
                    {
                        LiquidGlassEngine.InvalidateWallpaper();
                        if (menuBar != null && !menuBar.IsDisposed && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { menuBar.OnDisplayChanged(); });
                        if (dock != null && !dock.IsDisposed && dock.IsHandleCreated) dock.BeginInvoke((Action)delegate { dock.OnDisplayChanged(); });
                        if (widgets != null && !widgets.IsDisposed && widgets.IsHandleCreated) widgets.BeginInvoke((Action)delegate { widgets.OnDisplayChanged(); });
                        if (smartNotch != null && !smartNotch.IsDisposed && smartNotch.IsHandleCreated) smartNotch.BeginInvoke((Action)delegate { smartNotch.OnDisplayChanged(); });
                    }
                    catch { }
                };
                Microsoft.Win32.UserPreferenceChangedEventHandler onUserPref = delegate(object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
                {
                    if (e.Category != Microsoft.Win32.UserPreferenceCategory.Desktop) return;
                    try
                    {
                        LiquidGlassEngine.InvalidateWallpaper();
                        if (menuBar != null && !menuBar.IsDisposed && menuBar.IsHandleCreated) menuBar.BeginInvoke((Action)delegate { menuBar.RefreshWallpaper(); });
                        if (dock != null && !dock.IsDisposed && dock.IsHandleCreated) dock.BeginInvoke((Action)delegate { dock.RefreshWallpaper(); });
                        if (widgets != null && !widgets.IsDisposed && widgets.IsHandleCreated) widgets.BeginInvoke((Action)delegate { widgets.RefreshWallpaper(); });
                    }
                    catch { }
                };
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += onDisplay;
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += onUserPref;
                try { Application.Run(); }
                finally
                {
                    ScreenTimeTracker.Flush();
                    Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= onDisplay;
                    Microsoft.Win32.SystemEvents.UserPreferenceChanged -= onUserPref;
                    stTimer.Stop(); stTimer.Dispose();
                    hcTimer.Stop(); hcTimer.Dispose();
                    trimTimer.Stop(); trimTimer.Dispose();
                }
            }

            taskbarGuard.Stop(); taskbarGuard.Dispose();
            tray.Visible = false; tray.Dispose();
            if (settingsForm != null) settingsForm.Dispose();
            if (spotlight != null) spotlight.Dispose();
            smartNotch.Dispose();
            glassHud.Dispose();
            widgets.Dispose();
            dock.Dispose();
            menuBar.Dispose();
        }

        private static void LaunchAntigravityAi()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string agy = Path.Combine(localApp, @"agy\bin\agy.exe");
                    if (File.Exists(agy)) { Process.Start(new ProcessStartInfo("wt.exe", "new-tab --title \"Antigravity AI\" \"" + agy + "\"") { UseShellExecute = true }); return; }
                    string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"OneDrive\Desktop\Antigravity AI.lnk");
                    if (File.Exists(desk)) Process.Start(new ProcessStartInfo(desk) { UseShellExecute = true });
                }
                catch { }
            });
        }

        private static Icon CreateTrayIcon()
        {
            try
            {
                Icon embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embedded != null) return embedded;
            }
            catch { }
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (System.Drawing.Drawing2D.GraphicsPath p = Native.RoundedRect(new RectangleF(2, 2, 28, 28), 8))
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(0, 122, 255))) g.FillPath(br, p);
                    using (Font f = new Font("Segoe UI Semibold", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString("U", f, Brushes.White, new RectangleF(0, 0, 32, 32), sf);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private static int RunSelfTest()
        {
            try
            {
                double mv;
                Assert(AppCatalog.TryEvaluateMath("(25+5)*4/2", out mv) && Math.Abs(mv - 60.0) < 0.0001, "math eval");
                Assert(ControlCenterPopup.SliderXToPercent(158, new Rectangle(24, 108, 268, 24)) == 50, "slider midpoint");
                Assert(ProjectPopupForm.NextIndex(0, 1) == 1 && ProjectPopupForm.NextIndex(3, 1) == 0, "project cycle");
                Assert(WinKeyInterceptor.IsPlainWinCombo(true, 0x53, 0x53, false, false, false), "Win+S intercepted");
                Assert(!WinKeyInterceptor.IsPlainWinCombo(true, 0x53, 0x53, true, false, false), "Win+Shift+S preserved");

                List<AppItem> c1 = AppCatalog.GetCachedStartMenuApps();
                int cnt = c1.Count;
                Assert(cnt >= 15, "discovered apps including AppsFolder");
                Assert(AppCatalog.SearchApps(c1, "note", 10).Count >= 1, "note/notepad found in search");
                List<AppItem> vscTest = new List<AppItem> { new AppItem { Name = "Visual Studio Code", ProcessName = "Code" } };
                Assert(AppCatalog.SearchApps(vscTest, "vsc", 5).Count == 1 && AppCatalog.SearchApps(vscTest, "code", 5).Count == 1, "smart app search");
                c1.Clear();
                Assert(AppCatalog.GetCachedStartMenuApps().Count == cnt, "catalog isolated");
                AppCatalog.ReleaseCatalogIcons();

                Assert(AppDrawerPopup.MoveGridSelection(0, 20, 5, Keys.Down) == 5, "launchpad nav");
                Assert(Math.Abs(DockForm.ComputeZoomScale(0f, 148f, 1.48f) - 1.48f) < 0.001f, "dock zoom");
                Assert(!Native.IsWindowCloaked(IntPtr.Zero), "cloaked null safe");

                using (Bitmap ico = Native.ExtractHighResIconBitmap(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), 128))
                    Assert(ico != null && ico.Width == 128, "HD 128px icon");
                using (Bitmap finder = AppCatalog.DrawSpecialIcon("Finder", 128))
                    Assert(finder != null && finder.Width == 128, "macOS Finder icon");
                using (Bitmap lp = AppCatalog.DrawSpecialIcon("Launchpad", 128))
                    Assert(lp != null && lp.Width == 128, "macOS Launchpad icon");

                Rectangle scr = new Rectangle(0, 0, 1920, 1080);
                Rectangle wa = new Rectangle(0, 46, 1920, 924);
                Assert(!Native.ShouldIntelligentHide(new Rectangle(200, 150, 900, 600), scr, false), "windowed visible");
                Assert(Native.ShouldIntelligentHide(new Rectangle(0, 0, 1920, 1080), scr, true), "maximized hides");
                Assert(Native.IsWindowTrueFullscreen(scr, scr, wa, 0x16000000, "Chrome_WidgetWin_1"), "youtube fullscreen hides");
                Assert(!Native.IsWindowTrueFullscreen(wa, scr, wa, 0x16CF0000, "Chrome_WidgetWin_1"), "normal maximized stays visible");
                Assert(!Native.IsWindowTrueFullscreen(scr, scr, scr, 0x16CF0000, "Chrome_WidgetWin_1"), "normal maximized w/ autohide stays visible");
                Assert(Native.DetectCorner(0, 0, scr, 4) == 1 && Native.DetectCorner(2, 1078, scr, 4) == 3 && Native.DetectCorner(500, 500, scr, 4) == 0, "hot corners");

                using (Bitmap lg = LiquidGlassEngine.RenderRefractedPill(new Rectangle(400, 980, 420, 62), 20f, 16f, 20f, 3f, Color.FromArgb(16, 22, 36), 0.12f))
                    Assert(lg == null || (lg.Width == 420 && lg.Height == 62), "liquid glass lens");
                using (Bitmap liveLg = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(200, 200, 300, 120), 14f))
                    Assert(liveLg == null || (liveLg.Width == 300 && liveLg.Height == 120), "live screen liquid glass");
                Assert(SmartNotchForm.ExtractJsonString("{\"Fajr\":\"04:15 (WIB)\"}", "Fajr") == "04:15 (WIB)", "prayer json parse");
                Assert(SmartNotchForm.NormalizeHm("18:04 (WIB)") == "18:04", "prayer hm normalize");
                TimeSpan pRem;
                Assert(SmartNotchForm.FindNextPrayerIndex(new[] { "04:15", "11:55", "15:20", "18:10", "19:25" }, new TimeSpan(15, 30, 0), out pRem) == 3, "next prayer index");
                Assert(MediaLyricsEngine.CleanTrackTitle("Bernadya - Satu Bulan (Official Music Video) - YouTube") == "Bernadya - Satu Bulan", "clean track title");
                List<MediaLyricsEngine.LyricLine> lrc = MediaLyricsEngine.ParseLrc("[00:12.50] Satu bulan sudah\n[00:16.00] Aku mencoba");
                Assert(lrc.Count == 2 && Math.Abs(lrc[0].TimeSec - 12.5) < 0.01 && lrc[1].Text == "Aku mencoba", "parse LRC");

                using (LayeredSurface ls = new LayeredSurface())
                    Assert(ls.EnsureSize(64, 32) && ls.Bitmap != null && ls.Width == 64 && ls.Height == 32, "layered DIB surface");

                Native.TrimMemory();
                long mb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
                Console.WriteLine("SELF-TEST PASSED | WorkingSet=" + mb + "MB");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELF-TEST FAILED: " + ex.Message);
                return 1;
            }
        }

        private static void Assert(bool cond, string label) { if (!cond) throw new Exception("Assertion failed: " + label); }

        private sealed class HotkeyHost : NativeWindow, IDisposable
        {
            private const int IdSpot = 0x4D53, IdAi = 0x4D54, VkA = 0x41;
            private readonly Action _onSpot, _onAi;
            private bool _regSpot, _regAi;

            public HotkeyHost(Action onSpot, Action onAi) { _onSpot = onSpot; _onAi = onAi; CreateHandle(new CreateParams()); }

            public void SetEnabled(bool spot, bool ai)
            {
                if (Handle == IntPtr.Zero) return;
                if (spot && !_regSpot) _regSpot = Native.RegisterHotKey(Handle, IdSpot, Native.MOD_ALT, Native.VK_SPACE);
                else if (!spot && _regSpot) { Native.UnregisterHotKey(Handle, IdSpot); _regSpot = false; }
                if (ai && !_regAi) _regAi = Native.RegisterHotKey(Handle, IdAi, Native.MOD_ALT, VkA);
                else if (!ai && _regAi) { Native.UnregisterHotKey(Handle, IdAi); _regAi = false; }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_HOTKEY)
                {
                    int id = m.WParam.ToInt32();
                    if (id == IdSpot && _onSpot != null) { _onSpot(); return; }
                    if (id == IdAi && _onAi != null) { _onAi(); return; }
                }
                base.WndProc(ref m);
            }

            public void Dispose() { if (Handle != IntPtr.Zero) { SetEnabled(false, false); DestroyHandle(); } }
        }
    }
}
