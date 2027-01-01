using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MacShell
{
    // Nusa-style Hardware-Notch Dynamic Island Hub fused smoothly to the top edge of the screen:
    // Pitch-black OLED aesthetic with concave top shoulders, live Windows 11 SMTC album art + real timeline,
    // free synced lyrics (LRCLIB) both in the compact pill & expanded stage, 2-way Drag & Drop File Shelf, Pomodoro + Water, and Kemenag RI Prayer Times.
    internal sealed class SmartNotchForm : Form
    {
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

        public static volatile bool IsAnimating;

        private const int MaxW = 728, MaxH = 310;
        private const int ExpandedW = 552, ExpandedH = 276;
        private const int LyricsW = 684, LyricsH = 184;
        private const int LyricsSurfaceH = 212;
        private const float CompactH = 48f, PeekH = 40f;
        private const int CompactSurfaceH = 68;
        private static readonly float[] WaveFreqs = { 1.05f, 1.48f, 1.85f, 1.32f, 1.70f, 1.18f };
        private static readonly float[] WaveOffsets = { 0.0f, 1.3f, 2.7f, 0.8f, 3.6f, 2.1f };
        private static readonly string[] TabNames = { "Media", "Shelf", "Fokus", "Sholat" };

        private sealed class ShelfEntry
        {
            public string Path;
            public string Name;
            public string Meta;
            public Bitmap Icon;
        }

        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly System.Windows.Forms.Timer _secTimer;
        private readonly System.Windows.Forms.Timer _edgeTimer;
        private readonly System.Windows.Forms.Timer _eqTimer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly SystemAudioBrightness _audioProbe = new SystemAudioBrightness();
        private readonly MediaLyricsEngine _mediaEngine = new MediaLyricsEngine();

        private bool _enabled = true;
        private bool _fullscreenHidden;
        private bool _expanded;
        private bool _lyricsStageMode;
        private bool _edgePeek;
        private bool _mouseInside;
        private int _activeTab; // 0=Media, 1=Shelf, 2=Fokus, 3=Sholat

        // Live activity state
        private bool _wasCharging;
        private bool _hasBattery;
        private int _batPct = 100;
        private bool _camActive, _micActive;
        private bool _dlActive;
        private bool _wasDlActive;

        // Live Media + SMTC Timeline + Synced Lyrics state
        private string _mediaTitle = "";
        private string _mediaArtist = "";
        private string _mediaApp = "";
        private IntPtr _mediaHwnd = IntPtr.Zero;
        private bool _mediaPlaying;
        private DateTime _mediaLastPlayUtc = DateTime.MinValue;
        private Bitmap _mediaArt; // SMTC album cover art (96x96)
        private bool _hasArtGlow;
        private Color _artGlow1, _artGlow2;
        private Bitmap _mediaIcon; // fallback app icon
        private string _mediaIconKey = "";
        private double _mediaPosBaseSec;
        private double _mediaDurSec;
        private bool _mediaHasTimeline;
        private DateTime _mediaPosCapturedUtc = DateTime.UtcNow;
        private double _lyricOffsetSec;
        private bool _showCompactLyrics = true;
        private string _lastCompactLyric = "";
        private int _volPct = 60;
        private bool _volMuted;
        private bool _volDragging;
        private DateTime _volHudUntilUtc = DateTime.MinValue;

        // Silky 60FPS Apple/Nusa symmetric waveform
        private readonly float[] _waveBars = new float[6];
        private float _audioSmooth;
        private float _wavePhase;
        private double _waveLastSec;
        private int _waveSampleDiv;

        // File Shelf (2-way Drag & Drop)
        private readonly List<ShelfEntry> _shelf = new List<ShelfEntry>();
        private bool _dragHoverShelf;
        private int _shelfPressIdx = -1;
        private bool _shelfDragAllPress;
        private Point _shelfPressPt;
        private bool _shelfDraggedOut;
        private DateTime _lastEmptyClickUtc = DateTime.MinValue;
        private ContextMenuStrip _shelfMenu;

        // Focus Pomodoro + Daily Water Tracker
        private int _timerRemainSec;
        private bool _timerRunning;
        private int _waterGlasses;
        private string _waterDate = "";

        // Jadwal Sholat (Kemenag RI via Aladhan API, fetched once per day)
        private string _prayerCity = "Tangerang";
        private string _prayerDate = "";
        private readonly string[] _prayerNames = { "Subuh", "Dzuhur", "Ashar", "Maghrib", "Isya" };
        private readonly string[] _prayerTimes = { "--:--", "--:--", "--:--", "--:--", "--:--" };
        private bool _prayerLoaded;
        private bool _prayerFetching;
        private string _lastNotifiedPrayer = "";

        // Temporary toast banner inside the notch
        private string _bannerText = "";
        private Color _bannerDot = Color.FromArgb(52, 199, 89);
        private DateTime _bannerUntilUtc = DateTime.MinValue;

        // Silky wall-clock morph animation (240ms open / 190ms close, zero text reflow, zero slow-motion!)
        private float _curW = 216f, _curH = PeekH;
        private float _fromW = 216f, _fromH = PeekH;
        private float _tgtW = 216f, _tgtH = PeekH;
        private float _fromVis, _tgtVis;
        private float _visProgress;
        private double _morphStartSec;
        private float _morphDurSec = 0.22f;
        private bool _morphActive;
        private float _tabSliderIdx;
        private float _lyricFade = 1f;
        private string _lastDisplayedLyric = "";
        private double _animLastSec;
        private bool _wantVisible;
        private bool _hiResTimerActive;
        private int _hoverHit;
        private int _pollBusy;
        private int _idleSmtcSkip;
        private int _sysPollTick;

        private readonly LayeredSurface _surface = new LayeredSurface();
        private Bitmap _morphHubCache;     // temporary ExpandedW x ExpandedH snapshot ONLY during 200ms morph -> disposed immediately!
        private Bitmap _morphCompactCache; // temporary compact snapshot ONLY during 200ms morph -> disposed immediately!
        private Bitmap _glowSprite;
        private Color _glowSpriteC1, _glowSpriteC2;
        private readonly StringFormat _csf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        private readonly StringFormat _lsf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        private readonly StringFormat _rsf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        private Font _pillF = ShellFonts.Create(14.5f, true);
        private Font _tabF = ShellFonts.Create(12.5f, true);
        private Font _hdrF = ShellFonts.Create(16f, true);
        private Font _lyricCurF = ShellFonts.Create(14f, true);
        private Font _lyricNextF = ShellFonts.Create(12f);
        private Font _stageCurF = ShellFonts.Create(17.5f, true, true);
        private Font _stageCurSmallF = ShellFonts.Create(15.5f, true, true);
        private Font _stageDimF = ShellFonts.Create(14.5f);
        private Font _prayerTimeF = ShellFonts.Create(15.5f, true);
        private Font _bigTimeF = ShellFonts.Create(34f, true, true);
        private Font _subF = ShellFonts.Create(12.5f);
        private Font _btnF = ShellFonts.Create(12.5f, true);
        private Font _tinyF = ShellFonts.Create(11.5f);

        public void ReloadFonts()
        {
            _pillF.Dispose(); _tabF.Dispose(); _hdrF.Dispose(); _lyricCurF.Dispose(); _lyricNextF.Dispose();
            _stageCurF.Dispose(); _stageCurSmallF.Dispose(); _stageDimF.Dispose(); _prayerTimeF.Dispose();
            _bigTimeF.Dispose(); _subF.Dispose(); _btnF.Dispose(); _tinyF.Dispose();
            _pillF = ShellFonts.Create(14.5f, true);
            _tabF = ShellFonts.Create(12.5f, true);
            _hdrF = ShellFonts.Create(16f, true);
            _lyricCurF = ShellFonts.Create(14f, true);
            _lyricNextF = ShellFonts.Create(12f);
            _stageCurF = ShellFonts.Create(17.5f, true, true);
            _stageCurSmallF = ShellFonts.Create(15.5f, true, true);
            _stageDimF = ShellFonts.Create(14.5f);
            _prayerTimeF = ShellFonts.Create(15.5f, true);
            _bigTimeF = ShellFonts.Create(34f, true, true);
            _subF = ShellFonts.Create(12.5f);
            _btnF = ShellFonts.Create(12.5f, true);
            _tinyF = ShellFonts.Create(11.5f);
            if (Visible && IsHandleCreated) RenderNotch();
        }

        public SmartNotchForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AllowDrop = true;
            KeyPreview = true;
            Size = new Size(MaxW, MaxH);

            for (int i = 0; i < _waveBars.Length; i++) _waveBars[i] = 0.16f;
            ReadBatteryState(true);
            RefreshVolumeState();
            LoadLocalState();

            _animTimer = new System.Windows.Forms.Timer { Interval = 8 };
            _animTimer.Tick += delegate { StepAnim(); };

            _pollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _pollTimer.Tick += delegate { PollActivities(); };
            _pollTimer.Start();

            _secTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _secTimer.Tick += delegate { StepFocusTimer(); };

            _eqTimer = new System.Windows.Forms.Timer { Interval = 33 };
            _eqTimer.Tick += delegate { StepWaveform(); };

            _edgeTimer = new System.Windows.Forms.Timer { Interval = 110 };
            _edgeTimer.Tick += delegate { CheckTopCenterHover(); };
            _edgeTimer.Start();

            CreateHandle();
            FetchPrayerTimesAsync(false);

            Deactivate += delegate
            {
                if (_expanded && !_dragHoverShelf && !_volDragging && !_shelfDraggedOut && (_shelfMenu == null || !_shelfMenu.Visible))
                {
                    _expanded = false;
                    UpdateTargetSize();
                }
            };
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE; return cp; }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateTargetSize();
            RenderNotch();
        }

        private void SetHiResTimer(bool on)
        {
            if (on == _hiResTimerActive) return;
            try
            {
                if (on) timeBeginPeriod(1);
                else timeEndPeriod(1);
                _hiResTimerActive = on;
            }
            catch { }
        }

        private void DisposeMorphCaches()
        {
            if (_morphHubCache != null) { _morphHubCache.Dispose(); _morphHubCache = null; }
            if (_morphCompactCache != null) { _morphCompactCache.Dispose(); _morphCompactCache = null; }
        }

        private void CaptureMorphCaches()
        {
            DisposeMorphCaches();
            int hw = _lyricsStageMode ? LyricsW : ExpandedW;
            int hh = _lyricsStageMode ? LyricsH : ExpandedH;
            _morphHubCache = new Bitmap(hw, hh, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_morphHubCache))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                if (_lyricsStageMode) DrawWideLyricsStage(g, new Rectangle(0, 0, hw, hh));
                else DrawExpandedHub(g, new Rectangle(0, 0, hw, hh), _csf, _lsf);
            }

            int cw = Math.Max(200, Math.Min(544, (int)Math.Round(HasActiveMedia ? MeasureCompactMediaWidth() : 236f)));
            int ch = (int)CompactH;
            _morphCompactCache = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_morphCompactCache))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                DrawCompactContent(g, new Rectangle(0, 0, cw, ch), _csf);
            }
        }

        private void HideAndFreeCanvas()
        {
            _animTimer.Stop();
            _eqTimer.Stop();
            _morphActive = false;
            IsAnimating = false;
            SetHiResTimer(false);
            DisposeMorphCaches();
            if (Visible) Hide();
            _surface.Release();
            if (_glowSprite != null) { _glowSprite.Dispose(); _glowSprite = null; }
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!IsHandleCreated && !IsDisposed) CreateHandle();
            if (!enabled || _fullscreenHidden)
            {
                _expanded = false; _edgePeek = false; _visProgress = 0f; _wantVisible = false;
                HideAndFreeCanvas();
                return;
            }
            UpdateTargetSize();
        }

        public void SetFullscreenHidden(bool hidden)
        {
            _fullscreenHidden = hidden;
            if (hidden) { _expanded = false; _edgePeek = false; _visProgress = 0f; _wantVisible = false; HideAndFreeCanvas(); }
            else if (_enabled) { UpdateTargetSize(); }
        }

        private void CheckTopCenterHover()
        {
            if (!_enabled || _fullscreenHidden) return;
            Native.POINT pt;
            if (!Native.GetCursorPos(out pt)) return;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int midX = scr.Left + scr.Width / 2;

            bool lmbHeld = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
            if (lmbHeld && !_expanded && !_shelfDraggedOut && pt.Y <= scr.Top + 44 && Math.Abs(pt.X - midX) <= 240)
            {
                PruneMissingShelfItems();
                _lyricsStageMode = false;
                _activeTab = 1;
                _expanded = true;
                UpdateTargetSize();
                return;
            }

            bool inTrigger = pt.Y <= scr.Top + 3 && Math.Abs(pt.X - midX) <= 88;
            bool inShownPill = Visible && _visProgress > 0.2f && pt.Y <= scr.Top + (_expanded ? MaxH : 58) && Math.Abs(pt.X - midX) <= (int)(_curW * 0.55f + 18);
            bool nextPeek = inTrigger || (_edgePeek && inShownPill);
            if (nextPeek != _edgePeek)
            {
                _edgePeek = nextPeek;
                UpdateTargetSize();
            }
        }

        public void OnDisplayChanged()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            RenderNotch();
        }

        private void TriggerBanner(string text, Color dotCol, double seconds)
        {
            _bannerText = text;
            _bannerDot = dotCol;
            _bannerUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
            UpdateTargetSize();
        }

        private void RefreshVolumeState()
        {
            int p; bool m;
            if (_audioProbe.GetMasterVolume(out p, out m)) { _volPct = p; _volMuted = m; }
        }

        private void ReadBatteryState(bool initial)
        {
            PowerStatus ps = SystemInformation.PowerStatus;
            bool hasBat = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0;
            bool chg = ps.PowerLineStatus == PowerLineStatus.Online;
            int pct = hasBat ? (int)Math.Round(ps.BatteryLifePercent * 100) : 100;

            if (!initial && hasBat)
            {
                if (chg != _wasCharging)
                {
                    if (chg) TriggerBanner("Mengisi Daya · " + pct + "%", Color.FromArgb(52, 199, 89), 4.0);
                    else TriggerBanner("Daya Baterai · " + pct + "%", Color.FromArgb(255, 189, 46), 3.2);
                }
                else if (chg && pct == 100 && _batPct < 100)
                    TriggerBanner("Baterai Penuh · 100%", Color.FromArgb(52, 199, 89), 5.0);
                else if (!chg && pct <= 20 && _batPct > 20)
                    TriggerBanner("Baterai Rendah · " + pct + "%", Color.FromArgb(255, 69, 58), 5.0);
            }
            _hasBattery = hasBat;
            _wasCharging = chg;
            _batPct = pct;
        }

        private double GetCurrentMediaPositionSec()
        {
            double pos = _mediaPosBaseSec;
            if (_mediaPlaying)
            {
                double dt = (DateTime.UtcNow - _mediaPosCapturedUtc).TotalSeconds;
                if (dt > 0.0 && dt < 3600.0) pos += dt;
            }
            if (_mediaDurSec > 0.5 && pos > _mediaDurSec) pos = _mediaDurSec;
            return Math.Max(0.0, pos);
        }

        private void PollActivities()
        {
            if (!_enabled || _fullscreenHidden || _morphActive) return;
            ReadBatteryState(false);
            CheckPrayerNotification();

            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (_waterDate != today) { _waterDate = today; _waterGlasses = 0; SaveLocalState(); }
            if (_prayerDate != today && !_prayerFetching) FetchPrayerTimesAsync(false);

            if (!string.IsNullOrEmpty(_bannerText) && DateTime.UtcNow >= _bannerUntilUtc)
            {
                _bannerText = "";
                UpdateTargetSize();
            }

            if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;
            bool checkSys = (++_sysPollTick >= 3);
            if (checkSys) _sysPollTick = 0;
            bool prevCam = _camActive, prevMic = _micActive, prevDl = _dlActive;
            bool needHwndProbe = _mediaHwnd == IntPtr.Zero || !Native.IsWindow(_mediaHwnd);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool cam = checkSys ? IsDeviceConsentActive("webcam") : prevCam;
                    bool mic = checkSys ? IsDeviceConsentActive("microphone") : prevMic;
                    bool dl = checkSys ? HasActiveDownload() : prevDl;

                    // 1. Smart SMTC polling: instant every 1s when active/audio playing, throttled to every 3s when completely idle to save RAM/CPU!
                    bool wantFullSmtc = _mediaPlaying || _expanded || !string.IsNullOrEmpty(_mediaTitle) || _audioProbe.GetMasterPeakLevel() > 0.004f || (++_idleSmtcSkip >= 3);
                    MediaLyricsEngine.MediaSnapshot smtc;
                    if (wantFullSmtc)
                    {
                        _idleSmtcSkip = 0;
                        smtc = _mediaEngine.PollSmtc();
                    }
                    else
                    {
                        smtc = new MediaLyricsEngine.MediaSnapshot { CapturedUtc = DateTime.UtcNow };
                    }

                    // 2. Only probe Core Audio sessions + window list when SMTC has no playing session OR we don't yet have a valid window handle!
                    string caTitle = "", caApp = ""; IntPtr caHwnd = IntPtr.Zero;
                    bool caPlay = false;
                    if (!smtc.HasSession || (!smtc.IsPlaying && _audioProbe.GetMasterPeakLevel() > 0.004f) || (smtc.HasSession && needHwndProbe))
                        caPlay = _audioProbe.TryGetActiveAudioMedia(out caTitle, out caApp, out caHwnd);

                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)delegate
                        {
                            bool changed = (cam != _camActive) || (mic != _micActive) || (dl != _dlActive);
                            _camActive = cam;
                            _micActive = mic;
                            if (_wasDlActive && !dl)
                                TriggerBanner("Unduhan Selesai", Color.FromArgb(10, 132, 255), 3.5);
                            _wasDlActive = dl;
                            _dlActive = dl;

                            if (smtc.HasSession && (smtc.IsPlaying || caPlay || _expanded || (DateTime.UtcNow - _mediaLastPlayUtc).TotalSeconds <= 4.5))
                            {
                                bool trackChanged = !string.Equals(smtc.Title, _mediaTitle, StringComparison.Ordinal) || !string.Equals(smtc.Artist, _mediaArtist, StringComparison.Ordinal);
                                bool isNowPlaying = smtc.IsPlaying || caPlay;
                                if (trackChanged || isNowPlaying != _mediaPlaying) changed = true;

                                _mediaTitle = smtc.Title;
                                _mediaArtist = smtc.Artist;
                                _mediaApp = !string.IsNullOrEmpty(smtc.SourceApp) ? smtc.SourceApp : caApp;
                                if (caHwnd != IntPtr.Zero) _mediaHwnd = caHwnd;
                                _mediaPlaying = isNowPlaying;
                                if (isNowPlaying) _mediaLastPlayUtc = DateTime.UtcNow;

                                if (smtc.HasTimeline)
                                {
                                    _mediaHasTimeline = true;
                                    _mediaPosBaseSec = smtc.PositionSec;
                                    _mediaDurSec = smtc.DurationSec;
                                    _mediaPosCapturedUtc = smtc.CapturedUtc;
                                }
                                else if (trackChanged)
                                {
                                    _mediaHasTimeline = false;
                                    _mediaPosBaseSec = 0.0;
                                    _mediaDurSec = 0.0;
                                    _mediaPosCapturedUtc = DateTime.UtcNow;
                                }

                                if (smtc.ArtworkChanged)
                                {
                                    if (_mediaArt != null) { _mediaArt.Dispose(); _mediaArt = null; }
                                    _mediaArt = smtc.Artwork;
                                    UpdateArtGlowFromBitmap(_mediaArt);
                                    changed = true;
                                }
                                else if (smtc.Artwork != null)
                                {
                                    smtc.Artwork.Dispose();
                                }

                                if (trackChanged)
                                {
                                    _lyricOffsetSec = 0.0;
                                    _lastCompactLyric = "";
                                    EnsureMediaIcon(_mediaHwnd, _mediaApp, _mediaTitle);
                                    _mediaEngine.RequestLyricsForTrack(_mediaTitle, _mediaArtist, _mediaDurSec, delegate
                                    {
                                        if (!IsDisposed && IsHandleCreated)
                                            BeginInvoke((Action)delegate { UpdateTargetSize(); RenderNotch(); });
                                    });
                                }

                                if (isNowPlaying) StartWaveformIfNeeded();
                            }
                            else if (caPlay)
                            {
                                if (smtc.Artwork != null) smtc.Artwork.Dispose();
                                bool trackChanged = !string.Equals(caTitle, _mediaTitle, StringComparison.Ordinal);
                                if (trackChanged || !_mediaPlaying) changed = true;
                                _mediaTitle = caTitle;
                                _mediaArtist = "";
                                _mediaApp = caApp;
                                _mediaHwnd = caHwnd;
                                _mediaPlaying = true;
                                _mediaLastPlayUtc = DateTime.UtcNow;
                                if (trackChanged)
                                {
                                    if (_mediaArt != null) { _mediaArt.Dispose(); _mediaArt = null; }
                                    _hasArtGlow = false;
                                    _mediaHasTimeline = false;
                                    _mediaPosBaseSec = 0.0;
                                    _mediaDurSec = 0.0;
                                    _mediaPosCapturedUtc = DateTime.UtcNow;
                                    _lyricOffsetSec = 0.0;
                                    _lastCompactLyric = "";
                                    EnsureMediaIcon(caHwnd, caApp, caTitle);
                                    _mediaEngine.RequestLyricsForTrack(caTitle, "", 0.0, delegate
                                    {
                                        if (!IsDisposed && IsHandleCreated)
                                            BeginInvoke((Action)delegate { UpdateTargetSize(); RenderNotch(); });
                                    });
                                }
                                StartWaveformIfNeeded();
                            }
                            else
                            {
                                if (smtc.Artwork != null) smtc.Artwork.Dispose();
                                if (_mediaPlaying) { _mediaPlaying = false; changed = true; }
                                if (!string.IsNullOrEmpty(_mediaTitle) && !_expanded && (DateTime.UtcNow - _mediaLastPlayUtc).TotalSeconds > 4.5)
                                {
                                    _mediaTitle = ""; _mediaArtist = ""; _mediaApp = ""; _mediaHwnd = IntPtr.Zero;
                                    _mediaHasTimeline = false; _mediaPosBaseSec = 0.0; _mediaDurSec = 0.0;
                                    _lastCompactLyric = "";
                                    if (_mediaArt != null) { _mediaArt.Dispose(); _mediaArt = null; }
                                    _hasArtGlow = false;
                                    ReleaseMediaIcon();
                                    _mediaEngine.ResetLyrics();
                                    changed = true;
                                }
                            }

                            if (changed) UpdateTargetSize();
                            else if (_expanded && _activeTab == 0 && _mediaPlaying) RenderNotch();
                        });
                    }
                    else if (smtc.Artwork != null) smtc.Artwork.Dispose();
                }
                catch { }
                finally { Interlocked.Exchange(ref _pollBusy, 0); }
            });
        }

        private void CheckPrayerNotification()
        {
            if (!_prayerLoaded) return;
            string nowHm = DateTime.Now.ToString("HH:mm");
            string todayKey = DateTime.Now.ToString("yyyy-MM-dd") + "|";
            for (int i = 0; i < _prayerTimes.Length; i++)
            {
                if (_prayerTimes[i] == nowHm && _lastNotifiedPrayer != (todayKey + _prayerNames[i]))
                {
                    _lastNotifiedPrayer = todayKey + _prayerNames[i];
                    TriggerBanner("Waktu " + _prayerNames[i] + " · " + nowHm, Color.FromArgb(48, 209, 88), 6.0);
                    break;
                }
            }
        }

        private void FetchPrayerTimesAsync(bool force)
        {
            if (_prayerFetching) return;
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!force && _prayerLoaded && _prayerDate == today) return;
            _prayerFetching = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                    string city = _prayerCity;
                    try
                    {
                        string ipJson = HttpGetString("http://ip-api.com/json/?fields=city", 3500);
                        string det = ExtractJsonString(ipJson, "city");
                        if (!string.IsNullOrEmpty(det) && det.Length <= 32) city = det;
                    }
                    catch { }

                    string url = "https://api.aladhan.com/v1/timingsByCity?city=" + Uri.EscapeDataString(city) + "&country=Indonesia&method=20";
                    string json = HttpGetString(url, 5500);
                    string fajr = NormalizeHm(ExtractJsonString(json, "Fajr"));
                    string dhuhr = NormalizeHm(ExtractJsonString(json, "Dhuhr"));
                    string asr = NormalizeHm(ExtractJsonString(json, "Asr"));
                    string maghrib = NormalizeHm(ExtractJsonString(json, "Maghrib"));
                    string isha = NormalizeHm(ExtractJsonString(json, "Isha"));

                    if (!string.IsNullOrEmpty(fajr) && !string.IsNullOrEmpty(maghrib) && !IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)delegate
                        {
                            _prayerCity = city;
                            _prayerDate = today;
                            _prayerTimes[0] = fajr;
                            _prayerTimes[1] = dhuhr;
                            _prayerTimes[2] = asr;
                            _prayerTimes[3] = maghrib;
                            _prayerTimes[4] = isha;
                            _prayerLoaded = true;
                            if (_expanded && _activeTab == 3) RenderNotch();
                        });
                    }
                }
                catch { }
                finally { _prayerFetching = false; }
            });
        }

        private static string HttpGetString(string url, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "UnoVoid/1.0";
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        internal static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return "";
            string pat = "\"" + key + "\"";
            int idx = json.IndexOf(pat, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int col = json.IndexOf(':', idx + pat.Length);
            if (col < 0) return "";
            int q1 = json.IndexOf('"', col + 1);
            if (q1 < 0) return "";
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 <= q1) return "";
            return json.Substring(q1 + 1, q2 - q1 - 1).Trim();
        }

        internal static string NormalizeHm(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            if (s.Length >= 5 && s[2] == ':') return s.Substring(0, 5);
            return "";
        }

        internal static int FindNextPrayerIndex(string[] times, TimeSpan now, out TimeSpan remaining)
        {
            remaining = TimeSpan.Zero;
            for (int i = 0; i < times.Length; i++)
            {
                TimeSpan ts;
                if (TimeSpan.TryParse(times[i], out ts) && ts > now)
                {
                    remaining = ts - now;
                    return i;
                }
            }
            TimeSpan first;
            if (times.Length > 0 && TimeSpan.TryParse(times[0], out first))
                remaining = (TimeSpan.FromHours(24) - now) + first;
            return 0;
        }

        private static string LocalStatePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notch_state.txt"); } }

        private void LoadLocalState()
        {
            _waterDate = DateTime.Now.ToString("yyyy-MM-dd");
            try
            {
                if (!File.Exists(LocalStatePath)) return;
                foreach (string raw in File.ReadAllLines(LocalStatePath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("Water="))
                    {
                        string[] parts = line.Substring(6).Split('|');
                        int g;
                        if (parts.Length == 2 && parts[0] == _waterDate && int.TryParse(parts[1], out g))
                            _waterGlasses = Math.Max(0, Math.Min(16, g));
                    }
                    else if (line.StartsWith("CompactLyrics="))
                    {
                        bool b;
                        if (bool.TryParse(line.Substring(14).Trim(), out b)) _showCompactLyrics = b;
                    }
                    else if (line.StartsWith("Shelf="))
                    {
                        string p = line.Substring(6).Trim();
                        if ((File.Exists(p) || Directory.Exists(p)) && _shelf.Count < 6)
                            AddShelfPathInternal(p, false);
                    }
                }
            }
            catch { }
        }

        private void SaveLocalState()
        {
            try
            {
                List<string> lines = new List<string>();
                lines.Add("Water=" + _waterDate + "|" + _waterGlasses);
                lines.Add("CompactLyrics=" + _showCompactLyrics);
                foreach (ShelfEntry e in _shelf) lines.Add("Shelf=" + e.Path);
                File.WriteAllLines(LocalStatePath, lines.ToArray());
            }
            catch { }
        }

        private static string FormatShelfMeta(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    int cnt = 0;
                    try { cnt = Directory.GetFileSystemEntries(path).Length; } catch { }
                    return cnt > 0 ? ("Folder · " + cnt + " item") : "Folder";
                }
                FileInfo fi = new FileInfo(path);
                string ext = (fi.Extension ?? "").TrimStart('.').ToUpperInvariant();
                if (string.IsNullOrEmpty(ext)) ext = "FILE";
                long len = fi.Exists ? fi.Length : 0;
                string sz = len >= 1048576 ? ((len / 1048576.0).ToString("0.0") + " MB")
                    : (len >= 1024 ? ((len / 1024.0).ToString("0") + " KB") : (len + " B"));
                return ext + " · " + sz;
            }
            catch { return "File"; }
        }

        private static Bitmap LoadShelfPreviewIcon(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    return Native.ExtractHighResIconBitmap(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), 48);

                string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp")
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (Image src = Image.FromStream(fs, false, false))
                    {
                        LiquidGlassEngine.ApplyExifOrientation(src);
                        Bitmap thumb = new Bitmap(40, 40, PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(thumb))
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            using (GraphicsPath clip = Native.RoundedRect(new RectangleF(0, 0, 40, 40), 9f))
                            {
                                g.SetClip(clip);
                                double sc = Math.Max(40.0 / src.Width, 40.0 / src.Height);
                                float dw = (float)(src.Width * sc), dh = (float)(src.Height * sc);
                                g.DrawImage(src, (40f - dw) * 0.5f, (40f - dh) * 0.5f, dw, dh);
                            }
                        }
                        return thumb;
                    }
                }

                Bitmap ico = Native.ExtractHighResIconBitmap(path, 48);
                if (ico != null) return ico;
                using (Icon fi = Icon.ExtractAssociatedIcon(path))
                {
                    if (fi != null)
                    {
                        using (Bitmap raw = fi.ToBitmap())
                            return new Bitmap(raw, 40, 40);
                    }
                }
            }
            catch { }
            return null;
        }

        private void PruneMissingShelfItems()
        {
            bool changed = false;
            for (int i = _shelf.Count - 1; i >= 0; i--)
            {
                if (!File.Exists(_shelf[i].Path) && !Directory.Exists(_shelf[i].Path))
                {
                    if (_shelf[i].Icon != null) _shelf[i].Icon.Dispose();
                    _shelf.RemoveAt(i);
                    changed = true;
                }
            }
            if (changed) SaveLocalState();
        }

        private void PasteClipboardFilesToShelf()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return;
                System.Collections.Specialized.StringCollection list = Clipboard.GetFileDropList();
                if (list == null || list.Count == 0) return;
                foreach (string f in list) AddShelfPathInternal(f, false);
                SaveLocalState();
                RenderNotch();
            }
            catch { }
        }

        private void ShowShelfContextMenu(int idx, Point screenPt)
        {
            if (idx < 0 || idx >= _shelf.Count) return;
            ShelfEntry entry = _shelf[idx];
            if (_shelfMenu != null) { _shelfMenu.Dispose(); _shelfMenu = null; }
            _shelfMenu = MenuBarForm.CreateStyledMenu();
            ToolStripMenuItem openIt = new ToolStripMenuItem("Buka File");
            openIt.Click += delegate { _expanded = false; UpdateTargetSize(); Native.OpenUri(entry.Path); };
            ToolStripMenuItem copyIt = new ToolStripMenuItem("Salin File (Ctrl+C)");
            copyIt.Click += delegate
            {
                try
                {
                    System.Collections.Specialized.StringCollection sc = new System.Collections.Specialized.StringCollection();
                    sc.Add(entry.Path);
                    Clipboard.SetFileDropList(sc);
                }
                catch { }
            };
            ToolStripMenuItem revealIt = new ToolStripMenuItem("Buka Lokasi Folder");
            revealIt.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + entry.Path + "\"") { UseShellExecute = true }); }
                catch { }
            };
            ToolStripMenuItem rmIt = new ToolStripMenuItem("Hapus dari Shelf");
            rmIt.Click += delegate { int cur = _shelf.IndexOf(entry); if (cur >= 0) RemoveShelfAt(cur); };
            _shelfMenu.Items.AddRange(new ToolStripItem[] { openIt, copyIt, revealIt, new ToolStripSeparator(), rmIt });
            _shelfMenu.Show(screenPt);
        }

        private void AddShelfPathInternal(string path, bool save)
        {
            if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path))) return;
            foreach (ShelfEntry ex in _shelf)
                if (string.Equals(ex.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            while (_shelf.Count >= 6)
            {
                if (_shelf[0].Icon != null) _shelf[0].Icon.Dispose();
                _shelf.RemoveAt(0);
            }
            string name = Path.GetFileName(path.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name)) name = path;
            _shelf.Add(new ShelfEntry { Path = path, Name = name, Meta = FormatShelfMeta(path), Icon = LoadShelfPreviewIcon(path) });
            if (save) SaveLocalState();
        }

        private void RemoveShelfAt(int idx)
        {
            if (idx < 0 || idx >= _shelf.Count) return;
            if (_shelf[idx].Icon != null) _shelf[idx].Icon.Dispose();
            _shelf.RemoveAt(idx);
            SaveLocalState();
            RenderNotch();
        }

        private void ClearShelf()
        {
            foreach (ShelfEntry e in _shelf) if (e.Icon != null) e.Icon.Dispose();
            _shelf.Clear();
            SaveLocalState();
            RenderNotch();
        }

        private string GetMediaBrand()
        {
            if (_mediaApp.IndexOf("YouTube", StringComparison.OrdinalIgnoreCase) >= 0 || _mediaTitle.IndexOf("YouTube", StringComparison.OrdinalIgnoreCase) >= 0) return "YouTube";
            if (_mediaTitle.IndexOf("Instagram", StringComparison.OrdinalIgnoreCase) >= 0 || _mediaApp.IndexOf("Instagram", StringComparison.OrdinalIgnoreCase) >= 0) return "Instagram";
            if (_mediaApp.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0 || _mediaTitle.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0) return "Spotify";
            if (_mediaTitle.IndexOf("TikTok", StringComparison.OrdinalIgnoreCase) >= 0) return "TikTok";
            return "";
        }

        private void EnsureMediaIcon(IntPtr hwnd, string app, string title)
        {
            if (!string.IsNullOrEmpty(GetMediaBrand())) { ReleaseMediaIcon(); return; }
            string key = (app ?? "") + "|" + hwnd.ToInt64();
            if (key == _mediaIconKey && _mediaIcon != null) return;
            ReleaseMediaIcon();
            _mediaIconKey = key;
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return;
            try
            {
                string exe, aumid;
                string proc = Native.GetProcessInfoForWindow(hwnd, out exe, out aumid);
                if (!string.IsNullOrEmpty(exe) || !string.IsNullOrEmpty(aumid))
                    _mediaIcon = AppCatalog.LoadAppIcon(exe, proc, 64, aumid);
            }
            catch { }
        }

        private void ReleaseMediaIcon()
        {
            if (_mediaIcon != null) { _mediaIcon.Dispose(); _mediaIcon = null; }
            _mediaIconKey = "";
        }

        private void StartWaveformIfNeeded()
        {
            if (Visible && HasActiveMedia && _mediaPlaying && !_eqTimer.Enabled)
            {
                _waveLastSec = _clock.Elapsed.TotalSeconds;
                _eqTimer.Start();
            }
        }

        private void StepWaveform()
        {
            if (!Visible || !HasActiveMedia) { _eqTimer.Stop(); return; }
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.05, Math.Max(0.006, now - _waveLastSec));
            _waveLastSec = now;

            if (_mediaPlaying)
            {
                if (++_waveSampleDiv >= 2)
                {
                    _waveSampleDiv = 0;
                    float pk = _audioProbe.GetMasterPeakLevel();
                    float tgt = pk > 0.01f ? Math.Min(1f, (float)Math.Pow(pk, 0.70) * 0.95f) : 0.10f;
                    float k = tgt > _audioSmooth ? (1f - (float)Math.Exp(-14.0 * dt * 2.0)) : (1f - (float)Math.Exp(-6.0 * dt * 2.0));
                    _audioSmooth += (tgt - _audioSmooth) * k;

                    // Dynamically resize compact pill + trigger silky lyric cross-fade whenever the active lyric line changes!
                    if (_mediaEngine.LyricsFound)
                    {
                        string curL, nxtL;
                        if (_mediaEngine.GetLyricsAt(GetCurrentMediaPositionSec() + _lyricOffsetSec, out curL, out nxtL) && curL != _lastDisplayedLyric)
                        {
                            _lastDisplayedLyric = curL;
                            _lyricFade = 0f;
                            StartAnimLoop();
                            if (!_expanded && _showCompactLyrics && curL != _lastCompactLyric)
                            {
                                _lastCompactLyric = curL;
                                UpdateTargetSize();
                            }
                        }
                    }
                }
                _wavePhase += dt * (4.4f + _audioSmooth * 4.2f);
                float smooth = 1f - (float)Math.Exp(-16.0 * dt);
                for (int i = 0; i < _waveBars.Length; i++)
                {
                    float env = 1f - Math.Abs(i - 2.5f) * 0.19f;
                    float osc = 0.5f + 0.5f * (float)Math.Sin(_wavePhase * WaveFreqs[i] + WaveOffsets[i]);
                    float barTgt = 0.16f + (0.24f + 0.76f * _audioSmooth) * env * (0.30f + 0.70f * osc);
                    _waveBars[i] += (barTgt - _waveBars[i]) * smooth;
                }
            }
            else
            {
                float settle = 1f - (float)Math.Exp(-12.0 * dt);
                bool moving = false;
                for (int i = 0; i < _waveBars.Length; i++)
                {
                    _waveBars[i] += (0.14f - _waveBars[i]) * settle;
                    if (Math.Abs(_waveBars[i] - 0.14f) > 0.01f) moving = true;
                }
                if (!moving) _eqTimer.Stop();
            }

            if (!_animTimer.Enabled && (!_expanded || _activeTab == 0))
            {
                if (_expanded && _lyricsStageMode && _waveSampleDiv != 0) return;
                RenderNotch();
            }
        }

        private static bool IsDeviceConsentActive(string capability)
        {
            try
            {
                string basePath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + capability;
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(basePath, false))
                {
                    if (root == null) return false;
                    if (CheckConsentSubkeys(root, false)) return true;
                    using (RegistryKey np = root.OpenSubKey("NonPackaged", false))
                        if (np != null && CheckConsentSubkeys(np, true)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool CheckConsentSubkeys(RegistryKey parent, bool isNonPackaged)
        {
            foreach (string name in parent.GetSubKeyNames())
            {
                if (name == "NonPackaged") continue;
                try
                {
                    using (RegistryKey k = parent.OpenSubKey(name, false))
                    {
                        if (k == null) continue;
                        object start = k.GetValue("LastUsedTimeStart");
                        object stop = k.GetValue("LastUsedTimeStop");
                        if (start is long && stop is long && (long)start > 0 && (long)stop == 0)
                        {
                            if (isNonPackaged)
                            {
                                string exePath = name.Replace('#', '\\');
                                string procName = Path.GetFileNameWithoutExtension(exePath);
                                if (string.IsNullOrEmpty(procName) || Process.GetProcessesByName(procName).Length == 0)
                                    continue;
                            }
                            else
                            {
                                DateTime startUtc = DateTime.FromFileTimeUtc((long)start);
                                if ((DateTime.UtcNow - startUtc).TotalHours > 6.0) continue;
                            }
                            return true;
                        }
                    }
                }
                catch { }
            }
            return false;
        }

        private static bool HasActiveDownload()
        {
            try
            {
                string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (!Directory.Exists(dl)) return false;
                foreach (string f in Directory.GetFiles(dl, "*.crdownload")) return true;
                foreach (string f in Directory.GetFiles(dl, "*.part")) return true;
            }
            catch { }
            return false;
        }

        private void StepFocusTimer()
        {
            if (!_timerRunning) { _secTimer.Stop(); return; }
            if (_timerRemainSec > 0)
            {
                _timerRemainSec--;
                if (_timerRemainSec == 0)
                {
                    _timerRunning = false;
                    _secTimer.Stop();
                    TriggerBanner("Timer Fokus Selesai!", Color.FromArgb(52, 199, 89), 5.0);
                }
                else RenderNotch();
            }
        }

        private void StartFocusMinutes(int mins)
        {
            _timerRemainSec = mins * 60;
            _timerRunning = true;
            _secTimer.Start();
            RenderNotch();
        }

        private bool HasLiveBanner { get { return !string.IsNullOrEmpty(_bannerText) && DateTime.UtcNow < _bannerUntilUtc; } }
        private bool HasActiveMedia { get { return !string.IsNullOrEmpty(_mediaTitle) && (_mediaPlaying || _expanded || (DateTime.UtcNow - _mediaLastPlayUtc).TotalSeconds <= 4.5); } }

        private string GetCompactMediaDisplayText()
        {
            if (_showCompactLyrics && _mediaPlaying && _mediaEngine.LyricsFound)
            {
                string cur, nxt;
                if (_mediaEngine.GetLyricsAt(GetCurrentMediaPositionSec() + _lyricOffsetSec, out cur, out nxt) && !string.IsNullOrWhiteSpace(cur))
                    return cur;
            }
            return _mediaTitle ?? "";
        }

        private float MeasureCompactMediaWidth()
        {
            try
            {
                string txt = GetCompactMediaDisplayText();
                int tw = TextRenderer.MeasureText(txt, _pillF).Width;
                float maxCap = (_showCompactLyrics && _mediaEngine.LyricsFound) ? 520f : 380f;
                return Math.Max(264f, Math.Min(maxCap, tw + 132f));
            }
            catch { return 300f; }
        }

        private void RefreshVolumeStateAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    int p; bool m;
                    if (_audioProbe.GetMasterVolume(out p, out m) && !IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)delegate { _volPct = p; _volMuted = m; if (_expanded && _activeTab == 0 && !_animTimer.Enabled) RenderNotch(); });
                }
                catch { }
            });
        }

        private void StartAnimLoop()
        {
            if (!_animTimer.Enabled && Visible)
            {
                IsAnimating = true;
                SetHiResTimer(true);
                _animLastSec = _clock.Elapsed.TotalSeconds;
                _animTimer.Start();
            }
        }

        private void BeginMorph(float nextW, float nextH, float nextVis, float durationSec, bool captureSnapshots)
        {
            _fromW = _curW; _fromH = _curH; _fromVis = _visProgress;
            _tgtW = nextW; _tgtH = nextH; _tgtVis = nextVis;
            _morphDurSec = Math.Max(0.10f, durationSec);
            _morphStartSec = _clock.Elapsed.TotalSeconds;
            _morphActive = true;
            if (captureSnapshots) CaptureMorphCaches();
            StartAnimLoop();
        }

        private void UpdateTargetSize()
        {
            if (!_enabled || _fullscreenHidden)
            {
                _wantVisible = false;
                HideAndFreeCanvas();
                return;
            }

            float nextW = _tgtW, nextH = _tgtH;
            if (_expanded)
            {
                _wantVisible = true;
                if (_lyricsStageMode) { nextW = LyricsW; nextH = LyricsH; }
                else { nextW = ExpandedW; nextH = ExpandedH; }
                RefreshVolumeStateAsync();
            }
            else if (HasLiveBanner) { _wantVisible = true; nextW = 296f; nextH = CompactH; }
            else if (_camActive || _micActive) { _wantVisible = true; nextW = (_camActive && _micActive) ? 276f : 238f; nextH = CompactH; }
            else if (HasActiveMedia) { _wantVisible = true; nextW = MeasureCompactMediaWidth(); nextH = CompactH; }
            else if (_dlActive) { _wantVisible = true; nextW = 236f; nextH = CompactH; }
            else if (_timerRemainSec > 0) { _wantVisible = true; nextW = 214f; nextH = CompactH; }
            else if (_hasBattery && !_wasCharging && _batPct <= 20) { _wantVisible = true; nextW = 216f; nextH = CompactH; }
            else if (_edgePeek) { _wantVisible = true; nextW = _shelf.Count > 0 ? 236f : 196f; nextH = PeekH; }
            else { _wantVisible = false; }

            if (_wantVisible)
            {
                bool wasVisible = Visible;
                if (!wasVisible)
                {
                    _curW = nextW; _curH = nextH;
                    _visProgress = 0.01f;
                    _tabSliderIdx = _activeTab;
                    Show();
                    BeginMorph(nextW, nextH, 1f, 0.20f, false);
                }
                else
                {
                    bool bigMorph = Math.Abs(nextH - _curH) > 40f;
                    if (Math.Abs(nextW - _tgtW) > 1f || Math.Abs(nextH - _tgtH) > 1f || Math.Abs(1f - _visProgress) > 0.02f)
                        BeginMorph(nextW, nextH, 1f, bigMorph ? (_expanded ? 0.25f : 0.19f) : 0.18f, bigMorph);
                }
                StartWaveformIfNeeded();
                RenderNotch();
            }
            else if (Visible)
            {
                bool bigMorph = _curH > 60f;
                BeginMorph(_curW, _curH, 0f, 0.17f, bigMorph);
            }
        }

        private static float EaseOutQuint(float t)
        {
            float u = 1f - Math.Max(0f, Math.Min(1f, t));
            return 1f - u * u * u * u * u;
        }

        // Apple-style subtle elastic settle on expand (max ~1.8% overshoot, velvety cushion, zero wobble!)
        private static float EaseAppleExpand(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            if (t >= 1f) return 1f;
            float baseEase = 1f - (float)Math.Pow(1f - t, 3.6);
            float microSpring = (float)(Math.Sin(t * Math.PI) * (1f - t) * 0.032);
            return baseEase + microSpring;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            if (Math.Abs(edge1 - edge0) < 0.0001f) return x >= edge1 ? 1f : 0f;
            float t = Math.Max(0f, Math.Min(1f, (x - edge0) / (edge1 - edge0)));
            return t * t * (3f - 2f * t);
        }

        private void StepAnim()
        {
            if (!Visible) { _animTimer.Stop(); IsAnimating = false; SetHiResTimer(false); return; }
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.035, Math.Max(0.004, now - _animLastSec));
            _animLastSec = now;

            if (_morphActive)
            {
                float t = (float)((now - _morphStartSec) / _morphDurSec);
                if (t >= 1f)
                {
                    _curW = _tgtW; _curH = _tgtH; _visProgress = _tgtVis;
                    _morphActive = false;
                    DisposeMorphCaches();
                    if (!_wantVisible)
                    {
                        HideAndFreeCanvas();
                        return;
                    }
                }
                else
                {
                    bool expanding = _tgtH > _fromH + 40f;
                    float e = expanding ? EaseAppleExpand(t) : EaseOutQuint(t);
                    float eVis = EaseOutQuint(t);
                    _curW = Math.Max(96f, Math.Min(MaxW - 24f, _fromW + (_tgtW - _fromW) * e));
                    _curH = Math.Max(22f, Math.Min(MaxH - 12f, _fromH + (_tgtH - _fromH) * e));
                    _visProgress = Math.Max(0f, Math.Min(1f, _fromVis + (_tgtVis - _fromVis) * eVis));
                }
            }

            float tSmooth = 1f - (float)Math.Exp(-22.0 * dt);
            _tabSliderIdx += (_activeTab - _tabSliderIdx) * tSmooth;
            if (_lyricFade < 1f) _lyricFade = Math.Min(1f, _lyricFade + dt * 4.5f);

            bool settledTab = Math.Abs(_activeTab - _tabSliderIdx) < 0.006f;
            bool settledLyr = _lyricFade >= 0.995f;

            if (!_morphActive && settledTab && settledLyr)
            {
                _tabSliderIdx = _activeTab; _lyricFade = 1f;
                _animTimer.Stop();
                IsAnimating = false;
                SetHiResTimer(false);
            }
            RenderNotch();
        }

        // Authentic Nusa hardware-notch bounds fused flush to y = 0 at top bezel!
        private Rectangle GetPillRect()
        {
            int pw = (int)Math.Round(_curW), ph = (int)Math.Round(_curH);
            int px = (MaxW - pw) / 2;
            int slideOff = (int)Math.Round((1f - _visProgress) * -28f);
            return new Rectangle(px, slideOff, pw, ph);
        }

        // Authentic Nusa / MacBook Pro notch contour: concave top shoulders merging smoothly into the top bezel + plush rounded bottom corners!
        private static GraphicsPath CreateNusaNotchPath(Rectangle r, float bottomRad, float ear)
        {
            float br = Math.Min(bottomRad, Math.Min(r.Width * 0.45f, r.Height * 0.85f));
            float e = Math.Min(ear, r.Height * 0.45f);
            float x0 = r.Left, x1 = r.Right, y0 = r.Top, y1 = r.Bottom;
            GraphicsPath p = new GraphicsPath();
            // Top edge (slightly wider by ear on left & right so concave top shoulders curve cleanly down)
            p.AddLine(x0 - e, y0, x1 + e, y0);
            // Right concave top shoulder
            p.AddBezier(x1 + e, y0, x1 + e * 0.15f, y0, x1, y0 + e * 0.20f, x1, y0 + e);
            // Right side down to bottom-right corner
            p.AddLine(x1, y0 + e, x1, y1 - br);
            p.AddArc(x1 - br * 2f, y1 - br * 2f, br * 2f, br * 2f, 0, 90);
            // Bottom edge
            p.AddLine(x1 - br, y1, x0 + br, y1);
            // Bottom-left corner
            p.AddArc(x0, y1 - br * 2f, br * 2f, br * 2f, 90, 90);
            // Left side up to concave shoulder
            p.AddLine(x0, y1 - br, x0, y0 + e);
            // Left concave top shoulder
            p.AddBezier(x0, y0 + e, x0, y0 + e * 0.20f, x0 - e * 0.15f, y0, x0 - e, y0);
            p.CloseFigure();
            return p;
        }

        private void UpdateArtGlowFromBitmap(Bitmap bmp)
        {
            _hasArtGlow = false;
            if (bmp == null || bmp.Width < 4 || bmp.Height < 4) return;
            try
            {
                int rSum = 0, gSum = 0, bSum = 0, cnt = 0;
                int bestSat = -1;
                Color vivid = Color.FromArgb(130, 178, 255);
                for (int gy = 1; gy <= 4; gy++)
                {
                    int py = bmp.Height * gy / 5;
                    for (int gx = 1; gx <= 4; gx++)
                    {
                        Color c = bmp.GetPixel(bmp.Width * gx / 5, py);
                        int mx = Math.Max(c.R, Math.Max(c.G, c.B));
                        int mn = Math.Min(c.R, Math.Min(c.G, c.B));
                        int sat = mx - mn;
                        if (mx > 36)
                        {
                            rSum += c.R; gSum += c.G; bSum += c.B; cnt++;
                            if (sat > bestSat) { bestSat = sat; vivid = c; }
                        }
                    }
                }
                if (cnt == 0 || bestSat < 22) return; // grayscale covers keep sleek blue-violet default glow!
                int ar = Math.Min(255, Math.Max(90, (int)(vivid.R * 0.72 + (rSum / cnt) * 0.28 + 38)));
                int ag = Math.Min(255, Math.Max(90, (int)(vivid.G * 0.72 + (gSum / cnt) * 0.28 + 38)));
                int ab = Math.Min(255, Math.Max(110, (int)(vivid.B * 0.72 + (bSum / cnt) * 0.28 + 46)));
                _artGlow1 = Color.FromArgb(ar, ag, ab);
                _artGlow2 = Color.FromArgb(Math.Min(255, ar / 2 + 115), Math.Min(255, ag / 2 + 100), Math.Min(255, ab / 2 + 135));
                _hasArtGlow = true;
            }
            catch { _hasArtGlow = false; }
        }

        private void GetBrandColors(out Color c1, out Color c2)
        {
            if (_hasArtGlow) { c1 = _artGlow1; c2 = _artGlow2; return; }
            string b = GetMediaBrand();
            if (b == "YouTube") { c1 = Color.FromArgb(255, 72, 88); c2 = Color.FromArgb(255, 134, 96); }
            else if (b == "Instagram") { c1 = Color.FromArgb(245, 96, 160); c2 = Color.FromArgb(255, 174, 92); }
            else if (b == "Spotify") { c1 = Color.FromArgb(48, 215, 118); c2 = Color.FromArgb(92, 238, 178); }
            else if (b == "TikTok") { c1 = Color.FromArgb(72, 232, 240); c2 = Color.FromArgb(255, 84, 138); }
            else { c1 = Color.FromArgb(128, 176, 255); c2 = Color.FromArgb(178, 136, 255); }
        }

        private Bitmap EnsureGlowSprite(Color c1, Color c2)
        {
            if (_glowSprite != null && _glowSpriteC1 == c1 && _glowSpriteC2 == c2) return _glowSprite;
            if (_glowSprite != null) { _glowSprite.Dispose(); _glowSprite = null; }
            _glowSpriteC1 = c1; _glowSpriteC2 = c2;
            Bitmap bmp = new Bitmap(128, 64, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath gp = new GraphicsPath())
                {
                    gp.AddEllipse(0, 0, 128, 128);
                    using (PathGradientBrush pgb = new PathGradientBrush(gp))
                    {
                        pgb.CenterPoint = new PointF(64f, 64f);
                        pgb.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.45f, 1f },
                            Colors = new[] { Color.FromArgb(0, c1), Color.FromArgb(46, c2), Color.FromArgb(110, c1) }
                        };
                        g.FillPath(pgb, gp);
                    }
                }
            }
            _glowSprite = bmp;
            return _glowSprite;
        }

        private void RenderNotch()
        {
            if (!IsHandleCreated || !Visible) return;
            int surfH = (_expanded || _morphActive || _curH > CompactH + 4f)
                ? ((_lyricsStageMode && !_morphActive && _curH <= LyricsH + 6f) ? LyricsSurfaceH : MaxH)
                : CompactSurfaceH;
            if (!_surface.EnsureSize(MaxW, surfH)) return;

            Rectangle scr = Screen.PrimaryScreen.Bounds;
            int winX = scr.Left + (scr.Width - MaxW) / 2;
            int winY = scr.Top;
            Rectangle pill = GetPillRect();
            float activeExpH = _lyricsStageMode ? LyricsH : ExpandedH;
            float morphT = Math.Max(0f, Math.Min(1f, (_curH - CompactH) / Math.Max(20f, activeExpH - CompactH)));
            float bRad = 22f + morphT * 9f;
            float ear = 12f + morphT * 4f;
            bool isAnimating = _animTimer.Enabled;

            using (Graphics g = Graphics.FromImage(_surface.Bitmap))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = isAnimating ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;

                // Soft hardware drop shadow under notch
                using (GraphicsPath sh = CreateNusaNotchPath(new Rectangle(pill.X - 1, pill.Y + 3, pill.Width + 2, pill.Height + 2), bRad + 1f, ear))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(92, 0, 0, 0)))
                    g.FillPath(sb, sh);

                // Pure Nusa OLED pitch-black notch body
                using (GraphicsPath pp = CreateNusaNotchPath(pill, bRad, ear))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(pill.X - 18, pill.Y, pill.Width + 36, Math.Max(4, pill.Height)),
                        Color.FromArgb(253, 8, 9, 13), Color.FromArgb(254, 4, 5, 9), LinearGradientMode.Vertical))
                        g.FillPath(bg, pp);

                    // Pre-baked ultra-fast 2D elliptical radial glow at bottom edge (matches album cover / brand colors!)
                    bool showGlow = (_mediaPlaying && _audioSmooth > 0.02f && (!_expanded || _lyricsStageMode || _activeTab == 0))
                                    || (_expanded && _lyricsStageMode && HasActiveMedia);
                    if (showGlow)
                    {
                        Color gc1, gc2;
                        GetBrandColors(out gc1, out gc2);
                        float lv = Math.Min(1f, Math.Max(_expanded && _lyricsStageMode ? 0.32f : 0f, _audioSmooth));
                        float span = pill.Width * ((_expanded && _lyricsStageMode ? 0.62f : 0.48f) + lv * 0.28f);
                        float ax = pill.X + (pill.Width - span) * 0.5f;
                        float midX = pill.X + pill.Width * 0.5f;
                        int aHalo = (int)Math.Min(108, 28 + lv * 76);
                        int aCore = (int)Math.Min(165, 58 + lv * 98);

                        Bitmap gs = EnsureGlowSprite(gc1, gc2);
                        if (gs != null)
                        {
                            GraphicsState stGlow = g.Save();
                            g.SetClip(pp);
                            float gw = span * 1.35f;
                            float gh = (_expanded ? 36f : 20f) + lv * 14f;
                            using (ImageAttributes ia = new ImageAttributes())
                            {
                                ColorMatrix cm = new ColorMatrix { Matrix00 = 1f, Matrix11 = 1f, Matrix22 = 1f, Matrix33 = 0.28f + lv * 0.42f, Matrix44 = 1f };
                                ia.SetColorMatrix(cm);
                                g.DrawImage(gs, new Rectangle((int)(midX - gw * 0.5f), (int)(pill.Bottom - gh), (int)gw, (int)gh), 0, 0, gs.Width, gs.Height, GraphicsUnit.Pixel, ia);
                            }
                            g.Restore(stGlow);
                        }

                        using (LinearGradientBrush gHalo = new LinearGradientBrush(new RectangleF(ax, pill.Bottom - 4f, Math.Max(10f, span), 8f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                        {
                            gHalo.InterpolationColors = new ColorBlend
                            {
                                Positions = new[] { 0f, 0.28f, 0.5f, 0.72f, 1f },
                                Colors = new[]
                                {
                                    Color.FromArgb(0, gc1),
                                    Color.FromArgb(aHalo, gc1),
                                    Color.FromArgb(aHalo, Color.FromArgb((gc1.R + 255) / 2, (gc1.G + 255) / 2, (gc1.B + 255) / 2)),
                                    Color.FromArgb(aHalo, gc2),
                                    Color.FromArgb(0, gc2)
                                }
                            };
                            using (Pen hp = new Pen(gHalo, 3.8f + lv * 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawLine(hp, ax, pill.Bottom - 0.8f, ax + span, pill.Bottom - 0.8f);
                        }
                        using (LinearGradientBrush gCore = new LinearGradientBrush(new RectangleF(ax + span * 0.14f, pill.Bottom - 2f, Math.Max(10f, span * 0.72f), 4f), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                        {
                            gCore.InterpolationColors = new ColorBlend
                            {
                                Positions = new[] { 0f, 0.30f, 0.5f, 0.70f, 1f },
                                Colors = new[]
                                {
                                    Color.FromArgb(0, gc1),
                                    Color.FromArgb(aCore, gc1),
                                    Color.FromArgb(aCore, 236, 242, 255),
                                    Color.FromArgb(aCore, gc2),
                                    Color.FromArgb(0, gc2)
                                }
                            };
                            using (Pen cp = new Pen(gCore, 1.1f + lv * 0.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawLine(cp, ax + span * 0.14f, pill.Bottom - 0.8f, ax + span * 0.86f, pill.Bottom - 0.8f);
                        }
                    }

                    // Ultra-fast GPU-style scaled snapshot cross-fade during open/close morph (<0.5ms/frame, ZERO text re-flow or jitter!)
                    GraphicsState clipContent = g.Save();
                    g.SetClip(pp);
                    if (_morphActive && (_morphHubCache != null || _morphCompactCache != null))
                    {
                        float hubA = SmoothStep(0.24f, 0.86f, morphT);
                        float cmpA = 1f - SmoothStep(0.05f, 0.46f, morphT);

                        if (cmpA > 0.02f && _morphCompactCache != null)
                        {
                            float s = 0.90f + 0.10f * cmpA;
                            int dw = (int)Math.Round(_morphCompactCache.Width * s);
                            int dh = (int)Math.Round(_morphCompactCache.Height * s);
                            Rectangle dst = new Rectangle((MaxW - dw) / 2, pill.Y + (Math.Min(pill.Height, (int)CompactH) - dh) / 2, dw, dh);
                            using (ImageAttributes ia = new ImageAttributes())
                            {
                                ia.SetColorMatrix(new ColorMatrix { Matrix00 = 1f, Matrix11 = 1f, Matrix22 = 1f, Matrix33 = cmpA, Matrix44 = 1f });
                                g.DrawImage(_morphCompactCache, dst, 0, 0, _morphCompactCache.Width, _morphCompactCache.Height, GraphicsUnit.Pixel, ia);
                            }
                        }
                        if (hubA > 0.02f && _morphHubCache != null)
                        {
                            float sx = Math.Max(0.74f, Math.Min(1.02f, pill.Width / (float)_morphHubCache.Width));
                            float sy = Math.Max(0.74f, Math.Min(1.02f, pill.Height / (float)_morphHubCache.Height));
                            float sc = Math.Min(sx, sy);
                            int dw = (int)Math.Round(_morphHubCache.Width * sc);
                            int dh = (int)Math.Round(_morphHubCache.Height * sc);
                            Rectangle dst = new Rectangle((MaxW - dw) / 2, pill.Y, dw, dh);
                            using (ImageAttributes ia = new ImageAttributes())
                            {
                                ia.SetColorMatrix(new ColorMatrix { Matrix00 = 1f, Matrix11 = 1f, Matrix22 = 1f, Matrix33 = hubA, Matrix44 = 1f });
                                g.DrawImage(_morphHubCache, dst, 0, 0, _morphHubCache.Width, _morphHubCache.Height, GraphicsUnit.Pixel, ia);
                            }
                        }
                    }
                    else
                    {
                        if (_expanded && _lyricsStageMode && pill.Height > 120)
                            DrawWideLyricsStage(g, new Rectangle((MaxW - LyricsW) / 2, pill.Y, LyricsW, LyricsH));
                        else if (_expanded && pill.Height > 160)
                            DrawExpandedHub(g, new Rectangle((MaxW - ExpandedW) / 2, pill.Y, ExpandedW, ExpandedH), _csf, _lsf);
                        else
                            DrawCompactContent(g, pill, _csf);
                    }
                    g.Restore(clipContent);

                    using (Pen rim = new Pen(_dragHoverShelf ? Color.FromArgb(220, 0, 122, 255) : Color.FromArgb(20, 255, 255, 255), _dragHoverShelf ? 1.6f : 1f))
                        g.DrawPath(rim, pp);
                }
            }

            if (Left != winX || Top != winY || Width != MaxW || Height != surfH)
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, winX, winY, MaxW, surfH, Native.SWP_NOACTIVATE);
            byte alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(_visProgress * 255f)));
            _surface.Blit(Handle, winX, winY, alpha);
        }

        private void DrawSymmetricWaveform(Graphics g, float x, float midY, int count, float barW, float gap, float maxHalfH)
        {
            Color c1, c2;
            GetBrandColors(out c1, out c2);
            for (int i = 0; i < count; i++)
            {
                float t = count > 1 ? (float)i / (count - 1) : 0f;
                int cr = (int)(c1.R + (c2.R - c1.R) * t);
                int cg = (int)(c1.G + (c2.G - c1.G) * t);
                int cb = (int)(c1.B + (c2.B - c1.B) * t);
                float val = _waveBars[i % _waveBars.Length];
                float hh = Math.Max(barW * 0.52f, val * maxHalfH);
                float bx = x + i * (barW + gap) + barW * 0.5f;
                using (Pen pen = new Pen(Color.FromArgb(_mediaPlaying ? 235 : 115, cr, cg, cb), barW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(pen, bx, midY - hh, bx, midY + hh);
            }
        }

        private void DrawArtworkOrBadge(Graphics g, Rectangle r, float radius)
        {
            using (GraphicsPath bp = Native.RoundedRect(r, radius))
            {
                if (_mediaArt != null)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(bp);
                    g.DrawImage(_mediaArt, r);
                    g.Restore(st);
                    using (Pen rim = new Pen(Color.FromArgb(45, 255, 255, 255), 1f)) g.DrawPath(rim, bp);
                    return;
                }

                string brand = GetMediaBrand();
                Color c1, c2;
                GetBrandColors(out c1, out c2);
                if (string.IsNullOrEmpty(brand) && _mediaIcon != null)
                {
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(28, 255, 255, 255))) g.FillPath(bg, bp);
                    int pad = Math.Max(2, r.Width / 7);
                    g.DrawImage(_mediaIcon, new Rectangle(r.X + pad, r.Y + pad, r.Width - pad * 2, r.Height - pad * 2));
                }
                else
                {
                    using (LinearGradientBrush bbr = new LinearGradientBrush(r, c1, c2, 135f))
                        g.FillPath(bbr, bp);
                    float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f, s = r.Width * 0.24f;
                    if (brand == "Instagram")
                    {
                        float rw = r.Width * 0.50f;
                        using (GraphicsPath ig = Native.RoundedRect(new RectangleF(cx - rw * 0.5f, cy - rw * 0.5f, rw, rw), rw * 0.28f))
                        using (Pen p = new Pen(Color.White, Math.Max(1.4f, r.Width * 0.055f)))
                        {
                            g.DrawPath(p, ig);
                            g.DrawEllipse(p, cx - rw * 0.22f, cy - rw * 0.22f, rw * 0.44f, rw * 0.44f);
                        }
                        using (SolidBrush dot = new SolidBrush(Color.White))
                            g.FillEllipse(dot, cx + rw * 0.20f, cy - rw * 0.30f, Math.Max(1.8f, r.Width * 0.07f), Math.Max(1.8f, r.Width * 0.07f));
                    }
                    else if (brand == "Spotify")
                    {
                        using (Pen p = new Pen(Color.White, Math.Max(1.5f, r.Width * 0.065f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawArc(p, cx - s * 1.15f, cy - s * 0.85f, s * 2.3f, s * 1.1f, 210, 120);
                            g.DrawArc(p, cx - s * 0.90f, cy - s * 0.32f, s * 1.8f, s * 0.95f, 210, 120);
                            g.DrawArc(p, cx - s * 0.66f, cy + s * 0.16f, s * 1.32f, s * 0.80f, 210, 120);
                        }
                    }
                    else
                    {
                        PointF[] tri = { new PointF(cx - s * 0.65f, cy - s * 0.85f), new PointF(cx + s * 0.95f, cy), new PointF(cx - s * 0.65f, cy + s * 0.85f) };
                        g.FillPolygon(Brushes.White, tri);
                    }
                }
                using (Pen rim = new Pen(Color.FromArgb(48, 255, 255, 255), 1f))
                    g.DrawPath(rim, bp);
            }
        }

        private void DrawCenteredDotText(Graphics g, Rectangle pill, Color dotColor, string text, Color? secondDot = null)
        {
            float dotSz = 8f;
            float dotsW = secondDot.HasValue ? (dotSz * 2f + 5f) : dotSz;
            float gap = 9f;
            float maxTextW = Math.Max(40f, pill.Width - 36f - dotsW - gap);
            float measuredW = Math.Min(maxTextW, g.MeasureString(text, _pillF, (int)maxTextW, _lsf).Width);
            float totalW = dotsW + gap + measuredW;
            float startX = pill.X + (pill.Width - totalW) * 0.5f;
            float dotY = pill.Y + (pill.Height - dotSz) * 0.5f;

            using (SolidBrush db = new SolidBrush(dotColor))
                g.FillEllipse(db, startX, dotY, dotSz, dotSz);
            if (secondDot.HasValue)
            {
                using (SolidBrush db2 = new SolidBrush(secondDot.Value))
                    g.FillEllipse(db2, startX + dotSz + 5f, dotY, dotSz, dotSz);
            }
            g.DrawString(text, _pillF, Brushes.White, new RectangleF(startX + dotsW + gap, pill.Y - 0.5f, maxTextW + 2f, pill.Height), _lsf);
        }

        private void DrawCompactContent(Graphics g, Rectangle pill, StringFormat csf)
        {
            if (HasLiveBanner)
            {
                DrawCenteredDotText(g, pill, _bannerDot, _bannerText);
                return;
            }
            if (_camActive || _micActive)
            {
                string txt = (_camActive && _micActive) ? "Kamera & Mic Aktif" : (_camActive ? "Kamera Aktif" : "Mikrofon Aktif");
                if (_camActive && _micActive) DrawCenteredDotText(g, pill, Color.FromArgb(48, 209, 88), txt, Color.FromArgb(255, 159, 10));
                else DrawCenteredDotText(g, pill, _camActive ? Color.FromArgb(48, 209, 88) : Color.FromArgb(255, 159, 10), txt);
                return;
            }
            if (HasActiveMedia)
            {
                // Perfectly balanced symmetric compact media pill: [15px][28px Art][11px] [Centered Text] [11px][28px Wave Slot][15px]
                const int padX = 15, sideSlot = 28, innerGap = 11;
                DrawArtworkOrBadge(g, new Rectangle(pill.X + padX, pill.Y + (pill.Height - sideSlot) / 2, sideSlot, sideSlot), 8f);
                float waveW = 5 * 2.4f + 4 * 2.6f; // 22.4px centered cleanly in right 28px slot
                float waveX = pill.Right - padX - sideSlot + (sideSlot - waveW) * 0.5f;
                DrawSymmetricWaveform(g, waveX, pill.Y + pill.Height * 0.5f, 5, 2.4f, 2.6f, 8.5f);

                string disp = GetCompactMediaDisplayText();
                float lEase = 1f - (1f - _lyricFade) * (1f - _lyricFade) * (1f - _lyricFade);
                int lAlpha = (_showCompactLyrics && _mediaEngine.LyricsFound) ? (int)Math.Max(30, Math.Min(255, Math.Round(lEase * 255f))) : 255;
                float lDy = (_showCompactLyrics && _mediaEngine.LyricsFound) ? (1f - lEase) * 4.5f : 0f;
                int inset = padX + sideSlot + innerGap;
                using (SolidBrush txtB = new SolidBrush(Color.FromArgb(lAlpha, 246, 248, 255)))
                    g.DrawString(disp, _pillF, txtB, new RectangleF(pill.X + inset, pill.Y - 0.5f + lDy, Math.Max(24f, pill.Width - inset * 2), pill.Height), csf);
                return;
            }
            if (_dlActive)
            {
                DrawCenteredDotText(g, pill, Color.FromArgb(10, 132, 255), "Mengunduh file...");
                return;
            }
            if (_timerRemainSec > 0)
            {
                string ts = string.Format("{0:D2}:{1:D2}", _timerRemainSec / 60, _timerRemainSec % 60);
                DrawCenteredDotText(g, pill, _timerRunning ? Color.FromArgb(10, 132, 255) : Color.FromArgb(255, 189, 46), "Fokus  " + ts);
                return;
            }
            if (_hasBattery && !_wasCharging && _batPct <= 20)
            {
                DrawCenteredDotText(g, pill, Color.FromArgb(255, 69, 58), "Baterai " + _batPct + "%");
                return;
            }

            string peekTxt = _shelf.Count > 0 ? ("Smart Notch · " + _shelf.Count + " file") : "Smart Notch";
            DrawCenteredDotText(g, pill, Color.FromArgb(10, 132, 255), peekTxt);
        }

        // ======================== NUSA WIDE LYRICS MODE (2-COLUMN STAGE) ========================

        private static void GetWideLyricsRects(Rectangle pill, out Rectangle rArt, out Rectangle rQuote, out Rectangle rPrev, out Rectangle rPlay, out Rectangle rNext, out Rectangle rHub, out Rectangle rSyncM, out Rectangle rSyncP)
        {
            const int leftX = 28, leftW = 266;
            rArt = new Rectangle(pill.X + leftX, pill.Y + 24, 64, 64);
            // 4 buttons (36px each) + 3 gaps (18px) = 198px -> centered dead-center inside left column (28..294)
            int btnStart = pill.X + leftX + (leftW - 198) / 2;
            int btnY = pill.Y + 130;
            rQuote = new Rectangle(btnStart, btnY, 36, 36);
            rPrev = new Rectangle(btnStart + 54, btnY, 36, 36);
            rPlay = new Rectangle(btnStart + 108, btnY, 36, 36);
            rNext = new Rectangle(btnStart + 162, btnY, 36, 36);
            rHub = new Rectangle(pill.Right - 42, pill.Y + 12, 28, 22);
            rSyncM = new Rectangle(pill.Right - 74, pill.Bottom - 26, 30, 18);
            rSyncP = new Rectangle(pill.Right - 42, pill.Bottom - 26, 30, 18);
        }

        private void DrawWideLyricsStage(Graphics g, Rectangle pill)
        {
            Rectangle rArt, rQuote, rPrev, rPlay, rNext, rHub, rSyncM, rSyncP;
            GetWideLyricsRects(pill, out rArt, out rQuote, out rPrev, out rPlay, out rNext, out rHub, out rSyncM, out rSyncP);

            // --- LEFT COLUMN (28..294): Album Art + Balanced Title/Artist + Thin Timeline + Centered Minimalist Controls ---
            DrawArtworkOrBadge(g, rArt, 14f);

            string title = HasActiveMedia ? _mediaTitle : "Tidak ada media";
            string sub = HasActiveMedia
                ? (!string.IsNullOrEmpty(_mediaArtist) ? _mediaArtist : _mediaApp)
                : "Putar Spotify atau YouTube";
            int metaX = rArt.Right + 14;
            int metaW = (pill.X + 294) - metaX;
            g.DrawString(title, _hdrF, Brushes.White, new RectangleF(metaX, pill.Y + 33, metaW, 23), _lsf);
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(142, 152, 170)))
                g.DrawString(sub, _subF, sb, new RectangleF(metaX, pill.Y + 57, metaW, 19), _lsf);

            // Sleek timeline: [02:59]  [==========-----]  [-01:17]
            double curPos = GetCurrentMediaPositionSec();
            string elapsedStr = FormatSec(curPos);
            string remainStr = _mediaHasTimeline ? ("-" + FormatSec(Math.Max(0.0, _mediaDurSec - curPos))) : "--:--";
            Rectangle progTrack = new Rectangle(pill.X + 72, pill.Y + 109, 174, 4);
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(182, 190, 208)))
            {
                g.DrawString(elapsedStr, _tinyF, tb, new RectangleF(pill.X + 28, progTrack.Y - 6, 40, 16), _lsf);
                g.DrawString(remainStr, _tinyF, tb, new RectangleF(progTrack.Right + 4, progTrack.Y - 6, 44, 16), _rsf);
            }
            using (GraphicsPath pbg = Native.RoundedRect(progTrack, 2f))
            using (SolidBrush pbb = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
                g.FillPath(pbb, pbg);
            if (_mediaHasTimeline && _mediaDurSec > 1.0)
            {
                float frac = (float)Math.Max(0.0, Math.Min(1.0, curPos / _mediaDurSec));
                int fw = Math.Max(4, (int)Math.Round(progTrack.Width * frac));
                using (GraphicsPath pfg = Native.RoundedRect(new Rectangle(progTrack.X, progTrack.Y, fw, progTrack.Height), 2f))
                using (SolidBrush pfb = new SolidBrush(Color.FromArgb(242, 246, 255)))
                    g.FillPath(pfb, pfg);
            }

            // Centered minimalist transport row: [💬]  [<<]  [||]  [>>]
            DrawStageControlBtn(g, rQuote, 20, _hoverHit == 20);
            DrawStageControlBtn(g, rPrev, 11, _hoverHit == 11);
            DrawStageControlBtn(g, rPlay, 12, _hoverHit == 12);
            DrawStageControlBtn(g, rNext, 13, _hoverHit == 13);

            // --- RIGHT COLUMN (328..656): Airy, Symmetrical 3-Line Synced Lyrics Stage ---
            float rx = pill.X + 328f;
            float rw = (pill.Right - 28f) - rx;
            float midY = pill.Y + pill.Height * 0.50f;

            string prevL = "", curL = "", nextL = "";
            bool hasLyr = HasActiveMedia && _mediaEngine.GetLyricsWindow(curPos + _lyricOffsetSec, out prevL, out curL, out nextL);
            if (hasLyr)
            {
                float lEase = 1f - (1f - _lyricFade) * (1f - _lyricFade) * (1f - _lyricFade);
                float slideDy = (1f - lEase) * 10f;
                int prevA = (int)Math.Max(36, Math.Min(96, Math.Round(96f * (0.65f + 0.35f * lEase))));
                int curA = (int)Math.Max(70, Math.Min(255, Math.Round(255f * (0.28f + 0.72f * lEase))));
                int nxtA = (int)Math.Max(42, Math.Min(120, Math.Round(120f * (0.55f + 0.45f * lEase))));

                if (!string.IsNullOrEmpty(prevL))
                {
                    using (SolidBrush pb = new SolidBrush(Color.FromArgb(prevA, 214, 222, 236)))
                        g.DrawString(prevL, _stageDimF, pb, new RectangleF(rx, midY - 43f + slideDy * 0.5f, rw, 24f), _lsf);
                }

                // Auto-fit active line font if unusually long so lyrics stay complete & balanced!
                Font activeF = g.MeasureString(curL, _stageCurF, 1200, _lsf).Width > rw ? _stageCurSmallF : _stageCurF;
                RectangleF curR = new RectangleF(rx, midY - 14f + slideDy, rw, 28f);
                using (SolidBrush bloom = new SolidBrush(Color.FromArgb((int)(curA * 0.14f), 205, 226, 255)))
                    g.DrawString(curL, activeF, bloom, new RectangleF(curR.X, curR.Y + 1.0f, curR.Width, curR.Height), _lsf);
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(curA, 255, 255, 255)))
                    g.DrawString(curL, activeF, cb, curR, _lsf);

                if (!string.IsNullOrEmpty(nextL))
                {
                    using (SolidBrush nb = new SolidBrush(Color.FromArgb(nxtA, 214, 222, 236)))
                        g.DrawString(nextL, _stageDimF, nb, new RectangleF(rx, midY + 19f + slideDy * 0.8f, rw, 24f), _lsf);
                }

                // Subtle -2s / +2s sync nudges only appear on hover inside notch
                if (_mouseInside || _hoverHit == 18 || _hoverHit == 19)
                {
                    using (SolidBrush s1 = new SolidBrush(_hoverHit == 18 ? Color.White : Color.FromArgb(95, 135, 150, 175)))
                        g.DrawString("-2s", _tinyF, s1, rSyncM, _csf);
                    using (SolidBrush s2 = new SolidBrush(_hoverHit == 19 ? Color.White : Color.FromArgb(95, 135, 150, 175)))
                        g.DrawString("+2s", _tinyF, s2, rSyncP, _csf);
                }
            }
            else
            {
                string msg = !HasActiveMedia ? "Putar lagu untuk melihat lirik"
                    : (_mediaEngine.LyricsLoading ? "Mencari lirik sinkron..." : "Lirik tidak tersedia untuk lagu ini");
                using (SolidBrush mb = new SolidBrush(Color.FromArgb(132, 142, 162)))
                    g.DrawString(msg, _stageDimF, mb, new RectangleF(rx, midY - 13f, rw, 26f), _lsf);
            }

            // Ultra-minimalist top-right 3-dot Hub switch (nearly invisible until hovered)
            if (_hoverHit == 21)
            {
                using (GraphicsPath hp = Native.RoundedRect(rHub, 10f))
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                    g.FillPath(hb, hp);
            }
            Color dotC = _hoverHit == 21 ? Color.White : Color.FromArgb(_mouseInside ? 130 : 48, 210, 220, 236);
            using (SolidBrush db = new SolidBrush(dotC))
            {
                float dcy = rHub.Y + rHub.Height * 0.5f - 1.5f;
                float dcx = rHub.X + rHub.Width * 0.5f;
                g.FillEllipse(db, dcx - 7.0f, dcy, 3.0f, 3.0f);
                g.FillEllipse(db, dcx - 1.5f, dcy, 3.0f, 3.0f);
                g.FillEllipse(db, dcx + 4.0f, dcy, 3.0f, 3.0f);
            }

            // Brief volume badge when scrolling mouse wheel on Lyrics Stage
            if (DateTime.UtcNow < _volHudUntilUtc)
            {
                Rectangle vR = new Rectangle(pill.Right - 96, pill.Y + 12, 48, 22);
                using (GraphicsPath vp = Native.RoundedRect(vR, 11f))
                using (SolidBrush vb = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                    g.FillPath(vb, vp);
                g.DrawString(_volMuted ? "Mute" : (_volPct + "%"), _tinyF, Brushes.White, vR, _csf);
            }
        }

        private void DrawStageControlBtn(Graphics g, Rectangle r, int kind, bool hov)
        {
            if (hov)
            {
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
                    g.FillEllipse(hb, r);
            }
            float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
            Color ic = (kind == 20 || hov) ? Color.White : Color.FromArgb(228, 234, 244);
            using (SolidBrush ib = new SolidBrush(ic))
            {
                if (kind == 20)
                {
                    // Apple Music / Nusa speech-bubble lyrics icon (rounded chat bubble + tail + two dark lyric lines)
                    RectangleF bub = new RectangleF(cx - 8.2f, cy - 7.0f, 16.4f, 12.2f);
                    using (GraphicsPath bp = Native.RoundedRect(bub, 4.2f))
                        g.FillPath(ib, bp);
                    g.FillPolygon(ib, new[] { new PointF(cx - 4.2f, bub.Bottom - 0.5f), new PointF(cx - 1.0f, bub.Bottom - 0.5f), new PointF(cx - 5.2f, bub.Bottom + 3.2f) });
                    using (Pen cut = new Pen(Color.FromArgb(10, 12, 16), 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(cut, cx - 4.4f, cy - 2.6f, cx + 4.4f, cy - 2.6f);
                        g.DrawLine(cut, cx - 4.4f, cy + 1.0f, cx + 2.0f, cy + 1.0f);
                    }
                }
                else if (kind == 11)
                {
                    // Clean double-left rewind triangles <<
                    g.FillPolygon(ib, new[] { new PointF(cx - 7.8f, cy), new PointF(cx - 0.6f, cy - 5.4f), new PointF(cx - 0.6f, cy + 5.4f) });
                    g.FillPolygon(ib, new[] { new PointF(cx - 0.4f, cy), new PointF(cx + 6.8f, cy - 5.4f), new PointF(cx + 6.8f, cy + 5.4f) });
                }
                else if (kind == 13)
                {
                    // Clean double-right forward triangles >>
                    g.FillPolygon(ib, new[] { new PointF(cx - 6.8f, cy - 5.4f), new PointF(cx + 0.4f, cy), new PointF(cx - 6.8f, cy + 5.4f) });
                    g.FillPolygon(ib, new[] { new PointF(cx + 0.6f, cy - 5.4f), new PointF(cx + 7.8f, cy), new PointF(cx + 0.6f, cy + 5.4f) });
                }
                else if (kind == 12)
                {
                    // Minimalist crisp OLED white Play / Pause glyph
                    if (_mediaPlaying)
                    {
                        using (GraphicsPath p1 = Native.RoundedRect(new RectangleF(cx - 5.4f, cy - 7.2f, 3.8f, 14.4f), 1.6f))
                        using (GraphicsPath p2 = Native.RoundedRect(new RectangleF(cx + 1.6f, cy - 7.2f, 3.8f, 14.4f), 1.6f))
                        {
                            g.FillPath(ib, p1);
                            g.FillPath(ib, p2);
                        }
                    }
                    else
                    {
                        g.FillPolygon(ib, new[] { new PointF(cx - 4.8f, cy - 7.6f), new PointF(cx + 7.8f, cy), new PointF(cx - 4.8f, cy + 7.6f) });
                    }
                }
            }
        }

        // ======================== EXPANDED NUSA-STYLE 4-TAB HUB ========================

        private static Rectangle GetTabRect(Rectangle pill, int idx)
        {
            int barX = pill.X + 24, barW = 340, barY = pill.Y + 13, barH = 28;
            int w = barW / 4;
            return new Rectangle(barX + idx * w, barY, w, barH);
        }

        private void DrawExpandedHub(Graphics g, Rectangle pill, StringFormat csf, StringFormat lsf)
        {
            Rectangle segBar = new Rectangle(pill.X + 24, pill.Y + 13, 340, 28);
            using (GraphicsPath sp = Native.RoundedRect(segBar, 14f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(12, 255, 255, 255)))
                g.FillPath(sb, sp);

            // Smooth sliding active tab pill highlight
            int tabW = segBar.Width / 4;
            RectangleF slideR = new RectangleF(segBar.X + _tabSliderIdx * tabW + 2f, segBar.Y + 2f, tabW - 4f, segBar.Height - 4f);
            using (GraphicsPath stp = Native.RoundedRect(slideR, 12f))
            using (SolidBrush stb = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                g.FillPath(stb, stp);

            for (int i = 0; i < 4; i++)
            {
                Rectangle tr = GetTabRect(pill, i);
                bool sel = (_activeTab == i);
                bool hov = (_hoverHit == 100 + i);
                if (!sel && hov)
                {
                    Rectangle inner = new Rectangle(tr.X + 2, tr.Y + 2, tr.Width - 4, tr.Height - 4);
                    using (GraphicsPath tp = Native.RoundedRect(inner, 12f))
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(16, 255, 255, 255)))
                        g.FillPath(tb, tp);
                }
                string lbl = (i == 1 && _shelf.Count > 0) ? ("Shelf (" + _shelf.Count + ")") : TabNames[i];
                using (SolidBrush fc = new SolidBrush(sel ? Color.White : Color.FromArgb(136, 146, 166)))
                    g.DrawString(lbl, _tabF, fc, tr, csf);
            }

            // Clean right-aligned status indicator
            string stTxt = _camActive ? "Kamera" : (_micActive ? "Mic" : (_hasBattery ? (_batPct + "%" + (_wasCharging ? " +" : "")) : DateTime.Now.ToString("HH:mm")));
            Color stDot = _camActive ? Color.FromArgb(48, 209, 88) : (_micActive ? Color.FromArgb(255, 159, 10) : (_wasCharging ? Color.FromArgb(48, 209, 88) : (_batPct <= 20 ? Color.FromArgb(255, 69, 58) : Color.FromArgb(130, 150, 185))));
            float stW = Math.Min(76f, g.MeasureString(stTxt, _tinyF).Width + 2f);
            float stRight = pill.Right - 24f;
            using (SolidBrush db = new SolidBrush(stDot)) g.FillEllipse(db, stRight - stW - 12f, pill.Y + 23.5f, 6.5f, 6.5f);
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(164, 174, 194)))
                g.DrawString(stTxt, _tinyF, tb, new RectangleF(stRight - stW - 2f, pill.Y + 16f, stW + 2f, 22f), _rsf);

            Rectangle body = new Rectangle(pill.X + 24, pill.Y + 50, pill.Width - 48, pill.Height - 62);
            if (_activeTab == 0) DrawTabMedia(g, body, csf, lsf);
            else if (_activeTab == 1) DrawTabShelf(g, body, csf, lsf);
            else if (_activeTab == 2) DrawTabFocus(g, body, csf, lsf);
            else DrawTabPrayer(g, body, csf, lsf);
        }

        private void DrawTabMedia(Graphics g, Rectangle body, StringFormat csf, StringFormat lsf)
        {
            // Row 1: [60x60 Real Album Art] [Title + Artist] [Waveform] [Lirik pill]
            Rectangle artR = new Rectangle(body.X, body.Y + 2, 60, 60);
            DrawArtworkOrBadge(g, artR, 15f);

            Rectangle lyrTogR = new Rectangle(body.Right - 50, body.Y + 20, 50, 24);
            using (GraphicsPath ltp = Native.RoundedRect(lyrTogR, 12f))
            using (SolidBrush ltb = new SolidBrush(_showCompactLyrics ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(18, 255, 255, 255)))
                g.FillPath(ltb, ltp);
            using (SolidBrush ltc = new SolidBrush(_showCompactLyrics ? Color.White : Color.FromArgb(135, 145, 165)))
                g.DrawString("Lirik", _tinyF, ltc, lyrTogR, csf);

            float waveW = 6 * 2.8f + 5 * 3.0f;
            float waveX = lyrTogR.Left - 14f - waveW;
            DrawSymmetricWaveform(g, waveX, artR.Y + artR.Height * 0.5f, 6, 2.8f, 3.0f, 14.5f);

            float textW = Math.Max(80f, waveX - (artR.Right + 20f));
            string title = HasActiveMedia ? _mediaTitle : "Tidak ada media diputar";
            string sub = HasActiveMedia
                ? (!string.IsNullOrEmpty(_mediaArtist) ? (_mediaArtist + " · " + _mediaApp) : (_mediaApp + " · " + (_mediaPlaying ? "Sedang diputar" : "Dijeda")))
                : "Putar Spotify, YouTube, atau musik lainnya";
            g.DrawString(title, _hdrF, Brushes.White, new RectangleF(artR.Right + 14, body.Y + 8, textW, 25), lsf);
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(148, 158, 178)))
                g.DrawString(sub, _subF, mb, new RectangleF(artR.Right + 14, body.Y + 35, textW, 20), lsf);

            // Row 2: Nusa Live Synced Lyrics Box (with subtle -2s / +2s sync nudge buttons)
            Rectangle lyrBox = new Rectangle(body.X, body.Y + 70, body.Width, 56);
            using (GraphicsPath lbp = Native.RoundedRect(lyrBox, 14f))
            using (SolidBrush lbb = new SolidBrush(Color.FromArgb(14, 255, 255, 255)))
            using (Pen lbPen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f))
            {
                g.FillPath(lbb, lbp);
                g.DrawPath(lbPen, lbp);
            }

            string curLyric = "", nextLyric = "";
            bool hasLyr = HasActiveMedia && _mediaEngine.GetLyricsAt(GetCurrentMediaPositionSec() + _lyricOffsetSec, out curLyric, out nextLyric);
            if (hasLyr)
            {
                float lEase = 1f - (1f - _lyricFade) * (1f - _lyricFade) * (1f - _lyricFade);
                int curA = (int)Math.Max(35, Math.Min(255, Math.Round(lEase * 255f)));
                int nxtA = (int)Math.Max(20, Math.Min(132, Math.Round(lEase * 132f)));
                float dy = (1f - lEase) * 5f;
                RectangleF innerL = new RectangleF(lyrBox.X + 34, lyrBox.Y + 5 + dy, lyrBox.Width - 68, 25);
                RectangleF innerN = new RectangleF(lyrBox.X + 34, lyrBox.Y + 30 + dy * 0.7f, lyrBox.Width - 68, 20);
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(curA, 255, 255, 255)))
                    g.DrawString(curLyric, _lyricCurF, cb, innerL, csf);
                if (!string.IsNullOrEmpty(nextLyric))
                    using (SolidBrush nb = new SolidBrush(Color.FromArgb(nxtA, 148, 158, 178)))
                        g.DrawString(nextLyric, _lyricNextF, nb, innerN, csf);

                // Subtle -2s / +2s sync nudges on left/right edges
                using (SolidBrush sb = new SolidBrush(_hoverHit == 18 ? Color.White : Color.FromArgb(95, 108, 128)))
                    g.DrawString("-2s", _tinyF, sb, new Rectangle(lyrBox.X + 4, lyrBox.Y, 28, lyrBox.Height), csf);
                using (SolidBrush sb = new SolidBrush(_hoverHit == 19 ? Color.White : Color.FromArgb(95, 108, 128)))
                    g.DrawString("+2s", _tinyF, sb, new Rectangle(lyrBox.Right - 32, lyrBox.Y, 28, lyrBox.Height), csf);
            }
            else
            {
                string msg = !HasActiveMedia ? "Lirik sinkron muncul otomatis saat lagu diputar"
                    : (_mediaEngine.LyricsLoading ? "Mencari lirik sinkron..." : "Lirik tidak tersedia untuk audio ini");
                using (SolidBrush mb = new SolidBrush(Color.FromArgb(128, 138, 158)))
                    g.DrawString(msg, _subF, mb, lyrBox, csf);
            }

            // Row 3: Live SMTC Timeline Progress Bar
            double curPos = GetCurrentMediaPositionSec();
            Rectangle progTrack = new Rectangle(body.X + 42, body.Y + 136, body.Width - 88, 4);
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(146, 156, 176)))
            {
                g.DrawString(FormatSec(curPos), _tinyF, tb, new RectangleF(body.X, progTrack.Y - 6, 38, 16), lsf);
                g.DrawString(_mediaHasTimeline ? ("-" + FormatSec(Math.Max(0.0, _mediaDurSec - curPos))) : "--:--", _tinyF, tb, new RectangleF(progTrack.Right + 4, progTrack.Y - 6, 42, 16), _rsf);
            }
            using (GraphicsPath pbg = Native.RoundedRect(progTrack, 2f))
            using (SolidBrush pbb = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                g.FillPath(pbb, pbg);
            if (_mediaHasTimeline && _mediaDurSec > 1.0)
            {
                float frac = (float)Math.Max(0.0, Math.Min(1.0, curPos / _mediaDurSec));
                int fw = Math.Max(4, (int)Math.Round(progTrack.Width * frac));
                using (GraphicsPath pfg = Native.RoundedRect(new Rectangle(progTrack.X, progTrack.Y, fw, progTrack.Height), 2f))
                using (SolidBrush pfb = new SolidBrush(Color.FromArgb(238, 244, 255)))
                    g.FillPath(pfb, pfg);
            }

            // Row 4: Apple Vector Transport Controls (left/center) + Inline Volume Slider (right)
            Rectangle rPrev, rPlay, rNext, rOpen;
            GetMediaButtonRects(body, out rPrev, out rPlay, out rNext, out rOpen);
            DrawMediaTransportBtn(g, rPrev, 11, _hoverHit == 11);
            DrawMediaTransportBtn(g, rPlay, 12, _hoverHit == 12);
            DrawMediaTransportBtn(g, rNext, 13, _hoverHit == 13);
            DrawMediaTransportBtn(g, rOpen, 14, _hoverHit == 14);

            Rectangle volTrack = GetVolumeTrackRect(body);
            using (SolidBrush mb = new SolidBrush(_hoverHit == 16 ? Color.White : Color.FromArgb(150, 162, 184)))
                g.DrawString(_volMuted ? "Mute" : "Vol", _tinyF, mb, new RectangleF(volTrack.X - 36, volTrack.Y - 6, 34, 18), lsf);
            using (GraphicsPath bgP = Native.RoundedRect(volTrack, 3f))
            using (SolidBrush bgB = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                g.FillPath(bgB, bgP);
            int vFill = Math.Max(5, (int)Math.Round(volTrack.Width * ((_volMuted ? 0 : _volPct) / 100.0)));
            using (GraphicsPath fgP = Native.RoundedRect(new Rectangle(volTrack.X, volTrack.Y, vFill, volTrack.Height), 3f))
            using (SolidBrush fgB = new SolidBrush(_volMuted ? Color.FromArgb(110, 124, 148) : Color.FromArgb(235, 242, 255)))
                g.FillPath(fgB, fgP);
            using (SolidBrush vb = new SolidBrush(Color.FromArgb(168, 178, 198)))
                g.DrawString(_volPct + "%", _tinyF, vb, new RectangleF(volTrack.Right + 6, volTrack.Y - 6, 34, 18), lsf);
        }

        private static string FormatSec(double sec)
        {
            if (sec < 0 || double.IsNaN(sec)) sec = 0;
            int tot = (int)Math.Floor(sec);
            return string.Format("{0:D2}:{1:D2}", tot / 60, tot % 60);
        }

        private static void GetMediaButtonRects(Rectangle body, out Rectangle rPrev, out Rectangle rPlay, out Rectangle rNext, out Rectangle rOpen)
        {
            int cy = body.Bottom - 26;
            rPrev = new Rectangle(body.X + 4, cy - 19, 38, 38);
            rPlay = new Rectangle(body.X + 52, cy - 22, 44, 44);
            rNext = new Rectangle(body.X + 106, cy - 19, 38, 38);
            rOpen = new Rectangle(body.X + 154, cy - 17, 34, 34);
        }

        private static Rectangle GetVolumeTrackRect(Rectangle body)
        {
            int cy = body.Bottom - 26;
            return new Rectangle(body.X + 244, cy - 3, body.Width - 284, 6);
        }

        private void DrawTabShelf(Graphics g, Rectangle body, StringFormat csf, StringFormat lsf)
        {
            if (_shelf.Count == 0)
            {
                Rectangle dropR = new Rectangle(body.X, body.Y + 4, body.Width, body.Height - 10);
                using (GraphicsPath dp = Native.RoundedRect(dropR, 18f))
                using (SolidBrush db = new SolidBrush(_dragHoverShelf ? Color.FromArgb(44, 0, 122, 255) : Color.FromArgb(14, 255, 255, 255)))
                using (Pen pen = new Pen(_dragHoverShelf ? Color.FromArgb(235, 64, 174, 255) : Color.FromArgb(52, 255, 255, 255), _dragHoverShelf ? 1.8f : 1.25f) { DashStyle = DashStyle.Dash })
                {
                    g.FillPath(db, dp);
                    g.DrawPath(pen, dp);
                }

                // Clean minimal vector drop-tray emblem centered above hint
                float icx = dropR.X + dropR.Width * 0.5f, icy = dropR.Y + 56f;
                Color icCol = _dragHoverShelf ? Color.FromArgb(90, 190, 255) : Color.FromArgb(170, 184, 208);
                using (GraphicsPath badge = Native.RoundedRect(new RectangleF(icx - 21f, icy - 21f, 42f, 42f), 13f))
                using (SolidBrush bb = new SolidBrush(_dragHoverShelf ? Color.FromArgb(52, 0, 122, 255) : Color.FromArgb(20, 255, 255, 255)))
                    g.FillPath(bb, badge);
                using (Pen ip = new Pen(icCol, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLine(ip, icx, icy - 9f, icx, icy + 4f);
                    g.DrawLines(ip, new[] { new PointF(icx - 5.5f, icy - 1.5f), new PointF(icx, icy + 4.5f), new PointF(icx + 5.5f, icy - 1.5f) });
                    g.DrawLines(ip, new[] { new PointF(icx - 10f, icy + 5f), new PointF(icx - 10f, icy + 10f), new PointF(icx + 10f, icy + 10f), new PointF(icx + 10f, icy + 5f) });
                }

                g.DrawString(_dragHoverShelf ? "Lepaskan untuk simpan ke Shelf" : "Tarik file atau folder ke sini", _btnF, Brushes.White, new RectangleF(dropR.X + 16, dropR.Y + 92, dropR.Width - 32, 22), csf);
                using (SolidBrush mb = new SolidBrush(Color.FromArgb(138, 150, 174)))
                    g.DrawString("Bisa langsung tarik keluar ke WhatsApp, Chrome, atau tempel dengan Ctrl+V", _tinyF, mb, new RectangleF(dropR.X + 16, dropR.Y + 118, dropR.Width - 32, 20), csf);
                return;
            }

            for (int i = 0; i < _shelf.Count; i++)
            {
                Rectangle tile = GetShelfTileRect(body, i);
                bool cardHov = (_hoverHit == 200 + i || _hoverHit == 210 + i);
                using (GraphicsPath tp = Native.RoundedRect(tile, 13f))
                using (SolidBrush tb = new SolidBrush(cardHov ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(18, 255, 255, 255)))
                using (Pen pen = new Pen(cardHov ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255), 1f))
                {
                    g.FillPath(tb, tp);
                    g.DrawPath(pen, tp);
                }

                if (_shelf[i].Icon != null)
                    g.DrawImage(_shelf[i].Icon, new Rectangle(tile.X + 10, tile.Y + (tile.Height - 32) / 2, 32, 32));

                int textRightPad = cardHov ? 32 : 12;
                g.DrawString(_shelf[i].Name, _btnF, Brushes.White, new RectangleF(tile.X + 50, tile.Y + 7, tile.Width - 50 - textRightPad, 19), lsf);
                using (SolidBrush mb = new SolidBrush(Color.FromArgb(142, 154, 178)))
                    g.DrawString(_shelf[i].Meta ?? "File", _tinyF, mb, new RectangleF(tile.X + 50, tile.Y + 27, tile.Width - 50 - textRightPad, 16), lsf);

                if (cardHov)
                {
                    Rectangle rm = GetShelfRemoveRect(tile);
                    bool rmHov = (_hoverHit == 210 + i);
                    using (SolidBrush rbg = new SolidBrush(rmHov ? Color.FromArgb(215, 255, 69, 58) : Color.FromArgb(36, 255, 255, 255)))
                        g.FillEllipse(rbg, rm);
                    g.DrawString("x", _tinyF, Brushes.White, rm, csf);
                }
            }

            // Minimal quiet footer (NO bulky '+ Tambah File' button!): drag-all pill when >=2 files + subtle ghost 'Bersihkan'
            Rectangle footerR = new Rectangle(body.X, body.Bottom - 26, body.Width, 24);
            if (_shelf.Count >= 2)
            {
                Rectangle dragAllR = GetShelfDragAllRect(body);
                using (GraphicsPath ap = Native.RoundedRect(dragAllR, 11f))
                using (SolidBrush ab = new SolidBrush(_hoverHit == 222 ? Color.FromArgb(52, 0, 122, 255) : Color.FromArgb(22, 255, 255, 255)))
                using (Pen apen = new Pen(_hoverHit == 222 ? Color.FromArgb(140, 64, 174, 255) : Color.FromArgb(38, 255, 255, 255), 1f))
                {
                    g.FillPath(ab, ap);
                    g.DrawPath(apen, ap);
                }
                g.DrawString("Tarik Semua (" + _shelf.Count + ")", _tinyF, Brushes.White, dragAllR, csf);
            }
            else
            {
                using (SolidBrush mb = new SolidBrush(Color.FromArgb(128, 140, 164)))
                    g.DrawString("Tarik kartu keluar untuk kirim · Klik kanan opsi", _tinyF, mb, new RectangleF(footerR.X + 2, footerR.Y, footerR.Width - 90, footerR.Height), lsf);
            }

            Rectangle clrR = GetShelfClearRect(body);
            using (SolidBrush cb = new SolidBrush(_hoverHit == 221 ? Color.FromArgb(255, 105, 97) : Color.FromArgb(142, 154, 176)))
                g.DrawString("Bersihkan", _tinyF, cb, clrR, csf);

            // Live translucent drop overlay when dragging more files over a populated Shelf
            if (_dragHoverShelf)
            {
                Rectangle ovR = new Rectangle(body.X, body.Y + 4, body.Width, body.Height - 10);
                using (GraphicsPath op = Native.RoundedRect(ovR, 16f))
                using (SolidBrush ob = new SolidBrush(Color.FromArgb(205, 10, 18, 32)))
                using (Pen open = new Pen(Color.FromArgb(235, 64, 174, 255), 1.8f) { DashStyle = DashStyle.Dash })
                {
                    g.FillPath(ob, op);
                    g.DrawPath(open, op);
                }
                g.DrawString("Lepaskan untuk menambahkan ke Shelf", _btnF, Brushes.White, ovR, csf);
            }
        }

        private static Rectangle GetShelfTileRect(Rectangle body, int i)
        {
            int col = i % 2, row = i / 2;
            int gap = 8;
            int w = (body.Width - gap) / 2;
            int h = 50;
            return new Rectangle(body.X + col * (w + gap), body.Y + 4 + row * (h + 7), w, h);
        }

        private static Rectangle GetShelfRemoveRect(Rectangle tile)
        {
            return new Rectangle(tile.Right - 26, tile.Y + (tile.Height - 20) / 2, 20, 20);
        }

        private static Rectangle GetShelfDragAllRect(Rectangle body)
        {
            return new Rectangle(body.X, body.Bottom - 26, 124, 24);
        }

        private static Rectangle GetShelfClearRect(Rectangle body)
        {
            return new Rectangle(body.Right - 74, body.Bottom - 26, 74, 24);
        }

        private void DrawTabFocus(Graphics g, Rectangle body, StringFormat csf, StringFormat lsf)
        {
            Rectangle leftR = new Rectangle(body.X, body.Y + 6, 324, body.Height - 12);
            using (GraphicsPath lp = Native.RoundedRect(leftR, 18f))
            using (SolidBrush lb = new SolidBrush(Color.FromArgb(16, 255, 255, 255)))
                g.FillPath(lb, lp);

            string ts = _timerRemainSec > 0
                ? string.Format("{0:D2}:{1:D2}", _timerRemainSec / 60, _timerRemainSec % 60)
                : "25:00";
            g.DrawString(ts, _bigTimeF, Brushes.White, new RectangleF(leftR.X + 14, leftR.Y + 24, leftR.Width - 28, 46), csf);
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(150, 162, 184)))
                g.DrawString(_timerRunning ? "Sedang fokus..." : (_timerRemainSec > 0 ? "Timer dijeda" : "Pilih durasi Pomodoro"), _subF, mb, new RectangleF(leftR.X, leftR.Y + 76, leftR.Width, 20), csf);

            if (_timerRemainSec > 0)
            {
                DrawNotchBtn(g, new Rectangle(leftR.X + 14, leftR.Bottom - 52, 174, 38), _timerRunning ? "Jeda" : "Lanjut", _hoverHit == 4, true, csf);
                DrawNotchBtn(g, new Rectangle(leftR.X + 196, leftR.Bottom - 52, 114, 38), "Reset", _hoverHit == 5, false, csf);
            }
            else
            {
                DrawNotchBtn(g, new Rectangle(leftR.X + 12, leftR.Bottom - 52, 94, 38), "5 mnt", _hoverHit == 1, false, csf);
                DrawNotchBtn(g, new Rectangle(leftR.X + 115, leftR.Bottom - 52, 94, 38), "15 mnt", _hoverHit == 2, false, csf);
                DrawNotchBtn(g, new Rectangle(leftR.X + 218, leftR.Bottom - 52, 94, 38), "25 mnt", _hoverHit == 3, true, csf);
            }

            Rectangle rightR = new Rectangle(leftR.Right + 10, body.Y + 6, body.Right - (leftR.Right + 10), body.Height - 12);
            using (GraphicsPath rp = Native.RoundedRect(rightR, 18f))
            using (SolidBrush rb = new SolidBrush(Color.FromArgb(16, 255, 255, 255)))
                g.FillPath(rb, rp);

            using (SolidBrush wb = new SolidBrush(Color.FromArgb(90, 200, 255)))
                g.DrawString("Air Minum", _tabF, wb, new RectangleF(rightR.X + 12, rightR.Y + 18, rightR.Width - 24, 20), csf);
            g.DrawString(_waterGlasses + " / 8", _hdrF, Brushes.White, new RectangleF(rightR.X + 8, rightR.Y + 48, rightR.Width - 16, 28), csf);
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(148, 162, 184)))
                g.DrawString(_waterGlasses >= 8 ? "Target tercapai!" : "Gelas hari ini", _tinyF, mb, new RectangleF(rightR.X + 8, rightR.Y + 80, rightR.Width - 16, 18), csf);

            DrawNotchBtn(g, new Rectangle(rightR.X + 14, rightR.Bottom - 52, rightR.Width - 28, 38), "+1 Gelas", _hoverHit == 6, false, csf);
        }

        private void DrawTabPrayer(Graphics g, Rectangle body, StringFormat csf, StringFormat lsf)
        {
            TimeSpan rem = TimeSpan.Zero;
            int nextIdx = _prayerLoaded ? FindNextPrayerIndex(_prayerTimes, DateTime.Now.TimeOfDay, out rem) : -1;

            string hdr = _prayerLoaded && nextIdx >= 0
                ? (_prayerNames[nextIdx] + " dalam " + (rem.Hours > 0 ? (rem.Hours + " jam " + rem.Minutes + " mnt") : (Math.Max(1, rem.Minutes) + " menit")))
                : (_prayerFetching ? "Memuat jadwal sholat..." : "Jadwal Sholat (Offline)");
            g.DrawString(hdr, _hdrF, Brushes.White, new RectangleF(body.X, body.Y + 10, body.Width - 94, 26), lsf);
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(150, 164, 186)))
                g.DrawString(_prayerCity + " · Kemenag RI · " + DateTime.Now.ToString("ddd, dd MMM"), _subF, mb, new RectangleF(body.X, body.Y + 38, body.Width - 94, 20), lsf);

            DrawNotchBtn(g, new Rectangle(body.Right - 84, body.Y + 14, 84, 30), "Muat", _hoverHit == 301, false, csf);

            int gap = 8;
            int cw = (body.Width - gap * 4) / 5;
            int cy = body.Y + 78, ch = 102;
            for (int i = 0; i < 5; i++)
            {
                Rectangle cr = new Rectangle(body.X + i * (cw + gap), cy, cw, ch);
                bool isNext = (_prayerLoaded && i == nextIdx);
                using (GraphicsPath cp = Native.RoundedRect(cr, 14f))
                using (SolidBrush cb = new SolidBrush(isNext ? Color.FromArgb(36, 48, 209, 130) : Color.FromArgb(12, 255, 255, 255)))
                using (Pen pen = new Pen(isNext ? Color.FromArgb(150, 56, 224, 142) : Color.FromArgb(18, 255, 255, 255), isNext ? 1.2f : 1f))
                {
                    g.FillPath(cb, cp);
                    g.DrawPath(pen, cp);
                }
                using (SolidBrush nb = new SolidBrush(isNext ? Color.FromArgb(120, 245, 185) : Color.FromArgb(146, 158, 180)))
                    g.DrawString(_prayerNames[i], _tabF, nb, new RectangleF(cr.X, cr.Y + 22, cr.Width, 20), csf);
                g.DrawString(_prayerTimes[i], _prayerTimeF, Brushes.White, new RectangleF(cr.X, cr.Y + 50, cr.Width, 26), csf);
            }
        }

        private void DrawMediaTransportBtn(Graphics g, Rectangle r, int kind, bool hov)
        {
            float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
            if (kind == 12)
            {
                using (SolidBrush bg = new SolidBrush(hov ? Color.FromArgb(255, 255, 255) : Color.FromArgb(240, 246, 248, 255)))
                    g.FillEllipse(bg, r);
                using (SolidBrush fg = new SolidBrush(Color.FromArgb(10, 12, 16)))
                {
                    if (_mediaPlaying)
                    {
                        using (GraphicsPath p1 = Native.RoundedRect(new RectangleF(cx - 6.2f, cy - 7.8f, 4.4f, 15.6f), 2.0f))
                        using (GraphicsPath p2 = Native.RoundedRect(new RectangleF(cx + 1.8f, cy - 7.8f, 4.4f, 15.6f), 2.0f))
                        {
                            g.FillPath(fg, p1);
                            g.FillPath(fg, p2);
                        }
                    }
                    else
                    {
                        PointF[] tri = { new PointF(cx - 5.0f, cy - 8.2f), new PointF(cx + 8.6f, cy), new PointF(cx - 5.0f, cy + 8.2f) };
                        g.FillPolygon(fg, tri);
                    }
                }
                return;
            }

            if (hov) { using (SolidBrush hb = new SolidBrush(Color.FromArgb(38, 255, 255, 255))) g.FillEllipse(hb, r); }
            else if (kind == 14) { using (SolidBrush sb = new SolidBrush(Color.FromArgb(20, 255, 255, 255))) g.FillEllipse(sb, r); }

            Color ic = hov ? Color.White : Color.FromArgb(214, 222, 236);
            using (SolidBrush ib = new SolidBrush(ic))
            using (Pen ip = new Pen(ic, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (kind == 11)
                {
                    using (GraphicsPath bar = Native.RoundedRect(new RectangleF(cx - 8.6f, cy - 6.6f, 2.5f, 13.2f), 1.2f)) g.FillPath(ib, bar);
                    g.FillPolygon(ib, new[] { new PointF(cx - 5.5f, cy), new PointF(cx + 2.5f, cy - 6.4f), new PointF(cx + 2.5f, cy + 6.4f) });
                    g.FillPolygon(ib, new[] { new PointF(cx + 1.2f, cy), new PointF(cx + 9.2f, cy - 6.4f), new PointF(cx + 9.2f, cy + 6.4f) });
                }
                else if (kind == 13)
                {
                    g.FillPolygon(ib, new[] { new PointF(cx - 9.2f, cy - 6.4f), new PointF(cx - 1.2f, cy), new PointF(cx - 9.2f, cy + 6.4f) });
                    g.FillPolygon(ib, new[] { new PointF(cx - 2.5f, cy - 6.4f), new PointF(cx + 5.5f, cy), new PointF(cx - 2.5f, cy + 6.4f) });
                    using (GraphicsPath bar = Native.RoundedRect(new RectangleF(cx + 6.1f, cy - 6.6f, 2.5f, 13.2f), 1.2f)) g.FillPath(ib, bar);
                }
                else if (kind == 14)
                {
                    g.DrawLine(ip, cx - 4.5f, cy + 4.5f, cx + 4.5f, cy - 4.5f);
                    g.DrawLines(ip, new[] { new PointF(cx - 1.5f, cy - 4.5f), new PointF(cx + 4.5f, cy - 4.5f), new PointF(cx + 4.5f, cy + 1.5f) });
                }
            }
        }

        private void DrawNotchBtn(Graphics g, Rectangle r, string text, bool hov, bool primary, StringFormat csf)
        {
            Color bg = primary ? (hov ? Color.FromArgb(225, 28, 132, 255) : Color.FromArgb(195, 0, 122, 255))
                : (hov ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(18, 255, 255, 255));
            using (GraphicsPath p = Native.RoundedRect(r, 11f))
            using (SolidBrush br = new SolidBrush(bg))
                g.FillPath(br, p);
            g.DrawString(text, _btnF, Brushes.White, r, csf);
        }

        private int HitTestExpanded(Point pt)
        {
            if (!_expanded) return 0;
            Rectangle pill = GetPillRect();
            if (_lyricsStageMode)
            {
                Rectangle rArt, rQuote, rPrev, rPlay, rNext, rHub, rSyncM, rSyncP;
                GetWideLyricsRects(pill, out rArt, out rQuote, out rPrev, out rPlay, out rNext, out rHub, out rSyncM, out rSyncP);
                if (rQuote.Contains(pt)) return 20;
                if (rPrev.Contains(pt)) return 11;
                if (rPlay.Contains(pt)) return 12;
                if (rNext.Contains(pt)) return 13;
                if (rArt.Contains(pt)) return 14;
                if (rHub.Contains(pt)) return 21;
                if (rSyncM.Contains(pt)) return 18;
                if (rSyncP.Contains(pt)) return 19;
                return 0;
            }

            for (int i = 0; i < 4; i++)
                if (GetTabRect(pill, i).Contains(pt)) return 100 + i;

            Rectangle body = new Rectangle(pill.X + 24, pill.Y + 50, pill.Width - 48, pill.Height - 62);
            if (_activeTab == 0)
            {
                if (new Rectangle(body.Right - 50, body.Y + 20, 50, 24).Contains(pt)) return 17;
                Rectangle lyrBox = new Rectangle(body.X, body.Y + 70, body.Width, 56);
                if (new Rectangle(lyrBox.X, lyrBox.Y, 34, lyrBox.Height).Contains(pt)) return 18;
                if (new Rectangle(lyrBox.Right - 34, lyrBox.Y, 34, lyrBox.Height).Contains(pt)) return 19;
                if (lyrBox.Contains(pt)) return 20; // Click lyrics box in Hub -> jump straight into Wide Lyrics Stage!

                Rectangle rPrev, rPlay, rNext, rOpen;
                GetMediaButtonRects(body, out rPrev, out rPlay, out rNext, out rOpen);
                if (rPrev.Contains(pt)) return 11;
                if (rPlay.Contains(pt)) return 12;
                if (rNext.Contains(pt)) return 13;
                if (rOpen.Contains(pt)) return 14;

                Rectangle vt = GetVolumeTrackRect(body);
                if (new Rectangle(vt.X - 6, vt.Y - 10, vt.Width + 12, 26).Contains(pt)) return 15;
                if (new Rectangle(vt.X - 38, vt.Y - 10, 34, 24).Contains(pt)) return 16;
            }
            else if (_activeTab == 1)
            {
                if (_shelf.Count == 0)
                {
                    if (new Rectangle(body.X, body.Y + 4, body.Width, body.Height - 10).Contains(pt)) return 225;
                    return 0;
                }
                for (int i = 0; i < _shelf.Count; i++)
                {
                    Rectangle tile = GetShelfTileRect(body, i);
                    if (GetShelfRemoveRect(tile).Contains(pt)) return 210 + i;
                    if (tile.Contains(pt)) return 200 + i;
                }
                if (_shelf.Count >= 2 && GetShelfDragAllRect(body).Contains(pt)) return 222;
                if (GetShelfClearRect(body).Contains(pt)) return 221;
            }
            else if (_activeTab == 2)
            {
                Rectangle leftR = new Rectangle(body.X, body.Y + 6, 324, body.Height - 12);
                Rectangle rightR = new Rectangle(leftR.Right + 10, body.Y + 6, body.Right - (leftR.Right + 10), body.Height - 12);
                if (_timerRemainSec > 0)
                {
                    if (new Rectangle(leftR.X + 14, leftR.Bottom - 52, 174, 38).Contains(pt)) return 4;
                    if (new Rectangle(leftR.X + 196, leftR.Bottom - 52, 114, 38).Contains(pt)) return 5;
                }
                else
                {
                    if (new Rectangle(leftR.X + 12, leftR.Bottom - 52, 94, 38).Contains(pt)) return 1;
                    if (new Rectangle(leftR.X + 115, leftR.Bottom - 52, 94, 38).Contains(pt)) return 2;
                    if (new Rectangle(leftR.X + 218, leftR.Bottom - 52, 94, 38).Contains(pt)) return 3;
                }
                if (new Rectangle(rightR.X + 14, rightR.Bottom - 52, rightR.Width - 28, 38).Contains(pt)) return 6;
            }
            else if (_activeTab == 3)
            {
                if (new Rectangle(body.Right - 84, body.Y + 14, 84, 30).Contains(pt)) return 301;
            }
            return 0;
        }

        private void SetVolumeFromX(int mouseX)
        {
            Rectangle pill = GetPillRect();
            Rectangle body = new Rectangle(pill.X + 24, pill.Y + 50, pill.Width - 48, pill.Height - 62);
            Rectangle vt = GetVolumeTrackRect(body);
            int pct = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (mouseX - vt.X) / Math.Max(1, vt.Width))));
            if (pct != _volPct || _volMuted)
            {
                _volPct = pct;
                _volMuted = (pct == 0);
                _audioProbe.SetMasterVolume(pct);
                RenderNotch();
            }
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                _dragHoverShelf = true;
                _lyricsStageMode = false;
                _activeTab = 1;
                if (!_expanded) { _expanded = true; UpdateTargetSize(); }
                else { UpdateTargetSize(); RenderNotch(); }
            }
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            _dragHoverShelf = false;
            RenderNotch();
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            _dragHoverShelf = false;
            string[] files = e.Data != null ? (e.Data.GetData(DataFormats.FileDrop) as string[]) : null;
            if (files != null && files.Length > 0)
            {
                foreach (string f in files) AddShelfPathInternal(f, false);
                SaveLocalState();
                _activeTab = 1;
                RenderNotch();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && _expanded) { _expanded = false; UpdateTargetSize(); return; }
            if (_expanded && _activeTab == 1 && e.Control && e.KeyCode == Keys.V)
            {
                e.SuppressKeyPress = true;
                PasteClipboardFilesToShelf();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_volDragging && e.Button == MouseButtons.Left)
            {
                SetVolumeFromX(e.X);
                return;
            }
            if ((_shelfPressIdx >= 0 || _shelfDragAllPress) && e.Button == MouseButtons.Left)
            {
                int dx = e.X - _shelfPressPt.X, dy = e.Y - _shelfPressPt.Y;
                if (dx * dx + dy * dy > 36)
                {
                    string[] paths = null;
                    if (_shelfDragAllPress && _shelf.Count > 0)
                    {
                        List<string> valid = new List<string>();
                        foreach (ShelfEntry se in _shelf)
                            if (File.Exists(se.Path) || Directory.Exists(se.Path)) valid.Add(se.Path);
                        if (valid.Count > 0) paths = valid.ToArray();
                    }
                    else if (_shelfPressIdx >= 0 && _shelfPressIdx < _shelf.Count)
                    {
                        string p = _shelf[_shelfPressIdx].Path;
                        if (File.Exists(p) || Directory.Exists(p)) paths = new[] { p };
                    }
                    _shelfPressIdx = -1;
                    _shelfDragAllPress = false;
                    if (paths != null && paths.Length > 0)
                    {
                        _shelfDraggedOut = true;
                        try { DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy | DragDropEffects.Move); }
                        catch { }
                        finally { _shelfDraggedOut = false; }
                    }
                    return;
                }
            }

            Rectangle pill = GetPillRect();
            bool inside = pill.Contains(e.Location);
            int hh = HitTestExpanded(e.Location);
            Cursor = (hh > 0 || inside) ? Cursors.Hand : Cursors.Default;
            if (hh != _hoverHit || inside != _mouseInside) { _hoverHit = hh; _mouseInside = inside; RenderNotch(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_mouseInside || _hoverHit != 0) { _mouseInside = false; _hoverHit = 0; RenderNotch(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!_expanded || !HasActiveMedia) return;
            int step = e.Delta > 0 ? 5 : -5;
            _volPct = Math.Max(0, Math.Min(100, _volPct + step));
            _volMuted = (_volPct == 0);
            _audioProbe.SetMasterVolume(_volPct);
            _volHudUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
            RenderNotch();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_volDragging) { _volDragging = false; Capture = false; return; }
            _shelfDragAllPress = false;
            if (_shelfPressIdx >= 0 && _shelfPressIdx < _shelf.Count)
            {
                string path = _shelf[_shelfPressIdx].Path;
                _shelfPressIdx = -1;
                _expanded = false;
                UpdateTargetSize();
                Native.OpenUri(path);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right && _expanded && !_lyricsStageMode && _activeTab == 1)
            {
                int rh = HitTestExpanded(e.Location);
                if (rh >= 200 && rh < 206) ShowShelfContextMenu(rh - 200, PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            Rectangle pill = GetPillRect();
            if (!pill.Contains(e.Location))
            {
                if (_expanded) { _expanded = false; UpdateTargetSize(); }
                return;
            }

            if (_expanded)
            {
                int hh = HitTestExpanded(e.Location);
                if (hh >= 100 && hh <= 103)
                {
                    _activeTab = hh - 100;
                    if (_activeTab == 0) RefreshVolumeStateAsync();
                    if (_activeTab == 1) PruneMissingShelfItems();
                    if (_activeTab == 3 && !_prayerLoaded) FetchPrayerTimesAsync(true);
                    StartAnimLoop();
                    RenderNotch();
                    return;
                }
                if (hh == 11) { if (!_mediaEngine.TryMediaAction(2)) Native.MediaPrev(); return; }
                if (hh == 12)
                {
                    if (!_mediaEngine.TryMediaAction(0)) Native.MediaPlayPause();
                    _mediaPlaying = !_mediaPlaying;
                    if (_mediaPlaying) StartWaveformIfNeeded();
                    RenderNotch();
                    return;
                }
                if (hh == 13) { if (!_mediaEngine.TryMediaAction(1)) Native.MediaNext(); return; }
                if (hh == 14) { IntPtr h = _mediaHwnd; _expanded = false; UpdateTargetSize(); if (h != IntPtr.Zero) Native.ForceFocusWindow(h); return; }
                if (hh == 15) { _volDragging = true; Capture = true; SetVolumeFromX(e.X); return; }
                if (hh == 16) { int p; bool m; if (_audioProbe.ToggleMasterMute(out p, out m)) { _volPct = p; _volMuted = m; RenderNotch(); } return; }
                if (hh == 17) { _showCompactLyrics = !_showCompactLyrics; SaveLocalState(); RenderNotch(); return; }
                if (hh == 18) { _lyricOffsetSec -= 2.0; RenderNotch(); return; }
                if (hh == 19) { _lyricOffsetSec += 2.0; RenderNotch(); return; }
                if (hh == 20)
                {
                    _lyricsStageMode = !_lyricsStageMode;
                    _activeTab = 0;
                    UpdateTargetSize();
                    return;
                }
                if (hh == 21)
                {
                    _lyricsStageMode = false;
                    UpdateTargetSize();
                    return;
                }

                if (hh >= 210 && hh < 216) { RemoveShelfAt(hh - 210); return; }
                if (hh >= 200 && hh < 206) { _shelfPressIdx = hh - 200; _shelfPressPt = e.Location; return; }
                if (hh == 222) { _shelfDragAllPress = true; _shelfPressPt = e.Location; return; }
                if (hh == 225)
                {
                    // Silent double-click shortcut on empty drop zone (zero visible button clutter)
                    DateTime now = DateTime.UtcNow;
                    if ((now - _lastEmptyClickUtc).TotalMilliseconds <= 420)
                    {
                        _lastEmptyClickUtc = DateTime.MinValue;
                        using (OpenFileDialog dlg = new OpenFileDialog { Title = "Pilih file untuk dititipkan di Smart Notch Shelf", Multiselect = true })
                        {
                            if (dlg.ShowDialog() == DialogResult.OK)
                            {
                                foreach (string f in dlg.FileNames) AddShelfPathInternal(f, false);
                                SaveLocalState();
                                RenderNotch();
                            }
                        }
                    }
                    else _lastEmptyClickUtc = now;
                    return;
                }
                if (hh == 221) { ClearShelf(); return; }

                if (hh == 1) { StartFocusMinutes(5); return; }
                if (hh == 2) { StartFocusMinutes(15); return; }
                if (hh == 3) { StartFocusMinutes(25); return; }
                if (hh == 4) { _timerRunning = !_timerRunning; if (_timerRunning) _secTimer.Start(); else _secTimer.Stop(); RenderNotch(); return; }
                if (hh == 5) { _timerRunning = false; _timerRemainSec = 0; _secTimer.Stop(); RenderNotch(); return; }
                if (hh == 6) { _waterGlasses = Math.Min(16, _waterGlasses + 1); SaveLocalState(); RenderNotch(); return; }

                if (hh == 301) { FetchPrayerTimesAsync(true); RenderNotch(); return; }
                return;
            }

            if (HasActiveMedia) { _activeTab = 0; _lyricsStageMode = true; }
            else if (_timerRemainSec > 0) { _activeTab = 2; _lyricsStageMode = false; }
            else if (_shelf.Count > 0) { _activeTab = 1; _lyricsStageMode = false; }
            else { _activeTab = 2; _lyricsStageMode = false; }

            _expanded = true;
            UpdateTargetSize();
            Activate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                IsAnimating = false;
                SetHiResTimer(false);
                DisposeMorphCaches();
                _animTimer.Stop(); _animTimer.Dispose();
                _pollTimer.Stop(); _pollTimer.Dispose();
                _secTimer.Stop(); _secTimer.Dispose();
                _edgeTimer.Stop(); _edgeTimer.Dispose();
                _eqTimer.Stop(); _eqTimer.Dispose();
                _audioProbe.Dispose();
                _mediaEngine.Dispose();
                if (_mediaArt != null) { _mediaArt.Dispose(); _mediaArt = null; }
                ReleaseMediaIcon();
                foreach (ShelfEntry e in _shelf) if (e.Icon != null) e.Icon.Dispose();
                _shelf.Clear();
                if (_shelfMenu != null) { _shelfMenu.Dispose(); _shelfMenu = null; }
                _surface.Dispose();
                if (_glowSprite != null) { _glowSprite.Dispose(); _glowSprite = null; }
                _csf.Dispose(); _lsf.Dispose(); _rsf.Dispose();
                _pillF.Dispose(); _tabF.Dispose(); _hdrF.Dispose(); _lyricCurF.Dispose(); _lyricNextF.Dispose(); _stageCurF.Dispose(); _stageCurSmallF.Dispose(); _stageDimF.Dispose(); _prayerTimeF.Dispose(); _bigTimeF.Dispose(); _subF.Dispose(); _btnF.Dispose(); _tinyF.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
