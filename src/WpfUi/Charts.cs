// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace D65Cal {
    public abstract class StudioChartBase : FrameworkElement {
        protected static readonly Typeface UiFont = new Typeface(StudioTheme.UiFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        protected static readonly Typeface UiBold = new Typeface(StudioTheme.UiFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        protected static readonly Typeface MonoFont = new Typeface(StudioTheme.MonoFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        protected List<Reading> Data = new List<Reading>();
        protected List<Reading> PreData;
        protected Setup Cfg = new Setup();

        public StudioChartBase() {
            SnapsToDevicePixels = true;
            ClipToBounds = true;
            MinHeight = 140;
            StudioTheme.ThemeChanged += InvalidateVisual;
        }

        public void SetData(IEnumerable<Reading> readings, IEnumerable<Reading> preOverlay, Setup setup) {
            Func<Reading, bool> usable = r => this is GammaChart && r.P.IsHdr
                ? r.IsPhotometricValid : r.IsChromaticValid && !double.IsNaN(r.Delta);
            Data = readings != null ? readings.Where(usable).ToList() : new List<Reading>();
            PreData = preOverlay != null ? preOverlay.Where(usable).ToList() : null;
            Cfg = setup ?? new Setup();
            InvalidateVisual();
        }

        protected FormattedText Text(string s, double size, Brush brush, bool bold = false, bool mono = false) {
            return new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                mono ? MonoFont : (bold ? UiBold : UiFont), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        protected void DrawText(DrawingContext dc, string s, double x, double y, double size, Brush brush,
            TextAlignment align = TextAlignment.Left, bool bold = false, bool mono = false) {
            var ft = Text(s, size, brush, bold, mono);
            double dx = align == TextAlignment.Right ? -ft.Width : align == TextAlignment.Center ? -ft.Width * 0.5 : 0;
            dc.DrawText(ft, new Point(x + dx, y));
        }

        protected Brush DeltaBrush(double de) {
            double g = Cfg.Hdr ? 2.0 : 1.5;
            double w = Cfg.Hdr ? 4.0 : 3.0;
            return de <= g ? StudioTheme.Good : de <= w ? StudioTheme.Warn : StudioTheme.Bad;
        }

        protected void DrawHeader(DrawingContext dc, string title, string badge) {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(StudioTheme.ChartBg, new Pen(StudioTheme.BorderBrush, 1), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
            // Crisp instrument title strip
            dc.DrawRectangle(StudioTheme.BgSurface, null, new Rect(1, 1, Math.Max(0, w - 2), 23));
            dc.DrawLine(new Pen(StudioTheme.BorderBrush, 1), new Point(1, 24.5), new Point(w - 1, 24.5));
            DrawText(dc, title, 9, 5, 11.5, StudioTheme.TextPrimary, TextAlignment.Left, true);
            if (!string.IsNullOrEmpty(badge)) {
                DrawText(dc, badge, w - 9, 5.5, 11, StudioTheme.TextSecondary, TextAlignment.Right, false, true);
            }
        }

        protected void DrawEmpty(DrawingContext dc, string message) {
            DrawText(dc, message, ActualWidth * 0.5, ActualHeight * 0.5 + 4, 12, StudioTheme.TextMuted, TextAlignment.Center);
        }
    }

    // 1) Full-Color CIE 1931 xy / CIE 1976 u'v' Chromaticity Diagram
    public sealed class CieChart : StudioChartBase {
        static readonly double[,] Locus = {
            {0.1741,0.0050},{0.1733,0.0048},{0.1714,0.0051},{0.1669,0.0065},{0.1566,0.0177},
            {0.1440,0.0297},{0.1241,0.0578},{0.0913,0.1327},{0.0454,0.2950},{0.0082,0.5384},
            {0.0139,0.7502},{0.0743,0.8338},{0.1547,0.8059},{0.2296,0.7543},{0.3016,0.6923},
            {0.3731,0.6245},{0.4441,0.5547},{0.5125,0.4866},{0.5752,0.4242},{0.6270,0.3725},
            {0.6658,0.3340},{0.6915,0.3083},{0.7079,0.2920},{0.7219,0.2781},{0.7347,0.2653}
        };

        static BitmapSource cachedXyDark, cachedXyLight, cachedUvDark, cachedUvLight;
        public bool UseUv;
        public bool ZoomD65;

        static Point ToUv(double x, double y) {
            double d = -2.0 * x + 12.0 * y + 3.0;
            return d > 0 ? new Point(4.0 * x / d, 9.0 * y / d) : new Point(0, 0);
        }

        static bool PointInPoly(double px, double py, Point[] poly) {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++) {
                if (((poly[i].Y > py) != (poly[j].Y > py)) &&
                    (px < (poly[j].X - poly[i].X) * (py - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)) {
                    inside = !inside;
                }
            }
            return inside;
        }

        static BitmapSource GetSpectrumBitmap(bool uv, bool dark) {
            if (!uv && dark && cachedXyDark != null) return cachedXyDark;
            if (!uv && !dark && cachedXyLight != null) return cachedXyLight;
            if (uv && dark && cachedUvDark != null) return cachedUvDark;
            if (uv && !dark && cachedUvLight != null) return cachedUvLight;

            const int N = 320;
            var poly = new Point[Locus.GetLength(0)];
            for (int i = 0; i < poly.Length; i++) {
                poly[i] = uv ? ToUv(Locus[i, 0], Locus[i, 1]) : new Point(Locus[i, 0], Locus[i, 1]);
            }
            double xMax = uv ? 0.65 : 0.80;
            double yMax = uv ? 0.62 : 0.90;
            byte[] pixels = new byte[N * N * 4];
            double alphaScale = dark ? 0.52 : 0.34; // Rich but unobtrusive behind triangles/dots

            for (int py = 0; py < N; py++) {
                double gy = (1.0 - (py + 0.5) / N) * yMax;
                for (int px = 0; px < N; px++) {
                    double gx = ((px + 0.5) / N) * xMax;
                    if (!PointInPoly(gx, gy, poly)) continue;

                    double cx, cy;
                    if (uv) {
                        double den = 6.0 * gx - 16.0 * gy + 12.0;
                        if (den <= 1e-6) continue;
                        cx = 9.0 * gx / den;
                        cy = 4.0 * gy / den;
                    } else {
                        cx = gx;
                        cy = gy;
                    }
                    if (cy <= 1e-5) continue;
                    V xyz = new V(cx / cy, 1.0, Math.Max(0.0, 1.0 - cx - cy) / cy);
                    V rgb = Science.From709.Apply(xyz);
                    double r = Math.Max(0.0, rgb.X), g = Math.Max(0.0, rgb.Y), b = Math.Max(0.0, rgb.Z);
                    double m = Math.Max(r, Math.Max(g, b));
                    if (m > 1e-6) { r /= m; g /= m; b /= m; }
                    // sRGB gamma encode + subtle studio desaturation
                    byte sr = (byte)Science.Clamp(Math.Pow(r, 1.0 / 2.2) * 255.0 * alphaScale, 0, 255);
                    byte sg = (byte)Science.Clamp(Math.Pow(g, 1.0 / 2.2) * 255.0 * alphaScale, 0, 255);
                    byte sb = (byte)Science.Clamp(Math.Pow(b, 1.0 / 2.2) * 255.0 * alphaScale, 0, 255);
                    byte sa = (byte)(255.0 * alphaScale);
                    int idx = (py * N + px) * 4;
                    // Pbgra32 premultiplied
                    pixels[idx + 0] = sb;
                    pixels[idx + 1] = sg;
                    pixels[idx + 2] = sr;
                    pixels[idx + 3] = sa;
                }
            }
            var bmp = BitmapSource.Create(N, N, 96, 96, PixelFormats.Pbgra32, null, pixels, N * 4);
            bmp.Freeze();
            if (!uv && dark) cachedXyDark = bmp;
            else if (!uv && !dark) cachedXyLight = bmp;
            else if (uv && dark) cachedUvDark = bmp;
            else cachedUvLight = bmp;
            return bmp;
        }

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 80) return;
            DrawHeader(dc, UseUv ? "CIE 1976 u'v' Chromaticity" : "CIE 1931 xy Chromaticity",
                ZoomD65 ? "ZOOM D65" : (Cfg.IsHlg ? "HLG · BT.2020 · P3-D65" : (Cfg.IsHdr10 ? "HDR10 · BT.2020 · P3-D65" : "Rec.709 · P3-D65")));

            double padL = 42, padR = 14, padT = 32, padB = 22;
            double size = Math.Max(50, Math.Min(w - padL - padR, h - padT - padB));
            double ox = padL + (w - padL - padR - size) * 0.5;
            double oy = padT + (h - padT - padB - size) * 0.5;

            Point d65 = UseUv ? ToUv(0.3127, 0.3290) : new Point(0.3127, 0.3290);
            double xMin = 0, xMax = UseUv ? 0.65 : 0.80;
            double yMin = 0, yMax = UseUv ? 0.62 : 0.90;
            if (ZoomD65) {
                double span = UseUv ? 0.022 : 0.028;
                xMin = d65.X - span; xMax = d65.X + span;
                yMin = d65.Y - span; yMax = d65.Y + span;
            }
            Func<double, double> sx = x => ox + (x - xMin) / (xMax - xMin) * size;
            Func<double, double> sy = y => oy + size - (y - yMin) / (yMax - yMin) * size;

            var gridPen = new Pen(StudioTheme.ChartGrid, 1);
            for (int i = 0; i <= 4; i++) {
                double t = i / 4.0;
                double gx = ox + t * size, gy = oy + size - t * size;
                dc.DrawLine(gridPen, new Point(gx, oy), new Point(gx, oy + size));
                dc.DrawLine(gridPen, new Point(ox, gy), new Point(ox + size, gy));
                string fmt = ZoomD65 ? "0.000" : "0.00";
                DrawText(dc, (xMin + t * (xMax - xMin)).ToString(fmt, CultureInfo.InvariantCulture), gx, oy + size + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
                DrawText(dc, (yMin + t * (yMax - yMin)).ToString(fmt, CultureInfo.InvariantCulture), ox - 5, gy - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            }

            dc.PushClip(new RectangleGeometry(new Rect(ox, oy, size, size)));
            if (!ZoomD65) {
                // Full-color CIE horseshoe bitmap
                dc.DrawImage(GetSpectrumBitmap(UseUv, StudioTheme.IsDark), new Rect(ox, oy, size, size));

                // Crisp horseshoe contour
                var geo = new StreamGeometry();
                using (var g = geo.Open()) {
                    for (int i = 0; i < Locus.GetLength(0); i++) {
                        Point p = UseUv ? ToUv(Locus[i, 0], Locus[i, 1]) : new Point(Locus[i, 0], Locus[i, 1]);
                        Point sp = new Point(sx(p.X), sy(p.Y));
                        if (i == 0) g.BeginFigure(sp, false, true);
                        else g.LineTo(sp, true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, new Pen(StudioTheme.BorderStrong, 1.1), geo);

                Action<Matrix, Brush, double[]> drawTri = (m, br, dash) => {
                    var pts = Patterns.Axes.Take(3).Select(v => m.Apply(v).XYy()).Select(v => UseUv ? ToUv(v.X, v.Y) : new Point(v.X, v.Y)).ToArray();
                    var tg = new StreamGeometry();
                    using (var g = tg.Open()) {
                        g.BeginFigure(new Point(sx(pts[0].X), sy(pts[0].Y)), false, true);
                        g.LineTo(new Point(sx(pts[1].X), sy(pts[1].Y)), true, false);
                        g.LineTo(new Point(sx(pts[2].X), sy(pts[2].Y)), true, false);
                    }
                    tg.Freeze();
                    var pen = new Pen(br, 1.3);
                    if (dash != null) pen.DashStyle = new DashStyle(dash, 0);
                    dc.DrawGeometry(null, pen, tg);
                };
                if (Cfg.Hdr) drawTri(Science.R2020, StudioTheme.B("#9BA4F5"), new[] { 4.0, 3.0 });
                drawTri(Science.P3, StudioTheme.B("#68C5F8"), new[] { 3.0, 2.0 });
                drawTri(Science.R709, StudioTheme.IsDark ? Brushes.White : StudioTheme.B("#1E293B"), null);
            } else {
                double r1 = 0.003 / (xMax - xMin) * size;
                double r2 = 0.006 / (xMax - xMin) * size;
                dc.DrawEllipse(null, new Pen(StudioTheme.Good, 1) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) }, new Point(sx(d65.X), sy(d65.Y)), r1, r1);
                dc.DrawEllipse(null, new Pen(StudioTheme.Warn, 1) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) }, new Point(sx(d65.X), sy(d65.Y)), r2, r2);
            }

            // D65 crosshair
            var wpPen = new Pen(StudioTheme.TextPrimary, 1.0);
            double dx = sx(d65.X), dy = sy(d65.Y);
            dc.DrawLine(wpPen, new Point(dx - 6, dy), new Point(dx + 6, dy));
            dc.DrawLine(wpPen, new Point(dx, dy - 6), new Point(dx, dy + 6));

            Action<List<Reading>, bool> plot = (list, isPre) => {
                if (list == null) return;
                var vecPen = new Pen(StudioTheme.TextSecondary, isPre ? 0.6 : 1.0);
                var boxPen = new Pen(StudioTheme.IsDark ? Brushes.White : Brushes.Black, 1.0);
                foreach (var r in list) {
                    double mx = UseUv ? r.UV.X : r.xyY.X;
                    double my = UseUv ? r.UV.Y : r.xyY.Y;
                    double tx = UseUv ? r.TargetUV.X : r.TargetXyY.X;
                    double ty = UseUv ? r.TargetUV.Y : r.TargetXyY.Y;
                    if (double.IsNaN(mx) || double.IsNaN(my)) continue;
                    var pMeas = new Point(sx(mx), sy(my));
                    if (!double.IsNaN(tx) && !double.IsNaN(ty)) {
                        var pTgt = new Point(sx(tx), sy(ty));
                        dc.DrawLine(vecPen, pTgt, pMeas);
                        if (!isPre) dc.DrawRectangle(null, boxPen, new Rect(pTgt.X - 3.5, pTgt.Y - 3.5, 7, 7));
                    }
                    if (isPre) {
                        dc.DrawEllipse(null, new Pen(StudioTheme.TextMuted, 1.3), pMeas, 3.5, 3.5);
                    } else {
                        dc.DrawEllipse(DeltaBrush(r.Delta), new Pen(Brushes.Black, 1.0), pMeas, 4.0, 4.0);
                    }
                }
            };
            plot(PreData, true);
            plot(Data, false);
            dc.Pop();
        }
    }

    // 2) RGB Balance % Chart (aligned horizontally with DeltaChart)
    public sealed class RgbBalanceChart : StudioChartBase {
        static readonly Brush RedBrush = StudioTheme.B("#EF5350");
        static readonly Brush GreenBrush = StudioTheme.B("#2ECC71");
        static readonly Brush BlueBrush = StudioTheme.B("#42A5F5");

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 80) return;
            var greys = Data.Where(r => r.P.Grey && r.XYZ.Y > 0.02).OrderBy(r => r.P.Target.Y).ToList();
            var preGreys = PreData != null ? PreData.Where(r => r.P.Grey && r.XYZ.Y > 0.02).OrderBy(r => r.P.Target.Y).ToList() : null;
            string badge = greys.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "Max ΔRGB {0:F1}%", greys.Max(r => r.Balance.Max - r.Balance.Min))
                : "Target 100% ±2%";
            DrawHeader(dc, "RGB Balance (%)", badge);

            if (greys.Count == 0 && (preGreys == null || preGreys.Count == 0)) {
                DrawEmpty(dc, "In attesa di misure scala dei grigi");
                return;
            }

            double padL = 48, padR = 16, padT = 34, padB = 22;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            Func<double, double> sy = pct => padT + ph - (Science.Clamp(pct, 85.0, 115.0) - 85.0) / 30.0 * ph;

            // ±2% precision tolerance band
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(22, 46, 204, 113)), null, new Rect(padL, sy(102), pw, sy(98) - sy(102)));

            foreach (int v in new[] { 85, 90, 95, 100, 105, 110, 115 }) {
                double y = sy(v);
                var pen = v == 100
                    ? new Pen(StudioTheme.TargetGold, 1.2) { DashStyle = new DashStyle(new[] { 5.0, 3.0 }, 0) }
                    : new Pen(StudioTheme.ChartGrid, 1);
                dc.DrawLine(pen, new Point(padL, y), new Point(padL + pw, y));
                DrawText(dc, v + "%", padL - 6, y - 5.5, 9.5, v == 100 ? StudioTheme.TextPrimary : StudioTheme.TextMuted, TextAlignment.Right, false, true);
            }

            Action<List<Reading>, bool> drawSeries = (list, dashed) => {
                if (list == null || list.Count == 0) return;
                Func<int, double> sx = i => list.Count == 1 ? padL + pw * 0.5 : padL + (i + 0.5) * pw / list.Count;
                Brush[] brushes = { RedBrush, GreenBrush, BlueBrush };
                for (int ch = 0; ch < 3; ch++) {
                    var pen = new Pen(brushes[ch], dashed ? 1.2 : 2.0);
                    if (dashed) { pen.DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0); pen.Brush = brushes[ch].Clone(); pen.Brush.Opacity = 0.4; }
                    if (list.Count >= 2) {
                        var g = new StreamGeometry();
                        using (var gc = g.Open()) {
                            for (int i = 0; i < list.Count; i++) {
                                double val = ch == 0 ? list[i].Balance.X : ch == 1 ? list[i].Balance.Y : list[i].Balance.Z;
                                var pt = new Point(sx(i), sy(val));
                                if (i == 0) gc.BeginFigure(pt, false, false);
                                else gc.LineTo(pt, true, false);
                            }
                        }
                        g.Freeze();
                        dc.DrawGeometry(null, pen, g);
                    }
                    if (!dashed) {
                        for (int i = 0; i < list.Count; i++) {
                            double val = ch == 0 ? list[i].Balance.X : ch == 1 ? list[i].Balance.Y : list[i].Balance.Z;
                            dc.DrawEllipse(brushes[ch], null, new Point(sx(i), sy(val)), 2.8, 2.8);
                        }
                    }
                }
                if (!dashed) {
                    int step = Math.Max(1, (int)Math.Ceiling(list.Count / 10.0));
                    for (int i = 0; i < list.Count; i += step) {
                        DrawText(dc, list[i].P.Name.Replace(" nit", ""), sx(i), padT + ph + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
                    }
                }
            };
            drawSeries(preGreys, true);
            drawSeries(greys, false);
        }
    }

    // 3) Explicit Gamma Tracking (SDR) + PQ ST.2084 EOTF Tracking (HDR10)
    public sealed class GammaChart : StudioChartBase {
        public static void ComputeAxisBounds(double targetGamma, IEnumerable<double> measuredGammas, out double gMin, out double gMax, out double step) {
            double lo = targetGamma > 0.0 ? targetGamma : 2.15;
            double hi = targetGamma > 0.0 ? targetGamma : 2.40;
            if (measuredGammas != null) {
                foreach (double v in measuredGammas) {
                    if (!double.IsNaN(v) && !double.IsInfinity(v) && v > 0.5 && v < 4.5) {
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                }
            }
            if (lo >= 1.90 && hi <= 2.70) {
                gMin = 1.8;
                gMax = 2.8;
                step = 0.2;
                return;
            }
            gMin = Math.Max(0.4, Math.Min(1.8, Math.Floor((lo - 0.15) * 5.0) / 5.0));
            gMax = Math.Min(4.6, Math.Max(2.8, Math.Ceiling((hi + 0.15) * 5.0) / 5.0));
            if (gMax - gMin < 0.6) gMax = gMin + 0.6;
            double span = gMax - gMin;
            step = span <= 1.41 ? 0.2 : (span <= 2.61 ? 0.4 : 0.5);
        }

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 80) return;

            if (Cfg.IsHlg) {
                DrawHlgEotf(dc, w, h);
                return;
            }
            if (Cfg.IsHdr10) {
                DrawHdrPq(dc, w, h);
                return;
            }

            var greys = Data.Where(r => r.P.Grey && !double.IsNaN(r.Gamma) && r.Gamma > 0.5 && r.Gamma < 4.5).OrderBy(r => r.P.Target.Y).ToList();
            var preGreys = PreData != null ? PreData.Where(r => r.P.Grey && !double.IsNaN(r.Gamma) && r.Gamma > 0.5 && r.Gamma < 4.5).OrderBy(r => r.P.Target.Y).ToList() : null;
            string yMode = Cfg.RelativeSdr ? "Rel Y" : "Abs Y";
            string tgtLbl = Cfg.GammaShortLabel + " · " + yMode;
            string avgStr = greys.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "Avg γ {0:F2} · {1}", greys.Average(r => r.Gamma), tgtLbl)
                : tgtLbl;
            DrawHeader(dc, "Gamma Tracking (SDR EOTF)", avgStr);

            if (greys.Count == 0 && (preGreys == null || preGreys.Count == 0)) {
                DrawEmpty(dc, "In attesa di misure scala dei grigi");
                return;
            }

            double padL = 48, padR = 16, padT = 34, padB = 22;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            double gMin, gMax, gStep;
            var allGammas = greys.Select(r => r.Gamma).Concat(preGreys != null ? preGreys.Select(r => r.Gamma) : Enumerable.Empty<double>());
            ComputeAxisBounds(Cfg.EffectiveGamma, allGammas, out gMin, out gMax, out gStep);
            Func<double, double> sy = g => padT + ph - (Science.Clamp(g, gMin, gMax) - gMin) / (gMax - gMin) * ph;

            for (double v = gMin; v <= gMax + 0.001; v += gStep) {
                double vv = Math.Round(v, 2);
                double y = sy(vv);
                dc.DrawLine(new Pen(StudioTheme.ChartGrid, 1), new Point(padL, y), new Point(padL + pw, y));
                DrawText(dc, vv.ToString("0.0", CultureInfo.InvariantCulture), padL - 6, y - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            }

            // Target effective gamma curve (flat custom/preset power-law gamma or true BT.1886 effective gamma!)
            var refList = greys.Count > 0 ? greys : preGreys;
            Func<int, double> sx = i => refList.Count == 1 ? padL + pw * 0.5 : padL + (i + 0.5) * pw / refList.Count;
            if (refList.Count >= 2) {
                var tg = new StreamGeometry();
                using (var gc = tg.Open()) {
                    double effG = Cfg.EffectiveGamma;
                    for (int i = 0; i < refList.Count; i++) {
                        double s = Cfg.Signal(refList[i].P.Codes.Y);
                        double tgtG = effG > 0.0 ? effG
                            : (s > 0 && s < 1 && refList[i].P.Target.Y > 0 ? Math.Log(refList[i].P.Target.Y / Cfg.EffectiveWhite) / Math.Log(s) : 2.4);
                        var pt = new Point(sx(i), sy(tgtG));
                        if (i == 0) gc.BeginFigure(pt, false, false);
                        else gc.LineTo(pt, true, false);
                    }
                }
                tg.Freeze();
                dc.DrawGeometry(null, new Pen(StudioTheme.TargetGold, 1.5) { DashStyle = new DashStyle(new[] { 5.0, 3.0 }, 0) }, tg);
            }

            Action<List<Reading>, bool> plotG = (list, isPre) => {
                if (list == null || list.Count == 0) return;
                Func<int, double> lsx = i => list.Count == 1 ? padL + pw * 0.5 : padL + (i + 0.5) * pw / list.Count;
                var pen = new Pen(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, isPre ? 1.3 : 2.1);
                if (isPre) pen.DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0);
                if (list.Count >= 2) {
                    var g = new StreamGeometry();
                    using (var gc = g.Open()) {
                        for (int i = 0; i < list.Count; i++) {
                            var pt = new Point(lsx(i), sy(list[i].Gamma));
                            if (i == 0) gc.BeginFigure(pt, false, false);
                            else gc.LineTo(pt, true, false);
                        }
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                }
                foreach (var idx in Enumerable.Range(0, list.Count)) {
                    dc.DrawEllipse(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, null, new Point(lsx(idx), sy(list[idx].Gamma)), isPre ? 2.4 : 3.2, isPre ? 2.4 : 3.2);
                }
                if (!isPre) {
                    int step = Math.Max(1, (int)Math.Ceiling(list.Count / 9.0));
                    for (int i = 0; i < list.Count; i += step) {
                        DrawText(dc, list[i].P.Name, lsx(i), padT + ph + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
                    }
                }
            };
            plotG(preGreys, true);
            plotG(greys, false);
        }

        void DrawHdrPq(DrawingContext dc, double w, double h) {
            var pts = Data.Where(r => r.P.Grey && r.P.Target.Y > 0 && r.XYZ.Y > 0).OrderBy(r => r.P.Target.Y).ToList();
            var prePts = PreData != null ? PreData.Where(r => r.P.Grey && r.P.Target.Y > 0 && r.XYZ.Y > 0).OrderBy(r => r.P.Target.Y).ToList() : new List<Reading>();
            string badge = pts.Count > 0 ? string.Format(CultureInfo.InvariantCulture, "Picco {0:F1} nit", pts.Max(r => r.XYZ.Y)) : "ST.2084";
            DrawHeader(dc, "HDR10 EOTF Tracking (PQ cd/m²)", badge);

            var all = pts.Concat(prePts).ToList();
            if (all.Count < 2) { DrawEmpty(dc, "In attesa di misure PQ HDR10"); return; }

            double minE = Math.Floor(Math.Log10(all.Min(r => Math.Min(r.P.Target.Y, r.XYZ.Y))));
            double maxE = Math.Ceiling(Math.Log10(all.Max(r => Math.Max(r.P.Target.Y, r.XYZ.Y))));
            double span = Math.Max(1.0, maxE - minE);
            double padL = 48, padR = 16, padT = 34, padB = 22;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            Func<double, double> sx = v => padL + (Math.Log10(v) - minE) / span * pw;
            Func<double, double> sy = v => padT + ph - (Math.Log10(v) - minE) / span * ph;

            var gp = new Pen(StudioTheme.ChartGrid, 1);
            for (double e = minE; e <= maxE; e += 1.0) {
                double val = Math.Pow(10.0, e);
                dc.DrawLine(gp, new Point(sx(val), padT), new Point(sx(val), padT + ph));
                dc.DrawLine(gp, new Point(padL, sy(val)), new Point(padL + pw, sy(val)));
                string lbl = val >= 1 ? val.ToString("0", CultureInfo.InvariantCulture) : val.ToString("G3", CultureInfo.InvariantCulture);
                DrawText(dc, lbl, sx(val), padT + ph + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
                DrawText(dc, lbl, padL - 6, sy(val) - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            }
            dc.DrawLine(new Pen(StudioTheme.TargetGold, 1.4) { DashStyle = new DashStyle(new[] { 5.0, 3.0 }, 0) },
                new Point(padL, padT + ph), new Point(padL + pw, padT));
            if (Cfg.HdrLinearPeak > Math.Pow(10.0, minE) && Cfg.HdrLinearPeak < Math.Pow(10.0, maxE)) {
                double yKnee = sy(Cfg.HdrLinearPeak);
                double xKnee = sx(Cfg.HdrLinearPeak);
                var kneePen = new Pen(StudioTheme.Warn, 1.0) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) };
                dc.DrawLine(kneePen, new Point(padL, yKnee), new Point(padL + pw, yKnee));
                dc.DrawLine(kneePen, new Point(xKnee, padT), new Point(xKnee, padT + ph));
                DrawText(dc, "Roll-Off " + Cfg.HdrLinearPeak.ToString("0", CultureInfo.InvariantCulture) + "n", padL + pw - 2, yKnee - 12, 9, StudioTheme.Warn, TextAlignment.Right, false, true);
            }

            Action<List<Reading>, bool> plot = (list, isPre) => {
                if (list.Count == 0) return;
                var pen = new Pen(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, isPre ? 1.2 : 2.1);
                if (isPre) pen.DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0);
                if (list.Count >= 2) {
                    var g = new StreamGeometry();
                    using (var gc = g.Open()) {
                        for (int i = 0; i < list.Count; i++) {
                            var pt = new Point(sx(list[i].P.Target.Y), sy(list[i].XYZ.Y));
                            if (i == 0) gc.BeginFigure(pt, false, false); else gc.LineTo(pt, true, false);
                        }
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                }
                foreach (var r in list) dc.DrawEllipse(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, null, new Point(sx(r.P.Target.Y), sy(r.XYZ.Y)), 3.0, 3.0);
            };
            plot(prePts, true);
            plot(pts, false);
        }

        void DrawHlgEotf(DrawingContext dc, double w, double h) {
            var pts = Data.Where(r => r.P.Grey && r.XYZ.Y > 0).OrderBy(r => double.IsNaN(r.P.Ire) ? Cfg.Signal(r.P.Codes.Y) * 100.0 : r.P.Ire).ToList();
            var prePts = PreData != null ? PreData.Where(r => r.P.Grey && r.XYZ.Y > 0).OrderBy(r => double.IsNaN(r.P.Ire) ? Cfg.Signal(r.P.Codes.Y) * 100.0 : r.P.Ire).ToList() : new List<Reading>();
            double lw = Cfg.EffectiveHlgWhite;
            double lb = Cfg.EffectiveHlgBlack;
            double gamma = Cfg.EffectiveHlgGamma;
            string badge = string.Format(CultureInfo.InvariantCulture, "Lw {0:0}n · γ {1:F2} ({2})", lw, gamma, Cfg.HlgAutoGamma ? "auto" : "man");
            DrawHeader(dc, "HLG EOTF Tracking (BT.2100-2 cd/m²)", badge);

            var all = pts.Concat(prePts).ToList();
            if (all.Count < 2) { DrawEmpty(dc, "In attesa di misure HLG"); return; }

            double minY = Math.Max(0.01, all.Min(r => r.XYZ.Y));
            double maxY = Math.Max(lw * 1.1, all.Max(r => r.XYZ.Y));
            double minE = Math.Floor(Math.Log10(minY));
            double maxE = Math.Ceiling(Math.Log10(maxY));
            double span = Math.Max(1.0, maxE - minE);
            double padL = 48, padR = 16, padT = 34, padB = 22;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            Func<double, double> sx = pct => padL + Science.Clamp(pct, 0.0, 100.0) / 100.0 * pw;
            Func<double, double> sy = v => padT + ph - (Math.Log10(Math.Max(Math.Pow(10.0, minE), v)) - minE) / span * ph;

            var gp = new Pen(StudioTheme.ChartGrid, 1);
            for (double e = minE; e <= maxE; e += 1.0) {
                double val = Math.Pow(10.0, e);
                dc.DrawLine(gp, new Point(padL, sy(val)), new Point(padL + pw, sy(val)));
                string lbl = val >= 1 ? val.ToString("0", CultureInfo.InvariantCulture) : val.ToString("G3", CultureInfo.InvariantCulture);
                DrawText(dc, lbl, padL - 6, sy(val) - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            }
            foreach (int pct in new[] { 0, 25, 50, 75, 100 }) {
                double x = sx(pct);
                dc.DrawLine(gp, new Point(x, padT), new Point(x, padT + ph));
                DrawText(dc, pct + "%", x, padT + ph + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
            }

            // 75% HLG diffuse white vertical marker
            double x75 = sx(75.0);
            dc.DrawLine(new Pen(StudioTheme.Warn, 1.0) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) },
                new Point(x75, padT), new Point(x75, padT + ph));
            DrawText(dc, "75% diff.", x75 - 3, padT + 2, 9, StudioTheme.Warn, TextAlignment.Right, false, true);

            // Theoretical BT.2100-2 HLG EOTF reference curve
            var refGeo = new StreamGeometry();
            using (var gc = refGeo.Open()) {
                const int steps = 50;
                for (int i = 0; i <= steps; i++) {
                    double e = i / (double)steps;
                    double y = Math.Max(Math.Pow(10.0, minE), Science.HlgEotf(e, lw, lb, gamma));
                    var pt = new Point(sx(e * 100.0), sy(y));
                    if (i == 0) gc.BeginFigure(pt, false, false); else gc.LineTo(pt, true, false);
                }
            }
            refGeo.Freeze();
            dc.DrawGeometry(null, new Pen(StudioTheme.TargetGold, 1.5) { DashStyle = new DashStyle(new[] { 5.0, 3.0 }, 0) }, refGeo);

            Action<List<Reading>, bool> plot = (list, isPre) => {
                if (list.Count == 0) return;
                var pen = new Pen(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, isPre ? 1.2 : 2.1);
                if (isPre) pen.DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0);
                if (list.Count >= 2) {
                    var g = new StreamGeometry();
                    using (var gc = g.Open()) {
                        for (int i = 0; i < list.Count; i++) {
                            double xp = double.IsNaN(list[i].P.Ire) ? Cfg.Signal(list[i].P.Codes.Y) * 100.0 : list[i].P.Ire;
                            var pt = new Point(sx(xp), sy(list[i].XYZ.Y));
                            if (i == 0) gc.BeginFigure(pt, false, false); else gc.LineTo(pt, true, false);
                        }
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                }
                foreach (var r in list) {
                    double xp = double.IsNaN(r.P.Ire) ? Cfg.Signal(r.P.Codes.Y) * 100.0 : r.P.Ire;
                    dc.DrawEllipse(isPre ? StudioTheme.TextMuted : StudioTheme.Accent, null, new Point(sx(xp), sy(r.XYZ.Y)), 3.0, 3.0);
                }
            };
            plot(prePts, true);
            plot(pts, false);
        }
    }

    // 4) ΔE Bar Chart (synchronizes with RgbBalanceChart)
    public sealed class DeltaChart : StudioChartBase {
        public bool GreyOnly;

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 80) return;
            var rows = GreyOnly ? Data.Where(r => r.P.Grey && r.XYZ.Y > 0.02).OrderBy(r => r.P.Target.Y).ToList() : Data;
            var s = Metrics.Summarize(rows);
            string badge = rows.Count == 0 ? "—"
                : (!s.HasData
                    ? string.Format(CultureInfo.InvariantCulture, "N/D (0/{0} validi)", rows.Count)
                    : string.Format(CultureInfo.InvariantCulture, "Avg {0:F2} · Max {1:F2}{2}",
                        s.Avg, s.Max,
                        s.ValidCount < rows.Count ? string.Format(CultureInfo.InvariantCulture, " ({0}/{1} validi)", s.ValidCount, rows.Count) : ""));
            DrawHeader(dc, (GreyOnly ? "Grayscale " : "") + (Cfg.IsHlg ? "DeltaE ITP (HLG)" : (Cfg.IsHdr10 ? "DeltaE ITP (HDR10)" : "DeltaE 2000")), badge);

            if (rows.Count == 0) { DrawEmpty(dc, "Nessuna misura ΔE"); return; }

            double padL = 48, padR = 16, padT = 34, padB = 22;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            double maxV = Math.Max(5.0, Math.Ceiling(rows.Max(r => r.Delta)));
            if (PreData != null && PreData.Count > 0) maxV = Math.Max(maxV, Math.Ceiling(PreData.Max(r => r.Delta)));
            Func<double, double> sy = v => padT + ph - Science.Clamp(v, 0.0, maxV) / maxV * ph;

            double tGood = Cfg.Hdr ? 2.0 : 1.5;
            double tWarn = Cfg.Hdr ? 4.0 : 3.0;
            if (tGood <= maxV) {
                dc.DrawLine(new Pen(StudioTheme.Good, 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) }, new Point(padL, sy(tGood)), new Point(padL + pw, sy(tGood)));
                DrawText(dc, tGood.ToString("0.0", CultureInfo.InvariantCulture), padL - 6, sy(tGood) - 5.5, 9.5, StudioTheme.Good, TextAlignment.Right, false, true);
            }
            if (tWarn <= maxV) {
                dc.DrawLine(new Pen(StudioTheme.Warn, 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) }, new Point(padL, sy(tWarn)), new Point(padL + pw, sy(tWarn)));
                DrawText(dc, tWarn.ToString("0.0", CultureInfo.InvariantCulture), padL - 6, sy(tWarn) - 5.5, 9.5, StudioTheme.Warn, TextAlignment.Right, false, true);
            }
            DrawText(dc, "0", padL - 6, padT + ph - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            DrawText(dc, maxV.ToString("0", CultureInfo.InvariantCulture), padL - 6, padT - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);

            var preMap = new Dictionary<string, Reading>(StringComparer.OrdinalIgnoreCase);
            if (PreData != null) foreach (var p in PreData) preMap[p.P.Name] = p;

            double step = pw / rows.Count;
            int lblStep = Math.Max(1, (int)Math.Ceiling(rows.Count / 10.0));
            for (int i = 0; i < rows.Count; i++) {
                var r = rows[i];
                double bx = padL + i * step;
                Reading pm;
                if (preMap.TryGetValue(r.P.Name, out pm)) {
                    double bw = Math.Max(2, step * 0.36);
                    double h1 = Science.Clamp(pm.Delta, 0, maxV) / maxV * ph;
                    double h2 = Science.Clamp(r.Delta, 0, maxV) / maxV * ph;
                    dc.DrawRectangle(StudioTheme.TextMuted, null, new Rect(bx + step * 0.12, padT + ph - h1, bw, h1));
                    dc.DrawRectangle(DeltaBrush(r.Delta), null, new Rect(bx + step * 0.12 + bw + 1, padT + ph - h2, bw, h2));
                } else {
                    double bw = Math.Max(2, step * 0.68);
                    double bh = Science.Clamp(r.Delta, 0, maxV) / maxV * ph;
                    Brush barBrush = (r.RollOff || r.Quality == ReadingQuality.DarkChromaUncertain)
                        ? StudioTheme.TextMuted
                        : (r.Flag != "" ? StudioTheme.Warn : DeltaBrush(r.Delta));
                    dc.DrawRectangle(barBrush, null,
                        new Rect(bx + (step - bw) * 0.5, padT + ph - bh, bw, bh));
                }
                if (GreyOnly && i % lblStep == 0) {
                    DrawText(dc, r.P.Name.Replace(" nit", "").Replace("HLG ", ""), bx + step * 0.5, padT + ph + 4, 9.5, StudioTheme.TextMuted, TextAlignment.Center, false, true);
                }
            }
        }
    }

    // 5) 24-Patch Split-Swatch ColorChecker Grid (Target vs Measured)
    public sealed class ColorCheckerChart : StudioChartBase {
        static Color XyzToDisplayColor(V xyz, double white) {
            V rgb = Science.From709.Apply(xyz * (1.0 / Math.Max(1.0, white)));
            Func<double, byte> enc = v => {
                v = Science.Clamp(v, 0.0, 1.0);
                double s = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
                return (byte)Math.Round(Science.Clamp(s, 0.0, 1.0) * 255.0);
            };
            return Color.FromRgb(enc(rgb.X), enc(rgb.Y), enc(rgb.Z));
        }

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 120 || h < 120) return;
            var cc = Data.Where(r => r.P.Name.StartsWith("CC ", StringComparison.OrdinalIgnoreCase)).ToList();
            var ccS = Metrics.Summarize(cc);
            string badge = cc.Count == 0
                ? "BabelColor 24 · Target (alto-sx) / Misurato (basso-dx)"
                : (!ccS.HasData
                    ? string.Format(CultureInfo.InvariantCulture, "{0} patch · N/D (0/{0} val.)", cc.Count)
                    : string.Format(CultureInfo.InvariantCulture, "{0} patch · Avg ΔE {1:F2} · Max {2:F2}{3}",
                        cc.Count, ccS.Avg, ccS.Max,
                        ccS.ValidCount < cc.Count ? string.Format(CultureInfo.InvariantCulture, " ({0} val.)", ccS.ValidCount) : ""));
            DrawHeader(dc, "ColorChecker 24 (BabelColor · Bradford D65)", badge);

            if (cc.Count == 0) { DrawEmpty(dc, "Avvia la serie ColorChecker 24 per vedere i tasselli divisi"); return; }

            double pad = 12, top = 34;
            int cols = 6;
            int rows = Math.Max(1, (int)Math.Ceiling(cc.Count / (double)cols));
            double cellW = (w - pad * 2 - (cols - 1) * 6) / cols;
            double cellH = (h - top - pad - (rows - 1) * 6) / rows;
            double refW = Cfg.ColorReferenceLevel;

            for (int i = 0; i < cc.Count; i++) {
                var r = cc[i];
                int c = i % cols, row = i / cols;
                double x = pad + c * (cellW + 6);
                double y = top + row * (cellH + 6);
                var rect = new Rect(x, y, Math.Max(16, cellW), Math.Max(16, cellH));

                var tgtBrush = new SolidColorBrush(XyzToDisplayColor(r.P.Target, refW));
                var measBrush = new SolidColorBrush(XyzToDisplayColor(r.XYZ, refW));
                // Top-left triangle = Target, Bottom-right = Measured
                dc.DrawRectangle(tgtBrush, null, rect);
                var tri = new StreamGeometry();
                using (var g = tri.Open()) {
                    g.BeginFigure(new Point(rect.Right, rect.Top), true, true);
                    g.LineTo(new Point(rect.Right, rect.Bottom), true, false);
                    g.LineTo(new Point(rect.Left, rect.Bottom), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(measBrush, null, tri);

                // Crisp diagonal separator + ΔE status border
                dc.DrawLine(new Pen(Color.FromArgb(90, 0, 0, 0) == default(Color) ? Brushes.Black : new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 1),
                    new Point(rect.Left, rect.Bottom), new Point(rect.Right, rect.Top));
                dc.DrawRectangle(null, new Pen(DeltaBrush(r.Delta), 1.8), rect);

                // Crisp dark badge with CC # and ΔE
                var pillRect = new Rect(rect.Left + 3, rect.Bottom - 17, Math.Min(rect.Width - 6, 78), 14);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(185, 14, 15, 18)), null, pillRect);
                DrawText(dc, r.P.Name + " · " + r.Delta.ToString("F1", CultureInfo.InvariantCulture),
                    pillRect.Left + 4, pillRect.Top + 1, 9.5, Brushes.White, TextAlignment.Left, false, true);
                if (r.GamutClipped && rect.Width > 54 && rect.Height > 32) {
                    var clipRect = new Rect(rect.Right - 34, rect.Top + 3, 31, 13);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(205, 180, 83, 9)), null, clipRect);
                    DrawText(dc, "CLIP", clipRect.Left + 4, clipRect.Top + 0.5, 8.5, Brushes.White, TextAlignment.Left, true, true);
                }
            }
        }
    }

    // 6) CMS 6-Axis Error Panel (R, G, B, C, M, Y ΔE + Luminance Error %)
    public sealed class SaturationErrorChart : StudioChartBase {
        static readonly Brush[] AxisBrushes = {
            StudioTheme.B("#EF5350"), StudioTheme.B("#2ECC71"), StudioTheme.B("#42A5F5"),
            StudioTheme.B("#26C6DA"), StudioTheme.B("#EC407A"), StudioTheme.B("#FDD835")
        };

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 80) return;
            var cols = Data.Where(r => !r.P.Grey && r.P.Color >= 0 && r.P.Color < 6).ToList();
            var colS = Metrics.Summarize(cols);
            string colBadge = cols.Count == 0 ? "R · G · B · C · M · Y"
                : (!colS.HasData ? "N/D (0 validi)" : "Avg " + colS.Avg.ToString("F2", CultureInfo.InvariantCulture));
            DrawHeader(dc, "CMS 6 Assi · Errore ΔE per Primari e Secondari", colBadge);
            if (cols.Count == 0) { DrawEmpty(dc, "Avvia Primari/Secondari o Saturazioni"); return; }

            double padL = 40, padR = 14, padT = 34, padB = 24;
            double pw = Math.Max(40, w - padL - padR), ph = Math.Max(40, h - padT - padB);
            double maxV = Math.Max(4.0, Math.Ceiling(cols.Max(r => r.Delta)));
            Func<double, double> sy = v => padT + ph - Science.Clamp(v, 0, maxV) / maxV * ph;

            double tGood = Cfg.Hdr ? 2.0 : 1.5;
            dc.DrawLine(new Pen(StudioTheme.Good, 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) }, new Point(padL, sy(tGood)), new Point(padL + pw, sy(tGood)));
            DrawText(dc, tGood.ToString("0.0", CultureInfo.InvariantCulture), padL - 5, sy(tGood) - 5.5, 9.5, StudioTheme.Good, TextAlignment.Right, false, true);
            DrawText(dc, "0", padL - 5, padT + ph - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);
            DrawText(dc, maxV.ToString("0", CultureInfo.InvariantCulture), padL - 5, padT - 5.5, 9.5, StudioTheme.TextMuted, TextAlignment.Right, false, true);

            double groupW = pw / 6.0;
            for (int ax = 0; ax < 6; ax++) {
                var items = cols.Where(r => r.P.Color == ax).ToList();
                double gx = padL + ax * groupW;
                DrawText(dc, Patterns.Six[ax], gx + groupW * 0.5, padT + ph + 5, 10.5, AxisBrushes[ax], TextAlignment.Center, true);
                if (items.Count == 0) continue;
                double bw = Math.Max(4, (groupW - 12) / items.Count);
                for (int j = 0; j < items.Count; j++) {
                    double bh = Science.Clamp(items[j].Delta, 0, maxV) / maxV * ph;
                    dc.DrawRectangle(AxisBrushes[ax], null, new Rect(gx + 6 + j * bw, padT + ph - bh, Math.Max(2, bw - 2), bh));
                }
            }
        }
    }

    // Precision vector RGB balance bar centered on 100% (85%..115% with ±2% green band)
    public sealed class RgbBalanceBar : FrameworkElement {
        readonly Brush barBrush;
        double? percent;

        public RgbBalanceBar(Brush brush) {
            barBrush = brush;
            Height = 14;
            SnapsToDevicePixels = true;
            StudioTheme.ThemeChanged += InvalidateVisual;
        }

        public void SetPercent(double? pct) {
            percent = pct;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 6) return;
            dc.DrawRectangle(StudioTheme.BgInput, new Pen(StudioTheme.BorderBrush, 1), new Rect(0.5, 0.5, w - 1, h - 1));
            double bandW = w * (4.0 / 30.0); // ±2%
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(30, 46, 204, 113)), null, new Rect(w * 0.5 - bandW * 0.5, 1, bandW, h - 2));
            dc.DrawLine(new Pen(StudioTheme.TextMuted, 1.2), new Point(w * 0.5, 1), new Point(w * 0.5, h - 1));
            if (!percent.HasValue) return;
            double dev = Science.Clamp(percent.Value - 100.0, -15.0, 15.0);
            double bw = Math.Max(2.5, Math.Abs(dev) / 15.0 * (w * 0.5 - 2));
            double x = dev >= 0 ? w * 0.5 : w * 0.5 - bw;
            dc.DrawRectangle(barBrush, null, new Rect(x, 2.5, bw, h - 5));
        }
    }
}
