using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace FastSnip
{
    static class ScreenshotHelper
    {
        public static string ResolveCategory(string processName, string windowTitle)
        {
            string p = (processName ?? "").Trim().ToLowerInvariant();
            string t = (windowTitle ?? "").Trim().ToLowerInvariant();

            if (p == "code" || p == "devenv" || p == "rider64" || p == "idea64" || p == "pycharm64" ||
                p == "webstorm64" || p == "goland64" || p == "clion64" || p == "sublime_text" ||
                p == "notepad++" || p == "windowsterminal" || p == "wt" || p == "pwsh" ||
                p == "powershell" || p == "cmd" || p == "antigravity" || p == "cursor" || p == "windsurf")
                return "Code";

            if (p == "chrome" || p == "msedge" || p == "firefox" || p == "brave" ||
                p == "opera" || p == "coccoc" || p == "vivaldi" || p == "arc" || p == "browser")
                return "Browsers";

            if (p == "zalo" || p == "discord" || p == "telegram" || p == "slack" ||
                p == "teams" || p == "ms-teams" || p == "messenger" || p == "whatsapp" || p == "skype")
                return "Chat";

            if (p == "vlc" || p == "potplayermini64" || p == "potplayermini" || p == "mpv" ||
                p == "spotify" || p == "obs64" || p == "photos" || p == "mspaint" || p == "photoshop")
                return "Media";

            if (p == "steam" || p == "epicgameslauncher" || p == "riotclientservices" || p == "valorant" ||
                p == "leagueclientux" || p == "genshinimpact" || p == "javaw")
                return "Games";

            if (p == "winword" || p == "excel" || p == "powerpnt" || p == "acrobat" ||
                p == "acrord32" || p == "foxitpdfreader" || p == "notion" || p == "obsidian" || p == "onenote")
                return "Docs";

            if (p == "explorer" || p == "taskmgr" || p == "regedit" || p == "mmc" ||
                p == "control" || p == "systemsettings" || p == "desktop")
                return "System";

            if (t.Contains("github") || t.Contains("visual studio") || t.Contains("terminal"))
                return "Code";

            return "Other";
        }

        public static string GetScreenshotsDir()
        {
            string dir = SnipConfig.Load().ScreenshotsDir;
            if (string.IsNullOrWhiteSpace(dir))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static bool IsSolidOrTiny(Bitmap bmp)
        {
            if (bmp == null || bmp.Width < 8 || bmp.Height < 8) return true;
            Color first = bmp.GetPixel(0, 0);
            int stepX = Math.Max(1, bmp.Width / 8);
            int stepY = Math.Max(1, bmp.Height / 8);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    if (bmp.GetPixel(x, y).ToArgb() != first.ToArgb())
                        return false;
                }
            }
            return true;
        }

        public static string ComputeSha256(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        public static string ComputeFileSha256(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        public static string FindRecentDuplicate(string dir, string sha256)
        {
            try
            {
                var files = new DirectoryInfo(dir).GetFiles("*.png", SearchOption.AllDirectories);
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                int limit = Math.Min(15, files.Length);
                for (int i = 0; i < limit; i++)
                {
                    if (ComputeFileSha256(files[i].FullName) == sha256)
                        return files[i].FullName;
                }
            }
            catch { }
            return null;
        }

        public static void MoveToRecycleBin(string path)
        {
            var op = new Native.SHFILEOPSTRUCT
            {
                wFunc = Native.FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT)
            };
            Native.SHFileOperation(ref op);
        }

        public static string GetDraftDir(SnipConfig cfg)
        {
            string folder = (cfg != null && !string.IsNullOrWhiteSpace(cfg.DraftFolderName))
                ? cfg.DraftFolderName.Trim()
                : "nhap";
            return Path.Combine(GetScreenshotsDir(), folder);
        }

        public static bool IsDraftPath(string path, SnipConfig cfg)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string tag = (cfg != null && !string.IsNullOrWhiteSpace(cfg.DraftFileTag))
                ? cfg.DraftFileTag.Trim()
                : "nhap";
            string folder = (cfg != null && !string.IsNullOrWhiteSpace(cfg.DraftFolderName))
                ? cfg.DraftFolderName.Trim()
                : "nhap";

            string nameNoExt = Path.GetFileNameWithoutExtension(path) ?? "";
            string token = "_" + tag;
            if (nameNoExt.EndsWith(token, StringComparison.OrdinalIgnoreCase) ||
                nameNoExt.IndexOf(token + "_", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            string dir = Path.GetDirectoryName(path) ?? "";
            string dirName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "";
            if (string.Equals(dirName, folder, StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        public static string ToggleDraftFile(string currentPath, SnipConfig cfg, out bool isNowDraft)
        {
            isNowDraft = false;
            if (string.IsNullOrEmpty(currentPath) || !File.Exists(currentPath)) return currentPath;

            string tag = (cfg != null && !string.IsNullOrWhiteSpace(cfg.DraftFileTag))
                ? cfg.DraftFileTag.Trim()
                : "nhap";
            string ext = Path.GetExtension(currentPath);
            string nameNoExt = Path.GetFileNameWithoutExtension(currentPath) ?? "shot";
            string token = "_" + tag;
            bool wasDraft = IsDraftPath(currentPath, cfg);

            string targetDir;
            string targetNameNoExt;
            if (!wasDraft)
            {
                targetDir = GetDraftDir(cfg);
                Directory.CreateDirectory(targetDir);
                targetNameNoExt = nameNoExt.EndsWith(token, StringComparison.OrdinalIgnoreCase)
                    ? nameNoExt
                    : (nameNoExt + token);
                isNowDraft = true;
            }
            else
            {
                targetDir = GetScreenshotsDir();
                Directory.CreateDirectory(targetDir);
                targetNameNoExt = nameNoExt;
                if (targetNameNoExt.EndsWith(token, StringComparison.OrdinalIgnoreCase))
                    targetNameNoExt = targetNameNoExt.Substring(0, targetNameNoExt.Length - token.Length);
                isNowDraft = false;
            }

            string targetPath = Path.Combine(targetDir, targetNameNoExt + ext);
            if (string.Equals(Path.GetFullPath(currentPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                return currentPath;

            int seq = 2;
            while (File.Exists(targetPath))
            {
                targetPath = Path.Combine(targetDir, targetNameNoExt + "_" + seq + ext);
                seq++;
            }

            File.Move(currentPath, targetPath);
            return targetPath;
        }

        public static int CleanBrokenAndDuplicates(string dir)
        {
            int draftRemoved;
            return CleanBrokenAndDuplicates(dir, out draftRemoved);
        }

        public static int CleanBrokenAndDuplicates(string dir, out int draftRemoved)
        {
            int removed = 0;
            draftRemoved = 0;
            SnipConfig cfg = SnipConfig.Load();
            var validHashes = new HashSet<string>();
            var files = new DirectoryInfo(dir).GetFiles("*.*", SearchOption.AllDirectories);
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));

            foreach (var fi in files)
            {
                string ext = fi.Extension.ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp") continue;

                if (IsDraftPath(fi.FullName, cfg))
                {
                    MoveToRecycleBin(fi.FullName);
                    removed++;
                    draftRemoved++;
                    continue;
                }

                bool bad = false;
                if (fi.Length == 0)
                {
                    bad = true;
                }
                else
                {
                    try
                    {
                        using (var fs = fi.OpenRead())
                        using (var img = Image.FromStream(fs, false, true))
                        using (var bmp = new Bitmap(img))
                        {
                            if (IsSolidOrTiny(bmp)) bad = true;
                        }
                    }
                    catch
                    {
                        bad = true;
                    }
                }

                if (!bad)
                {
                    try
                    {
                        string h = ComputeFileSha256(fi.FullName);
                        if (!validHashes.Add(h)) bad = true;
                    }
                    catch { }
                }

                if (bad)
                {
                    MoveToRecycleBin(fi.FullName);
                    removed++;
                }
            }
            return removed;
        }
    }
}
