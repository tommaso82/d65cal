// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void CheckWb20PiecewiseLabJacobian() {
            // Verify analytical perceptual Jacobian D_00 * dLab/dXYZ matches finite-difference CIEDE2000
            // both in the linear LabF regime (10% IRE: Y/W ~ 0.0062 < 216/24389 = 0.008856) and cube-root regime (55% IRE).
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 118.0, Black = 0.01, OverrideSdrBlack = true };
            foreach (double ire in new[] { 10.0, 55.0 }) {
                Patch p = Patterns.Gray(cfg, ire);
                V refXyz = p.Target;
                if (ire == 10.0) Assert(refXyz.Y / cfg.EffectiveWhite < 216.0 / 24389.0, "WB20 · 10% IRE cade nel ramo lineare di LabF");
                else Assert(refXyz.Y / cfg.EffectiveWhite > 216.0 / 24389.0, "WB20 · 55% IRE cade nel ramo cubico di LabF");

                double[] T00 = JointWb20Math.PerceptualJacobianD65(refXyz, refXyz, cfg.EffectiveWhite);
                double eps = refXyz.Y * 1e-4;
                V[] dirs = { new V(eps, 0, 0), new V(0, eps, 0), new V(0, 0, eps), new V(eps, -0.7 * eps, 0.5 * eps) };
                foreach (var d in dirs) {
                    double exactDe00 = cfg.Delta(refXyz + d, refXyz);
                    double p0 = T00[0] * d.X + T00[1] * d.Y + T00[2] * d.Z;
                    double p1 = T00[3] * d.X + T00[4] * d.Y + T00[5] * d.Z;
                    double p2 = T00[6] * d.X + T00[7] * d.Y + T00[8] * d.Z;
                    double linDe00 = Math.Sqrt(p0 * p0 + p1 * p1 + p2 * p2);
                    double relErr = Math.Abs(linDe00 - exactDe00) / Math.Max(1e-9, exactDe00);
                    Assert(relErr < 0.015, "WB20 · Jacobiana percettiva ΔE00 esatta al " + ire + "% IRE (err=" + relErr + ")");
                }
            }
        }

        static void CheckWb20CombModelMultiplicativeAdditiveAndZeroBleed() {
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 118.0, Black = 0.012, OverrideSdrBlack = true };
            var baseXyz = new V[20];
            var noiseY = new double[20];
            for (int k = 0; k < 20; k++) {
                baseXyz[k] = Patterns.Gray(cfg, (k + 1) * 5.0).Target;
                noiseY[k] = 0.002 * baseXyz[k].Y;
            }

            int[] combKnots = { 4, 10, 16 }; // 25%, 55%, 85%
            int[,] combCh = { { 0, 1, 2 }, { 1, 2, 0 } };

            // 1) Multiplicative law (q = 0, bleed = 1/3, matching VirtualTv)
            {
                var samples = new List<Wb20CombSample>();
                for (int pass = 0; pass < 2; pass++) {
                    for (int mi = 0; mi < 3; mi++) {
                        int k = combKnots[mi];
                        int ch = combCh[pass, mi];
                        int step = k == 16 ? -4 : 4;
                        Func<int, double, V> simDelta = (idx, weight) => {
                            V rgb0 = cfg.Inverse.Apply(baseXyz[idx]);
                            double[] c = { rgb0.X, rgb0.Y, rgb0.Z };
                            c[ch] *= Math.Exp(0.007 * step * weight);
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2])) - baseXyz[idx];
                        };
                        V dMid = simDelta(k, 1.0);
                        V dLo = simDelta(k - 1, 1.0 / 3.0);
                        V dHi = simDelta(k + 1, 1.0 / 3.0);
                        samples.Add(new Wb20CombSample {
                            Pass = pass + 1, KnotIre = (k + 1) * 5, Channel = ch, Step = step,
                            CenterDX = dMid.X, CenterDY = dMid.Y, CenterDZ = dMid.Z, CenterNoiseDe = 0.03,
                            LowerDX = dLo.X, LowerDY = dLo.Y, LowerDZ = dLo.Z,
                            UpperDX = dHi.X, UpperDY = dHi.Y, UpperDZ = dHi.Z,
                            Resolved = true
                        });
                    }
                }
                var m0 = JointWb20Math.FitCombModel(cfg, baseXyz, noiseY, samples);
                Assert(Math.Abs(m0.ExponentQ) < 0.05, "WB20 Comb · esponente moltiplicativo q ~ 0 (" + m0.ExponentQ + ")");
                Assert(Math.Abs(m0.BleedToLower - (1.0 / 3.0)) < 0.025 && Math.Abs(m0.BleedToUpper - (1.0 / 3.0)) < 0.025,
                    "WB20 Comb · bleed simmetrico 1/3 recuperato (" + m0.BleedToLower + ", " + m0.BleedToUpper + ")");
            }

            // 2) Additive signal-code law (ds = c * du -> q ~ -1, symmetric bleed = 0.25)
            //    Verifies that factoring out Y_0(s)*phi(s) BEFORE signed projection prevents the +25%/-17% asymmetry trap!
            {
                var samples = new List<Wb20CombSample>();
                const double codeTick = 0.0018;
                const double trueBleed = 0.25;
                for (int pass = 0; pass < 2; pass++) {
                    for (int mi = 0; mi < 3; mi++) {
                        int k = combKnots[mi];
                        int ch = combCh[pass, mi];
                        int step = k == 16 ? -4 : 4;
                        Func<int, double, V> simAdd = (idx, weight) => {
                            double s = Patterns.Gray(cfg, (idx + 1) * 5.0).Codes.Map(cfg.Signal).Max;
                            double y0 = Science.BT1886(s, cfg.EffectiveWhite, cfg.EffectiveBlack);
                            double y1 = Science.BT1886(Science.Clamp(s + codeTick * step * weight, 0.0, 1.0), cfg.EffectiveWhite, cfg.EffectiveBlack);
                            double[] dRgb = { 0.0, 0.0, 0.0 };
                            dRgb[ch] = y1 - y0;
                            return cfg.RGB.Apply(new V(dRgb[0], dRgb[1], dRgb[2]));
                        };
                        V dMid = simAdd(k, 1.0);
                        V dLo = simAdd(k - 1, trueBleed);
                        V dHi = simAdd(k + 1, trueBleed);
                        samples.Add(new Wb20CombSample {
                            Pass = pass + 1, KnotIre = (k + 1) * 5, Channel = ch, Step = step,
                            CenterDX = dMid.X, CenterDY = dMid.Y, CenterDZ = dMid.Z, CenterNoiseDe = 0.03,
                            LowerDX = dLo.X, LowerDY = dLo.Y, LowerDZ = dLo.Z,
                            UpperDX = dHi.X, UpperDY = dHi.Y, UpperDZ = dHi.Z,
                            Resolved = true
                        });
                    }
                }
                var mAdd = JointWb20Math.FitCombModel(cfg, baseXyz, noiseY, samples);
                Assert(mAdd.ExponentQ < -0.85 && mAdd.ExponentQ > -1.15,
                    "WB20 Comb · esponente additivo in codice q ~ -1 (" + mAdd.ExponentQ + ")");
                Assert(Math.Abs(mAdd.BleedToLower - trueBleed) < 0.025 && Math.Abs(mAdd.BleedToUpper - trueBleed) < 0.025 &&
                    Math.Abs(mAdd.BleedToLower - mAdd.BleedToUpper) < 0.02,
                    "WB20 Comb · bleed additivo simmetrico senza distorsione s^q (" + mAdd.BleedToLower + ", " + mAdd.BleedToUpper + ")");
            }

            // 3) Zero-bleed LUT with orthogonal neighbor sensor noise -> signed projection avoids positive norm bias
            {
                var samples = new List<Wb20CombSample>();
                var rng = new Random(42);
                for (int pass = 0; pass < 2; pass++) {
                    for (int mi = 0; mi < 3; mi++) {
                        int k = combKnots[mi];
                        int ch = combCh[pass, mi];
                        int step = 4;
                        V rgb0 = cfg.Inverse.Apply(baseXyz[k]);
                        double[] c = { rgb0.X, rgb0.Y, rgb0.Z };
                        c[ch] *= Math.Exp(0.007 * step);
                        V dMid = cfg.RGB.Apply(new V(c[0], c[1], c[2])) - baseXyz[k];
                        // Zero-mean neighbor noise that would give > 0.05 under ||dLo||/||dMid|| norm ratio
                        double nLo = 0.003 * baseXyz[k - 1].Y * (pass == 0 ? 1.0 : -1.0);
                        double nHi = 0.003 * baseXyz[k + 1].Y * (pass == 0 ? -1.0 : 1.0);
                        samples.Add(new Wb20CombSample {
                            Pass = pass + 1, KnotIre = (k + 1) * 5, Channel = ch, Step = step,
                            CenterDX = dMid.X, CenterDY = dMid.Y, CenterDZ = dMid.Z, CenterNoiseDe = 0.04,
                            LowerDX = nLo, LowerDY = -nLo, LowerDZ = 0.5 * nLo,
                            UpperDX = -nHi, UpperDY = nHi, UpperDZ = -0.5 * nHi,
                            Resolved = true
                        });
                    }
                }
                var mZero = JointWb20Math.FitCombModel(cfg, baseXyz, noiseY, samples);
                Assert(mZero.BleedToLower < 0.015 && mZero.BleedToUpper < 0.015,
                    "WB20 Comb · proiezione con segno immune a bias positivo da rumore (" + mZero.BleedToLower + ", " + mZero.BleedToUpper + ")");
            }
        }

        static void CheckWb20ActiveSetAndNonZeroInitialSmoothing() {
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 118.0, Black = 0.012, OverrideSdrBlack = true };
            var target = new V[20];
            for (int k = 0; k < 20; k++) target[k] = Patterns.Gray(cfg, (k + 1) * 5.0).Target;

            var model = new Wb20CombModel {
                ExponentQ = 0.0, ToeOffset = JointWb20Math.ComputeToeOffset(cfg),
                BleedToLower = 0.33, BleedToUpper = 0.33
            };
            double[] r709 = Science.R709.Entries();
            for (int i = 0; i < 9; i++) model.P[i] = 0.007 * r709[i];

            var minB = Enumerable.Repeat(-50, 60).ToArray();
            var maxB = Enumerable.Repeat(50, 60).ToArray();
            var noise = Enumerable.Repeat(0.05, 20).ToArray();
            var measured = Enumerable.Range(0, 20).Select(k => k >= 1).ToArray(); // 10%..100% measured

            // Case A: Non-zero jagged sawtooth u0 on a display whose measured XYZ equals target -> RHS -lambda2*D2^T*D2*u0 smooths u0!
            var u0 = new int[60];
            var freeAll = Enumerable.Range(0, 20).Select(k => k >= 1 && k < 19).ToArray();
            for (int k = 1; k < 19; k++) u0[k * 3] = (k % 2 == 0) ? 3 : -3;

            double[] wA; V[] predA;
            int[] duA = JointWb20Math.SolveTikhonov(cfg, model, target, target, noise, measured, freeAll, u0, minB, maxB, 7, out wA, out predA);
            double roughBefore = 0.0, roughAfter = 0.0;
            for (int k = 2; k <= 17; k++) {
                double d2Before = u0[(k + 1) * 3] - 2 * u0[k * 3] + u0[(k - 1) * 3];
                int uPrev = u0[(k - 1) * 3] + duA[(k - 1) * 3];
                int uCur = u0[k * 3] + duA[k * 3];
                int uNext = u0[(k + 1) * 3] + duA[(k + 1) * 3];
                double d2After = uNext - 2 * uCur + uPrev;
                roughBefore += d2Before * d2Before;
                roughAfter += d2After * d2After;
            }
            Assert(roughAfter < roughBefore * 0.45 && duA[19 * 3] == 0,
                "WB20 Tikhonov · termine noto u0 != 0 abbatte il dente di sega preesistente (" + roughBefore + " -> " + roughAfter + ")");

            // Case B: Active-set boundary awareness: realistic ~2.6 dE00 Red excess at 45% (k=8), while 50%..95% (k=9..18) are forced locked at 0!
            // Solver with row 50% active must restrain du[45%] and keep locked neighbor 50% strictly cleaner than ignoring row 50%.
            var baseB = (V[])target.Clone();
            V rgb45 = cfg.Inverse.Apply(target[8]);
            baseB[8] = cfg.RGB.Apply(new V(rgb45.X * 1.032, rgb45.Y, rgb45.Z));
            var freeUpTo45 = new bool[20];
            for (int k = 1; k <= 8; k++) freeUpTo45[k] = true;

            double[] wWith50; V[] predWith50;
            int[] duWith50 = JointWb20Math.SolveTikhonov(cfg, model, baseB, target, noise, measured, freeUpTo45, new int[60], minB, maxB, 7, out wWith50, out predWith50);
            var measuredWithout50 = (bool[])measured.Clone();
            measuredWithout50[9] = false;
            double[] wNo50; V[] predNo50;
            int[] duNo50 = JointWb20Math.SolveTikhonov(cfg, model, baseB, target, noise, measuredWithout50, freeUpTo45, new int[60], minB, maxB, 7, out wNo50, out predNo50);

            double de50 = cfg.Delta(predWith50[9], target[9]);
            double de50NoRow = cfg.Delta(predNo50[9], target[9]);
            Assert(duWith50[9 * 3] == 0 && Math.Abs(duWith50[8 * 3]) <= Math.Abs(duNo50[8 * 3]) && de50 <= de50NoRow,
                "WB20 Active-Set · riga 50% bloccata frena l'overshoot di bleed dal 45%");
            Assert(de50 < 1.0, "WB20 Active-Set · il vicino bloccato 50% resta protetto (" + de50 + " ΔE00)");
        }

        static void CheckWb20White100StabilityWith95PctError() {
            // Point 6a: strong error localized at 95% IRE with neighbor bleed onto 100% IRE must NOT violate Stage-5 DeltaW gate!
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-w100-" + Guid.NewGuid().ToString("N"));
                var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, White = 120, Black = 0.012, OverrideSdrBlack = true, Limit = 80 };
                var fake = new FaultableMockQ90T();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_W100");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "WB20 Stabilità W100")) {
                    var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                        V rgb = cfg.Inverse.Apply(p.Target);
                        double[] c = { rgb.X, rgb.Y, rgb.Z };
                        // Inject localized highlight luminance/warmth error peaking around 92-95% IRE (zero at 100% before WB20)
                        double bump95 = Math.Max(0.0, 1.0 - Math.Abs(s - 0.94) / 0.055);
                        c[0] *= (1.0 + 0.065 * bump95);
                        c[1] *= (1.0 + 0.040 * bump95);
                        if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                            for (int j = 0; j < 20; j++) {
                                string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                int[] w = fake.Wb20[key];
                                double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5); // 1/3 bleed onto 100%!
                                if (hat > 0.0) {
                                    for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.006 * w[ch] * hat);
                                }
                            }
                        }
                        return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                    }};
                    var plan = new AutoCalPlan { Profile = CalProfile.Wb20, AdioWb20 = true, Result = CalResult.Keep };
                    var opts = plan.Build(cfg);
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                    Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                        "WB20 W100 · calibrazione accettata (" + (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");
                    Assert(fake.Wb20["100%"].All(v => v == 0), "WB20 W100 · nodo 100% bloccato a zero");
                    Assert(eng.LastDomainVerification != null && eng.LastDomainVerification.PassDeltaWhite &&
                        Math.Abs(eng.LastDomainVerification.Photometry.DeltaWhitePct) <= 4.5,
                        "WB20 W100 · riga 100% protegge ΔW dal bleed del 95% (ΔW=" +
                        eng.LastDomainVerification.Photometry.DeltaWhitePct.ToString("F2", CultureInfo.InvariantCulture) + "%)");
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20CascadeFallbackPreservesWb2() {
            // Point 6b: WB2 + WB20 where WB2 succeeds, WB20 runs, and Stage 5 inter-knot holdout rejects WB20 ->
            // engine must restore pre-WB20 (WB20PointMode == Off), archive "Candidata · WB20 scartato", and keep WB2!
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-cascade-" + Guid.NewGuid().ToString("N"));
                var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, White = 120, Black = 0.012, OverrideSdrBlack = true, Limit = 90 };
                var fake = new FaultableMockQ90T();
                var origWb20 = fake.Wb20.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.OrdinalIgnoreCase);
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_CASCADE");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "WB2 + WB20 Cascata")) {
                    var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                        int rGain = Convert.ToInt32(fake.Store["R-Gain"]) - 10; // initial 0 -> target -2 (R-Gain = 8)
                        V rgb = cfg.Inverse.Apply(p.Target);
                        double[] c = { rgb.X, rgb.Y, rgb.Z };
                        // Global WB2 red excess + midtone wave at 25..75%
                        c[0] *= (1.0 + 0.032 * (rGain + 2));
                        double wave = 0.035 * Math.Sin(s * Math.PI);
                        c[2] *= (1.0 + wave);

                        bool wb20On = Convert.ToString(fake.Store["WB20PointMode"]) == "On";
                        if (wb20On) {
                            for (int j = 0; j < 20; j++) {
                                string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                int[] w = fake.Wb20[key];
                                double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                if (hat > 0.0) {
                                    for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * w[ch] * hat);
                                }
                            }
                            // Inject nonlinear inter-knot LUT glitch strictly at out-of-sample 37.5% IRE so Stage 5 rejects WB20!
                            if (Math.Abs(p.Ire - 37.5) < 0.2) {
                                c[1] *= 0.72;
                            }
                        }
                        return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                    }};

                    var plan = new AutoCalPlan { Profile = CalProfile.Balance, AdioWb20 = true, Result = CalResult.Keep };
                    var opts = plan.Build(cfg);
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                    Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.PreWb20Restored && !eng.LastWb20.Accepted,
                        "WB20 Cascata · WB2 conservato e WB20 scartato in Stage 5");
                    Assert(Convert.ToString(fake.Store["WB20PointMode"]) == "Off" &&
                        Convert.ToInt32(fake.Store["R-Gain"]) == 8 &&
                        fake.Wb20.All(kv => kv.Value.SequenceEqual(origWb20[kv.Key])),
                        "WB20 Cascata · WB20PointMode ripristinato a Off, griglia WB20 originale intatta e R-Gain WB2 mantenuto a 8");

                    rep.Joint = eng.LastJoint;
                    rep.Wb20 = eng.LastWb20;
                    rep.DomainVerification = eng.LastDomainVerification;
                    rep.CandidateGate = eng.CandidateGate;
                    rep.Complete("WB2 mantenuto · WB20 non applicato");
                    string html = WebUtility.HtmlDecode(File.ReadAllText(rep.FileName("report.html")));
                    Assert(html.Contains("Candidata · WB20 scartato") && File.Exists(rep.FileName("adio-wb20.json")),
                        "WB20 Cascata · serie scartata archiviata nel report HTML e JSON salvato");
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20VirtualTvInterKnotAndMeter5PctPolicy() {
            // 1) MeterGuidance generalizable 5% policy (Spyder5 vs Spyder 2024) + graceful lock on DarkChromaUncertain at 5%
            Assert(!MeterGuidance.DefaultIncludeWb20Node5Pct("Datacolor Spyder5") &&
                   MeterGuidance.Wb20Node5PctWarning("Datacolor Spyder5") != null,
                "WB20 Sonde · Spyder5 disattiva 5% di default ed emette warning se forzato");
            Assert(MeterGuidance.DefaultIncludeWb20Node5Pct("Datacolor Spyder 2024") &&
                   MeterGuidance.Wb20Node5PctWarning("Datacolor Spyder 2024") == null &&
                   MeterGuidance.DefaultIncludeWb20Node5Pct("i1DisplayPro / Calibrite"),
                "WB20 Sonde · Spyder 2024 e sonde rapide abilitano il 5% senza warning forzati");

            // Verify inter-knot out-of-sample grays are strictly off 5% multiples in both Full and Limited range
            foreach (bool lim in new[] { false, true }) {
                var sc = new Setup { Hdr = false, RelativeSdr = true, Limited = lim, White = 120, OverrideSdrBlack = true };
                var inter = Patterns.Fit(sc, true, true).Where(p => p.Grey).ToList();
                Assert(inter.Count == 7 && inter.All(p => Math.Abs((p.Ire % 5.0)) > 1.5),
                    "WB20 Out-of-Sample · tutti i 7 grigi cadono fuori dai nodi 5% (Limited=" + lim + ")");
            }

            // Graceful non-fatal lock when 5% IRE is requested on Spyder5/2024 test but returns DarkChromaUncertain
            {
                var cfgDark = new Setup { Delay = 0, Meter = "Datacolor Spyder5", Multipoint = true, White = 118, Black = 0.012, OverrideSdrBlack = true, Limit = 80 };
                var tvDark = new VirtualTv(cfgDark) { Noise = 0.0003 };
                int rep5 = 0;
                var dark5Meter = new ScriptedMeter { Next = (p, seq) => {
                    V v = tvDark.Read(p, CancellationToken.None);
                    if (p.Ire <= 6.0) {
                        // < 0.5 nit with high chromatic Z-channel jitter (> 1.0 dE00 noise, stable Y) -> ReadingQuality.DarkChromaUncertain!
                        double jitter = ((++rep5 % 2) == 0 ? 0.38 : -0.38) * v.Z;
                        return new V(v.X, v.Y, Math.Max(0.01, v.Z + jitter));
                    }
                    return v;
                }};
                using (var repD = new Report(cfgDark, "WB20 Graceful 5Pct Lock")) {
                    var planD = new AutoCalPlan { Profile = CalProfile.Wb20, AdioWb20 = true, Wb20Include5Pct = true, Result = CalResult.Keep };
                    var optsD = planD.Build(cfgDark);
                    Assert(planD.Summary(cfgDark, optsD).Contains("Avviso Spyder4/5"), "WB20 Sonde · warning presente nell'anteprima piano");
                    var engD = new Engine { C = cfgDark, Meter = dark5Meter, Log = repD.Log, Record = repD.Record };
                    engD.Auto(tvDark, repD.FileName("backup.json"), optsD);
                    Assert(engD.Accepted && engD.LastWb20 != null && engD.LastWb20.Accepted &&
                        engD.LastWb20.Warnings.Any(w => w.Contains("5%")) &&
                        tvDark.Snapshot()[26] == 0 && tvDark.Snapshot()[27] == 0 && tvDark.Snapshot()[28] == 0,
                        "WB20 Sonde · 5% DarkChromaUncertain bloccato a 0 con warning portando a termine 10..95%");
                }
            }

            // 2) Full VirtualTv WB2 vs WB2 + WB20 comparison on noisy panel with midtone ripple + triangular bleed
            double wb2OnlyGrayRms;
            {
                var cfg1 = new Setup { Delay = 0, Meter = "SIM", Multipoint = true, White = 120, Black = 0.015, OverrideSdrBlack = true, Limit = 120 };
                var tv1 = new VirtualTv(cfg1) { Noise = 0.00035 };
                using (var rep1 = new Report(cfg1, "VirtualTv Solo WB2 Confronto InterNodo")) {
                    var opts1 = new AutoCalPlan { Profile = CalProfile.Balance, Result = CalResult.Keep }.Build(cfg1);
                    var eng1 = new Engine { C = cfg1, Meter = tv1, Log = rep1.Log, Record = rep1.Record };
                    eng1.Auto(tv1, rep1.FileName("backup.json"), opts1);
                    Assert(eng1.Accepted, "VirtualTv · Solo WB2 accettato");
                    var interPatches = Patterns.Fit(cfg1, true, true).Where(p => p.Grey).ToList();
                    var reads1 = eng1.Measure(interPatches, "CheckInter1");
                    wb2OnlyGrayRms = Math.Sqrt(reads1.Average(r => r.Delta * r.Delta));
                }
            }
            {
                var cfg2 = new Setup { Delay = 0, Meter = "SIM", Multipoint = false, White = 120, Black = 0.015, OverrideSdrBlack = true, Limit = 120 };
                var plan2 = new AutoCalPlan { Profile = CalProfile.Balance, AdioWb20 = true, Wb20Include5Pct = false, Result = CalResult.Keep };
                var opts2 = plan2.Build(cfg2);
                Assert(cfg2.Multipoint && opts2.UseJointWb2 && opts2.UseJointWb20, "WB20 Plan · Build abilita automaticamente Multipoint=true");
                var tv2 = new VirtualTv(cfg2) { Noise = 0.00035 };
                using (var rep2 = new Report(cfg2, "VirtualTv WB2 + WB20 Tikhonov")) {
                    var eng2 = new Engine { C = cfg2, Meter = tv2, Log = rep2.Log, Record = rep2.Record };
                    eng2.Auto(tv2, rep2.FileName("backup.json"), opts2);
                    Assert(eng2.Accepted && eng2.LastWb20 != null && eng2.LastWb20.Accepted,
                        "VirtualTv · WB2 + WB20 Tikhonov accettato (" + (eng2.LastWb20 == null ? "" : eng2.LastWb20.StopReason) + ")");
                    Assert(Math.Abs(eng2.LastWb20.ScalingExponentQ) < 0.15 &&
                        Math.Abs(eng2.LastWb20.BleedToLower - (1.0 / 3.0)) < 0.09 &&
                        Math.Abs(eng2.LastWb20.BleedToUpper - (1.0 / 3.0)) < 0.09,
                        "VirtualTv · Comb Probe identifica legge fisica e bleed tridiagonale sotto rumore");

                    double wb20InterGrayRms = eng2.LastDomainVerification.PostGrayRmsDe;
                    Assert(wb20InterGrayRms < wb2OnlyGrayRms * 0.80,
                        "VirtualTv · WB20 riduce l'errore inter-nodo x2.5% rispetto al solo WB2 (" +
                        wb2OnlyGrayRms.ToString("F3", CultureInfo.InvariantCulture) + " -> " +
                        wb20InterGrayRms.ToString("F3", CultureInfo.InvariantCulture) + " ΔE00)");

                    int[] snap = tv2.Snapshot();
                    var k19Sim = eng2.LastWb20.Knots[19];
                    Assert(snap[26] == 0 && snap[27] == 0 && snap[28] == 0,
                        "VirtualTv · nodo 5% (disattivato) intatto a zero");
                    Assert(snap[83] <= 0 && snap[84] <= 0 && snap[85] <= 0 &&
                           (!k19Sim.Free || k19Sim.PostDe < k19Sim.PreDe) &&
                           eng2.LastDomainVerification.PassDeltaWhite && eng2.LastDomainVerification.PassPureEotf,
                        "VirtualTv · nodo 100% strettamente passivo anti-clipping con miglioramento e guardie fotometriche OK");

                    rep2.Joint = eng2.LastJoint;
                    rep2.Wb20 = eng2.LastWb20;
                    rep2.DomainVerification = eng2.LastDomainVerification;
                    rep2.CandidateGate = eng2.CandidateGate;
                    rep2.Complete("Completata · accettata");
                    var dto = new JavaScriptSerializer().Deserialize<Wb20Run>(File.ReadAllText(rep2.FileName("adio-wb20.json")));
                    Assert(dto != null && dto.Accepted && dto.Knots.Count == 20 &&
                        File.ReadAllText(rep2.FileName("report.html")).Contains("WB20 (Tikhonov a banda)"),
                        "VirtualTv · adio-wb20.json e report.html validati");
                }
            }
        }

        static void CheckWb20Spyder5ShadowOnlyImprovementAccepted() {
            // Real Q90T + Spyder5 scenario: 25%..95% IRE are already at D65, ONLY 10%..15% IRE have residual blue toe excess!
            // Verifies that moved dark knots (10%, 15%) are included in verification so the shadow fix is confirmed and accepted!
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-shadow-only-" + Guid.NewGuid().ToString("N"));
                var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder5", White = 118, Black = 0.012, OverrideSdrBlack = true, Limit = 80 };
                var fake = new FaultableMockQ90T();
                fake.Wb20["10%"] = new[] { 0, 0, 0 };
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_SHADOW");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "WB20 Spyder5 Solo Ombre 10-15%")) {
                    var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                        V rgb = cfg.Inverse.Apply(p.Target);
                        double[] c = { rgb.X, rgb.Y, rgb.Z };
                        // Excess blue strictly in 8%..18% IRE (covering 10% and 15% knots, plus 12.5% inter-knot verification!)
                        double shadowToe = Math.Max(0.0, 1.0 - Math.Abs(s - 0.125) / 0.075);
                        c[2] *= (1.0 + 0.14 * shadowToe);
                        if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                            for (int j = 0; j < 20; j++) {
                                string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                int[] w = fake.Wb20[key];
                                double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                if (hat > 0.0) {
                                    for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * w[ch] * hat);
                                }
                            }
                        }
                        return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                    }};
                    var plan = new AutoCalPlan { Profile = CalProfile.Wb20, AdioWb20 = true, Wb20Include5Pct = false, Result = CalResult.Keep };
                    var opts = plan.Build(cfg);
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(ctrl, rep.FileName("backup.json"), opts);
                    Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                        "WB20 Spyder5 Ombre · correzione confinata a 10–15% IRE confermata e accettata (" +
                        (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");
                    Assert(fake.Wb20["10%"][2] < 0 || fake.Wb20["15%"][2] < 0,
                        "WB20 Spyder5 Ombre · ridotto eccesso di Blu sui nodi 10–15%");
                    Assert(fake.Wb20["60%"].All(v => v == 0) && fake.Wb20["75%"].All(v => v == 0) && fake.Wb20["90%"].All(v => v == 0),
                        "WB20 Spyder5 Ombre · nodi alti già a D65 lasciati in deadband a 0");
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20StandbyAndNode5PctRespect() {
            // Replicates real QE65Q90T + Spyder 2024 session (Black = 0.044 nit, 5% IRE ~ 0.20 nit):
            // 1) Verifies OnEnterTvIoStandby is invoked BEFORE every WB20 multi-write block (PrepareStage, CombProbe write/restore, Pass 1, Trim, RestorePreWb20).
            // 2) Verifies Wb20Include5Pct == false strictly locks node 5% (lockReasons[0] == "5% IRE disattivato", Delta == 0),
            //    while Wb20Include5Pct == true frees and corrects node 5% when valid.
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-standby-5pct-" + Guid.NewGuid().ToString("N"));
                foreach (bool include5 in new[] { false, true }) {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 147.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_STDBY_" + include5);
                    transport.SetWriteUnlocked(true);
                    int standbyCalls = 0;
                    int wb20WritesWithoutPriorStandby = 0;
                    bool standbyArmedForWriteBlock = false;
                    int wb20ModeWriteCount = 0;
                    fake.OnBeforeCall = (meth, p, isW) => {
                        if (isW && meth == "WB20PointModeControl" && p.ContainsKey("WB20PointMode") && Convert.ToString(p["WB20PointMode"]) == "On")
                            wb20ModeWriteCount++;
                        if (isW && (meth == "WB20P.RedControl" || meth == "WB20P.GreenControl" || meth == "WB20P.BlueControl")) {
                            if (!standbyArmedForWriteBlock) wb20WritesWithoutPriorStandby++;
                        }
                        return null;
                    };

                    using (var rep = new Report(cfg, "WB20 Standby e 5Pct " + include5)) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            // Any patch read represents a PaintPatch() re-arming the watchdog, resetting standby latch.
                            standbyArmedForWriteBlock = false;
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            // Strong error at 5%..25% + midtone ripple so both 5% (when enabled) and 20-80% need correction + trim.
                            double lowErr = Math.Max(0.0, 1.0 - s / 0.30);
                            c[0] *= (1.0 - 0.14 * lowErr);
                            c[2] *= (1.0 + 0.08 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.008 * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        }};
                        var plan = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = include5, SkipPreCalBackup = true, Result = CalResult.Keep };
                        var opts = plan.Build(cfg);
                        var eng = new Engine {
                            C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record,
                            OnEnterTvIoStandby = () => { standbyCalls++; standbyArmedForWriteBlock = true; }
                        };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                            "WB20 Standby/5% · accettato (include5=" + include5 + ", reason=" + (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");
                        Assert(wb20WritesWithoutPriorStandby == 0 && standbyCalls >= 7,
                            "WB20 Standby · OnEnterTvIoStandby chiamato prima di OGNI blocco scritture WB20 (calls=" + standbyCalls + ", unguarded=" + wb20WritesWithoutPriorStandby + ")");
                        Assert(wb20ModeWriteCount == 1,
                            "WB20 Ottimizzazione · WB20PointMode=On scritto UNA sola volta in tutta la sessione (scritto " + wb20ModeWriteCount + "x)");

                        var k5 = eng.LastWb20.Knots[0];
                        Assert(k5.Ire == 5, "WB20 Nodo 5% · diagnostica presente");
                        if (!include5) {
                            Assert(!k5.Free && !k5.Measured && k5.LockReason == "5% IRE disattivato" &&
                                k5.Delta.All(v => v == 0) && fake.Wb20["5%"].All(v => v == 0),
                                "WB20 Nodo 5% · bloccato rigidamente quando Wb20Include5Pct=false (lock='" + k5.LockReason + "')");
                        } else {
                            Assert(k5.Free && k5.Measured && fake.Wb20["5%"].Any(v => v != 0),
                                "WB20 Nodo 5% · libero e corretto quando Wb20Include5Pct=true su Spyder 2024");
                        }
                    }
                }

                // Also verify OnEnterTvIoStandby fires before RestorePreWb20 (in-stage WB20 rollback)
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 120, Black = 0.044, OverrideSdrBlack = true, Limit = 80 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_STDBY_RB");
                    transport.SetWriteUnlocked(true);
                    bool standbyArmed = false;
                    int unguardedWrites = 0;
                    fake.OnBeforeCall = (meth, p, isW) => {
                        if (isW && (meth == "WB20P.RedControl" || meth == "WB20P.GreenControl" || meth == "WB20P.BlueControl")) {
                            if (!standbyArmed) unguardedWrites++;
                        }
                        return null;
                    };
                    using (var rep = new Report(cfg, "WB20 Standby Rollback")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            standbyArmed = false;
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            c[2] *= (1.0 + 0.05 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.008 * w[ch] * hat);
                                    }
                                }
                                // Trigger in-stage white guard (>4.2%) after Pass 1 writes so RestorePreWb20 executes!
                                if (p.Ire >= 99.5 && fake.Wb20.Values.Any(arr => arr.Any(v => v != 0))) {
                                    return cfg.RGB.Apply(new V(c[0], c[1], c[2])) * 1.07;
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        }};
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine {
                            C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record,
                            OnEnterTvIoStandby = () => { standbyArmed = true; }
                        };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);
                        Assert(!eng.Accepted && eng.LastWb20 != null && eng.LastWb20.PreWb20Restored && unguardedWrites == 0 &&
                            Convert.ToString(fake.Store["WB20PointMode"]) == "Off",
                            "WB20 Standby Rollback · RestorePreWb20 protetto da OnEnterTvIoStandby e ripristinato a Off");
                    }
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20Knot100UnlockAndGuards() {
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-k100-" + Guid.NewGuid().ToString("N"));

                // 0) Pure chromatic error helper ignores uniform WB2 passive white attenuation (-8% on exact D65)
                {
                    var cfg0 = new Setup { Hdr = false, RelativeSdr = true, White = 147.0, Black = 0.044, OverrideSdrBlack = true };
                    V t100 = Patterns.Gray(cfg0, 100.0).Target;
                    double deAtten = JointWb20Math.ChromaDeAtWhite(cfg0, t100 * 0.92, t100);
                    Assert(deAtten < 1e-6, "WB20 Nodo 100% · ChromaDeAtWhite immune a pura attenuazione uniforme W (" + deAtten + ")");
                }

                // 1A) Cool/Blue excess at 100% (R=99.4%, G=100.2%, B=105.0%, dE ~ 1.85) + mild midtone ripple:
                //     Must unlock k=19, apply strictly passive <= 0 ticks, reduce 100% < 0.35 dE, keep |dW_100| <= 1.45% and PassPureEotf!
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_K100_BLUE");
                    transport.SetWriteUnlocked(true);
                    using (var rep = new Report(cfg, "WB20 Nodo 100% Eccesso Blu")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        Func<Patch, V> evalPanel = p => {
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            double hiRamp = Math.Max(0.0, (s - 0.90) / 0.10);
                            c[0] *= (1.0 - 0.006 * hiRamp);
                            c[1] *= (1.0 + 0.002 * hiRamp);
                            c[2] *= (1.0 + 0.050 * hiRamp + 0.025 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        };
                        var meter = new ScriptedMeter { Next = (p, seq) => evalPanel(p) };
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                            "WB20 Nodo 100% Blu · calibrazione accettata (" + (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");
                        var k19 = eng.LastWb20.Knots[19];
                        var k18 = eng.LastWb20.Knots[18];
                        Assert(k19.Ire == 100 && k19.Free && k19.PreDe > 1.2 && k19.PostDe < 0.35,
                            "WB20 Nodo 100% Blu · nodo 100% sbloccato e corretto (" +
                            k19.PreDe.ToString("F2", CultureInfo.InvariantCulture) + " -> " +
                            k19.PostDe.ToString("F2", CultureInfo.InvariantCulture) + " ΔE00)");
                        Assert(fake.Wb20["100%"].All(v => v <= 0) && fake.Wb20["100%"][2] < 0,
                            "WB20 Nodo 100% Blu · box strettamente passivo anti-clipping (<= 0)");
                        Assert(k18.PostDe < 0.50 && cfg.Delta(evalPanel(Patterns.Gray(cfg, 97.0)), Patterns.Gray(cfg, 97.0).Target) < 0.65,
                            "WB20 Nodo 100% Blu · 95% e 97% puliti senza scalini");
                        Assert(eng.LastDomainVerification != null && eng.LastDomainVerification.Passed &&
                            eng.LastDomainVerification.PassPureEotf &&
                            Math.Abs(eng.LastDomainVerification.Photometry.DeltaWhitePct) <= 1.45,
                            "WB20 Nodo 100% Blu · Stage 5 PassPureEotf & |ΔW| <= 1.45% (ΔW=" +
                            eng.LastDomainVerification.Photometry.DeltaWhitePct.ToString("F2", CultureInfo.InvariantCulture) + "%, dEOTF=" +
                            eng.LastDomainVerification.Photometry.DeltaPureEotfMeanAbsYPct.ToString("F2", CultureInfo.InvariantCulture) + " pp)");
                    }
                }

                // 1B) Real Samsung QE65Q90T 4ef5d 100% profile (R=97.9%, G=100.3%, B=103.2%, dE ~ 1.82):
                //     Passive box + |dY_100| <= 1.35% EOTF guard must neutralize B, trim G mildly, keep R=0, drop dE < 0.75, and pass Stage 5!
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_K100_Q90T");
                    transport.SetWriteUnlocked(true);
                    using (var rep = new Report(cfg, "WB20 Nodo 100% Q90T 4ef5d")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        Func<Patch, V> evalPanel = p => {
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            double hiRamp = Math.Max(0.0, (s - 0.92) / 0.08);
                            c[0] *= (1.0 - 0.021 * hiRamp);
                            c[1] *= (1.0 + 0.003 * hiRamp);
                            c[2] *= (1.0 + 0.032 * hiRamp + 0.024 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        };
                        var meter = new ScriptedMeter { Next = (p, seq) => evalPanel(p) };
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                            "WB20 Nodo 100% Q90T · calibrazione accettata (" + (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");
                        var k19 = eng.LastWb20.Knots[19];
                        var k18 = eng.LastWb20.Knots[18];
                        Assert(k19.Free && k19.PreDe > 1.4 && k19.PostDe < 0.75,
                            "WB20 Nodo 100% Q90T · errore 100% abbattuto sotto guardia EOTF (" +
                            k19.PreDe.ToString("F2", CultureInfo.InvariantCulture) + " -> " +
                            k19.PostDe.ToString("F2", CultureInfo.InvariantCulture) + " ΔE00)");
                        Assert(fake.Wb20["100%"][0] == 0 && fake.Wb20["100%"][1] <= 0 && fake.Wb20["100%"][2] < 0,
                            "WB20 Nodo 100% Q90T · R=0, G<=0, B<0 (zero clipping, solo attenuazione passiva)");
                        Assert(k18.PostDe < 0.55 && cfg.Delta(evalPanel(Patterns.Gray(cfg, 97.0)), Patterns.Gray(cfg, 97.0).Target) < 0.85,
                            "WB20 Nodo 100% Q90T · 95% e 97% non degradati");
                        Assert(eng.LastDomainVerification != null && eng.LastDomainVerification.Passed &&
                            eng.LastDomainVerification.PassPureEotf &&
                            Math.Abs(eng.LastDomainVerification.Photometry.DeltaWhitePct) <= 1.45,
                            "WB20 Nodo 100% Q90T · Stage 5 superato con PassPureEotf (ΔW=" +
                            eng.LastDomainVerification.Photometry.DeltaWhitePct.ToString("F2", CultureInfo.InvariantCulture) + "%, dEOTF=" +
                            eng.LastDomainVerification.Photometry.DeltaPureEotfMeanAbsYPct.ToString("F2", CultureInfo.InvariantCulture) + " pp)");
                    }
                }

                // 1C) 100% already in target (dE ~ 0.22 <= 0.45): must stay locked at [0, 0, 0]
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_K100_LOCK");
                    transport.SetWriteUnlocked(true);
                    using (var rep = new Report(cfg, "WB20 Nodo 100% In Target")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            c[2] *= (1.0 + 0.005 * s + 0.035 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        }};
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                            "WB20 Nodo 100% Bloccato · calibrazione accettata");
                        var k19 = eng.LastWb20.Knots[19];
                        Assert(!k19.Free && k19.LockReason == "Picco 100% già in target" &&
                            fake.Wb20["100%"].All(v => v == 0),
                            "WB20 Nodo 100% Bloccato · resta fermo a [0,0,0] quando già in target (reason='" + k19.LockReason + "')");
                    }
                }

                // 1D-i) Adversarial anomalous 100% (4.5x steeper gain at 100% causes |dW_100| > 1.45%):
                //       Isolated knot-19 rollback must restore ONLY 100% to [0,0,0] while 10-95% still succeeds!
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_K100_ADV_MIX");
                    transport.SetWriteUnlocked(true);
                    using (var rep = new Report(cfg, "WB20 Nodo 100% Avversariale Isolato")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            double hiRamp = Math.Max(0.0, (s - 0.94) / 0.06);
                            c[1] *= (1.0 + 0.015 * hiRamp);
                            c[2] *= (1.0 + 0.048 * hiRamp + 0.045 * Math.Sin(s * Math.PI));
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        // Anomalous 5x luminance/gain multiplier ONLY on knot 19 (unobservable at 25/55/85% CombProbe!)
                                        double gainPerTick = (j == 19) ? 0.035 : 0.007;
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(gainPerTick * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        }};
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                            "WB20 Nodo 100% Avversariale · 10-95% salvati e accettati nonostante 100% anomalo");
                        var k19 = eng.LastWb20.Knots[19];
                        Assert(!k19.Free && k19.LockReason.Contains("ripristinato") &&
                            eng.LastWb20.Warnings.Any(w => w.Contains("100%")) &&
                            fake.Wb20["100%"].All(v => v == 0),
                            "WB20 Nodo 100% Avversariale · rollback isolato del solo nodo 100% con warning esplicito");
                        Assert(eng.LastDomainVerification != null && eng.LastDomainVerification.Passed &&
                            Math.Abs(eng.LastDomainVerification.Photometry.DeltaWhitePct) <= 1.5,
                            "WB20 Nodo 100% Avversariale · W100 finale protetto dopo ripristino isolato");
                    }
                }

                // 1D-ii) Sole-knot adversarial 100% (5-95% already perfect, only 100% anomalous -> clean full PreWb20Restored)
                {
                    var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                    var fake = new FaultableMockQ90T();
                    var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_K100_ADV_SOLE");
                    transport.SetWriteUnlocked(true);
                    using (var rep = new Report(cfg, "WB20 Nodo 100% Avversariale Solo Picco")) {
                        var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                        var meter = new ScriptedMeter { Next = (p, seq) => {
                            double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                            V rgb = cfg.Inverse.Apply(p.Target);
                            double[] c = { rgb.X, rgb.Y, rgb.Z };
                            if (s > 0.985) {
                                c[1] *= 1.015;
                                c[2] *= 1.050;
                            }
                            if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                                for (int j = 0; j < 20; j++) {
                                    string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                    int[] w = fake.Wb20[key];
                                    double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                    if (hat > 0.0) {
                                        double gainPerTick = (j == 19) ? 0.035 : 0.007;
                                        for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(gainPerTick * w[ch] * hat);
                                    }
                                }
                            }
                            return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                        }};
                        var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                        var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                        eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                        Assert(!eng.Accepted && eng.LastWb20 != null && !eng.LastWb20.Accepted &&
                            eng.LastWb20.PreWb20Restored &&
                            Convert.ToString(fake.Store["WB20PointMode"]) == "Off" &&
                            fake.Wb20["100%"].All(v => v == 0),
                            "WB20 Nodo 100% Avversariale Solo Picco · rollback pulito a stato pre-WB20 Off");
                    }
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20SecondPassDeadband() {
            // Replicates real 2nd-pass WB20 session (4ef5d -> efe21) on an already-calibrated non-zero smooth WB20 grid:
            // - Knots 45%, 75%, 95% have non-zero initial registers and dE <= 0.22 -> must lock in "Deadband (già calibrato)"
            //   and remain completely untouched (zero regression!).
            // - Knots 35% and 40% (and inter-knot 37.5%) have residual ~0.70 dE -> must stay free and improve cleanly.
            // - A jagged sawtooth non-zero section would NOT lock (|D2| > 4), verified separately via non-zero curvature check.
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-pass2-db-" + Guid.NewGuid().ToString("N"));
                var cfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                var fake = new FaultableMockQ90T();
                fake.Store["WB20PointMode"] = "On";
                // Smooth pre-calibrated non-zero curve (|D2| <= 1 everywhere)
                int[][] initGrid = new int[20][];
                for (int j = 0; j < 20; j++) {
                    int r = (j >= 1 && j <= 18) ? 2 : 0;
                    int g = (j >= 1 && j <= 18) ? -1 : 0;
                    int b = (j >= 1 && j <= 18) ? -3 : 0;
                    initGrid[j] = new[] { r, g, b };
                    fake.Wb20[((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%"] = (int[])initGrid[j].Clone();
                }

                var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_PASS2_DB");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "WB20 Secondo Giro Deadband")) {
                    var ctrl = new SamsungTvControls(transport, cfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (p, seq) => {
                        double s = Science.Clamp(p.Codes.Map(cfg.Signal).Max, 0.0, 1.0);
                        V rgb = cfg.Inverse.Apply(p.Target);
                        double[] c = { rgb.X, rgb.Y, rgb.Z };
                        // Residual localized around 35%..40% IRE (s ~ 0.375) -> ~0.72 dE at 35%/37.5%/40%,
                        // while 45% (0.18), 75% (0.12), 95% (0.14), 100% (0.12) are already well inside target.
                        double bump37 = Math.Max(0.0, 1.0 - Math.Abs(s - 0.375) / 0.055);
                        c[0] *= (1.0 - 0.008 * bump37);
                        c[2] *= (1.0 + 0.024 * bump37 + 0.0035 * Math.Sin(s * Math.PI * 3.0));
                        // Apply ONLY delta from initGrid (initGrid represents the already-calibrated baseline state)
                        if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                            for (int j = 0; j < 20; j++) {
                                string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                int[] w = fake.Wb20[key];
                                double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                if (hat > 0.0) {
                                    for (int ch = 0; ch < 3; ch++) c[ch] *= Math.Exp(0.007 * (w[ch] - initGrid[j][ch]) * hat);
                                }
                            }
                        }
                        return cfg.RGB.Apply(new V(c[0], c[1], c[2]));
                    }};

                    var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(cfg);
                    var eng = new Engine { C = cfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                    Assert(eng.Accepted && eng.LastWb20 != null && eng.LastWb20.Accepted,
                        "WB20 2° Giro Deadband · secondo passaggio accettato (" + (eng.LastWb20 == null ? "" : eng.LastWb20.StopReason) + ")");

                    foreach (int knotIdx in new[] { 8, 14, 18 }) { // 45%, 75%, 95%
                        var kd = eng.LastWb20.Knots[knotIdx];
                        string key = ((knotIdx + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                        Assert(!kd.Free && kd.LockReason == "Deadband (già calibrato)" &&
                            kd.Delta.All(d => d == 0) && fake.Wb20[key].SequenceEqual(initGrid[knotIdx]),
                            "WB20 2° Giro Deadband · nodo " + key + " già ottimo bloccato senza spostamenti (lock='" + kd.LockReason + "')");
                        Assert(kd.PostDe <= 0.30,
                            "WB20 2° Giro Deadband · nodo " + key + " nessuna regressione (" + kd.PostDe.ToString("F2", CultureInfo.InvariantCulture) + " ΔE00)");
                    }

                    var k35 = eng.LastWb20.Knots[6];
                    var k40 = eng.LastWb20.Knots[7];
                    Assert(k35.Free && k40.Free && k35.PostDe < k35.PreDe && k40.PostDe < k40.PreDe &&
                        k35.PostDe < 0.40 && k40.PostDe < 0.40,
                        "WB20 2° Giro Deadband · 35% e 40% migliorati (" +
                        k35.PreDe.ToString("F2", CultureInfo.InvariantCulture) + "->" + k35.PostDe.ToString("F2", CultureInfo.InvariantCulture) + ", " +
                        k40.PreDe.ToString("F2", CultureInfo.InvariantCulture) + "->" + k40.PostDe.ToString("F2", CultureInfo.InvariantCulture) + ")");
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void CheckWb20BleedWhiteGuardWhenKnot19Locked() {
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 120.0, Black = 0.012, OverrideSdrBlack = true };
            var target = new V[20];
            for (int k = 0; k < 20; k++) target[k] = Patterns.Gray(cfg, (k + 1) * 5.0).Target;
            var baseXyz = (V[])target.Clone();
            // Strong luminance excess at 95% (k=18) would drive du[18] negative and bleed onto locked 100% (k=19)
            baseXyz[18] = target[18] * 1.12;
            var model = new Wb20CombModel {
                ExponentQ = 0.0, ToeOffset = JointWb20Math.ComputeToeOffset(cfg),
                BleedToLower = 0.35, BleedToUpper = 0.35
            };
            double[] r709 = Science.R709.Entries();
            for (int i = 0; i < 9; i++) model.P[i] = 0.010 * r709[i];
            var measured = Enumerable.Range(0, 20).Select(k => k >= 1).ToArray();
            var freeKnot = new bool[20];
            freeKnot[18] = true; // 100% (k=19) strictly LOCKED!
            var minB = Enumerable.Repeat(-50, 60).ToArray();
            var maxB = Enumerable.Repeat(50, 60).ToArray();
            var noise = Enumerable.Repeat(0.05, 20).ToArray();

            double[] wiener;
            V[] pred;
            int[] du = JointWb20Math.SolveTikhonov(cfg, model, baseXyz, target, noise, measured, freeKnot,
                new int[60], minB, maxB, 7, out wiener, out pred, target[19].Y, 1.35, -9.6);
            double predW100Pct = 100.0 * (pred[19].Y / target[19].Y - 1.0);
            Assert(du[57] == 0 && du[58] == 0 && du[59] == 0,
                "WB20 BleedGuard · nodo 100% resta bloccato a [0,0,0]");
            Assert(Math.Abs(predW100Pct) <= 1.35 + 1e-6,
                "WB20 BleedGuard · bleed dal 95% non oltrepassa guardia predittiva ±1.35% su W100 (ottenuto " +
                predW100Pct.ToString("F3", CultureInfo.InvariantCulture) + "%)");
        }

        static void CheckWb20UnresolvableChannelFrozen() {
            // 1) Unit check on FitCombModel + SolveTikhonov: 2 R + 2 G resolved, 0 B resolved (ResolvedCount == 4 >= 3)
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 120.0, Black = 0.012, OverrideSdrBlack = true };
            var target = new V[20];
            var noiseY = new double[20];
            for (int k = 0; k < 20; k++) {
                target[k] = Patterns.Gray(cfg, (k + 1) * 5.0).Target;
                noiseY[k] = 0.002 * target[k].Y;
            }
            int[] combKnots = { 4, 10, 16 };
            int[,] combCh = { { 0, 1, 2 }, { 1, 2, 0 } };
            var samples = new List<Wb20CombSample>();
            for (int pass = 0; pass < 2; pass++) {
                for (int mi = 0; mi < 3; mi++) {
                    int k = combKnots[mi];
                    int ch = combCh[pass, mi];
                    int step = k == 16 ? -4 : 4;
                    bool resolved = ch != 2;
                    V dMid = new V(0, 0, 0);
                    if (resolved) {
                        V rgb0 = cfg.Inverse.Apply(target[k]);
                        double[] c = { rgb0.X, rgb0.Y, rgb0.Z };
                        c[ch] *= Math.Exp(0.007 * step);
                        dMid = cfg.RGB.Apply(new V(c[0], c[1], c[2])) - target[k];
                    }
                    samples.Add(new Wb20CombSample {
                        Pass = pass + 1, KnotIre = (k + 1) * 5, Channel = ch, Step = step,
                        CenterDX = dMid.X, CenterDY = dMid.Y, CenterDZ = dMid.Z, CenterNoiseDe = 0.03,
                        Resolved = resolved
                    });
                }
            }
            var model = JointWb20Math.FitCombModel(cfg, target, noiseY, samples);
            Assert(model.ResolvedCount == 4 && model.ChannelResolved[0] && model.ChannelResolved[1] && !model.ChannelResolved[2],
                "WB20 Identificabilità · ChannelResolved rileva canale B non risolvibile");
            Assert(model.P[2] == 0.0 && model.P[5] == 0.0 && model.P[8] == 0.0,
                "WB20 Identificabilità · colonna B di P azzerata (nessun fallback sintetico)");

            var baseErr = (V[])target.Clone();
            var u0 = new int[60];
            for (int k = 1; k < 19; k++) {
                V rgb = cfg.Inverse.Apply(target[k]);
                baseErr[k] = cfg.RGB.Apply(new V(rgb.X, rgb.Y, rgb.Z * 1.06));
                u0[k * 3 + 2] = (k % 2 == 0) ? 3 : -3;
            }
            var measured = Enumerable.Range(0, 20).Select(k => k >= 1).ToArray();
            var freeAll = Enumerable.Range(0, 20).Select(k => k >= 1 && k < 19).ToArray();
            var minB = Enumerable.Repeat(-50, 60).ToArray();
            var maxB = Enumerable.Repeat(50, 60).ToArray();
            var noise = Enumerable.Repeat(0.05, 20).ToArray();
            double[] w; V[] p;
            int[] du = JointWb20Math.SolveTikhonov(cfg, model, baseErr, target, noise, measured, freeAll, u0, minB, maxB, 7, out w, out p);
            bool bFrozen = Enumerable.Range(0, 20).All(k => du[k * 3 + 2] == 0);
            Assert(bFrozen, "WB20 Identificabilità · SolveTikhonov congela canale B anche con errore e u0 a dente di sega");

            // 2) End-to-end Engine.Auto with dead WB20 Blue channel: R and G active, B strictly untouched with warning
            string saved = Report.Archive;
            try {
                Report.Archive = Path.Combine("verifiche", "wb20-deadb-" + Guid.NewGuid().ToString("N"));
                var eCfg = new Setup { Delay = 0, Hardware = true, Multipoint = true, Meter = "Datacolor Spyder 2024", White = 135.0, Black = 0.044, OverrideSdrBlack = true, Limit = 90 };
                var fake = new FaultableMockQ90T();
                int[] initB = Enumerable.Range(0, 20).Select(j => fake.Wb20[((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%"][2]).ToArray();
                var transport = new SamsungClient(fake.Handle, "tok", "CERT_WB20_DEADB");
                transport.SetWriteUnlocked(true);
                using (var rep = new Report(eCfg, "WB20 Canale B Non Risolvibile")) {
                    var ctrl = new SamsungTvControls(transport, eCfg, CancellationToken.None);
                    var meter = new ScriptedMeter { Next = (patch, seq) => {
                        double s = Science.Clamp(patch.Codes.Map(eCfg.Signal).Max, 0.0, 1.0);
                        V rgb = eCfg.Inverse.Apply(patch.Target);
                        double[] c = { rgb.X, rgb.Y, rgb.Z };
                        double bump = Math.Sin(s * Math.PI);
                        c[0] *= (1.0 + 0.030 * bump);
                        c[1] *= (1.0 - 0.015 * bump);
                        if (Convert.ToString(fake.Store["WB20PointMode"]) == "On") {
                            for (int j = 0; j < 20; j++) {
                                string key = ((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                                int[] wNode = fake.Wb20[key];
                                double hat = Math.Max(0.0, 1.0 - Math.Abs(s * 20.0 - j - 1.0) / 1.5);
                                if (hat > 0.0) {
                                    c[0] *= Math.Exp(0.007 * wNode[0] * hat);
                                    c[1] *= Math.Exp(0.007 * wNode[1] * hat);
                                    // B channel (ch=2) completely unresponsive!
                                }
                            }
                        }
                        return eCfg.RGB.Apply(new V(c[0], c[1], c[2]));
                    }};
                    var opts = new AutoCalPlan { Profile = CalProfile.OnlyWb20, Wb20Include5Pct = false, SkipPreCalBackup = true, Result = CalResult.Keep }.Build(eCfg);
                    var eng = new Engine { C = eCfg, Meter = meter, Log = rep.Log, Record = rep.Record };
                    eng.Auto(ctrl, rep.FileName("backup.json"), opts);

                    Assert(eng.LastWb20 != null && eng.LastWb20.Warnings.Any(x => x.Contains("Canale WB20 B non risolvibile")),
                        "WB20 Canale B Sordo · warning esplicito emesso");
                    bool allBFrozen = Enumerable.Range(0, 20).All(j => fake.Wb20[((j + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%"][2] == initB[j]);
                    Assert(allBFrozen, "WB20 Canale B Sordo · tutti i 20 registri B lasciati intatti al valore iniziale");
                }
            } finally {
                Report.Archive = saved;
            }
        }

        static void Wb20Tests() {
            CheckWb20PiecewiseLabJacobian();
            CheckWb20CombModelMultiplicativeAdditiveAndZeroBleed();
            CheckWb20ActiveSetAndNonZeroInitialSmoothing();
            CheckWb20White100StabilityWith95PctError();
            CheckWb20BleedWhiteGuardWhenKnot19Locked();
            CheckWb20UnresolvableChannelFrozen();
            CheckWb20CascadeFallbackPreservesWb2();
            CheckWb20Spyder5ShadowOnlyImprovementAccepted();
            CheckWb20StandbyAndNode5PctRespect();
            CheckWb20Knot100UnlockAndGuards();
            CheckWb20SecondPassDeadband();
            CheckWb20VirtualTvInterKnotAndMeter5PctPolicy();
        }
    }
}
