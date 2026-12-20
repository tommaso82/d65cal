// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void CheckExperimentalWb() {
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
