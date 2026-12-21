// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void AdaptiveSearchTests() {
            // The six equally responsive axes yield multiple plausible candidates.
            // Controlled residuals keep improving above the noise past trial three.
            foreach (int depth in new[] {0,1,2}) {
                var sim = new Setup { Delay = 0, Gamma = 2.2, White = 120, RelativeSdr = false };
                var levels = new[] {20,30,50,80,90,100};
                var axes = Enumerable.Range(0,6).Select(i => new ResponseAxis("ch"+i,0,-12,12,2,v => {})).ToArray();
                Func<double, ResponseScan> scan = bias => {
                    var q = new ResponseScan();
                    foreach (int l in levels) {
                        var t = Patterns.Gray(sim,l).Target;
                        q.Points.Add(new ResponsePoint { X = t.X + bias*t.Y, Y = t.Y, Z = t.Z, Level = l, Replicas = 3 });
                    }
                    return q;
                };
                var j = new JointRun { Limits = AdioIterations.Preset(depth), Profile = new DisplayResponse(), Baseline = scan(0.018) };
                foreach (var a in axes)
                    foreach (var pt in j.Baseline.Points)
                        j.Profile.Jacobian.Add(new ResponseSlope {Control = a.Id, Level = pt.Level, Step = 2, DX = pt.Y*0.009});
                var search = new JointWb2(sim, new AdioGuards(), 120, axes, levels, j, CancellationToken.None);
                int candidates = 0;
                bool selected = search.Search(j.Limits.Candidates, label => {
                    if (label.StartsWith("Prova")) candidates++;
                    return scan(0.009 - 0.0007*candidates);
                });
                Assert(selected && candidates == j.Updates && j.Trials.Count == candidates + 1 &&
                    (depth == 0 ? candidates == 3 && j.StopReason == AdaptiveSearch.Candidates :
                    candidates > 3 && candidates < j.Limits.Candidates && j.AtTarget), "Candidati e arresto adattivo " + depth);
            }
            var cfg = new Setup { Delay = 0 };
            for (int i = 0; i < 3; i++) {
                var limits = AdioIterations.Preset(i);
                var plan = new AutoCalPlan { Profile = CalProfile.BalanceCms, Iterations = limits };
                var opts = plan.Build(cfg);
                Assert(opts.Iterations.Candidates == new[] {3,8,20}[i] && opts.Nits == null && opts.Iterations.WbPasses == 1 + 2*i &&
                    opts.Iterations.CmsPasses == opts.Iterations.WbPasses && opts.Iterations.Minutes == new[] {30,90,180}[i],
                    "ADIO · limiti WB2/CMS " + i);
                limits.Candidates = 0;
                Assert(opts.Iterations.Candidates > 0, "Limiti congelati");
                Throws<InvalidOperationException>(() => plan.Build(cfg));
            }
            Throws<InvalidOperationException>(() => new AdioIterations { Candidates = 2, WbPasses = 3,
                CmsPasses = 6, Minutes = 45 }.Snapshot());
            var xyz = new[] {new V(1,2,3), new V(0,0,0)};
            AdaptiveSearch.Update(xyz, new[] {1,-1}, new V(4,0,0));
            Assert(xyz[0].X == 2 && xyz[1].X == -1, "Secante smorzata condivisa");
            foreach (string mode in new[] {"converge","fixed","retry","persistent","nits","flat","custom","cap","noise"}) {
                var c = new Setup { Delay = 0, Hardware = true, White = 120, Gamma = 2.2, OverrideSdrBlack = true };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_ITER");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(c, "Iterazioni " + mode)) {
                    var tv = new SamsungTvControls(transport, c, CancellationToken.None);
                    var opts = JointOptions();
                    opts.Iterations = AdioIterations.Preset(1);
                    opts.DryRun = true;
                    opts.MapExtended = true;
                    if (mode == "custom") opts.Iterations.WbPasses = 1;
                    if (mode == "nits") opts.Nits = new NitGoal { Mode = WhiteMode.Measured };
                    if (mode == "cap") opts.AdioGuards = new AdioGuards { MaxPhysicalMoves = 15, MaxPatchReads = 12 };
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int red = Convert.ToInt32(fake.Store["R-Gain"]) - 10;
                        double tint = mode == "converge" ? 0 : mode == "flat" ? 0.05 :
                            (red + (mode == "fixed" || mode == "custom" ? 5 : 2))*0.018;
                        if (mode == "persistent" || mode == "nits" || mode == "retry")
                            tint += 0.011 * (Convert.ToInt32(fake.Store["G-Gain"]) + 1);
                        return p.Target + new V(tint * p.Target.Y, 0, 0);
                    }};
                    int fired = 0;
                    var e = new Engine { C = c, Meter = meter, Log = rep.Log };
                    e.Record = (phase, r) => {
                        if (phase == "Prova congiunta 1" && r.P.Ire == 80) {
                            if (mode == "persistent" || mode == "nits" || (mode == "retry" && fired == 0))
                                r.XYZ = r.XYZ * 0.90;
                            fired++;
                        }
                        if (mode == "noise" && phase.StartsWith("Prova congiunta"))
                            r.XYZ += new V(0.008 * r.XYZ.Y, 0, 0);
                        rep.Record(phase, r);
                    };
                    e.Auto(tv, rep.FileName("backup.json"), opts);
                    var j = e.LastJoint;
                    Assert(tv.LastRestoreVerification.FullCertified && Convert.ToInt32(fake.Store["R-Gain"]) == 10 &&
                        e.Trials <= c.Limit && !e.Accepted, "Recupero iterazioni " + mode);
                    Assert(e.LastAdioTelemetry == null,
                        "Nessun fallback automatico " + mode + " " + j.Reason);
                    if (mode == "converge") Assert(j.AtTarget && j.Trials.Count == 0, "Arresto a obiettivo");
                    if (mode == "flat") Assert(!j.Selected && j.StopReason == AdaptiveSearch.Stalled, "Mappa senza vantaggio");
                    if (mode == "custom") Assert(j.Earlier == null && j.Selected && fired == 0 && j.Winner == "Gain R -2", "Un passaggio richiesto");
                    if (mode == "cap") Assert(e.Trials <= 15 && j.DecisionReads <= 12, "Budget esplicito");
                    if (mode == "fixed") {
                        Assert(j.Earlier.Count == 2 && j.AtTarget && j.Selected && j.Trials.Last().Measurement.State["Gain R"] == 5,
                            "WB2 · ricentratura e riconferma");
                        rep.Joint = j;
                        rep.Complete("OK");
                        Assert(new JavaScriptSerializer().Deserialize<JointRun>(File.ReadAllText(rep.FileName("adio-joint.json"))).Earlier.Count == 2,
                            "Cronologia delle mappe a luce fissa");
                    }
                    if (mode == "retry" || mode == "persistent" || mode == "nits") {
                        var first = mode == "nits" ? e.LastNitRun.Maps.First() : j.Earlier == null ? j : j.Earlier.First();
                        Assert(fired > 0 && first.Unreliable && first.Updates == 0 && !first.Fallback,
                            "WB2 · previsione errata isolata " + mode);
                        Assert(first.Selected && first.Trials.Last().Source == "Conferma" &&
                            first.Trials.Any(t => t.Empirical), "Recupero empirico " + mode);
                    }
                }
            }
        }
    }
}
