// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Globalization;
using System.Linq;

namespace D65Cal {
    // Opt-in SDR experiment. Keep the original result intact even when the operator accepts.
    internal static class PhotometricReview {
        internal const double WhiteLimit = 5, PassiveWhiteLossLimit = 10, TotalYLimit = 2, EotfLimit = 1.5;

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
                "ΔE00 RMS {0:F2} → {1:F2} · grigi {2:F2} → {3:F2} · colori {4:F2} → {5:F2}\n" +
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
