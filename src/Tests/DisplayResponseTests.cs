// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void DisplayResponseTests() {
            // Arbitrary control names, asymmetric ranges, no TV protocol.
            int a = 4, b = 0;
            var axes = new[] {
                new ResponseAxis("A", a, 0, 5, 2, n => a = n),
                new ResponseAxis("B", b, -5, 5, 2, n => b = n),
                new ResponseAxis("limit", 5, 0, 5, 2, n => { throw new Exception("Bound"); })
            };
            var model = new DisplayResponse();
            model.Acquire(axes, new[] {30,80,100}, new[] {"A","B"}, (name, l) =>
                new ResponsePoint { Level = l, X = l + a, Y = l + a * 2 - b * 3, Z = l - b, Replicas = 3 },
                null, CancellationToken.None);
            Assert(a == 4 && b == 0 && model.Complete && model.Skipped.Single() == "limit", "Mappa · ritorno e limiti");
            Assert(model.Jacobian.Count == 6 && model.Jacobian[0].Step == 1, "Mappa · riduzione passo");
            Near(model.Jacobian[0].DY, 2);
            Near(model.Jacobian[3].DY, -3);
            Assert(model.Validation.Count == 3 && model.Validation.All(v => v.ErrorUvMilli < 1e-8 && v.ErrorYPct == 0),
                "Mappa · predizione congiunta XYZ su configurazione esclusa dal fit");
            Throws<ArgumentOutOfRangeException>(() => model.Predict(80, new Dictionary<string,int> { {"A", 2} }));
            Throws<ArgumentOutOfRangeException>(() => model.Predict(30, new Dictionary<string,int> { {"limit", 1} }));

            var setup = new Setup { Delay = 0, Meter = "SIM" };
            var sim = new VirtualTv(setup);
            var original = sim.Snapshot();
            var options = new CalibrationOptions { MapResponse = true, MapPanelLight = true, DryRun = true,
                RunEotf = false, RunCms = false, RunWb2 = true };
            foreach (bool extended in new[] {false,true}) {
                options.MapExtended = extended;
                using (var rep = new Report(setup, "Mappa SIM")) {
                    var eng = new Engine { C = setup, Meter = sim, Record = rep.Record, Log = rep.Log };
                    eng.Auto(sim, rep.FileName("backup.json"), options);
                    var m = eng.LastResponse;
                    int levels = extended ? 6 : 3;
                    Assert(m.Complete && m.Restored && !eng.Accepted && sim.Snapshot().SequenceEqual(original), "Mappa · sessione reversibile");
                    Assert(m.Skipped.Contains("Backlight") && m.Scans.Count == 15 && m.Jacobian.Count == 6 * levels,
                        "Mappa · display senza luce regolabile");
                    Assert(eng.PatchReads == 15 * levels && eng.AnchorCacheHits == 0 && m.Validation.Count == levels, "Mappa · conteggi");
                    Assert(m.Scans.All(s => s.Points.All(p => p.ReadingId > 0 && p.Replicas >= 2)), "Mappa · repliche collegate");
                    Assert(m.Jacobian.Any(j => j.Control == "Gain B" && j.Level == 30 && Math.Abs(j.DvMilli) > 0.01), "Mappa · risposta incrociata");
                    rep.Response = m;
                    rep.Complete("OK");
                    var json = File.ReadAllText(rep.FileName("display-response.json"));
                    var copy = new JavaScriptSerializer().Deserialize<DisplayResponse>(json);
                    Assert(copy.Restored && copy.Scans.Count == m.Scans.Count && copy.Jacobian.Count == m.Jacobian.Count &&
                        File.ReadAllText(rep.FileName("report.html")).Contains("Risposta del display"), "Mappa · report e JSON");
                }
            }

            using (var cts = new CancellationTokenSource())
            using (var rep = new Report(setup, "Interruzione mappa")) {
                var eng = new Engine { C = setup, Meter = sim, Stop = cts.Token, Log = rep.Log };
                eng.Record = (phase, r) => { if (!sim.Snapshot().SequenceEqual(original)) cts.Cancel(); };
                Throws<OperationCanceledException>(() => eng.Auto(sim, rep.FileName("backup.json"), options));
                Assert(!eng.LastResponse.Complete && eng.LastResponse.Restored && sim.Snapshot().SequenceEqual(original),
                    "Mappa · cancellazione durante misura ripristina lo stato");
                options.DryRun = false;
                Throws<InvalidOperationException>(() => eng.Auto(sim, rep.FileName("backup.json"), options));
                options.DryRun = true;
            }

            var mock = new FaultableMockQ90T();
            var client = new SamsungClient(mock.Handle, "tok", "CERT_MAP");
            client.SetWriteUnlocked(true);
            using (var rep = new Report(setup, "Mappa luce")) {
                var ctrl = new SamsungTvControls(client, setup, CancellationToken.None);
                Throws<InvalidOperationException>(() => ctrl.BindPanelLight());
                var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log, options);
                var light = ctrl.BindPanelLight();
                Assert(light.Center == 13 && light.Radius == 1, "Backlight · origine da backup");
                Throws<InvalidOperationException>(() => light.Set(15));
                light.Set(12);
                Assert(Convert.ToInt32(mock.Store["backlight"]) == 12, "Backlight · prova verificata");
                tx.Restore(tx.Original);
                Throws<InvalidOperationException>(() => light.Set(12));
                Assert(tx.LastRestoreCertified && Convert.ToInt32(mock.Store["backlight"]) == 13, "Backlight · ripristino integrale");
            }
            Assert(SamsungClient.ComputeRestorePhaseTimeoutMs(5, 0, 6) >= 180000, "Ripristino CMS · budget per canale");

            // Exercise the real control adapter with a fake transport and a deterministic meter.
            foreach (bool drop in new[] { false, true }) {
                var hw = new Setup { Hardware = true, Delay = 0 };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_MAP");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(hw, "Trasporto simulato")) {
                    var ctrl = new SamsungTvControls(transport, hw, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => p.Target * (Convert.ToDouble(fake.Store["backlight"]) / 13) };
                    var eng = new Engine { C = hw, Meter = meter, Log = rep.Log, Record = rep.Record };
                    bool injected = false;
                    fake.OnAfterApply = (method, param, write) => {
                        if (drop && write && !injected && Convert.ToInt32(fake.Store["backlight"]) == 12) {
                            injected = true;
                            throw new IOException("Risposta assente dopo scrittura");
                        }
                    };
                    options.MapExtended = false;
                    if (drop) {
                        try { eng.Auto(ctrl, rep.FileName("backup.json"), options); }
                        catch (Exception) { if (!injected) throw; }
                        Assert(injected && !eng.LastResponse.Complete, "Mappa · risposta persa dopo modifica luce");
                    } else {
                        eng.Auto(ctrl, rep.FileName("backup.json"), options);
                        Assert(eng.LastResponse.Complete && eng.PatchReads == 51, "Mappa · 7 controlli");
                        Near(eng.LastResponse.Jacobian.Single(j => j.Control == "Backlight" && j.Level == 100).DYPercent, 100.0/13);
                    }
                    Assert(eng.LastResponse.Restored && ctrl.LastRestoreVerification.FullCertified &&
                        Convert.ToInt32(fake.Store["backlight"]) == 13, "Mappa · ripristino dopo sessione su trasporto simulato");
                }
            }

            // W100 at the end of the run falls outside the strict band. Keep the two
            // independent series deterministic, while ADIO itself drives a simulated display.
            foreach (string scenario in new[] { "strict", "accept", "decline", "hard", "dry" }) {
                var c = new Setup { Delay = 0, Meter = "SIM" };
                var display = new VirtualTv(c) { Noise = 0 };
                bool post = false, asked = false;
                int whites = 0;
                var meter = new ScriptedMeter { Next = (p, seq) => {
                    if (post) {
                        if (p.Grey && p.Ire == 100) return p.Target * (scenario == "hard" ? 0.90 : 0.974);
                        return p.Target;
                    }
                    return display.Read(p, CancellationToken.None);
                }};
                using (var rep = new Report(c, "Avviso " + scenario)) {
                    var eng = new Engine { C = c, Meter = meter, Log = rep.Log, Record = (phase, reading) => {
                        rep.Record(phase, reading);
                        if (phase == "ADIO Check W100" || phase == "ADIO Recovery W100") post = true;
                        if (phase == "Ancoraggio Post") whites++;
                    }};
                    if (scenario != "strict") eng.ReviewWarning = message => {
                        asked = message.Contains("Conferma") && message.Contains("97%");
                        return scenario == "accept";
                    };
                    eng.Auto(display, rep.FileName("backup.json"), new CalibrationOptions {
                        DryRun = scenario == "dry", RunCms = false, RunEotf = false, UseAdioWb2 = true });
                    Assert(eng.Wb2Samples.Count == eng.LastAdioTelemetry.PatchReads &&
                        eng.Wb2Samples.Any(s => s.Phase.StartsWith("ADIO Cross")) &&
                        eng.Wb2Samples.All(s => s.State.Length == 6 && s.ReadingId > 0), "Traccia completa WB2 · " + scenario);
                    rep.Wb2Samples = eng.Wb2Samples;
                    rep.CandidateGate = eng.CandidateGate;
                    rep.AdioTelemetry = eng.LastAdioTelemetry;
                    rep.DomainVerification = eng.LastDomainVerification;
                    rep.ReviewDecision = eng.ReviewDecision;
                    rep.Complete("OK");
                    Assert(File.Exists(rep.FileName("wb2-samples.json")) && File.Exists(rep.FileName("candidate-verification.json")),
                        "Traccia e candidata su disco · " + scenario);
                    bool warning = scenario == "accept" || scenario == "decline";
                    Assert(asked == warning && whites == (warning ? 2 : 1), "Avviso e seconda verifica · " + scenario);
                    Assert(!eng.CandidateGate.Passed && eng.Accepted == (scenario == "accept"), "Esito separato · " + scenario);
                    if (!eng.Accepted) Assert(display.Snapshot().All(x => x == 0), "Rollback · " + scenario);
                }
            }

            var d = new DomainVerificationResult {
                PassColorDomain = true, PassGrayDomain = true, PassPureEotf = true, PassTotalY = true,
                GrayCount = 7, ColorCount = 6, PreGrayNoise = 0.3, PostGrayNoise = 0.4,
                PreGrayRmsDe = 3.04, PostGrayRmsDe = 2.15, PreColorRmsDe = 2.73, PostColorRmsDe = 2.38,
                PreOverallRmsDe = 2.90, PostOverallRmsDe = 2.26,
                Photometry = new PhotometricDecomposition { DeltaWhitePct = -2.57, LevelCount = 7,
                    DeltaTotalMeanAbsYPct = -1.34, DeltaPureEotfMeanAbsYPct = -0.16 }
            };
            for (int i = 0; i < 7; i++) d.Photometry.Levels.Add(new PhotometricLevelDelta());
            Assert(PhotometricReview.Eligible(d, 13) && !d.Passed, "Avviso · candidata 23:24, vincoli originali preservati");
            Assert(!PhotometricReview.Eligible(d, 14), "Avviso · verifica incompleta");
            d.Photometry.DeltaWhitePct = -5.01;
            Assert(!PhotometricReview.Eligible(d, 13), "Avviso · perdita eccessiva");
            d.Photometry.DeltaWhitePct = -2.57;
            d.PassColorDomain = false;
            Assert(!PhotometricReview.Eligible(d, 13), "Avviso · regressione gamut");
            d.PassColorDomain = true;
            d.Photometry.DeltaTotalMeanAbsYPct = double.NaN;
            Assert(!PhotometricReview.Eligible(d, 13), "Avviso · dato mancante");
        }
    }
}
