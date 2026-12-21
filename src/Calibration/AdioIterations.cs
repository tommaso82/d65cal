// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Linq;

namespace D65Cal {
    // All limits are ceilings. A fresh model never replenishes the stage budget.
    public sealed class AdioIterations {
        public int Candidates, WbPasses, CmsPasses, Refinements, Minutes;
        public static AdioIterations Preset(int index) {
            switch (index) {
                case 0: return new AdioIterations { Candidates = 3, WbPasses = 1, CmsPasses = 1, Refinements = 0, Minutes = 30 };
                case 1: return new AdioIterations { Candidates = 8, WbPasses = 3, CmsPasses = 3, Refinements = 1, Minutes = 90 };
                case 2: return new AdioIterations { Candidates = 20, WbPasses = 5, CmsPasses = 5, Refinements = 3, Minutes = 180 };
                default: throw new ArgumentOutOfRangeException("index");
            }
        }
        internal AdioIterations Snapshot() {
            if (Candidates < 1 || Candidates > 20 || WbPasses < 1 || WbPasses > 5 || CmsPasses < 1 ||
                CmsPasses > 5 || Refinements < 0 || Refinements > 3 || Minutes < 1 || Minutes > 180)
                throw new InvalidOperationException("Limiti ADIO v2.1 non validi.");
            return (AdioIterations)MemberwiseClone();
        }
    }

    internal static class AdaptiveSearch {
        internal const string Target = "Obiettivo locale raggiunto";
        internal const string Noise = "Guadagno sotto il rumore";
        internal const string Stalled = "Stagnazione";
        internal const string Exhausted = "Nessuna altra previsione vantaggiosa";
        internal const string Model = "Previsione inattendibile";
        internal const string Budget = "Budget prove o letture esaurito";
        internal const string Candidates = "Limite candidati";
        internal const string Passes = "Limite passaggi";
        internal const int MaxMisses = 2;

        // Damped rank-one update from the measured displacement relative to the map centre.
        internal static void Update(V[] slopes, int[] delta, V residual) {
            int norm2 = delta.Sum(v => v*v);
            if (norm2 == 0) return;
            for (int j = 0; j < delta.Length; j++)
                slopes[j] = slopes[j] + residual * (0.5 * delta[j] / norm2);
        }
        // Probe around the best measured configuration. Prefer continuing a successful
        // direction, then test the other axes. Native bounds and prior visits still apply.
        internal static int[] Neighbor(int[] center, int[] lo, int[] hi, Func<int[],bool> seen) {
            foreach (int i in Enumerable.Range(0,center.Length).OrderByDescending(k => Math.Abs(center[k]))) {
                int sign = center[i] < 0 ? -1 : 1;
                foreach (int step in new[] {sign,-sign}) {
                    int[] d = (int[])center.Clone();
                    d[i] += step;
                    if (d.Any(v => v != 0) && !d.Where((v,k) => v < lo[k] || v > hi[k]).Any() && !seen(d)) return d;
                }
            }
            return null;
        }
        internal static double Margin(double noise) { return Math.Max(0.05, noise); }
    }
}
