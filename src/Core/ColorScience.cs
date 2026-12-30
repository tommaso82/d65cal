// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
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
        public const double MaxConditionNumber = 1e10;
        public const double MaxInverseResidual = 1e-6;
        readonly double[] a;

        public Matrix(params double[] values) {
            if (values == null || values.Length != 9) throw new ArgumentException("Matrice 3x3 attesa");
            a = (double[])values.Clone();
        }

        public V Apply(V v) {
            return new V(
                a[0] * v.X + a[1] * v.Y + a[2] * v.Z,
                a[3] * v.X + a[4] * v.Y + a[5] * v.Z,
                a[6] * v.X + a[7] * v.Y + a[8] * v.Z
            );
        }

        static bool IsFinite(double v) {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        static double NormInf(double[] m) {
            double maxRow = 0.0;
            for (int r = 0; r < 3; r++) {
                double sum = Math.Abs(m[r * 3]) + Math.Abs(m[r * 3 + 1]) + Math.Abs(m[r * 3 + 2]);
                if (sum > maxRow) maxRow = sum;
            }
            return maxRow;
        }

        internal double[] Entries() {
            return (double[])a.Clone();
        }

        internal static double IdentityResidualInf(double[] m, double[] inv) {
            double maxErr = 0.0;
            for (int r = 0; r < 3; r++) {
                for (int c = 0; c < 3; c++) {
                    double sum = m[r * 3] * inv[c] + m[r * 3 + 1] * inv[3 + c] + m[r * 3 + 2] * inv[6 + c];
                    double err = Math.Abs(sum - (r == c ? 1.0 : 0.0));
                    if (!IsFinite(err)) return double.PositiveInfinity;
                    if (err > maxErr) maxErr = err;
                }
            }
            return maxErr;
        }

        public Matrix Invert() {
            double scale = 0.0;
            for (int i = 0; i < 9; i++) {
                if (!IsFinite(a[i])) throw new ArgumentException("Matrice con elementi non finiti.");
                double abs = Math.Abs(a[i]);
                if (abs > scale) scale = abs;
            }
            if (scale <= 0.0) throw new ArgumentException("Matrice nulla, non invertibile.");

            // Scale-normalize into [-1, 1] before cofactors/determinant to guarantee scale invariance
            // and prevent overflow/underflow on well-conditioned matrices of extreme magnitude.
            var s = new double[9];
            for (int i = 0; i < 9; i++) s[i] = a[i] / scale;

            var x = new double[9];
            for (int i = 0; i < 3; i++) {
                for (int j = 0; j < 3; j++) {
                    int p = (i + 1) % 3;
                    int q = (i + 2) % 3;
                    int r = 3 * ((j + 1) % 3);
                    int t = 3 * ((j + 2) % 3);
                    x[i * 3 + j] = s[r + p] * s[t + q] - s[r + q] * s[t + p];
                }
            }
            double detS = s[0] * x[0] + s[1] * x[3] + s[2] * x[6];
            if (!IsFinite(detS) || detS == 0.0) {
                throw new ArgumentException("Matrice singolare, determinante nullo.");
            }

            var invS = new double[9];
            for (int i = 0; i < 9; i++) {
                invS[i] = x[i] / detS;
                if (!IsFinite(invS[i])) {
                    throw new ArgumentException("Matrice singolare o numericamente instabile (inversa non finita).");
                }
            }

            double condInf = NormInf(s) * NormInf(invS);
            if (!IsFinite(condInf) || condInf > MaxConditionNumber) {
                throw new ArgumentException("Matrice numericamente instabile (cond_inf = " +
                    condInf.ToString("R", CultureInfo.InvariantCulture) + ", relDet = " +
                    Math.Abs(detS).ToString("R", CultureInfo.InvariantCulture) + ").");
            }

            double residual = IdentityResidualInf(s, invS);
            if (!IsFinite(residual) || residual > MaxInverseResidual) {
                throw new ArgumentException("Inversa non accurata (||M*M^-1 - I||_inf = " +
                    residual.ToString("R", CultureInfo.InvariantCulture) + ").");
            }

            var inv = new double[9];
            double invScale = 0.0;
            for (int i = 0; i < 9; i++) {
                inv[i] = invS[i] / scale;
                if (!IsFinite(inv[i])) {
                    throw new ArgumentException("Overflow durante il calcolo dell'inversa (scala " +
                        scale.ToString("R", CultureInfo.InvariantCulture) + ").");
                }
                if (Math.Abs(invS[i]) >= 1e-12 && inv[i] == 0.0) {
                    throw new ArgumentException("Underflow durante il calcolo dell'inversa (scala " +
                        scale.ToString("R", CultureInfo.InvariantCulture) + ").");
                }
                double abs = Math.Abs(inv[i]);
                if (abs > invScale) invScale = abs;
            }
            if (invScale <= 0.0) {
                throw new ArgumentException("Underflow completo dell'inversa.");
            }
            return new Matrix(inv);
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
        public static readonly V D50 = new V(0.34570291, 0.3585386, 1.0).ToXYZ();

        // Canonical Bradford cone-response chromatic adaptation matrix (CIE / ICC / colour-science)
        static readonly Matrix MBradford = new Matrix(
            0.8951,  0.2664, -0.1614,
           -0.7502,  1.7135,  0.0367,
            0.0389, -0.0685,  1.0296
        );
        static readonly Matrix MBradfordInv = MBradford.Invert();

        public static Matrix AdaptBradfordMatrix(V srcWhite, V dstWhite) {
            V s = MBradford.Apply(srcWhite);
            V d = MBradford.Apply(dstWhite);
            double r0 = d.X / s.X, r1 = d.Y / s.Y, r2 = d.Z / s.Z;
            var cols = new V[3];
            V[] basis = { new V(1, 0, 0), new V(0, 1, 0), new V(0, 0, 1) };
            for (int i = 0; i < 3; i++) {
                V cone = MBradford.Apply(basis[i]);
                cols[i] = MBradfordInv.Apply(new V(cone.X * r0, cone.Y * r1, cone.Z * r2));
            }
            return new Matrix(
                cols[0].X, cols[1].X, cols[2].X,
                cols[0].Y, cols[1].Y, cols[2].Y,
                cols[0].Z, cols[1].Z, cols[2].Z
            );
        }

        public static readonly Matrix BradfordD50ToD65 = AdaptBradfordMatrix(D50, D65);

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

        // ITU-R BT.2100-2 Reference HLG constants and BT.2020 luminance weights
        const double HlgA = 0.17883277;
        const double HlgB = 1.0 - 4.0 * HlgA;
        static readonly double HlgC = 0.5 - HlgA * Math.Log(4.0 * HlgA);
        const double HlgWr = 0.2627;
        const double HlgWg = 0.6780;
        const double HlgWb = 0.0593;

        // ITU-R BT.2100-2 / BT.2100-3 Table 5 Note 5f:
        // standard range [400, 2000] cd/m^2: gamma = 1.2 + 0.42 * log10(Lw / 1000)
        // extended range (< 400 or > 2000): gamma = 1.2 * 1.111^(log2(Lw / 1000))
        public static double HlgSystemGamma(double lw) {
            double w = Math.Max(1.0, lw);
            if (w >= 400.0 && w <= 2000.0) {
                return 1.2 + 0.42 * Math.Log10(w / 1000.0);
            }
            return 1.2 * Math.Pow(1.111, Math.Log(w / 1000.0) / Math.Log(2.0));
        }

        public static double HlgBlackLift(double lb, double lw, double gamma) {
            if (lb <= 0.0 || lw <= 0.0) return 0.0;
            double g = (double.IsNaN(gamma) || gamma <= 0.0) ? HlgSystemGamma(lw) : gamma;
            return Math.Sqrt(3.0 * Math.Pow(lb / lw, 1.0 / g));
        }

        public static double HlgOetfInverse(double ePrime) {
            ePrime = Clamp(ePrime, 0.0, 1.0);
            if (ePrime <= 0.5) return (ePrime * ePrime) / 3.0;
            return (Math.Exp((ePrime - HlgC) / HlgA) + HlgB) / 12.0;
        }

        public static double HlgOetf(double eScene) {
            eScene = Math.Max(0.0, eScene);
            if (eScene <= 1.0 / 12.0) return Math.Sqrt(3.0 * eScene);
            return HlgA * Math.Log(12.0 * eScene - HlgB) + HlgC;
        }

        // Full 3-channel BT.2100-2 HLG EOTF with luminance-coupled OOTF (Y_S^(gamma - 1)).
        public static V HlgEotf(V signalRgb, double lw, double lb, double gamma = double.NaN) {
            ValidateBlackWhite(lw, lb);
            double g = (double.IsNaN(gamma) || gamma <= 0.0) ? HlgSystemGamma(lw) : gamma;
            double beta = HlgBlackLift(lb, lw, g);
            double rs = HlgOetfInverse((1.0 - beta) * Clamp(signalRgb.X, 0.0, 1.0) + beta);
            double gs = HlgOetfInverse((1.0 - beta) * Clamp(signalRgb.Y, 0.0, 1.0) + beta);
            double bs = HlgOetfInverse((1.0 - beta) * Clamp(signalRgb.Z, 0.0, 1.0) + beta);
            double ys = HlgWr * rs + HlgWg * gs + HlgWb * bs;
            double scale = ys > 0.0 ? lw * Math.Pow(ys, g - 1.0) : 0.0;
            return new V(rs * scale, gs * scale, bs * scale);
        }

        public static double HlgEotf(double ePrime, double lw, double lb, double gamma = double.NaN) {
            ValidateBlackWhite(lw, lb);
            double g = (double.IsNaN(gamma) || gamma <= 0.0) ? HlgSystemGamma(lw) : gamma;
            double beta = HlgBlackLift(lb, lw, g);
            double es = HlgOetfInverse((1.0 - beta) * Clamp(ePrime, 0.0, 1.0) + beta);
            return es > 0.0 ? lw * Math.Pow(es, g) : 0.0;
        }

        public static V HlgEotfInverse(V linearRgbNits, double lw, double lb, double gamma = double.NaN) {
            ValidateBlackWhite(lw, lb);
            double g = (double.IsNaN(gamma) || gamma <= 0.0) ? HlgSystemGamma(lw) : gamma;
            double beta = HlgBlackLift(lb, lw, g);
            double rd = Math.Max(0.0, linearRgbNits.X);
            double gd = Math.Max(0.0, linearRgbNits.Y);
            double bd = Math.Max(0.0, linearRgbNits.Z);
            double yd = HlgWr * rd + HlgWg * gd + HlgWb * bd;
            if (yd <= 0.0) return new V(0.0, 0.0, 0.0);
            double factor = Math.Pow(yd / lw, (1.0 - g) / g) / lw;
            double denom = 1.0 - beta;
            if (denom <= 1e-12) return new V(0.0, 0.0, 0.0);
            double rp = (HlgOetf(rd * factor) - beta) / denom;
            double gp = (HlgOetf(gd * factor) - beta) / denom;
            double bp = (HlgOetf(bd * factor) - beta) / denom;
            return new V(Clamp(rp, 0.0, 1.0), Clamp(gp, 0.0, 1.0), Clamp(bp, 0.0, 1.0));
        }

        public static double HlgEotfInverse(double nits, double lw, double lb, double gamma = double.NaN) {
            ValidateBlackWhite(lw, lb);
            double g = (double.IsNaN(gamma) || gamma <= 0.0) ? HlgSystemGamma(lw) : gamma;
            double beta = HlgBlackLift(lb, lw, g);
            double fd = Math.Max(0.0, nits);
            if (fd <= 0.0) return 0.0;
            double es = Math.Pow(fd / lw, 1.0 / g);
            double denom = 1.0 - beta;
            return denom > 1e-12 ? Clamp((HlgOetf(es) - beta) / denom, 0.0, 1.0) : 0.0;
        }

        public static void ValidateBlackWhite(double white, double black) {
            if (double.IsNaN(white) || double.IsInfinity(white) || white <= 0.0) {
                throw new ArgumentOutOfRangeException("white", "Luminanza di bianco non valida: " + white.ToString("R", CultureInfo.InvariantCulture));
            }
            if (double.IsNaN(black) || double.IsInfinity(black) || black < 0.0) {
                throw new ArgumentOutOfRangeException("black", "Luminanza di nero non valida: " + black.ToString("R", CultureInfo.InvariantCulture));
            }
            if (black >= white) {
                throw new ArgumentException("Misure non valide: nero (" + black.ToString("R", CultureInfo.InvariantCulture) +
                    ") >= bianco (" + white.ToString("R", CultureInfo.InvariantCulture) + "). Impossibile generare target BT.1886.");
            }
        }

        public static double BT1886(double x, double white, double black) {
            ValidateBlackWhite(white, black);
            double b = Math.Pow(black, 1.0 / 2.4);
            return Math.Pow(b + (Math.Pow(white, 1.0 / 2.4) - b) * Clamp(x, 0.0, 1.0), 2.4);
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

        // CIE 1960 UCS (u, v) — note v = 2/3 * v' (used for Ohno Planckian CCT & Duv)
        public static V UV1960(V xyz) {
            double d = xyz.X + 15.0 * xyz.Y + 3.0 * xyz.Z;
            if (d <= 0.0) return new V(double.NaN, double.NaN, 0.0);
            return new V(4.0 * xyz.X / d, 6.0 * xyz.Y / d, 0.0);
        }

        // 62-point CIE 1931 2-deg Planckian locus (T, u, v) in CIE 1960 UCS (1000 K .. 26205 K, c2 = 1.4388e-2 m·K)
        static readonly double[,] PlanckTable = {
            {1000.00,0.44796288,0.35462962},{1055.00,0.43546307,0.35568941},{1113.02,0.42305995,0.35668610},
            {1174.24,0.41080722,0.35760354},{1238.82,0.39875305,0.35842522},{1306.96,0.38694008,0.35913461},
            {1378.84,0.37540554,0.35971536},{1454.68,0.36418142,0.36015172},{1534.69,0.35329484,0.36042889},
            {1619.09,0.34276833,0.36053344},{1708.14,0.33262022,0.36045365},{1802.09,0.32286496,0.36017989},
            {1901.21,0.31351342,0.35970493},{2005.77,0.30457324,0.35902418},{2116.09,0.29604898,0.35813583},
            {2232.48,0.28794248,0.35704096},{2355.26,0.28025296,0.35574346},{2484.80,0.27297729,0.35424997},
            {2621.47,0.26611019,0.35256967},{2765.65,0.25964440,0.35071400},{2917.76,0.25357092,0.34869637},
            {3078.23,0.24787919,0.34653183},{3247.54,0.24255732,0.34423669},{3426.15,0.23759230,0.34182815},
            {3614.59,0.23297019,0.33932397},{3813.39,0.22867635,0.33674215},{4023.13,0.22469557,0.33410057},
            {4244.40,0.22101229,0.33141681},{4477.84,0.21761073,0.32870785},{4724.12,0.21447506,0.32598987},
            {4983.95,0.21158948,0.32327811},{5258.07,0.20893838,0.32058671},{5547.26,0.20650642,0.31792862},
            {5852.36,0.20427861,0.31531550},{6174.24,0.20224043,0.31275766},{6513.83,0.20037785,0.31026408},
            {6872.09,0.19867744,0.30784235},{7250.05,0.19712636,0.30549875},{7648.80,0.19571246,0.30323825},
            {8069.49,0.19442427,0.30106461},{8513.31,0.19325100,0.29898043},{8981.54,0.19218261,0.29698728},
            {9475.53,0.19120974,0.29508576},{9996.68,0.19032374,0.29327564},{10546.50,0.18951664,0.29155596},
            {11126.55,0.18878112,0.28992514},{11738.51,0.18811048,0.28838106},{12384.13,0.18749860,0.28692121},
            {13065.26,0.18693993,0.28554273},{13783.85,0.18642943,0.28424252},{14541.96,0.18596253,0.28301732},
            {15341.77,0.18553510,0.28186372},{16185.57,0.18514341,0.28077831},{17075.77,0.18478411,0.27975764},
            {18014.94,0.18445416,0.27879829},{19005.76,0.18415084,0.27789692},{20051.08,0.18387170,0.27705027},
            {21153.89,0.18361453,0.27625517},{22317.35,0.18337735,0.27550859},{23544.81,0.18315836,0.27480763},
            {24839.77,0.18295595,0.27414951},{26205.96,0.18276867,0.27353160}
        };

        // Ohno (2013/2014) parabolic + triangular Planckian CCT & Duv in CIE 1960 UCS
        // Measured accuracy vs colour-science Ohno 2013: ~0.41 K (4000-10000 K) / ~1.00 K (2000-20000 K), ~2e-6 Duv
        internal static bool TryDuvSign(double duL, double dvL, double duErr, double dvErr, out double sign) {
            sign = double.NaN;
            if (double.IsNaN(duL) || double.IsInfinity(duL) || double.IsNaN(dvL) || double.IsInfinity(dvL) ||
                double.IsNaN(duErr) || double.IsInfinity(duErr) || double.IsNaN(dvErr) || double.IsInfinity(dvErr)) {
                return false;
            }
            double tScale = Math.Max(Math.Abs(duL), Math.Abs(dvL));
            if (double.IsNaN(tScale) || double.IsInfinity(tScale) || tScale <= 1e-15) {
                return false;
            }
            // Tangent tM = (duL, dvL) runs along increasing mired M = 1e6/T (decreasing T, duL > 0 on Planckian locus).
            // The 90 deg CCW normal n = (-dvL, duL) / tScale points above the locus (Duv > 0), with no division by duL.
            double nu = -dvL / tScale;
            double nv = duL / tScale;
            double normalDot = nu * duErr + nv * dvErr;
            if (double.IsNaN(normalDot) || double.IsInfinity(normalDot)) {
                return false;
            }
            sign = normalDot >= 0.0 ? 1.0 : -1.0;
            return true;
        }

        public static void CctDuv(V xy, out double cct, out double duv) {
            cct = double.NaN;
            duv = double.NaN;
            if (double.IsNaN(xy.X) || double.IsNaN(xy.Y) || xy.Y <= 0.0) return;
            double denom = -2.0 * xy.X + 12.0 * xy.Y + 3.0;
            if (denom <= 0.0) return;
            double u = 4.0 * xy.X / denom;
            double v = 6.0 * xy.Y / denom;

            int n = PlanckTable.GetLength(0);
            int m = 0;
            double minD2 = double.MaxValue;
            for (int i = 0; i < n; i++) {
                double du = u - PlanckTable[i, 1];
                double dv = v - PlanckTable[i, 2];
                double d2 = du * du + dv * dv;
                if (d2 < minD2) { minD2 = d2; m = i; }
            }
            if (m == 0) m = 1;
            else if (m == n - 1) m = n - 2;

            double tPrev = PlanckTable[m - 1, 0], uPrev = PlanckTable[m - 1, 1], vPrev = PlanckTable[m - 1, 2];
            double tCurr = PlanckTable[m, 0],     uCurr = PlanckTable[m, 1],     vCurr = PlanckTable[m, 2];
            double tNext = PlanckTable[m + 1, 0], uNext = PlanckTable[m + 1, 1], vNext = PlanckTable[m + 1, 2];

            // Fit quadratic parametric locus (u(M), v(M)) in mired space M = 1e6 / T (uniform speed along Planckian locus)
            double m0 = 1e6 / tPrev, m1 = 1e6 / tCurr, m2 = 1e6 / tNext;
            Func<double, double, double, double, double> lagr = (x, y0, y1, y2) =>
                y0 * (x - m1) * (x - m2) / ((m0 - m1) * (m0 - m2)) +
                y1 * (x - m0) * (x - m2) / ((m1 - m0) * (m1 - m2)) +
                y2 * (x - m0) * (x - m1) / ((m2 - m0) * (m2 - m1));

            // Initial minimum from exact quadratic fit of squared distance d^2(M), refined by 4 Newton-Raphson steps
            double f0 = Sq(u - uPrev) + Sq(v - vPrev);
            double f1 = Sq(u - uCurr) + Sq(v - vCurr);
            double f2 = Sq(u - uNext) + Sq(v - vNext);
            double den = (m0 - m1) * (m0 - m2) * (m1 - m2);
            double qa = (m2 * (f1 - f0) + m1 * (f0 - f2) + m0 * (f2 - f1)) / den;
            double qb = (m2 * m2 * (f0 - f1) + m1 * m1 * (f2 - f0) + m0 * m0 * (f1 - f2)) / den;
            double mBest = (Math.Abs(qa) > 1e-24) ? (-qb / (2.0 * qa)) : m1;
            double mLo = Math.Min(m0, m2), mHi = Math.Max(m0, m2);
            mBest = Clamp(mBest, mLo, mHi);

            // Refine exact closest point on the quadratic curve (u(M), v(M)) via golden-section / secant refinement
            double h = (mHi - mLo) * 1e-4;
            for (int iter = 0; iter < 6; iter++) {
                double um = lagr(mBest, uPrev, uCurr, uNext), vm = lagr(mBest, vPrev, vCurr, vNext);
                double up = lagr(mBest + h, uPrev, uCurr, uNext), vp = lagr(mBest + h, vPrev, vCurr, vNext);
                double un = lagr(mBest - h, uPrev, uCurr, uNext), vn = lagr(mBest - h, vPrev, vCurr, vNext);
                double fp = Sq(u - up) + Sq(v - vp);
                double fm = Sq(u - um) + Sq(v - vm);
                double fn = Sq(u - un) + Sq(v - vn);
                double d1 = (fp - fn) / (2.0 * h);
                double d2 = (fp - 2.0 * fm + fn) / (h * h);
                if (d2 <= 1e-24) break;
                double step = Clamp(d1 / d2, -(mHi - mLo) * 0.25, (mHi - mLo) * 0.25);
                mBest = Clamp(mBest - step, mLo, mHi);
                if (Math.Abs(step) < 1e-7) break;
            }

            double uL = lagr(mBest, uPrev, uCurr, uNext);
            double vL = lagr(mBest, vPrev, vCurr, vNext);
            double duL = lagr(mBest + h, uPrev, uCurr, uNext) - lagr(mBest - h, uPrev, uCurr, uNext);
            double dvL = lagr(mBest + h, vPrev, vCurr, vNext) - lagr(mBest - h, vPrev, vCurr, vNext);
            double sign;
            if (!TryDuvSign(duL, dvL, u - uL, v - vL, out sign)) {
                cct = double.NaN;
                duv = double.NaN;
                return;
            }

            cct = 1e6 / mBest;
            duv = sign * Math.Sqrt(Sq(u - uL) + Sq(v - vL));
        }

        public static double CCT(V xy) {
            double t, d;
            CctDuv(xy, out t, out d);
            return t;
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

        public static double ItpComponents(V a, V b, out double deI, out double deC) {
            V v = ICtCp(From2020.Apply(a)) - ICtCp(From2020.Apply(b));
            double di = 720.0 * v.X;
            double dct = 360.0 * v.Y;
            double dcp = 720.0 * v.Z;
            deI = Math.Abs(di);
            deC = Math.Sqrt(dct * dct + dcp * dcp);
            return Math.Sqrt(di * di + deC * deC);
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
