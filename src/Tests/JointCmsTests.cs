// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void JointCmsTests() {
            var c = new Setup { Delay = 0 };
            var plan = new AutoCalPlan { Profile = CalProfile.BalanceCms };
            var o = plan.Build(c);
            Assert(o.JointColor && o.RunWb2 && !o.RunWb20 && !o.RunEotf && o.DryRun &&
                plan.Summary(c, o).Contains("CMS ADIO 2.2") && o.RbIterations == 2 && o.Cms22 != null, "WB2 + CMS isolati");
            c.Limit = JointCms.MinimumTrials - 1;
            Throws<InvalidOperationException>(() => plan.Build(c));
            c.Limit = 180;
            plan.Profile = CalProfile.OnlyCms;
            Assert(plan.Build(c).JointColor, "CMS ADIO autonomo");
            c.Hdr = true;
            Assert(!plan.Build(c).JointColor, "HDR separato");
            c.Hdr = false;

            V target = new V(24,22,18);
            V[] slopes = { new V(1,0.2,0), new V(0.3,1,0.1), new V(0.1,0,1) };
            double err;
            int[] d = JointCms.Predict(c, target - slopes[0]*2 + slopes[1] - slopes[2], target,
                slopes, new[] {0,-2,-2}, new[] {2,2,2}, out err);
            Assert(d.SequenceEqual(new[] {2,-1,1}) && err < 1e-8, "CMS · Jacobiana accoppiata e limite inferiore");
            Assert(JointCms.Predict(c, target * 0.8, target, new V[3], new[] {-2,-2,-2}, new[] {2,2,2},
                out err).All(x => x == 0), "CMS · modello piatto");

            foreach (string mode in new[] {"keep","dry","cancel","failure","shift","cross","edge","budget","flat","wb","grayShift","all","lost","cmsFast"}) {
                var cfg = new Setup { Delay = 0, Hardware = true, White = 120, Gamma = 2.2, OverrideSdrBlack = true };
                if (mode == "budget") cfg.Limit = JointCms.MinimumTrials;
                var fake = new FaultableMockQ90T();
                if (mode == "edge") fake.Cms["Red"][0] = 100;
                var original = fake.Cms.ToDictionary(k => k.Key, k => (int[])k.Value.Clone());
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_CMS");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "CMS " + mode))
                using (var cancel = new CancellationTokenSource()) {
                    var tv = new SamsungTvControls(transport, cfg, cancel.Token);
                    var opts = new AutoCalPlan { Profile = CalProfile.BalanceCms }.Build(cfg);
                    if (mode == "cmsFast") opts.Iterations.CmsPasses = 1;
                    if (mode == "cross") opts.Cms22.Color.Mode = CmsMode.Block;
                    if (mode == "wb") opts.Cms22.InitialMax.Mode = CmsMode.Block;
                    if (mode == "grayShift" || mode == "shift") opts.Cms22.NeutralUv.Mode = CmsMode.Block;
                    opts.DryRun = mode != "keep";
                    bool lost = false, chartLeak = false;
                    fake.OnAfterApply = (method, param, write) => {
                        if (mode == "lost" && write && !lost && fake.Cms["Red"][0] != 35) {
                            lost = true;
                            throw new IOException("Scrittura CMS applicata, risposta persa");
                        }
                    };
                    int charts = 0;
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int red = Convert.ToInt32(fake.Store["R-Gain"]) - 10;
                        double tint = (red + 2) * 0.03;
                        int dx = fake.Cms["Red"][0] - original["Red"][0];
                        bool active = fake.Store["colorSpace"].ToString() == "Custom";
                        if (mode == "wb" && p.Ire == 30) tint += 0.3;
                        if (mode == "grayShift" && dx != 0 && p.Grey) tint += 0.08;
                        if ((mode == "all" || mode == "budget") && p.Color > 0) {
                            string key = new[] {"Red","Green","Blue","Cyan","Magenta","Yellow"}[p.Color];
                            tint += 0.04 * (3 + fake.Cms[key][0] - original[key][0]);
                        }
                        if (mode == "shift" && active && p.Grey) tint += 0.08;
                        if (p.Color == 0) {
                            tint += 0.10 * (3 + (mode == "flat" ? 0 : dx));
                        }
                        if (mode == "cross" && dx != 0 && p.Color == 1) tint += 0.12;
                        return p.Target + new V(tint * p.Target.Y, 0, 0);
                    }};
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Stop = cancel.Token };
                    e.Record = (phase, r) => {
                        rep.Record(phase, r);
                        if (r.P.Name.StartsWith("CC ")) {
                            charts++;
                            if (phase != "Prima" && phase != "Candidata" && phase != "Finale" &&
                                phase != "Ripristino") chartLeak = true;
                        }
                        if (phase.StartsWith("CMS mappa")) {
                            if (mode == "cancel") cancel.Cancel();
                            if (mode == "failure") throw new IOException("Sonda scollegata");
                        }
                    };
                    Action run = () => e.Auto(tv, rep.FileName("backup.json"), opts);
                    if (mode == "cancel") Throws<OperationCanceledException>(run);
                    else if (mode == "failure" || mode == "lost") Throws<IOException>(run);
                    else run();
                    var cms = e.LastCms;
                    Assert(!chartLeak && charts >= 24, "ColorChecker riservato alla verifica " + mode);
                    if (mode == "lost") Assert(lost, "Risposta persa dopo scrittura CMS");
                    if (mode == "budget") Assert(cms.Passes >= 1 && cms.Trials == cfg.Limit - 6 && cms.ProbeReads >= 40 && e.Trials == cfg.Limit, "CMS · limite globale");
                    Assert(cms != null && (mode == "wb" || cms.Wb[0] == 8) && e.Trials <= cfg.Limit && cms.Passes <= opts.Iterations.CmsPasses,
                        "CMS · WB2 prima, limite rispettato " + mode);
                    Assert(e.Accepted == (mode == "keep") && cms.Accepted == e.Accepted, "CMS · esito " + mode);
                    if (!e.Accepted)
                        Assert(cms.Restored && tv.LastRestoreVerification.FullCertified &&
                            Convert.ToInt32(fake.Store["R-Gain"]) == 10 && fake.Store["colorSpace"].ToString() == "Auto" &&
                            original.All(kv => kv.Value.SequenceEqual(fake.Cms[kv.Key])), "CMS · ripristino integrale " + mode);
                    if (mode == "keep" || mode == "dry") {
                        Assert(cms.SelectedPass == 1 && cms.SelectedErrors[0] < 0.05 && charts == 72 &&
                            cms.Selected[0] == 32 && cms.Fits.First().Slopes[0].X > 0, "CMS · rifinitura misurata " + mode);
                        Assert(e.CandidateGate.ColorCount == 30 && e.CandidateGate.GrayCount == 7, "CMS · verifica estesa");
                        if (mode == "keep") Assert(fake.Cms["Red"][0] == 32 && fake.Store["colorSpace"].ToString() == "Custom",
                            "CMS · registri mantenuti");
                        rep.Cms = cms;
                        rep.Complete("OK");
                        Assert(new JavaScriptSerializer().Deserialize<CmsRun>(File.ReadAllText(rep.FileName("adio-cms.json"))).SelectedPass == 1 &&
                            File.ReadAllText(rep.FileName("report.html")).Contains("ADIO 2.2 · CMS"), "CMS · telemetria");
                    }
                    if (mode == "cmsFast") Assert(cms.Passes == 1, "CMS · singolo passaggio");
                    if (mode == "all") Assert(cms.Fits.Where(f => f.Pass == 1 && f.Selected).Count() == 6 &&
                        cms.ProbeReads >= 36, "CMS · sei assi attivi");
                    if (mode == "wb") Assert(cms.Fits.Count == 0 && cms.Initial == null, "CMS · niente attivazione se WB2 oltre avviso");
                    if (mode == "grayShift") Assert(cms.SelectedPass == 0 && cms.Decisions.Any(x => x.Contains("deriva")),
                        "CMS · recupero dei grigi dopo regolazione del colore");
                    if (mode == "cross") Assert(cms.SelectedPass == 0 && cms.Decisions.Any(x => x.Contains("regressione")),
                        "CMS · crosstalk rilevato");
                    if (mode == "edge") Assert(cms.Fits.First().Steps[1] == 0 && cms.Selected[0] < 100, "CMS · stop hardware");
                    if (mode == "flat") Assert(cms.SelectedPass == 0 && cms.Passes == 1, "CMS · nessuna risposta");
                }
            }
        }
    }
}
