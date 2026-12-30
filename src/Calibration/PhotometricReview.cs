// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Globalization;
using System.Linq;

namespace D65Cal {
    // Opt-in SDR experiment. Keep the original result intact even when the operator accepts.
    internal static class PhotometricReview {
        internal const double WhiteLimit = 5, PassiveWhiteLossLimit = 10, TotalYLimit = 2, EotfLimit = 1.5;

        // Physical passive white attenuation at fixed backlight:
        // W_post <= W_pre (no net white luminance rise), at least one Gain channel reduced below
        // initialNative, and any Gain channel above Math.Max(0, initialNative[k]) strictly within
        // the empirically verified unclipped moderate positive allowance (e.g. firmware white-normalized R-Gain).
        internal static bool IsPassiveWhiteAttenuation(int[] initialState, int[] finalState,
            PhotometricAnchor preAnchor, PhotometricAnchor postAnchor, JointRun lastJoint) {
            if (initialState == null || finalState == null || initialState.Length < 3 || finalState.Length < 3)
                return false;
            if (preAnchor == null || postAnchor == null || !(preAnchor.White > 0.0) || !(postAnchor.White > 0.0))
                return false;
            if (postAnchor.White > preAnchor.White + 1e-6) return false;
            var posVerified = new bool[3];
            var posCeiling = new[] { int.MaxValue, int.MaxValue, int.MaxValue };
            if (lastJoint != null) {
                var runs = lastJoint.Earlier != null ? lastJoint.Earlier.Concat(new[] { lastJoint }) : new[] { lastJoint };
                foreach (var r in runs) {
                    if (r == null) continue;
                    for (int k = 0; k < 3; k++) {
                        if (r.PositiveVerified != null && k < r.PositiveVerified.Length && r.PositiveVerified[k])
                            posVerified[k] = true;
                        if (r.PositiveCeiling != null && k < r.PositiveCeiling.Length)
                            posCeiling[k] = Math.Min(posCeiling[k], r.PositiveCeiling[k]);
                    }
                }
            }
            bool anyReduced = false;
            for (int k = 0; k < 3; k++) {
                int baseCap = Math.Max(0, initialState[k]);
                if (finalState[k] > baseCap) {
                    if (!posVerified[k] ||
                        finalState[k] > baseCap + JointWb2.MaxPositiveGainAllowance ||
                        finalState[k] > posCeiling[k])
                        return false;
                }
                if (finalState[k] < initialState[k]) anyReduced = true;
            }
            return anyReduced;
        }

        internal static DomainGateCriteria FixedWbCriteria(Setup cfg, bool passiveGainAttenuation = false) {
            if (cfg != null && cfg.IsHdr10) return DomainGateCriteria.AdioHdr10Wb2PreRegistered(passiveGainAttenuation);
            if (cfg != null && cfg.IsHlg) return DomainGateCriteria.AdioHlgWb2PreRegistered(passiveGainAttenuation);
            return FixedWbCriteria(passiveGainAttenuation);
        }

        internal static DomainGateCriteria FixedWbCriteria(bool passiveGainAttenuation = false) {
            var criteria = DomainGateCriteria.AdioSdrV1PreRegistered();
            if (passiveGainAttenuation) {
                criteria.MaxWhiteLossPct = PassiveWhiteLossLimit;
                criteria.MaxWhiteRisePct = WhiteLimit;
                criteria.SymmetricWhiteLimit = false;
                criteria.AllowPassiveWhiteOffset = true;
            } else {
                criteria.MaxWhiteLossPct = WhiteLimit;
                criteria.SymmetricWhiteLimit = true;
            }
            criteria.MaxTotalYRegressionPp = TotalYLimit;
            criteria.MaxPureEotfRegressionPp = EotfLimit;
            return criteria;
        }

        public static bool Eligible(DomainVerificationResult d, int expectedCount, bool passiveGainAttenuation = false) {
            if (d == null || d.Passed || !d.PassGrayDomain || !d.PassColorDomain ||
                (d.PassDeltaWhite && d.PassTotalY && d.PassPureEotf) ||
                d.GrayCount <= 0 || d.ColorCount <= 0 || d.GrayCount + d.ColorCount != expectedCount)
                return false;
            var p = d.Photometry;
            double minWhite = passiveGainAttenuation ? -PassiveWhiteLossLimit : -WhiteLimit;
            double maxTotalY = TotalYLimit + (passiveGainAttenuation && p != null && p.DeltaWhitePct < 0.0 ? -p.DeltaWhitePct : 0.0);
            return p != null && p.LevelCount == d.GrayCount && p.Levels.Count == d.GrayCount &&
                p.DeltaWhitePct >= minWhite && p.DeltaWhitePct <= WhiteLimit &&
                p.DeltaTotalMeanAbsYPct <= maxTotalY &&
                p.DeltaPureEotfMeanAbsYPct <= EotfLimit &&
                d.PostGrayRmsDe + Math.Max(0.015, 0.55 * Math.Max(d.PreGrayNoise, d.PostGrayNoise)) < d.PreGrayRmsDe &&
                d.PostColorRmsDe <= d.PreColorRmsDe && d.PostOverallRmsDe < d.PreOverallRmsDe;
        }

        public static string Describe(DomainVerificationResult d) {
            var p = d.Photometry;
            return string.Format(CultureInfo.InvariantCulture,
                "ΔE RMS {0:F2} → {1:F2} · grigi {2:F2} → {3:F2} · colori {4:F2} → {5:F2}\n" +
                "Bianco {6:F2} → {7:F2} nit ({8:+0.00;-0.00;0}%) · variazione errore Y {9:+0.00;-0.00;0} pp · EOTF {10:+0.00;-0.00;0} pp\n",
                d.PreOverallRmsDe, d.PostOverallRmsDe, d.PreGrayRmsDe, d.PostGrayRmsDe,
                d.PreColorRmsDe, d.PostColorRmsDe, p.PreAnchor.White, p.PostAnchor.White,
                p.DeltaWhitePct, p.DeltaTotalMeanAbsYPct, p.DeltaPureEotfMeanAbsYPct)
                + string.Join("\n", d.RejectionReasons.Concat(d.Warnings));
        }

        public static string Prompt(DomainVerificationResult candidate, DomainVerificationResult final) {
            return "Candidata\n" + Describe(candidate) + "\n\nConferma\n" + Describe(final) +
                "\n\nErrore Y rispetto al riferimento iniziale, prima → conferma\n" +
                string.Join("\n", final.Photometry.Levels.Select(l => string.Format(CultureInfo.InvariantCulture,
                    "{0}    {1:+0.00;-0.00;0}% → {2:+0.00;-0.00;0}%", l.Name, l.TotalErrPrePct, l.TotalErrPostPct))) +
                "\n\nMantenere la calibrazione con avviso?\nSì = mantieni · No = ripristina il backup";
        }
    }
}
