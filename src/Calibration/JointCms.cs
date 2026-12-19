// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace D65Cal {
    public sealed class CmsAxisFit {
        public int Pass, Axis;
        public string Name, Decision;
        public int[] Center, Delta;
        public int BaseId, CandidateId;
        public int[] ProbeIds = new int[6], Steps = new int[6];
        public V[] Slopes = new V[3];
        public double Before;
        public double? Predicted, Measured, PredictionError;
        public bool Selected;
    }

    public sealed class CmsRun {
        public List<CmsAxisFit> Fits = new List<CmsAxisFit>();
        public List<string> Decisions = new List<string>();
        public List<string> Verification = new List<string>();
        public int Passes, Trials, SelectedPass;
        public int[] Wb, Initial, Selected;
        public double[] InitialErrors, SelectedErrors, AnchorErrors;
        public bool Accepted, Restored;
    }

    // One local XYZ Jacobian per colour. Exhaust the small integer box instead of
    // inverting a potentially singular matrix, including one-sided controls at a stop.
    internal static class JointCms {
        internal const int SweepBudget = 6 * (6 + 1);
        internal const int MinimumTrials = SweepBudget + 30;
        internal const string BudgetMessage = "WB2 + CMS ADIO v2 richiede almeno 72 prove in Targets.";
        internal const double Target = 1.0;
        internal static int[] Predict(Setup c, V origin, V target, V[] slopes,
            int[] lo, int[] hi, out double error) {
            var best = new int[3];
            error = c.Delta(origin, target);
            double bestCost = error;
            for (int r = lo[0]; r <= hi[0]; r++)
                for (int g = lo[1]; g <= hi[1]; g++)
                    for (int b = lo[2]; b <= hi[2]; b++) {
                        V xyz = origin + slopes[0] * r + slopes[1] * g + slopes[2] * b;
                        if (!Reading.ValidXYZ(xyz) || xyz.Y <= 0) continue;
                        double de = c.Delta(xyz, target);
                        double cost = de + 0.005 * (r*r + g*g + b*b);
                        if (!(cost < bestCost)) continue;
                        bestCost = cost;
                        error = de;
                        best[0] = r; best[1] = g; best[2] = b;
                    }
            return best;
        }
    }

    public partial class Engine {
        public CmsRun LastCms { get; private set; }

        void CmsNote(string text) {
            LastCms.Decisions.Add(text);
            if (Log != null) Log("ADIO v2 · CMS · " + text);
            if (Explain != null) Explain(text);
        }

        void CmsReady(Transaction tx) {
            Stop.ThrowIfCancellationRequested();
            CheckNitTime();
            VerifySignalBetweenStages("CMS ADIO v2");
            AssertLutClean("CMS ADIO v2");
            tx.VerifyCurrent();
        }

        void CmsWrite(Transaction tx, int[] state, int index, int value) {
            if (state[index] == value) return;
            CmsReady(tx);
            tx.Set(index, value);
            state[index] = value;
        }

        List<Reading> CmsRead(Transaction tx, List<Patch> patches, string phase) {
            CmsReady(tx);
            List<Reading> rows;
            Score(patches, "CMS " + phase, out rows);
            if (rows.Any(r => !(r.XYZ.Y > 0) || !Reading.ValidXYZ(r.XYZ)))
                throw new InvalidDataException("CMS · misura XYZ non valida");
            tx.VerifyCurrent();
            return rows;
        }

        void CmsAxis(IControls tv, Transaction tx, int[] state, Patch patch, int pass, int stage, int stages) {
            int index = 8 + 3 * patch.Color;
            var one = new List<Patch> { patch };
            var center = CmsRead(tx, one, "base " + pass)[0];
            var fit = new CmsAxisFit { Name = Patterns.Six[patch.Color], Axis = patch.Color,
                Pass = pass, Center = state.Skip(index).Take(3).ToArray(), BaseId = center.Id, Before = center.Delta };
            LastCms.Fits.Add(fit);
            EmitProgress("CMS ADIO v2", fit.Name + " · passaggio " + pass, stage, stages, center.Delta, "ΔE00");
            if (center.Delta <= JointCms.Target) { fit.Decision = "Entro obiettivo"; return; }

            int step = pass == 1 ? 2 : 1;
            var lo = new int[3];
            var hi = new int[3];
            for (int i = 0; i < 3; i++) {
                int k = index + i, v = fit.Center[i];
                lo[i] = Math.Max(-step, tv.MinBound(k) - v);
                hi[i] = Math.Min(step, tv.MaxBound(k) - v);
                if (lo[i] == hi[i]) continue;
                Reading[] samples = { center, center };
                for (int side = 0; side < 2; side++) {
                    int d = side == 0 ? lo[i] : hi[i];
                    int slot = 2*i + side;
                    fit.Steps[slot] = d;
                    if (d != 0) {
                        CmsWrite(tx, state, k, v + d);
                        Trials++; LastCms.Trials++;
                        samples[side] = CmsRead(tx, one, "mappa " + fit.Name + " " + "RGB"[i] + " " + d)[0];
                        CmsWrite(tx, state, k, v);
                    }
                    fit.ProbeIds[slot] = samples[side].Id;
                }
                double signal = C.Delta(samples[1].XYZ, samples[0].XYZ);
                if (signal <= Math.Max(0.03, Math.Max(samples[0].Noise, samples[1].Noise))) {
                    lo[i] = hi[i] = 0;
                    continue;
                }
                fit.Slopes[i] = (samples[1].XYZ - samples[0].XYZ) * (1.0 / (hi[i] - lo[i]));
            }

            double predicted;
            fit.Delta = JointCms.Predict(C, center.XYZ, patch.Target, fit.Slopes, lo, hi, out predicted);
            fit.Predicted = predicted;
            if (predicted + Math.Max(0.05, center.Noise) >= center.Delta) {
                fit.Decision = "Guadagno previsto insufficiente";
                return;
            }
            V expected = center.XYZ;
            for (int i = 0; i < 3; i++) {
                CmsWrite(tx, state, index + i, fit.Center[i] + fit.Delta[i]);
                expected += fit.Slopes[i] * fit.Delta[i];
            }
            Trials++; LastCms.Trials++;
            var candidate = CmsRead(tx, one, "prova " + fit.Name)[0];
            fit.CandidateId = candidate.Id;
            fit.Measured = candidate.Delta;
            fit.PredictionError = C.Delta(candidate.XYZ, expected);
            fit.Selected = candidate.Delta + Math.Max(0.05, Math.Max(center.Noise, candidate.Noise)) < center.Delta;
            fit.Decision = fit.Selected ? "Miglioramento locale" : "Prova respinta";
            if (!fit.Selected)
                for (int i = 0; i < 3; i++) CmsWrite(tx, state, index + i, fit.Center[i]);
        }

        static double CmsRms(List<Reading> rows) {
            return Math.Sqrt(rows.Average(r => r.Delta * r.Delta));
        }

        // A CMS mode switch may itself change the neutral axis. Never use a map
        // learned before a change of WB or backlight to chase that change.
        static bool CmsNeutral(List<Reading> start, List<Reading> now) {
            for (int i = 0; i < start.Count; i++) {
                if ((now[i].UV - start[i].UV).Norm * 1000 > 0.75 ||
                    Math.Abs(now[i].XYZ.Y / start[i].XYZ.Y - 1) > 0.015) return false;
            }
            return true;
        }

        void RunJointCms(IControls tv, Transaction tx, int[] state, int stage, int stages) {
            var run = LastCms = new CmsRun { Wb = state.Take(6).ToArray() };
            var grays = new[] {30,80,100}.Select(l => Patterns.Gray(C, l)).ToList();
            var colors = Enumerable.Range(0,6).Select(i => Patterns.Colour75(C, i, 0.75)).ToList();
            var neutral = CmsRead(tx, grays, "WB2 fissato");
            run.AnchorErrors = neutral.Select(r => r.Delta).ToArray();
            var limits = C.ActiveGoal ?? new NitGoal();
            if (neutral.Take(2).Average(r => r.Delta) > limits.WarnMeanDe ||
                neutral.Take(2).Max(r => r.Delta) > limits.WarnMaxDe ||
                (C.ActiveGoal != null && limits.Distance(neutral[2].XYZ.Y) > limits.Warning)) {
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "WB2 oltre la fascia di avviso · ΔE00 30% {0:F2}, 80% {1:F2}, bianco {2:F2} nit.",
                    neutral[0].Delta, neutral[1].Delta, neutral[2].XYZ.Y));
                throw new InvalidOperationException("WB2 fuori tolleranza. CMS non avviato, ripristino del backup.");
            }
            CmsReady(tx);
            tx.PrepareStage(false, true);
            state = tv.Snapshot();
            if (!state.Take(6).SequenceEqual(run.Wb) || !CmsNeutral(neutral, CmsRead(tx, grays, "attivazione")))
                throw new InvalidOperationException("Attivazione CMS altera il WB2. Ripristino del backup.");
            run.Initial = run.Selected = state.Skip(8).Take(18).ToArray();
            var best = CmsRead(tx, colors, "iniziale");
            run.InitialErrors = run.SelectedErrors = best.Select(r => r.Delta).ToArray();
            for (int pass = 1; pass <= 2; pass++) {
                if (best.All(r => r.Delta <= JointCms.Target)) {
                    CmsNote("Sei colori entro obiettivo sulla griglia di lavoro.");
                    break;
                }
                if (C.Limit - Trials < JointCms.SweepBudget) {
                    if (pass == 1) throw new InvalidOperationException("Prove insufficienti per il CMS ADIO v2.");
                    CmsNote("Prove insufficienti per un altro passaggio completo.");
                    break;
                }
                run.Passes = pass;
                foreach (var color in colors) CmsAxis(tv, tx, state, color, pass, stage, stages);
                // Recheck all six, including those optimized earlier in this pass.
                var rows = CmsRead(tx, colors, "controllo " + pass);
                bool stable = CmsNeutral(neutral, CmsRead(tx, grays, "grigi " + pass));
                double before = CmsRms(best), after = CmsRms(rows);
                double margin = Math.Max(0.03, Math.Max(best.Max(r => r.Noise), rows.Max(r => r.Noise)));
                bool cross = rows.Where((r,i) => r.Delta > best[i].Delta + Math.Max(0.15, margin)).Any();
                bool changed = !state.Skip(8).Take(18).SequenceEqual(run.Selected);
                bool keep = changed && stable && !cross && after + margin < before;
                CmsNote(string.Format(CultureInfo.InvariantCulture,
                    "Passaggio {0} · RMS {1:F3} → {2:F3} · {3}", pass, before, after,
                    !stable ? "deriva del WB2" : cross ? "regressione su un colore" :
                    keep ? "mantenuto per la verifica" : "guadagno insufficiente"));
                if (keep) {
                    best = rows;
                    run.SelectedPass = pass;
                    run.Selected = state.Skip(8).Take(18).ToArray();
                    run.SelectedErrors = best.Select(r => r.Delta).ToArray();
                } else {
                    for (int i = 0; i < 18; i++) CmsWrite(tx, state, 8 + i, run.Selected[i]);
                    if (!CmsNeutral(neutral, CmsRead(tx, grays, "rientro WB2")))
                        throw new InvalidOperationException("WB2 instabile dopo il recupero CMS.");
                    var restored = CmsRead(tx, colors, "rientro colori");
                    if (restored.Where((r,i) => r.Delta > best[i].Delta + Math.Max(0.15, margin)).Any())
                        throw new InvalidOperationException("Recupero CMS non riconfermato.");
                    if (!changed) break;
                }
            }
            CmsReady(tx);
        }

        // Keep the 56% gamut holdout and the 24 ColorChecker patches separate:
        // the larger group must not hide a regression in the other one.
        void CheckCmsGroups(DomainVerificationResult gate, List<Reading> pre, List<Reading> post,
            DomainGateCriteria criteria, string phase) {
            foreach (bool chart in new[] { false, true }) {
                Func<Reading,bool> filter = r => !r.P.Grey && (r.P.Color < 0) == chart;
                var a = pre.Where(filter).ToList();
                var b = post.Where(filter).ToList();
                if (a.Count != (chart ? 24 : 6) || a.Count != b.Count)
                    throw new InvalidDataException("Verifica CMS incompleta.");
                double start = CmsRms(a), end = CmsRms(b);
                double tol = Math.Max(criteria.MaxColorDeRegression, 0.85 * a.Concat(b).Max(r => r.Noise));
                double peakBefore = a.Max(r => r.Delta), peakAfter = b.Max(r => r.Delta);
                string note = string.Format(CultureInfo.InvariantCulture,
                    "{0} · {1} · RMS {2:F2} → {3:F2} · media {4:F2} · massimo {5:F2} → {6:F2}", phase,
                    chart ? "ColorChecker" : "Gamut 56%", start, end, b.Average(r => r.Delta), peakBefore, peakAfter);
                LastCms.Verification.Add(note);
                if (Log != null) Log(note);
                if (end > start + tol || peakAfter > peakBefore + tol) {
                    gate.Passed = gate.PassColorDomain = false;
                    gate.RejectionReasons.Add("Regressione CMS · " + note);
                }
            }
        }
    }
}
