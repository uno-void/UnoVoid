using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MacShell
{
    // Authentic macOS Sonoma / Tahoe Desktop Widgets (Clock + Greeting, System/Battery Rings, Quick Reminders).
    // Locked to desktop layer (HWND_BOTTOM) so it never covers open app windows, draggable anywhere, Liquid Glass aware.
    internal sealed class WidgetsForm : Form
    {
        private sealed class NoteItem
        {
            public bool Done;
            public string Text;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd, hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int BaseW = 308, BaseH = 618;

        private float _scale = 1.0f;
        private int CanvasW { get { return Math.Max(200, (int)Math.Round(BaseW * _scale)); } }
        private int CanvasH { get { return Math.Max(360, (int)Math.Round(BaseH * _scale)); } }

        private readonly Rectangle _card1 = new Rectangle(12, 8, 284, 134);
        private readonly Rectangle _card2 = new Rectangle(12, 154, 284, 132);
        private readonly Rectangle _cardPhoto = new Rectangle(12, 298, 284, 156);
        private readonly Rectangle _card3 = new Rectangle(12, 466, 284, 140);
        private readonly Rectangle _addBtn = new Rectangle(258, 478, 26, 26);

        private readonly ShellSettings _settings;
        private readonly Action _onSettings;
        private readonly Action _onHideWidgets;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _lockMenuItem;
        private readonly List<NoteItem> _notes = new List<NoteItem>();

        private string _theme = "Liquid Glass";
        private string _lastHm = "";
        private int _lastBat = -2, _lastCpu = -1, _lastRam = -1;
        private bool _lastChg;
        private bool _fullscreenHidden;

        // Local weather state (auto-refreshed every 30 min in background, zero API key)
        private string _wxTemp = "";
        private string _wxDesc = "";
        private string _wxCity = "";
        private DateTime _wxLastFetchUtc = DateTime.MinValue;
        private int _wxFetching;

        // Apple Photos-style desktop frame state
        private readonly List<string> _photoPaths = new List<string>();
        private int _photoIdx;
        private Bitmap _photoThumb;
        private string _photoCaption = "";
        private DateTime _photoLastCycleUtc = DateTime.UtcNow;

        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragStartLoc;
        private bool _dragMoved;

        private Bitmap _backBuffer;
        private readonly Bitmap[] _glassCards = new Bitmap[3];
        private readonly Rectangle[] _glassRects = new Rectangle[3];
        private readonly int[] _glassVers = { -1, -1, -1 };

        private Font _greetF = ShellFonts.Create(12.5f, true);
        private Font _clockF = ShellFonts.Create(44f, true, true);
        private Font _wxTempF = ShellFonts.Create(22f, true, true);
        private Font _wxSubF = ShellFonts.Create(10.5f);
        private Font _dateF = ShellFonts.Create(12.5f);
        private Font _secTitleF = ShellFonts.Create(12.5f, true, true);
        private Font _ringValF = ShellFonts.Create(14.5f, true, true);
        private Font _ringLblF = ShellFonts.Create(11f);
        private Font _noteF = ShellFonts.Create(12f);
        private Font _noteDoneF = ShellFonts.Create(12f, false, false, FontStyle.Strikeout);

        public void ReloadFonts()
        {
            _greetF.Dispose(); _clockF.Dispose(); _wxTempF.Dispose(); _wxSubF.Dispose(); _dateF.Dispose();
            _secTitleF.Dispose(); _ringValF.Dispose(); _ringLblF.Dispose(); _noteF.Dispose(); _noteDoneF.Dispose();
            _greetF = ShellFonts.Create(12.5f, true);
            _clockF = ShellFonts.Create(44f, true, true);
            _wxTempF = ShellFonts.Create(22f, true, true);
            _wxSubF = ShellFonts.Create(10.5f);
            _dateF = ShellFonts.Create(12.5f);
            _secTitleF = ShellFonts.Create(12.5f, true, true);
            _ringValF = ShellFonts.Create(14.5f, true, true);
            _ringLblF = ShellFonts.Create(11f);
            _noteF = ShellFonts.Create(12f);
            _noteDoneF = ShellFonts.Create(12f, false, false, FontStyle.Strikeout);
            if (Visible && IsHandleCreated) RenderWidgets();
        }

        private static string NotesPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notes.txt"); }
        }

        public WidgetsForm(ShellSettings settings, Action onSettings, Action onHideWidgets)
        {
            _settings = settings;
            _onSettings = onSettings;
            _onHideWidgets = onHideWidgets;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            StartPosition = FormStartPosition.Manual;
            _scale = Math.Max(0.70f, Math.Min(1.35f, settings.WidgetScale / 100f));
            Size = new Size(CanvasW, CanvasH);

            LoadNotes();
            ReloadPhotoList();

            _menu = MenuBarForm.CreateStyledMenu();
            _lockMenuItem = new ToolStripMenuItem("Kunci Posisi Widget") { Checked = _settings.LockWidgetPosition };
            _lockMenuItem.Click += delegate
            {
                _settings.LockWidgetPosition = !_settings.LockWidgetPosition;
                _lockMenuItem.Checked = _settings.LockWidgetPosition;
                _settings.Save(ShellSettings.DefaultPath);
            };
            ToolStripMenuItem mAdd = new ToolStripMenuItem("Tambah Catatan...");
            mAdd.Click += delegate { PromptAddNote(); };
            ToolStripMenuItem mNextPhoto = new ToolStripMenuItem("Ganti Foto Widget Berikutnya");
            mNextPhoto.Click += delegate { AdvancePhoto(); };
            ToolStripMenuItem mPickPhoto = new ToolStripMenuItem("Pilih Folder Foto Widget...");
            mPickPhoto.Click += delegate { ChoosePhotoFolder(); };

            ToolStripMenuItem mSize = new ToolStripMenuItem("Ukuran Widget (atau Ctrl+Scroll)");
            int[] presets = { 80, 90, 100, 115, 130 };
            string[] pNames = { "Kecil (80%)", "Ringkas (90%)", "Normal (100%)", "Besar (115%)", "Sangat Besar (130%)" };
            for (int pi = 0; pi < presets.Length; pi++)
            {
                int pv = presets[pi];
                ToolStripMenuItem si = new ToolStripMenuItem(pNames[pi]);
                si.Click += delegate { SetWidgetScale(pv); };
                mSize.DropDownItems.Add(si);
            }

            ToolStripMenuItem mWx = new ToolStripMenuItem("Refresh Cuaca");
            mWx.Click += delegate { FetchWeatherAsync(true); };
            ToolStripMenuItem mReset = new ToolStripMenuItem("Reset Posisi & Ukuran");
            mReset.Click += delegate { ResetPosition(); };
            ToolStripMenuItem mHide = new ToolStripMenuItem("Sembunyikan Widget Desktop");
            mHide.Click += delegate { if (_onHideWidgets != null) _onHideWidgets(); };
            ToolStripMenuItem mSet = new ToolStripMenuItem("Pengaturan UnoVoid...");
            mSet.Click += delegate { if (_onSettings != null) _onSettings(); };
            _menu.Items.AddRange(new ToolStripItem[] { _lockMenuItem, new ToolStripSeparator(), mAdd, mNextPhoto, mPickPhoto, mSize, mWx, mReset, new ToolStripSeparator(), mHide, mSet });

            _timer = new System.Windows.Forms.Timer { Interval = 3000 };
            _timer.Tick += delegate { RefreshData(false); };
            _timer.Start();

            PositionFromSettings();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_WINDOWPOSCHANGING)
            {
                WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                wp.hwndInsertAfter = HWND_BOTTOM;
                wp.flags &= ~Native.SWP_NOZORDER;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SendToDesktopBottom();
            RefreshData(true);
        }

        private void SendToDesktopBottom()
        {
            if (IsHandleCreated)
                Native.SetWindowPos(Handle, HWND_BOTTOM, Left, Top, CanvasW, CanvasH, Native.SWP_NOACTIVATE);
        }

        private void PositionFromSettings()
        {
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int cw = CanvasW, ch = CanvasH;
            int x = _settings.WidgetX, y = _settings.WidgetY;
            if (x < scr.Left || x > scr.Right - 80 || y < scr.Top || y > scr.Bottom - 80)
            {
                x = scr.Right - cw - 14;
                y = scr.Top + 56;
            }
            else
            {
                x = Math.Max(scr.Left, Math.Min(scr.Right - cw, x));
                y = Math.Max(scr.Top + 44, Math.Min(scr.Bottom - ch - 20, y));
            }
            Bounds = new Rectangle(x, y, cw, ch);
        }

        private void SetWidgetScale(int pct)
        {
            int clamped = Math.Max(70, Math.Min(135, pct));
            if (_settings.WidgetScale == clamped && Math.Abs(_scale - clamped / 100f) < 0.001f) return;
            _settings.WidgetScale = clamped;
            _settings.Save(ShellSettings.DefaultPath);
            _scale = clamped / 100f;
            PositionFromSettings();
            InvalidateGlass();
            LoadCurrentPhotoThumb();
            SendToDesktopBottom();
            RenderWidgets();
        }

        private Point ToLogical(Point pt)
        {
            return new Point((int)Math.Round(pt.X / _scale), (int)Math.Round(pt.Y / _scale));
        }

        private void ResetPosition()
        {
            _settings.WidgetX = -1;
            _settings.WidgetY = -1;
            _settings.WidgetScale = 100;
            _scale = 1.0f;
            _settings.Save(ShellSettings.DefaultPath);
            PositionFromSettings();
            InvalidateGlass();
            LoadCurrentPhotoThumb();
            SendToDesktopBottom();
            RenderWidgets();
        }

        public void ApplySettings(ShellSettings s)
        {
            _theme = ShellSettings.NormalizeTheme(s.Theme);
            _lockMenuItem.Checked = s.LockWidgetPosition;
            float nextScale = Math.Max(0.70f, Math.Min(1.35f, s.WidgetScale / 100f));
            bool scaleChanged = Math.Abs(nextScale - _scale) > 0.002f;
            _scale = nextScale;
            InvalidateGlass();
            if (scaleChanged) LoadCurrentPhotoThumb();
            if (!s.ShowDesktopWidgets || _fullscreenHidden)
            {
                if (Visible) Hide();
                return;
            }
            PositionFromSettings();
            if (!Visible) Show();
            SendToDesktopBottom();
            RefreshData(true);
        }

        public void SetFullscreenHidden(bool hidden)
        {
            _fullscreenHidden = hidden;
            if (hidden) { if (Visible) Hide(); }
            else if (_settings.ShowDesktopWidgets && !Visible) { Show(); SendToDesktopBottom(); RefreshData(true); }
        }

        public void RefreshWallpaper()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            InvalidateGlass();
            RenderWidgets();
        }

        public void OnDisplayChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            PositionFromSettings();
            InvalidateGlass();
            if (Visible) { SendToDesktopBottom(); RenderWidgets(); }
        }

        private void InvalidateGlass()
        {
            for (int i = 0; i < _glassVers.Length; i++) _glassVers[i] = -1;
        }

        private void FetchWeatherAsync(bool force)
        {
            if (!force && (DateTime.UtcNow - _wxLastFetchUtc).TotalMinutes < 30.0) return;
            if (Interlocked.CompareExchange(ref _wxFetching, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://wttr.in/?format=%t|%C|%l&lang=id");
                    req.UserAgent = "curl/8.0";
                    req.Timeout = 6000;
                    req.ReadWriteTimeout = 6000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                    {
                        string raw = (sr.ReadToEnd() ?? "").Trim();
                        string[] parts = raw.Split('|');
                        if (parts.Length >= 2)
                        {
                            string temp = parts[0].Trim().TrimStart('+');
                            string desc = TranslateWeatherDesc(parts[1].Trim());
                            string city = parts.Length >= 3 ? CleanCityName(parts[2].Trim()) : "";
                            if (!string.IsNullOrEmpty(temp) && temp.Length <= 8)
                            {
                                _wxTemp = temp;
                                _wxDesc = desc;
                                _wxCity = city;
                                _wxLastFetchUtc = DateTime.UtcNow;
                                if (!IsDisposed && IsHandleCreated)
                                    BeginInvoke((Action)delegate { if (Visible) RenderWidgets(); });
                            }
                        }
                    }
                }
                catch { _wxLastFetchUtc = DateTime.UtcNow.AddMinutes(-25); }
                finally { Interlocked.Exchange(ref _wxFetching, 0); }
            });
        }

        private static string CleanCityName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int comma = raw.IndexOf(',');
            string s = (comma > 0 ? raw.Substring(0, comma) : raw).Trim();
            if (s.Length == 0) return "";
            // Reject raw latitude/longitude coordinates like "-6.175000" returned when ISP GeoIP has no city name
            int digits = 0;
            foreach (char c in s) if (char.IsDigit(c)) digits++;
            if (digits >= 2 || s.StartsWith("-") || s.Contains(".")) return "";
            return s;
        }

        private static string TranslateWeatherDesc(string raw)
        {
            string d = (raw ?? "").Trim();
            string lo = d.ToLowerInvariant();
            if (lo.Contains("thunder") || lo.Contains("petir")) return "Badai Petir";
            if (lo.Contains("heavy rain") || lo.Contains("hujan lebat")) return "Hujan Lebat";
            if (lo.Contains("patchy rain") || lo.Contains("light rain") || lo.Contains("drizzle") || lo.Contains("shower") || lo.Contains("gerimis")) return "Hujan Ringan";
            if (lo.Contains("rain") || lo.Contains("hujan")) return "Hujan";
            if (lo.Contains("partly cloud") || lo.Contains("cerah berawan")) return "Cerah Berawan";
            if (lo.Contains("overcast") || lo.Contains("mendung")) return "Mendung";
            if (lo.Contains("cloud") || lo.Contains("berawan")) return "Berawan";
            if (lo.Contains("mist") || lo.Contains("fog") || lo.Contains("haze") || lo.Contains("kabut")) return "Berkabut";
            if (lo.Contains("sunny") || lo.Contains("clear") || lo.Contains("cerah")) return "Cerah";
            return d.Length > 15 ? d.Substring(0, 15).Trim() : d;
        }

        private void RefreshData(bool force)
        {
            if (!Visible || !IsHandleCreated || _dragging) return;
            FetchWeatherAsync(false);
            if (_photoPaths.Count > 1 && (DateTime.UtcNow - _photoLastCycleUtc).TotalMinutes >= 10.0)
            {
                _photoLastCycleUtc = DateTime.UtcNow;
                _photoIdx = (_photoIdx + 1) % _photoPaths.Count;
                LoadCurrentPhotoThumb();
                force = true;
            }
            string hm = DateTime.Now.ToString("HH:mm");
            PowerStatus ps = SystemInformation.PowerStatus;
            int bat = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0 ? -1 : (int)Math.Round(ps.BatteryLifePercent * 100);
            bool chg = ps.PowerLineStatus == PowerLineStatus.Online;
            int cpu = Native.GetCpuPercent();
            int ram = Native.GetSystemRamPercent();
            bool wpChanged = _theme == "Liquid Glass" && LiquidGlassEngine.WallpaperVersion != _glassVers[0];

            if (force || wpChanged || hm != _lastHm || bat != _lastBat || chg != _lastChg || Math.Abs(cpu - _lastCpu) >= 4 || ram != _lastRam)
            {
                _lastHm = hm; _lastBat = bat; _lastChg = chg; _lastCpu = cpu; _lastRam = ram;
                RenderWidgets();
            }
        }

        private void RenderWidgets()
        {
            if (!IsHandleCreated || !Visible) return;
            int cw = CanvasW, ch = CanvasH;
            if (_backBuffer == null || _backBuffer.Width != cw || _backBuffer.Height != ch)
            {
                if (_backBuffer != null) _backBuffer.Dispose();
                _backBuffer = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
            }

            bool isLight = _theme == "Light";
            bool isLiquid = _theme == "Liquid Glass";
            bool isMidnight = _theme == "Midnight";

            // Per-card adaptive ink for Clear Liquid Glass: dark ink on bright white wallpaper, white ink on dark wallpaper!
            bool lightCard1 = isLight || (isLiquid && IsCardBright(_card1));
            bool lightCard2 = isLight || (isLiquid && IsCardBright(_card2));
            bool lightCard3 = isLight || (isLiquid && IsCardBright(_card3));

            using (Graphics g = Graphics.FromImage(_backBuffer))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.ScaleTransform(_scale, _scale);

                DrawWidgetCard(g, 0, _card1, isLiquid, isLight, isMidnight);
                DrawWidgetCard(g, 1, _card2, isLiquid, isLight, isMidnight);
                DrawPhotoWidgetCard(g, _cardPhoto, isLight);
                DrawWidgetCard(g, 2, _card3, isLiquid, isLight, isMidnight);

                using (StringFormat lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    // --- CARD 1: Clean 2-Column Clock & Weather Layout ---
                    Color c1Main = lightCard1 ? Color.FromArgb(18, 22, 32) : Color.White;
                    Color c1Muted = lightCard1 ? Color.FromArgb(52, 60, 76) : Color.FromArgb(228, 236, 248);
                    DateTime now = DateTime.Now;
                    int hr = now.Hour;
                    string greet = hr < 11 ? "Selamat Pagi, Al" : (hr < 15 ? "Selamat Siang, Al" : (hr < 19 ? "Selamat Sore, Al" : "Selamat Malam, Al"));
                    int splitX = _card1.X + 172;

                    // Left column: Greeting, Big Clock, Clean Date
                    DrawGlassText(g, greet, _greetF, c1Muted, lightCard1, new RectangleF(_card1.X + 18, _card1.Y + 14, 148, 20), lsf);
                    DrawGlassText(g, now.ToString("HH:mm"), _clockF, c1Main, lightCard1, new RectangleF(_card1.X + 15, _card1.Y + 37, 152, 52), lsf);
                    string dateTxt = now.ToString("dddd, d MMM yyyy", CultureInfo.GetCultureInfo("id-ID"));
                    if (dateTxt.Length > 0) dateTxt = char.ToUpper(dateTxt[0]) + dateTxt.Substring(1);
                    DrawGlassText(g, dateTxt, _ringLblF, c1Muted, lightCard1, new RectangleF(_card1.X + 18, _card1.Y + 99, 150, 20), lsf);

                    // Subtle vertical divider between Clock & Weather columns
                    using (Pen divP = new Pen(lightCard1 ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(46, 255, 255, 255), 1f))
                        g.DrawLine(divP, splitX, _card1.Y + 20, splitX, _card1.Bottom - 20);

                    // Right column: Centered Weather Icon, Temperature, Short Condition, City (if valid)
                    int wxColX = splitX + 6, wxColW = _card1.Right - splitX - 14;
                    if (!string.IsNullOrEmpty(_wxTemp))
                    {
                        DrawWeatherIcon(g, wxColX + (wxColW - 28) / 2, _card1.Y + 16, _wxDesc, hr >= 6 && hr < 18, c1Main);
                        DrawGlassText(g, _wxTemp, _wxTempF, c1Main, lightCard1, new RectangleF(wxColX, _card1.Y + 46, wxColW, 28), csf);
                        DrawGlassText(g, _wxDesc, _wxSubF, c1Muted, lightCard1, new RectangleF(wxColX, _card1.Y + 77, wxColW, 17), csf);
                        if (!string.IsNullOrEmpty(_wxCity))
                            DrawGlassText(g, _wxCity, _wxSubF, c1Muted, lightCard1, new RectangleF(wxColX, _card1.Y + 97, wxColW, 17), csf);
                    }
                    else
                    {
                        DrawDayNightIcon(g, wxColX + (wxColW - 18) / 2, _card1.Y + 48, hr >= 6 && hr < 18, c1Muted);
                        DrawGlassText(g, "Cuaca...", _wxSubF, c1Muted, lightCard1, new RectangleF(wxColX, _card1.Y + 74, wxColW, 18), csf);
                    }

                    // --- CARD 2: macOS Activity/Battery System Rings ---
                    Color c2Main = lightCard2 ? Color.FromArgb(18, 22, 32) : Color.White;
                    Color c2Muted = lightCard2 ? Color.FromArgb(46, 54, 70) : Color.FromArgb(228, 236, 248);
                    DrawGlassText(g, "Sistem & Baterai", _secTitleF, c2Main, lightCard2, new RectangleF(_card2.X + 18, _card2.Y + 13, 150, 20), lsf);
                    string pwrTxt = _lastBat < 0 ? "Desktop AC" : (_lastChg ? "Mengisi Daya" : "Baterai");
                    Color pwrCol = _lastChg ? (lightCard2 ? Color.FromArgb(20, 148, 56) : Color.FromArgb(52, 215, 96)) : c2Muted;
                    using (StringFormat rsf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                        DrawGlassText(g, pwrTxt, _ringLblF, pwrCol, lightCard2, new RectangleF(_card2.X + 150, _card2.Y + 13, _card2.Width - 168, 20), rsf);

                    int batVal = _lastBat >= 0 ? _lastBat : 100;
                    Color batCol = _lastBat < 0 ? Color.FromArgb(50, 173, 230) : (batVal <= 20 && !_lastChg ? Color.FromArgb(255, 69, 58) : Color.FromArgb(40, 196, 82));
                    DrawMetricRing(g, _card2.X + 20, _card2.Y + 42, 64, batVal, batCol, _lastBat >= 0 ? (batVal + "%") : "AC", "Baterai", isLight, isLiquid, csf);
                    DrawMetricRing(g, _card2.X + 110, _card2.Y + 42, 64, _lastCpu, Color.FromArgb(10, 132, 255), _lastCpu + "%", "CPU", isLight, isLiquid, csf);
                    DrawMetricRing(g, _card2.X + 200, _card2.Y + 42, 64, _lastRam, Color.FromArgb(182, 74, 236), _lastRam + "%", "RAM", isLight, isLiquid, csf);

                    // --- CARD 3: Quick Notes / Reminders ---
                    Color c3Main = lightCard3 ? Color.FromArgb(18, 22, 32) : Color.White;
                    Color c3Muted = lightCard3 ? Color.FromArgb(52, 60, 76) : Color.FromArgb(228, 236, 248);
                    DrawGlassText(g, "Catatan Cepat", _secTitleF, c3Main, lightCard3, new RectangleF(_card3.X + 18, _card3.Y + 14, 190, 22), lsf);
                    bool addBright = isLight || (isLiquid && IsCardBright(_addBtn));
                    using (SolidBrush addBg = new SolidBrush(addBright ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(62, 255, 255, 255)))
                        g.FillEllipse(addBg, _addBtn);
                    using (Pen plusP = new Pen(addBright ? Color.FromArgb(18, 22, 32) : Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        float cx = _addBtn.X + _addBtn.Width / 2f, cy = _addBtn.Y + _addBtn.Height / 2f;
                        g.DrawLine(plusP, cx - 5f, cy, cx + 5f, cy);
                        g.DrawLine(plusP, cx, cy - 5f, cx, cy + 5f);
                    }

                    if (_notes.Count == 0)
                    {
                        DrawGlassText(g, "Klik + untuk tambah catatan cepat", _noteF, c3Muted, lightCard3, new RectangleF(_card3.X + 18, _card3.Y + 62, _card3.Width - 36, 24), csf);
                    }
                    else
                    {
                        int max = Math.Min(4, _notes.Count);
                        for (int i = 0; i < max; i++)
                        {
                            NoteItem n = _notes[i];
                            int ry = _card3.Y + 44 + i * 23;
                            Rectangle chk = new Rectangle(_card3.X + 18, ry + 4, 14, 14);
                            Rectangle txtBox = new Rectangle(_card3.X + 40, ry, _card3.Width - 74, 22);
                            Rectangle xBox = new Rectangle(_card3.Right - 30, ry, 18, 22);
                            bool rowBright = isLight || (isLiquid && IsCardBright(txtBox));
                            bool xBright = isLight || (isLiquid && IsCardBright(xBox));
                            Color rMain = rowBright ? Color.FromArgb(18, 22, 32) : Color.White;
                            Color rMuted = rowBright ? Color.FromArgb(46, 54, 70) : Color.FromArgb(232, 238, 248);
                            if (n.Done)
                            {
                                using (SolidBrush cb = new SolidBrush(Color.FromArgb(0, 122, 255))) g.FillEllipse(cb, chk);
                                using (Pen cp = new Pen(Color.White, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                    g.DrawLines(cp, new[] { new PointF(chk.X + 3.5f, chk.Y + 7.2f), new PointF(chk.X + 6.0f, chk.Y + 10.0f), new PointF(chk.X + 10.5f, chk.Y + 4.5f) });
                            }
                            else
                            {
                                using (Pen cp = new Pen(rMain, 1.4f)) g.DrawEllipse(cp, chk);
                            }
                            DrawGlassText(g, n.Text, n.Done ? _noteDoneF : _noteF, n.Done ? rMuted : rMain, rowBright, txtBox, lsf);
                            DrawGlassText(g, "x", _ringLblF, xBright ? Color.FromArgb(32, 38, 52) : Color.White, xBright, xBox, csf);
                        }
                    }
                }
            }

            Native.BlitLayeredBitmap(Handle, _backBuffer, Left, Top);
            if (!_dragging && _backBuffer != null) { _backBuffer.Dispose(); _backBuffer = null; }
        }

        private void DrawPhotoWidgetCard(Graphics g, Rectangle rect, bool isLight)
        {
            const float r = 22f;
            using (GraphicsPath sh = Native.RoundedRect(new RectangleF(rect.X - 1, rect.Y + 4, rect.Width + 2, rect.Height + 2), r + 1f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(isLight ? 24 : 58, 0, 0, 0)))
                g.FillPath(sb, sh);

            using (GraphicsPath p = Native.RoundedRect(rect, r))
            {
                if (_photoThumb != null)
                {
                    g.SetClip(p);
                    g.DrawImage(_photoThumb, rect);
                    g.ResetClip();
                }
                else
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(rect, Color.FromArgb(200, 32, 42, 66), Color.FromArgb(210, 18, 24, 40), LinearGradientMode.Vertical))
                        g.FillPath(bg, p);
                    using (StringFormat csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString("Klik kanan untuk pilih folder foto", _noteF, Brushes.White, rect, csf);
                }
                using (Pen rim = new Pen(Color.FromArgb(120, 255, 255, 255), 1.1f))
                    g.DrawPath(rim, p);
            }
        }

        private void ReloadPhotoList()
        {
            _photoPaths.Clear();
            List<string> folders = new List<string>();
            if (!string.IsNullOrEmpty(_settings.WidgetPhotoFolder) && Directory.Exists(_settings.WidgetPhotoFolder))
                folders.Add(_settings.WidgetPhotoFolder);
            else
            {
                string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (Directory.Exists(pics)) folders.Add(pics);
                string bg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Packages\Microsoft.Windows.Photos_8wekyb3d8bbwe\LocalState\PhotosAppBackground");
                if (Directory.Exists(bg)) folders.Add(bg);
            }

            foreach (string dir in folders)
            {
                try
                {
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp")
                        {
                            _photoPaths.Add(f);
                            if (_photoPaths.Count >= 40) break;
                        }
                    }
                }
                catch { }
                if (_photoPaths.Count >= 40) break;
            }

            _photoIdx = 0;
            _photoLastCycleUtc = DateTime.UtcNow;
            LoadCurrentPhotoThumb();
        }

        private void LoadCurrentPhotoThumb()
        {
            if (_photoThumb != null) { _photoThumb.Dispose(); _photoThumb = null; }
            _photoCaption = "";
            if (_photoPaths.Count == 0) return;
            for (int tries = 0; tries < Math.Min(4, _photoPaths.Count); tries++)
            {
                string path = _photoPaths[(_photoIdx + tries) % _photoPaths.Count];
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (Image src = Image.FromStream(fs, false, false))
                    {
                        LiquidGlassEngine.ApplyExifOrientation(src);
                        int tw = Math.Max(140, (int)Math.Round(_cardPhoto.Width * _scale));
                        int th = Math.Max(80, (int)Math.Round(_cardPhoto.Height * _scale));
                        Bitmap dst = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(dst))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            double sc = Math.Max((double)tw / src.Width, (double)th / src.Height);
                            float dw = (float)(src.Width * sc), dh = (float)(src.Height * sc);
                            g.DrawImage(src, (tw - dw) * 0.5f, (th - dh) * 0.5f, dw, dh);
                        }
                        _photoThumb = dst;
                        _photoCaption = Path.GetFileNameWithoutExtension(path);
                        _photoIdx = (_photoIdx + tries) % _photoPaths.Count;
                        return;
                    }
                }
                catch { }
            }
        }

        private void AdvancePhoto()
        {
            if (_photoPaths.Count <= 1) return;
            _photoIdx = (_photoIdx + 1) % _photoPaths.Count;
            _photoLastCycleUtc = DateTime.UtcNow;
            LoadCurrentPhotoThumb();
            RenderWidgets();
        }

        private void ChoosePhotoFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog { Description = "Pilih folder foto untuk Widget Desktop" })
            {
                if (!string.IsNullOrEmpty(_settings.WidgetPhotoFolder) && Directory.Exists(_settings.WidgetPhotoFolder))
                    dlg.SelectedPath = _settings.WidgetPhotoFolder;
                if (dlg.ShowDialog() == DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                {
                    _settings.WidgetPhotoFolder = dlg.SelectedPath;
                    _settings.Save(ShellSettings.DefaultPath);
                    ReloadPhotoList();
                    RenderWidgets();
                }
            }
        }

        private void DrawWidgetCard(Graphics g, int slot, Rectangle rect, bool isLiquid, bool isLight, bool isMidnight)
        {
            const float r = 22f;
            using (GraphicsPath sh = Native.RoundedRect(new RectangleF(rect.X - 1, rect.Y + 4, rect.Width + 2, rect.Height + 2), r + 1f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(isLight ? 24 : 52, 0, 0, 0)))
                g.FillPath(sb, sh);

            if (isLiquid)
            {
                int sx = (int)Math.Round(rect.X * _scale), sy = (int)Math.Round(rect.Y * _scale);
                int sw = Math.Max(20, (int)Math.Round(rect.Width * _scale)), sh2 = Math.Max(20, (int)Math.Round(rect.Height * _scale));
                Rectangle sr = new Rectangle(Left + sx, Top + sy, sw, sh2);
                int ver = LiquidGlassEngine.WallpaperVersion;
                if (_glassCards[slot] == null || _glassRects[slot] != sr || _glassVers[slot] != ver)
                {
                    if (_glassCards[slot] != null) { _glassCards[slot].Dispose(); _glassCards[slot] = null; }
                    _glassCards[slot] = LiquidGlassEngine.RenderRefractedPill(sr, r * _scale, 18f * _scale, 24f * _scale, 3.4f * _scale, Color.FromArgb(18, 24, 38), 0.08f);
                    _glassRects[slot] = sr; _glassVers[slot] = ver;
                }
                if (_glassCards[slot] != null)
                {
                    g.DrawImage(_glassCards[slot], rect);
                    return;
                }
            }

            Color topC = isLight ? Color.FromArgb(228, 248, 250, 254)
                : (isMidnight ? Color.FromArgb(215, 22, 34, 64) : Color.FromArgb(215, 26, 29, 38));
            Color botC = isLight ? Color.FromArgb(236, 232, 238, 248)
                : (isMidnight ? Color.FromArgb(225, 12, 20, 42) : Color.FromArgb(225, 16, 18, 25));
            Color bdC = isLight ? Color.FromArgb(36, 0, 0, 0) : (isMidnight ? Color.FromArgb(105, 130, 185, 255) : Color.FromArgb(65, 255, 255, 255));
            using (GraphicsPath p = Native.RoundedRect(rect, r))
            using (LinearGradientBrush br = new LinearGradientBrush(rect, topC, botC, LinearGradientMode.Vertical))
            using (Pen bd = new Pen(bdC, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(bd, p);
            }
        }

        private bool IsCardBright(Rectangle logicalCard)
        {
            Rectangle sr = new Rectangle(
                Left + (int)Math.Round(logicalCard.X * _scale),
                Top + (int)Math.Round(logicalCard.Y * _scale),
                Math.Max(20, (int)Math.Round(logicalCard.Width * _scale)),
                Math.Max(20, (int)Math.Round(logicalCard.Height * _scale)));
            return LiquidGlassEngine.GetRegionLuminance(sr) >= 0.48f;
        }

        // 4-way soft legibility halo ensures every letter stays crisp even crossing high-contrast black-and-white manga edges!
        private static void DrawGlassText(Graphics g, string text, Font font, Color color, bool darkInkOnLight, RectangleF rect, StringFormat sf)
        {
            Color halo = darkInkOnLight ? Color.FromArgb(205, 255, 255, 255) : Color.FromArgb(190, 0, 0, 0);
            using (SolidBrush hb = new SolidBrush(halo))
            {
                g.DrawString(text, font, hb, new RectangleF(rect.X - 0.8f, rect.Y, rect.Width, rect.Height), sf);
                g.DrawString(text, font, hb, new RectangleF(rect.X + 0.8f, rect.Y, rect.Width, rect.Height), sf);
                g.DrawString(text, font, hb, new RectangleF(rect.X, rect.Y - 0.8f, rect.Width, rect.Height), sf);
                g.DrawString(text, font, hb, new RectangleF(rect.X, rect.Y + 1.0f, rect.Width, rect.Height), sf);
            }
            using (SolidBrush br = new SolidBrush(color))
                g.DrawString(text, font, br, rect, sf);
        }

        private void DrawMetricRing(Graphics g, int x, int y, int size, int pct, Color col, string valTxt, string lblTxt, bool isLightTheme, bool isLiquid, StringFormat csf)
        {
            // Sample luminance individually for THIS ring and its label so each ring stays crystal clear on split black/white wallpapers!
            Rectangle ringBox = new Rectangle(x, y, size, size);
            Rectangle lblBox = new Rectangle(x, y + size + 2, size, 16);
            bool ringBright = isLightTheme || (isLiquid && IsCardBright(ringBox));
            bool lblBright = isLightTheme || (isLiquid && IsCardBright(lblBox));

            RectangleF arcR = new RectangleF(x + 4, y + 4, size - 8, size - 8);
            using (Pen track = new Pen(ringBright ? Color.FromArgb(68, 0, 0, 0) : Color.FromArgb(72, 255, 255, 255), 6.5f))
                g.DrawEllipse(track, arcR);
            float sweep = Math.Max(4f, Math.Min(360f, pct * 3.6f));
            using (Pen prog = new Pen(col, 6.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(prog, arcR, -90f, sweep);

            DrawGlassText(g, valTxt, _ringValF, ringBright ? Color.FromArgb(18, 22, 32) : Color.White, ringBright, ringBox, csf);
            DrawGlassText(g, lblTxt, _ringLblF, lblBright ? Color.FromArgb(32, 38, 52) : Color.FromArgb(240, 245, 255), lblBright, lblBox, csf);
        }

        private static void DrawWeatherIcon(Graphics g, int x, int y, string desc, bool isDay, Color col)
        {
            string d = (desc ?? "").ToLowerInvariant();
            bool rain = d.Contains("hujan") || d.Contains("gerimis") || d.Contains("rain") || d.Contains("shower") || d.Contains("petir") || d.Contains("storm");
            bool cloud = rain || d.Contains("awan") || d.Contains("mendung") || d.Contains("kabut") || d.Contains("cloud") || d.Contains("overcast") || d.Contains("mist");
            if (!cloud)
            {
                DrawDayNightIcon(g, x + 4, y + 2, isDay, isDay ? Color.FromArgb(255, 204, 0) : Color.FromArgb(160, 200, 255));
                return;
            }
            using (SolidBrush cl = new SolidBrush(Color.FromArgb(225, col)))
            {
                g.FillEllipse(cl, x + 4, y + 7, 10, 10);
                g.FillEllipse(cl, x + 10, y + 4, 12, 12);
                g.FillEllipse(cl, x + 16, y + 8, 9, 9);
                g.FillRectangle(cl, x + 8, y + 11, 13, 6);
            }
            if (rain)
            {
                using (Pen rp = new Pen(Color.FromArgb(80, 175, 255), 1.6f) { StartCap = LineCap.Round })
                {
                    g.DrawLine(rp, x + 9, y + 19, x + 7, y + 23);
                    g.DrawLine(rp, x + 15, y + 19, x + 13, y + 23);
                    g.DrawLine(rp, x + 21, y + 19, x + 19, y + 23);
                }
            }
        }

        private static void DrawDayNightIcon(Graphics g, int x, int y, bool isDay, Color col)
        {
            using (Pen p = new Pen(col, 1.5f) { StartCap = LineCap.Round })
            using (SolidBrush br = new SolidBrush(col))
            {
                if (isDay)
                {
                    g.FillEllipse(br, x + 4, y + 4, 8, 8);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4.0;
                        g.DrawLine(p, x + 8 + (float)Math.Cos(a) * 6.2f, y + 8 + (float)Math.Sin(a) * 6.2f, x + 8 + (float)Math.Cos(a) * 8.2f, y + 8 + (float)Math.Sin(a) * 8.2f);
                    }
                }
                else
                {
                    g.DrawArc(p, x + 2, y + 2, 12, 12, 50, 220);
                    g.DrawArc(p, x + 5, y + 2, 10, 10, 75, 165);
                }
            }
        }

        private void LoadNotes()
        {
            _notes.Clear();
            if (File.Exists(NotesPath))
            {
                try
                {
                    foreach (string raw in File.ReadAllLines(NotesPath))
                    {
                        string t = raw.Trim();
                        if (t.Length < 3) continue;
                        bool done = t.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase);
                        string txt = (done || t.StartsWith("[ ] ")) ? t.Substring(4).Trim() : t;
                        if (txt.Length > 0) _notes.Add(new NoteItem { Done = done, Text = txt });
                    }
                }
                catch { }
            }
            if (_notes.Count == 0 && !File.Exists(NotesPath))
            {
                _notes.Add(new NoteItem { Done = false, Text = "Cek jadwal & tugas kuliah" });
                _notes.Add(new NoteItem { Done = false, Text = "Latihan coding hari ini" });
                SaveNotes();
            }
        }

        private void SaveNotes()
        {
            try
            {
                List<string> lines = new List<string>();
                foreach (NoteItem n in _notes) lines.Add((n.Done ? "[x] " : "[ ] ") + n.Text);
                File.WriteAllLines(NotesPath, lines.ToArray());
            }
            catch { }
        }

        private void PromptAddNote()
        {
            using (Form dlg = new Form
            {
                Text = "Tambah Catatan Cepat",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(340, 118),
                MaximizeBox = false, MinimizeBox = false,
                BackColor = Color.FromArgb(24, 27, 36), ForeColor = Color.White, TopMost = true
            })
            {
                Native.EnableDarkTitleBar(dlg.Handle);
                TextBox tb = new TextBox
                {
                    Location = new Point(16, 18), Size = new Size(308, 26),
                    BackColor = Color.FromArgb(34, 38, 52), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
                    Font = ShellFonts.Create(13f)
                };
                Button ok = new Button
                {
                    Text = "Simpan", DialogResult = DialogResult.OK,
                    Location = new Point(234, 66), Size = new Size(90, 32),
                    BackColor = Color.FromArgb(0, 122, 255), ForeColor = Color.White, FlatStyle = FlatStyle.Flat
                };
                ok.FlatAppearance.BorderSize = 0;
                Button cancel = new Button
                {
                    Text = "Batal", DialogResult = DialogResult.Cancel,
                    Location = new Point(136, 66), Size = new Size(90, 32),
                    BackColor = Color.FromArgb(46, 52, 70), ForeColor = Color.White, FlatStyle = FlatStyle.Flat
                };
                cancel.FlatAppearance.BorderSize = 0;
                dlg.Controls.AddRange(new Control[] { tb, ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    _notes.Insert(0, new NoteItem { Done = false, Text = tb.Text.Trim() });
                    if (_notes.Count > 6) _notes.RemoveAt(_notes.Count - 1);
                    SaveNotes();
                    RenderWidgets();
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((Control.ModifierKeys & Keys.Control) != 0)
                SetWidgetScale(_settings.WidgetScale + (e.Delta > 0 ? 5 : -5));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { _lockMenuItem.Checked = _settings.LockWidgetPosition; _menu.Show(Cursor.Position); return; }
            if (e.Button != MouseButtons.Left) return;
            Point pt = ToLogical(e.Location);

            if (_addBtn.Contains(pt)) { PromptAddNote(); return; }

            // Check note toggle / delete clicks
            int max = Math.Min(4, _notes.Count);
            for (int i = 0; i < max; i++)
            {
                int ry = _card3.Y + 44 + i * 23;
                Rectangle delR = new Rectangle(_card3.Right - 32, ry, 22, 22);
                Rectangle rowR = new Rectangle(_card3.X + 14, ry, _card3.Width - 48, 22);
                if (delR.Contains(pt))
                {
                    _notes.RemoveAt(i);
                    SaveNotes();
                    RenderWidgets();
                    return;
                }
                if (rowR.Contains(pt))
                {
                    _notes[i].Done = !_notes[i].Done;
                    SaveNotes();
                    RenderWidgets();
                    return;
                }
            }

            if (_card1.Contains(pt) || _card2.Contains(pt) || _cardPhoto.Contains(pt) || _card3.Contains(pt))
            {
                if (_settings.LockWidgetPosition)
                {
                    if (_cardPhoto.Contains(pt)) AdvancePhoto();
                    return;
                }
                _dragging = true;
                _dragMoved = false;
                _dragStartScreen = Cursor.Position;
                _dragStartLoc = Location;
                Capture = true;
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && _card2.Contains(ToLogical(e.Location)))
                Native.OpenUri("taskmgr.exe");
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartScreen.X, dy = cur.Y - _dragStartScreen.Y;
                if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3) _dragMoved = true;
                if (_dragMoved)
                {
                    Rectangle scr = Screen.PrimaryScreen.Bounds;
                    int nx = Math.Max(scr.Left, Math.Min(scr.Right - CanvasW, _dragStartLoc.X + dx));
                    int ny = Math.Max(scr.Top + 44, Math.Min(scr.Bottom - CanvasH - 20, _dragStartLoc.Y + dy));
                    Location = new Point(nx, ny);
                    Native.BlitLayeredBitmap(Handle, _backBuffer, nx, ny);
                }
                return;
            }
            Point pt = ToLogical(e.Location);
            bool clickable = _addBtn.Contains(pt) || _cardPhoto.Contains(pt);
            int max = Math.Min(4, _notes.Count);
            for (int i = 0; !clickable && i < max; i++)
            {
                int ry = _card3.Y + 44 + i * 23;
                if (new Rectangle(_card3.X + 14, ry, _card3.Width - 24, 22).Contains(pt)) clickable = true;
            }
            bool overCard = _card1.Contains(pt) || _card2.Contains(pt) || _cardPhoto.Contains(pt) || _card3.Contains(pt);
            Cursor = clickable ? Cursors.Hand : ((!_settings.LockWidgetPosition && overCard) ? Cursors.SizeAll : Cursors.Default);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                if (Capture) Capture = false;
                if (_dragMoved)
                {
                    _settings.WidgetX = Left;
                    _settings.WidgetY = Top;
                    _settings.Save(ShellSettings.DefaultPath);
                    InvalidateGlass();
                    RenderWidgets();
                }
                else if (e.Button == MouseButtons.Left && _cardPhoto.Contains(ToLogical(e.Location)))
                {
                    AdvancePhoto();
                }
                SendToDesktopBottom();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop(); _timer.Dispose();
                _menu.Dispose();
                if (_backBuffer != null) _backBuffer.Dispose();
                if (_photoThumb != null) { _photoThumb.Dispose(); _photoThumb = null; }
                for (int i = 0; i < _glassCards.Length; i++)
                    if (_glassCards[i] != null) { _glassCards[i].Dispose(); _glassCards[i] = null; }
                _greetF.Dispose(); _clockF.Dispose(); _wxTempF.Dispose(); _wxSubF.Dispose(); _dateF.Dispose(); _secTitleF.Dispose();
                _ringValF.Dispose(); _ringLblF.Dispose(); _noteF.Dispose(); _noteDoneF.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
