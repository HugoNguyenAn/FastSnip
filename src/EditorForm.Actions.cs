using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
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
    sealed partial class EditorForm
    {
        private void OpenCurrentInSnippingTool()
        {
            SaveFile();
            OpenFileInSnippingTool(_imagePath);
        }

        private void OpenInFolder()
        {
            try
            {
                if (!string.IsNullOrEmpty(_imagePath) && File.Exists(_imagePath))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + _imagePath + "\"");
                }
                else
                {
                    string dir = !string.IsNullOrEmpty(_imagePath) ? Path.GetDirectoryName(_imagePath) : null;
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                        dir = ScreenshotHelper.GetScreenshotsDir();
                    System.Diagnostics.Process.Start("explorer.exe", dir);
                }
            }
            catch { }
        }

        private void OpenInGoogleDrive()
        {
            try
            {
                string baseUrl = (_cfg != null && !string.IsNullOrWhiteSpace(_cfg.GoogleDriveSearchUrl))
                    ? _cfg.GoogleDriveSearchUrl.Trim()
                    : "https://drive.google.com/drive/search?q=";
                string fileName = !string.IsNullOrEmpty(_imagePath) ? Path.GetFileName(_imagePath) : "";
                string url = string.IsNullOrEmpty(fileName)
                    ? "https://drive.google.com/drive/my-drive"
                    : (baseUrl + Uri.EscapeDataString(fileName));
                System.Diagnostics.Process.Start(url);
                _statusLbl.Text = "Opening Drive: " + (string.IsNullOrEmpty(fileName) ? "My Drive" : fileName);
            }
            catch
            {
                _statusLbl.Text = "Open Drive failed";
            }
        }

        private void ToggleDraft()
        {
            if (string.IsNullOrEmpty(_imagePath) || !File.Exists(_imagePath))
            {
                _statusLbl.Text = "Chưa có file ảnh để đánh dấu";
                return;
            }
            try
            {
                bool isNowDraft;
                string newPath = ScreenshotHelper.ToggleDraftFile(_imagePath, _cfg, out isNowDraft);
                _imagePath = newPath;
                UpdateDraftButton();
                _statusLbl.Text = isNowDraft
                    ? ("Đã đánh dấu NHÁP -> " + Path.GetFileName(newPath))
                    : ("Đã bỏ đánh dấu NHÁP -> " + Path.GetFileName(newPath));
            }
            catch (Exception ex)
            {
                _statusLbl.Text = "Draft error: " + ex.Message;
            }
        }

        private void UpdateDraftButton()
        {
            if (_draftBtn == null) return;
            bool isDraft = ScreenshotHelper.IsDraftPath(_imagePath, _cfg);
            _draftBtn.Text = isDraft ? "✓ Nháp" : "Nháp";
            _draftBtn.BackColor = isDraft ? Color.FromArgb(180, 70, 30) : Color.FromArgb(52, 52, 58);
            _draftBtn.ForeColor = isDraft ? Color.White : Color.FromArgb(235, 235, 240);
        }

        private void RunCleanFolder()
        {
            _statusLbl.Text = "Cleaning...";
            Task.Run(() =>
            {
                int draftRemoved;
                int count = ScreenshotHelper.CleanBrokenAndDuplicates(ScreenshotHelper.GetScreenshotsDir(), out draftRemoved);
                string msg = count > 0
                    ? ("Đã đưa " + count + " ảnh (" + draftRemoved + " nháp) vào Recycle Bin")
                    : "Thư mục sạch (0 ảnh lỗi/trùng/nháp)";
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _statusLbl.Text = count > 0
                            ? ("Cleaned " + count + " (" + draftRemoved + " nháp)")
                            : "Folder clean (0)";
                        UpdateDraftButton();
                        ToastForm.ShowWindowsNotice("FastSnip Clean", msg);
                    }));
                }
                catch { }
            });
        }

        private void TriggerWinShiftT()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(60);
                Native.keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0xA0, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x54, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x54, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event(0xA0, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.keybd_event(0x5B, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
            });
        }

        private void RunOcrAsync()
        {
            _statusLbl.Text = "OCR...";
            byte[] pngBytes;
            using (Bitmap export = RenderExportBitmap())
            {
                if (export.Width < 1400 && export.Height < 1400)
                {
                    using (var scaled = new Bitmap(export.Width * 2, export.Height * 2, PixelFormat.Format32bppArgb))
                    using (Graphics sg = Graphics.FromImage(scaled))
                    using (var ms = new MemoryStream())
                    {
                        sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        sg.DrawImage(export, 0, 0, scaled.Width, scaled.Height);
                        scaled.Save(ms, ImageFormat.Png);
                        pngBytes = ms.ToArray();
                    }
                }
                else
                {
                    using (var ms = new MemoryStream())
                    {
                        export.Save(ms, ImageFormat.Png);
                        pngBytes = ms.ToArray();
                    }
                }
            }

            var t = new Thread(() =>
            {
                string text = "";
                try
                {
                    text = ExtractOcrText(pngBytes);
                    if (!string.IsNullOrWhiteSpace(text))
                        Clipboard.SetText(text.Trim());
                }
                catch { text = ""; }

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _statusLbl.Text = string.IsNullOrWhiteSpace(text) ? "OCR: No text" : "OCR Copied!";
                    }));
                }
                catch { }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private static T AwaitOp<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            using (var mre = new ManualResetEventSlim(false))
            {
                op.Completed = (info, status) => mre.Set();
                mre.Wait();
                return op.GetResults();
            }
        }

        private static string ExtractOcrText(byte[] pngBytes)
        {
            OcrEngine engine = null;
            try
            {
                var vi = new Language("vi-VN");
                if (OcrEngine.IsLanguageSupported(vi))
                    engine = OcrEngine.TryCreateFromLanguage(vi);
            }
            catch { }
            if (engine == null)
                engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return "";
            using (var mem = new InMemoryRandomAccessStream())
            {
                using (var outStream = mem.GetOutputStreamAt(0))
                using (var writer = new DataWriter(outStream))
                {
                    writer.WriteBytes(pngBytes);
                    var storeOp = writer.StoreAsync();
                    using (var mre = new ManualResetEventSlim(false))
                    {
                        storeOp.Completed = (info, status) => mre.Set();
                        mre.Wait();
                        storeOp.GetResults();
                    }
                }
                mem.Seek(0);
                BitmapDecoder decoder = AwaitOp(BitmapDecoder.CreateAsync(mem));
                using (SoftwareBitmap sb = AwaitOp(decoder.GetSoftwareBitmapAsync()))
                {
                    OcrResult res = AwaitOp(engine.RecognizeAsync(sb));
                    return res != null ? res.Text : "";
                }
            }
        }

        public static void OpenFileInSnippingTool(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                var sei = new Native.SHELLEXECUTEINFO();
                sei.cbSize = Marshal.SizeOf(typeof(Native.SHELLEXECUTEINFO));
                sei.fMask = Native.SEE_MASK_CLASSNAME;
                sei.lpVerb = "open";
                sei.lpFile = path;
                sei.lpClass = GetScreenSketchPngProgId();
                sei.nShow = 1;
                Native.ShellExecuteEx(ref sei);
            }
            catch { }
        }

        private static string GetScreenSketchPngProgId()
        {
            try
            {
                const string root = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
                using (RegistryKey pkgRoot = Registry.CurrentUser.OpenSubKey(root))
                {
                    if (pkgRoot != null)
                    {
                        foreach (string name in pkgRoot.GetSubKeyNames())
                        {
                            if (name.StartsWith("Microsoft.ScreenSketch_", StringComparison.OrdinalIgnoreCase))
                            {
                                using (RegistryKey fa = pkgRoot.OpenSubKey(name + @"\App\Capabilities\FileAssociations"))
                                {
                                    if (fa != null)
                                    {
                                        object val = fa.GetValue(".png");
                                        if (val != null) return val.ToString();
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return "AppXkcg7y8nhftqvy2sxh5grnx46hbybnk39";
        }
    }
}
