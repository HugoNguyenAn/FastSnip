using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace FastSnip
{
    enum StitchResult
    {
        Appended,
        NoChange,
        NoOverlap,
        LimitReached
    }

    sealed class ScrollStitcher : IDisposable
    {
        private const int Buckets = 24;
        private readonly List<Bitmap> _slices = new List<Bitmap>();
        private Bitmap _pendingFooter;
        private Bitmap _prevFrame;
        private byte[] _prevSigs;
        private ulong[] _prevExact;
        private bool[] _prevContent;
        private int _totalHeight;
        private readonly int _width;
        private readonly int _frameHeight;
        private readonly int _maxTotalHeight;

        public int FrameCount { get { return _slices.Count; } }
        public int TotalHeight { get { return _totalHeight; } }

        public ScrollStitcher(int width, int frameHeight, int maxTotalHeight)
        {
            _width = width;
            _frameHeight = frameHeight;
            _maxTotalHeight = maxTotalHeight;
        }

        public StitchResult TryAppend(Bitmap frame)
        {
            if (frame == null || frame.Width != _width || frame.Height != _frameHeight)
                return StitchResult.NoOverlap;

            bool[] content;
            ulong[] exact;
            byte[] sigs = ComputeRowSignatures(frame, out content, out exact);

            if (_prevFrame == null)
            {
                _prevFrame = (Bitmap)frame.Clone();
                _prevSigs = sigs;
                _prevExact = exact;
                _prevContent = content;
                _slices.Add((Bitmap)frame.Clone());
                _totalHeight = _frameHeight;
                return StitchResult.Appended;
            }

            if (IsNearlyIdentical(_prevSigs, _prevExact, sigs, exact, _frameHeight))
                return StitchResult.NoChange;

            // If content rows match identically at dy=0 (page did not actually scroll),
            // do not let repeating list backgrounds or hover/scrollbar fades trigger a fake shift.
            int zeroContentExact = 0;
            for (int y = 0; y < _frameHeight; y++)
            {
                if (_prevExact[y] == exact[y] && (_prevContent[y] || content[y]))
                    zeroContentExact++;
            }

            int bestShiftContentExact;
            int dy = FindBestShift(_prevSigs, _prevExact, _prevContent, sigs, exact, content, _frameHeight, out bestShiftContentExact);
            if (dy <= 2)
                return StitchResult.NoOverlap;

            if (zeroContentExact > 0 && zeroContentExact >= bestShiftContentExact && zeroContentExact >= Math.Max(4, _frameHeight / 40))
                return StitchResult.NoChange;

            int footerH = DetectStaticFooter(_prevSigs, sigs, _frameHeight, dy);
            if (footerH > 0)
            {
                if (_pendingFooter == null && _slices.Count == 1 && _slices[0].Height > footerH)
                {
                    Bitmap oldFirst = _slices[0];
                    int keepH = oldFirst.Height - footerH;
                    _slices[0] = oldFirst.Clone(new Rectangle(0, 0, _width, keepH), PixelFormat.Format32bppArgb);
                    _totalHeight -= footerH;
                    oldFirst.Dispose();
                }
                if (_pendingFooter != null) _pendingFooter.Dispose();
                _pendingFooter = frame.Clone(new Rectangle(0, _frameHeight - footerH, _width, footerH), PixelFormat.Format32bppArgb);
            }

            if (_totalHeight + dy > _maxTotalHeight)
            {
                int remaining = _maxTotalHeight - _totalHeight;
                if (remaining <= 0) return StitchResult.LimitReached;
                dy = remaining;
            }

            int sliceY = _frameHeight - dy - footerH;
            if (sliceY < 0) sliceY = _frameHeight - dy;
            var sliceRect = new Rectangle(0, sliceY, _width, dy);
            Bitmap slice = frame.Clone(sliceRect, PixelFormat.Format32bppArgb);
            _slices.Add(slice);
            _totalHeight += dy;

            _prevFrame.Dispose();
            _prevFrame = (Bitmap)frame.Clone();
            _prevSigs = sigs;
            _prevExact = exact;
            _prevContent = content;

            return _totalHeight >= _maxTotalHeight ? StitchResult.LimitReached : StitchResult.Appended;
        }

        public Bitmap BuildFinalBitmap()
        {
            if (_slices.Count == 0) return null;
            int footerH = _pendingFooter != null ? _pendingFooter.Height : 0;
            if (_slices.Count == 1 && footerH == 0) return (Bitmap)_slices[0].Clone();

            var result = new Bitmap(_width, _totalHeight + footerH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                int y = 0;
                for (int i = 0; i < _slices.Count; i++)
                {
                    Bitmap s = _slices[i];
                    g.DrawImageUnscaled(s, 0, y);
                    y += s.Height;
                }
                if (_pendingFooter != null)
                {
                    g.DrawImageUnscaled(_pendingFooter, 0, y);
                }
            }
            return result;
        }

        private static unsafe byte[] ComputeRowSignatures(Bitmap bmp, out bool[] isContent, out ulong[] exactHashes)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int marginLeft = Math.Min(8, Math.Max(0, w / 25));
            int marginRight = Math.Min(28, Math.Max(0, w / 10));
            int sampleStart = marginLeft;
            int sampleW = w - marginLeft - marginRight;
            if (sampleW < Buckets)
            {
                sampleStart = 0;
                sampleW = w;
            }

            byte[] sigs = new byte[h * Buckets];
            isContent = new bool[h];
            exactHashes = new ulong[h];
            var rect = new Rectangle(0, 0, w, h);
            BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)bd.Scan0;
                int stride = bd.Stride;

                for (int y = 0; y < h; y++)
                {
                    uint* row = (uint*)(scan0 + y * stride);
                    int rowOff = y * Buckets;
                    int minB = 255;
                    int maxB = 0;
                    int edgeSum = 0;
                    int prevB = -1;
                    ulong exHash = 14695981039346656037UL;
                    int exStep = sampleW > 300 ? 2 : 1;
                    for (int x = sampleStart; x < sampleStart + sampleW; x += exStep)
                    {
                        exHash ^= (row[x] & 0x00FCFCFCU);
                        exHash *= 1099511628211UL;
                    }
                    exactHashes[y] = exHash;

                    for (int b = 0; b < Buckets; b++)
                    {
                        int x0 = sampleStart + (b * sampleW) / Buckets;
                        int x1 = sampleStart + ((b + 1) * sampleW) / Buckets;
                        if (x1 <= x0) x1 = x0 + 1;
                        if (x1 > w) x1 = w;

                        int sum = 0;
                        int cnt = 0;
                        int step = (x1 - x0) > 16 ? 2 : 1;
                        for (int x = x0; x < x1; x += step)
                        {
                            uint px = row[x];
                            int r = (int)((px >> 16) & 0xFF);
                            int g = (int)((px >> 8) & 0xFF);
                            int bl = (int)(px & 0xFF);
                            sum += (r * 77 + g * 150 + bl * 29) >> 8;
                            cnt++;
                        }
                        byte avg = (byte)(cnt > 0 ? sum / cnt : 0);
                        sigs[rowOff + b] = avg;
                        if (avg < minB) minB = avg;
                        if (avg > maxB) maxB = avg;
                        if (prevB >= 0) edgeSum += Math.Abs(avg - prevB);
                        prevB = avg;
                    }

                    isContent[y] = (maxB - minB >= 10) || (edgeSum >= 24);
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return sigs;
        }

        private static bool RowsMatch(byte[] a, int rowA, byte[] b, int rowB)
        {
            int offA = rowA * Buckets;
            int offB = rowB * Buckets;
            int diffCount = 0;
            for (int i = 0; i < Buckets; i++)
            {
                int d = a[offA + i] - b[offB + i];
                if (d < 0) d = -d;
                if (d > 6)
                {
                    diffCount++;
                    if (diffCount > 2) return false;
                }
            }
            return true;
        }

        private static bool IsNearlyIdentical(byte[] prevSigs, ulong[] prevExact, byte[] currSigs, ulong[] currExact, int h)
        {
            int exactMatches = 0;
            for (int y = 0; y < h; y++)
            {
                if (prevExact[y] == currExact[y]) exactMatches++;
            }
            if (exactMatches * 100 >= h * 90) return true;

            int matches = 0;
            for (int y = 0; y < h; y++)
            {
                if (prevExact[y] == currExact[y] || RowsMatch(prevSigs, y, currSigs, y)) matches++;
            }
            return matches * 1000 >= h * 960;
        }

        private static int DetectStaticFooter(byte[] prev, byte[] curr, int h, int dy)
        {
            int maxCheck = Math.Min(h / 4, dy - 1);
            if (maxCheck < 4) return 0;
            int footerH = 0;
            for (int k = 0; k < maxCheck; k++)
            {
                int y = h - 1 - k;
                if (RowsMatch(prev, y, curr, y))
                    footerH++;
                else
                    break;
            }
            return footerH >= 4 ? footerH : 0;
        }

        private static int FindBestShift(byte[] prev, ulong[] prevExact, bool[] prevContent, byte[] curr, ulong[] currExact, bool[] currContent, int h, out int bestContentExact)
        {
            int minMatchRun = Math.Max(8, h / 16);
            int bestDy = 0;
            bestContentExact = 0;
            double bestNormScore = 0.0;

            for (int dy = 4; dy <= h - minMatchRun; dy++)
            {
                int run = 0;
                int maxRun = 0;
                int weightedMatches = 0;
                int contentMatches = 0;
                int contentExact = 0;
                int overlapLen = h - dy;

                for (int y = 0; y < overlapLen; y++)
                {
                    bool exact = prevExact[y + dy] == currExact[y];
                    if (exact || RowsMatch(prev, y + dy, curr, y))
                    {
                        run++;
                        bool isC = prevContent[y + dy] || currContent[y];
                        if (exact && isC)
                        {
                            contentExact++;
                            contentMatches++;
                            weightedMatches += 25;
                        }
                        else if (exact)
                        {
                            weightedMatches += 4;
                        }
                        else if (isC)
                        {
                            contentMatches++;
                            weightedMatches += 5;
                        }
                        else
                        {
                            weightedMatches += 1;
                        }
                        if (run > maxRun) maxRun = run;
                    }
                    else
                    {
                        run = 0;
                    }
                }

                if (maxRun >= minMatchRun && (contentMatches >= 2 || maxRun >= h / 8))
                {
                    double normScore = (weightedMatches + maxRun * 2.0) / overlapLen;
                    if (normScore > bestNormScore)
                    {
                        bestNormScore = normScore;
                        bestDy = dy;
                        bestContentExact = contentExact;
                    }
                }
            }

            return bestDy;
        }

        public void Dispose()
        {
            if (_pendingFooter != null)
            {
                _pendingFooter.Dispose();
                _pendingFooter = null;
            }
            if (_prevFrame != null)
            {
                _prevFrame.Dispose();
                _prevFrame = null;
            }
            for (int i = 0; i < _slices.Count; i++)
                _slices[i].Dispose();
            _slices.Clear();
        }
    }
}
