// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace D65Cal {
    public sealed class DiscoveryReport {
        public SignalStandard Standard;
        public double MeasuredPeakNit = double.NaN;
        public double MeasuredBlackNit = double.NaN;
        public bool BlackBelowFloor;
        public double EstimatedRollOffKneeNit = double.NaN;
        public double RecommendedLinearPeakNit = double.NaN;
        public double LinearZoneMapePct = double.NaN;
        public double HlgTargetGamma = double.NaN;
        public double HlgEmpiricalGamma = double.NaN;
        public double HlgDiffuse75Nit = double.NaN;
        public double HlgDiffuse75PctOfPeak = double.NaN;
        public double HlgHighlightCompressionPct = double.NaN;
        public List<Reading> Readings = new List<Reading>();
        public string Summary = "";

        static object Clean(double v) {
            return double.IsNaN(v) || double.IsInfinity(v) ? (object)null : Math.Round(v, 5);
        }

        public Dictionary<string, object> ToDto() {
            return new Dictionary<string, object> {
                { "standard", Standard.ToString() },
                { "measuredPeakNit", Clean(MeasuredPeakNit) },
                { "measuredBlackNit", Clean(MeasuredBlackNit) },
                { "blackBelowFloor", BlackBelowFloor },
                { "estimatedRollOffKneeNit", Clean(EstimatedRollOffKneeNit) },
                { "recommendedLinearPeakNit", Clean(RecommendedLinearPeakNit) },
                { "linearZoneMapePct", Clean(LinearZoneMapePct) },
                { "hlgTargetGamma", Clean(HlgTargetGamma) },
                { "hlgEmpiricalGamma", Clean(HlgEmpiricalGamma) },
                { "hlgDiffuse75Nit", Clean(HlgDiffuse75Nit) },
                { "hlgDiffuse75PctOfPeak", Clean(HlgDiffuse75PctOfPeak) },
                { "hlgHighlightCompressionPct", Clean(HlgHighlightCompressionPct) },
                { "summary", Summary ?? "" }
            };
        }
    }

    public static class DiscoveryAnalyzer {
        public static DiscoveryReport Analyze(Setup cfg, IEnumerable<Reading> readings) {
            var inv = CultureInfo.InvariantCulture;
            var rep = new DiscoveryReport {
                Standard = cfg != null ? cfg.Standard : SignalStandard.Sdr
            };
            if (cfg == null || readings == null) return rep;

            var rows = readings
                .Where(r => r != null && r.P != null && r.P.Grey
                    && (r.IsPhotometricValid || r.Quality == ReadingQuality.BelowMeterFloor)
                    && !double.IsNaN(r.XYZ.Y) && !double.IsInfinity(r.XYZ.Y))
                .ToList();
            rep.Readings = rows;
            if (rows.Count == 0) {
                rep.Summary = "Discovery: nessuna lettura grigia valida.";
                return rep;
            }

            double blackCode = cfg.Code(0);
            var blackRow = rows.FirstOrDefault(r => r.P.Codes.Max <= blackCode + 1e-6);
            if (blackRow != null) {
                rep.MeasuredBlackNit = blackRow.XYZ.Y;
                rep.BlackBelowFloor = blackRow.Quality == ReadingQuality.BelowMeterFloor || blackRow.XYZ.Y < cfg.Floor;
            }

            var validBright = rows.Where(r => r.IsPhotometricValid && r.Flag == "" && r.XYZ.Y > 0.0).ToList();
            if (cfg.IsHlg) {
                var peak100 = validBright.FirstOrDefault(r => !double.IsNaN(r.P.Ire) && r.P.Ire >= 99.5);
                if (peak100 != null) rep.MeasuredPeakNit = peak100.XYZ.Y;
            } else if (validBright.Count > 0) {
                rep.MeasuredPeakNit = validBright.Max(r => r.XYZ.Y);
            }

            if (cfg.IsHdr10) {
                rep.EstimatedRollOffKneeNit = Metrics.EstimateHdrRollOff(rows);
                if (!double.IsNaN(rep.EstimatedRollOffKneeNit)) {
                    double rec = Math.Floor((0.90 * rep.EstimatedRollOffKneeNit) / 50.0) * 50.0;
                    rep.RecommendedLinearPeakNit = Science.Clamp(rec, 200.0, 1000.0);
                } else if (!double.IsNaN(rep.MeasuredPeakNit) && rep.MeasuredPeakNit > 200.0) {
                    double rec = Math.Floor((0.85 * rep.MeasuredPeakNit) / 50.0) * 50.0;
                    rep.RecommendedLinearPeakNit = Science.Clamp(rec, 200.0, 1000.0);
                }

                double linCap = !double.IsNaN(rep.RecommendedLinearPeakNit) ? Math.Min(220.0, rep.RecommendedLinearPeakNit) : 220.0;
                var linRows = validBright.Where(r => r.P.Target.Y >= 50.0 && r.P.Target.Y <= linCap).ToList();
                if (linRows.Count > 0) {
                    rep.LinearZoneMapePct = linRows.Average(r => Math.Abs(r.XYZ.Y / r.P.Target.Y - 1.0) * 100.0);
                }

                string kneeTxt = double.IsNaN(rep.EstimatedRollOffKneeNit)
                    ? "non rilevato"
                    : string.Format(inv, "~{0:0} nit", rep.EstimatedRollOffKneeNit);
                string recTxt = double.IsNaN(rep.RecommendedLinearPeakNit)
                    ? "—"
                    : string.Format(inv, "{0:0} nit", rep.RecommendedLinearPeakNit);
                string peakTxt = double.IsNaN(rep.MeasuredPeakNit)
                    ? "—"
                    : string.Format(inv, "{0:0} nit", rep.MeasuredPeakNit);
                rep.Summary = string.Format(inv,
                    "Discovery HDR10 · Picco {0} · Ginocchio {1} · Consigliato HdrLinearPeak = {2}",
                    peakTxt, kneeTxt, recTxt);
                return rep;
            }

            if (cfg.IsHlg) {
                double lw = rep.MeasuredPeakNit;
                if (!double.IsNaN(lw) && lw > 5.0) {
                    double lb = (!double.IsNaN(rep.MeasuredBlackNit) && rep.MeasuredBlackNit >= 0.0 && rep.MeasuredBlackNit < lw * 0.15)
                        ? rep.MeasuredBlackNit : 0.0;
                    rep.HlgTargetGamma = Science.HlgSystemGamma(lw);

                    var r75 = validBright.FirstOrDefault(r => !double.IsNaN(r.P.Ire) && Math.Abs(r.P.Ire - 75.0) <= 1.0);
                    if (r75 != null) {
                        rep.HlgDiffuse75Nit = r75.XYZ.Y;
                        rep.HlgDiffuse75PctOfPeak = 100.0 * r75.XYZ.Y / lw;
                    }

                    // Least-squares fit of BT.2100-2 system gamma on 25..85% HLG with 2 beta refinement passes
                    double gEst = rep.HlgTargetGamma;
                    var fitPts = validBright
                        .Where(r => !double.IsNaN(r.P.Ire) && r.P.Ire >= 25.0 && r.P.Ire <= 85.0 && r.XYZ.Y > 0.0 && r.XYZ.Y < lw * 0.999)
                        .ToList();
                    if (fitPts.Count >= 2) {
                        for (int iter = 0; iter < 2; iter++) {
                            double beta = Science.HlgBlackLift(lb, lw, gEst);
                            double num = 0.0, den = 0.0;
                            for (int i = 0; i < fitPts.Count; i++) {
                                double ePrime = Science.Clamp(Patch.EffectiveSignal(cfg, fitPts[i].P.Codes).Y, 0.0, 1.0);
                                double es = Science.HlgOetfInverse((1.0 - beta) * ePrime + beta);
                                if (es <= 1e-6 || es >= 0.999) continue;
                                double x = Math.Log(es);
                                double y = Math.Log(fitPts[i].XYZ.Y / lw);
                                num += x * y;
                                den += x * x;
                            }
                            if (den > 1e-9) gEst = Science.Clamp(num / den, 0.70, 2.20);
                        }
                        rep.HlgEmpiricalGamma = gEst;
                    }

                    var r95 = validBright.FirstOrDefault(r => !double.IsNaN(r.P.Ire) && Math.Abs(r.P.Ire - 95.0) <= 1.0);
                    if (r95 != null) {
                        double e95 = Science.Clamp(Patch.EffectiveSignal(cfg, r95.P.Codes).Y, 0.0, 1.0);
                        double yRef95 = Science.HlgEotf(e95, lw, lb, rep.HlgTargetGamma);
                        if (yRef95 > 0.0) {
                            rep.HlgHighlightCompressionPct = 100.0 * (r95.XYZ.Y / yRef95 - 1.0);
                        }
                    }

                    rep.Summary = string.Format(inv,
                        "Discovery HLG · Lw {0:0} nit · γ target {1:F2} · γ rilevato {2} · Diffuso 75% = {3} ({4})",
                        lw,
                        rep.HlgTargetGamma,
                        double.IsNaN(rep.HlgEmpiricalGamma) ? "—" : rep.HlgEmpiricalGamma.ToString("F2", inv),
                        double.IsNaN(rep.HlgDiffuse75Nit) ? "—" : rep.HlgDiffuse75Nit.ToString("0.#", inv) + " nit",
                        double.IsNaN(rep.HlgDiffuse75PctOfPeak) ? "—" : rep.HlgDiffuse75PctOfPeak.ToString("F1", inv) + "%");
                } else {
                    var raw100 = rows.FirstOrDefault(r => !double.IsNaN(r.P.Ire) && r.P.Ire >= 99.5);
                    rep.Summary = raw100 != null && !string.IsNullOrEmpty(raw100.Flag)
                        ? "Discovery HLG: picco 100% (Lw) non valido (" + raw100.Flag + ") — ancora non aggiornata."
                        : "Discovery HLG: picco 100% (Lw) non rilevato o fuori intervallo sonda.";
                }
                return rep;
            }

            rep.Summary = string.Format(inv,
                "Discovery SDR · Picco {0} · Nero {1}",
                double.IsNaN(rep.MeasuredPeakNit) ? "—" : rep.MeasuredPeakNit.ToString("0.#", inv) + " nit",
                double.IsNaN(rep.MeasuredBlackNit) ? "—" : rep.MeasuredBlackNit.ToString("F4", inv) + " nit");
            return rep;
        }
    }

    public partial class Engine {
        // Strictly 0-write discovery sweep: never takes or touches IControls.
        public DiscoveryReport RunDiscovery(bool applyToSetup = false, string phase = "Discovery") {
            var seq = Patterns.Discovery(C);
            var rows = new List<Reading>();
            int prevIdx = CurrentPatchIndex, prevTot = TotalPatchCount;
            TotalPatchCount = seq.Count;
            try {
                for (int i = 0; i < seq.Count; i++) {
                    Stop.ThrowIfCancellationRequested();
                    var p = seq[i];
                    CurrentPatchIndex = i + 1;
                    var r = Sample(p, phase, false, true);
                    if (r != null) rows.Add(r);
                    if (p.Hot(C) && CoolDown != null) CoolDown();
                }
            } finally {
                CurrentPatchIndex = prevIdx;
                TotalPatchCount = prevTot;
            }

            var report = DiscoveryAnalyzer.Analyze(C, rows);
            if (applyToSetup) {
                if (C.IsHdr10 && !double.IsNaN(report.RecommendedLinearPeakNit)) {
                    C.HdrLinearPeak = report.RecommendedLinearPeakNit;
                } else if (C.IsHlg) {
                    if (!double.IsNaN(report.MeasuredPeakNit) && report.MeasuredPeakNit > 5.0) {
                        C.HlgMeasuredWhite = report.MeasuredPeakNit;
                    }
                    if (!double.IsNaN(report.MeasuredBlackNit) && report.MeasuredBlackNit >= 0.0) {
                        C.HlgMeasuredBlack = report.MeasuredBlackNit;
                        C.HlgBlackBelowFloor = report.BlackBelowFloor;
                        C.HlgBlackFallback = false;
                    }
                }
            }
            if (Log != null && !string.IsNullOrEmpty(report.Summary)) Log(report.Summary);
            return report;
        }
    }
}
