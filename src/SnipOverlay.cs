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
    sealed class SnipOverlay : Form
    {
        private IntPtr _hdcMem;
        private IntPtr _hbmp;
        private IntPtr _hOldBmp;
        private IntPtr _hdcDim;
        private IntPtr _hbmpDim;
        private IntPtr _hOldDim;
        private IntPtr _hdcBack;
        private IntPtr _hbmpBack;
        private IntPtr _hOldBack;
        private Rectangle _allocBounds;

        private bool _dragging;
        private Point _startPt;
        private Point _currPt;
        private bool _rightDragging;
        private Point _rightStartPt;
        private Point _rightCurrPt;
        private int _rightDragMinPx = 60;
        private bool _rightHoldTriggered;
        private readonly System.Windows.Forms.Timer _rightHoldTimer = new System.Windows.Forms.Timer();

        private readonly SolidBrush _dimBrush;
        private readonly Pen _borderPen = new Pen(Color.White, 1.5f);
        private readonly Pen _snapPen = new Pen(Color.FromArgb(0, 174, 255), 2.0f);
        private readonly SolidBrush _hoverTintBrush;
        private readonly SolidBrush _badgeBg = new SolidBrush(Color.FromArgb(180, 20, 20, 20));
        private readonly Font _badgeFont = new Font("Segoe UI", 9f, FontStyle.Regular);
        private readonly ToastForm _toast = new ToastForm();

        private Bitmap _pendingCrop;
        private string _pendingPath;
        private readonly object _pendingLock = new object();
        private uint _fgPid;
        private string _fgTitle;
        private bool _scrollMode;
        private readonly List<Rectangle> _snapRects = new List<Rectangle>();
        private Rectangle _hoverSnapRect = Rectangle.Empty;

        public SnipOverlay()
        {
            SnipConfig cfg = SnipConfig.Load();
            _rightHoldTimer.Interval = cfg.ScrollHoldRClickMs;
            _rightHoldTimer.Tick += (s, e) =>
            {
                _rightHoldTimer.Stop();
                if (_rightDragging && Visible)
                {
                    _scrollMode = !_scrollMode;
                    _rightHoldTriggered = true;
                    Invalidate();
                }
            };
            _dimBrush = new SolidBrush(Color.FromArgb(cfg.DimOverlayAlpha, 0, 0, 0));
            _hoverTintBrush = new SolidBrush(Color.FromArgb(cfg.SnapOverlayAlpha, cfg.SnapOverlayColor));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            Visible = false;

            CreateHandle();
            int disableTransitions = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));

            Rectangle vs = SystemInformation.VirtualScreen;
            Bounds = vs;
            EnsureCaptureBuffer(vs);
            WarmUpCapture();
        }

        private void EnsureCaptureBuffer(Rectangle bounds)
        {
            if (_hdcMem != IntPtr.Zero && _allocBounds == bounds) return;

            ReleaseCaptureBuffer();
            IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
            try
            {
                _hdcMem = Native.CreateCompatibleDC(hdcScreen);
                _hbmp = Native.CreateCompatibleBitmap(hdcScreen, bounds.Width, bounds.Height);
                _hOldBmp = Native.SelectObject(_hdcMem, _hbmp);

                _hdcDim = Native.CreateCompatibleDC(hdcScreen);
                _hbmpDim = Native.CreateCompatibleBitmap(hdcScreen, bounds.Width, bounds.Height);
                _hOldDim = Native.SelectObject(_hdcDim, _hbmpDim);

                _hdcBack = Native.CreateCompatibleDC(hdcScreen);
                _hbmpBack = Native.CreateCompatibleBitmap(hdcScreen, bounds.Width, bounds.Height);
                _hOldBack = Native.SelectObject(_hdcBack, _hbmpBack);

                _allocBounds = bounds;
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        private void ReleaseCaptureBuffer()
        {
            if (_hdcMem != IntPtr.Zero)
            {
                if (_hOldBmp != IntPtr.Zero) { Native.SelectObject(_hdcMem, _hOldBmp); _hOldBmp = IntPtr.Zero; }
                if (_hbmp != IntPtr.Zero) { Native.DeleteObject(_hbmp); _hbmp = IntPtr.Zero; }
                Native.DeleteDC(_hdcMem);
                _hdcMem = IntPtr.Zero;
            }
            if (_hdcDim != IntPtr.Zero)
            {
                if (_hOldDim != IntPtr.Zero) { Native.SelectObject(_hdcDim, _hOldDim); _hOldDim = IntPtr.Zero; }
                if (_hbmpDim != IntPtr.Zero) { Native.DeleteObject(_hbmpDim); _hbmpDim = IntPtr.Zero; }
                Native.DeleteDC(_hdcDim);
                _hdcDim = IntPtr.Zero;
            }
            if (_hdcBack != IntPtr.Zero)
            {
                if (_hOldBack != IntPtr.Zero) { Native.SelectObject(_hdcBack, _hOldBack); _hOldBack = IntPtr.Zero; }
                if (_hbmpBack != IntPtr.Zero) { Native.DeleteObject(_hbmpBack); _hbmpBack = IntPtr.Zero; }
                Native.DeleteDC(_hdcBack);
                _hdcBack = IntPtr.Zero;
            }
        }

        private void WarmUpCapture()
        {
            if (_hdcMem == IntPtr.Zero) return;
            IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
            try
            {
                Native.BitBlt(_hdcMem, 0, 0, _allocBounds.Width, _allocBounds.Height,
                    hdcScreen, _allocBounds.Left, _allocBounds.Top, Native.SRCCOPY);
                Native.BitBlt(_hdcDim, 0, 0, _allocBounds.Width, _allocBounds.Height,
                    _hdcMem, 0, 0, Native.SRCCOPY);
                Native.BitBlt(_hdcBack, 0, 0, _allocBounds.Width, _allocBounds.Height,
                    _hdcDim, 0, 0, Native.SRCCOPY);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_APP_SNIP)
            {
                BeginSnip();
                return;
            }
            if (m.Msg == Native.WM_APP_TOAST)
            {
                Bitmap cropToShow = null;
                string pathToShow = null;
                lock (_pendingLock)
                {
                    cropToShow = _pendingCrop;
                    pathToShow = _pendingPath;
                    _pendingCrop = null;
                }
                if (cropToShow != null)
                {
                    _toast.ShowToast(cropToShow, pathToShow);
                    cropToShow.Dispose();
                }
                return;
            }
            if (m.Msg == Native.WM_APP_EDIT_CLIP)
            {
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        using (Image img = Clipboard.GetImage())
                        {
                            if (img != null)
                            {
                                string path = Path.Combine(
                                    ScreenshotHelper.GetScreenshotsDir(),
                                    "Clipboard_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + ".png");
                                using (var bmp = new Bitmap(img))
                                {
                                    var ed = new EditorForm(path, bmp);
                                    ed.Show();
                                    ed.Activate();
                                }
                            }
                        }
                    }
                }
                catch { }
                return;
            }
            base.WndProc(ref m);
        }

        public void BeginSnip()
        {
            if (Visible) return;
            ToastForm.HideAllPopups();
            _rightHoldTriggered = false;
            _rightHoldTimer.Stop();

            try
            {
                _fgPid = 0;
                _fgTitle = "";
                IntPtr fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != Handle)
                {
                    Native.GetWindowThreadProcessId(fg, out _fgPid);
                    var sb = new System.Text.StringBuilder(128);
                    if (Native.GetWindowText(fg, sb, sb.Capacity) > 0)
                        _fgTitle = sb.ToString();
                }

                Rectangle vs = SystemInformation.VirtualScreen;
                BuildSnapRects(vs);
                _hoverSnapRect = Rectangle.Empty;
                EnsureCaptureBuffer(vs);

                IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
                try
                {
                    Native.BitBlt(_hdcMem, 0, 0, vs.Width, vs.Height, hdcScreen, vs.Left, vs.Top, Native.SRCCOPY);
                }
                finally
                {
                    Native.ReleaseDC(IntPtr.Zero, hdcScreen);
                }

                Native.BitBlt(_hdcDim, 0, 0, vs.Width, vs.Height, _hdcMem, 0, 0, Native.SRCCOPY);
                using (Graphics dg = Graphics.FromHdc(_hdcDim))
                    dg.FillRectangle(_dimBrush, 0, 0, vs.Width, vs.Height);

                _dragging = false;
                _scrollMode = false;
                _startPt = Point.Empty;
                _currPt = Point.Empty;

                if (Bounds != vs) Bounds = vs;
                Native.ShowWindow(Handle, Native.SW_SHOW);
                Visible = true;
                Native.SetForegroundWindow(Handle);
                Invalidate();
                Update();
            }
            catch
            {
                EndSnip();
            }
        }

        private void BuildSnapRects(Rectangle vs)
        {
            _snapRects.Clear();
            var occluders = new List<Rectangle>();
            IntPtr self = Handle;
            Native.EnumWindows((hWnd, lParam) =>
            {
                if (hWnd == self || !Native.IsWindowVisible(hWnd) || Native.IsIconic(hWnd)) return true;
                int exStyle = Native.GetWindowLong(hWnd, Native.GWL_EXSTYLE);
                if ((exStyle & Native.WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked = 0;
                if (Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;
                DM_RECT r;
                if (Native.DwmGetWindowAttribute(hWnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(DM_RECT))) == 0)
                {
                    var rect = new Rectangle(r.left - vs.Left, r.top - vs.Top, r.right - r.left, r.bottom - r.top);
                    rect.Intersect(new Rectangle(0, 0, vs.Width, vs.Height));
                    if (rect.Width >= 24 && rect.Height >= 24)
                    {
                        bool occluded = false;
                        foreach (Rectangle occ in occluders)
                        {
                            if (occ.IntersectsWith(rect))
                            {
                                occluded = true;
                                break;
                            }
                        }
                        if (!occluded)
                            _snapRects.Add(rect);
                        occluders.Add(rect);
                    }
                }
                return true;
            }, IntPtr.Zero);
        }

        private void EndSnip()
        {
            _dragging = false;
            _rightDragging = false;
            _rightHoldTimer.Stop();
            _scrollMode = false;
            if (Visible) Hide();
        }

        private static void TriggerWinShiftKey(Keys key)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(40);
                Native.keybd_event((byte)Native.VK_LWIN, 0, 0, UIntPtr.Zero);
                Native.keybd_event((byte)Native.VK_LSHIFT, 0, 0, UIntPtr.Zero);
                Native.keybd_event((byte)key, 0, 0, UIntPtr.Zero);
                Native.keybd_event((byte)key, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event((byte)Native.VK_LSHIFT, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event((byte)Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
            });
        }

        private static bool IsRecordDirection(int dx, int dy)
        {
            return dy < 0 && Math.Abs(dy) >= Math.Abs(dx);
        }

        private Rectangle GetSelectionRect()
        {
            int x = Math.Min(_startPt.X, _currPt.X);
            int y = Math.Min(_startPt.Y, _currPt.Y);
            int w = Math.Abs(_currPt.X - _startPt.X);
            int h = Math.Abs(_currPt.Y - _startPt.Y);
            return new Rectangle(x, y, w, h);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                EndSnip();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.S || e.KeyCode == Keys.ShiftKey)
            {
                _scrollMode = !_scrollMode;
                Invalidate();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.T)
            {
                EndSnip();
                TriggerWinShiftKey(Keys.T);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.R)
            {
                EndSnip();
                TriggerWinShiftKey(Keys.R);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                SnipConfig cfg = SnipConfig.Load();
                _rightDragging = true;
                _rightStartPt = e.Location;
                _rightCurrPt = e.Location;
                _rightDragMinPx = cfg.RightDragGestureMinPx;
                _rightHoldTriggered = false;
                _rightHoldTimer.Interval = cfg.ScrollHoldRClickMs;
                _rightHoldTimer.Start();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _startPt = e.Location;
                _currPt = e.Location;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_rightDragging)
            {
                _rightCurrPt = e.Location;
                int rdx = e.X - _rightStartPt.X;
                int rdy = e.Y - _rightStartPt.Y;
                float scale = DeviceDpi / 96f;
                int holdCancelPx = Math.Max(18, (int)Math.Round((_rightDragMinPx / 3.0f) * scale));
                if (rdx * rdx + rdy * rdy >= holdCancelPx * holdCancelPx)
                {
                    _rightHoldTimer.Stop();
                    Invalidate();
                }
            }
            if (_dragging)
            {
                _currPt = e.Location;
                Invalidate();
            }
            else
            {
                Rectangle found = Rectangle.Empty;
                foreach (Rectangle r in _snapRects)
                {
                    if (r.Contains(e.Location))
                    {
                        found = r;
                        break;
                    }
                }
                if (found != _hoverSnapRect)
                {
                    _hoverSnapRect = found;
                    Invalidate();
                }
            }
            base.OnMouseMove(e);
        }

        internal static Rectangle ResolveSingleLeftClickRect(Point clickPt, Rectangle hoverSnapRect, List<Rectangle> snapRects, Rectangle overlayBounds, Rectangle allocBounds, SnipConfig cfg)
        {
            if (hoverSnapRect.Width >= 8 && hoverSnapRect.Height >= 8)
                return hoverSnapRect;

            if (snapRects != null)
            {
                foreach (Rectangle r in snapRects)
                {
                    if (r.Contains(clickPt) && r.Width >= 8 && r.Height >= 8)
                        return r;
                }
            }

            string action = (cfg != null && !string.IsNullOrEmpty(cfg.LeftClickEmptyAction))
                ? cfg.LeftClickEmptyAction.Trim()
                : "FullScreen";

            if (string.Equals(action, "Cancel", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(action, "None", StringComparison.OrdinalIgnoreCase))
            {
                return Rectangle.Empty;
            }

            if (string.Equals(action, "AllScreens", StringComparison.OrdinalIgnoreCase))
            {
                return new Rectangle(0, 0, allocBounds.Width, allocBounds.Height);
            }

            Point screenPt = new Point(overlayBounds.X + clickPt.X, overlayBounds.Y + clickPt.Y);
            Rectangle mon = Screen.FromPoint(screenPt).Bounds;
            return new Rectangle(mon.X - overlayBounds.X, mon.Y - overlayBounds.Y, mon.Width, mon.Height);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && _rightDragging)
            {
                _rightDragging = false;
                _rightHoldTimer.Stop();
                if (_rightHoldTriggered)
                {
                    _rightHoldTriggered = false;
                    return;
                }
                int dx = e.X - _rightStartPt.X;
                int dy = e.Y - _rightStartPt.Y;
                float scale = DeviceDpi / 96f;
                int minPx = Math.Max(24, (int)Math.Round(_rightDragMinPx * scale));
                EndSnip();
                if (dx * dx + dy * dy >= minPx * minPx)
                {
                    Keys key = IsRecordDirection(dx, dy) ? Keys.R : Keys.T;
                    TriggerWinShiftKey(key);
                }
                return;
            }
            if (e.Button == MouseButtons.Left && _dragging)
            {
                _currPt = e.Location;
                Rectangle rect = GetSelectionRect();
                if (rect.Width < 4 && rect.Height < 4)
                {
                    SnipConfig cfg = SnipConfig.Load();
                    rect = ResolveSingleLeftClickRect(e.Location, _hoverSnapRect, _snapRects, Bounds, _allocBounds, cfg);
                }
                rect.Intersect(new Rectangle(0, 0, _allocBounds.Width, _allocBounds.Height));

                bool doScroll = _scrollMode || (Control.ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
                IntPtr hwnd = Handle;
                uint capPid = _fgPid;
                string capTitle = _fgTitle;

                if (doScroll && rect.Width >= 16 && rect.Height >= 16)
                {
                    var screenRect = new Rectangle(Bounds.X + rect.X, Bounds.Y + rect.Y, rect.Width, rect.Height);
                    EndSnip();
                    ScrollCaptureController.Start(screenRect, bmp =>
                    {
                        if (bmp != null)
                            FinalizeCapturedBitmap(bmp, hwnd, capPid, capTitle);
                    });
                    return;
                }

                Bitmap savedCopy = null;

                if (rect.Width >= 4 && rect.Height >= 4 && _hdcMem != IntPtr.Zero)
                {
                    try
                    {
                        var crop = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
                        using (Graphics cg = Graphics.FromImage(crop))
                        {
                            IntPtr hdcDst = cg.GetHdc();
                            try
                            {
                                Native.BitBlt(hdcDst, 0, 0, rect.Width, rect.Height,
                                    _hdcMem, rect.X, rect.Y, Native.SRCCOPY);
                            }
                            finally
                            {
                                cg.ReleaseHdc(hdcDst);
                            }
                        }
                        savedCopy = crop;
                    }
                    catch { }
                }

                EndSnip();

                if (savedCopy != null)
                {
                    var t = new Thread(() => FinalizeCapturedBitmap(savedCopy, hwnd, capPid, capTitle));
                    t.IsBackground = true;
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start();
                }
            }
            base.OnMouseUp(e);
        }

        private void FinalizeCapturedBitmap(Bitmap savedCopy, IntPtr hwnd, uint capPid, string capTitle)
        {
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    try
                    {
                        Clipboard.SetImage(savedCopy);
                        break;
                    }
                    catch (ExternalException)
                    {
                        Thread.Sleep(10);
                    }
                }

                if (ScreenshotHelper.IsSolidOrTiny(savedCopy))
                {
                    savedCopy.Dispose();
                    return;
                }

                string dir = ScreenshotHelper.GetScreenshotsDir();
                string prePath = BuildUniqueSmartPath(dir, capPid, capTitle);
                lock (_pendingLock)
                {
                    if (_pendingCrop != null) _pendingCrop.Dispose();
                    _pendingCrop = new Bitmap(savedCopy);
                    _pendingPath = prePath;
                }
                Native.PostMessage(hwnd, Native.WM_APP_TOAST, IntPtr.Zero, IntPtr.Zero);

                byte[] pngBytes;
                using (var ms = new MemoryStream())
                {
                    savedCopy.Save(ms, ImageFormat.Png);
                    pngBytes = ms.ToArray();
                }
                savedCopy.Dispose();

                string sha = ScreenshotHelper.ComputeSha256(pngBytes);
                string dup = ScreenshotHelper.FindRecentDuplicate(dir, sha);
                string filePath = dup ?? prePath;
                if (dup == null)
                    File.WriteAllBytes(filePath, pngBytes);
            }
            catch
            {
                savedCopy.Dispose();
            }
        }

        private static string SanitizePart(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder(raw.Length);
            bool lastSpace = false;
            foreach (char ch in raw.Trim())
            {
                if (Array.IndexOf(invalid, ch) >= 0 || char.IsControl(ch)) continue;
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastSpace) { sb.Append(' '); lastSpace = true; }
                }
                else
                {
                    sb.Append(ch);
                    lastSpace = false;
                }
            }
            string s = sb.ToString().Trim().Trim('.');
            if (s.Length > maxLen) s = s.Substring(0, maxLen).Trim();
            return s;
        }

        private static string BuildUniqueSmartPath(string dir, uint pid, string rawTitle)
        {
            string app = "Desktop";
            if (pid != 0)
            {
                try
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        if (!string.IsNullOrWhiteSpace(p.ProcessName))
                            app = SanitizePart(p.ProcessName, 24);
                    }
                }
                catch { }
            }
            string title = SanitizePart(rawTitle, 45);
            if (app.Equals("explorer", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(title))
                app = "Desktop";

            DateTime now = DateTime.Now;
            string pattern = SnipConfig.Load().FileNamePattern;
            string name = pattern
                .Replace("{date}", now.ToString("yyyy-MM-dd"))
                .Replace("{time}", now.ToString("HHmmss"))
                .Replace("{app}", app)
                .Replace("{title}", title);

            name = SanitizePart(name, 120).Trim('_', '-', ' ');
            while (name.Contains("__")) name = name.Replace("__", "_");
            if (string.IsNullOrEmpty(name))
                name = "Screenshot_" + now.ToString("yyyy-MM-dd_HHmmss");

            string category = ScreenshotHelper.ResolveCategory(app, rawTitle);
            string targetDir = Path.Combine(dir, category);
            Directory.CreateDirectory(targetDir);

            string full = Path.Combine(targetDir, name + ".png");
            int idx = 2;
            while (File.Exists(full) && idx < 100)
            {
                full = Path.Combine(targetDir, name + "_" + idx + ".png");
                idx++;
            }
            return full;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_hdcDim == IntPtr.Zero || _hdcBack == IntPtr.Zero) return;

            int fullW = Width;
            int fullH = Height;

            Native.BitBlt(_hdcBack, 0, 0, fullW, fullH, _hdcDim, 0, 0, Native.SRCCOPY);

            if (_dragging)
            {
                Rectangle sel = GetSelectionRect();
                if (sel.Width > 0 && sel.Height > 0)
                {
                    Native.BitBlt(_hdcBack, sel.X, sel.Y, sel.Width, sel.Height, _hdcMem, sel.X, sel.Y, Native.SRCCOPY);
                    using (Graphics bg = Graphics.FromHdc(_hdcBack))
                    {
                        bool scrollActive = _scrollMode || (Control.ModifierKeys & Keys.Control) != 0;
                        bg.DrawRectangle(scrollActive ? _snapPen : _borderPen, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);
                        string dimText = sel.Width + " × " + sel.Height + (scrollActive ? "  [SCROLL]" : "");
                        SizeF textSz = bg.MeasureString(dimText, _badgeFont);
                        float bx = sel.X;
                        float by = sel.Y - textSz.Height - 6;
                        if (by < 2) by = sel.Y + 4;
                        bg.FillRectangle(_badgeBg, bx, by, textSz.Width + 8, textSz.Height + 2);
                        bg.DrawString(dimText, _badgeFont, Brushes.White, bx + 4, by + 1);
                    }
                }
            }
            else if (_hoverSnapRect.Width > 0 && _hoverSnapRect.Height > 0)
            {
                Native.BitBlt(_hdcBack, _hoverSnapRect.X, _hoverSnapRect.Y, _hoverSnapRect.Width, _hoverSnapRect.Height,
                    _hdcMem, _hoverSnapRect.X, _hoverSnapRect.Y, Native.SRCCOPY);
                using (Graphics bg = Graphics.FromHdc(_hdcBack))
                {
                    bg.FillRectangle(_hoverTintBrush, _hoverSnapRect);
                    bg.DrawRectangle(_snapPen, _hoverSnapRect.X + 1, _hoverSnapRect.Y + 1, _hoverSnapRect.Width - 2, _hoverSnapRect.Height - 2);
                }
            }

            if (_scrollMode && !_dragging)
            {
                using (Graphics bg = Graphics.FromHdc(_hdcBack))
                {
                    string hint = "SCROLL MODE (S / Shift / Hold RClick) — Drag any scrollable area";
                    SizeF sz = bg.MeasureString(hint, _badgeFont);
                    float hx = (fullW - sz.Width - 16) / 2f;
                    bg.FillRectangle(_badgeBg, hx, 12, sz.Width + 16, sz.Height + 6);
                    bg.DrawString(hint, _badgeFont, Brushes.DeepSkyBlue, hx + 8, 15);
                }
            }

            if (_rightDragging && !_dragging && !_rightHoldTriggered)
            {
                int dx = _rightCurrPt.X - _rightStartPt.X;
                int dy = _rightCurrPt.Y - _rightStartPt.Y;
                float scale = DeviceDpi / 96f;
                int minPx = Math.Max(24, (int)Math.Round(_rightDragMinPx * scale));
                int showPx = Math.Max(18, (int)Math.Round((_rightDragMinPx / 3.0f) * scale));
                int distSq = dx * dx + dy * dy;
                if (distSq >= showPx * showPx)
                {
                    bool ready = distSq >= minPx * minPx;
                    bool isRec = IsRecordDirection(dx, dy);
                    string label = !ready
                        ? "Keep dragging... (Release = Cancel)"
                        : (isRec ? "▲ Win+Shift+R (Record)" : "▼ Win+Shift+T (OCR)");
                    Brush textBrush = !ready ? Brushes.LightGray : (isRec ? Brushes.OrangeRed : Brushes.DeepSkyBlue);
                    Color lineColor = !ready ? Color.Gray : (isRec ? Color.OrangeRed : Color.DeepSkyBlue);

                    using (Graphics bg = Graphics.FromHdc(_hdcBack))
                    using (var pen = new Pen(lineColor, Math.Max(1.5f, 2f * scale)))
                    {
                        bg.DrawLine(pen, _rightStartPt, _rightCurrPt);
                        SizeF sz = bg.MeasureString(label, _badgeFont);
                        float pad = 8f * scale;
                        float bx = _rightCurrPt.X + 14f * scale;
                        float by = _rightCurrPt.Y - sz.Height * 0.5f - pad * 0.5f;
                        if (bx + sz.Width + pad * 2 > fullW - 4) bx = _rightCurrPt.X - sz.Width - pad * 2 - 14f * scale;
                        if (by < 4) by = 4;
                        if (by + sz.Height + pad > fullH - 4) by = fullH - sz.Height - pad - 4;
                        bg.FillRectangle(_badgeBg, bx, by, sz.Width + pad * 2, sz.Height + pad);
                        bg.DrawString(label, _badgeFont, textBrush, bx + pad, by + pad * 0.5f);
                    }
                }
            }

            IntPtr hdcWin = e.Graphics.GetHdc();
            try
            {
                Native.BitBlt(hdcWin, 0, 0, fullW, fullH, _hdcBack, 0, 0, Native.SRCCOPY);
            }
            finally
            {
                e.Graphics.ReleaseHdc(hdcWin);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseCaptureBuffer();
                _dimBrush.Dispose();
                _borderPen.Dispose();
                _snapPen.Dispose();
                _hoverTintBrush.Dispose();
                _badgeBg.Dispose();
                _badgeFont.Dispose();
                _toast.Dispose();
                if (_pendingCrop != null) _pendingCrop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
