// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public partial class Tests {
        static void AutoCalIsolationTests() {
            var c = new Setup { Delay = 0, Meter = "SIM", Multipoint = true, OverrideSdrBlack = true };
            var tv = new VirtualTv(c) { Noise = 0 };
            var initial = tv.Snapshot();
            using (var rep = new Report(c, "Isolamento degli strumenti")) {
                var e = new Engine { C = c, Meter = tv, Log = rep.Log };
                string path = rep.FileName("invalid.json");
                // Even callers bypassing the UI cannot combine light, WB2 and diagnostic stages.
                foreach (var corrupt in new Action<CalibrationOptions>[] {
                    o => o.RbIterations = null, o => o.MapPanelLight = true,
                    o => o.Nits = new NitGoal(), o => o.RunWb20 = true, o => o.ProbeCurve = true
                }) {
                    var opts = new AutoCalPlan().Build(c);
                    corrupt(opts);
                    Throws<InvalidOperationException>(() => e.Auto(tv, path, opts));
                    Assert(e.PatchReads == 0 && !File.Exists(path) && initial.SequenceEqual(tv.Snapshot()),
                        "Combinazione non valida fermata prima del backup");
                }
                var light = new AutoCalPlan { Profile = CalProfile.OnlyLight }.Build(c);
                light.RunCms = true;
                Throws<InvalidOperationException>(() => e.Auto(tv, path, light));
                foreach (var profile in new[] { CalProfile.Map, CalProfile.Gamma }) {
                    var probe = new AutoCalPlan { Profile = profile, Result = CalResult.Keep }.Build(c);
                    Assert(probe.DryRun, "Diagnostica reversibile " + profile);
                    probe.DryRun = false;
                    Throws<InvalidOperationException>(() => e.Auto(tv, path, probe));
                }
                Assert(!File.Exists(path), "Vincoli verificati prima del backup");
                bool moved = false;
                e.Record = (phase, r) => {
                    var state = tv.Snapshot();
                    Assert(state.Take(26).SequenceEqual(initial.Take(26)), "WB20 · altri registri invariati");
                    moved |= !state.Skip(26).SequenceEqual(initial.Skip(26));
                };
                var fine = new AutoCalPlan { Profile = CalProfile.Wb20 }.Build(c);
                e.Auto(tv, rep.FileName("backup.json"), fine);
                Assert(moved && !e.Accepted && initial.SequenceEqual(tv.Snapshot()), "WB20 autonomo e ripristino");
            }
        }

        static void AutoCalPlanTests() {
            var c = new Setup { Delay = 0 };
            Throws<InvalidOperationException>(() => new AutoCalPlan { Result = (CalResult)(-1) }.Build(c));
            var form = new AutoCalPlan { Extended = true };
            Assert(AutoCalPlan.BlockReason(c, false, false) == null, "AutoCal · simulazione indipendente");
            c.Hardware = true;
            Assert(AutoCalPlan.BlockReason(c, false, true) != null && AutoCalPlan.BlockReason(c, true, false) != null &&
                AutoCalPlan.BlockReason(c, true, true) == null, "AutoCal · nessun ripiego implicito sul simulatore");
            c.PatternOnly = true;
            Assert(AutoCalPlan.BlockReason(c, true, true) != null, "AutoCal · pattern senza sonda");
            c.PatternOnly = false;
            var opts = form.Build(c);
            Assert(opts.UseJointWb2 && opts.Iterations.Minutes == 120 && opts.RunWb2 && opts.DryRun && !opts.RunCms && !opts.RunWb20 && !opts.RunEotf &&
                opts.Nits == null && !opts.MapPanelLight, "AutoCal · impostazioni iniziali");
            Assert(form.Summary(c, opts).Contains("retroilluminazione fissa") && !form.Summary(c, opts).Contains("120 nit") &&
                form.Summary(c, opts).Contains("ripristino"), "AutoCal · anteprima WB2 a luce fissa");
            Assert(Enum.GetValues(typeof(CalProfile)).Length == 10, "Sei percorsi principali e quattro strumenti");
            form.Profile = CalProfile.Wb20;
            opts = form.Build(c);
            Assert(opts.RunWb20 && !opts.RunWb2 && !opts.RunCms && !opts.JointSession, "WB20 indipendente");
            form.Profile = CalProfile.Map;
            form.Result = CalResult.Ask;
            form.ProbeMap = true;
            opts = form.Build(c);
            Assert(opts.MapResponse && opts.DryRun && !opts.AskBeforeKeep && !opts.RunEotf && !opts.RunCms &&
                !opts.RunWb20 && !opts.UseJointWb2 && opts.MapPanelLight && opts.Nits == null, "Mappa isolata");
            c.Hdr = true;
            Throws<InvalidOperationException>(() => form.Build(c));
            form.Profile = CalProfile.BalanceCms;
            opts = form.Build(c);
            Assert(!opts.UseJointWb2 && opts.Nits == null && !opts.MeasurePostBlack && !opts.MapPanelLight, "HDR separato");
            form.HdrFine = form.HdrTone = true;
            opts = form.Build(c);
            Assert(opts.RunEotf && opts.RunWb20 && opts.RunCms && opts.RunWb2 && !opts.JointSession, "HDR completo");
            form.Profile = CalProfile.OnlyCms;
            Assert(!form.Build(c).RunWb20 && !form.Build(c).RunEotf, "Solo CMS HDR");
            c.Hdr = false;
            form.Result = CalResult.Keep;
            Assert(form.Build(c).Nits == null && !form.Build(c).UseJointWb2, "Solo CMS");
            foreach (CalProfile profile in Enum.GetValues(typeof(CalProfile))) {
                foreach (LightChoice choice in Enum.GetValues(typeof(LightChoice))) {
                    var p = new AutoCalPlan { Profile = profile, Light = choice, Extended = true, ProbeMap = true };
                    var x = p.Build(c);
                    bool expWb20 = profile == CalProfile.Wb20 || p.HasProfileWb20;
                    Assert(x.UseJointWb2 == p.HasWb && x.UseJointWb20 == p.HasProfileWb20 &&
                        x.JointColor == p.HasCms && (x.Cms22 != null) == p.HasCms &&
                        x.RunWb20 == expWb20 && x.ProbeCurve == (profile == CalProfile.Gamma), "Autorizzazioni " + profile);
                    Assert((x.Nits != null) == x.LightOnly && x.MapPanelLight == p.Map, "Luce isolata " + profile);
                    if (x.UseJointWb2 || x.UseJointWb20) Assert(x.FixedWbPolicy, "WB senza scritture luce " + profile);
                    if (x.LightOnly) Assert(x.Nits.Mode == (choice == LightChoice.Range ? WhiteMode.Range : WhiteMode.Manual),
                        "Luce autonoma " + choice);
                }
            }
            var range = new NitGoal { Mode = WhiteMode.Range, Low = 110, High = 130 };
            Assert(range.Contains(110) && range.Contains(130) && range.Contains(119) && !range.Contains(109.9) &&
                !range.Contains(130.1) && range.Distance(134) == 4 && range.Distance(109) == 1, "Intervallo chiuso");
            foreach (double value in new[] {110, 108, double.NaN, c.Ceiling}) {
                range.High = value;
                Throws<InvalidOperationException>(() => range.Validate(c));
            }
            foreach (string mode in new[] {"manual", "range", "inRange", "deny", "dry", "holdout", "warning", "unreachable"}) {
                var cfg = new Setup { Delay = 0, Hardware = true, White = 100, MeasuredWhite = 93, Gamma = 2.2, OverrideSdrBlack = true };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_PLAN");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, mode)) {
                    var tv = new SamsungTvControls(transport, cfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int light = Convert.ToInt32(fake.Store["backlight"]) - 13;
                        double y = 132 + light * (mode == "warning" ? 4.5 : 4);
                        if (mode == "holdout" && p.Ire == 74 && light != 0) y *= 0.75;
                        var exact = p.Target * (y / cfg.EffectiveWhite);
                        return exact;
                    }};
                    var plan = new AutoCalPlan { Profile = CalProfile.OnlyLight, Result = mode == "dry" ? CalResult.Restore : CalResult.Ask,
                        Light = mode == "manual" ? LightChoice.Manual :
                            mode == "inRange" || mode == "range" || mode == "unreachable" ? LightChoice.Range : LightChoice.Manual,
                        Goal = new NitGoal { Low = mode == "unreachable" ? 170 : 115, High = mode == "unreachable" ? 180 : mode == "range" ? 130 : 140,
                            Tolerance = mode == "warning" ? 0.5 : 2 } };
                    int questions = 0, warnings = 0;
                    List<Reading> rebased = null;
                    var first = new List<Reading>();
                    var e = new Engine { C = cfg, Meter = meter, Log = rep.Log,
                        Record = (ph, r) => { if (ph == "Prima") first.Add(r); rep.Record(ph, r); },
                        ConfirmKeep = message => { questions++; return mode != "deny"; },
                        ReviewWarning = message => { warnings++; return true; },
                        OnRebased = rows => { rebased = rows; rep.RebasePre(rows); } };
                    var request = plan.Build(cfg);
                    e.Auto(tv, rep.FileName("backup.json"), request);
                    var n = e.LastNitRun;
                    bool keep = mode == "manual" || mode == "inRange" || mode == "range" || mode == "warning";
                    Assert(e.Accepted == keep, "AutoCal · esito " + mode + " " + string.Join(" / ", n.Verification) +
                        " " + string.Join(" ", e.LastDomainVerification.RejectionReasons));
                    Assert(questions == (mode == "deny" || keep && mode != "warning" ? 1 : 0) &&
                        warnings == (mode == "warning" ? 1 : 0), "AutoCal · esattamente una scelta se necessaria " + mode);
                    Assert(n.Restored == !keep && n.Checks.All(check => Math.Abs(check.Light - 13) <= 6), "AutoCal · recupero " + mode);
                    if (mode == "manual") Assert(n.Goal.Target == 120 && Math.Abs(e.PostAnchor.White - 120) < 0.01, "Manuale indipendente");
                    if (mode == "inRange")
                        Assert(n.Moves == 0 && Math.Abs(n.Goal.Target-132) < 0.01 && e.LastDomainVerification.Passed, "Libertà entro la fascia");
                    if (mode == "range") {
                        Assert(n.Moves == 1 && Math.Abs(n.Goal.Target-128) < 0.01, "Fascia raggiunta con una sola tacca");
                        Assert(first.Count == 13 && rebased.Count == first.Count &&
                            rebased.Select((r,i) => Metrics.PatchKey(r.P) == Metrics.PatchKey(first[i].P) &&
                                r.Raw == first[i].Raw && r.Reference != first[i].Reference).All(x => x), "Ripunteggio delle stesse misure");
                        rep.NitRun = n;
                        rep.Complete("OK");
                        Assert(System.Net.WebUtility.HtmlDecode(File.ReadAllText(rep.FileName("report.html"))).Contains("115.00–130.00 nit"), "Intervallo nel report");
                    }
                    if (!keep) Assert(tv.LastRestoreVerification.FullCertified && Convert.ToInt32(fake.Store["backlight"]) == 13 &&
                        Convert.ToInt32(fake.Store["R-Gain"]) == 10, "AutoCal · backup originale " + mode);
                }
            }
        }
    }
}
