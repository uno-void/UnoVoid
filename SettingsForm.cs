using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MacShell
{
    // Clean macOS System Settings window with traffic-light accents, sidebar navigation, and zero DPI overlap.
    internal sealed class SettingsForm : Form
    {
        private static readonly Color BgWindow = Color.FromArgb(20, 22, 30);
        private static readonly Color BgSidebar = Color.FromArgb(15, 17, 24);
        private static readonly Color BgCard = Color.FromArgb(28, 32, 44);
        private static readonly Color BorderCard = Color.FromArgb(46, 52, 70);
        private static readonly Color AccentBlue = Color.FromArgb(0, 122, 255);
        private static readonly Color TextMuted = Color.FromArgb(148, 160, 184);

        private readonly ShellSettings _s;
        private readonly DockForm _dock;
        private readonly Action _onChanged;
        private readonly Action _onExit;
        private readonly MacNavItem[] _navs = new MacNavItem[3];
        private readonly Panel[] _pages = new Panel[3];
        private bool _syncing;

        private readonly Font _titleF = ShellFonts.Create(18.5f, true, true);
        private readonly Font _rowF = ShellFonts.Create(13f, true);
        private readonly Font _subF = ShellFonts.Create(11f);
        private readonly Font _valF = ShellFonts.Create(12f, true);

        // Tab 0: Tampilan & Umum
        private MacPicker _themeBox, _fontBox, _barStyleBox, _hcTL, _hcTR, _hcBL, _hcBR;
        private MacToggle _spotlightTog, _widgetsTog, _widgetLockTog, _auraTog, _notchTog, _hudTog, _hideTbTog, _startupTog, _hcTog;
        private MacSlider _widgetScaleS;
        private Label _widgetScaleL;

        // Tab 1: Dock
        private MacToggle _dockTog, _dockFullTog, _tipTog, _dotTog;
        private MacPicker _dockHideBox, _dockPosBox;
        private MacSlider _dockOpS, _dockSizeS, _dockZoomS, _dockGapS, _dockRadS, _dockMarS;
        private Label _dockOpL, _dockSizeL, _dockZoomL, _dockGapL, _dockRadL, _dockMarL;

        // Tab 2: Menu Bar
        private MacToggle _barTog, _reserveTog, _hideFsTog, _statsTog, _secTog;
        private MacPicker _barHideBox;
        private MacSlider _barOpS;
        private Label _barOpL;

        private Label _ramLbl;
        private readonly System.Windows.Forms.Timer _ramTimer;

        public SettingsForm(ShellSettings s, DockForm dock, Action onChanged, Action onExit)
        {
            _s = s; _dock = dock; _onChanged = onChanged; _onExit = onExit;
            Text = "Pengaturan UnoVoid";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(720, 560);
            BackColor = BgWindow;
            ForeColor = Color.White;

            Panel sidebar = new Panel { Location = new Point(0, 0), Size = new Size(192, 560), BackColor = BgSidebar };
            sidebar.Paint += delegate(object sender, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                // Authentic macOS decorative traffic light dots at top-left of sidebar
                using (SolidBrush r = new SolidBrush(Color.FromArgb(255, 95, 87))) pe.Graphics.FillEllipse(r, 18, 16, 11, 11);
                using (SolidBrush y = new SolidBrush(Color.FromArgb(255, 189, 46))) pe.Graphics.FillEllipse(y, 35, 16, 11, 11);
                using (SolidBrush gr = new SolidBrush(Color.FromArgb(40, 205, 65))) pe.Graphics.FillEllipse(gr, 52, 16, 11, 11);
                using (Pen p = new Pen(Color.FromArgb(36, 42, 58))) pe.Graphics.DrawLine(p, 191, 0, 191, 560);
            };
            sidebar.Controls.Add(new Label { Text = "UnoVoid", Font = _titleF, ForeColor = Color.White, Location = new Point(18, 42), AutoSize = true });
            sidebar.Controls.Add(new Label { Text = "Windows Shell", Font = _subF, ForeColor = TextMuted, Location = new Point(19, 68), AutoSize = true });

            string[] tabs = { "Tampilan & Umum", "Dock", "Menu Bar" };
            for (int i = 0; i < tabs.Length; i++)
            {
                int idx = i;
                _navs[i] = new MacNavItem(tabs[i], _rowF) { Location = new Point(12, 106 + i * 42), Size = new Size(168, 36) };
                _navs[i].Click += delegate { SelectTab(idx); };
                sidebar.Controls.Add(_navs[i]);
            }

            _ramLbl = new Label { Text = "RAM: -- MB", Font = _subF, ForeColor = TextMuted, Location = new Point(18, 488), AutoSize = true };
            MacButton exitBtn = new MacButton("Keluar UnoVoid", Color.FromArgb(215, 58, 66), _valF) { Location = new Point(16, 512), Size = new Size(160, 32) };
            exitBtn.Click += delegate { if (_onExit != null) _onExit(); };
            sidebar.Controls.AddRange(new Control[] { _ramLbl, exitBtn });
            Controls.Add(sidebar);

            _pages[0] = BuildGeneralPage();
            _pages[1] = BuildDockPage();
            _pages[2] = BuildMenuBarPage();
            foreach (Panel pg in _pages) { pg.Location = new Point(192, 0); pg.Size = new Size(528, 560); pg.BackColor = BgWindow; pg.AutoScroll = true; Controls.Add(pg); }
            SelectTab(0);

            _ramTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _ramTimer.Tick += delegate
            {
                if (!Visible) return;
                using (Process cur = Process.GetCurrentProcess())
                    _ramLbl.Text = "RAM: " + (cur.WorkingSet64 / (1024 * 1024)) + " MB";
            };
            _ramTimer.Start();
            SyncFromSettings();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.EnableDarkTitleBar(Handle); }

        private void SelectTab(int idx)
        {
            for (int i = 0; i < _pages.Length; i++) { _pages[i].Visible = (i == idx); _navs[i].Selected = (i == idx); }
        }

        private Panel BuildGeneralPage()
        {
            Panel p = new Panel();
            int y = AddHeader(p, "Tampilan & Umum", "Pilih tema seragam untuk seluruh elemen UnoVoid");

            RoundedCard c0 = Card(20, y, 476, 144);
            _themeBox = AddPicker(c0, 0, "Tema Utama", ShellSettings.Themes, true);
            _fontBox = AddPicker(c0, 48, "Font Antarmuka", ShellSettings.FontFamilies, true);
            _barStyleBox = AddPicker(c0, 96, "Gaya Bar Atas", ShellSettings.BarStyles, false);
            p.Controls.Add(c0); y += 158;

            RoundedCard c1 = Card(20, y, 476, 462);
            _spotlightTog = AddToggle(c1, 0, "Spotlight Search (Alt+Spasi / Win+S)", "Cari aplikasi & hitung cepat di tengah layar", true);
            _widgetsTog = AddToggle(c1, 52, "Widget Desktop ala macOS", "Jam + cuaca, ring sistem, photo frame, dan catatan cepat", true);
            _widgetLockTog = AddToggle(c1, 104, "Kunci Posisi Widget Desktop", "Cegah widget tergeser tidak sengaja (bisa juga lewat klik kanan widget)", true);
            AddSlider(c1, 160, "Ukuran Widget Desktop", 70, 135, out _widgetScaleS, out _widgetScaleL, delegate { _widgetScaleL.Text = _widgetScaleS.Value + "%"; ApplyAndNotify(); });
            c1.Controls.Add(new Panel { Location = new Point(16, 203), Size = new Size(c1.Width - 32, 1), BackColor = Color.FromArgb(40, 46, 62) });
            _auraTog = AddToggle(c1, 204, "Audio-Reactive Glass Aura", "Pita cahaya kaca di Dock & Notch berdenyut mengikuti suara/beat", true);
            _notchTog = AddToggle(c1, 256, "Smart Notch Live Activity", "Notch tengah atas ala Nusa: Media + lirik, File Shelf, Fokus & Sholat", true);
            _hudTog = AddToggle(c1, 308, "Indikator Pindah Desktop (Spaces)", "Kapsul kaca saat pindah Virtual Desktop (Win+Ctrl+Panah)", true);
            _hideTbTog = AddToggle(c1, 360, "Sembunyikan Taskbar Windows", "Otomatis kembali normal saat UnoVoid ditutup", true);
            _startupTog = AddToggle(c1, 412, "Jalankan Otomatis Saat Login", "Langsung aktif begitu masuk Windows", false);
            p.Controls.Add(c1); y += 476;

            RoundedCard c2 = Card(20, y, 476, 240);
            _hcTog = AddToggle(c2, 0, "Hot Corners (Sudut Pintar)", "Tahan kursor 0,25 detik di pojok layar", true);
            _hcTL = AddPicker(c2, 52, "Pojok Kiri Atas", ShellSettings.HotCornerActions, true);
            _hcTR = AddPicker(c2, 98, "Pojok Kanan Atas", ShellSettings.HotCornerActions, true);
            _hcBL = AddPicker(c2, 144, "Pojok Kiri Bawah", ShellSettings.HotCornerActions, true);
            _hcBR = AddPicker(c2, 190, "Pojok Kanan Bawah", ShellSettings.HotCornerActions, false);
            p.Controls.Add(c2); y += 254;

            MacButton resetBtn = new MacButton("Kembalikan ke Bawaan", Color.FromArgb(40, 46, 62), _valF) { Location = new Point(20, y), Size = new Size(190, 34) };
            resetBtn.Click += delegate { _s.ResetDefaults(); SyncFromSettings(); ApplyAndNotify(); };
            p.Controls.Add(resetBtn); y += 52;
            p.AutoScrollMinSize = new Size(0, y);
            return p;
        }

        private Panel BuildDockPage()
        {
            Panel p = new Panel();
            int y = AddHeader(p, "Dock", "Ukuran, animasi zoom, dan perilaku ruang layar");

            RoundedCard c1 = Card(20, y, 476, 208);
            _dockTog = AddToggle(c1, 0, "Tampilkan Dock", "Dock kaca dengan ikon HD & drag-and-drop", true);
            _dockFullTog = AddToggle(c1, 52, "Dock Lebar Penuh", "Rentangkan kaca Dock sepanjang tepi layar", true);
            _tipTog = AddToggle(c1, 104, "Nama Aplikasi Saat Hover", "Tampilkan label mengambang di atas ikon", true);
            _dotTog = AddToggle(c1, 156, "Titik Indikator Aktif", "Tanda kecil di bawah aplikasi yang sedang berjalan", false);
            p.Controls.Add(c1); y += 222;

            RoundedCard c2 = Card(20, y, 476, 96);
            _dockHideBox = AddPicker(c2, 0, "Perilaku Sembunyi", ShellSettings.HideModes, true);
            _dockPosBox = AddPicker(c2, 48, "Posisi di Layar", ShellSettings.DockPositions, false);
            p.Controls.Add(c2); y += 110;

            RoundedCard c3 = Card(20, y, 476, 268);
            AddSlider(c3, 4, "Transparansi Kaca", 40, 96, out _dockOpS, out _dockOpL, delegate { _dockOpL.Text = _dockOpS.Value + "%"; ApplyAndNotify(); });
            AddSlider(c3, 48, "Ukuran Ikon", 32, 76, out _dockSizeS, out _dockSizeL, delegate { _dockSizeL.Text = _dockSizeS.Value + " px"; ApplyAndNotify(); });
            AddSlider(c3, 92, "Efek Zoom", 100, 175, out _dockZoomS, out _dockZoomL, delegate { _dockZoomL.Text = (_dockZoomS.Value / 100.0).ToString("0.00") + "x"; ApplyAndNotify(); });
            AddSlider(c3, 136, "Jarak Antar Ikon", 4, 16, out _dockGapS, out _dockGapL, delegate { _dockGapL.Text = _dockGapS.Value + " px"; ApplyAndNotify(); });
            AddSlider(c3, 180, "Kelengkungan Sudut", 8, 28, out _dockRadS, out _dockRadL, delegate { _dockRadL.Text = _dockRadS.Value + " px"; ApplyAndNotify(); });
            AddSlider(c3, 224, "Jarak dari Tepi", 2, 20, out _dockMarS, out _dockMarL, delegate { _dockMarL.Text = _dockMarS.Value + " px"; ApplyAndNotify(); });
            p.Controls.Add(c3); y += 282;

            MacButton addBtn = new MacButton("Tambah Aplikasi ke Dock...", AccentBlue, _valF) { Location = new Point(20, y), Size = new Size(216, 34) };
            addBtn.Click += delegate { if (_dock != null) _dock.PinNewApp(); };
            MacButton rstDock = new MacButton("Reset Ikon Dock", Color.FromArgb(40, 46, 62), _valF) { Location = new Point(248, y), Size = new Size(160, 34) };
            rstDock.Click += delegate { if (_dock != null) _dock.ResetToDefaultItems(); };
            p.Controls.AddRange(new Control[] { addBtn, rstDock }); y += 52;
            p.AutoScrollMinSize = new Size(0, y);
            return p;
        }

        private Panel BuildMenuBarPage()
        {
            Panel p = new Panel();
            int y = AddHeader(p, "Menu Bar Atas", "Atur bar atas ala macOS, jam, dan info sistem");

            RoundedCard c1 = Card(20, y, 476, 260);
            _barTog = AddToggle(c1, 0, "Tampilkan Menu Bar Atas", "Berisi Apple Menu, Window Tiling, Control Center, dan Jam", true);
            _reserveTog = AddToggle(c1, 52, "Sisakan Ruang Bar Atas", "Jendela maximize berhenti rapi tepat di bawah bar", true);
            _hideFsTog = AddToggle(c1, 104, "Sembunyikan Saat Fullscreen", "Otomatis hilang saat nonton video atau main game", true);
            _statsTog = AddToggle(c1, 156, "Tampilkan Info CPU & RAM", "Badge ringkas penggunaan prosesor & memori di bar", true);
            _secTog = AddToggle(c1, 208, "Tampilkan Detik pada Jam", "Format jam lengkap HH:mm:ss", false);
            p.Controls.Add(c1); y += 274;

            RoundedCard c2 = Card(20, y, 476, 98);
            _barHideBox = AddPicker(c2, 0, "Perilaku Sembunyi Bar", ShellSettings.HideModes, true);
            AddSlider(c2, 50, "Transparansi Bar", 40, 96, out _barOpS, out _barOpL, delegate { _barOpL.Text = _barOpS.Value + "%"; ApplyAndNotify(); });
            p.Controls.Add(c2); y += 116;
            p.AutoScrollMinSize = new Size(0, y);
            return p;
        }

        public void SyncFromSettings()
        {
            _syncing = true;
            _themeBox.SelectedValue = _s.Theme;
            _fontBox.SelectedValue = _s.FontFamily;
            _barStyleBox.SelectedValue = _s.MenuBarStyle;
            _spotlightTog.Checked = _s.EnableSpotlight;
            _widgetsTog.Checked = _s.ShowDesktopWidgets;
            _widgetLockTog.Checked = _s.LockWidgetPosition;
            _widgetScaleS.Value = _s.WidgetScale; _widgetScaleL.Text = _s.WidgetScale + "%";
            _auraTog.Checked = _s.EnableAudioAura;
            _notchTog.Checked = _s.EnableSmartNotch;
            _hudTog.Checked = _s.EnableGlassHud;
            _hideTbTog.Checked = _s.HideWindowsTaskbar;
            _startupTog.Checked = _s.StartWithWindows;
            _hcTog.Checked = _s.EnableHotCorners;
            _hcTL.SelectedValue = _s.HotCornerTL; _hcTR.SelectedValue = _s.HotCornerTR;
            _hcBL.SelectedValue = _s.HotCornerBL; _hcBR.SelectedValue = _s.HotCornerBR;

            _dockTog.Checked = _s.EnableDock; _dockFullTog.Checked = _s.DockFullWidth;
            _tipTog.Checked = _s.ShowDockTooltips; _dotTog.Checked = _s.ShowRunningDots;
            _dockHideBox.SelectedValue = _s.DockHideMode; _dockPosBox.SelectedValue = _s.DockPosition;
            _dockOpS.Value = _s.DockOpacity; _dockOpL.Text = _s.DockOpacity + "%";
            _dockSizeS.Value = _s.DockIconSize; _dockSizeL.Text = _s.DockIconSize + " px";
            _dockZoomS.Value = (int)Math.Round(_s.DockZoomScale * 100); _dockZoomL.Text = _s.DockZoomScale.ToString("0.00") + "x";
            _dockGapS.Value = _s.DockIconGap; _dockGapL.Text = _s.DockIconGap + " px";
            _dockRadS.Value = _s.DockCornerRadius; _dockRadL.Text = _s.DockCornerRadius + " px";
            _dockMarS.Value = _s.DockMargin; _dockMarL.Text = _s.DockMargin + " px";

            _barTog.Checked = _s.EnableMenuBar; _reserveTog.Checked = _s.ReserveMenuBarSpace;
            _hideFsTog.Checked = _s.HideOnFullscreen; _statsTog.Checked = _s.ShowSystemStats; _secTog.Checked = _s.ShowClockSeconds;
            _barHideBox.SelectedValue = _s.MenuBarHideMode;
            _barOpS.Value = _s.MenuBarOpacity; _barOpL.Text = _s.MenuBarOpacity + "%";
            _syncing = false;
        }

        private void ApplyAndNotify()
        {
            if (_syncing) return;
            _s.Theme = _themeBox.SelectedValue; _s.FontFamily = _fontBox.SelectedValue; _s.MenuBarStyle = _barStyleBox.SelectedValue;
            _s.EnableSpotlight = _spotlightTog.Checked; _s.ShowDesktopWidgets = _widgetsTog.Checked; _s.LockWidgetPosition = _widgetLockTog.Checked; _s.WidgetScale = _widgetScaleS.Value; _s.EnableAudioAura = _auraTog.Checked; _s.EnableSmartNotch = _notchTog.Checked; _s.EnableGlassHud = _hudTog.Checked; _s.HideWindowsTaskbar = _hideTbTog.Checked; _s.StartWithWindows = _startupTog.Checked;
            _s.EnableHotCorners = _hcTog.Checked;
            _s.HotCornerTL = _hcTL.SelectedValue; _s.HotCornerTR = _hcTR.SelectedValue; _s.HotCornerBL = _hcBL.SelectedValue; _s.HotCornerBR = _hcBR.SelectedValue;

            _s.EnableDock = _dockTog.Checked; _s.DockFullWidth = _dockFullTog.Checked;
            _s.ShowDockTooltips = _tipTog.Checked; _s.ShowRunningDots = _dotTog.Checked;
            _s.DockHideMode = _dockHideBox.SelectedValue; _s.DockPosition = _dockPosBox.SelectedValue;
            _s.DockOpacity = _dockOpS.Value; _s.DockIconSize = _dockSizeS.Value; _s.DockZoomScale = _dockZoomS.Value / 100f;
            _s.DockIconGap = _dockGapS.Value; _s.DockCornerRadius = _dockRadS.Value; _s.DockMargin = _dockMarS.Value;

            _s.EnableMenuBar = _barTog.Checked; _s.ReserveMenuBarSpace = _reserveTog.Checked;
            _s.HideOnFullscreen = _hideFsTog.Checked; _s.ShowSystemStats = _statsTog.Checked; _s.ShowClockSeconds = _secTog.Checked;
            _s.MenuBarHideMode = _barHideBox.SelectedValue; _s.MenuBarOpacity = _barOpS.Value;

            _s.Save(ShellSettings.DefaultPath);
            if (_onChanged != null) _onChanged();
        }

        private int AddHeader(Control p, string title, string sub)
        {
            p.Controls.Add(new Label { Text = title, Font = _titleF, ForeColor = Color.White, Location = new Point(20, 18), AutoSize = true });
            p.Controls.Add(new Label { Text = sub, Font = _subF, ForeColor = TextMuted, Location = new Point(21, 44), AutoSize = true });
            return 72;
        }

        private static RoundedCard Card(int x, int y, int w, int h) { return new RoundedCard { Location = new Point(x, y), Size = new Size(w, h), BackColor = BgCard }; }

        private MacToggle AddToggle(RoundedCard card, int y, string title, string sub, bool div)
        {
            card.Controls.Add(new Label { Text = title, Font = _rowF, ForeColor = Color.White, Location = new Point(16, y + 9), AutoSize = true });
            card.Controls.Add(new Label { Text = sub, Font = _subF, ForeColor = TextMuted, Location = new Point(16, y + 28), AutoSize = true });
            MacToggle t = new MacToggle { Location = new Point(card.Width - 60, y + 14), Size = new Size(44, 24) };
            t.CheckedChanged += delegate { ApplyAndNotify(); };
            card.Controls.Add(t);
            if (div) card.Controls.Add(new Panel { Location = new Point(16, y + 51), Size = new Size(card.Width - 32, 1), BackColor = Color.FromArgb(40, 46, 62) });
            return t;
        }

        private MacPicker AddPicker(RoundedCard card, int y, string title, string[] opts, bool div)
        {
            card.Controls.Add(new Label { Text = title, Font = _rowF, ForeColor = Color.White, Location = new Point(16, y + 14), AutoSize = true });
            MacPicker pk = new MacPicker(opts, _valF) { Location = new Point(card.Width - 190, y + 9), Size = new Size(174, 30) };
            pk.ValueChanged += delegate { ApplyAndNotify(); };
            card.Controls.Add(pk);
            if (div) card.Controls.Add(new Panel { Location = new Point(16, y + 47), Size = new Size(card.Width - 32, 1), BackColor = Color.FromArgb(40, 46, 62) });
            return pk;
        }

        private void AddSlider(RoundedCard card, int y, string title, int min, int max, out MacSlider sl, out Label lbl, Action onChange)
        {
            card.Controls.Add(new Label { Text = title, Font = _rowF, ForeColor = Color.White, Location = new Point(16, y + 12), AutoSize = true });
            sl = new MacSlider(min, max) { Location = new Point(214, y + 10), Size = new Size(184, 24) };
            lbl = new Label { Text = "", Font = _valF, ForeColor = Color.FromArgb(180, 198, 224), Location = new Point(404, y + 13), Size = new Size(58, 18), TextAlign = ContentAlignment.MiddleRight };
            sl.ValueChanged += delegate { onChange(); };
            card.Controls.AddRange(new Control[] { sl, lbl });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _ramTimer.Stop(); _ramTimer.Dispose(); _titleF.Dispose(); _rowF.Dispose(); _subF.Dispose(); _valF.Dispose(); }
            base.Dispose(disposing);
        }

        private sealed class RoundedCard : Panel
        {
            public RoundedCard() { DoubleBuffered = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(BgWindow);
                using (GraphicsPath p = Native.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 12f))
                using (SolidBrush br = new SolidBrush(BgCard))
                using (Pen pen = new Pen(BorderCard, 1f))
                { e.Graphics.FillPath(br, p); e.Graphics.DrawPath(pen, p); }
            }
        }

        private sealed class MacNavItem : Control
        {
            private readonly Font _f; private bool _sel, _hov;
            public MacNavItem(string txt, Font f) { Text = txt; _f = f; DoubleBuffered = true; Cursor = Cursors.Hand; }
            public bool Selected { get { return _sel; } set { _sel = value; Invalidate(); } }
            protected override void OnMouseEnter(EventArgs e) { _hov = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { _hov = false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(BgSidebar);
                if (_sel || _hov)
                    using (GraphicsPath p = Native.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 8))
                    using (SolidBrush br = new SolidBrush(_sel ? AccentBlue : Color.FromArgb(30, 34, 48))) g.FillPath(br, p);
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                using (SolidBrush tb = new SolidBrush(_sel ? Color.White : Color.FromArgb(196, 206, 224)))
                    g.DrawString(Text, _f, tb, new RectangleF(12, 0, Width - 16, Height), sf);
            }
        }

        private sealed class MacButton : Control
        {
            private readonly Color _col; private readonly Font _f; private bool _hov;
            public MacButton(string txt, Color col, Font f) { Text = txt; _col = col; _f = f; DoubleBuffered = true; Cursor = Cursors.Hand; }
            protected override void OnMouseEnter(EventArgs e) { _hov = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { _hov = false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Parent != null ? Parent.BackColor : BgWindow);
                Color c = _hov ? ControlPaint.Light(_col, 0.12f) : _col;
                using (GraphicsPath p = Native.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 9))
                using (SolidBrush br = new SolidBrush(c)) g.FillPath(br, p);
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(Text, _f, Brushes.White, ClientRectangle, sf);
            }
        }

        private sealed class MacToggle : Control
        {
            private bool _chk; public event EventHandler CheckedChanged;
            public MacToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; }
            public bool Checked { get { return _chk; } set { if (_chk == value) return; _chk = value; Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); } }
            protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(BgCard);
                RectangleF tr = new RectangleF(1, 1, Width - 3, Height - 3);
                using (GraphicsPath p = Native.RoundedRect(tr, tr.Height / 2f))
                using (SolidBrush br = new SolidBrush(_chk ? Color.FromArgb(52, 199, 89) : Color.FromArgb(56, 62, 80))) g.FillPath(br, p);
                float k = tr.Height - 4f;
                g.FillEllipse(Brushes.White, _chk ? (tr.Right - k - 2f) : (tr.Left + 2f), tr.Top + 2f, k, k);
            }
        }

        private sealed class MacSlider : Control
        {
            private readonly int _min, _max; private int _val; private bool _drag; public event EventHandler ValueChanged;
            public MacSlider(int min, int max) { _min = min; _max = max; _val = min; DoubleBuffered = true; Cursor = Cursors.Hand; }
            public int Value { get { return _val; } set { int c = Math.Max(_min, Math.Min(_max, value)); if (_val == c) return; _val = c; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); } }
            private void SetFromX(int x) { Value = _min + (int)Math.Round(Math.Max(0.0, Math.Min(1.0, (x - 8.0) / Math.Max(1.0, Width - 16.0))) * (_max - _min)); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _drag = true; Capture = true; SetFromX(e.X); }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; Capture = false; }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(BgCard);
                float cy = Height / 2f, t = (_max > _min) ? (float)(_val - _min) / (_max - _min) : 0f, kx = 8f + t * (Width - 16f);
                using (GraphicsPath tr = Native.RoundedRect(new RectangleF(8, cy - 2.5f, Width - 16, 5), 2.5f))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(54, 60, 78))) g.FillPath(bg, tr);
                using (GraphicsPath fg = Native.RoundedRect(new RectangleF(8, cy - 2.5f, Math.Max(4f, kx - 8f), 5), 2.5f))
                using (SolidBrush br = new SolidBrush(AccentBlue)) g.FillPath(br, fg);
                g.FillEllipse(Brushes.White, kx - 7f, cy - 7f, 14f, 14f);
            }
        }

        private sealed class MacPicker : Control
        {
            private readonly string[] _opts; private readonly Font _f; private readonly ContextMenuStrip _menu;
            private string _sel; private bool _hov; public event EventHandler ValueChanged;
            public MacPicker(string[] opts, Font f)
            {
                _opts = opts; _f = f; _sel = opts.Length > 0 ? opts[0] : ""; DoubleBuffered = true; Cursor = Cursors.Hand;
                _menu = MenuBarForm.CreateStyledMenu();
                foreach (string o in opts) { string cap = o; ToolStripMenuItem mi = new ToolStripMenuItem(o); mi.Click += delegate { SelectedValue = cap; }; _menu.Items.Add(mi); }
            }
            public string SelectedValue { get { return _sel; } set { string t = Array.IndexOf(_opts, value) >= 0 ? value : _opts[0]; if (_sel == t) return; _sel = t; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); } }
            protected override void OnMouseEnter(EventArgs e) { _hov = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { _hov = false; Invalidate(); }
            protected override void OnClick(EventArgs e) { base.OnClick(e); _menu.Show(this, new Point(0, Height + 2)); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(BgCard);
                using (GraphicsPath p = Native.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 8))
                using (SolidBrush br = new SolidBrush(_hov ? Color.FromArgb(46, 52, 70) : Color.FromArgb(36, 42, 58)))
                using (Pen pen = new Pen(BorderCard, 1f))
                { g.FillPath(br, p); g.DrawPath(pen, p); }
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                    g.DrawString(_sel, _f, Brushes.White, new RectangleF(10, 0, Width - 26, Height), sf);
                using (StringFormat rs = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                using (SolidBrush mb = new SolidBrush(TextMuted))
                    g.DrawString("▾", _f, mb, new RectangleF(0, 0, Width - 8, Height), rs);
            }
            protected override void Dispose(bool disposing) { if (disposing) _menu.Dispose(); base.Dispose(disposing); }
        }
    }
}
