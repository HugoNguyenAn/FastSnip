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
    sealed partial class EditorForm : Form
    {
        private Bitmap _baseBmp;
        private Bitmap _origBmp;
        private IntPtr _dispDc;
        private IntPtr _dispHbmp;
        private IntPtr _dispOldBmp;
        private Size _dispSize;
        private IntPtr _backDc;
        private IntPtr _backHbmp;
        private IntPtr _backOldBmp;
        private Size _backSize;
        private readonly SolidBrush _bgBrush = new SolidBrush(Color.FromArgb(20, 20, 20));
        private Button _draftBtn;
        private readonly List<UndoEntry> _undoList = new List<UndoEntry>();
        private readonly List<UndoEntry> _redoList = new List<UndoEntry>();
        private readonly List<TextItem> _texts = new List<TextItem>();
        private TextItem _selectedText;
        private bool _draggingText;
        private PointF _textDragOffset;
        private readonly List<RulerItem> _rulers = new List<RulerItem>();
        private RulerItem _activeRuler;
        private int _rulerDragMode;
        private Point _rulerDragOffset1;
        private Point _rulerDragOffset2;
        private readonly List<BraceItem> _braces = new List<BraceItem>();
        private BraceItem _activeBrace;
        private int _braceDragMode;
        private Point _braceDragOffset1;
        private Point _braceDragOffset2;
        private static readonly Color[] RulerPalette =
        {
            Color.FromArgb(255, 214, 10),
            Color.FromArgb(0, 210, 255),
            Color.FromArgb(74, 222, 128),
            Color.FromArgb(251, 113, 133),
            Color.FromArgb(192, 132, 252)
        };
        private int _lastRightUpTick;
        private Point _lastRightUpPos;
        private int _lastCopyTick;
        private int _stepCounter = 1;
        private static readonly List<EditorForm> _openEditors = new List<EditorForm>();
        private static Form _shortcutsForm;
        private static Form _configForm;
        private string _imagePath;

        private readonly ViewportCanvas _canvas;
        private readonly Label _statusLbl;
        private readonly Label _sizeLbl;
        private NoFocusButton _zoomResetBtn;
        private NoFocusButton _gridBtn;
        private NoFocusButton _rectBtn;
        private TrackBar _sizeSlider;
        private ContextMenuStrip _shapeMenu;
        private ToolStripDropDown _colorPopup;
        private Action<Color> _applyColor;
        private Color[] _palette;
        private readonly List<NoFocusButton> _colorPopupBtns = new List<NoFocusButton>();
        private Panel _spectrumPreview;
        private readonly List<NoFocusButton> _toolButtons = new List<NoFocusButton>();
        private readonly Panel _helpPanel;

        private readonly SnipConfig _cfg;
        private EditTool _tool = EditTool.Pen;
        private ShapeKind _shapeKind = ShapeKind.Rect;
        private GridMode _gridMode = GridMode.Off;
        private int _gridDivs = 3;
        private Color _color = Color.FromArgb(255, 59, 48);
        private float _strokeWidth = 3f;
        private float _zoom = 1.0f;
        private float _panX;
        private float _panY;
        private int _wheelAccum;
        private int _expL, _expT, _expR, _expB;
        private float _lastBoundsZoom = 1.0f;

        private bool _drawing;
        private bool _panning;
        private int _cropDragMode;
        private int _cropHoverHandle = -1;
        private Rectangle _cropOrigRect;
        private Point _cropDragStart;
        private Panel _cropBar;
        private Bitmap _preCropBase;
        private Bitmap _preCropOrig;
        private Rectangle _preCropRect;
        private Panel _preCropThumbPanel;
        private PictureBox _preCropThumbPic;
        private bool _rightDown;
        private bool _rightPanning;
        private bool _rightActionUsed;
        private Point _panMouseStart;
        private float _panStartX;
        private float _panStartY;

        private Point _startPt;
        private Point _lastPt;
        private Point _hoverPt = new Point(int.MinValue, int.MinValue);
        private Rectangle _cropRect = Rectangle.Empty;
        private readonly List<Point> _freehandPts = new List<Point>();

        public EditorForm(string imagePath, Bitmap initialBmp)
        {
            _cfg = SnipConfig.Load();
            _tool = _cfg.DefaultTool;
            _strokeWidth = _cfg.DefaultSize;
            _imagePath = imagePath;
            _baseBmp = new Bitmap(initialBmp);
            _origBmp = new Bitmap(initialBmp);

            _openEditors.RemoveAll(ed => ed == null || ed.IsDisposed);
            while (_openEditors.Count >= _cfg.MaxEditors)
            {
                EditorForm oldest = _openEditors[0];
                _openEditors.RemoveAt(0);
                try { if (oldest != null && !oldest.IsDisposed) oldest.Close(); } catch { }
            }
            _openEditors.Add(this);
            FormClosed += (s, e) =>
            {
                _openEditors.Remove(this);
                if (_baseBmp != null) _baseBmp.Dispose();
                if (_origBmp != null) _origBmp.Dispose();
            };
            if (_cfg.DualEditorMode && _openEditors.Count >= 2)
            {
                Rectangle dualWa = Screen.FromPoint(Cursor.Position).WorkingArea;
                int halfW = dualWa.Width / 2;
                EditorForm prevEd = _openEditors[_openEditors.Count - 2];
                if (prevEd != null && !prevEd.IsDisposed)
                {
                    prevEd.StartPosition = FormStartPosition.Manual;
                    prevEd.Bounds = new Rectangle(dualWa.Left, dualWa.Top, halfW, dualWa.Height);
                }
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(dualWa.Left + halfW, dualWa.Top, dualWa.Width - halfW, dualWa.Height);
            }

            Text = "FastSnip Editor — " + Path.GetFileName(imagePath);
            BackColor = Color.FromArgb(20, 20, 20);
            ForeColor = Color.White;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var toolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(0, _cfg.ToolbarHeight),
                BackColor = Color.FromArgb(16, 36, 72),
                Padding = new Padding(8, 11, 8, 6),
                WrapContents = true
            };

            _shapeMenu = new ContextMenuStrip
            {
                BackColor = Color.FromArgb(40, 40, 40),
                ForeColor = Color.White,
                ShowImageMargin = false,
                Font = new Font("Segoe UI", 12f)
            };
            _shapeMenu.MouseWheel += (s, e) =>
            {
                int count = _shapeMenu.Items.Count;
                if (count == 0) return;
                int sel = -1;
                for (int i = 0; i < count; i++)
                {
                    if (_shapeMenu.Items[i].Selected) { sel = i; break; }
                }
                int dir = e.Delta > 0 ? -1 : 1;
                int next = (sel < 0) ? 0 : (sel + dir + count) % count;
                _shapeMenu.Items[next].Select();
            };
            Action<string, string, ShapeKind> addShapeItem = (menuText, btnLabel, sk) =>
            {
                var mi = new ToolStripMenuItem(menuText)
                {
                    ForeColor = Color.White,
                    BackColor = Color.FromArgb(40, 40, 40),
                    Padding = new Padding(10, 8, 22, 8),
                    Tag = sk
                };
                mi.Click += (s, e) =>
                {
                    _shapeKind = sk;
                    if (_rectBtn != null) _rectBtn.Text = btnLabel;
                    SelectTool(EditTool.Rect);
                };
                _shapeMenu.Items.Add(mi);
            };
            addShapeItem("Rectangle", "Rect", ShapeKind.Rect);
            addShapeItem("Circle / Ellipse", "Circle", ShapeKind.Circle);
            addShapeItem("Rounded Rect", "Round", ShapeKind.RoundedRect);
            addShapeItem("Triangle", "Tri", ShapeKind.Triangle);
            addShapeItem("Straight Line", "Line", ShapeKind.Line);
            addShapeItem("Star", "Star", ShapeKind.Star);
            addShapeItem("Curly Brace { }", "Brace", ShapeKind.Brace);

            Action<string, EditTool> addTool = (label, t) =>
            {
                var btn = MakeBtn(label, t == _tool);
                btn.Tag = t;
                if (t == EditTool.Rect) _rectBtn = btn;
                btn.Click += (s, e) =>
                {
                    if (t == EditTool.Rect && _tool == EditTool.Rect)
                    {
                        ShowShapeMenu();
                        return;
                    }
                    if (_tool == EditTool.Crop && t == EditTool.Crop && _cropRect.Width >= 4 && _cropRect.Height >= 4)
                    {
                        ApplyCrop();
                        return;
                    }
                    SelectTool(t);
                };
                _toolButtons.Add(btn);
                toolbar.Controls.Add(btn);
            };

            addTool("Pen", EditTool.Pen);
            addTool("Arrow", EditTool.Arrow);
            addTool("Rect", EditTool.Rect);
            addTool("Mark", EditTool.Highlighter);
            addTool("Blur", EditTool.Blur);
            addTool("Eraser", EditTool.Eraser);
            addTool("Text", EditTool.Text);
            addTool("Step", EditTool.Step);
            addTool("Crop", EditTool.Crop);
            addTool("Ruler", EditTool.Ruler);

            toolbar.Controls.Add(new Panel { Width = 8, Height = 40 });

            _sizeLbl = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(210, 210, 210),
                Font = new Font("Segoe UI", 10f),
                Margin = new Padding(8, 12, 4, 0),
                Cursor = Cursors.Hand,
                Text = "Size: " + (int)_strokeWidth + "px"
            };
            toolbar.Controls.Add(_sizeLbl);

            _sizeSlider = new TrackBar
            {
                Minimum = 1,
                Maximum = 40,
                Value = Math.Max(1, Math.Min(40, (int)_strokeWidth)),
                Width = 140,
                Height = 32,
                TickStyle = TickStyle.None,
                AutoSize = false,
                TabStop = false,
                BackColor = Color.FromArgb(38, 38, 38)
            };
            _sizeSlider.ValueChanged += (s, e) =>
            {
                _strokeWidth = _sizeSlider.Value;
                _sizeLbl.Text = "Size: " + (int)_strokeWidth + "px";
                if (_selectedText != null)
                {
                    _selectedText.FontSize = Math.Max(8f, Math.Min(72f, 6f + _strokeWidth * 1.5f));
                }
                _canvas.Invalidate();
            };
            MouseEventHandler sizeWheel = (s, e) =>
            {
                int steps = e.Delta > 0 ? 1 : -1;
                AdjustThickness(steps);
            };
            _sizeLbl.MouseWheel += sizeWheel;
            _sizeSlider.MouseWheel += sizeWheel;

            var sizeHost = new ToolStripControlHost(_sizeSlider)
            {
                Margin = Padding.Empty,
                Padding = new Padding(6, 4, 6, 4),
                AutoSize = false,
                Size = new Size(152, 40)
            };
            var sizeDrop = new ToolStripDropDown
            {
                AutoClose = true,
                BackColor = Color.FromArgb(38, 38, 38),
                Padding = Padding.Empty
            };
            sizeDrop.Items.Add(sizeHost);
            _sizeLbl.Click += (s, e) =>
            {
                if (sizeDrop.Visible) { sizeDrop.Close(); return; }
                _sizeSlider.Value = Math.Max(1, Math.Min(40, (int)_strokeWidth));
                sizeDrop.Show(_sizeLbl, new Point(0, _sizeLbl.Height + 4));
            };

            _zoomResetBtn = MakeBtn("100%", false);
            _zoomResetBtn.Click += (s, e) => CenterImage(1.0f);
            toolbar.Controls.Add(_zoomResetBtn);

            var undoBtn = MakeBtn("Undo", false);
            undoBtn.Click += (s, e) => Undo();
            toolbar.Controls.Add(undoBtn);

            var clearBtn = MakeBtn("Clear", false);
            clearBtn.Click += (s, e) => ClearAll();
            toolbar.Controls.Add(clearBtn);

            var saveBtn = MakeBtn("Save", false);
            saveBtn.Click += (s, e) => SaveFile();
            toolbar.Controls.Add(saveBtn);

            var sntBtn = MakeBtn("Sn tool", false);
            sntBtn.BackColor = Color.FromArgb(128, 24, 38);
            sntBtn.Click += (s, e) => OpenCurrentInSnippingTool();
            toolbar.Controls.Add(sntBtn);

            var ocrBtn = MakeBtn("OCR", false);
            ocrBtn.Click += (s, e) => TriggerWinShiftT();
            toolbar.Controls.Add(ocrBtn);

            var folderBtn = MakeBtn("Folder", false);
            folderBtn.Click += (s, e) => OpenInFolder();
            toolbar.Controls.Add(folderBtn);

            var driveBtn = MakeBtn("Drive", false);
            driveBtn.Click += (s, e) => OpenInGoogleDrive();
            toolbar.Controls.Add(driveBtn);

            _draftBtn = MakeBtn("Nháp", false);
            _draftBtn.Click += (s, e) => ToggleDraft();
            toolbar.Controls.Add(_draftBtn);
            UpdateDraftButton();

            var cleanBtn = MakeBtn("Clean", false);
            cleanBtn.Click += (s, e) => RunCleanFolder();
            toolbar.Controls.Add(cleanBtn);

            _gridBtn = MakeBtn("Grid", false);
            _gridBtn.Click += (s, e) => CycleGrid();
            toolbar.Controls.Add(_gridBtn);

            var pinBtn = MakeBtn("Pin", false);
            pinBtn.Click += (s, e) => PinToScreen();
            toolbar.Controls.Add(pinBtn);

            var xbgBtn = MakeBtn("X BG", false);
            xbgBtn.Click += (s, e) =>
            {
                CopyToClipboard();
                try { Process.Start("https://bg0.dev"); } catch { }
            };
            toolbar.Controls.Add(xbgBtn);

            var prevShotBtn = MakeBtn("<", false);
            prevShotBtn.Click += (s, e) => StepRecentShot(-1);
            toolbar.Controls.Add(prevShotBtn);

            var nextShotBtn = MakeBtn(">", false);
            nextShotBtn.Click += (s, e) => StepRecentShot(1);
            toolbar.Controls.Add(nextShotBtn);

            var recentBtn = MakeBtn("Recent", false);
            recentBtn.Click += (s, e) => ShowRecentMenu(recentBtn);
            toolbar.Controls.Add(recentBtn);

            var helpBtn = MakeBtn("?", false);
            helpBtn.Click += (s, e) => ShowShortcutsWindow();
            toolbar.Controls.Add(helpBtn);

            var cfgBtn = MakeBtn("Cfg", false);
            cfgBtn.Click += (s, e) => ShowConfigForm();
            toolbar.Controls.Add(cfgBtn);

            _statusLbl = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(175, 175, 175),
                Font = new Font("Segoe UI", 10f),
                Margin = new Padding(8, 12, 0, 0),
                Text = _baseBmp.Width + "×" + _baseBmp.Height
            };
            toolbar.Controls.Add(_statusLbl);

            _canvas = new ViewportCanvas
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(20, 20, 20),
                Cursor = Cursors.Cross
            };
            _canvas.OnWheelAction = HandleWheel;
            _canvas.OnHWheelAction = delta => { _panX -= delta * 0.45f; ClampPan(); _canvas.SyncTransform(_zoom, _panX, _panY); _canvas.Invalidate(); };
            _canvas.OnDmMatrix = (z, px, py) =>
            {
                _zoom = Math.Max(0.5f, Math.Min(8.0f, z));
                _panX = px;
                _panY = py;
                if (Math.Abs(_zoom - _lastBoundsZoom) > 0.05f)
                {
                    _lastBoundsZoom = _zoom;
                    _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
                }
                _zoomResetBtn.Text = (int)Math.Round(_zoom * 100) + "%";
                _canvas.Invalidate();
            };
            _canvas.Resize += (s, e) => { ClampPan(); _canvas.SyncTransform(_zoom, _panX, _panY); _canvas.Invalidate(); };
            _canvas.Paint += Canvas_Paint;
            _canvas.MouseDown += Canvas_MouseDown;
            _canvas.MouseMove += Canvas_MouseMove;
            _canvas.MouseUp += Canvas_MouseUp;
            _canvas.MouseLeave += (s, e) => { _hoverPt = new Point(int.MinValue, int.MinValue); _canvas.Invalidate(); };
            _canvas.MouseDoubleClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (_tool == EditTool.Crop && _cropRect.Width >= 4 && _cropRect.Height >= 4)
                {
                    ApplyCrop();
                    return;
                }
                Point imgPt = ScreenToImage(e.Location);
                TextItem hit = HitTestText(imgPt);
                if (hit != null)
                    PromptEditText(hit);
            };

            _helpPanel = new Panel
            {
                Size = new Size(370, 290),
                BackColor = Color.FromArgb(36, 36, 36),
                BorderStyle = BorderStyle.FixedSingle,
                Visible = false
            };
            var helpText = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
                ForeColor = Color.FromArgb(235, 235, 235),
                Font = new Font("Segoe UI", 9.5f),
                Text =
                    "PHÍM TẮT & THAO TÁC NHANH\n\n" +
                    "• Single Right-Click     : Undo (Ctrl+Z)\n" +
                    "• Double Right-Click     : Clear All (gồm vùng lòi)\n" +
                    "• Giữ Phải + Click Trái  : Clear All (gồm vùng lòi)\n" +
                    "• Enter / Space          : Quay về Pen\n" +
                    "• Tắt / Chuyển cửa sổ    : Tự động Copy vào Clipboard\n" +
                    "• Click lại nút Rect     : Mở menu hình (Circle, Tri...)\n" +
                    "• Mũi tên Trái / Phải    : Đổi công cụ trên Toolbar\n" +
                    "• Giữ Chuột phải + Kéo   : Di chuyển ảnh (Pan)\n" +
                    "• Giữ Chuột phải + Lăn   : Đổi độ dày nét / Cỡ chữ\n" +
                    "• Con lăn / Pinch        : Zoom (50% – 800%)\n" +
                    "• Lướt 2 ngón Touchpad   : Pan mọi hướng\n" +
                    "• Ctrl+Z / Ctrl+Y        : Undo / Redo (" + _cfg.MaxUndoSteps + " bước)\n" +
                    "• G / 2..9               : Chia lưới đều | D : Đóng dấu Ruler\n" +
                    "• Ruler                  : Kéo thêm nhiều thước, kéo đầu mút nối góc, Del xóa\n" +
                    "• Ctrl+C                 : Copy  |  Ctrl+S : Lưu"
            };
            helpText.Click += (s, e) => _helpPanel.Visible = false;
            _helpPanel.Controls.Add(helpText);

            var leftWrap = new Panel
            {
                Dock = DockStyle.Left,
                Width = _cfg.CopyWidth,
                BackColor = Color.FromArgb(34, 34, 34)
            };

            var copyBtn = MakeBtn(_cfg.CopyText, false);
            copyBtn.Dock = DockStyle.Top;
            copyBtn.AutoSize = false;
            copyBtn.Width = _cfg.CopyWidth;
            copyBtn.Height = _cfg.CopyHeight;
            copyBtn.Margin = new Padding(0);
            copyBtn.BackColor = Color.FromArgb(40, 110, 60);
            copyBtn.Font = new Font("Segoe UI", _cfg.CopyFontSize, FontStyle.Bold);
            copyBtn.Click += (s, e) => CopyToClipboard();

            var leftBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.FromArgb(16, 36, 72),
                Padding = new Padding(6, 10, 6, 8)
            };

            Color[] palette =
            {
                Color.FromArgb(255, 59, 48),
                Color.FromArgb(255, 149, 0),
                Color.FromArgb(255, 214, 10),
                Color.FromArgb(48, 209, 88),
                Color.FromArgb(50, 173, 230),
                Color.FromArgb(10, 132, 255),
                Color.FromArgb(191, 90, 242),
                Color.White
            };
            var colorBtns = new List<NoFocusButton>();
            Action<Color> applyColor = chosen =>
            {
                _color = chosen;
                if (_selectedText != null)
                {
                    PushUndo(false);
                    _selectedText.Color = chosen;
                    _canvas.Invalidate();
                }
                foreach (var b in colorBtns)
                {
                    bool sel = (b.BackColor.ToArgb() == _color.ToArgb());
                    b.FlatAppearance.BorderSize = sel ? 2 : 1;
                    b.FlatAppearance.BorderColor = sel ? Color.White : Color.FromArgb(80, 80, 80);
                }
            };
            _palette = palette;
            _applyColor = applyColor;
            foreach (Color c in palette)
            {
                Color captured = c;
                var cb = new NoFocusButton
                {
                    Width = _cfg.ColorBoxSize,
                    Height = _cfg.ColorBoxSize,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = c,
                    Margin = new Padding(Math.Max(2, (_cfg.CopyWidth - 12 - _cfg.ColorBoxSize) / 2), 3, 0, 3),
                    Cursor = Cursors.Hand
                };
                cb.FlatAppearance.BorderSize = (c == _color) ? 2 : 1;
                cb.FlatAppearance.BorderColor = (c == _color) ? Color.White : Color.FromArgb(80, 80, 80);
                cb.Click += (s, e) => applyColor(captured);
                colorBtns.Add(cb);
                leftBar.Controls.Add(cb);
            }

            var customColorBtn = MakeBtn("•••", false);
            float btnScale = GetDpiScale(this);
            customColorBtn.AutoSize = false;
            customColorBtn.Width = (int)Math.Round(74 * btnScale);
            customColorBtn.Height = (int)Math.Round(36 * btnScale);
            customColorBtn.ForeColor = Color.White;
            customColorBtn.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            customColorBtn.Margin = new Padding(1, 8, 0, 0);
            customColorBtn.Click += (s, e) =>
            {
                using (var dlg = new ColorDialog { Color = _color, FullOpen = true })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        applyColor(dlg.Color);
                }
            };
            leftBar.Controls.Add(customColorBtn);

            MouseEventHandler colorWheel = (s, e) =>
            {
                var hme = e as HandledMouseEventArgs;
                if (hme != null)
                {
                    if (hme.Handled) return;
                    hme.Handled = true;
                }
                if (_palette == null || _palette.Length == 0) return;
                int curIdx = -1;
                for (int i = 0; i < _palette.Length; i++)
                {
                    if (_palette[i].ToArgb() == _color.ToArgb()) { curIdx = i; break; }
                }
                int dir = e.Delta > 0 ? -1 : 1;
                int next = (curIdx < 0) ? 0 : (curIdx + dir + _palette.Length) % _palette.Length;
                applyColor(_palette[next]);
            };
            leftBar.MouseWheel += colorWheel;
            leftWrap.MouseWheel += colorWheel;
            foreach (var cb in colorBtns) cb.MouseWheel += colorWheel;

            leftWrap.Controls.Add(leftBar);
            leftWrap.Controls.Add(copyBtn);

            EventHandler barEmptyCopy = (s, e) =>
            {
                CopyToClipboard();
                Control target = s as Control;
                Control flashPanel = (target == leftBar || target == leftWrap) ? (Control)leftBar : (Control)toolbar;
                Color origPanel = flashPanel.BackColor;
                Color origCopy = copyBtn.BackColor;
                flashPanel.BackColor = Color.FromArgb(46, 86, 58);
                copyBtn.BackColor = Color.FromArgb(62, 160, 92);
                var ft = new System.Windows.Forms.Timer { Interval = 160 };
                ft.Tick += (ts, te) =>
                {
                    ft.Stop();
                    ft.Dispose();
                    if (!IsDisposed)
                    {
                        flashPanel.BackColor = origPanel;
                        copyBtn.BackColor = origCopy;
                    }
                };
                ft.Start();
            };
            toolbar.Click += barEmptyCopy;
            leftBar.Click += barEmptyCopy;
            leftWrap.Click += barEmptyCopy;
            _sizeLbl.Click += barEmptyCopy;
            _statusLbl.Click += barEmptyCopy;

            Controls.Add(_helpPanel);
            Controls.Add(_canvas);
            Controls.Add(toolbar);
            Controls.Add(leftWrap);

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int winW = _cfg.EditorWidth > 0
                ? Math.Min(wa.Width, Math.Max(480, _cfg.EditorWidth))
                : Math.Max(640, (int)(wa.Width * (_cfg.EditorWidthPct / 100f)));
            int winH = _cfg.EditorHeight > 0
                ? Math.Min(wa.Height, Math.Max(360, _cfg.EditorHeight))
                : Math.Max(400, (int)(wa.Height * (_cfg.EditorHeightPct / 100f)));
            ClientSize = new Size(winW, winH);
            if (_cfg.EditorX >= 0 && _cfg.EditorY >= 0)
            {
                StartPosition = FormStartPosition.Manual;
                int sx = Math.Max(wa.Left, Math.Min(wa.Right - 200, _cfg.EditorX));
                int sy = Math.Max(wa.Top, Math.Min(wa.Bottom - 120, _cfg.EditorY));
                Location = new Point(sx, sy);
            }
            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            SyncDisplayCache();
            Deactivate += (s, e) =>
            {
                if (!_cfg.AutoCopyOnDeactivate) return;
                foreach (Form f in Application.OpenForms)
                {
                    if ((f is SnipOverlay || f is ScrollHudForm) && f.Visible) return;
                }
                CopyToClipboard();
            };
            FormClosing += (s, e) =>
            {
                CopyToClipboard();
                if (WindowState == FormWindowState.Normal)
                    SnipConfig.SaveEditorBounds(Location.X, Location.Y, ClientSize.Width, ClientSize.Height);
            };
        }

        private void RunConfigAction(string action)
        {
            if (string.IsNullOrEmpty(action)) return;
            switch (action.Trim().ToLowerInvariant())
            {
                case "undo": Undo(); break;
                case "pen": SelectTool(EditTool.Pen); break;
                case "copy": CopyToClipboard(); break;
                case "clear": ClearAll(); break;
                case "none": break;
            }
        }

        private void ToggleHelp()
        {
            _helpPanel.Location = new Point(Math.Max(8, ClientSize.Width - _helpPanel.Width - 16), 68);
            _helpPanel.Visible = !_helpPanel.Visible;
            if (_helpPanel.Visible) _helpPanel.BringToFront();
        }

        private float GetEffectiveDpi()
        {
            if (_cfg.ScreenDpi > 10f) return _cfg.ScreenDpi;
            return (_baseBmp != null && _baseBmp.HorizontalResolution > 10f) ? _baseBmp.HorizontalResolution : 96f;
        }

        private void CycleGrid()
        {
            _gridMode = (GridMode)(((int)_gridMode + 1) % 4);
            UpdateGridButton();
            _canvas.Invalidate();
        }

        private void UpdateGridButton()
        {
            if (_gridMode == GridMode.Off)
            {
                _gridBtn.Text = "Grid";
                _gridBtn.BackColor = Color.FromArgb(50, 50, 50);
            }
            else
            {
                string tag = _gridMode == GridMode.Both ? (_gridDivs + "×" + _gridDivs)
                    : (_gridMode == GridMode.Vertical ? ("|" + _gridDivs) : ("—" + _gridDivs));
                _gridBtn.Text = "Grid " + tag;
                _gridBtn.BackColor = Color.FromArgb(0, 120, 212);
            }
        }

        private static Point SnapRulerEnd(Point start, Point cur)
        {
            if ((ModifierKeys & Keys.Shift) == 0) return cur;
            double dx = cur.X - start.X;
            double dy = cur.Y - start.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 2.0) return cur;
            double angle = Math.Atan2(dy, dx);
            double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
            return new Point(
                start.X + (int)Math.Round(Math.Cos(snapped) * dist),
                start.Y + (int)Math.Round(Math.Sin(snapped) * dist));
        }

        private Point SnapRulerPoint(Point raw, RulerItem ignoreRuler, Point? angleAnchor)
        {
            float snapDist = Math.Max(4f, 10f / _zoom);
            float bestDistSq = snapDist * snapDist;
            Point? snappedPt = null;
            foreach (var r in _rulers)
            {
                if (r == ignoreRuler) continue;
                foreach (var pt in new[] { r.Start, r.End })
                {
                    float dx = raw.X - pt.X;
                    float dy = raw.Y - pt.Y;
                    float d2 = dx * dx + dy * dy;
                    if (d2 <= bestDistSq)
                    {
                        bestDistSq = d2;
                        snappedPt = pt;
                    }
                }
            }
            if (snappedPt.HasValue) return snappedPt.Value;
            if (angleAnchor.HasValue) return SnapRulerEnd(angleAnchor.Value, raw);
            return raw;
        }

        private bool HitTestRuler(PointF screenPt, out RulerItem hit, out int part)
        {
            const float endTolSq = 100f;
            const float segTolSq = 64f;
            for (int i = _rulers.Count - 1; i >= 0; i--)
            {
                var r = _rulers[i];
                float x1 = _panX + r.Start.X * _zoom;
                float y1 = _panY + r.Start.Y * _zoom;
                float x2 = _panX + r.End.X * _zoom;
                float y2 = _panY + r.End.Y * _zoom;

                if ((screenPt.X - x1) * (screenPt.X - x1) + (screenPt.Y - y1) * (screenPt.Y - y1) <= endTolSq)
                {
                    hit = r; part = 1; return true;
                }
                if ((screenPt.X - x2) * (screenPt.X - x2) + (screenPt.Y - y2) * (screenPt.Y - y2) <= endTolSq)
                {
                    hit = r; part = 2; return true;
                }

                float vx = x2 - x1, vy = y2 - y1;
                float len2 = vx * vx + vy * vy;
                if (len2 > 1f)
                {
                    float t = Math.Max(0f, Math.Min(1f, ((screenPt.X - x1) * vx + (screenPt.Y - y1) * vy) / len2));
                    float px = x1 + t * vx, py = y1 + t * vy;
                    if ((screenPt.X - px) * (screenPt.X - px) + (screenPt.Y - py) * (screenPt.Y - py) <= segTolSq)
                    {
                        hit = r; part = 3; return true;
                    }
                }
            }
            hit = null; part = 0; return false;
        }

        private void UpdateRulerStatus()
        {
            if (_rulers.Count == 0)
            {
                if (_baseBmp != null) _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height;
                return;
            }
            float dpi = GetEffectiveDpi();
            RulerItem cur = _activeRuler ?? _rulers[_rulers.Count - 1];
            float dx = cur.End.X - cur.Start.X;
            float dy = cur.End.Y - cur.Start.Y;
            float distPx = (float)Math.Sqrt(dx * dx + dy * dy);
            float cm = distPx * 2.54f / dpi;
            double deg = Math.Abs(Math.Atan2(-dy, dx) * 180.0 / Math.PI);
            string msg = string.Format("{0:0.00} cm · ∠{1:0.0}° ({2:0} px)", cm, deg, distPx);

            if (_rulers.Count > 1)
            {
                double totalPx = 0;
                foreach (var r in _rulers)
                {
                    double rdx = r.End.X - r.Start.X;
                    double rdy = r.End.Y - r.Start.Y;
                    totalPx += Math.Sqrt(rdx * rdx + rdy * rdy);
                }
                double totalCm = totalPx * 2.54 / dpi;
                msg += string.Format("  |  Σ {0:0.00} cm ({1:0} px, {2} thước)", totalCm, totalPx, _rulers.Count);
                if (_rulers.Count == 2)
                {
                    double len0 = Math.Sqrt(Math.Pow(_rulers[0].End.X - _rulers[0].Start.X, 2) + Math.Pow(_rulers[0].End.Y - _rulers[0].Start.Y, 2));
                    double len1 = Math.Sqrt(Math.Pow(_rulers[1].End.X - _rulers[1].Start.X, 2) + Math.Pow(_rulers[1].End.Y - _rulers[1].Start.Y, 2));
                    double minL = Math.Min(len0, len1);
                    double maxL = Math.Max(len0, len1);
                    if (minL >= 2.0) msg += string.Format(" · tỉ lệ 1:{0:0.00}", maxL / minL);
                }
            }
            _statusLbl.Text = msg;
        }

        private void PinToScreen()
        {
            Bitmap bmp = RenderExportBitmap();
            var pin = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                TopMost = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterScreen,
                ClientSize = bmp.Size,
                BackgroundImage = bmp,
                BackgroundImageLayout = ImageLayout.Stretch,
                Cursor = Cursors.SizeAll
            };
            bool dragging = false;
            Point dragStart = Point.Empty;
            pin.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; }
                else if (e.Button == MouseButtons.Right) pin.Close();
            };
            pin.MouseMove += (s, e) =>
            {
                if (dragging)
                    pin.Location = new Point(pin.Left + e.X - dragStart.X, pin.Top + e.Y - dragStart.Y);
            };
            pin.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) dragging = false; };
            pin.DoubleClick += (s, e) => pin.Close();
            pin.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) pin.Close(); };
            pin.MouseWheel += (s, e) =>
            {
                double next = pin.Opacity + (e.Delta > 0 ? 0.1 : -0.1);
                pin.Opacity = Math.Max(0.2, Math.Min(1.0, next));
            };
            pin.FormClosed += (s, e) => bmp.Dispose();
            pin.Show();
        }

        private void StampRulerToBitmap()
        {
            if (_rulers.Count == 0) return;
            PushUndo(false);
            using (Graphics g = Graphics.FromImage(_baseBmp))
                DrawRulerOverlay(g, 0f, 0f, 1f, false);
            _rulers.Clear();
            _activeRuler = null;
            _braces.Clear();
            _activeBrace = null;
            SyncDisplayCache();
            _canvas.Invalidate();
            _statusLbl.Text = "Ruler(s) stamped!";
        }

        private void SelectTool(EditTool t)
        {
            _tool = t;
            if (_tool == EditTool.Crop && (_cropRect.Width < 4 || _cropRect.Height < 4))
                _cropRect = new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height);
            _cropDragMode = 0;
            UpdateCropBar();
            foreach (var b in _toolButtons)
                b.BackColor = ((EditTool)b.Tag == _tool) ? Color.FromArgb(0, 120, 212) : Color.FromArgb(50, 50, 50);
            _canvas.Cursor = (_tool == EditTool.Text) ? Cursors.IBeam : Cursors.Cross;
            _canvas.Invalidate();
        }

        private void StepTool(int dir)
        {
            EditTool[] order =
            {
                EditTool.Pen, EditTool.Arrow, EditTool.Rect, EditTool.Highlighter,
                EditTool.Blur, EditTool.Eraser, EditTool.Text, EditTool.Crop, EditTool.Ruler
            };
            int idx = Array.IndexOf(order, _tool);
            if (idx < 0) idx = 0;
            idx = (idx + dir + order.Length) % order.Length;
            SelectTool(order[idx]);
        }

        private void SyncDisplayCache()
        {
            if (_baseBmp == null) return;
            if (_dispDc == IntPtr.Zero || _dispSize != _baseBmp.Size)
            {
                ReleaseDisplayCache();
                IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
                try
                {
                    _dispDc = Native.CreateCompatibleDC(hdcScreen);
                    _dispHbmp = Native.CreateCompatibleBitmap(hdcScreen, _baseBmp.Width, _baseBmp.Height);
                    _dispOldBmp = Native.SelectObject(_dispDc, _dispHbmp);
                    _dispSize = _baseBmp.Size;
                }
                finally
                {
                    Native.ReleaseDC(IntPtr.Zero, hdcScreen);
                }
            }
            using (Graphics g = Graphics.FromHdc(_dispDc))
                g.DrawImageUnscaled(_baseBmp, 0, 0);
        }

        private void ReleaseDisplayCache()
        {
            if (_dispDc != IntPtr.Zero)
            {
                if (_dispOldBmp != IntPtr.Zero)
                {
                    Native.SelectObject(_dispDc, _dispOldBmp);
                    _dispOldBmp = IntPtr.Zero;
                }
                if (_dispHbmp != IntPtr.Zero)
                {
                    Native.DeleteObject(_dispHbmp);
                    _dispHbmp = IntPtr.Zero;
                }
                Native.DeleteDC(_dispDc);
                _dispDc = IntPtr.Zero;
            }
        }

        private void EnsureBackBuffer(Size sz)
        {
            if (sz.Width <= 0 || sz.Height <= 0) return;
            if (_backDc != IntPtr.Zero && _backSize == sz) return;
            ReleaseBackBuffer();
            IntPtr hdcScreen = Native.GetDC(IntPtr.Zero);
            try
            {
                _backDc = Native.CreateCompatibleDC(hdcScreen);
                _backHbmp = Native.CreateCompatibleBitmap(hdcScreen, sz.Width, sz.Height);
                _backOldBmp = Native.SelectObject(_backDc, _backHbmp);
                _backSize = sz;
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, hdcScreen);
            }
        }

        private void ReleaseBackBuffer()
        {
            if (_backDc != IntPtr.Zero)
            {
                if (_backOldBmp != IntPtr.Zero)
                {
                    Native.SelectObject(_backDc, _backOldBmp);
                    _backOldBmp = IntPtr.Zero;
                }
                if (_backHbmp != IntPtr.Zero)
                {
                    Native.DeleteObject(_backHbmp);
                    _backHbmp = IntPtr.Zero;
                }
                Native.DeleteDC(_backDc);
                _backDc = IntPtr.Zero;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            float fitZoom = 1.0f;
            if (_baseBmp != null && _canvas.ClientSize.Width > 0 && _canvas.ClientSize.Height > 0)
            {
                float pad = 16f * (DeviceDpi / 96f);
                float zw = (_canvas.ClientSize.Width - pad) / (float)_baseBmp.Width;
                float zh = (_canvas.ClientSize.Height - pad) / (float)_baseBmp.Height;
                fitZoom = Math.Min(1.0f, Math.Min(zw, zh));
                fitZoom = Math.Max(_cfg.MinZoom, fitZoom);
            }
            CenterImage(fitZoom);
        }

        private void CenterImage(float targetZoom)
        {
            _zoom = targetZoom;
            _lastBoundsZoom = _zoom;
            _panX = (_canvas.ClientSize.Width - _baseBmp.Width * _zoom) / 2f;
            _panY = (_canvas.ClientSize.Height - _baseBmp.Height * _zoom) / 2f;
            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            _canvas.SyncTransform(_zoom, _panX, _panY);
            _zoomResetBtn.Text = (int)Math.Round(_zoom * 100) + "%";
            UpdateCropBar();
            _canvas.Invalidate();
        }

        private NoFocusButton MakeBtn(string text, bool active)
        {
            var b = new NoFocusButton
            {
                Text = text,
                AutoSize = true,
                Height = _cfg.ToolbarBtnHeight,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = active ? Color.FromArgb(0, 120, 212) : Color.FromArgb(50, 50, 50),
                Font = new Font("Segoe UI", _cfg.ToolbarFontSize, FontStyle.Regular),
                Padding = new Padding(7, 0, 7, 0),
                Margin = new Padding(3, 1, 3, 0),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private Point ScreenToImage(Point pt)
        {
            int ix = (int)Math.Floor((pt.X - _panX) / _zoom);
            int iy = (int)Math.Floor((pt.Y - _panY) / _zoom);
            return new Point(ix, iy);
        }

        private Point ImageToScreen(Point imgPt)
        {
            return new Point(
                (int)Math.Round(_panX + imgPt.X * _zoom),
                (int)Math.Round(_panY + imgPt.Y * _zoom));
        }

        private void HandleWheel(int delta, bool ctrl, bool rbtn, int deviceType, Point anchor)
        {
            if (rbtn)
            {
                _rightActionUsed = true;
                _wheelAccum += delta;
                int steps = _wheelAccum / 120;
                if (steps == 0 && Math.Abs(_wheelAccum) >= 40)
                {
                    steps = _wheelAccum > 0 ? 1 : -1;
                    _wheelAccum = 0;
                }
                else if (steps != 0)
                {
                    _wheelAccum -= steps * 120;
                }
                if (steps != 0)
                {
                    TextItem targetText = _selectedText ?? HitTestText(ScreenToImage(anchor));
                    if (targetText != null)
                    {
                        targetText.FontSize = Math.Max(8f, Math.Min(72f, targetText.FontSize + steps * 2f));
                        _sizeLbl.Text = "Text: " + (int)targetText.FontSize + "pt";
                        _canvas.Invalidate();
                    }
                    else
                    {
                        float d = (_strokeWidth >= 10f) ? steps * 2f : steps * 1f;
                        _strokeWidth = Math.Max(1f, Math.Min(40f, _strokeWidth + d));
                        _sizeLbl.Text = "Size: " + (int)_strokeWidth + "px";
                        _canvas.Invalidate();
                    }
                }
                return;
            }

            float factor = (float)Math.Pow(1.08, delta / 120.0);
            SetZoom(_zoom * factor, anchor);
        }

        private void ClampPan()
        {
            if (_baseBmp == null || _canvas == null) return;
            float cw = _canvas.ClientSize.Width;
            float ch = _canvas.ClientSize.Height;
            float dw = _baseBmp.Width * _zoom;
            float dh = _baseBmp.Height * _zoom;
            if (cw <= 0 || ch <= 0) return;

            float minX = cw * 0.5f - dw;
            float maxX = cw * 0.5f;
            float minY = ch * 0.5f - dh;
            float maxY = ch * 0.5f;

            _panX = Math.Max(minX, Math.Min(maxX, _panX));
            _panY = Math.Max(minY, Math.Min(maxY, _panY));
        }

        private void SetZoom(float newZoom, Point anchor)
        {
            newZoom = Math.Max(_cfg.MinZoom, Math.Min(_cfg.MaxZoom, newZoom));
            if (Math.Abs(newZoom - _zoom) < 0.001f) return;

            float imgX = (anchor.X - _panX) / _zoom;
            float imgY = (anchor.Y - _panY) / _zoom;

            _zoom = newZoom;
            _lastBoundsZoom = _zoom;
            _panX = anchor.X - imgX * _zoom;
            _panY = anchor.Y - imgY * _zoom;
            ClampPan();
            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            _canvas.SyncTransform(_zoom, _panX, _panY);

            _zoomResetBtn.Text = (int)Math.Round(_zoom * 100) + "%";
            UpdateCropBar();
            _canvas.Invalidate();
        }

        private static List<TextItem> CloneTexts(List<TextItem> src)
        {
            var list = new List<TextItem>(src.Count);
            foreach (var t in src) list.Add(t.Clone());
            return list;
        }

        private static void ClearUndoEntries(List<UndoEntry> list)
        {
            foreach (var e in list) e.Dispose();
            list.Clear();
        }

        private void PushUndo(bool includeOrig)
        {
            ClearUndoEntries(_redoList);
            if (_undoList.Count >= _cfg.MaxUndoSteps)
            {
                _undoList[0].Dispose();
                _undoList.RemoveAt(0);
            }
            _undoList.Add(new UndoEntry(new Bitmap(_baseBmp), includeOrig ? new Bitmap(_origBmp) : null, CloneTexts(_texts), _expL, _expT, _expR, _expB));
        }

        private void Undo()
        {
            if (_undoList.Count == 0) return;
            int idx = _undoList.Count - 1;
            UndoEntry entry = _undoList[idx];
            _undoList.RemoveAt(idx);

            _redoList.Add(new UndoEntry(new Bitmap(_baseBmp), new Bitmap(_origBmp), CloneTexts(_texts), _expL, _expT, _expR, _expB));
            if (_redoList.Count > _cfg.MaxUndoSteps)
            {
                _redoList[0].Dispose();
                _redoList.RemoveAt(0);
            }

            ApplyUndoEntry(entry, "Undone");
            if (_preCropBase != null && _baseBmp.Size == _preCropBase.Size)
                HidePreCropThumb(true);
            UpdateCropBar();
        }

        private void Redo()
        {
            if (_redoList.Count == 0) return;
            int idx = _redoList.Count - 1;
            UndoEntry entry = _redoList[idx];
            _redoList.RemoveAt(idx);

            _undoList.Add(new UndoEntry(new Bitmap(_baseBmp), new Bitmap(_origBmp), CloneTexts(_texts), _expL, _expT, _expR, _expB));
            if (_undoList.Count > _cfg.MaxUndoSteps)
            {
                _undoList[0].Dispose();
                _undoList.RemoveAt(0);
            }

            ApplyUndoEntry(entry, "Redone");
            if (_preCropBase != null && _baseBmp.Size == _preCropBase.Size)
                HidePreCropThumb(true);
            UpdateCropBar();
        }

        private void ApplyUndoEntry(UndoEntry entry, string label)
        {
            int dx = entry.ExpL - _expL;
            int dy = entry.ExpT - _expT;
            _baseBmp.Dispose();
            _baseBmp = entry.BaseBmp;
            if (entry.OrigBmp != null)
            {
                _origBmp.Dispose();
                _origBmp = entry.OrigBmp;
            }
            _texts.Clear();
            if (entry.Texts != null) _texts.AddRange(entry.Texts);
            _selectedText = null;
            _expL = entry.ExpL;
            _expT = entry.ExpT;
            _expR = entry.ExpR;
            _expB = entry.ExpB;
            if (dx != 0 || dy != 0)
            {
                _panX -= dx * _zoom;
                _panY -= dy * _zoom;
                _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
                _canvas.SyncTransform(_zoom, _panX, _panY);
            }
            _cropRect = Rectangle.Empty;
            SyncDisplayCache();
            _canvas.Invalidate();
            _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · " + label;
        }

        private void ClearAll()
        {
            bool hasExpanded = (_expL > 0 || _expT > 0 || _expR > 0 || _expB > 0);
            PushUndo(hasExpanded);

            if (hasExpanded)
            {
                int origW = Math.Max(1, _origBmp.Width - _expL - _expR);
                int origH = Math.Max(1, _origBmp.Height - _expT - _expB);
                var origRect = new Rectangle(_expL, _expT, origW, origH);
                Bitmap cleanOrig = _origBmp.Clone(origRect, PixelFormat.Format32bppArgb);
                Bitmap cleanBase = new Bitmap(cleanOrig);
                _baseBmp.Dispose();
                _origBmp.Dispose();
                _baseBmp = cleanBase;
                _origBmp = cleanOrig;
                _panX += _expL * _zoom;
                _panY += _expT * _zoom;
                _expL = _expT = _expR = _expB = 0;
                _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
                _canvas.SyncTransform(_zoom, _panX, _panY);
            }
            else
            {
                using (Graphics g = Graphics.FromImage(_baseBmp))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(_origBmp, 0, 0);
                }
            }

            _texts.Clear();
            _selectedText = null;
            _braces.Clear();
            _activeBrace = null;
            _rulers.Clear();
            _activeRuler = null;
            _braces.Clear();
            _activeBrace = null;
            _stepCounter = 1;
            _cropRect = Rectangle.Empty;
            SyncDisplayCache();
            _canvas.Invalidate();
            _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Cleared";
        }

        private Bitmap RenderExportBitmap()
        {
            return RenderExportBitmap(true);
        }

        private Bitmap RenderExportBitmap(bool applyCrop)
        {
            var export = new Bitmap(_baseBmp);
            if (_texts.Count > 0 || _braces.Count > 0)
            {
                using (Graphics g = Graphics.FromImage(export))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    foreach (var b in _braces)
                        DrawBrace(g, b.Start, b.End, b.Flipped, b.Color, b.Width);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    foreach (var t in _texts)
                    {
                        using (var f = new Font("Segoe UI", t.FontSize, FontStyle.Bold))
                        using (var br = new SolidBrush(t.Color))
                            g.DrawString(t.Text, f, br, t.X, t.Y);
                    }
                }
            }
            if (applyCrop && _cropRect.Width >= 4 && _cropRect.Height >= 4)
            {
                Rectangle r = _cropRect;
                r.Intersect(new Rectangle(0, 0, export.Width, export.Height));
                if (r.Width >= 4 && r.Height >= 4 &&
                    (r.X > 0 || r.Y > 0 || r.Width < export.Width || r.Height < export.Height))
                {
                    Bitmap cropped = export.Clone(r, PixelFormat.Format32bppArgb);
                    export.Dispose();
                    return cropped;
                }
            }
            return export;
        }

        private void ApplyCrop()
        {
            Rectangle r = _cropRect;
            r.Intersect(new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height));
            if (r.Width < 4 || r.Height < 4) return;

            PushUndo(true);
            using (Bitmap baked = RenderExportBitmap(false))
            {
                Bitmap croppedBase = baked.Clone(r, PixelFormat.Format32bppArgb);
                Bitmap croppedOrig = _origBmp.Clone(r, PixelFormat.Format32bppArgb);
                if (_preCropBase == null)
                {
                    _preCropBase = new Bitmap(_baseBmp);
                    _preCropOrig = new Bitmap(_origBmp);
                    _preCropRect = r;
                }
                _baseBmp.Dispose();
                _origBmp.Dispose();
                _baseBmp = croppedBase;
                _origBmp = croppedOrig;
            }
            _texts.Clear();
            _selectedText = null;
            _braces.Clear();
            _activeBrace = null;
            _expL = _expT = _expR = _expB = 0;
            _cropRect = Rectangle.Empty;
            _cropDragMode = 0;
            UpdateCropBar();
            ShowPreCropThumb();

            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            SyncDisplayCache();
            CenterImage(_zoom);
            _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Cropped";
        }

        private void ShowPreCropThumb()
        {
            if (_preCropBase == null) return;
            int tw = _cfg.CropThumbWidth;
            int th = Math.Max(36, Math.Min(86, (int)Math.Round(tw * (double)_preCropBase.Height / Math.Max(1, _preCropBase.Width))));
            if (_preCropThumbPanel == null)
            {
                _preCropThumbPanel = new Panel
                {
                    BackColor = Color.FromArgb(30, 30, 36),
                    Padding = new Padding(2),
                    Cursor = Cursors.Hand,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right
                };
                _preCropThumbPic = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = Color.FromArgb(18, 18, 22),
                    Cursor = Cursors.Hand
                };
                var lbl = new Label
                {
                    Dock = DockStyle.Bottom,
                    Height = 16,
                    Text = "↩ Ảnh gốc",
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.FromArgb(220, 235, 255),
                    BackColor = Color.FromArgb(0, 95, 175),
                    Font = new Font("Segoe UI", 7.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                EventHandler onRestore = (s, e) => RestorePreCropImage();
                _preCropThumbPanel.Click += onRestore;
                _preCropThumbPic.Click += onRestore;
                lbl.Click += onRestore;
                _preCropThumbPanel.Controls.Add(_preCropThumbPic);
                _preCropThumbPanel.Controls.Add(lbl);
                _canvas.Controls.Add(_preCropThumbPanel);
            }
            if (_preCropThumbPic.Image != null) { _preCropThumbPic.Image.Dispose(); _preCropThumbPic.Image = null; }
            _preCropThumbPic.Image = new Bitmap(_preCropBase, new Size(tw, th));
            _preCropThumbPanel.Size = new Size(tw + 4, th + 20);
            _preCropThumbPanel.Location = new Point(Math.Max(6, _canvas.Width - _preCropThumbPanel.Width - 10), 10);
            _preCropThumbPanel.Visible = true;
            _preCropThumbPanel.BringToFront();
        }

        private void HidePreCropThumb(bool disposeBitmaps)
        {
            if (_preCropThumbPanel != null) _preCropThumbPanel.Visible = false;
            if (_preCropThumbPic != null && _preCropThumbPic.Image != null)
            {
                _preCropThumbPic.Image.Dispose();
                _preCropThumbPic.Image = null;
            }
            if (disposeBitmaps)
            {
                if (_preCropBase != null) { _preCropBase.Dispose(); _preCropBase = null; }
                if (_preCropOrig != null) { _preCropOrig.Dispose(); _preCropOrig = null; }
            }
        }

        private void RestorePreCropImage()
        {
            if (_preCropBase == null || _preCropOrig == null) return;
            PushUndo(true);
            _baseBmp.Dispose();
            _origBmp.Dispose();
            _baseBmp = _preCropBase;
            _origBmp = _preCropOrig;
            _preCropBase = null;
            _preCropOrig = null;
            _cropRect = _preCropRect;
            HidePreCropThumb(false);
            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            SyncDisplayCache();
            CenterImage(_zoom);
            UpdateCropBar();
            _canvas.Invalidate();
            _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Restored";
        }

        private static bool IsNearlySameImage(Bitmap a, Image bImg)
        {
            if (a == null || bImg == null || a.Width != bImg.Width || a.Height != bImg.Height)
                return false;
            using (var b = new Bitmap(bImg.Width, bImg.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                    g.DrawImageUnscaled(bImg, 0, 0);
                var rect = new Rectangle(0, 0, a.Width, a.Height);
                BitmapData da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                BitmapData db = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int w = a.Width, h = a.Height;
                    int strideA = da.Stride, strideB = db.Stride;
                    int diffPixels = 0;
                    unsafe
                    {
                        byte* pa0 = (byte*)da.Scan0;
                        byte* pb0 = (byte*)db.Scan0;
                        for (int y = 0; y < h; y++)
                        {
                            byte* pa = pa0 + y * strideA;
                            byte* pb = pb0 + y * strideB;
                            for (int x = 0; x < w; x++)
                            {
                                int idx = x * 4;
                                if (Math.Abs(pa[idx] - pb[idx]) > 2 ||
                                    Math.Abs(pa[idx + 1] - pb[idx + 1]) > 2 ||
                                    Math.Abs(pa[idx + 2] - pb[idx + 2]) > 2)
                                {
                                    if (++diffPixels > 4) return false;
                                }
                            }
                        }
                    }
                    return true;
                }
                finally
                {
                    a.UnlockBits(da);
                    b.UnlockBits(db);
                }
            }
        }

        private void CopyToClipboard()
        {
            int now = Environment.TickCount;
            if (unchecked(now - _lastCopyTick) < 180) return;
            _lastCopyTick = now;

            using (Bitmap export = RenderExportBitmap())
            {
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        using (Image cur = Clipboard.GetImage())
                        {
                            if (IsNearlySameImage(export, cur))
                            {
                                _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Unchanged";
                                return;
                            }
                        }
                    }
                }
                catch { }

                for (int i = 0; i < 5; i++)
                {
                    try
                    {
                        Clipboard.SetImage(export);
                        _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Copied";
                        return;
                    }
                    catch (ExternalException)
                    {
                        Thread.Sleep(10);
                    }
                }
            }
        }

        private void SaveFile()
        {
            try
            {
                using (Bitmap export = RenderExportBitmap())
                    export.Save(_imagePath, ImageFormat.Png);
                _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " · Saved";
            }
            catch { }
        }

        private void AdjustThickness(int steps)
        {
            if (steps == 0) return;
            float d = (_strokeWidth >= 10f) ? steps * 2f : steps * 1f;
            float next = Math.Max(1f, Math.Min(40f, _strokeWidth + d));
            _strokeWidth = next;
            if (_sizeSlider != null && _sizeSlider.Value != (int)next)
                _sizeSlider.Value = Math.Max(1, Math.Min(40, (int)next));
            _sizeLbl.Text = "Size: " + (int)_strokeWidth + "px";
            _canvas.Invalidate();
        }

        private void StepRecentShot(int dir)
        {
            List<string> paths = ToastForm.GetRecentPaths();
            if (paths.Count == 0) return;
            int idx = paths.FindIndex(p => string.Equals(p, _imagePath, StringComparison.OrdinalIgnoreCase));
            int next = (idx < 0) ? 0 : (idx + dir + paths.Count) % paths.Count;
            string target = paths[next];
            if (!File.Exists(target)) return;
            try
            {
                using (var fs = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var img = Image.FromStream(fs))
                {
                    if (_baseBmp != null) _baseBmp.Dispose();
                    if (_origBmp != null) _origBmp.Dispose();
                    _baseBmp = new Bitmap(img);
                    _origBmp = new Bitmap(img);
                    _imagePath = target;
                    UpdateDraftButton();
                    _zoom = 1f;
                    _panX = 0f;
                    _panY = 0f;
                    Text = "FastSnip Editor — " + Path.GetFileName(target);
                    _statusLbl.Text = _baseBmp.Width + "×" + _baseBmp.Height + " (" + (next + 1) + "/" + paths.Count + ")";
                    _canvas.Invalidate();
                }
            }
            catch { }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (e.KeyChar == '?' && !(ActiveControl is TextBox))
            {
                ShowShortcutsWindow();
                e.Handled = true;
                return;
            }
            base.OnKeyPress(e);
        }

        private bool IsNearScreenEdge(Point screenPt)
        {
            Rectangle sb = Screen.FromPoint(screenPt).Bounds;
            int margin = _cfg != null ? _cfg.EdgeCopyMargin : 10;
            return screenPt.X <= sb.Left + margin ||
                   screenPt.X >= sb.Right - margin ||
                   screenPt.Y <= sb.Top + margin ||
                   screenPt.Y >= sb.Bottom - margin;
        }

        private static float GetDpiScale(Control c)
        {
            if (c != null)
            {
                using (Graphics g = c.CreateGraphics())
                {
                    return g.DpiX / 96f;
                }
            }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                return g.DpiX / 96f;
            }
        }

        private void ShowShortcutsWindow()
        {
            if (_shortcutsForm != null && !_shortcutsForm.IsDisposed)
            {
                _shortcutsForm.BringToFront();
                _shortcutsForm.Activate();
                return;
            }
            SnipConfig cfg = SnipConfig.Load();
            float scale = GetDpiScale(this);
            Func<int, int> S = px => (int)Math.Round(px * scale);

            var dlg = new Form
            {
                Text = "FastSnip — Shortcuts & Guide",
                Size = new Size(S(860), S(660)),
                MinimumSize = new Size(S(560), S(420)),
                StartPosition = FormStartPosition.CenterScreen,
                AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Color.FromArgb(18, 22, 32),
                ForeColor = Color.FromArgb(235, 240, 250),
                MinimizeBox = false,
                MaximizeBox = true,
                ShowInTaskbar = false,
                TopMost = true
            };
            _shortcutsForm = dlg;
            dlg.Load += (s, e) =>
            {
                int dark = 1;
                Native.DwmSetWindowAttribute(dlg.Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            };

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.FromArgb(22, 28, 42),
                Padding = new Padding(S(18), S(12), S(18), S(12))
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var title = new Label
            {
                Text = "FastSnip Shortcuts Map",
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, S(12), 0)
            };
            var mapBtn = new Button
            {
                Text = "Edit Config & Keymap...",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Right,
                Padding = new Padding(S(14), S(6), S(14), S(6)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            mapBtn.FlatAppearance.BorderSize = 0;
            mapBtn.Click += (s, e) => { dlg.Close(); ShowConfigForm(); };
            header.Controls.Add(title, 0, 0);
            header.Controls.Add(mapBtn, 1, 0);

            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                ColumnHeadersVisible = false,
                BorderStyle = BorderStyle.None,
                BackgroundColor = Color.FromArgb(18, 22, 32),
                GridColor = Color.FromArgb(30, 36, 52),
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                Font = new Font("Segoe UI", 9.5f)
            };
            grid.DefaultCellStyle.BackColor = Color.FromArgb(20, 25, 36);
            grid.DefaultCellStyle.ForeColor = Color.FromArgb(225, 232, 245);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(32, 46, 74);
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.DefaultCellStyle.Padding = new Padding(S(12), S(8), S(12), S(8));
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(24, 30, 44);
            grid.RowTemplate.Height = S(36);

            var colKey = new DataGridViewTextBoxColumn
            {
                AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells
            };
            colKey.DefaultCellStyle.Font = new Font("Consolas", 9.5f, FontStyle.Bold);
            colKey.DefaultCellStyle.ForeColor = Color.FromArgb(96, 165, 250);
            colKey.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            var colDesc = new DataGridViewTextBoxColumn
            {
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            };
            colDesc.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.Columns.Add(colKey);
            grid.Columns.Add(colDesc);

            Action<string, string> addRow = (k, d) =>
            {
                int r = grid.Rows.Add(k, d);
                if (string.IsNullOrEmpty(k))
                {
                    grid.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(28, 36, 54);
                    grid.Rows[r].DefaultCellStyle.ForeColor = Color.FromArgb(147, 197, 253);
                    grid.Rows[r].DefaultCellStyle.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
                }
            };

            addRow("", "GLOBAL & SCROLL CAPTURE (SCAP)");
            addRow("LClick + RClick  /  Win+Shift+S", "Chụp vùng hoặc cửa sổ");
            addRow("S  /  Shift  /  Giữ RClick " + cfg.ScrollHoldRClickMs + "ms", "Bật/tắt Scroll Capture (scap) khi đang chọn vùng");
            addRow("Ctrl + Thả chuột", "Scroll Capture nhanh ngay khi kéo vùng");
            addRow("Hover TrayIcon + Scroll", "Mở & cuộn Preview lịch sử");
            addRow("", "EDITOR — SAO CHÉP & CHUYỂN ẢNH");
            addRow(cfg.KeyCopy + "  /  Ctrl+C", "Copy ảnh vào Clipboard");
            addRow("Chuột phải sát mép (" + cfg.EdgeCopyMargin + "px)", "Copy nhanh vào Clipboard");
            addRow(cfg.KeyPrevShot + "  /  " + cfg.KeyNextShot + "  (hoặc < / >)", "Đổi ảnh chụp trước / sau");
            addRow("Ctrl+S", "Lưu đè file");
            addRow("Enter  /  Esc", "Áp dụng Crop / Đóng Editor");
            addRow("", "EDITOR — CÔNG CỤ VẼ (COMBO TÙY BIẾN)");
            addRow(cfg.KeyRect + "  /  " + cfg.KeyRectAlt, "Công cụ Rect (nhấn Down để đổi hình)");
            addRow(cfg.KeyOval, "Công cụ Oval / Circle");
            addRow(cfg.KeyBlur, "Công cụ Blur");
            addRow(cfg.KeyHighlight, "Công cụ Highlight");
            addRow("Left / Right", "Chuyển công cụ trước / sau");
            addRow("Space", "Bảng chọn màu nhanh");
            addRow(cfg.KeyGrid + "  /  " + cfg.KeyPin, "Đổi Grid / Ghim ảnh lên màn hình (Pin)");
            addRow(cfg.KeyHelp + "  /  F1", "Mở bảng Shortcuts Map này");
            addRow("Ctrl+Z  /  Ctrl+Y", "Undo / Redo");

            dlg.Controls.Add(grid);
            dlg.Controls.Add(header);
            dlg.KeyPreview = true;
            dlg.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) dlg.Close(); };
            dlg.Show(this);
        }

        public static void ShowConfigForm()
        {
            if (_configForm != null && !_configForm.IsDisposed)
            {
                _configForm.BringToFront();
                _configForm.Activate();
                return;
            }
            SnipConfig cfg = SnipConfig.Load();
            float scale = GetDpiScale(null);
            Func<int, int> S = px => (int)Math.Round(px * scale);
            var f = new Form
            {
                Text = "FastSnip — Quick Config",
                Size = new Size(S(780), S(620)),
                MinimumSize = new Size(S(640), S(480)),
                StartPosition = FormStartPosition.CenterScreen,
                AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Color.FromArgb(18, 22, 32),
                ForeColor = Color.FromArgb(235, 240, 250),
                MinimizeBox = false,
                MaximizeBox = false,
                TopMost = true,
                Font = new Font("Segoe UI", 9.5f)
            };
            _configForm = f;
            f.Load += (s, e) =>
            {
                int dark = 1;
                Native.DwmSetWindowAttribute(f.Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            };

            var sidebar = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                Width = S(210),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.FromArgb(22, 28, 42),
                Padding = new Padding(S(12), S(16), S(12), S(12))
            };
            var contentHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 22, 32),
                Padding = new Padding(S(16))
            };

            var pages = new List<Panel>();
            var navBtns = new List<Button>();

            Func<string, Panel> addPage = name =>
            {
                var p = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(18, 22, 32), Visible = false };
                pages.Add(p);
                contentHost.Controls.Add(p);

                var nb = new Button
                {
                    Text = "  " + name,
                    Width = S(186),
                    Height = S(46),
                    TextAlign = ContentAlignment.MiddleLeft,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(22, 28, 42),
                    ForeColor = Color.FromArgb(180, 195, 220),
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                    Margin = new Padding(0, 0, 0, 8),
                    Cursor = Cursors.Hand
                };
                nb.FlatAppearance.BorderSize = 0;
                int idx = pages.Count - 1;
                nb.Click += (s, e) =>
                {
                    for (int i = 0; i < pages.Count; i++)
                    {
                        pages[i].Visible = (i == idx);
                        navBtns[i].BackColor = (i == idx) ? Color.FromArgb(37, 99, 235) : Color.FromArgb(22, 28, 42);
                        navBtns[i].ForeColor = (i == idx) ? Color.White : Color.FromArgb(180, 195, 220);
                    }
                };
                navBtns.Add(nb);
                sidebar.Controls.Add(nb);
                return p;
            };

            Panel pGen = addPage("General & Limits");
            Panel pScap = addPage("Scroll Capture");
            Panel pKeys = addPage("Shortcuts (Combo)");
            Panel pUi = addPage("Opacity & Overlay");

            Action<Panel, string, string, int, int, int, int> addNumRow = (pg, label, key, val, min, max, yPos) =>
            {
                int rowY = (yPos / 44) * 56 + 4;
                var card = new Panel { Left = 4, Top = rowY, Width = 500, Height = 48, BackColor = Color.FromArgb(26, 33, 48) };
                var lbl = new Label { Text = label, Left = 14, Top = 0, Height = 48, Width = 310, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(225, 232, 245) };
                var nud = new NumericUpDown
                {
                    Left = 340,
                    Top = 10,
                    Width = 140,
                    Minimum = min,
                    Maximum = max,
                    Value = Math.Max(min, Math.Min(max, val)),
                    BackColor = Color.FromArgb(18, 22, 32),
                    ForeColor = Color.White,
                    BorderStyle = BorderStyle.FixedSingle
                };
                nud.ValueChanged += (s, e) => SnipConfig.SaveKey(key, ((int)nud.Value).ToString());
                card.Controls.Add(lbl);
                card.Controls.Add(nud);
                pg.Controls.Add(card);
            };

            Action<Panel, string, string, bool, int> addBoolRow = (pg, label, key, val, yPos) =>
            {
                int rowY = (yPos / 44) * 56 + 4;
                var card = new Panel { Left = 4, Top = rowY, Width = 500, Height = 48, BackColor = Color.FromArgb(26, 33, 48) };
                var chk = new CheckBox
                {
                    Text = label,
                    Left = 14,
                    Top = 0,
                    Height = 48,
                    Width = 470,
                    Checked = val,
                    ForeColor = Color.FromArgb(225, 232, 245)
                };
                chk.CheckedChanged += (s, e) => SnipConfig.SaveKey(key, chk.Checked ? "true" : "false");
                card.Controls.Add(chk);
                pg.Controls.Add(card);
            };

            addNumRow(pGen, "Max Editors (RAM limit):", "MaxEditors", cfg.MaxEditors, 1, 20, 4);
            addNumRow(pGen, "Max Recent Shots:", "MaxRecentShots", cfg.MaxRecentShots, 1, 50, 48);
            addNumRow(pGen, "Edge Copy Margin (px):", "EdgeCopyMargin", cfg.EdgeCopyMargin, 2, 50, 92);
            addNumRow(pGen, "Tray Hover Timeout (ms):", "TrayHoverMs", cfg.TrayHoverMs, 200, 10000, 136);
            addBoolRow(pGen, "Dual Editor Mode (Mở 2 ảnh song song)", "DualEditorMode", cfg.DualEditorMode, 180);

            addNumRow(pScap, "Scroll Max Frames:", "ScrollMaxFrames", cfg.ScrollMaxFrames, 10, 500, 4);
            addNumRow(pScap, "Scroll Max Height (px):", "ScrollMaxTotalHeight", cfg.ScrollMaxTotalHeight, 1000, 100000, 48);
            addNumRow(pScap, "Scroll Stall Limit:", "ScrollStallLimit", cfg.ScrollStallLimit, 1, 20, 92);
            addNumRow(pScap, "Hold RClick for scap (ms):", "ScrollHoldRClickMs", cfg.ScrollHoldRClickMs, 40, 1000, 136);
            addBoolRow(pScap, "Recenter Cursor Every Scroll (Kéo chuột về giữa)", "ScrollRecenterCursor", cfg.ScrollRecenterCursor, 180);

            int ky = 4;
            Action<string, string, string> addKeyRow = (label, key, curVal) =>
            {
                var card = new Panel { Left = 4, Top = ky, Width = 500, Height = 46, BackColor = Color.FromArgb(26, 33, 48) };
                var lbl = new Label { Text = label, Left = 14, Top = 0, Height = 46, Width = 250, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(225, 232, 245) };
                var btn = new Button
                {
                    Text = curVal,
                    Left = 278,
                    Top = 6,
                    Width = 205,
                    Height = 34,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(36, 48, 72),
                    ForeColor = Color.FromArgb(147, 197, 253),
                    Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += (s, e) =>
                {
                    string prevText = btn.Text;
                    btn.Text = "Press key / combo...";
                    btn.BackColor = Color.FromArgb(180, 83, 9);
                    btn.ForeColor = Color.White;
                    f.KeyPreview = true;
                    KeyEventHandler handler = null;
                    handler = (ks, ke) =>
                    {
                        Keys kc = ke.KeyCode;
                        if (kc == Keys.ControlKey || kc == Keys.ShiftKey || kc == Keys.Menu ||
                            kc == Keys.LControlKey || kc == Keys.RControlKey ||
                            kc == Keys.LShiftKey || kc == Keys.RShiftKey ||
                            kc == Keys.LMenu || kc == Keys.RMenu)
                            return;
                        ke.SuppressKeyPress = true;
                        ke.Handled = true;
                        f.KeyDown -= handler;
                        btn.BackColor = Color.FromArgb(36, 48, 72);
                        btn.ForeColor = Color.FromArgb(147, 197, 253);
                        if (kc == Keys.Escape)
                        {
                            btn.Text = prevText;
                            return;
                        }
                        string kn = SnipConfig.FormatKey(ke.KeyData);
                        btn.Text = kn;
                        SnipConfig.SaveKey(key, kn);
                    };
                    f.KeyDown += handler;
                };
                card.Controls.Add(lbl);
                card.Controls.Add(btn);
                pKeys.Controls.Add(card);
                ky += 54;
            };

            addKeyRow("Rect Tool:", "KeyRect", cfg.KeyRect);
            addKeyRow("Rect Tool (Alt):", "KeyRectAlt", cfg.KeyRectAlt);
            addKeyRow("Oval / Circle:", "KeyOval", cfg.KeyOval);
            addKeyRow("Blur Tool:", "KeyBlur", cfg.KeyBlur);
            addKeyRow("Highlight Tool:", "KeyHighlight", cfg.KeyHighlight);
            addKeyRow("Copy:", "KeyCopy", cfg.KeyCopy);
            addKeyRow("Prev Shot:", "KeyPrevShot", cfg.KeyPrevShot);
            addKeyRow("Next Shot:", "KeyNextShot", cfg.KeyNextShot);
            addKeyRow("Grid:", "KeyGrid", cfg.KeyGrid);
            addKeyRow("Pin:", "KeyPin", cfg.KeyPin);
            addKeyRow("Help / Shortcuts:", "KeyHelp", cfg.KeyHelp);

            addNumRow(pUi, "Toast Opacity (%):", "ToastOpacity", (int)Math.Round(cfg.ToastOpacity * 100), 15, 100, 4);
            addNumRow(pUi, "Preview Opacity (%):", "PreviewPopupOpacity", (int)Math.Round(cfg.PreviewPopupOpacity * 100), 15, 100, 48);
            addNumRow(pUi, "Dim Overlay Alpha:", "DimOverlayAlpha", cfg.DimOverlayAlpha, 0, 255, 92);
            addNumRow(pUi, "Snap Overlay Alpha:", "SnapOverlayAlpha", cfg.SnapOverlayAlpha, 0, 255, 136);

            pages[0].Visible = true;
            navBtns[0].BackColor = Color.FromArgb(37, 99, 235);
            navBtns[0].ForeColor = Color.White;

            f.Controls.Add(contentHost);
            f.Controls.Add(sidebar);
            f.Show();
        }

        private void ShowRecentMenu(Button anchor)
        {
            var menu = new ContextMenuStrip
            {
                BackColor = Color.FromArgb(40, 40, 40),
                ForeColor = Color.White,
                ShowImageMargin = false,
                Font = new Font("Segoe UI", 10f)
            };
            List<string> paths = ToastForm.GetRecentPaths();
            if (paths.Count == 0)
            {
                var empty = new ToolStripMenuItem("(Chưa có ảnh gần đây)") { Enabled = false };
                menu.Items.Add(empty);
            }
            else
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    string p = paths[i];
                    string label = (i + 1) + ". " + Path.GetFileName(p);
                    if (string.Equals(p, _imagePath, StringComparison.OrdinalIgnoreCase))
                        label += "  [Đang mở]";
                    var item = new ToolStripMenuItem(label);
                    item.Click += (s, e) => ToastForm.OpenEditorForPath(p);
                    menu.Items.Add(item);
                }
            }
            menu.Closed += (s, e) => { menu.Font.Dispose(); menu.Dispose(); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private void ShowShapeMenu()
        {
            if (_shapeMenu == null || _rectBtn == null) return;
            _shapeMenu.Show(_rectBtn, new Point(0, _rectBtn.Height));
            _shapeMenu.Focus();
            foreach (ToolStripItem item in _shapeMenu.Items)
            {
                if (item.Tag != null && (ShapeKind)item.Tag == _shapeKind)
                {
                    item.Select();
                    break;
                }
            }
        }

        private static Color HslToColor(float h, float s, float l)
        {
            float c = (1f - Math.Abs(2f * l - 1f)) * s;
            float hp = (h % 360f) / 60f;
            float x = c * (1f - Math.Abs(hp % 2f - 1f));
            float r = 0, g = 0, b = 0;
            if (hp < 1f) { r = c; g = x; }
            else if (hp < 2f) { r = x; g = c; }
            else if (hp < 3f) { g = c; b = x; }
            else if (hp < 4f) { g = x; b = c; }
            else if (hp < 5f) { r = x; b = c; }
            else { r = c; b = x; }
            float m = l - c * 0.5f;
            return Color.FromArgb(
                Math.Max(0, Math.Min(255, (int)Math.Round((r + m) * 255f))),
                Math.Max(0, Math.Min(255, (int)Math.Round((g + m) * 255f))),
                Math.Max(0, Math.Min(255, (int)Math.Round((b + m) * 255f))));
        }

        private void ShowQuickColorBar(Point screenPt)
        {
            if (_palette == null || _applyColor == null) return;
            if (_colorPopup != null && _colorPopup.Visible)
            {
                _colorPopup.Close();
                return;
            }

            if (_colorPopup == null)
            {
                _colorPopup = new ToolStripDropDown
                {
                    Padding = Padding.Empty,
                    Margin = Padding.Empty,
                    BackColor = Color.FromArgb(36, 36, 36),
                    DropShadowEnabled = true
                };

                var hostPanel = new Panel
                {
                    Width = 306,
                    Height = 84,
                    BackColor = Color.FromArgb(36, 36, 36)
                };
                hostPanel.Paint += (s, pe) =>
                {
                    using (var p = new Pen(Color.FromArgb(85, 85, 85), 1f))
                        pe.Graphics.DrawRectangle(p, 0, 0, hostPanel.Width - 1, hostPanel.Height - 1);
                };

                for (int i = 0; i < _palette.Length; i++)
                {
                    Color captured = _palette[i];
                    var b = new NoFocusButton
                    {
                        Width = 28,
                        Height = 28,
                        Left = 10 + i * 36,
                        Top = 10,
                        FlatStyle = FlatStyle.Flat,
                        BackColor = captured,
                        Cursor = Cursors.Hand
                    };
                    b.Click += (s, e) =>
                    {
                        _applyColor(captured);
                        if (_spectrumPreview != null) _spectrumPreview.BackColor = captured;
                        _colorPopup.Close();
                    };
                    _colorPopupBtns.Add(b);
                    hostPanel.Controls.Add(b);
                }

                var specBar = new Panel
                {
                    Left = 10,
                    Top = 46,
                    Width = 248,
                    Height = 26,
                    Cursor = Cursors.Hand
                };
                specBar.Paint += (s, pe) =>
                {
                    for (int x = 0; x < specBar.Width; x++)
                    {
                        float hue = (x / (float)Math.Max(1, specBar.Width - 1)) * 360f;
                        using (var pen = new Pen(HslToColor(hue, 1f, 0.5f)))
                            pe.Graphics.DrawLine(pen, x, 0, x, specBar.Height - 1);
                    }
                    using (var border = new Pen(Color.FromArgb(100, 100, 100)))
                        pe.Graphics.DrawRectangle(border, 0, 0, specBar.Width - 1, specBar.Height - 1);
                };

                bool draggingSpec = false;
                Action<int> pickSpectrum = x =>
                {
                    int cx = Math.Max(0, Math.Min(specBar.Width - 1, x));
                    float hue = (cx / (float)Math.Max(1, specBar.Width - 1)) * 360f;
                    Color picked = HslToColor(hue, 1f, 0.5f);
                    if (_spectrumPreview != null) _spectrumPreview.BackColor = picked;
                    _applyColor(picked);
                };
                specBar.MouseDown += (s, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        draggingSpec = true;
                        pickSpectrum(e.X);
                    }
                };
                specBar.MouseMove += (s, e) =>
                {
                    if (draggingSpec) pickSpectrum(e.X);
                };
                specBar.MouseUp += (s, e) =>
                {
                    if (draggingSpec)
                    {
                        draggingSpec = false;
                        _colorPopup.Close();
                    }
                };
                hostPanel.Controls.Add(specBar);

                _spectrumPreview = new Panel
                {
                    Left = 266,
                    Top = 46,
                    Width = 28,
                    Height = 26,
                    BackColor = _color,
                    BorderStyle = BorderStyle.FixedSingle
                };
                hostPanel.Controls.Add(_spectrumPreview);

                var host = new ToolStripControlHost(hostPanel)
                {
                    Padding = Padding.Empty,
                    Margin = Padding.Empty
                };
                _colorPopup.Items.Add(host);
            }

            foreach (var b in _colorPopupBtns)
            {
                bool sel = (b.BackColor.ToArgb() == _color.ToArgb());
                b.FlatAppearance.BorderSize = sel ? 2 : 1;
                b.FlatAppearance.BorderColor = sel ? Color.White : Color.FromArgb(80, 80, 80);
            }
            if (_spectrumPreview != null) _spectrumPreview.BackColor = _color;

            _colorPopup.Show(screenPt);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_shapeMenu != null && _shapeMenu.Visible)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (_colorPopup != null && _colorPopup.Visible && (keyData == Keys.Space || keyData == Keys.Escape))
            {
                _colorPopup.Close();
                return true;
            }
            if (!(ActiveControl is TextBox))
            {
                if (keyData == Keys.Space)
                {
                    ShowQuickColorBar(Cursor.Position);
                    return true;
                }
                if (keyData == Keys.Down && _tool == EditTool.Rect)
                {
                    ShowShapeMenu();
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyPrevShot, Keys.PageUp))
                {
                    StepRecentShot(-1);
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyNextShot, Keys.Next))
                {
                    StepRecentShot(1);
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyCopy, Keys.C))
                {
                    CopyToClipboard();
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyRect, Keys.R) ||
                    keyData == SnipConfig.ParseKey(_cfg.KeyRectAlt, Keys.M))
                {
                    _shapeKind = ShapeKind.Rect;
                    if (_rectBtn != null) _rectBtn.Text = "Rect";
                    SelectTool(EditTool.Rect);
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyOval, Keys.O))
                {
                    _shapeKind = ShapeKind.Circle;
                    if (_rectBtn != null) _rectBtn.Text = "Circle";
                    SelectTool(EditTool.Rect);
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyBlur, Keys.B))
                {
                    SelectTool(EditTool.Blur);
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyHighlight, Keys.H))
                {
                    SelectTool(EditTool.Highlighter);
                    return true;
                }
                if (keyData == Keys.Left)
                {
                    StepTool(-1);
                    return true;
                }
                if (keyData == Keys.Right)
                {
                    StepTool(1);
                    return true;
                }
                if (keyData == Keys.F1 || keyData == SnipConfig.ParseKey(_cfg.KeyHelp, Keys.OemQuestion) || keyData == (Keys.Shift | Keys.OemQuestion))
                {
                    ShowShortcutsWindow();
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyDrive, Keys.G))
                {
                    OpenInGoogleDrive();
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyFolder, Keys.F) && _activeBrace == null)
                {
                    OpenInFolder();
                    return true;
                }
                if (keyData == Keys.P)
                {
                    PinToScreen();
                    return true;
                }
                if (_tool == EditTool.Crop && _cropRect.Width >= 4 && _cropRect.Height >= 4)
                {
                    if (keyData == Keys.Enter)
                    {
                        ApplyCrop();
                        return true;
                    }
                    if (keyData == Keys.Escape)
                    {
                        _cropRect = Rectangle.Empty;
                        _cropDragMode = 0;
                        UpdateCropBar();
                        _canvas.Invalidate();
                        return true;
                    }
                }
                if (keyData == Keys.F && _activeBrace != null)
                {
                    _activeBrace.Flipped = !_activeBrace.Flipped;
                    _canvas.Invalidate();
                    return true;
                }
                if ((keyData == Keys.Delete || keyData == Keys.Back) && _activeBrace != null && _tool == EditTool.Rect && _shapeKind == ShapeKind.Brace)
                {
                    _braces.Remove(_activeBrace);
                    _activeBrace = _braces.Count > 0 ? _braces[_braces.Count - 1] : null;
                    _canvas.Invalidate();
                    return true;
                }
                if (keyData == SnipConfig.ParseKey(_cfg.KeyDraft, Keys.D) && _rulers.Count == 0)
                {
                    ToggleDraft();
                    return true;
                }
                if (keyData == Keys.D && _rulers.Count > 0)
                {
                    StampRulerToBitmap();
                    return true;
                }
                if ((keyData == Keys.Delete || keyData == Keys.Back) && _tool == EditTool.Ruler && _rulers.Count > 0)
                {
                    if (_activeRuler != null && _rulers.Remove(_activeRuler))
                        _activeRuler = _rulers.Count > 0 ? _rulers[_rulers.Count - 1] : null;
                    else
                    {
                        _rulers.RemoveAt(_rulers.Count - 1);
                        _activeRuler = _rulers.Count > 0 ? _rulers[_rulers.Count - 1] : null;
                    }
                    UpdateRulerStatus();
                    _canvas.Invalidate();
                    return true;
                }
                if (_gridMode != GridMode.Off && keyData >= Keys.D2 && keyData <= Keys.D9)
                {
                    _gridDivs = (int)(keyData - Keys.D0);
                    UpdateGridButton();
                    _canvas.Invalidate();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            _drawing = false;
            _draggingText = false;
            _panning = false;
            _rightDown = false;
            _rightPanning = false;
            _rightActionUsed = false;
            _freehandPts.Clear();
            base.OnDeactivate(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Z) { Undo(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.Y) { Redo(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.C) { CopyToClipboard(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.S) { SaveFile(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter)
            {
                if (_tool == EditTool.Crop && _cropRect.Width >= 4 && _cropRect.Height >= 4)
                    ApplyCrop();
                else
                    RunConfigAction(_cfg.EnterAction);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                if (_helpPanel.Visible)
                {
                    _helpPanel.Visible = false;
                }
                else if (_tool == EditTool.Crop && _cropRect != Rectangle.Empty)
                {
                    _cropRect = Rectangle.Empty;
                    _canvas.Invalidate();
                }
                else
                {
                    Close();
                }
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }
    }
}
