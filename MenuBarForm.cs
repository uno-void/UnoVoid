using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Sequoia / Tahoe Top Menu Bar (28px Classic macOS bar OR 36px Floating Liquid Glass pills).
    internal sealed class MenuBarForm : Form
    {
        public const int ClassicHeight = 36;
        public const int FloatingHeight = 46;
        private int CurrentHeight { get { return _style == "Floating" ? FloatingHeight : ClassicHeight; } }

        private readonly System.Windows.Forms.Timer _statusTimer;
        private readonly System.Windows.Forms.Timer _autoHideTimer;
        private readonly System.Windows.Forms.Timer _slideTimer;
        private readonly SystemAudioBrightness _sysAudio = new SystemAudioBrightness();
        private readonly ContextMenuStrip _appleMenu;
        private readonly ContextMenuStrip _windowMenu;
        private readonly ToolStripMenuItem _aboutItem;

        // Lazy-created popups -> 0MB RAM until clicked
        private AppDrawerPopup _appDrawer;
        private WifiPopupForm _wifiPopup;
        private ControlCenterPopup _controlCenter;
        private CalendarPopup _calendarPopup;
        private ProjectPopupForm _projectPopup;
        private ScreenTimePopup _screenTimePopup;

        private readonly Action _onToggleSpotlight;
        private readonly Action _onLaunchAi;
        private readonly Action _onOpenSettings;
        private readonly Action _onPinApp;
        private readonly Action _onExit;
        private readonly Action<bool> _onFullscreenChanged;
        private readonly Action _onWakeUp;

        private bool _appBarRegistered;
        private bool _appBarPositioned;
        private bool _reserveSpace = true;
        private string _style = "Classic";
        private string _hideMode = "Stay";
        private string _theme = "Liquid Glass";
        private int _opacity = 74;
        private bool _showStats;
        private bool _showSeconds;
        private bool _wantShown = true;
        private int _hideGraceTicks;
        private bool _fullscreenHidden;
        private float _slideY;

        private string _activeApp = "File Explorer";
        private string _clockText = "";
        private int _batteryPct = -1;
        private bool _batteryCharging;
        private volatile bool _netUp = true;
        private int _netTick, _cpuPct, _ramPct;

        private Rectangle _appleRect, _aiRect, _appRect, _fileRect, _windowRect;
        private Rectangle _statsRect, _searchRect, _wifiRect, _batteryRect, _ccRect, _clockRect;
        private int _hoverHit;

        // Unified crisp DPI-safe smooth fonts across the entire Menu Bar
        private Font _boldFont = ShellFonts.Create(14.5f, true);
        private Font _regFont = ShellFonts.Create(14.5f, true);
        private Font _smallFont = ShellFonts.Create(14.5f, true);

        public void ReloadFonts()
        {
            if (_boldFont != null) _boldFont.Dispose();
            if (_regFont != null) _regFont.Dispose();
            if (_smallFont != null) _smallFont.Dispose();
            _boldFont = ShellFonts.Create(14.5f, true);
            _regFont = ShellFonts.Create(14.5f, true);
            _smallFont = ShellFonts.Create(14.5f, true);
            if (Visible && IsHandleCreated) RenderBar();
        }

        private Bitmap _barBuffer;
        private readonly Bitmap[] _glassCache = new Bitmap[3];
        private readonly Rectangle[] _glassRect = new Rectangle[3];
        private readonly int[] _glassVer = new int[3];

        public MenuBarForm(
            Action onToggleSpotlight,
            Action onLaunchAi,
            Action onOpenSettings,
            Action onPinApp,
            Action onExit,
            Action<bool> onFullscreenChanged,
            Action onWakeUp)
        {
            _onToggleSpotlight = onToggleSpotlight;
            _onLaunchAi = onLaunchAi;
            _onOpenSettings = onOpenSettings;
            _onPinApp = onPinApp;
            _onExit = onExit;
            _onFullscreenChanged = onFullscreenChanged;
            _onWakeUp = onWakeUp;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;

            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Bounds = new Rectangle(scr.Left, scr.Top, scr.Width, CurrentHeight);

            // Authentic macOS Apple Menu dropdown
            _appleMenu = CreateStyledMenu();
            _aboutItem = new ToolStripMenuItem("Tentang PC Ini (RAM: -- MB)");
            _aboutItem.Click += delegate { Native.OpenUri("ms-settings:about"); };
            ToolStripMenuItem sysSettings = new ToolStripMenuItem("Pengaturan UnoVoid...");
            sysSettings.Click += delegate { if (_onOpenSettings != null) _onOpenSettings(); };
            ToolStripMenuItem screenTimeItem = new ToolStripMenuItem("Screen Time Hari Ini...");
            screenTimeItem.Click += delegate { OpenScreenTimePopup(); };
            ToolStripMenuItem winSettings = new ToolStripMenuItem("Pengaturan Windows...");
            winSettings.Click += delegate { Native.OpenUri("ms-settings:"); };
            ToolStripMenuItem pinItem = new ToolStripMenuItem("Tambah Aplikasi ke Dock...");
            pinItem.Click += delegate { if (_onPinApp != null) _onPinApp(); };
            ToolStripMenuItem forceQuit = new ToolStripMenuItem("Task Manager...");
            forceQuit.Click += delegate { Native.OpenUri("taskmgr.exe"); };
            ToolStripMenuItem sleepItem = new ToolStripMenuItem("Sleep");
            sleepItem.Click += delegate { try { Application.SetSuspendState(PowerState.Suspend, false, false); } catch { } };
            ToolStripMenuItem restartItem = new ToolStripMenuItem("Restart...");
            restartItem.Click += delegate { if (MessageBox.Show("Restart komputer sekarang?", "UnoVoid", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) try { Process.Start("shutdown", "/r /t 0"); } catch { } };
            ToolStripMenuItem shutItem = new ToolStripMenuItem("Shut Down...");
            shutItem.Click += delegate { if (MessageBox.Show("Matikan komputer sekarang?", "UnoVoid", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) try { Process.Start("shutdown", "/s /t 0"); } catch { } };
            ToolStripMenuItem lockItem = new ToolStripMenuItem("Kunci Layar");
            lockItem.Click += delegate { try { Process.Start("rundll32.exe", "user32.dll,LockWorkStation"); } catch { } };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("Keluar UnoVoid");
            exitItem.Click += delegate { if (_onExit != null) _onExit(); };

            _appleMenu.Items.AddRange(new ToolStripItem[]
            {
                _aboutItem, screenTimeItem, new ToolStripSeparator(),
                sysSettings, winSettings, pinItem, new ToolStripSeparator(),
                forceQuit, new ToolStripSeparator(),
                sleepItem, restartItem, shutItem, new ToolStripSeparator(),
                lockItem, exitItem
            });

            // Authentic macOS Sequoia Window Tiling menu!
            _windowMenu = CreateStyledMenu();
            ToolStripMenuItem tileLeft = new ToolStripMenuItem("Posisikan Kiri (Setengah Layar)");
            tileLeft.Click += delegate { Native.TileForegroundWindow(0); };
            ToolStripMenuItem tileRight = new ToolStripMenuItem("Posisikan Kanan (Setengah Layar)");
            tileRight.Click += delegate { Native.TileForegroundWindow(1); };
            ToolStripMenuItem tileFull = new ToolStripMenuItem("Isi Penuh Area Kerja");
            tileFull.Click += delegate { Native.TileForegroundWindow(2); };
            ToolStripMenuItem tileCenter = new ToolStripMenuItem("Posisikan Tengah");
            tileCenter.Click += delegate { Native.TileForegroundWindow(3); };
            ToolStripMenuItem showDesk = new ToolStripMenuItem("Tampilkan Desktop");
            showDesk.Click += delegate { Native.ToggleDesktop(); };
            _windowMenu.Items.AddRange(new ToolStripItem[] { tileLeft, tileRight, tileCenter, tileFull, new ToolStripSeparator(), showDesk });

            _clockText = DateTime.Now.ToString("ddd d MMM  HH:mm", CultureInfo.GetCultureInfo("id-ID"));
            _statusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _statusTimer.Tick += delegate { RefreshStatus(); };
            _statusTimer.Start();

            _autoHideTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _autoHideTimer.Tick += delegate { CheckAutoHide(); };

            _slideTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _slideTimer.Tick += delegate { StepSlide(); };

            CheckNetworkAsync();
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW; return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_reserveSpace && Visible) RegisterAppBar();
            RenderBar();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RenderBar();
        }

        public void ApplySettings(ShellSettings s, bool visible)
        {
            string nextStyle = s.MenuBarStyle == "Floating" ? "Floating" : "Classic";
            if (nextStyle != _style) _appBarPositioned = false;
            _style = nextStyle;
            _hideMode = s.MenuBarHideMode ?? "Stay";
            bool dynamicHide = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            _reserveSpace = s.ReserveMenuBarSpace && !dynamicHide;
            _theme = ShellSettings.NormalizeTheme(s.Theme);
            ShellThemePalette.Current = _theme;
            _opacity = s.MenuBarOpacity;
            _showStats = s.ShowSystemStats;
            _showSeconds = s.ShowClockSeconds;

            if (!visible)
            {
                _autoHideTimer.Stop(); _slideTimer.Stop();
                UnregisterAppBar(); HidePopups();
                if (Visible) Hide();
                return;
            }

            if (!Visible) Show();
            if (_reserveSpace) RegisterAppBar();
            else
            {
                UnregisterAppBar();
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                Bounds = new Rectangle(scr.Left, scr.Top + (int)Math.Round(_slideY), scr.Width, CurrentHeight);
            }

            if (dynamicHide)
            {
                _wantShown = (_hideMode == "Intelligent");
                if (!_autoHideTimer.Enabled) _autoHideTimer.Start();
                if (!_slideTimer.Enabled) _slideTimer.Start();
            }
            else
            {
                _autoHideTimer.Stop(); _slideTimer.Stop();
                _slideY = 0f;
                Top = Screen.PrimaryScreen.Bounds.Top;
            }
            RenderBar();
        }

        private bool AnyPopupOpen()
        {
            return (_appDrawer != null && _appDrawer.Visible) ||
                   (_wifiPopup != null && _wifiPopup.Visible) ||
                   (_controlCenter != null && _controlCenter.Visible) ||
                   (_calendarPopup != null && _calendarPopup.Visible) ||
                   (_projectPopup != null && _projectPopup.Visible) ||
                   (_screenTimePopup != null && _screenTimePopup.Visible) ||
                   _appleMenu.Visible || _windowMenu.Visible;
        }

        private void HidePopups()
        {
            if (_appDrawer != null) _appDrawer.Hide();
            if (_wifiPopup != null) _wifiPopup.Hide();
            if (_controlCenter != null) _controlCenter.Hide();
            if (_calendarPopup != null) _calendarPopup.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_screenTimePopup != null) _screenTimePopup.Hide();
        }

        private void OpenScreenTimePopup()
        {
            if (_appDrawer != null) _appDrawer.Hide();
            if (_wifiPopup != null) _wifiPopup.Hide();
            if (_controlCenter != null) _controlCenter.Hide();
            if (_calendarPopup != null) _calendarPopup.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_screenTimePopup == null) _screenTimePopup = new ScreenTimePopup();
            int ax = _appRect.IsEmpty ? 16 : _appRect.Left;
            _screenTimePopup.ToggleAt(ax, CurrentHeight + 6);
        }

        public void ToggleAppDrawer()
        {
            if (_wifiPopup != null) _wifiPopup.Hide();
            if (_controlCenter != null) _controlCenter.Hide();
            if (_calendarPopup != null) _calendarPopup.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_appDrawer == null) _appDrawer = new AppDrawerPopup(_onOpenSettings, _onExit);
            _appDrawer.ToggleAt(10, CurrentHeight + 6);
        }

        public void ToggleProjectPopup()
        {
            HidePopups();
            if (_projectPopup == null) _projectPopup = new ProjectPopupForm();
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            _projectPopup.TriggerOrCycle(scr.Right - 10, scr.Top + CurrentHeight + 6);
        }

        private void OpenWifiPopup()
        {
            if (_appDrawer != null) _appDrawer.Hide();
            if (_controlCenter != null) _controlCenter.Hide();
            if (_calendarPopup != null) _calendarPopup.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_wifiPopup == null) _wifiPopup = new WifiPopupForm();
            _wifiPopup.ToggleAt(Width - 10, CurrentHeight + 6);
        }

        private void OpenControlCenter()
        {
            if (_appDrawer != null) _appDrawer.Hide();
            if (_wifiPopup != null) _wifiPopup.Hide();
            if (_calendarPopup != null) _calendarPopup.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_controlCenter == null)
            {
                _controlCenter = new ControlCenterPopup(
                    OpenWifiPopup, _onOpenSettings,
                    delegate { int p; bool m; return _sysAudio.GetMasterVolume(out p, out m) ? new[] { p, m ? 1 : 0 } : new[] { 50, 0 }; },
                    delegate(int p) { _sysAudio.SetMasterVolume(p); },
                    delegate { int p; bool m; return _sysAudio.ToggleMasterMute(out p, out m) ? new[] { p, m ? 1 : 0 } : new[] { 50, 0 }; },
                    delegate { return SystemAudioBrightness.ReadLaptopBrightness(); },
                    delegate(int p) { SystemAudioBrightness.SetLaptopBrightness(p); });
            }
            _controlCenter.ToggleAt(Width - 10, CurrentHeight + 6, _netUp, _batteryPct, _batteryCharging, _cpuPct);
        }

        private void OpenCalendar()
        {
            if (_appDrawer != null) _appDrawer.Hide();
            if (_wifiPopup != null) _wifiPopup.Hide();
            if (_controlCenter != null) _controlCenter.Hide();
            if (_projectPopup != null) _projectPopup.Hide();
            if (_calendarPopup == null) _calendarPopup = new CalendarPopup();
            _calendarPopup.ToggleAt(Width - 10, CurrentHeight + 6);
        }

        private void CheckAutoHide()
        {
            bool dynamicHide = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            if (!dynamicHide || _fullscreenHidden || !Visible) return;
            Native.POINT pt;
            if (!Native.GetCursorPos(out pt)) return;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int bh = CurrentHeight;
            bool nearTop = pt.Y <= scr.Top + 4;
            bool inside = _slideY > -bh + 4 && pt.Y <= scr.Top + bh + 6;
            bool want = _hideMode == "Intelligent"
                ? (!Native.IsForegroundHalfOrFullscreen() || nearTop || inside || AnyPopupOpen())
                : (nearTop || inside || AnyPopupOpen());

            if (want)
            {
                _hideGraceTicks = 0;
                if (!_wantShown) { _wantShown = true; if (!_slideTimer.Enabled) _slideTimer.Start(); }
            }
            else if (_wantShown && ++_hideGraceTicks >= 2)
            {
                _hideGraceTicks = 0; _wantShown = false;
                if (!_slideTimer.Enabled) _slideTimer.Start();
            }
        }

        private void StepSlide()
        {
            bool dynamicHide = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            if (!dynamicHide || _fullscreenHidden || !Visible) { _slideTimer.Stop(); return; }
            float target = _wantShown ? 0f : -(CurrentHeight - 1);
            _slideY += (target - _slideY) * 0.30f;
            if (Math.Abs(target - _slideY) < 0.5f) { _slideY = target; _slideTimer.Stop(); }
            Top = Screen.PrimaryScreen.Bounds.Top + (int)Math.Round(_slideY);
            RenderBar();
        }

        public void RefreshWallpaper()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            for (int i = 0; i < _glassCache.Length; i++) { _glassVer[i] = -1; }
            RenderBar();
        }

        public void OnDisplayChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            HidePopups();
            _appBarPositioned = false;
            if (_reserveSpace && Visible) UpdateAppBarPosition();
            else if (Visible)
            {
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                Bounds = new Rectangle(scr.Left, scr.Top + (int)Math.Round(_slideY), scr.Width, CurrentHeight);
            }
            RenderBar();
        }

        public void SetFullscreenHidden(bool hidden)
        {
            _fullscreenHidden = hidden;
            if (hidden) { Native.MenuBarVisualInsetTop = 0; HidePopups(); if (Visible) Hide(); }
            else if (!Visible) { Native.MenuBarVisualInsetTop = _reserveSpace ? CurrentHeight : 0; Show(); TopMost = true; RenderBar(); }
        }

        public void RegisterAppBar()
        {
            if (!IsHandleCreated) return;
            if (!_appBarRegistered)
            {
                Native.APPBARDATA abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle, uCallbackMessage = Native.WM_APPBAR };
                Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
                _appBarRegistered = true;
            }
            UpdateAppBarPosition();
        }

        private void UpdateAppBarPosition()
        {
            if (!_appBarRegistered || !IsHandleCreated) return;
            int bh = CurrentHeight;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Rectangle target = new Rectangle(scr.Left, scr.Top, scr.Width, bh);
            if (_appBarPositioned && Bounds == target) return;
            Native.APPBARDATA abd = new Native.APPBARDATA
            {
                cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle, uEdge = Native.ABE_TOP,
                rc = new Native.RECT { Left = scr.Left, Top = scr.Top, Right = scr.Right, Bottom = scr.Top + bh }
            };
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
            abd.rc.Left = scr.Left; abd.rc.Top = scr.Top; abd.rc.Right = scr.Right; abd.rc.Bottom = scr.Top + bh;
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
            Native.MenuBarVisualInsetTop = bh;
            Bounds = target;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, scr.Left, scr.Top, scr.Width, bh, Native.SWP_NOACTIVATE);
            _appBarPositioned = true;
        }

        public void UnregisterAppBar()
        {
            Native.MenuBarVisualInsetTop = 0;
            if (!_appBarRegistered || !IsHandleCreated) return;
            Native.APPBARDATA abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle };
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
            _appBarRegistered = false; _appBarPositioned = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MACSHELL_WAKE) { if (_onWakeUp != null) _onWakeUp(); return; }
            if (m.Msg == Native.WM_APPBAR)
            {
                int n = m.WParam.ToInt32();
                if (n == Native.ABN_FULLSCREENAPP && _onFullscreenChanged != null) _onFullscreenChanged(m.LParam != IntPtr.Zero);
                else if (n == Native.ABN_POSCHANGED) UpdateAppBarPosition();
                return;
            }
            base.WndProc(ref m);
        }

        private void CheckNetworkAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate { try { _netUp = NetworkInterface.GetIsNetworkAvailable(); } catch { } });
        }

        private void RefreshStatus()
        {
            if (!Visible) return;
            string app = Native.GetActiveAppName();
            string fmt = _showSeconds ? "ddd d MMM  HH:mm:ss" : "ddd d MMM  HH:mm";
            string clock = DateTime.Now.ToString(fmt, CultureInfo.GetCultureInfo("id-ID"));
            PowerStatus ps = SystemInformation.PowerStatus;
            int bat = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0 ? -1 : (int)Math.Round(ps.BatteryLifePercent * 100);
            bool chg = ps.PowerLineStatus == PowerLineStatus.Online;
            int cpu = _showStats ? Native.GetCpuPercent() : _cpuPct;
            int ram = _showStats ? Native.GetSystemRamPercent() : _ramPct;

            if (++_netTick >= 4) { _netTick = 0; CheckNetworkAsync(); }
            bool wpChanged = _theme == "Liquid Glass" && LiquidGlassEngine.WallpaperVersion != (_style == "Floating" ? _glassVer[0] : _glassVer[1]);
            if (wpChanged || app != _activeApp || clock != _clockText || bat != _batteryPct || chg != _batteryCharging || cpu != _cpuPct || ram != _ramPct)
            {
                _activeApp = app; _clockText = clock; _batteryPct = bat; _batteryCharging = chg; _cpuPct = cpu; _ramPct = ram;
                RenderBar();
            }
        }

        private void RenderBar()
        {
            if (!IsHandleCreated || !Visible) return;
            int w = Math.Max(320, Screen.PrimaryScreen.Bounds.Width);
            int bh = CurrentHeight;
            if (_barBuffer == null || _barBuffer.Width != w || _barBuffer.Height != bh)
            {
                if (_barBuffer != null) _barBuffer.Dispose();
                _barBuffer = new Bitmap(w, bh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            }
            using (Graphics g = Graphics.FromImage(_barBuffer))
            {
                if (_style == "Floating") DrawFloatingBar(g, w);
                else DrawClassicBar(g, w);
            }
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            bool dynamicHide = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            if (!dynamicHide) _slideY = 0f;
            int y = Math.Min(scr.Top, scr.Top + (int)Math.Round(_slideY));
            if (Left != scr.Left || Top != y || Width != w || Height != bh)
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, scr.Left, y, w, bh, Native.SWP_NOACTIVATE);
            Native.BlitLayeredBitmap(Handle, _barBuffer, scr.Left, y);
            if (!_slideTimer.Enabled && _barBuffer != null) { _barBuffer.Dispose(); _barBuffer = null; }
        }

        protected override void OnPaint(PaintEventArgs e) { RenderBar(); }

        private void DrawClassicBar(Graphics g, int width)
        {
            bool isLight = _theme == "Light";
            bool isLiquid = _theme == "Liquid Glass";
            bool isMidnight = _theme == "Midnight";
            int alpha = Math.Max(60, Math.Min(242, (int)Math.Round(255.0 * _opacity / 100.0)));

            bool drewLiquid = false;
            if (isLiquid)
            {
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                int y = Math.Min(scr.Top, scr.Top + (int)Math.Round(_slideY));
                Rectangle sr = new Rectangle(scr.Left, y, width, ClassicHeight);
                int ver = LiquidGlassEngine.WallpaperVersion;
                if (_glassCache[1] == null || _glassRect[1] != sr || _glassVer[1] != ver)
                {
                    if (_glassCache[1] != null) { _glassCache[1].Dispose(); _glassCache[1] = null; }
                    _glassCache[1] = LiquidGlassEngine.RenderRefractedPill(sr, 1f, 10f, 16f, 2.6f, Color.FromArgb(20, 28, 44), 0.10f);
                    _glassRect[1] = sr; _glassVer[1] = ver;
                }
                if (_glassCache[1] != null)
                {
                    g.DrawImageUnscaled(_glassCache[1], 0, 0);
                    drewLiquid = true;
                }
            }

            if (!drewLiquid)
            {
                Color bgCol = isLight
                    ? Color.FromArgb(Math.Max(185, alpha), 244, 246, 252)
                    : (isLiquid
                        ? Color.FromArgb(Math.Max(78, Math.Min(150, (int)(alpha * 0.65))), 20, 26, 40)
                        : (isMidnight ? Color.FromArgb(alpha, 14, 22, 44) : Color.FromArgb(alpha, 16, 17, 22)));
                // Clear BEFORE AntiAlias so row y=0 has 100% solid alpha (zero 1px top gap!)
                g.Clear(bgCol);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            Rectangle scrBar = Screen.PrimaryScreen.Bounds;
            int barY = Math.Min(scrBar.Top, scrBar.Top + (int)Math.Round(_slideY));
            bool leftDarkInk = isLight || (isLiquid && LiquidGlassEngine.GetRegionLuminance(new Rectangle(scrBar.Left, barY, Math.Min(420, width / 2), ClassicHeight)) >= 0.50f);
            bool rightDarkInk = isLight || (isLiquid && LiquidGlassEngine.GetRegionLuminance(new Rectangle(scrBar.Left + Math.Max(0, width - 420), barY, Math.Min(420, width / 2), ClassicHeight)) >= 0.50f);

            Color hairline = isLight ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(isLiquid ? 105 : 38, 230, 244, 255);
            using (Pen hp = new Pen(hairline, 1f)) g.DrawLine(hp, 0, ClassicHeight - 1, width, ClassicHeight - 1);

            DrawBarItems(g, 0, ClassicHeight, 10, width - 10, leftDarkInk, rightDarkInk);
        }

        private void DrawFloatingBar(Graphics g, int width)
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            bool isLight = _theme == "Light";
            bool isLiquid = _theme == "Liquid Glass";
            int alpha = Math.Max(60, Math.Min(242, (int)Math.Round(255.0 * _opacity / 100.0)));

            int pillY = 6, pillH = 34, pillR = 17;
            int leftW = MeasureLeftWidth(g);
            int rightW = MeasureRightWidth(g);
            Rectangle leftPill = new Rectangle(12, pillY, leftW, pillH);
            Rectangle rightPill = new Rectangle(width - 12 - rightW, pillY, rightW, pillH);

            DrawFloatingPill(g, 0, leftPill, pillR, alpha);
            DrawFloatingPill(g, 2, rightPill, pillR, alpha);

            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int y = Math.Min(scr.Top, scr.Top + (int)Math.Round(_slideY));
            bool leftDarkInk = isLight || (isLiquid && LiquidGlassEngine.GetRegionLuminance(new Rectangle(scr.Left + leftPill.X, y + leftPill.Y, leftPill.Width, leftPill.Height)) >= 0.50f);
            bool rightDarkInk = isLight || (isLiquid && LiquidGlassEngine.GetRegionLuminance(new Rectangle(scr.Left + rightPill.X, y + rightPill.Y, rightPill.Width, rightPill.Height)) >= 0.50f);

            DrawBarItems(g, pillY, pillH, leftPill.Left + 10, rightPill.Right - 10, leftDarkInk, rightDarkInk);
        }

        private int MeasureLeftWidth(Graphics g)
        {
            int appW = Math.Min(164, (int)Math.Ceiling(g.MeasureString(_activeApp, _boldFont).Width));
            int fW = (int)Math.Ceiling(g.MeasureString("File", _regFont).Width) + 16;
            int wW = (int)Math.Ceiling(g.MeasureString("Window", _regFont).Width) + 16;
            return 10 + 32 + 3 + 30 + 12 + appW + 12 + fW + 3 + wW + 10;
        }

        private int MeasureRightWidth(Graphics g)
        {
            int clkW = (int)Math.Ceiling(g.MeasureString(_clockText, _boldFont).Width) + 18;
            int batW = _batteryPct >= 0 ? ((int)Math.Ceiling(g.MeasureString(_batteryPct + "%", _smallFont).Width) + 38 + 6) : 0;
            int stW = _showStats ? ((int)Math.Ceiling(g.MeasureString(string.Format("CPU {0}%  RAM {1}%", _cpuPct, _ramPct), _smallFont).Width) + 18 + 8) : 0;
            return 10 + clkW + 6 + 32 + 5 + batW + 32 + 5 + 32 + stW + 10;
        }

        private void DrawFloatingPill(Graphics g, int slot, Rectangle rect, int radius, int alpha)
        {
            bool isLight = _theme == "Light", isLiquid = _theme == "Liquid Glass", isMidnight = _theme == "Midnight";
            using (GraphicsPath sp = Native.RoundedRect(new Rectangle(rect.X, rect.Y + 2, rect.Width, rect.Height), radius))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(isLight ? 24 : 52, 0, 0, 0)))
                g.FillPath(sb, sp);

            if (isLiquid && slot >= 0 && slot < _glassCache.Length)
            {
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                int y = Math.Min(scr.Top, scr.Top + (int)Math.Round(_slideY));
                Rectangle sr = new Rectangle(scr.Left + rect.X, y + rect.Y, rect.Width, rect.Height);
                int ver = LiquidGlassEngine.WallpaperVersion;
                if (_glassCache[slot] == null || _glassRect[slot] != sr || _glassVer[slot] != ver)
                {
                    if (_glassCache[slot] != null) { _glassCache[slot].Dispose(); _glassCache[slot] = null; }
                    _glassCache[slot] = LiquidGlassEngine.RenderRefractedPill(sr, radius, 12f, 20f, 3.2f, Color.FromArgb(18, 24, 38), 0.06f);
                    _glassRect[slot] = sr; _glassVer[slot] = ver;
                }
                if (_glassCache[slot] != null) { g.DrawImageUnscaled(_glassCache[slot], rect.X, rect.Y); return; }
            }

            Color bg = isLight ? Color.FromArgb(Math.Min(255, Math.Max(190, alpha + 25)), 246, 248, 254)
                : (isMidnight ? Color.FromArgb(Math.Min(255, Math.Max(165, alpha + 15)), 18, 28, 54) : Color.FromArgb(Math.Min(255, Math.Max(180, alpha + 18)), 16, 17, 23));
            Color bd = isLight ? Color.FromArgb(42, 0, 0, 0) : (isMidnight ? Color.FromArgb(105, 128, 180, 255) : Color.FromArgb(58, 255, 255, 255));
            using (GraphicsPath p = Native.RoundedRect(rect, radius))
            using (SolidBrush br = new SolidBrush(bg))
            using (Pen pen = new Pen(bd, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
        }

        private static void DrawBarText(Graphics g, string text, Font font, Color color, bool darkInk, RectangleF rect, StringFormat sf)
        {
            Color halo = darkInk ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(165, 0, 0, 0);
            using (SolidBrush hb = new SolidBrush(halo))
                g.DrawString(text, font, hb, new RectangleF(rect.X, rect.Y + 0.9f, rect.Width, rect.Height), sf);
            using (SolidBrush br = new SolidBrush(color))
                g.DrawString(text, font, br, rect, sf);
        }

        private void DrawBarItems(Graphics g, int topY, int barH, int startX, int endX, bool leftDarkInk, bool rightDarkInk)
        {
            Color lMain = leftDarkInk ? Color.FromArgb(18, 22, 32) : Color.White;
            Color lMuted = leftDarkInk ? Color.FromArgb(40, 46, 58) : Color.FromArgb(238, 242, 250);
            Color rMain = rightDarkInk ? Color.FromArgb(18, 22, 32) : Color.White;
            Color rMuted = rightDarkInk ? Color.FromArgb(40, 46, 58) : Color.FromArgb(238, 242, 250);

            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                int x = startX;
                int itemH = barH - 8;
                int itemY = topY + 4;

                // Clean Apple-style menu emblem (click -> macOS Apple Menu dropdown!)
                _appleRect = new Rectangle(x, itemY, 32, itemH);
                DrawAppleEmblem(g, _appleRect.Left + 8, topY + (barH - 16) / 2, lMain);
                x = _appleRect.Right + 3;

                // Antigravity AI logo right beside it (Alt+A)
                _aiRect = new Rectangle(x, itemY, 30, itemH);
                DrawAntigravityLogo(g, _aiRect.Left + 7, topY + (barH - 16) / 2, lMain);
                x = _aiRect.Right + 12;

                // Active App Name (click -> opens local Screen Time Spectrum!)
                int appW = Math.Min(164, (int)Math.Ceiling(g.MeasureString(_activeApp, _boldFont).Width));
                _appRect = new Rectangle(x - 4, itemY, appW + 10, itemH);
                DrawBarText(g, _activeApp, _boldFont, lMain, leftDarkInk, new RectangleF(x, topY, appW + 2, barH), csf);
                x += appW + 12;

                int fW = (int)Math.Ceiling(g.MeasureString("File", _regFont).Width) + 16;
                _fileRect = new Rectangle(x, itemY, fW, itemH);
                DrawBarText(g, "File", _regFont, lMuted, leftDarkInk, new RectangleF(_fileRect.Left + 8, topY, fW, barH), csf);
                x = _fileRect.Right + 3;

                int wW = (int)Math.Ceiling(g.MeasureString("Window", _regFont).Width) + 16;
                _windowRect = new Rectangle(x, itemY, wW, itemH);
                DrawBarText(g, "Window", _regFont, lMuted, leftDarkInk, new RectangleF(_windowRect.Left + 8, topY, wW, barH), csf);

                // --- Right status icons (authentic macOS order: Stats, Search, Wi-Fi, Battery, Control Center, Clock) ---
                int rx = endX;
                int clkW = (int)Math.Ceiling(g.MeasureString(_clockText, _boldFont).Width) + 18;
                _clockRect = new Rectangle(rx - clkW, itemY, clkW, itemH);
                DrawBarText(g, _clockText, _boldFont, rMain, rightDarkInk, new RectangleF(_clockRect.Left + 9, topY, clkW, barH), csf);
                rx = _clockRect.Left - 6;

                _ccRect = new Rectangle(rx - 32, itemY, 32, itemH);
                DrawControlCenterIcon(g, _ccRect.Left + 7, topY + (barH - 16) / 2, rMain, rightDarkInk);
                rx = _ccRect.Left - 5;

                if (_batteryPct >= 0)
                {
                    string pct = _batteryPct + "%";
                    int batW = (int)Math.Ceiling(g.MeasureString(pct, _smallFont).Width) + 38;
                    _batteryRect = new Rectangle(rx - batW, itemY, batW, itemH);
                    DrawBatteryIcon(g, _batteryRect.Left + 7, topY + (barH - 12) / 2, _batteryPct, _batteryCharging, rMain);
                    DrawBarText(g, pct, _smallFont, rMuted, rightDarkInk, new RectangleF(_batteryRect.Left + 34, topY, batW - 32, barH), csf);
                    rx = _batteryRect.Left - 5;
                }
                else _batteryRect = Rectangle.Empty;

                _wifiRect = new Rectangle(rx - 32, itemY, 32, itemH);
                DrawWifiIcon(g, _wifiRect.Left + 8, topY + (barH - 16) / 2, _netUp, rMain);
                rx = _wifiRect.Left - 5;

                _searchRect = new Rectangle(rx - 32, itemY, 32, itemH);
                DrawSearchIcon(g, _searchRect.Left + 9, topY + (barH - 14) / 2, rMain);
                rx = _searchRect.Left - 8;

                if (_showStats)
                {
                    string st = string.Format("CPU {0}%  RAM {1}%", _cpuPct, _ramPct);
                    int stW = (int)Math.Ceiling(g.MeasureString(st, _smallFont).Width) + 18;
                    _statsRect = new Rectangle(rx - stW, topY + 5, stW, barH - 10);
                    using (GraphicsPath sp = Native.RoundedRect(_statsRect, 9))
                    using (SolidBrush sbg = new SolidBrush(rightDarkInk ? Color.FromArgb(24, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255)))
                        g.FillPath(sbg, sp);
                    DrawBarText(g, st, _smallFont, rMuted, rightDarkInk, new RectangleF(_statsRect.Left + 9, topY, stW, barH), csf);
                }
                else _statsRect = Rectangle.Empty;
            }
        }

        private static void DrawHoverPill(Graphics g, Rectangle r, Color col)
        {
            // Intentionally no gray hover box so the Menu Bar stays clean & minimal.
        }

        // Clean geometric macOS-style menu emblem (sleek rounded 4-pane prism)
        private static void DrawAppleEmblem(Graphics g, int x, int y, Color col)
        {
            using (SolidBrush br = new SolidBrush(col))
            {
                float s = 7f, gap = 1.8f;
                using (GraphicsPath p1 = Native.RoundedRect(new RectangleF(x, y, s, s), 1.7f)) g.FillPath(br, p1);
                using (GraphicsPath p2 = Native.RoundedRect(new RectangleF(x + s + gap, y, s, s), 1.7f)) g.FillPath(br, p2);
                using (GraphicsPath p3 = Native.RoundedRect(new RectangleF(x, y + s + gap, s, s), 1.7f)) g.FillPath(br, p3);
                using (GraphicsPath p4 = Native.RoundedRect(new RectangleF(x + s + gap, y + s + gap, s, s), 1.7f)) g.FillPath(br, p4);
            }
        }

        private static void DrawAntigravityLogo(Graphics g, int x, int y, Color col)
        {
            using (GraphicsPath arch = new GraphicsPath())
            {
                arch.AddBezier(new PointF(x + 1.5f, y + 15.5f), new PointF(x + 5.6f, y + 0.8f), new PointF(x + 11.4f, y + 0.8f), new PointF(x + 15.5f, y + 15.5f));
                arch.AddBezier(new PointF(x + 15.5f, y + 15.5f), new PointF(x + 11.2f, y + 10.2f), new PointF(x + 5.8f, y + 10.2f), new PointF(x + 1.5f, y + 15.5f));
                arch.CloseFigure();
                using (SolidBrush br = new SolidBrush(col)) g.FillPath(br, arch);
            }
        }

        private static void DrawSearchIcon(Graphics g, int x, int y, Color col)
        {
            using (Pen pen = new Pen(col, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, x, y, 10f, 10f);
                g.DrawLine(pen, x + 8.8f, y + 8.8f, x + 13.5f, y + 13.5f);
            }
        }

        private static void DrawControlCenterIcon(Graphics g, int x, int y, Color col, bool isLight)
        {
            using (Pen pen = new Pen(col, 1.4f))
            using (SolidBrush br = new SolidBrush(col))
            {
                using (GraphicsPath p1 = Native.RoundedRect(new RectangleF(x, y, 18f, 6.8f), 3.4f)) g.FillPath(br, p1);
                using (SolidBrush cut = new SolidBrush(isLight ? Color.FromArgb(244, 246, 252) : Color.FromArgb(22, 24, 34)))
                    g.FillEllipse(cut, x + 12f, y + 1.1f, 4.6f, 4.6f);
                using (GraphicsPath p2 = Native.RoundedRect(new RectangleF(x, y + 9f, 18f, 6.8f), 3.4f)) g.DrawPath(pen, p2);
                g.FillEllipse(br, x + 1.6f, y + 10.3f, 4.2f, 4.2f);
            }
        }

        private static void DrawWifiIcon(Graphics g, int x, int y, bool online, Color col)
        {
            Color c = online ? col : Color.FromArgb(95, col);
            using (Pen pen = new Pen(c, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(pen, x, y, 16, 16, 225, 90);
                g.DrawArc(pen, x + 3.5f, y + 3.5f, 9, 9, 225, 90);
            }
            using (SolidBrush br = new SolidBrush(c)) g.FillEllipse(br, x + 6.4f, y + 12f, 3.2f, 3.2f);
        }

        private static void DrawBatteryIcon(Graphics g, int x, int y, int pct, bool charging, Color col)
        {
            using (GraphicsPath shell = Native.RoundedRect(new RectangleF(x, y, 22, 12), 3f))
            using (Pen pen = new Pen(Color.FromArgb(190, col), 1.3f)) g.DrawPath(pen, shell);
            using (SolidBrush cap = new SolidBrush(Color.FromArgb(190, col))) g.FillRectangle(cap, x + 23, y + 3.5f, 2, 5);
            int fw = Math.Max(1, (int)Math.Round(18 * Math.Min(100, Math.Max(0, pct)) / 100.0));
            Color fc = charging ? Color.FromArgb(52, 199, 89) : (pct <= 20 ? Color.FromArgb(248, 113, 113) : col);
            using (SolidBrush fill = new SolidBrush(fc)) g.FillRectangle(fill, x + 2, y + 2, fw, 8);
        }

        internal static void DrawOsdIcon(Graphics g, float cx, float cy, bool isBrightness, bool muted, Color col)
        {
            using (Pen p = new Pen(col, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (SolidBrush br = new SolidBrush(col))
            {
                if (isBrightness)
                {
                    g.FillEllipse(br, cx - 3.3f, cy - 3.3f, 6.6f, 6.6f);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4.0;
                        g.DrawLine(p, cx + (float)Math.Cos(a) * 5.2f, cy + (float)Math.Sin(a) * 5.2f, cx + (float)Math.Cos(a) * 7.4f, cy + (float)Math.Sin(a) * 7.4f);
                    }
                }
                else
                {
                    g.FillPolygon(br, new[] { new PointF(cx - 6.5f, cy - 2.3f), new PointF(cx - 3.2f, cy - 2.3f), new PointF(cx + 0.6f, cy - 5.6f), new PointF(cx + 0.6f, cy + 5.6f), new PointF(cx - 3.2f, cy + 2.3f), new PointF(cx - 6.5f, cy + 2.3f) });
                    if (muted) { g.DrawLine(p, cx + 3f, cy - 2.5f, cx + 7f, cy + 2.5f); g.DrawLine(p, cx + 7f, cy - 2.5f, cx + 3f, cy + 2.5f); }
                    else { g.DrawArc(p, cx + 0.5f, cy - 3.5f, 5f, 7f, -55, 110); g.DrawArc(p, cx + 2f, cy - 5.5f, 6.5f, 11f, -55, 110); }
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            if (h != _hoverHit) { _hoverHit = h; Cursor = h > 0 ? Cursors.Hand : Cursors.Default; }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverHit != 0) { _hoverHit = 0; Cursor = Cursors.Default; }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int h = HitTest(e.Location);
            if (h == 1 && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right))
            {
                long mb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
                _aboutItem.Text = string.Format("Tentang PC Ini (UnoVoid: {0} MB)", mb);
                _appleMenu.Show(this, new Point(_appleRect.Left, CurrentHeight + 2));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (h == 2) Native.OpenUri("explorer.exe");
            else if (h == 3) _windowMenu.Show(this, new Point(_windowRect.Left, CurrentHeight + 2));
            else if (h == 4) { if (_onToggleSpotlight != null) _onToggleSpotlight(); }
            else if (h == 5) OpenWifiPopup();
            else if (h == 6) OpenControlCenter();
            else if (h == 7) Native.OpenUri("ms-settings:powersleep");
            else if (h == 8) OpenCalendar();
            else if (h == 9) Native.OpenUri("taskmgr.exe");
            else if (h == 10) { if (_onLaunchAi != null) _onLaunchAi(); }
            else if (h == 11) OpenScreenTimePopup();
        }

        private int HitTest(Point pt)
        {
            if (_appleRect.Contains(pt)) return 1;
            if (_aiRect.Contains(pt)) return 10;
            if (!_appRect.IsEmpty && _appRect.Contains(pt)) return 11;
            if (_fileRect.Contains(pt)) return 2;
            if (_windowRect.Contains(pt)) return 3;
            if (_searchRect.Contains(pt)) return 4;
            if (_wifiRect.Contains(pt)) return 5;
            if (_ccRect.Contains(pt)) return 6;
            if (!_batteryRect.IsEmpty && _batteryRect.Contains(pt)) return 7;
            if (_clockRect.Contains(pt)) return 8;
            if (!_statsRect.IsEmpty && _statsRect.Contains(pt)) return 9;
            return 0;
        }

        public static ContextMenuStrip CreateStyledMenu()
        {
            return new ContextMenuStrip
            {
                Renderer = new MacMenuRenderer(),
                ShowImageMargin = false,
                Font = ShellFonts.Create(12.5f),
                ForeColor = Color.White,
                BackColor = Color.FromArgb(24, 26, 36)
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterAppBar();
                _statusTimer.Stop(); _statusTimer.Dispose();
                _autoHideTimer.Stop(); _autoHideTimer.Dispose();
                _slideTimer.Stop(); _slideTimer.Dispose();
                _sysAudio.Dispose();
                _boldFont.Dispose(); _regFont.Dispose(); _smallFont.Dispose();
                if (_barBuffer != null) _barBuffer.Dispose();
                for (int i = 0; i < _glassCache.Length; i++) if (_glassCache[i] != null) { _glassCache[i].Dispose(); _glassCache[i] = null; }
                _appleMenu.Dispose(); _windowMenu.Dispose();
                if (_appDrawer != null) _appDrawer.Dispose();
                if (_wifiPopup != null) _wifiPopup.Dispose();
                if (_controlCenter != null) _controlCenter.Dispose();
                if (_calendarPopup != null) _calendarPopup.Dispose();
                if (_projectPopup != null) _projectPopup.Dispose();
                if (_screenTimePopup != null) _screenTimePopup.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class MacMenuRenderer : ToolStripProfessionalRenderer
        {
            public MacMenuRenderer() : base(new DarkTable()) { }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Selected ? Color.White : Color.FromArgb(232, 238, 248);
                base.OnRenderItemText(e);
            }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected) return;
                Rectangle r = new Rectangle(5, 1, e.Item.Width - 10, e.Item.Height - 2);
                using (GraphicsPath p = Native.RoundedRect(r, 6))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(0, 122, 255)))
                    e.Graphics.FillPath(br, p);
            }
        }

        private sealed class DarkTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Color.FromArgb(24, 26, 36); } }
            public override Color MenuBorder { get { return Color.FromArgb(56, 62, 82); } }
            public override Color SeparatorDark { get { return Color.FromArgb(46, 52, 68); } }
            public override Color SeparatorLight { get { return Color.FromArgb(46, 52, 68); } }
            public override Color ImageMarginGradientBegin { get { return Color.FromArgb(24, 26, 36); } }
            public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(24, 26, 36); } }
            public override Color ImageMarginGradientEnd { get { return Color.FromArgb(24, 26, 36); } }
        }
    }
}
