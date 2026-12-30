// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;

namespace D65Cal {
    static class UiReportTests {
        public static void Run(Action<bool, string> assert) {
            TestLocalPrefsExtendedRoundTrip(assert);
            TestReportThreeStatesDlnaAndDiscovery(assert);
            TestAutoCalPlanHlgSourceGuard(assert);
            TestRightDrawerControlsSmoke(assert);
        }

        static void TestLocalPrefsExtendedRoundTrip(Action<bool, string> assert) {
            string tmp = Path.Combine(Path.GetTempPath(), "d65cal-prefs-" + Guid.NewGuid().ToString("N") + ".json");
            try {
                // 1) Legacy JSON without extended fields loads safe defaults
                File.WriteAllText(tmp, "{\"TvIp\":\"192.168.2.50\",\"CorrectionPath\":\"custom.ccss\",\"SdrGammaMode\":\"Power\",\"SdrGammaValue\":2.15,\"Spyder2024Technology\":\"b\",\"Spyder2024CorrectionPath\":\"m.ccmx\"}");
                var legacy = LocalPrefs.Load(tmp);
                assert(legacy.TvIp == "192.168.2.50"
                    && legacy.ResolvePatternSource() == PatternSourceKind.Dx11
                    && legacy.DlnaPort == 8765
                    && legacy.DlnaOsdSettleMs == 4000
                    && legacy.DlnaRelTimeMarginMs == 500
                    && legacy.DlnaFallbackBufferMs == 4000
                    && legacy.ResolveHlgSignaling() == HlgSignalingMode.VuiAribStdB67
                    && legacy.ResolveBackgroundMode() == PatternBackgroundMode.Black
                    && !legacy.WindowBorderGuard
                    && Math.Abs(legacy.HlgNominalPeak - 1000.0) < 1e-6
                    && legacy.HlgAutoGamma
                    && Math.Abs(legacy.HlgGammaOverride - 1.2) < 1e-6,
                    "LocalPrefs legacy JSON carica tutti i default estesi DLNA/Background/HLG");

                // 2) SaveExtendedFromSetup preserves existing fields and persists new settings
                var s = new Setup {
                    PatternSource = PatternSourceKind.Dlna,
                    DlnaPort = 9001,
                    DlnaOsdSettleMs = 5500,
                    DlnaRelTimeMarginMs = 750,
                    DlnaFallbackBufferMs = 6000,
                    DlnaHlgSignaling = HlgSignalingMode.DvbCompatAtcSei,
                    FfmpegPath = @"D:\tools\ffmpeg.exe",
                    BackgroundMode = PatternBackgroundMode.ConstantAplLinear,
                    WindowBorderGuard = true,
                    HlgNominalPeak = 920.0,
                    HlgAutoGamma = false,
                    HlgGammaOverride = 1.35
                };
                LocalPrefs.SaveExtendedFromSetup(s, tmp);
                var reloaded = LocalPrefs.Load(tmp);
                assert(reloaded.TvIp == "192.168.2.50"
                    && reloaded.CorrectionPath == "custom.ccss"
                    && reloaded.SdrGammaMode == "Power"
                    && Math.Abs(reloaded.SdrGammaValue - 2.15) < 1e-9
                    && reloaded.Spyder2024Technology == "b"
                    && reloaded.Spyder2024CorrectionPath == "m.ccmx",
                    "LocalPrefs.SaveExtendedFromSetup preserva TvIp/CCSS/SdrGamma/Spyder2024");

                var applied = new Setup();
                reloaded.ApplyTo(applied);
                assert(applied.PatternSource == PatternSourceKind.Dlna
                    && applied.DlnaPort == 9001
                    && applied.DlnaOsdSettleMs == 5500
                    && applied.DlnaRelTimeMarginMs == 750
                    && applied.DlnaFallbackBufferMs == 6000
                    && applied.DlnaHlgSignaling == HlgSignalingMode.DvbCompatAtcSei
                    && applied.FfmpegPath == @"D:\tools\ffmpeg.exe"
                    && applied.BackgroundMode == PatternBackgroundMode.ConstantAplLinear
                    && applied.Constant
                    && applied.WindowBorderGuard
                    && applied.DlnaTvIp == "192.168.2.50"
                    && Math.Abs(applied.HlgNominalPeak - 920.0) < 1e-6
                    && !applied.HlgAutoGamma
                    && Math.Abs(applied.HlgGammaOverride - 1.35) < 1e-6,
                    "LocalPrefs round-trip + ApplyTo su Setup");

                // 3) Out-of-range clamping on Load
                File.WriteAllText(tmp, "{\"DlnaPort\":80,\"DlnaOsdSettleMs\":-5,\"DlnaRelTimeMarginMs\":99999,\"DlnaFallbackBufferMs\":10,\"HlgNominalPeak\":50000,\"HlgGammaOverride\":5.5}");
                var clamped = LocalPrefs.Load(tmp);
                assert(clamped.DlnaPort == 8765
                    && clamped.DlnaOsdSettleMs == 0
                    && clamped.DlnaRelTimeMarginMs == 10000
                    && clamped.DlnaFallbackBufferMs == 500
                    && Math.Abs(clamped.HlgNominalPeak - 1000.0) < 1e-6
                    && Math.Abs(clamped.HlgGammaOverride - 2.0) < 1e-6,
                    "LocalPrefs clamp valori fuori scala in Load");
            } finally {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                try { if (File.Exists(tmp + ".prev")) File.Delete(tmp + ".prev"); } catch { }
            }
        }

        static void CleanupReport(Report rep) {
            try {
                string dir = Path.GetDirectoryName(rep.FileName("report.html"));
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
            } catch { }
        }

        static void TestReportThreeStatesDlnaAndDiscovery(Action<bool, string> assert) {
            // 1) SDR report naming + gamma_target BT.1886
            var sdr = new Setup { Standard = SignalStandard.Sdr, Gamma = 0.0, White = 100.0 };
            var repSdr = new Report(sdr, "Test SDR");
            try {
                var p = Patterns.Gray(sdr, 50);
                repSdr.Record("Prima", new Reading(sdr, p, new[] { p.Target, p.Target }, "Prima"));
                repSdr.Complete("OK");
                string csvPath = repSdr.FileName("risultati.csv");
                repSdr.Dispose();
                string csv = File.ReadAllText(csvPath);
                assert(repSdr.Name.StartsWith("SIM-SDR-", StringComparison.Ordinal) && csv.Contains("\"BT.1886\""),
                    "ReportBuilder SDR: prefisso SIM-SDR- e gamma_target BT.1886");
            } finally { repSdr.Dispose(); CleanupReport(repSdr); }

            // 2) HDR10 report naming + PQ + Discovery JSON/HTML + ADIO WB2 ΔE_C label
            var hdr = new Setup {
                Standard = SignalStandard.Hdr10,
                HdrDiffuseWhite = 203.0,
                HdrLinearPeak = 450.0,
                Ceiling = 2000.0,
                PatternSource = PatternSourceKind.Dlna,
                DlnaTvIp = "192.168.1.50",
                DlnaPort = 8765,
                BackgroundMode = PatternBackgroundMode.FixedSurround,
                Background = 5.0,
                WindowBorderGuard = true
            };
            var repHdr = new Report(hdr, "Test HDR10");
            try {
                var p = Patterns.Gray(hdr, 203);
                var r = new Reading(hdr, p, new[] { p.Target, p.Target }, "Prima");
                repHdr.Record("Prima", r);
                repHdr.Discovery = new DiscoveryReport {
                    Standard = SignalStandard.Hdr10,
                    MeasuredPeakNit = 910.0,
                    MeasuredBlackNit = 0.04,
                    EstimatedRollOffKneeNit = 520.0,
                    RecommendedLinearPeakNit = 450.0,
                    LinearZoneMapePct = 1.2,
                    Summary = "Discovery HDR10 test"
                };
                repHdr.Joint = new JointRun {
                    Controls = new[] { "Gain R", "Gain G", "Gain B", "Offset R", "Offset G", "Offset B" },
                    Reason = "OK",
                    Trials = new List<JointTrial> {
                        new JointTrial {
                            Delta = new[] { 0, -2, -6, 0, 0, 0 },
                            Measurement = new ResponseScan {
                                Name = "Prova 1",
                                State = new Dictionary<string, int> {
                                    { "Gain R", 0 }, { "Gain G", -2 }, { "Gain B", -6 },
                                    { "Offset R", 0 }, { "Offset G", 0 }, { "Offset B", 0 }
                                },
                                Points = new List<ResponsePoint>()
                            },
                            PredictedDe = 1.2, MeasuredDe = 0.8, White = 201.5, Outcome = "OK"
                        }
                    }
                };
                repHdr.Complete("OK");
                string csvPath = repHdr.FileName("risultati.csv");
                string htmlPath = repHdr.FileName("report.html");
                string discPath = repHdr.FileName("discovery.json");
                repHdr.Dispose();
                string csv = File.ReadAllText(csvPath);
                string html = File.ReadAllText(htmlPath);
                string discJson = File.ReadAllText(discPath);
                assert(repHdr.Name.StartsWith("SIM-HDR10-", StringComparison.Ordinal) && csv.Contains("\"PQ\""),
                    "ReportBuilder HDR10: prefisso SIM-HDR10- e gamma_target PQ");
                assert(File.Exists(repHdr.FileName("discovery.json")) && discJson.Contains("recommendedLinearPeakNit"),
                    "ReportBuilder HDR10 esporta discovery.json");
                assert(html.Contains("Discovery (0 scritture)") && html.Contains("DLNA Live MPEG-TS")
                    && html.Contains("FixedSurround + bordo nero 16px") && html.Contains("ΔE_C ITP RMS"),
                    "ReportBuilder HDR10 HTML include Discovery, DLNA, sfondo+bordo e ΔE_C ITP RMS");
            } finally { repHdr.Dispose(); CleanupReport(repHdr); }

            // 3) HLG report naming + gamma_target HLG(1.20) + 0,0,0 ST.2086 + no false Roll-Off HDR
            var hlg = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 1000.0,
                HlgAutoGamma = true,
                Ceiling = 2000.0,
                PatternSource = PatternSourceKind.Dlna,
                DlnaTvIp = "192.168.1.50",
                DlnaHlgSignaling = HlgSignalingMode.DvbCompatAtcSei
            };
            var repHlg = new Report(hlg, "Test HLG");
            try {
                var p = Patterns.GrayHlg(hlg, 75);
                var r = new Reading(hlg, p, new[] { p.Target, p.Target }, "Prima");
                repHlg.Record("Prima", r);
                repHlg.Discovery = new DiscoveryReport {
                    Standard = SignalStandard.Hlg,
                    MeasuredPeakNit = 980.0,
                    MeasuredBlackNit = 0.044,
                    HlgTargetGamma = 1.20,
                    HlgEmpiricalGamma = 1.26,
                    HlgDiffuse75Nit = 205.0,
                    HlgDiffuse75PctOfPeak = 20.9,
                    HlgHighlightCompressionPct = -2.1,
                    Summary = "Discovery HLG test"
                };
                repHlg.Complete("OK");
                string csvPath = repHlg.FileName("risultati.csv");
                string htmlPath = repHlg.FileName("report.html");
                repHlg.Dispose();
                string csv = File.ReadAllText(csvPath);
                string html = File.ReadAllText(htmlPath);
                string[] lines = csv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                bool st2086Zero = lines.Length >= 2 && lines[1].Contains(",0,0,0,");
                assert(repHlg.Name.StartsWith("SIM-HLG-", StringComparison.Ordinal)
                    && csv.Contains("\"HLG(1.20)\"") && st2086Zero,
                    "ReportBuilder HLG: prefisso SIM-HLG-, gamma_target HLG(1.20) e Mastering ST.2086 = 0,0,0");
                assert(html.Contains("BT.2020 HLG") && html.Contains("DvbCompatAtcSei")
                    && html.Contains("Discovery (0 scritture)") && html.Contains("ITP · HLG")
                    && !html.Contains("Ginocchio Roll-Off HDR stimato"),
                    "ReportBuilder HLG HTML include BT.2020 HLG, signaling SEI, Discovery e nessun falso Roll-Off HDR");
            } finally { repHlg.Dispose(); CleanupReport(repHlg); }
        }

        static void TestAutoCalPlanHlgSourceGuard(Action<bool, string> assert) {
            var hlgSim = new Setup { Standard = SignalStandard.Hlg, Hardware = false, PatternSource = PatternSourceKind.Dx11 };
            assert(AutoCalPlan.BlockReason(hlgSim, false, false) == null,
                "AutoCalPlan consente HLG + DX11 su simulatore offline");

            var hlgHwDx11 = new Setup { Standard = SignalStandard.Hlg, Hardware = true, PatternSource = PatternSourceKind.Dx11 };
            assert(AutoCalPlan.BlockReason(hlgHwDx11, true, true) != null,
                "AutoCalPlan blocca HLG + DX11 su TV reale");

            var hlgHwDlna = new Setup { Standard = SignalStandard.Hlg, Hardware = true, PatternSource = PatternSourceKind.Dlna };
            assert(AutoCalPlan.BlockReason(hlgHwDlna, true, true) == null,
                "AutoCalPlan consente HLG + DLNA su TV reale associato e sbloccato");
        }

        static void TestRightDrawerControlsSmoke(Action<bool, string> assert) {
            var cfg = new Setup { Standard = SignalStandard.Sdr, PatternSource = PatternSourceKind.Dx11 };
            var drawer = new RightDrawer(cfg, StudioTheme.BuildStyles());

            assert(drawer.CbSignal.Items.Count == 3, "RightDrawer CbSignal ha 3 stati (SDR/HDR10/HLG)");
            drawer.CbSignal.SelectedIndex = 2;
            assert(cfg.Standard == SignalStandard.Hlg && drawer.TxtSourceWarning.Visibility == Visibility.Visible,
                "RightDrawer mostra avviso su HLG + DX11");

            drawer.CbPatternSource.SelectedIndex = 1;
            assert(cfg.PatternSource == PatternSourceKind.Dlna
                && drawer.SpDlnaSection.Visibility == Visibility.Visible
                && drawer.SpDx11Section.Visibility == Visibility.Collapsed
                && drawer.TxtSourceWarning.Visibility == Visibility.Collapsed,
                "RightDrawer commuta sezioni DX11/DLNA e nasconde avviso HLG su DLNA");

            drawer.CbBgMode.SelectedIndex = (int)PatternBackgroundMode.ConstantAplLinear;
            drawer.ChkWindowBorderGuard.IsChecked = true;
            assert(cfg.BackgroundMode == PatternBackgroundMode.ConstantAplLinear && cfg.Constant && cfg.WindowBorderGuard,
                "RightDrawer sincronizza BackgroundMode, Constant e WindowBorderGuard");

            drawer.ChkHlgAutoGamma.IsChecked = false;
            assert(!cfg.HlgAutoGamma && drawer.TbHlgGammaOverride.IsEnabled,
                "RightDrawer ChkHlgAutoGamma=false abilita TbHlgGammaOverride");
            drawer.ChkHlgAutoGamma.IsChecked = true;
            assert(cfg.HlgAutoGamma && !drawer.TbHlgGammaOverride.IsEnabled,
                "RightDrawer ChkHlgAutoGamma=true disabilita TbHlgGammaOverride");

            cfg.HlgMeasuredWhite = 920.0;
            cfg.HlgMeasuredBlack = 0.044;
            drawer.UpdateAnchorLabel();
            assert(drawer.TxtHlgAnchor.Text.Contains("920.0"),
                "RightDrawer UpdateAnchorLabel aggiorna TxtHlgAnchor con Lw misurato");

            drawer.SetSessionLocked(true);
            assert(!drawer.BtnTestDlna.IsEnabled && !drawer.BtnDiscoveryHdr10.IsEnabled
                && !drawer.BtnDiscoveryHlg.IsEnabled && !drawer.BtnMeasureHlgAnchor.IsEnabled
                && !drawer.BtnClearHlgAnchor.IsEnabled,
                "RightDrawer SetSessionLocked(true) blocca i nuovi pulsanti DLNA/Discovery/HLG");
            drawer.SetSessionLocked(false);
            assert(drawer.BtnTestDlna.IsEnabled && drawer.BtnDiscoveryHdr10.IsEnabled
                && drawer.BtnDiscoveryHlg.IsEnabled && drawer.BtnMeasureHlgAnchor.IsEnabled
                && drawer.BtnClearHlgAnchor.IsEnabled,
                "RightDrawer SetSessionLocked(false) sblocca i nuovi pulsanti DLNA/Discovery/HLG");
        }
    }
}
