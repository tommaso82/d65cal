// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace D65Cal {
    public struct V {
        public double X;
        public double Y;
        public double Z;

        public V(double x, double y, double z) {
            X = x;
            Y = y;
            Z = z;
        }

        public static V Grey(double x) { return new V(x, x, x); }
        public static V operator +(V a, V b) { return new V(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V operator -(V a, V b) { return new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V operator *(V a, double k) { return new V(a.X * k, a.Y * k, a.Z * k); }
        public V Map(Func<double, double> f) { return new V(f(X), f(Y), f(Z)); }

        public double Max { get { return Math.Max(X, Math.Max(Y, Z)); } }
        public double Min { get { return Math.Min(X, Math.Min(Y, Z)); } }
        public double Norm { get { return Math.Sqrt(X * X + Y * Y + Z * Z); } }

        public V XYy() {
            double s = X + Y + Z;
            return s > 0 ? new V(X / s, Y / s, Y) : new V(double.NaN, double.NaN, Y);
        }

        public V ToXYZ() {
            if (Y <= 0) throw new ArgumentException("y deve essere positivo");
            return new V(X * Z / Y, Z, (1.0 - X - Y) * Z / Y);
        }

        public override string ToString() {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.####} / {1:0.####} / {2:0.####}", X, Y, Z);
        }
    }

    public class Matrix {
        readonly double[] a;

        public Matrix(params double[] values) {
            if (values == null || values.Length != 9) throw new ArgumentException("Matrice 3x3 attesa");
            a = values;
        }

        public V Apply(V v) {
            return new V(
                a[0] * v.X + a[1] * v.Y + a[2] * v.Z,
                a[3] * v.X + a[4] * v.Y + a[5] * v.Z,
                a[6] * v.X + a[7] * v.Y + a[8] * v.Z
            );
        }

        public Matrix Invert() {
            var x = new double[9];
            for (int i = 0; i < 3; i++) {
                for (int j = 0; j < 3; j++) {
                    int p = (i + 1) % 3;
                    int q = (i + 2) % 3;
                    int r = 3 * ((j + 1) % 3);
                    int s = 3 * ((j + 2) % 3);
                    x[i * 3 + j] = a[r + p] * a[s + q] - a[r + q] * a[s + p];
                }
            }
            double det = a[0] * x[0] + a[1] * x[3] + a[2] * x[6];
            return new Matrix(x.Select(v => v / det).ToArray());
        }
    }

    public static class Science {
        // Exact RP-177 / ITU-R BT.709, Display P3-D65, and ITU-R BT.2020 linear RGB -> XYZ matrices (D65)
        public static readonly Matrix R709 = new Matrix(
            0.4123907993, 0.3575843394, 0.1804807884,
            0.2126390059, 0.7151686788, 0.0721923154,
            0.0193308187, 0.1191947798, 0.9505321522
        );

        public static readonly Matrix R2020 = new Matrix(
            0.6369580483, 0.1446169036, 0.1688809752,
            0.2627002120, 0.6779980715, 0.0593017165,
            0.0000000000, 0.0280726930, 1.0609850577
        );

        public static readonly Matrix P3 = new Matrix(
            0.4865709486, 0.2656676932, 0.1982172852,
            0.2289745641, 0.6917385218, 0.0792869141,
            0.0000000000, 0.0451133819, 1.0439443689
        );

        public static readonly Matrix From709 = R709.Invert();
        public static readonly Matrix From2020 = R2020.Invert();
        public static readonly Matrix FromP3 = P3.Invert();

        public static readonly V D65 = new V(0.3127, 0.3290, 1.0).ToXYZ();

        // SMPTE ST.2084 / ITU-R BT.2100 PQ constants
        const double M1 = 2610.0 / 16384.0;
        const double M2 = 2523.0 / 32.0;
        const double C1 = 3424.0 / 4096.0;
        const double C2 = 2413.0 / 128.0;
        const double C3 = 2392.0 / 128.0;

        public static double Clamp(double x, double lo, double hi) {
            return Math.Max(lo, Math.Min(hi, x));
        }

        public static double PQ(double nits) {
            double t = Math.Pow(Clamp(nits, 0.0, 10000.0) / 10000.0, M1);
            return Math.Pow((C1 + C2 * t) / (1.0 + C3 * t), M2);
        }

        public static double Nits(double e) {
            double t = Math.Pow(Clamp(e, 0.0, 1.0), 1.0 / M2);
            return 10000.0 * Math.Pow(Math.Max(0.0, t - C1) / (C2 - C3 * t), 1.0 / M1);
        }

        public static double BT1886(double x, double white, double black) {
            double b = Math.Pow(Math.Max(0.0, black), 1.0 / 2.4);
            return Math.Pow(b + (Math.Pow(Math.Max(0.0, white), 1.0 / 2.4) - b) * Clamp(x, 0.0, 1.0), 2.4);
        }

        public static double Code(double e, bool hdr, bool limited) {
            double scale = limited ? (hdr ? 876.0 : 219.0) : (hdr ? 1023.0 : 255.0);
            double offset = limited ? (hdr ? 64.0 : 16.0) : 0.0;
            return Math.Round(Clamp(e, 0.0, 1.0) * scale + offset, MidpointRounding.AwayFromZero);
        }

        public static double Signal(double code, bool hdr, bool limited) {
            double scale = limited ? (hdr ? 876.0 : 219.0) : (hdr ? 1023.0 : 255.0);
            double offset = limited ? (hdr ? 64.0 : 16.0) : 0.0;
            return (code - offset) / scale;
        }

        public static V UV(V xyz) {
            double d = xyz.X + 15.0 * xyz.Y + 3.0 * xyz.Z;
            if (d <= 0.0) return new V(double.NaN, double.NaN, 0.0);
            return new V(4.0 * xyz.X / d, 9.0 * xyz.Y / d, 0.0);
        }

        static double LabF(double x) {
            return x > 216.0 / 24389.0 ? Math.Pow(x, 1.0 / 3.0) : (841.0 / 108.0) * x + 4.0 / 29.0;
        }

        public static V Lab(V xyz, double white) {
            V a = xyz * (1.0 / white);
            double y = LabF(a.Y);
            return new V(116.0 * y - 16.0, 500.0 * (LabF(a.X / D65.X) - y), 200.0 * (y - LabF(a.Z / D65.Z)));
        }

        public static double CCT(V xy) {
            double n = (xy.X - 0.3320) / (0.1858 - xy.Y);
            return 449.0 * n * n * n + 3525.0 * n * n + 6823.3 * n + 5520.33;
        }

        public static V ICtCp(V rgb2020) {
            double l = PQ((1688.0 * rgb2020.X + 2146.0 * rgb2020.Y + 262.0 * rgb2020.Z) / 4096.0);
            double m = PQ((683.0 * rgb2020.X + 2951.0 * rgb2020.Y + 462.0 * rgb2020.Z) / 4096.0);
            double s = PQ((99.0 * rgb2020.X + 309.0 * rgb2020.Y + 3688.0 * rgb2020.Z) / 4096.0);
            return new V(
                0.5 * (l + m),
                (6610.0 * l - 13613.0 * m + 7003.0 * s) / 4096.0,
                (17933.0 * l - 17390.0 * m - 543.0 * s) / 4096.0
            );
        }

        public static double ITP(V a, V b) {
            V v = ICtCp(From2020.Apply(a)) - ICtCp(From2020.Apply(b));
            v.Y *= 0.5;
            return 720.0 * v.Norm;
        }

        const double Rad = Math.PI / 180.0;
        static double Sq(double x) { return x * x; }
        static double Chroma(V a) { return Math.Sqrt(Sq(a.Y) + Sq(a.Z)); }
        static double Hue(V a) { return (Math.Atan2(a.Z, a.Y) / Rad + 360.0) % 360.0; }
        static double GFactor(double c) { double p = Math.Pow(c / 25.0, 7.0); return Math.Sqrt(p / (1.0 + p)); }

        // CIEDE2000 (Sharma, Wu, Dalal 2005)
        public static double DE00(V a, V b) {
            double g = (1.0 - GFactor((Chroma(a) + Chroma(b)) * 0.5)) * 0.5;
            a.Y *= 1.0 + g;
            b.Y *= 1.0 + g;
            double ca = Chroma(a);
            double cb = Chroma(b);
            double ha = Hue(a);
            double hb = Hue(b);
            double dh = hb - ha;
            double h = (ha + hb) * 0.5;
            if (ca * cb == 0.0) {
                dh = 0.0;
                h = ha + hb;
            } else if (Math.Abs(dh) > 180.0 + 1e-12) {
                dh -= Math.Sign(dh) * 360.0;
                h += h < 180.0 ? 180.0 : -180.0;
            }
            double l = Sq((a.X + b.X) * 0.5 - 50.0);
            double c = (ca + cb) * 0.5;
            double t = 1.0
                - 0.17 * Math.Cos((h - 30.0) * Rad)
                + 0.24 * Math.Cos(2.0 * h * Rad)
                + 0.32 * Math.Cos((3.0 * h + 6.0) * Rad)
                - 0.20 * Math.Cos((4.0 * h - 63.0) * Rad);
            double rt = -2.0 * GFactor(c) * Math.Sin(60.0 * Rad * Math.Exp(-Sq((h - 275.0) / 25.0)));
            double dl = (b.X - a.X) / (1.0 + 0.015 * l / Math.Sqrt(20.0 + l));
            double dc = (cb - ca) / (1.0 + 0.045 * c);
            double dH = 2.0 * Math.Sqrt(ca * cb) * Math.Sin(dh * Rad * 0.5) / (1.0 + 0.015 * c * t);
            return Math.Sqrt(Sq(dl) + Sq(dc) + Sq(dH) + rt * dc * dH);
        }
    }

    public static class Gamut {
        static double Cross(V a, V b) { return a.X * b.Y - a.Y * b.X; }

        static double Area(List<V> poly) {
            double sum = 0.0;
            for (int i = 0; i < poly.Count; i++) {
                sum += Cross(poly[i], poly[(i + 1) % poly.Count]);
            }
            return Math.Abs(sum) * 0.5;
        }

        // Sutherland-Hodgman intersection coverage in CIE 1931 xy
        public static double Coverage(IEnumerable<V> measured, Matrix reference) {
            var poly = measured.Select(v => v.XYy()).ToList();
            if (poly.Count != 3 || poly.Any(p => double.IsNaN(p.X) || double.IsNaN(p.Y))) return 0.0;
            var triangle = Patterns.Axes.Take(3).Select(v => reference.Apply(v).XYy()).ToList();
            for (int i = 0; i < 3; i++) {
                V a = triangle[i];
                V edge = triangle[(i + 1) % 3] - a;
                var next = new List<V>();
                for (int j = 0; j < poly.Count; j++) {
                    V s = poly[j];
                    V e = poly[(j + 1) % poly.Count];
                    double u = Cross(edge, s - a);
                    double v = Cross(edge, e - a);
                    if (u >= 0.0) next.Add(s);
                    if ((u >= 0.0) != (v >= 0.0)) next.Add(s + (e - s) * (u / (u - v)));
                }
                poly = next;
            }
            double refArea = Area(triangle);
            return refArea > 0.0 ? 100.0 * Area(poly) / refArea : 0.0;
        }
    }
}
