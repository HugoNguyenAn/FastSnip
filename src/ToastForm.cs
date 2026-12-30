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
    sealed class ToastForm : Form
    {
        private readonly System.Windows.Forms.Timer _hideTimer;
        private string _imagePath;
        private Bitmap _currentThumb;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _customTrayIcon;
        private readonly int _toastDurationMs;
        private readonly int _maxRecentShots;
        private readonly int _thumbSize;
        private readonly float _scale;
        private readonly int _tw;
        private readonly int _th;
        private readonly int _ts;
        private readonly int _pad;
        private readonly float _navFs;
        private Rectangle _closeRect;
        private Rectangle _prevRect;
        private Rectangle _nextRect;
        private int _totalHistory;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW; // WS_EX_LAYERED
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private static ToastForm _activeToast;
        private static readonly List<string> _recentPaths = new List<string>();
        private static DateTime _lastTrayHoverUtc = DateTime.MinValue;
        private static PreviewPopupForm _previewPopup;
        private readonly bool _isMirror;
        private ToastForm _mirrorToast;
        private int _historyIdx;

        public static List<string> GetRecentPaths()
        {
            int max = SnipConfig.Load().MaxRecentShots;
            var result = new List<string>();
            for (int i = 0; i < _recentPaths.Count; i++)
            {
                if (File.Exists(_recentPaths[i]) && !result.Contains(_recentPaths[i]))
                    result.Add(_recentPaths[i]);
                if (result.Count >= max) return result;
            }
            try
            {
                string dir = ScreenshotHelper.GetScreenshotsDir();
                if (Directory.Exists(dir))
                {
                    FileInfo[] files = new DirectoryInfo(dir).GetFiles("*.png");
                    Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                    for (int i = 0; i < files.Length && result.Count < max; i++)
                    {
                        if (!result.Contains(files[i].FullName))
                            result.Add(files[i].FullName);
                    }
                }
            }
            catch { }
            return result;
        }

        public static Bitmap LoadThumbnail(string path, int w, int h)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var src = new Bitmap(fs))
                {
                    var thumb = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.Clear(Color.FromArgb(24, 24, 24));
                        float scale = Math.Min((float)w / src.Width, (float)h / src.Height);
                        int dw = Math.Max(1, (int)(src.Width * scale));
                        int dh = Math.Max(1, (int)(src.Height * scale));
                        g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
                    }
                    return thumb;
                }
            }
            catch { return null; }
        }

        public static void OpenEditorForPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var tmp = new Bitmap(fs))
                {
                    var ed = new EditorForm(path, tmp);
                    ed.Show();
                    ed.Activate();
                }
            }
            catch { }
        }

        public static void ShowWindowsNotice(string title, string message)
        {
            if (_activeToast != null && _activeToast._trayIcon != null)
                _activeToast._trayIcon.ShowBalloonTip(3500, title, message, ToolTipIcon.Info);
        }

        public ToastForm() : this(false) { }

        private ToastForm(bool isMirror)
        {
            _isMirror = isMirror;
            if (!isMirror) _activeToast = this;
            var cfg = SnipConfig.Load();
            _toastDurationMs = cfg.ToastDurationMs;
            _maxRecentShots = cfg.MaxRecentShots;
            _thumbSize = cfg.ToastThumbSize;

            float dpiScale = 1f;
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    dpiScale = g.DpiX / 96f;
            }
            catch { }

            _scale = (isMirror ? cfg.ToastLeftScale : cfg.ToastRightScale) * dpiScale;
            _tw = Math.Max(140, (int)Math.Round(cfg.ToastWidth * _scale));
            _th = Math.Max(52, (int)Math.Round(cfg.ToastHeight * _scale));
            _pad = Math.Max(5, (int)Math.Round(7 * _scale));
            _ts = Math.Max(36, Math.Min((int)Math.Round(cfg.ToastThumbSize * _scale), _th - _pad * 2));
            _navFs = Math.Max(8f, cfg.ToastNavFontSize * _scale);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(_tw, _th);
            Cursor = Cursors.Hand;

            MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (_closeRect.Contains(e.Location)) { HideToast(); return; }
                if (_totalHistory > 1 && _prevRect.Contains(e.Location)) { StepHistory(1); return; }
                if (_totalHistory > 1 && _nextRect.Contains(e.Location)) { StepHistory(-1); return; }
                OpenFastEditor();
            };

            _hideTimer = new System.Windows.Forms.Timer { Interval = _toastDurationMs };
            _hideTimer.Tick += (s, e) => HideToast();

            if (!_isMirror)
            {
                _customTrayIcon = CreateCameraTrayIcon();
                var trayMenu = new ContextMenuStrip();
                trayMenu.Items.Add("Chụp màn hình (Trái+Phải / Win+Shift+S)", null, (s, e) =>
                {
                    Native.PostMessage(Handle, Native.WM_APP_SNIP, IntPtr.Zero, IntPtr.Zero);
                });
                trayMenu.Items.Add("Sửa ảnh vừa chụp", null, (s, e) => OpenFastEditor());
                var recentMenu = new ToolStripMenuItem("Ảnh gần đây");
                trayMenu.Items.Add(recentMenu);
                trayMenu.Opening += (s, e) =>
                {
                    recentMenu.DropDownItems.Clear();
                    List<string> paths = GetRecentPaths();
                    if (paths.Count == 0)
                    {
                        recentMenu.DropDownItems.Add(new ToolStripMenuItem("(Trống)") { Enabled = false });
                    }
                    else
                    {
                        for (int i = 0; i < paths.Count; i++)
                        {
                            string p = paths[i];
                            var item = new ToolStripMenuItem((i + 1) + ". " + Path.GetFileName(p));
                            item.Click += (cs, ce) => OpenEditorForPath(p);
                            recentMenu.DropDownItems.Add(item);
                        }
                    }
                };
                trayMenu.Items.Add("Mở thư mục ảnh", null, (s, e) =>
                {
                    try { Process.Start("explorer.exe", ScreenshotHelper.GetScreenshotsDir()); } catch { }
                });
                trayMenu.Items.Add(new ToolStripSeparator());

                var opacityMenu = new ToolStripMenuItem("Độ trong suốt (Opacity)");
                var toastOpLbl = new ToolStripMenuItem("Popup: " + (int)Math.Round(cfg.ToastOpacity * 100) + "%") { Enabled = false };
                var toastOpBar = new TrackBar
                {
                    Minimum = 15,
                    Maximum = 100,
                    TickFrequency = 10,
                    SmallChange = 5,
                    LargeChange = 10,
                    AutoSize = false,
                    Size = new Size(170, 28),
                    Value = Math.Max(15, Math.Min(100, (int)Math.Round(cfg.ToastOpacity * 100)))
                };
                toastOpBar.ValueChanged += (s, e) =>
                {
                    double val = toastOpBar.Value / 100.0;
                    toastOpLbl.Text = "Popup: " + toastOpBar.Value + "%";
                    SnipConfig.SaveKey("ToastOpacity", val.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    if (Visible) RenderLayeredToast();
                    if (_mirrorToast != null && !_mirrorToast.IsDisposed && _mirrorToast.Visible) _mirrorToast.RenderLayeredToast();
                };
                var prevOpLbl = new ToolStripMenuItem("Preview: " + (int)Math.Round(cfg.PreviewPopupOpacity * 100) + "%") { Enabled = false };
                var prevOpBar = new TrackBar
                {
                    Minimum = 15,
                    Maximum = 100,
                    TickFrequency = 10,
                    SmallChange = 5,
                    LargeChange = 10,
                    AutoSize = false,
                    Size = new Size(170, 28),
                    Value = Math.Max(15, Math.Min(100, (int)Math.Round(cfg.PreviewPopupOpacity * 100)))
                };
                prevOpBar.ValueChanged += (s, e) =>
                {
                    double val = prevOpBar.Value / 100.0;
                    prevOpLbl.Text = "Preview: " + prevOpBar.Value + "%";
                    SnipConfig.SaveKey("PreviewPopupOpacity", val.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    if (_previewPopup != null && !_previewPopup.IsDisposed) _previewPopup.Opacity = val;
                };
                opacityMenu.DropDownItems.Add(toastOpLbl);
                opacityMenu.DropDownItems.Add(new ToolStripControlHost(toastOpBar) { AutoSize = false, Size = new Size(176, 30), Margin = Padding.Empty });
                opacityMenu.DropDownItems.Add(new ToolStripSeparator());
                opacityMenu.DropDownItems.Add(prevOpLbl);
                opacityMenu.DropDownItems.Add(new ToolStripControlHost(prevOpBar) { AutoSize = false, Size = new Size(176, 30), Margin = Padding.Empty });
                trayMenu.Opening += (s, e) =>
                {
                    var cur = SnipConfig.Load();
                    int tv = Math.Max(15, Math.Min(100, (int)Math.Round(cur.ToastOpacity * 100)));
                    int pv = Math.Max(15, Math.Min(100, (int)Math.Round(cur.PreviewPopupOpacity * 100)));
                    if (toastOpBar.Value != tv) toastOpBar.Value = tv;
                    toastOpLbl.Text = "Popup: " + tv + "%";
                    if (prevOpBar.Value != pv) prevOpBar.Value = pv;
                    prevOpLbl.Text = "Preview: " + pv + "%";
                };
                trayMenu.Items.Add(opacityMenu);

                var startupItem = new ToolStripMenuItem("Tự khởi động cùng Windows") { Checked = IsStartupEnabled() };
                startupItem.Click += (s, e) =>
                {
                    bool next = !startupItem.Checked;
                    SetStartupEnabled(next);
                    startupItem.Checked = IsStartupEnabled();
                };
                trayMenu.Items.Add("Quick Config...", null, (s, e) => EditorForm.ShowConfigForm());
                trayMenu.Items.Add("Mở thư mục ảnh", null, (s, e) =>
                {
                    try { Process.Start("explorer.exe", ScreenshotHelper.GetScreenshotsDir()); } catch { }
                });
                trayMenu.Items.Add(startupItem);
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add("Thoát FastSnip", null, (s, e) => Application.Exit());

                _trayIcon = new NotifyIcon
                {
                    Icon = _customTrayIcon,
                    Text = "FastSnip — Nhấn Trái+Phải hoặc Win+Shift+S để chụp",
                    ContextMenuStrip = trayMenu,
                    Visible = true
                };
                _trayIcon.BalloonTipClicked += (s, e) => OpenFastEditor();
                _trayIcon.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) OpenFastEditor(); };
                _trayIcon.MouseMove += (s, e) => { _lastTrayHoverUtc = DateTime.UtcNow; };

                _mirrorToast = new ToastForm(true);
                _previewPopup = new PreviewPopupForm();
            }

            CreateHandle();
            int disableTransitions = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
        }

        public static bool IsPreviewVisible()
        {
            return _previewPopup != null && !_previewPopup.IsDisposed && _previewPopup.Visible;
        }

        public static bool IsCursorOverPreview()
        {
            return IsPreviewVisible() && _previewPopup.Bounds.Contains(Cursor.Position);
        }

        public static bool IsCursorOverTrayIcon()
        {
            if (_activeToast == null || _activeToast._trayIcon == null) return false;
            try
            {
                var idField = typeof(NotifyIcon).GetField("id", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var winField = typeof(NotifyIcon).GetField("window", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (idField != null && winField != null)
                {
                    int iconId = (int)idField.GetValue(_activeToast._trayIcon);
                    var nw = winField.GetValue(_activeToast._trayIcon) as NativeWindow;
                    if (nw != null && nw.Handle != IntPtr.Zero)
                    {
                        var nii = new Native.NOTIFYICONIDENTIFIER
                        {
                            cbSize = Marshal.SizeOf(typeof(Native.NOTIFYICONIDENTIFIER)),
                            hWnd = nw.Handle,
                            uID = (uint)iconId,
                            guidItem = Guid.Empty
                        };
                        DM_RECT rc;
                        if (Native.Shell_NotifyIconGetRect(ref nii, out rc) == 0)
                        {
                            var rect = new Rectangle(rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top);
                            return rect.Contains(Cursor.Position);
                        }
                    }
                }
            }
            catch { }
            return (DateTime.UtcNow - _lastTrayHoverUtc).TotalMilliseconds < SnipConfig.Load().TrayHoverMs;
        }

        public static bool IsCursorOverPreviewOrTray()
        {
            return IsCursorOverPreview() || IsCursorOverTrayIcon();
        }

        public static void ScrollPreview(int delta)
        {
            if (_previewPopup != null && !_previewPopup.IsDisposed)
                _previewPopup.StepPreview(delta);
        }

        public static void HidePreview()
        {
            if (_previewPopup != null && !_previewPopup.IsDisposed && _previewPopup.Visible)
                _previewPopup.HideImmediate();
        }

        public static void HideAllPopups()
        {
            HidePreview();
            if (_activeToast != null && !_activeToast.IsDisposed)
            {
                if (_activeToast.Visible) _activeToast.Hide();
                if (_activeToast._mirrorToast != null && !_activeToast._mirrorToast.IsDisposed && _activeToast._mirrorToast.Visible)
                    _activeToast._mirrorToast.Hide();
            }
        }

        public static bool IsCursorOverToast()
        {
            if (_activeToast == null || _activeToast.IsDisposed) return false;
            Point pt = Cursor.Position;
            if (_activeToast.Visible && _activeToast.Bounds.Contains(pt)) return true;
            if (_activeToast._mirrorToast != null && !_activeToast._mirrorToast.IsDisposed &&
                _activeToast._mirrorToast.Visible && _activeToast._mirrorToast.Bounds.Contains(pt))
                return true;
            return false;
        }

        public static void StepActiveHistory(int delta)
        {
            if (_activeToast != null && !_activeToast.IsDisposed)
                _activeToast.StepHistory(delta);
        }

        private void StepHistory(int delta)
        {
            List<string> paths = GetRecentPaths();
            if (paths.Count <= 1) return;
            int nextIdx = _historyIdx + delta;
            if (nextIdx < 0) nextIdx = 0;
            if (nextIdx >= paths.Count) nextIdx = paths.Count - 1;
            if (nextIdx == _historyIdx) return;
            _historyIdx = nextIdx;
            string p = paths[_historyIdx];
            try
            {
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var bmp = new Bitmap(fs))
                {
                    DisplayShot(bmp, p, paths.Count);
                    if (!_isMirror && _mirrorToast != null && !_mirrorToast.IsDisposed)
                    {
                        _mirrorToast._historyIdx = _historyIdx;
                        _mirrorToast.DisplayShot(bmp, p, paths.Count);
                    }
                    else if (_isMirror && _activeToast != null && !_activeToast.IsDisposed)
                    {
                        _activeToast._historyIdx = _historyIdx;
                        _activeToast.DisplayShot(bmp, p, paths.Count);
                    }
                }
            }
            catch { }
        }

        private void DisplayShot(Bitmap previewBmp, string imagePath, int totalHistory)
        {
            _imagePath = imagePath;
            _totalHistory = totalHistory;
            if (_currentThumb != null) { _currentThumb.Dispose(); _currentThumb = null; }
            if (previewBmp != null)
            {
                var thumbBmp = new Bitmap(_ts, _ts, PixelFormat.Format32bppPArgb);
                using (Graphics tg = Graphics.FromImage(thumbBmp))
                {
                    tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    tg.SmoothingMode = SmoothingMode.HighQuality;
                    tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float sc = Math.Min((float)_ts / previewBmp.Width, (float)_ts / previewBmp.Height);
                    int dw = Math.Max(1, (int)(previewBmp.Width * sc));
                    int dh = Math.Max(1, (int)(previewBmp.Height * sc));
                    tg.DrawImage(previewBmp, (_ts - dw) / 2, (_ts - dh) / 2, dw, dh);
                }
                _currentThumb = thumbBmp;
            }

            _hideTimer.Stop();
            _hideTimer.Interval = _toastDurationMs;
            RenderLayeredToast();
            if (!Visible)
            {
                Native.ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE: 0ms instant show
                Visible = true;
                RenderLayeredToast();
            }
            _hideTimer.Start();
        }

        private void RenderLayeredToast()
        {
            var cfg = SnipConfig.Load();
            byte bgAlpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(cfg.ToastOpacity * 255.0)));
            int rightX = _pad + _ts + Math.Max(5, (int)Math.Round(8 * _scale));
            int closeSz = Math.Max(16, (int)Math.Round(24 * _scale));
            _closeRect = new Rectangle(_tw - closeSz - 4, 4, closeSz, closeSz);

            float dpi = 1f;
            try
            {
                using (Graphics dg = Graphics.FromHwnd(IntPtr.Zero))
                    dpi = dg.DpiX / 96f;
            }
            catch { }
            float leftBoost = _isMirror ? 1.5f : 1.0f;
            float baseFs = Math.Max(10f, cfg.ToastFontSize * dpi * (_isMirror ? 1f : 0.92f)) * leftBoost;
            float titleFs = Math.Max(baseFs, 14f * _scale * leftBoost);
            float subFs = Math.Max(baseFs * 0.92f, 11f * _scale * leftBoost);
            float closeFs = Math.Max(baseFs, 14f * _scale * leftBoost);
            float navFs = _navFs * leftBoost;

            int navW = Math.Max(80, _tw - rightX - _pad);
            int btnW = Math.Max(20, (navW - 4) / 4);
            int lblW = Math.Max(34, navW - btnW * 2 - 4);
            int navH = Math.Max(22, (int)Math.Ceiling(navFs * 1.35f));
            int navY = Math.Max((int)Math.Round(40 * _scale), _th - navH - _pad);
            _prevRect = new Rectangle(rightX, navY, btnW, navH);
            var lblRect = new Rectangle(rightX + btnW + 2, navY, lblW, navH);
            _nextRect = new Rectangle(rightX + btnW + 2 + lblW + 2, navY, btnW, navH);

            using (var bmp = new Bitmap(_tw, _th, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                int radius = Math.Max(8, (int)Math.Round(12 * _scale));
                using (var path = CreateRoundedRect(new Rectangle(0, 0, _tw - 1, _th - 1), radius))
                using (var bgBrush = new SolidBrush(Color.FromArgb(bgAlpha, 18, 18, 18)))
                using (var borderPen = new Pen(Color.FromArgb(Math.Min(255, bgAlpha + 50), 95, 95, 95), 1f))
                {
                    g.FillPath(bgBrush, path);
                    g.DrawPath(borderPen, path);
                }

                if (_currentThumb != null)
                    g.DrawImage(_currentThumb, _pad, _pad, _ts, _ts);

                using (var titleFont = new Font("Segoe UI", titleFs, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var subFont = new Font("Segoe UI", subFs, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var closeFont = new Font("Segoe UI", closeFs, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var whiteBrush = new SolidBrush(Color.White))
                using (var subBrush = new SolidBrush(Color.FromArgb(220, 220, 220)))
                using (var closeBrush = new SolidBrush(Color.FromArgb(210, 210, 210)))
                using (var sfLeft = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    int textW = Math.Max(40, _tw - rightX - closeSz - 4);
                    int titleH = Math.Max(14, (int)Math.Ceiling(titleFs * 1.25f));
                    int subH = Math.Max(12, (int)Math.Ceiling(subFs * 1.25f));
                    g.DrawString("Screenshot copied", titleFont, whiteBrush, new RectangleF(rightX, _pad, textW, titleH), sfLeft);
                    g.DrawString("Click to edit", subFont, subBrush, new RectangleF(rightX, _pad + titleH + 1, textW, subH), sfLeft);
                    g.DrawString("×", closeFont, closeBrush, _closeRect, sfCenter);

                    if (_totalHistory > 1)
                    {
                        using (var navFont = new Font("Segoe UI", navFs, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var dimBrush = new SolidBrush(Color.FromArgb(110, 110, 110)))
                        {
                            Brush prevB = (_historyIdx < _totalHistory - 1) ? (Brush)whiteBrush : dimBrush;
                            Brush nextB = (_historyIdx > 0) ? (Brush)whiteBrush : dimBrush;
                            g.DrawString("◀", navFont, prevB, _prevRect, sfCenter);
                            g.DrawString((_historyIdx + 1) + "/" + _totalHistory, navFont, whiteBrush, lblRect, sfCenter);
                            g.DrawString("▶", navFont, nextB, _nextRect, sfCenter);
                        }
                    }
                }

                ApplyLayeredBitmap(bmp);
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void ApplyLayeredBitmap(Bitmap bmp)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                oldBmp = Native.SelectObject(memDc, hBmp);
                var ptSrc = new Point(0, 0);
                var ptDst = Location;
                var size = new Size(bmp.Width, bmp.Height);
                var blend = new BLENDFUNCTION
                {
                    BlendOp = 0, // AC_SRC_OVER
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1 // AC_SRC_ALPHA
                };
                UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, 2); // ULW_ALPHA
            }
            finally
            {
                if (oldBmp != IntPtr.Zero) Native.SelectObject(memDc, oldBmp);
                if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public void ShowToast(Bitmap previewBmp, string imagePath)
        {
            if (!_isMirror && !string.IsNullOrEmpty(imagePath))
            {
                _recentPaths.RemoveAll(p => string.Equals(p, imagePath, StringComparison.OrdinalIgnoreCase));
                _recentPaths.Insert(0, imagePath);
                while (_recentPaths.Count > _maxRecentShots)
                    _recentPaths.RemoveAt(_recentPaths.Count - 1);
            }
            _historyIdx = 0;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = _isMirror
                ? new Point(wa.Left + 16, wa.Bottom - Height - 16)
                : new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

            DisplayShot(previewBmp, imagePath, _recentPaths.Count);

            if (!_isMirror && _mirrorToast != null && !_mirrorToast.IsDisposed)
                _mirrorToast.ShowToast(previewBmp, imagePath);
        }

        private void HideToast()
        {
            _hideTimer.Stop();
            if (Visible) Hide();
            if (_isMirror && _activeToast != null && !_activeToast.IsDisposed && _activeToast.Visible)
                _activeToast.HideToast();
            else if (!_isMirror && _mirrorToast != null && !_mirrorToast.IsDisposed && _mirrorToast.Visible)
                _mirrorToast.HideToast();
        }

        private void OpenFastEditor(string targetPath = null)
        {
            string path = string.IsNullOrEmpty(targetPath) ? _imagePath : targetPath;
            HideToast();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                try
                {
                    string dir = ScreenshotHelper.GetScreenshotsDir();
                    if (Directory.Exists(dir))
                    {
                        FileInfo latest = null;
                        foreach (var fi in new DirectoryInfo(dir).GetFiles("*.png"))
                        {
                            if (latest == null || fi.LastWriteTimeUtc > latest.LastWriteTimeUtc)
                                latest = fi;
                        }
                        if (latest != null) path = latest.FullName;
                    }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(path)) return;
            OpenEditorForPath(path);
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                    return key != null && key.GetValue("FastSnip") != null;
            }
            catch { return false; }
        }

        private static void SetStartupEnabled(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue("FastSnip", "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue("FastSnip", false);
                }
            }
            catch { }
        }

        private static Icon CreateCameraTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bodyBrush = new SolidBrush(Color.FromArgb(245, 245, 245)))
                using (var bodyPen = new Pen(Color.FromArgb(30, 30, 30), 1.6f))
                using (var path = new GraphicsPath())
                {
                    // Camera top bump (full-bleed)
                    path.AddRectangle(new RectangleF(8f, 1f, 16f, 6f));
                    g.FillPath(bodyBrush, path);
                    g.DrawPath(bodyPen, path);

                    // Camera main body (full-bleed)
                    var body = new RectangleF(0.5f, 5.5f, 31f, 25f);
                    g.FillRectangle(bodyBrush, body);
                    g.DrawRectangle(bodyPen, body.X, body.Y, body.Width, body.Height);
                }

                // Lens outer & inner
                using (var lensOuter = new SolidBrush(Color.FromArgb(0, 120, 212)))
                using (var lensInner = new SolidBrush(Color.FromArgb(22, 35, 54)))
                using (var glint = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                {
                    g.FillEllipse(lensOuter, 7.5f, 9.5f, 17f, 17f);
                    g.FillEllipse(lensInner, 11f, 13f, 10f, 10f);
                    g.FillEllipse(glint, 12.5f, 14.5f, 3.2f, 3.2f);
                }

                // Flash dot
                using (var flash = new SolidBrush(Color.FromArgb(255, 200, 40)))
                    g.FillEllipse(flash, 25f, 8f, 4f, 4f);

                IntPtr hIcon = bmp.GetHicon();
                return (Icon)Icon.FromHandle(hIcon).Clone();
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst, ref Size psize, IntPtr hdcSrc, ref Point pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hideTimer.Dispose();
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
                if (_customTrayIcon != null) _customTrayIcon.Dispose();
                if (_mirrorToast != null && !_mirrorToast.IsDisposed) _mirrorToast.Dispose();
                if (_previewPopup != null && !_previewPopup.IsDisposed) _previewPopup.Dispose();
                if (_currentThumb != null) _currentThumb.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class PreviewPopupForm : Form
    {
        private readonly PictureBox _pic;
        private readonly Label _counterLbl;
        private readonly Label _nameLbl;
        private readonly Label _closeBtn;
        private int _idx = -1;
        private string _currentPath;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        private static float GetDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    return Math.Max(1f, g.DpiX / 96f);
            }
            catch { return 1f; }
        }

        public PreviewPopupForm()
        {
            var cfg = SnipConfig.Load();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(24, 24, 24);
            Opacity = Math.Max(0.15, Math.Min(1.0, cfg.PreviewPopupOpacity));
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            float dpi = GetDpiScale();
            Size = new Size((int)Math.Round(cfg.PreviewPopupWidth * dpi), (int)Math.Round(cfg.PreviewPopupHeight * dpi));

            _counterLbl = new Label
            {
                Text = "1/1",
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleLeft,
                Cursor = Cursors.Hand
            };

            _nameLbl = new Label
            {
                Text = "",
                ForeColor = Color.FromArgb(210, 210, 210),
                BackColor = Color.Transparent,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Cursor = Cursors.Hand
            };

            _closeBtn = new Label
            {
                Text = "×",
                ForeColor = Color.FromArgb(190, 190, 190),
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _closeBtn.Click += (s, e) => HideImmediate();
            _closeBtn.MouseEnter += (s, e) => _closeBtn.ForeColor = Color.White;
            _closeBtn.MouseLeave += (s, e) => _closeBtn.ForeColor = Color.FromArgb(190, 190, 190);

            _pic = new PictureBox
            {
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(16, 16, 16),
                Cursor = Cursors.Hand
            };

            EventHandler openEd = (s, e) =>
            {
                string p = _currentPath;
                HideImmediate();
                if (!string.IsNullOrEmpty(p))
                    ToastForm.OpenEditorForPath(p);
            };
            _pic.Click += openEd;
            _counterLbl.Click += openEd;
            _nameLbl.Click += openEd;

            Controls.Add(_counterLbl);
            Controls.Add(_nameLbl);
            Controls.Add(_closeBtn);
            Controls.Add(_pic);
            ResumeLayout(false);

            Deactivate += (s, e) => HideImmediate();

            CreateHandle();
            int disableTransitions = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
        }

        private void ApplyFontAndLayout(SnipConfig cfg, int imgW, int imgH)
        {
            float dpi = GetDpiScale();
            int pad = Math.Max(4, (int)Math.Round(6 * dpi));
            int gap = Math.Max(4, (int)Math.Round(6 * dpi));
            float fontPx = Math.Max(9f, cfg.PreviewPopupFontSize * dpi);

            var oldCounterF = _counterLbl.Font;
            var oldNameF = _nameLbl.Font;
            var oldCloseF = _closeBtn.Font;
            _counterLbl.Font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
            _nameLbl.Font = new Font("Segoe UI", fontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            _closeBtn.Font = new Font("Segoe UI", fontPx * 1.15f, FontStyle.Bold, GraphicsUnit.Pixel);
            if (oldCounterF != null) oldCounterF.Dispose();
            if (oldNameF != null) oldNameF.Dispose();
            if (oldCloseF != null) oldCloseF.Dispose();

            int headerH = Math.Max(20, (int)Math.Ceiling(fontPx * 1.45f));
            int closeW = headerH;
            int counterW = TextRenderer.MeasureText(_counterLbl.Text, _counterLbl.Font, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(4 * dpi);

            int maxW = Math.Max((int)Math.Round(220 * dpi), (int)Math.Round(cfg.PreviewPopupWidth * dpi));
            int maxH = Math.Max((int)Math.Round(160 * dpi), (int)Math.Round(cfg.PreviewPopupHeight * dpi));
            int availW = Math.Max(100, maxW - pad * 2);
            int availH = Math.Max(80, maxH - (pad * 2 + headerH + gap));

            int picW = availW;
            int picH = availH;
            if (imgW > 0 && imgH > 0)
            {
                float fit = Math.Min((float)availW / imgW, (float)availH / imgH);
                fit = Math.Min(fit, 1.5f);
                picW = Math.Max(1, (int)Math.Round(imgW * fit));
                picH = Math.Max(1, (int)Math.Round(imgH * fit));
            }

            int minPopupW = Math.Max(counterW + closeW + (int)Math.Round(120 * dpi), (int)Math.Round(220 * dpi));
            int popupW = Math.Max(minPopupW, picW + pad * 2);
            int popupH = picH + pad * 2 + headerH + gap;

            Opacity = Math.Max(0.15, Math.Min(1.0, cfg.PreviewPopupOpacity));
            Size = new Size(popupW, popupH);

            _counterLbl.SetBounds(pad, pad, counterW, headerH);
            int nameX = pad + counterW + gap;
            int nameW = Math.Max(40, popupW - pad - closeW - gap - nameX);
            _nameLbl.SetBounds(nameX, pad, nameW, headerH);
            _closeBtn.SetBounds(popupW - pad - closeW, pad, closeW, headerH);
            _pic.SetBounds(pad, pad + headerH + gap, popupW - pad * 2, picH);
        }

        public void StepPreview(int delta)
        {
            List<string> paths = ToastForm.GetRecentPaths();
            if (paths.Count == 0) return;

            if (!Visible || _idx < 0)
            {
                _idx = 0;
            }
            else
            {
                _idx += delta;
                if (_idx < 0) _idx = 0;
                if (_idx >= paths.Count) _idx = paths.Count - 1;
            }

            var cfg = SnipConfig.Load();
            string path = paths[_idx];
            _currentPath = path;
            _counterLbl.Text = (_idx + 1) + "/" + paths.Count;
            _nameLbl.Text = Path.GetFileName(path);

            int imgW = 0, imgH = 0;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var src = new Bitmap(fs))
                {
                    imgW = src.Width;
                    imgH = src.Height;
                    var old = _pic.Image;
                    _pic.Image = new Bitmap(src);
                    if (old != null) old.Dispose();
                }
            }
            catch { }

            ApplyFontAndLayout(cfg, imgW, imgH);

            float dpi = GetDpiScale();
            int edgeMargin = Math.Max(8, (int)Math.Round(12 * dpi));
            Point cursor = Cursor.Position;
            Rectangle wa = Screen.FromPoint(cursor).WorkingArea;
            int targetX = cursor.X - (Width / 2);
            if (targetX + Width > wa.Right - edgeMargin) targetX = wa.Right - Width - edgeMargin;
            if (targetX < wa.Left + edgeMargin) targetX = wa.Left + edgeMargin;
            int targetY = wa.Bottom - Height - edgeMargin;
            Location = new Point(targetX, targetY);
            if (!Visible)
            {
                Native.ShowWindow(Handle, 5); // SW_SHOW: 0ms instant show + focus so Deactivate fires on out-focus
                Visible = true;
                Native.SetForegroundWindow(Handle);
            }
        }

        public void HideImmediate()
        {
            _idx = -1;
            if (Visible)
            {
                Native.ShowWindow(Handle, 0); // SW_HIDE: 0ms instant hide
                Visible = false;
            }
            if (_pic.Image != null)
            {
                var old = _pic.Image;
                _pic.Image = null;
                old.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(76, 76, 76), 1f))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _pic.Image != null)
            {
                _pic.Image.Dispose();
                _pic.Image = null;
            }
            base.Dispose(disposing);
        }
    }
}
