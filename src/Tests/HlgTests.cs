// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    static class HlgTests {
        static void Throws<T>(Action action, Action<bool, string> assert, string label) where T : Exception {
            bool caught = false;
            try { action(); }
            catch (T) { caught = true; }
            assert(caught, label);
        }

        public static void Run(Action<bool, string> assert) {
            TestSetupThreeStateJson(assert);
            TestHlgMathAndOotf(assert);
            TestHlgReadingAndDlnaAlignment(assert);
            TestSamsungThreeStateAndHlgBackup(assert);
        }

        static void TestSetupThreeStateJson(Action<bool, string> assert) {
            var sHdrLegacy = new Setup { Hdr = true };
            assert(sHdrLegacy.Standard == SignalStandard.Hdr10 && sHdrLegacy.IsHdr10 && sHdrLegacy.IsHdr && !sHdrLegacy.IsHlg && !sHdrLegacy.IsSdr,
                "Setup { Hdr = true } mappa a SignalStandard.Hdr10");

            var sHlg = new Setup { Standard = SignalStandard.Hlg };
            assert(sHlg.Hdr && sHlg.IsHlg && sHlg.IsHdr && !sHlg.IsHdr10 && sHlg.Context.StartsWith("HLG|", StringComparison.Ordinal),
                "Setup { Standard = Hlg } espone Hdr=true, IsHlg=true, Context HLG|...");

            var sBackSdr = new Setup { Standard = SignalStandard.Hlg };
            sBackSdr.Hdr = false;
            assert(sBackSdr.Standard == SignalStandard.Sdr && sBackSdr.IsSdr && !sBackSdr.Hdr,
                "Setup Hdr=false da HLG riporta a SignalStandard.Sdr");

            var js = new JavaScriptSerializer();
            var j1 = js.Deserialize<Setup>("{\"Hdr\":true}");
            var j2 = js.Deserialize<Setup>("{\"Hdr\":false}");
            var j3 = js.Deserialize<Setup>("{\"Standard\":2,\"Hdr\":true}");
            var j4 = js.Deserialize<Setup>("{\"Hdr\":true,\"Standard\":2}");
            assert(j1.Standard == SignalStandard.Hdr10 && j2.Standard == SignalStandard.Sdr &&
                   j3.Standard == SignalStandard.Hlg && j4.Standard == SignalStandard.Hlg,
                "JSON backward-compat Setup Standard/Hdr indipendente dall'ordine");

            var sdrKey = new Setup { Standard = SignalStandard.Sdr }.AcquisitionKey();
            var hlgKey = new Setup { Standard = SignalStandard.Hlg }.AcquisitionKey();
            var hlgDlnaKey = new Setup { Standard = SignalStandard.Hlg, PatternSource = PatternSourceKind.Dlna }.AcquisitionKey();
            assert(!sdrKey.Contains("|HLG|") && hlgKey.Contains("|HLG|") && !hlgKey.EndsWith("|DLNA") && hlgDlnaKey.Contains("|HLG|") && hlgDlnaKey.EndsWith("|DLNA"),
                "AcquisitionKey distingue SDR, HLG DX11 e HLG DLNA");
        }

        static void TestHlgMathAndOotf(Action<bool, string> assert) {
            double y0 = Science.HlgEotf(0.0, 1000.0, 0.044);
            double y1 = Science.HlgEotf(1.0, 1000.0, 0.044);
            double y75Clean = Science.HlgEotf(0.75, 1000.0, 0.0);
            assert(Math.Abs(y0 - 0.044) < 1e-10 && Math.Abs(y1 - 1000.0) < 1e-4 && Math.Abs(y75Clean - 203.1521) < 0.01,
                "HLG BT.2100-2 bordi esatti (0→Lb, 1→Lw, 75%@Lb=0→203.15 nit)");

            double maxRt = 0.0;
            V[] samples = {
                new V(0.75, 0.20, 0.20),
                new V(0.20, 0.75, 0.20),
                new V(0.20, 0.20, 0.75),
                new V(0.90, 0.50, 0.30),
                new V(0.75, 0.75, 0.00)
            };
            foreach (var s in samples) {
                V fd = Science.HlgEotf(s, 1000.0, 0.044);
                V back = Science.HlgEotfInverse(fd, 1000.0, 0.044);
                double err = Math.Max(Math.Abs(back.X - s.X), Math.Max(Math.Abs(back.Y - s.Y), Math.Abs(back.Z - s.Z)));
                if (err > maxRt) maxRt = err;
            }
            assert(maxRt < 1e-11, "HLG BT.2100-2 round-trip 3D RGB OOTF (" + maxRt.ToString("E2") + ")");

            V sat = new V(0.75, 0.0, 0.0);
            V fd3d = Science.HlgEotf(sat, 1000.0, 0.01);
            double scalarR = Science.HlgEotf(0.75, 1000.0, 0.01);
            assert(Math.Abs(fd3d.X - scalarR) > 30.0,
                "HLG OOTF 3D accoppiata differisce dal calcolo scalare su colori saturi (Δ=" + Math.Abs(fd3d.X - scalarR).ToString("F1") + " nit)");

            double deI, deC;
            V refXyz = Science.D65 * 203.0;
            V dimXyz = Science.D65 * 190.0;
            double itp = Science.ItpComponents(dimXyz, refXyz, out deI, out deC);
            double direct = Science.ITP(dimXyz, refXyz);
            assert(Math.Abs(itp - direct) < 1e-12 && deC < 1e-9 && deI > 3.0,
                "ItpComponents esatta e deC=0 su pura luminanza D65");
        }

        static void TestHlgReadingAndDlnaAlignment(Action<bool, string> assert) {
            var hlg = new Setup {
                Standard = SignalStandard.Hlg,
                HlgNominalPeak = 1000.0,
                HlgMeasuredWhite = 1000.0,
                HlgMeasuredBlack = 0.044,
                HdrLinearPeak = 500.0,
                CLL = 100,
                Ceiling = 2000.0,
                Floor = 0.01
            };
            var p100 = new Patch(hlg, "HLG 100%", V.Grey(hlg.Code(1.0)), true);
            var r100 = new Reading(hlg, p100, new[] { p100.Target, p100.Target }, "Test");
            assert(!r100.RollOff && !r100.AboveMaxCLL && r100.IsChromaticValid && r100.Reference.StartsWith("HLG|", StringComparison.Ordinal),
                "Reading HLG: RollOff=false e AboveMaxCLL=false anche a 100% HLG (1000 nit)");

            // DLNA YCbCr10 target alignment on colored patch (HDR10 & HLG), untouched on gray / DX11
            var hdrDx = new Setup { Standard = SignalStandard.Hdr10, PatternSource = PatternSourceKind.Dx11, HdrDiffuseWhite = 120.0 };
            var hdrDlna = hdrDx.Clone();
            hdrDlna.PatternSource = PatternSourceKind.Dlna;
            var colDx = Patterns.Colour(hdrDx, 0, 1.0, 120.0);
            var colDlna = Patterns.Colour(hdrDlna, 0, 1.0, 120.0);
            assert((colDx.Codes - colDlna.Codes).Norm == 0 && (colDx.Target - colDlna.Target).Norm > 0.1,
                "Patch DLNA colorato HDR10 allinea Target alla quantizzazione YCbCr10");

            var gDx = Patterns.Gray(hdrDx, 203.0);
            var gDlna = Patterns.Gray(hdrDlna, 203.0);
            assert((gDx.Target - gDlna.Target).Norm < 1e-12,
                "Patch DLNA grigio HDR10 identico a DX11");

            var hlgVui = new Setup { Standard = SignalStandard.Hlg, DlnaHlgSignaling = HlgSignalingMode.VuiAribStdB67 };
            var hlgDvb = new Setup { Standard = SignalStandard.Hlg, DlnaHlgSignaling = HlgSignalingMode.DvbCompatAtcSei };
            var hp = new Patch(hlgVui, "HLG 75%", V.Grey(hlgVui.Code(0.75)), true);
            string pVui = FfmpegHevcChunkProvider.BuildX265Params(hlgVui, hp);
            string pDvb = FfmpegHevcChunkProvider.BuildX265Params(hlgDvb, hp);
            assert(pVui.Contains("transfer=arib-std-b67") && !pVui.Contains("atc-sei"),
                "BuildX265Params HLG VuiAribStdB67 usa transfer=arib-std-b67 senza atc-sei");
            assert(pDvb.Contains("transfer=bt2020-10") && pDvb.Contains("atc-sei=18"),
                "BuildX265Params HLG DvbCompatAtcSei usa transfer=bt2020-10:atc-sei=18");
        }

        static void TestSamsungThreeStateAndHlgBackup(Action<bool, string> assert) {
            const string tok = "hlg_phase2_token";
            string[] modes = { "BT.1886", "ST.2084", "HLG" };
            SignalStandard[] sigs = { SignalStandard.Sdr, SignalStandard.Hdr10, SignalStandard.Hlg };

            // All 6 mismatch pairs must throw InvalidOperationException with WriteCount == 0
            for (int mi = 0; mi < modes.Length; mi++) {
                for (int si = 0; si < sigs.Length; si++) {
                    if (mi == si) continue;
                    var mock = new Tests.FaultableMockQ90T();
                    mock.Store["gammaMode"] = modes[mi];
                    mock.Store["gamma.BT1886"] = 0;
                    mock.Store["gamma.ST2084"] = 0;
                    mock.Store["gamma.HLG"] = 0;
                    var cli = new SamsungClient(mock.Handle, tok);
                    cli.SetWriteUnlocked(true);
                    var cfg = new Setup { Standard = sigs[si] };
                    Throws<InvalidOperationException>(() => new SamsungTvControls(cli, cfg, CancellationToken.None),
                        assert, "SamsungTvControls blocca mismatch " + modes[mi] + " vs " + sigs[si]);
                    assert(mock.WriteCount == 0, "Zero scritture su mismatch " + modes[mi] + " vs " + sigs[si]);
                }
            }

            // Matching HLG session: open, backup Schema V3 (SignalMode=HLG, gamma.HLG), modify & restore WB2 + gamma.HLG
            var hlgMock = new Tests.FaultableMockQ90T();
            hlgMock.Store["gammaMode"] = "HLG";
            hlgMock.Store["pictureMode"] = "MovieHDR";
            hlgMock.Store["gamma.HLG"] = 1;
            var hlgCli = new SamsungClient(hlgMock.Handle, tok);
            hlgCli.SetWriteUnlocked(true);
            var hlgCfg = new Setup { Standard = SignalStandard.Hlg, Multipoint = false };
            string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-hlg-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string journalPath = Path.Combine(tmpDir, "tv-journal.json");
                var ctrl = new SamsungTvControls(hlgCli, hlgCfg, CancellationToken.None);
                var opts = new CalibrationOptions { RunEotf = true, RunWb2 = true, RunWb20 = false, RunCms = false, DryRun = false };
                ctrl.PrepareForCalibration(opts, journalPath, null);
                var loaded = hlgCli.LoadBackup(journalPath);
                assert(loaded != null && loaded.SchemaVersion >= 3 && loaded.SignalMode == "HLG" &&
                       loaded.Values.ContainsKey("gamma.HLG") && loaded.Values["gamma.HLG"] == "1",
                    "Backup Schema V3 HLG salvato e verificato con SignalMode=HLG e gamma.HLG");

                int[] orig = ctrl.Snapshot();
                assert(orig[6] == 1, "Snapshot HLG legge gamma.HLG su indice 6");
                ctrl.Change(0, orig[0] - 2);
                ctrl.Change(6, -1);
                assert(Convert.ToInt32(hlgMock.Store["gamma.HLG"]) == -1, "Scrittura gamma.HLG (indice 6) applicata con readback");
                ctrl.RestoreState(orig, null);
                assert(Convert.ToInt32(hlgMock.Store["gamma.HLG"]) == 1 &&
                       Convert.ToInt32(hlgMock.Store["R-Gain"]) == orig[0],
                    "RestoreState HLG ripristina gamma.HLG e WB2 al valore originale");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }
    }
}
