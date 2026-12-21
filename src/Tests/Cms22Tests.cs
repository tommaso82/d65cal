// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void Cms22Tests() {
            var keys = new System.Collections.Generic.HashSet<int>();
            for (int r = -5; r <= 5; r++)
                for (int g = -5; g <= 5; g++)
                    for (int b = -5; b <= 5; b++)
                        Assert(keys.Add(JointCms.Key(r,g,b)), "CMS · chiave univoca");
            Assert(AdaptiveSearch.Neighbor(new[]{3,0,0},new[]{-1,-1,-1},new[]{1,1,1},x=>false) == null,
                "CMS · nessun vicino con coordinate fuori box");
            var rules = new CmsPolicy();
            var cfg = new Setup { Delay = 0 };
            var p = Patterns.Colour75(cfg,0,0.75);
            var a = new Reading(cfg,p,new[]{p.Target,p.Target}) { Delta = 0.4 };
            var b1 = new Reading(cfg,p,new[]{p.Target,p.Target}) { Delta = 0.98 };
            CmsRule rule;
            Assert(!rules.Regression(a,b1,out rule),"CMS · oscillazione sotto target");
            b1.Delta = 1.8;
            Assert(rules.Regression(a,b1,out rule) && rule == rules.Color,"CMS · regressione visibile");
            b1.GamutClipped = true;
            Assert(rules.Regression(a,b1,out rule) && rule == rules.Clipped && !rules.Blocks(rule),
                "CMS · regola separata per clipping");
            rules.White.Threshold = double.NaN;
            Throws<InvalidOperationException>(() => rules.Snapshot());

            // Repeatable A/B on the built-in panel with hue interpolation,
            // channel coupling, a fixed white balance and controlled noise.
            foreach (double noise in new[]{0.0,0.00045}) {
                foreach (bool adaptive in new[]{false,true}) {
                    var config = new Setup { Delay = 0, White = 120, OverrideSdrBlack = true };
                    var panel = new VirtualTv(config) { Noise = noise };
                    int[] wb = {-4,1,3,2,-2,-3,-2,-1};
                    for (int i = 0; i < wb.Length; i++) panel.Change(i,wb[i]);
                    var saved = panel.Snapshot();
                    var opt = new AutoCalPlan { Profile = CalProfile.OnlyCms }.Build(config);
                    if (!adaptive) opt.Cms22 = null;
                    using (var rep = new Report(config,"CMS simulatore")) {
                        var engine = new Engine { C = config, Meter = panel, Log = rep.Log, Record = rep.Record };
                        engine.Auto(panel,rep.FileName("backup.json"),opt);
                        var run = engine.LastCms;
                        var result = engine.CandidateGate;
                        Console.WriteLine("CMS {0} simulator noise {1}, probes {2}, writes {3}, patches {4}, colour RMS {5:F4} -> {6:F4}",
                            run.Version,noise,run.ProbeReads,run.Writes,engine.PatchReads,result.PreColorRmsDe,result.PostColorRmsDe);
                        Assert(panel.Snapshot().SequenceEqual(saved) && run.Wb.SequenceEqual(wb.Take(6)) &&
                            engine.Trials <= config.Limit && result.ColorCount == 30,"CMS · simulatore dry-run");
                        if (adaptive) Assert(result.PostColorRmsDe <= result.PreColorRmsDe + 0.05,
                            "CMS · colore indipendente sul simulatore");
                    }
                }
            }

            int oldReads = 0, oldWrites = 0;
            double oldResult = 0;
            foreach (string mode in new[]{"baseline","linear","budget","weak","curve","edge","prediction","noise",
                "warning","disabled","block","override","chart","clip","recovery","earlyRecovery","finalRecovery","precheck","invalid","lost","dry"}) {
                var c = new Setup { Delay = 0, Hardware = true, White = 120, Gamma = 2.2, OverrideSdrBlack = true };
                if (mode == "budget") c.Limit = 42;
                bool chain = mode == "recovery" || mode == "earlyRecovery" || mode == "finalRecovery" || mode == "precheck";
                var plan = new AutoCalPlan { Profile = chain ? CalProfile.BalanceCms : CalProfile.OnlyCms,
                    Result = mode == "dry" ? CalResult.Restore : CalResult.Keep };
                var policy = plan.CmsSettings;
                if (mode == "recovery" || mode == "block" || mode == "override") policy.NeutralUv.Mode = CmsMode.Block;
                if (mode == "override") policy.WarningsOnly = true;
                if (mode == "disabled") policy.NeutralUv.Mode = CmsMode.Off;
                if (mode == "precheck") policy.InitialMean.Mode = CmsMode.Block;
                if (mode == "chart" || mode == "earlyRecovery" || mode == "finalRecovery") policy.Chart.Mode = CmsMode.Block;
                if (mode == "clip") policy.Color.Mode = CmsMode.Block;
                var opts = plan.Build(c);
                policy.Gain.Threshold = 100;
                Assert(opts.Cms22.Gain.Threshold == 0.05,"CMS · criteri congelati");
                if (mode == "baseline") opts.Cms22 = null;
                var fake = new FaultableMockQ90T();
                if (mode == "edge") fake.Cms["Red"][0] = 100;
                var names = new[]{"Red","Green","Blue","Cyan","Magenta","Yellow"};
                var orig = names.Select(n => (int[])fake.Cms[n].Clone()).ToArray();
                var transport = new SamsungClient(fake.Handle,"token","CERT22");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(c,"CMS 2.2 " + mode)) {
                    var tv = new SamsungTvControls(transport,c,CancellationToken.None);
                    bool confirmation = false, fault = false;
                    int series = 0;
                    var meter = new ScriptedMeter { Next = (patch,seq) => {
                        var xyz = patch.Target;
                        bool custom = (string)fake.Store["colorSpace"] == "Custom";
                        double bias = chain ? 0.03*(Convert.ToInt32(fake.Store["R-Gain"])-8) : 0;
                        if (patch.Grey && custom && (mode == "warning" || mode == "block" || mode == "override" ||
                            mode == "disabled" || mode == "recovery")) bias += 0.04;
                        if (custom && patch.Name.StartsWith("CC ") && (mode == "chart" || mode == "earlyRecovery" ||
                            (mode == "finalRecovery" && confirmation))) bias += 0.15;
                        if (custom && patch.Name == "CC 18" && mode == "clip") bias += 0.04;
                        if (mode == "noise") bias += 0.00015*((seq%3)-1);
                        if (patch.Color >= 0) {
                            int k = patch.Color;
                            var rgb = fake.Cms[names[k]];
                            double x = rgb[0]-orig[k][0], y = rgb[1]-orig[k][1], z = rgb[2]-orig[k][2];
                            if (k == 0 && mode == "weak" && Math.Abs(y) <= 3) y = 0;
                            if (k == 0 && mode == "curve" && Math.Abs(y) >= 2) bias += 0.08;
                            bias += 0.09*(4+x);
                            xyz = new V(xyz.X,xyz.Y*(1+0.035*y),xyz.Z*(1+0.05*z));
                        }
                        return xyz + new V(bias*patch.Target.Y,0,0);
                    }};
                    var e = new Engine { C = c, Meter = meter, Log = rep.Log };
                    e.Record = (phase,r) => {
                        if (phase == "Candidata") series++;
                        if (phase == "Finale") confirmation = true;
                        if (mode == "precheck" && phase == "CMS WB2 fissato") r.Delta = 4;
                        if (mode == "invalid" && phase == "Candidata") r.Delta = double.NaN;
                        if (mode == "prediction" && !fault && phase.StartsWith("CMS prova G ") &&
                            e.LastCms.Fits.Last().Reused) {
                            fault = true;
                            r.XYZ = r.XYZ + new V(0.35*r.XYZ.Y,0,0);
                            r.Delta = c.Delta(r.XYZ,r.P.Target);
                        }
                        rep.Record(phase,r);
                    };
                    fake.OnAfterApply = (method,param,write) => {
                        if (mode == "lost" && write && !fault && fake.Cms["Red"][0] != orig[0][0]) {
                            fault = true;
                            throw new IOException("Scrittura senza risposta");
                        }
                    };
                    Action run = () => e.Auto(tv,rep.FileName("backup.json"),opts);
                    if (mode == "lost") Throws<IOException>(run);
                    else if (mode == "invalid") Throws<InvalidDataException>(run);
                    else run();
                    var cms = e.LastCms;
                    string msg = "CMS 2.2 " + mode + " · " + cms.StopReason;
                    Assert(e.Trials <= c.Limit && Convert.ToInt32(fake.Store["backlight"]) == 13,msg + " · budget/luce");
                    if (chain) {
                        Assert(e.Accepted && !cms.Accepted && cms.PreCmsRestored && !e.Learning.CrossChecks &&
                            e.LastJoint.Experimental.FinalRgb && fake.Store["colorSpace"].ToString() == "Auto" &&
                            Convert.ToInt32(fake.Store["R-Gain"]) == 8 &&
                            names.Select((n,k) => fake.Cms[n].SequenceEqual(orig[k])).All(x=>x), msg + " · WB isolato e conservato");
                        if (mode == "finalRecovery" || mode == "earlyRecovery") {
                            Assert(series == 74,msg + " · nuova verifica WB");
                            rep.Cms = cms;
                            rep.Complete("OK");
                            string report = System.Net.WebUtility.HtmlDecode(File.ReadAllText(rep.FileName("report.html")));
                            Assert(report.Contains("Candidata · CMS scartato") &&
                                report.Contains("Finale · CMS scartato") == (mode == "finalRecovery"),
                                msg + " · serie di recupero separate");
                        }
                        continue;
                    }
                    if (mode == "block" || mode == "dry" || mode == "chart" || mode == "invalid" || mode == "lost") {
                        Assert(!e.Accepted && tv.LastRestoreVerification.FullCertified && cms.Restored,msg + " · ripristino");
                        if (mode == "chart") Assert(e.CandidateGate.RejectionReasons.Any(x=>x.Contains("ColorChecker")),msg);
                        if (mode == "block") Assert(cms.PreCmsRestored && cms.Trials == 0,msg);
                        continue;
                    }
                    Assert(e.Accepted && cms.Accepted && e.CandidateGate.ColorCount == 30,msg + " · esito");
                    var first = cms.Fits.First();
                    if (mode == "baseline" || mode == "linear") {
                        Console.WriteLine("CMS {0}: {1} mapping reads, {2} mapping writes, {3} patch reads, {4} writes, {5} RPC writes, RMS {6:F5} -> {7:F5}",
                            mode,cms.ProbeReads,cms.ProbeWrites,e.PatchReads,cms.Writes,fake.WriteCount,e.Before,e.After);
                        if (mode == "baseline") {
                            oldReads = cms.ProbeReads; oldWrites = cms.ProbeWrites; oldResult = e.After;
                        } else {
                            Assert(cms.ProbeReads == 36 && cms.ProbeWrites == 54 && oldReads > cms.ProbeReads &&
                                oldWrites > cms.ProbeWrites && e.After <= oldResult+0.01,msg + " · confronto 2.1");
                            Assert(cms.Fits.Any(f=>f.Reused && f.DirectSelection && f.Axis == 1 &&
                                !f.Attempts.Any(t=>t.Source=="Conferma")),msg + " · riuso dopo altri assi");
                            rep.Cms = cms;
                            rep.Complete("OK");
                            Assert(new JavaScriptSerializer().Deserialize<CmsRun>(File.ReadAllText(rep.FileName("adio-cms.json"))).ProbeReads == 36,msg);
                        }
                    }
                    if (mode == "weak") Assert(first.Steps[2] == -5 && first.Support[1] == 5,msg);
                    if (mode == "curve") Assert(first.Steps[2] == -1 && first.Support[1] == 1,msg);
                    if (mode == "edge") Assert(first.Steps[1] == 0 && first.Steps[0] == -3,msg);
                    if (mode == "prediction") Assert(fault && cms.Fits.Any(f=>f.Unreliable && f.Reused) &&
                        cms.Fits.Any(f=>f.Pass == 2 && f.Axis == 1 && !f.Reused),msg + " · rimappa");
                    if (mode == "warning" || mode == "override" || mode == "disabled")
                        Assert(e.CandidateGate.Warnings.Any(x=>x.Contains("Deriva Custom")) == (mode != "disabled"),msg);
                    if (mode == "clip") Assert(e.CandidateGate.Warnings.Any(x=>x.Contains("CC 18")),msg);
                }
            }
        }
    }
}
