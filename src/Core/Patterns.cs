// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;

namespace D65Cal {
    public static class Patterns {
        public static readonly string[] Names = {
            "Singola RGB",
            "Scala dei grigi",
            "Primari e secondari",
            "Saturazioni (100% stimolo)",
            "ColorChecker · 24 sRGB",
            "Clipping nero e bianco",
            "Finestre FALD",
            "Mastering 1000 / 4000",
            "Gamut e livelli",
            "Ripetibilità",
            "Precondizionamento",
            "Suite Completa (Pre/Post)",
            "Saturazioni 75% stimolo (CMS)"
        };

        public static readonly string[] Six = { "R", "G", "B", "C", "M", "Y" };

        public static readonly V[] Axes = {
            new V(1, 0, 0),
            new V(0, 1, 0),
            new V(0, 0, 1),
            new V(0, 1, 1),
            new V(1, 0, 1),
            new V(1, 1, 0)
        };

        // Approximate classic 24-patch sRGB encodings (illustrative, non-certified chart metrology)
        static readonly string[] Chart = (
            "735244 c29682 627a9d 576c43 8580b1 67bdaa " +
            "d67e2c 505ba6 c15a63 5e3c6c 9dbc40 e0a32e " +
            "383d96 469449 af363c e7c71f bb5695 0885a1 " +
            "f3f3f2 c8c8c8 a0a0a0 7a7a79 555555 343434"
        ).Split(' ');

        static double SrgbToLinear(double c) {
            c /= 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        public static Patch Colour(Setup c, int i, double sat, double level, bool wide = false, string levelTag = null) {
            V rgb = (Axes[i] * sat + V.Grey(1.0 - sat)) * level;
            if (c.Hdr && !wide) rgb = Science.From2020.Apply(Science.P3.Apply(rgb));
            string space = wide ? "2020 " : (c.Hdr ? "P3 " : "709 ");
            string lvlText = !string.IsNullOrEmpty(levelTag) ? levelTag : level.ToString("0.#", CultureInfo.InvariantCulture) + "n";
            string label = space + Six[i] + " " + Math.Round(sat * 100.0).ToString(CultureInfo.InvariantCulture) + "% · " + lvlText;
            var patch = new Patch(c, label, rgb.Map(c.Encode).Map(c.Code), false, i);
            patch.PrimarySweep = (wide || !c.Hdr) && sat >= 0.999 && i < 3 && string.IsNullOrEmpty(levelTag);
            return patch;
        }

        // Standard 75% stimulus (exact 191 Full / 180 Limited in SDR; 75% of HDR diffuse white in HDR10)
        public static Patch Colour75(Setup c, int i, double sat, bool wide = false) {
            double level = c.Hdr ? c.HdrDiffuseWhite * 0.75 : c.Decode(0.75);
            return Colour(c, i, sat, level, wide, "75%st");
        }

        public static Patch Gray(Setup c, double v, int area = 0, int master = 0) {
            double e = c.Hdr ? Science.PQ(v) : v / 100.0;
            string label = (c.Hdr ? v.ToString("0.##", CultureInfo.InvariantCulture) + " nit" : v.ToString("0.#", CultureInfo.InvariantCulture) + "%")
                + (area == 0 ? "" : " · " + area + "%")
                + (master == 0 ? "" : " / " + master);
            return new Patch(c, label, V.Grey(c.Code(e)), true, -1, area, master, c.Hdr ? e * 100.0 : v);
        }

        public static Patch GrayIre(Setup c, double irePercent, int area = 0) {
            double e = Science.Clamp(irePercent / 100.0, 0.0, 1.0);
            string label = c.Hdr
                ? string.Format(CultureInfo.InvariantCulture, "PQ {0:0}% ({1:0.#} nit)", irePercent, Science.Nits(e))
                : string.Format(CultureInfo.InvariantCulture, "{0:0.#}% IRE", irePercent);
            return new Patch(c, label, V.Grey(c.Code(e)), true, -1, area, 0, irePercent);
        }

        public static List<Patch> Fit(Setup c, bool verify) {
            var list = new List<Patch>();
            double[] levels = c.Hdr
                ? (verify ? new double[] { 1.5, 6, 16, 40, 85, 155 } : new double[] { 1, 3, 10, 25, 50, 100, 180 })
                : (verify ? new double[] { 15, 27, 42, 58, 74, 89, 97 } : new double[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 });
            foreach (double v in levels) list.Add(Gray(c, v));
            double sat = verify ? 0.56 : 0.75;
            double colLevel = c.Hdr
                ? (verify ? Math.Min(c.HdrDiffuseWhite * 0.60, 120.0) : Math.Min(c.HdrDiffuseWhite * 0.75, 160.0))
                : (verify ? c.EffectiveWhite * 0.45 : c.Decode(0.75));
            for (int i = 0; i < 6; i++) list.Add(Colour(c, i, sat, colLevel));
            return list;
        }

        public static List<Patch> Series(Setup c, int kind) {
            var list = new List<Patch>();
            double lev = c.ColorReferenceLevel;
            switch (kind) {
                case 0:
                    list.Add(new Patch(c, "RGB", c.Manual, c.Manual.Min == c.Manual.Max));
                    break;
                case 1:
                    if (c.Hdr) {
                        foreach (double n in new double[] { 0, 0.01, 0.05, 0.1, 0.5, 1, 2, 5, 10, 20, 50, 100, 150, 203, 300, 400, 600, 800, 1000, 1500, 2000, 4000, 10000 }) {
                            list.Add(Gray(c, n));
                        }
                    } else {
                        for (int i = 0; i <= 100; i += 5) list.Add(Gray(c, i));
                    }
                    break;
                case 2:
                case 3:
                case 8: {
                    double[] levels = kind == 8
                        ? new[] { lev * 0.25, lev, lev * (c.Hdr ? 3.0 : 0.65) }
                        : new[] { lev };
                    foreach (double n in levels) {
                        for (int i = 0; i < 6; i++) {
                            for (int s = (kind == 3 ? 25 : 100); s <= 100; s += 25) {
                                list.Add(Colour(c, i, s / 100.0, n));
                            }
                            if (kind == 8 && c.Hdr) list.Add(Colour(c, i, 1.0, n, true));
                        }
                    }
                    break;
                }
                case 4:
                    for (int i = 0; i < Chart.Length; i++) {
                        int hex = Convert.ToInt32(Chart[i], 16);
                        V r = new V(hex >> 16, (hex >> 8) & 255, hex & 255).Map(SrgbToLinear) * lev;
                        if (c.Hdr) r = Science.From2020.Apply(Science.R709.Apply(r));
                        list.Add(new Patch(c, "CC " + (i + 1), r.Map(c.Encode).Map(c.Code), i >= 18));
                    }
                    break;
                case 5: {
                    int maxC = c.Hdr ? 1023 : 255;
                    foreach (int x in new[] { (int)c.Code(0), (int)c.Code(1) }) {
                        foreach (int d in new[] { -8, -4, -2, -1, 0, 1, 2, 4, 8 }) {
                            int k = x + d;
                            if (k >= 0 && k <= maxC) list.Add(new Patch(c, "Codice " + k, V.Grey(k), true));
                        }
                    }
                    break;
                }
                case 6:
                    foreach (int a in new[] { 1, 2, 5, 10, 18, 25, 50, 100 }) list.Add(Gray(c, c.Hdr ? 600 : 100, a));
                    break;
                case 7:
                    if (!c.Hdr) throw new ArgumentException("Selezionare HDR10 per la serie Mastering.");
                    foreach (int m in new[] { 1000, 4000 }) {
                        foreach (int n in new[] { 10, 100, 203, 400, 600, 800, 1000, 1500, 2000, 4000 }) {
                            if (n <= m) list.Add(Gray(c, n, 0, m));
                        }
                    }
                    break;
                case 9:
                    for (int i = 0; i < 6; i++) list.Add(Gray(c, c.Hdr ? 100 : 75));
                    break;
                case 10:
                    for (int i = 0; i < 6; i++) list.Add(Gray(c, i % 2 == 0 ? 20 : 70));
                    break;
                case 11: {
                    // Comprehensive Pre/Post verification suite (Grayscale + 75%/75% CMS + 100% Primaries + Skin/CC)
                    if (c.Hdr) {
                        foreach (double n in new double[] { 0.5, 1, 3, 10, 25, 50, 100, 180, 300, 600, 1000 }) {
                            list.Add(Gray(c, n));
                        }
                        for (int i = 0; i < 6; i++) list.Add(Colour75(c, i, 0.75, false));
                        for (int i = 0; i < 3; i++) list.Add(Colour(c, i, 1.0, lev, true));
                    } else {
                        for (int ire = 0; ire <= 100; ire += 10) list.Add(Gray(c, ire));
                        for (int i = 0; i < 6; i++) list.Add(Colour75(c, i, 0.75, false));
                        for (int i = 0; i < 6; i++) list.Add(Colour(c, i, 1.0, lev));
                    }
                    // Representative skin tones + primaries from ColorChecker
                    int[] ccIdx = { 0, 1, 2, 3, 6, 8, 12, 13, 14, 15 };
                    foreach (int idx in ccIdx) {
                        int hex = Convert.ToInt32(Chart[idx], 16);
                        V r = new V(hex >> 16, (hex >> 8) & 255, hex & 255).Map(SrgbToLinear) * lev;
                        if (c.Hdr) r = Science.From2020.Apply(Science.R709.Apply(r));
                        list.Add(new Patch(c, "CC " + (idx + 1), r.Map(c.Encode).Map(c.Code), false));
                    }
                    break;
                }
                case 12: {
                    // 75% Stimulus / 25-50-75-100% Saturation CMS sweep (avoids QLED/LCD 100% clipping)
                    for (int i = 0; i < 6; i++) {
                        for (int s = 25; s <= 100; s += 25) {
                            list.Add(Colour75(c, i, s / 100.0, false));
                        }
                    }
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException("kind");
            }
            return list;
        }
    }
}
