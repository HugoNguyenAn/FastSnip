using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FastSnip
{
    sealed class ScrollHudForm : Form
    {
        private readonly Rectangle _targetRect;
        private string _text = "Scrolling...  |  L: Stop  |  R: Save  |  2xR: Cancel";
        private readonly Font _font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private readonly SolidBrush _bgBrush = new SolidBrush(Color.FromArgb(230, 22, 22, 26));
        private readonly Pen _activeBorderPen = new Pen(Color.FromArgb(0, 174, 255), 1.5f);
        private readonly Pen _pausedBorderPen = new Pen(Color.FromArgb(255, 180, 40), 1.5f);
        private bool _isPaused;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public ScrollHudForm(Rectangle targetRect)
        {
            _targetRect = targetRect;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            RepositionToFit();
        }

        private void RepositionToFit()
        {
            float scale = DeviceDpi / 96f;
            int padX = (int)Math.Round(24 * scale);
            int minW = (int)Math.Round(280 * scale);
            int h = (int)Math.Round(30 * scale);
            int margin = (int)Math.Round(8 * scale);

            Size measured = TextRenderer.MeasureText(_text, _font);
            int w = Math.Max(minW, measured.Width + padX);

            Rectangle vs = SystemInformation.VirtualScreen;
            int x = _targetRect.Left + (_targetRect.Width - w) / 2;
            if (x < vs.Left + margin) x = vs.Left + margin;
            if (x + w > vs.Right - margin) x = vs.Right - w - margin;

            int y = _targetRect.Top - h - margin;
            if (y < vs.Top + margin)
            {
                y = _targetRect.Bottom + margin;
                if (y + h > vs.Bottom - margin)
                    y = vs.Top + margin;
            }

            SetBounds(x, y, w, h);
        }

        public void UpdateStatus(int frames, int totalHeight, string stateLabel, bool isPaused)
        {
            _isPaused = isPaused;
            if (isPaused)
                _text = stateLabel + ": " + frames + "f (" + totalHeight + "px)  |  L(in): Resume  |  R(in): Save  |  2xR(any): Cancel";
            else
                _text = stateLabel + ": " + frames + "f (" + totalHeight + "px)  |  L(in): Stop  |  R(in): Save  |  2xR(any): Cancel";

            RepositionToFit();
            if (IsHandleCreated && !IsDisposed)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.FillRectangle(_bgBrush, 0, 0, Width, Height);
            Pen pen = _isPaused ? _pausedBorderPen : _activeBorderPen;
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            int pad = (int)Math.Round(6 * (DeviceDpi / 96f));
            TextRenderer.DrawText(e.Graphics, _text, _font, new Rectangle(pad, 0, Width - pad * 2, Height),
                Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font.Dispose();
                _bgBrush.Dispose();
                _activeBorderPen.Dispose();
                _pausedBorderPen.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    static class ScrollCaptureController
    {
        private sealed class ScrollSessionState
        {
            public volatile bool LeftClickRequested;
            public volatile bool SaveRequested;
            public volatile bool CancelRequested;
            public volatile bool PendingSaveInside;
            public int PendingSaveTick;
            public int LastRightClickTick;
            public bool HasLastRightClick;
            public bool SwallowNextLeftUp;
            public bool SwallowNextRightUp;
            public readonly int DoubleClickMs;
            public readonly int Left;
            public readonly int Top;
            public readonly int Right;
            public readonly int Bottom;

            public ScrollSessionState(Rectangle rect, int doubleClickMs)
            {
                Left = rect.Left;
                Top = rect.Top;
                Right = rect.Right;
                Bottom = rect.Bottom;
                DoubleClickMs = doubleClickMs;
            }

            public bool IsInside(int x, int y)
            {
                return x >= Left && x < Right && y >= Top && y < Bottom;
            }

            public void CheckPendingRightClick()
            {
                if (PendingSaveInside && unchecked(Environment.TickCount - PendingSaveTick) > DoubleClickMs)
                {
                    PendingSaveInside = false;
                    SaveRequested = true;
                }
            }

            public void CheckKeyboard()
            {
                if ((Native.GetAsyncKeyState(Native.VK_ESCAPE) & 0x8000) != 0)
                {
                    PendingSaveInside = false;
                    CancelRequested = true;
                }
                else if ((Native.GetAsyncKeyState(Native.VK_SPACE) & 0x8000) != 0 ||
                         (Native.GetAsyncKeyState(Native.VK_RETURN) & 0x8000) != 0)
                {
                    PendingSaveInside = false;
                    SaveRequested = true;
                }
            }

            public bool HasPendingAction()
            {
                return LeftClickRequested || SaveRequested || CancelRequested || PendingSaveInside;
            }
        }

        public static void Start(Rectangle screenRect, Action<Bitmap> onComplete)
        {
            var t = new Thread(() =>
            {
                ScrollHudForm hud = null;
                Bitmap finalBmp = null;
                bool shouldSave = false;
                Thread hookThread = null;
                uint hookThreadId = 0;
                var hookReady = new ManualResetEventSlim(false);
                SnipConfig cfg = SnipConfig.Load();
                var state = new ScrollSessionState(screenRect, cfg.ScrollDoubleRightClickMs);

                try
                {
                    hud = new ScrollHudForm(screenRect);
                    hud.Show();
                    Native.ShowWindow(hud.Handle, Native.SW_SHOWNOACTIVATE);
                    Application.DoEvents();

                    // Place cursor inside scrollable area only if outside it
                    int cx = screenRect.Left + screenRect.Width / 2;
                    int cy = screenRect.Top + screenRect.Height / 2;
                    if (!screenRect.Contains(Cursor.Position))
                        Native.SetCursorPos(cx, cy);
                    Thread.Sleep(60);

                    // Dedicated ultra-lightweight message-pump thread for WH_MOUSE_LL so Windows never lags
                    hookThread = new Thread(() =>
                    {
                        hookThreadId = Native.GetCurrentThreadId();
                        IntPtr mouseHookId = IntPtr.Zero;
                        Native.LowLevelMouseProc mouseProc = (nCode, wParam, lParam) =>
                        {
                            if (nCode >= 0)
                            {
                                int msg = wParam.ToInt32();
                                if (msg == Native.WM_LBUTTONDOWN)
                                {
                                    int x = Marshal.ReadInt32(lParam, 0);
                                    int y = Marshal.ReadInt32(lParam, 4);
                                    if (state.IsInside(x, y))
                                    {
                                        state.SwallowNextLeftUp = true;
                                        state.LeftClickRequested = true;
                                        return (IntPtr)1;
                                    }
                                    return Native.CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                                }
                                if (msg == Native.WM_LBUTTONUP)
                                {
                                    if (state.SwallowNextLeftUp)
                                    {
                                        state.SwallowNextLeftUp = false;
                                        return (IntPtr)1;
                                    }
                                    return Native.CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                                }
                                if (msg == Native.WM_RBUTTONDOWN)
                                {
                                    int x = Marshal.ReadInt32(lParam, 0);
                                    int y = Marshal.ReadInt32(lParam, 4);
                                    bool inside = state.IsInside(x, y);
                                    int now = Environment.TickCount;

                                    if (state.HasLastRightClick && unchecked(now - state.LastRightClickTick) <= state.DoubleClickMs)
                                    {
                                        // Double right-click ANYWHERE -> Cancel (= Esc)
                                        state.HasLastRightClick = false;
                                        state.PendingSaveInside = false;
                                        state.CancelRequested = true;
                                        state.SwallowNextRightUp = true;
                                        return (IntPtr)1;
                                    }

                                    state.HasLastRightClick = true;
                                    state.LastRightClickTick = now;

                                    if (inside)
                                    {
                                        // Right-click INSIDE capture rect -> Save (after double-click window)
                                        state.PendingSaveTick = now;
                                        state.PendingSaveInside = true;
                                        state.SwallowNextRightUp = true;
                                        return (IntPtr)1;
                                    }

                                    // Single right-click OUTSIDE capture rect -> pass through to Windows normally
                                    return Native.CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                                }
                                if (msg == Native.WM_RBUTTONUP)
                                {
                                    if (state.SwallowNextRightUp)
                                    {
                                        state.SwallowNextRightUp = false;
                                        return (IntPtr)1;
                                    }
                                    return Native.CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                                }
                            }
                            return Native.CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                        };

                        try
                        {
                            using (Process curProcess = Process.GetCurrentProcess())
                            using (ProcessModule curModule = curProcess.MainModule)
                            {
                                IntPtr hMod = Native.GetModuleHandle(curModule.ModuleName);
                                mouseHookId = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, hMod, 0);
                            }
                            hookReady.Set();
                            Application.Run();
                        }
                        finally
                        {
                            if (mouseHookId != IntPtr.Zero)
                            {
                                try { Native.UnhookWindowsHookEx(mouseHookId); }
                                catch { }
                            }
                            GC.KeepAlive(mouseProc);
                            hookReady.Set();
                        }
                    });
                    hookThread.IsBackground = true;
                    hookThread.Name = "FastSnipScrollMouseHook";
                    hookThread.Start();
                    hookReady.Wait(500);

                    int wheelDelta = -Math.Abs(cfg.ScrollStepDelta);
                    int delayMs = cfg.ScrollDelayMs;
                    int maxFrames = cfg.ScrollMaxFrames;
                    int maxTotalHeight = cfg.ScrollMaxTotalHeight;
                    int stallLimit = cfg.ScrollStallLimit;

                    using (var stitcher = new ScrollStitcher(screenRect.Width, screenRect.Height, maxTotalHeight))
                    {
                        using (Bitmap first = CaptureRect(screenRect))
                        {
                            stitcher.TryAppend(first);
                        }
                        hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, "Scroll", false);
                        Application.DoEvents();

                        int stallCount = 0;
                        int step = 0;
                        bool paused = false;
                        string pauseReason = "Paused";

                        while (true)
                        {
                            state.CheckKeyboard();
                            state.CheckPendingRightClick();

                            if (state.CancelRequested)
                            {
                                shouldSave = false;
                                break;
                            }
                            if (state.SaveRequested)
                            {
                                shouldSave = true;
                                break;
                            }

                            if (state.LeftClickRequested)
                            {
                                state.LeftClickRequested = false;
                                if (!paused)
                                {
                                    paused = true;
                                    pauseReason = "Paused";
                                    hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, pauseReason, true);
                                    Application.DoEvents();
                                }
                                else if (step < maxFrames && stitcher.TotalHeight < maxTotalHeight)
                                {
                                    paused = false;
                                    stallCount = 0;
                                    hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, "Scroll", false);
                                    Application.DoEvents();
                                }
                            }

                            if (paused || state.PendingSaveInside)
                            {
                                Thread.Sleep(15);
                                Application.DoEvents();
                                continue;
                            }

                            if (step >= maxFrames)
                            {
                                paused = true;
                                pauseReason = "Max frames";
                                hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, pauseReason, true);
                                Application.DoEvents();
                                continue;
                            }

                            Point prevCursor = Cursor.Position;
                            bool outsideRect = !screenRect.Contains(prevCursor);
                            bool userDragging = (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) != 0 ||
                                                (Native.GetAsyncKeyState(Native.VK_RBUTTON) & 0x8000) != 0;
                            if (outsideRect || cfg.ScrollRecenterCursor)
                            {
                                if (!userDragging)
                                {
                                    Native.SetCursorPos(cx, cy);
                                    SendWheel(wheelDelta);
                                    if (outsideRect && !cfg.ScrollRecenterCursor)
                                        Native.SetCursorPos(prevCursor.X, prevCursor.Y);
                                }
                                else
                                {
                                    WaitWithPump(delayMs, state);
                                    continue;
                                }
                            }
                            else
                            {
                                SendWheel(wheelDelta);
                            }
                            step++;

                            // Wait for smooth scroll / render while pumping mouse/keyboard/HUD
                            // Use a shorter confirm wait once stalled so end-of-page stops quickly
                            int waitMs = stallCount > 0 ? Math.Min(delayMs, 90) : delayMs;
                            WaitWithPump(waitMs, state);
                            if (state.CancelRequested)
                            {
                                shouldSave = false;
                                break;
                            }
                            if (state.SaveRequested)
                            {
                                shouldSave = true;
                                break;
                            }
                            if (state.LeftClickRequested || state.PendingSaveInside)
                                continue;

                            using (Bitmap next = CaptureRect(screenRect))
                            {
                                StitchResult res = stitcher.TryAppend(next);
                                if (res == StitchResult.Appended)
                                {
                                    stallCount = 0;
                                    hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, "Scroll", false);
                                    Application.DoEvents();
                                }
                                else if (res == StitchResult.LimitReached)
                                {
                                    hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, "Limit", true);
                                    Application.DoEvents();
                                    shouldSave = true;
                                    break;
                                }
                                else
                                {
                                    stallCount++;
                                    if (stallCount >= stallLimit)
                                    {
                                        hud.UpdateStatus(stitcher.FrameCount, stitcher.TotalHeight, "End", true);
                                        Application.DoEvents();
                                        shouldSave = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (shouldSave)
                            finalBmp = stitcher.BuildFinalBitmap();
                    }
                }
                catch { }
                finally
                {
                    if (hookThreadId != 0)
                    {
                        try { Native.PostThreadMessage(hookThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
                        catch { }
                    }
                    if (hookThread != null)
                    {
                        try { hookThread.Join(500); }
                        catch { }
                    }
                    hookReady.Dispose();
                    if (hud != null)
                    {
                        try
                        {
                            hud.Close();
                            hud.Dispose();
                        }
                        catch { }
                    }
                }

                if (shouldSave && finalBmp != null && onComplete != null)
                    onComplete(finalBmp);
                else if (finalBmp != null)
                    finalBmp.Dispose();
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private static void WaitWithPump(int totalMs, ScrollSessionState state)
        {
            int startTick = Environment.TickCount;
            while (unchecked(Environment.TickCount - startTick) < totalMs)
            {
                state.CheckKeyboard();
                state.CheckPendingRightClick();
                if (state.HasPendingAction()) return;
                Thread.Sleep(15);
                Application.DoEvents();
            }
            state.CheckKeyboard();
            state.CheckPendingRightClick();
        }

        private static void SendWheel(int delta)
        {
            var inputs = new Native.INPUT[1];
            inputs[0].type = Native.INPUT_MOUSE;
            inputs[0].mi.dwFlags = Native.MOUSEEVENTF_WHEEL;
            inputs[0].mi.mouseData = delta;
            Native.SendInput(1, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        private static Bitmap CaptureRect(Rectangle r)
        {
            var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdcDst = g.GetHdc();
                IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
                try
                {
                    Native.BitBlt(hdcDst, 0, 0, r.Width, r.Height, hdcScreen, r.Left, r.Top, Native.SRCCOPY);
                }
                finally
                {
                    Native.ReleaseDC(IntPtr.Zero, hdcScreen);
                    g.ReleaseHdc(hdcDst);
                }
            }
            return bmp;
        }
    }
}
