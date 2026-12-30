// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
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
            int[] levels = { 20, 30, 50, 80, 90, 100 };
            var axes = Enumerable.Range(0, 6).Select(i => new ResponseAxis("ch" + i, 0, -12, 12, 2, v => { })).ToArray();
            foreach (bool curved in new[] { false, true }) {
                var run = new JointRun { Profile = new DisplayResponse(), Baseline = new ResponseScan(),
                    Reused = true, Experimental = new Wb22Step { RbIndex = 1 }, Limits = new AdioIterations() };
                var slopes = levels.Select(l => new V[6]).ToArray();
                for (int i = 0; i < levels.Length; i++) {
                    var target = Patterns.Gray(cfg, levels[i]).Target;
                    run.Baseline.Points.Add(new ResponsePoint { Level = levels[i], X = target.X - 0.04 * target.Y,
                        Y = target.Y, Z = target.Z, Replicas = 3 });
                    slopes[i][0] = new V(0.02 * target.Y, 0, 0);
                    foreach (var a in axes) run.Profile.Jacobian.Add(new ResponseSlope { Control = a.Id,
                        Level = levels[i], Step = 2, Curved = curved && i == 0 && a == axes[0] });
                }
                var search = new JointWb2(cfg, new AdioGuards(), axes, levels, run, CancellationToken.None, null, slopes);
                search.Search(1, name => run.Baseline);
                Assert(run.Trials.First().Delta[0] == (curved ? 1 : 2), "RB · limite di curvatura sul primo livello");
            }

            // Verify 20% IRE uses the low-light TargetUv30Milli tolerance (<= 30% monotonic with SNR)
            var scanAt20 = new ResponseScan();
            foreach (int l in levels) {
                var t = Patterns.Gray(cfg, l).Target;
                // Displace 20% by ~1.6 m-u'v' (> 1.2 high-IRE limit, <= 2.0 low-IRE limit)
                V xyz = l == 20 ? t + new V(0.0075 * t.Y, 0, 0) : t;
                scanAt20.Points.Add(new ResponsePoint { Level = l, X = xyz.X, Y = xyz.Y, Z = xyz.Z, Replicas = 3 });
            }
            var trAt = new JointRun { Profile = new DisplayResponse(), Baseline = scanAt20,
                Experimental = new Wb22Step(), Limits = new AdioIterations() };
            foreach (var a in axes)
                foreach (int l in levels)
                    trAt.Profile.Jacobian.Add(new ResponseSlope { Control = a.Id, Level = l, Step = 2, DX = 0.01 });
            var checkAt = new JointWb2(cfg, new AdioGuards(), axes, levels, trAt, CancellationToken.None);
            Assert(checkAt.AtTarget(scanAt20), "AtTarget · tolleranza 2.0 m-u'v' estesa al 20% IRE");

            // Verify FinalRgb filters degenerate common-mode (-1, -1, -1) Gain shifts inside noise.
            var cmScan = new ResponseScan();
            foreach (int l in levels) {
                var t = Patterns.Gray(cfg, l).Target;
                V xyz = t * 0.92 + new V(0.002 * t.Y, 0, 0);
                cmScan.Points.Add(new ResponsePoint { Level = l, X = xyz.X, Y = xyz.Y, Z = xyz.Z, Replicas = 3, SigmaUvMilli = 0.12 });
            }
            var cmRun = new JointRun { Profile = new DisplayResponse(), Baseline = cmScan,
                Experimental = new Wb22Step { FinalRgb = true, TrustRadius = 1 }, Limits = new AdioIterations() };
            var cmSlopes = levels.Select(l => new V[6]).ToArray();
            for (int i = 0; i < levels.Length; i++) {
                var t = Patterns.Gray(cfg, levels[i]).Target;
                cmSlopes[i][0] = new V(-0.005 * t.Y, -0.006 * t.Y, -0.007 * t.Y);
                cmSlopes[i][1] = new V(0.002 * t.Y, 0.003 * t.Y, 0.001 * t.Y);
                cmSlopes[i][2] = new V(0.001 * t.Y, 0.0005 * t.Y, 0.0055 * t.Y);
            }
            var cmAxes = new[] {
                new ResponseAxis("Gain R", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Gain G", -8, -25, 25, 2, v => { }),
                new ResponseAxis("Gain B", -21, -25, 25, 2, v => { }),
                new ResponseAxis("Offset R", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Offset G", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Offset B", 0, -25, 25, 2, v => { })
            };
            var cmSearch = new JointWb2(cfg, new AdioGuards(), cmAxes, levels, cmRun, CancellationToken.None,
                null, cmSlopes, cmSlopes, cmSlopes, new[] { 0, 0, 0, 0, 0, 0 }, true,
                new[] { true, false, false }, new[] { int.MaxValue, int.MaxValue, int.MaxValue });
            cmSearch.Search(1, name => cmScan);
            Assert(cmRun.Trials.Count == 0 || !cmRun.Trials.First().Delta.Take(3).SequenceEqual(new[] { -1, -1, -1 }),
                "FinalRgb · rifiuto deriva degenerata di modo comune (-1,-1,-1) nel rumore");
        }

        static void CheckFixedWbPolicy() {
            foreach (string mode in new[] { "keep", "review", "decline", "finalOnly", "white", "passiveOk", "passiveExcess", "rise", "total", "shape", "patch", "late", "overall", "dry", "strict" }) {
                var cfg = new Setup { Delay = 0, Meter = "SIM", Gamma = 2.2, OverrideSdrBlack = true };
                var tv = new VirtualTv(cfg);
                var original = tv.Snapshot();
                var opts = new AutoCalPlan { Profile = CalProfile.Balance,
                    Result = mode == "dry" ? CalResult.Restore : CalResult.Keep }.Build(cfg);
                if (mode == "strict") opts.DomainGate = DomainGateCriteria.AdioSdrV1PreRegistered();
                int prompts = 0, anchors = 0;
                bool verification = false;
                bool passiveMode = mode == "passiveOk" || mode == "passiveExcess";
                using (var rep = new Report(cfg, "Verifica WB2 " + mode)) {
                    var meter = new ScriptedMeter { Next = (patch, seq) => {
                        if (!patch.Grey) return patch.Target;
                        if (verification && patch.Ire == 100)
                            return patch.Target * (mode == "white" ? 0.94 :
                                mode == "passiveOk" ? 0.922 :
                                mode == "passiveExcess" ? 0.885 :
                                mode == "rise" ? 1.06 :
                                mode == "finalOnly" || mode == "shape" ? 1 : 0.972);
                        var st = tv.Snapshot();
                        if (passiveMode) {
                            // Excess Blue at 0 -> requires negative B-Gain (-10), passive attenuation
                            double bShift = (st[2] + 10) * 0.012;
                            return patch.Target + new V(0, 0, bShift * patch.Target.Y);
                        }
                        var shift = (st[0] - 11) * 0.008;
                        return patch.Target + new V(shift * patch.Target.Y, 0, 0);
                    }};
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log };
                    e.Record = (phase, r) => {
                        bool post = phase == "Candidata" || phase == "Finale";
                        if (phase == "Ancoraggio Post") anchors++;
                        if (post) verification = true;
                        if (r.P.Grey && (phase == "Prima" || post)) {
                            if (post) {
                                bool mild = mode != "finalOnly" || phase == "Finale";
                                r.XYZ = r.P.Target * (mode == "total" ? 0.978 :
                                    mode == "passiveOk" ? 0.922 :
                                    mode == "passiveExcess" ? 0.885 :
                                    mode == "finalOnly" ? 1 : 0.984);
                                r.Delta = mild ? (passiveMode ? 1.2 : 2.3) : 0.6;
                            } else r.Delta = 4;
                            if (!passiveMode && r.P.Ire == 74) r.Delta = !post ? 0.15 :
                                mode == "patch" || mode == "late" && phase == "Finale" ? 2.7 :
                                mode == "finalOnly" && phase == "Candidata" ? 0.15 : 0.78;
                        }
                        if (mode == "overall" && (phase == "Prima" || post))
                            r.Delta = r.P.Grey ? (post ? 0.9 : 1) : (post ? 3.3 : 3);
                        rep.Record(phase, r);
                    };
                    if (mode != "keep" && mode != "strict" && mode != "passiveOk") e.ReviewWarning = message => {
                        prompts++;
                        if (!passiveMode) Assert(message.Contains("74%"), "Dettaglio della patch in avviso");
                        return mode != "decline";
                    };
                    e.Auto(tv, rep.FileName("backup.json"), opts);
                    bool accepted = mode == "keep" || mode == "review" || mode == "finalOnly" || mode == "passiveOk";
                    Assert(e.Accepted == accepted && tv.Snapshot().SequenceEqual(original) == !accepted,
                        "WB2 · esito " + mode + " " + string.Join(" / ", e.LastDomainVerification.RejectionReasons));
                    Assert(prompts == (mode == "review" || mode == "decline" || mode == "finalOnly" ? 1 : 0),
                        "WB2 · una sola decisione, nessuna deroga ai limiti " + mode);
                    if (mode == "keep") {
                        var gate = e.LastDomainVerification;
                        Assert(gate.Passed && anchors == 2 && gate.RejectionReasons.Count == 0 &&
                            new[] { "Bianco", "MAPE Y", "MAPE EOTF", "Grigi", "74%" }.All(name => gate.Warnings.Any(x => x.Contains(name))),
                            "WB2 · avvisi distinti dai veti su entrambe le serie");
                    }
                    if (mode == "passiveOk") {
                        Assert(e.LastDomainVerification.Passed &&
                            e.LastDomainVerification.Warnings.Any(w => w.Contains("attenuazione passiva")),
                            "WB2 · attenuazione passiva -7.8% accettata con avviso");
                    }
                    if (mode == "passiveExcess") {
                        Assert(!e.CandidateGate.PassDeltaWhite, "WB2 · attenuazione passiva oltre -10% bloccata");
                    }
                    if (mode == "late") Assert(e.CandidateGate.Passed && !e.LastDomainVerification.Passed,
                        "WB2 · regressione alla conferma");
                    if (mode == "white" || mode == "rise") Assert(!e.CandidateGate.PassDeltaWhite, "Limite ±5% con Gain attivo");
                    if (mode == "total") Assert(!e.CandidateGate.PassTotalY && e.CandidateGate.PassPureEotf, "Limite Y");
                    if (mode == "shape") Assert(e.CandidateGate.PassTotalY && !e.CandidateGate.PassPureEotf, "Limite EOTF");
                    if (mode == "overall") Assert(e.CandidateGate.PassGrayDomain && e.CandidateGate.PassColorDomain &&
                        e.CandidateGate.RejectionReasons.Any(x => x.Contains("RMS complessivo")), "Regressione globale isolata");
                }
            }
        }

        static void CheckMultiScaleQ90tLongHorizon() {
            // Empirical QE65Q90T scenario: cold cyan-blue starting point needing G-Gain ~ -11, B-Gain ~ -21
            // (far beyond the old +-6 tick box horizon), with R-Gain > 0 clipping/attenuating instead of boosting.
            var cfg = new Setup { Delay = 0, Hardware = true, White = 128.4, Gamma = 0.0, OverrideSdrBlack = true, Black = 0.0 };
            var fake = new FaultableMockQ90T();
            fake.Store["R-Gain"] = 0; fake.Store["G-Gain"] = 0; fake.Store["B-Gain"] = 0;
            fake.Store["R-Offset"] = 0; fake.Store["G-Offset"] = 0; fake.Store["B-Offset"] = 0;
            var transport = new SamsungClient(fake.Handle, "tok", "CERT_Q90T_MS");
            transport.SetWriteUnlocked(true);

            using (var rep = new Report(cfg, "Multi-Scala Q90T orizzonte esteso")) {
                var tv = new SamsungTvControls(transport, cfg, CancellationToken.None);
                var meter = new ScriptedMeter { Next = (patch, seq) => {
                    int gr = Convert.ToInt32(fake.Store["R-Gain"]);
                    int gg = Convert.ToInt32(fake.Store["G-Gain"]);
                    int gb = Convert.ToInt32(fake.Store["B-Gain"]);
                    int or_ = Convert.ToInt32(fake.Store["R-Offset"]);
                    int og = Convert.ToInt32(fake.Store["G-Offset"]);
                    int ob = Convert.ToInt32(fake.Store["B-Offset"]);
                    double s = Math.Max(0.15, cfg.Signal(patch.Codes.Max));
                    // True D65 balance at (0, -11, -21, 0, 0, -2) with passive -7.6% peak white attenuation;
                    // R-Gain > 0 is clipped at 0 (zero Red gain boost, realistic digital LUT ceiling!).
                    double effR = gr > 0 ? 0.0 : gr * 0.009;
                    double effG = (gg + 11) * 0.0085 + og * 0.003 * (1.0 - s) / s;
                    double effB = (gb + 21) * 0.0095 + (ob + 2) * 0.004 * (1.0 - s) / s;
                    double effROff = or_ * 0.003 * (1.0 - s) / s;
                    V rgb = cfg.Inverse.Apply(patch.Target * 0.924);
                    V outRgb = new V(
                        rgb.X * (1.0 + effR + effROff),
                        rgb.Y * (1.0 + effG),
                        rgb.Z * (1.0 + effB));
                    return cfg.RGB.Apply(outRgb);
                }};
                var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
                var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                e.Auto(tv, rep.FileName("backup.json"), opts);

                int finalGr = Convert.ToInt32(fake.Store["R-Gain"]);
                int finalGg = Convert.ToInt32(fake.Store["G-Gain"]);
                int finalGb = Convert.ToInt32(fake.Store["B-Gain"]);
                Assert(e.Accepted && Convert.ToInt32(fake.Store["backlight"]) == 13,
                    "Multi-Scala Q90T · calibrazione accettata a luce fissa: " + string.Join(" | ", e.LastDomainVerification.RejectionReasons));
                Assert(finalGr <= 0 && finalGg <= -9 && finalGg >= -13 && finalGb <= -18 && finalGb >= -24,
                    string.Format("Multi-Scala Q90T · convergenza oltre 20 tacche senza spingere R-Gain>0 (ottenuto R={0}, G={1}, B={2})",
                        finalGr, finalGg, finalGb));
                // Verify massive reduction in patch reads (< 115 total including Anchors + Pre + 2x Stage5, vs ~290 in legacy 2.2!)
                Assert(e.PatchReads <= 115, "Multi-Scala Q90T · budget patch ridotto (<115 totali, lette " + e.PatchReads + ")");
                Assert(e.LastDomainVerification.PostGrayRmsUvMilli < 1.8,
                    "Multi-Scala Q90T · errore cromatico finale < 1.8 m-u'v' (ottenuto " + e.LastDomainVerification.PostGrayRmsUvMilli + ")");
            }
        }

        static void CheckZeroChangeStage5FastSkip() {
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "zero-skip-" + Guid.NewGuid().ToString("N"));
                foreach (string mode in new[] { "probedNoOp", "atTarget", "tamper" }) {
                    var cfg = new Setup { Delay = 0, Hardware = true, White = 120, OverrideSdrBlack = true };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_ZEROSKIP_" + mode);
                    transport.SetWriteUnlocked(true);
                    int postReads = 0;
                    int prompts = 0;
                    using (var rep = new Report(cfg, "FastSkip " + mode)) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var plan = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep };
                        var opts = plan.Build(cfg);
                        opts.ConfirmBaseline = msg => { prompts++; return false; };
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            if (mode == "atTarget") return p.Target;
                            // Slight unresponsive fixed offset: WB2 probes +-2/+-3 and returns to tx.Original with 0 net changes
                            return p.Target + new V(-0.04 * p.Target.Y, 0, 0);
                        }};
                        var eng = new Engine {
                            C = cfg, Meter = meter, Log = rep.Log,
                            CheckLutIntegrity = stage => {
                                if (mode == "tamper" && stage == "Verifica Post-Calibrazione") {
                                    // Simulate external remote tamper right before Stage 5 VerifyCurrent()
                                    fake.Store["R-Gain"] = 19;
                                }
                                return "";
                            }
                        };
                        eng.Record = (ph, r) => {
                            if (ph == "Candidata" || ph == "Finale" || ph == "Ripristino") postReads++;
                            rep.Record(ph, r);
                        };
                        Action run = () => eng.Auto(ctrl, rep.FileName("backup.json"), opts);
                        if (mode == "tamper") {
                            Throws<IOException>(run);
                            Assert(Convert.ToInt32(fake.Store["R-Gain"]) == 10 &&
                                ctrl.LastRestoreVerification != null && ctrl.LastRestoreVerification.FullCertified,
                                "FastSkip · divergenza esterna rilevata e ripristinata integralmente");
                            continue;
                        }
                        run();
                        Assert(eng.NoChangesApplied && !eng.Accepted && postReads == 0,
                            "FastSkip · nessuna serie post-cal o ripristino ridondante " + mode);
                        Assert(Math.Abs(eng.After - eng.Before) < 1e-12 && eng.PostAnchor != null &&
                            eng.LastDomainVerification != null && eng.LastDomainVerification.RejectionReasons.Count == 0,
                            "FastSkip · telemetria coerente senza falsi rigetti " + mode);
                        Assert(ctrl.LastRestoreVerification == null && Convert.ToInt32(fake.Store["R-Gain"]) == 10,
                            "FastSkip · nessun restore da 102 controlli in assenza di modifiche " + mode);
                        Assert(eng.ReviewDecision != null && eng.ReviewDecision.Contains("Nessuna modifica necessaria"),
                            "FastSkip · stato finale esplicito " + mode);
                        rep.DomainVerification = eng.LastDomainVerification;
                        rep.CandidateGate = eng.CandidateGate;
                        rep.ReviewDecision = eng.ReviewDecision;
                        rep.Complete("Completata · nessuna modifica necessaria");
                    }
                    // Verify session continuity marker was cleanly closed (next session starts with 0 prompts)
                    using (var rep2 = new Report(cfg, "FastSkip Continuità " + mode)) {
                        var ctrl2 = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var opts2 = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
                        opts2.ConfirmBaseline = msg => { prompts++; return false; };
                        ctrl2.PrepareForCalibration(opts2, rep2.FileName("tv-journal.json"), rep2.Log);
                        ((ICalibrationContinuity)ctrl2).FinishSession();
                        Assert(prompts == 0, "FastSkip · continuità sessione chiusa pulitamente " + mode);
                    }
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckQ90tInternalNormalizedPositiveRedGain() {
            // Faithful QE65Q90T offline model:
            // Starts at Reset (0,0,0 | 0,0,0), ~8050 K, W0 = 147.14 nit, RGB ~ 89.8 / 100.9 / 121.1%.
            // R-Gain uses firmware internal white normalization (dY/dGainR < 0, zero clipping up to +6),
            // true D65 optimum near (+4, -8, -20 | +2, +1, +1) with W_post ~ 135.08 nit (DeltaW ~ -8.2%),
            // while excessive R-Offset (> +4) introduces realistic 30-50% midtone / 97% highlight distortion.
            var cfg = new Setup { Delay = 0, Hardware = true, White = 147.14, Gamma = 0.0, OverrideSdrBlack = true, Black = 0.0 };
            var fake = new FaultableMockQ90T();
            fake.Store["R-Gain"] = 0; fake.Store["G-Gain"] = 0; fake.Store["B-Gain"] = 0;
            fake.Store["R-Offset"] = 0; fake.Store["G-Offset"] = 0; fake.Store["B-Offset"] = 0;
            var transport = new SamsungClient(fake.Handle, "tok", "CERT_Q90T_NORM_R");
            transport.SetWriteUnlocked(true);

            using (var rep = new Report(cfg, "Q90T R-Gain normalizzato internamente")) {
                var tv = new SamsungTvControls(transport, cfg, CancellationToken.None);
                var meter = new ScriptedMeter { Next = (patch, seq) => {
                    int gr = Convert.ToInt32(fake.Store["R-Gain"]);
                    int gg = Convert.ToInt32(fake.Store["G-Gain"]);
                    int gb = Convert.ToInt32(fake.Store["B-Gain"]);
                    int or_ = Convert.ToInt32(fake.Store["R-Offset"]);
                    int og = Convert.ToInt32(fake.Store["G-Offset"]);
                    int ob = Convert.ToInt32(fake.Store["B-Offset"]);
                    double s = Math.Max(0.15, cfg.Signal(patch.Codes.Max));
                    double offW = (1.0 - s) / Math.Max(0.18, s);

                    // Firmware white-normalized R-Gain: dY/dGainR < 0 (attenuates G and B cleanly up to +6).
                    double grEff = gr <= 6 ? gr : 6.0 + 0.15 * (gr - 6);
                    double mR = 0.898 * (1.0 + 0.0055 * grEff);
                    double mG = 1.009 * (1.0 - 0.0082 * grEff + 0.0072 * gg);
                    double mB = 1.211 * (1.0 - 0.0082 * grEff + 0.01046 * gb);

                    // Realistic Offset response + midtone/highlight distortion if R-Offset is overdriven (> +4).
                    double offR = (or_ - 2) * 0.0045 * offW;
                    double offG = (og - 1) * 0.0040 * offW;
                    double offB = (ob - 1) * 0.0045 * offW;
                    if (or_ > 4) {
                        double excess = or_ - 4;
                        if (s >= 0.25 && s <= 0.55) offR += 0.0045 * excess * excess;
                        if (s >= 0.90 && s < 0.995) {
                            double crush = 0.012 * excess;
                            mR *= (1.0 - crush); mG *= (1.0 - crush); mB *= (1.0 - crush);
                        }
                    }

                    // Above +6, soft 100% highlight compression on R.
                    if (gr > 6 && s > 0.92) mR *= (1.0 - 0.015 * (gr - 6));

                    V rgb = cfg.Inverse.Apply(patch.Target);
                    V outRgb = new V(
                        rgb.X * Math.Max(0.05, mR + offR),
                        rgb.Y * Math.Max(0.05, mG + offG),
                        rgb.Z * Math.Max(0.05, mB + offB));
                    return cfg.RGB.Apply(outRgb);
                }};
                var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
                var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                e.Auto(tv, rep.FileName("backup.json"), opts);

                int finalGr = Convert.ToInt32(fake.Store["R-Gain"]);
                int finalGg = Convert.ToInt32(fake.Store["G-Gain"]);
                int finalGb = Convert.ToInt32(fake.Store["B-Gain"]);
                int finalOr = Convert.ToInt32(fake.Store["R-Offset"]);
                Assert(e.Accepted && Convert.ToInt32(fake.Store["backlight"]) == 13,
                    "Q90T R-Gain normalizzato · calibrazione accettata: " + string.Join(" | ", e.LastDomainVerification.RejectionReasons));
                Assert(finalGr >= 2 && finalGr <= 6,
                    string.Format("Q90T R-Gain normalizzato · esplorato R-Gain > 0 nella zona ottima (ottenuto R={0}, G={1}, B={2}, oR={3})",
                        finalGr, finalGg, finalGb, finalOr));
                Assert(finalGg <= -5 && finalGg >= -11 && finalGb <= -16 && finalGb >= -24 && finalOr <= 4,
                    string.Format("Q90T R-Gain normalizzato · convergenza senza overshoot Offset R (ottenuto R={0}, G={1}, B={2}, oR={3})",
                        finalGr, finalGg, finalGb, finalOr));
                Assert(e.LastDomainVerification.Passed &&
                    e.LastDomainVerification.Warnings.Any(w => w.Contains("attenuazione passiva")),
                    "Q90T R-Gain normalizzato · riconosciuta attenuazione passiva con dY/dGainR < 0");
                Assert(e.LastPhotometricDecomposition.DeltaWhitePct < -5.0 && e.LastPhotometricDecomposition.DeltaWhitePct > -9.8,
                    "Q90T R-Gain normalizzato · ΔW passivo oltre -5% accettato nel budget -10% (ΔW=" +
                    e.LastPhotometricDecomposition.DeltaWhitePct + "%)");
                Assert(e.LastDomainVerification.PostGrayRmsDe < 1.8 && e.LastDomainVerification.PostGrayRmsUvMilli < 1.0,
                    string.Format("Q90T R-Gain normalizzato · qualità finale grigi ΔE={0:F2}, u'v'={1:F2}",
                        e.LastDomainVerification.PostGrayRmsDe, e.LastDomainVerification.PostGrayRmsUvMilli));
                Assert(Math.Abs(e.LastPhotometricDecomposition.DeltaPureEotfMeanAbsYPct) <= 0.8,
                    "Q90T R-Gain normalizzato · EOTF pura piatta senza distorsione (delta=" +
                    e.LastPhotometricDecomposition.DeltaPureEotfMeanAbsYPct + " pp)");
            }
        }

        static void CheckPositiveGainHighlightClipProtected() {
            // Classic digital-LUT display starting at (0,0,0 | 0,0,0) with deficient Red (~91%):
            // R-Gain > 0 works linearly at 30% and 80% IRE, but hard-clips at 100% IRE!
            // ADIO 2.2 must detect 100% highlight clipping on the +2 probe, fall back to -2,
            // lock PositiveCeiling[0] = 0 across all phases, and converge cleanly with R-Gain <= 0.
            var cfg = new Setup { Delay = 0, Hardware = true, White = 135.0, Gamma = 0.0, OverrideSdrBlack = true, Black = 0.0 };
            var fake = new FaultableMockQ90T();
            fake.Store["R-Gain"] = 0; fake.Store["G-Gain"] = 0; fake.Store["B-Gain"] = 0;
            fake.Store["R-Offset"] = 0; fake.Store["G-Offset"] = 0; fake.Store["B-Offset"] = 0;
            var transport = new SamsungClient(fake.Handle, "tok", "CERT_CLIP100_PROT");
            transport.SetWriteUnlocked(true);

            using (var rep = new Report(cfg, "Protezione clipping 100% su Gain positivo")) {
                var tv = new SamsungTvControls(transport, cfg, CancellationToken.None);
                var meter = new ScriptedMeter { Next = (patch, seq) => {
                    int gr = Convert.ToInt32(fake.Store["R-Gain"]);
                    int gg = Convert.ToInt32(fake.Store["G-Gain"]);
                    int gb = Convert.ToInt32(fake.Store["B-Gain"]);
                    int or_ = Convert.ToInt32(fake.Store["R-Offset"]);
                    int og = Convert.ToInt32(fake.Store["G-Offset"]);
                    int ob = Convert.ToInt32(fake.Store["B-Offset"]);
                    double s = Math.Max(0.15, cfg.Signal(patch.Codes.Max));

                    // R-Gain > 0 boosts 30%/80% linearly (+1.2%/tick), but clips completely at 100% IRE!
                    double effR = gr <= 0 ? gr * 0.010 : (s >= 0.98 ? 0.0 : gr * 0.012);
                    double effG = (gg + 10) * 0.0085 + og * 0.003 * (1.0 - s) / s;
                    double effB = (gb + 20) * 0.0095 + (ob + 1) * 0.004 * (1.0 - s) / s;
                    double effROff = or_ * 0.003 * (1.0 - s) / s;
                    V rgb = cfg.Inverse.Apply(patch.Target * 0.925);
                    V outRgb = new V(
                        rgb.X * Math.Max(0.05, 1.0 + effR + effROff),
                        rgb.Y * Math.Max(0.05, 1.0 + effG),
                        rgb.Z * Math.Max(0.05, 1.0 + effB));
                    return cfg.RGB.Apply(outRgb);
                }};
                var opts = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg);
                var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                e.Auto(tv, rep.FileName("backup.json"), opts);

                int finalGr = Convert.ToInt32(fake.Store["R-Gain"]);
                int finalGg = Convert.ToInt32(fake.Store["G-Gain"]);
                int finalGb = Convert.ToInt32(fake.Store["B-Gain"]);
                var firstRun = e.LastJoint.Earlier != null && e.LastJoint.Earlier.Count > 0 ? e.LastJoint.Earlier.First() : e.LastJoint;
                Assert(firstRun.Profile.Jacobian.Any(j => j.Control == "Gain R" && j.PositiveClipped),
                    "Clipping 100% · rilevamento PositiveClipped su Gain R nella mappa direzionale");
                Assert(e.LastJoint.PositiveCeiling != null && e.LastJoint.PositiveCeiling[0] == 0,
                    "Clipping 100% · PositiveCeiling[0] mantenuto a 0 fino allo stadio finale");
                Assert(e.Accepted && finalGr <= 0 && finalGg <= -8 && finalGg >= -12 && finalGb <= -17 && finalGb >= -23,
                    string.Format("Clipping 100% · convergenza protetta senza clippare (R={0}, G={1}, B={2}, motivi={3})",
                        finalGr, finalGg, finalGb, string.Join(" | ", e.LastDomainVerification.RejectionReasons)));
                Assert(e.LastDomainVerification.PostGrayRmsUvMilli < 1.8,
                    "Clipping 100% · cromaticità finale pulita (< 1.8 m-u'v', ottenuto " +
                    e.LastDomainVerification.PostGrayRmsUvMilli + ")");
            }
        }

        static void CheckBestProbeRespectsClippingBounds() {
            var cfg = new Setup { Delay = 0, Hardware = true, White = 120, OverrideSdrBlack = true };
            int[] levels = { 20, 30, 50, 80, 90, 100 };
            var axes = new[] {
                new ResponseAxis("Gain R", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Gain G", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Gain B", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Offset R", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Offset G", 0, -25, 25, 2, v => { }),
                new ResponseAxis("Offset B", 0, -25, 25, 2, v => { })
            };
            var baseScan = new ResponseScan { Name = "Base", State = new Dictionary<string, int>() };
            var clipProbe = new ResponseScan { Name = "Gain R +2", State = new Dictionary<string, int>() };
            foreach (var a in axes) {
                baseScan.State[a.Id] = 0;
                clipProbe.State[a.Id] = a.Id == "Gain R" ? 2 : 0;
            }
            foreach (int l in levels) {
                V t = Patterns.Gray(cfg, l).Target;
                V b = t + new V(-0.025 * t.Y, 0, 0);
                V c = l == 100 ? t + new V(-0.020 * t.Y, 0, 0) : t + new V(-0.002 * t.Y, 0, 0);
                baseScan.Points.Add(new ResponsePoint { Level = l, X = b.X, Y = b.Y, Z = b.Z, Replicas = 3 });
                clipProbe.Points.Add(new ResponsePoint { Level = l, X = c.X, Y = c.Y, Z = c.Z, Replicas = 3 });
            }
            var run = new JointRun {
                Profile = new DisplayResponse(),
                Baseline = baseScan,
                Reused = false,
                Experimental = new Wb22Step { TrustRadius = 4 },
                Limits = new AdioIterations()
            };
            run.Profile.Scans.Add(baseScan);
            run.Profile.Scans.Add(clipProbe);
            for (int j = 0; j < axes.Length; j++) {
                foreach (int l in levels) {
                    run.Profile.Jacobian.Add(new ResponseSlope {
                        Control = axes[j].Id, Level = l, Step = 2, DX = 0.01,
                        PositiveClipped = j == 0, PositiveVerified = false
                    });
                }
            }
            var search = new JointWb2(cfg, new AdioGuards(), axes, levels, run, CancellationToken.None,
                null, null, null, null, new[] { 0, 0, 0, 0, 0, 0 }, true,
                new[] { false, false, false }, new[] { 0, int.MaxValue, int.MaxValue });
            search.Search(1, name => baseScan);
            Assert(!run.Probes.Any(p => p.Source == "Gain R +2" && p.Outcome == "Miglioramento misurato"),
                "BestProbe · probe empirico Gain R +2 clippato escluso");
            Assert(!run.Selected || run.Baseline.State["Gain R"] <= 0,
                "BestProbe · selezione finale non supera limite anti-clipping Gain R <= 0");
        }

        static void JointWb2Tests() {
            FixedLightTests();
            CheckReusedSlopeBounds();
            CheckBestProbeRespectsClippingBounds();
            CheckFixedWbPolicy();
            CheckMultiScaleQ90tLongHorizon();
            CheckQ90tInternalNormalizedPositiveRedGain();
            CheckPositiveGainHighlightClipProtected();
            CheckZeroChangeStage5FastSkip();

            var c = new Setup { Delay = 0 };
            var form = new AutoCalPlan { Profile = CalProfile.Balance };
            var opt = form.Build(c);
            Assert(opt.RbIterations == 2 && opt.MapExtended && opt.UseJointWb2 && opt.DryRun && !opt.MapPanelLight &&
                !opt.RunCms && !opt.RunEotf && !opt.RunWb20 && opt.Nits == null, "Multi-Scala · profilo WB2 isolato");
            Assert(new AutoCalPlan().Build(c).RbIterations == 2, "Multi-Scala · motore SDR predefinito");
            Throws<InvalidOperationException>(() => form.Build(new Setup { RelativeSdr = false }));
            Assert(form.Build(new Setup { Standard = SignalStandard.Hdr10 }).UseJointWb2
                && form.Build(new Setup { Standard = SignalStandard.Hlg }).UseJointWb2
                && !new AutoCalPlan { Profile = CalProfile.BalanceCms }.Build(new Setup { Hdr = true }).UseJointWb2,
                "HDR10/HLG WB2pt ADIO 2.2 abilitato · BalanceCms HDR separato");
            Throws<InvalidOperationException>(() => form.Build(new Setup { Limit = 29 }));
            foreach (int n in new[] { -1, 5 }) {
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
                    Assert(d[1] == 0 && d[4] == 0 && d.Count(v => Math.Abs(v) == 2) <= 1, "Spazio RB ristretto");
                }
                if (rgb.Allows(d)) rgbCount++;
            }
            Assert(rbCount == 296 && rgbCount == 728 && rb.Allows(new[] { 2, 0, -1, -1, 0, 1 }), "Enumerazione locale");

            foreach (string mode in new[] { "0", "2", "cancel", "budget", "flat", "unresponsive", "holdout", "limit" }) {
                var cfg = new Setup { Delay = 0, Meter = "SIM", Limit = mode == "budget" ? 30 : 180 };
                int n = mode.Length == 1 ? int.Parse(mode) : 2;
                form.RbIterations = n;
                var opts = form.Build(cfg);
                var tv = new VirtualTv(cfg);
                if (mode == "limit") tv.Change(0, 9);
                int[] start = tv.Snapshot();
                bool fired = false;
                using (var cts = new CancellationTokenSource())
                using (var rep = new Report(cfg, "ADIO Multi-Scala SIM " + mode)) {
                    var meter = new ScriptedMeter { Next = (patch, seq) => {
                        var state = tv.Snapshot();
                        double shift = mode == "flat" ? 0 : mode == "unresponsive" ? -0.06 : (state[0] - 11) * 0.008;
                        if (mode == "limit") shift = (state[0] - 14) * 0.014;
                        if (mode == "holdout" && state[0] != 0 && patch.Ire == 74) return patch.Target * 0.65;
                        return patch.Target + new V(shift * patch.Target.Y, 0, 0);
                    }};
                    if (mode == "holdout") opts.DryRun = false;
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log, Stop = cts.Token };
                    e.Record = (phase, reading) => {
                        rep.Record(phase, reading);
                        if (mode == "cancel" && e.LastJoint != null && phase.StartsWith("Prova congiunta")) {
                            fired = true;
                            cts.Cancel();
                        }
                    };
                    Action run = () => e.Auto(tv, rep.FileName("backup.json"), opts);
                    if (mode == "cancel") Throws<OperationCanceledException>(run);
                    else run();
                    Assert(!e.Accepted && tv.Snapshot().SequenceEqual(start) && e.Trials <= cfg.Limit,
                        "Multi-Scala · ripristino e budget " + mode);
                    if (mode == "cancel") { Assert(fired, "Multi-Scala · annullamento sicuro"); continue; }
                    var last = e.LastJoint;
                    Assert(last != null && last.Experimental != null && last.Experimental.FinalRgb,
                        "Multi-Scala · fase finale tracciata " + mode);
                    if (mode == "flat") {
                        // Display already at D65: early exit after initial 6-level baseline with zero map moves!
                        Assert(last.Earlier.First().MappingTrials == 0 && last.Earlier.First().AtTarget,
                            "Multi-Scala · uscita immediata se già a target");
                    }
                    if (mode == "unresponsive") {
                        Assert(!last.Selected && !last.Earlier.Any(h => h.Selected),
                            "Multi-Scala · controlli piatti non selezionati");
                    }
                    if (mode == "limit") {
                        Assert(last.Baseline.State[last.Controls[0]] == 12,
                            "Multi-Scala · rispetto del limite nativo superiore");
                    }
                    if (mode == "holdout") {
                        Assert(!e.CandidateGate.Passed, "Multi-Scala · veto della verifica indipendente");
                    }
                    if (mode == "2") {
                        Assert(last.Baseline.State[last.Controls[0]] == 11,
                            "Multi-Scala · convergenza esatta a +11 tacche in una sola sessione");
                        rep.Joint = last;
                        rep.Complete("OK");
                        var json = File.ReadAllText(rep.FileName("adio-2.2.json"));
                        Assert(new JavaScriptSerializer().Deserialize<JointRun>(json).Experimental.FinalRgb &&
                            File.ReadAllText(rep.FileName("report.html")).Contains("WB2 Multi-Scala"),
                            "Multi-Scala · rapporto HTML e JSON completi");
                    }
                }
            }
        }
    }
}
