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
    sealed class ViewportCanvas : Control, IDirectManipulationViewportEventHandler
    {
        public Action<int, bool, bool, int, Point> OnWheelAction;
        public Action<int> OnHWheelAction;
        public Action<float, float, float> OnDmMatrix;

        private IDirectManipulationManager _dmMgr;
        private IDirectManipulationUpdateManager _dmUpd;
        private IDirectManipulationViewport _dmVp;
        private IDirectManipulationContent _dmContent;
        private uint _dmCookie;
        private System.Windows.Forms.Timer _dmTimer;
        private int _contentW;
        private int _contentH;
        private float _contentZoom = 1.0f;

        public ViewportCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void SetContentBounds(int width, int height, float zoom = 1.0f)
        {
            _contentW = width;
            _contentH = height;
            if (zoom > 0.01f) _contentZoom = zoom;
            if (_dmContent == null || width <= 0 || height <= 0) return;
            try
            {
                int padX = Math.Max(16, (int)Math.Round((ClientSize.Width / 2f) / _contentZoom));
                int padY = Math.Max(16, (int)Math.Round((ClientSize.Height / 2f) / _contentZoom));
                var r = new DM_RECT { left = -padX, top = -padY, right = width + padX, bottom = height + padY };
                _dmContent.SetContentRect(ref r);
            }
            catch { }
        }

        public void SyncTransform(float zoom, float panX, float panY)
        {
            if (_dmContent == null) return;
            try
            {
                _dmContent.SyncContentTransform(new float[] { zoom, 0f, 0f, zoom, panX, panY }, 6);
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            InitDirectManipulation();
        }

        private void InitDirectManipulation()
        {
            try
            {
                _dmMgr = (IDirectManipulationManager)new DirectManipulationManagerCom();
                Guid updGuid = new Guid("B0AE62FD-BE34-46E7-9CAA-D361FACBB9CC");
                object updObj;
                _dmMgr.GetUpdateManager(ref updGuid, out updObj);
                _dmUpd = (IDirectManipulationUpdateManager)updObj;

                Guid vpGuid = new Guid("28B85A3D-60A0-48BD-9BA1-5CE8D9EA3A6D");
                object vpObj;
                _dmMgr.CreateViewport(null, Handle, ref vpGuid, out vpObj);
                _dmVp = (IDirectManipulationViewport)vpObj;

                // INTERACTION(1) | TRANSLATION_X(2) | TRANSLATION_Y(4) | SCALING(16) (no inertia)
                int cfg = 1 | 2 | 4 | 16;
                _dmVp.ActivateConfiguration(cfg);
                _dmVp.SetViewportOptions(2); // MANUALUPDATE(2)
                _dmVp.AddEventHandler(Handle, this, out _dmCookie);

                Guid cGuid = new Guid("B89962CB-3D89-442B-BB58-5098FA0F9F16");
                object cObj;
                _dmVp.GetPrimaryContent(ref cGuid, out cObj);
                _dmContent = (IDirectManipulationContent)cObj;

                var pc = (IDirectManipulationPrimaryContent)cObj;
                pc.SetZoomBoundaries(0.5f, 8.0f);
                pc.SetHorizontalAlignment(0); // NONE (no magnet snap)
                pc.SetVerticalAlignment(0);   // NONE (no magnet snap)

                if (_contentW > 0 && _contentH > 0) SetContentBounds(_contentW, _contentH, _contentZoom);
                UpdateDmRect();
                _dmMgr.Activate(Handle);
                _dmVp.Enable();

                _dmTimer = new System.Windows.Forms.Timer { Interval = 8 };
                _dmTimer.Tick += (s, ev) =>
                {
                    try
                    {
                        if (_dmUpd != null) _dmUpd.Update(null);
                    }
                    catch { }
                };
            }
            catch
            {
                _dmVp = null;
                _dmContent = null;
            }
        }

        private void UpdateDmRect()
        {
            if (_dmVp == null) return;
            try
            {
                var r = new DM_RECT { left = 0, top = 0, right = Math.Max(1, ClientSize.Width), bottom = Math.Max(1, ClientSize.Height) };
                _dmVp.SetViewportRect(ref r);
            }
            catch { }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateDmRect();
            if (_contentW > 0 && _contentH > 0) SetContentBounds(_contentW, _contentH, _contentZoom);
        }

        public void OnViewportStatusChanged(IDirectManipulationViewport viewport, int current, int previous)
        {
            if (current == 3 || current == 4)
            {
                if (_dmTimer != null && !_dmTimer.Enabled) _dmTimer.Start();
            }
            else
            {
                if (_dmTimer != null && _dmTimer.Enabled) _dmTimer.Stop();
            }
        }

        public void OnViewportUpdated(IDirectManipulationViewport viewport) { }

        public void OnContentUpdated(IDirectManipulationViewport viewport, IDirectManipulationContent content)
        {
            try
            {
                float[] m = new float[6];
                content.GetContentTransform(m, 6);
                if (OnDmMatrix != null && m[0] > 0.0001f)
                    OnDmMatrix(m[0], m[4], m[5]);
            }
            catch { }
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.DM_POINTERHITTEST && _dmVp != null)
            {
                try
                {
                    uint ptrId = (uint)(m.WParam.ToInt64() & 0xFFFF);
                    _dmVp.SetContact(ptrId);
                }
                catch { }
            }
            if (m.Msg == Native.WM_MOUSEWHEEL && OnWheelAction != null)
            {
                long wp = m.WParam.ToInt64();
                int delta = (short)((wp >> 16) & 0xFFFF);
                int keys = (int)(wp & 0xFFFF);
                bool ctrl = (keys & 0x0008) != 0;
                bool rbtn = (keys & 0x0002) != 0 || (Native.GetAsyncKeyState(Native.VK_RBUTTON) & 0x8000) != 0;
                Native.INPUT_MESSAGE_SOURCE src;
                int devType = Native.GetCurrentInputMessageSource(out src) ? src.deviceType : 0;
                Point pt = PointToClient(Cursor.Position);
                OnWheelAction(delta, ctrl, rbtn, devType, pt);
                return;
            }
            if (m.Msg == Native.WM_MOUSEHWHEEL && OnHWheelAction != null)
            {
                long wp = m.WParam.ToInt64();
                int delta = (short)((wp >> 16) & 0xFFFF);
                OnHWheelAction(delta);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_dmTimer != null) { _dmTimer.Stop(); _dmTimer.Dispose(); }
                try
                {
                    if (_dmVp != null)
                    {
                        if (_dmCookie != 0) _dmVp.RemoveEventHandler(_dmCookie);
                        _dmVp.Disable();
                    }
                    if (_dmMgr != null && IsHandleCreated) _dmMgr.Deactivate(Handle);
                }
                catch { }
            }
            base.Dispose(disposing);
        }
    }
}
