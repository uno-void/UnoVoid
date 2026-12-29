using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MacShell
{
    // Native Windows 11 SMTC reader (Title, Artist, Album Art Thumbnail, Exact Playback Position & Duration)
    // paired with free zero-key LRCLIB synced lyrics ([mm:ss.xx]) — zero external NuGet dependencies!
    internal sealed class MediaLyricsEngine : IDisposable
    {
        public sealed class LyricLine
        {
            public double TimeSec;
            public string Text;
        }

        public sealed class MediaSnapshot
        {
            public bool HasSession;
            public bool IsPlaying;
            public string Title = "";
            public string Artist = "";
            public string SourceApp = "";
            public double PositionSec;
            public double DurationSec;
            public bool HasTimeline;
            public DateTime CapturedUtc;
            public Bitmap Artwork; // newly cloned only when track changes, else null
            public bool ArtworkChanged;
        }

        private GlobalSystemMediaTransportControlsSessionManager _mgr;
        private string _lastArtKey = "";
        private bool _lastArtLoaded;
        private int _artRetryCount;
        private string _lastSessionApp = "";
        private string _cachedTitle = "";
        private string _cachedArtist = "";
        private string _cachedSourceApp = "";
        private bool _lastPlaying;
        private DateTime _lastPropsPollUtc = DateTime.MinValue;
        private volatile bool _forcePropsNext;
        private string _lyricsTrackKey = "";
        private volatile bool _lyricsLoading;
        private volatile bool _lyricsFound;
        private readonly object _lyricLock = new object();
        private List<LyricLine> _lines = new List<LyricLine>();

        public bool LyricsLoading { get { return _lyricsLoading; } }
        public bool LyricsFound { get { return _lyricsFound; } }

        private static T AwaitOp<T>(IAsyncOperation<T> op)
        {
            if (op == null) return default(T);
            using (ManualResetEventSlim ev = new ManualResetEventSlim(false))
            {
                op.Completed = delegate(IAsyncOperation<T> info, AsyncStatus st) { ev.Set(); };
                if (op.Status == AsyncStatus.Started) ev.Wait(3000);
                return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
            }
        }

        private GlobalSystemMediaTransportControlsSession GetCurrentSession()
        {
            try
            {
                if (_mgr == null)
                    _mgr = AwaitOp(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                if (_mgr == null) return null;
                GlobalSystemMediaTransportControlsSession cur = _mgr.GetCurrentSession();
                if (cur != null) return cur;
                IReadOnlyList<GlobalSystemMediaTransportControlsSession> all = _mgr.GetSessions();
                if (all != null)
                {
                    foreach (GlobalSystemMediaTransportControlsSession s in all)
                    {
                        GlobalSystemMediaTransportControlsSessionPlaybackInfo pi = s.GetPlaybackInfo();
                        if (pi != null && pi.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            return s;
                    }
                    if (all.Count > 0) return all[0];
                }
            }
            catch { _mgr = null; }
            return null;
        }

        public MediaSnapshot PollSmtc()
        {
            MediaSnapshot snap = new MediaSnapshot { CapturedUtc = DateTime.UtcNow };
            try
            {
                GlobalSystemMediaTransportControlsSession s = GetCurrentSession();
                if (s == null) { ClearCachedMedia(); return snap; }

                GlobalSystemMediaTransportControlsSessionPlaybackInfo pb = s.GetPlaybackInfo();
                if (pb == null) { ClearCachedMedia(); return snap; }
                bool playing = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                bool paused = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
                if (!playing && !paused) { ClearCachedMedia(); return snap; }

                string sessionApp = s.SourceAppUserModelId ?? "";
                GlobalSystemMediaTransportControlsSessionTimelineProperties tl = s.GetTimelineProperties();
                bool hasTl = tl != null && tl.EndTime.TotalSeconds > 1.0;
                double durSec = hasTl ? tl.EndTime.TotalSeconds : 0.0;
                double posSec = 0.0;
                if (hasTl)
                {
                    posSec = tl.Position.TotalSeconds;
                    if (playing && tl.LastUpdatedTime > DateTimeOffset.MinValue)
                    {
                        double delta = (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalSeconds;
                        if (delta > 0.0 && delta < 3600.0) posSec += delta;
                    }
                    if (posSec < 0.0) posSec = 0.0;
                    if (posSec > durSec) posSec = durSec;
                }

                // Throttle heavy WinRT TryGetMediaPropertiesAsync() to every 3s unless state/session changed or thumbnail is still loading!
                bool nearEnd = hasTl && (durSec - posSec) <= 2.5;
                bool retryArt = !_lastArtLoaded && _artRetryCount < 6;
                bool needProps = _forcePropsNext
                    || string.IsNullOrEmpty(_cachedTitle)
                    || sessionApp != _lastSessionApp
                    || playing != _lastPlaying
                    || nearEnd
                    || (retryArt && (DateTime.UtcNow - _lastPropsPollUtc).TotalSeconds >= 1.2)
                    || (DateTime.UtcNow - _lastPropsPollUtc).TotalSeconds >= 3.0;

                if (needProps)
                {
                    _forcePropsNext = false;
                    GlobalSystemMediaTransportControlsSessionMediaProperties props = AwaitOp(s.TryGetMediaPropertiesAsync());
                    if (props == null || string.IsNullOrWhiteSpace(props.Title)) { ClearCachedMedia(); return snap; }

                    _cachedTitle = (props.Title ?? "").Trim();
                    _cachedArtist = (props.Artist ?? "").Trim();
                    _cachedSourceApp = PrettySourceApp(sessionApp, _cachedTitle);
                    _lastSessionApp = sessionApp;
                    _lastPlaying = playing;
                    _lastPropsPollUtc = DateTime.UtcNow;

                    string artKey = _cachedTitle + "|" + _cachedArtist;
                    if (artKey != _lastArtKey)
                    {
                        _lastArtKey = artKey;
                        _lastArtLoaded = false;
                        _artRetryCount = 0;
                        Bitmap art = TryLoadThumbnail(props.Thumbnail);
                        snap.ArtworkChanged = true;
                        snap.Artwork = art;
                        if (art != null) _lastArtLoaded = true;
                    }
                    else if (!_lastArtLoaded && _artRetryCount < 6)
                    {
                        _artRetryCount++;
                        Bitmap art = TryLoadThumbnail(props.Thumbnail);
                        if (art != null)
                        {
                            _lastArtLoaded = true;
                            snap.ArtworkChanged = true;
                            snap.Artwork = art;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(_cachedTitle)) return snap;

                snap.HasSession = true;
                snap.IsPlaying = playing;
                snap.Title = _cachedTitle;
                snap.Artist = _cachedArtist;
                snap.SourceApp = _cachedSourceApp;
                snap.HasTimeline = hasTl;
                snap.DurationSec = durSec;
                snap.PositionSec = posSec;
            }
            catch { }
            return snap;
        }

        private void ClearCachedMedia()
        {
            _cachedTitle = "";
            _cachedArtist = "";
            _cachedSourceApp = "";
            _lastSessionApp = "";
            _lastArtKey = "";
            _lastArtLoaded = false;
            _artRetryCount = 0;
            _lastPlaying = false;
            _lastPropsPollUtc = DateTime.MinValue;
        }

        public bool TryMediaAction(int action) // 0=PlayPause, 1=Next, 2=Prev
        {
            try
            {
                GlobalSystemMediaTransportControlsSession s = GetCurrentSession();
                if (s == null) return false;
                _forcePropsNext = true;
                if (action == 0) return AwaitOp(s.TryTogglePlayPauseAsync());
                if (action == 1) return AwaitOp(s.TrySkipNextAsync());
                if (action == 2) return AwaitOp(s.TrySkipPreviousAsync());
            }
            catch { }
            return false;
        }

        private static Bitmap TryLoadThumbnail(IRandomAccessStreamReference thumbRef)
        {
            if (thumbRef == null) return null;
            try
            {
                using (IRandomAccessStreamWithContentType ras = AwaitOp(thumbRef.OpenReadAsync()))
                {
                    if (ras == null) return null;
                    uint sz = (uint)Math.Min(4 * 1024 * 1024, (long)ras.Size);
                    if (sz < 16) return null;
                    byte[] bytes;
                    using (DataReader dr = new DataReader(ras.GetInputStreamAt(0)))
                    {
                        uint loaded = AwaitOp(dr.LoadAsync(sz));
                        if (loaded < 16) return null;
                        bytes = new byte[loaded];
                        dr.ReadBytes(bytes);
                    }
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (Image img = Image.FromStream(ms))
                    {
                        // Center-crop square 96x96 thumbnail (~36 KB) for crisp album art inside Smart Notch
                        int side = Math.Min(img.Width, img.Height);
                        int sx = (img.Width - side) / 2, sy = (img.Height - side) / 2;
                        Bitmap bmp = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.DrawImage(img, new Rectangle(0, 0, 96, 96), new Rectangle(sx, sy, side, side), GraphicsUnit.Pixel);
                        }
                        return bmp;
                    }
                }
            }
            catch { return null; }
        }

        private static string PrettySourceApp(string aumid, string title)
        {
            string a = (aumid ?? "").ToLowerInvariant();
            string t = (title ?? "").ToLowerInvariant();
            if (a.Contains("spotify")) return "Spotify";
            if (a.Contains("applemusic")) return "Apple Music";
            if (t.Contains("youtube") || a.Contains("youtube")) return "YouTube";
            if (t.Contains("instagram")) return "Instagram";
            if (t.Contains("tiktok")) return "TikTok";
            if (a.Contains("chrome")) return "Chrome";
            if (a.Contains("msedge") || a.Contains("edge")) return "Edge";
            if (a.Contains("firefox")) return "Firefox";
            if (a.Contains("brave")) return "Brave";
            return "Media";
        }

        public void RequestLyricsForTrack(string title, string artist, double durationSec, Action onReady)
        {
            string key = (title ?? "").Trim() + "|" + (artist ?? "").Trim();
            if (key == _lyricsTrackKey) return;
            _lyricsTrackKey = key;

            lock (_lyricLock) _lines = new List<LyricLine>();
            _lyricsFound = false;
            if (string.IsNullOrWhiteSpace(title)) { _lyricsLoading = false; return; }
            _lyricsLoading = true;

            string capTitle = title, capArtist = artist, capKey = key;
            double capDur = durationSec;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<LyricLine> parsed = null;
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                    string cleanT = CleanTrackTitle(capTitle);
                    string cleanA = CleanArtistName(capArtist);
                    if (!string.IsNullOrEmpty(cleanT))
                    {
                        string q1 = string.IsNullOrEmpty(cleanA) ? cleanT : (cleanA + " " + cleanT);
                        parsed = QueryLrcLib(q1, capDur);
                        if ((parsed == null || parsed.Count == 0) && !string.IsNullOrEmpty(cleanA))
                            parsed = QueryLrcLib(cleanT, capDur);
                    }
                }
                catch { }

                if (_lyricsTrackKey == capKey)
                {
                    lock (_lyricLock) _lines = parsed ?? new List<LyricLine>();
                    _lyricsFound = parsed != null && parsed.Count > 0;
                    _lyricsLoading = false;
                    if (onReady != null) onReady();
                }
            });
        }

        public void ResetLyrics()
        {
            _lyricsTrackKey = "";
            _lastArtKey = "";
            _lastArtLoaded = false;
            _artRetryCount = 0;
            _lyricsLoading = false;
            _lyricsFound = false;
            lock (_lyricLock) _lines = new List<LyricLine>();
        }

        public bool GetLyricsAt(double posSec, out string currentLine, out string nextLine)
        {
            string unusedPrev;
            return GetLyricsWindow(posSec, out unusedPrev, out currentLine, out nextLine);
        }

        public bool GetLyricsWindow(double posSec, out string prevLine, out string currentLine, out string nextLine)
        {
            prevLine = "";
            currentLine = "";
            nextLine = "";
            lock (_lyricLock)
            {
                if (_lines == null || _lines.Count == 0) return false;
                double look = posSec + 0.30;
                int active = -1;
                for (int i = 0; i < _lines.Count; i++)
                {
                    if (_lines[i].TimeSec <= look) active = i;
                    else break;
                }
                if (active < 0)
                {
                    currentLine = "♪  " + _lines[0].Text;
                    if (_lines.Count > 1) nextLine = _lines[1].Text;
                    return true;
                }
                if (active > 0) prevLine = _lines[active - 1].Text;
                currentLine = _lines[active].Text;
                if (active + 1 < _lines.Count) nextLine = _lines[active + 1].Text;
                return true;
            }
        }

        private static List<LyricLine> QueryLrcLib(string query, double durationSec)
        {
            string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query);
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 5000;
            req.ReadWriteTimeout = 5000;
            req.UserAgent = "UnoVoid/1.0 (https://github.com/uno-void/UnoVoid)";
            string json;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                json = sr.ReadToEnd();

            if (string.IsNullOrEmpty(json) || json.Length < 10) return null;

            // Prefer first result with non-empty syncedLyrics; fallback to plainLyrics
            string synced = ExtractFirstJsonStringValue(json, "syncedLyrics");
            if (!string.IsNullOrEmpty(synced))
            {
                List<LyricLine> lrc = ParseLrc(synced);
                if (lrc.Count > 0) return lrc;
            }
            string plain = ExtractFirstJsonStringValue(json, "plainLyrics");
            if (!string.IsNullOrEmpty(plain))
                return BuildFallbackTimedLyrics(plain, durationSec > 30 ? durationSec : 210.0);
            return null;
        }

        internal static string CleanTrackTitle(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw;
            s = Regex.Replace(s, @"\s*[\(\[\{][^)\]\}]*(official|video|audio|lyric|lirik|mv|hd|4k|visualizer|live|ver\.|version|explicit|clean|remaster|full album|playlist)[^)\]\}]*[\)\]\}]", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*[-|•]\s*(youtube|spotify|soundcloud|apple music|official\s*(music\s*)?video|lirik|lyrics).*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(official\s*music\s*video|official\s*video|official\s*audio|full\s*lirik|lirik\s*lagu|lyrics)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '|', '•');
            return s;
        }

        private static string CleanArtistName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = Regex.Replace(raw, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b(VEVO|Official)\b", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        internal static List<LyricLine> ParseLrc(string lrcText)
        {
            List<LyricLine> res = new List<LyricLine>();
            if (string.IsNullOrEmpty(lrcText)) return res;
            string[] rawLines = lrcText.Replace("\r\n", "\n").Split('\n');
            Regex rx = new Regex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\](.*)");
            foreach (string raw in rawLines)
            {
                Match m = rx.Match(raw);
                if (!m.Success) continue;
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0.0;
                if (m.Groups[3].Success && m.Groups[3].Value.Length > 0)
                {
                    string f = m.Groups[3].Value;
                    if (f.Length == 1) frac = int.Parse(f, CultureInfo.InvariantCulture) / 10.0;
                    else if (f.Length == 2) frac = int.Parse(f, CultureInfo.InvariantCulture) / 100.0;
                    else frac = int.Parse(f, CultureInfo.InvariantCulture) / 1000.0;
                }
                string txt = m.Groups[4].Value.Trim();
                if (txt.Length == 0) continue;
                res.Add(new LyricLine { TimeSec = min * 60.0 + sec + frac, Text = txt });
            }
            res.Sort(delegate(LyricLine a, LyricLine b) { return a.TimeSec.CompareTo(b.TimeSec); });
            return res;
        }

        private static List<LyricLine> BuildFallbackTimedLyrics(string plain, double totalSec)
        {
            List<LyricLine> res = new List<LyricLine>();
            List<string> kept = new List<string>();
            foreach (string ln in plain.Replace("\r\n", "\n").Split('\n'))
            {
                string t = ln.Trim();
                if (t.Length > 0 && !t.StartsWith("[")) kept.Add(t);
            }
            if (kept.Count == 0) return res;
            double start = Math.Min(12.0, totalSec * 0.06);
            double span = Math.Max(30.0, totalSec - start - 10.0);
            double step = span / kept.Count;
            for (int i = 0; i < kept.Count; i++)
                res.Add(new LyricLine { TimeSec = start + i * step, Text = kept[i] });
            return res;
        }

        internal static string ExtractFirstJsonStringValue(string json, string key)
        {
            string pat = "\"" + key + "\"";
            int pos = 0;
            while (pos < json.Length)
            {
                int idx = json.IndexOf(pat, pos, StringComparison.Ordinal);
                if (idx < 0) return "";
                int col = json.IndexOf(':', idx + pat.Length);
                if (col < 0) return "";
                int p = col + 1;
                while (p < json.Length && char.IsWhiteSpace(json[p])) p++;
                if (p >= json.Length) return "";
                if (json[p] == '"')
                {
                    StringBuilder sb = new StringBuilder();
                    p++;
                    while (p < json.Length)
                    {
                        char c = json[p++];
                        if (c == '"') break;
                        if (c == '\\' && p < json.Length)
                        {
                            char esc = json[p++];
                            if (esc == 'n') sb.Append('\n');
                            else if (esc == 'r') sb.Append('\r');
                            else if (esc == 't') sb.Append('\t');
                            else if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                            else if (esc == 'u' && p + 4 <= json.Length)
                            {
                                int code;
                                if (int.TryParse(json.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    sb.Append((char)code);
                                p += 4;
                            }
                        }
                        else sb.Append(c);
                    }
                    string val = sb.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) return val;
                }
                pos = p + 1;
            }
            return "";
        }

        public void Dispose() { _mgr = null; }
    }
}
