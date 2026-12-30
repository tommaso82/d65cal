// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace D65Cal {
    static class DiscoveryTests {
        public static void Run(Action<bool, string> assert) {
            TestDisjointTrainingAndBlindSets(assert);
            TestHdr10DiscoveryZeroWrites(assert);
            TestHlgDiscoveryAndAnalyzerExact(assert);
            TestAnchorsAndRelativeDecomposition(assert);
            TestHlgSeriesCatalog(assert);
        }

        static void TestDisjointTrainingAndBlindSets(Action<bool, string> assert) {
            // SDR & HLG
            foreach (var std in new[] { SignalStandard.Sdr, SignalStandard.Hlg }) {
                var c = new Setup { Standard = std, Ceiling = 2000.0, Floor = 0.01 };
                var fast = Patterns.Wb2FastLevels(c);
                var cp = Patterns.Wb2CheckpointLevels(c);
                var blind = Patterns.BlindGrayLevels(c);
                bool disjoint = !blind.Any(b => fast.Any(f => Math.Abs(f - b) < 1e-6))
                    && !blind.Any(b => cp.Any(k => Math.Abs(k - b) < 1e-6));
                bool subset = fast.All(f => cp.Contains(f));
                var series = Patterns.Wb2BlindSeries(c);
                int expectedGray = std == SignalStandard.Sdr ? 7 : 6;
                assert(disjoint && subset && series.Count(p => p.Grey) == expectedGray && series.Count(p => !p.Grey) == 6,
                    "Disgiunzione training/blind WB2, FastLevels ⊂ CheckpointLevels e composizione serie per " + std);
            }

            // HDR10 matrix across HdrLinearPeak x Ceiling
            bool allOk = true;
            foreach (double peak in new[] { 250.0, 350.0, 500.0, 700.0, 1000.0 }) {
                foreach (double ceil in new[] { 200.0, 500.0, 1000.0, 3000.0 }) {
                    var c = new Setup { Standard = SignalStandard.Hdr10, HdrLinearPeak = peak, Ceiling = ceil, Floor = 0.01 };
                    var fast = Patterns.Wb2FastLevels(c);
                    var cp = Patterns.Wb2CheckpointLevels(c);
                    var blind = Patterns.BlindGrayLevels(c);
                    var series = Patterns.Wb2BlindSeries(c);
                    bool disjoint = !blind.Any(b => fast.Any(f => Math.Abs(f - b) < 1e-6))
                        && !blind.Any(b => cp.Any(k => Math.Abs(k - b) < 1e-6));
                    bool subset = fast.All(f => cp.Contains(f));
                    bool bounds = fast.All(v => v < peak && v < ceil)
                        && cp.All(v => v < peak && v < ceil)
                        && blind.All(v => v < peak && v < ceil);
                    bool counts = series.Count(p => p.Grey) == 6 && series.Count(p => !p.Grey) == 6;
                    if (!disjoint || !subset || !bounds || !counts) {
                        allOk = false;
                    }
                }
            }
            assert(allOk, "HDR10 matrice HdrLinearPeak×Ceiling: training ∩ blind = ∅ e tutti i livelli < peak/ceiling");
        }

        static void TestHdr10DiscoveryZeroWrites(Action<bool, string> assert) {
            // 1) Exact synthetic smooth roll-off (linear up to 500 nit, C1 roll-off toward 900 nit)
            var synCfg = new Setup { Standard = SignalStandard.Hdr10, Ceiling = 3000.0, Floor = 0.01 };
            var synRows = new List<Reading>();
            foreach (var p in Patterns.Discovery(synCfg)) {
                double t = p.Target.Y;
                double y = t <= 500.0 ? t : 500.0 + 400.0 * (1.0 - Math.Exp(-(t - 500.0) / 400.0));
                V xyz = Science.D65 * y;
                synRows.Add(new Reading(synCfg, p, new[] { xyz, xyz }, "Discovery"));
            }
            var synRep = DiscoveryAnalyzer.Analyze(synCfg, synRows);
            assert(Math.Abs(synRep.MeasuredPeakNit - 900.0) < 1.0
                && !double.IsNaN(synRep.EstimatedRollOffKneeNit) && synRep.EstimatedRollOffKneeNit >= 500.0 && synRep.EstimatedRollOffKneeNit <= 750.0
                && synRep.RecommendedLinearPeakNit < synRep.EstimatedRollOffKneeNit
                && (synRep.RecommendedLinearPeakNit % 50.0 == 0.0)
                && synRep.LinearZoneMapePct < 0.05,
                "DiscoveryAnalyzer HDR10 esatto (picco " + synRep.MeasuredPeakNit.ToString("0") + " nit, ginocchio ~" + synRep.EstimatedRollOffKneeNit.ToString("0") + " nit, rec=" + synRep.RecommendedLinearPeakNit.ToString("0") + " nit)");

            // 2) End-to-end Engine.RunDiscovery on VirtualTv HDR10 (Master=4000 -> C1 roll-off slope=1.0)
            var cfg = new Setup {
                Standard = SignalStandard.Hdr10,
                Master = 4000,
                HdrLinearPeak = 500.0,
                HdrDiffuseWhite = 203.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var tv = new VirtualTv(cfg) {
                Flat = true,
                Noise = 0.0,
                DarkNoise = 0.0,
                HdrRollOffStart = 450.0,
                HdrRollOffSpan = 650.0
            };
            int coolDowns = 0;
            var eng = new Engine { C = cfg, Meter = tv, CoolDown = () => { coolDowns++; } };
            var rep = eng.RunDiscovery(true);
            assert(coolDowns > 0, "Discovery HDR10 invoca CoolDown sui patch caldi (>250 nit)");
            assert(!double.IsNaN(rep.MeasuredPeakNit) && rep.MeasuredPeakNit >= 900.0 && rep.MeasuredPeakNit <= 1300.0,
                "Discovery HDR10 rileva picco reale (" + rep.MeasuredPeakNit.ToString("0") + " nit)");
            assert(!double.IsNaN(rep.EstimatedRollOffKneeNit) && rep.EstimatedRollOffKneeNit >= 450.0 && rep.EstimatedRollOffKneeNit <= 1500.0,
                "Discovery HDR10 rileva ginocchio roll-off (" + rep.EstimatedRollOffKneeNit.ToString("0") + " nit)");
            assert(!double.IsNaN(rep.RecommendedLinearPeakNit)
                && (rep.RecommendedLinearPeakNit % 50.0 == 0.0)
                && rep.RecommendedLinearPeakNit < rep.EstimatedRollOffKneeNit
                && Math.Abs(cfg.HdrLinearPeak - rep.RecommendedLinearPeakNit) < 1e-6,
                "Discovery HDR10 aggiorna HdrLinearPeak (" + cfg.HdrLinearPeak.ToString("0") + " nit) multiplo di 50 sotto il ginocchio");
        }

        static void TestHlgDiscoveryAndAnalyzerExact(Action<bool, string> assert) {
            // 1) Exact synthetic recovery of HlgEmpiricalGamma (< 0.005 error)
            double lw = 920.0, lb = 0.044;
            double gTarget = Science.HlgSystemGamma(lw);
            double gReal = gTarget + 0.08;
            var cfgExact = new Setup { Standard = SignalStandard.Hlg, Ceiling = 2000.0, Floor = 0.01 };
            var synReadings = new List<Reading>();
            foreach (var p in Patterns.Discovery(cfgExact)) {
                double e = Science.Clamp(p.Ire / 100.0, 0.0, 1.0);
                double y = Science.HlgEotf(e, lw, lb, gReal);
                V xyz = Science.D65 * y;
                synReadings.Add(new Reading(cfgExact, p, new[] { xyz, xyz }, "Discovery"));
            }
            var exactRep = DiscoveryAnalyzer.Analyze(cfgExact, synReadings);
            assert(Math.Abs(exactRep.MeasuredPeakNit - lw) < 0.05
                && Math.Abs(exactRep.HlgTargetGamma - gTarget) < 1e-6
                && Math.Abs(exactRep.HlgEmpiricalGamma - gReal) < 0.005,
                "DiscoveryAnalyzer recupera esattamente Lw e γ empirico HLG (" + exactRep.HlgEmpiricalGamma.ToString("F3") + " vs " + gReal.ToString("F3") + ")");

            double expected75 = Science.HlgEotf(0.75, lw, lb, gReal);
            assert(Math.Abs(exactRep.HlgDiffuse75Nit - expected75) < 0.05
                && exactRep.HlgHighlightCompressionPct < 0.0,
                "DiscoveryAnalyzer misura diffuso 75% e compressione 95% HLG");

            // 2) End-to-end Engine.RunDiscovery on VirtualTv HLG with applyToSetup + CoolDown
            var cfgSim = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 920.0,
                Ceiling = 2000.0,
                Floor = 0.01,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var tv = new VirtualTv(cfgSim) {
                Flat = true,
                Noise = 0.0,
                DarkNoise = 0.0,
                PanelWhite = 920.0,
                PanelBlack = 0.044,
                HlgPanelGammaOffset = 0.08
            };
            int cool = 0;
            var eng = new Engine { C = cfgSim, Meter = tv, CoolDown = () => { cool++; } };
            var simRep = eng.RunDiscovery(true);
            assert(cool > 0 && cfgSim.HasHlgAnchor && Math.Abs(cfgSim.HlgMeasuredWhite - simRep.MeasuredPeakNit) < 1e-6
                && !double.IsNaN(simRep.HlgEmpiricalGamma),
                "Engine.RunDiscovery HLG su VirtualTv applica ancora Lw/Lb e invoca CoolDown");

            // 3) DLNA quantized effective signal recovery in HLG Discovery
            //    (lb=0.044 reflects the existing 2-iteration beta fixed-point residual < 0.002;
            //     lb=0.0 isolates quantization bias cleanly -> exact < 1e-6 recovery!)
            var cfgDlna = new Setup { Standard = SignalStandard.Hlg, PatternSource = PatternSourceKind.Dlna, Ceiling = 2000.0, Floor = 0.01 };
            var dlnaRows = new List<Reading>();
            var dlnaZeroBlackRows = new List<Reading>();
            foreach (var p in Patterns.Discovery(cfgDlna)) {
                double eEff = Science.Clamp(Patch.EffectiveSignal(cfgDlna, p.Codes).Y, 0.0, 1.0);
                V xyz = Science.D65 * Science.HlgEotf(eEff, lw, lb, gReal);
                dlnaRows.Add(new Reading(cfgDlna, p, new[] { xyz, xyz }, "Discovery"));
                V xyz0 = Science.D65 * Science.HlgEotf(eEff, lw, 0.0, gReal);
                dlnaZeroBlackRows.Add(new Reading(cfgDlna, p, new[] { xyz0, xyz0 }, "Discovery"));
            }
            var dlnaRep = DiscoveryAnalyzer.Analyze(cfgDlna, dlnaRows);
            assert(Math.Abs(dlnaRep.HlgEmpiricalGamma - gReal) < 0.002,
                "DiscoveryAnalyzer DLNA HLG (lb=0.044) usa segnale quantizzato effettivo (err=" + Math.Abs(dlnaRep.HlgEmpiricalGamma - gReal).ToString("E2") + ")");
            var dlnaZeroRep = DiscoveryAnalyzer.Analyze(cfgDlna, dlnaZeroBlackRows);
            assert(Math.Abs(dlnaZeroRep.HlgEmpiricalGamma - gReal) < 1e-6,
                "DiscoveryAnalyzer DLNA HLG (lb=0) azzera bias quantizzazione (err=" + Math.Abs(dlnaZeroRep.HlgEmpiricalGamma - gReal).ToString("E2") + ")");

            // 4) Missing / OutOfRange 100% HLG peak must NOT silently fall back to 95% (~730 nit)
            var cfgOor = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 1000.0,
                HlgMeasuredWhite = 980.0,
                Ceiling = 900.0,
                Floor = 0.01,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var oorRows = new List<Reading>();
            foreach (var p in Patterns.Discovery(cfgOor)) {
                double e = Science.Clamp(p.Ire / 100.0, 0.0, 1.0);
                double y = Science.HlgEotf(e, 1000.0, 0.044, Science.HlgSystemGamma(1000.0));
                V xyz = Science.D65 * y;
                oorRows.Add(new Reading(cfgOor, p, new[] { xyz, xyz }, "Discovery"));
            }
            var oorRep = DiscoveryAnalyzer.Analyze(cfgOor, oorRows);
            assert(double.IsNaN(oorRep.MeasuredPeakNit) && double.IsNaN(oorRep.HlgEmpiricalGamma)
                && oorRep.Summary.Contains("100%") && (oorRep.Summary.Contains("non valido") || oorRep.Summary.Contains("fuori intervallo")),
                "DiscoveryAnalyzer HLG con 100% OutOfRange non ripiega sul 95% (" + oorRep.Summary + ")");

            var tvOor = new VirtualTv(cfgOor) { Flat = true, Noise = 0.0, DarkNoise = 0.0, PanelWhite = 1000.0, PanelBlack = 0.044 };
            var engOor = new Engine { C = cfgOor, Meter = tvOor };
            var runOor = engOor.RunDiscovery(true);
            assert(double.IsNaN(runOor.MeasuredPeakNit) && Math.Abs(cfgOor.HlgMeasuredWhite - 980.0) < 1e-9,
                "Engine.RunDiscovery HLG con 100% OutOfRange preserva HlgMeasuredWhite preesistente");
        }

        static void TestAnchorsAndRelativeDecomposition(Action<bool, string> assert) {
            // HLG Anchor + MeasurePostAnchor immutability + DecodeForAnchor relative BT.2100-2 tracking
            var hlg = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 1000.0,
                Ceiling = 2000.0,
                Floor = 0.01,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var tvHlg = new VirtualTv(hlg) { Flat = true, Noise = 0.0, DarkNoise = 0.0, PanelWhite = 1000.0, PanelBlack = 0.044 };
            var eng = new Engine { C = hlg, Meter = tvHlg };
            eng.AnchorHlg(true, true);
            double frozenLw = hlg.HlgMeasuredWhite;
            assert(hlg.HasHlgAnchor && frozenLw > 500.0, "AnchorHlg acquisisce e congela HlgMeasuredWhite");

            var preAnc = PhotometricAnchor.FromSetup(hlg, true);
            tvHlg.PanelWhite = frozenLw * 0.93;
            var postAnc = eng.MeasurePostAnchor(preAnc, false);
            assert(Math.Abs(hlg.HlgMeasuredWhite - frozenLw) < 1e-9
                && Math.Abs(postAnc.White / preAnc.White - 0.93) < 0.02,
                "MeasurePostAnchor HLG rileva -7% Lw senza mutare HlgMeasuredWhite congelato");

            // Pure decomposition check: if display tracks BT.2100-2 at shifted Lw (1000 -> 930), PureEotf ~= 0%!
            var aPre = new PhotometricAnchor { White = 1000.0, PeakNit = 1000.0, Black = 0.044 };
            var aPost = new PhotometricAnchor { White = 930.0, PeakNit = 930.0, Black = 0.044 };
            var preList = new List<Reading>();
            var postList = new List<Reading>();
            foreach (double pct in new[] { 30.0, 50.0, 75.0, 90.0 }) {
                var p = Patterns.GrayHlg(hlg, pct);
                double sig = hlg.Signal(p.Codes.Y);
                double y0 = Science.HlgEotf(sig, 1000.0, 0.044, Science.HlgSystemGamma(1000.0));
                double y1 = Science.HlgEotf(sig, 930.0, 0.044, Science.HlgSystemGamma(930.0));
                preList.Add(new Reading(hlg, p, new[] { Science.D65 * y0, Science.D65 * y0 }, "Prima"));
                postList.Add(new Reading(hlg, p, new[] { Science.D65 * y1, Science.D65 * y1 }, "Finale"));
            }
            var dec = Metrics.ComputePhotometricDecomposition(hlg, aPre, aPost, preList, postList);
            assert(Math.Abs(dec.DeltaWhitePct - (-7.0)) < 0.05 && dec.PostPureEotfMeanAbsYPct < 0.01,
                "DecodeForAnchor HLG separa shift Lw (-7%) da forma EOTF pura (~0%)");

            // HDR10 Anchor does not mutate HdrDiffuseWhite
            var hdr = new Setup {
                Standard = SignalStandard.Hdr10,
                HdrDiffuseWhite = 203.0,
                Ceiling = 2000.0,
                Floor = 0.01,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var tvHdr = new VirtualTv(hdr) { Flat = true, Noise = 0.0, DarkNoise = 0.0 };
            var engHdr = new Engine { C = hdr, Meter = tvHdr };
            var hAnc = engHdr.MeasureHdr10Anchor(true, false);
            assert(Math.Abs(hdr.HdrDiffuseWhite - 203.0) < 1e-9 && hAnc.White > 100.0 && !double.IsNaN(hAnc.PeakNit),
                "MeasureHdr10Anchor misura diffuso e picco senza mutare HdrDiffuseWhite");
        }

        static void TestHlgSeriesCatalog(Action<bool, string> assert) {
            var hlg = new Setup { Standard = SignalStandard.Hlg, HlgNominalPeak = 1000.0 };
            assert(Patterns.Series(hlg, 1).Count == 21, "Series(HLG, 1) contiene 21 grigi 0..100%");
            assert(Patterns.Series(hlg, 6).Count == 8, "Series(HLG, 6) contiene 8 finestre FALD");
            assert(Patterns.Series(hlg, 11).Count == 30, "Series(HLG, 11) Suite Completa HLG (11+6+3+10)");
            assert(Patterns.Series(hlg, 13).Count == 11, "Series(HLG, 13) Discovery HLG (11 livelli)");

            bool threw = false;
            try { Patterns.Series(hlg, 7); }
            catch (ArgumentException) { threw = true; }
            assert(threw, "Series(HLG, 7) Mastering 1000/4000 solleva ArgumentException");
        }
    }
}
