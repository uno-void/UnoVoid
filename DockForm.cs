using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Sequoia / Tahoe Dock: 60FPS cosine zoom, HD squircle icons, true Liquid Glass lens, full Drag & Drop, and Stay AppBar space reservation.
    internal sealed class DockForm : Form
    {
        private sealed class DockSlot
        {
            public AppItem Item;
            public bool IsDynamicRunning;
            public IntPtr RunningHwnd;
            public int Section; // 0=Pinned, 1=Running Unpinned, 2=Trash
        }

        private const float PillPad = 16f;
        private const float MagnifyRadius = 148f;
        private int CrossAxisCanvas { get { return Math.Max(198, (int)Math.Ceiling(_baseIconSize * _zoomScale) + 68); } }

        private string _position = "Bottom";
        private bool _fullWidth;
        private string _theme = "Liquid Glass";
        private int _opacity = 72;
        private float _baseIconSize = 48f;
        private float _zoomScale = 1.48f;
        private float _iconGap = 8f;
        private float _cornerRadius = 20f;
        private float _edgeMargin = 8f;
        private bool _showTooltips = true;
        private bool _showRunningDots = true;
        private string _hideMode = "Stay";
        private bool _hideWinTaskbar = true;
        private bool _fullscreenHidden;

        private float PillThickness { get { return _baseIconSize + 24f; } }
        private bool IsVertical { get { return _position == "Left" || _position == "Right"; } }

        private readonly List<AppItem> _items;
        private readonly List<DockSlot> _slots = new List<DockSlot>();
        private readonly Dictionary<string, Bitmap> _dynamicIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _runningProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<Native.OpenWindowInfo> _openWindows = new List<Native.OpenWindowInfo>();

        private float[] _scales = new float[0];
        private float[] _bounces = new float[0];
        private RectangleF[] _iconRects = new RectangleF[0];
        private int _hoverIndex = -1;
        private float _hoverLightPos = -1f;
        private float _hoverLightAlpha;

        private float _slideOffset;
        private bool _revealAutoHide = true;
        private int _hideGraceTicks;
        private Rectangle _pillScreenRect;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastSec;

        private bool _fileDragActive;
        private int _dragHoverIdx = -1;
        private double _dragHoverStartSec;
        private bool _dragHoverFocused;
        private int _pressSlotIdx = -1;
        private Point _pressPt;
        private bool _reordering;

        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly System.Windows.Forms.Timer _watchTimer;
        private readonly System.Windows.Forms.Timer _procTimer;
        private readonly System.Windows.Forms.Timer _auraTimer;
        private readonly SystemAudioBrightness _auraMeter = new SystemAudioBrightness();
        private bool _enableAudioAura = true;
        private float _auraLevel;
        private float _lastDrawnAuraLevel = -1f;
        private float _auraPhase;
        private double _auraLastSec;
        private int _auraSilentTicks;
        private Bitmap _auraGlowSprite;
        private int _procBusy;
        private readonly DockAppBarHost _appBar = new DockAppBarHost();
        private WindowListPopup _windowListPopup;
        private Font _tipFont = ShellFonts.Create(12f, true);

        public void ReloadFonts()
        {
            if (_tipFont != null) _tipFont.Dispose();
            _tipFont = ShellFonts.Create(12f, true);
            if (Visible && IsHandleCreated) RenderDock();
        }
        private readonly ContextMenuStrip _menu;

        private readonly Action _onSpotlight;
        private readonly Action _onLaunchpad;
        private readonly Action _onSettings;
        private readonly Action _onExit;

        private readonly LayeredSurface _surface = new LayeredSurface();
        private Rectangle _lastLayeredBounds;
        private Bitmap _glassCache;
        private Rectangle _glassRect;
        private float _glassRadius = -1f;
        private int _glassVer = -1;

        public List<AppItem> Items { get { return _items; } }

        public DockForm(List<AppItem> items, Action onSpotlight, Action onLaunchpad, Action onSettings, Action onExit)
        {
            _items = items;
            _onSpotlight = onSpotlight;
            _onLaunchpad = onLaunchpad;
            _onSettings = onSettings;
            _onExit = onExit;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AllowDrop = true;

            RebuildSlots();
            _menu = MenuBarForm.CreateStyledMenu();

            _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _animTimer.Tick += delegate { StepAnimation(); };

            _watchTimer = new System.Windows.Forms.Timer { Interval = 110 };
            _watchTimer.Tick += delegate { CheckAutoHideEdge(); };
            _watchTimer.Start();

            _procTimer = new System.Windows.Forms.Timer { Interval = 2800 };
            _procTimer.Tick += delegate { RefreshRunningProcesses(); };
            _procTimer.Start();

            _auraTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _auraTimer.Tick += delegate { StepAudioAura(); };
            _auraTimer.Start();

            RefreshRunningProcesses();
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE; return cp; }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SyncDockAppBar();
            RenderDock();
        }

        public void ApplySettings(ShellSettings s)
        {
            _position = (s.DockPosition == "Left" || s.DockPosition == "Right") ? s.DockPosition : "Bottom";
            _fullWidth = s.DockFullWidth;
            _theme = ShellSettings.NormalizeTheme(s.Theme);
            _opacity = Math.Max(40, Math.Min(96, s.DockOpacity));
            _baseIconSize = Math.Max(32, Math.Min(76, s.DockIconSize));
            _zoomScale = Math.Max(1.0f, Math.Min(1.75f, s.DockZoomScale));
            _iconGap = Math.Max(4, Math.Min(16, s.DockIconGap));
            _cornerRadius = Math.Max(8, Math.Min(28, s.DockCornerRadius));
            _edgeMargin = Math.Max(2, Math.Min(20, s.DockMargin));
            _showTooltips = s.ShowDockTooltips;
            _showRunningDots = s.ShowRunningDots;
            _enableAudioAura = s.EnableAudioAura;
            if (!_enableAudioAura) { _auraLevel = 0f; _auraTimer.Stop(); }
            else if (!_auraTimer.Enabled) { _auraTimer.Interval = 500; _auraTimer.Start(); }
            _hideMode = s.DockHideMode ?? "Stay";
            _hideWinTaskbar = s.HideWindowsTaskbar;
            if (_hideMode == "Stay") { _revealAutoHide = true; _slideOffset = 0f; }
            else if (_hideMode == "Intelligent") _revealAutoHide = true;
            SyncDockAppBar();
            if (Visible && IsHandleCreated) RenderDock();
        }

        private void SyncDockAppBar()
        {
            if (_hideMode == "Stay" && !_fullscreenHidden && Visible)
            {
                int visualInset = (int)Math.Ceiling(PillThickness + _edgeMargin);
                Native.DockVisualInsetBottom = _position == "Bottom" ? visualInset : 0;
                Native.DockVisualInsetLeft = _position == "Left" ? visualInset : 0;
                Native.DockVisualInsetRight = _position == "Right" ? visualInset : 0;

                int needed = visualInset + 4;
                int existingTb = _hideWinTaskbar ? Native.GetTaskbarReservedEdge(_position, Screen.PrimaryScreen.Bounds) : 0;
                int extra = needed - existingTb;
                if (extra > 0) _appBar.Reserve(_position, extra);
                else _appBar.Release();
            }
            else
            {
                Native.DockVisualInsetBottom = 0;
                Native.DockVisualInsetLeft = 0;
                Native.DockVisualInsetRight = 0;
                _appBar.Release();
            }
        }

        public void UnregisterAppBar()
        {
            Native.DockVisualInsetBottom = 0;
            Native.DockVisualInsetLeft = 0;
            Native.DockVisualInsetRight = 0;
            _appBar.Release();
        }

        public void SetFullscreenHidden(bool hidden)
        {
            _fullscreenHidden = hidden;
            if (hidden) { if (Visible) Hide(); }
            else if (!Visible) { Show(); TopMost = true; RenderDock(); }
        }

        public void RefreshWallpaper()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            _glassVer = -1;
            RenderDock();
        }

        public void OnDisplayChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _lastLayeredBounds = Rectangle.Empty;
            SyncDockAppBar();
            if (Visible) RenderDock();
        }

        public void AddItem(AppItem item)
        {
            if (item == null) return;
            int idx = (_items.Count > 0 && _items[_items.Count - 1].IsSpecial && _items[_items.Count - 1].SpecialKind == "Trash")
                ? _items.Count - 1 : _items.Count;
            _items.Insert(idx, item);
            NotifyItemsChanged();
        }

        public void NotifyItemsChanged()
        {
            AppCatalog.SaveDockItems(_items);
            RebuildSlots();
            _hoverIndex = -1;
            if (IsHandleCreated && Visible) RenderDock();
        }

        public void PinNewApp()
        {
            using (OpenFileDialog dlg = new OpenFileDialog { Title = "Pilih aplikasi (.exe) untuk ditambahkan ke Dock", Filter = "Aplikasi (*.exe)|*.exe" })
            {
                if (dlg.ShowDialog() == DialogResult.OK && File.Exists(dlg.FileName))
                {
                    string name = Path.GetFileNameWithoutExtension(dlg.FileName);
                    if (name.Length > 0) name = char.ToUpper(name[0]) + name.Substring(1);
                    AddItem(AppCatalog.MakeApp(name, dlg.FileName, ""));
                }
            }
        }

        public void ResetToDefaultItems()
        {
            foreach (AppItem it in _items) if (it.IconBitmap != null) it.IconBitmap.Dispose();
            _items.Clear();
            try { string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dock.txt"); if (File.Exists(cfg)) File.Delete(cfg); } catch { }
            _items.AddRange(AppCatalog.LoadDockItems());
            RebuildSlots();
            if (IsHandleCreated && Visible) RenderDock();
        }

        private void RebuildSlots()
        {
            _slots.Clear();
            HashSet<string> pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AppItem trash = null;
            foreach (AppItem it in _items)
            {
                if (it.IsSpecial && it.SpecialKind == "Trash") { trash = it; continue; }
                if (!string.IsNullOrEmpty(it.ProcessName)) pinned.Add(it.ProcessName);
                _slots.Add(new DockSlot { Item = it, Section = 0 });
            }

            HashSet<string> addedDyn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int dynCount = 0;
            foreach (Native.OpenWindowInfo w in _openWindows)
            {
                if (dynCount >= 6) break;
                if (string.IsNullOrEmpty(w.ProcessName) || pinned.Contains(w.ProcessName) || addedDyn.Contains(w.ProcessName)) continue;
                if (string.Equals(w.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.ProcessName, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.ProcessName, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.ProcessName, "SearchHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.ProcessName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.ProcessName, "LockApp", StringComparison.OrdinalIgnoreCase))
                    continue;
                addedDyn.Add(w.ProcessName);
                Bitmap bmp;
                if (!_dynamicIcons.TryGetValue(w.ProcessName, out bmp))
                {
                    bmp = AppCatalog.LoadAppIcon(w.ExePath, w.ProcessName, 128, w.Aumid);
                    _dynamicIcons[w.ProcessName] = bmp;
                }
                string label = string.Equals(w.ProcessName, "SystemSettings", StringComparison.OrdinalIgnoreCase) ? "Pengaturan"
                    : (string.Equals(w.ProcessName, "CalculatorApp", StringComparison.OrdinalIgnoreCase) ? "Calculator"
                    : (string.Equals(w.ProcessName, "WinStore.App", StringComparison.OrdinalIgnoreCase) ? "Microsoft Store"
                    : (w.ProcessName.Length > 0 ? char.ToUpper(w.ProcessName[0]) + w.ProcessName.Substring(1) : w.Title)));
                _slots.Add(new DockSlot
                {
                    Item = new AppItem { Name = label, TargetPath = w.ExePath, ProcessName = w.ProcessName, IconBitmap = bmp },
                    IsDynamicRunning = true, RunningHwnd = w.Hwnd, Section = 1
                });
                dynCount++;
            }

            List<string> stale = new List<string>();
            foreach (string k in _dynamicIcons.Keys) if (!addedDyn.Contains(k)) stale.Add(k);
            foreach (string k in stale) { if (_dynamicIcons[k] != null) _dynamicIcons[k].Dispose(); _dynamicIcons.Remove(k); }

            if (trash != null) _slots.Add(new DockSlot { Item = trash, Section = 2 });

            if (_scales.Length != _slots.Count)
            {
                _scales = new float[_slots.Count]; _bounces = new float[_slots.Count]; _iconRects = new RectangleF[_slots.Count];
                for (int i = 0; i < _scales.Length; i++) _scales[i] = 1f;
            }
        }

        private void RefreshRunningProcesses()
        {
            if (!Visible || _animTimer.Enabled || SmartNotchForm.IsAnimating || Interlocked.CompareExchange(ref _procBusy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    List<Native.OpenWindowInfo> wins = Native.GetOpenAppWindows();
                    HashSet<string> next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Native.OpenWindowInfo w in wins) if (!string.IsNullOrEmpty(w.ProcessName)) next.Add(w.ProcessName);
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)delegate
                        {
                            bool wpChanged = _theme == "Liquid Glass" && LiquidGlassEngine.WallpaperVersion != _glassVer;
                            bool changed = !next.SetEquals(_runningProcs) || wins.Count != _openWindows.Count;
                            _openWindows = wins;
                            _runningProcs.Clear();
                            foreach (string n in next) _runningProcs.Add(n);
                            if (changed) RebuildSlots();
                            if ((changed || wpChanged) && IsHandleCreated && Visible) RenderDock();
                        });
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _procBusy, 0); }
            });
        }

        internal static float ComputeZoomScale(float dist, float radius, float maxZoom)
        {
            if (dist >= radius || radius <= 0.1f) return 1f;
            return 1f + (float)(0.5 * (1.0 + Math.Cos(Math.PI * dist / radius))) * (maxZoom - 1f);
        }

        private void StartAnimation()
        {
            if (!_animTimer.Enabled && Visible && !_fullscreenHidden) { _lastSec = _clock.Elapsed.TotalSeconds; _animTimer.Start(); }
        }

        private Bitmap EnsureAuraGlowSprite()
        {
            if (_auraGlowSprite != null) return _auraGlowSprite;
            Bitmap bmp = new Bitmap(128, 48, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath egp = new GraphicsPath())
                {
                    egp.AddEllipse(0, -48, 128, 96);
                    using (PathGradientBrush pgb = new PathGradientBrush(egp))
                    {
                        pgb.CenterPoint = new PointF(64f, 0f);
                        pgb.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.48f, 1f },
                            Colors = new[]
                            {
                                Color.FromArgb(0, 96, 184, 255),
                                Color.FromArgb(42, 138, 136, 255),
                                Color.FromArgb(90, 110, 200, 255)
                            }
                        };
                        g.FillPath(pgb, egp);
                    }
                }
            }
            _auraGlowSprite = bmp;
            return _auraGlowSprite;
        }

        private void StepAudioAura()
        {
            if (SmartNotchForm.IsAnimating) return;
            if (!_enableAudioAura || !Visible || _fullscreenHidden || _slideOffset > 0.35f)
            {
                if (_auraLevel > 0.005f) { _auraLevel = 0f; _lastDrawnAuraLevel = -1f; if (Visible) RenderDock(); }
                if (_auraGlowSprite != null) { _auraGlowSprite.Dispose(); _auraGlowSprite = null; }
                if (_auraTimer.Interval != 500) _auraTimer.Interval = 500;
                return;
            }
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.06, Math.Max(0.012, now - _auraLastSec));
            _auraLastSec = now;

            float raw = _auraMeter.GetMasterPeakLevel();
            float target = raw > 0.012f ? Math.Min(1f, (float)Math.Pow(raw, 0.58) * 1.18f) : 0f;
            if (target > 0.02f)
            {
                _auraSilentTicks = 0;
                if (_auraTimer.Interval != 33) _auraTimer.Interval = 33;
                float k = target > _auraLevel ? (1f - (float)Math.Exp(-11.0 * dt)) : (1f - (float)Math.Exp(-4.5 * dt));
                _auraLevel += (target - _auraLevel) * k;
                _auraPhase += dt * (1.25f + _auraLevel * 0.95f);
                if (!_animTimer.Enabled && Math.Abs(_auraLevel - _lastDrawnAuraLevel) >= 0.008f) RenderDock();
            }
            else if (_auraLevel > 0.006f)
            {
                if (_auraTimer.Interval != 33) _auraTimer.Interval = 33;
                _auraLevel *= (float)Math.Exp(-4.8 * dt);
                _auraPhase += dt * 0.8f;
                if (_auraLevel <= 0.006f) { _auraLevel = 0f; _lastDrawnAuraLevel = -1f; }
                if (!_animTimer.Enabled) RenderDock();
            }
            else if (++_auraSilentTicks > 15)
            {
                if (_auraTimer.Interval != 450) _auraTimer.Interval = 450;
                if (_auraGlowSprite != null) { _auraGlowSprite.Dispose(); _auraGlowSprite = null; }
                if (!_animTimer.Enabled) _surface.Release();
            }
        }

        private void CheckAutoHideEdge()
        {
            bool dyn = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            if (!dyn || !IsHandleCreated || !Visible || _fullscreenHidden) return;
            Native.POINT pt;
            if (!Native.GetCursorPos(out pt)) return;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            bool near = _position == "Left" ? pt.X <= scr.Left + 6 : (_position == "Right" ? pt.X >= scr.Right - 6 : pt.Y >= scr.Bottom - 6);
            bool inside = _slideOffset < 0.5f && pt.X >= Left && pt.X <= Right && pt.Y >= Top && pt.Y <= Bottom;
            bool want = _hideMode == "Intelligent"
                ? (!Native.IsForegroundHalfOrFullscreen() || near || inside || _menu.Visible || _fileDragActive || _reordering)
                : (near || inside || _menu.Visible || _fileDragActive || _reordering);

            if (want) { _hideGraceTicks = 0; if (!_revealAutoHide) { _revealAutoHide = true; StartAnimation(); } }
            else if (_revealAutoHide && ++_hideGraceTicks >= 2) { _hideGraceTicks = 0; _revealAutoHide = false; StartAnimation(); }
        }

        private void StepAnimation()
        {
            if (!Visible || _fullscreenHidden) { _animTimer.Stop(); return; }
            bool dyn = (_hideMode == "Auto-hide" || _hideMode == "Intelligent");
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.04, Math.Max(0.006, now - _lastSec));
            _lastSec = now;
            float zSmooth = 1f - (float)Math.Exp(-19.0 * dt);
            float sSmooth = 1f - (float)Math.Exp(-14.5 * dt);

            Native.POINT sp; Native.GetCursorPos(out sp);
            Point local = new Point(sp.X - Left, sp.Y - Top);
            bool inBand = _position == "Left" ? (local.Y >= 0 && local.Y <= Height && local.X >= 0 && local.X <= (int)PillThickness + 52)
                : (_position == "Right" ? (local.Y >= 0 && local.Y <= Height && local.X >= Width - (int)PillThickness - 52 && local.X <= Width)
                    : (local.X >= 0 && local.X <= Width && local.Y >= Height - (int)PillThickness - 52 && local.Y <= Height));

            if (dyn && (inBand || _fileDragActive || _reordering)) _revealAutoHide = true;
            float targetSlide = (dyn && !_revealAutoHide && !_menu.Visible && !_fileDragActive && !_reordering) ? 1f : 0f;
            _slideOffset += (targetSlide - _slideOffset) * sSmooth;
            if (Math.Abs(targetSlide - _slideOffset) < 0.004f) _slideOffset = targetSlide;

            bool moving = Math.Abs(targetSlide - _slideOffset) > 0.003f;
            _hoverIndex = -1;

            float targetLightAlpha = (inBand && _slideOffset < 0.25f) ? 1f : 0f;
            if (inBand && _slideOffset < 0.25f)
            {
                float axisPos = IsVertical ? local.Y : local.X;
                _hoverLightPos = _hoverLightPos < 0f ? axisPos : (_hoverLightPos + (axisPos - _hoverLightPos) * zSmooth);
            }
            _hoverLightAlpha += (targetLightAlpha - _hoverLightAlpha) * zSmooth;
            if (Math.Abs(targetLightAlpha - _hoverLightAlpha) < 0.01f) _hoverLightAlpha = targetLightAlpha;
            else moving = true;

            for (int i = 0; i < _slots.Count; i++)
            {
                float targetScale = 1f;
                if (inBand && _slideOffset < 0.25f)
                {
                    float center = IsVertical ? (_iconRects[i].Top + _iconRects[i].Height / 2f) : (_iconRects[i].Left + _iconRects[i].Width / 2f);
                    targetScale = ComputeZoomScale(Math.Abs((IsVertical ? local.Y : local.X) - center), MagnifyRadius, _zoomScale);
                    if (_iconRects[i].Contains(local)) _hoverIndex = i;
                }
                _scales[i] += (targetScale - _scales[i]) * zSmooth;
                if (Math.Abs(targetScale - _scales[i]) < 0.003f) _scales[i] = targetScale;
                else moving = true;

                if (_bounces[i] > 0.008f) { _bounces[i] = Math.Max(0f, _bounces[i] - dt * 1.9f); moving = true; }
                else _bounces[i] = 0f;
            }

            RenderDock();
            if (!moving && !inBand && !_fileDragActive && !_reordering)
            {
                _animTimer.Stop();
                if (_auraLevel <= 0.006f) _surface.Release();
            }
        }

        private void RenderDock()
        {
            if (!IsHandleCreated || _slots.Count == 0) return;

            const float SepSpace = 16f;
            int seps = 0;
            for (int i = 1; i < _slots.Count; i++) if (_slots[i].Section != _slots[i - 1].Section) seps++;

            Rectangle scr = Screen.PrimaryScreen.Bounds;
            float scrMain = IsVertical ? scr.Height : scr.Width;
            float contentMain = seps * SepSpace;
            for (int i = 0; i < _slots.Count; i++) { contentMain += _baseIconSize * _scales[i]; if (i < _slots.Count - 1) contentMain += _iconGap; }

            float pillMain = _fullWidth
                ? Math.Max(contentMain + PillPad * 2f, scrMain - _edgeMargin * 2f)
                : (contentMain + PillPad * 2f);
            int canvasMain = _fullWidth ? (int)Math.Ceiling(Math.Max(scrMain, pillMain + _edgeMargin * 2f)) : Math.Max(260, (int)Math.Ceiling(pillMain) + 80);
            int canvasW = IsVertical ? CrossAxisCanvas : canvasMain;
            int canvasH = IsVertical ? canvasMain : CrossAxisCanvas;

            if (!_surface.EnsureSize(canvasW, canvasH)) return;
            _lastDrawnAuraLevel = _auraLevel;

            int hidePx = (int)(_slideOffset * (PillThickness + _edgeMargin + 10));
            int posX, posY;
            RectangleF pillRect;
            if (_position == "Left")
            {
                posX = scr.Left - hidePx; posY = scr.Top + (scr.Height - canvasH) / 2;
                pillRect = new RectangleF(_edgeMargin, (canvasH - pillMain) / 2f, PillThickness, pillMain);
            }
            else if (_position == "Right")
            {
                posX = scr.Right - canvasW + hidePx; posY = scr.Top + (scr.Height - canvasH) / 2;
                pillRect = new RectangleF(canvasW - PillThickness - _edgeMargin, (canvasH - pillMain) / 2f, PillThickness, pillMain);
            }
            else
            {
                posX = scr.Left + (scr.Width - canvasW) / 2; posY = scr.Bottom - canvasH + hidePx;
                pillRect = new RectangleF((canvasW - pillMain) / 2f, canvasH - PillThickness - _edgeMargin, pillMain, PillThickness);
            }
            _pillScreenRect = new Rectangle(posX + (int)pillRect.X, posY + (int)pillRect.Y, (int)pillRect.Width, (int)pillRect.Height);

            float drawRadius = _cornerRadius;

            bool auraOnlyFrame = !_animTimer.Enabled && _auraLevel > 0.012f;
            using (Graphics g = Graphics.FromImage(_surface.Bitmap))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = auraOnlyFrame ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;

                // Soft layered macOS Dock drop shadow
                using (GraphicsPath sf1 = Native.RoundedRect(new RectangleF(pillRect.X - 4, pillRect.Y + 6, pillRect.Width + 8, pillRect.Height + 4), _cornerRadius + 3))
                using (SolidBrush sb1 = new SolidBrush(Color.FromArgb(42, 0, 0, 0))) g.FillPath(sb1, sf1);
                using (GraphicsPath sf2 = Native.RoundedRect(new RectangleF(pillRect.X - 1, pillRect.Y + 2, pillRect.Width + 2, pillRect.Height + 1), _cornerRadius + 1))
                using (SolidBrush sb2 = new SolidBrush(Color.FromArgb(58, 0, 0, 0))) g.FillPath(sb2, sf2);

                bool isLiquid = _theme == "Liquid Glass", isLight = _theme == "Light", isMidnight = _theme == "Midnight";
                bool drewRefracted = false;
                if (isLiquid && _slideOffset < 0.05f)
                {
                    int ver = LiquidGlassEngine.WallpaperVersion;
                    if (_glassCache == null || _glassRect != _pillScreenRect || Math.Abs(_glassRadius - drawRadius) > 0.2f || _glassVer != ver)
                    {
                        if (_glassCache != null) { _glassCache.Dispose(); _glassCache = null; }
                        _glassCache = LiquidGlassEngine.RenderRefractedPill(_pillScreenRect, drawRadius, 18f, 26f, 3.6f, Color.FromArgb(16, 22, 36), 0.05f);
                        _glassRect = _pillScreenRect; _glassRadius = drawRadius; _glassVer = ver;
                    }
                    if (_glassCache != null)
                    {
                        g.DrawImageUnscaled(_glassCache, (int)pillRect.X, (int)pillRect.Y);
                        // Cursor-reactive Liquid Glass specular caustic shimmer (glides smoothly along the glass rim at 60FPS)
                        if (_hoverLightAlpha > 0.02f && _hoverLightPos >= 0f && !IsVertical)
                        {
                            float span = Math.Min(260f, pillRect.Width * 0.42f);
                            float lx = Math.Max(pillRect.X + 8f, Math.Min(pillRect.Right - span - 8f, _hoverLightPos - span * 0.5f));
                            int aRim = (int)(168f * _hoverLightAlpha);
                            int aGlow = (int)(36f * _hoverLightAlpha);
                            using (GraphicsPath clipDock = Native.RoundedRect(pillRect, drawRadius))
                            {
                                GraphicsState st = g.Save();
                                g.SetClip(clipDock);
                                using (LinearGradientBrush sheen = new LinearGradientBrush(new RectangleF(lx, pillRect.Y, span, pillRect.Height * 0.48f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                                {
                                    sheen.InterpolationColors = new ColorBlend
                                    {
                                        Positions = new[] { 0f, 0.5f, 1f },
                                        Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(aGlow, 238, 248, 255), Color.FromArgb(0, 255, 255, 255) }
                                    };
                                    g.FillRectangle(sheen, lx, pillRect.Y, span, pillRect.Height * 0.45f);
                                }
                                using (LinearGradientBrush rimBr = new LinearGradientBrush(new RectangleF(lx, pillRect.Y, span, 4f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                                {
                                    rimBr.InterpolationColors = new ColorBlend
                                    {
                                        Positions = new[] { 0f, 0.5f, 1f },
                                        Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(aRim, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) }
                                    };
                                    using (Pen rpen = new Pen(rimBr, 1.8f))
                                        g.DrawLine(rpen, lx, pillRect.Y + 1.1f, lx + span, pillRect.Y + 1.1f);
                                }
                                g.Restore(st);
                            }
                        }
                        if (_fileDragActive)
                        {
                            using (GraphicsPath dp = Native.RoundedRect(pillRect, drawRadius))
                            using (Pen dpen = new Pen(Color.FromArgb(215, 0, 122, 255), 2f)) g.DrawPath(dpen, dp);
                        }
                        drewRefracted = true;
                    }
                }

                if (!drewRefracted)
                {
                    int alpha = (int)Math.Round(255.0 * _opacity / 100.0);
                    Color topC = isLight ? Color.FromArgb(Math.Min(245, alpha + 24), 248, 250, 254)
                        : (isMidnight ? Color.FromArgb(alpha, 22, 34, 64) : Color.FromArgb(Math.Min(242, alpha + 12), 26, 28, 36));
                    Color botC = isLight ? Color.FromArgb(Math.Min(250, alpha + 30), 226, 232, 244)
                        : (isMidnight ? Color.FromArgb(Math.Min(252, alpha + 18), 11, 18, 38) : Color.FromArgb(Math.Min(250, alpha + 20), 14, 15, 21));
                    Color rimC = isLight ? Color.FromArgb(165, 255, 255, 255) : (isMidnight ? Color.FromArgb(120, 130, 185, 255) : Color.FromArgb(85, 255, 255, 255));

                    using (GraphicsPath pp = Native.RoundedRect(pillRect, drawRadius))
                    using (LinearGradientBrush bg = new LinearGradientBrush(new PointF(pillRect.X, pillRect.Y), new PointF(pillRect.X, pillRect.Bottom), topC, botC))
                    using (Pen outer = new Pen(_fileDragActive ? Color.FromArgb(215, 0, 122, 255) : Color.FromArgb(isLight ? 40 : 88, 0, 0, 0), _fileDragActive ? 2f : 1.1f))
                    using (Pen inner = new Pen(rimC, 1.1f))
                    {
                        g.FillPath(bg, pp);
                        g.DrawPath(outer, pp);
                        using (GraphicsPath ip = Native.RoundedRect(new RectangleF(pillRect.X + 1f, pillRect.Y + 1f, pillRect.Width - 2f, pillRect.Height - 2f), Math.Max(0f, drawRadius - 1f)))
                            g.DrawPath(inner, ip);
                    }
                }

                // Audio-Reactive Liquid Glass Glow: smooth 60FPS balanced cyan-violet glass aura (clearly visible yet refined, zero hard edges).
                if (_enableAudioAura && _auraLevel > 0.012f && !IsVertical)
                {
                    float lv = Math.Min(1f, _auraLevel);
                    float span = pillRect.Width * (0.36f + lv * 0.34f);
                    float ax = pillRect.X + (pillRect.Width - span) * 0.5f;
                    int aHalo = (int)Math.Min(138, 34 + lv * 104);
                    int aMid = (int)Math.Min(215, 76 + lv * 138);
                    int aCore = (int)Math.Min(245, 120 + lv * 125);

                    // Pre-baked ultra-fast 2D radial elliptical glass sheen (zero PathGradientBrush allocation per frame!)
                    Bitmap auraSp = EnsureAuraGlowSprite();
                    if (auraSp != null)
                    {
                        using (GraphicsPath clipDock = Native.RoundedRect(pillRect, drawRadius))
                        {
                            GraphicsState st = g.Save();
                            g.SetClip(clipDock);
                            float midX = pillRect.X + pillRect.Width * 0.5f;
                            float gw = span * 1.25f;
                            float gh = 22f + lv * 16f;
                            using (ImageAttributes ia = new ImageAttributes())
                            {
                                ia.SetColorMatrix(new ColorMatrix { Matrix00 = 1f, Matrix11 = 1f, Matrix22 = 1f, Matrix33 = 0.28f + lv * 0.48f, Matrix44 = 1f });
                                g.DrawImage(auraSp, new Rectangle((int)(midX - gw * 0.5f), (int)pillRect.Y, (int)gw, (int)gh), 0, 0, auraSp.Width, auraSp.Height, GraphicsUnit.Pixel, ia);
                            }
                            g.Restore(st);
                        }
                    }

                    using (LinearGradientBrush gradGlow = new LinearGradientBrush(new RectangleF(ax, pillRect.Y - 4f, Math.Max(10f, span), 10f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                    {
                        gradGlow.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.22f, 0.5f, 0.78f, 1f },
                            Colors = new[]
                            {
                                Color.FromArgb(0, 56, 210, 255),
                                Color.FromArgb(aHalo, 56, 210, 255),
                                Color.FromArgb(aHalo, 138, 126, 255),
                                Color.FromArgb(aHalo, 215, 108, 255),
                                Color.FromArgb(0, 215, 108, 255)
                            }
                        };
                        using (Pen haloPen = new Pen(gradGlow, 6.2f + lv * 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(haloPen, ax, pillRect.Y + 1.1f, ax + span, pillRect.Y + 1.1f);
                    }
                    using (LinearGradientBrush gradMid = new LinearGradientBrush(new RectangleF(ax, pillRect.Y - 2f, Math.Max(10f, span), 6f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                    {
                        gradMid.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.22f, 0.5f, 0.78f, 1f },
                            Colors = new[]
                            {
                                Color.FromArgb(0, 82, 224, 255),
                                Color.FromArgb(aMid, 82, 224, 255),
                                Color.FromArgb(aMid, 218, 226, 255),
                                Color.FromArgb(aMid, 226, 134, 255),
                                Color.FromArgb(0, 226, 134, 255)
                            }
                        };
                        using (Pen midPen = new Pen(gradMid, 2.5f + lv * 1.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(midPen, ax, pillRect.Y + 1.0f, ax + span, pillRect.Y + 1.0f);
                    }
                    using (LinearGradientBrush gradCore = new LinearGradientBrush(new RectangleF(ax + span * 0.15f, pillRect.Y - 1f, Math.Max(10f, span * 0.7f), 4f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                    {
                        gradCore.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.30f, 0.5f, 0.70f, 1f },
                            Colors = new[]
                            {
                                Color.FromArgb(0, 235, 245, 255),
                                Color.FromArgb(aCore, 235, 245, 255),
                                Color.FromArgb(aCore, 255, 255, 255),
                                Color.FromArgb(aCore, 242, 230, 255),
                                Color.FromArgb(0, 242, 230, 255)
                            }
                        };
                        using (Pen corePen = new Pen(gradCore, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(corePen, ax + span * 0.15f, pillRect.Y + 1.0f, ax + span * 0.85f, pillRect.Y + 1.0f);
                    }
                }

                float cur = (IsVertical ? pillRect.Y : pillRect.X) + Math.Max(PillPad, (pillMain - contentMain) / 2f);
                Color dotCol = isLight ? Color.FromArgb(230, 40, 44, 56) : Color.FromArgb(240, 255, 255, 255);
                for (int i = 0; i < _slots.Count; i++)
                {
                    if (i > 0 && _slots[i].Section != _slots[i - 1].Section)
                    {
                        using (Pen sp = new Pen(Color.FromArgb(90, isLight ? 60 : 255, isLight ? 65 : 255, isLight ? 80 : 255), 1.2f))
                        {
                            if (IsVertical) g.DrawLine(sp, pillRect.X + 12f, cur + 4f, pillRect.Right - 12f, cur + 4f);
                            else g.DrawLine(sp, cur + 4f, pillRect.Y + 12f, cur + 4f, pillRect.Bottom - 12f);
                        }
                        cur += SepSpace;
                    }

                    DockSlot slot = _slots[i];
                    float sz = _baseIconSize * _scales[i];
                    float hop = _bounces[i] > 0f ? (float)(Math.Abs(Math.Sin(_bounces[i] * Math.PI * 2.0)) * _bounces[i] * 20.0) : 0f;
                    float lift = (sz - _baseIconSize) * 0.45f + hop;
                    RectangleF rect = _position == "Left" ? new RectangleF(pillRect.X + 12f + lift, cur, sz, sz)
                        : (_position == "Right" ? new RectangleF(pillRect.Right - 12f - sz - lift, cur, sz, sz)
                            : new RectangleF(cur, pillRect.Bottom - 13f - sz - lift, sz, sz));
                    _iconRects[i] = rect;

                    if (!IsVertical)
                    {
                        using (SolidBrush ish = new SolidBrush(Color.FromArgb(44, 0, 0, 0)))
                            g.FillEllipse(ish, rect.X + rect.Width * 0.14f, rect.Bottom - 1.5f, rect.Width * 0.72f, 5f);
                    }
                    if (slot.Item.IconBitmap != null) g.DrawImage(slot.Item.IconBitmap, rect);

                    bool running = slot.IsDynamicRunning || (!string.IsNullOrEmpty(slot.Item.ProcessName) && _runningProcs.Contains(slot.Item.ProcessName));
                    if (_showRunningDots && running)
                    {
                        float dx = _position == "Left" ? pillRect.X + 4.5f : (_position == "Right" ? pillRect.Right - 9f : cur + sz / 2f - 2.2f);
                        float dy = IsVertical ? (cur + sz / 2f - 2.2f) : (pillRect.Bottom - 7.5f);
                        using (SolidBrush db = new SolidBrush(dotCol)) g.FillEllipse(db, dx, dy, 4.4f, 4.4f);
                    }
                    cur += sz + _iconGap;
                }

                if (_showTooltips && _hoverIndex >= 0 && _hoverIndex < _slots.Count && _slideOffset < 0.2f)
                {
                    DockSlot hs = _slots[_hoverIndex];
                    List<Native.OpenWindowInfo> hWins = FindRunningWindows(hs);
                    string tip = hWins.Count > 1 ? (hs.Item.Name + " (" + hWins.Count + ")") : hs.Item.Name;
                    DrawTooltip(g, tip, _iconRects[_hoverIndex], canvasW, canvasH, isLight);
                }
            }

            Rectangle nextBounds = new Rectangle(posX, posY, canvasW, canvasH);
            if (nextBounds != _lastLayeredBounds) { _lastLayeredBounds = nextBounds; Bounds = nextBounds; }
            _surface.Blit(Handle, posX, posY);
            if (!_animTimer.Enabled && _auraLevel <= 0.006f) _surface.Release();
        }

        private void DrawTooltip(Graphics g, string tip, RectangleF iconR, int cw, int ch, bool isLight)
        {
            SizeF tsz = g.MeasureString(tip, _tipFont);
            float tw = tsz.Width + 18f, th = tsz.Height + 7f;
            float tx = _position == "Left" ? Math.Min(cw - tw - 4f, iconR.Right + 8f)
                : (_position == "Right" ? Math.Max(4f, iconR.Left - tw - 8f)
                    : Math.Max(4f, Math.Min(cw - tw - 4f, iconR.Left + (iconR.Width - tw) / 2f)));
            float ty = IsVertical ? Math.Max(4f, Math.Min(ch - th - 4f, iconR.Top + (iconR.Height - th) / 2f)) : Math.Max(2f, iconR.Top - th - 8f);
            RectangleF r = new RectangleF(tx, ty, tw, th);

            using (GraphicsPath tp = Native.RoundedRect(r, 8))
            using (SolidBrush br = new SolidBrush(isLight ? Color.FromArgb(236, 246, 248, 254) : Color.FromArgb(228, 24, 26, 36)))
            using (Pen bd = new Pen(isLight ? Color.FromArgb(36, 0, 0, 0) : Color.FromArgb(85, 255, 255, 255), 1f))
            {
                g.FillPath(br, tp);
                g.DrawPath(bd, tp);
                if (!IsVertical)
                {
                    float cx = Math.Max(tx + 10f, Math.Min(tx + tw - 10f, iconR.Left + iconR.Width / 2f));
                    g.FillPolygon(br, new[] { new PointF(cx - 5f, r.Bottom - 0.5f), new PointF(cx + 5f, r.Bottom - 0.5f), new PointF(cx, r.Bottom + 5f) });
                }
            }
            using (SolidBrush tb = new SolidBrush(isLight ? Color.FromArgb(24, 26, 34) : Color.White))
                g.DrawString(tip, _tipFont, tb, tx + 9f, ty + 3.5f);
        }

        private List<Native.OpenWindowInfo> FindRunningWindows(DockSlot slot)
        {
            List<Native.OpenWindowInfo> res = new List<Native.OpenWindowInfo>();
            if (slot == null) return res;
            if (slot.IsDynamicRunning && slot.RunningHwnd != IntPtr.Zero && Native.IsWindow(slot.RunningHwnd))
            {
                foreach (Native.OpenWindowInfo w in _openWindows)
                    if (string.Equals(w.ProcessName, slot.Item.ProcessName, StringComparison.OrdinalIgnoreCase) && Native.IsWindow(w.Hwnd)) res.Add(w);
                return res;
            }
            if (!string.IsNullOrEmpty(slot.Item.ProcessName))
            {
                foreach (Native.OpenWindowInfo w in _openWindows)
                    if (string.Equals(w.ProcessName, slot.Item.ProcessName, StringComparison.OrdinalIgnoreCase) && Native.IsWindow(w.Hwnd)) res.Add(w);
            }
            return res;
        }

        private IntPtr FindRunningWindow(DockSlot slot)
        {
            List<Native.OpenWindowInfo> wins = FindRunningWindows(slot);
            return wins.Count > 0 ? wins[0].Hwnd : IntPtr.Zero;
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                _fileDragActive = true; _revealAutoHide = true; StartAnimation();
                int over = FindIconAt(PointToClient(new Point(e.X, e.Y)));
                if (over != _dragHoverIdx) { _dragHoverIdx = over; _dragHoverStartSec = _clock.Elapsed.TotalSeconds; _dragHoverFocused = false; }
                else if (over >= 0 && over < _slots.Count && !_dragHoverFocused && (_clock.Elapsed.TotalSeconds - _dragHoverStartSec) >= 0.32)
                {
                    IntPtr h = FindRunningWindow(_slots[over]);
                    if (h != IntPtr.Zero) { _dragHoverFocused = true; _bounces[over] = 0.5f; Native.ForceFocusWindow(h); }
                }
            }
        }

        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); _fileDragActive = false; _dragHoverIdx = -1; _dragHoverFocused = false; StartAnimation(); }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            _fileDragActive = false; _dragHoverIdx = -1; _dragHoverFocused = false;
            string[] files = e.Data != null ? (e.Data.GetData(DataFormats.FileDrop) as string[]) : null;
            if (files == null || files.Length == 0) return;

            int dropIdx = FindIconAt(PointToClient(new Point(e.X, e.Y)));
            if (dropIdx >= 0 && dropIdx < _slots.Count && _slots[dropIdx].Item.IsSpecial && _slots[dropIdx].Item.SpecialKind == "Trash")
            {
                _bounces[dropIdx] = 1f; StartAnimation();
                foreach (string f in files) Native.MoveToRecycleBin(f);
                return;
            }

            if (dropIdx >= 0 && dropIdx < _slots.Count && !_slots[dropIdx].Item.IsSpecial && !string.IsNullOrEmpty(_slots[dropIdx].Item.TargetPath) && File.Exists(_slots[dropIdx].Item.TargetPath))
            {
                bool allDocs = true;
                foreach (string f in files) if (Directory.Exists(f) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) { allDocs = false; break; }
                if (allDocs)
                {
                    _bounces[dropIdx] = 1f; StartAnimation();
                    string exe = _slots[dropIdx].Item.TargetPath;
                    ThreadPool.QueueUserWorkItem(delegate { foreach (string d in files) { try { Process.Start(new ProcessStartInfo(exe, "\"" + d + "\"") { UseShellExecute = true }); } catch { } } });
                    return;
                }
            }

            foreach (string raw in files)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                string target = raw, args = "", name = "";
                if (Directory.Exists(raw))
                {
                    name = Path.GetFileName(raw.TrimEnd('\\')); if (string.IsNullOrEmpty(name)) name = raw;
                    target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); args = "\"" + raw + "\"";
                }
                else if (File.Exists(raw))
                {
                    name = Path.GetFileNameWithoutExtension(raw);
                    if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        string res, rArgs;
                        if (AppCatalog.ResolveShortcutFile(raw, out res, out rArgs) && (File.Exists(res) || Directory.Exists(res)))
                        {
                            if (Directory.Exists(res)) { target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); args = "\"" + res + "\""; }
                            else { target = res; args = rArgs; }
                        }
                    }
                }
                else continue;
                if (name.Length > 0) name = char.ToUpper(name[0]) + name.Substring(1);
                bool dup = false;
                foreach (AppItem it in _items) if (!it.IsSpecial && string.Equals(it.TargetPath, target, StringComparison.OrdinalIgnoreCase) && string.Equals(it.Arguments ?? "", args, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                if (!dup) AddItem(AppCatalog.MakeApp(name, target, args));
            }
            StartAnimation();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_pressSlotIdx >= 0 && e.Button == MouseButtons.Left)
            {
                int dx = e.X - _pressPt.X, dy = e.Y - _pressPt.Y;
                if (!_reordering && (dx * dx + dy * dy) > 64 && _pressSlotIdx < _slots.Count && _slots[_pressSlotIdx].Section == 0) _reordering = true;
                if (_reordering)
                {
                    int over = FindIconAt(e.Location);
                    if (over >= 0 && over < _slots.Count && over != _pressSlotIdx && _slots[over].Section == 0)
                    {
                        int i1 = _items.IndexOf(_slots[_pressSlotIdx].Item), i2 = _items.IndexOf(_slots[over].Item);
                        if (i1 >= 0 && i2 >= 0 && i1 != i2)
                        {
                            AppItem tmp = _items[i1]; _items[i1] = _items[i2]; _items[i2] = tmp;
                            _pressSlotIdx = over; AppCatalog.SaveDockItems(_items); RebuildSlots(); RenderDock();
                        }
                    }
                }
            }
            StartAnimation();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int idx = FindIconAt(e.Location);
            if (e.Button == MouseButtons.Left && idx >= 0 && idx < _slots.Count) { _pressSlotIdx = idx; _pressPt = e.Location; _reordering = false; Capture = true; }
            else if (e.Button == MouseButtons.Right) ShowContextMenu(idx, Cursor.Position);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (Capture) Capture = false;
            int idx = _pressSlotIdx; bool wasReorder = _reordering;
            _pressSlotIdx = -1; _reordering = false;
            if (wasReorder || e.Button != MouseButtons.Left || idx < 0 || idx >= _slots.Count) { StartAnimation(); return; }

            _bounces[idx] = 1f; StartAnimation();
            DockSlot slot = _slots[idx];
            bool shiftHeld = (Control.ModifierKeys & Keys.Shift) != 0;
            if (!shiftHeld)
            {
                List<Native.OpenWindowInfo> wins = FindRunningWindows(slot);
                if (wins.Count >= 2)
                {
                    if (_windowListPopup == null) _windowListPopup = new WindowListPopup();
                    RectangleF ir = _iconRects[idx];
                    int ax = Left + (int)(ir.Left + ir.Width / 2f);
                    int ay = _position == "Bottom" ? _pillScreenRect.Top : (Top + (int)ir.Top);
                    AppItem captured = slot.Item;
                    _windowListPopup.ShowAbove(captured.Name, wins, delegate { AppCatalog.Launch(captured, _onSpotlight, _onLaunchpad, _onSettings); }, ax, ay);
                    return;
                }
                if (wins.Count == 1) { Native.ForceFocusWindow(wins[0].Hwnd); return; }
            }
            AppCatalog.Launch(slot.Item, _onSpotlight, _onLaunchpad, _onSettings);
        }

        private void ShowContextMenu(int idx, Point pt)
        {
            _menu.Items.Clear();
            if (idx >= 0 && idx < _slots.Count)
            {
                DockSlot slot = _slots[idx]; AppItem it = slot.Item;
                List<Native.OpenWindowInfo> wins = FindRunningWindows(slot);
                if (wins.Count > 0)
                {
                    int lim = Math.Min(6, wins.Count);
                    for (int wi = 0; wi < lim; wi++)
                    {
                        IntPtr wh = wins[wi].Hwnd;
                        string wt = wins[wi].Title ?? it.Name;
                        if (wt.Length > 34) wt = wt.Substring(0, 31) + "...";
                        ToolStripMenuItem wmi = new ToolStripMenuItem("• " + wt);
                        wmi.Click += delegate { Native.ForceFocusWindow(wh); };
                        _menu.Items.Add(wmi);
                    }
                    _menu.Items.Add(new ToolStripSeparator());
                }
                if (slot.IsDynamicRunning)
                {
                    if (!string.IsNullOrEmpty(it.TargetPath) && File.Exists(it.TargetPath))
                    {
                        ToolStripMenuItem p = new ToolStripMenuItem("Simpan di Dock");
                        p.Click += delegate { AddItem(AppCatalog.MakeApp(it.Name, it.TargetPath, "")); };
                        _menu.Items.Add(p);
                    }
                }
                else
                {
                    ToolStripMenuItem o = new ToolStripMenuItem(wins.Count > 0 ? ("Jendela Baru " + it.Name) : ("Buka " + it.Name));
                    o.Click += delegate { AppCatalog.Launch(it, _onSpotlight, _onLaunchpad, _onSettings); };
                    _menu.Items.Add(o);
                    if (it.IsSpecial && it.SpecialKind == "Trash")
                    {
                        ToolStripMenuItem em = new ToolStripMenuItem("Kosongkan Recycle Bin");
                        em.Click += delegate { Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0); };
                        _menu.Items.Add(em);
                    }
                    else
                    {
                        ToolStripMenuItem rm = new ToolStripMenuItem("Hapus dari Dock");
                        rm.Click += delegate { if (it.IconBitmap != null) it.IconBitmap.Dispose(); _items.Remove(it); NotifyItemsChanged(); };
                        _menu.Items.Add(rm);
                    }
                }
                _menu.Items.Add(new ToolStripSeparator());
            }
            ToolStripMenuItem add = new ToolStripMenuItem("Tambah Aplikasi ke Dock...");
            add.Click += delegate { PinNewApp(); };
            ToolStripMenuItem set = new ToolStripMenuItem("Pengaturan UnoVoid...");
            set.Click += delegate { if (_onSettings != null) _onSettings(); };
            ToolStripMenuItem ex = new ToolStripMenuItem("Keluar UnoVoid");
            ex.Click += delegate { if (_onExit != null) _onExit(); };
            _menu.Items.AddRange(new ToolStripItem[] { add, set, new ToolStripSeparator(), ex });
            _menu.Show(pt);
        }

        private int FindIconAt(Point pt)
        {
            for (int i = 0; i < _iconRects.Length; i++) if (_iconRects[i].Contains(pt)) return i;
            return -1;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_windowListPopup != null) _windowListPopup.Dispose();
                _appBar.Dispose();
                _animTimer.Stop(); _animTimer.Dispose();
                _watchTimer.Stop(); _watchTimer.Dispose();
                _procTimer.Stop(); _procTimer.Dispose();
                _auraTimer.Stop(); _auraTimer.Dispose();
                _auraMeter.Dispose();
                _tipFont.Dispose(); _menu.Dispose();
                _surface.Dispose();
                if (_auraGlowSprite != null) { _auraGlowSprite.Dispose(); _auraGlowSprite = null; }
                if (_glassCache != null) { _glassCache.Dispose(); _glassCache = null; }
                foreach (Bitmap b in _dynamicIcons.Values) if (b != null) b.Dispose();
                _dynamicIcons.Clear();
                foreach (AppItem it in _items) if (it.IconBitmap != null) it.IconBitmap.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class DockAppBarHost : NativeWindow, IDisposable
        {
            private bool _registered;
            private string _lastPos;
            private int _lastPx;
            private Rectangle _lastScr;

            public void Reserve(string pos, int px)
            {
                Rectangle scr = Screen.PrimaryScreen.Bounds;
                if (_registered && _lastPos == pos && _lastPx == px && _lastScr == scr) return;
                if (Handle == IntPtr.Zero) CreateHandle(new CreateParams());
                if (!_registered)
                {
                    Native.APPBARDATA reg = new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle, uCallbackMessage = Native.WM_DOCK_APPBAR };
                    Native.SHAppBarMessage(Native.ABM_NEW, ref reg);
                    _registered = true;
                }
                int edge = pos == "Left" ? Native.ABE_LEFT : (pos == "Right" ? Native.ABE_RIGHT : Native.ABE_BOTTOM);
                Native.RECT rc = new Native.RECT { Left = scr.Left, Top = scr.Top, Right = scr.Right, Bottom = scr.Bottom };
                if (edge == Native.ABE_LEFT) rc.Right = scr.Left + px;
                else if (edge == Native.ABE_RIGHT) rc.Left = scr.Right - px;
                else rc.Top = scr.Bottom - px;

                Native.APPBARDATA abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle, uEdge = edge, rc = rc };
                Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
                if (edge == Native.ABE_LEFT) abd.rc.Right = abd.rc.Left + px;
                else if (edge == Native.ABE_RIGHT) abd.rc.Left = abd.rc.Right - px;
                else abd.rc.Top = abd.rc.Bottom - px;
                Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
                _lastPos = pos; _lastPx = px; _lastScr = scr;
            }

            public void Release()
            {
                if (!_registered || Handle == IntPtr.Zero) return;
                Native.APPBARDATA abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA)), hWnd = Handle };
                Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
                _registered = false; _lastPos = null; _lastPx = 0;
            }

            public void Dispose() { Release(); if (Handle != IntPtr.Zero) DestroyHandle(); }
        }
    }
}
