// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;

namespace D65Cal {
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

    // Shared local photometric limits and independent verification criteria.
    public sealed class AdioGuards {
        public double MaxLocalY80DriftPct = 2.5;
        public double MaxLocalY30DriftPct = 3.5;
        public double MaxWhiteLossPct = 2.0;
        public double MaxPureEotfRegressionPp = 0.5;
        public double MaxTotalYRegressionPp = 0.5;
        public double ProactiveGTriggerTotalYDeltaPp = 0.5;

        // Chromatic stop targets in milli-u'v' (1000 * CIE 1976 delta u'v').
        public double TargetUv80Milli = 1.2;
        public double TargetUv30Milli = 2.0;
        public int MaxPhysicalMoves = 24;
        public int MaxPatchReads = 36;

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
    }
}
