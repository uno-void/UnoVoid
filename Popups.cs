using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Sequoia Control Center: clean polos theme backdrop, pill sliders, Wi-Fi/BT, Projector, Battery, Screenshot, Lock, Settings.
    internal sealed class ControlCenterPopup : Form
    {
        private const int W = 316;
        private const int BaseH = 342;
        private const int ProjExtraH = 74;

        private readonly Action _onWifi;
        private readonly Action _onSettings;
        private readonly Func<int[]> _onGetVol;
        private readonly Action<int> _onSetVol;
        private readonly Func<int[]> _onToggleMute;
        private readonly Func<int> _onGetBri;
        private readonly Action<int> _onSetBri;

        private bool _netUp;
        private int _batPct = -1;
        private bool _batChg;
        private int _cpuPct;
        private int _volPct = 50;
        private bool _volMuted;
        private int _briPct = -1;
        private long _ramMb;
        private int _hoverId;
        private int _dragSlider; // 1=bri, 2=vol
        private bool _showProj;
        private int _activeProj = -1;
        private int _pendingBri = -1;
        private int _briBusy;

        private readonly Rectangle _wifiCard = new Rectangle(12, 12, 142, 58);
        private readonly Rectangle _btCard = new Rectangle(162, 12, 142, 58);
        private readonly Rectangle _briCard = new Rectangle(12, 78, 292, 62);
        private readonly Rectangle _briSlider = new Rectangle(24, 108, 268, 24);
        private readonly Rectangle _volCard = new Rectangle(12, 148, 292, 62);
        private readonly Rectangle _volSlider = new Rectangle(24, 178, 268, 24);
        private readonly Rectangle _volMutePill = new Rectangle(194, 155, 50, 19);
        private readonly Rectangle _projTile = new Rectangle(12, 218, 66, 52);
        private readonly Rectangle _batTile = new Rectangle(84, 218, 86, 52);
        private readonly Rectangle _snipTile = new Rectangle(176, 218, 61, 52);
        private readonly Rectangle _lockTile = new Rectangle(243, 218, 61, 52);
        private readonly Rectangle _projPanel = new Rectangle(12, 278, 292, 64);
        private readonly Rectangle[] _projBtns =
        {
            new Rectangle(20, 286, 64, 48), new Rectangle(90, 286, 64, 48),
            new Rectangle(160, 286, 64, 48), new Rectangle(230, 286, 64, 48)
        };
        private Rectangle SetCardRect { get { return new Rectangle(12, _showProj ? 350 : 278, 292, 48); } }

        private readonly Font _bold = ShellFonts.Create(13f, true, true);
        private readonly Font _sub = ShellFonts.Create(11f);
        private readonly Font _pctF = ShellFonts.Create(11.5f, true);
        private readonly Font _tiny = ShellFonts.Create(10.5f, true);
        private Bitmap _liveGlass;

        public ControlCenterPopup(Action onWifi, Action onSettings, Func<int[]> onGetVol, Action<int> onSetVol, Func<int[]> onToggleMute, Func<int> onGetBri, Action<int> onSetBri)
        {
            _onWifi = onWifi; _onSettings = onSettings; _onGetVol = onGetVol; _onSetVol = onSetVol;
            _onToggleMute = onToggleMute; _onGetBri = onGetBri; _onSetBri = onSetBri;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; Size = new Size(W, BaseH);
            Deactivate += delegate { Hide(); ReleaseGlass(); Native.TrimMemory(); };
        }

        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.EnableRoundedCorners(Handle, 2);
        }

        internal static int SliderXToPercent(int mouseX, Rectangle slider)
        {
            if (slider.Width <= 1) return 0;
            return Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (mouseX - slider.Left) / slider.Width)));
        }

        public void ToggleAt(int rightX, int topY, bool netUp, int batPct, bool batChg, int cpuPct)
        {
            if (Visible) { Hide(); Native.TrimMemory(); return; }
            _netUp = netUp; _batPct = batPct; _batChg = batChg; _cpuPct = cpuPct;
            _ramMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
            _showProj = false; Height = BaseH; _hoverId = 0; _dragSlider = 0;
            if (_onGetVol != null) { int[] v = _onGetVol(); if (v != null && v.Length >= 2) { _volPct = v[0]; _volMuted = v[1] != 0; } }
            if (_onGetBri != null)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    int b = _onGetBri();
                    if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)delegate { _briPct = b; if (Visible) Invalidate(_briCard); });
                });
            }
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(Math.Max(scr.Left + 8, Math.Min(scr.Right - W - 8, rightX - W)), topY);
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, BaseH + ProjExtraH), 14f);
            Invalidate(); Show(); Activate();
        }

        private void QueueBrightness(int pct)
        {
            Interlocked.Exchange(ref _pendingBri, pct);
            if (Interlocked.CompareExchange(ref _briBusy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    while (true)
                    {
                        int v = Interlocked.Exchange(ref _pendingBri, -1);
                        if (v < 0) break;
                        if (_onSetBri != null) _onSetBri(v);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _briBusy, 0);
                    int late = Interlocked.Exchange(ref _pendingBri, -1);
                    if (late >= 0) QueueBrightness(late);
                }
            });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, Width, Height, _liveGlass);

            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat rsf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (SolidBrush mainBr = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush muted = new SolidBrush(ShellThemePalette.TextMuted))
            {
                DrawCard(g, _wifiCard, _hoverId == 1);
                DrawBadge(g, _wifiCard.X + 12, _wifiCard.Y + 15, _netUp ? Color.FromArgb(0, 122, 255) : Color.FromArgb(96, 102, 118), "wifi");
                g.DrawString("Wi-Fi", _bold, mainBr, new RectangleF(_wifiCard.X + 50, _wifiCard.Y + 11, 88, 18), lsf);
                g.DrawString(_netUp ? "Terhubung" : "Offline", _sub, muted, new RectangleF(_wifiCard.X + 50, _wifiCard.Y + 30, 88, 16), lsf);

                DrawCard(g, _btCard, _hoverId == 2);
                DrawBadge(g, _btCard.X + 12, _btCard.Y + 15, Color.FromArgb(88, 86, 214), "bt");
                g.DrawString("Bluetooth", _bold, mainBr, new RectangleF(_btCard.X + 50, _btCard.Y + 11, 88, 18), lsf);
                g.DrawString("Pengaturan", _sub, muted, new RectangleF(_btCard.X + 50, _btCard.Y + 30, 88, 16), lsf);

                DrawCard(g, _briCard, false);
                g.DrawString("Layar", _bold, mainBr, new RectangleF(_briCard.X + 14, _briCard.Y + 7, 140, 18), lsf);
                g.DrawString(_briPct >= 0 ? (_briPct + "%") : "--", _pctF, muted, new RectangleF(_briCard.Right - 64, _briCard.Y + 7, 50, 18), rsf);
                DrawPillSlider(g, _briSlider, _briPct >= 0 ? _briPct : 50, true, false, _briPct < 0);

                DrawCard(g, _volCard, false);
                g.DrawString("Suara", _bold, mainBr, new RectangleF(_volCard.X + 14, _volCard.Y + 7, 100, 18), lsf);
                using (GraphicsPath mp = Native.RoundedRect(_volMutePill, 9.5f))
                using (SolidBrush mbg = new SolidBrush(_volMuted ? Color.FromArgb(225, 255, 59, 48) : (_hoverId == 5 ? ShellThemePalette.HoverOverlay : ShellThemePalette.SubtlePillBg)))
                    g.FillPath(mbg, mp);
                g.DrawString(_volMuted ? "Muted" : "Mute", _sub, _volMuted ? Brushes.White : mainBr, _volMutePill, csf);
                g.DrawString(_volMuted ? "0%" : (_volPct + "%"), _pctF, muted, new RectangleF(_volCard.Right - 56, _volCard.Y + 7, 42, 18), rsf);
                DrawPillSlider(g, _volSlider, _volMuted ? 0 : _volPct, false, _volMuted, false);

                DrawTile(g, _projTile, _hoverId == 10 || _showProj, Color.FromArgb(14, 165, 233), "proj", null, mainBr);
                DrawTile(g, _batTile, _hoverId == 6, _batChg ? Color.FromArgb(52, 199, 89) : Color.FromArgb(46, 184, 92), "bat", _batPct >= 0 ? (_batPct + "%") : (_cpuPct + "%"), mainBr);
                DrawTile(g, _snipTile, _hoverId == 7, Color.FromArgb(175, 82, 222), "snip", null, mainBr);
                DrawTile(g, _lockTile, _hoverId == 8, Color.FromArgb(255, 59, 48), "lock", null, mainBr);

                if (_showProj)
                {
                    DrawCard(g, _projPanel, false);
                    string[] labels = { "Layar PC", "Duplikat", "Extend", "Layar 2" };
                    for (int i = 0; i < 4; i++)
                    {
                        Rectangle r = _projBtns[i];
                        bool act = _activeProj == i, hov = _hoverId == 20 + i;
                        using (GraphicsPath bp = Native.RoundedRect(r, 9))
                        using (SolidBrush bbg = new SolidBrush(act ? Color.FromArgb(0, 122, 255) : (hov ? ShellThemePalette.HoverOverlay : ShellThemePalette.SubtlePillBg)))
                            g.FillPath(bbg, bp);
                        DrawProjectIcon(g, r.X + r.Width / 2f, r.Y + 16f, i, act ? Color.White : ShellThemePalette.TextMain);
                        g.DrawString(labels[i], _tiny, act ? Brushes.White : muted, new RectangleF(r.X, r.Y + 29, r.Width, 14), csf);
                    }
                }

                Rectangle setR = SetCardRect;
                using (GraphicsPath p = Native.RoundedRect(setR, 13))
                using (LinearGradientBrush br = new LinearGradientBrush(setR, _hoverId == 9 ? Color.FromArgb(36, 140, 255) : Color.FromArgb(0, 122, 255), Color.FromArgb(0, 96, 220), LinearGradientMode.Horizontal))
                    g.FillPath(br, p);
                g.DrawString("Pengaturan UnoVoid", _bold, Brushes.White, new RectangleF(setR.X + 16, setR.Y, 185, setR.Height), lsf);
                Rectangle ramP = new Rectangle(setR.Right - 82, setR.Y + 12, 70, 24);
                using (GraphicsPath rp = Native.RoundedRect(ramP, 8))
                using (SolidBrush rbg = new SolidBrush(Color.FromArgb(58, 0, 0, 0))) g.FillPath(rbg, rp);
                g.DrawString("RAM " + _ramMb + "MB", _sub, Brushes.White, ramP, csf);
            }
        }

        private void DrawTile(Graphics g, Rectangle r, bool hov, Color col, string kind, string text, Brush tb)
        {
            DrawCard(g, r, hov);
            if (string.IsNullOrEmpty(text)) DrawBadge(g, r.X + (r.Width - 28) / 2, r.Y + (r.Height - 28) / 2, col, kind);
            else
            {
                DrawBadge(g, r.X + 7, r.Y + (r.Height - 28) / 2, col, kind);
                using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, _pctF, tb, new RectangleF(r.X + 35, r.Y, r.Width - 38, r.Height), csf);
            }
        }

        private static void DrawCard(Graphics g, Rectangle r, bool hov)
        {
            using (GraphicsPath p = Native.RoundedRect(r, 13))
            using (SolidBrush bg = new SolidBrush(hov ? ShellThemePalette.CardHoverBg : ShellThemePalette.CardBg))
            using (Pen bd = new Pen(ShellThemePalette.CardBorder, 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(bd, p);
            }
        }

        private static void DrawPillSlider(Graphics g, Rectangle r, int pct, bool isBri, bool muted, bool disabled)
        {
            bool isLight = ShellThemePalette.IsLight;
            using (GraphicsPath tp = Native.RoundedRect(r, r.Height / 2f))
            using (SolidBrush tbg = new SolidBrush(isLight ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255)))
            using (Pen tbd = new Pen(ShellThemePalette.CardBorder, 1f))
            {
                g.FillPath(tbg, tp);
                g.DrawPath(tbd, tp);
                if (!disabled && !muted)
                {
                    int fillW = Math.Max(r.Height, (int)Math.Round(r.Width * Math.Max(0, Math.Min(100, pct)) / 100.0));
                    Rectangle fillR = new Rectangle(r.X, r.Y, fillW, r.Height);
                    using (GraphicsPath fp = Native.RoundedRect(fillR, r.Height / 2f))
                    using (SolidBrush fbr = new SolidBrush(isLight ? Color.FromArgb(255, 255, 255) : Color.FromArgb(245, 248, 254)))
                        g.FillPath(fbr, fp);
                    float kd = r.Height - 4f;
                    using (SolidBrush sh = new SolidBrush(Color.FromArgb(34, 0, 0, 0))) g.FillEllipse(sh, fillR.Right - r.Height + 1f, r.Y + 2f, kd + 2f, kd + 2f);
                    g.FillEllipse(Brushes.White, fillR.Right - r.Height + 2f, r.Y + 2f, kd, kd);
                }
            }
            Color ic = (!disabled && !muted) ? Color.FromArgb(34, 42, 60) : ShellThemePalette.TextMuted;
            MenuBarForm.DrawOsdIcon(g, r.X + 14f, r.Y + r.Height / 2f, isBri, muted, ic);
        }

        private static void DrawBadge(Graphics g, int x, int y, Color col, string kind)
        {
            using (SolidBrush br = new SolidBrush(col)) g.FillEllipse(br, x, y, 28, 28);
            float cx = x + 14f, cy = y + 14f;
            using (Pen wp = new Pen(Color.White, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (kind == "wifi") { g.DrawArc(wp, x + 6, y + 7, 16, 16, 225, 90); g.DrawArc(wp, x + 9, y + 10, 10, 10, 225, 90); g.FillEllipse(Brushes.White, cx - 1.5f, y + 18f, 3f, 3f); }
                else if (kind == "bt") { g.DrawLine(wp, cx, y + 7, cx, y + 21); g.DrawLines(wp, new[] { new PointF(cx - 3.5f, y + 10.5f), new PointF(cx + 4f, y + 17.5f), new PointF(cx, y + 21) }); g.DrawLines(wp, new[] { new PointF(cx - 3.5f, y + 17.5f), new PointF(cx + 4f, y + 10.5f), new PointF(cx, y + 7) }); }
                else if (kind == "bat") { using (GraphicsPath bp = Native.RoundedRect(new RectangleF(x + 6, y + 9.5f, 14, 9), 2f)) g.DrawPath(wp, bp); g.FillRectangle(Brushes.White, x + 8, y + 11.5f, 9, 5); g.FillRectangle(Brushes.White, x + 21, y + 12f, 2, 4); }
                else if (kind == "snip") { g.DrawLine(wp, x + 8, y + 11, x + 8, y + 8); g.DrawLine(wp, x + 8, y + 8, x + 11, y + 8); g.DrawLine(wp, x + 20, y + 11, x + 20, y + 8); g.DrawLine(wp, x + 17, y + 8, x + 20, y + 8); g.DrawLine(wp, x + 8, y + 17, x + 8, y + 20); g.DrawLine(wp, x + 8, y + 20, x + 11, y + 20); g.DrawLine(wp, x + 20, y + 17, x + 20, y + 20); g.DrawLine(wp, x + 17, y + 20, x + 20, y + 20); g.FillEllipse(Brushes.White, cx - 2f, cy - 2f, 4f, 4f); }
                else if (kind == "proj") { using (GraphicsPath m1 = Native.RoundedRect(new RectangleF(x + 6.5f, y + 9.5f, 9f, 7f), 1.5f)) g.DrawPath(wp, m1); using (GraphicsPath m2 = Native.RoundedRect(new RectangleF(x + 13.5f, y + 12f, 8.5f, 6.5f), 1.5f)) { using (SolidBrush bg = new SolidBrush(col)) g.FillPath(bg, m2); g.DrawPath(wp, m2); } }
                else if (kind == "lock") { g.DrawArc(wp, cx - 3.8f, y + 7.5f, 7.6f, 8f, 180, 180); using (GraphicsPath lp = Native.RoundedRect(new RectangleF(cx - 5.2f, y + 12.5f, 10.4f, 8f), 2f)) g.FillPath(Brushes.White, lp); }
            }
        }

        internal static void DrawProjectIcon(Graphics g, float cx, float cy, int mode, Color col)
        {
            Color dim = Color.FromArgb(90, col);
            bool l = (mode == 0 || mode == 1 || mode == 2), r = (mode == 1 || mode == 2 || mode == 3);
            using (Pen lp = new Pen(l ? col : dim, 1.4f))
            using (Pen rp = new Pen(r ? col : dim, 1.4f))
            {
                using (GraphicsPath m1 = Native.RoundedRect(new RectangleF(cx - 12, cy - 6, 11, 9), 1.5f)) g.DrawPath(lp, m1);
                using (GraphicsPath m2 = Native.RoundedRect(new RectangleF(cx + 1, cy - 6, 11, 9), 1.5f)) g.DrawPath(rp, m2);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragSlider == 1 && _briPct >= 0) { int p = SliderXToPercent(e.X, _briSlider); if (p != _briPct) { _briPct = p; QueueBrightness(p); Invalidate(_briCard); } return; }
            if (_dragSlider == 2) { int p = SliderXToPercent(e.X, _volSlider); if (p != _volPct || _volMuted) { _volPct = p; _volMuted = p == 0; if (_onSetVol != null) _onSetVol(p); Invalidate(_volCard); } return; }
            int id = Hit(e.Location);
            if (id != _hoverId) { _hoverId = id; Cursor = id > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int id = Hit(e.Location);
            if (id == 1) { Hide(); if (_onWifi != null) _onWifi(); }
            else if (id == 2) { Hide(); Native.OpenUri("ms-settings:bluetooth"); }
            else if (id == 3 && _briPct >= 0) { _dragSlider = 1; Capture = true; _briPct = SliderXToPercent(e.X, _briSlider); QueueBrightness(_briPct); Invalidate(_briCard); }
            else if (id == 4)
            {
                if (e.X <= _volSlider.Left + 26) { ToggleMute(); return; }
                _dragSlider = 2; Capture = true; _volPct = SliderXToPercent(e.X, _volSlider); _volMuted = _volPct == 0; if (_onSetVol != null) _onSetVol(_volPct); Invalidate(_volCard);
            }
            else if (id == 5) ToggleMute();
            else if (id == 6) { Hide(); Native.OpenUri("ms-settings:powersleep"); }
            else if (id == 7) { Hide(); Native.TriggerScreenshotSnip(); }
            else if (id == 8) { Hide(); try { Process.Start("rundll32.exe", "user32.dll,LockWorkStation"); } catch { } }
            else if (id == 9) { Hide(); if (_onSettings != null) _onSettings(); }
            else if (id == 10) { _showProj = !_showProj; Height = _showProj ? (BaseH + ProjExtraH) : BaseH; Invalidate(); }
            else if (id >= 20 && id <= 23) { _activeProj = id - 20; Native.SetDisplayProjectMode(new[] { "/internal", "/clone", "/extend", "/external" }[_activeProj]); Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_dragSlider != 0) { _dragSlider = 0; Capture = false; } }

        private void ToggleMute()
        {
            if (_onToggleMute != null) { int[] v = _onToggleMute(); if (v != null && v.Length >= 2) { _volPct = v[0]; _volMuted = v[1] != 0; } Invalidate(_volCard); }
        }

        private int Hit(Point pt)
        {
            if (_wifiCard.Contains(pt)) return 1; if (_btCard.Contains(pt)) return 2;
            if (_briSlider.Contains(pt)) return 3; if (_volSlider.Contains(pt)) return 4;
            if (_volMutePill.Contains(pt)) return 5; if (_projTile.Contains(pt)) return 10;
            if (_batTile.Contains(pt)) return 6; if (_snipTile.Contains(pt)) return 7;
            if (_lockTile.Contains(pt)) return 8;
            if (_showProj) for (int i = 0; i < 4; i++) if (_projBtns[i].Contains(pt)) return 20 + i;
            if (SetCardRect.Contains(pt)) return 9;
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _bold.Dispose(); _sub.Dispose(); _pctF.Dispose(); _tiny.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Clean, polos macOS Calendar & Clock popup (matches theme palette automatically).
    internal sealed class CalendarPopup : Form
    {
        private const int W = 312, H = 352;
        private DateTime _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        private readonly System.Windows.Forms.Timer _tick;
        private readonly Rectangle _todayBtn = new Rectangle(228, 22, 68, 24);
        private readonly Rectangle _prevBtn = new Rectangle(232, 98, 28, 28);
        private readonly Rectangle _nextBtn = new Rectangle(266, 98, 28, 28);
        private int _hoverCtrl, _hoverDay = -1;

        private readonly Font _clockF = ShellFonts.Create(30f, true, true);
        private readonly Font _secF = ShellFonts.Create(15f, true);
        private readonly Font _subF = ShellFonts.Create(12f);
        private readonly Font _monthF = ShellFonts.Create(14f, true, true);
        private readonly Font _hdrF = ShellFonts.Create(10.5f, true, true);
        private readonly Font _dayF = ShellFonts.Create(12.5f, true);
        private readonly Font _pillF = ShellFonts.Create(11f, true);
        private Bitmap _liveGlass;

        public CalendarPopup()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; Size = new Size(W, H);
            Deactivate += delegate { Hide(); _tick.Stop(); ReleaseGlass(); Native.TrimMemory(); };
            _tick = new System.Windows.Forms.Timer { Interval = 1000 };
            _tick.Tick += delegate { Invalidate(new Rectangle(0, 0, W, 86)); };
        }

        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }

        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void ToggleAt(int rightX, int topY)
        {
            if (Visible) { Hide(); _tick.Stop(); ReleaseGlass(); return; }
            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            _hoverCtrl = 0; _hoverDay = -1;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(Math.Max(scr.Left + 8, Math.Min(scr.Right - W - 8, rightX - W)), topY);
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, H), 14f);
            _tick.Start(); Invalidate(); Show(); Activate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            CultureInfo id = CultureInfo.GetCultureInfo("id-ID");
            ShellThemePalette.PaintPopupBackground(g, W, H, _liveGlass);
            bool isLight = ShellThemePalette.IsLight;

            using (GraphicsPath hp = Native.RoundedRect(new Rectangle(12, 12, W - 24, 72), 12))
            using (SolidBrush hbg = new SolidBrush(ShellThemePalette.CardBg))
            using (Pen hbd = new Pen(ShellThemePalette.CardBorder, 1f))
            { g.FillPath(hbg, hp); g.DrawPath(hbd, hp); }

            DateTime now = DateTime.Now;
            string hm = now.ToString("HH:mm");
            SizeF hmSz = g.MeasureString(hm, _clockF);
            using (SolidBrush mainBr = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush secBr = new SolidBrush(isLight ? Color.FromArgb(0, 122, 255) : Color.FromArgb(120, 178, 255)))
            using (SolidBrush sb = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(hm, _clockF, mainBr, 22, 18);
                g.DrawString(now.ToString(":ss"), _secF, secBr, 20 + hmSz.Width - 6, 30);
                g.DrawString(now.ToString("dddd, d MMMM yyyy", id), _subF, sb, 23, 56);

                bool other = _viewMonth.Year != DateTime.Today.Year || _viewMonth.Month != DateTime.Today.Month;
                using (GraphicsPath tp = Native.RoundedRect(_todayBtn, 12))
                using (SolidBrush tb = new SolidBrush(_hoverCtrl == 3 ? Color.FromArgb(88, 0, 122, 255) : (other ? Color.FromArgb(52, 0, 122, 255) : ShellThemePalette.SubtlePillBg)))
                    g.FillPath(tb, tp);
                g.DrawString("Hari Ini", _pillF, mainBr, _todayBtn, csf);

                string mTxt = _viewMonth.ToString("MMMM yyyy", id);
                if (mTxt.Length > 0) mTxt = char.ToUpper(mTxt[0]) + mTxt.Substring(1);
                g.DrawString(mTxt, _monthF, mainBr, 18, 103);
                DrawChev(g, _prevBtn, true, _hoverCtrl == 1);
                DrawChev(g, _nextBtn, false, _hoverCtrl == 2);

                string[] days = { "Min", "Sen", "Sel", "Rab", "Kam", "Jum", "Sab" };
                int colW = 40, rowH = 31, sx = 16, y = 136;
                for (int c = 0; c < 7; c++)
                    using (SolidBrush hb = new SolidBrush(c == 0 ? Color.FromArgb(238, 86, 86) : ShellThemePalette.TextMuted))
                        g.DrawString(days[c], _hdrF, hb, new RectangleF(sx + c * colW, y, colW, 20), csf);

                y += 24;
                int first = (int)_viewMonth.DayOfWeek, dim = DateTime.DaysInMonth(_viewMonth.Year, _viewMonth.Month);
                int prevDim = DateTime.DaysInMonth(_viewMonth.AddMonths(-1).Year, _viewMonth.AddMonths(-1).Month);
                DateTime today = DateTime.Today;

                for (int i = 0; i < 42; i++)
                {
                    int col = i % 7, row = i / 7;
                    RectangleF cell = new RectangleF(sx + col * colW, y + row * rowH, colW, rowH);
                    int d = i < first ? (prevDim - (first - 1 - i)) : (i < first + dim ? (i - first + 1) : (i - (first + dim) + 1));
                    bool inM = i >= first && i < first + dim;
                    bool isToday = inM && _viewMonth.Year == today.Year && _viewMonth.Month == today.Month && d == today.Day;

                    if (isToday)
                    {
                        using (SolidBrush gl = new SolidBrush(Color.FromArgb(46, 0, 122, 255))) g.FillEllipse(gl, cell.X + 4, cell.Y, 32, 31);
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(0, 122, 255))) g.FillEllipse(tb, cell.X + 6, cell.Y + 2, 28, 27);
                    }
                    else if (i == _hoverDay && inM)
                    {
                        using (SolidBrush hb = new SolidBrush(ShellThemePalette.HoverOverlay)) g.FillEllipse(hb, cell.X + 6, cell.Y + 2, 28, 27);
                    }
                    Color nc = isToday ? Color.White : (inM ? (col == 0 ? Color.FromArgb(isLight ? 215 : 248, isLight ? 68 : 148, isLight ? 68 : 148) : ShellThemePalette.TextMain) : Color.FromArgb(80, 138, 150, 174));
                    using (SolidBrush nb = new SolidBrush(nc)) g.DrawString(d.ToString(), _dayF, nb, cell, csf);
                }
            }
        }

        private static void DrawChev(Graphics g, Rectangle r, bool left, bool hov)
        {
            using (GraphicsPath p = Native.RoundedRect(r, 8))
            using (SolidBrush br = new SolidBrush(hov ? ShellThemePalette.HoverOverlay : ShellThemePalette.SubtlePillBg)) g.FillPath(br, p);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, dx = left ? 2.5f : -2.5f;
            using (Pen pen = new Pen(ShellThemePalette.TextMain, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(cx + dx, cy - 4.5f), new PointF(cx - dx, cy), new PointF(cx + dx, cy + 4.5f) });
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int c = _prevBtn.Contains(e.Location) ? 1 : (_nextBtn.Contains(e.Location) ? 2 : (_todayBtn.Contains(e.Location) ? 3 : 0));
            int d = (e.X >= 16 && e.X < 296 && e.Y >= 160 && e.Y < 346) ? (((e.Y - 160) / 31) * 7 + ((e.X - 16) / 40)) : -1;
            if (c != _hoverCtrl || d != _hoverDay) { _hoverCtrl = c; _hoverDay = d; Cursor = c > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _viewMonth = _viewMonth.AddMonths(e.Delta > 0 ? -1 : 1); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_prevBtn.Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(-1); Invalidate(); }
            else if (_nextBtn.Contains(e.Location)) { _viewMonth = _viewMonth.AddMonths(1); Invalidate(); }
            else if (_todayBtn.Contains(e.Location)) { _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); Invalidate(); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _tick.Stop(); _tick.Dispose(); _clockF.Dispose(); _secF.Dispose(); _subF.Dispose(); _monthF.Dispose(); _hdrF.Dispose(); _dayF.Dispose(); _pillF.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Full interactive macOS-style Wi-Fi popup: live signal & scan, 1-click connect/disconnect, inline password prompt for new networks.
    internal sealed class WifiPopupForm : Form
    {
        private sealed class WifiNet
        {
            public string Ssid;
            public int Signal; // 0..100, -1 if saved-only
            public bool Secured;
            public bool Saved;
            public bool VisibleNow;
        }

        [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);
        [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);
        [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);
        [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr pMemory);

        private const int W = 324, H = 412, ListTop = 136, RowH = 42, VisibleRows = 5;
        private readonly Rectangle _refreshBtn = new Rectangle(W - 44, 14, 30, 30);
        private readonly Rectangle _activeCard = new Rectangle(14, 54, W - 28, 56);
        private readonly Rectangle _discBtn = new Rectangle(W - 96, 69, 72, 26);
        private readonly Rectangle _setBtn = new Rectangle(14, H - 46, W - 28, 34);
        private readonly Rectangle _pwdPanel = new Rectangle(14, H - 108, W - 28, 54);
        private readonly Rectangle _pwdConnectBtn = new Rectangle(W - 102, H - 94, 78, 28);
        private readonly Rectangle _pwdCancelBtn = new Rectangle(W - 134, H - 94, 26, 28);

        private readonly TextBox _pwdBox;
        private readonly List<WifiNet> _nets = new List<WifiNet>();
        private string _activeSsid = "";
        private int _activeSignal = -1;
        private string _statusMsg = "Memindai jaringan...";
        private bool _scanning;
        private int _scroll;
        private int _hoverKind; // 1=refresh, 2=disconnect, 3=settings, 4=pwdConnect, 5=pwdCancel, 100+i=row
        private WifiNet _pwdTarget;

        private readonly Font _hdrF = ShellFonts.Create(15f, true, true);
        private readonly Font _boldF = ShellFonts.Create(13f, true, true);
        private readonly Font _rowF = ShellFonts.Create(12.5f, true);
        private readonly Font _subF = ShellFonts.Create(11.5f);
        private readonly Font _tinyF = ShellFonts.Create(10.5f, true);
        private Bitmap _liveGlass;

        public WifiPopupForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; Size = new Size(W, H);

            _pwdBox = new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true,
                Font = ShellFonts.Create(12f),
                Location = new Point(24, H - 91),
                Size = new Size(W - 166, 24),
                Visible = false
            };
            _pwdBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SubmitPasswordConnect(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; ClosePasswordPrompt(); }
            };
            Controls.Add(_pwdBox);

            Deactivate += delegate { if (!ContainsFocus) { ClosePasswordPrompt(); Hide(); ReleaseGlass(); Native.TrimMemory(); } };
        }

        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }
        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void ToggleAt(int rightEdgeX, int topY)
        {
            if (Visible) { ClosePasswordPrompt(); Hide(); ReleaseGlass(); return; }
            ClosePasswordPrompt();
            _scroll = 0; _hoverKind = 0;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(Math.Max(scr.Left + 8, Math.Min(scr.Right - W - 8, rightEdgeX - W)), topY);
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, H), 14f);
            SyncPwdBoxTheme();
            Show(); Activate();
            StartScan(true);
        }

        private void SyncPwdBoxTheme()
        {
            bool light = ShellThemePalette.IsLight;
            _pwdBox.BackColor = light ? Color.White : Color.FromArgb(24, 30, 44);
            _pwdBox.ForeColor = light ? Color.FromArgb(24, 26, 34) : Color.White;
        }

        private void OpenPasswordPrompt(WifiNet net)
        {
            _pwdTarget = net;
            _pwdBox.Text = "";
            SyncPwdBoxTheme();
            _pwdBox.Visible = true;
            _pwdBox.Focus();
            Invalidate();
        }

        private void ClosePasswordPrompt()
        {
            _pwdTarget = null;
            _pwdBox.Text = "";
            _pwdBox.Visible = false;
            Invalidate();
        }

        private static void TriggerWlanScan()
        {
            IntPtr handle = IntPtr.Zero, listPtr = IntPtr.Zero;
            try
            {
                uint neg;
                if (WlanOpenHandle(2, IntPtr.Zero, out neg, out handle) != 0 || handle == IntPtr.Zero) return;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero) return;
                int count = Marshal.ReadInt32(listPtr, 0);
                if (count > 0)
                {
                    byte[] gBytes = new byte[16];
                    Marshal.Copy(new IntPtr(listPtr.ToInt64() + 8), gBytes, 0, 16);
                    Guid guid = new Guid(gBytes);
                    WlanScan(handle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
            finally
            {
                if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
                if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
            }
        }

        private static string RunNetsh(string args, int timeoutMs)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo("netsh", args)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                }))
                {
                    string txt = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(timeoutMs);
                    return txt ?? "";
                }
            }
            catch { return ""; }
        }

        private void StartScan(bool triggerHardwareScan)
        {
            if (_scanning) return;
            _scanning = true;
            _statusMsg = "Memindai Wi-Fi sekitar...";
            Invalidate();

            ThreadPool.QueueUserWorkItem(delegate
            {
                if (triggerHardwareScan) { TriggerWlanScan(); Thread.Sleep(450); }
                string ifaceTxt = RunNetsh("wlan show interfaces", 2000);
                string profTxt = RunNetsh("wlan show profiles", 2000);
                string netTxt = RunNetsh("wlan show networks mode=bssid", 2500);

                string curSsid = ""; int curSig = -1; bool connected = false;
                foreach (string raw in ifaceTxt.Split('\n'))
                {
                    string t = raw.Trim();
                    int c = t.IndexOf(':');
                    if (c <= 0) continue;
                    string k = t.Substring(0, c).Trim(), v = t.Substring(c + 1).Trim();
                    if (k.Equals("State", StringComparison.OrdinalIgnoreCase) && v.Equals("connected", StringComparison.OrdinalIgnoreCase)) connected = true;
                    else if (k.Equals("SSID", StringComparison.OrdinalIgnoreCase)) curSsid = v;
                    else if (k.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                    {
                        int pct; if (int.TryParse(v.Replace("%", "").Trim(), out pct)) curSig = pct;
                    }
                }
                if (!connected) { curSsid = ""; curSig = -1; }

                HashSet<string> saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<string> savedOrder = new List<string>();
                foreach (string raw in profTxt.Split('\n'))
                {
                    string t = raw.Trim();
                    int c = t.IndexOf(':');
                    if (c > 0 && t.IndexOf("Profile", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string nm = t.Substring(c + 1).Trim();
                        if (!string.IsNullOrEmpty(nm) && saved.Add(nm)) savedOrder.Add(nm);
                    }
                }

                Dictionary<string, WifiNet> bySsid = new Dictionary<string, WifiNet>(StringComparer.OrdinalIgnoreCase);
                WifiNet cur = null;
                foreach (string raw in netTxt.Split('\n'))
                {
                    string t = raw.Trim();
                    int c = t.IndexOf(':');
                    if (c <= 0) continue;
                    string k = t.Substring(0, c).Trim(), v = t.Substring(c + 1).Trim();
                    if (k.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
                    {
                        cur = null;
                        if (string.IsNullOrEmpty(v)) continue;
                        if (!bySsid.TryGetValue(v, out cur))
                        {
                            cur = new WifiNet { Ssid = v, Signal = 0, Secured = true, Saved = saved.Contains(v), VisibleNow = true };
                            bySsid[v] = cur;
                        }
                    }
                    else if (cur != null && k.Equals("Authentication", StringComparison.OrdinalIgnoreCase))
                    {
                        cur.Secured = v.IndexOf("Open", StringComparison.OrdinalIgnoreCase) < 0;
                    }
                    else if (cur != null && k.Equals("Signal", StringComparison.OrdinalIgnoreCase))
                    {
                        int pct; if (int.TryParse(v.Replace("%", "").Trim(), out pct) && pct > cur.Signal) cur.Signal = pct;
                    }
                }

                List<WifiNet> result = new List<WifiNet>();
                foreach (WifiNet n in bySsid.Values)
                {
                    if (!string.IsNullOrEmpty(curSsid) && string.Equals(n.Ssid, curSsid, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(n);
                }
                result.Sort(delegate(WifiNet a, WifiNet b)
                {
                    if (a.Saved != b.Saved) return a.Saved ? -1 : 1;
                    return b.Signal.CompareTo(a.Signal);
                });

                // Append saved profiles not currently listed so user can 1-click connect known networks even when Windows restricts scan list
                int extra = 0;
                foreach (string sp in savedOrder)
                {
                    if (extra >= 14) break;
                    if (!string.IsNullOrEmpty(curSsid) && string.Equals(sp, curSsid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (bySsid.ContainsKey(sp)) continue;
                    result.Add(new WifiNet { Ssid = sp, Signal = -1, Secured = true, Saved = true, VisibleNow = false });
                    extra++;
                }

                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke((Action)delegate
                    {
                        _activeSsid = curSsid; _activeSignal = curSig;
                        _nets.Clear(); _nets.AddRange(result);
                        _scroll = 0; _scanning = false;
                        _statusMsg = result.Count > 0 ? "Klik jaringan untuk menyambung" : "Tidak ada jaringan lain ditemukan";
                        Invalidate();
                    });
                }
            });
        }

        private void ConnectNetwork(WifiNet net, string password)
        {
            if (net == null || string.IsNullOrEmpty(net.Ssid)) return;
            ClosePasswordPrompt();
            _statusMsg = "Menyambungkan ke " + net.Ssid + "...";
            Invalidate();
            string ssid = net.Ssid;
            bool needProfile = !net.Saved;
            bool secured = net.Secured;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string tmpXml = null;
                try
                {
                    if (needProfile)
                    {
                        string escSsid = System.Security.SecurityElement.Escape(ssid);
                        string hexSsid = BitConverter.ToString(System.Text.Encoding.UTF8.GetBytes(ssid)).Replace("-", "");
                        string authBlock;
                        if (secured && !string.IsNullOrEmpty(password))
                        {
                            string escPwd = System.Security.SecurityElement.Escape(password);
                            authBlock = "<authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>" +
                                        "<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>" + escPwd + "</keyMaterial></sharedKey>";
                        }
                        else
                        {
                            authBlock = "<authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption>";
                        }
                        string xml = "<?xml version=\"1.0\"?><WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
                            "<name>" + escSsid + "</name><SSIDConfig><SSID><hex>" + hexSsid + "</hex><name>" + escSsid + "</name></SSID></SSIDConfig>" +
                            "<connectionType>ESS</connectionType><connectionMode>auto</connectionMode><MSM><security>" + authBlock + "</security></MSM></WLANProfile>";
                        tmpXml = Path.Combine(Path.GetTempPath(), "macshell_wlan_" + Guid.NewGuid().ToString("N") + ".xml");
                        File.WriteAllText(tmpXml, xml, System.Text.Encoding.UTF8);
                        RunNetsh("wlan add profile filename=\"" + tmpXml + "\" user=current", 2500);
                    }
                    RunNetsh("wlan connect name=\"" + ssid + "\" ssid=\"" + ssid + "\"", 3000);
                }
                finally
                {
                    if (tmpXml != null) { try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { } }
                }

                Thread.Sleep(1800);
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)delegate { StartScan(false); });
            });
        }

        private void DisconnectActive()
        {
            _statusMsg = "Memutuskan Wi-Fi...";
            Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                RunNetsh("wlan disconnect", 2000);
                Thread.Sleep(700);
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)delegate { StartScan(false); });
            });
        }

        private void SubmitPasswordConnect()
        {
            if (_pwdTarget == null) return;
            string pwd = _pwdBox.Text;
            if (string.IsNullOrEmpty(pwd) || pwd.Length < 8)
            {
                _statusMsg = "Password Wi-Fi minimal 8 karakter";
                Invalidate();
                return;
            }
            ConnectNetwork(_pwdTarget, pwd);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                if (_pwdTarget != null) ClosePasswordPrompt();
                else { Hide(); ReleaseGlass(); }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, W, H, _liveGlass);
            if (ShellThemePalette.IsLiquid)
            {
                using (GraphicsPath sp = Native.RoundedRect(new RectangleF(1f, 1f, W - 2f, H - 2f), 14f))
                using (SolidBrush sbScrim = new SolidBrush(Color.FromArgb(148, 12, 15, 23)))
                    g.FillPath(sbScrim, sp);
            }

            using (SolidBrush mb = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush sb = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                // Header
                using (SolidBrush badge = new SolidBrush(string.IsNullOrEmpty(_activeSsid) ? Color.FromArgb(100, 108, 124) : Color.FromArgb(0, 122, 255)))
                    g.FillEllipse(badge, 14, 15, 28, 28);
                DrawWifiBars(g, 20, 21, 16, string.IsNullOrEmpty(_activeSsid) ? 0 : 100, Color.White);
                g.DrawString("Wi-Fi", _hdrF, mb, new RectangleF(50, 14, 120, 30), lsf);

                // Refresh icon button
                using (GraphicsPath rp = Native.RoundedRect(_refreshBtn, 9))
                using (SolidBrush rbg = new SolidBrush(_hoverKind == 1 ? ShellThemePalette.HoverOverlay : ShellThemePalette.SubtlePillBg))
                    g.FillPath(rbg, rp);
                using (Pen rpen = new Pen(ShellThemePalette.TextMain, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawArc(rpen, _refreshBtn.X + 8, _refreshBtn.Y + 8, 14, 14, -40, 280);
                    g.DrawLine(rpen, _refreshBtn.X + 20, _refreshBtn.Y + 7, _refreshBtn.X + 22, _refreshBtn.Y + 12);
                    g.DrawLine(rpen, _refreshBtn.X + 17, _refreshBtn.Y + 11, _refreshBtn.X + 22, _refreshBtn.Y + 12);
                }

                // Active Connection Card
                using (GraphicsPath acp = Native.RoundedRect(_activeCard, 12))
                using (SolidBrush acbg = new SolidBrush(ShellThemePalette.CardBg))
                using (Pen acbd = new Pen(ShellThemePalette.CardBorder, 1f))
                { g.FillPath(acbg, acp); g.DrawPath(acbd, acp); }

                if (!string.IsNullOrEmpty(_activeSsid))
                {
                    DrawWifiBars(g, _activeCard.X + 12, _activeCard.Y + 19, 18, _activeSignal >= 0 ? _activeSignal : 80, Color.FromArgb(52, 199, 89));
                    g.DrawString(_activeSsid, _boldF, mb, new RectangleF(_activeCard.X + 38, _activeCard.Y + 9, _activeCard.Width - 124, 20), lsf);
                    string sub = _activeSignal >= 0 ? ("Terhubung • Sinyal " + _activeSignal + "%") : "Terhubung";
                    using (SolidBrush grn = new SolidBrush(Color.FromArgb(52, 199, 89)))
                        g.DrawString(sub, _subF, grn, new RectangleF(_activeCard.X + 38, _activeCard.Y + 30, _activeCard.Width - 124, 18), lsf);

                    using (GraphicsPath dp = Native.RoundedRect(_discBtn, 11))
                    using (SolidBrush dbg = new SolidBrush(_hoverKind == 2 ? Color.FromArgb(230, 255, 59, 48) : Color.FromArgb(56, 255, 59, 48)))
                        g.FillPath(dbg, dp);
                    g.DrawString("Putuskan", _tinyF, _hoverKind == 2 ? Brushes.White : mb, _discBtn, csf);
                }
                else
                {
                    DrawWifiBars(g, _activeCard.X + 12, _activeCard.Y + 19, 18, 0, ShellThemePalette.TextMuted);
                    g.DrawString("Tidak terhubung", _boldF, mb, new RectangleF(_activeCard.X + 38, _activeCard.Y + 9, _activeCard.Width - 52, 20), lsf);
                    g.DrawString("Pilih jaringan di bawah untuk sambung", _subF, sb, new RectangleF(_activeCard.X + 38, _activeCard.Y + 30, _activeCard.Width - 52, 18), lsf);
                }

                // Section label / status
                g.DrawString(_statusMsg, _tinyF, sb, new RectangleF(18, 116, W - 36, 16), lsf);

                // Available & Saved Networks List
                int maxVis = _pwdTarget != null ? 3 : VisibleRows;
                if (_nets.Count == 0 && !_scanning)
                {
                    g.DrawString("Klik Refresh atau buka Pengaturan Wi-Fi", _subF, sb, new RectangleF(16, ListTop + 34, W - 32, 24), csf);
                }
                else
                {
                    for (int i = 0; i < maxVis; i++)
                    {
                        int idx = _scroll + i;
                        if (idx >= _nets.Count) break;
                        WifiNet n = _nets[idx];
                        Rectangle rowR = new Rectangle(14, ListTop + i * RowH, W - 28, RowH - 4);
                        bool hov = _hoverKind == 100 + i;
                        bool selPwd = ReferenceEquals(n, _pwdTarget);
                        using (GraphicsPath rp = Native.RoundedRect(rowR, 10))
                        using (SolidBrush rbg = new SolidBrush(selPwd ? Color.FromArgb(62, 0, 122, 255) : (hov ? ShellThemePalette.CardHoverBg : ShellThemePalette.CardBg)))
                        using (Pen rbd = new Pen(selPwd ? Color.FromArgb(165, 0, 122, 255) : ShellThemePalette.CardBorder, 1f))
                        { g.FillPath(rbg, rp); g.DrawPath(rbd, rp); }

                        DrawWifiBars(g, rowR.X + 11, rowR.Y + 11, 16, n.Signal >= 0 ? n.Signal : 55, n.VisibleNow ? ShellThemePalette.TextMain : ShellThemePalette.TextMuted);
                        g.DrawString(n.Ssid, _rowF, mb, new RectangleF(rowR.X + 35, rowR.Y + 3, rowR.Width - 110, 18), lsf);
                        string meta = n.VisibleNow
                            ? ((n.Saved ? "Tersimpan" : (n.Secured ? "Terkunci" : "Terbuka")) + " • " + n.Signal + "%")
                            : "Tersimpan (klik sambung)";
                        g.DrawString(meta, _tinyF, sb, new RectangleF(rowR.X + 35, rowR.Y + 20, rowR.Width - 110, 15), lsf);

                        // Right action pill
                        Rectangle actR = new Rectangle(rowR.Right - 72, rowR.Y + 8, 62, 22);
                        using (GraphicsPath ap = Native.RoundedRect(actR, 9))
                        using (SolidBrush abg = new SolidBrush(hov ? Color.FromArgb(0, 122, 255) : ShellThemePalette.SubtlePillBg))
                            g.FillPath(abg, ap);
                        g.DrawString(n.Saved || !n.Secured ? "Sambung" : "Sandi", _tinyF, hov ? Brushes.White : mb, actR, csf);
                    }
                }

                // Inline Password Input Card (when clicking a new secured Wi-Fi)
                if (_pwdTarget != null)
                {
                    using (GraphicsPath pp = Native.RoundedRect(_pwdPanel, 11))
                    using (SolidBrush pbg = new SolidBrush(ShellThemePalette.CardBg))
                    using (Pen pbd = new Pen(Color.FromArgb(140, 0, 122, 255), 1.2f))
                    { g.FillPath(pbg, pp); g.DrawPath(pbd, pp); }
                    g.DrawString("Sandi untuk " + _pwdTarget.Ssid, _tinyF, sb, new RectangleF(_pwdPanel.X + 10, _pwdPanel.Y + 3, _pwdPanel.Width - 20, 14), lsf);

                    using (GraphicsPath cp = Native.RoundedRect(_pwdCancelBtn, 8))
                    using (SolidBrush cbg = new SolidBrush(_hoverKind == 5 ? ShellThemePalette.HoverOverlay : ShellThemePalette.SubtlePillBg))
                        g.FillPath(cbg, cp);
                    g.DrawString("X", _tinyF, mb, _pwdCancelBtn, csf);

                    using (GraphicsPath sp = Native.RoundedRect(_pwdConnectBtn, 8))
                    using (SolidBrush sbg = new SolidBrush(_hoverKind == 4 ? Color.FromArgb(36, 140, 255) : Color.FromArgb(0, 122, 255)))
                        g.FillPath(sbg, sp);
                    g.DrawString("Sambung", _tinyF, Brushes.White, _pwdConnectBtn, csf);
                }

                // Footer Settings button
                using (GraphicsPath bp = Native.RoundedRect(_setBtn, 10))
                using (SolidBrush bbg = new SolidBrush(_hoverKind == 3 ? ShellThemePalette.CardHoverBg : ShellThemePalette.CardBg))
                using (Pen bbd = new Pen(ShellThemePalette.CardBorder, 1f))
                { g.FillPath(bbg, bp); g.DrawPath(bbd, bp); }
                g.DrawString("Pengaturan Wi-Fi Windows...", _subF, mb, _setBtn, csf);
            }
        }

        private static void DrawWifiBars(Graphics g, int x, int y, int sz, int signal, Color col)
        {
            Color dim = Color.FromArgb(65, col);
            using (Pen p1 = new Pen(signal >= 70 ? col : dim, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (Pen p2 = new Pen(signal >= 35 ? col : dim, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (SolidBrush dot = new SolidBrush(signal > 0 ? col : dim))
            {
                g.DrawArc(p1, x, y, sz, sz, 225, 90);
                g.DrawArc(p2, x + sz * 0.22f, y + sz * 0.22f, sz * 0.56f, sz * 0.56f, 225, 90);
                g.FillEllipse(dot, x + sz * 0.40f, y + sz * 0.72f, sz * 0.20f, sz * 0.20f);
            }
        }

        private int Hit(Point pt)
        {
            if (_refreshBtn.Contains(pt)) return 1;
            if (!string.IsNullOrEmpty(_activeSsid) && _discBtn.Contains(pt)) return 2;
            if (_setBtn.Contains(pt)) return 3;
            if (_pwdTarget != null)
            {
                if (_pwdConnectBtn.Contains(pt)) return 4;
                if (_pwdCancelBtn.Contains(pt)) return 5;
            }
            int maxVis = _pwdTarget != null ? 3 : VisibleRows;
            for (int i = 0; i < maxVis; i++)
            {
                if (_scroll + i >= _nets.Count) break;
                if (new Rectangle(14, ListTop + i * RowH, W - 28, RowH - 4).Contains(pt)) return 100 + i;
            }
            return 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h != _hoverKind) { _hoverKind = h; Cursor = h > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int maxVis = _pwdTarget != null ? 3 : VisibleRows;
            int maxScroll = Math.Max(0, _nets.Count - maxVis);
            int next = Math.Max(0, Math.Min(maxScroll, _scroll + (e.Delta > 0 ? -1 : 1)));
            if (next != _scroll) { _scroll = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int h = Hit(e.Location);
            if (h == 1) StartScan(true);
            else if (h == 2) DisconnectActive();
            else if (h == 3) { ClosePasswordPrompt(); Hide(); Native.OpenUri("ms-settings:network-wifi"); }
            else if (h == 4) SubmitPasswordConnect();
            else if (h == 5) ClosePasswordPrompt();
            else if (h >= 100)
            {
                int idx = _scroll + (h - 100);
                if (idx >= 0 && idx < _nets.Count)
                {
                    WifiNet chosen = _nets[idx];
                    if (chosen.Saved || !chosen.Secured) ConnectNetwork(chosen, null);
                    else OpenPasswordPrompt(chosen);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _pwdBox.Dispose(); _hdrF.Dispose(); _boldF.Dispose(); _rowF.Dispose(); _subF.Dispose(); _tinyF.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Clean macOS Win+P Display / Projector Switcher.
    internal sealed class ProjectPopupForm : Form
    {
        private const int W = 286, H = 294;
        private static readonly string[] Labels = { "Layar PC saja", "Duplikat", "Perluas (Extend)", "Layar kedua saja" };
        private static readonly string[] Args = { "/internal", "/clone", "/extend", "/external" };
        private int _selected, _hoverIdx = -1;
        private readonly Rectangle[] _rows = { new Rectangle(12, 46, 262, 46), new Rectangle(12, 98, 262, 46), new Rectangle(12, 150, 262, 46), new Rectangle(12, 202, 262, 46) };
        private readonly Rectangle _moreRect = new Rectangle(12, 254, 262, 30);
        private readonly Font _hdrF = ShellFonts.Create(13.5f, true, true);
        private readonly Font _rowF = ShellFonts.Create(12.5f, true);
        private readonly Font _subF = ShellFonts.Create(11f);
        private Bitmap _liveGlass;

        public ProjectPopupForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; Size = new Size(W, H);
            Deactivate += delegate { Hide(); ReleaseGlass(); Native.TrimMemory(); };
        }
        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }
        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }
        internal static int NextIndex(int cur, int delta) { int c = Labels.Length; return ((cur + delta) % c + c) % c; }

        public void TriggerOrCycle(int rightX, int topY)
        {
            if (Visible) { _selected = NextIndex(_selected, 1); Invalidate(); return; }
            if (Screen.AllScreens.Length > 1) _selected = 2;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(Math.Max(scr.Left + 8, Math.Min(scr.Right - W - 8, rightX - W)), topY);
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, H), 14f);
            _hoverIdx = -1; Invalidate(); Show(); Activate(); Focus();
        }

        private void Apply(int idx) { if (idx < 0 || idx >= Args.Length) return; _selected = idx; Hide(); Native.SetDisplayProjectMode(Args[idx]); Native.TrimMemory(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Hide(); Native.TrimMemory(); }
            else if (e.KeyCode == Keys.Down) { _selected = NextIndex(_selected, 1); Invalidate(); }
            else if (e.KeyCode == Keys.Up) { _selected = NextIndex(_selected, -1); Invalidate(); }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) Apply(_selected);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, W, H, _liveGlass);
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (SolidBrush mainBr = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush muted = new SolidBrush(ShellThemePalette.TextMuted))
            {
                g.DrawString("Proyektor", _hdrF, mainBr, new RectangleF(16, 12, 160, 24), lsf);
                for (int i = 0; i < _rows.Length; i++)
                {
                    Rectangle r = _rows[i]; bool sel = i == _selected, hov = i == _hoverIdx;
                    using (GraphicsPath rp = Native.RoundedRect(r, 11))
                    using (SolidBrush rbg = new SolidBrush(sel ? Color.FromArgb(ShellThemePalette.IsLight ? 42 : 70, 0, 122, 255) : (hov ? ShellThemePalette.CardHoverBg : ShellThemePalette.CardBg)))
                    using (Pen rbd = new Pen(sel ? Color.FromArgb(140, 0, 122, 255) : ShellThemePalette.CardBorder, 1f))
                    { g.FillPath(rbg, rp); g.DrawPath(rbd, rp); }
                    ControlCenterPopup.DrawProjectIcon(g, r.X + 30f, r.Y + r.Height / 2f, i, sel ? Color.FromArgb(0, 122, 255) : ShellThemePalette.TextMain);
                    g.DrawString(Labels[i], _rowF, mainBr, new RectangleF(r.X + 54, r.Y, r.Width - 64, r.Height), lsf);
                }
                using (Pen sep = new Pen(ShellThemePalette.Divider, 1f)) g.DrawLine(sep, 16, 250, W - 16, 250);
                if (_hoverIdx == 99) using (GraphicsPath mp = Native.RoundedRect(_moreRect, 8)) using (SolidBrush mbg = new SolidBrush(ShellThemePalette.HoverOverlay)) g.FillPath(mbg, mp);
                g.DrawString("Pengaturan Tampilan...", _subF, _hoverIdx == 99 ? mainBr : muted, new RectangleF(_moreRect.X + 8, _moreRect.Y, _moreRect.Width - 16, _moreRect.Height), lsf);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int n = -1; for (int i = 0; i < _rows.Length; i++) if (_rows[i].Contains(e.Location)) { n = i; break; }
            if (n == -1 && _moreRect.Contains(e.Location)) n = 99;
            if (n != _hoverIdx) { _hoverIdx = n; Cursor = n != -1 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _rows.Length; i++) if (_rows[i].Contains(e.Location)) { Apply(i); return; }
            if (_moreRect.Contains(e.Location)) { Hide(); Native.OpenUri("ms-settings:display"); }
        }
        protected override void Dispose(bool disposing) { if (disposing) { ReleaseGlass(); _hdrF.Dispose(); _rowF.Dispose(); _subF.Dispose(); } base.Dispose(disposing); }
    }

    // Instant, 60FPS smooth macOS Launchpad / App Drawer (pre-warmed async icons + smooth fade-in, zero UI-thread stall).
    internal sealed class AppDrawerPopup : Form
    {
        private const int W = 780, H = 564, Cols = 6, VisibleRows = 4, CellW = 122, CellH = 110, GridX = 24, GridY = 78;
        private readonly Action _onSettings;
        private readonly Action _onExit;
        private readonly System.Windows.Forms.Timer _caretTimer;
        private readonly System.Windows.Forms.Timer _fadeTimer;
        private string _query = "";
        private bool _caretOn = true;
        private List<AppItem> _apps = new List<AppItem>();
        private int _scrollRow, _selectedIdx, _hoverIdx = -1;
        private int _fadeStep;
        private int _iconLoadBusy;

        private readonly Font _searchF = ShellFonts.Create(15.5f);
        private readonly Font _nameF = ShellFonts.Create(13f, true);
        private readonly Font _metaF = ShellFonts.Create(12f);
        private Bitmap _liveGlass;

        public AppDrawerPopup(Action onSettings, Action onExit)
        {
            _onSettings = onSettings; _onExit = onExit;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; Size = new Size(W, H);
            _caretTimer = new System.Windows.Forms.Timer { Interval = 520 };
            _caretTimer.Tick += delegate { if (!Visible) { _caretTimer.Stop(); return; } _caretOn = !_caretOn; Invalidate(new Rectangle(0, 0, W, 68)); };
            _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _fadeTimer.Tick += delegate
            {
                if (!Visible) { _fadeTimer.Stop(); return; }
                _fadeStep++;
                double t = Math.Min(1.0, _fadeStep / 6.0);
                double eased = 1.0 - (1.0 - t) * (1.0 - t) * (1.0 - t); // smooth cubic ease-out (~96ms)
                Opacity = eased;
                if (t >= 1.0) _fadeTimer.Stop();
            };
            Deactivate += delegate { HidePopup(); };
        }

        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }

        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void ToggleAt(int x, int y)
        {
            if (Visible) { HidePopup(); return; }
            _query = ""; _scrollRow = 0; _hoverIdx = -1; _caretOn = true;
            RefreshFilter();
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(scr.Left + (scr.Width - W) / 2, Math.Max(y, scr.Top + (scr.Height - H) / 2 - 20));
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, H), 16f);
            _fadeStep = 0;
            Opacity = 0.01;
            _caretTimer.Start();
            Show(); Activate(); Focus();
            _fadeTimer.Start();
            LoadVisibleIconsAsync();
        }

        private void HidePopup()
        {
            _caretTimer.Stop();
            _fadeTimer.Stop();
            if (Visible) { Hide(); ReleaseGlass(); }
        }

        private void LoadVisibleIconsAsync()
        {
            if (Interlocked.CompareExchange(ref _iconLoadBusy, 1, 0) != 0) return;
            List<AppItem> snap = new List<AppItem>(_apps);
            int start = _scrollRow * Cols;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool loadedAny = false;
                    int end = Math.Min(snap.Count, start + Cols * (VisibleRows + 1));
                    for (int i = Math.Max(0, start); i < end; i++)
                    {
                        AppItem a = snap[i];
                        if (a.IconBitmap == null)
                        {
                            a.IconBitmap = AppCatalog.LoadAppIcon(a.TargetPath, a.Name, 64);
                            loadedAny = true;
                        }
                    }
                    if (loadedAny && !IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)delegate { if (!IsDisposed && Visible) Invalidate(); });
                }
                catch { }
                finally { Interlocked.Exchange(ref _iconLoadBusy, 0); }
            });
        }

        private void RefreshFilter()
        {
            List<AppItem> all = AppCatalog.GetCachedStartMenuApps();
            string q = _query.Trim();
            _apps = string.IsNullOrEmpty(q) ? all : AppCatalog.SearchApps(all, q, 60);
            _scrollRow = 0; _selectedIdx = _apps.Count > 0 ? 0 : -1; _hoverIdx = -1;
            Invalidate();
            if (Visible) LoadVisibleIconsAsync();
        }

        internal static int MoveGridSelection(int cur, int count, int cols, Keys key)
        {
            if (count <= 0) return -1;
            if (cur < 0 || cur >= count) return 0;
            if (key == Keys.Right) return Math.Min(count - 1, cur + 1);
            if (key == Keys.Left) return Math.Max(0, cur - 1);
            if (key == Keys.Down) return Math.Min(count - 1, cur + cols);
            if (key == Keys.Up) return Math.Max(0, cur - cols);
            return cur;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if ((k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right) && _apps.Count > 0)
            {
                int n = MoveGridSelection(_selectedIdx, _apps.Count, Cols, k);
                if (n != _selectedIdx)
                {
                    _selectedIdx = n;
                    int row = _selectedIdx / Cols;
                    if (row < _scrollRow) _scrollRow = row;
                    else if (row >= _scrollRow + VisibleRows) _scrollRow = row - VisibleRows + 1;
                    Invalidate();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HidePopup(); }
            else if (e.KeyCode == Keys.Back && _query.Length > 0) { e.SuppressKeyPress = true; _query = e.Control ? "" : _query.Substring(0, _query.Length - 1); RefreshFilter(); }
            else if (e.KeyCode == Keys.Enter && _apps.Count > 0)
            {
                e.SuppressKeyPress = true;
                AppItem pick = _apps[Math.Max(0, Math.Min(_apps.Count - 1, _selectedIdx))];
                HidePopup();
                AppCatalog.Launch(pick, null, null, _onSettings);
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsControl(e.KeyChar) && _query.Length < 40) { _query += e.KeyChar; _caretOn = true; RefreshFilter(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int maxScroll = Math.Max(0, (int)Math.Ceiling(_apps.Count / (double)Cols) - VisibleRows);
            _scrollRow = Math.Max(0, Math.Min(maxScroll, _scrollRow + (e.Delta < 0 ? 1 : -1)));
            Invalidate();
            LoadVisibleIconsAsync();
        }

        private int HitApp(Point pt)
        {
            int rx = pt.X - GridX, ry = pt.Y - GridY;
            if (rx < 0 || ry < 0) return -1;
            int col = rx / CellW, row = ry / CellH;
            if (col >= Cols || row >= VisibleRows) return -1;
            int idx = (_scrollRow + row) * Cols + col;
            return idx < _apps.Count ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitApp(e.Location);
            if (h != _hoverIdx) { _hoverIdx = h; if (h >= 0) _selectedIdx = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitApp(e.Location);
            if (idx >= 0 && idx < _apps.Count) { AppItem a = _apps[idx]; HidePopup(); AppCatalog.Launch(a, null, null, _onSettings); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, W, H, _liveGlass);

            Color fgMain = ShellThemePalette.TextMain;
            Rectangle searchBox = new Rectangle(GridX, 16, W - GridX * 2, 46);
            using (GraphicsPath sp = Native.RoundedRect(searchBox, 23))
            using (SolidBrush sbg = new SolidBrush(ShellThemePalette.CardBg))
            using (Pen sbd = new Pen(ShellThemePalette.CardBorder, 1f))
            { g.FillPath(sbg, sp); g.DrawPath(sbd, sp); }

            using (Pen spen = new Pen(Color.FromArgb(200, fgMain), 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            { g.DrawEllipse(spen, searchBox.Left + 18, searchBox.Top + 15, 12, 12); g.DrawLine(spen, searchBox.Left + 28, searchBox.Top + 25, searchBox.Left + 34, searchBox.Top + 31); }

            using (SolidBrush mainBr = new SolidBrush(fgMain))
            using (SolidBrush mutedBr = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                RectangleF textR = new RectangleF(searchBox.Left + 44, searchBox.Top, searchBox.Width - 60, searchBox.Height);
                if (_query.Length > 0) g.DrawString(_query, _searchF, mainBr, textR, lsf);
                if (_caretOn)
                {
                    float tw = _query.Length == 0 ? 0f : Math.Min(textR.Width - 2, g.MeasureString(_query, _searchF, 1000, StringFormat.GenericTypographic).Width);
                    using (Pen cp = new Pen(Color.FromArgb(0, 122, 255), 2f)) g.DrawLine(cp, textR.Left + tw + 1, searchBox.Top + 12, textR.Left + tw + 1, searchBox.Bottom - 12);
                }

                // Spacious macOS Launchpad 6x4 icon grid
                int start = _scrollRow * Cols;
                for (int slot = 0; slot < Cols * VisibleRows; slot++)
                {
                    int idx = start + slot;
                    if (idx >= _apps.Count) break;
                    int col = slot % Cols, row = slot / Cols;
                    Rectangle cell = new Rectangle(GridX + col * CellW, GridY + row * CellH, CellW - 8, CellH - 8);
                    bool sel = idx == _selectedIdx, hov = idx == _hoverIdx;
                    if (sel || hov)
                    {
                        using (GraphicsPath cp = Native.RoundedRect(cell, 14))
                        using (SolidBrush hbr = new SolidBrush(sel ? ShellThemePalette.CardHoverBg : ShellThemePalette.HoverOverlay))
                        using (Pen rim = new Pen(ShellThemePalette.CardBorder, 1f))
                        { g.FillPath(hbr, cp); if (sel) g.DrawPath(rim, cp); }
                    }
                    AppItem app = _apps[idx];
                    Rectangle icoR = new Rectangle(cell.X + (cell.Width - 58) / 2, cell.Y + 10, 58, 58);
                    if (app.IconBitmap != null)
                        g.DrawImage(app.IconBitmap, icoR);
                    else
                    {
                        using (GraphicsPath ph = Native.RoundedRect(icoR, 13))
                        using (SolidBrush pbr = new SolidBrush(ShellThemePalette.SubtlePillBg))
                            g.FillPath(pbr, ph);
                    }
                    g.DrawString(app.Name, _nameF, mainBr, new RectangleF(cell.X + 4, cell.Y + 72, cell.Width - 8, 24), csf);
                }

                int totalRows = (int)Math.Ceiling(_apps.Count / (double)Cols);
                string footer = totalRows > VisibleRows ? "Scroll untuk melihat aplikasi lainnya  ·  Esc tutup" : "Esc untuk tutup";
                g.DrawString(footer, _metaF, mutedBr, new RectangleF(0, H - 34, W, 24), csf);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _caretTimer.Stop(); _caretTimer.Dispose(); _fadeTimer.Stop(); _fadeTimer.Dispose(); _searchF.Dispose(); _nameF.Dispose(); _metaF.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Authentic macOS Dock Multi-Window Switcher popup: lists all open windows for a Dock app with 1-click focus, close button, and "+ New Window".
    internal sealed class WindowListPopup : Form
    {
        private const int W = 312, RowH = 38;
        private readonly List<Native.OpenWindowInfo> _wins = new List<Native.OpenWindowInfo>();
        private string _appName = "";
        private Action _onNewWindow;
        private int _hoverRow = -1; // -2 = newWindow, 0..N = row
        private bool _hoverClose;
        private Bitmap _liveGlass;

        private readonly Font _hdrF = ShellFonts.Create(13.5f, true, true);
        private readonly Font _rowF = ShellFonts.Create(12.5f, true);
        private readonly Font _subF = ShellFonts.Create(11f);

        public WindowListPopup()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; Size = new Size(W, 180);
            Deactivate += delegate { HidePopup(); };
        }

        private void HidePopup()
        {
            if (Visible) Hide();
            ReleaseGlass();
            Native.TrimMemory();
        }

        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }
        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void ShowAbove(string appName, List<Native.OpenWindowInfo> wins, Action onNewWindow, int anchorCenterX, int anchorTopY)
        {
            _appName = appName ?? "Aplikasi";
            _onNewWindow = onNewWindow;
            _wins.Clear();
            if (wins != null)
            {
                int lim = Math.Min(8, wins.Count);
                for (int i = 0; i < lim; i++) _wins.Add(wins[i]);
            }
            if (_wins.Count == 0) { HidePopup(); return; }

            int h = 44 + _wins.Count * RowH + 40;
            Size = new Size(W, h);
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int x = Math.Max(scr.Left + 10, Math.Min(scr.Right - W - 10, anchorCenterX - W / 2));
            int y = Math.Max(scr.Top + 52, anchorTopY - h - 10);
            Location = new Point(x, y);

            _hoverRow = -1; _hoverClose = false;
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, h), 14f);
            Invalidate(); Show(); Activate(); Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) HidePopup();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, Width, Height, _liveGlass);

            using (SolidBrush mainBr = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush mutedBr = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(_appName + "  (" + _wins.Count + " jendela)", _hdrF, mainBr, new RectangleF(14, 10, Width - 28, 24), lsf);
                using (Pen div = new Pen(ShellThemePalette.Divider, 1f)) g.DrawLine(div, 12, 38, Width - 12, 38);

                for (int i = 0; i < _wins.Count; i++)
                {
                    Native.OpenWindowInfo w = _wins[i];
                    Rectangle rowR = new Rectangle(10, 44 + i * RowH, Width - 20, RowH - 4);
                    Rectangle closeR = new Rectangle(rowR.Right - 28, rowR.Y + 6, 22, 22);
                    bool hov = (_hoverRow == i);
                    if (hov)
                    {
                        using (GraphicsPath rp = Native.RoundedRect(rowR, 9))
                        using (SolidBrush rbg = new SolidBrush(ShellThemePalette.CardHoverBg))
                            g.FillPath(rbg, rp);
                    }
                    using (SolidBrush dot = new SolidBrush(w.Minimized ? ShellThemePalette.TextMuted : Color.FromArgb(0, 122, 255)))
                        g.FillEllipse(dot, rowR.X + 10, rowR.Y + 13, 7, 7);
                    g.DrawString(w.Title, _rowF, mainBr, new RectangleF(rowR.X + 24, rowR.Y, rowR.Width - 58, rowR.Height), lsf);

                    if (hov)
                    {
                        using (GraphicsPath cp = Native.RoundedRect(closeR, 7))
                        using (SolidBrush cbg = new SolidBrush(_hoverClose ? Color.FromArgb(225, 255, 59, 48) : ShellThemePalette.SubtlePillBg))
                            g.FillPath(cbg, cp);
                        g.DrawString("x", _subF, _hoverClose ? Brushes.White : mainBr, closeR, csf);
                    }
                }

                Rectangle newBtn = new Rectangle(10, Height - 34, Width - 20, 26);
                using (GraphicsPath np = Native.RoundedRect(newBtn, 8))
                using (SolidBrush nbg = new SolidBrush(_hoverRow == -2 ? Color.FromArgb(0, 122, 255) : ShellThemePalette.SubtlePillBg))
                    g.FillPath(nbg, np);
                g.DrawString("+ Buka Jendela Baru", _subF, _hoverRow == -2 ? Brushes.White : mainBr, newBtn, csf);
            }
        }

        private void HitTest(Point pt, out int row, out bool onClose)
        {
            row = -1; onClose = false;
            Rectangle newBtn = new Rectangle(10, Height - 34, Width - 20, 26);
            if (newBtn.Contains(pt)) { row = -2; return; }
            for (int i = 0; i < _wins.Count; i++)
            {
                Rectangle rowR = new Rectangle(10, 44 + i * RowH, Width - 20, RowH - 4);
                if (rowR.Contains(pt))
                {
                    row = i;
                    Rectangle closeR = new Rectangle(rowR.Right - 28, rowR.Y + 6, 22, 22);
                    onClose = closeR.Contains(pt);
                    return;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int r; bool c;
            HitTest(e.Location, out r, out c);
            if (r != _hoverRow || c != _hoverClose)
            {
                _hoverRow = r; _hoverClose = c;
                Cursor = r != -1 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int r; bool c;
            HitTest(e.Location, out r, out c);
            if (r == -2)
            {
                HidePopup();
                if (_onNewWindow != null) _onNewWindow();
                return;
            }
            if (r >= 0 && r < _wins.Count)
            {
                IntPtr h = _wins[r].Hwnd;
                if (c)
                {
                    Native.CloseWindowGraceful(h);
                    _wins.RemoveAt(r);
                    if (_wins.Count == 0) HidePopup();
                    else Invalidate();
                }
                else
                {
                    HidePopup();
                    Native.ForceFocusWindow(h);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _hdrF.Dispose(); _rowF.Dispose(); _subF.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Authentic macOS Screen Time Spectrum Popup: 100% local daily app usage with colorful stacked spectrum bar & top apps list.
    internal sealed class ScreenTimePopup : Form
    {
        private const int W = 336, H = 392;
        private List<ScreenTimeTracker.AppUsageEntry> _entries = new List<ScreenTimeTracker.AppUsageEntry>();
        private int _totalSec;
        private bool _hoverReset;
        private readonly Rectangle _resetBtn = new Rectangle(W - 116, H - 40, 102, 26);
        private Bitmap _liveGlass;

        private readonly Font _hdrF = ShellFonts.Create(13.5f, true, true);
        private readonly Font _bigF = ShellFonts.Create(30f, true, true);
        private readonly Font _subF = ShellFonts.Create(11.5f);
        private readonly Font _rowF = ShellFonts.Create(12.5f, true);
        private readonly Font _valF = ShellFonts.Create(12f, true);

        public ScreenTimePopup()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true; Size = new Size(W, H);
            Deactivate += delegate { HidePopup(); };
        }

        private void HidePopup() { if (Visible) Hide(); ReleaseGlass(); Native.TrimMemory(); }
        private void ReleaseGlass() { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } }
        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void ToggleAt(int leftX, int topY)
        {
            if (Visible) { HidePopup(); return; }
            _entries = ScreenTimeTracker.GetTodaySnapshot(out _totalSec);
            _hoverReset = false;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(Math.Max(scr.Left + 8, Math.Min(scr.Right - W - 8, leftX)), topY);
            ReleaseGlass();
            if (ShellThemePalette.IsLiquid) _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, H), 16f);
            Invalidate(); Show(); Activate(); Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Escape) HidePopup(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, W, H, _liveGlass);

            using (SolidBrush mainBr = new SolidBrush(ShellThemePalette.TextMain))
            using (SolidBrush mutedBr = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat rsf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                string dayTxt = DateTime.Today.ToString("dddd, d MMMM", CultureInfo.GetCultureInfo("id-ID"));
                if (dayTxt.Length > 0) dayTxt = char.ToUpper(dayTxt[0]) + dayTxt.Substring(1);
                g.DrawString("Screen Time Hari Ini", _hdrF, mainBr, new RectangleF(16, 14, 180, 22), lsf);
                g.DrawString(dayTxt, _subF, mutedBr, new RectangleF(W - 146, 14, 130, 22), rsf);

                // Big total screen time + Spectrum Bar Card
                Rectangle sumCard = new Rectangle(14, 44, W - 28, 86);
                using (GraphicsPath sp = Native.RoundedRect(sumCard, 13))
                using (SolidBrush sbg = new SolidBrush(ShellThemePalette.CardBg))
                using (Pen sbd = new Pen(ShellThemePalette.CardBorder, 1f))
                { g.FillPath(sbg, sp); g.DrawPath(sbd, sp); }

                g.DrawString(ScreenTimeTracker.FormatDuration(_totalSec), _bigF, mainBr, new RectangleF(sumCard.X + 14, sumCard.Y + 8, sumCard.Width - 28, 38), lsf);

                // Colorful stacked macOS Spectrum Bar
                Rectangle barR = new Rectangle(sumCard.X + 14, sumCard.Y + 56, sumCard.Width - 28, 16);
                using (GraphicsPath bp = Native.RoundedRect(barR, 8))
                using (SolidBrush track = new SolidBrush(ShellThemePalette.SubtlePillBg))
                {
                    g.FillPath(track, bp);
                    if (_totalSec > 0 && _entries.Count > 0)
                    {
                        g.SetClip(bp);
                        float cx = barR.X;
                        int segs = Math.Min(6, _entries.Count);
                        for (int i = 0; i < segs; i++)
                        {
                            float sw = barR.Width * (_entries[i].Seconds / (float)_totalSec);
                            if (sw < 3f) sw = 3f;
                            using (SolidBrush segBr = new SolidBrush(_entries[i].AccentColor))
                                g.FillRectangle(segBr, cx, barR.Y, sw + 0.5f, barR.Height);
                            cx += sw;
                        }
                        if (cx < barR.Right)
                        {
                            using (SolidBrush restBr = new SolidBrush(Color.FromArgb(120, 140, 165)))
                                g.FillRectangle(restBr, cx, barR.Y, barR.Right - cx, barR.Height);
                        }
                        g.ResetClip();
                    }
                }

                // Top 6 apps list
                int y = 144;
                if (_entries.Count == 0)
                {
                    g.DrawString("Belum ada data pemakaian hari ini.", _rowF, mutedBr, new RectangleF(16, y + 54, W - 32, 26), csf);
                }
                else
                {
                    int maxRows = Math.Min(6, _entries.Count);
                    int maxSec = Math.Max(1, _entries[0].Seconds);
                    for (int i = 0; i < maxRows; i++)
                    {
                        ScreenTimeTracker.AppUsageEntry it = _entries[i];
                        int ry = y + i * 33;
                        using (SolidBrush dot = new SolidBrush(it.AccentColor))
                            g.FillEllipse(dot, 18, ry + 8, 9, 9);
                        g.DrawString(it.AppName, _rowF, mainBr, new RectangleF(34, ry, 180, 22), lsf);
                        g.DrawString(ScreenTimeTracker.FormatDuration(it.Seconds), _valF, mutedBr, new RectangleF(W - 102, ry, 86, 22), rsf);

                        Rectangle mb = new Rectangle(34, ry + 23, W - 50, 4);
                        using (GraphicsPath mp = Native.RoundedRect(mb, 2))
                        using (SolidBrush mbg = new SolidBrush(ShellThemePalette.SubtlePillBg))
                            g.FillPath(mbg, mp);
                        int fw = Math.Max(6, (int)Math.Round(mb.Width * (it.Seconds / (float)maxSec)));
                        using (GraphicsPath fp = Native.RoundedRect(new Rectangle(mb.X, mb.Y, fw, mb.Height), 2))
                        using (SolidBrush fbr = new SolidBrush(it.AccentColor))
                            g.FillPath(fbr, fp);
                    }
                }

                g.DrawString("100% lokal di perangkat", _subF, mutedBr, new RectangleF(16, H - 38, 170, 22), lsf);
                using (GraphicsPath rp = Native.RoundedRect(_resetBtn, 9))
                using (SolidBrush rbg = new SolidBrush(_hoverReset ? Color.FromArgb(225, 255, 59, 48) : ShellThemePalette.SubtlePillBg))
                    g.FillPath(rbg, rp);
                g.DrawString("Reset Hari Ini", _subF, _hoverReset ? Brushes.White : mainBr, _resetBtn, csf);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = _resetBtn.Contains(e.Location);
            if (h != _hoverReset) { _hoverReset = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(_resetBtn); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && _resetBtn.Contains(e.Location))
            {
                ScreenTimeTracker.ResetToday();
                _entries = ScreenTimeTracker.GetTodaySnapshot(out _totalSec);
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ReleaseGlass(); _hdrF.Dispose(); _bigF.Dispose(); _subF.Dispose(); _rowF.Dispose(); _valF.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
