// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static CalibrationOptions JointOptions() {
            return new CalibrationOptions { UseJointWb2 = true, UseAdioWb2 = true, RunWb2 = true,
                RunEotf = false, RunCms = false };
        }

        static void JointWb2Tests() {
            CheckExperimentalWb();
            foreach (bool extended in new[] {false,true}) {
                foreach (bool eotf in new[] {false,true}) {
                    var c = new Setup { Delay = 0, Meter = "SIM", Strategy = AcquisitionStrategy.StrictLab };
                    var tv = new VirtualTv(c);
                    using (var rep = new Report(c, "ADIO v2.1 SIM")) {
                        var engine = new Engine { C = c, Meter = tv, Record = rep.Record, Log = rep.Log };
                        var opts = JointOptions();
                        opts.Iterations = AdioIterations.Preset(0);
                        opts.MapExtended = extended;
                        opts.RunEotf = eotf;
                        engine.Auto(tv, rep.FileName("backup.json"), opts);
                        var j = engine.LastJoint;
                        Assert(j.Selected && engine.CandidateGate.PostOverallRmsDe < engine.Before &&
                            engine.Accepted == engine.LastDomainVerification.Passed &&
                            (engine.Accepted || engine.Learning.Checks.Count > 0),
                            "V2 · selezione e validazione " + extended + "/" + eotf);
                        Assert(j.Trials.Count >= 2 && j.Trials.Count <= 4 && j.Trials.Last().Measurement.Name == "Conferma congiunta",
                            "V2 · nuova misura migliore");
                        Assert(j.SelectedDelta.Take(3).Any(v => v != 0) && j.SelectedDelta.Skip(3).Any(v => v != 0),
                            "V2 · Gain e Offset nella stessa mossa");
                        Assert(j.MappingTrials == 13 && j.Evaluated >= 15611 && j.Profile.Jacobian.Count == (extended ? 36 : 18),
                            "V2 · matrice e budget");
                        Assert(j.Trials.All(t => t.Delta.All(v => Math.Abs(v) <= 2)) && (engine.Accepted ? j.SelectedDelta.SequenceEqual(tv.Snapshot().Take(6)) : tv.Snapshot().All(x => x == 0)),
                            "V2 · passi e stato fisico coerenti");
                        var excluded = Patterns.Fit(c, true).Where(p => p.Grey).Select(p => p.Ire);
                        Assert(!j.Profile.Jacobian.Any(row => excluded.Contains(row.Level)), "V2 · verifica indipendente separata");
                        rep.Joint = j;
                        rep.Complete("OK");
                        var json = File.ReadAllText(rep.FileName("adio-joint.json"));
                        Assert(new JavaScriptSerializer().Deserialize<JointRun>(json).Selected &&
                            File.ReadAllText(rep.FileName("report.html")).Contains("selezione WB2"), "V2 · report");
                    }
                }
            }

            var cfg = new Setup { Delay = 0 };
            var sim = new VirtualTv(cfg);
            DisplayResponse map;
            using (var rep = new Report(cfg, "Profilo precedente")) {
                var e = new Engine { C = cfg, Meter = sim };
                e.Auto(sim, rep.FileName("backup.json"), new CalibrationOptions {
                    MapResponse = true, RunCms = false, RunEotf = false, DryRun = true });
                map = e.LastResponse;
            }
            foreach (string mode in new[] {"reuse","context","changed","drift","budget","cancel","reject","confirmation","fail"}) {
                var c = cfg.Clone();
                var tv = new VirtualTv(c);
                var opts = JointOptions();
                opts.Iterations = AdioIterations.Preset(0);
                opts.PreviousMap = map;
                opts.DryRun = true;
                if (mode == "context") c.Area++;
                if (mode == "changed") tv.Change(0, 1);
                if (mode == "drift") tv.PanelWhite *= 1.04;
                if (mode == "budget") { opts.PreviousMap = null; c.Limit = 10; }
                int[] initial = tv.Snapshot();
                using (var cts = new CancellationTokenSource())
                using (var rep = new Report(c, "Mappa " + mode)) {
                    var e = new Engine { C = c, Meter = tv, Log = rep.Log, Stop = cts.Token };
                    bool fired = false;
                    e.Record = (phase, r) => {
                        rep.Record(phase, r);
                        if (!fired && phase == (mode == "confirmation" ? "Conferma congiunta" : "Prova congiunta 1")) {
                            fired = true;
                            if (mode == "cancel") cts.Cancel();
                            if (mode == "fail") throw new IOException("Sonda non disponibile");
                            if (mode == "reject" || mode == "confirmation") r.XYZ = r.XYZ * 0.90;
                        }
                    };
                    Action run = () => e.Auto(tv, rep.FileName("backup.json"), opts);
                    if (mode == "cancel") Throws<OperationCanceledException>(run);
                    else if (mode == "fail") Throws<IOException>(run);
                    else run();
                    Assert(!e.Accepted && initial.SequenceEqual(tv.Snapshot()), "V2 · ripristino " + mode);
                    Assert(e.Trials <= 24 && e.LastJoint.DecisionReads + (e.LastAdioTelemetry == null ? 0 : e.LastAdioTelemetry.PatchReads) <= 36,
                        "V2 · budget decisionale condiviso " + mode);
                    var j = e.LastJoint;
                    if (mode == "reuse") Assert(j.Reused && j.MappingTrials == 0 && j.Selected, "V2 · riuso e controllo ottico");
                    if (mode == "context" || mode == "changed" || mode == "drift")
                        Assert(!j.Reused && j.MappingTrials == 13, "V2 · profilo scaduto " + mode);
                    if (mode == "budget")
                        Assert(j.StopReason == AdaptiveSearch.Budget && !j.Selected && e.LastAdioTelemetry == null &&
                            e.Trials == 0, "V2 · esaurimento budget non autorizza il fallback");
                    if (mode == "reject" || mode == "confirmation")
                        Assert(j.Unreliable && (mode != "confirmation" || !j.Selected) && e.LastAdioTelemetry == null && e.Trials <= c.Limit, "V2.1 · resta nel motore " + mode);
                    if (mode == "cancel" || mode == "fail") Assert(fired && e.LastAdioTelemetry == null, "V2 · arresto " + mode);
                }
            }
            map.Validation[0].ErrorUvMilli = 4;
            Assert(!JointWb2.Reliable(map, new[] {30,80,100}), "V2 · scarta modello non predittivo");
            map.Validation[0].ErrorUvMilli = 0;
            map.MaxReturnYPct = double.NaN;
            Assert(!JointWb2.Reliable(map, new[] {30,80,100}), "V2 · scarta deriva non valida");

            // A two-step red correction alone costs 3% Y. One panel-light step compensates it.
            foreach (string mode in new[] { "apply", "dry", "holdout", "lost" }) {
                var c = new Setup { Delay = 0, Hardware = true };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_JOINT");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(c, "Controllore fittizio " + mode)) {
                    var ctrl = new SamsungTvControls(transport, c, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int red = Convert.ToInt32(fake.Store["R-Gain"]) - 10;
                        int light = Convert.ToInt32(fake.Store["backlight"]) - 13;
                        if (mode == "holdout" && red == -2 && p.Ire == 74) return p.Target * 0.75;
                        return p.Target * (1 + 0.015 * red + 0.03 * light) + new V((red+2)*0.03*p.Target.Y, 0, 0);
                    }};
                    bool injected = false;
                    fake.OnAfterApply = (method, param, write) => {
                        if (write && mode == "lost" && !injected && Convert.ToInt32(fake.Store["R-Gain"]) == 8 &&
                            Convert.ToInt32(fake.Store["backlight"]) == 14) {
                            injected = true; throw new IOException("Risposta assente dopo scrittura congiunta");
                        }
                    };
                    var opts = JointOptions();
                    opts.MapPanelLight = true;
                    opts.DryRun = mode == "dry";
                    var engine = new Engine { C = c, Meter = meter, Log = rep.Log, Record = rep.Record };
                    Action run = () => engine.Auto(ctrl, rep.FileName("backup.json"), opts);
                    if (mode == "lost") {
                        Throws<IOException>(run);
                        Assert(injected, "V2 · perdita risposta luce");
                    } else {
                        run();
                        Assert(engine.LastJoint.Selected && engine.LastJoint.SelectedDelta.SequenceEqual(new[]{-2,0,0,0,0,0,1}),
                            "V2 · compensazione retroilluminazione");
                        if (mode == "holdout") Assert(!engine.CandidateGate.Passed, "V2 · veto serie indipendente");
                    }
                    bool keep = mode == "apply";
                    Assert(engine.Accepted == keep && Convert.ToInt32(fake.Store["backlight"]) == (keep ? 14 : 13)
                        && Convert.ToInt32(fake.Store["R-Gain"]) == (keep ? 8 : 10), "V2 · esito hardware simulato " + mode);
                    if (!keep) Assert(ctrl.LastRestoreVerification.FullCertified, "V2 · certificazione " + mode);
                }
            }
        }
    }
}
