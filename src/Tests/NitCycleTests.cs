// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void NitCycleTests() {
            foreach (string mode in new[] { "apply", "dry", "lower", "high", "holdout", "cancel", "lost",
                "warning", "declined", "unattended", "failure", "confirm", "budget", "within", "rejectShape", "abortAfterWrite" }) {
                var c = new Setup { Delay = 0, Hardware = true, White = 120, Gamma = 2.2, OverrideSdrBlack = true };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_NITS");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(c, "Ciclo " + mode))
                using (var cts = new CancellationTokenSource()) {
                    var ctrl = new SamsungTvControls(transport, c, cts.Token);
                    var opts = new AutoCalPlan { Profile = CalProfile.OnlyLight }.Build(c);
                    opts.DryRun = mode == "dry";
                    if (mode == "high") opts.Nits.Target = 165;
                    if (mode == "budget") c.Limit = 16;
                    bool warning = mode == "warning" || mode == "declined" || mode == "unattended";
                    if (warning) opts.Nits.Tolerance = 0.5;
                    bool injected = false, confirming = false;
                    int prompts = 0;
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        Assert(Convert.ToInt32(fake.Store["R-Gain"]) == 10, "Luce · WB2 invariato");
                        int light = Convert.ToInt32(fake.Store["backlight"]) - 13;
                        double y = (mode == "lower" ? 132 : 108) + light * (warning || mode == "within" ? 4.5 : 4);
                        if (mode == "rejectShape" && p.Ire == 74 && light != 0) y *= 0.90;
                        if (mode == "holdout" && p.Ire == 74 && light != 0) y *= 0.75;
                        if (mode == "confirm" && confirming && light != 0 && p.Ire == 100) y *= 0.90;
                        V exact = p.Target * (y / c.EffectiveWhite);
                        return exact;
                    }};
                    fake.OnAfterApply = (method, param, write) => {
                        if (write && !injected && Convert.ToInt32(fake.Store["backlight"]) == 15) {
                            injected = true;
                            if (mode == "lost") throw new IOException("Risposta persa");
                            if (mode == "cancel") cts.Cancel();
                        }
                    };
                    var e = new Engine { C = c, Meter = meter, Log = rep.Log, Stop = cts.Token };
                    e.Record = (phase, r) => {
                        rep.Record(phase, r);
                        if (phase == "Finale") confirming = true;
                        if (mode == "abortAfterWrite" && phase == "Regolazione luce") cts.Cancel();
                        if (mode == "failure" && phase == "Regolazione luce") throw new IOException("Errore lettura");
                    };
                    if (mode != "unattended") e.ReviewWarning = msg => {
                        prompts++;
                        Assert(msg.Contains("obiettivo") && msg.Contains("Conferma"), "Ciclo · riepilogo delle due verifiche");
                        return mode == "warning";
                    };
                    Action run = () => e.Auto(ctrl, rep.FileName("backup.json"), opts);
                    if (mode == "lost" || mode == "failure") Throws<IOException>(run);
                    else if (mode == "cancel" || mode == "abortAfterWrite") Throws<OperationCanceledException>(run);
                    else run();
                    var n = e.LastNitRun;
                    bool keep = mode == "apply" || mode == "budget" || mode == "lower" || mode == "warning" || mode == "within";
                    Assert(e.Accepted == keep, "Nit · esito " + mode + " " + string.Join(" / ", n.Verification) + " " +
                        (e.LastDomainVerification == null ? "" : string.Join(" ", e.LastDomainVerification.RejectionReasons)));
                    Assert(n.Accepted == keep && n.Restored != keep, "Nit · esito registrato " + mode);
                    Assert(prompts == (mode == "warning" || mode == "declined" ? 1 : 0), "Nit · conferma " + mode);
                    Assert(c.ActiveGoal == null && c.MeasuredWhite == n.InitialWhite, "Nit · riferimento originale " + mode);
                    Assert(n.Checks.All(x => Math.Abs(x.Light - n.InitialLight) <= NitGoal.Travel) &&
                        e.LastJoint == null && e.LastCms == null && e.Trials <= c.Limit, "Nit · limiti " + mode);
                    if (!keep) Assert(ctrl.LastRestoreVerification.FullCertified && Convert.ToInt32(fake.Store["backlight"]) == 13 &&
                        Convert.ToInt32(fake.Store["R-Gain"]) == 10, "Nit · ripristino " + mode);
                    if (mode == "apply") {
                        Assert(Math.Abs(n.InitialWhite - 108) < 0.01 && Math.Abs(e.PostAnchor.White - 120) < 0.01 &&
                            Convert.ToInt32(fake.Store["backlight"]) == 16 && Convert.ToInt32(fake.Store["R-Gain"]) == 10,
                            "Nit · 108 → 120");
                        Assert(n.Verification.Count == 2, "Nit · nessuna rimappatura superflua");
                        rep.NitRun = n;
                        rep.Complete("OK");
                        Assert(new JavaScriptSerializer().Deserialize<NitRun>(File.ReadAllText(rep.FileName("adio-nits.json"))).CurrentLight == 16 &&
                            File.ReadAllText(rep.FileName("report.html")).Contains("Target SDR"), "Nit · report");
                    }
                    if (mode == "within") Assert(Math.Abs(e.PostAnchor.White - 121.5) < 0.01 && e.LastDomainVerification.PassTotalY,
                        "Nit · scarto uniforme entro la tolleranza");
                    if (mode == "rejectShape") Assert(!e.CandidateGate.PassPureEotf && e.CandidateGate.PassDeltaWhite,
                        "Nit · errore di forma anche a 120 nit");
                    if (mode == "lower") Assert(e.PreAnchor.White > 131 && Math.Abs(e.PostAnchor.White - 120) < 0.01 &&
                        e.LastDomainVerification.Photometry.PrePureEotfMeanAbsYPct < 0.01, "Nit · riduzione intenzionale e gamma separata");
                    if (mode == "warning") Assert(!e.LastDomainVerification.Passed && e.ReviewDecision != null, "Nit · avviso distinto dal successo");
                    if (mode == "confirm") Assert(e.CandidateGate.Passed && !e.LastDomainVerification.Passed, "Nit · riconferma fallita");
                }
            }

            var cfg = new Setup { Delay = 0 };
            var sim = new VirtualTv(cfg);
            using (var rep = new Report(cfg, "Ciclo SIM")) {
                var e = new Engine { C = cfg, Meter = sim, Log = rep.Log };
                var opts = new AutoCalPlan { Profile = CalProfile.OnlyLight }.Build(cfg);
                opts.Nits.Target = 140;
                var start = sim.Snapshot();
                e.Auto(sim, rep.FileName("backup.json"), opts);
                Assert(!e.Accepted && sim.PanelWhite == cfg.White && start.SequenceEqual(sim.Snapshot()) &&
                    e.LastNitRun.Moves > 1, "Nit · ripristino SIM");
                opts.MapPanelLight = true;
                Throws<InvalidOperationException>(() => e.Auto(sim, rep.FileName("invalid.json"), opts));
                opts.MapPanelLight = false;
                foreach (double value in new[] { double.NaN, double.PositiveInfinity, 0, cfg.Ceiling }) {
                    opts.Nits.Target = value;
                    Throws<InvalidOperationException>(() => e.Auto(sim, rep.FileName("invalid.json"), opts));
                }
                opts.Nits = new NitGoal { Tolerance = 6, Warning = 5 };
                Throws<InvalidOperationException>(() => e.Auto(sim, rep.FileName("invalid.json"), opts));
                opts.Nits = new NitGoal();
                cfg.Hdr = true;
                Throws<InvalidOperationException>(() => e.Auto(sim, rep.FileName("invalid.json"), opts));
                Assert(!File.Exists(rep.FileName("invalid.json")), "Nit · validazione prima della sessione");
            }
        }
    }
}
