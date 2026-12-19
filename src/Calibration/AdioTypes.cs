// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace D65Cal {
    public enum AdioStopReason {
        None = 0,
        TargetReached = 1,
        NoiseLimited = 2,
        PhotometricGuardLimit = 3,
        LatticeStalled = 4,
        ModelUnreliable = 5,
        BudgetExhausted = 6,
        Cancelled = 7,
        InstabilityLimit = 8,
        FallbackCompleted = 9
    }

    public enum AdioGreenTrigger {
        None = 0,
        RegisterBoundSaturation = 1,
        PhotometricGuardPressure = 2,
        LatticeStallAboveTarget = 3
    }

    public enum AdioLocalGuardMode {
        CompliantBand = 0,
        ProgressiveRecovery = 1
    }

    // Explicit separation of the three distinct local photometric quantities:
    //   1. ErrYRefPct        = 100 * (Y / Y_ref,0 - 1)          (error vs frozen target W0,B0)
    //   2. DriftYPrePct      = 100 * (Y / Y_pre   - 1)          (shift vs initial WB2 baseline Y_pre)
    //   3. DeltaAbsErrYRefPp = |ErrYRefPct| - |ErrYRefPct_pre|  (regression of absolute target error)
    public sealed class AdioLocalGuardEval {
        public AdioLocalGuardMode Mode;
        public double ErrYRefPct;
        public double DriftYPrePct;
        public double DeltaAbsErrYRefPp;
        public bool DriftOk;
        public bool TargetOrRecoveryOk;
        public bool StrictRegressionOk;
        public bool HardAcceptable;
        public bool StrictAcceptable;
    }

    // Immutable pre-registered experimental contract for ADIO v1 SDR WB2.
    // Must NEVER be altered retroactively to make a benchmark pass.
    public sealed class AdioGuards {
        public double MaxLocalY80DriftPct = 2.5;
        public double MaxLocalY30DriftPct = 3.5;
        public double MaxWhiteLossPct = 2.0;
        public double MaxPureEotfRegressionPp = 0.5;
        public double MaxTotalYRegressionPp = 0.5;

        // Proactive internal trigger aligned with MaxTotalYRegressionPp (+0.5 pp):
        // activates conditional G before settling in an R/B-only region that Stage 5 would reject.
        public double ProactiveGTriggerTotalYDeltaPp = 0.5;

        // Chromatic stop targets in milli-u'v' (1000 * CIE 1976 delta u'v').
        public double TargetUv80Milli = 1.2;
        public double TargetUv30Milli = 2.0;
        public double NoiseStopMultiplier = 1.5;

        // Trust region and conditioning parameters.
        public int InitialTrustRadius = 4;
        public int MaxTrustRadius = 8;
        public int BootstrapStep = 2;
        public double MaxConditionNumber = 25.0;
        public int MaxPhysicalMoves = 24;
        public int MaxPatchReads = 36;
        public int MaxRefinementMoves = 4;

        internal AdioGuards Copy() { return (AdioGuards)MemberwiseClone(); }

        public static AdioGuards PreRegisteredSdrV1() {
            return new AdioGuards();
        }

        public static AdioLocalGuardMode DetermineLocalGuardMode(double initErrYRefPct, double localYGuardPct) {
            if (double.IsNaN(initErrYRefPct)) return AdioLocalGuardMode.CompliantBand;
            return Math.Abs(initErrYRefPct) > localYGuardPct + 1e-9
                ? AdioLocalGuardMode.ProgressiveRecovery
                : AdioLocalGuardMode.CompliantBand;
        }

        public double StrictTotalYDeltaLimit(bool isHigh, double localYGuardPct) {
            return isHigh
                ? ProactiveGTriggerTotalYDeltaPp
                : Math.Min(localYGuardPct, 2.5 * ProactiveGTriggerTotalYDeltaPp);
        }

        public AdioLocalGuardEval EvaluateLocalPhotometry(
            double errYRefPct, double driftYPrePct, double initErrYRefPct,
            double localYGuardPct, bool isHigh, bool enforceStrictTotalY, double noisePadPct) {

            double pad = Math.Max(0.0, noisePadPct);
            double initAbs = double.IsNaN(initErrYRefPct) ? double.NaN : Math.Abs(initErrYRefPct);
            var mode = DetermineLocalGuardMode(initErrYRefPct, localYGuardPct);
            double deltaAbs = (!double.IsNaN(errYRefPct) && !double.IsNaN(initAbs))
                ? (Math.Abs(errYRefPct) - initAbs)
                : double.NaN;

            bool driftOk = Math.Abs(driftYPrePct) <= localYGuardPct + pad + 1e-9;
            double strictLim = StrictTotalYDeltaLimit(isHigh, localYGuardPct);

            bool targetOrRecoveryOk;
            bool strictRegOk;
            if (double.IsNaN(errYRefPct) || double.IsNaN(initAbs)) {
                targetOrRecoveryOk = true;
                strictRegOk = true;
            } else if (mode == AdioLocalGuardMode.CompliantBand) {
                // Initially compliant vs frozen target (|e_Y,ref,pre| <= delta_Y):
                // must remain inside ±delta_Y vs frozen target AND within ±delta_Y vs Y_pre,
                // and under strict mode must not regress |e_Y,ref| beyond strictLim.
                targetOrRecoveryOk = Math.Abs(errYRefPct) <= localYGuardPct + pad + 1e-9;
                strictRegOk = !enforceStrictTotalY || (deltaAbs <= strictLim + pad + 1e-9);
            } else {
                // Initially non-compliant vs frozen target (e.g., 30% IRE at +10.92% vs ±3.5%):
                // explicit progressive-recovery policy — allow moves that reach target compliance
                // or do not regress |e_Y,ref| (DeltaAbsErrYRefPp <= 0 + pad), while still bounding
                // local excursion |DriftYPrePct| <= delta_Y.
                bool nowCompliant = Math.Abs(errYRefPct) <= localYGuardPct + pad + 1e-9;
                bool nonRegressing = deltaAbs <= pad + 1e-9;
                targetOrRecoveryOk = nowCompliant || nonRegressing;
                strictRegOk = targetOrRecoveryOk;
            }

            bool hardOk = driftOk && targetOrRecoveryOk;
            bool strictOk = hardOk && strictRegOk;
            return new AdioLocalGuardEval {
                Mode = mode,
                ErrYRefPct = errYRefPct,
                DriftYPrePct = driftYPrePct,
                DeltaAbsErrYRefPp = deltaAbs,
                DriftOk = driftOk,
                TargetOrRecoveryOk = targetOrRecoveryOk,
                StrictRegressionOk = strictRegOk,
                HardAcceptable = hardOk,
                StrictAcceptable = strictOk
            };
        }

        public DomainGateCriteria ToDomainGateCriteria() {
            return new DomainGateCriteria {
                MaxWhiteLossPct = MaxWhiteLossPct,
                MaxTotalYRegressionPp = MaxTotalYRegressionPp,
                MaxPureEotfRegressionPp = MaxPureEotfRegressionPp,
                MaxColorDeRegression = 0.35,
                RequireGrayImprovement = true,
                EnforcePhotometricGuards = true
            };
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "maxLocalY80DriftPct", MaxLocalY80DriftPct },
                { "maxLocalY30DriftPct", MaxLocalY30DriftPct },
                { "maxWhiteLossPct", MaxWhiteLossPct },
                { "maxPureEotfRegressionPp", MaxPureEotfRegressionPp },
                { "maxTotalYRegressionPp", MaxTotalYRegressionPp },
                { "proactiveGTriggerTotalYDeltaPp", ProactiveGTriggerTotalYDeltaPp },
                { "targetUv80Milli", TargetUv80Milli },
                { "targetUv30Milli", TargetUv30Milli },
                { "noiseStopMultiplier", NoiseStopMultiplier },
                { "initialTrustRadius", InitialTrustRadius },
                { "maxTrustRadius", MaxTrustRadius },
                { "bootstrapStep", BootstrapStep },
                { "maxConditionNumber", MaxConditionNumber },
                { "maxPhysicalMoves", MaxPhysicalMoves },
                { "maxRefinementMoves", MaxRefinementMoves },
                { "maxPatchReads", MaxPatchReads }
            };
        }
    }

    // Immutable integer state for the 6 WB2 controls:
    // [0]=R-Gain, [1]=G-Gain, [2]=B-Gain, [3]=R-Offset, [4]=G-Offset, [5]=B-Offset.
    public sealed class AdioWb2State {
        readonly int[] values;
        readonly int[] minBounds;
        readonly int[] maxBounds;

        public AdioWb2State(int[] vals, int[] minB, int[] maxB) {
            if (vals == null || vals.Length != 6) throw new ArgumentException("Stato WB2 richiede esattamente 6 registri.", "vals");
            if (minB == null || minB.Length != 6) throw new ArgumentException("MinBounds WB2 richiede 6 elementi.", "minB");
            if (maxB == null || maxB.Length != 6) throw new ArgumentException("MaxBounds WB2 richiede 6 elementi.", "maxB");
            values = (int[])vals.Clone();
            minBounds = (int[])minB.Clone();
            maxBounds = (int[])maxB.Clone();
            for (int i = 0; i < 6; i++) {
                if (minBounds[i] > maxBounds[i]) throw new ArgumentException("Bounds WB2 invalidi all'indice " + i);
                if (values[i] < minBounds[i]) values[i] = minBounds[i];
                if (values[i] > maxBounds[i]) values[i] = maxBounds[i];
            }
        }

        public int this[int index] { get { return values[index]; } }
        public int MinBound(int index) { return minBounds[index]; }
        public int MaxBound(int index) { return maxBounds[index]; }
        public int[] ToArray() { return (int[])values.Clone(); }

        public AdioWb2State WithDelta(int[] delta) {
            if (delta == null || delta.Length != 6) throw new ArgumentException("Delta WB2 richiede 6 elementi.", "delta");
            var next = new int[6];
            for (int i = 0; i < 6; i++) {
                int v = values[i] + delta[i];
                if (v < minBounds[i]) v = minBounds[i];
                if (v > maxBounds[i]) v = maxBounds[i];
                next[i] = v;
            }
            return new AdioWb2State(next, minBounds, maxBounds);
        }

        public AdioWb2State WithSingle(int index, int newValue) {
            var next = (int[])values.Clone();
            if (newValue < minBounds[index]) newValue = minBounds[index];
            if (newValue > maxBounds[index]) newValue = maxBounds[index];
            next[index] = newValue;
            return new AdioWb2State(next, minBounds, maxBounds);
        }

        public bool SameAs(AdioWb2State other) {
            if (other == null) return false;
            for (int i = 0; i < 6; i++) {
                if (values[i] != other.values[i]) return false;
            }
            return true;
        }

        public int ChangedCount(AdioWb2State other) {
            if (other == null) return 6;
            int cnt = 0;
            for (int i = 0; i < 6; i++) if (values[i] != other.values[i]) cnt++;
            return cnt;
        }

        public int L1Distance(AdioWb2State other) {
            if (other == null) return int.MaxValue;
            int sum = 0;
            for (int i = 0; i < 6; i++) sum += Math.Abs(values[i] - other.values[i]);
            return sum;
        }

        public bool IsAtBound(int index) {
            return values[index] <= minBounds[index] || values[index] >= maxBounds[index];
        }

        public override string ToString() {
            return string.Format(CultureInfo.InvariantCulture,
                "G({0},{1},{2}) O({3},{4},{5})",
                values[0], values[1], values[2], values[3], values[4], values[5]);
        }
    }

    // Per-patch physical measurement with exact 1st-order analytical propagation
    // of the 3x3 replica XYZ covariance onto CIE 1976 (u', v') and luminance Y.
    public sealed class AdioObservation {
        public AdioWb2State State;
        public double Ire;
        public int SequenceIndex;
        public V MeanXyz;
        public double TargetY;
        public V TargetUv;
        public V MeasuredUv;

        // Signed chromatic residual in milli-u'v': 1000 * (u' - u'_t, v' - v'_t).
        public double ResU_Milli;
        public double ResV_Milli;
        public double ResUvNorm_Milli;

        // Photometric tracking error vs frozen reference Y_ref,0 (%).
        public double ErrYRefPct;
        // Photometric drift vs pre-WB2 baseline Y_pre (%).
        public double DriftYPrePct;
        public double DeltaE;
        public V BalanceRgbPct;

        // Propagated standard errors of the sample mean from raw XYZ replicas.
        public int ReplicaCount;
        public double[,] CovXyzMean;   // 3x3 covariance of sample mean XYZ
        public double[,] CovUvMean;    // 2x2 covariance of sample mean (u', v') in raw u'v' units
        public double SigmaUMilli;
        public double SigmaVMilli;
        public double SigmaUvMilli;
        public double SigmaY;
        public double SigmaYPct;
        public double TrustWeight = 1.0;

        public static AdioObservation FromReading(AdioWb2State state, double ire, int seqIdx, Reading r, double baselineYPre) {
            if (state == null) throw new ArgumentNullException("state");
            if (r == null) throw new ArgumentNullException("r");
            return FromRawReplicas(state, ire, seqIdx, r.Raw, r.P.Target.Y, r.TargetUV, r.Delta, r.Balance, baselineYPre);
        }

        public static AdioObservation FromRawReplicas(
            AdioWb2State state, double ire, int seqIdx, V[] raw,
            double targetY, V targetUv, double deltaE, V balancePct, double baselineYPre) {
            if (state == null) throw new ArgumentNullException("state");
            if (raw == null || raw.Length == 0) throw new ArgumentException("Almeno una replica XYZ richiesta.", "raw");

            int n = raw.Length;
            V mean = new V(0, 0, 0);
            for (int i = 0; i < n; i++) mean = mean + raw[i];
            mean = mean * (1.0 / n);

            V uv = Science.UV(mean);
            var covXyz = new double[3, 3];
            if (n >= 2) {
                double invDen = 1.0 / ((double)(n - 1) * (double)n);
                for (int k = 0; k < n; k++) {
                    double dx = raw[k].X - mean.X;
                    double dy = raw[k].Y - mean.Y;
                    double dz = raw[k].Z - mean.Z;
                    covXyz[0, 0] += dx * dx * invDen;
                    covXyz[0, 1] += dx * dy * invDen;
                    covXyz[0, 2] += dx * dz * invDen;
                    covXyz[1, 1] += dy * dy * invDen;
                    covXyz[1, 2] += dy * dz * invDen;
                    covXyz[2, 2] += dz * dz * invDen;
                }
                covXyz[1, 0] = covXyz[0, 1];
                covXyz[2, 0] = covXyz[0, 2];
                covXyz[2, 1] = covXyz[1, 2];
            }

            var covUv = PropagateXyzCovarianceToUv(mean, covXyz);
            double varU = Math.Max(0.0, covUv[0, 0]);
            double varV = Math.Max(0.0, covUv[1, 1]);
            double sigmaU = 1000.0 * Math.Sqrt(varU);
            double sigmaV = 1000.0 * Math.Sqrt(varV);
            double sigmaUv = 1000.0 * Math.Sqrt(varU + varV);
            double sigmaY = Math.Sqrt(Math.Max(0.0, covXyz[1, 1]));
            double sigmaYPct = mean.Y > 1e-6 ? 100.0 * sigmaY / mean.Y : 0.0;

            double ru = 1000.0 * (uv.X - targetUv.X);
            double rv = 1000.0 * (uv.Y - targetUv.Y);
            double normUv = Math.Sqrt(ru * ru + rv * rv);
            double errYRef = targetY > 1e-9 ? 100.0 * (mean.Y / targetY - 1.0) : double.NaN;
            double baseY = (!double.IsNaN(baselineYPre) && baselineYPre > 1e-9) ? baselineYPre : mean.Y;
            double driftYPre = baseY > 1e-9 ? 100.0 * (mean.Y / baseY - 1.0) : 0.0;

            return new AdioObservation {
                State = state,
                Ire = ire,
                SequenceIndex = seqIdx,
                MeanXyz = mean,
                TargetY = targetY,
                TargetUv = targetUv,
                MeasuredUv = uv,
                ResU_Milli = ru,
                ResV_Milli = rv,
                ResUvNorm_Milli = normUv,
                ErrYRefPct = errYRef,
                DriftYPrePct = driftYPre,
                DeltaE = deltaE,
                BalanceRgbPct = balancePct,
                ReplicaCount = n,
                CovXyzMean = covXyz,
                CovUvMean = covUv,
                SigmaUMilli = sigmaU,
                SigmaVMilli = sigmaV,
                SigmaUvMilli = sigmaUv,
                SigmaY = sigmaY,
                SigmaYPct = sigmaYPct
            };
        }

        // Exact analytical 1st-order Jacobian of CIE 1976 (u', v') w.r.t. (X, Y, Z):
        //   D = X + 15Y + 3Z
        //   u' = 4X / D   => du'/dX = 4(15Y+3Z)/D^2, du'/dY = -60X/D^2, du'/dZ = -12X/D^2
        //   v' = 9Y / D   => dv'/dX = -9Y/D^2,       dv'/dY = 9(X+3Z)/D^2, dv'/dZ = -27Y/D^2
        public static double[,] PropagateXyzCovarianceToUv(V meanXyz, double[,] covXyz) {
            var outCov = new double[2, 2];
            double d = meanXyz.X + 15.0 * meanXyz.Y + 3.0 * meanXyz.Z;
            if (d <= 1e-12 || double.IsNaN(d) || double.IsInfinity(d) || covXyz == null) return outCov;
            double invD2 = 1.0 / (d * d);
            var g = new double[2, 3];
            g[0, 0] = 4.0 * (15.0 * meanXyz.Y + 3.0 * meanXyz.Z) * invD2;
            g[0, 1] = -60.0 * meanXyz.X * invD2;
            g[0, 2] = -12.0 * meanXyz.X * invD2;
            g[1, 0] = -9.0 * meanXyz.Y * invD2;
            g[1, 1] = 9.0 * (meanXyz.X + 3.0 * meanXyz.Z) * invD2;
            g[1, 2] = -27.0 * meanXyz.Y * invD2;

            // G * Sigma_XYZ * G^T
            var tmp = new double[2, 3];
            for (int i = 0; i < 2; i++) {
                for (int j = 0; j < 3; j++) {
                    tmp[i, j] = g[i, 0] * covXyz[0, j] + g[i, 1] * covXyz[1, j] + g[i, 2] * covXyz[2, j];
                }
            }
            for (int i = 0; i < 2; i++) {
                for (int j = 0; j < 2; j++) {
                    outCov[i, j] = tmp[i, 0] * g[j, 0] + tmp[i, 1] * g[j, 1] + tmp[i, 2] * g[j, 2];
                }
            }
            return outCov;
        }
    }

    public sealed class AdioMoveRecord {
        public int MoveIndex;
        public string Phase;
        public double Ire;
        public string Kind; // Bootstrap, AdioLattice, GreenProbe, SecantFallback, CrossCheck, Refine
        public int[] StateBefore;
        public int[] StateCandidate;
        public bool Accepted;
        public string Reason;
        public double WhiteNit = double.NaN;
        public double JointUvMilli = double.NaN;
        public double BeforeUvMilli;
        public double PredictedUvMilli;
        public double ObservedUvMilli;
        public double BeforeDriftYPct;
        public double PredictedDriftYPct;
        public double ObservedDriftYPct;
        public double BeforeErrYRefPct = double.NaN;
        public double PredictedErrYRefPct = double.NaN;
        public double ObservedErrYRefPct = double.NaN;
        public double ObservedDeltaAbsErrYRefPp = double.NaN;
        public string LocalGuardMode = "";
        public double TrustRatioRho;
        public double VectorCoherenceError = double.NaN;
        public double CosineAlignment = double.NaN;

        // Both displacement vectors start at the same measured residual, in 1000 * (u', v').
        // Diagnostics only: missing predictions or discarded readings must not look like perfect fits.
        internal void SetVectorDiagnostics(AdioObservation before, double predU, double predV, AdioObservation observed) {
            VectorCoherenceError = CosineAlignment = double.NaN;
            if (before == null || observed == null) return;
            double pu = predU - before.ResU_Milli, pv = predV - before.ResV_Milli;
            double ou = observed.ResU_Milli - before.ResU_Milli, ov = observed.ResV_Milli - before.ResV_Milli;
            double predictedLength = Math.Sqrt(pu * pu + pv * pv);
            double observedLength = Math.Sqrt(ou * ou + ov * ov);
            if (double.IsNaN(predictedLength) || double.IsInfinity(predictedLength)
                || double.IsNaN(observedLength) || double.IsInfinity(observedLength)) return;

            double du = ou - pu, dv = ov - pv;
            VectorCoherenceError = Math.Sqrt(du * du + dv * dv);
            // Direction is undefined for a zero displacement, even if the absolute error is known.
            if (predictedLength <= 1e-12 || observedLength <= 1e-12) return;
            CosineAlignment = Science.Clamp((pu * ou + pv * ov) / (predictedLength * observedLength), -1.0, 1.0);
        }
        public int TrustRadiusDelta;
        public double ConditionNumber;
        public int ModelRank;
        public bool GreenActive;
        public string GreenTrigger;

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "moveIndex", MoveIndex },
                { "phase", Phase },
                { "ire", Ire },
                { "kind", Kind },
                { "stateBefore", StateBefore },
                { "stateCandidate", StateCandidate },
                { "accepted", Accepted },
                { "reason", Reason },
                { "whiteNit", Clean(WhiteNit) },
                { "jointUvMilli", Clean(JointUvMilli) },
                { "beforeUvMilli", Clean(BeforeUvMilli) },
                { "predictedUvMilli", Clean(PredictedUvMilli) },
                { "observedUvMilli", Clean(ObservedUvMilli) },
                { "beforeDriftYPct", Clean(BeforeDriftYPct) },
                { "predictedDriftYPct", Clean(PredictedDriftYPct) },
                { "observedDriftYPct", Clean(ObservedDriftYPct) },
                { "beforeErrYRefPct", Clean(BeforeErrYRefPct) },
                { "predictedErrYRefPct", Clean(PredictedErrYRefPct) },
                { "observedErrYRefPct", Clean(ObservedErrYRefPct) },
                { "observedDeltaAbsErrYRefPp", Clean(ObservedDeltaAbsErrYRefPp) },
                { "localGuardMode", LocalGuardMode },
                { "rho", Clean(TrustRatioRho) },
                { "vectorCoherenceError", Clean(VectorCoherenceError) },
                { "cosineAlignment", Clean(CosineAlignment) },
                { "trustRadius", TrustRadiusDelta },
                { "cond", Clean(ConditionNumber) },
                { "rank", ModelRank },
                { "greenActive", GreenActive },
                { "greenTrigger", GreenTrigger }
            };
        }
    }

    public sealed class AdioTelemetry {
        public string Algorithm = "ADIO-v1.2-WB2-SDR";
        public double HighIre;
        public double LowIre;
        public AdioGuards Guards;
        public int[] InitialState;
        public int[] FinalState;
        public AdioStopReason HighStopReason;
        public AdioStopReason LowStopReason;
        public AdioStopReason OverallStopReason;
        public AdioLocalGuardMode HighLocalGuardMode;
        public AdioLocalGuardMode LowLocalGuardMode;
        public bool HighGreenActivated;
        public AdioGreenTrigger HighGreenTrigger;
        public bool LowGreenActivated;
        public AdioGreenTrigger LowGreenTrigger;
        public bool UsedSecantFallback;
        public int PhysicalMoves;
        public int AcceptedMoves;
        public int RejectedMoves;
        public int UnstableDrops;
        public int PatchReads;
        public int CandidateProbes;
        public int BaselineAndCrossReads;
        public int White100Reads;
        public int Cycles;
        public int WhiteRejections;
        public int Recoveries;
        public int WarmProbes;
        public int WarmFallbacks;
        public int ActualRegisterWrites;
        public double InitialUv80Milli = double.NaN;
        public double FinalUv80Milli = double.NaN;
        public double InitialUv30Milli = double.NaN;
        public double FinalUv30Milli = double.NaN;
        public double InitialErrYRef80Pct = double.NaN;
        public double FinalErrYRef80Pct = double.NaN;
        public double InitialErrYRef30Pct = double.NaN;
        public double FinalErrYRef30Pct = double.NaN;
        public double FinalDriftY80Pct = double.NaN;
        public double FinalDriftY30Pct = double.NaN;
        public double InitialWhiteNit = double.NaN;
        public double FinalWhiteNit = double.NaN;
        public double DeltaWhitePct = double.NaN;
        public List<AdioMoveRecord> Moves = new List<AdioMoveRecord>();

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "algorithm", Algorithm },
                { "highIre", HighIre },
                { "lowIre", LowIre },
                { "guards", Guards == null ? null : Guards.ToDto() },
                { "initialState", InitialState },
                { "finalState", FinalState },
                { "highStopReason", HighStopReason.ToString() },
                { "lowStopReason", LowStopReason.ToString() },
                { "overallStopReason", OverallStopReason.ToString() },
                { "highLocalGuardMode", HighLocalGuardMode.ToString() },
                { "lowLocalGuardMode", LowLocalGuardMode.ToString() },
                { "highGreenActivated", HighGreenActivated },
                { "highGreenTrigger", HighGreenTrigger.ToString() },
                { "lowGreenActivated", LowGreenActivated },
                { "lowGreenTrigger", LowGreenTrigger.ToString() },
                { "usedSecantFallback", UsedSecantFallback },
                { "physicalMoves", PhysicalMoves },
                { "acceptedMoves", AcceptedMoves },
                { "rejectedMoves", RejectedMoves },
                { "unstableDrops", UnstableDrops },
                { "patchReads", PatchReads },
                { "candidateProbes", CandidateProbes },
                { "baselineAndCrossReads", BaselineAndCrossReads },
                { "white100Reads", White100Reads },
                { "cycles", Cycles },
                { "whiteRejections", WhiteRejections },
                { "recoveries", Recoveries },
                { "warmProbes", WarmProbes },
                { "warmFallbacks", WarmFallbacks },
                { "actualRegisterWrites", ActualRegisterWrites },
                { "initialUv80Milli", Clean(InitialUv80Milli) },
                { "finalUv80Milli", Clean(FinalUv80Milli) },
                { "initialUv30Milli", Clean(InitialUv30Milli) },
                { "finalUv30Milli", Clean(FinalUv30Milli) },
                { "initialErrYRef80Pct", Clean(InitialErrYRef80Pct) },
                { "finalErrYRef80Pct", Clean(FinalErrYRef80Pct) },
                { "initialErrYRef30Pct", Clean(InitialErrYRef30Pct) },
                { "finalErrYRef30Pct", Clean(FinalErrYRef30Pct) },
                { "finalDriftY80Pct", Clean(FinalDriftY80Pct) },
                { "finalDriftY30Pct", Clean(FinalDriftY30Pct) },
                { "initialWhiteNit", Clean(InitialWhiteNit) },
                { "finalWhiteNit", Clean(FinalWhiteNit) },
                { "deltaWhitePct", Clean(DeltaWhitePct) },
                { "moves", Moves.Select(m => m.ToDto()).ToArray() }
            };
        }
    }
}
