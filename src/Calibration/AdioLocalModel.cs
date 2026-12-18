// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    // Result of thin SVD: A (m x n) = U (m x k) * diag(S) * V^T (k x n), where k = min(m, n).
    public sealed class SmallSvdResult {
        public int Rows;
        public int Cols;
        public int K;
        public double[,] U;      // Rows x K, columns orthonormal
        public double[] S;       // length K, sorted descending >= 0
        public double[,] V;      // Cols x K, columns orthonormal
        public int NumericalRank;
        public double ConditionNumber;

        public double[,] Reconstruct() {
            var a = new double[Rows, Cols];
            for (int i = 0; i < Rows; i++) {
                for (int j = 0; j < Cols; j++) {
                    double sum = 0.0;
                    for (int r = 0; r < K; r++) sum += U[i, r] * S[r] * V[j, r];
                    a[i, j] = sum;
                }
            }
            return a;
        }
    }

    // Pure-C# 5 one-sided Jacobi SVD for small dense matrices (2x2..6x6).
    // Zero external dependencies; machine-precision orthogonality and rank detection.
    public static class SmallLinearAlgebra {
        public static SmallSvdResult ComputeSvd(double[,] a, double rankRelTol = 1e-9) {
            if (a == null) throw new ArgumentNullException("a");
            int m = a.GetLength(0);
            int n = a.GetLength(1);
            if (m <= 0 || n <= 0) throw new ArgumentException("Matrice SVD vuota.");

            if (m < n) {
                var at = Transpose(a);
                var t = ComputeSvdTallOrSquare(at, rankRelTol);
                return new SmallSvdResult {
                    Rows = m,
                    Cols = n,
                    K = t.K,
                    U = t.V,
                    S = t.S,
                    V = t.U,
                    NumericalRank = t.NumericalRank,
                    ConditionNumber = t.ConditionNumber
                };
            }
            return ComputeSvdTallOrSquare(a, rankRelTol);
        }

        static SmallSvdResult ComputeSvdTallOrSquare(double[,] a, double rankRelTol) {
            int m = a.GetLength(0);
            int n = a.GetLength(1); // m >= n
            var b = (double[,])a.Clone();
            var v = new double[n, n];
            for (int i = 0; i < n; i++) v[i, i] = 1.0;

            const int maxSweeps = 64;
            for (int sweep = 0; sweep < maxSweeps; sweep++) {
                bool rotated = false;
                for (int p = 0; p < n - 1; p++) {
                    for (int q = p + 1; q < n; q++) {
                        double alpha = 0.0, beta = 0.0, gamma = 0.0;
                        for (int i = 0; i < m; i++) {
                            double bp = b[i, p];
                            double bq = b[i, q];
                            alpha += bp * bp;
                            beta += bq * bq;
                            gamma += bp * bq;
                        }
                        double scale = Math.Sqrt(alpha * beta);
                        if (scale <= 1e-30 || Math.Abs(gamma) <= 1e-15 * scale) continue;

                        rotated = true;
                        double zeta = (beta - alpha) / (2.0 * gamma);
                        double t = zeta >= 0.0
                            ? 1.0 / (zeta + Math.Sqrt(1.0 + zeta * zeta))
                            : -1.0 / (-zeta + Math.Sqrt(1.0 + zeta * zeta));
                        double c = 1.0 / Math.Sqrt(1.0 + t * t);
                        double s = c * t;

                        for (int i = 0; i < m; i++) {
                            double bp = b[i, p];
                            double bq = b[i, q];
                            b[i, p] = c * bp - s * bq;
                            b[i, q] = s * bp + c * bq;
                        }
                        for (int i = 0; i < n; i++) {
                            double vp = v[i, p];
                            double vq = v[i, q];
                            v[i, p] = c * vp - s * vq;
                            v[i, q] = s * vp + c * vq;
                        }
                    }
                }
                if (!rotated) break;
            }

            var sigma = new double[n];
            var order = new int[n];
            for (int j = 0; j < n; j++) {
                double normSq = 0.0;
                for (int i = 0; i < m; i++) normSq += b[i, j] * b[i, j];
                sigma[j] = Math.Sqrt(Math.Max(0.0, normSq));
                order[j] = j;
            }

            // Sort singular values descending (deterministic insertion sort)
            for (int i = 1; i < n; i++) {
                int key = order[i];
                double ks = sigma[key];
                int j = i - 1;
                while (j >= 0 && sigma[order[j]] < ks) {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = key;
            }

            var sSorted = new double[n];
            var uOut = new double[m, n];
            var vOut = new double[n, n];
            double sMax = n > 0 ? sigma[order[0]] : 0.0;
            double zeroTol = Math.Max(1e-15, sMax * 1e-14);

            for (int col = 0; col < n; col++) {
                int src = order[col];
                sSorted[col] = sigma[src];
                for (int i = 0; i < n; i++) vOut[i, col] = v[i, src];
                if (sigma[src] > zeroTol) {
                    double invS = 1.0 / sigma[src];
                    for (int i = 0; i < m; i++) uOut[i, col] = b[i, src] * invS;
                } else {
                    // Complete an orthonormal column in R^m via modified Gram-Schmidt
                    FillOrthonormalColumn(uOut, m, col);
                }
            }

            double rankTol = Math.Max(1e-15, sMax * Math.Max(m, n) * rankRelTol);
            int rank = 0;
            for (int col = 0; col < n; col++) {
                if (sSorted[col] > rankTol) rank++;
            }
            double cond = (rank < n || sMax <= 1e-15 || sSorted[n - 1] <= 1e-15)
                ? double.PositiveInfinity
                : sMax / sSorted[n - 1];

            return new SmallSvdResult {
                Rows = m,
                Cols = n,
                K = n,
                U = uOut,
                S = sSorted,
                V = vOut,
                NumericalRank = rank,
                ConditionNumber = cond
            };
        }

        static void FillOrthonormalColumn(double[,] u, int m, int targetCol) {
            for (int basis = 0; basis < m; basis++) {
                var cand = new double[m];
                cand[basis] = 1.0;
                for (int prev = 0; prev < targetCol; prev++) {
                    double dot = 0.0;
                    for (int i = 0; i < m; i++) dot += cand[i] * u[i, prev];
                    for (int i = 0; i < m; i++) cand[i] -= dot * u[i, prev];
                }
                double norm = 0.0;
                for (int i = 0; i < m; i++) norm += cand[i] * cand[i];
                norm = Math.Sqrt(norm);
                if (norm > 1e-6) {
                    for (int i = 0; i < m; i++) u[i, targetCol] = cand[i] / norm;
                    return;
                }
            }
        }

        public static double[,] Transpose(double[,] a) {
            int m = a.GetLength(0);
            int n = a.GetLength(1);
            var t = new double[n, m];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < n; j++)
                    t[j, i] = a[i, j];
            return t;
        }

        // Solves A * x = b in least-squares sense via SVD with singular-value cutoff relTol.
        public static double[] SolveSvd(SmallSvdResult svd, double[] b, double relTol = 1e-9) {
            int m = svd.Rows;
            int n = svd.Cols;
            int k = svd.K;
            var x = new double[n];
            if (k == 0 || svd.S[0] <= 1e-15) return x;
            double cutoff = svd.S[0] * relTol;
            var coeff = new double[k];
            for (int r = 0; r < k; r++) {
                if (svd.S[r] <= cutoff) continue;
                double utb = 0.0;
                for (int i = 0; i < m; i++) utb += svd.U[i, r] * b[i];
                coeff[r] = utb / svd.S[r];
            }
            for (int j = 0; j < n; j++) {
                double sum = 0.0;
                for (int r = 0; r < k; r++) sum += svd.V[j, r] * coeff[r];
                x[j] = sum;
            }
            return x;
        }
    }

    // Fitted local affine model around a reference state p_cur for a single luminance level (e.g., 80% or 30% IRE):
    //   z_hat(p) = z_cur + J * (p - p_cur)
    // where z = [ResU_Milli, ResV_Milli, DriftYPrePct]^T (3 outputs) and columns correspond to the 6 WB2 controls.
    // Any control not actually excited in the local window has Observed[j] == false and is NEVER hallucinated.
    public sealed class AdioJacobianFit {
        public AdioWb2State AnchorState;
        public AdioObservation AnchorObs;
        public double[,] J = new double[3, 6]; // rows: 0=u'(milli), 1=v'(milli), 2=driftYPre(%)
        public bool[] Observed = new bool[6];
        public int[] ActiveControls = new int[0];
        public int[] ObservedControls = new int[0];
        public int SampleCount;
        public int DesignRank;
        public double DesignCond = double.PositiveInfinity;
        public int ChromaticRank;
        public double ChromaticCond = double.PositiveInfinity;
        public double FitResidualUvMilli = double.NaN;
        public double FitResidualYPct = double.NaN;

        public bool IsControlObserved(int ctrlIdx) {
            return ctrlIdx >= 0 && ctrlIdx < 6 && Observed[ctrlIdx];
        }

        public bool HasFullChromaticRank(int[] requiredControls) {
            if (requiredControls == null || requiredControls.Length == 0) return false;
            for (int i = 0; i < requiredControls.Length; i++) {
                if (!IsControlObserved(requiredControls[i])) return false;
            }
            int needed = Math.Min(2, requiredControls.Length);
            return DesignRank >= requiredControls.Length && ChromaticRank >= needed && !double.IsInfinity(ChromaticCond);
        }

        // Reuse a slope estimate without merging samples from different Offset/Gain settings.
        internal AdioJacobianFit Reanchor(AdioObservation anchor) {
            var fit = (AdioJacobianFit)MemberwiseClone();
            fit.AnchorState = anchor.State;
            fit.AnchorObs = anchor;
            return fit;
        }

        // Predicts [ResU_Milli, ResV_Milli, DriftYPrePct, ErrYRefPct] for a candidate state restricted to observed controls.
        public void Predict(AdioWb2State candidate, out double predU, out double predV, out double predDriftYPct, out double predErrYRefPct) {
            predU = AnchorObs.ResU_Milli;
            predV = AnchorObs.ResV_Milli;
            predDriftYPct = AnchorObs.DriftYPrePct;
            for (int c = 0; c < 6; c++) {
                int dp = candidate[c] - AnchorState[c];
                if (dp == 0 || !Observed[c]) continue;
                predU += J[0, c] * dp;
                predV += J[1, c] * dp;
                predDriftYPct += J[2, c] * dp;
            }
            // Convert predicted DriftYPrePct to predicted ErrYRefPct exactly using AnchorObs ratio:
            // Y(p) / Y_ref0 = (Y(p) / Y_pre) * (Y_pre / Y_ref0)
            // Since (1 + ErrYRef0/100) = (1 + DriftYPre/100) * (Y_pre / Y_ref0),
            // we have Y_pre / Y_ref0 = (1 + anchor.ErrYRefPct/100) / (1 + anchor.DriftYPrePct/100).
            if (!double.IsNaN(AnchorObs.ErrYRefPct)) {
                double denom = 1.0 + AnchorObs.DriftYPrePct / 100.0;
                double preToRef = Math.Abs(denom) > 1e-6 ? (1.0 + AnchorObs.ErrYRefPct / 100.0) / denom : 1.0;
                predErrYRefPct = 100.0 * ((1.0 + predDriftYPct / 100.0) * preToRef - 1.0);
            } else {
                predErrYRefPct = double.NaN;
            }
        }
    }

    // Local weighted affine Jacobian estimator with Ridge regularization, strict observed-subspace
    // restriction, and local invalidation/downweighting on regime shifts or poor trust ratios.
    public sealed class AdioLocalModel {
        readonly List<AdioObservation> history = new List<AdioObservation>();
        public int MaxWindowSize = 10;
        public double DistanceScale = 5.0;
        public double AgeDecay = 0.88;
        public double RidgeLambda = 1e-4;

        public IList<AdioObservation> History { get { return history; } }

        public void Clear() { history.Clear(); }

        public void AddObservation(AdioObservation obs) {
            if (obs == null) return;
            history.Add(obs);
        }

        // Locally downweights older distant observations after a poor trust ratio or nonlinearity spike.
        public void DownweightOlderThan(int seqCutoff, double factor) {
            double f = Science.Clamp(factor, 0.05, 1.0);
            for (int i = 0; i < history.Count; i++) {
                if (history[i].SequenceIndex < seqCutoff) {
                    history[i].TrustWeight = Math.Max(0.05, history[i].TrustWeight * f);
                }
            }
        }

        public AdioJacobianFit FitBlock(AdioObservation anchor, int[] candidateControls, AdioJacobianFit prior = null) {
            if (anchor == null) throw new ArgumentNullException("anchor");
            var fit = new AdioJacobianFit {
                AnchorState = anchor.State,
                AnchorObs = anchor,
                ActiveControls = candidateControls == null ? new int[0] : (int[])candidateControls.Clone()
            };
            if (fit.ActiveControls.Length == 0) return fit;

            // Gather most recent valid observations at the same IRE with non-zero displacement in activeControls.
            var sameLevel = new List<AdioObservation>();
            for (int i = history.Count - 1; i >= 0 && sameLevel.Count < MaxWindowSize; i--) {
                var o = history[i];
                if (Math.Abs(o.Ire - anchor.Ire) > 0.25) continue;
                if (o.State.SameAs(anchor.State)) continue;
                // Ignore points that ONLY differ in controls outside activeControls
                bool touchesActive = false;
                for (int k = 0; k < fit.ActiveControls.Length; k++) {
                    int idx = fit.ActiveControls[k];
                    if (o.State[idx] != anchor.State[idx]) { touchesActive = true; break; }
                }
                if (!touchesActive) continue;
                // Exclude points whose inactive controls differ wildly from current state (avoids cross-block contamination)
                int inactiveDist = 0;
                for (int c = 0; c < 6; c++) {
                    if (Array.IndexOf(fit.ActiveControls, c) < 0) inactiveDist += Math.Abs(o.State[c] - anchor.State[c]);
                }
                if (inactiveDist > 0) continue;
                sameLevel.Add(o);
            }
            fit.SampleCount = sameLevel.Count;
            if (sameLevel.Count == 0) return fit;

            // Compute weights per sample
            var weights = new double[sameLevel.Count];
            int latestSeq = anchor.SequenceIndex;
            for (int i = 0; i < sameLevel.Count; i++) {
                var o = sameLevel[i];
                int dist = o.State.L1Distance(anchor.State);
                int age = Math.Max(0, latestSeq - o.SequenceIndex);
                double wDist = 1.0 / (1.0 + (dist / DistanceScale) * (dist / DistanceScale));
                double wAge = Math.Pow(AgeDecay, age);
                double sig = Math.Max(0.05, o.SigmaUvMilli);
                double wNoise = 1.0 / (sig * sig + 0.10 * 0.10);
                weights[i] = Math.Max(1e-6, wDist * wAge * wNoise * o.TrustWeight);
            }

            // Identify strictly observed columns (never hallucinate unobserved controls!)
            var obsCols = new List<int>();
            for (int k = 0; k < fit.ActiveControls.Length; k++) {
                int ctrl = fit.ActiveControls[k];
                double energy = 0.0;
                for (int i = 0; i < sameLevel.Count; i++) {
                    double dp = sameLevel[i].State[ctrl] - anchor.State[ctrl];
                    energy += weights[i] * dp * dp;
                }
                if (energy > 1e-9) {
                    fit.Observed[ctrl] = true;
                    obsCols.Add(ctrl);
                }
            }
            fit.ObservedControls = obsCols.ToArray();
            int d = obsCols.Count;
            if (d == 0) return fit;

            // Build weighted design matrix W^(1/2) * S (n x d) to inspect EXACT unregularized design rank & conditioning
            int n = sameLevel.Count;
            var ws = new double[n, d];
            for (int i = 0; i < n; i++) {
                double sw = Math.Sqrt(weights[i]);
                for (int j = 0; j < d; j++) {
                    ws[i, j] = sw * (sameLevel[i].State[obsCols[j]] - anchor.State[obsCols[j]]);
                }
            }
            var designSvd = SmallLinearAlgebra.ComputeSvd(ws, 1e-4);
            fit.DesignRank = designSvd.NumericalRank;
            fit.DesignCond = designSvd.ConditionNumber;

            // Build regularized normal equations: (S^T W S + lambda I) * J_row^T = S^T W y + lambda * J_prior_row^T
            var ata = new double[d, d];
            double trace = 0.0;
            for (int r = 0; r < d; r++) {
                for (int c = 0; c < d; c++) {
                    double sum = 0.0;
                    for (int i = 0; i < n; i++) sum += ws[i, r] * ws[i, c];
                    ata[r, c] = sum;
                }
                trace += ata[r, r];
            }
            double effLambda = RidgeLambda * Math.Max(1.0, trace / d);
            for (int r = 0; r < d; r++) ata[r, r] += effLambda;
            var ataSvd = SmallLinearAlgebra.ComputeSvd(ata, 1e-10);

            for (int row = 0; row < 3; row++) {
                var rhs = new double[d];
                for (int c = 0; c < d; c++) {
                    double sum = 0.0;
                    for (int i = 0; i < n; i++) {
                        double dy = GetOutputComponent(sameLevel[i], row) - GetOutputComponent(anchor, row);
                        sum += ws[i, c] * Math.Sqrt(weights[i]) * dy;
                    }
                    double priorVal = (prior != null && prior.IsControlObserved(obsCols[c])) ? prior.J[row, obsCols[c]] : 0.0;
                    rhs[c] = sum + effLambda * priorVal;
                }
                var sol = SmallLinearAlgebra.SolveSvd(ataSvd, rhs, 1e-10);
                for (int c = 0; c < d; c++) {
                    fit.J[row, obsCols[c]] = sol[c];
                }
            }

            // Compute chromatic Jacobian SVD (top 2 rows: u', v' over observed controls)
            var jc = new double[2, d];
            for (int j = 0; j < d; j++) {
                jc[0, j] = fit.J[0, obsCols[j]];
                jc[1, j] = fit.J[1, obsCols[j]];
            }
            var jcSvd = SmallLinearAlgebra.ComputeSvd(jc, 1e-4);
            fit.ChromaticRank = jcSvd.NumericalRank;
            fit.ChromaticCond = jcSvd.ConditionNumber;

            // Weighted RMS prediction residual on local window
            double wSum = 0.0, errUvSq = 0.0, errYSq = 0.0;
            for (int i = 0; i < n; i++) {
                double pu, pv, pdy, pref;
                fit.Predict(sameLevel[i].State, out pu, out pv, out pdy, out pref);
                double du = sameLevel[i].ResU_Milli - pu;
                double dv = sameLevel[i].ResV_Milli - pv;
                double dy = sameLevel[i].DriftYPrePct - pdy;
                wSum += weights[i];
                errUvSq += weights[i] * (du * du + dv * dv);
                errYSq += weights[i] * dy * dy;
            }
            if (wSum > 0.0) {
                fit.FitResidualUvMilli = Math.Sqrt(errUvSq / wSum);
                fit.FitResidualYPct = Math.Sqrt(errYSq / wSum);
            }
            return fit;
        }

        static double GetOutputComponent(AdioObservation obs, int row) {
            if (row == 0) return obs.ResU_Milli;
            if (row == 1) return obs.ResV_Milli;
            return obs.DriftYPrePct;
        }
    }
}
