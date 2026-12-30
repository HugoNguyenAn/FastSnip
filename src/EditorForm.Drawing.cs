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
    sealed partial class EditorForm
    {
        private void Canvas_MouseDown(object sender, MouseEventArgs e)
        {
            if (_helpPanel.Visible) _helpPanel.Visible = false;
            if (_rightDown && (Control.MouseButtons & MouseButtons.Right) == 0)
            {
                _rightDown = false;
                _rightPanning = false;
                _rightActionUsed = false;
            }
            bool hadTextBox = ActiveControl is TextBox;
            _canvas.Focus();
            if (hadTextBox && e.Button == MouseButtons.Left) return;

            if (e.Button == MouseButtons.Middle)
            {
                _panning = true;
                _panMouseStart = Cursor.Position;
                _panStartX = _panX;
                _panStartY = _panY;
                _canvas.Cursor = Cursors.SizeAll;
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                if (IsNearScreenEdge(Cursor.Position))
                {
                    CopyToClipboard();
                    return;
                }
                _rightDown = true;
                _rightPanning = false;
                _rightActionUsed = false;
                _panMouseStart = Cursor.Position;
                _panStartX = _panX;
                _panStartY = _panY;
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            Point imgPt = ScreenToImage(e.Location);
            if (_tool == EditTool.Step)
            {
                PushUndo(false);
                float r = Math.Max(12f, _strokeWidth * 3.2f);
                using (Graphics g = Graphics.FromImage(_baseBmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var fill = new SolidBrush(_color))
                    using (var rim = new Pen(Color.White, 2f))
                    using (var f = new Font("Segoe UI", Math.Max(9f, r * 0.85f), FontStyle.Bold))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.FillEllipse(fill, imgPt.X - r, imgPt.Y - r, r * 2f, r * 2f);
                        g.DrawEllipse(rim, imgPt.X - r, imgPt.Y - r, r * 2f, r * 2f);
                        g.DrawString(_stepCounter.ToString(), f, Brushes.White, new RectangleF(imgPt.X - r, imgPt.Y - r, r * 2f, r * 2f), sf);
                    }
                }
                _stepCounter++;
                SyncDisplayCache();
                _canvas.Invalidate();
                return;
            }
            if (_tool == EditTool.Text)
            {
                TextItem hit = HitTestText(imgPt);
                if (hit != null)
                {
                    _selectedText = hit;
                    _draggingText = true;
                    _textDragOffset = new PointF(imgPt.X - hit.X, imgPt.Y - hit.Y);
                    PushUndo(false);
                    _canvas.Invalidate();
                    return;
                }
                _selectedText = null;
                PromptTextAt(imgPt, e.Location);
                return;
            }
            _selectedText = null;

            _drawing = true;
            _startPt = imgPt;
            _lastPt = imgPt;
            _freehandPts.Clear();
            _freehandPts.Add(imgPt);

            if (_tool == EditTool.Rect && _shapeKind == ShapeKind.Brace)
            {
                BraceItem hit;
                int part;
                if (HitTestBrace(e.Location, out hit, out part))
                {
                    _activeBrace = hit;
                    if (e.Clicks >= 2)
                    {
                        hit.Flipped = !hit.Flipped;
                        _drawing = false;
                        _canvas.Invalidate();
                        return;
                    }
                    _braceDragMode = part;
                    if (part == 3)
                    {
                        _braceDragOffset1 = new Point(hit.Start.X - imgPt.X, hit.Start.Y - imgPt.Y);
                        _braceDragOffset2 = new Point(hit.End.X - imgPt.X, hit.End.Y - imgPt.Y);
                    }
                }
                else
                {
                    var b = new BraceItem { Start = imgPt, End = imgPt, Color = _color, Width = _strokeWidth };
                    _braces.Add(b);
                    _activeBrace = b;
                    _braceDragMode = 2;
                }
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Crop)
            {
                int handle = (_cropRect.Width >= 4 && _cropRect.Height >= 4) ? HitTestCropHandle(e.Location) : -1;
                if (handle == 8 && e.Clicks >= 2)
                {
                    _drawing = false;
                    ApplyCrop();
                    return;
                }
                if (handle >= 0)
                {
                    _cropDragMode = handle + 1;
                    _cropOrigRect = _cropRect;
                    _cropDragStart = imgPt;
                    UpdateCropBar();
                    return;
                }
                _cropDragMode = 0;
                UpdateCropBar();
            }

            if (_tool == EditTool.Ruler)
            {
                RulerItem hit;
                int part;
                if (HitTestRuler(e.Location, out hit, out part))
                {
                    _activeRuler = hit;
                    _rulerDragMode = part;
                    if (part == 3)
                    {
                        _rulerDragOffset1 = new Point(hit.Start.X - imgPt.X, hit.Start.Y - imgPt.Y);
                        _rulerDragOffset2 = new Point(hit.End.X - imgPt.X, hit.End.Y - imgPt.Y);
                    }
                }
                else
                {
                    Point snappedStart = SnapRulerPoint(imgPt, null, null);
                    var nr = new RulerItem
                    {
                        Start = snappedStart,
                        End = snappedStart,
                        Accent = RulerPalette[_rulers.Count % RulerPalette.Length]
                    };
                    _rulers.Add(nr);
                    _activeRuler = nr;
                    _rulerDragMode = 2;
                }
                UpdateRulerStatus();
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Crop)
            {
                _cropRect = Rectangle.Empty;
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Eraser)
            {
                PushUndo(false);
                EraseSegment(imgPt, imgPt);
                _canvas.Invalidate();
            }
        }

        private void EraseSegment(Point p1, Point p2)
        {
            using (Graphics g = Graphics.FromImage(_baseBmp))
                RenderStroke(g, EditTool.Eraser, p1, p2, new List<Point> { p1, p2 });
            if (_dispDc != IntPtr.Zero)
            {
                using (Graphics dg = Graphics.FromHdc(_dispDc))
                    RenderStroke(dg, EditTool.Eraser, p1, p2, new List<Point> { p1, p2 });
            }
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_rightDown && (Control.MouseButtons & MouseButtons.Right) == 0)
            {
                _rightDown = false;
                _rightPanning = false;
                _rightActionUsed = false;
            }
            if (_panning)
            {
                Point cur = Cursor.Position;
                _panX = _panStartX + (cur.X - _panMouseStart.X);
                _panY = _panStartY + (cur.Y - _panMouseStart.Y);
                ClampPan();
                _canvas.SyncTransform(_zoom, _panX, _panY);
                _canvas.Invalidate();
                return;
            }

            if (_rightDown)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _panMouseStart.X;
                int dy = cur.Y - _panMouseStart.Y;
                if (!_rightPanning && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
                {
                    _rightPanning = true;
                    _rightActionUsed = true;
                    _canvas.Cursor = Cursors.SizeAll;
                }
                if (_rightPanning)
                {
                    _panX = _panStartX + dx;
                    _panY = _panStartY + dy;
                    ClampPan();
                    _canvas.SyncTransform(_zoom, _panX, _panY);
                    _canvas.Invalidate();
                }
                return;
            }

            Point imgPt = ScreenToImage(e.Location);
            _hoverPt = imgPt;

            if (_draggingText && _selectedText != null)
            {
                _selectedText.X = imgPt.X - _textDragOffset.X;
                _selectedText.Y = imgPt.Y - _textDragOffset.Y;
                _canvas.Invalidate();
                return;
            }

            if (!_drawing)
            {
                if (_tool == EditTool.Crop)
                {
                    int h = (_cropRect.Width >= 4 && _cropRect.Height >= 4) ? HitTestCropHandle(e.Location) : -1;
                    if (h != _cropHoverHandle) { _cropHoverHandle = h; _canvas.Invalidate(); }
                    if (h == 0 || h == 3) _canvas.Cursor = Cursors.SizeNWSE;
                    else if (h == 1 || h == 2) _canvas.Cursor = Cursors.SizeNESW;
                    else if (h == 4 || h == 5) _canvas.Cursor = Cursors.SizeNS;
                    else if (h == 6 || h == 7) _canvas.Cursor = Cursors.SizeWE;
                    else if (h == 8) _canvas.Cursor = Cursors.SizeAll;
                    else _canvas.Cursor = Cursors.Cross;
                }
                if (_tool == EditTool.Pen || _tool == EditTool.Highlighter || _tool == EditTool.Eraser)
                    _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Crop && _cropDragMode > 0)
            {
                int dx = imgPt.X - _cropDragStart.X;
                int dy = imgPt.Y - _cropDragStart.Y;
                int l = _cropOrigRect.Left, t = _cropOrigRect.Top, r = _cropOrigRect.Right, b = _cropOrigRect.Bottom;
                int minSz = 8;
                int mode = _cropDragMode - 1;
                if (mode == 8)
                {
                    int w = _cropOrigRect.Width, h = _cropOrigRect.Height;
                    l = Math.Max(0, Math.Min(_baseBmp.Width - w, l + dx));
                    t = Math.Max(0, Math.Min(_baseBmp.Height - h, t + dy));
                    _cropRect = new Rectangle(l, t, w, h);
                }
                else
                {
                    if (mode == 0 || mode == 2 || mode == 6) l = Math.Max(0, Math.Min(r - minSz, l + dx));
                    if (mode == 1 || mode == 3 || mode == 7) r = Math.Min(_baseBmp.Width, Math.Max(l + minSz, r + dx));
                    if (mode == 0 || mode == 1 || mode == 4) t = Math.Max(0, Math.Min(b - minSz, t + dy));
                    if (mode == 2 || mode == 3 || mode == 5) b = Math.Min(_baseBmp.Height, Math.Max(t + minSz, b + dy));
                    _cropRect = new Rectangle(l, t, r - l, b - t);
                }
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Eraser)
            {
                EraseSegment(_lastPt, imgPt);
                _lastPt = imgPt;
                _canvas.Invalidate();
                return;
            }

            _lastPt = imgPt;
            if (_tool == EditTool.Rect && _shapeKind == ShapeKind.Brace && _activeBrace != null)
            {
                if (_braceDragMode == 1)
                    _activeBrace.Start = imgPt;
                else if (_braceDragMode == 2)
                    _activeBrace.End = imgPt;
                else if (_braceDragMode == 3)
                {
                    _activeBrace.Start = new Point(imgPt.X + _braceDragOffset1.X, imgPt.Y + _braceDragOffset1.Y);
                    _activeBrace.End = new Point(imgPt.X + _braceDragOffset2.X, imgPt.Y + _braceDragOffset2.Y);
                }
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Ruler && _activeRuler != null)
            {
                if (_rulerDragMode == 1)
                    _activeRuler.Start = SnapRulerPoint(imgPt, _activeRuler, _activeRuler.End);
                else if (_rulerDragMode == 2)
                    _activeRuler.End = SnapRulerPoint(imgPt, _activeRuler, _activeRuler.Start);
                else if (_rulerDragMode == 3)
                {
                    _activeRuler.Start = new Point(imgPt.X + _rulerDragOffset1.X, imgPt.Y + _rulerDragOffset1.Y);
                    _activeRuler.End = new Point(imgPt.X + _rulerDragOffset2.X, imgPt.Y + _rulerDragOffset2.Y);
                }
                UpdateRulerStatus();
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Pen || _tool == EditTool.Highlighter)
                _freehandPts.Add(imgPt);

            _canvas.Invalidate();
        }

        private void Canvas_MouseUp(object sender, MouseEventArgs e)
        {
            if (_panning && e.Button == MouseButtons.Middle)
            {
                _panning = false;
                _canvas.Cursor = (_tool == EditTool.Text) ? Cursors.IBeam : Cursors.Cross;
                return;
            }

            if (_rightDown && e.Button == MouseButtons.Right)
            {
                bool usedAction = _rightActionUsed;
                _rightDown = false;
                _rightPanning = false;
                _rightActionUsed = false;
                _canvas.Cursor = (_tool == EditTool.Text) ? Cursors.IBeam : Cursors.Cross;
                if (!usedAction)
                {
                    int now = Environment.TickCount;
                    if ((now - _lastRightUpTick) <= SystemInformation.DoubleClickTime &&
                        Math.Abs(e.X - _lastRightUpPos.X) <= 16 && Math.Abs(e.Y - _lastRightUpPos.Y) <= 16)
                    {
                        _lastRightUpTick = 0;
                        RunConfigAction(_cfg.DoubleRightClickAction);
                    }
                    else
                    {
                        _lastRightUpTick = now;
                        _lastRightUpPos = e.Location;
                        if (_tool == EditTool.Crop)
                        {
                            bool hasCustomCrop = _cropRect.Width >= 4 && _cropRect.Height >= 4 &&
                                (_cropRect.X > 0 || _cropRect.Y > 0 || _cropRect.Width < _baseBmp.Width || _cropRect.Height < _baseBmp.Height);
                            if (hasCustomCrop)
                            {
                                _cropRect = new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height);
                                _cropDragMode = 0;
                                UpdateCropBar();
                                _canvas.Invalidate();
                            }
                            else if (_cfg.CropRightClickToPen)
                            {
                                SelectTool(EditTool.Pen);
                            }
                        }
                        else
                            RunConfigAction(_cfg.SingleRightClickAction);
                    }
                }
                return;
            }

            if (_draggingText && e.Button == MouseButtons.Left)
            {
                _draggingText = false;
                return;
            }

            if (!_drawing || e.Button != MouseButtons.Left) return;
            _drawing = false;
            _lastPt = ScreenToImage(e.Location);

            if (_tool == EditTool.Crop)
            {
                if (_cropDragMode == 0)
                {
                    Rectangle nr = NormRect(_startPt, _lastPt);
                    nr.Intersect(new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height));
                    if (nr.Width >= 16 && nr.Height >= 16)
                        _cropRect = nr;
                }
                _cropDragMode = 0;
                UpdateCropBar();
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Rect && _shapeKind == ShapeKind.Brace)
            {
                if (_activeBrace != null)
                {
                    float dx = _activeBrace.End.X - _activeBrace.Start.X;
                    float dy = _activeBrace.End.Y - _activeBrace.Start.Y;
                    if (dx * dx + dy * dy < 36f)
                    {
                        _braces.Remove(_activeBrace);
                        _activeBrace = _braces.Count > 0 ? _braces[_braces.Count - 1] : null;
                    }
                }
                _braceDragMode = 0;
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Ruler)
            {
                if (_activeRuler != null)
                {
                    float dx = _activeRuler.End.X - _activeRuler.Start.X;
                    float dy = _activeRuler.End.Y - _activeRuler.Start.Y;
                    if (dx * dx + dy * dy < 9f)
                    {
                        _rulers.Remove(_activeRuler);
                        _activeRuler = _rulers.Count > 0 ? _rulers[_rulers.Count - 1] : null;
                    }
                }
                UpdateRulerStatus();
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Eraser)
            {
                _canvas.Invalidate();
                return;
            }

            if (_tool == EditTool.Blur)
            {
                PushUndo(false);
                Rectangle r = NormRect(_startPt, _lastPt);
                r.Intersect(new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height));
                if (r.Width >= 4 && r.Height >= 4)
                    ApplyMosaicFast(_baseBmp, r, 10);
            }
            else
            {
                bool expanded = TryExpandForStroke();
                if (!expanded) PushUndo(false);
                using (Graphics g = Graphics.FromImage(_baseBmp))
                    RenderStroke(g, _tool, _startPt, _lastPt, _freehandPts);
            }

            SyncDisplayCache();
            _canvas.Invalidate();
        }

        private bool TryExpandForStroke()
        {
            if (_tool != EditTool.Pen && _tool != EditTool.Highlighter && _tool != EditTool.Arrow && _tool != EditTool.Rect)
                return false;

            int minX = Math.Min(_startPt.X, _lastPt.X);
            int minY = Math.Min(_startPt.Y, _lastPt.Y);
            int maxX = Math.Max(_startPt.X, _lastPt.X);
            int maxY = Math.Max(_startPt.Y, _lastPt.Y);
            foreach (Point pt in _freehandPts)
            {
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
            }

            int pad = (int)Math.Ceiling(_strokeWidth * 2f + 10f);
            minX -= pad; minY -= pad; maxX += pad; maxY += pad;

            int maxExp = _cfg.MaxExpandPx;
            int addL = Math.Min(maxExp - _expL, Math.Max(0, -minX));
            int addT = Math.Min(maxExp - _expT, Math.Max(0, -minY));
            int addR = Math.Min(maxExp - _expR, Math.Max(0, maxX - _baseBmp.Width));
            int addB = Math.Min(maxExp - _expB, Math.Max(0, maxY - _baseBmp.Height));

            if (addL <= 0 && addT <= 0 && addR <= 0 && addB <= 0) return false;

            PushUndo(true);
            int newW = _baseBmp.Width + addL + addR;
            int newH = _baseBmp.Height + addT + addB;

            var newBase = new Bitmap(newW, newH, PixelFormat.Format32bppArgb);
            using (Graphics gb = Graphics.FromImage(newBase))
            {
                gb.Clear(Color.Transparent);
                gb.DrawImageUnscaled(_baseBmp, addL, addT);
            }
            var newOrig = new Bitmap(newW, newH, PixelFormat.Format32bppArgb);
            using (Graphics go = Graphics.FromImage(newOrig))
            {
                go.Clear(Color.Transparent);
                go.DrawImageUnscaled(_origBmp, addL, addT);
            }

            _baseBmp.Dispose();
            _origBmp.Dispose();
            _baseBmp = newBase;
            _origBmp = newOrig;

            _expL += addL; _expT += addT; _expR += addR; _expB += addB;
            _startPt = new Point(_startPt.X + addL, _startPt.Y + addT);
            _lastPt = new Point(_lastPt.X + addL, _lastPt.Y + addT);
            for (int i = 0; i < _freehandPts.Count; i++)
                _freehandPts[i] = new Point(_freehandPts[i].X + addL, _freehandPts[i].Y + addT);

            _panX -= addL * _zoom;
            _panY -= addT * _zoom;
            _canvas.SetContentBounds(_baseBmp.Width, _baseBmp.Height, _zoom);
            _canvas.SyncTransform(_zoom, _panX, _panY);
            return true;
        }

        private void Canvas_Paint(object sender, PaintEventArgs e)
        {
            Bitmap src = _baseBmp;
            if (src == null) return;

            int cw = _canvas.ClientSize.Width;
            int ch = _canvas.ClientSize.Height;
            if (cw <= 0 || ch <= 0) return;

            EnsureBackBuffer(new Size(cw, ch));
            if (_backDc == IntPtr.Zero) return;

            float drawW = src.Width * _zoom;
            float drawH = src.Height * _zoom;

            int vx1 = Math.Max(0, (int)Math.Floor(_panX));
            int vy1 = Math.Max(0, (int)Math.Floor(_panY));
            int vx2 = Math.Min(cw, (int)Math.Ceiling(_panX + drawW));
            int vy2 = Math.Min(ch, (int)Math.Ceiling(_panY + drawH));

            using (Graphics bg = Graphics.FromHdc(_backDc))
            {
                if (vx2 <= vx1 || vy2 <= vy1)
                {
                    bg.FillRectangle(_bgBrush, 0, 0, cw, ch);
                }
                else
                {
                    if (vy1 > 0) bg.FillRectangle(_bgBrush, 0, 0, cw, vy1);
                    if (vy2 < ch) bg.FillRectangle(_bgBrush, 0, vy2, cw, ch - vy2);
                    if (vx1 > 0) bg.FillRectangle(_bgBrush, 0, vy1, vx1, vy2 - vy1);
                    if (vx2 < cw) bg.FillRectangle(_bgBrush, vx2, vy1, cw - vx2, vy2 - vy1);

                    if (_dispDc != IntPtr.Zero)
                    {
                        int sx = Math.Max(0, (int)Math.Floor((vx1 - _panX) / _zoom));
                        int sy = Math.Max(0, (int)Math.Floor((vy1 - _panY) / _zoom));
                        int sw = Math.Min(src.Width - sx, Math.Max(1, (int)Math.Ceiling((vx2 - vx1) / _zoom)));
                        int sh = Math.Min(src.Height - sy, Math.Max(1, (int)Math.Ceiling((vy2 - vy1) / _zoom)));
                        int dw = vx2 - vx1;
                        int dh = vy2 - vy1;

                        IntPtr hdcB = bg.GetHdc();
                        try
                        {
                            if (Math.Abs(_zoom - 1.0f) < 0.001f && sw == dw && sh == dh)
                            {
                                Native.BitBlt(hdcB, vx1, vy1, dw, dh, _dispDc, sx, sy, Native.SRCCOPY);
                            }
                            else
                            {
                                Native.SetStretchBltMode(hdcB, Native.COLORONCOLOR);
                                Native.StretchBlt(hdcB, vx1, vy1, dw, dh, _dispDc, sx, sy, sw, sh, Native.SRCCOPY);
                            }
                        }
                        finally
                        {
                            bg.ReleaseHdc(hdcB);
                        }
                    }

                    using (var border = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                        bg.DrawRectangle(border, _panX - 0.5f, _panY - 0.5f, drawW + 1f, drawH + 1f);
                }

                if (_drawing && _tool != EditTool.Crop && _tool != EditTool.Eraser && _tool != EditTool.Ruler)
                {
                    bg.TranslateTransform(_panX, _panY);
                    bg.ScaleTransform(_zoom, _zoom);
                    RenderStroke(bg, _tool, _startPt, _lastPt, _freehandPts);
                    bg.ResetTransform();
                }

                if (_gridMode != GridMode.Off)
                    DrawGridOverlay(bg, drawW, drawH);

                if (_braces.Count > 0)
                    DrawBraceOverlay(bg, _panX, _panY, _zoom, _tool == EditTool.Rect && _shapeKind == ShapeKind.Brace);

                if (_tool == EditTool.Ruler || _rulers.Count > 0)
                    DrawRulerOverlay(bg, _panX, _panY, _zoom, _tool == EditTool.Ruler);

                if (_texts.Count > 0)
                {
                    bg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    foreach (var t in _texts)
                    {
                        float fsz = Math.Max(6f, t.FontSize * _zoom);
                        float tx = _panX + t.X * _zoom;
                        float ty = _panY + t.Y * _zoom;
                        using (var f = new Font("Segoe UI", fsz, FontStyle.Bold))
                        using (var br = new SolidBrush(t.Color))
                        {
                            bg.DrawString(t.Text, f, br, tx, ty);
                            if (t == _selectedText)
                            {
                                SizeF sz = bg.MeasureString(t.Text, f);
                                using (var sp = new Pen(Color.FromArgb(180, 0, 120, 212), 1f) { DashStyle = DashStyle.Dash })
                                    bg.DrawRectangle(sp, tx - 2, ty - 2, sz.Width + 4, sz.Height + 4);
                            }
                        }
                    }
                }

                Rectangle activeCrop = (_tool == EditTool.Crop && _drawing && _cropDragMode == 0) ? NormRect(_startPt, _lastPt) : _cropRect;
                activeCrop.Intersect(new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height));
                bool hasCustomCrop = activeCrop.Width >= 4 && activeCrop.Height >= 4 &&
                    (activeCrop.X > 0 || activeCrop.Y > 0 || activeCrop.Width < _baseBmp.Width || activeCrop.Height < _baseBmp.Height);
                if ((_tool == EditTool.Crop && activeCrop.Width > 0 && activeCrop.Height > 0) || hasCustomCrop)
                {
                    float sx = _panX + activeCrop.X * _zoom;
                    float sy = _panY + activeCrop.Y * _zoom;
                    float sw = activeCrop.Width * _zoom;
                    float sh = activeCrop.Height * _zoom;
                    if (hasCustomCrop || _tool == EditTool.Crop)
                    {
                        using (var dim = new SolidBrush(Color.FromArgb(_cfg.CropDimAlpha, 0, 0, 0)))
                        {
                            if (sy > _panY) bg.FillRectangle(dim, _panX, _panY, drawW, sy - _panY);
                            if (sy + sh < _panY + drawH) bg.FillRectangle(dim, _panX, sy + sh, drawW, (_panY + drawH) - (sy + sh));
                            if (sx > _panX) bg.FillRectangle(dim, _panX, sy, sx - _panX, sh);
                            if (sx + sw < _panX + drawW) bg.FillRectangle(dim, sx + sw, sy, (_panX + drawW) - (sx + sw), sh);
                        }
                    }
                    if (_tool == EditTool.Crop)
                    {
                        using (var gridPen = new Pen(Color.FromArgb(75, 255, 255, 255), 1f))
                        {
                            bg.DrawLine(gridPen, sx + sw / 3f, sy, sx + sw / 3f, sy + sh);
                            bg.DrawLine(gridPen, sx + sw * 2f / 3f, sy, sx + sw * 2f / 3f, sy + sh);
                            bg.DrawLine(gridPen, sx, sy + sh / 3f, sx + sw, sy + sh / 3f);
                            bg.DrawLine(gridPen, sx, sy + sh * 2f / 3f, sx + sw, sy + sh * 2f / 3f);
                        }
                        using (var pen = new Pen(Color.White, _cfg.CropBorderWidth))
                            bg.DrawRectangle(pen, sx, sy, Math.Max(1f, sw - 1f), Math.Max(1f, sh - 1f));

                        float hs = _cfg.CropHandleSize;
                        float hh = hs * 0.5f;
                        PointF[] corners =
                        {
                            new PointF(sx, sy), new PointF(sx + sw, sy),
                            new PointF(sx, sy + sh), new PointF(sx + sw, sy + sh)
                        };
                        using (var hFill = new SolidBrush(Color.White))
                        using (var hHover = new SolidBrush(Color.FromArgb(0, 174, 255)))
                        using (var hPen = new Pen(Color.FromArgb(0, 120, 212), 2f))
                        {
                            for (int ci = 0; ci < 4; ci++)
                            {
                                var pt = corners[ci];
                                bg.FillRectangle(_cropHoverHandle == ci ? hHover : hFill, pt.X - hh, pt.Y - hh, hs, hs);
                                bg.DrawRectangle(hPen, pt.X - hh, pt.Y - hh, hs, hs);
                            }
                            float barL = Math.Min(_cfg.CropEdgeLength, Math.Max(18f, sw * 0.3f));
                            float barH = Math.Min(_cfg.CropEdgeLength, Math.Max(18f, sh * 0.3f));
                            float barT = _cfg.CropEdgeThickness;
                            bg.FillRectangle(_cropHoverHandle == 4 ? hHover : hFill, sx + sw * 0.5f - barL * 0.5f, sy - barT * 0.5f, barL, barT);
                            bg.DrawRectangle(hPen, sx + sw * 0.5f - barL * 0.5f, sy - barT * 0.5f, barL, barT);
                            bg.FillRectangle(_cropHoverHandle == 5 ? hHover : hFill, sx + sw * 0.5f - barL * 0.5f, sy + sh - barT * 0.5f, barL, barT);
                            bg.DrawRectangle(hPen, sx + sw * 0.5f - barL * 0.5f, sy + sh - barT * 0.5f, barL, barT);
                            bg.FillRectangle(_cropHoverHandle == 6 ? hHover : hFill, sx - barT * 0.5f, sy + sh * 0.5f - barH * 0.5f, barT, barH);
                            bg.DrawRectangle(hPen, sx - barT * 0.5f, sy + sh * 0.5f - barH * 0.5f, barT, barH);
                            bg.FillRectangle(_cropHoverHandle == 7 ? hHover : hFill, sx + sw - barT * 0.5f, sy + sh * 0.5f - barH * 0.5f, barT, barH);
                            bg.DrawRectangle(hPen, sx + sw - barT * 0.5f, sy + sh * 0.5f - barH * 0.5f, barT, barH);
                        }

                        string dimTxt = activeCrop.Width + " × " + activeCrop.Height;
                        using (var bf = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                        using (var bBg = new SolidBrush(Color.FromArgb(190, 20, 20, 24)))
                        {
                            SizeF bsz = bg.MeasureString(dimTxt, bf);
                            float bx = sx;
                            float by = sy - bsz.Height - 6f;
                            if (by < 4f) by = sy + 6f;
                            bg.FillRectangle(bBg, bx, by, bsz.Width + 8f, bsz.Height + 2f);
                            bg.DrawString(dimTxt, bf, Brushes.White, bx + 4f, by + 1f);
                        }
                    }
                    else
                    {
                        using (var pen = new Pen(Color.FromArgb(140, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash })
                            bg.DrawRectangle(pen, sx, sy, Math.Max(1f, sw - 1f), Math.Max(1f, sh - 1f));
                    }
                }
                if (_tool != EditTool.Crop && !_drawing && _hoverPt.X != int.MinValue && (_tool == EditTool.Pen || _tool == EditTool.Highlighter || _tool == EditTool.Eraser))
                {
                    float d = (_tool == EditTool.Highlighter) ? _strokeWidth * 4f : ((_tool == EditTool.Eraser) ? _strokeWidth * 2.5f : _strokeWidth);
                    float sd = Math.Max(4f, d * _zoom);
                    float cx = _panX + _hoverPt.X * _zoom - sd / 2f;
                    float cy = _panY + _hoverPt.Y * _zoom - sd / 2f;
                    using (var pen = new Pen(_tool == EditTool.Eraser ? Color.White : _color, 1.2f))
                        bg.DrawEllipse(pen, cx, cy, sd, sd);
                }
            }

            IntPtr hdcWin = e.Graphics.GetHdc();
            try
            {
                Native.BitBlt(hdcWin, 0, 0, cw, ch, _backDc, 0, 0, Native.SRCCOPY);
            }
            finally
            {
                e.Graphics.ReleaseHdc(hdcWin);
            }
        }

        private void DrawGridOverlay(Graphics bg, float drawW, float drawH)
        {
            int n = _gridDivs;
            if (n < 2) return;
            using (var darkPen = new Pen(Color.FromArgb(140, 0, 0, 0), 2f))
            using (var lightPen = new Pen(Color.FromArgb(200, 0, 210, 255), 1f) { DashStyle = DashStyle.Dash })
            {
                if (_gridMode == GridMode.Both || _gridMode == GridMode.Vertical)
                {
                    for (int i = 1; i < n; i++)
                    {
                        float x = _panX + drawW * i / n;
                        bg.DrawLine(darkPen, x, _panY, x, _panY + drawH);
                        bg.DrawLine(lightPen, x, _panY, x, _panY + drawH);
                    }
                }
                if (_gridMode == GridMode.Both || _gridMode == GridMode.Horizontal)
                {
                    for (int i = 1; i < n; i++)
                    {
                        float y = _panY + drawH * i / n;
                        bg.DrawLine(darkPen, _panX, y, _panX + drawW, y);
                        bg.DrawLine(lightPen, _panX, y, _panX + drawW, y);
                    }
                }
            }

            float dpi = GetEffectiveDpi();
            float cellW = (_baseBmp.Width / (float)n) * 2.54f / dpi;
            float cellH = (_baseBmp.Height / (float)n) * 2.54f / dpi;
            string info = string.Format("1/{0} = {1:0.00}×{2:0.00} cm", n, cellW, cellH);
            using (var f = new Font("Segoe UI", 8.5f, FontStyle.Bold))
            using (var rbg = new SolidBrush(Color.FromArgb(190, 20, 20, 20)))
            {
                SizeF sz = bg.MeasureString(info, f);
                bg.FillRectangle(rbg, _panX + 6, _panY + 6, sz.Width + 8, sz.Height + 4);
                bg.DrawString(info, f, Brushes.DeepSkyBlue, _panX + 10, _panY + 8);
            }
        }

        private void DrawRulerOverlay(Graphics bg, float panX, float panY, float zoom, bool includeEdgeRulers)
        {
            float dpi = GetEffectiveDpi();
            float pxPerCm = dpi / 2.54f;

            if (includeEdgeRulers && _baseBmp != null)
            {
                float drawW = _baseBmp.Width * zoom;
                float drawH = _baseBmp.Height * zoom;
                float band = 18f;
                using (var bandBg = new SolidBrush(Color.FromArgb(185, 25, 25, 25)))
                using (var tickPen = new Pen(Color.FromArgb(200, 220, 220, 220), 1f))
                using (var f = new Font("Segoe UI", 7.5f))
                {
                    bg.FillRectangle(bandBg, panX, panY, drawW, band);
                    bg.FillRectangle(bandBg, panX, panY, band, drawH);

                    float stepPx = pxPerCm * 0.5f;
                    int idx = 0;
                    for (float x = 0; x <= _baseBmp.Width; x += stepPx, idx++)
                    {
                        float sx = panX + x * zoom;
                        float tickLen = (idx % 2 == 0) ? 10f : 5f;
                        bg.DrawLine(tickPen, sx, panY + band - tickLen, sx, panY + band);
                        if (idx % 2 == 0 && idx > 0)
                            bg.DrawString((idx / 2).ToString(), f, Brushes.White, sx + 2, panY + 1);
                    }

                    idx = 0;
                    for (float y = 0; y <= _baseBmp.Height; y += stepPx, idx++)
                    {
                        float sy = panY + y * zoom;
                        float tickLen = (idx % 2 == 0) ? 10f : 5f;
                        bg.DrawLine(tickPen, panX + band - tickLen, sy, panX + band, sy);
                        if (idx % 2 == 0 && idx > 0)
                            bg.DrawString((idx / 2).ToString(), f, Brushes.White, panX + 1, sy + 2);
                    }

                    if (_hoverPt.X != int.MinValue)
                    {
                        using (var hp = new Pen(Color.Gold, 1.5f))
                        {
                            float hx = panX + _hoverPt.X * zoom;
                            float hy = panY + _hoverPt.Y * zoom;
                            if (hx >= panX && hx <= panX + drawW) bg.DrawLine(hp, hx, panY, hx, panY + band);
                            if (hy >= panY && hy <= panY + drawH) bg.DrawLine(hp, panX, hy, panX + band, hy);
                        }
                    }
                }
            }

            if (_rulers.Count == 0) return;

            bg.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (var r in _rulers)
            {
                float x1 = panX + r.Start.X * zoom;
                float y1 = panY + r.Start.Y * zoom;
                float x2 = panX + r.End.X * zoom;
                float y2 = panY + r.End.Y * zoom;
                float dx = r.End.X - r.Start.X;
                float dy = r.End.Y - r.Start.Y;
                float distPx = (float)Math.Sqrt(dx * dx + dy * dy);
                if (distPx < 2f) continue;

                float screenDist = (float)Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
                float ux = (x2 - x1) / screenDist;
                float uy = (y2 - y1) / screenDist;
                float nx = -uy;
                float ny = ux;
                bool isActive = (r == _activeRuler);

                using (var refPen = new Pen(Color.FromArgb(110, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash })
                {
                    float refLen = Math.Min(50f, screenDist);
                    bg.DrawLine(refPen, x1, y1, x1 + refLen, y1);
                }

                double degRaw = Math.Atan2(-dy, dx) * 180.0 / Math.PI;
                double degAbs = Math.Abs(degRaw);
                if (screenDist >= 20f && degAbs >= 1.0 && degAbs <= 179.0)
                {
                    float rArc = Math.Min(32f, screenDist * 0.35f);
                    using (var arcPen = new Pen(Color.FromArgb(160, r.Accent), 1.3f))
                    {
                        float sweep = (float)(-degRaw);
                        bg.DrawArc(arcPen, x1 - rArc, y1 - rArc, rArc * 2f, rArc * 2f, 0f, sweep);
                    }
                }

                using (var rp = new Pen(r.Accent, isActive ? 2.4f : 1.8f))
                {
                    bg.DrawLine(rp, x1, y1, x2, y2);
                    bg.DrawLine(rp, x1 - nx * 7f, y1 - ny * 7f, x1 + nx * 7f, y1 + ny * 7f);
                    bg.DrawLine(rp, x2 - nx * 7f, y2 - ny * 7f, x2 + nx * 7f, y2 + ny * 7f);

                    float stepImgPx = pxPerCm * 0.5f;
                    int tIdx = 1;
                    for (float d = stepImgPx; d < distPx - 2f; d += stepImgPx, tIdx++)
                    {
                        float frac = d / distPx;
                        float tx = x1 + (x2 - x1) * frac;
                        float ty = y1 + (y2 - y1) * frac;
                        float tLen = (tIdx % 2 == 0) ? 7f : 4f;
                        bg.DrawLine(rp, tx - nx * tLen, ty - ny * tLen, tx + nx * tLen, ty + ny * tLen);
                    }
                }

                if (includeEdgeRulers)
                {
                    using (var hb = new SolidBrush(isActive ? Color.White : r.Accent))
                    using (var hp = new Pen(Color.Black, 1f))
                    {
                        float hr = isActive ? 4.5f : 3.5f;
                        bg.FillEllipse(hb, x1 - hr, y1 - hr, hr * 2f, hr * 2f);
                        bg.DrawEllipse(hp, x1 - hr, y1 - hr, hr * 2f, hr * 2f);
                        bg.FillEllipse(hb, x2 - hr, y2 - hr, hr * 2f, hr * 2f);
                        bg.DrawEllipse(hp, x2 - hr, y2 - hr, hr * 2f, hr * 2f);
                    }
                }

                float cm = distPx * 2.54f / dpi;
                using (var rf = new Font("Segoe UI", 9f, FontStyle.Bold))
                using (var rbg = new SolidBrush(Color.FromArgb(210, 20, 20, 20)))
                using (var tbr = new SolidBrush(r.Accent))
                {
                    string lbl = string.Format("{0:0.00} cm · ∠{1:0.0}° ({2:0} px)", cm, degAbs, distPx);
                    SizeF lsz = bg.MeasureString(lbl, rf);
                    float lx = (x1 + x2) / 2f - lsz.Width / 2f;
                    float ly = (y1 + y2) / 2f - lsz.Height - 10f;
                    bg.FillRectangle(rbg, lx - 4, ly - 2, lsz.Width + 8, lsz.Height + 4);
                    bg.DrawString(lbl, rf, tbr, lx, ly);
                }
            }

            if (_rulers.Count >= 2)
            {
                using (var vf = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                using (var vbg = new SolidBrush(Color.FromArgb(215, 20, 20, 20)))
                using (var vpen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.5f))
                {
                    for (int i = 0; i < _rulers.Count; i++)
                    {
                        for (int j = i + 1; j < _rulers.Count; j++)
                        {
                            var a = _rulers[i];
                            var b = _rulers[j];
                            Point[] aPts = { a.Start, a.End };
                            Point[] aOth = { a.End, a.Start };
                            Point[] bPts = { b.Start, b.End };
                            Point[] bOth = { b.End, b.Start };
                            for (int ia = 0; ia < 2; ia++)
                            {
                                for (int ib = 0; ib < 2; ib++)
                                {
                                    int ddx = aPts[ia].X - bPts[ib].X;
                                    int ddy = aPts[ia].Y - bPts[ib].Y;
                                    if (ddx * ddx + ddy * ddy <= 4)
                                    {
                                        double v1x = aOth[ia].X - aPts[ia].X;
                                        double v1y = aOth[ia].Y - aPts[ia].Y;
                                        double v2x = bOth[ib].X - bPts[ib].X;
                                        double v2y = bOth[ib].Y - bPts[ib].Y;
                                        double l1 = Math.Sqrt(v1x * v1x + v1y * v1y);
                                        double l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                                        if (l1 >= 5.0 && l2 >= 5.0)
                                        {
                                            double ang1 = Math.Atan2(v1y, v1x) * 180.0 / Math.PI;
                                            double ang2 = Math.Atan2(v2y, v2x) * 180.0 / Math.PI;
                                            double sweep = ang2 - ang1;
                                            while (sweep > 180.0) sweep -= 360.0;
                                            while (sweep < -180.0) sweep += 360.0;
                                            double interior = Math.Abs(sweep);

                                            float vx = panX + aPts[ia].X * zoom;
                                            float vy = panY + aPts[ia].Y * zoom;
                                            float rV = (float)Math.Min(28.0, Math.Min(l1, l2) * zoom * 0.35);
                                            if (rV >= 8f)
                                                bg.DrawArc(vpen, vx - rV, vy - rV, rV * 2f, rV * 2f, (float)ang1, (float)sweep);

                                            double midAng = (ang1 + sweep * 0.5) * Math.PI / 180.0;
                                            float tx = vx + (float)(Math.Cos(midAng) * (rV + 14f));
                                            float ty = vy + (float)(Math.Sin(midAng) * (rV + 14f));
                                            string vLbl = string.Format("∠{0:0.0}°", interior);
                                            SizeF vsz = bg.MeasureString(vLbl, vf);
                                            bg.FillRectangle(vbg, tx - vsz.Width / 2f - 3, ty - vsz.Height / 2f - 1, vsz.Width + 6, vsz.Height + 2);
                                            bg.DrawString(vLbl, vf, Brushes.White, tx - vsz.Width / 2f, ty - vsz.Height / 2f);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private void RenderStroke(Graphics g, EditTool tool, Point p1, Point p2, List<Point> pts)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (tool == EditTool.Pen)
            {
                if (pts.Count < 2)
                {
                    using (var br = new SolidBrush(_color))
                        g.FillEllipse(br, p1.X - _strokeWidth / 2f, p1.Y - _strokeWidth / 2f, _strokeWidth, _strokeWidth);
                    return;
                }
                using (var pen = new Pen(_color, _strokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, pts.ToArray());
            }
            else if (tool == EditTool.Highlighter)
            {
                float w = _strokeWidth * 4f;
                if (pts.Count < 2) return;
                using (var pen = new Pen(Color.FromArgb(110, _color), w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, pts.ToArray());
            }
            else if (tool == EditTool.Eraser)
            {
                float ew = Math.Max(4f, _strokeWidth * 2.5f);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.SmoothingMode = SmoothingMode.None;
                using (var tb = new TextureBrush(_origBmp))
                using (var pen = new Pen(tb, ew) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (pts.Count < 2)
                        g.FillEllipse(tb, p1.X - ew / 2f, p1.Y - ew / 2f, ew, ew);
                    else
                        g.DrawLines(pen, pts.ToArray());
                }
                g.CompositingMode = CompositingMode.SourceOver;
            }
            else if (tool == EditTool.Rect)
            {
                Rectangle r = NormRect(p1, p2);
                if (r.Width < 2 && r.Height < 2) return;
                using (var pen = new Pen(_color, _strokeWidth) { LineJoin = LineJoin.Round })
                {
                    if (_shapeKind == ShapeKind.Rect)
                    {
                        g.DrawRectangle(pen, r);
                    }
                    else if (_shapeKind == ShapeKind.Circle)
                    {
                        g.DrawEllipse(pen, r);
                    }
                    else if (_shapeKind == ShapeKind.Line)
                    {
                        g.DrawLine(pen, p1, p2);
                    }
                    else if (_shapeKind == ShapeKind.Triangle)
                    {
                        Point[] tri = { new Point(r.Left + r.Width / 2, r.Top), new Point(r.Right, r.Bottom), new Point(r.Left, r.Bottom) };
                        g.DrawPolygon(pen, tri);
                    }
                    else if (_shapeKind == ShapeKind.RoundedRect)
                    {
                        int rad = Math.Max(4, Math.Min(r.Width, r.Height) / 5);
                        int d = rad * 2;
                        using (var gp = new GraphicsPath())
                        {
                            gp.AddArc(r.Left, r.Top, d, d, 180, 90);
                            gp.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                            gp.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
                            gp.CloseFigure();
                            g.DrawPath(pen, gp);
                        }
                    }
                    else if (_shapeKind == ShapeKind.Star)
                    {
                        float cx = r.Left + r.Width / 2f;
                        float cy = r.Top + r.Height / 2f;
                        float rx = r.Width / 2f;
                        float ry = r.Height / 2f;
                        var ptsStar = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double ang = -Math.PI / 2.0 + i * Math.PI / 5.0;
                            float k = (i % 2 == 0) ? 1.0f : 0.42f;
                            ptsStar[i] = new PointF(cx + (float)Math.Cos(ang) * rx * k, cy + (float)Math.Sin(ang) * ry * k);
                        }
                        g.DrawPolygon(pen, ptsStar);
                    }
                }
            }
            else if (tool == EditTool.Arrow)
            {
                if (Math.Abs(p2.X - p1.X) + Math.Abs(p2.Y - p1.Y) < 4) return;
                using (var pen = new Pen(_color, _strokeWidth) { EndCap = LineCap.Custom, CustomEndCap = new AdjustableArrowCap(4f + _strokeWidth * 0.4f, 5f + _strokeWidth * 0.4f) })
                    g.DrawLine(pen, p1, p2);
            }
            else if (tool == EditTool.Blur)
            {
                Rectangle r = NormRect(p1, p2);
                using (var pen = new Pen(Color.White, 1f) { DashStyle = DashStyle.Dash })
                    g.DrawRectangle(pen, r);
            }
        }

        private TextItem HitTestText(Point imgPt)
        {
            if (_texts.Count == 0) return null;
            using (Graphics g = _canvas.CreateGraphics())
            {
                for (int i = _texts.Count - 1; i >= 0; i--)
                {
                    var t = _texts[i];
                    using (var f = new Font("Segoe UI", t.FontSize, FontStyle.Bold))
                    {
                        SizeF sz = g.MeasureString(t.Text, f);
                        if (imgPt.X >= t.X - 4 && imgPt.X <= t.X + sz.Width + 4 &&
                            imgPt.Y >= t.Y - 4 && imgPt.Y <= t.Y + sz.Height + 4)
                            return t;
                    }
                }
            }
            return null;
        }

        private void PromptEditText(TextItem existing)
        {
            Point screenLoc = ImageToScreen(new Point((int)existing.X, (int)existing.Y));
            var tb = new TextBox
            {
                Location = screenLoc,
                Width = 220,
                Text = existing.Text,
                BackColor = Color.FromArgb(30, 30, 30),
                ForeColor = existing.Color,
                Font = new Font("Segoe UI", Math.Max(9f, existing.FontSize), FontStyle.Bold),
                BorderStyle = BorderStyle.FixedSingle
            };
            bool committed = false;
            Action commit = () =>
            {
                if (committed) return;
                committed = true;
                string txt = tb.Text;
                _canvas.Controls.Remove(tb);
                tb.Dispose();
                if (!string.IsNullOrWhiteSpace(txt) && txt != existing.Text)
                {
                    PushUndo(false);
                    existing.Text = txt;
                    _canvas.Invalidate();
                }
            };
            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(); }
                else if (e.KeyCode == Keys.Escape) { committed = true; _canvas.Controls.Remove(tb); tb.Dispose(); }
            };
            tb.LostFocus += (s, e) => commit();
            _canvas.Controls.Add(tb);
            tb.Focus();
            tb.SelectAll();
        }

        private void PromptTextAt(Point imgLoc, Point screenLoc)
        {
            float fsz = Math.Max(10f, 9f + _strokeWidth);
            var tb = new TextBox
            {
                Location = screenLoc,
                Width = 200,
                BackColor = Color.FromArgb(30, 30, 30),
                ForeColor = _color,
                Font = new Font("Segoe UI", fsz, FontStyle.Bold),
                BorderStyle = BorderStyle.FixedSingle
            };
            bool committed = false;
            Action commit = () =>
            {
                if (committed) return;
                committed = true;
                string txt = tb.Text;
                _canvas.Controls.Remove(tb);
                tb.Dispose();
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    PushUndo(false);
                    var item = new TextItem { Text = txt, X = imgLoc.X, Y = imgLoc.Y, FontSize = fsz, Color = _color };
                    _texts.Add(item);
                    _selectedText = item;
                    _canvas.Invalidate();
                }
            };
            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(); }
                else if (e.KeyCode == Keys.Escape) { committed = true; _canvas.Controls.Remove(tb); tb.Dispose(); }
            };
            tb.LostFocus += (s, e) => commit();
            _canvas.Controls.Add(tb);
            tb.Focus();
        }

        private void DrawBrace(Graphics g, PointF p1, PointF p2, bool flipped, Color color, float width)
        {
            float dx = p2.X - p1.X;
            float dy = p2.Y - p1.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 6f) return;

            float ux = dx / len;
            float uy = dy / len;
            float nx = -uy * (flipped ? -1f : 1f);
            float ny = ux * (flipped ? -1f : 1f);

            float depth = Math.Min(_cfg.BraceMaxDepth, Math.Max(8f, len * _cfg.BraceDepthRatio));
            float halfD = depth * 0.5f;

            PointF mid = new PointF((p1.X + p2.X) * 0.5f + nx * depth, (p1.Y + p2.Y) * 0.5f + ny * depth);
            PointF q1 = new PointF(p1.X + ux * (len * 0.14f) + nx * halfD, p1.Y + uy * (len * 0.14f) + ny * halfD);
            PointF q2 = new PointF(p1.X + ux * (len * 0.42f) + nx * halfD, p1.Y + uy * (len * 0.42f) + ny * halfD);
            PointF q3 = new PointF(p2.X - ux * (len * 0.42f) + nx * halfD, p2.Y - uy * (len * 0.42f) + ny * halfD);
            PointF q4 = new PointF(p2.X - ux * (len * 0.14f) + nx * halfD, p2.Y - uy * (len * 0.14f) + ny * halfD);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                path.AddBezier(p1, q1, q2, mid);
                path.AddBezier(mid, q3, q4, p2);
                g.DrawPath(pen, path);
            }
        }

        private void DrawBraceOverlay(Graphics g, float panX, float panY, float zoom, bool showHandles)
        {
            foreach (var b in _braces)
            {
                PointF p1 = new PointF(panX + b.Start.X * zoom, panY + b.Start.Y * zoom);
                PointF p2 = new PointF(panX + b.End.X * zoom, panY + b.End.Y * zoom);
                DrawBrace(g, p1, p2, b.Flipped, b.Color, Math.Max(1.5f, b.Width * zoom));
                if (showHandles && b == _activeBrace)
                {
                    using (var fill = new SolidBrush(Color.White))
                    using (var pen = new Pen(b.Color, 1.5f))
                    {
                        g.FillEllipse(fill, p1.X - 5f, p1.Y - 5f, 10f, 10f);
                        g.DrawEllipse(pen, p1.X - 5f, p1.Y - 5f, 10f, 10f);
                        g.FillEllipse(fill, p2.X - 5f, p2.Y - 5f, 10f, 10f);
                        g.DrawEllipse(pen, p2.X - 5f, p2.Y - 5f, 10f, 10f);
                    }
                }
            }
        }

        private bool HitTestBrace(Point screenPt, out BraceItem hit, out int part)
        {
            hit = null;
            part = 0;
            for (int i = _braces.Count - 1; i >= 0; i--)
            {
                var b = _braces[i];
                Point s1 = ImageToScreen(b.Start);
                Point s2 = ImageToScreen(b.End);
                if ((screenPt.X - s1.X) * (screenPt.X - s1.X) + (screenPt.Y - s1.Y) * (screenPt.Y - s1.Y) <= 144)
                {
                    hit = b; part = 1; return true;
                }
                if ((screenPt.X - s2.X) * (screenPt.X - s2.X) + (screenPt.Y - s2.Y) * (screenPt.Y - s2.Y) <= 144)
                {
                    hit = b; part = 2; return true;
                }
                float dx = s2.X - s1.X, dy = s2.Y - s1.Y;
                float lenSq = dx * dx + dy * dy;
                if (lenSq > 4f)
                {
                    float t = Math.Max(0f, Math.Min(1f, ((screenPt.X - s1.X) * dx + (screenPt.Y - s1.Y) * dy) / lenSq));
                    float px = s1.X + t * dx, py = s1.Y + t * dy;
                    if ((screenPt.X - px) * (screenPt.X - px) + (screenPt.Y - py) * (screenPt.Y - py) <= 256f)
                    {
                        hit = b; part = 3; return true;
                    }
                }
            }
            return false;
        }

        private int HitTestCropHandle(Point screenPt)
        {
            if (_cropRect.Width < 4 || _cropRect.Height < 4) return -1;
            float sx = _panX + _cropRect.X * _zoom;
            float sy = _panY + _cropRect.Y * _zoom;
            float sw = _cropRect.Width * _zoom;
            float sh = _cropRect.Height * _zoom;
            float pad = _cfg.CropHitPadding;
            float padSq = pad * pad;
            PointF[] corners =
            {
                new PointF(sx, sy), new PointF(sx + sw, sy),
                new PointF(sx, sy + sh), new PointF(sx + sw, sy + sh)
            };
            for (int i = 0; i < corners.Length; i++)
            {
                float dx = screenPt.X - corners[i].X;
                float dy = screenPt.Y - corners[i].Y;
                if (dx * dx + dy * dy <= padSq) return i;
            }
            float edgePad = Math.Max(10f, pad - 4f);
            if (screenPt.X >= sx - edgePad && screenPt.X <= sx + sw + edgePad)
            {
                if (Math.Abs(screenPt.Y - sy) <= edgePad) return 4;
                if (Math.Abs(screenPt.Y - (sy + sh)) <= edgePad) return 5;
            }
            if (screenPt.Y >= sy - edgePad && screenPt.Y <= sy + sh + edgePad)
            {
                if (Math.Abs(screenPt.X - sx) <= edgePad) return 6;
                if (Math.Abs(screenPt.X - (sx + sw)) <= edgePad) return 7;
            }
            if (screenPt.X >= sx && screenPt.X <= sx + sw && screenPt.Y >= sy && screenPt.Y <= sy + sh)
                return 8;
            return -1;
        }

        private void EnsureCropBar()
        {
            if (_cropBar != null) return;
            _cropBar = new Panel
            {
                Height = 36,
                Width = 172,
                BackColor = Color.FromArgb(26, 26, 30),
                Visible = false
            };
            var okBtn = new NoFocusButton
            {
                Text = "✓ Cắt",
                Location = new Point(5, 5),
                Size = new Size(82, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 128, 72),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            okBtn.FlatAppearance.BorderSize = 0;
            okBtn.Click += (s, e) => ApplyCrop();

            var resetBtn = new NoFocusButton
            {
                Text = "↺ Reset",
                Location = new Point(92, 5),
                Size = new Size(75, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 52, 60),
                ForeColor = Color.FromArgb(230, 230, 235),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            resetBtn.FlatAppearance.BorderSize = 0;
            resetBtn.Click += (s, e) =>
            {
                _cropRect = new Rectangle(0, 0, _baseBmp.Width, _baseBmp.Height);
                _cropDragMode = 0;
                UpdateCropBar();
                _canvas.Invalidate();
            };

            _cropBar.Controls.Add(okBtn);
            _cropBar.Controls.Add(resetBtn);
            _canvas.Controls.Add(_cropBar);
        }

        private void UpdateCropBar()
        {
            if (!_cfg.ShowCropBar || _tool != EditTool.Crop || _cropRect.Width < 4 || _cropRect.Height < 4 || _drawing)
            {
                if (_cropBar != null) _cropBar.Visible = false;
                return;
            }
            EnsureCropBar();
            int sx = (int)(_panX + _cropRect.X * _zoom);
            int sy = (int)(_panY + _cropRect.Y * _zoom);
            int sw = (int)(_cropRect.Width * _zoom);
            int sh = (int)(_cropRect.Height * _zoom);
            int bx = sx + sw - _cropBar.Width;
            int by = sy + sh + 14;
            if (by + _cropBar.Height > _canvas.Height - 6) by = sy - _cropBar.Height - 14;
            bx = Math.Max(6, Math.Min(_canvas.Width - _cropBar.Width - 6, bx));
            by = Math.Max(6, Math.Min(_canvas.Height - _cropBar.Height - 6, by));
            _cropBar.Location = new Point(bx, by);
            _cropBar.Visible = true;
            _cropBar.BringToFront();
        }

        private static Rectangle NormRect(Point a, Point b)
        {
            return new Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        }

        private static unsafe void ApplyMosaicFast(Bitmap bmp, Rectangle rect, int blockSize)
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = rect.Top; y < rect.Bottom; y += blockSize)
                {
                    int h = Math.Min(blockSize, rect.Bottom - y);
                    int sy = y + h / 2;
                    for (int x = rect.Left; x < rect.Right; x += blockSize)
                    {
                        int w = Math.Min(blockSize, rect.Right - x);
                        int sx = x + w / 2;
                        byte* sample = scan0 + sy * stride + sx * 4;
                        byte b = sample[0], g = sample[1], r = sample[2], a = sample[3];
                        for (int dy = 0; dy < h; dy++)
                        {
                            byte* row = scan0 + (y + dy) * stride + x * 4;
                            for (int dx = 0; dx < w; dx++)
                            {
                                row[0] = b; row[1] = g; row[2] = r; row[3] = a;
                                row += 4;
                            }
                        }
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseDisplayCache();
                ReleaseBackBuffer();
                _bgBrush.Dispose();
                if (_baseBmp != null) _baseBmp.Dispose();
                if (_origBmp != null) _origBmp.Dispose();
                ClearUndoEntries(_undoList);
                ClearUndoEntries(_redoList);
                _statusLbl.Font.Dispose();
                _sizeLbl.Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
