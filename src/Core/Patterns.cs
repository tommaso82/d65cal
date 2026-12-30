// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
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
            "ColorChecker · 24 BabelColor",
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

        // Documented BabelColor Average ColorChecker 24 dataset (CIE 1931 2-deg xyY under Illuminant D50: 0.34570291, 0.3585386).
        // Adapted analytically to D65 via Bradford chromatic adaptation before encoding into Rec.709 / BT.2020.
        public static readonly double[,] BabelColorD50 = {
            { 0.432500, 0.378800, 0.103400 }, //  1 Dark Skin
            { 0.419100, 0.374800, 0.352500 }, //  2 Light Skin
            { 0.276100, 0.300400, 0.184700 }, //  3 Blue Sky
            { 0.370000, 0.450100, 0.133500 }, //  4 Foliage
            { 0.302000, 0.287700, 0.232400 }, //  5 Blue Flower
            { 0.285600, 0.391000, 0.417400 }, //  6 Bluish Green
            { 0.529100, 0.407500, 0.311700 }, //  7 Orange
            { 0.233900, 0.215500, 0.114000 }, //  8 Purplish Blue
            { 0.500800, 0.329300, 0.197900 }, //  9 Moderate Red
            { 0.332600, 0.255600, 0.064400 }, // 10 Purple
            { 0.398900, 0.499800, 0.443500 }, // 11 Yellow Green
            { 0.496200, 0.442800, 0.435800 }, // 12 Orange Yellow
            { 0.204000, 0.169600, 0.057900 }, // 13 Blue
            { 0.327000, 0.503300, 0.230700 }, // 14 Green
            { 0.570900, 0.329800, 0.126800 }, // 15 Red
            { 0.469400, 0.473200, 0.608100 }, // 16 Yellow
            { 0.417700, 0.270400, 0.200700 }, // 17 Magenta
            { 0.215100, 0.303700, 0.190300 }, // 18 Cyan (slightly out-of-gamut in Rec.709, clamped cleanly)
            { 0.348800, 0.362800, 0.912900 }, // 19 White 9.5 (.05 D)
            { 0.345100, 0.359600, 0.588500 }, // 20 Neutral 8 (.23 D)
            { 0.344600, 0.359000, 0.359500 }, // 21 Neutral 6.5 (.44 D)
            { 0.343800, 0.358900, 0.191200 }, // 22 Neutral 5 (.70 D)
            { 0.342300, 0.357600, 0.089300 }, // 23 Neutral 3.5 (1.05 D)
            { 0.343900, 0.356500, 0.032000 }  // 24 Black 2 (1.5 D)
        };

        public static readonly string[] ColorCheckerNames = {
            "Dark Skin", "Light Skin", "Blue Sky", "Foliage", "Blue Flower", "Bluish Green",
            "Orange", "Purplish Blue", "Moderate Red", "Purple", "Yellow Green", "Orange Yellow",
            "Blue", "Green", "Red", "Yellow", "Magenta", "Cyan",
            "White 9.5", "Neutral 8", "Neutral 6.5", "Neutral 5", "Neutral 3.5", "Black 2"
        };

        // Creates a ColorChecker patch from BabelColor D50 xyY -> Bradford D50->D65 -> target RGB space.
        // Note: grey is ALWAYS false (even on patches 19..24, which have slight paper chromaticity offsets vs pure D65).
        public static Patch ColorCheckerPatch(Setup c, int index, double refWhite) {
            V xyzD50 = new V(BabelColorD50[index, 0], BabelColorD50[index, 1], BabelColorD50[index, 2]).ToXYZ();
            V xyzD65 = Science.BradfordD50ToD65.Apply(xyzD50) * refWhite;
            V rawRgb = c.Inverse.Apply(xyzD65);
            bool clipped = rawRgb.Min < -1e-6
                || (c.IsSdr && rawRgb.Max > c.EffectiveWhite * 1.0001)
                || (c.IsHdr10 && rawRgb.Max > 10000.0)
                || (c.IsHlg && rawRgb.Max > c.EffectiveHlgWhite * 1.0001);
            V rgbLin = rawRgb.Map(v => Math.Max(0.0, v));
            var patch = new Patch(c, "CC " + (index + 1), c.EncodeRgb(rgbLin).Map(c.Code), false);
            patch.OutOfGamutClipped = clipped;
            return patch;
        }

        // Standard HCFR/Calman CIE 1931 xy linear saturation sweep at constant luminance Y = Y_primary(level):
        // x(s) = x_D65 + s * (x_P - x_D65), y(s) = y_D65 + s * (y_P - y_D65), Y(s) = Y_P(level).
        public static Patch Colour(Setup c, int i, double sat, double level, bool wide = false, string levelTag = null) {
            Matrix gamutM = wide ? Science.R2020 : (c.Hdr ? Science.P3 : Science.R709);
            V xyz100 = gamutM.Apply(Axes[i] * level);
            V xyP = xyz100.XYy();
            V xyW = Science.D65.XYy();
            double xs = xyW.X + sat * (xyP.X - xyW.X);
            double ys = xyW.Y + sat * (xyP.Y - xyW.Y);
            V xyzTarget = new V(xs, ys, xyz100.Y).ToXYZ();
            V rawRgb = c.Inverse.Apply(xyzTarget);
            bool clipped = rawRgb.Min < -1e-6;
            V rgb = rawRgb.Map(v => Math.Max(0.0, v));
            string space = wide ? "2020 " : (c.Hdr ? "P3 " : "709 ");
            string lvlText = !string.IsNullOrEmpty(levelTag) ? levelTag : level.ToString("0.#", CultureInfo.InvariantCulture) + "n";
            string label = space + Six[i] + " " + Math.Round(sat * 100.0).ToString(CultureInfo.InvariantCulture) + "% · " + lvlText;
            var patch = new Patch(c, label, c.EncodeRgb(rgb).Map(c.Code), false, i);
            patch.PrimarySweep = (wide || !c.Hdr) && sat >= 0.999 && i < 3 && string.IsNullOrEmpty(levelTag);
            patch.OutOfGamutClipped = clipped;
            return patch;
        }

        // Standard 75% stimulus (exact 191 Full / 180 Limited in SDR; 75% of HDR diffuse white in HDR10)
        public static Patch Colour75(Setup c, int i, double sat, bool wide = false) {
            double level = c.IsHdr10 ? c.HdrDiffuseWhite * 0.75
                : (c.IsHlg ? c.ColorReferenceLevel * 0.75 : c.Decode(0.75));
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

        public static List<Patch> Fit(Setup c, bool verify, bool interKnotWb20 = false) {
            c.ValidateSdrReference();
            var list = new List<Patch>();
            double[] levels = c.Hdr
                ? (verify ? new double[] { 1.5, 6, 16, 40, 85, 155 } : new double[] { 1, 3, 10, 25, 50, 100, 180 })
                : (verify
                    ? (interKnotWb20
                        ? new double[] { 12.5, 22.5, 37.5, 52.5, 67.5, 82.5, 97 }
                        : new double[] { 15, 27, 42, 58, 74, 89, 97 })
                    : new double[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 });
            foreach (double v in levels) list.Add(Gray(c, v));
            double sat = verify ? 0.56 : 0.75;
            double colLevel = c.Hdr
                ? (verify ? Math.Min(c.HdrDiffuseWhite * 0.60, 120.0) : Math.Min(c.HdrDiffuseWhite * 0.75, 160.0))
                : (verify ? c.EffectiveWhite * 0.45 : c.Decode(0.75));
            for (int i = 0; i < 6; i++) list.Add(Colour(c, i, sat, colLevel));
            return list;
        }

        public static List<Patch> Series(Setup c, int kind) {
            c.ValidateSdrReference();
            var list = new List<Patch>();
            double lev = c.ColorReferenceLevel;
            // A manual or accepted fallback black is a reference, never a probe sample.
            // Keep explicit black, clipping and pattern-only requests intact.
            bool skipBlack = !c.Hdr && c.RelativeSdr && !c.PatternOnly && (c.OverrideSdrBlack || c.BlackFallback);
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
                        for (int i = skipBlack ? 5 : 0; i <= 100; i += 5) list.Add(Gray(c, i));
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
                    for (int i = 0; i < BabelColorD50.GetLength(0); i++) {
                        list.Add(ColorCheckerPatch(c, i, lev));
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
                        for (int ire = skipBlack ? 10 : 0; ire <= 100; ire += 10) list.Add(Gray(c, ire));
                        for (int i = 0; i < 6; i++) list.Add(Colour75(c, i, 0.75, false));
                        for (int i = 0; i < 6; i++) list.Add(Colour(c, i, 1.0, lev));
                    }
                    // Representative skin tones + primaries from BabelColor ColorChecker
                    int[] ccIdx = { 0, 1, 2, 3, 6, 8, 12, 13, 14, 15 };
                    foreach (int idx in ccIdx) {
                        list.Add(ColorCheckerPatch(c, idx, lev));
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
