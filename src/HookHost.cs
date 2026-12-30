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
    sealed class HookHost : ApplicationContext
    {
        private readonly SnipOverlay _overlay;
        private readonly IntPtr _overlayHwnd;
        private readonly Native.LowLevelKeyboardProc _proc;
        private IntPtr _hookId;
        private readonly Native.LowLevelMouseProc _mouseProc;
        private IntPtr _mouseHookId;
        private bool _leftDown;
        private bool _rightDown;
        private bool _chordTriggered;
        private int _lastMouseEventTick;
        private int _lastAnyMouseTick;
        private Point _lastObservedCursorPos;
        private bool _hasObservedCursorPos;
        private const int ChordStateTimeoutMs = 5000;
        private const int HookWatchIntervalMs = 5000;
        private const int MouseHookStaleMs = 2500;
        private readonly System.Windows.Forms.Timer _hookWatchTimer;
        private readonly System.Windows.Forms.Timer _clipTimer;
        private readonly System.Windows.Forms.Timer _snipWatchTimer;
        private readonly TouchpadTapWatcher _touchpadWatcher;
        private int _lastRawTapTick;
        private readonly Dictionary<int, int> _idleCounts = new Dictionary<int, int>();
        private int _clipTrimRunning;

        public HookHost()
        {
            _overlay = new SnipOverlay();
            _overlayHwnd = _overlay.Handle;
            _proc = HookCallback;
            _mouseProc = MouseHookCallback;
            InstallHooks();

            SnipConfig cfg = SnipConfig.Load();
            if (cfg.Touchpad3FingerTapEnabled)
            {
                try
                {
                    _touchpadWatcher = new TouchpadTapWatcher(() =>
                    {
                        _lastRawTapTick = Environment.TickCount;
                        Native.PostMessage(_overlayHwnd, Native.WM_APP_SNIP, IntPtr.Zero, IntPtr.Zero);
                    }, cfg);
                }
                catch { }
            }

            _hookWatchTimer = new System.Windows.Forms.Timer { Interval = (_hookId != IntPtr.Zero && _mouseHookId != IntPtr.Zero) ? HookWatchIntervalMs : 2000 };
            _hookWatchTimer.Tick += (s, e) => OnHookWatchTick();
            _hookWatchTimer.Start();

            _clipTimer = new System.Windows.Forms.Timer { Interval = 300000 };
            _clipTimer.Tick += (s, e) => TrimClipboardImagesAsync(50);
            _clipTimer.Start();

            _snipWatchTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _snipWatchTimer.Tick += (s, e) =>
            {
                if (!CleanIdleSnippingTools())
                    _snipWatchTimer.Stop();
            };

            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

            Application.ApplicationExit += (s, e) =>
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                _hookWatchTimer.Stop();
                _hookWatchTimer.Dispose();
                _clipTimer.Stop();
                _clipTimer.Dispose();
                _snipWatchTimer.Stop();
                _snipWatchTimer.Dispose();
                if (_touchpadWatcher != null)
                    _touchpadWatcher.Dispose();
                UninstallHooks();
            };
        }

        private void ResetMouseChordState()
        {
            _leftDown = false;
            _rightDown = false;
            _chordTriggered = false;
            _lastMouseEventTick = Environment.TickCount;
        }

        private static bool IsPhysicallyDown(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private void SafeBeginInvokeOverlay(Action action)
        {
            try
            {
                if (_overlay != null && !_overlay.IsDisposed && _overlay.IsHandleCreated)
                    _overlay.BeginInvoke(action);
            }
            catch { }
        }

        private void InstallHooks()
        {
            UninstallHooks();
            ResetMouseChordState();
            _lastAnyMouseTick = Environment.TickCount;
            _hasObservedCursorPos = false;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = Native.GetModuleHandle(curModule.ModuleName);
                _hookId = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, hMod, 0);
                _mouseHookId = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, hMod, 0);
            }
        }

        private void UninstallHooks()
        {
            if (_hookId != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            if (_mouseHookId != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_mouseHookId);
                _mouseHookId = IntPtr.Zero;
            }
        }

        private void ReinstallHooks()
        {
            InstallHooks();
            if (_hookWatchTimer != null)
            {
                _hookWatchTimer.Interval = (_hookId != IntPtr.Zero && _mouseHookId != IntPtr.Zero) ? HookWatchIntervalMs : 2000;
            }
        }

        private void OnHookWatchTick()
        {
            if (_hookId == IntPtr.Zero || _mouseHookId == IntPtr.Zero)
            {
                ReinstallHooks();
                return;
            }

            Point curPos = Cursor.Position;
            bool physLeft = IsPhysicallyDown(Native.VK_LBUTTON);
            bool physRight = IsPhysicallyDown(Native.VK_RBUTTON);
            if (_hasObservedCursorPos && curPos != _lastObservedCursorPos &&
                !physLeft && !physRight &&
                unchecked(Environment.TickCount - _lastAnyMouseTick) > MouseHookStaleMs)
            {
                ReinstallHooks();
                return;
            }
            _lastObservedCursorPos = curPos;
            _hasObservedCursorPos = true;

            if (_leftDown || _rightDown || _chordTriggered)
            {
                int elapsed = unchecked(Environment.TickCount - _lastMouseEventTick);
                if ((!physLeft && !physRight) || elapsed > ChordStateTimeoutMs)
                {
                    ResetMouseChordState();
                }
            }
        }

        private void WakeSnipWatch()
        {
            if (!_snipWatchTimer.Enabled)
                _snipWatchTimer.Start();
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
            {
                ResetMouseChordState();
            }
            else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
            {
                SafeBeginInvokeOverlay((Action)ReinstallHooks);
            }
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                ResetMouseChordState();
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                SafeBeginInvokeOverlay(() =>
                {
                    ReinstallHooks();
                    WakeSnipWatch();
                });
                ResetTextInputHostAsync();
            }
        }

        private static void ResetTextInputHostAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (var p in Process.GetProcessesByName("TextInputHost"))
                    {
                        try { p.Kill(); } catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            });
        }

        private void TrimClipboardImagesAsync(int maxImages)
        {
            if (System.Threading.Interlocked.CompareExchange(ref _clipTrimRunning, 1, 0) != 0) return;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (!Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled()) return;
                    var op = Windows.ApplicationModel.DataTransfer.Clipboard.GetHistoryItemsAsync();
                    var done = new System.Threading.ManualResetEventSlim(false);
                    op.Completed = (info, status) => done.Set();
                    done.Wait(5000);
                    if (op.Status != Windows.Foundation.AsyncStatus.Completed) return;
                    var res = op.GetResults();
                    if (res == null || res.Status != Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus.Success) return;

                    int imageCount = 0;
                    foreach (var item in res.Items)
                    {
                        try
                        {
                            if (item.Content != null && item.Content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
                            {
                                imageCount++;
                                if (imageCount > maxImages)
                                {
                                    Windows.ApplicationModel.DataTransfer.Clipboard.DeleteItemFromHistory(item);
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _clipTrimRunning, 0);
                }
            });
        }

        private bool CleanIdleSnippingTools()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("SnippingTool");
                if (procs.Length == 0)
                {
                    _idleCounts.Clear();
                    return false;
                }

                var targetPids = new HashSet<int>();
                foreach (var p in procs) targetPids.Add(p.Id);

                var visiblePids = new HashSet<int>();
                Native.EnumWindows((hWnd, lParam) =>
                {
                    if (Native.IsWindowVisible(hWnd))
                    {
                        uint pid;
                        Native.GetWindowThreadProcessId(hWnd, out pid);
                        if (targetPids.Contains((int)pid))
                            visiblePids.Add((int)pid);
                    }
                    return true;
                }, IntPtr.Zero);

                var staleKeys = new List<int>();
                foreach (int pid in _idleCounts.Keys)
                {
                    if (!targetPids.Contains(pid)) staleKeys.Add(pid);
                }
                foreach (int k in staleKeys) _idleCounts.Remove(k);

                foreach (var p in procs)
                {
                    try
                    {
                        if (visiblePids.Contains(p.Id))
                        {
                            _idleCounts[p.Id] = 0;
                        }
                        else
                        {
                            int count = _idleCounts.ContainsKey(p.Id) ? _idleCounts[p.Id] + 1 : 1;
                            _idleCounts[p.Id] = count;
                            if (count >= 2)
                            {
                                p.Kill();
                                _idleCounts.Remove(p.Id);
                            }
                        }
                    }
                    catch { }
                }
                return Process.GetProcessesByName("SnippingTool").Length > 0;
            }
            catch { return false; }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    _lastAnyMouseTick = Environment.TickCount;
                    int msg = wParam.ToInt32();
                    if (msg == 0x020A)
                    {
                        int mouseData = Marshal.ReadInt32(lParam, 8);
                        short delta = (short)((mouseData >> 16) & 0xFFFF);
                        if (ToastForm.IsCursorOverPreviewOrTray())
                        {
                            SafeBeginInvokeOverlay(() => ToastForm.ScrollPreview(delta < 0 ? 1 : -1));
                            return (IntPtr)1;
                        }
                        if (ToastForm.IsCursorOverToast())
                        {
                            SafeBeginInvokeOverlay(() => ToastForm.StepActiveHistory(delta < 0 ? 1 : -1));
                            return (IntPtr)1;
                        }
                    }
                    if ((msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN) &&
                        ToastForm.IsPreviewVisible() && !ToastForm.IsCursorOverPreview())
                    {
                        SafeBeginInvokeOverlay(() => ToastForm.HidePreview());
                    }
                    if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_LBUTTONUP ||
                        msg == Native.WM_RBUTTONDOWN || msg == Native.WM_RBUTTONUP)
                    {
                        int nowTick = Environment.TickCount;
                        if (unchecked(nowTick - _lastMouseEventTick) > ChordStateTimeoutMs)
                        {
                            _chordTriggered = false;
                            if (!IsPhysicallyDown(Native.VK_LBUTTON)) _leftDown = false;
                            if (!IsPhysicallyDown(Native.VK_RBUTTON)) _rightDown = false;
                        }
                        _lastMouseEventTick = nowTick;

                        if (msg == Native.WM_LBUTTONDOWN)
                        {
                            bool physRight = IsPhysicallyDown(Native.VK_RBUTTON);
                            if (_rightDown && !physRight)
                            {
                                _rightDown = false;
                                _chordTriggered = false;
                            }
                            _leftDown = true;
                            if ((_rightDown || physRight) && !_chordTriggered)
                            {
                                _rightDown = physRight;
                                _chordTriggered = true;
                                Native.PostMessage(_overlayHwnd, Native.WM_APP_SNIP, IntPtr.Zero, IntPtr.Zero);
                                return (IntPtr)1;
                            }
                        }
                        else if (msg == Native.WM_LBUTTONUP)
                        {
                            _leftDown = false;
                            _chordTriggered = false;
                        }
                        else if (msg == Native.WM_RBUTTONDOWN)
                        {
                            bool physLeft = IsPhysicallyDown(Native.VK_LBUTTON);
                            if (_leftDown && !physLeft)
                            {
                                _leftDown = false;
                                _chordTriggered = false;
                            }
                            _rightDown = true;
                            if ((_leftDown || physLeft) && !_chordTriggered)
                            {
                                _leftDown = physLeft;
                                _chordTriggered = true;
                                Native.PostMessage(_overlayHwnd, Native.WM_APP_SNIP, IntPtr.Zero, IntPtr.Zero);
                                return (IntPtr)1;
                            }
                        }
                        else if (msg == Native.WM_RBUTTONUP)
                        {
                            _rightDown = false;
                            _chordTriggered = false;
                        }
                    }
                }
            }
            catch { }

            return Native.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
        }

        private static void ReleaseWinShiftModifiersAsync()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Native.keybd_event((byte)Native.VK_LSHIFT, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                    Native.keybd_event((byte)Native.VK_RSHIFT, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                    Native.keybd_event((byte)Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                    Native.keybd_event((byte)Native.VK_RWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
                catch { }
            });
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && (wParam == (IntPtr)Native.WM_KEYDOWN || wParam == (IntPtr)Native.WM_SYSKEYDOWN))
                {
                    int vkCode = Marshal.ReadInt32(lParam);
                    if (vkCode == (int)Keys.Left || vkCode == (int)Keys.Right)
                    {
                        int dir = (vkCode == (int)Keys.Left) ? -1 : 1;
                        if (ToastForm.IsPreviewVisible())
                        {
                            _overlay.BeginInvoke(new Action(() => ToastForm.ScrollPreview(dir)));
                            return (IntPtr)1;
                        }
                        if (ToastForm.IsCursorOverToast())
                        {
                            _overlay.BeginInvoke(new Action(() => ToastForm.StepActiveHistory(vkCode == (int)Keys.Left ? 1 : -1)));
                            return (IntPtr)1;
                        }
                    }
                    if (vkCode == (int)Keys.Escape && ToastForm.IsPreviewVisible())
                    {
                        _overlay.BeginInvoke(new Action(() => ToastForm.HidePreview()));
                        return (IntPtr)1;
                    }
                    if (vkCode == Native.VK_S || vkCode == Native.VK_C || vkCode == Native.VK_Z || vkCode == Native.VK_E ||
                        vkCode == (int)Keys.R || vkCode == (int)Keys.T)
                    {
                        bool winDown = (Native.GetAsyncKeyState(Native.VK_LWIN) & 0x8000) != 0 ||
                                       (Native.GetAsyncKeyState(Native.VK_RWIN) & 0x8000) != 0;
                        if (winDown)
                        {
                            bool shiftDown = (Native.GetAsyncKeyState(Native.VK_SHIFT) & 0x8000) != 0 ||
                                             (Native.GetAsyncKeyState(Native.VK_LSHIFT) & 0x8000) != 0 ||
                                             (Native.GetAsyncKeyState(Native.VK_RSHIFT) & 0x8000) != 0;
                            bool ctrlDown = (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0;
                            bool altDown = (Native.GetAsyncKeyState(Native.VK_MENU) & 0x8000) != 0;

                            if ((vkCode == (int)Keys.R || vkCode == (int)Keys.T) && shiftDown && !ctrlDown && !altDown)
                            {
                                _overlay.BeginInvoke((Action)WakeSnipWatch);
                            }

                            if (vkCode == Native.VK_S && shiftDown && !ctrlDown && !altDown)
                            {
                                Native.keybd_event(Native.VK_NONAME, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(Native.VK_NONAME, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                ReleaseWinShiftModifiersAsync();
                                if (_lastRawTapTick == 0 || unchecked(Environment.TickCount - _lastRawTapTick) > 600)
                                    Native.PostMessage(_overlayHwnd, Native.WM_APP_SNIP, IntPtr.Zero, IntPtr.Zero);
                                return (IntPtr)1;
                            }

                            if (vkCode == Native.VK_E && shiftDown && !ctrlDown && !altDown)
                            {
                                Native.keybd_event(Native.VK_NONAME, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(Native.VK_NONAME, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                ReleaseWinShiftModifiersAsync();
                                Native.PostMessage(_overlayHwnd, Native.WM_APP_EDIT_CLIP, IntPtr.Zero, IntPtr.Zero);
                                return (IntPtr)1;
                            }

                            if (vkCode == Native.VK_C && !shiftDown && !ctrlDown && !altDown)
                            {
                                Native.keybd_event(Native.VK_NONAME, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(Native.VK_NONAME, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                return (IntPtr)1;
                            }

                            if (vkCode == Native.VK_Z && !shiftDown && !ctrlDown && !altDown)
                            {
                                Native.keybd_event(Native.VK_NONAME, 0, 0, UIntPtr.Zero);
                                Native.keybd_event(Native.VK_NONAME, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    Native.keybd_event(0x5B, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                    Native.keybd_event(0x5C, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                    Native.keybd_event(0xA2, 0, 0, UIntPtr.Zero);
                                    Native.keybd_event(0xC0, 0, 0, UIntPtr.Zero);
                                    Native.keybd_event(0xC0, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                    Native.keybd_event(0xA2, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                                });
                                return (IntPtr)1;
                            }
                        }
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => { };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { };

            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\FastSnip_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew) return;

                if (!Native.SetProcessDpiAwarenessContext((IntPtr)(-4)))
                    Native.SetProcessDPIAware();

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new HookHost());
            }
        }
    }
}
