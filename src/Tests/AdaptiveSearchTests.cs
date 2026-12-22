// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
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
                var j = new JointRun { Limits = new AdioIterations { Candidates = new[] {3,8,20}[depth] }, Experimental = new Wb22Step(), Profile = new DisplayResponse(), Baseline = scan(0.018) };
                foreach (var a in axes)
                    foreach (var pt in j.Baseline.Points)
                        j.Profile.Jacobian.Add(new ResponseSlope {Control = a.Id, Level = pt.Level, Step = 2, DX = pt.Y*0.009});
                var search = new JointWb2(sim, new AdioGuards(), axes, levels, j, CancellationToken.None);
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
                var limits = new AdioIterations { Candidates = new[] {3,8,20}[i], CmsPasses = 1+2*i, Minutes = new[] {30,90,180}[i] };
                var plan = new AutoCalPlan { Profile = CalProfile.BalanceCms, Iterations = limits };
                var opts = plan.Build(cfg);
                Assert(opts.Iterations.Candidates == new[] {3,8,20}[i] && opts.Nits == null &&
                    opts.Iterations.CmsPasses == 1 + 2*i && opts.Iterations.Minutes == new[] {30,90,180}[i],
                    "ADIO · limiti WB2/CMS " + i);
                limits.Candidates = 0;
                Assert(opts.Iterations.Candidates > 0, "Limiti congelati");
                Throws<InvalidOperationException>(() => plan.Build(cfg));
            }
            Throws<InvalidOperationException>(() => new AdioIterations { Candidates = 2,
                CmsPasses = 6, Minutes = 45 }.Snapshot());
            var xyz = new[] {new V(1,2,3), new V(0,0,0)};
            AdaptiveSearch.Update(xyz, new[] {1,-1}, new V(4,0,0));
            Assert(xyz[0].X == 2 && xyz[1].X == -1, "Secante smorzata condivisa");
        }
    }
}
