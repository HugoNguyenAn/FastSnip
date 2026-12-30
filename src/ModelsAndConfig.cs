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
    enum EditTool { Arrow, Rect, Pen, Highlighter, Blur, Eraser, Text, Step, Crop, Ruler }
    enum ShapeKind { Rect, Circle, RoundedRect, Triangle, Line, Star, Brace }
    enum GridMode { Off, Both, Vertical, Horizontal }

    sealed class SnipConfig
    {
        public string CopyText = "C";
        public int CopyWidth = 88;
        public int CopyHeight = 144;
        public float CopyFontSize = 18f;
        public int ToolbarHeight = 68;
        public int ToolbarBtnHeight = 44;
        public float ToolbarFontSize = 10.5f;
        public int ColorBoxSize = 34;
        public EditTool DefaultTool = EditTool.Pen;
        public float DefaultSize = 3f;
        public float MinZoom = 0.5f;
        public float MaxZoom = 8.0f;
        public int MaxExpandPx = 400;
        public int ToastDurationMs = 4500;
        public string FileNamePattern = "{date}_{time}_{app}_{title}";
        public string ScreenshotsDir = "";
        public float ScreenDpi = 0f;
        public string SingleRightClickAction = "Undo";
        public string DoubleRightClickAction = "Clear";
        public string EnterAction = "Pen";
        public bool AutoCopyOnDeactivate = false;
        public int MaxRecentShots = 10;
        public int ScrollMaxFrames = 120;
        public int ScrollMaxTotalHeight = 32000;
        public int ScrollStallLimit = 2;
        public bool ScrollRecenterCursor = false;
        public int ScrollHoldRClickMs = 100;
        public int RightDragGestureMinPx = 60;
        public int ScrollStepDelta = 240;
        public int ScrollDelayMs = 160;
        public int ScrollDoubleRightClickMs = 350;
        public int MaxEditors = 5;
        public bool DualEditorMode = false;
        public int EdgeCopyMargin = 10;
        public int TrayHoverMs = 1500;
        public string KeyRect = "R";
        public string KeyRectAlt = "M";
        public string KeyOval = "O";
        public string KeyBlur = "B";
        public string KeyHighlight = "H";
        public string KeyCopy = "C";
        public string KeyPrevShot = "PageUp";
        public string KeyNextShot = "Next";
        public string KeyHelp = "OemQuestion";
        public string KeyGrid = "G";
        public string KeyPin = "P";
        public string KeyDraft = "D";
        public string KeyDrive = "G";
        public string KeyFolder = "F";
        public string DraftFolderName = "nhap";
        public string DraftFileTag = "nhap";
        public string GoogleDriveSearchUrl = "https://drive.google.com/drive/search?q=";
        public int ToastWidth = 392;
        public int ToastHeight = 136;
        public int ToastThumbSize = 110;
        public float ToastNavFontSize = 20f;
        public double ToastOpacity = 0.82;
        public float ToastLeftScale = 0.80f;
        public float ToastRightScale = 0.50f;
        public float ToastFontSize = 12f;
        public int PreviewPopupWidth = 380;
        public int PreviewPopupHeight = 280;
        public double PreviewPopupOpacity = 0.85;
        public float PreviewPopupFontSize = 12f;
        public int MaxUndoSteps = 50;
        public int SnapOverlayAlpha = 10;
        public Color SnapOverlayColor = Color.FromArgb(0, 174, 255);
        public int DimOverlayAlpha = 75;
        public int EditorWidthPct = 45;
        public int EditorHeightPct = 45;
        public int EditorWidth = 0;
        public int EditorHeight = 0;
        public int EditorX = -1;
        public int EditorY = -1;
        public float BraceDepthRatio = 0.14f;
        public float BraceMaxDepth = 28f;
        public int CropDimAlpha = 135;
        public bool CropRightClickToPen = true;
        public int CropHandleSize = 12;
        public int CropHitPadding = 18;
        public int CropThumbWidth = 116;
        public int CropEdgeThickness = 12;
        public int CropEdgeLength = 44;
        public float CropBorderWidth = 2.5f;
        public bool ShowCropBar = true;
        public bool Touchpad3FingerTapEnabled = true;
        public int Touchpad3FingerTapMaxMs = 350;
        public int Touchpad3FingerTapMaxMovePct = 6;
        public int Touchpad3FingerTapCooldownMs = 450;
        public string LeftClickEmptyAction = "FullScreen";

        public static SnipConfig Load()
        {
            var cfg = new SnipConfig();
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                if (!File.Exists(path)) return cfg;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    int iv; float fv;
                    if (k == "CopyText") cfg.CopyText = v;
                    else if (k == "CopyWidth" && int.TryParse(v, out iv)) cfg.CopyWidth = Math.Max(40, iv);
                    else if (k == "CopyHeight" && int.TryParse(v, out iv)) cfg.CopyHeight = Math.Max(40, iv);
                    else if (k == "CopyFontSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.CopyFontSize = Math.Max(8f, fv);
                    else if (k == "ToolbarHeight" && int.TryParse(v, out iv)) cfg.ToolbarHeight = Math.Max(36, iv);
                    else if (k == "ToolbarBtnHeight" && int.TryParse(v, out iv)) cfg.ToolbarBtnHeight = Math.Max(24, iv);
                    else if (k == "ToolbarFontSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToolbarFontSize = Math.Max(7f, fv);
                    else if (k == "ColorBoxSize" && int.TryParse(v, out iv)) cfg.ColorBoxSize = Math.Max(16, iv);
                    else if (k == "DefaultTool") { EditTool t; if (Enum.TryParse(v, true, out t)) cfg.DefaultTool = t; }
                    else if (k == "DefaultSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.DefaultSize = Math.Max(1f, Math.Min(40f, fv));
                    else if (k == "MinZoom" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.MinZoom = Math.Max(0.1f, fv);
                    else if (k == "MaxZoom" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.MaxZoom = Math.Max(1.0f, fv);
                    else if (k == "MaxExpandPx" && int.TryParse(v, out iv)) cfg.MaxExpandPx = Math.Max(0, iv);
                    else if (k == "ToastDurationMs" && int.TryParse(v, out iv)) cfg.ToastDurationMs = Math.Max(1000, iv);
                    else if (k == "FileNamePattern" && v.Length > 0) cfg.FileNamePattern = v;
                    else if (k == "ScreenshotsDir" && v.Length > 0) cfg.ScreenshotsDir = v;
                    else if (k == "ScreenDpi" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ScreenDpi = Math.Max(0f, fv);
                    else if (k == "SingleRightClickAction" && v.Length > 0) cfg.SingleRightClickAction = v;
                    else if (k == "DoubleRightClickAction" && v.Length > 0) cfg.DoubleRightClickAction = v;
                    else if (k == "EnterAction" && v.Length > 0) cfg.EnterAction = v;
                    else if (k == "AutoCopyOnDeactivate") { bool bv; if (bool.TryParse(v, out bv)) cfg.AutoCopyOnDeactivate = bv; }
                    else if (k == "MaxRecentShots" && int.TryParse(v, out iv)) cfg.MaxRecentShots = Math.Max(1, Math.Min(50, iv));
                    else if (k == "ScrollMaxFrames" && int.TryParse(v, out iv)) cfg.ScrollMaxFrames = Math.Max(10, Math.Min(500, iv));
                    else if (k == "ScrollMaxTotalHeight" && int.TryParse(v, out iv)) cfg.ScrollMaxTotalHeight = Math.Max(1000, Math.Min(100000, iv));
                    else if (k == "ScrollStallLimit" && int.TryParse(v, out iv)) cfg.ScrollStallLimit = Math.Max(1, Math.Min(20, iv));
                    else if (k == "ScrollRecenterCursor") { bool bv; if (bool.TryParse(v, out bv)) cfg.ScrollRecenterCursor = bv; }
                    else if (k == "ScrollHoldRClickMs" && int.TryParse(v, out iv)) cfg.ScrollHoldRClickMs = Math.Max(40, Math.Min(1000, iv));
                    else if (k == "RightDragGestureMinPx" && int.TryParse(v, out iv)) cfg.RightDragGestureMinPx = Math.Max(24, Math.Min(300, iv));
                    else if (k == "ScrollStepDelta" && int.TryParse(v, out iv)) cfg.ScrollStepDelta = Math.Max(30, Math.Min(1200, iv));
                    else if (k == "ScrollDelayMs" && int.TryParse(v, out iv)) cfg.ScrollDelayMs = Math.Max(20, Math.Min(2000, iv));
                    else if (k == "ScrollDoubleRightClickMs" && int.TryParse(v, out iv)) cfg.ScrollDoubleRightClickMs = Math.Max(150, Math.Min(800, iv));
                    else if (k == "ToastWidth" && int.TryParse(v, out iv)) cfg.ToastWidth = Math.Max(260, Math.Min(800, iv));
                    else if (k == "ToastHeight" && int.TryParse(v, out iv)) cfg.ToastHeight = Math.Max(80, Math.Min(400, iv));
                    else if (k == "ToastThumbSize" && int.TryParse(v, out iv)) cfg.ToastThumbSize = Math.Max(48, Math.Min(256, iv));
                    else if (k == "ToastNavFontSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToastNavFontSize = Math.Max(8f, Math.Min(40f, fv));
                    else if (k == "ToastOpacity" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToastOpacity = Math.Max(0.0, Math.Min(1.0, fv));
                    else if (k == "ToastLeftScale" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToastLeftScale = Math.Max(0.3f, Math.Min(2.0f, fv));
                    else if (k == "ToastRightScale" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToastRightScale = Math.Max(0.3f, Math.Min(2.0f, fv));
                    else if (k == "ToastFontSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.ToastFontSize = Math.Max(8f, Math.Min(28f, fv));
                    else if (k == "PreviewPopupWidth" && int.TryParse(v, out iv)) cfg.PreviewPopupWidth = Math.Max(220, Math.Min(1400, iv));
                    else if (k == "PreviewPopupHeight" && int.TryParse(v, out iv)) cfg.PreviewPopupHeight = Math.Max(160, Math.Min(1000, iv));
                    else if (k == "PreviewPopupOpacity" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.PreviewPopupOpacity = Math.Max(0.15, Math.Min(1.0, fv));
                    else if (k == "PreviewPopupFontSize" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.PreviewPopupFontSize = Math.Max(8f, Math.Min(28f, fv));
                    else if (k == "MaxUndoSteps" && int.TryParse(v, out iv)) cfg.MaxUndoSteps = Math.Max(5, Math.Min(200, iv));
                    else if (k == "SnapOverlayAlpha" && int.TryParse(v, out iv)) cfg.SnapOverlayAlpha = Math.Max(0, Math.Min(255, iv));
                    else if (k == "DimOverlayAlpha" && int.TryParse(v, out iv)) cfg.DimOverlayAlpha = Math.Max(0, Math.Min(255, iv));
                    else if (k == "EditorWidthPct" && int.TryParse(v, out iv)) cfg.EditorWidthPct = Math.Max(20, Math.Min(98, iv));
                    else if (k == "EditorHeightPct" && int.TryParse(v, out iv)) cfg.EditorHeightPct = Math.Max(20, Math.Min(98, iv));
                    else if (k == "EditorWidth" && int.TryParse(v, out iv)) cfg.EditorWidth = Math.Max(0, iv);
                    else if (k == "EditorHeight" && int.TryParse(v, out iv)) cfg.EditorHeight = Math.Max(0, iv);
                    else if (k == "EditorX" && int.TryParse(v, out iv)) cfg.EditorX = iv;
                    else if (k == "EditorY" && int.TryParse(v, out iv)) cfg.EditorY = iv;
                    else if (k == "BraceDepthRatio" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.BraceDepthRatio = Math.Max(0.05f, Math.Min(0.4f, fv));
                    else if (k == "BraceMaxDepth" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.BraceMaxDepth = Math.Max(6f, Math.Min(120f, fv));
                    else if (k == "CropDimAlpha" && int.TryParse(v, out iv)) cfg.CropDimAlpha = Math.Max(0, Math.Min(230, iv));
                    else if (k == "CropRightClickToPen") { bool bv; if (bool.TryParse(v, out bv)) cfg.CropRightClickToPen = bv; }
                    else if (k == "CropHandleSize" && int.TryParse(v, out iv)) cfg.CropHandleSize = Math.Max(8, Math.Min(24, iv));
                    else if (k == "CropHitPadding" && int.TryParse(v, out iv)) cfg.CropHitPadding = Math.Max(10, Math.Min(36, iv));
                    else if (k == "CropThumbWidth" && int.TryParse(v, out iv)) cfg.CropThumbWidth = Math.Max(72, Math.Min(240, iv));
                    else if (k == "CropEdgeThickness" && int.TryParse(v, out iv)) cfg.CropEdgeThickness = Math.Max(6, Math.Min(28, iv));
                    else if (k == "CropEdgeLength" && int.TryParse(v, out iv)) cfg.CropEdgeLength = Math.Max(18, Math.Min(120, iv));
                    else if (k == "CropBorderWidth" && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fv)) cfg.CropBorderWidth = Math.Max(1f, Math.Min(8f, fv));
                    else if (k == "ShowCropBar") { bool bv; if (bool.TryParse(v, out bv)) cfg.ShowCropBar = bv; }
                    else if (k == "Touchpad3FingerTapEnabled") { bool bv; if (bool.TryParse(v, out bv)) cfg.Touchpad3FingerTapEnabled = bv; else cfg.Touchpad3FingerTapEnabled = (v == "1"); }
                    else if (k == "Touchpad3FingerTapMaxMs" && int.TryParse(v, out iv)) cfg.Touchpad3FingerTapMaxMs = Math.Max(100, Math.Min(1200, iv));
                    else if (k == "Touchpad3FingerTapMaxMovePct" && int.TryParse(v, out iv)) cfg.Touchpad3FingerTapMaxMovePct = Math.Max(1, Math.Min(40, iv));
                    else if (k == "Touchpad3FingerTapCooldownMs" && int.TryParse(v, out iv)) cfg.Touchpad3FingerTapCooldownMs = Math.Max(150, Math.Min(3000, iv));
                    else if (k == "LeftClickEmptyAction" && v.Length > 0) cfg.LeftClickEmptyAction = v;
                    else if (k == "MaxEditors" && int.TryParse(v, out iv)) cfg.MaxEditors = Math.Max(1, Math.Min(20, iv));
                    else if (k == "DualEditorMode") { bool bv; if (bool.TryParse(v, out bv)) cfg.DualEditorMode = bv; }
                    else if (k == "EdgeCopyMargin" && int.TryParse(v, out iv)) cfg.EdgeCopyMargin = Math.Max(2, Math.Min(50, iv));
                    else if (k == "TrayHoverMs" && int.TryParse(v, out iv)) cfg.TrayHoverMs = Math.Max(200, Math.Min(10000, iv));
                    else if (k == "KeyRect" && v.Length > 0) cfg.KeyRect = v;
                    else if (k == "KeyRectAlt" && v.Length > 0) cfg.KeyRectAlt = v;
                    else if (k == "KeyOval" && v.Length > 0) cfg.KeyOval = v;
                    else if (k == "KeyBlur" && v.Length > 0) cfg.KeyBlur = v;
                    else if (k == "KeyHighlight" && v.Length > 0) cfg.KeyHighlight = v;
                    else if (k == "KeyCopy" && v.Length > 0) cfg.KeyCopy = v;
                    else if (k == "KeyPrevShot" && v.Length > 0) cfg.KeyPrevShot = v;
                    else if (k == "KeyNextShot" && v.Length > 0) cfg.KeyNextShot = v;
                    else if (k == "KeyHelp" && v.Length > 0) cfg.KeyHelp = v;
                    else if (k == "KeyGrid" && v.Length > 0) cfg.KeyGrid = v;
                    else if (k == "KeyPin" && v.Length > 0) cfg.KeyPin = v;
                    else if (k == "KeyDraft" && v.Length > 0) cfg.KeyDraft = v;
                    else if (k == "KeyDrive" && v.Length > 0) cfg.KeyDrive = v;
                    else if (k == "KeyFolder" && v.Length > 0) cfg.KeyFolder = v;
                    else if (k == "DraftFolderName" && v.Length > 0) cfg.DraftFolderName = v;
                    else if (k == "DraftFileTag" && v.Length > 0) cfg.DraftFileTag = v;
                    else if (k == "GoogleDriveSearchUrl" && v.Length > 0) cfg.GoogleDriveSearchUrl = v;
                    else if (k == "SnapOverlayColor")
                    {
                        string[] parts = v.Split(',');
                        int r, g, b;
                        if (parts.Length == 3 && int.TryParse(parts[0].Trim(), out r) && int.TryParse(parts[1].Trim(), out g) && int.TryParse(parts[2].Trim(), out b))
                            cfg.SnapOverlayColor = Color.FromArgb(Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
                    }
                }
            }
            catch { }
            return cfg;
        }

        public static Keys ParseKey(string name, Keys fallback)
        {
            if (string.IsNullOrEmpty(name)) return fallback;
            Keys mods = Keys.None;
            string[] parts = name.Split('+');
            string mainPart = parts[parts.Length - 1].Trim();
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string m = parts[i].Trim().ToLowerInvariant();
                if (m == "ctrl" || m == "control") mods |= Keys.Control;
                else if (m == "shift") mods |= Keys.Shift;
                else if (m == "alt") mods |= Keys.Alt;
            }
            Keys k;
            if (Enum.TryParse<Keys>(mainPart, true, out k)) return mods | k;
            return fallback;
        }

        public static string FormatKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            var parts = new List<string>();
            if ((keyData & Keys.Control) != 0) parts.Add("Ctrl");
            if ((keyData & Keys.Shift) != 0) parts.Add("Shift");
            if ((keyData & Keys.Alt) != 0) parts.Add("Alt");
            parts.Add(code.ToString());
            return string.Join("+", parts.ToArray());
        }

        public static void SaveKey(string key, string value)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                var lines = File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string>();
                bool found = false;
                string prefix = key + "=";
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Trim().StartsWith(prefix, StringComparison.Ordinal))
                    {
                        lines[i] = prefix + value;
                        found = true;
                        break;
                    }
                }
                if (!found) lines.Add(prefix + value);
                File.WriteAllLines(path, lines);
            }
            catch { }
        }

        public static void SaveEditorBounds(int x, int y, int w, int h)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                var lines = File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string>();
                bool setX = false, setY = false, setW = false, setH = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("EditorX=")) { lines[i] = "EditorX=" + x; setX = true; }
                    else if (t.StartsWith("EditorY=")) { lines[i] = "EditorY=" + y; setY = true; }
                    else if (t.StartsWith("EditorWidth=")) { lines[i] = "EditorWidth=" + w; setW = true; }
                    else if (t.StartsWith("EditorHeight=")) { lines[i] = "EditorHeight=" + h; setH = true; }
                }
                if (!setX) lines.Add("EditorX=" + x);
                if (!setY) lines.Add("EditorY=" + y);
                if (!setW) lines.Add("EditorWidth=" + w);
                if (!setH) lines.Add("EditorHeight=" + h);
                File.WriteAllLines(path, lines.ToArray());
            }
            catch { }
        }
    }

    sealed class TextItem
    {
        public string Text;
        public float X;
        public float Y;
        public float FontSize;
        public Color Color;
        public TextItem Clone() { return new TextItem { Text = Text, X = X, Y = Y, FontSize = FontSize, Color = Color }; }
    }

    sealed class BraceItem
    {
        public Point Start;
        public Point End;
        public bool Flipped;
        public Color Color;
        public float Width;
    }

    sealed class RulerItem
    {
        public Point Start;
        public Point End;
        public Color Accent;
    }

    sealed class NoFocusButton : Button
    {
        public NoFocusButton()
        {
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }
    }

    sealed class UndoEntry : IDisposable
    {
        public Bitmap BaseBmp;
        public Bitmap OrigBmp;
        public List<TextItem> Texts;
        public int ExpL, ExpT, ExpR, ExpB;
        public UndoEntry(Bitmap b, Bitmap o, List<TextItem> texts, int l = 0, int t = 0, int r = 0, int bt = 0)
        {
            BaseBmp = b; OrigBmp = o; Texts = texts; ExpL = l; ExpT = t; ExpR = r; ExpB = bt;
        }
        public void Dispose()
        {
            if (BaseBmp != null) BaseBmp.Dispose();
            if (OrigBmp != null) OrigBmp.Dispose();
        }
    }
}
