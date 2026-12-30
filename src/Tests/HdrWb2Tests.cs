// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    static class HdrWb2Tests {
        sealed class AnalyticalHdrPanel : IControls, IMeter, IBatchControls {
            public readonly Setup Cfg;
            public int[] State = new int[26];
            public double[] BaseGainMul = { 0.90, 1.005, 1.15 }; // ~8000 K cold native white
            public double[] BaseOffAdd = { -0.02, 0.01, 0.03 };
            public double GlobalLuminanceScale = 1.0;
            public double GainStep = 0.012;
            public double OffStep = 0.012;
            public bool ClipPositiveGain;
            public bool RollOffEnabled;
            public double RollOffKnee = 500.0;
            public double RollOffSpan = 600.0;
            public double PanelWhite = 950.0;
            public double PanelBlack = 0.044;
            public bool NeutralMode;
            public bool HardwareFlag;
            public int BatchWrites;
            public int SingleWrites;
            public int RollOffReads;

            public AnalyticalHdrPanel(Setup cfg) { Cfg = cfg; }

            public string Context { get { return Cfg.Context; } }
            public bool IsRealHardware { get { return HardwareFlag; } }
            public int[] Snapshot() { return (int[])State.Clone(); }
            public void SetJournalPath(string path) { }
            public void PrepareForCalibration(CalibrationOptions opts, string journalPath, Action<string> log) { }
            public void PrepareStage(bool enableWb20, bool enableCms, Action<string> log) { }
            public int MinBound(int index) { return index == 6 ? -3 : index == 7 ? -5 : -50; }
            public int MaxBound(int index) { return index == 6 ? 3 : index == 7 ? 5 : 50; }
            public int Bound(int index) { return 50; }

            public void Change(int index, int value) {
                SingleWrites++;
                State[index] = value;
            }

            public int ChangeWb20Node(int node, int? r, int? g, int? b) { return 0; }

            public int ChangeWb2Batch(int?[] targets6) {
                int changed = 0;
                for (int i = 0; i < 6; i++) {
                    if (targets6[i].HasValue && State[i] != targets6[i].Value) {
                        State[i] = targets6[i].Value;
                        changed++;
                    }
                }
                if (changed > 0) BatchWrites++;
                return changed;
            }

            public void RestoreState(int[] targetValues, Action<string> log) {
                for (int i = 0; i < State.Length && i < targetValues.Length; i++) State[i] = targetValues[i];
            }

            public V Read(Patch p, CancellationToken cancel) {
                cancel.ThrowIfCancellationRequested();
                if (Cfg.IsHdr10 && p.Linear.Max > Cfg.HdrLinearPeak) RollOffReads++;

                V sig = Patch.EffectiveSignal(Cfg, p.Codes);
                V lin = Cfg.IsHlg
                    ? Science.HlgEotf(sig, PanelWhite, PanelBlack, Science.HlgSystemGamma(PanelWhite))
                    : sig.Map(Science.Nits);
                double s = Science.Clamp(sig.Max, 0.0, 1.0);
                double level = Cfg.IsHdr10 ? Math.Min(1.0, s / 0.58) : s;
                double[] rgb = { lin.X, lin.Y, lin.Z };

                for (int ch = 0; ch < 3; ch++) {
                    double baseG = NeutralMode ? 1.0 : BaseGainMul[ch];
                    double baseO = NeutralMode ? 0.0 : BaseOffAdd[ch];
                    int gVal = State[ch];
                    double clipThresh = Cfg.IsHlg ? 0.90 : 0.60;
                    int effG = (ClipPositiveGain && gVal > 0 && s >= clipThresh) ? 0 : gVal;
                    double mul = baseG * (1.0 + GainStep * effG);
                    double off = baseO + OffStep * State[3 + ch];
                    double factor = Math.Max(0.05, level * mul + (1.0 - level) * (1.0 + off)) * GlobalLuminanceScale;
                    double a = rgb[ch] * factor;
                    if (Cfg.IsHdr10 && RollOffEnabled && a > RollOffKnee) {
                        a = RollOffKnee + RollOffSpan * (1.0 - Math.Exp(-(a - RollOffKnee) / RollOffSpan));
                    }
                    rgb[ch] = Math.Max(0.0, a);
                }
                return Cfg.RGB.Apply(new V(rgb[0], rgb[1], rgb[2]));
            }

            public void Dispose() { }
        }

        // Thin non-VirtualTv IMeter wrapper for testing SamsungTvControls (IsRealHardware=true) offline.
        sealed class MockProbeMeter : IMeter {
            readonly AnalyticalHdrPanel inner;
            readonly FaultableRef refTv;
            public MockProbeMeter(AnalyticalHdrPanel inner, FaultableRef refTv) {
                this.inner = inner;
                this.refTv = refTv;
            }
            public V Read(Patch p, CancellationToken cancel) {
                inner.State[0] = Convert.ToInt32(refTv.Store["R-Gain"]);
                inner.State[1] = Convert.ToInt32(refTv.Store["G-Gain"]);
                inner.State[2] = Convert.ToInt32(refTv.Store["B-Gain"]);
                inner.State[3] = Convert.ToInt32(refTv.Store["R-Offset"]);
                inner.State[4] = Convert.ToInt32(refTv.Store["G-Offset"]);
                inner.State[5] = Convert.ToInt32(refTv.Store["B-Offset"]);
                return inner.Read(p, cancel);
            }
            public void Dispose() { }
        }

        sealed class FaultableRef {
            public readonly Dictionary<string, object> Store;
            public FaultableRef(Dictionary<string, object> store) { Store = store; }
        }

        static void Throws<T>(Action action, Action<bool, string> assert, string name) where T : Exception {
            bool caught = false;
            try { action(); }
            catch (T) { caught = true; }
            assert(caught, name);
        }

        public static void Run(Action<bool, string> assert) {
            TestHdr10ConvergenceAndRollOffIsolation(assert);
            TestHdr10DimNegative5PassiveAcceptance(assert);
            TestHdr10PositiveGainClippingGuard(assert);
            TestHlgConvergenceAndReanchoring(assert);
            TestHlgPositiveGainClippingGuard(assert);
            TestDryRunNoOpAndSamsungRollback(assert);
            TestHdrBlocksWb20AndCmsAdio(assert);
        }

        static void TestHdr10ConvergenceAndRollOffIsolation(Action<bool, string> assert) {
            var cfg = new Setup {
                Standard = SignalStandard.Hdr10,
                HdrDiffuseWhite = 203.0,
                HdrLinearPeak = 450.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Limit = 120,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var panel = new AnalyticalHdrPanel(cfg) {
                RollOffEnabled = true,
                RollOffKnee = 500.0,
                RollOffSpan = 600.0,
                BaseGainMul = new[] { 0.90, 1.005, 1.15 },
                BaseOffAdd = new[] { -0.02, 0.01, 0.03 }
            };
            var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
            using (var rep = new Report(cfg, "HDR10 WB2 ADIO 2.2 Test")) {
                var eng = new Engine { C = cfg, Meter = panel, Log = rep.Log, Record = rep.Record };
                eng.Auto(panel, rep.FileName("backup.json"), opts);
                var dv = eng.LastDomainVerification;
                assert(eng.Accepted && dv != null && dv.Passed,
                    "HDR10 WB2pt ADIO 2.2 converge e supera Gate Stage 5 (accepted=" + eng.Accepted + ", uv " +
                    (dv == null ? "?" : dv.PreGrayRmsUvMilli.ToString("F2") + "→" + dv.PostGrayRmsUvMilli.ToString("F2")) + ")");
                assert(dv.PostGrayRmsUvMilli < dv.PreGrayRmsUvMilli * 0.45 && dv.PostGrayRmsDeChroma < dv.PreGrayRmsDeChroma * 0.45,
                    "HDR10 WB2pt riduce nettamente RMS u'v' e ΔE_C");
                assert(panel.BatchWrites > 0,
                    "HDR10 WB2pt usa WriteWb2Batch (batch=" + panel.BatchWrites + ", single=" + panel.SingleWrites + ")");
                // Pre/Post anchor reads peak (> 450 nit) at most twice (Pre+Post+Confirm), never in WB2 training!
                assert(panel.RollOffReads <= 10,
                    "HDR10 WB2pt isola il roll-off fuori dal training (rollOffReads=" + panel.RollOffReads + ")");
                rep.Complete("OK");
            }
        }

        static void TestHdr10DimNegative5PassiveAcceptance(Action<bool, string> assert) {
            var cfg = new Setup {
                Standard = SignalStandard.Hdr10,
                HdrDiffuseWhite = 203.0,
                HdrLinearPeak = 450.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Limit = 120,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            // Natively -5% dim and ~6800 K cool (R=0.97, G=1.00, B=1.05): raw dE_ITP rises slightly on passive D65,
            // but orthogonal dE_C/u'v' drops cleanly -> MUST accept!
            var panel = new AnalyticalHdrPanel(cfg) {
                GlobalLuminanceScale = 0.95,
                BaseGainMul = new[] { 0.97, 1.00, 1.05 },
                BaseOffAdd = new[] { -0.01, 0.00, 0.015 }
            };
            var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
            using (var rep = new Report(cfg, "HDR10 Dim -5% Passive Test")) {
                var eng = new Engine { C = cfg, Meter = panel, Log = rep.Log, Record = rep.Record };
                eng.Auto(panel, rep.FileName("backup.json"), opts);
                var dv = eng.LastDomainVerification;
                assert(eng.Accepted && dv != null && dv.Passed && dv.PostGrayRmsUvMilli < dv.PreGrayRmsUvMilli * 0.6,
                    "HDR10 WB2pt su pannello scuro -5% / 6800K accetta calibrazione neutra D65 (uv " +
                    dv.PreGrayRmsUvMilli.ToString("F2") + "→" + dv.PostGrayRmsUvMilli.ToString("F2") + ")");
                rep.Complete("OK");
            }
        }

        static void TestHdr10PositiveGainClippingGuard(Action<bool, string> assert) {
            var mock = new Tests.FaultableMockQ90T();
            mock.Store["pictureMode"] = "MovieHDR";
            mock.Store["gammaMode"] = "ST.2084";
            mock.Store["gamma.ST2084"] = 0;
            mock.Store["gamma.HLG"] = 0;
            mock.Store["R-Gain"] = 0; mock.Store["G-Gain"] = 0; mock.Store["B-Gain"] = 0;
            mock.Store["R-Offset"] = 0; mock.Store["G-Offset"] = 0; mock.Store["B-Offset"] = 0;
            var cli = new SamsungClient(mock.Handle, "hdr10_clip_tok");
            cli.SetWriteUnlocked(true);
            var cfg = new Setup {
                Standard = SignalStandard.Hdr10,
                Hardware = true,
                HdrDiffuseWhite = 203.0,
                HdrLinearPeak = 450.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Limit = 120,
                Repeat = 2,
                DarkRepeat = 2,
                Delay = 0,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var panel = new AnalyticalHdrPanel(cfg) {
                HardwareFlag = true,
                ClipPositiveGain = true,
                BaseGainMul = new[] { 0.92, 1.00, 1.12 },
                BaseOffAdd = new[] { -0.02, 0.01, 0.02 }
            };
            var meter = new MockProbeMeter(panel, new FaultableRef(mock.Store));
            var opts = new AutoCalPlan {
                Profile = CalProfile.Balance, Result = CalResult.Keep, SkipPreCalBackup = true
            }.Build(cfg);
            string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-hdr10clip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                var samsung = new SamsungTvControls(cli, cfg, CancellationToken.None);
                using (var rep = new Report(cfg, "HDR10 Anti-Clip Test")) {
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(samsung, Path.Combine(tmpDir, "backup.json"), opts);
                    var firstRun = eng.LastJoint.Earlier != null && eng.LastJoint.Earlier.Count > 0 ? eng.LastJoint.Earlier.First() : eng.LastJoint;
                    int rG = Convert.ToInt32(mock.Store["R-Gain"]);
                    int gG = Convert.ToInt32(mock.Store["G-Gain"]);
                    int bG = Convert.ToInt32(mock.Store["B-Gain"]);
                    assert(firstRun.Profile.Jacobian.Any(j => j.Control == "Gain R" && j.PositiveClipped),
                        "HDR10 anti-clip rilevato PositiveClipped su Gain R");
                    assert(eng.LastJoint.PositiveCeiling != null && eng.LastJoint.PositiveCeiling[0] == 0,
                        "HDR10 anti-clip blocca PositiveCeiling[0] = 0");
                    assert(eng.Accepted && rG <= 0 && gG <= 0 && bG <= 0,
                        "HDR10 WB2pt protegge dal clipping su Gain positivo e accetta (R/G/B=" +
                        rG + "/" + gG + "/" + bG + ", accepted=" + eng.Accepted + ")");
                    rep.Complete("OK");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestHlgConvergenceAndReanchoring(Action<bool, string> assert) {
            var cfg = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 950.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Limit = 120,
                Repeat = 2,
                DarkRepeat = 2,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var panel = new AnalyticalHdrPanel(cfg) {
                PanelWhite = 950.0,
                PanelBlack = 0.044,
                BaseGainMul = new[] { 0.91, 1.005, 1.14 },
                BaseOffAdd = new[] { -0.02, 0.01, 0.03 }
            };
            var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
            using (var rep = new Report(cfg, "HLG WB2 ADIO 2.2 Test")) {
                var eng = new Engine { C = cfg, Meter = panel, Log = rep.Log, Record = rep.Record };
                eng.Auto(panel, rep.FileName("backup.json"), opts);
                var dv = eng.LastDomainVerification;
                assert(cfg.HasHlgAnchor && Math.Abs(cfg.HlgMeasuredWhite - eng.PreAnchor.White) < 1e-6,
                    "HLG WB2pt acquisisce e mantiene congelato HlgMeasuredWhite");
                assert(eng.Accepted && dv != null && dv.Passed && dv.PostGrayRmsDe < dv.PreGrayRmsDe * 0.45,
                    "HLG WB2pt ADIO 2.2 converge e supera Gate Stage 5 ri-ancorato BT.2100-2 (ΔE_ITP " +
                    (dv == null ? "?" : dv.PreGrayRmsDe.ToString("F2") + "→" + dv.PostGrayRmsDe.ToString("F2")) + ")");
                assert(panel.BatchWrites > 0,
                    "HLG WB2pt usa WriteWb2Batch (batch=" + panel.BatchWrites + ", single=" + panel.SingleWrites + ")");
                rep.Complete("OK");
            }
        }

        static void TestHlgPositiveGainClippingGuard(Action<bool, string> assert) {
            var mock = new Tests.FaultableMockQ90T();
            mock.Store["pictureMode"] = "MovieHDR";
            mock.Store["gammaMode"] = "HLG";
            mock.Store["gamma.ST2084"] = 0;
            mock.Store["gamma.HLG"] = 0;
            mock.Store["R-Gain"] = 0; mock.Store["G-Gain"] = 0; mock.Store["B-Gain"] = 0;
            mock.Store["R-Offset"] = 0; mock.Store["G-Offset"] = 0; mock.Store["B-Offset"] = 0;
            var cli = new SamsungClient(mock.Handle, "hlg_clip_tok");
            cli.SetWriteUnlocked(true);
            var cfg = new Setup {
                Standard = SignalStandard.Hlg,
                Hardware = true,
                HlgNominalPeak = 950.0,
                Ceiling = 3000.0,
                Floor = 0.01,
                Limit = 120,
                Repeat = 2,
                DarkRepeat = 2,
                Delay = 0,
                Strategy = AcquisitionStrategy.StrictLab
            };
            var panel = new AnalyticalHdrPanel(cfg) {
                HardwareFlag = true,
                PanelWhite = 950.0,
                PanelBlack = 0.044,
                ClipPositiveGain = true,
                BaseGainMul = new[] { 0.92, 1.00, 1.12 },
                BaseOffAdd = new[] { -0.02, 0.01, 0.02 }
            };
            var meter = new MockProbeMeter(panel, new FaultableRef(mock.Store));
            var opts = new AutoCalPlan {
                Profile = CalProfile.Balance, Result = CalResult.Keep, SkipPreCalBackup = true
            }.Build(cfg);
            string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-hlgclip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                var samsung = new SamsungTvControls(cli, cfg, CancellationToken.None);
                using (var rep = new Report(cfg, "HLG Anti-Clip Test")) {
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(samsung, Path.Combine(tmpDir, "backup.json"), opts);
                    var firstRun = eng.LastJoint.Earlier != null && eng.LastJoint.Earlier.Count > 0 ? eng.LastJoint.Earlier.First() : eng.LastJoint;
                    int rG = Convert.ToInt32(mock.Store["R-Gain"]);
                    int gG = Convert.ToInt32(mock.Store["G-Gain"]);
                    int bG = Convert.ToInt32(mock.Store["B-Gain"]);
                    assert(firstRun.Profile.Jacobian.Any(j => j.Control == "Gain R" && j.PositiveClipped),
                        "HLG anti-clip rilevato PositiveClipped su Gain R");
                    assert(eng.LastJoint.PositiveCeiling != null && eng.LastJoint.PositiveCeiling[0] == 0,
                        "HLG anti-clip blocca PositiveCeiling[0] = 0");
                    assert(eng.Accepted && rG <= 0 && gG <= 0 && bG <= 0,
                        "HLG WB2pt protegge dal clipping su Gain positivo e accetta (R/G/B=" +
                        rG + "/" + gG + "/" + bG + ", accepted=" + eng.Accepted + ")");
                    rep.Complete("OK");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestDryRunNoOpAndSamsungRollback(Action<bool, string> assert) {
            foreach (var std in new[] { SignalStandard.Hdr10, SignalStandard.Hlg }) {
                // 1) Dry-Run restores original state identically
                var dryCfg = new Setup {
                    Standard = std, HdrDiffuseWhite = 203.0, HdrLinearPeak = 450.0, HlgNominalPeak = 950.0,
                    Ceiling = 3000.0, Floor = 0.01, Limit = 120, Repeat = 2, DarkRepeat = 2, Strategy = AcquisitionStrategy.StrictLab
                };
                var dryPanel = new AnalyticalHdrPanel(dryCfg);
                int[] orig = dryPanel.Snapshot();
                var dryOpts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Restore }.Build(dryCfg);
                using (var rep = new Report(dryCfg, "DryRun " + std)) {
                    var eng = new Engine { C = dryCfg, Meter = dryPanel, Log = rep.Log, Record = rep.Record };
                    eng.Auto(dryPanel, rep.FileName("backup.json"), dryOpts);
                    assert(!eng.Accepted && dryPanel.Snapshot().SequenceEqual(orig),
                        std + " WB2pt Dry-Run ripristina integralmente lo stato originale");
                    rep.Complete("OK");
                }

                // 2) No-op when already D65 neutral -> 0 writes, NoChangesApplied == true
                var noopCfg = dryCfg.Clone();
                var noopPanel = new AnalyticalHdrPanel(noopCfg) { NeutralMode = true };
                var noopOpts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(noopCfg);
                using (var rep = new Report(noopCfg, "NoOp " + std)) {
                    var eng = new Engine { C = noopCfg, Meter = noopPanel, Log = rep.Log, Record = rep.Record };
                    eng.Auto(noopPanel, rep.FileName("backup.json"), noopOpts);
                    assert(eng.NoChangesApplied && noopPanel.BatchWrites == 0 && noopPanel.SingleWrites == 0,
                        std + " WB2pt No-op su pannello già neutro (0 scritture)");
                    rep.Complete("OK");
                }

                // 3) SamsungTvControls (FaultableMockQ90T) Dry-Run with certified rollback
                var mock = new Tests.FaultableMockQ90T();
                mock.Store["pictureMode"] = "MovieHDR";
                mock.Store["gammaMode"] = std == SignalStandard.Hlg ? "HLG" : "ST.2084";
                mock.Store["gamma.ST2084"] = 0;
                mock.Store["gamma.HLG"] = 0;
                mock.Store["R-Gain"] = 0; mock.Store["G-Gain"] = 0; mock.Store["B-Gain"] = 0;
                mock.Store["R-Offset"] = 0; mock.Store["G-Offset"] = 0; mock.Store["B-Offset"] = 0;
                var cli = new SamsungClient(mock.Handle, "hdr_wb2_tok");
                cli.SetWriteUnlocked(true);
                var hwCfg = new Setup {
                    Standard = std, Hardware = true, HdrDiffuseWhite = 203.0, HdrLinearPeak = 450.0, HlgNominalPeak = 950.0,
                    Ceiling = 3000.0, Floor = 0.01, Limit = 120, Repeat = 2, DarkRepeat = 2,
                    Delay = 0, Strategy = AcquisitionStrategy.StrictLab
                };
                var refPanel = new AnalyticalHdrPanel(hwCfg) { HardwareFlag = true };
                var meter = new MockProbeMeter(refPanel, new FaultableRef(mock.Store));
                var hwOpts = new AutoCalPlan {
                    Profile = CalProfile.Balance, Result = CalResult.Restore, SkipPreCalBackup = true
                }.Build(hwCfg);
                string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-hdrwb2-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                try {
                    var samsung = new SamsungTvControls(cli, hwCfg, CancellationToken.None);
                    using (var rep = new Report(hwCfg, "Samsung DryRun " + std)) {
                        var eng = new Engine { C = hwCfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(samsung, Path.Combine(tmpDir, "backup.json"), hwOpts);
                        assert(!eng.Accepted &&
                            Convert.ToInt32(mock.Store["R-Gain"]) == 0 &&
                            Convert.ToInt32(mock.Store["G-Gain"]) == 0 &&
                            Convert.ToInt32(mock.Store["B-Gain"]) == 0 &&
                            Convert.ToInt32(mock.Store["R-Offset"]) == 0 &&
                            Convert.ToInt32(mock.Store["G-Offset"]) == 0 &&
                            Convert.ToInt32(mock.Store["B-Offset"]) == 0 &&
                            mock.WriteCount > 0,
                            std + " WB2pt SamsungTvControls Dry-Run + rollback certificato (writes=" + mock.WriteCount + ")");
                        rep.Complete("OK");
                    }
                } finally {
                    try { Directory.Delete(tmpDir, true); } catch { }
                }
            }
        }

        static void TestHdrBlocksWb20AndCmsAdio(Action<bool, string> assert) {
            foreach (var std in new[] { SignalStandard.Hdr10, SignalStandard.Hlg }) {
                var c = new Setup { Standard = std, Multipoint = true, Limit = 120 };
                var oWb20 = new CalibrationOptions { RunWb2 = false, RunWb20 = true, UseJointWb20 = true, RunCms = false, RunEotf = false };
                Throws<InvalidOperationException>(() => oWb20.ValidateWb22(c), assert, std + " blocca WB20 ADIO 2.2");

                var oCms = new CalibrationOptions {
                    RunWb2 = true, UseJointWb2 = true, MapExtended = true, RbIterations = 2,
                    RunCms = true, Cms22 = new CmsPolicy(), RunEotf = false, RunWb20 = false
                };
                Throws<InvalidOperationException>(() => oCms.ValidateWb22(c), assert, std + " blocca CMS ADIO 2.2");
            }
        }
    }
}
