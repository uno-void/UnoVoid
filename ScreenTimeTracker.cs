using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace MacShell
{
    // 100% local, privacy-first macOS Screen Time tracker: logs active foreground app seconds per day (pauses automatically when PC is idle >2 min).
    internal static class ScreenTimeTracker
    {
        internal sealed class AppUsageEntry
        {
            public string AppName;
            public int Seconds;
            public Color AccentColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public uint cbSize, dwTime; }

        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        private static readonly object _lock = new object();
        private static readonly Dictionary<string, int> _todaySec = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static string _todayKey = "";
        private static bool _loaded;
        private static int _ticksSinceSave;

        private static string StorePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screentime.txt"); }
        }

        private static bool IsUserIdle()
        {
            try
            {
                LASTINPUTINFO lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
                if (!GetLastInputInfo(ref lii)) return false;
                uint idleMs = unchecked((uint)Environment.TickCount - lii.dwTime);
                return idleMs > 120000; // >2 minutes idle
            }
            catch { return false; }
        }

        private static void EnsureLoadedLocked()
        {
            string day = DateTime.Today.ToString("yyyy-MM-dd");
            if (_loaded && _todayKey == day) return;
            _loaded = true;
            _todayKey = day;
            _todaySec.Clear();
            if (!File.Exists(StorePath)) return;
            try
            {
                string[] lines = File.ReadAllLines(StorePath);
                if (lines.Length == 0 || lines[0].Trim() != "# " + day) return;
                for (int i = 1; i < lines.Length; i++)
                {
                    int sep = lines[i].IndexOf('=');
                    if (sep <= 0) continue;
                    string app = lines[i].Substring(0, sep).Trim();
                    int sec;
                    if (!string.IsNullOrEmpty(app) && int.TryParse(lines[i].Substring(sep + 1).Trim(), out sec) && sec > 0)
                        _todaySec[app] = sec;
                }
            }
            catch { }
        }

        public static void SampleSeconds(int deltaSec)
        {
            if (deltaSec <= 0 || IsUserIdle()) return;
            string app = Native.GetActiveAppName();
            if (string.IsNullOrEmpty(app)) return;
            lock (_lock)
            {
                EnsureLoadedLocked();
                int cur;
                _todaySec.TryGetValue(app, out cur);
                _todaySec[app] = cur + deltaSec;
                if (++_ticksSinceSave >= 6) { _ticksSinceSave = 0; SaveLocked(); }
            }
        }

        public static void Flush()
        {
            lock (_lock)
            {
                if (_loaded) SaveLocked();
            }
        }

        public static void ResetToday()
        {
            lock (_lock)
            {
                _todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                _todaySec.Clear();
                SaveLocked();
            }
        }

        private static void SaveLocked()
        {
            try
            {
                List<string> lines = new List<string> { "# " + _todayKey };
                foreach (KeyValuePair<string, int> kv in _todaySec)
                    lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(StorePath, lines.ToArray());
            }
            catch { }
        }

        public static List<AppUsageEntry> GetTodaySnapshot(out int totalSeconds)
        {
            totalSeconds = 0;
            List<AppUsageEntry> list = new List<AppUsageEntry>();
            lock (_lock)
            {
                EnsureLoadedLocked();
                foreach (KeyValuePair<string, int> kv in _todaySec)
                {
                    totalSeconds += kv.Value;
                    list.Add(new AppUsageEntry { AppName = kv.Key, Seconds = kv.Value, AccentColor = PickAppColor(kv.Key) });
                }
            }
            list.Sort(delegate(AppUsageEntry a, AppUsageEntry b) { return b.Seconds.CompareTo(a.Seconds); });
            return list;
        }

        public static string FormatDuration(int sec)
        {
            if (sec < 60) return sec + " dtk";
            int m = sec / 60;
            if (m < 60) return m + " mnt";
            int h = m / 60;
            int rm = m % 60;
            return rm > 0 ? (h + "j " + rm + "m") : (h + " jam");
        }

        private static Color PickAppColor(string app)
        {
            string lo = (app ?? "").ToLowerInvariant();
            if (lo.Contains("code") || lo.Contains("terminal") || lo.Contains("studio") || lo.Contains("docker") || lo.Contains("navicat") || lo.Contains("xampp") || lo.Contains("powershell"))
                return Color.FromArgb(10, 132, 255); // Electric Blue (Coding/Dev)
            if (lo.Contains("chrome") || lo.Contains("edge") || lo.Contains("firefox") || lo.Contains("brave"))
                return Color.FromArgb(255, 159, 10); // Warm Amber (Browser)
            if (lo.Contains("word") || lo.Contains("excel") || lo.Contains("power") || lo.Contains("winword") || lo.Contains("onenote"))
                return Color.FromArgb(48, 209, 88); // Emerald Green (Office/Kuliah)
            if (lo.Contains("gemini") || lo.Contains("blender") || lo.Contains("capcut") || lo.Contains("obs") || lo.Contains("photos"))
                return Color.FromArgb(191, 90, 242); // Vivid Purple (AI & Creative)
            if (lo.Contains("zoom") || lo.Contains("discord") || lo.Contains("whatsapp"))
                return Color.FromArgb(255, 55, 95); // Rose (Komunikasi)
            return Color.FromArgb(90, 200, 250); // Sky Cyan (System/Explorer)
        }
    }
}
