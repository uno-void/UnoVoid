using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace MacShell
{
    internal sealed class AppItem
    {
        public string Name;
        public string TargetPath;
        public string Arguments;
        public string ProcessName;
        public bool IsSpecial;
        public string SpecialKind; // Finder, Launchpad, Spotlight, Settings, Trash
        public Bitmap IconBitmap;
    }

    internal static class AppCatalog
    {
        private static readonly object _catLock = new object();
        private static List<AppItem> _cachedCatalog;

        private static string DockConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dock.txt"); }
        }

        public static List<AppItem> LoadDockItems()
        {
            List<AppItem> items = new List<AppItem>();
            if (File.Exists(DockConfigPath))
            {
                try
                {
                    foreach (string raw in File.ReadAllLines(DockConfigPath))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        string[] parts = line.Split('|');
                        if (parts.Length < 2) continue;
                        string name = parts[0].Trim(), target = parts[1].Trim();
                        string args = parts.Length >= 3 ? parts[2].Trim() : "";
                        if (target.StartsWith("special:", StringComparison.OrdinalIgnoreCase))
                            items.Add(MakeSpecial(name, target.Substring(8)));
                        else if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || File.Exists(target))
                            items.Add(MakeApp(name, target, args));
                    }
                }
                catch { }
            }

            if (items.Count == 0)
            {
                items.Add(MakeSpecial("File Explorer", "Finder"));
                string chrome = FindFirstExisting(
                    @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe");
                if (chrome != null) items.Add(MakeApp(chrome.IndexOf("chrome", StringComparison.OrdinalIgnoreCase) >= 0 ? "Chrome" : "Edge", chrome, ""));

                string code = FindFirstExisting(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
                    @"C:\Program Files\Microsoft VS Code\Code.exe");
                if (code != null) items.Add(MakeApp("VS Code", code, ""));

                string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
                if (File.Exists(wt)) items.Add(MakeApp("Terminal", wt, ""));
                else
                {
                    string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                    if (File.Exists(ps)) items.Add(MakeApp("Terminal", ps, ""));
                }

                items.Add(MakeSpecial("Pengaturan", "Settings"));
                items.Add(MakeSpecial("Trash", "Trash"));
                SaveDockItems(items);
            }
            return items;
        }

        public static void SaveDockItems(List<AppItem> items)
        {
            try
            {
                List<string> lines = new List<string> { "# Name|Target|Args" };
                foreach (AppItem it in items)
                {
                    string t = it.IsSpecial ? ("special:" + it.SpecialKind) : (it.TargetPath ?? "");
                    lines.Add((it.Name ?? "App") + "|" + t + "|" + (it.Arguments ?? ""));
                }
                File.WriteAllLines(DockConfigPath, lines.ToArray());
            }
            catch { }
        }

        public static AppItem MakeSpecial(string name, string kind)
        {
            Bitmap ico = null;
            if (kind == "Finder")
                ico = LoadAppIcon(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), name, 128);
            else if (kind == "Trash")
            {
                Bitmap rb = Native.ExtractHighResIconBitmap("shell:RecycleBinFolder", 128);
                if (rb != null)
                {
                    Bitmap curved = ApplyMacCurveMask(rb);
                    if (!ReferenceEquals(curved, rb)) rb.Dispose();
                    ico = curved;
                }
            }
            if (ico == null) ico = DrawSpecialIcon(kind, 128);
            return new AppItem
            {
                Name = name,
                IsSpecial = true,
                SpecialKind = kind,
                ProcessName = kind == "Finder" ? "explorer" : (kind == "Settings" ? "SystemSettings" : ""),
                IconBitmap = ico
            };
        }

        public static AppItem MakeApp(string name, string exePath, string args)
        {
            string proc = "";
            if (!string.IsNullOrEmpty(exePath) && exePath.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                if (exePath.IndexOf("Microsoft.Windows.Photos", StringComparison.OrdinalIgnoreCase) >= 0) proc = "Photos";
                else if (exePath.IndexOf("Microsoft.WindowsTerminal", StringComparison.OrdinalIgnoreCase) >= 0) proc = "WindowsTerminal";
                else if (exePath.IndexOf("Microsoft.WindowsCalculator", StringComparison.OrdinalIgnoreCase) >= 0) proc = "CalculatorApp";
                else if (exePath.IndexOf("Microsoft.WindowsNotepad", StringComparison.OrdinalIgnoreCase) >= 0) proc = "Notepad";
                else proc = name ?? "";
            }
            else
            {
                proc = Path.GetFileNameWithoutExtension(exePath);
                if (string.Equals(proc, "wt", StringComparison.OrdinalIgnoreCase)) proc = "WindowsTerminal";
                else if (string.Equals(proc, "Update", StringComparison.OrdinalIgnoreCase) && exePath != null && exePath.IndexOf("Discord", StringComparison.OrdinalIgnoreCase) >= 0) proc = "Discord";
                else if (string.Equals(proc, "blender-launcher", StringComparison.OrdinalIgnoreCase)) proc = "blender";
            }
            return new AppItem
            {
                Name = name,
                TargetPath = exePath,
                Arguments = args ?? "",
                ProcessName = proc,
                IconBitmap = LoadAppIcon(exePath, name, 128)
            };
        }

        public static Bitmap LoadAppIcon(string exePath, string fallbackName, int size = 128, string aumid = null)
        {
            try
            {
                // Direct Store/MSIX shell:AppsFolder target or running UWP/MSIX app AUMID (Photos, Terminal, Calculator, Notepad, etc.)
                string appsFolderTarget = null;
                if (!string.IsNullOrEmpty(aumid))
                    appsFolderTarget = "shell:AppsFolder\\" + aumid;
                else if (!string.IsNullOrEmpty(exePath) && exePath.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                    appsFolderTarget = exePath;
                else if (!string.IsNullOrEmpty(exePath) &&
                    (exePath.EndsWith(@"\wt.exe", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(Path.GetFileNameWithoutExtension(exePath), "wt", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(Path.GetFileNameWithoutExtension(exePath), "WindowsTerminal", StringComparison.OrdinalIgnoreCase)))
                    appsFolderTarget = @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";

                if (!string.IsNullOrEmpty(appsFolderTarget))
                {
                    Bitmap uwpIco = Native.ExtractHighResIconBitmap(appsFolderTarget, size);
                    if (uwpIco != null)
                    {
                        Bitmap curved = ApplyMacCurveMask(uwpIco);
                        if (!ReferenceEquals(curved, uwpIco)) uwpIco.Dispose();
                        return curved;
                    }
                    if (appsFolderTarget.IndexOf("WindowsTerminal", StringComparison.OrdinalIgnoreCase) >= 0)
                        return DrawSpecialIcon("Terminal", size);
                }

                // Discord's Start Menu target is Update.exe; locate app-*\Discord.exe so the real Discord icon is shown.
                string iconPath = exePath;
                if (!string.IsNullOrEmpty(exePath) && exePath.EndsWith(@"\Discord\Update.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string dir = Path.GetDirectoryName(exePath);
                    if (Directory.Exists(dir))
                    {
                        string[] appDirs = Directory.GetDirectories(dir, "app-*");
                        Array.Sort(appDirs);
                        for (int i = appDirs.Length - 1; i >= 0; i--)
                        {
                            string cand = Path.Combine(appDirs[i], "Discord.exe");
                            if (File.Exists(cand)) { iconPath = cand; break; }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                {
                    Bitmap hd = Native.ExtractHighResIconBitmap(iconPath, size);
                    if (hd != null)
                    {
                        Bitmap curved = ApplyMacCurveMask(hd);
                        if (!ReferenceEquals(curved, hd)) hd.Dispose();
                        return curved;
                    }
                    using (Icon ico = Icon.ExtractAssociatedIcon(iconPath))
                    {
                        if (ico != null)
                        {
                            using (Bitmap raw = ico.ToBitmap())
                            {
                                Bitmap scaled = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                                using (Graphics g = Graphics.FromImage(scaled))
                                {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.DrawImage(raw, 0, 0, size, size);
                                }
                                Bitmap curved = ApplyMacCurveMask(scaled);
                                if (!ReferenceEquals(curved, scaled)) scaled.Dispose();
                                return curved;
                            }
                        }
                    }
                }
            }
            catch { }
            return DrawFallbackLetterIcon(fallbackName, size);
        }

        // Fast LockBits version (~100x faster than GetPixel): curves sharp square Windows icons into authentic macOS squircles.
        public static Bitmap ApplyMacCurveMask(Bitmap src)
        {
            if (src == null) return null;
            int w = src.Width, h = src.Height;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            byte[] px = new byte[w * h * 4];
            BitmapData bd = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(bd.Scan0, px, 0, px.Length); }
            finally { src.UnlockBits(bd); }

            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    if (px[row + x * 4 + 3] > 20)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX <= minX + 8 || maxY <= minY + 8) return src;

            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            int cornersOpaque = 0;
            int inset = Math.Max(1, Math.Min(bw, bh) / 28);
            if (px[((minY + inset) * w + (minX + inset)) * 4 + 3] > 140) cornersOpaque++;
            if (px[((minY + inset) * w + (maxX - inset)) * 4 + 3] > 140) cornersOpaque++;
            if (px[((maxY - inset) * w + (minX + inset)) * 4 + 3] > 140) cornersOpaque++;
            if (px[((maxY - inset) * w + (maxX - inset)) * 4 + 3] > 140) cornersOpaque++;
            if (cornersOpaque < 3) return src;

            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            float r = Math.Min(bw, bh) * 0.225f;
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (GraphicsPath clip = Native.RoundedRect(new RectangleF(minX, minY, bw, bh), r))
                {
                    g.SetClip(clip);
                    g.DrawImageUnscaled(src, 0, 0);
                }
            }
            return dst;
        }

        public static Bitmap DrawSpecialIcon(string kind, int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float pad = size * 0.06f, s = size - pad * 2f, r = s * 0.23f;
                RectangleF box = new RectangleF(pad, pad, s, s);

                if (kind == "Finder")
                {
                    // Iconic macOS Finder two-tone smiling blue face!
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    {
                        using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(64, 178, 255), Color.FromArgb(14, 108, 240), 90f))
                            g.FillPath(bg, p);
                        g.SetClip(p);
                        // Lighter right half split along curved nose bridge
                        using (GraphicsPath rightHalf = new GraphicsPath())
                        {
                            rightHalf.AddBezier(
                                new PointF(pad + s * 0.52f, pad),
                                new PointF(pad + s * 0.44f, pad + s * 0.46f),
                                new PointF(pad + s * 0.42f, pad + s * 0.56f),
                                new PointF(pad + s * 0.54f, pad + s * 0.56f));
                            rightHalf.AddLine(pad + s * 0.54f, pad + s * 0.56f, pad + s * 0.49f, pad + s);
                            rightHalf.AddLine(pad + s * 0.49f, pad + s, pad + s, pad + s);
                            rightHalf.AddLine(pad + s, pad + s, pad + s, pad);
                            rightHalf.CloseFigure();
                            using (LinearGradientBrush rb = new LinearGradientBrush(box, Color.FromArgb(236, 246, 255), Color.FromArgb(196, 224, 252), 90f))
                                g.FillPath(rb, rightHalf);
                        }
                        g.ResetClip();
                        using (Pen eye = new Pen(Color.FromArgb(26, 40, 68), Math.Max(2.2f, s * 0.055f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(eye, pad + s * 0.30f, pad + s * 0.32f, pad + s * 0.30f, pad + s * 0.43f);
                            g.DrawLine(eye, pad + s * 0.70f, pad + s * 0.32f, pad + s * 0.70f, pad + s * 0.43f);
                            g.DrawArc(eye, pad + s * 0.24f, pad + s * 0.42f, s * 0.52f, s * 0.32f, 20, 140);
                        }
                        using (Pen rim = new Pen(Color.FromArgb(90, 255, 255, 255), Math.Max(1f, size * 0.015f)))
                            g.DrawPath(rim, p);
                    }
                }
                else if (kind == "Launchpad")
                {
                    // Iconic macOS 3x3 colorful Launchpad grid
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(236, 240, 248), Color.FromArgb(196, 204, 220), 90f))
                    {
                        g.FillPath(bg, p);
                        Color[] tiles = {
                            Color.FromArgb(255, 95, 87), Color.FromArgb(255, 189, 46), Color.FromArgb(40, 205, 65),
                            Color.FromArgb(50, 173, 230), Color.FromArgb(0, 122, 255), Color.FromArgb(88, 86, 214),
                            Color.FromArgb(175, 82, 222), Color.FromArgb(255, 45, 85), Color.FromArgb(255, 149, 0)
                        };
                        float gap = s * 0.07f, cell = (s - gap * 4f) / 3f;
                        for (int i = 0; i < 9; i++)
                        {
                            float cx = pad + gap + (i % 3) * (cell + gap);
                            float cy = pad + gap + (i / 3) * (cell + gap);
                            using (GraphicsPath tp = Native.RoundedRect(new RectangleF(cx, cy, cell, cell), cell * 0.28f))
                            using (SolidBrush tb = new SolidBrush(tiles[i]))
                                g.FillPath(tb, tp);
                        }
                    }
                }
                else if (kind == "Terminal")
                {
                    // Crisp HD Windows 11 / macOS-styled dark Terminal icon (>_)
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    {
                        using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(46, 50, 60), Color.FromArgb(20, 22, 28), 90f))
                            g.FillPath(bg, p);
                        g.SetClip(p);
                        using (SolidBrush topBar = new SolidBrush(Color.FromArgb(68, 74, 88)))
                            g.FillRectangle(topBar, pad, pad, s, s * 0.22f);
                        g.ResetClip();
                        using (Pen prompt = new Pen(Color.White, Math.Max(3f, s * 0.085f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        {
                            g.DrawLines(prompt, new[]
                            {
                                new PointF(pad + s * 0.24f, pad + s * 0.44f),
                                new PointF(pad + s * 0.44f, pad + s * 0.58f),
                                new PointF(pad + s * 0.24f, pad + s * 0.72f)
                            });
                            g.DrawLine(prompt, pad + s * 0.50f, pad + s * 0.72f, pad + s * 0.76f, pad + s * 0.72f);
                        }
                        using (Pen rim = new Pen(Color.FromArgb(90, 255, 255, 255), Math.Max(1f, size * 0.016f)))
                            g.DrawPath(rim, p);
                    }
                }
                else if (kind == "Settings")
                {
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(220, 226, 236), Color.FromArgb(148, 156, 170), 90f))
                        g.FillPath(bg, p);
                    float cx = size / 2f, cy = size / 2f, rad = s * 0.25f;
                    using (Pen tooth = new Pen(Color.FromArgb(64, 70, 84), s * 0.095f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    using (Pen ring = new Pen(Color.FromArgb(56, 62, 76), s * 0.095f))
                    {
                        for (int i = 0; i < 8; i++)
                        {
                            double a = i * Math.PI / 4.0;
                            g.DrawLine(tooth, cx + (float)Math.Cos(a) * (rad * 0.8f), cy + (float)Math.Sin(a) * (rad * 0.8f), cx + (float)Math.Cos(a) * (rad * 1.38f), cy + (float)Math.Sin(a) * (rad * 1.38f));
                        }
                        g.DrawEllipse(ring, cx - rad, cy - rad, rad * 2f, rad * 2f);
                    }
                }
                else if (kind == "Trash")
                {
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(236, 240, 248), Color.FromArgb(182, 190, 206), 90f))
                        g.FillPath(bg, p);
                    using (Pen pen = new Pen(Color.FromArgb(72, 78, 92), Math.Max(2f, s * 0.055f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        g.DrawLine(pen, pad + s * 0.26f, pad + s * 0.30f, pad + s * 0.74f, pad + s * 0.30f);
                        g.DrawLine(pen, pad + s * 0.42f, pad + s * 0.22f, pad + s * 0.58f, pad + s * 0.22f);
                        g.DrawLines(pen, new[]
                        {
                            new PointF(pad + s * 0.31f, pad + s * 0.30f),
                            new PointF(pad + s * 0.35f, pad + s * 0.76f),
                            new PointF(pad + s * 0.65f, pad + s * 0.76f),
                            new PointF(pad + s * 0.69f, pad + s * 0.30f)
                        });
                        g.DrawLine(pen, pad + s * 0.44f, pad + s * 0.41f, pad + s * 0.45f, pad + s * 0.66f);
                        g.DrawLine(pen, pad + s * 0.56f, pad + s * 0.41f, pad + s * 0.55f, pad + s * 0.66f);
                    }
                }
                else
                {
                    using (GraphicsPath p = Native.RoundedRect(box, r))
                    using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(72, 162, 255), Color.FromArgb(26, 98, 240), 90f))
                        g.FillPath(bg, p);
                    using (Pen pen = new Pen(Color.White, Math.Max(2f, s * 0.08f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawEllipse(pen, pad + s * 0.26f, pad + s * 0.24f, s * 0.36f, s * 0.36f);
                        g.DrawLine(pen, pad + s * 0.56f, pad + s * 0.54f, pad + s * 0.74f, pad + s * 0.72f);
                    }
                }
            }
            return bmp;
        }

        private static Bitmap DrawFallbackLetterIcon(string name, int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float pad = size * 0.06f, s = size - pad * 2f;
                RectangleF box = new RectangleF(pad, pad, s, s);
                using (GraphicsPath p = Native.RoundedRect(box, s * 0.23f))
                using (LinearGradientBrush bg = new LinearGradientBrush(box, Color.FromArgb(88, 102, 138), Color.FromArgb(48, 56, 78), 90f))
                    g.FillPath(bg, p);
                string ch = !string.IsNullOrEmpty(name) ? name.Substring(0, 1).ToUpperInvariant() : "A";
                using (Font f = new Font("Segoe UI Semibold", size * 0.44f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(ch, f, Brushes.White, box, sf);
            }
            return bmp;
        }

        public static void Launch(AppItem item, Action onSpotlight, Action onLaunchpad, Action onSettings)
        {
            if (item == null) return;
            if (item.IsSpecial)
            {
                if (item.SpecialKind == "Finder") Native.OpenUri("explorer.exe");
                else if (item.SpecialKind == "Spotlight" && onSpotlight != null) onSpotlight();
                else if (item.SpecialKind == "Launchpad" && onLaunchpad != null) onLaunchpad();
                else if (item.SpecialKind == "Settings") Native.OpenUri("ms-settings:");
                else if (item.SpecialKind == "Trash") Native.OpenUri("shell:RecycleBinFolder");
                return;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (!string.IsNullOrEmpty(item.TargetPath) && item.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                        Process.Start(new ProcessStartInfo("explorer.exe", item.TargetPath) { UseShellExecute = true });
                    else
                        Process.Start(new ProcessStartInfo(item.TargetPath, item.Arguments ?? "") { UseShellExecute = true });
                }
                catch { }
            });
        }

        public static bool ResolveShortcutFile(string lnkPath, out string targetPath, out string args)
        {
            targetPath = ""; args = "";
            object shell = null, sc = null;
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return false;
                shell = Activator.CreateInstance(t);
                sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                targetPath = Convert.ToString(sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null)) ?? "";
                args = Convert.ToString(sc.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, sc, null)) ?? "";
                return !string.IsNullOrEmpty(targetPath);
            }
            catch { return false; }
            finally
            {
                if (sc != null) { try { Marshal.ReleaseComObject(sc); } catch { } }
                if (shell != null) { try { Marshal.ReleaseComObject(shell); } catch { } }
            }
        }

        public static List<AppItem> GetCachedStartMenuApps()
        {
            lock (_catLock)
            {
                if (_cachedCatalog == null) _cachedCatalog = DiscoverStartMenuApps();
                return new List<AppItem>(_cachedCatalog); // always return isolated copy!
            }
        }

        public static void ReleaseCatalogIcons()
        {
            lock (_catLock)
            {
                if (_cachedCatalog == null) return;
                foreach (AppItem a in _cachedCatalog)
                    if (a.IconBitmap != null) { a.IconBitmap.Dispose(); a.IconBitmap = null; }
            }
        }

        private static List<AppItem> DiscoverStartMenuApps()
        {
            Dictionary<string, AppItem> map = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };
            foreach (string root in roots)
            {
                string progs = Path.Combine(root, "Programs");
                if (!Directory.Exists(progs)) continue;
                try
                {
                    foreach (string lnk in Directory.GetFiles(progs, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(lnk);
                        if (string.IsNullOrWhiteSpace(name) || map.ContainsKey(name)) continue;
                        string lower = name.ToLowerInvariant();
                        if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("help") || lower.Contains("manual")) continue;
                        string target, args;
                        bool resolved = ResolveShortcutFile(lnk, out target, out args) && File.Exists(target);
                        if (resolved && target.EndsWith(@"\Update.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            string tDir = Path.GetDirectoryName(target);
                            if (!string.IsNullOrEmpty(tDir) && File.Exists(Path.Combine(tDir, ".dead"))) continue;
                        }
                        string launchTarget = resolved ? target : lnk;
                        string launchArgs = resolved ? args : "";
                        string proc = resolved ? Path.GetFileNameWithoutExtension(target) : name;
                        map[name] = new AppItem { Name = name, TargetPath = launchTarget, Arguments = launchArgs, ProcessName = proc };
                    }
                }
                catch { }
            }
            List<AppItem> list = new List<AppItem>(map.Values);
            list.Sort(delegate(AppItem a, AppItem b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        public static List<AppItem> SearchApps(List<AppItem> all, string query, int maxResults)
        {
            List<AppItem> starts = new List<AppItem>(), contains = new List<AppItem>();
            foreach (AppItem a in all)
            {
                if (a.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) starts.Add(a);
                else if (a.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) contains.Add(a);
            }
            starts.AddRange(contains);
            if (starts.Count > maxResults) starts.RemoveRange(maxResults, starts.Count - maxResults);
            return starts;
        }

        public static bool TryEvaluateMath(string expr, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(expr)) return false;
            string s = expr.Replace(" ", "").Replace(",", ".");
            bool hasOp = false;
            foreach (char c in s)
            {
                if (c == '+' || c == '-' || c == '*' || c == '/') hasOp = true;
                else if (!(char.IsDigit(c) || c == '.' || c == '(' || c == ')')) return false;
            }
            if (!hasOp) return false;
            try
            {
                int pos = 0;
                result = ParseExpr(s, ref pos);
                return pos == s.Length && !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch { return false; }
        }

        private static double ParseExpr(string s, ref int p)
        {
            double v = ParseTerm(s, ref p);
            while (p < s.Length && (s[p] == '+' || s[p] == '-'))
            {
                char op = s[p++]; double r = ParseTerm(s, ref p);
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }

        private static double ParseTerm(string s, ref int p)
        {
            double v = ParseFactor(s, ref p);
            while (p < s.Length && (s[p] == '*' || s[p] == '/'))
            {
                char op = s[p++]; double r = ParseFactor(s, ref p);
                v = op == '*' ? v * r : v / r;
            }
            return v;
        }

        private static double ParseFactor(string s, ref int p)
        {
            if (p < s.Length && s[p] == '-') { p++; return -ParseFactor(s, ref p); }
            if (p < s.Length && s[p] == '(')
            {
                p++; double v = ParseExpr(s, ref p);
                if (p >= s.Length || s[p++] != ')') throw new FormatException();
                return v;
            }
            int start = p;
            while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
            return double.Parse(s.Substring(start, p - start), CultureInfo.InvariantCulture);
        }

        private static string FindFirstExisting(params string[] paths)
        {
            foreach (string p in paths) if (File.Exists(p)) return p;
            return null;
        }
    }
}
