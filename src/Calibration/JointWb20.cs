// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    public sealed class Wb20CombSample {
        public int Pass, KnotIre, Channel, Step;
        public double CenterDX, CenterDY, CenterDZ, CenterNoiseDe;
        public double LowerDX, LowerDY, LowerDZ, UpperDX, UpperDY, UpperDZ;
        public bool UsedFallbackSign, Resolved;
    }

    public sealed class Wb20KnotDiag {
        public int Ire;
        public bool Measured, Free;
        public string LockReason;
        public int[] Initial = new int[3], Delta = new int[3], Final = new int[3];
        public double PreDe, PredictedDe, PostDe, NoiseDe, Weight;
    }

    public sealed class Wb20Run {
        public string Version { get { return "2.2"; } }
        public string StopReason = "Interrotta";
        public bool Include5Pct, Accepted, Restored, PreWb20Restored, TrimApplied;
        public int ProbeReads, ProbeWrites, BaselineReads, TrimReads, Writes, Trials;
        public double ScalingExponentQ, BleedToLower, BleedToUpper, MaxReturnUvMilli, MaxReturnYPct;
        public double[] PrimaryMatrix = new double[9];
        public double InitialRmsDe, PredictedRmsDe, SelectedRmsDe;
        public int[] Wb = new int[6], Initial = new int[60], Selected = new int[60];
        public List<Wb20CombSample> CombProbes = new List<Wb20CombSample>();
        public List<Wb20KnotDiag> Knots = new List<Wb20KnotDiag>();
        public List<string> Decisions = new List<string>();
        public List<string> Warnings = new List<string>();
        internal List<Reading> BeforeMode, ActivatedAnchors;
    }

    internal sealed class Wb20CombModel {
        public double ExponentQ;
        public double ToeOffset;
        public double BleedToLower; // A[m - 1, m]: effect of control knot m on measured level m - 1
        public double BleedToUpper; // A[m + 1, m]: effect of control knot m on measured level m + 1
        public double[] P = new double[9]; // 3x3 row-major XYZ rows x RGB cols at reference s = 0.55
        public bool[] ChannelResolved = { true, true, true };
        public int ResolvedCount;

        public double ScalePhi(double s) {
            double sRef = 0.55 + ToeOffset;
            double sEff = Math.Max(0.03, s) + ToeOffset;
            return Math.Pow(sEff / sRef, ExponentQ);
        }

        // Local 3x3 Jacobian dXYZ / du_RGB at knot with baseline luminance y0 and signal s in (0,1]
        public double[] LocalJacobian(double y0, double s) {
            double k = Math.Max(1e-6, y0) * ScalePhi(s);
            var J = new double[9];
            for (int i = 0; i < 9; i++) J[i] = k * P[i];
            return J;
        }
    }

    internal static class JointWb20Math {
        public const int KnotCount = 20;
        public const int MaxStepPerPass = 7;
        const double LabThreshold = 216.0 / 24389.0;
        const double LabLinearSlope = 841.0 / 108.0;

        // Exact emitted normalized signal s in [0, 1] for 5%-step knot index k in 0..19 (accounts for 8-bit Full/Limited code quantization).
        public static double KnotSignal(Setup cfg, int knotIndex) {
            double ire = (knotIndex + 1) * 5.0;
            if (cfg == null) return ire / 100.0;
            return Science.Clamp(Patterns.Gray(cfg, ire).Codes.Map(cfg.Signal).Max, 0.01, 1.0);
        }

        // Analytical BT.1886 black-toe signal offset s_toe = b / (w - b) where b = B^(1/2.4), w = W^(1/2.4).
        // Zero for pure power-law gamma or B == 0.
        public static double ComputeToeOffset(Setup cfg) {
            if (cfg == null || cfg.Hdr || !cfg.IsBt1886) return 0.0;
            double w = cfg.EffectiveWhite;
            double b = Math.Max(0.0, cfg.EffectiveBlack);
            if (!(w > 0.0) || !(b > 0.0) || b >= w) return 0.0;
            double bw = Math.Pow(b, 1.0 / 2.4);
            double ww = Math.Pow(w, 1.0 / 2.4);
            double denom = ww - bw;
            return denom > 1e-9 ? Science.Clamp(bw / denom, 0.0, 0.15) : 0.0;
        }

        // Piecewise exact derivative of CIE Lab f(x) matching ColorScience.LabF(x) below 216/24389 (~0.008856, i.e. 10% IRE).
        public static double LabFPrime(double x) {
            if (x > LabThreshold) return (1.0 / 3.0) * Math.Pow(x, -2.0 / 3.0);
            return LabLinearSlope;
        }

        // 3x3 perceptual Jacobian D_00 * d(L*, a*, b*)/d(X, Y, Z) at xyzEval with reference white W.
        // Around neutral D65 (a* = b* = 0), CIEDE2000 weights dL* by 1/S_L(L*), da* by 1.5 (since G = 0.5 at C* = 0), and db* by 1.0,
        // so ||T_00 * dXYZ||_2 matches first-order CIEDE2000 across the entire 5%..100% luminance dynamic range.
        public static double[] PerceptualJacobianD65(V xyzEval, V xyzRef, double white) {
            double w = Math.Max(1e-6, white);
            double ax = Math.Max(0.0, xyzEval.X / (w * Science.D65.X));
            double ay = Math.Max(0.0, xyzEval.Y / w);
            double az = Math.Max(0.0, xyzEval.Z / (w * Science.D65.Z));

            double dx = LabFPrime(ax) / (w * Science.D65.X);
            double dy = LabFPrime(ay) / w;
            double dz = LabFPrime(az) / (w * Science.D65.Z);

            V labRef = Science.Lab(xyzRef, w);
            double lDiff = labRef.X - 50.0;
            double sL = 1.0 + (0.015 * lDiff * lDiff) / Math.Sqrt(20.0 + lDiff * lDiff);

            return new double[] {
                0.0,           116.0 * dy / sL,   0.0,
                750.0 * dx,   -750.0 * dy,        0.0,
                0.0,           200.0 * dy,       -200.0 * dz
            };
        }

        // Exact neutral perceptual target vector e_k from measured xyz0 to target xyzRef in D_00-scaled Lab space.
        public static double[] PerceptualResidualD65(V xyz0, V xyzRef, double white) {
            double w = Math.Max(1e-6, white);
            V lab0 = Science.Lab(xyz0, w);
            V labRef = Science.Lab(xyzRef, w);
            double lBar = 0.5 * (lab0.X + labRef.X) - 50.0;
            double sL = 1.0 + (0.015 * lBar * lBar) / Math.Sqrt(20.0 + lBar * lBar);
            return new double[] {
                (labRef.X - lab0.X) / sL,
                1.5 * (labRef.Y - lab0.Y),
                (labRef.Z - lab0.Z)
            };
        }

        static double[] Mul3x3(double[] A, double[] B) {
            var C = new double[9];
            for (int r = 0; r < 3; r++) {
                for (int c = 0; c < 3; c++) {
                    C[r * 3 + c] = A[r * 3] * B[c] + A[r * 3 + 1] * B[3 + c] + A[r * 3 + 2] * B[6 + c];
                }
            }
            return C;
        }

        // Fits (ExponentQ, PrimaryMatrix P, BleedToLower, BleedToUpper) from the 2-pass Latin-Square Comb Probe.
        // Factorizes Y_0(s_k) * phi(s_k) BEFORE computing the signed scalar projection for bleed so q != 0 (e.g. q = -1)
        // never induces artificial left/right bleed asymmetry and probe noise never induces positive norm bias.
        public static Wb20CombModel FitCombModel(Setup cfg, V[] baselineXyz, double[] baselineNoiseY,
            List<Wb20CombSample> samples) {
            var model = new Wb20CombModel { ToeOffset = ComputeToeOffset(cfg) };

            // 1) Estimate scaling exponent q from per-channel pairs (s1 < s2) normalized by Y_0(s) * step
            double qNum = 0.0, qDen = 0.0;
            for (int ch = 0; ch < 3; ch++) {
                var chSamples = samples.Where(s => s.Channel == ch && s.Resolved && s.Step != 0).OrderBy(s => s.KnotIre).ToList();
                if (chSamples.Count < 2) continue;
                var loS = chSamples.First();
                var hiS = chSamples.Last();
                if (loS.KnotIre == hiS.KnotIre) continue;
                int kLo = loS.KnotIre / 5 - 1;
                int kHi = hiS.KnotIre / 5 - 1;
                double yLo = Math.Max(1e-4, baselineXyz[kLo].Y);
                double yHi = Math.Max(1e-4, baselineXyz[kHi].Y);
                V rLo = new V(loS.CenterDX, loS.CenterDY, loS.CenterDZ) * (1.0 / (yLo * loS.Step));
                V rHi = new V(hiS.CenterDX, hiS.CenterDY, hiS.CenterDZ) * (1.0 / (yHi * hiS.Step));
                double nLo = rLo.Norm, nHi = rHi.Norm;
                double dot = rLo.X * rHi.X + rLo.Y * rHi.Y + rLo.Z * rHi.Z;
                if (!(nLo > 1e-7) || !(nHi > 1e-7) || dot <= 0.0) continue;

                double sLo = KnotSignal(cfg, kLo) + model.ToeOffset;
                double sHi = KnotSignal(cfg, kHi) + model.ToeOffset;
                double dLnS = Math.Log(sHi / sLo);
                if (Math.Abs(dLnS) < 0.1) continue;
                double qCh = Math.Log(nHi / nLo) / dLnS;
                double snrWeight = dLnS * dLnS / Math.Max(0.01, loS.CenterNoiseDe * loS.CenterNoiseDe + hiS.CenterNoiseDe * hiS.CenterNoiseDe);
                qNum += snrWeight * qCh;
                qDen += snrWeight;
            }
            model.ExponentQ = qDen > 0.0 ? Science.Clamp(qNum / qDen, -1.35, 0.35) : 0.0;

            // 2) Estimate 3x3 primary tristimulus response matrix P at s_ref = 0.55 after factoring out Y_0(s) * phi(s)
            for (int ch = 0; ch < 3; ch++) {
                var chSamples = samples.Where(s => s.Channel == ch && s.Resolved && s.Step != 0).ToList();
                double wSum = 0.0;
                V pCol = new V(0, 0, 0);
                foreach (var smp in chSamples) {
                    int k = smp.KnotIre / 5 - 1;
                    double y0 = Math.Max(1e-4, baselineXyz[k].Y);
                    double phi = model.ScalePhi(KnotSignal(cfg, k));
                    V vCenter = new V(smp.CenterDX, smp.CenterDY, smp.CenterDZ) * (1.0 / (y0 * phi * smp.Step));
                    double w = 1.0 / Math.Max(0.005, smp.CenterNoiseDe * smp.CenterNoiseDe);
                    pCol = pCol + vCenter * w;
                    wSum += w;
                    model.ResolvedCount++;
                }
                if (wSum > 0.0) {
                    pCol = pCol * (1.0 / wSum);
                    model.ChannelResolved[ch] = true;
                    model.P[0 * 3 + ch] = pCol.X;
                    model.P[1 * 3 + ch] = pCol.Y;
                    model.P[2 * 3 + ch] = pCol.Z;
                } else {
                    model.ChannelResolved[ch] = false;
                    model.P[0 * 3 + ch] = 0.0;
                    model.P[1 * 3 + ch] = 0.0;
                    model.P[2 * 3 + ch] = 0.0;
                }
            }

            // 3) Estimate neighbor bleed betaToLower (A[m-1, m]) and betaToUpper (A[m+1, m])
            //    using scale-factored vectors v_k = dXYZ_k / (Y_0(s_k) * phi(s_k) * step) and signed inner-product projection!
            double bLowNum = 0.0, bLowDen = 0.0;
            double bUpNum = 0.0, bUpDen = 0.0;
            foreach (var smp in samples) {
                if (!smp.Resolved || smp.Step == 0) continue;
                int m = smp.KnotIre / 5 - 1;
                double yM = Math.Max(1e-4, baselineXyz[m].Y);
                double phiM = model.ScalePhi(KnotSignal(cfg, m));
                V vM = new V(smp.CenterDX, smp.CenterDY, smp.CenterDZ) * (1.0 / (yM * phiM * smp.Step));
                double norm2 = vM.X * vM.X + vM.Y * vM.Y + vM.Z * vM.Z;
                if (!(norm2 > 1e-10)) continue;

                if (m - 1 >= 0 && baselineXyz[m - 1].Y > 1e-4) {
                    double yLo = baselineXyz[m - 1].Y;
                    double phiLo = model.ScalePhi(KnotSignal(cfg, m - 1));
                    V vLo = new V(smp.LowerDX, smp.LowerDY, smp.LowerDZ) * (1.0 / (yLo * phiLo * smp.Step));
                    double projLo = (vLo.X * vM.X + vLo.Y * vM.Y + vLo.Z * vM.Z) / norm2;
                    double sigRel = baselineNoiseY != null && m - 1 < baselineNoiseY.Length
                        ? Math.Max(0.001, baselineNoiseY[m - 1] / yLo) : 0.005;
                    double wLo = norm2 / (sigRel * sigRel);
                    bLowNum += wLo * projLo;
                    bLowDen += wLo;
                }
                if (m + 1 < KnotCount && baselineXyz[m + 1].Y > 1e-4) {
                    double yUp = baselineXyz[m + 1].Y;
                    double phiUp = model.ScalePhi(KnotSignal(cfg, m + 1));
                    V vUp = new V(smp.UpperDX, smp.UpperDY, smp.UpperDZ) * (1.0 / (yUp * phiUp * smp.Step));
                    double projUp = (vUp.X * vM.X + vUp.Y * vM.Y + vUp.Z * vM.Z) / norm2;
                    double sigRel = baselineNoiseY != null && m + 1 < baselineNoiseY.Length
                        ? Math.Max(0.001, baselineNoiseY[m + 1] / yUp) : 0.005;
                    double wUp = norm2 / (sigRel * sigRel);
                    bUpNum += wUp * projUp;
                    bUpDen += wUp;
                }
            }
            model.BleedToLower = bLowDen > 0.0 ? Science.Clamp(bLowNum / bLowDen, 0.0, 0.5) : 0.0;
            model.BleedToUpper = bUpDen > 0.0 ? Science.Clamp(bUpNum / bUpDen, 0.0, 0.5) : 0.0;
            return model;
        }

        // Dense linear system solver with partial pivoting (n <= 60, executes in < 0.15 ms)
        internal static double[] SolveDenseLinear(double[,] A, double[] b, int n) {
            if (n <= 0) return new double[0];
            var M = new double[n, n + 1];
            for (int i = 0; i < n; i++) {
                for (int j = 0; j < n; j++) M[i, j] = A[i, j];
                M[i, n] = b[i];
            }
            for (int i = 0; i < n; i++) {
                int piv = i;
                double maxAbs = Math.Abs(M[i, i]);
                for (int r = i + 1; r < n; r++) {
                    double v = Math.Abs(M[r, i]);
                    if (v > maxAbs) { maxAbs = v; piv = r; }
                }
                if (maxAbs < 1e-13) continue;
                if (piv != i) {
                    for (int c = i; c <= n; c++) {
                        double tmp = M[i, c]; M[i, c] = M[piv, c]; M[piv, c] = tmp;
                    }
                }
                double diag = M[i, i];
                for (int r = i + 1; r < n; r++) {
                    double f = M[r, i] / diag;
                    if (f == 0.0) continue;
                    for (int c = i; c <= n; c++) M[r, c] -= f * M[i, c];
                }
            }
            var x = new double[n];
            for (int i = n - 1; i >= 0; i--) {
                if (Math.Abs(M[i, i]) < 1e-13) { x[i] = 0.0; continue; }
                double s = M[i, n];
                for (int c = i + 1; c < n; c++) s -= M[i, c] * x[c];
                x[i] = s / M[i, i];
            }
            return x;
        }

        // Pure chromatic CIEDE2000 at 100% IRE normalized to target luminance (invariant to prior WB2 passive attenuation).
        public static double ChromaDeAtWhite(Setup cfg, V xyz, V target100) {
            if (cfg == null || !(xyz.Y > 1e-4) || !(target100.Y > 1e-4)) return double.NaN;
            return cfg.Delta(xyz * (target100.Y / xyz.Y), target100);
        }

        // Solves the Active-Set Banded Tikhonov WB20 inverse problem:
        //   min_{du_F}  sum_{i in MeasuredRows} w_i || M_i (A * du)_i - e_i ||_2^2
        //             + lambda1 * ||du||_2^2
        //             + lambda2 * sum_{k=kMin+1..18} ||(u0 + du)_{k+1} - 2(u0 + du)_k + (u0 + du)_{k-1}||_2^2
        //             + lambdaB * (||(u0 + du)_{kMin+1} - (u0 + du)_{kMin}||_2^2 + ||(u0 + du)_{19} - (u0 + du)_{18}||_2^2)
        // followed by trust-box projection and exact discrete integer coordinate polishing over {floor, ceil}.
        // When freeKnot[19] (100% IRE) is enabled, enforces a strictly passive anti-clipping upper box (<= max(0, u0))
        // and exact 3D discrete search subject to |dY_100_pred| <= maxWhiteShiftPct to protect Stage-5 PureEotf <= 1.50 pp.
        public static int[] SolveTikhonov(
            Setup cfg,
            Wb20CombModel model,
            V[] baselineXyz,
            V[] targetXyz,
            double[] noiseDe,
            bool[] measuredRow,
            bool[] freeKnot,
            int[] u0Flat,
            int[] minBoundFlat,
            int[] maxBoundFlat,
            int maxStepPerPass,
            out double[] wienerWeights,
            out V[] predictedXyz,
            double refWhiteY = 0.0,
            double maxWhiteShiftPct = 1.35,
            double minWhiteVsEffectivePct = -9.6) {

            wienerWeights = new double[KnotCount];
            predictedXyz = new V[KnotCount];
            for (int i = 0; i < KnotCount; i++) predictedXyz[i] = baselineXyz[i];

            bool whiteKnotFree = freeKnot[KnotCount - 1] && measuredRow[KnotCount - 1];
            var freeMap = new int[KnotCount * 3];
            var freeList = new List<int>();
            for (int idx = 0; idx < KnotCount * 3; idx++) {
                int k = idx / 3;
                if (freeKnot[k] && minBoundFlat[idx] < maxBoundFlat[idx]) {
                    freeMap[idx] = freeList.Count;
                    freeList.Add(idx);
                } else {
                    freeMap[idx] = -1;
                }
            }
            if (freeList.Count == 0) return new int[KnotCount * 3];

            // Precompute 3x3 perceptual system matrices M_i = T_00,mid,i * J_i and perceptual target vectors e_i
            var M = new double[KnotCount][];
            var Jxyz = new double[KnotCount][];
            var eVec = new double[KnotCount][];
            const double tau0 = 0.45;
            double white = cfg.EffectiveWhite;

            for (int i = 0; i < KnotCount; i++) {
                double s = KnotSignal(cfg, i);
                double y0 = measuredRow[i] && baselineXyz[i].Y > 1e-5 ? baselineXyz[i].Y : Math.Max(1e-4, targetXyz[i].Y);
                Jxyz[i] = model.LocalJacobian(y0, s);
                if (!measuredRow[i]) continue;
                V rowTarget = (i == KnotCount - 1 && whiteKnotFree && baselineXyz[i].Y > 1e-4 && targetXyz[i].Y > 1e-4)
                    ? targetXyz[i] * (baselineXyz[i].Y / targetXyz[i].Y)
                    : targetXyz[i];
                V mid = (baselineXyz[i] + rowTarget) * 0.5;
                double[] T00 = PerceptualJacobianD65(mid, rowTarget, white);
                M[i] = Mul3x3(T00, Jxyz[i]);
                eVec[i] = PerceptualResidualD65(baselineXyz[i], rowTarget, white);
                double sig = noiseDe != null && i < noiseDe.Length ? Math.Max(0.0, noiseDe[i]) : 0.05;
                double ratio = sig / tau0;
                // Give 100% anchor row strong protection so 95% bleed never shifts W_100 beyond gate
                double rowBoost = (i == KnotCount - 1) ? 2.5 : 1.0;
                wienerWeights[i] = rowBoost / (1.0 + ratio * ratio);
            }

            // Reference perceptual sensitivity squared gBar^2 at 55% IRE (knot 10) for tick-scale-invariant regularization
            double[] T55 = PerceptualJacobianD65(targetXyz[10], targetXyz[10], white);
            double[] M55 = Mul3x3(T55, model.LocalJacobian(Math.Max(1e-3, targetXyz[10].Y), KnotSignal(cfg, 10)));
            double g2Sum = 0.0;
            for (int idx = 0; idx < 9; idx++) g2Sum += M55[idx] * M55[idx];
            double gBar2 = Math.Max(1e-4, g2Sum / 3.0);

            double lambda1 = 0.012 * gBar2;
            double lambda2 = 0.065 * gBar2;
            double lambdaB = 0.035 * gBar2;

            // Banded matrix A[i, j] = contribution of control knot j to measured level i:
            // A[i, i] = 1.0; A[i, i - 1] = model.BleedToUpper (knot i-1 bleeding up onto i);
            // A[i, i + 1] = model.BleedToLower (knot i+1 bleeding down onto i).
            int nFree = freeList.Count;
            var H = new double[nFree, nFree];
            var rhs = new double[nFree];

            // Helper accumulating single scalar quadratic term: w * (c0 + sum_m coeff_m * x_{var_m})^2
            Action<double, double, int[], double[], int> addScalarTerm = (w, c0, vars, coeffs, count) => {
                if (w <= 0.0) return;
                for (int a = 0; a < count; a++) {
                    int fa = vars[a];
                    if (fa < 0) continue;
                    double ca = coeffs[a];
                    rhs[fa] -= w * ca * c0;
                    for (int b = 0; b < count; b++) {
                        int fb = vars[b];
                        if (fb < 0) continue;
                        H[fa, fb] += w * ca * coeffs[b];
                    }
                }
            };

            // 1) Data fidelity terms across ALL measured rows (including locked neighbors and 100% anchor row!)
            var dVars = new int[9];
            var dCoeffs = new double[9];
            for (int i = 0; i < KnotCount; i++) {
                if (!measuredRow[i]) continue;
                double w = wienerWeights[i];
                int[] neighborKnots = new int[3];
                double[] neighborAlpha = new double[3];
                int nK = 0;
                neighborKnots[nK] = i; neighborAlpha[nK++] = 1.0;
                if (i - 1 >= 0 && model.BleedToUpper > 0.0) {
                    neighborKnots[nK] = i - 1; neighborAlpha[nK++] = model.BleedToUpper;
                }
                if (i + 1 < KnotCount && model.BleedToLower > 0.0) {
                    neighborKnots[nK] = i + 1; neighborAlpha[nK++] = model.BleedToLower;
                }

                for (int pRow = 0; pRow < 3; pRow++) {
                    int cnt = 0;
                    for (int nk = 0; nk < nK; nk++) {
                        int k = neighborKnots[nk];
                        double a = neighborAlpha[nk];
                        for (int ch = 0; ch < 3; ch++) {
                            int fIdx = freeMap[k * 3 + ch];
                            if (fIdx < 0) continue;
                            double mc = a * M[i][pRow * 3 + ch];
                            if (Math.Abs(mc) < 1e-15) continue;
                            dVars[cnt] = fIdx;
                            dCoeffs[cnt] = mc;
                            cnt++;
                        }
                    }
                    // When 100% peak knot is unlocked, keep full 2.5x weight on chroma (a*, b*)
                    // and soften L* to 0.40x (1.0x nominal) so passive G/B correction isn't choked while still respecting white cap.
                    double rowWeight = (i == KnotCount - 1 && whiteKnotFree && pRow == 0) ? (w * 0.40) : w;
                    if (cnt > 0) addScalarTerm(rowWeight, -eVec[i][pRow], dVars, dCoeffs, cnt);
                }
            }

            // 2) Ridge damping lambda1 * ||du||^2 on free variables
            for (int f = 0; f < nFree; f++) H[f, f] += lambda1;

            // Find lowest active/measured knot kMin for smoothness domain [kMin .. 19]
            int kMin = 0;
            while (kMin < KnotCount - 2 && !measuredRow[kMin] && !freeKnot[kMin]) kMin++;

            // 3) Second-difference Tikhonov smoothing on TOTAL curve u = u0 + du across k = kMin+1 .. 18
            //    Includes exact RHS shift for u0 != 0 via c0 = u0_{k+1} - 2*u0_k + u0_{k-1}!
            var sVars = new int[3];
            var sCoeffs = new double[] { 1.0, -2.0, 1.0 };
            for (int k = kMin + 1; k <= KnotCount - 2; k++) {
                for (int ch = 0; ch < 3; ch++) {
                    double c0 = u0Flat[(k - 1) * 3 + ch] - 2.0 * u0Flat[k * 3 + ch] + u0Flat[(k + 1) * 3 + ch];
                    sVars[0] = freeMap[(k - 1) * 3 + ch];
                    sVars[1] = freeMap[k * 3 + ch];
                    sVars[2] = freeMap[(k + 1) * 3 + ch];
                    addScalarTerm(lambda2, c0, sVars, sCoeffs, 3);
                }
            }

            // 4) Boundary first-difference damping at kMin <-> kMin+1 and 95% (18) <-> 100% (19)
            var bVars = new int[2];
            var bCoeffs = new double[] { 1.0, -1.0 };
            int[] bPairs = { kMin, Math.Min(KnotCount - 2, kMin + 1), KnotCount - 2, KnotCount - 1 };
            for (int bp = 0; bp < 4; bp += 2) {
                int ka = bPairs[bp], kb = bPairs[bp + 1];
                if (ka == kb) continue;
                for (int ch = 0; ch < 3; ch++) {
                    double c0 = u0Flat[kb * 3 + ch] - u0Flat[ka * 3 + ch];
                    bVars[0] = freeMap[kb * 3 + ch];
                    bVars[1] = freeMap[ka * 3 + ch];
                    addScalarTerm(lambdaB, c0, bVars, bCoeffs, 2);
                }
            }

            double[] xCont = SolveDenseLinear(H, rhs, nFree);

            // 5) Project into per-pass trust-region box and perform exact discrete integer coordinate polishing
            var loBox = new int[nFree];
            var hiBox = new int[nFree];
            var xInt = new int[nFree];
            int stepCap = Math.Max(1, maxStepPerPass);
            for (int f = 0; f < nFree; f++) {
                int flatIdx = freeList[f];
                int k = flatIdx / 3;
                int ch = flatIdx % 3;
                int u0 = u0Flat[flatIdx];
                bool chResolved = model.ChannelResolved == null || ch >= model.ChannelResolved.Length || model.ChannelResolved[ch];
                if (!chResolved) {
                    loBox[f] = 0;
                    hiBox[f] = 0;
                } else if (k == KnotCount - 1) {
                    // Strictly passive anti-clipping box on 100% IRE: never push above max(0, u0),
                    // and also respect per-pass stepCap (e.g. Trim stepCap = 3 when backing off negative u0).
                    int whiteCap = Math.Min(stepCap, 6);
                    loBox[f] = Math.Max(minBoundFlat[flatIdx] - u0, -whiteCap);
                    hiBox[f] = Math.Min(Math.Min(maxBoundFlat[flatIdx] - u0, whiteCap), Math.Max(0, u0) - u0);
                    if (hiBox[f] < loBox[f]) hiBox[f] = loBox[f];
                } else {
                    loBox[f] = Math.Max(minBoundFlat[flatIdx] - u0, -stepCap);
                    hiBox[f] = Math.Min(maxBoundFlat[flatIdx] - u0, stepCap);
                }
                double clamped = Science.Clamp(xCont[f], loBox[f], hiBox[f]);
                xCont[f] = clamped;
                xInt[f] = (int)Math.Round(clamped, MidpointRounding.AwayFromZero);
                if (xInt[f] < loBox[f]) xInt[f] = loBox[f];
                if (xInt[f] > hiBox[f]) xInt[f] = hiBox[f];
            }

            double anchorW100 = refWhiteY > 1e-4 ? refWhiteY : baselineXyz[KnotCount - 1].Y;
            bool guardWhite100 = measuredRow[KnotCount - 1] && anchorW100 > 1e-4 &&
                (whiteKnotFree || (model.BleedToUpper > 0.0 && freeKnot[18]));
            Func<int[], double> whiteViolation = vec => {
                if (!guardWhite100) return 0.0;
                double effR = 0.0, effG = 0.0, effB = 0.0;
                int f19r = freeMap[19 * 3 + 0], f19g = freeMap[19 * 3 + 1], f19b = freeMap[19 * 3 + 2];
                if (f19r >= 0) effR += vec[f19r];
                if (f19g >= 0) effG += vec[f19g];
                if (f19b >= 0) effB += vec[f19b];
                if (model.BleedToUpper > 0.0) {
                    int f18r = freeMap[18 * 3 + 0], f18g = freeMap[18 * 3 + 1], f18b = freeMap[18 * 3 + 2];
                    if (f18r >= 0) effR += model.BleedToUpper * vec[f18r];
                    if (f18g >= 0) effG += model.BleedToUpper * vec[f18g];
                    if (f18b >= 0) effB += model.BleedToUpper * vec[f18b];
                }
                double[] j19 = Jxyz[19];
                double yPred19 = baselineXyz[19].Y + j19[3] * effR + j19[4] * effG + j19[5] * effB;
                double pctRef = 100.0 * (yPred19 / anchorW100 - 1.0);
                double pctW0 = 100.0 * (yPred19 / Math.Max(1e-4, white) - 1.0);
                double vRef = Math.Max(0.0, Math.Abs(pctRef) - maxWhiteShiftPct);
                double vLow = Math.Max(0.0, minWhiteVsEffectivePct - pctW0);
                double vHi = Math.Max(0.0, pctW0 - 4.2);
                return vRef + vLow + vHi;
            };

            // If continuous rounded projection exceeds |dY_100_pred| guard, back off knot-19 channels
            // by minimum quadratic-cost penalty per unit white recovery (naturally trims G before B!).
            if (guardWhite100) {
                for (int guardIter = 0; guardIter < 30; guardIter++) {
                    double curViol = whiteViolation(xInt);
                    if (curViol <= 1e-9) break;
                    int bestF = -1, bestVal = 0;
                    double bestRatio = double.PositiveInfinity;
                    for (int f = 0; f < nFree; f++) {
                        int k = freeList[f] / 3;
                        if (k < 18 || xInt[f] == 0) continue;
                        // Prioritize knot 19 before touching knot 18
                        int cand = xInt[f] - Math.Sign(xInt[f]);
                        if (cand < loBox[f] || cand > hiBox[f]) continue;
                        int saved = xInt[f];
                        xInt[f] = cand;
                        double nextViol = whiteViolation(xInt);
                        xInt[f] = saved;
                        double gain = curViol - nextViol;
                        if (gain <= 1e-9) continue;
                        double gradHalf = -rhs[f];
                        for (int g = 0; g < nFree; g++) gradHalf += H[f, g] * xInt[g];
                        double d = cand - saved;
                        double dCost = Math.Max(0.0, H[f, f] * d * d + 2.0 * gradHalf * d);
                        double ratio = (dCost + 1e-6) / gain + (k == 18 ? 1e4 : 0.0);
                        if (ratio < bestRatio) {
                            bestRatio = ratio;
                            bestF = f;
                            bestVal = cand;
                        }
                    }
                    if (bestF < 0) break;
                    xInt[bestF] = bestVal;
                }
            }

            // Exact quadratic variation for 1-variable discrete coordinate polish:
            // J(x + d*e_f) - J(x) = H[f,f]*d^2 + 2*(sum_g H[f,g]*x[g] - rhs[f])*d
            for (int sweep = 0; sweep < 3; sweep++) {
                bool changed = false;
                for (int f = 0; f < nFree; f++) {
                    double hff = H[f, f];
                    if (hff <= 1e-15) continue;
                    int k = freeList[f] / 3;
                    int floorC = Math.Max(loBox[f], (int)Math.Floor(xCont[f]));
                    int ceilC = Math.Min(hiBox[f], (int)Math.Ceiling(xCont[f]));
                    int minusC = Math.Max(loBox[f], xInt[f] - 1);
                    int plusC = Math.Min(hiBox[f], xInt[f] + 1);
                    int[] cands = { floorC, ceilC, minusC, plusC, 0 };

                    double gradHalf = -rhs[f];
                    for (int g = 0; g < nFree; g++) gradHalf += H[f, g] * xInt[g];

                    int cur = xInt[f];
                    double curViol = (guardWhite100 && k >= 18) ? whiteViolation(xInt) : 0.0;
                    int bestVal = cur;
                    double bestDeltaCost = 0.0;
                    for (int ci = 0; ci < cands.Length; ci++) {
                        int cand = cands[ci];
                        if (cand < loBox[f] || cand > hiBox[f] || cand == cur) continue;
                        if (guardWhite100 && k >= 18) {
                            xInt[f] = cand;
                            double candViol = whiteViolation(xInt);
                            xInt[f] = cur;
                            if (curViol <= 1e-9 ? candViol > 1e-9 : candViol > curViol + 1e-9) continue;
                        }
                        double d = cand - cur;
                        double dCost = hff * d * d + 2.0 * gradHalf * d;
                        if (dCost < bestDeltaCost - 1e-11) {
                            bestDeltaCost = dCost;
                            bestVal = cand;
                        }
                    }
                    if (bestVal != cur) {
                        xInt[f] = bestVal;
                        changed = true;
                    }
                }
                if (!changed) break;
            }

            // Exact 3D exhaustive discrete optimization on knot 19 (<= 7^3 = 343 points, < 0.01 ms)
            // conditioned on knots 0..18, strictly under the passive box and |dY_100_pred| feasibility guard.
            if (whiteKnotFree) {
                int fR = freeMap[19 * 3 + 0], fG = freeMap[19 * 3 + 1], fB = freeMap[19 * 3 + 2];
                int loR = fR >= 0 ? loBox[fR] : 0, hiR = fR >= 0 ? hiBox[fR] : 0;
                int loG = fG >= 0 ? loBox[fG] : 0, hiG = fG >= 0 ? hiBox[fG] : 0;
                int loB = fB >= 0 ? loBox[fB] : 0, hiB = fB >= 0 ? hiBox[fB] : 0;
                int[] k19Idx = new[] { fR, fG, fB }.Where(idx => idx >= 0).ToArray();
                if (k19Idx.Length > 0) {
                    var lin19 = new double[3];
                    for (int a = 0; a < 3; a++) {
                        int fa = a == 0 ? fR : a == 1 ? fG : fB;
                        if (fa < 0) continue;
                        double l = -rhs[fa];
                        for (int g = 0; g < nFree; g++) {
                            if (g == fR || g == fG || g == fB) continue;
                            l += H[fa, g] * xInt[g];
                        }
                        lin19[a] = l;
                    }
                    double bestCost19 = double.PositiveInfinity;
                    int bestR = fR >= 0 ? xInt[fR] : 0, bestG = fG >= 0 ? xInt[fG] : 0, bestB = fB >= 0 ? xInt[fB] : 0;
                    for (int r = loR; r <= hiR; r++) {
                        if (fR >= 0) xInt[fR] = r;
                        for (int g = loG; g <= hiG; g++) {
                            if (fG >= 0) xInt[fG] = g;
                            for (int b = loB; b <= hiB; b++) {
                                if (fB >= 0) xInt[fB] = b;
                                if (whiteViolation(xInt) > 1e-9) continue;
                                double[] v3 = { r, g, b };
                                double cost = 0.0;
                                for (int a = 0; a < 3; a++) {
                                    int fa = a == 0 ? fR : a == 1 ? fG : fB;
                                    if (fa < 0) continue;
                                    cost += 2.0 * lin19[a] * v3[a];
                                    for (int c = 0; c < 3; c++) {
                                        int fc = c == 0 ? fR : c == 1 ? fG : fB;
                                        if (fc < 0) continue;
                                        cost += H[fa, fc] * v3[a] * v3[c];
                                    }
                                }
                                if (cost < bestCost19 - 1e-11) {
                                    bestCost19 = cost;
                                    bestR = r; bestG = g; bestB = b;
                                }
                            }
                        }
                    }
                    if (fR >= 0) xInt[fR] = bestR;
                    if (fG >= 0) xInt[fG] = bestG;
                    if (fB >= 0) xInt[fB] = bestB;

                    // Final guarded 1-pass polish on knot 18 (95%) to match bleed of exact optimal knot 19
                    for (int ch = 0; ch < 3; ch++) {
                        int f = freeMap[18 * 3 + ch];
                        if (f < 0 || H[f, f] <= 1e-15) continue;
                        double gradHalf = -rhs[f];
                        for (int g = 0; g < nFree; g++) gradHalf += H[f, g] * xInt[g];
                        int cur = xInt[f];
                        int bestVal = cur;
                        double bestD = 0.0;
                        foreach (int cand in new[] { cur - 1, cur + 1 }) {
                            if (cand < loBox[f] || cand > hiBox[f]) continue;
                            xInt[f] = cand;
                            bool ok = whiteViolation(xInt) <= 1e-9;
                            xInt[f] = cur;
                            if (!ok) continue;
                            double d = cand - cur;
                            double dc = H[f, f] * d * d + 2.0 * gradHalf * d;
                            if (dc < bestD - 1e-11) { bestD = dc; bestVal = cand; }
                        }
                        xInt[f] = bestVal;
                    }
                }
            }

            var duFlat = new int[KnotCount * 3];
            for (int f = 0; f < nFree; f++) duFlat[freeList[f]] = xInt[f];

            // Compute predicted XYZ at all 20 levels under banded coupling A * du
            for (int i = 0; i < KnotCount; i++) {
                double effR = duFlat[i * 3 + 0];
                double effG = duFlat[i * 3 + 1];
                double effB = duFlat[i * 3 + 2];
                if (i - 1 >= 0) {
                    effR += model.BleedToUpper * duFlat[(i - 1) * 3 + 0];
                    effG += model.BleedToUpper * duFlat[(i - 1) * 3 + 1];
                    effB += model.BleedToUpper * duFlat[(i - 1) * 3 + 2];
                }
                if (i + 1 < KnotCount) {
                    effR += model.BleedToLower * duFlat[(i + 1) * 3 + 0];
                    effG += model.BleedToLower * duFlat[(i + 1) * 3 + 1];
                    effB += model.BleedToLower * duFlat[(i + 1) * 3 + 2];
                }
                double[] Ji = Jxyz[i];
                predictedXyz[i] = baselineXyz[i] + new V(
                    Ji[0] * effR + Ji[1] * effG + Ji[2] * effB,
                    Ji[3] * effR + Ji[4] * effG + Ji[5] * effB,
                    Ji[6] * effR + Ji[7] * effG + Ji[8] * effB);
            }
            return duFlat;
        }
    }

    public partial class Engine {
        public Wb20Run LastWb20 { get; private set; }

        void Wb20Note(string text) {
            LastWb20.Decisions.Add(text);
            if (Log != null) Log("ADIO " + LastWb20.Version + " · WB20 · " + text);
            if (Explain != null) Explain(text);
        }

        void Wb20Warn(string text) {
            LastWb20.Warnings.Add(text);
            if (Log != null) Log("ADIO " + LastWb20.Version + " · WB20 avviso · " + text);
        }

        void Wb20Ready(Transaction tx) {
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            VerifySignalBetweenStages("WB20 ADIO " + LastWb20.Version);
            AssertLutClean("WB20 ADIO " + LastWb20.Version);
            tx.VerifyCurrent();
        }

        void Wb20Standby() {
            if (OnEnterTvIoStandby != null) OnEnterTvIoStandby();
        }

        void Wb20WriteNode(Transaction tx, int[] state, int node, int? targetR, int? targetG, int? targetB) {
            int?[] req = { targetR, targetG, targetB };
            bool any = false;
            for (int ch = 0; ch < 3; ch++) {
                if (req[ch].HasValue && state[26 + node * 3 + ch] != req[ch].Value) any = true;
            }
            if (!any) return;
            Wb20Ready(tx);
            int wrote = tx.SetWb20Node(node, targetR, targetG, targetB);
            LastWb20.Writes += wrote;
            for (int ch = 0; ch < 3; ch++) {
                if (req[ch].HasValue) state[26 + node * 3 + ch] = req[ch].Value;
            }
        }

        void Wb20Write(Transaction tx, int[] state, int wb20Offset, int value) {
            int node = wb20Offset / 3;
            int ch = wb20Offset % 3;
            Wb20WriteNode(tx, state, node,
                ch == 0 ? (int?)value : null,
                ch == 1 ? (int?)value : null,
                ch == 2 ? (int?)value : null);
        }

        List<Reading> Wb20Read(Transaction tx, List<Patch> patches, string phase, bool offCenterProbe = false) {
            Wb20Ready(tx);
            var rows = new List<Reading>(patches.Count);
            TotalPatchCount = patches.Count;
            for (int i = 0; i < patches.Count; i++) {
                CurrentPatchIndex = i + 1;
                var r = SampleCore(patches[i], "WB20 " + phase, true, false, true, false, offCenterProbe);
                if (!r.IsAutoCalValid || !(r.XYZ.Y > 0) || !Reading.ValidXYZ(r.XYZ))
                    throw new InvalidDataException("WB20 · misura XYZ non valida su " + patches[i].Name);
                rows.Add(r);
            }
            tx.VerifyCurrent();
            return rows;
        }

        // Non-fatal acquisition for extreme low-light WB20 knots (5%..10% IRE): locks uncertain dark knots with a warning instead of aborting!
        Reading TryWb20ReadDarkKnot(Transaction tx, Patch patch, string phase) {
            Wb20Ready(tx);
            TotalPatchCount = 1;
            CurrentPatchIndex = 1;
            var r = SampleCore(patch, "WB20 " + phase, false, false, true, false, false);
            tx.VerifyCurrent();
            return r;
        }

        static bool SameWb20Context(int[] a, int[] b) {
            return a.Length == b.Length && !a.Where((v, k) => k < 26 && v != b[k]).Any();
        }

        static bool Wb20AnchorsMatch(List<Reading> expected, List<Reading> now) {
            if (expected == null || now == null || expected.Count != now.Count) return false;
            for (int i = 0; i < expected.Count; i++) {
                double uvMilli = (now[i].UV - expected[i].UV).Norm * 1000.0;
                double yRel = Math.Abs(now[i].XYZ.Y / Math.Max(1e-4, expected[i].XYZ.Y) - 1.0);
                if (uvMilli > 1.25 || yRel > 0.022) return false;
            }
            return true;
        }

        // Differential pre-WB20 partial rollback: rewrites ONLY modified intervals in ascending order,
        // restores WB20P.Interval & WB20PointMode via tx.EndWb20(), and reconfirms BeforeMode on {30, 80, 100}%.
        internal void RestorePreWb20(Transaction tx, int[] state, string reason) {
            Wb20Standby();
            var run = LastWb20;
            for (int node = 0; node < JointWb20Math.KnotCount; node++) {
                int baseOff = node * 3;
                int? tR = state[26 + baseOff] != run.Initial[baseOff] ? (int?)run.Initial[baseOff] : null;
                int? tG = state[26 + baseOff + 1] != run.Initial[baseOff + 1] ? (int?)run.Initial[baseOff + 1] : null;
                int? tB = state[26 + baseOff + 2] != run.Initial[baseOff + 2] ? (int?)run.Initial[baseOff + 2] : null;
                if (tR.HasValue || tG.HasValue || tB.HasValue) {
                    Wb20WriteNode(tx, state, node, tR, tG, tB);
                }
            }
            tx.EndWb20();
            var anchors = run.BeforeMode.Select(r => r.P).ToList();
            var check = Wb20Read(tx, anchors, "ripristino pre-WB20");
            if (!Wb20AnchorsMatch(run.BeforeMode, check) ||
                check.Where((r, i) => C.Delta(r.XYZ, run.BeforeMode[i].XYZ) >
                    Math.Max(0.45, 2.5 * Math.Max(r.Noise, run.BeforeMode[i].Noise))).Any()) {
                throw new InvalidOperationException("Stato pre-WB20 non riconfermato sui livelli di ancoraggio.");
            }
            run.Selected = (int[])run.Initial.Clone();
            run.SelectedRmsDe = run.InitialRmsDe;
            run.PreWb20Restored = true;
            run.Accepted = false;
            run.StopReason = reason;
            Wb20Note(reason + " · recuperato e riconfermato lo stato precedente al WB20");
        }

        void RunJointWb20(IControls tv, Transaction tx, CalibrationOptions opts, int[] state, int stage, int stages, int limit) {
            if (state.Length < 86)
                throw new InvalidOperationException("WB20 ADIO 2.2 richiede Multipoint attivo (86 controlli).");

            int startTrials = Trials;
            var run = LastWb20 = new Wb20Run {
                Include5Pct = opts.Wb20Include5Pct,
                Wb = state.Take(6).ToArray()
            };

            EmitProgress("WB20 ADIO 2.2", "Controllo ancoraggi pre-attivazione 30/80/100%", stage, stages, Before);
            if (opts.Wb20Include5Pct) {
                string spyderWarn = MeterGuidance.Wb20Node5PctWarning(C.Meter);
                if (!string.IsNullOrEmpty(spyderWarn)) Wb20Warn(spyderWarn);
            }

            // 1) Measure {30, 80, 100}% BEFORE enabling WB20PointMode = On
            var anchorLevels = new[] { 30, 80, 100 };
            var anchorPatches = anchorLevels.Select(l => Patterns.Gray(C, l)).ToList();
            run.BeforeMode = Wb20Read(tx, anchorPatches, "prima della modalità WB20");

            Wb20Ready(tx);
            Wb20Standby();
            tx.PrepareStage(true, false);
            var snapshot = tv.Snapshot();
            if (snapshot.Length != state.Length || !SameWb20Context(snapshot, state))
                throw new InvalidOperationException("Registri esterni al WB20 cambiati durante l'attivazione.");
            Array.Copy(snapshot, state, state.Length);
            run.Initial = state.Skip(26).Take(60).ToArray();
            run.Selected = (int[])run.Initial.Clone();

            // 2) Measure {30, 80, 100}% immediately AFTER WB20PointMode = On
            run.ActivatedAnchors = Wb20Read(tx, anchorPatches, "attivazione");
            bool initialAllZero = run.Initial.All(v => v == 0);
            if (initialAllZero && !Wb20AnchorsMatch(run.BeforeMode, run.ActivatedAnchors)) {
                RestorePreWb20(tx, state, "Attivazione WB20 a zero altera la scala neutra");
                run.Trials = Trials - startTrials;
                return;
            }

            // 3) Acquire 20-point baseline (reusing 30%, 80%, 100% from ActivatedAnchors at zero extra read cost!)
            var knotPatches = new Patch[JointWb20Math.KnotCount];
            var baseReadings = new Reading[JointWb20Math.KnotCount];
            var baseXyz = new V[JointWb20Math.KnotCount];
            var targetXyz = new V[JointWb20Math.KnotCount];
            var noiseDe = new double[JointWb20Math.KnotCount];
            var noiseY = new double[JointWb20Math.KnotCount];
            var measuredRow = new bool[JointWb20Math.KnotCount];
            var freeKnot = new bool[JointWb20Math.KnotCount];
            var lockReasons = new string[JointWb20Math.KnotCount];

            for (int k = 0; k < JointWb20Math.KnotCount; k++) {
                int ire = (k + 1) * 5;
                knotPatches[k] = Patterns.Gray(C, ire);
                targetXyz[k] = knotPatches[k].Target;
                lockReasons[k] = "";
            }

            // Reuse {30%, 80%, 100%} -> k = 5, 15, 19
            int[] reusedKnots = { 5, 15, 19 };
            for (int ai = 0; ai < 3; ai++) {
                int rk = reusedKnots[ai];
                Reading ar = run.ActivatedAnchors[ai];
                baseReadings[rk] = ar;
                baseXyz[rk] = ar.XYZ;
                noiseDe[rk] = ar.Noise;
                noiseY[rk] = ar.Sigma;
                measuredRow[rk] = true;
            }
            double preChroma100 = JointWb20Math.ChromaDeAtWhite(C, baseXyz[19], targetXyz[19]);
            if (double.IsNaN(preChroma100) || preChroma100 <= Math.Max(0.45, 2.0 * noiseDe[19])) {
                lockReasons[19] = "Picco 100% già in target";
                freeKnot[19] = false;
            } else {
                lockReasons[19] = "";
                freeKnot[19] = true;
            }
            V target19 = (baseXyz[19].Y > 1e-4 && targetXyz[19].Y > 1e-4)
                ? targetXyz[19] * (baseXyz[19].Y / targetXyz[19].Y)
                : targetXyz[19];
            Func<int, V, double> knotEvalDe = (k, xyz) =>
                (k == 19 && freeKnot[19]) ? C.Delta(xyz, target19) : C.Delta(xyz, targetXyz[k]);

            for (int k = 0; k < JointWb20Math.KnotCount - 1; k++) {
                int ire = (k + 1) * 5;
                if (k == 0 && !opts.Wb20Include5Pct) {
                    freeKnot[0] = false;
                    measuredRow[0] = false;
                    lockReasons[0] = "5% IRE disattivato";
                    continue;
                }
                Patch p = knotPatches[k];
                if (p.Target.Y < C.Floor * 1.15 || p.Target.Y >= C.Ceiling * 0.96) {
                    freeKnot[k] = false;
                    measuredRow[k] = false;
                    lockReasons[k] = "Fuori intervallo sonda";
                    Wb20Warn("Nodo " + ire + "% escluso (" + p.Target.Y.ToString("F3", CultureInfo.InvariantCulture) + " nit fuori fascia sonda).");
                    continue;
                }
                if (!measuredRow[k]) {
                    EmitProgress("WB20 ADIO 2.2", "Baseline nodo " + ire + "%", stage, stages, Before);
                    if (k <= 1) {
                        Reading dr = TryWb20ReadDarkKnot(tx, p, "baseline 20pt");
                        run.BaselineReads++;
                        if (dr == null || !dr.IsAutoCalValid || !(dr.XYZ.Y > 0) || !Reading.ValidXYZ(dr.XYZ)) {
                            freeKnot[k] = false;
                            measuredRow[k] = false;
                            lockReasons[k] = "Incertezza cromatica / sotto soglia";
                            Wb20Warn("Nodo " + ire + "% bloccato a 0 per qualità lettura (" + (dr == null ? "nulla" : dr.Quality.ToString()) + ").");
                            continue;
                        }
                        baseReadings[k] = dr;
                        baseXyz[k] = dr.XYZ;
                        noiseDe[k] = dr.Noise;
                        noiseY[k] = dr.Sigma;
                        measuredRow[k] = true;
                    } else {
                        Reading mr = Wb20Read(tx, new List<Patch> { p }, "baseline 20pt")[0];
                        run.BaselineReads++;
                        baseReadings[k] = mr;
                        baseXyz[k] = mr.XYZ;
                        noiseDe[k] = mr.Noise;
                        noiseY[k] = mr.Sigma;
                        measuredRow[k] = true;
                    }
                }
                freeKnot[k] = true;
            }

            var evalIndices = Enumerable.Range(0, JointWb20Math.KnotCount - 1).Where(k => measuredRow[k]).ToList();
            if (freeKnot[19] && measuredRow[19]) evalIndices.Add(19);
            if (evalIndices.Count == 0) {
                RestorePreWb20(tx, state, "Nessun nodo WB20 misurabile");
                run.Trials = Trials - startTrials;
                return;
            }
            run.InitialRmsDe = Math.Sqrt(evalIndices.Average(k => {
                double d = k == 19 ? knotEvalDe(19, baseXyz[19]) : baseReadings[k].Delta;
                return d * d;
            }));

            // Apply interior deadband locking BEFORE factorization (keeping all measured rows active in residual!)
            for (int k = 0; k < JointWb20Math.KnotCount - 1; k++) {
                if (!freeKnot[k]) continue;
                bool zeroAtK = state[26 + k * 3] == 0 && state[26 + k * 3 + 1] == 0 && state[26 + k * 3 + 2] == 0;
                if (zeroAtK) {
                    double dbSelf = Math.Max(0.38, 1.15 * noiseDe[k]);
                    if (baseReadings[k].Delta > dbSelf) continue;
                    bool loQuiet = k == 0 || !measuredRow[k - 1] || baseReadings[k - 1].Delta <= Math.Max(0.38, 1.15 * noiseDe[k - 1]);
                    bool hiQuiet = (k + 1 == JointWb20Math.KnotCount - 1)
                        ? !freeKnot[19]
                        : (!measuredRow[k + 1] || baseReadings[k + 1].Delta <= Math.Max(0.38, 1.15 * noiseDe[k + 1]));
                    if (loQuiet && hiQuiet) {
                        freeKnot[k] = false;
                        lockReasons[k] = "Deadband";
                    }
                } else {
                    // Second-pass deadband for already-calibrated smooth knots: avoids disturbing <= 0.28 dE knots
                    // while still leaving jagged sawtooth curves (|D2| > 4) or neighbors of large residuals (> 0.80) free.
                    double dbSelf = Math.Max(0.28, 1.15 * noiseDe[k]);
                    if (baseReadings[k].Delta > dbSelf) continue;
                    int maxCurv = 0;
                    if (k > 0 && k < JointWb20Math.KnotCount - 1) {
                        for (int ch = 0; ch < 3; ch++) {
                            int c2 = Math.Abs(state[26 + (k - 1) * 3 + ch] - 2 * state[26 + k * 3 + ch] + state[26 + (k + 1) * 3 + ch]);
                            if (c2 > maxCurv) maxCurv = c2;
                        }
                    }
                    if (maxCurv > 4) continue;
                    bool loQuiet = k == 0 || !measuredRow[k - 1] || baseReadings[k - 1].Delta <= Math.Max(0.80, 2.0 * noiseDe[k - 1]);
                    bool hiQuiet = (k + 1 == JointWb20Math.KnotCount - 1)
                        ? !freeKnot[19]
                        : (!measuredRow[k + 1] || baseReadings[k + 1].Delta <= Math.Max(0.80, 2.0 * noiseDe[k + 1]));
                    if (loQuiet && hiQuiet) {
                        freeKnot[k] = false;
                        lockReasons[k] = "Deadband (già calibrato)";
                    }
                }
            }

            if (!freeKnot.Any(f => f)) {
                Wb20Note("Tutti i nodi misurati sono già entro la soglia deadband (RMS " + run.InitialRmsDe.ToString("F3", CultureInfo.InvariantCulture) + ").");
                RestorePreWb20(tx, state, AdaptiveSearch.Target);
                run.Trials = Trials - startTrials;
                return;
            }

            if (limit - Trials < 3) {
                RestorePreWb20(tx, state, AdaptiveSearch.Budget);
                run.Trials = Trials - startTrials;
                return;
            }

            // 4) 2-Pass Latin-Square Comb Probe on fast knots {25%, 55%, 85%} (indices 4, 10, 16)
            //    Neighborhoods {20,25,30}, {50,55,60}, {80,85,90} are already measured in baseXyz!
            int[] combKnots = { 4, 10, 16 };
            int[,] combChannels = { { 0, 1, 2 }, { 1, 2, 0 } };
            int[] combReadKnots = { 3, 4, 5, 9, 10, 11, 15, 16, 17 };
            var combPatches = combReadKnots.Select(k => knotPatches[k]).ToList();

            // Verify all 9 comb window knots are in baseXyz (guaranteed for >= 20% IRE)
            for (int ci = 0; ci < combReadKnots.Length; ci++) {
                int ck = combReadKnots[ci];
                if (!measuredRow[ck]) {
                    Reading cr = Wb20Read(tx, new List<Patch> { knotPatches[ck] }, "baseline 20pt")[0];
                    baseReadings[ck] = cr; baseXyz[ck] = cr.XYZ; noiseDe[ck] = cr.Noise; noiseY[ck] = cr.Sigma; measuredRow[ck] = true;
                }
            }

            for (int pass = 0; pass < 2; pass++) {
                EmitProgress("WB20 ADIO 2.2", "Sonda a pettine " + (pass + 1) + "/2 (25/55/85%)", stage, stages, run.InitialRmsDe);
                var appliedSteps = new int[3];
                int writesBefore = run.Writes;
                Wb20Standby();
                for (int mi = 0; mi < 3; mi++) {
                    int k = combKnots[mi];
                    int ch = combChannels[pass, mi];
                    int idx = 26 + k * 3 + ch;
                    int cur = state[idx];
                    // At 85% IRE prefer -4 to prevent highlight compression; at 25/55% prefer +4 unless near upper bound
                    int pref = (k == 16) ? -4 : 4;
                    if (cur + pref > tv.MaxBound(idx) || cur + pref < tv.MinBound(idx)) pref = -pref;
                    pref = (int)Science.Clamp(cur + pref, tv.MinBound(idx), tv.MaxBound(idx)) - cur;
                    appliedSteps[mi] = pref;
                    if (pref != 0) Wb20Write(tx, state, k * 3 + ch, cur + pref);
                }
                Trials++;
                var combReads = Wb20Read(tx, combPatches, "pettine " + (pass + 1), true);
                run.ProbeReads += combReads.Count;
                Wb20Standby();
                for (int mi = 0; mi < 3; mi++) {
                    int k = combKnots[mi];
                    int ch = combChannels[pass, mi];
                    Wb20Write(tx, state, k * 3 + ch, run.Initial[k * 3 + ch]);
                }
                run.ProbeWrites += (run.Writes - writesBefore);

                for (int mi = 0; mi < 3; mi++) {
                    int k = combKnots[mi];
                    int ch = combChannels[pass, mi];
                    int st = appliedSteps[mi];
                    Reading rLo = combReads[mi * 3 + 0];
                    Reading rMid = combReads[mi * 3 + 1];
                    Reading rHi = combReads[mi * 3 + 2];
                    V dMid = rMid.XYZ - baseXyz[k];
                    V dLo = rLo.XYZ - baseXyz[k - 1];
                    V dHi = rHi.XYZ - baseXyz[k + 1];
                    double sigDe = Math.Sqrt(noiseDe[k] * noiseDe[k] + rMid.Noise * rMid.Noise);
                    double respDe = C.Delta(rMid.XYZ, baseXyz[k]);
                    bool resolved = st != 0 && respDe >= Math.Max(0.12, 2.0 * sigDe);

                    var smp = new Wb20CombSample {
                        Pass = pass + 1, KnotIre = (k + 1) * 5, Channel = ch, Step = st,
                        CenterDX = dMid.X, CenterDY = dMid.Y, CenterDZ = dMid.Z,
                        CenterNoiseDe = Math.Max(0.02, sigDe),
                        LowerDX = dLo.X, LowerDY = dLo.Y, LowerDZ = dLo.Z,
                        UpperDX = dHi.X, UpperDY = dHi.Y, UpperDZ = dHi.Z,
                        Resolved = resolved
                    };

                    // Automatic opposite-sign fallback if probe failed 2*sigma resolution (e.g. clipped upper rail)
                    if (!resolved && st != 0 && limit - Trials >= 2) {
                        int idx = 26 + k * 3 + ch;
                        int cur = state[idx];
                        int alt = (int)Science.Clamp(cur - st, tv.MinBound(idx), tv.MaxBound(idx)) - cur;
                        if (alt != 0 && Math.Sign(alt) != Math.Sign(st)) {
                            int w0 = run.Writes;
                            Wb20Standby();
                            Wb20Write(tx, state, k * 3 + ch, cur + alt);
                            Trials++;
                            var triPatches = new List<Patch> { knotPatches[k - 1], knotPatches[k], knotPatches[k + 1] };
                            var altReads = Wb20Read(tx, triPatches, "pettine fallback " + ((k + 1) * 5) + "%", true);
                            run.ProbeReads += 3;
                            Wb20Standby();
                            Wb20Write(tx, state, k * 3 + ch, run.Initial[k * 3 + ch]);
                            run.ProbeWrites += (run.Writes - w0);

                            double altSig = Math.Sqrt(noiseDe[k] * noiseDe[k] + altReads[1].Noise * altReads[1].Noise);
                            double altResp = C.Delta(altReads[1].XYZ, baseXyz[k]);
                            if (altResp > respDe) {
                                V aMid = altReads[1].XYZ - baseXyz[k];
                                V aLo = altReads[0].XYZ - baseXyz[k - 1];
                                V aHi = altReads[2].XYZ - baseXyz[k + 1];
                                smp.Step = alt;
                                smp.CenterDX = aMid.X; smp.CenterDY = aMid.Y; smp.CenterDZ = aMid.Z;
                                smp.LowerDX = aLo.X; smp.LowerDY = aLo.Y; smp.LowerDZ = aLo.Z;
                                smp.UpperDX = aHi.X; smp.UpperDY = aHi.Y; smp.UpperDZ = aHi.Z;
                                smp.CenterNoiseDe = Math.Max(0.02, altSig);
                                smp.UsedFallbackSign = true;
                                smp.Resolved = altResp >= Math.Max(0.12, 2.0 * altSig);
                            }
                        }
                    }
                    run.CombProbes.Add(smp);
                }
            }

            // Return drift verification on {25%, 55%, 85%}
            var retPatches = combKnots.Select(k => knotPatches[k]).ToList();
            var retReads = Wb20Read(tx, retPatches, "ritorno pettine");
            run.ProbeReads += retReads.Count;
            double maxRetUv = 0.0, maxRetY = 0.0;
            for (int mi = 0; mi < 3; mi++) {
                int k = combKnots[mi];
                double duv = 1000.0 * (Science.UV(retReads[mi].XYZ) - Science.UV(baseXyz[k])).Norm;
                double dy = Math.Abs(100.0 * (retReads[mi].XYZ.Y / Math.Max(1e-4, baseXyz[k].Y) - 1.0));
                if (duv > maxRetUv) maxRetUv = duv;
                if (dy > maxRetY) maxRetY = dy;
            }
            run.MaxReturnUvMilli = maxRetUv;
            run.MaxReturnYPct = maxRetY;
            if (maxRetUv > 1.8 || maxRetY > 3.0) {
                RestorePreWb20(tx, state, "Deriva eccessiva durante la sonda a pettine WB20");
                run.Trials = Trials - startTrials;
                return;
            }

            // 5) Fit physical Comb Model & solve Active-Set Banded Tikhonov system
            var combModel = JointWb20Math.FitCombModel(C, baseXyz, noiseY, run.CombProbes);
            run.ScalingExponentQ = combModel.ExponentQ;
            run.BleedToLower = combModel.BleedToLower;
            run.BleedToUpper = combModel.BleedToUpper;
            run.PrimaryMatrix = (double[])combModel.P.Clone();

            int resolvedChannels = combModel.ChannelResolved.Count(x => x);
            if (combModel.ResolvedCount < 3 || resolvedChannels < 2) {
                RestorePreWb20(tx, state, "Controlli WB20 non risolvibili sopra il rumore");
                run.Trials = Trials - startTrials;
                return;
            }

            var minFlat = new int[60];
            var maxFlat = new int[60];
            for (int off = 0; off < 60; off++) {
                minFlat[off] = tv.MinBound(26 + off);
                maxFlat[off] = tv.MaxBound(26 + off);
            }
            for (int ch = 0; ch < 3; ch++) {
                if (!combModel.ChannelResolved[ch]) {
                    Wb20Warn("Canale WB20 " + "RGB"[ch] + " non risolvibile sopra il rumore · congelato");
                    for (int k = 0; k < JointWb20Math.KnotCount; k++) {
                        minFlat[k * 3 + ch] = run.Initial[k * 3 + ch];
                        maxFlat[k * 3 + ch] = run.Initial[k * 3 + ch];
                    }
                }
            }

            double preModeWhiteY = run.BeforeMode[2].XYZ.Y;
            double[] wienerWeights;
            V[] predXyz;
            int[] duFlat = JointWb20Math.SolveTikhonov(C, combModel, baseXyz, targetXyz, noiseDe,
                measuredRow, freeKnot, run.Initial, minFlat, maxFlat, JointWb20Math.MaxStepPerPass,
                out wienerWeights, out predXyz, preModeWhiteY, 1.35, -9.6);

            run.PredictedRmsDe = Math.Sqrt(evalIndices.Average(k => {
                double d = knotEvalDe(k, predXyz[k]);
                return d * d;
            }));

            Wb20Note(string.Format(CultureInfo.InvariantCulture,
                "Modello pettine · q={0:+0.00;-0.00;0.00} · bleed=({1:F3}, {2:F3}) · RMS previsto {3:F3} → {4:F3}",
                combModel.ExponentQ, combModel.BleedToLower, combModel.BleedToUpper, run.InitialRmsDe, run.PredictedRmsDe));

            if (duFlat.All(d => d == 0)) {
                RestorePreWb20(tx, state, AdaptiveSearch.Target);
                run.Trials = Trials - startTrials;
                return;
            }

            // 6) Write non-zero knots in strictly monotonic ascending order (5% -> 100%)
            EmitProgress("WB20 ADIO 2.2", "Applicazione curva regolarizzata Tikhonov", stage, stages, run.PredictedRmsDe);
            Wb20Standby();
            var movedKnots = new HashSet<int>();
            var touchedKnots = new HashSet<int>();
            for (int k = 0; k < JointWb20Math.KnotCount; k++) {
                int baseOff = k * 3;
                int? tR = duFlat[baseOff] != 0 ? (int?)(run.Initial[baseOff] + duFlat[baseOff]) : null;
                int? tG = duFlat[baseOff + 1] != 0 ? (int?)(run.Initial[baseOff + 1] + duFlat[baseOff + 1]) : null;
                int? tB = duFlat[baseOff + 2] != 0 ? (int?)(run.Initial[baseOff + 2] + duFlat[baseOff + 2]) : null;
                if (tR.HasValue || tG.HasValue || tB.HasValue) {
                    Wb20WriteNode(tx, state, k, tR, tG, tB);
                    movedKnots.Add(k);
                    touchedKnots.Add(k);
                    if (k - 1 >= 0 && measuredRow[k - 1]) touchedKnots.Add(k - 1);
                    if (k + 1 < JointWb20Math.KnotCount && measuredRow[k + 1]) touchedKnots.Add(k + 1);
                }
            }
            Trials++;
            int[] pass1State = state.Skip(26).Take(60).ToArray();

            // Always verify every knot that actually changed register values (even 10%/15% on Spyder4/5 so shadow-only
            // fixes are physically confirmed!), while skipping unmoved dark neighbors (<20%) on slow meters.
            bool slowDarkMeter = MeterGuidance.IsSpyder4Or5(C.Meter);
            var checkKnots = new SortedSet<int>(reusedKnots);
            foreach (int mk in movedKnots) checkKnots.Add(mk);
            foreach (int tk in touchedKnots) {
                if (!slowDarkMeter || tk >= 3) checkKnots.Add(tk);
            }
            var curXyz = (V[])predXyz.Clone();
            var curNoiseDe = (double[])noiseDe.Clone();
            var curDe = new double[JointWb20Math.KnotCount];
            for (int k = 0; k < JointWb20Math.KnotCount; k++) {
                if (measuredRow[k]) curDe[k] = knotEvalDe(k, curXyz[k]);
            }

            var checkKnotList = checkKnots.Where(k => measuredRow[k]).ToList();
            var checkReads = Wb20Read(tx, checkKnotList.Select(k => knotPatches[k]).ToList(), "verifica 1");
            for (int ci = 0; ci < checkKnotList.Count; ci++) {
                int ck = checkKnotList[ci];
                curXyz[ck] = checkReads[ci].XYZ;
                curNoiseDe[ck] = checkReads[ci].Noise;
                curDe[ck] = ck == 19 ? knotEvalDe(19, checkReads[ci].XYZ) : checkReads[ci].Delta;
            }

            // Isolated safety guard on knot 19 (100%): since CombProbe probes 25/55/85% (not 100%),
            // if real 100% response overshoots |dW_100| > 1.45% (risking Stage-5 PureEotf <= 1.50 pp)
            // or worsens 100% chromaticity, revert ONLY knot 19 so 10-95% remains safely preserved!
            if (movedKnots.Contains(19)) {
                double dW19 = 100.0 * (curXyz[19].Y / Math.Max(1e-4, preModeWhiteY) - 1.0);
                double postChroma19 = JointWb20Math.ChromaDeAtWhite(C, curXyz[19], targetXyz[19]);
                bool badWhite19 = Math.Abs(dW19) > 1.45 ||
                    (double.IsNaN(postChroma19) || postChroma19 > preChroma100 + Math.Max(0.15, noiseDe[19]));
                if (badWhite19) {
                    Wb20Warn(string.Format(CultureInfo.InvariantCulture,
                        "Nodo 100% fuori guardia dopo Pass 1 (ΔW={0:+0.00;-0.00;0.00}%, croma {1:F2} → {2:F2}) · ripristino isolato del solo nodo 100%.",
                        dW19, preChroma100, postChroma19));
                    Wb20Standby();
                    Wb20WriteNode(tx, state, 19, run.Initial[57], run.Initial[58], run.Initial[59]);
                    pass1State = state.Skip(26).Take(60).ToArray();
                    var revKnots = measuredRow[18] ? new[] { 18, 19 } : new[] { 19 };
                    var revReads = Wb20Read(tx, revKnots.Select(k => knotPatches[k]).ToList(), "verifica ripristino 100%");
                    for (int ri = 0; ri < revKnots.Length; ri++) {
                        int rk = revKnots[ri];
                        curXyz[rk] = revReads[ri].XYZ;
                        curNoiseDe[rk] = revReads[ri].Noise;
                        curDe[rk] = revReads[ri].Delta;
                    }
                    freeKnot[19] = false;
                    lockReasons[19] = "Picco 100% ripristinato (guardia ΔW/croma)";
                    movedKnots.Remove(19);
                    evalIndices.Remove(19);
                    if (pass1State.SequenceEqual(run.Initial)) {
                        RestorePreWb20(tx, state, "Nodo 100% fuori guardia ΔW/croma · nessun altro nodo modificato");
                        run.Trials = Trials - startTrials;
                        return;
                    }
                }
            }

            Func<int, bool> inCheckMetric = k => k < 19 || freeKnot[19];
            double pass1CheckRms = Math.Sqrt(checkKnotList.Where(inCheckMetric).Select(k => curDe[k] * curDe[k]).DefaultIfEmpty(0.0).Average());
            double baseCheckRms = Math.Sqrt(checkKnotList.Where(inCheckMetric).Select(k => {
                double d = k == 19 ? knotEvalDe(19, baseXyz[19]) : baseReadings[k].Delta;
                return d * d;
            }).DefaultIfEmpty(0.0).Average());

            // 7) Optional 1-pass fast residual micro-trim strictly on modified knots >= 20% IRE (k >= 3, including 100% if unlocked)
            int maxTrimKnot = freeKnot[19] ? 19 : 18;
            var trimCandidates = touchedKnots.Where(k => k >= 3 && k <= maxTrimKnot && freeKnot[k] &&
                checkKnots.Contains(k) && curDe[k] > Math.Max(0.60, 2.0 * curNoiseDe[k])).ToList();
            if (trimCandidates.Count > 0 && limit - Trials >= 1) {
                var trimFree = new bool[JointWb20Math.KnotCount];
                for (int k = 3; k <= maxTrimKnot; k++) {
                    if (freeKnot[k] && checkKnots.Contains(k)) trimFree[k] = true;
                }
                double[] trimW;
                V[] trimPred;
                int[] trimDu = JointWb20Math.SolveTikhonov(C, combModel, curXyz, targetXyz, curNoiseDe,
                    measuredRow, trimFree, pass1State, minFlat, maxFlat, 3,
                    out trimW, out trimPred, preModeWhiteY, 1.35, -9.6);
                if (trimDu.Any(d => d != 0)) {
                    EmitProgress("WB20 ADIO 2.2", "Micro-ritocco rapido mezzitoni/alte luci (≥20%)", stage, stages, pass1CheckRms);
                    Wb20Standby();
                    for (int k = 3; k <= maxTrimKnot; k++) {
                        int baseOff = k * 3;
                        int? tR = trimDu[baseOff] != 0 ? (int?)(pass1State[baseOff] + trimDu[baseOff]) : null;
                        int? tG = trimDu[baseOff + 1] != 0 ? (int?)(pass1State[baseOff + 1] + trimDu[baseOff + 1]) : null;
                        int? tB = trimDu[baseOff + 2] != 0 ? (int?)(pass1State[baseOff + 2] + trimDu[baseOff + 2]) : null;
                        if (tR.HasValue || tG.HasValue || tB.HasValue) {
                            Wb20WriteNode(tx, state, k, tR, tG, tB);
                        }
                    }
                    Trials++;
                    var trimReads = Wb20Read(tx, checkKnotList.Select(k => knotPatches[k]).ToList(), "verifica trim");
                    run.TrimReads += trimReads.Count;
                    double trimCheckRms = Math.Sqrt(checkKnotList.Where(inCheckMetric)
                        .Select(k => {
                            int pos = checkKnotList.IndexOf(k);
                            double d = k == 19 ? knotEvalDe(19, trimReads[pos].XYZ) : trimReads[pos].Delta;
                            return d * d;
                        }).DefaultIfEmpty(0.0).Average());
                    V trimWhiteXyz = trimReads[checkKnotList.IndexOf(19)].XYZ;
                    double trimWhitePct = Math.Abs(100.0 * (trimWhiteXyz.Y / Math.Max(1e-4, preModeWhiteY) - 1.0));
                    double trimWhiteLimit = freeKnot[19] ? 1.45 : 3.5;
                    bool trimChroma19Ok = !freeKnot[19] ||
                        JointWb20Math.ChromaDeAtWhite(C, trimWhiteXyz, targetXyz[19]) <=
                            JointWb20Math.ChromaDeAtWhite(C, curXyz[19], targetXyz[19]) + Math.Max(0.15, curNoiseDe[19]);
                    if (trimCheckRms + 0.015 < pass1CheckRms && trimWhitePct <= trimWhiteLimit && trimChroma19Ok) {
                        run.TrimApplied = true;
                        pass1CheckRms = trimCheckRms;
                        pass1State = state.Skip(26).Take(60).ToArray();
                        for (int ci = 0; ci < checkKnotList.Count; ci++) {
                            int ck = checkKnotList[ci];
                            curXyz[ck] = trimReads[ci].XYZ;
                            curNoiseDe[ck] = trimReads[ci].Noise;
                            curDe[ck] = ck == 19 ? knotEvalDe(19, trimReads[ci].XYZ) : trimReads[ci].Delta;
                        }
                    } else {
                        // Revert trim to Pass 1 state
                        Wb20Standby();
                        for (int k = 3; k <= maxTrimKnot; k++) {
                            int baseOff = k * 3;
                            int? tR = state[26 + baseOff] != pass1State[baseOff] ? (int?)pass1State[baseOff] : null;
                            int? tG = state[26 + baseOff + 1] != pass1State[baseOff + 1] ? (int?)pass1State[baseOff + 1] : null;
                            int? tB = state[26 + baseOff + 2] != pass1State[baseOff + 2] ? (int?)pass1State[baseOff + 2] : null;
                            if (tR.HasValue || tG.HasValue || tB.HasValue) {
                                Wb20WriteNode(tx, state, k, tR, tG, tB);
                            }
                        }
                    }
                }
            }

            // 8) In-stage acceptance check: verify 100% white stability & net RMS improvement beyond probe noise!
            double postWhiteY = curXyz[19].Y;
            double deltaWhitePct = 100.0 * (postWhiteY / Math.Max(1e-4, preModeWhiteY) - 1.0);
            double noiseMargin = AdaptiveSearch.Margin(Math.Sqrt(checkKnotList.Where(inCheckMetric)
                .Select(k => 0.5 * (noiseDe[k] * noiseDe[k] + curNoiseDe[k] * curNoiseDe[k])).DefaultIfEmpty(0.02).Average()));

            run.Selected = (int[])pass1State.Clone();
            run.SelectedRmsDe = Math.Sqrt(evalIndices.Average(k => curDe[k] * curDe[k]));

            for (int k = 0; k < JointWb20Math.KnotCount; k++) {
                var kd = new Wb20KnotDiag {
                    Ire = (k + 1) * 5,
                    Measured = measuredRow[k],
                    Free = freeKnot[k],
                    LockReason = lockReasons[k] ?? "",
                    Initial = new[] { run.Initial[k * 3], run.Initial[k * 3 + 1], run.Initial[k * 3 + 2] },
                    Final = new[] { run.Selected[k * 3], run.Selected[k * 3 + 1], run.Selected[k * 3 + 2] },
                    Delta = new[] {
                        run.Selected[k * 3] - run.Initial[k * 3],
                        run.Selected[k * 3 + 1] - run.Initial[k * 3 + 1],
                        run.Selected[k * 3 + 2] - run.Initial[k * 3 + 2]
                    },
                    PreDe = measuredRow[k] && baseReadings[k] != null ? (k == 19 ? knotEvalDe(19, baseXyz[19]) : baseReadings[k].Delta) : double.NaN,
                    PredictedDe = measuredRow[k] ? knotEvalDe(k, predXyz[k]) : double.NaN,
                    PostDe = measuredRow[k] ? curDe[k] : double.NaN,
                    NoiseDe = measuredRow[k] ? curNoiseDe[k] : double.NaN,
                    Weight = wienerWeights[k]
                };
                run.Knots.Add(kd);
            }

            // Compare against pre-mode anchors {30%, 80%} as well so enabling WB20PointMode=On never degrades a clean WB2 baseline
            double beforeModeAnchorRms = Math.Sqrt(0.5 * (run.BeforeMode[0].Delta * run.BeforeMode[0].Delta + run.BeforeMode[1].Delta * run.BeforeMode[1].Delta));
            double postAnchorRms = Math.Sqrt(0.5 * (curDe[5] * curDe[5] + curDe[15] * curDe[15]));
            double anchorNoise = Math.Sqrt(0.25 * (run.BeforeMode[0].Noise * run.BeforeMode[0].Noise + run.BeforeMode[1].Noise * run.BeforeMode[1].Noise +
                curNoiseDe[5] * curNoiseDe[5] + curNoiseDe[15] * curNoiseDe[15]));

            if (Math.Abs(deltaWhitePct) > 4.2) {
                RestorePreWb20(tx, state, string.Format(CultureInfo.InvariantCulture,
                    "Variazione picco bianco 100% fuori guardia ({0:+0.00;-0.00;0.00}%)", deltaWhitePct));
                run.Trials = Trials - startTrials;
                return;
            }
            if (postAnchorRms > beforeModeAnchorRms + Math.Max(0.25, 2.0 * anchorNoise)) {
                RestorePreWb20(tx, state, string.Format(CultureInfo.InvariantCulture,
                    "Regressione ancoraggi 30/80% rispetto a pre-WB20 ({0:F3} → {1:F3})", beforeModeAnchorRms, postAnchorRms));
                run.Trials = Trials - startTrials;
                return;
            }
            if (!(pass1CheckRms + noiseMargin < baseCheckRms)) {
                RestorePreWb20(tx, state, string.Format(CultureInfo.InvariantCulture,
                    "Miglioramento WB20 non significativo ({0:F3} → {1:F3}, margine {2:F3})", baseCheckRms, pass1CheckRms, noiseMargin));
                run.Trials = Trials - startTrials;
                return;
            }

            run.Accepted = true;
            run.StopReason = run.TrimApplied ? "Convergenza Tikhonov + trim" : "Convergenza Tikhonov 1-shot";
            run.Trials = Trials - startTrials;
            Wb20Note(string.Format(CultureInfo.InvariantCulture,
                "Completato ({0}) · RMS {1:F3} → {2:F3} · ΔW100 {3:+0.00;-0.00;0.00}% · {4} scritture",
                run.StopReason, run.InitialRmsDe, run.SelectedRmsDe, deltaWhitePct, run.Writes));
        }
    }
}
