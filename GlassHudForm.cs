using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Spaces Liquid Glass HUD overlay for Virtual Desktop switching (Win+Ctrl+Left/Right/D/F4).
    // Click-through (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE), smooth alpha fade-out, 0% idle CPU.
    internal sealed class GlassHudForm : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;

        private readonly System.Windows.Forms.Timer _fadeTimer;
        private readonly System.Windows.Forms.Timer _delayTimer;

        private bool _enabled = true;
        private int _spaceIdx = 1, _spaceTotal = 1;
        private int _holdTicks;
        private byte _alpha = 255;

        private Bitmap _canvas;
        private Bitmap _glassBg;
        private Rectangle _lastRect;

        private Font _titleF = ShellFonts.Create(13f, true, true);

        public void ReloadFonts()
        {
            if (_titleF != null) _titleF.Dispose();
            _titleF = ShellFonts.Create(13f, true, true);
        }

        public GlassHudForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(232, 58);

            _delayTimer = new System.Windows.Forms.Timer { Interval = 140 };
            _delayTimer.Tick += delegate
            {
                _delayTimer.Stop();
                if (_enabled) ReadAndShowSpace();
            };

            _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _fadeTimer.Tick += delegate { StepFade(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!enabled) HideHud();
        }

        public void NotifySpaceKey()
        {
            if (!_enabled || IsDisposed) return;
            _delayTimer.Stop();
            _delayTimer.Start();
        }

        private void ReadAndShowSpace()
        {
            int cur, total;
            if (!Native.GetVirtualDesktopInfo(out cur, out total)) return;
            _spaceIdx = cur;
            _spaceTotal = Math.Max(1, total);
            PresentHud(232, 58);
        }

        private void PresentHud(int w, int h)
        {
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int x = scr.Left + (scr.Width - w) / 2;
            int y = scr.Top + 56;
            Rectangle target = new Rectangle(x, y, w, h);

            bool needNewGlass = !Visible || _glassBg == null || _lastRect != target;
            _lastRect = target;
            if (needNewGlass)
            {
                ReleaseGlass();
                if (ShellThemePalette.IsLiquid)
                    _glassBg = LiquidGlassEngine.CaptureAndRenderLiveGlass(target, h / 2f);
            }

            _alpha = 255;
            _holdTicks = 80; // ~1.3s hold before smooth fade
            if (!IsHandleCreated) CreateHandle();
            RenderHud(target);
            if (!Visible) Show();
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
            Native.BlitLayeredBitmapAlpha(Handle, _canvas, x, y, _alpha);
            if (!_fadeTimer.Enabled) _fadeTimer.Start();
        }

        private void StepFade()
        {
            if (!Visible || _canvas == null) { _fadeTimer.Stop(); return; }
            if (_holdTicks > 0) { _holdTicks--; return; }
            int next = _alpha - 18;
            if (next <= 0) { HideHud(); return; }
            _alpha = (byte)next;
            Native.BlitLayeredBitmapAlpha(Handle, _canvas, _lastRect.X, _lastRect.Y, _alpha);
        }

        private void HideHud()
        {
            _fadeTimer.Stop();
            if (Visible) Hide();
            ReleaseGlass();
        }

        private void ReleaseGlass()
        {
            if (_glassBg != null) { _glassBg.Dispose(); _glassBg = null; }
        }

        private void RenderHud(Rectangle rect)
        {
            int w = rect.Width, h = rect.Height;
            if (_canvas == null || _canvas.Width != w || _canvas.Height != h)
            {
                if (_canvas != null) _canvas.Dispose();
                _canvas = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            }

            bool isLight = ShellThemePalette.IsLight;
            bool isLiquid = ShellThemePalette.IsLiquid;
            Color fgMain = isLight ? Color.FromArgb(22, 26, 36) : Color.White;
            float rad = h / 2f;

            using (Graphics g = Graphics.FromImage(_canvas))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;

                RectangleF pill = new RectangleF(1f, 1f, w - 2f, h - 2f);
                using (GraphicsPath pp = Native.RoundedRect(pill, rad - 1f))
                {
                    if (isLiquid && _glassBg != null)
                    {
                        g.SetClip(pp);
                        g.DrawImageUnscaled(_glassBg, 0, 0);
                        g.ResetClip();
                        using (Pen rim = new Pen(Color.FromArgb(160, 255, 255, 255), 1.2f))
                            g.DrawPath(rim, pp);
                    }
                    else
                    {
                        using (LinearGradientBrush bg = new LinearGradientBrush(pill, ShellThemePalette.BgTop, ShellThemePalette.BgBottom, LinearGradientMode.Vertical))
                            g.FillPath(bg, pp);
                        using (Pen rim = new Pen(ShellThemePalette.PopupBorder, 1.1f))
                            g.DrawPath(rim, pp);
                    }
                }

                using (SolidBrush mainBr = new SolidBrush(fgMain))
                using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Desktop " + _spaceIdx, _titleF, mainBr, new RectangleF(0, 10, w, 20), csf);

                    int count = Math.Min(8, Math.Max(1, _spaceTotal));
                    int active = Math.Max(1, Math.Min(count, _spaceIdx));
                    float pillW = 20f, dotW = 7f, gap = 7f;
                    float totalW = (count - 1) * dotW + pillW + (count - 1) * gap;
                    float cx = (w - totalW) * 0.5f;
                    for (int i = 1; i <= count; i++)
                    {
                        bool isCur = (i == active);
                        float iw = isCur ? pillW : dotW;
                        using (GraphicsPath dp = Native.RoundedRect(new RectangleF(cx, 36f, iw, 7f), 3.5f))
                        using (SolidBrush db = new SolidBrush(isCur ? (isLight ? Color.FromArgb(0, 122, 255) : Color.White) : (isLight ? Color.FromArgb(55, 0, 0, 0) : Color.FromArgb(95, 255, 255, 255))))
                            g.FillPath(db, dp);
                        cx += iw + gap;
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fadeTimer.Stop(); _fadeTimer.Dispose();
                _delayTimer.Stop(); _delayTimer.Dispose();
                ReleaseGlass();
                if (_canvas != null) { _canvas.Dispose(); _canvas = null; }
                _titleF.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
