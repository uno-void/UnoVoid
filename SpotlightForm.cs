using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Spotlight Search (Alt+Space & Win+S): sleek single floating bar when empty, expands smoothly with apps & live math.
    internal sealed class SpotlightForm : Form
    {
        private sealed class Row
        {
            public string Title;
            public string Sub;
            public AppItem App;
            public Action Run;
        }

        private const int W = 600, BarH = 58, RowH = 46, MaxRows = 7;
        private readonly Action _onSettings;
        private readonly System.Windows.Forms.Timer _caretTimer;
        private List<AppItem> _catalog = new List<AppItem>();
        private readonly List<Row> _rows = new List<Row>();
        private string _query = "";
        private bool _caretOn = true;
        private int _selected;

        private readonly Font _inputF = ShellFonts.Create(19f);
        private readonly Font _titleF = ShellFonts.Create(13.5f, true);
        private readonly Font _subF = ShellFonts.Create(11f);
        private Bitmap _liveGlass;

        public SpotlightForm(Action onSettings)
        {
            _onSettings = onSettings;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true; KeyPreview = true;
            Size = new Size(W, BarH);
            _caretTimer = new System.Windows.Forms.Timer { Interval = 520 };
            _caretTimer.Tick += delegate { if (!Visible) { _caretTimer.Stop(); return; } _caretOn = !_caretOn; Invalidate(new Rectangle(0, 0, W, BarH)); };
            Deactivate += delegate { HideSpotlight(); };
        }

        protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableRoundedCorners(Handle, 2); }

        public void Toggle()
        {
            if (Visible) { HideSpotlight(); return; }
            _catalog = AppCatalog.GetCachedStartMenuApps();
            _query = ""; _rows.Clear(); _selected = 0; _caretOn = true;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            Location = new Point(scr.Left + (scr.Width - W) / 2, scr.Top + (int)(scr.Height * 0.22));
            Size = new Size(W, BarH);
            if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; }
            if (ShellThemePalette.IsLiquid)
                _liveGlass = LiquidGlassEngine.CaptureAndRenderLiveGlass(new Rectangle(Location.X, Location.Y, W, BarH + 20 + MaxRows * RowH), 16f);
            _caretTimer.Start(); Show(); Activate(); Focus(); Invalidate();
        }

        public void HideSpotlight()
        {
            _caretTimer.Stop();
            if (Visible)
            {
                Hide();
                if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; }
                _rows.Clear(); _catalog = new List<AppItem>(); AppCatalog.ReleaseCatalogIcons(); Native.TrimMemory();
            }
        }

        private void UpdateResults()
        {
            _rows.Clear();
            string q = _query.Trim();
            if (q.Length > 0)
            {
                double val;
                if (AppCatalog.TryEvaluateMath(q, out val))
                {
                    string res = val.ToString("0.##########", CultureInfo.InvariantCulture);
                    _rows.Add(new Row { Title = "= " + res, Sub = "Kalkulator  ·  Enter untuk salin", Run = delegate { try { Clipboard.SetText(res); } catch { } } });
                }
                if ("pengaturan unovoid macshell settings".IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    _rows.Add(new Row { Title = "Pengaturan UnoVoid", Sub = "Tema, Dock, Menu Bar, dan Hot Corners", Run = _onSettings });
                if ("lock kunci layar".IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    _rows.Add(new Row { Title = "Kunci Layar", Sub = "Aksi Sistem", Run = delegate { try { Process.Start("rundll32.exe", "user32.dll,LockWorkStation"); } catch { } } });

                foreach (AppItem a in AppCatalog.SearchApps(_catalog, q, MaxRows))
                {
                    if (_rows.Count >= MaxRows) break;
                    AppItem cap = a;
                    _rows.Add(new Row { Title = a.Name, Sub = "Aplikasi", App = a, Run = delegate { AppCatalog.Launch(cap, null, null, _onSettings); } });
                }
            }
            _selected = 0;
            Height = _rows.Count == 0 ? BarH : (BarH + 10 + _rows.Count * RowH + 10);
            Invalidate();
        }

        private void ExecuteSelected()
        {
            if (_selected < 0 || _selected >= _rows.Count) return;
            Action act = _rows[_selected].Run;
            HideSpotlight();
            if (act != null) act();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HideSpotlight(); }
            else if (e.KeyCode == Keys.Down && _rows.Count > 0) { e.SuppressKeyPress = true; _selected = (_selected + 1) % _rows.Count; Invalidate(); }
            else if (e.KeyCode == Keys.Up && _rows.Count > 0) { e.SuppressKeyPress = true; _selected = (_selected - 1 + _rows.Count) % _rows.Count; Invalidate(); }
            else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ExecuteSelected(); }
            else if (e.KeyCode == Keys.Back && _query.Length > 0) { e.SuppressKeyPress = true; _query = e.Control ? "" : _query.Substring(0, _query.Length - 1); UpdateResults(); }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsControl(e.KeyChar) && _query.Length < 60) { _query += e.KeyChar; _caretOn = true; UpdateResults(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (_rows.Count > 0 && e.Y >= BarH + 6) ? (e.Y - (BarH + 6)) / RowH : -1;
            if (idx >= 0 && idx < _rows.Count && idx != _selected) { _selected = idx; Invalidate(); }
            Cursor = (idx >= 0 && idx < _rows.Count) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (_rows.Count > 0 && e.Y >= BarH + 6) ? (e.Y - (BarH + 6)) / RowH : -1;
            if (idx >= 0 && idx < _rows.Count) { _selected = idx; ExecuteSelected(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            ShellThemePalette.PaintPopupBackground(g, Width, Height, _liveGlass);

            Color fgMain = ShellThemePalette.TextMain;
            using (Pen sp = new Pen(Color.FromArgb(200, fgMain), 2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            { g.DrawEllipse(sp, 22, 20, 14, 14); g.DrawLine(sp, 34, 32, 40, 38); }

            using (SolidBrush mainBr = new SolidBrush(fgMain))
            using (SolidBrush mutedBr = new SolidBrush(ShellThemePalette.TextMuted))
            using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                RectangleF textR = new RectangleF(54, 0, W - 72, BarH);
                if (_query.Length > 0) g.DrawString(_query, _inputF, mainBr, textR, lsf);
                if (_caretOn)
                {
                    float tw = _query.Length == 0 ? 0f : Math.Min(textR.Width - 4, g.MeasureString(_query, _inputF, 1000, StringFormat.GenericTypographic).Width);
                    using (Pen cp = new Pen(Color.FromArgb(0, 122, 255), 2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(cp, textR.Left + tw + 2, 16, textR.Left + tw + 2, BarH - 16);
                }

                if (_rows.Count > 0)
                {
                    using (Pen sep = new Pen(ShellThemePalette.Divider, 1f)) g.DrawLine(sep, 16, BarH, W - 16, BarH);
                    for (int i = 0; i < _rows.Count; i++)
                    {
                        Rectangle r = new Rectangle(12, BarH + 8 + i * RowH, W - 24, RowH - 4);
                        bool sel = i == _selected;
                        if (sel)
                        {
                            using (GraphicsPath rp = Native.RoundedRect(r, 10))
                            using (SolidBrush sbr = new SolidBrush(Color.FromArgb(0, 122, 255))) g.FillPath(sbr, rp);
                        }
                        Row row = _rows[i];
                        Rectangle ico = new Rectangle(r.X + 8, r.Y + 6, 30, 30);
                        if (row.App != null)
                        {
                            if (row.App.IconBitmap == null) row.App.IconBitmap = AppCatalog.LoadAppIcon(row.App.TargetPath, row.App.Name, 48);
                            if (row.App.IconBitmap != null) g.DrawImage(row.App.IconBitmap, ico);
                        }
                        else
                        {
                            using (GraphicsPath ip = Native.RoundedRect(ico, 8))
                            using (SolidBrush ibg = new SolidBrush(sel ? Color.FromArgb(55, 255, 255, 255) : ShellThemePalette.SubtlePillBg)) g.FillPath(ibg, ip);
                            g.DrawString("=", _titleF, sel ? Brushes.White : mainBr, ico, csf);
                        }
                        g.DrawString(row.Title, _titleF, sel ? Brushes.White : mainBr, new RectangleF(ico.Right + 12, r.Y + 4, r.Width - 62, 19), lsf);
                        using (SolidBrush sb = new SolidBrush(sel ? Color.FromArgb(224, 238, 255) : ShellThemePalette.TextMuted))
                            g.DrawString(row.Sub, _subF, sb, new RectangleF(ico.Right + 12, r.Y + 22, r.Width - 62, 15), lsf);
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_liveGlass != null) { _liveGlass.Dispose(); _liveGlass = null; } _caretTimer.Stop(); _caretTimer.Dispose(); _inputF.Dispose(); _titleF.Dispose(); _subF.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
