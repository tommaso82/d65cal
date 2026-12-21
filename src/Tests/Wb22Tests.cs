// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void CheckReusedSlopeBounds() {
            Near(JointWb2.NoisePadPct(new ResponsePoint { Y = 40, SigmaY = 0.16 }), 0.2);
            Near(JointWb2.NoisePadPct(new ResponsePoint { Y = 80, SigmaY = 0.32 }), 0.2);
            Near(JointWb2.NoisePadPct(new ResponsePoint { Y = 80, SigmaY = 0.001 }), 0.08);
            var cfg = new Setup { Delay = 0, White = 120 };
            int[] levels = {20,30,50,80,90,100};
            var axes = Enumerable.Range(0,6).Select(i => new ResponseAxis("ch"+i,0,-12,12,2,v => {})).ToArray();
            foreach (bool curved in new[] {false,true}) {
                var run = new JointRun { Profile = new DisplayResponse(), Baseline = new ResponseScan(),
                    Reused = true, Experimental = new Wb22Step { RbIndex = 1 }, Limits = AdioIterations.Preset(1) };
                var slopes = levels.Select(l => new V[6]).ToArray();
                for (int i = 0; i < levels.Length; i++) {
                    var target = Patterns.Gray(cfg,levels[i]).Target;
                    run.Baseline.Points.Add(new ResponsePoint { Level = levels[i], X = target.X - 0.04*target.Y,
                        Y = target.Y, Z = target.Z, Replicas = 3 });
                    slopes[i][0] = new V(0.02*target.Y,0,0);
                    foreach (var a in axes) run.Profile.Jacobian.Add(new ResponseSlope { Control = a.Id,
                        Level = levels[i], Step = 2, Curved = curved && i == 0 && a == axes[0] });
                }
                var search = new JointWb2(cfg,new AdioGuards(),120,axes,levels,run,CancellationToken.None,null,null,slopes);
                search.Search(1, name => run.Baseline);
                Assert(run.Trials.First().Delta[0] == (curved ? 1 : 2), "RB · limite di curvatura sul primo livello");
            }
        }

        static void CheckFixedWbPolicy() {
            foreach (string mode in new[] {"keep","review","decline","finalOnly","white","rise","total","shape","patch","late","overall","dry","strict"}) {
                var cfg = new Setup { Delay = 0, Meter = "SIM", Gamma = 2.2, OverrideSdrBlack = true };
                var tv = new VirtualTv(cfg);
                var original = tv.Snapshot();
                var opts = new AutoCalPlan { Profile = CalProfile.ExperimentalWb,
                    Result = mode == "dry" ? CalResult.Restore : CalResult.Keep }.Build(cfg);
                if (mode == "strict") opts.DomainGate = DomainGateCriteria.AdioSdrV1PreRegistered();
                int prompts = 0, anchors = 0;
                bool verification = false;
                using (var rep = new Report(cfg, "Verifica WB2 " + mode)) {
                    var meter = new ScriptedMeter { Next = (patch, seq) => {
                        if (!patch.Grey) return patch.Target;
                        if (verification && patch.Ire == 100)
                            return patch.Target * (mode == "white" ? 0.94 : mode == "rise" ? 1.06 :
                                mode == "finalOnly" || mode == "shape" ? 1 : 0.972);
                        var shift = (tv.Snapshot()[0] - 11) * 0.008;
                        return patch.Target + new V(shift * patch.Target.Y,0,0);
                    }};
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log };
                    e.Record = (phase,r) => {
                        bool post = phase == "Candidata" || phase == "Finale";
                        if (phase == "Ancoraggio Post") anchors++;
                        if (post) verification = true;
                        // Isolate independent scores and physical luminance from the simulated search.
                        if (r.P.Grey && (phase == "Prima" || post)) {
                            if (post) {
                                bool mild = mode != "finalOnly" || phase == "Finale";
                                r.XYZ = r.P.Target * (mode == "total" ? 0.978 : mode == "finalOnly" ? 1 : 0.984);
                                r.Delta = mild ? 2.3 : 0.6;
                            } else r.Delta = 4;
                            if (r.P.Ire == 74) r.Delta = !post ? 0.15 :
                                mode == "patch" || mode == "late" && phase == "Finale" ? 2.7 :
                                mode == "finalOnly" && phase == "Candidata" ? 0.15 : 0.78;
                        }
                        if (mode == "overall" && (phase == "Prima" || post))
                            r.Delta = r.P.Grey ? (post ? 0.9 : 1) : (post ? 3.3 : 3);
                        rep.Record(phase,r);
                    };
                    if (mode != "keep" && mode != "strict") e.ReviewWarning = message => {
                        prompts++;
                        Assert(message.Contains("74%"), "Dettaglio della patch in avviso");
                        return mode != "decline";
                    };
                    e.Auto(tv, rep.FileName("backup.json"), opts);
                    bool accepted = mode == "keep" || mode == "review" || mode == "finalOnly";
                    Assert(e.Accepted == accepted && tv.Snapshot().SequenceEqual(original) == !accepted,
                        "WB2 · esito " + mode + " " + string.Join(" / ", e.LastDomainVerification.RejectionReasons));
                    Assert(prompts == (mode == "review" || mode == "decline" || mode == "finalOnly" ? 1 : 0),
                        "WB2 · una sola decisione, nessuna deroga ai limiti " + mode);
                    if (mode == "keep") {
                        var gate = e.LastDomainVerification;
                        Assert(gate.Passed && anchors == 2 && gate.RejectionReasons.Count == 0 &&
                            new[] {"Bianco","MAPE Y","MAPE EOTF","Grigi","74%"}.All(name => gate.Warnings.Any(x => x.Contains(name))),
                            "WB2 · avvisi distinti dai veti su entrambe le serie");
                    }
                    if (mode == "late") Assert(e.CandidateGate.Passed && !e.LastDomainVerification.Passed,
                        "WB2 · regressione alla conferma");
                    if (mode == "white" || mode == "rise") Assert(!e.CandidateGate.PassDeltaWhite, "Limite ±5%");
                    if (mode == "total") Assert(!e.CandidateGate.PassTotalY && e.CandidateGate.PassPureEotf, "Limite Y");
                    if (mode == "shape") Assert(e.CandidateGate.PassTotalY && !e.CandidateGate.PassPureEotf, "Limite EOTF");
                    if (mode == "overall") Assert(e.CandidateGate.PassGrayDomain && e.CandidateGate.PassColorDomain &&
                        e.CandidateGate.RejectionReasons.Any(x => x.Contains("RMS complessivo")), "Regressione globale isolata");
                }
            }
        }

        static void CheckExperimentalWb() {
            CheckReusedSlopeBounds();
            CheckFixedWbPolicy();
            var c = new Setup { Delay = 0 };
            var form = new AutoCalPlan { Profile = CalProfile.ExperimentalWb, Solver = CalEngine.Legacy,
                Light = LightChoice.Manual, Eotf = true, Cms = true, Wb20 = true };
            var opt = form.Build(c);
            Assert(opt.RbIterations == 2 && opt.MapExtended && opt.UseJointWb2 && opt.DryRun && !opt.MapPanelLight &&
                !opt.RunCms && !opt.RunEotf && !opt.RunWb20 && opt.Nits == null, "2.2 · profilo WB2 isolato");
            Assert(!new AutoCalPlan().Build(c).RbIterations.HasValue, "2.2 · attivazione esplicita");
            Throws<InvalidOperationException>(() => form.Build(new Setup { RelativeSdr = false }));
            Throws<InvalidOperationException>(() => form.Build(new Setup { Hdr = true }));
            Throws<InvalidOperationException>(() => form.Build(new Setup { Limit = 29 }));
            foreach (int n in new[] {-1,5}) {
                form.RbIterations = n;
                Throws<InvalidOperationException>(() => form.Build(c));
            }
            var rb = new Wb22Step { RbIndex = 1 };
            var rgb = new Wb22Step { FinalRgb = true };
            int rbCount = 0, rgbCount = 0;
            for (int code = 0; code < 15625; code++) {
                int x = code;
                int[] d = new int[6];
                for (int i = 0; i < d.Length; i++) { d[i] = x % 5 - 2; x /= 5; }
                if (d.All(v => v == 0)) continue;
                if (rb.Allows(d)) {
                    rbCount++;
                    Assert(d[1] == 0 && d[4] == 0 && d.Count(v => Math.Abs(v) == 2) <= 1, "2.2 · spazio RB");
                }
                if (rgb.Allows(d)) rgbCount++;
            }
            Assert(rbCount == 296 && rgbCount == 728 && rb.Allows(new[] {2,0,-1,-1,0,1}), "2.2 · enumerazione");
            foreach (string mode in new[] {"0","1","2","3","4","reject","cancel","budget","flat","holdout","residual","limit"}) {
                var cfg = new Setup { Delay = 0, Meter = "SIM", Limit = mode == "budget" ? 30 : 180 };
                int n = mode.Length == 1 ? int.Parse(mode) : 4;
                form.RbIterations = n;
                var opts = form.Build(cfg);
                var tv = new VirtualTv(cfg);
                if (mode == "limit") tv.Change(0,9);
                int[] start = tv.Snapshot();
                bool fired = false;
                using (var cts = new CancellationTokenSource())
                using (var rep = new Report(cfg, "ADIO 2.2 SIM " + mode)) {
                    var meter = new ScriptedMeter { Next = (patch, seq) => {
                        var state = tv.Snapshot();
                        double shift = mode == "flat" ? 0 : (state[0] - 11) * 0.008;
                        if (mode == "residual" && state[0] >= 4) shift += 0.012;
                        if (mode == "limit") shift = (state[0] - 13) * 0.014;
                        if (mode == "holdout" && state[0] != 0 && patch.Ire == 74) return patch.Target * 0.65;
                        return patch.Target + new V(shift * patch.Target.Y, 0, 0);
                    }};
                    if (mode == "holdout") opts.DryRun = false;
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Stop = cts.Token };
                    e.Record = (phase, reading) => {
                        rep.Record(phase, reading);
                        if (e.LastJoint != null && e.LastJoint.Experimental.RbIndex == 1 && phase == "Conferma congiunta") {
                            fired = true;
                            if (mode == "cancel") cts.Cancel();
                            if (mode == "reject") reading.XYZ = reading.XYZ * 0.9;
                        }
                    };
                    Action run = () => e.Auto(tv, rep.FileName("backup.json"), opts);
                    if (mode == "cancel") Throws<OperationCanceledException>(run);
                    else run();
                    Assert(!e.Accepted && tv.Snapshot().SequenceEqual(start) && e.Trials <= cfg.Limit,
                        "2.2 · ripristino e budget " + mode);
                    if (mode == "cancel") { Assert(fired, "2.2 · annullamento durante RB"); continue; }
                    var last = e.LastJoint;
                    var first = last.Earlier.First();
                    var middle = last.Earlier.Skip(1).ToList();
                    Assert(first.MappingTrials == 13 && last.MappingTrials == (mode == "limit" ? 11 : 13) && last.Experimental.FinalRgb &&
                        !ReferenceEquals(first.Profile,last.Profile) && last.Profile.Jacobian.Count == (mode == "limit" ? 30 : 36) &&
                        last.Trials.All(t => t.Delta.All(v => Math.Abs(v) <= 1)), "2.2 · due mappe complete " + mode);
                    Assert(middle.All(h => h.Reused && h.MappingTrials == 0 && h.Updates == 0 &&
                        h.Trials.All(t => rb.Allows(t.Delta))), "2.2 · nessuna mappa intermedia " + mode);
                    if (mode.Length == 1) {
                        Assert(middle.Count == n && middle.All(h => h.Selected && h.Trials.Count == 2 &&
                            h.Trials.Last().Source == "Conferma"), "2.2 · iterazioni confermate " + mode);
                        Assert(last.Baseline.State[first.Controls[0]] == 2 + 2*n, "2.2 · ricentraggio " + mode);
                    }
                    if (mode == "reject") Assert(fired && middle.Count == 1 && !middle[0].Selected &&
                        last.Baseline.State[first.Controls[0]] == 2, "2.2 · scarto e ritorno al checkpoint");
                    if (mode == "budget") Assert(middle.Count <= 1, "2.2 · riserva per la mappa finale");
                    if (mode == "flat") Assert(middle.Count == 0, "2.2 · arresto RB " + mode);
                    if (mode == "residual") Assert(middle[0].Trials[0].PredictionFailed && middle[0].Selected &&
                        middle.Count > 1, "2.2 · previsione imprecisa, miglioramento confermato");
                    if (mode == "limit") Assert(last.Baseline.State[first.Controls[0]] == 12, "2.2 · rispetto del limite nativo");
                    if (mode == "holdout") Assert(!e.CandidateGate.Passed, "2.2 · veto della verifica indipendente");
                    if (mode != "2") continue;
                    rep.Joint = last;
                    rep.Complete("OK");
                    var json = File.ReadAllText(rep.FileName("adio-2.2.json"));
                    Assert(new JavaScriptSerializer().Deserialize<JointRun>(json).Earlier.Count == 3 &&
                        File.ReadAllText(rep.FileName("report.html")).Contains("RB 2/2"), "2.2 · rapporto completo");
                    var map = first.Profile;
                    var levels = map.Validation.Select(v => v.Level).ToArray();
                    map.Validation[0].ErrorYPct = 1.95;
                    Assert(!JointWb2.Reliable(map,levels) && rb.Usable(map,levels) && rb.Warning != null,
                        "2.2 · avviso Y isolato, 2.1 invariato");
                    map.Validation[1].ErrorYPct = -1.7;
                    Assert(!rb.Usable(map,levels), "2.2 · deriva multipla");
                    map.Validation[1].ErrorYPct = 0;
                    map.Validation[0].ErrorUvMilli = 2;
                    Assert(!rb.Usable(map,levels), "2.2 · scarto cromatico");
                }
            }
        }
    }
}
