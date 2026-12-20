// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void InterruptedBaseline() {
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche","continuity-" + Guid.NewGuid().ToString("N"));
                var cfg = new Setup { Hardware = true, Delay = 0 };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle,"token","CERT21CONT");
                transport.SetWriteUnlocked(true);
                int prompts = 0;
                Action<bool,bool> begin = (accept,finish) => {
                    var tv = new SamsungTvControls(transport,cfg,CancellationToken.None);
                    var o = JointOptions();
                    o.ConfirmBaseline = message => {
                        prompts++;
                        Assert(message.Contains("CMS Blue") && message.Contains("CMS Cyan") && message.Contains("CMS Yellow"),
                            "Elenco differenze rispetto allo stato salvato");
                        return accept;
                    };
                    using (var rep = new Report(cfg,"Continuità")) {
                        tv.PrepareForCalibration(o,rep.FileName("tv-journal.json"),rep.Log);
                        if (finish) ((ICalibrationContinuity)tv).FinishSession();
                    }
                };
                begin(false,false);
                fake.Cms["Blue"][1]--;
                fake.Cms["Cyan"][0]++;
                fake.Cms["Yellow"][1]--;
                Throws<InvalidOperationException>(() => begin(false,false));
                Assert(prompts == 1 && fake.Cms["Blue"][1] == 49, "Rifiuto senza modificare il CMS");
                begin(true,true);
                begin(false,true);
                Assert(prompts == 2, "Il rifiuto preserva il backup e la chiusura termina il recupero");
            } finally { Report.Archive = saved; }
        }

        static void AdioSessionTests() {
            InterruptedBaseline();
            var c = new Setup { Delay = 0, Gamma = 2.2, White = 120, OverrideSdrBlack = true };
            foreach (var profile in new[]{CalProfile.OnlyWb,CalProfile.OnlyCms,CalProfile.OnlyLight,
                CalProfile.Gamma,CalProfile.GammaWb,CalProfile.FixedWbCms,CalProfile.Full}) {
                var plan = new AutoCalPlan { Profile = profile, Light = LightChoice.Manual, Result = CalResult.Keep };
                var o = plan.Build(c);
                Assert(o.JointSession && !o.RunWb20 && (o.Nits != null) == (profile == CalProfile.OnlyLight ||
                    profile == CalProfile.Full), "Autorizzazioni " + profile);
                if (profile == CalProfile.Gamma) Assert(o.CurveOnly && o.DryRun, "Sola mappa reversibile");
            }
            var v = new VirtualTv(c) { Noise = 0 };
            var cc = Patterns.ColorCheckerPatch(c,1,100);
            V start = v.Read(cc,CancellationToken.None);
            for (int i = 8; i < 26; i++) v.Change(i,2);
            var modified = v.Read(cc,CancellationToken.None);
            Assert((start-modified).Norm > 0.01, "Il CMS agisce sugli incarnati");
            c.Gamma = 2.6;
            Assert((modified-v.Read(cc,CancellationToken.None)).Norm < 0.001, "Gamma fisico indipendente");
            foreach (string mode in new[]{"tone","light","cms","wb","cross","full","regression","curveFail","manual","unexpected"}) {
                var cfg = new Setup { Hardware = true, Delay = 0, White = 120, OverrideSdrBlack = true, Gamma = 2.2 };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle,"token","CERT21");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg,"ADIO 2.1 " + mode)) {
                    var tv = new SamsungTvControls(transport,cfg,CancellationToken.None);
                    var plan = new AutoCalPlan { Result = CalResult.Keep, Light = LightChoice.Manual,
                        Profile = mode == "cms" ? CalProfile.OnlyCms : mode == "light" ? CalProfile.OnlyLight :
                            mode == "tone" || mode == "curveFail" ? CalProfile.Gamma :
                            mode == "full" ? CalProfile.Full : mode == "cross" ? CalProfile.FixedWbCms : CalProfile.OnlyWb,
                        Extended = mode == "full" };
                    if (mode == "manual") { plan.Solver = CalEngine.Adaptive; plan.Result = CalResult.Restore; }
                    var opt = plan.Build(cfg);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int red = Convert.ToInt32(fake.Store["R-Gain"])-10;
                        int g = Convert.ToInt32(fake.Store["G-Gain"]);
                        double y = mode == "light" ? 112 + 4*(Convert.ToInt32(fake.Store["backlight"])-13) : 120;
                        double bias = opt.RunWb2 ? (red+2)*0.03 : 0;
                        if (mode == "unexpected") {
                            bias += (g+1)*0.021;
                            if (g != 0 && red != 0) bias += 0.014;
                        }
                        if (mode == "regression" && p.Ire == 74 && red < 0) bias += 0.12;
                        if (opt.RunCms && p.Color == 0) bias += (fake.Cms["Red"][0]-32)*0.06;
                        V t = p.Target*(y/cfg.EffectiveWhite);
                        return t + new V(bias*t.Y,0,0);
                    }};
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log };
                    e.Record = (phase,r) => {
                        if (mode == "curveFail" && phase.StartsWith("Curva Ombre")) throw new IOException("Sonda");
                        rep.Record(phase,r);
                    };
                    Action run = () => e.Auto(tv,rep.FileName("backup.json"),opt);
                    if (mode == "curveFail") Throws<IOException>(run); else run();
                    if (mode == "manual") {
                        Assert(e.LastAdioTelemetry != null && e.LastJoint == null && tv.LastRestoreVerification.FullCertified,
                            "WB2 manuale v1.2"); continue;
                    }
                    var log = e.Learning;
                    Assert(log.Samples.Count > 0 && log.Samples.All(x => x.Phase != "Prima" && x.Phase != "Candidata" &&
                        x.Phase != "Finale" && !x.Patch.StartsWith("CC ")), "Archivio senza verifica " + mode);
                    Assert(Convert.ToInt32(fake.Store["brightness"]) == 0 && Convert.ToInt32(fake.Store["backlight"]) ==
                        (mode == "light" ? 15 : 13), "Luce isolata " + mode);
                    if (!opt.RunWb2) Assert(log.Samples.All(x => x.State[0] == 10), "WB2 immutato " + mode);
                    if (!opt.RunCms) Assert(fake.Cms["Red"][0] == 35 && e.LastCms == null, "CMS immutato " + mode);
                    if (mode == "curveFail" || mode == "regression" || mode == "tone")
                        Assert(!e.Accepted && tv.LastRestoreVerification.FullCertified, "Rollback " + mode);
                    if (mode == "tone") Assert(log.Tone.Complete && log.Tone.Restored && log.Tone.Validation.Count >= 7 &&
                        log.Effects.Any(x => x.Control == "Ombre") && !log.Samples.Any(x => x.Patch == "15%"), "Mappa tono");
                    if (mode == "regression") Assert(log.Checks.Any(s => s.Contains("74%")), "Regressione locale 74");
                    if (mode == "unexpected") Assert(e.LastJoint.Unreliable || e.LastJoint.Earlier.Any(j => j.Unreliable),
                        "Interazione non lineare rilevata");
                    if (mode == "full") {
                        Assert(e.Accepted && log.Tone.Restored && e.LastJoint.Profile.Links.Count == 3 &&
                            e.LastCms.SelectedPass > 0 && !e.LastCms.PreCmsRestored, "Conferma del percorso completo");
                        int tone = log.Samples.FindLastIndex(x => x.Phase.StartsWith("Curva "));
                        int wb = log.Samples.FindIndex(x => x.Phase.StartsWith("Colore WB2 "));
                        int cms = log.Samples.FindIndex(x => x.Phase.StartsWith("CMS "));
                        Assert(tone >= 0 && tone < wb && wb < cms && log.Samples.Skip(wb).All(x =>
                            x.State[6] == 0 && x.State[7] == 0) && log.Samples.Skip(cms).All(x =>
                            x.State.Take(6).SequenceEqual(e.LastCms.Wb)), "Ordine e immobilità dei controlli");
                    }
                    if (mode == "cross") Assert(e.LastJoint.Profile.Links.Count > 0 &&
                        log.Effects.Any(x => x.Control == "Gain R" && x.Patch.Contains("709")), "Jacobiana WB2 verso colore");
                    if (mode == "wb") Assert(e.LastJoint.Winner == "Gain R -2" && e.LastJoint.Trials.Count == 1,
                        "Recupero sonda senza ripetere una prova");
                    if (mode == "light" || mode == "cms" || mode == "cross" || mode == "wb")
                        Assert(e.Accepted, "Esito autonomo " + mode + " " + string.Join(" / ",e.CandidateGate.RejectionReasons));
                    rep.Learning = log;
                    rep.Complete("OK");
                    Assert(new JavaScriptSerializer().Deserialize<AdioSession>(File.ReadAllText(rep.FileName("adio-session.json"))).Samples.Count ==
                        log.Samples.Count, "Archivio leggibile " + mode);
                }
            }
        }
    }
}
