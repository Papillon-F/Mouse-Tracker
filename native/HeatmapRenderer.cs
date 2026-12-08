using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MouseHeatmapApp
{
    public sealed class RenderOptions
    {
        public string Mode = "drags_clicks"; // drags_clicks, drags, clicks, typing_clicks, all
        public string Palette = "inferno";   // inferno, thermal, viridis, cyber
        public int Radius = 32;
        public float Intensity = 0.55f;
        public float HeatmapOpacity = 0.85f;
        public float BackdropOpacity = 0.35f;
        public bool ShowHeatmap = true;
        public bool ShowDrags = true;
        public bool ShowClicks = true;
        public bool ShowTypingClicks = true;
        public bool ShowMoves = false;
        public bool ShowWheels = true;
        public bool ShowMonitors = true;
        public double PlaybackProgress = 1.0;
    }

    public sealed class HitItem
    {
        public bool IsDrag;
        public ClickEvent Click;
        public DragEvent Drag;
    }

    public sealed class HeatmapRenderer : IDisposable
    {
        private Bitmap _heatBitmap;
        private int _heatW;
        private int _heatH;
        private float[] _accum;
        private byte[] _rgba;
        private float[] _kernel;
        private int _kernelRadius = -1;
        private readonly byte[] _lut = new byte[256 * 4];
        private string _lutPalette = "";

        public void Dispose()
        {
            if (_heatBitmap != null)
            {
                _heatBitmap.Dispose();
                _heatBitmap = null;
            }
        }

        public static readonly Color TypingClickColor = Color.FromArgb(250, 204, 21); // Exclusive bright yellow

        public static Color ColorForButton(string button)
        {
            if (button == "right") return Color.FromArgb(244, 114, 182);
            if (button == "middle") return Color.FromArgb(167, 139, 250);
            if (button == "x1") return Color.FromArgb(129, 140, 248);
            if (button == "x2") return Color.FromArgb(52, 211, 153);
            return Color.FromArgb(56, 189, 248);
        }

        public void RebuildHeatmap(QueryResult data, Rectangle bounds, RenderOptions opts)
        {
            int bw = Math.Max(1, bounds.Width);
            int bh = Math.Max(1, bounds.Height);
            double heatScale = Math.Min(1.0, 960.0 / Math.Max(bw, bh));
            int hw = Math.Max(64, (int)Math.Round(bw * heatScale));
            int hh = Math.Max(64, (int)Math.Round(bh * heatScale));

            if (_heatBitmap == null || _heatW != hw || _heatH != hh)
            {
                if (_heatBitmap != null) _heatBitmap.Dispose();
                _heatW = hw;
                _heatH = hh;
                _heatBitmap = new Bitmap(hw, hh, PixelFormat.Format32bppArgb);
                _accum = new float[hw * hh];
                _rgba = new byte[hw * hh * 4];
            }
            else
            {
                Array.Clear(_accum, 0, _accum.Length);
                Array.Clear(_rgba, 0, _rgba.Length);
            }

            EnsureLut(opts.Palette);
            int brushR = Math.Max(4, (int)Math.Round(opts.Radius * heatScale));
            EnsureKernel(brushR);

            float stampStrength = Math.Min(1.0f, Math.Max(0.04f, opts.Intensity * 0.45f));
            int ox = -bounds.X;
            int oy = -bounds.Y;

            bool incNormalClicks = (opts.Mode == "drags_clicks" || opts.Mode == "clicks" || opts.Mode == "all") && opts.ShowClicks;
            bool incTypingClicks = (opts.Mode == "drags_clicks" || opts.Mode == "clicks" || opts.Mode == "typing_clicks" || opts.Mode == "all") && opts.ShowTypingClicks;
            if (opts.Mode == "typing_clicks") incTypingClicks = true;
            bool incDrags = (opts.Mode == "drags_clicks" || opts.Mode == "drags" || opts.Mode == "all") && opts.ShowDrags;
            bool incMoves = opts.Mode == "all";
            bool incWheels = (opts.Mode == "drags_clicks" || opts.Mode == "all") && opts.ShowWheels;

            if (incMoves)
            {
                for (int i = 0; i < data.Moves.Count; i++)
                {
                    MoveEvent m = data.Moves[i];
                    StampPoint((m.X + ox) * heatScale, (m.Y + oy) * heatScale, stampStrength * 0.35f, brushR);
                }
            }

            if (incWheels)
            {
                for (int i = 0; i < data.Wheels.Count; i++)
                {
                    WheelEvent w = data.Wheels[i];
                    StampPoint((w.X + ox) * heatScale, (w.Y + oy) * heatScale, stampStrength * 0.65f, brushR);
                }
            }

            if (incDrags)
            {
                for (int i = 0; i < data.Drags.Count; i++)
                {
                    DragEvent d = data.Drags[i];
                    List<DragPoint> pts = d.Path;
                    if (pts == null || pts.Count == 0) continue;

                    DragPoint prev = pts[0];
                    StampPoint((prev.X + ox) * heatScale, (prev.Y + oy) * heatScale, stampStrength * 0.95f, brushR);
                    for (int j = 1; j < pts.Count; j++)
                    {
                        DragPoint cur = pts[j];
                        double seg = Math.Sqrt((double)(cur.X - prev.X) * (cur.X - prev.X) + (double)(cur.Y - prev.Y) * (cur.Y - prev.Y));
                        int steps = Math.Max(1, (int)(seg / 12.0));
                        for (int s = 1; s <= steps; s++)
                        {
                            double t = (double)s / steps;
                            double wx = prev.X + (cur.X - prev.X) * t;
                            double wy = prev.Y + (cur.Y - prev.Y) * t;
                            StampPoint((wx + ox) * heatScale, (wy + oy) * heatScale, stampStrength * 0.55f, brushR);
                        }
                        prev = cur;
                    }
                    StampPoint((d.EndX + ox) * heatScale, (d.EndY + oy) * heatScale, stampStrength * 0.95f, brushR);
                }
            }

            if (incNormalClicks || incTypingClicks)
            {
                for (int i = 0; i < data.Clicks.Count; i++)
                {
                    ClickEvent c = data.Clicks[i];
                    if (c.IsTypingClick && !incTypingClicks) continue;
                    if (!c.IsTypingClick && !incNormalClicks) continue;
                    StampPoint((c.X + ox) * heatScale, (c.Y + oy) * heatScale, stampStrength, brushR);
                }
            }

            // Colorize accumulation buffer into BGRA bytes via LUT
            int len = _accum.Length;
            for (int i = 0; i < len; i++)
            {
                float v = _accum[i];
                if (v <= 0.002f) continue;
                int idx = (int)(Math.Min(1.0f, v) * 255.0f);
                if (idx <= 0) continue;
                int li = idx * 4;
                int pi = i * 4;
                _rgba[pi] = _lut[li + 2];     // B
                _rgba[pi + 1] = _lut[li + 1]; // G
                _rgba[pi + 2] = _lut[li];     // R
                _rgba[pi + 3] = _lut[li + 3]; // A
            }

            BitmapData bmpData = _heatBitmap.LockBits(new Rectangle(0, 0, hw, hh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(_rgba, 0, bmpData.Scan0, _rgba.Length);
            _heatBitmap.UnlockBits(bmpData);
        }

        public void DrawScene(
            Graphics g,
            Size canvasSize,
            List<MonitorRect> monitors,
            Rectangle bounds,
            QueryResult slice,
            RenderOptions opts,
            Bitmap backdropImg,
            double scale,
            double offsetX,
            double offsetY,
            HitItem hovered)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(11, 14, 20));

            DrawGrid(g, canvasSize, scale, offsetX, offsetY);

            if (opts.ShowMonitors)
            {
                using (Brush monFill = new SolidBrush(Color.FromArgb(180, 18, 25, 38)))
                {
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        MonitorRect m = monitors[i];
                        float mx = (float)(m.X * scale + offsetX);
                        float my = (float)(m.Y * scale + offsetY);
                        float mw = (float)(m.Width * scale);
                        float mh = (float)(m.Height * scale);
                        g.FillRectangle(monFill, mx, my, mw, mh);
                    }
                }
            }

            if (backdropImg != null && opts.BackdropOpacity > 0.01f)
            {
                float bx = (float)(bounds.X * scale + offsetX);
                float by = (float)(bounds.Y * scale + offsetY);
                float bw = (float)(bounds.Width * scale);
                float bh = (float)(bounds.Height * scale);
                ColorMatrix cm = new ColorMatrix();
                cm.Matrix33 = opts.BackdropOpacity;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    g.DrawImage(backdropImg, new Rectangle((int)bx, (int)by, (int)Math.Max(1, bw), (int)Math.Max(1, bh)), 0, 0, backdropImg.Width, backdropImg.Height, GraphicsUnit.Pixel, ia);
                }
            }

            if (opts.ShowHeatmap && _heatBitmap != null)
            {
                float hx = (float)(bounds.X * scale + offsetX);
                float hy = (float)(bounds.Y * scale + offsetY);
                float hw = (float)(bounds.Width * scale);
                float hh = (float)(bounds.Height * scale);
                ColorMatrix cm = new ColorMatrix();
                cm.Matrix33 = opts.HeatmapOpacity;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.DrawImage(_heatBitmap, new Rectangle((int)hx, (int)hy, (int)Math.Max(1, hw), (int)Math.Max(1, hh)), 0, 0, _heatBitmap.Width, _heatBitmap.Height, GraphicsUnit.Pixel, ia);
                }
            }

            if (opts.ShowMoves && slice.Moves.Count > 1)
            {
                using (Pen movePen = new Pen(Color.FromArgb(64, 148, 163, 184), 1.25f))
                {
                    for (int i = 1; i < slice.Moves.Count; i++)
                    {
                        MoveEvent prev = slice.Moves[i - 1];
                        MoveEvent cur = slice.Moves[i];
                        if (cur.TsMs - prev.TsMs > 1500) continue;
                        float x1 = (float)(prev.X * scale + offsetX);
                        float y1 = (float)(prev.Y * scale + offsetY);
                        float x2 = (float)(cur.X * scale + offsetX);
                        float y2 = (float)(cur.Y * scale + offsetY);
                        g.DrawLine(movePen, x1, y1, x2, y2);
                    }
                }
            }

            if (opts.ShowWheels && (opts.Mode == "drags_clicks" || opts.Mode == "all"))
            {
                for (int i = 0; i < slice.Wheels.Count; i++)
                {
                    DrawWheelMarker(g, slice.Wheels[i], scale, offsetX, offsetY);
                }
            }

            if (opts.ShowDrags && opts.Mode != "clicks" && opts.Mode != "typing_clicks")
            {
                for (int i = 0; i < slice.Drags.Count; i++)
                {
                    DragEvent d = slice.Drags[i];
                    bool isHov = hovered != null && hovered.IsDrag && hovered.Drag != null && hovered.Drag.Id == d.Id;
                    DrawDragTrail(g, d, scale, offsetX, offsetY, isHov);
                }
            }

            if (opts.Mode != "drags")
            {
                bool drawNormal = opts.ShowClicks && opts.Mode != "typing_clicks";
                bool drawTyping = opts.ShowTypingClicks || opts.Mode == "typing_clicks";
                for (int i = 0; i < slice.Clicks.Count; i++)
                {
                    ClickEvent c = slice.Clicks[i];
                    if (c.IsTypingClick && !drawTyping) continue;
                    if (!c.IsTypingClick && !drawNormal) continue;
                    bool isHov = hovered != null && !hovered.IsDrag && hovered.Click != null && hovered.Click.Id == c.Id;
                    DrawClickMarker(g, c, scale, offsetX, offsetY, isHov);
                }
            }

            if (opts.ShowMonitors)
            {
                using (Font monFont = new Font("Segoe UI", 8.5f, FontStyle.Regular))
                using (Brush textBrush = new SolidBrush(Color.FromArgb(180, 226, 232, 240)))
                {
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        MonitorRect m = monitors[i];
                        float mx = (float)(m.X * scale + offsetX);
                        float my = (float)(m.Y * scale + offsetY);
                        float mw = (float)(m.Width * scale);
                        float mh = (float)(m.Height * scale);
                        Color borderColor = m.Primary ? Color.FromArgb(120, 56, 189, 248) : Color.FromArgb(75, 148, 163, 184);
                        using (Pen monPen = new Pen(borderColor, 1.2f))
                        {
                            g.DrawRectangle(monPen, mx, my, mw, mh);
                        }
                        g.DrawString(string.Format("{0} · {1}×{2}", m.Name, m.Width, m.Height), monFont, textBrush, mx + 7, my + 6);
                    }
                }
            }
        }

        private static void DrawGrid(Graphics g, Size size, double scale, double offsetX, double offsetY)
        {
            double step = Math.Max(24.0, 160.0 * scale);
            double startX = ((offsetX % step) + step) % step;
            double startY = ((offsetY % step) + step) % step;
            using (Pen gridPen = new Pen(Color.FromArgb(10, 255, 255, 255), 1f))
            {
                for (double x = startX; x < size.Width; x += step)
                    g.DrawLine(gridPen, (float)x, 0, (float)x, size.Height);
                for (double y = startY; y < size.Height; y += step)
                    g.DrawLine(gridPen, 0, (float)y, size.Width, (float)y);
            }
        }

        private static void DrawDragTrail(Graphics g, DragEvent d, double scale, double offsetX, double offsetY, bool isHovered)
        {
            Color c = ColorForButton(d.Button);
            Color strokeColor = Color.FromArgb(isHovered ? 255 : 175, c);
            List<DragPoint> pts = d.Path;
            if (pts == null || pts.Count < 2)
            {
                pts = new List<DragPoint>();
                pts.Add(new DragPoint { X = d.StartX, Y = d.StartY });
                pts.Add(new DragPoint { X = d.EndX, Y = d.EndY });
            }

            PointF[] screenPts = new PointF[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                screenPts[i] = new PointF((float)(pts[i].X * scale + offsetX), (float)(pts[i].Y * scale + offsetY));
            }

            using (Pen pen = new Pen(strokeColor, isHovered ? 3.2f : 1.7f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, screenPts);
            }

            float sr = isHovered ? 4f : 2.5f;
            PointF sp = screenPts[0];
            g.FillEllipse(Brushes.White, sp.X - sr, sp.Y - sr, sr * 2f, sr * 2f);

            PointF ep = screenPts[screenPts.Length - 1];
            PointF pp = screenPts[screenPts.Length - 2];
            double angle = Math.Atan2(ep.Y - pp.Y, ep.X - pp.X);
            double headLen = isHovered ? 10.5 : 7.5;

            PointF[] arrow = new PointF[3];
            arrow[0] = ep;
            arrow[1] = new PointF((float)(ep.X - headLen * Math.Cos(angle - Math.PI / 6.0)), (float)(ep.Y - headLen * Math.Sin(angle - Math.PI / 6.0)));
            arrow[2] = new PointF((float)(ep.X - headLen * Math.Cos(angle + Math.PI / 6.0)), (float)(ep.Y - headLen * Math.Sin(angle + Math.PI / 6.0)));
            using (Brush ab = new SolidBrush(strokeColor))
            {
                g.FillPolygon(ab, arrow);
            }
        }

        private static void DrawWheelMarker(Graphics g, WheelEvent w, double scale, double offsetX, double offsetY)
        {
            float x = (float)(w.X * scale + offsetX);
            float y = (float)(w.Y * scale + offsetY);
            Color color = w.Delta >= 0 ? Color.FromArgb(251, 191, 36) : Color.FromArgb(45, 212, 191);
            using (Pen pen = new Pen(color, 1.4f))
            using (Brush brush = new SolidBrush(color))
            {
                g.DrawEllipse(pen, x - 5, y - 5, 10, 10);
                float dir = w.Delta >= 0 ? -1f : 1f;
                PointF[] arrow = new PointF[] { new PointF(x, y + dir * 7), new PointF(x - 3, y + dir * 2), new PointF(x + 3, y + dir * 2) };
                g.FillPolygon(brush, arrow);
            }
        }

        private static void DrawClickMarker(Graphics g, ClickEvent c, double scale, double offsetX, double offsetY, bool isHovered)
        {
            Color col = c.IsTypingClick ? TypingClickColor : ColorForButton(c.Button);
            Color drawCol = Color.FromArgb(isHovered ? 255 : (c.IsTypingClick ? 225 : 170), col);
            float cx = (float)(c.X * scale + offsetX);
            float cy = (float)(c.Y * scale + offsetY);
            float r = isHovered ? 7.2f : (c.IsTypingClick ? 4.8f : 3.6f);

            using (Pen p = new Pen(drawCol, isHovered ? 2.5f : (c.IsTypingClick ? 1.8f : 1.3f)))
            {
                g.DrawEllipse(p, cx - r, cy - r, r * 2f, r * 2f);
            }
            float ir = isHovered ? 2.8f : (c.IsTypingClick ? 2.0f : 1.3f);
            using (Brush b = new SolidBrush(isHovered ? Color.White : drawCol))
            {
                g.FillEllipse(b, cx - ir, cy - ir, ir * 2f, ir * 2f);
            }
        }

        private void EnsureKernel(int radius)
        {
            if (_kernelRadius == radius && _kernel != null) return;
            _kernelRadius = radius;
            int size = radius * 2 + 1;
            _kernel = new float[size * size];
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    double dist = Math.Sqrt(dx * dx + dy * dy) / radius;
                    float w = dist >= 1.0 ? 0f : (float)(1.0 - dist) * (float)(1.0 - dist);
                    _kernel[(dy + radius) * size + (dx + radius)] = w;
                }
            }
        }

        private void StampPoint(double hx, double hy, float strength, int radius)
        {
            int cx = (int)Math.Round(hx);
            int cy = (int)Math.Round(hy);
            int size = radius * 2 + 1;

            int minX = Math.Max(0, cx - radius);
            int maxX = Math.Min(_heatW - 1, cx + radius);
            int minY = Math.Max(0, cy - radius);
            int maxY = Math.Min(_heatH - 1, cy + radius);

            for (int y = minY; y <= maxY; y++)
            {
                int ky = (y - cy + radius) * size;
                int rowOffset = y * _heatW;
                for (int x = minX; x <= maxX; x++)
                {
                    float w = _kernel[ky + (x - cx + radius)] * strength;
                    if (w > 0f)
                    {
                        float next = _accum[rowOffset + x] + w;
                        _accum[rowOffset + x] = next > 1.25f ? 1.25f : next;
                    }
                }
            }
        }

        private void EnsureLut(string palette)
        {
            if (_lutPalette == palette) return;
            _lutPalette = palette;
            float[][] stops;
            if (palette == "thermal")
            {
                stops = new float[][] {
                    new float[] { 0.00f, 8, 29, 88 },
                    new float[] { 0.25f, 29, 145, 192 },
                    new float[] { 0.50f, 65, 182, 196 },
                    new float[] { 0.72f, 254, 178, 76 },
                    new float[] { 0.88f, 240, 59, 32 },
                    new float[] { 1.00f, 255, 255, 224 }
                };
            }
            else if (palette == "viridis")
            {
                stops = new float[][] {
                    new float[] { 0.00f, 68, 1, 84 },
                    new float[] { 0.28f, 59, 82, 139 },
                    new float[] { 0.55f, 33, 145, 140 },
                    new float[] { 0.80f, 94, 201, 98 },
                    new float[] { 1.00f, 253, 231, 37 }
                };
            }
            else if (palette == "cyber")
            {
                stops = new float[][] {
                    new float[] { 0.00f, 15, 23, 42 },
                    new float[] { 0.28f, 14, 116, 144 },
                    new float[] { 0.55f, 56, 189, 248 },
                    new float[] { 0.80f, 236, 72, 153 },
                    new float[] { 1.00f, 255, 241, 242 }
                };
            }
            else
            {
                stops = new float[][] {
                    new float[] { 0.00f, 0, 0, 4 },
                    new float[] { 0.20f, 59, 15, 112 },
                    new float[] { 0.45f, 182, 54, 121 },
                    new float[] { 0.70f, 241, 96, 93 },
                    new float[] { 0.88f, 254, 189, 86 },
                    new float[] { 1.00f, 252, 255, 164 }
                };
            }

            for (int i = 0; i < 256; i++)
            {
                double t = i / 255.0;
                float[] s0 = stops[0];
                float[] s1 = stops[stops.Length - 1];
                for (int j = 0; j < stops.Length - 1; j++)
                {
                    if (t >= stops[j][0] && t <= stops[j + 1][0])
                    {
                        s0 = stops[j];
                        s1 = stops[j + 1];
                        break;
                    }
                }
                double span = Math.Max(0.0001, s1[0] - s0[0]);
                double k = (t - s0[0]) / span;
                int idx = i * 4;
                _lut[idx] = (byte)Math.Round(s0[1] + (s1[1] - s0[1]) * k);
                _lut[idx + 1] = (byte)Math.Round(s0[2] + (s1[2] - s0[2]) * k);
                _lut[idx + 2] = (byte)Math.Round(s0[3] + (s1[3] - s0[3]) * k);
                _lut[idx + 3] = i == 0 ? (byte)0 : (byte)Math.Min(255, Math.Round(Math.Pow(t, 0.72) * 255.0));
            }
        }
    }
}
