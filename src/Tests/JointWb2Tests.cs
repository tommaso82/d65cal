// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    public partial class Tests {
        static void FixedLightTests() {
            foreach (string mode in new[] { "apply", "dry", "holdout", "lost" }) {
                var c = new Setup { Delay = 0, Hardware = true };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_JOINT");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(c, "Controllore fittizio " + mode)) {
                    var ctrl = new SamsungTvControls(transport, c, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        int red = Convert.ToInt32(fake.Store["R-Gain"]) - 10;
                        int light = Convert.ToInt32(fake.Store["backlight"]) - 13;
                        if (mode == "holdout" && red == -2 && p.Ire == 74) return p.Target * 0.75;
                        return p.Target * (1 + 0.003 * red + 0.03 * light) + new V((red+2)*0.03*p.Target.Y, 0, 0);
                    }};
                    bool injected = false;
                    fake.OnAfterApply = (method, param, write) => {
                        if (write && Convert.ToInt32(fake.Store["backlight"]) != 13)
                            throw new InvalidOperationException("Retroilluminazione modificata durante WB2");
                        if (write && mode == "lost" && !injected && Convert.ToInt32(fake.Store["R-Gain"]) == 8 &&
                            Convert.ToInt32(fake.Store["backlight"]) == 13) {
                            injected = true; throw new IOException("Risposta assente dopo scrittura congiunta");
                        }
                    };
                    var opts = new AutoCalPlan().Build(c);
                    opts.DryRun = mode == "dry";
                    var engine = new Engine { C = c, Meter = meter, Log = rep.Log, Record = rep.Record };
                    Action run = () => engine.Auto(ctrl, rep.FileName("backup.json"), opts);
                    if (mode == "lost") {
                        Throws<IOException>(run);
                        Assert(injected, "WB2 · perdita risposta");
                    } else {
                        run();
                        Assert(engine.LastJoint.Earlier.First().Selected, "WB2 · correzione iniziale");
                        if (mode == "holdout") Assert(!engine.CandidateGate.Passed, "WB2 · veto serie indipendente");
                    }
                    bool keep = mode == "apply";
                    Assert(engine.Accepted == keep && Convert.ToInt32(fake.Store["backlight"]) == 13
                        && Convert.ToInt32(fake.Store["R-Gain"]) == (keep ? 8 : 10), "WB2 · esito hardware simulato " + mode);
                    if (!keep) Assert(ctrl.LastRestoreVerification.FullCertified, "WB2 · certificazione " + mode);
                }
            }
        }
    }
}
