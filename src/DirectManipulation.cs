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
    [StructLayout(LayoutKind.Sequential)]
    struct DM_RECT
    {
        public int left, top, right, bottom;
    }

    [ComImport, Guid("54E211B6-3650-4F75-8334-FA359598E1C5")]
    class DirectManipulationManagerCom { }

    [ComImport, Guid("FBF5D3B4-70C7-4163-9322-5A6F660D6FBC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationManager
    {
        void Activate(IntPtr window);
        void Deactivate(IntPtr window);
        void RegisterHitTestTarget(IntPtr window, IntPtr hitTestWindow, int type, out uint registrationHandle);
        void ProcessInput(IntPtr message, out bool handled);
        void GetUpdateManager(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        void CreateViewport([MarshalAs(UnmanagedType.IUnknown)] object frameInfo, IntPtr window, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        void CreateContent([MarshalAs(UnmanagedType.IUnknown)] object frameInfo, ref Guid clsid, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    [ComImport, Guid("B0AE62FD-BE34-46E7-9CAA-D361FACBB9CC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationUpdateManager
    {
        void RegisterWaitHandleCallback(IntPtr handle, [MarshalAs(UnmanagedType.IUnknown)] object eventHandler, out uint cookie);
        void UnregisterWaitHandleCallback(uint cookie);
        void Update([MarshalAs(UnmanagedType.IUnknown)] object frameInfo);
    }

    [ComImport, Guid("28B85A3D-60A0-48BD-9BA1-5CE8D9EA3A6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationViewport
    {
        void Enable();
        void Disable();
        void SetContact(uint pointerId);
        void ReleaseContact(uint pointerId);
        void ReleaseAllContacts();
        void GetStatus(out int status);
        void GetTag(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj, out uint id);
        void SetTag([MarshalAs(UnmanagedType.IUnknown)] object obj, uint id);
        void GetViewportRect(out DM_RECT viewport);
        void SetViewportRect(ref DM_RECT viewport);
        void ZoomToRect(float left, float top, float right, float bottom, bool animate);
        void SetViewportTransform([MarshalAs(UnmanagedType.LPArray)] float[] matrix, uint pointCount);
        void SyncDisplayTransform([MarshalAs(UnmanagedType.LPArray)] float[] matrix, uint pointCount);
        void GetPrimaryContent(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        void AddContent([MarshalAs(UnmanagedType.IUnknown)] object content);
        void RemoveContent([MarshalAs(UnmanagedType.IUnknown)] object content);
        void SetViewportOptions(int options);
        void AddConfiguration(int configuration);
        void RemoveConfiguration(int configuration);
        void ActivateConfiguration(int configuration);
        void SetManualGesture(int configuration);
        void SetChaining(int enabledTypes);
        void AddEventHandler(IntPtr window, IDirectManipulationViewportEventHandler eventHandler, out uint cookie);
        void RemoveEventHandler(uint cookie);
        void SetInputMode(int mode);
        void SetUpdateMode(int mode);
        void Stop();
        void Abandon();
    }

    [ComImport, Guid("952121DA-D69F-45F9-B0F9-F23944321A6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationViewportEventHandler
    {
        void OnViewportStatusChanged(IDirectManipulationViewport viewport, int current, int previous);
        void OnViewportUpdated(IDirectManipulationViewport viewport);
        void OnContentUpdated(IDirectManipulationViewport viewport, IDirectManipulationContent content);
    }

    [ComImport, Guid("B89962CB-3D89-442B-BB58-5098FA0F9F16"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationContent
    {
        void GetContentRect(out DM_RECT contentSize);
        void SetContentRect(ref DM_RECT contentSize);
        void GetViewport(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        void GetTag(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj, out uint id);
        void SetTag([MarshalAs(UnmanagedType.IUnknown)] object obj, uint id);
        void GetOutputTransform([MarshalAs(UnmanagedType.LPArray)] float[] matrix, uint pointCount);
        void GetContentTransform([MarshalAs(UnmanagedType.LPArray)] float[] matrix, uint pointCount);
        void SyncContentTransform([MarshalAs(UnmanagedType.LPArray)] float[] matrix, uint pointCount);
    }

    [ComImport, Guid("C12851E4-1698-4625-B9B1-7CA3EC18630B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirectManipulationPrimaryContent
    {
        void SetSnapInterval(int motion, float interval, float offset);
        void SetSnapPoints(int motion, [MarshalAs(UnmanagedType.LPArray)] float[] points, uint pointCount);
        void SetSnapType(int motion, int type);
        void SetSnapCoordinate(int motion, int coordinate, float origin);
        void SetZoomBoundaries(float zoomMinimum, float zoomMaximum);
        void SetHorizontalAlignment(int alignment);
        void SetVerticalAlignment(int alignment);
    }
}
