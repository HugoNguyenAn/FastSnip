using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FastSnip
{
    sealed class TouchpadTapWatcher : NativeWindow, IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const int RIM_TYPEHID = 2;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_PREPARSEDDATA = 0x20000005;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_X = 0x30;
        private const ushort HID_USAGE_GENERIC_Y = 0x31;
        private const ushort HID_USAGE_PAGE_DIGITIZER = 0x0D;
        private const ushort HID_USAGE_DIGITIZER_TOUCH_PAD = 0x05;
        private const ushort HID_USAGE_DIGITIZER_TIP_SWITCH = 0x42;
        private const ushort HID_USAGE_DIGITIZER_CONTACT_ID = 0x51;
        private const ushort HID_USAGE_DIGITIZER_CONTACT_COUNT = 0x54;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;
        private const int HidP_Input = 0;

        private readonly Action _onThreeFingerTap;
        private readonly Dictionary<IntPtr, DeviceInfo> _devices = new Dictionary<IntPtr, DeviceInfo>();
        private readonly Dictionary<uint, ContactPoint> _activeContacts = new Dictionary<uint, ContactPoint>();
        private bool _registered;
        private bool _disposed;
        private int _gestureStartTick;
        private int _lastReportTick;
        private int _lastTriggerTick;
        private int _maxContacts;
        private bool _movedTooFar;
        private int _maxTapMs = 350;
        private float _maxMoveFrac = 0.06f;
        private int _cooldownMs = 450;

        public bool IsRegistered { get { return _registered; } }

        private struct ContactPoint
        {
            public float StartX;
            public float StartY;
        }

        private sealed class ContactLink
        {
            public ushort LinkCollection;
            public bool HasTip;
            public bool HasId;
            public bool HasX;
            public bool HasY;
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
        }

        private sealed class DeviceInfo
        {
            public IntPtr PreparsedData;
            public bool HasContactCount;
            public ushort ContactCountLink;
            public readonly List<ContactLink> Contacts = new List<ContactLink>();
        }

        public TouchpadTapWatcher(Action onThreeFingerTap, SnipConfig cfg)
        {
            _onThreeFingerTap = onThreeFingerTap;
            ApplyConfig(cfg);

            CreateParams cp = new CreateParams();
            cp.Caption = "FastSnipTouchpadRaw";
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE
            CreateHandle(cp);

            RegisterDevice();
        }

        public void ApplyConfig(SnipConfig cfg)
        {
            if (cfg == null) return;
            _maxTapMs = Math.Max(100, Math.Min(1200, cfg.Touchpad3FingerTapMaxMs));
            _maxMoveFrac = Math.Max(0.01f, Math.Min(0.40f, cfg.Touchpad3FingerTapMaxMovePct / 100f));
            _cooldownMs = Math.Max(150, Math.Min(3000, cfg.Touchpad3FingerTapCooldownMs));
        }

        private void RegisterDevice()
        {
            RAWINPUTDEVICE[] rid = new RAWINPUTDEVICE[1];
            rid[0].usUsagePage = HID_USAGE_PAGE_DIGITIZER;
            rid[0].usUsage = HID_USAGE_DIGITIZER_TOUCH_PAD;
            rid[0].dwFlags = RIDEV_INPUTSINK;
            rid[0].hwndTarget = Handle;
            _registered = RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
            {
                try
                {
                    ProcessRawInput(m.LParam);
                }
                catch { }
                return;
            }
            base.WndProc(ref m);
        }

        private void ProcessRawInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            if (GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size == 0)
                return;

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                uint read = GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize);
                if (read == unchecked((uint)-1) || read < headerSize + 8)
                    return;

                RAWINPUTHEADER header = (RAWINPUTHEADER)Marshal.PtrToStructure(buffer, typeof(RAWINPUTHEADER));
                if (header.dwType != RIM_TYPEHID)
                    return;

                DeviceInfo dev = GetOrLoadDevice(header.hDevice);
                if (dev == null || dev.PreparsedData == IntPtr.Zero || dev.Contacts.Count == 0)
                    return;

                uint dwSizeHid = (uint)Marshal.ReadInt32(buffer, (int)headerSize);
                uint dwCount = (uint)Marshal.ReadInt32(buffer, (int)headerSize + 4);
                int dataOffset = (int)headerSize + 8;

                if (dwSizeHid == 0 || dwCount == 0)
                    return;

                int nowTick = Environment.TickCount;
                if (_activeContacts.Count > 0 && unchecked(nowTick - _lastReportTick) > 1000)
                {
                    ResetGestureState();
                }
                _lastReportTick = nowTick;

                byte[] report = new byte[dwSizeHid];
                for (uint i = 0; i < dwCount; i++)
                {
                    int off = dataOffset + (int)(i * dwSizeHid);
                    if (off + dwSizeHid > read) break;
                    Marshal.Copy(IntPtr.Add(buffer, off), report, 0, (int)dwSizeHid);
                    HandleHidReport(dev, report, nowTick);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private void HandleHidReport(DeviceInfo dev, byte[] report, int nowTick)
        {
            uint reportLen = (uint)report.Length;
            uint contactCount = 0;
            bool hasCountVal = false;
            if (dev.HasContactCount)
            {
                uint val;
                if (HidP_GetUsageValue(HidP_Input, HID_USAGE_PAGE_DIGITIZER, dev.ContactCountLink,
                    HID_USAGE_DIGITIZER_CONTACT_COUNT, out val, dev.PreparsedData, report, reportLen) == HIDP_STATUS_SUCCESS)
                {
                    contactCount = val;
                    hasCountVal = true;
                }
            }

            bool anyTipRead = false;
            for (int c = 0; c < dev.Contacts.Count; c++)
            {
                ContactLink link = dev.Contacts[c];
                if (!link.HasTip || !link.HasId) continue;

                uint id;
                if (HidP_GetUsageValue(HidP_Input, HID_USAGE_PAGE_DIGITIZER, link.LinkCollection,
                    HID_USAGE_DIGITIZER_CONTACT_ID, out id, dev.PreparsedData, report, reportLen) != HIDP_STATUS_SUCCESS)
                {
                    continue;
                }

                ushort[] usages = new ushort[4];
                uint usageCount = (uint)usages.Length;
                bool tipDown = false;
                int st = HidP_GetUsages(HidP_Input, HID_USAGE_PAGE_DIGITIZER, link.LinkCollection,
                    usages, ref usageCount, dev.PreparsedData, report, reportLen);
                if (st == HIDP_STATUS_SUCCESS)
                {
                    for (uint u = 0; u < usageCount; u++)
                    {
                        if (usages[u] == HID_USAGE_DIGITIZER_TIP_SWITCH)
                        {
                            tipDown = true;
                            break;
                        }
                    }
                    anyTipRead = true;
                }

                if (tipDown)
                {
                    float nx = 0f, ny = 0f;
                    bool hasPos = false;
                    if (link.HasX && link.HasY && link.MaxX > link.MinX && link.MaxY > link.MinY)
                    {
                        uint rx, ry;
                        if (HidP_GetUsageValue(HidP_Input, HID_USAGE_PAGE_GENERIC, link.LinkCollection,
                                HID_USAGE_GENERIC_X, out rx, dev.PreparsedData, report, reportLen) == HIDP_STATUS_SUCCESS &&
                            HidP_GetUsageValue(HidP_Input, HID_USAGE_PAGE_GENERIC, link.LinkCollection,
                                HID_USAGE_GENERIC_Y, out ry, dev.PreparsedData, report, reportLen) == HIDP_STATUS_SUCCESS)
                        {
                            nx = (float)((int)rx - link.MinX) / (float)(link.MaxX - link.MinX);
                            ny = (float)((int)ry - link.MinY) / (float)(link.MaxY - link.MinY);
                            hasPos = true;
                        }
                    }

                    ContactPoint existing;
                    if (!_activeContacts.TryGetValue(id, out existing))
                    {
                        if (_activeContacts.Count == 0)
                        {
                            _gestureStartTick = nowTick;
                            _maxContacts = 0;
                            _movedTooFar = false;
                        }
                        ContactPoint cp = new ContactPoint();
                        cp.StartX = nx;
                        cp.StartY = ny;
                        _activeContacts[id] = cp;
                        if (_activeContacts.Count > _maxContacts)
                            _maxContacts = _activeContacts.Count;
                    }
                    else if (hasPos && !_movedTooFar)
                    {
                        float dx = nx - existing.StartX;
                        float dy = ny - existing.StartY;
                        if ((dx * dx + dy * dy) > (_maxMoveFrac * _maxMoveFrac))
                            _movedTooFar = true;
                    }
                }
                else
                {
                    _activeContacts.Remove(id);
                }
            }

            if (hasCountVal && (int)contactCount > _maxContacts && _activeContacts.Count > 0)
            {
                _maxContacts = (int)contactCount;
            }

            if (anyTipRead && _activeContacts.Count == 0 && _maxContacts > 0)
            {
                int duration = unchecked(nowTick - _gestureStartTick);
                int maxC = _maxContacts;
                bool moved = _movedTooFar;
                ResetGestureState();

                if (maxC == 3 && !moved && duration <= _maxTapMs &&
                    unchecked(nowTick - _lastTriggerTick) >= _cooldownMs)
                {
                    _lastTriggerTick = nowTick;
                    if (_onThreeFingerTap != null)
                        _onThreeFingerTap();
                }
            }
        }

        private void ResetGestureState()
        {
            _activeContacts.Clear();
            _maxContacts = 0;
            _movedTooFar = false;
        }

        private DeviceInfo GetOrLoadDevice(IntPtr hDevice)
        {
            DeviceInfo cached;
            if (_devices.TryGetValue(hDevice, out cached))
                return cached;

            DeviceInfo info = LoadDeviceInfo(hDevice);
            _devices[hDevice] = info;
            return info;
        }

        private static DeviceInfo LoadDeviceInfo(IntPtr hDevice)
        {
            uint preparsedSize = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref preparsedSize);
            if (preparsedSize == 0) return null;

            IntPtr pp = Marshal.AllocHGlobal((int)preparsedSize);
            if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, pp, ref preparsedSize) == unchecked((uint)-1))
            {
                Marshal.FreeHGlobal(pp);
                return null;
            }

            HIDP_CAPS caps;
            if (HidP_GetCaps(pp, out caps) != HIDP_STATUS_SUCCESS)
            {
                Marshal.FreeHGlobal(pp);
                return null;
            }

            DeviceInfo dev = new DeviceInfo();
            dev.PreparsedData = pp;
            Dictionary<ushort, ContactLink> links = new Dictionary<ushort, ContactLink>();

            if (caps.NumberInputButtonCaps > 0)
            {
                ushort bCount = caps.NumberInputButtonCaps;
                HIDP_BUTTON_CAPS[] bCaps = new HIDP_BUTTON_CAPS[bCount];
                if (HidP_GetButtonCaps(HidP_Input, bCaps, ref bCount, pp) == HIDP_STATUS_SUCCESS)
                {
                    for (int i = 0; i < bCount; i++)
                    {
                        HIDP_BUTTON_CAPS bc = bCaps[i];
                        if (bc.UsagePage != HID_USAGE_PAGE_DIGITIZER) continue;
                        if (bc.IsRange)
                        {
                            if (HID_USAGE_DIGITIZER_TIP_SWITCH >= bc.UsageMin &&
                                HID_USAGE_DIGITIZER_TIP_SWITCH <= bc.UsageMax)
                            {
                                GetOrAddLink(links, bc.LinkCollection).HasTip = true;
                            }
                        }
                        else if (bc.UsageMin == HID_USAGE_DIGITIZER_TIP_SWITCH)
                        {
                            GetOrAddLink(links, bc.LinkCollection).HasTip = true;
                        }
                    }
                }
            }

            if (caps.NumberInputValueCaps > 0)
            {
                ushort vCount = caps.NumberInputValueCaps;
                HIDP_VALUE_CAPS[] vCaps = new HIDP_VALUE_CAPS[vCount];
                if (HidP_GetValueCaps(HidP_Input, vCaps, ref vCount, pp) == HIDP_STATUS_SUCCESS)
                {
                    for (int i = 0; i < vCount; i++)
                    {
                        HIDP_VALUE_CAPS vc = vCaps[i];
                        ushort usage = vc.UsageMin;
                        if (vc.UsagePage == HID_USAGE_PAGE_DIGITIZER && usage == HID_USAGE_DIGITIZER_CONTACT_COUNT)
                        {
                            dev.HasContactCount = true;
                            dev.ContactCountLink = vc.LinkCollection;
                        }
                        else if (vc.UsagePage == HID_USAGE_PAGE_DIGITIZER && usage == HID_USAGE_DIGITIZER_CONTACT_ID)
                        {
                            GetOrAddLink(links, vc.LinkCollection).HasId = true;
                        }
                        else if (vc.UsagePage == HID_USAGE_PAGE_GENERIC && usage == HID_USAGE_GENERIC_X)
                        {
                            ContactLink cl = GetOrAddLink(links, vc.LinkCollection);
                            cl.HasX = true;
                            cl.MinX = vc.LogicalMin;
                            cl.MaxX = vc.LogicalMax;
                        }
                        else if (vc.UsagePage == HID_USAGE_PAGE_GENERIC && usage == HID_USAGE_GENERIC_Y)
                        {
                            ContactLink cl = GetOrAddLink(links, vc.LinkCollection);
                            cl.HasY = true;
                            cl.MinY = vc.LogicalMin;
                            cl.MaxY = vc.LogicalMax;
                        }
                    }
                }
            }

            foreach (ContactLink cl in links.Values)
            {
                if (cl.HasTip && cl.HasId)
                    dev.Contacts.Add(cl);
            }
            return dev;
        }

        private static ContactLink GetOrAddLink(Dictionary<ushort, ContactLink> map, ushort lc)
        {
            ContactLink cl;
            if (!map.TryGetValue(lc, out cl))
            {
                cl = new ContactLink();
                cl.LinkCollection = lc;
                map[lc] = cl;
            }
            return cl;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (DeviceInfo dev in _devices.Values)
            {
                if (dev != null && dev.PreparsedData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(dev.PreparsedData);
                    dev.PreparsedData = IntPtr.Zero;
                }
            }
            _devices.Clear();
            if (Handle != IntPtr.Zero)
                DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        private struct HIDP_BUTTON_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(2)] public byte ReportID;
            [FieldOffset(3)] [MarshalAs(UnmanagedType.U1)] public bool IsAlias;
            [FieldOffset(4)] public ushort BitField;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(8)] public ushort LinkUsage;
            [FieldOffset(10)] public ushort LinkUsagePage;
            [FieldOffset(12)] [MarshalAs(UnmanagedType.U1)] public bool IsRange;
            [FieldOffset(56)] public ushort UsageMin;
            [FieldOffset(58)] public ushort UsageMax;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        private struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(2)] public byte ReportID;
            [FieldOffset(3)] [MarshalAs(UnmanagedType.U1)] public bool IsAlias;
            [FieldOffset(4)] public ushort BitField;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(8)] public ushort LinkUsage;
            [FieldOffset(10)] public ushort LinkUsagePage;
            [FieldOffset(12)] [MarshalAs(UnmanagedType.U1)] public bool IsRange;
            [FieldOffset(40)] public int LogicalMin;
            [FieldOffset(44)] public int LogicalMax;
            [FieldOffset(56)] public ushort UsageMin;
            [FieldOffset(58)] public ushort UsageMax;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

        [DllImport("hid.dll")]
        private static extern int HidP_GetButtonCaps(int reportType, [Out] HIDP_BUTTON_CAPS[] buttonCaps, ref ushort buttonCapsLength, IntPtr preparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
            [Out] ushort[] usageList, ref uint usageLength, IntPtr preparsedData, byte[] report, uint reportLength);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection,
            ushort usage, out uint usageValue, IntPtr preparsedData, byte[] report, uint reportLength);
    }
}
