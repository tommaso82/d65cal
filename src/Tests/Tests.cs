// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace D65Cal {
    public partial class Tests {
        static int checks;

        static void Assert(bool valid, string name) {
            if (!valid) throw new Exception("ASSERT FALLITO: " + name);
            checks++;
        }

        static void Near(double a, double b, double tol = 1e-6) {
            Assert(Math.Abs(a - b) < tol, "Atteso " + b + ", trovato " + a);
        }

        static void Throws<T>(Action action) where T : Exception {
            try { action(); } catch (T) { checks++; return; }
            throw new Exception("Eccezione attesa non lanciata: " + typeof(T).Name);
        }

        static void ScienceTests() {
            foreach (Matrix m in new[] { Science.R709, Science.P3, Science.R2020 }) {
                V rgb = new V(0.2, 0.7, 0.9);
                V xyz = m.Apply(rgb);
                Near((m.Invert().Apply(xyz) - rgb).Norm, 0);
                Near((xyz.XYy().ToXYZ() - xyz).Norm, 0);
                Near((m.Apply(V.Grey(1)) - Science.D65).Norm, 0);
                Near(Gamut.Coverage(Patterns.Axes.Take(3).Select(m.Apply), m), 100);
            }
            Near(Gamut.Coverage(Patterns.Axes.Take(3).Select(Science.R709.Apply), Science.R2020), 52.9, 0.2);
            Near((Science.Lab(Science.D65 * 100, 100) - new V(100, 0, 0)).Norm, 0);

            // Sharma, Wu & Dalal (2005) supplementary pairs
            double[,] samples = {
                {50,2.6772,-79.7751,50,0,-82.7485,2.0425},
                {50,3.1571,-77.2803,50,0,-82.7485,2.8615},
                {50,2.8361,-74.02,50,0,-82.7485,3.4412},
                {50,0,0,50,-1,2,2.3669},
                {50,2.49,-0.001,50,-2.49,0.0011,7.2195}
            };
            for (int i = 0; i < samples.GetLength(0); i++) {
                var a = new V(samples[i, 0], samples[i, 1], samples[i, 2]);
                var b = new V(samples[i, 3], samples[i, 4], samples[i, 5]);
                Near(Science.DE00(a, b), samples[i, 6], 0.00006);
                Near(Science.DE00(b, a), samples[i, 6], 0.00006);
            }

            Near(Science.PQ(100), 0.5080784215);
            Near(Science.Nits(0.7518270962), 1000, 0.0001);
            foreach (double y in new double[] { 0, 0.0001, 0.01, 1, 100, 203, 1000, 4000, 10000 }) {
                Near(Science.Nits(Science.PQ(y)), y);
            }
            Near(Science.BT1886(0, 100, 0.07), 0.07);
            Near(Science.BT1886(0.5, 100, 0), 18.946457, 0.00001);

            var ic = Science.ICtCp(new V(0.45620519, 0.03081071, 0.04091952));
            Near((ic - new V(0.0735136, 0.0047525, 0.0935159)).Norm, 0);
            var it = Science.ICtCp(Science.From2020.Apply(new V(36, 15, 190)));
            Near(it.X, 0.3568, 0.0001);
            Near(it.Y * 0.5, 0.1321, 0.0001);
            Near(it.Z, -0.1629, 0.0001);
            Near(Science.ITP(Science.D65 * Science.Nits(0.5), Science.D65 * Science.Nits(0.6)), 72, 0.0001);

            foreach (bool hdr in new[] { false, true }) {
                foreach (bool lim in new[] { false, true }) {
                    var c = new Setup { Hdr = hdr, Limited = lim };
                    Near(c.Code(0), lim ? (hdr ? 64 : 16) : 0);
                    Near(c.Code(1), lim ? (hdr ? 940 : 235) : (hdr ? 1023 : 255));
                    for (int k = 0; k <= 100; k++) Near(c.Code(c.Signal(c.Code(k * 0.01))), c.Code(k * 0.01));
                    for (int k = 0; k < Patterns.Names.Length; k++) {
                        if (hdr || k != 7) Assert(Patterns.Series(c, k).Count > 0, "Serie " + k);
                    }
                    Near(Patterns.Series(c, 4).Count, 24);
                    Near(c.Decode(c.Encode(16)), 16);
                }
            }

            var apl = new Setup { Constant = true, Area = 10, Apl = 20 };
            var aplPatch = new Patch(apl, "", V.Grey(255));
            double bgY = apl.Decode(apl.Signal(aplPatch.Back));
            double meanY = (apl.Area * aplPatch.Target.Y + (100.0 - apl.Area) * bgY) / 100.0;
            Near(meanY, apl.EffectiveWhite * (apl.Apl / 100.0), 0.5);
            Throws<ArgumentException>(() => new Patch(apl, "", V.Grey(255), true, -1, 100));
            Near(Marshal.SizeOf(typeof(Metadata)), 28);
            var md = Metadata.Make(4000, 3200, 500);
            Near(md.Maximum, 4000); Near(md.Minimum, 50); Near(md.CLL, 3200); Near(md.FALL, 500);
            Throws<ArgumentException>(() => Metadata.Make(1000, 400, 600));
            Assert(Dx.Pack(new V(1, 2, 3), true) == 0xc0300801u, "R10");
            Assert(Dx.Pack(new V(255, 1, 9), false) == 0xff0901ffu, "R8");

            // 1) 75% Stimulus CMS Sweep exact video code checks (191 Full / 180 Limited)
            var sdrFull = new Setup { Hdr = false, Limited = false };
            var sdrLim = new Setup { Hdr = false, Limited = true };
            V r75Full = Patterns.Colour75(sdrFull, 0, 1.0).Codes;
            V r75Lim = Patterns.Colour75(sdrLim, 0, 1.0).Codes;
            Assert(r75Full.X == 191 && r75Full.Y == 0 && r75Full.Z == 0, "75% stimolo Full = (191,0,0)");
            Assert(r75Lim.X == 180 && r75Lim.Y == 16 && r75Lim.Z == 16, "75% stimolo Limited = (180,16,16)");
            Assert(Patterns.Series(sdrFull, 12).Count == 24, "Serie 12 CMS 75% stimolo = 24 patch");

            // 2) HDR10 Diffuse White ITU-R BT.2408 (203 nit) vs Spyder5 (100 nit)
            var hdr100 = new Setup { Hdr = true, HdrDiffuseWhite = 100.0 };
            var hdr203 = new Setup { Hdr = true, HdrDiffuseWhite = 203.0 };
            var cc100 = Patterns.Series(hdr100, 4);
            var cc203 = Patterns.Series(hdr203, 4);
            Assert(cc203[18].Target.Y > cc100[18].Target.Y * 1.9, "HDR BT.2408 203 nit scala ColorChecker rispetto a 100 nit");

            // 3) SDR Relative Y vs Absolute Y on a 125 nit TV (e.g. bright-room backlight) when nominal White=100 nit
            var sdrRel = new Setup { Hdr = false, White = 100.0, Black = 0.01, RelativeSdr = true };
            var tv125 = new VirtualTv(sdrRel) { PanelWhite = 125.0, PanelBlack = 0.015, Noise = 0.0 };
            var engAnchor = new Engine { C = sdrRel, Meter = tv125 };
            engAnchor.AnchorSdr(true);
            Assert(sdrRel.HasSdrAnchor && Math.Abs(sdrRel.MeasuredWhite - 125.0) < 3.0, "Ancoraggio SDR Relative Y rileva bianco ~125 nit");
            // On an ideal D65 125 nit panel, Relative Y gives ΔE≈0 and true BT.1886 gamma, whereas Absolute Y reports false ΔE>4.5 & distorted gamma
            sdrRel.MeasuredWhite = 125.0; sdrRel.MeasuredBlack = 0.015;
            V idealW125 = Science.D65 * 125.0;
            V idealG50 = Science.D65 * Science.BT1886(0.5, 125.0, 0.015);
            var p100Rel = Patterns.Gray(sdrRel, 100);
            var rdRel = new Reading(sdrRel, p100Rel, new[] { idealW125, idealW125 });
            var sdrAbs = new Setup { Hdr = false, White = 100.0, Black = 0.01, RelativeSdr = false };
            var p100Abs = Patterns.Gray(sdrAbs, 100);
            var rdAbs = new Reading(sdrAbs, p100Abs, new[] { idealW125, idealW125 });
            Assert(rdRel.Delta < 0.01 && rdAbs.Delta > 4.5, "Relative Y evita falso ΔE da offset backlight rispetto ad Absolute Y");
            var p50Rel = Patterns.Gray(sdrRel, 50);
            var rd50Rel = new Reading(sdrRel, p50Rel, new[] { idealG50, idealG50 });
            var p50Abs = Patterns.Gray(sdrAbs, 50);
            var rd50Abs = new Reading(sdrAbs, p50Abs, new[] { idealG50, idealG50 });
            Assert(rd50Rel.Gamma > 2.30 && rd50Abs.Gamma < 2.15, "Gamma SDR in Relative Y ancorata al bianco reale del TV");

            // 4) CIE 1931 xy Constant-Luminance Saturation Sweep (25%, 50%, 75%, 100% fractional xy distance!)
            V xyW = Science.D65.XYy();
            V xyRed = Science.R709.Apply(Patterns.Axes[0]).XYy();
            double fullDist = Math.Sqrt(Math.Pow(xyRed.X - xyW.X, 2) + Math.Pow(xyRed.Y - xyW.Y, 2));
            foreach (double sat in new[] { 0.25, 0.50, 0.75, 1.00 }) {
                var sp = Patterns.Colour(sdrFull, 0, sat, 100.0);
                V xyS = sp.Target.XYy();
                double d = Math.Sqrt(Math.Pow(xyS.X - xyW.X, 2) + Math.Pow(xyS.Y - xyW.Y, 2)) / fullDist;
                Assert(Math.Abs(d - sat) < 0.015, "Saturazione CIE xy Rec.709 Rosso " + (sat * 100) + "% (trovato " + (d * 100).ToString("F2") + "%)");
            }

            // 5) BabelColor 24 ColorChecker: ALL 24 patches have grey == false (never pollute grayscale/WB!)
            var ccSdr = Patterns.Series(sdrFull, 4);
            Assert(ccSdr.Count == 24 && ccSdr.All(p => !p.Grey), "ColorChecker BabelColor 24 mai classificati come grigi D65");

            // 6) Ohno (2013) CCT + Duv accuracy check on D65, D50, 3000K, green/magenta shift
            double cct65, duv65, cct50, duv50, cctG, duvG, cctM, duvM;
            Science.CctDuv(new V(0.3127, 0.3290, 1.0), out cct65, out duv65);
            Assert(Math.Abs(cct65 - 6504.3) < 2.0 && Math.Abs(duv65 - 0.00321) < 0.00015, "Ohno CCT+Duv su D65");
            Science.CctDuv(new V(0.34570291, 0.3585386, 1.0), out cct50, out duv50);
            Assert(Math.Abs(cct50 - 5001.8) < 2.0 && Math.Abs(duv50 - 0.00321) < 0.00015, "Ohno CCT+Duv su D50");
            Science.CctDuv(new V(0.3100, 0.3400, 1.0), out cctG, out duvG);
            Science.CctDuv(new V(0.3150, 0.3180, 1.0), out cctM, out duvM);
            Assert(duvG > 0.008 && duvM < -0.002, "Segno Duv (+verde / -magenta)");

            // 7) HDR Roll-Off separation & IsStatisticValid filtering
            var hdrKnee = new Setup { Hdr = true, HdrLinearPeak = 500.0, Ceiling = 2000.0 };
            var pLin = Patterns.Gray(hdrKnee, 200);
            var pRoll = Patterns.Gray(hdrKnee, 1000);
            var rLin = new Reading(hdrKnee, pLin, new[] { pLin.Target, pLin.Target });
            var rRoll = new Reading(hdrKnee, pRoll, new[] { pRoll.Target * 0.7, pRoll.Target * 0.7 });
            Assert(!rLin.RollOff && rLin.IsStatisticValid && rRoll.RollOff && !rRoll.IsStatisticValid, "Separazione HDR PQ lineare vs Roll-Off");
        }

        static void Fix01CctDuvTests() {
            var inv = CultureInfo.InvariantCulture;
            // 1) Golden 200x200 grid from W0.5 baseline must match bit-identically
            string goldenPath = Path.Combine(Local.Root, @"validation\baseline\golden-cct-duv-200x200.tsv");
            Assert(File.Exists(goldenPath), "FIX-01 golden grid W0.5 presente");
            int checkedPts = 0;
            foreach (string rawLine in File.ReadLines(goldenPath)) {
                if (string.IsNullOrWhiteSpace(rawLine) || rawLine.StartsWith("#") || rawLine.StartsWith("x\t")) continue;
                string[] f = rawLine.Split('\t');
                double x = double.Parse(f[0], inv);
                double y = double.Parse(f[1], inv);
                double expCct = double.Parse(f[2], inv);
                double expDuv = double.Parse(f[3], inv);
                double cct, duv;
                Science.CctDuv(new V(x, y, 1.0), out cct, out duv);
                if (BitConverter.DoubleToInt64Bits(cct) != BitConverter.DoubleToInt64Bits(expCct) ||
                    BitConverter.DoubleToInt64Bits(duv) != BitConverter.DoubleToInt64Bits(expDuv)) {
                    throw new Exception("FIX-01 golden mismatch at (" + x + "," + y + "): got (" + cct.ToString("R", inv) + "," + duv.ToString("R", inv) + ") expected (" + expCct.ToString("R", inv) + "," + expDuv.ToString("R", inv) + ")");
                }
                checkedPts++;
            }
            Assert(checkedPts == 40000, "FIX-01 golden grid 200x200 (40000 punti) bit-identico");

            // 2) Independent reference illuminants across range (above, below, and on Planckian locus)
            double t, d;
            // CIE D65 (+0.00321), D50 (+0.00319), Illuminant A (on locus ~0), above/below locus
            Science.CctDuv(new V(0.3127, 0.3290, 1.0), out t, out d);
            Assert(d > 0.0030 && d < 0.0034, "FIX-01 D65 sopra locus (Duv > 0)");
            Science.CctDuv(new V(0.34570291, 0.3585386, 1.0), out t, out d);
            Assert(d > 0.0030 && d < 0.0034, "FIX-01 D50 sopra locus (Duv > 0)");
            // CIE Illuminant A (x=0.44757, y=0.40745) is on the Planckian locus (~2856 K)
            Science.CctDuv(new V(0.44757, 0.40745, 1.0), out t, out d);
            Assert(Math.Abs(t - 2856.0) < 3.0 && Math.Abs(d) < 1e-4, "FIX-01 Illuminante A sul locus (|Duv| vicino a 0)");
            // Exact CIE 1960 UCS points directly on PlanckTable span (1500 K .. 20000 K): above (+dv) => Duv > 0, below (-dv) => Duv < 0, on locus => |Duv| < 1e-5
            double[,] locusUv = {
                { 0.35329484, 0.36042889 }, // ~1535 K (near v peak, dv/dM ~ 0)
                { 0.25357092, 0.34869637 }, // ~2918 K
                { 0.21158948, 0.32327811 }, // ~4984 K
                { 0.20037785, 0.31026408 }, // ~6514 K
                { 0.19032374, 0.29327564 }, // ~9997 K
                { 0.18387170, 0.27705027 }  // ~20051 K
            };
            Func<double, double, V> uvToXy = (uVal, vVal) => {
                double den = 2.0 * uVal - 8.0 * vVal + 4.0;
                return new V(3.0 * uVal / den, 2.0 * vVal / den, 1.0);
            };
            for (int i = 0; i < locusUv.GetLength(0); i++) {
                double u0 = locusUv[i, 0], v0 = locusUv[i, 1];
                Science.CctDuv(uvToXy(u0, v0), out t, out d);
                Assert(Math.Abs(d) < 1e-6, "FIX-01 punto sul locus #" + i + " ha |Duv| < 1e-6");
                Science.CctDuv(uvToXy(u0, v0 + 0.005), out t, out d);
                Assert(d > 0.0, "FIX-01 punto sopra locus #" + i + " ha Duv > 0");
                Science.CctDuv(uvToXy(u0, v0 - 0.005), out t, out d);
                Assert(d < 0.0, "FIX-01 punto sotto locus #" + i + " ha Duv < 0");
            }

            // 3) Unified geometric normal criterion: vertical tangents, sign regression vs old cross product, degenerate tangents
            double s;
            // Standard Planckian tangent (duL > 0, dvL < 0): above (+dvErr) => +1, old buggy (-duL)*dvErr - (-dvL)*duErr gave -1!
            Assert(Science.TryDuvSign(7.13e-7, -1.0e-6, 0.0, 0.0032, out s) && s == 1.0, "FIX-01 normale geometrica sopra locus (+1)");
            double oldBuggyCross = (-7.13e-7) * 0.0032 - (1.0e-6) * 0.0;
            Assert((oldBuggyCross >= 0.0 ? 1.0 : -1.0) == -s, "FIX-01 regressione segno: il vecchio prodotto vettoriale aveva segno opposto");
            // Vertical tangent upward (duL == 0, dvL > 0): 90 deg CCW normal is (-1, 0), so duErr < 0 => +1, duErr > 0 => -1 (independent of dvErr!)
            Assert(Science.TryDuvSign(0.0, 1.0, -0.01, -0.5, out s) && s == 1.0, "FIX-01 tangente verticale (+dv): residuo ortogonale in u (-u => +1)");
            Assert(Science.TryDuvSign(0.0, 1.0, 0.01, 0.5, out s) && s == -1.0, "FIX-01 tangente verticale (+dv): residuo ortogonale in u (+u => -1)");
            // Vertical tangent downward (duL == 0, dvL < 0): 90 deg CCW normal is (+1, 0)
            Assert(Science.TryDuvSign(0.0, -1.0, 0.01, -0.5, out s) && s == 1.0, "FIX-01 tangente verticale (-dv): residuo ortogonale in u (+u => +1)");
            Assert(Science.TryDuvSign(0.0, -1.0, -0.01, 0.5, out s) && s == -1.0, "FIX-01 tangente verticale (-dv): residuo ortogonale in u (-u => -1)");
            // Degenerate and non-finite tangents explicitly rejected
            Assert(!Science.TryDuvSign(0.0, 0.0, 0.01, 0.01, out s) && double.IsNaN(s), "FIX-01 tangente nulla gestita esplicitamente");
            Assert(!Science.TryDuvSign(1e-20, -1e-20, 0.01, 0.01, out s) && double.IsNaN(s), "FIX-01 tangente degenere gestita esplicitamente");
            Assert(!Science.TryDuvSign(double.NaN, 1.0, 0.01, 0.01, out s), "FIX-01 tangente NaN gestita esplicitamente");
            Assert(!Science.TryDuvSign(double.PositiveInfinity, 1.0, 0.01, 0.01, out s), "FIX-01 tangente infinita gestita esplicitamente");
        }

        static void Fix02MatrixInvertTests() {
            // 1) Static initialization smoke across all Science matrices
            Assert(Science.From709 != null && Science.From2020 != null && Science.FromP3 != null && Science.BradfordD50ToD65 != null,
                "FIX-02 Science static init smoke");

            // 2) Singular, rank-deficient (including float-rounding noise), null, non-finite -> ArgumentException
            Throws<ArgumentException>(() => new Matrix(1, 2, 3, 1, 2, 3, 4, 5, 6).Invert());
            Throws<ArgumentException>(() => new Matrix(1, 2, 3, 4, 5, 6, 7, 8, 9).Invert());
            Throws<ArgumentException>(() => new Matrix(0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9).Invert());
            Throws<ArgumentException>(() => new Matrix(0, 0, 0, 0, 0, 0, 0, 0, 0).Invert());
            Throws<ArgumentException>(() => new Matrix(double.NaN, 0, 0, 0, 1, 0, 0, 0, 1).Invert());
            Throws<ArgumentException>(() => new Matrix(double.PositiveInfinity, 0, 0, 0, 1, 0, 0, 0, 1).Invert());
            Throws<ArgumentException>(() => new Matrix(double.NegativeInfinity, 0, 0, 0, 1, 0, 0, 0, 1).Invert());

            // 3) Truly ill-conditioned matrices (known cond_inf > 1e10) -> ArgumentException
            // diag(1, 1, 1e-11) has exact cond_inf = 1e11 > 1e10
            Throws<ArgumentException>(() => new Matrix(1, 0, 0, 0, 1, 0, 0, 0, 1e-11).Invert());
            // Shear matrix [[1, 1, 0], [1, 1 + 1e-11, 0], [0, 0, 1]] has cond_inf ~ 4e11 > 1e10
            Throws<ArgumentException>(() => new Matrix(1, 1, 0, 1, 1.0 + 1e-11, 0, 0, 0, 1).Invert());

            // 4) Well/moderately conditioned matrices MUST succeed (including Hilbert 3x3 cond_inf=748 and low relDet but cond_inf=1e6)
            var hilbert3 = new Matrix(
                1.0, 1.0 / 2.0, 1.0 / 3.0,
                1.0 / 2.0, 1.0 / 3.0, 1.0 / 4.0,
                1.0 / 3.0, 1.0 / 4.0, 1.0 / 5.0);
            var hilbert3Inv = hilbert3.Invert();
            Assert(Matrix.IdentityResidualInf(hilbert3.Entries(), hilbert3Inv.Entries()) < 1e-12,
                "FIX-02 Hilbert 3x3 (cond_inf=748 < 1e10) invertita accuratamente senza falso rifiuto");
            // diag(1, 1e-6, 1e-6) has relDet=1e-12 < 1e-10 but exact cond_inf=1e6 << 1e10 -> NOT rejected on relDet alone!
            var diagLowRelDet = new Matrix(1.0, 0, 0, 0, 1e-6, 0, 0, 0, 1e-6);
            var diagLowRelDetInv = diagLowRelDet.Invert();
            Assert(Matrix.IdentityResidualInf(diagLowRelDet.Entries(), diagLowRelDetInv.Entries()) < 1e-12,
                "FIX-02 diag(1, 1e-6, 1e-6) (relDet=1e-12, cond_inf=1e6) accettata (non solo relDet)");

            // 5) Scale invariance & overflow/underflow protection
            double[] r709 = Science.R709.Entries();
            double[] from709 = Science.From709.Entries();
            foreach (double k in new[] { 1e150, 1e-150 }) {
                var scaled = new Matrix(r709.Select(v => v * k).ToArray());
                var scaledInv = scaled.Invert();
                double[] si = scaledInv.Entries();
                double maxRel = 0.0;
                for (int i = 0; i < 9; i++) {
                    double exp = from709[i] / k;
                    double rel = Math.Abs(si[i] - exp) / Math.Max(Math.Abs(exp), 1e-300);
                    if (rel > maxRel) maxRel = rel;
                }
                Assert(maxRel < 1e-12, "FIX-02 invarianza di scala R709 * " + k.ToString("E0", CultureInfo.InvariantCulture));
            }
            // Extreme scale overflow: true inverse exceeds double.MaxValue (~1.797e308) -> throws ArgumentException instead of Infinity
            Throws<ArgumentException>(() => new Matrix(1e-309, 0, 0, 0, 1e-309, 0, 0, 0, 1e-309).Invert());
            Throws<ArgumentException>(() => new Matrix(1e-308, 0, 0, 0, 1e-310, 0, 0, 0, 1e-308).Invert());
            // Well-conditioned extreme magnitude 1e308*I succeeds cleanly (old unscaled det overflowed to Infinity!)
            var hugeInv = new Matrix(1e308, 0, 0, 0, 1e308, 0, 0, 0, 1e308).Invert();
            Assert(Matrix.IdentityResidualInf(new double[] { 1e308, 0, 0, 0, 1e308, 0, 0, 0, 1e308 }, hugeInv.Entries()) < 1e-12,
                "FIX-02 1e308*I invertita senza overflow di det/cofattori");

            // 6) All 9 real matrices in Science: round-trip M*M^-1 ≈ I (< 1e-12) and match W0.5 golden matrices
            string goldenMatPath = Path.Combine(Local.Root, @"validation\baseline\golden-matrices.json");
            Assert(File.Exists(goldenMatPath), "FIX-02 golden-matrices.json W0.5 presente");
            var goldenList = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(goldenMatPath));
            Assert(goldenList != null && goldenList.Count == 9, "FIX-02 9 matrici reali nel golden W0.5");
            var invCult = CultureInfo.InvariantCulture;
            foreach (var entry in goldenList) {
                string mName = Convert.ToString(entry["name"]);
                var rawM = ((System.Collections.ArrayList)entry["matrix"]).Cast<object>().Select(x => double.Parse(Convert.ToString(x), invCult)).ToArray();
                var rawInvGolden = ((System.Collections.ArrayList)entry["inverse"]).Cast<object>().Select(x => double.Parse(Convert.ToString(x), invCult)).ToArray();
                var m = new Matrix(rawM);
                var mInv = m.Invert();
                double[] invEntries = mInv.Entries();
                double rtErr = Matrix.IdentityResidualInf(rawM, invEntries);
                Assert(rtErr < 1e-12, "FIX-02 round-trip M*M^-1 su " + mName + " (err=" + rtErr.ToString("E2", invCult) + ")");
                double maxGoldenDiff = 0.0;
                for (int i = 0; i < 9; i++) {
                    double diff = Math.Abs(invEntries[i] - rawInvGolden[i]);
                    if (diff > maxGoldenDiff) maxGoldenDiff = diff;
                }
                Assert(maxGoldenDiff < 1e-14, "FIX-02 inversa " + mName + " coerente col golden W0.5 (diff=" + maxGoldenDiff.ToString("E2", invCult) + ")");
            }
        }

        static void Fix03Bt1886Tests() {
            var inv = CultureInfo.InvariantCulture;
            // 1) Golden BT1886 256 x 7 pairs from W0.5 must be bit-identical
            string goldenBtPath = Path.Combine(Local.Root, @"validation\baseline\golden-bt1886.tsv");
            Assert(File.Exists(goldenBtPath), "FIX-03 golden-bt1886.tsv W0.5 presente");
            int btPts = 0;
            foreach (string rawLine in File.ReadLines(goldenBtPath)) {
                if (string.IsNullOrWhiteSpace(rawLine) || rawLine.StartsWith("#") || rawLine.StartsWith("white\t")) continue;
                string[] f = rawLine.Split('\t');
                double w = double.Parse(f[0], inv);
                double b = double.Parse(f[1], inv);
                int code = int.Parse(f[2], inv);
                double exp = double.Parse(f[3], inv);
                double got = Science.BT1886(code / 255.0, w, b);
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(exp)) {
                    throw new Exception("FIX-03 golden mismatch at W=" + w + " B=" + b + " code=" + code);
                }
                btPts++;
            }
            Assert(btPts == 256 * 7, "FIX-03 golden BT1886 (1792 punti inclusa black=0) bit-identico");

            // 2) black == 0 remains valid pure power-law 2.4
            Near(Science.BT1886(0.0, 120.0, 0.0), 0.0, 1e-12);
            Near(Science.BT1886(1.0, 120.0, 0.0), 120.0, 1e-12);
            Near(Science.BT1886(0.5, 100.0, 0.0), 100.0 * Math.Pow(0.5, 2.4), 1e-12);

            // 3) Invalid black/white rejected cleanly in BT1886, ValidateBlackWhite, Setup.Decode, Setup.Encode
            Throws<ArgumentException>(() => Science.BT1886(0.5, 50.0, 50.0));
            Throws<ArgumentException>(() => Science.BT1886(0.5, 10.0, 50.0));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, 0.0, 0.0));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, -10.0, 0.0));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, 100.0, -0.01));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, double.NaN, 0.01));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, double.PositiveInfinity, 0.01));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, 100.0, double.NaN));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, 100.0, double.PositiveInfinity));
            Throws<ArgumentOutOfRangeException>(() => Science.BT1886(0.5, 100.0, double.NegativeInfinity));

            // Setup.Encode & Setup.Decode aligned with BT1886 validation (no silent 0.0 return!)
            var badCfg = new Setup { Hdr = false, RelativeSdr = false, Gamma = 0.0, White = 10.0, Black = 50.0 };
            Throws<ArgumentException>(() => badCfg.Decode(0.5));
            Throws<ArgumentException>(() => badCfg.Encode(5.0));
            var badEq = new Setup { Hdr = false, RelativeSdr = false, Gamma = 0.0, White = 20.0, Black = 20.0 };
            Throws<ArgumentException>(() => badEq.Encode(10.0));
            var badPower = new Setup { Hdr = false, RelativeSdr = false, Gamma = 2.2, White = 0.0, Black = 0.0 };
            Throws<ArgumentOutOfRangeException>(() => badPower.Decode(0.5));
            Throws<ArgumentOutOfRangeException>(() => badPower.Encode(10.0));

            // 4) Pre-flight rejects invalid configs BEFORE generating patches, measuring, or touching TV
            Throws<ArgumentException>(() => Patterns.Series(badCfg, 1));
            Throws<ArgumentException>(() => Patterns.Fit(badCfg, true));
            var preflightEng = new Engine { C = badCfg, Meter = new VirtualTv(new Setup()) };
            Throws<ArgumentException>(() => preflightEng.Measure(new Patch[0], "Prima"));
            var preflightTv = new VirtualTv(new Setup());
            Throws<ArgumentException>(() => preflightEng.Auto(preflightTv, "", true));

            // 5) Offline VirtualTv with valid BT1886 (including black=0) works normally
            var zeroBlackCfg = new Setup { Hdr = false, RelativeSdr = false, Gamma = 0.0, White = 100.0, Black = 0.0 };
            var vtvZero = new VirtualTv(zeroBlackCfg) { Noise = 0.0 };
            V rdZero = vtvZero.Read(Patterns.Gray(zeroBlackCfg, 50), CancellationToken.None);
            Assert(rdZero.Y > 10.0 && rdZero.Y < 40.0, "FIX-03 VirtualTv offline con black=0 funziona correttamente");
        }

        static void Fix04ArgyllTests() {
            string tmpDir = Local.Folder(@"verifiche\fix04-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string ccssA = Path.Combine(tmpDir, "OLED_Test.ccss");
            string ccssBom = Path.Combine(tmpDir, "OLED_BOM.ccss");
            string ccssBad = Path.Combine(tmpDir, "Broken.ccss");
            string sampleCcss1 =
                "CCSS\n" +
                "DESCRIPTOR \"Test OLED A\"\n" +
                "SPECTRAL_BANDS 3\n" +
                "BEGIN_DATA_FORMAT\n" +
                "SAMPLE_ID SPEC_400 SPEC_550 SPEC_700\n" +
                "END_DATA_FORMAT\n" +
                "NUMBER_OF_SETS 1\n" +
                "BEGIN_DATA\n" +
                "1 0.1 0.8 0.2\n" +
                "END_DATA\n";
            string sampleCcss2 = sampleCcss1.Replace("0.8", "0.9");
            File.WriteAllText(ccssA, sampleCcss1, new UTF8Encoding(false));
            File.WriteAllText(ccssBom, sampleCcss1, new UTF8Encoding(true));
            File.WriteAllText(ccssBad, "NOT_A_CCSS_HEADER\n", new UTF8Encoding(false));

            // 1) Does not mutate Setup.Correction; repeated calls (reconnect/retry) keep exact path & content hash
            var setup = new Setup { Correction = ccssA };
            var first = Argyll.PrepareCorrection(setup);
            string expectedHash1 = Local.Hash(File.ReadAllBytes(ccssA)).Substring(0, 12);
            Assert(setup.Correction == ccssA, "FIX-04 Setup.Correction mai sovrascritto");
            Assert(first.Hash == expectedHash1 && first.Path == Path.GetFullPath(ccssA) &&
                first.Label == "OLED_Test.ccss · " + expectedHash1 && setup.CorrectionIdentity == first.Label,
                "FIX-04 hash corrisponde al contenuto reale del CCSS e aggiorna CorrectionIdentity");

            string key1 = setup.AcquisitionKey();
            var second = Argyll.PrepareCorrection(setup);
            Assert(setup.Correction == ccssA && second.Hash == first.Hash && second.Path == first.Path &&
                second.Label == first.Label && setup.AcquisitionKey() == key1,
                "FIX-04 seconda costruzione/riconnessione sullo stesso Setup mantiene path, hash e chiave cache identici");

            // 2) Non-default correction persists cleanly in report (condizioni.json & report.html) after reconnect
            using (var rep = new Report(setup, "FIX-04 Report CCSS")) {
                rep.Complete("OK");
                string condJson = File.ReadAllText(rep.FileName("condizioni.json"));
                string htmlDecoded = WebUtility.HtmlDecode(File.ReadAllText(rep.FileName("report.html")));
                var condObj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(condJson);
                string savedCorr = Convert.ToString(condObj["Correction"]);
                string savedCorrId = Convert.ToString(condObj["CorrectionIdentity"]);
                string folderToken = Path.GetFileName(tmpDir);
                Assert(savedCorr == "OLED_Test.ccss · " + expectedHash1 && savedCorrId == savedCorr &&
                    !condJson.Contains(folderToken) && htmlDecoded.Contains("OLED_Test.ccss · " + expectedHash1),
                    "FIX-04 identità CCSS coerente in condizioni.json e report.html senza esporre path completo");
            }

            // 3) Modifying CCSS content changes hash and invalidates AcquisitionKey
            File.WriteAllText(ccssA, sampleCcss2, new UTF8Encoding(false));
            var afterEdit = Argyll.PrepareCorrection(setup);
            string expectedHash2 = Local.Hash(File.ReadAllBytes(ccssA)).Substring(0, 12);
            Assert(afterEdit.Hash == expectedHash2 && afterEdit.Hash != first.Hash && setup.AcquisitionKey() != key1,
                "FIX-04 cambio contenuto CCSS aggiorna hash e invalida AcquisitionKey");

            // 4) UTF-8 BOM CCSS validates cleanly in single read and hashes raw bytes
            var bomSetup = new Setup { Correction = ccssBom };
            var bomRes = Argyll.PrepareCorrection(bomSetup);
            Assert(bomRes.Hash == Local.Hash(File.ReadAllBytes(ccssBom)).Substring(0, 12), "FIX-04 CCSS con UTF-8 BOM gestito in lettura singola");

            // 5) Non-.ccss value (including label format or arbitrary string) throws IOException — NEVER falls back to Q90T.ccss!
            Throws<IOException>(() => Argyll.PrepareCorrection(new Setup { Correction = "OLED_Test.ccss · " + expectedHash1 }));
            Throws<IOException>(() => Argyll.PrepareCorrection(new Setup { Correction = "Q90T" }));
            Throws<IOException>(() => Argyll.PrepareCorrection(new Setup { Correction = "profile.txt" }));
            // Missing .ccss -> IOException
            Throws<IOException>(() => Argyll.PrepareCorrection(new Setup { Correction = Path.Combine(tmpDir, "missing.ccss") }));
            // Invalid CCSS syntax -> FormatException
            Throws<FormatException>(() => Argyll.PrepareCorrection(new Setup { Correction = ccssBad }));

            // 6) Clearing Correction resets CorrectionIdentity so stale identity cannot pollute cache/report
            setup.Correction = "";
            var emptyRes = Argyll.PrepareCorrection(setup);
            Assert(emptyRes.Path == "" && emptyRes.Hash == "" && setup.CorrectionIdentity == "",
                "FIX-04 rimozione correzione azzera CorrectionIdentity");
        }

        static void Fix05DigestV3Tests() {
            // 1) Known Appendix B collision in V2 MUST NOT collide in V3
            Func<Dictionary<string, string>, TvBackupRecord> makeRec = vals => new TvBackupRecord {
                SchemaVersion = 3,
                DeviceId = "X", DeviceIdSource = "Tls",
                DeviceModel = "QE65Q90T", DeviceModelSource = "Tls",
                FirmwareVersion = "1", FirmwareSource = "Tls",
                CertFingerprint = "aa", SignalMode = "HDR10",
                InputSource = "HDMI1", PictureMode = "Movie", GammaMode = "ST.2084",
                Context = "HDMI1|Movie|ST.2084", BackupStage = "complete", JournalState = "backup-complete",
                IsComplete = true,
                Values = vals,
                Wb20Grid = new Dictionary<string, int[]>(StringComparer.Ordinal),
                CmsGrid = new Dictionary<string, int[]>(StringComparer.Ordinal),
                Unreadable = new Dictionary<string, string>(StringComparer.Ordinal),
                NonRestorable = new Dictionary<string, string>(StringComparer.Ordinal)
            };
            var recA = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) {
                { "backlight", "20" }, { "brightness", "0;V.contrast=45" }
            });
            var recB = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) {
                { "backlight", "20" }, { "brightness", "0" }, { "contrast", "45" }
            });
            // Confirm legacy V2 really collides on A vs B (repro)
            recA.SchemaVersion = 2; recB.SchemaVersion = 2;
            Assert(TvBackupRecord.ComputeDigestV2(recA) == TvBackupRecord.ComputeDigestV2(recB),
                "FIX-05 repro collisione V2 Appendice B");
            // Confirm V3 separates A vs B cleanly
            recA.SchemaVersion = 3; recB.SchemaVersion = 3;
            Assert(!TvBackupRecord.CanonicalPayloadV3(recA).SequenceEqual(TvBackupRecord.CanonicalPayloadV3(recB)) &&
                TvBackupRecord.ComputeDigestV3(recA) != TvBackupRecord.ComputeDigestV3(recB),
                "FIX-05 Digest V3 elimina collisione Appendice B");

            // 2) Structural injectivity: null vs empty string, null map vs empty map, null array vs empty array, boundary shifts
            var baseRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "k", "" } });
            var nullValRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "k", null } });
            Assert(TvBackupRecord.ComputeDigestV3(baseRec) != TvBackupRecord.ComputeDigestV3(nullValRec),
                "FIX-05 V3 distingue valore stringa vuota vs null");

            var metaEmpty = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            metaEmpty.DeviceId = "";
            var metaNull = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            metaNull.DeviceId = null;
            Assert(TvBackupRecord.ComputeDigestV3(metaEmpty) != TvBackupRecord.ComputeDigestV3(metaNull),
                "FIX-05 V3 distingue metadato stringa vuota vs null");

            var emptyMapRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            var nullMapRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            nullMapRec.Wb20Grid = null;
            Assert(TvBackupRecord.ComputeDigestV3(emptyMapRec) != TvBackupRecord.ComputeDigestV3(nullMapRec),
                "FIX-05 V3 distingue dizionario vuoto vs null");

            var nullArrRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            nullArrRec.Wb20Grid["5%"] = null;
            var emptyArrRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            emptyArrRec.Wb20Grid["5%"] = new int[0];
            var zeroArrRec = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            zeroArrRec.Wb20Grid["5%"] = new[] { 0 };
            string dNullArr = TvBackupRecord.ComputeDigestV3(nullArrRec);
            string dEmptyArr = TvBackupRecord.ComputeDigestV3(emptyArrRec);
            string dZeroArr = TvBackupRecord.ComputeDigestV3(zeroArrRec);
            Assert(dNullArr != dEmptyArr && dEmptyArr != dZeroArr && dNullArr != dZeroArr,
                "FIX-05 V3 distingue int[] null vs [] vs [0]");

            // Key/value boundary shift and cross-section shift
            var shift1 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "ab", "c" } });
            var shift2 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "a", "bc" } });
            Assert(TvBackupRecord.ComputeDigestV3(shift1) != TvBackupRecord.ComputeDigestV3(shift2),
                "FIX-05 V3 nessuna ambiguità ai confini chiave/valore");

            var sec1 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "WB20.5%", "1,2,3" } });
            var sec2 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal));
            sec2.Wb20Grid["5%"] = new[] { 1, 2, 3 };
            Assert(TvBackupRecord.ComputeDigestV3(sec1) != TvBackupRecord.ComputeDigestV3(sec2),
                "FIX-05 V3 nessuna ambiguità tra sezioni Values e Wb20Grid");

            // Unpaired UTF-16 surrogate rejected cleanly (no silent U+FFFD collision)
            var badUtf16 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "k", "\uD800" } });
            Throws<EncoderFallbackException>(() => TvBackupRecord.ComputeDigestV3(badUtf16));

            // 3) Insertion-order permutation invariance
            var perm1 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "z", "1" }, { "a", "2" }, { "m", "3" } });
            var perm2 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "m", "3" }, { "z", "1" }, { "a", "2" } });
            perm1.Wb20Grid["100%"] = new[] { 1, 2, 3 }; perm1.Wb20Grid["5%"] = new[] { -1, 0, 1 };
            perm2.Wb20Grid["5%"] = new[] { -1, 0, 1 }; perm2.Wb20Grid["100%"] = new[] { 1, 2, 3 };
            Assert(TvBackupRecord.ComputeDigestV3(perm1) == TvBackupRecord.ComputeDigestV3(perm2),
                "FIX-05 V3 invariante all'ordine di inserimento");

            // 4) 10,000 randomized stress records with delimiters (; = | : \n \0) and Unicode -> 0 collisions
            var rng = new Random(20261219);
            string[] alphabet = { "a", "b", ";", "=", "|", ":", "\n", "\r", "\0", "V.", "WB20.", "·", "à", "€", "\U0001F4FA" };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 10000; i++) {
                var vals = new Dictionary<string, string>(StringComparer.Ordinal);
                vals["id"] = i.ToString(CultureInfo.InvariantCulture);
                int pairs = rng.Next(1, 5);
                for (int j = 0; j < pairs; j++) {
                    string k = alphabet[rng.Next(alphabet.Length)] + alphabet[rng.Next(alphabet.Length)] + j;
                    string v = alphabet[rng.Next(alphabet.Length)] + alphabet[rng.Next(alphabet.Length)] + alphabet[rng.Next(alphabet.Length)];
                    vals[k] = v;
                }
                var rr = makeRec(vals);
                rr.DeviceModel = alphabet[rng.Next(alphabet.Length)] + i;
                if (!seen.Add(TvBackupRecord.ComputeDigestV3(rr))) {
                    throw new Exception("FIX-05 collisione inattesa su record random #" + i);
                }
            }
            Assert(seen.Count == 10000, "FIX-05 10.000 record random con delimitatori e Unicode: 0 collisioni");

            // 5) Explicit rejection of unknown schema versions (v4, v99, -1) — never interpreted as V3
            var v4 = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "backlight", "10" } });
            v4.SchemaVersion = 4;
            Throws<InvalidDataException>(() => TvBackupRecord.ComputeDigest(v4));
            var vNeg = makeRec(new Dictionary<string, string>(StringComparer.Ordinal) { { "backlight", "10" } });
            vNeg.SchemaVersion = -1;
            Throws<InvalidDataException>(() => TvBackupRecord.ComputeDigest(vNeg));
            string tmpDir = Local.Folder(@"verifiche\fix05-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string v4Path = Path.Combine(tmpDir, "future-v4.json");
            v4.Digest = "0000000000000000000000000000000000000000000000000000000000000000";
            File.WriteAllText(v4Path, new JavaScriptSerializer().Serialize(v4), new UTF8Encoding(false));
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "tok", "CERT_V3");
            tv.SetWriteUnlocked(true);
            Throws<InvalidDataException>(() => tv.LoadBackup(v4Path));
            Throws<InvalidDataException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(v4, null, false, true));

            // 6) Immutable W0.4 legacy V1 & V2 fixtures: LoadBackup stays strictly read-only, verifies, and restores cleanly!
            string fixDir = Path.Combine(Local.Root, @"tests\fixtures\backups-v2");
            string sdrV2Path = Path.Combine(fixDir, "synthetic-sdr-complete-v2.json");
            string hdrV2Path = Path.Combine(fixDir, "synthetic-hdr10-complete-v2.json");
            string partV2Path = Path.Combine(fixDir, "synthetic-sdr-readonly-partial-v2.json");
            string v1Path = Path.Combine(fixDir, "anonymized-sdr-legacy-v1.json");
            foreach (string fp in new[] { sdrV2Path, hdrV2Path, partV2Path, v1Path }) {
                Assert(File.Exists(fp), "FIX-05 fixture W0.4 presente: " + Path.GetFileName(fp));
                byte[] bytesBefore = File.ReadAllBytes(fp);
                var loaded = tv.LoadBackup(fp);
                byte[] bytesAfter = File.ReadAllBytes(fp);
                Assert(bytesBefore.SequenceEqual(bytesAfter) && !File.Exists(fp + ".prev"),
                    "FIX-05 LoadBackup strettamente read-only su " + Path.GetFileName(fp));
                Assert(loaded != null && !string.IsNullOrEmpty(loaded.Digest),
                    "FIX-05 fixture legacy verificata: " + Path.GetFileName(fp));
            }
            var loadedSdrV2 = tv.LoadBackup(sdrV2Path);
            var loadedHdrV2 = tv.LoadBackup(hdrV2Path);
            Assert(loadedSdrV2.SchemaVersion == 2 && loadedSdrV2.IsComplete && SamsungClient.ComputeMissingExpectedControls(loadedSdrV2).Count == 0,
                "FIX-05 fixture V2 SDR completa valida");
            Assert(loadedHdrV2.SchemaVersion == 2 && loadedHdrV2.IsComplete && SamsungClient.ComputeMissingExpectedControls(loadedHdrV2).Count == 0,
                "FIX-05 fixture V2 HDR10 completa valida");
            // AutoCal gate still accepts verified V2 complete backups (SDR & HDR10)
            SamsungTvControls.ValidateBackupCompleteForCalibration(loadedSdrV2, null, false, true);
            SamsungTvControls.ValidateBackupCompleteForCalibration(loadedHdrV2, null, true, true);
            checks += 2;
            // Full restore + FullCertified verification from immutable V2 SDR fixture
            var mSdr = new FaultableMockQ90T {
                DeviceId = loadedSdrV2.DeviceId,
                DeviceModel = loadedSdrV2.DeviceModel,
                FirmwareVersion = loadedSdrV2.FirmwareVersion
            };
            mSdr.Store["backlight"] = 40;
            mSdr.Store["R-Gain"] = -15;
            var tvSdr = new SamsungClient(mSdr.Handle, "tok", loadedSdrV2.CertFingerprint);
            tvSdr.SetWriteUnlocked(true);
            string sdrCopy = Path.Combine(tmpDir, "sdr-v2-restore-test.json");
            File.Copy(sdrV2Path, sdrCopy);
            int restV2 = tvSdr.RestoreBackup(sdrCopy, CancellationToken.None, null);
            Assert(restV2 >= 2 && tvSdr.LastRestoreVerification != null && tvSdr.LastRestoreVerification.FullCertified &&
                Convert.ToInt32(mSdr.Store["backlight"]) == 13 && Convert.ToInt32(mSdr.Store["R-Gain"]) == 10,
                "FIX-05 RestoreBackup + FullCertified da fixture legacy V2 SDR");

            // 7) New writes always emit V3 and round-trip cleanly
            string v3Path = Path.Combine(tmpDir, "new-v3.json");
            var savedV3 = tv.SaveBackup(v3Path, CancellationToken.None);
            var reloadedV3 = tv.LoadBackup(v3Path);
            Assert(savedV3.SchemaVersion == 3 && reloadedV3.SchemaVersion == 3 &&
                savedV3.Digest == reloadedV3.Digest && reloadedV3.IsComplete,
                "FIX-05 nuovi salvataggi usano SchemaVersion=3 e superano round-trip");
        }

        static void Fix06JournalTests() {
            var ct = CancellationToken.None;
            string tmpDir = Local.Folder(@"verifiche\fix06-" + Guid.NewGuid().ToString("N").Substring(0, 6));

            // 1) Coherence assert in PersistVerifiedBackup blocks contradictory stage vs IsComplete on every write
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "tok", "CERT_J");
            tv.SetWriteUnlocked(true);
            var fullSnap = tv.CaptureFullWithGrids(true, true, null, ct, null);
            var badIncompleteStageComplete = tv.BuildBackupRecord(fullSnap, "complete", true);
            badIncompleteStageComplete.IsComplete = false; // Contradictory: BackupStage=="complete" with IsComplete==false!
            Throws<InvalidOperationException>(() => tv.PersistVerifiedBackup(badIncompleteStageComplete, Path.Combine(tmpDir, "bad1.json")));
            var badCompleteWrongStage = tv.BuildBackupRecord(fullSnap, "complete", true);
            badCompleteWrongStage.BackupStage = "pre-grid-probe"; // Contradictory: IsComplete==true with stage!="complete"!
            Throws<InvalidOperationException>(() => tv.PersistVerifiedBackup(badCompleteWrongStage, Path.Combine(tmpDir, "bad2.json")));

            // 2) Inventory governs completeness (never deduced solely from stage name)
            var snapMissing = tv.CaptureFullWithGrids(true, true, null, ct, null);
            snapMissing.CmsGrid.Remove("Cyan");
            var builtMissing = tv.BuildBackupRecord(snapMissing, "complete", true);
            Assert(!builtMissing.IsComplete && builtMissing.BackupStage == "incomplete" && builtMissing.JournalState == "incomplete",
                "FIX-06 inventario incompleto declassa sempre IsComplete=false e BackupStage=incomplete");
            Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(builtMissing, null, false, true));

            // 3) Pre-grid-probe journal is explicitly incomplete and blocks AutoCal gate
            var cfg = new Setup { Hdr = false, Multipoint = true };
            var ctrlPre = new SamsungTvControls(tv, cfg, ct);
            string preJournal = Path.Combine(tmpDir, "pre-journal.json");
            ctrlPre.SetJournalPath(preJournal);
            var loadedPre = tv.LoadBackup(preJournal);
            Assert(!loadedPre.IsComplete && loadedPre.BackupStage == "pre-grid-probe" && loadedPre.JournalState == "pre-grid-probe",
                "FIX-06 journal pre-grid-probe marcato incompleto con stage coerente");
            Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(loadedPre, null, false, true));

            // 4) Crash during PrepareForCalibration leaves incomplete pre-grid-probe journal (never stage="complete")
            var mCrashPre = new FaultableMockQ90T();
            var tvCrashPre = new SamsungClient(mCrashPre.Handle, "tok", "CERT_J");
            tvCrashPre.SetWriteUnlocked(true);
            var ctrlCrashPre = new SamsungTvControls(tvCrashPre, cfg, ct);
            mCrashPre.OnBeforeCall = (meth, p, isW) => {
                if (meth == "WB20P.IntervalControl" && isW && p.ContainsKey("WB20P.Interval") && Convert.ToString(p["WB20P.Interval"]) == "25%") {
                    mCrashPre.OnBeforeCall = (m2, p2, w2) => { throw new SocketException((int)SocketError.ConnectionReset); };
                    throw new SocketException((int)SocketError.ConnectionReset);
                }
                return null;
            };
            string crashPrePath = Path.Combine(tmpDir, "crash-pre-journal.json");
            Throws<SocketException>(() => ctrlCrashPre.PrepareForCalibration(null, crashPrePath, null));
            mCrashPre.OnBeforeCall = null;
            var jCrashPre = tvCrashPre.LoadBackup(crashPrePath);
            Assert(!jCrashPre.IsComplete && jCrashPre.BackupStage != "complete" && jCrashPre.BackupStage == "pre-grid-probe",
                "FIX-06 crash durante acquisizione griglia lascia journal incompleto e stage != complete");
            Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(jCrashPre, null, false, true));

            // 5) Crash during WB20 activation and normal completion distinguish operational JournalState from complete pre-cal inventory
            var mStage = new FaultableMockQ90T();
            var tvStage = new SamsungClient(mStage.Handle, "tok", "CERT_J");
            tvStage.SetWriteUnlocked(true);
            using (var rep = new Report(cfg, "FIX-06 Stage Journal")) {
                var ctrlStage = new SamsungTvControls(tvStage, cfg, ct);
                var tx = new Transaction(ctrlStage, ctrlStage.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                string jPath = rep.FileName("tv-journal.json");
                var jAfterPreCal = tvStage.LoadBackup(jPath);
                Assert(jAfterPreCal.IsComplete && jAfterPreCal.BackupStage == "complete" && jAfterPreCal.JournalState == "backup-complete",
                    "FIX-06 journal dopo PrepareForCalibration è complete con JournalState=backup-complete");

                // Inject crash right during WB20 activation (after WAL write & WB20PointMode=On, before completion)
                mStage.OnBeforeCall = (meth, p, isW) => {
                    if (isW && meth == "WB20P.IntervalControl" && p.ContainsKey("WB20P.Interval") && Convert.ToString(p["WB20P.Interval"]) == "10%") {
                        throw new SocketException((int)SocketError.ConnectionReset);
                    }
                    return null;
                };
                Throws<SocketException>(() => tx.PrepareStage(true, false));
                mStage.OnBeforeCall = null;
                var jMidWb20 = tvStage.LoadBackup(jPath);
                Assert(jMidWb20.IsComplete && jMidWb20.BackupStage == "complete" && jMidWb20.JournalState == "wb20-activating",
                    "FIX-06 crash durante attivazione WB20 registra JournalState=wb20-activating preservando inventario completo");

                // Now normal completion of CMS activation
                tx.PrepareStage(false, true);
                var jAfterCms = tvStage.LoadBackup(jPath);
                Assert(jAfterCms.IsComplete && jAfterCms.BackupStage == "complete" && jAfterCms.JournalState == "cms-active",
                    "FIX-06 completamento attivazione CMS registra JournalState=cms-active");

                tx.Restore(tx.Original);
                Assert(tx.LastRestoreCertified, "FIX-06 rollback dopo test journal certificato");
                rep.Complete("OK");
            }
        }

        static void Fix07IdentityTests() {
            var ct = CancellationToken.None;
            string tmpDir = Local.Folder(@"verifiche\fix07-" + Guid.NewGuid().ToString("N").Substring(0, 6));

            // 1) Full TLS identity: provenance persisted in V3 record and protected by V3 digest
            var mTls = new FaultableMockQ90T();
            var tvTls = new SamsungClient(mTls.Handle, "tok", "CERT_TLS_REAL");
            tvTls.SetWriteUnlocked(true);
            var idTls = tvTls.ReadDeviceIdentity(ct);
            Assert(idTls.FullyTlsVerified && idTls.DeviceIdSource == IdentitySource.Tls &&
                idTls.ModelSource == IdentitySource.Tls && idTls.FirmwareSource == IdentitySource.Tls,
                "FIX-07 identità completa da TLS :1516 marcata FullyTlsVerified");
            string tlsBkpPath = Path.Combine(tmpDir, "tls-full.json");
            var tlsBkp = tvTls.SaveBackup(tlsBkpPath, ct);
            Assert(tlsBkp.DeviceIdSource == "Tls" && tlsBkp.DeviceModelSource == "Tls" && tlsBkp.FirmwareSource == "Tls",
                "FIX-07 provenienza TLS persistita nel backup V3");
            // Tampering provenance field in JSON breaks V3 SHA-256 digest!
            string tamperedProv = Path.Combine(tmpDir, "tls-tampered-prov.json");
            File.WriteAllText(tamperedProv, File.ReadAllText(tlsBkpPath).Replace("\"DeviceIdSource\":\"Tls\"", "\"DeviceIdSource\":\"Http8001\""), new UTF8Encoding(false));
            Throws<InvalidDataException>(() => tvTls.LoadBackup(tamperedProv));

            // 2) Q90T firmware without getDeviceInformation over TLS (-32601) + HTTP :8001 informational data
            var mQ90NoTlsInfo = new FaultableMockQ90T();
            mQ90NoTlsInfo.OnBeforeCall = (meth, p, isW) => {
                if (meth == "getDeviceInformation") throw new UnsupportedRead(meth, -32601);
                return null;
            };
            var tvQ90 = new SamsungClient(mQ90NoTlsInfo.Handle, "tok", "CERT_Q90T_1516");
            tvQ90.CustomHttp8001Provider = _ => @"{""device"":{""id"":""UUID-FROM-8001"",""modelName"":""QE65Q90TATXZT"",""OS"":""Tizen""}}";
            tvQ90.SetWriteUnlocked(true);
            var id8001 = tvQ90.ReadDeviceIdentity(ct);
            Assert(!id8001.FullyTlsVerified && id8001.HasTlsCert && id8001.HasAnyTlsIdentity &&
                id8001.DeviceIdSource == IdentitySource.Http8001 && id8001.ModelSource == IdentitySource.Http8001 &&
                id8001.FirmwareSource == IdentitySource.Http8001 && id8001.Summary.Contains("8001 unverified"),
                "FIX-07 dati HTTP :8001 marcati esplicitamente Http8001/unverified, CertFingerprint TLS preservato");
            var snap8001 = tvQ90.CaptureStructured(false, ct, null);
            Assert(snap8001.ReportText.Contains("HTTP:8001 unverified"), "FIX-07 report marca provenienza HTTP:8001 come unverified");

            string q90BkpPath = Path.Combine(tmpDir, "q90-cert-only.json");
            var q90Bkp = tvQ90.SaveBackup(q90BkpPath, ct);
            Assert(q90Bkp.DeviceIdSource == "Http8001" && q90Bkp.CertFingerprint == "CERT_Q90T_1516",
                "FIX-07 backup Q90T senza getDeviceInformation su 1516 registra provenienza Http8001 e cert TLS");
            // AutoCal gate accepts Q90T backup authenticated by TLS CertFingerprint (no extra popup required)
            SamsungTvControls.ValidateBackupCompleteForCalibration(q90Bkp, null, false, true);
            checks++;

            // Attacker spoofs different DUID/model on HTTP :8001 -> purely informational, valid TLS CertFingerprint still succeeds
            tvQ90.CustomHttp8001Provider = _ => @"{""device"":{""id"":""SPOOFED-DUID"",""modelName"":""SPOOFED-TV"",""OS"":""FakeOS""}}";
            mQ90NoTlsInfo.Store["backlight"] = 20;
            int restQ90 = tvQ90.RestoreBackup(q90BkpPath, ct, null);
            Assert(restQ90 >= 1 && tvQ90.LastRestoreVerification.FullCertified && Convert.ToInt32(mQ90NoTlsInfo.Store["backlight"]) == 13,
                "FIX-07 compatibilità Q90T: spoofing HTTP :8001 non influisce sul gate TLS quando CertFingerprint coincide");

            // Attacker spoofs MATCHING DUID/model on HTTP :8001 but has WRONG TLS cert -> HARD BLOCK (0 writes!)
            var tvWrongCert = new SamsungClient(mQ90NoTlsInfo.Handle, "tok", "CERT_ATTACKER");
            tvWrongCert.CustomHttp8001Provider = _ => @"{""device"":{""id"":""UUID-FROM-8001"",""modelName"":""QE65Q90TATXZT"",""OS"":""Tizen""}}";
            tvWrongCert.SetWriteUnlocked(true);
            int beforeWrong = mQ90NoTlsInfo.WriteCount;
            Throws<InvalidOperationException>(() => tvWrongCert.RestoreBackup(q90BkpPath, ct, null));
            Assert(mQ90NoTlsInfo.WriteCount == beforeWrong, "FIX-07 DUID spoofato su :8001 con certificato TLS diverso bloccato (0 scritture)");

            // 3) No silent downgrade: missing TLS cert AND missing TLS getDeviceInformation (only :8001 spoofed) -> BLOCKED!
            var tvNoTlsAtAll = new SamsungClient(mQ90NoTlsInfo.Handle, "tok", "");
            tvNoTlsAtAll.CustomHttp8001Provider = _ => @"{""device"":{""id"":""UUID-Q90T-001"",""modelName"":""QE65Q90TATXZT"",""OS"":""Tizen""}}";
            tvNoTlsAtAll.SetWriteUnlocked(true);
            string noTlsBkpPath = Path.Combine(tmpDir, "no-tls-backup.json");
            var noTlsBkp = tvNoTlsAtAll.SaveBackup(noTlsBkpPath, ct);
            Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(noTlsBkp, null, false, true));
            int beforeNoTls = mQ90NoTlsInfo.WriteCount;
            Throws<InvalidOperationException>(() => tvNoTlsAtAll.RestoreBackup(noTlsBkpPath, ct, null));
            Assert(mQ90NoTlsInfo.WriteCount == beforeNoTls, "FIX-07 nessun downgrade silenzioso senza identità TLS (AutoCal e Restore bloccati, 0 scritture)");

            // 4) TLS-verified backup rejects live TV that only supplies matching DeviceId over HTTP :8001 (no TLS downgrade of DeviceId!)
            var tvDowngrade = new SamsungClient(mQ90NoTlsInfo.Handle, "tok", "CERT_TLS_REAL");
            tvDowngrade.CustomHttp8001Provider = _ => @"{""device"":{""id"":""UUID-Q90T-001"",""modelName"":""QE65Q90TATXZT"",""OS"":""T-NKMDEUC-2505.1""}}";
            tvDowngrade.SetWriteUnlocked(true);
            int beforeDg = mQ90NoTlsInfo.WriteCount;
            Throws<InvalidOperationException>(() => tvDowngrade.RestoreBackup(tlsBkpPath, ct, null));
            Assert(mQ90NoTlsInfo.WriteCount == beforeDg, "FIX-07 backup con DeviceId TLS rifiuta DeviceId spoofato da HTTP :8001 (0 scritture)");

            // 5) Legacy V2 fixture: missing provenance is classified Unknown (NEVER Tls), blocks on contradicting TLS DeviceId or wrong cert, works on Q90T with matching cert!
            string sdrV2Fixture = Path.Combine(Local.Root, @"tests\fixtures\backups-v2\synthetic-sdr-complete-v2.json");
            var v2Rec = tvTls.LoadBackup(sdrV2Fixture);
            Assert(TvBackupRecord.ParseIdentitySource(v2Rec.DeviceIdSource, v2Rec.SchemaVersion) == IdentitySource.Unknown &&
                TvBackupRecord.ParseIdentitySource(v2Rec.DeviceModelSource, v2Rec.SchemaVersion) == IdentitySource.Unknown,
                "FIX-07 backup legacy V2 classificato come provenienza Unknown (mai automaticamente TLS)");
            // Legacy V2 on Q90T without getDeviceInformation over TLS, matching CertFingerprint -> allowed!
            var tvV2Q90 = new SamsungClient(mQ90NoTlsInfo.Handle, "tok", v2Rec.CertFingerprint);
            tvV2Q90.CustomHttp8001Provider = _ => @"{""device"":{""id"":""DIFFERENT-8001"",""modelName"":""DIFFERENT-MODEL""}}";
            tvV2Q90.SetWriteUnlocked(true);
            tvV2Q90.ValidateBackupIdentityAndContext(v2Rec, ct);
            checks++;
            // Legacy V2 on TV returning contradicting TLS DeviceId -> blocked!
            var mOtherTls = new FaultableMockQ90T { DeviceId = "UUID-CONTRADICT-TLS" };
            var tvV2Contra = new SamsungClient(mOtherTls.Handle, "tok", v2Rec.CertFingerprint);
            Throws<InvalidOperationException>(() => tvV2Contra.ValidateBackupIdentityAndContext(v2Rec, ct));
            // Legacy V2 on TV with no TLS identity at all -> blocked!
            Throws<InvalidOperationException>(() => tvNoTlsAtAll.ValidateBackupIdentityAndContext(v2Rec, ct));
        }

        static void Fix08RollbackTests() {
            var ct = CancellationToken.None;
            var cfg = new Setup { Hdr = false, Multipoint = true };

            // 1) Operation-sized sequential phase budgets scale independently with operation counts
            int rSmall = SamsungClient.ComputeRestorePhaseTimeoutMs(2, 0, 0);
            int rFull = SamsungClient.ComputeRestorePhaseTimeoutMs(8, 20, 6);
            int vSmall = SamsungClient.ComputeVerifyPhaseTimeoutMs(22, 0, 0);
            int vFull = SamsungClient.ComputeVerifyPhaseTimeoutMs(22, 20, 6);
            Assert(rSmall >= SamsungClient.MinRestorePhaseTimeoutMs && rFull > rSmall + 100000 &&
                vSmall >= SamsungClient.MinVerifyPhaseTimeoutMs && vFull > vSmall + 50000,
                "FIX-08 budget fasi restore e verifica dimensionati sul numero reale di operazioni");

            // 2) Divergent targets vs verified pre-cal backup -> ZERO writes sent, honest report, safe on-disk recovery path works!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, "tok", "CERT_R8");
                tv.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "FIX-08 Divergent Targets")) {
                    var ctrl = new SamsungTvControls(tv, cfg, ct);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 20); // Modify R-Gain 10 -> 20
                    int[] forgedTargets = (int[])tx.Original.Clone();
                    forgedTargets[0] = 33; // Diverges from verified backup (10)!
                    int writesBefore = m.WriteCount;
                    InvalidOperationException caught = null;
                    try { ctrl.RestoreState(forgedTargets, rep.Log); }
                    catch (InvalidOperationException ex) { caught = ex; }
                    Assert(caught != null && m.WriteCount == writesBefore,
                        "FIX-08 discordanza targetValues vs backup verificato blocca con 0 scritture inviate");
                    Assert(caught.Message.Contains(ctrl.AuthoritativeBackupPath) &&
                        tv.LastRestoreVerification != null && !tv.LastRestoreVerification.Certified &&
                        tv.LastRestoreVerification.Mismatches.Count > 0 &&
                        !string.IsNullOrEmpty(tv.LastRestoreVerification.RecoveryGuidance) &&
                        File.Exists(rep.FileName("restore-verification.json")),
                        "FIX-08 discordanza pubblica restore-verification.json e fornisce percorso sicuro di recupero su disco");
                    // Verify the operator's safe recovery path actually restores TV to FullCertified!
                    int recCount = ctrl.RecoverFromVerifiedBackup(rep.Log);
                    Assert(recCount >= 1 && Convert.ToInt32(m.Store["R-Gain"]) == 10 &&
                        tv.LastRestoreVerification != null && tv.LastRestoreVerification.FullCertified,
                        "FIX-08 RecoverFromVerifiedBackup ripristina il TV dal backup verificato a FullCertified");
                    rep.Complete("OK");
                }
            }

            // 3) Restore budget exhausted mid-write: distinguishes Interrupted vs NotAttempted, preserves CMS toggle cleanup,
            //    and runs sequential verification phase with its own fresh timer!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, "tok", "CERT_R8");
                tv.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "FIX-08 Cancel & Sequential Verify")) {
                    var ctrl = new SamsungTvControls(tv, cfg, ct);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 20); // R-Gain
                    tx.Set(1, 5);  // G-Gain
                    tx.Set(2, 4);  // B-Gain
                    tx.Set(7, 2);  // brightness
                    tx.PrepareStage(false, true); // Activates colorSpace=Custom
                    tx.Set(8, 40); // CMS Red R
                    tx.Set(11, 55); // CMS Green R

                    ctrl.OverrideRestoreBudgetMs = 80;
                    ctrl.OverrideVerifyBudgetMs = 20000;
                    bool stalledOnce = false;
                    m.OnBeforeCall = (meth, p, isW) => {
                        if (!stalledOnce && isW && meth == "WB2PointControl" && p.ContainsKey("G-Gain") && Convert.ToInt32(p["G-Gain"]) == 0) {
                            stalledOnce = true;
                            Thread.Sleep(130); // Force restoreCts to expire mid-G-Gain restore write (5 -> 0)!
                        }
                        return null;
                    };
                    IOException cancelEx = null;
                    try { tx.Restore(tx.Original); }
                    catch (IOException ex) { cancelEx = ex; }
                    m.OnBeforeCall = null;

                    var vrep = tv.LastRestoreVerification;
                    Assert(cancelEx != null && cancelEx.Message.Contains("budget") && !tx.LastRestoreCertified,
                        "FIX-08 timeout fase restore lancia eccezione esplicita distinta da mismatch e non certifica");
                    Assert(vrep != null && vrep.Level == RestoreCertificationLevel.NotCertified && !vrep.Certified && vrep.Cancelled,
                        "FIX-08 report marca Cancelled=true e NotCertified");
                    Assert(vrep.Interrupted.Contains("G-Gain"),
                        "FIX-08 G-Gain in corso al timeout classificato in Interrupted (possibile scrittura inviata)");
                    Assert(vrep.NotAttempted.Contains("B-Gain") && vrep.NotAttempted.Contains("brightness") &&
                        vrep.NotAttempted.Contains("CMS Red") && vrep.NotAttempted.Contains("CMS Green") &&
                        !vrep.NotAttempted.Contains("G-Gain"),
                        "FIX-08 controlli successivi mai avviati classificati in NotAttempted distinti da Interrupted");
                    Assert(Convert.ToString(m.Store["colorSpace"]) == "Auto",
                        "FIX-08 pulizia selettore/toggle colorSpace->Auto NON sacrificata allo scadere del budget restore");
                    Assert(ctrl.LastRestorePhaseEndedUtc.HasValue && ctrl.LastVerifyPhaseStartedUtc.HasValue &&
                        ctrl.LastVerifyPhaseStartedUtc.Value >= ctrl.LastRestorePhaseEndedUtc.Value &&
                        vrep.CheckedCount > 0 && vrep.Mismatches.Count > 0,
                        "FIX-08 verifica finale gira sequenzialmente col proprio budget fresco anche dopo timeout restore");
                    string verJson = File.ReadAllText(rep.FileName("restore-verification.json"));
                    Assert(verJson.Contains("\"Cancelled\":true") && verJson.Contains("NotAttempted") && verJson.Contains("Interrupted"),
                        "FIX-08 restore-verification.json persiste Cancelled, Interrupted e NotAttempted");

                    // Safe recovery from verified on-disk backup finishes clean restoration!
                    ctrl.RecoverFromVerifiedBackup(rep.Log);
                    Assert(tv.LastRestoreVerification.FullCertified &&
                        Convert.ToInt32(m.Store["B-Gain"]) == -2 && m.Cms["Red"][0] == 35 && m.Cms["Green"][0] == 50,
                        "FIX-08 recupero successivo da backup verificato riporta tutto a FullCertified");
                    rep.Complete("OK");
                }
            }

            // 4) Pre-write mode activation drop (WB20PointMode=Off never switched On on TV) -> RestoreState selector cleanup handles safely!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, "tok", "CERT_R8");
                tv.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "FIX-08 Pre-Write WB20 Activation Drop")) {
                    var ctrl = new SamsungTvControls(tv, cfg, ct);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    m.OnBeforeCall = (meth, p, isW) => {
                        if (isW && meth == "WB20PointModeControl") throw new SocketException((int)SocketError.ConnectionReset);
                        return null;
                    };
                    Throws<SocketException>(() => tx.PrepareStage(true, false));
                    m.OnBeforeCall = null;
                    Assert(Convert.ToString(m.Store["WB20PointMode"]) == "Off", "FIX-08 WB20 rimasto Off dopo drop pre-write");
                    tx.Restore(tx.Original);
                    Assert(tx.LastRestoreCertified && tv.LastRestoreVerification.FullCertified &&
                        !tv.LastRestoreVerification.Cancelled && tv.LastRestoreVerification.NotAttempted.Count == 0 &&
                        tv.LastRestoreVerification.Interrupted.Count == 0,
                        "FIX-08 rollback dopo drop pre-write WB20 non fallisce sul selettore inattivo e certifica FullCertified");
                    rep.Complete("OK");
                }
            }

            // 5) Happy path multi-stage restore: RestoredSnapshot.Take(8) == Original.Take(8) and clean report
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, "tok", "CERT_R8");
                tv.SetWriteUnlocked(true);
                using (var rep = new Report(cfg, "FIX-08 Happy Path")) {
                    var ctrl = new SamsungTvControls(tv, cfg, ct);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 15);
                    tx.Set(6, 1);
                    tx.PrepareStage(true, true);
                    tx.Set(8, 42);
                    tx.Set(26, 8);
                    tx.Restore(tx.Original);
                    Assert(tx.LastRestoreCertified && ctrl.RestoredSnapshot.Take(8).SequenceEqual(tx.Original.Take(8)) &&
                        !tv.LastRestoreVerification.Cancelled && tv.LastRestoreVerification.NotAttempted.Count == 0 &&
                        tv.LastRestoreVerification.Interrupted.Count == 0,
                        "FIX-08 happy path restore integrale con RestoredSnapshot coerente");
                    rep.Complete("OK");
                }
            }
        }

        static void Fix09TlsPinTests() {
            string tmpDir = Local.Folder(@"verifiche\fix09-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string storePath = Path.Combine(tmpDir, "tv-pins.ini");
            string certA = new string('A', 64);
            string certB = new string('B', 64);
            const string host = "192.168.1.100";

            // 1) First-time TOFU: requires pairing + user confirmation; rejected if non-pair or user declines
            var c1 = new SamsungClient(host) { PinStorePath = storePath };
            TlsCertificateMismatchException mm;
            Exception stErr;
            int promptCount = 0;
            // Non-pair call with no stored pin -> rejected (never TOFU outside Pair!)
            Assert(!c1.ValidateServerCertificate(certA, false, false, _ => { promptCount++; return true; }, out mm, out stErr) &&
                promptCount == 0 && string.IsNullOrEmpty(c1.CertFingerprint) && !File.Exists(storePath),
                "FIX-09 nessun TOFU al di fuori del pairing esplicito");
            // User declines TOFU -> rejected, nothing persisted
            Assert(!c1.ValidateServerCertificate(certA, true, false, _ => { promptCount++; return false; }, out mm, out stErr) &&
                promptCount == 1 && string.IsNullOrEmpty(c1.CertFingerprint) && !File.Exists(storePath),
                "FIX-09 rifiuto TOFU non salva pin né inizializza memoria");
            // User accepts first-time TOFU -> saved atomically to INI store & initialized in memory
            Assert(c1.ValidateServerCertificate(certA, true, false, _ => { promptCount++; return true; }, out mm, out stErr) &&
                promptCount == 2 && c1.CertFingerprint == certA && mm == null && stErr == null &&
                TlsPinStore.GetPin(host, storePath) == certA,
                "FIX-09 primo TOFU accettato persiste pin atomicamente e inizializza pin in memoria");

            // 2) Simulated app restart (fresh SamsungClient): loads pin from store, NO prompt, initializes in-memory CertFingerprint!
            var c2 = new SamsungClient(host) { PinStorePath = storePath };
            Assert(string.IsNullOrEmpty(c2.CertFingerprint), "FIX-09 nuovo client parte con pin in memoria vuoto prima dell'handshake");
            int restartPrompts = 0;
            Assert(c2.ValidateServerCertificate(certA, true, false, _ => { restartPrompts++; return true; }, out mm, out stErr) &&
                restartPrompts == 0 && c2.CertFingerprint == certA && mm == null && stErr == null,
                "FIX-09 riavvio app carica pin persistito senza prompt e inizializza CertFingerprint in memoria");
            // Subsequent non-pair RPC with matching cert also succeeds without prompt
            Assert(c2.ValidateServerCertificate(certA, false, false, null, out mm, out stErr) && c2.CertFingerprint == certA,
                "FIX-09 chiamate successive con stesso certificato confermate contro pin persistito");

            // 3) Different certificate presented -> HARD FAIL, NO automatic re-TOFU, confirmCert NOT called, stored pin unchanged!
            var c3 = new SamsungClient(host) { PinStorePath = storePath };
            int spoofPrompts = 0;
            Assert(!c3.ValidateServerCertificate(certB, true, false, _ => { spoofPrompts++; return true; }, out mm, out stErr) &&
                spoofPrompts == 0 && mm != null && mm.ExpectedFingerprint == certA && mm.ObservedFingerprint == certB &&
                string.IsNullOrEmpty(c3.CertFingerprint) && TlsPinStore.GetPin(host, storePath) == certA,
                "FIX-09 certificato diverso rifiutato (hard fail, zero ri-TOFU automatico, pin su disco intatto)");

            // 4) Explicit certificate rotation procedure: wrong old fingerprint rejected; matching old + new approved updates store + memory!
            Throws<InvalidOperationException>(() => c3.RotatePinnedCertificate(new string('F', 64), certB));
            Throws<ArgumentException>(() => c3.RotatePinnedCertificate(certA, certA));
            c3.RotatePinnedCertificate(certA, certB);
            Assert(c3.CertFingerprint == certB && TlsPinStore.GetPin(host, storePath) == certB,
                "FIX-09 rotazione esplicita aggiorna pin su disco e in memoria");
            // Old certA is now rejected on a fresh client, new certB succeeds without prompt!
            var c4 = new SamsungClient(host) { PinStorePath = storePath };
            Assert(!c4.ValidateServerCertificate(certA, true, false, _ => true, out mm, out stErr) && mm != null && mm.ExpectedFingerprint == certB,
                "FIX-09 vecchio certificato rifiutato dopo rotazione esplicita");
            Assert(c4.ValidateServerCertificate(certB, true, false, _ => { throw new Exception("No prompt expected"); }, out mm, out stErr) &&
                c4.CertFingerprint == certB,
                "FIX-09 nuovo certificato dopo rotazione accettato senza ri-TOFU e inizializzato in memoria");

            // 5) Corrupt / tampered / empty pin store -> FAIL-CLOSED with explicit error, NEVER falls back to TOFU!
            foreach (string corruptContent in new[] {
                "",
                "garbage without header",
                "[unknown]\n192.168.1.100=" + certA + "\n",
                "[pins]\n192.168.1.100=NOT_VALID_HEX\n",
                "[pins]\n999.999.999.999=" + certA + "\n",
                "[pins]\n192.168.1.100=" + certA + "\n192.168.1.100=" + certB + "\n"
            }) {
                string corruptPath = Path.Combine(tmpDir, "corrupt-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".ini");
                File.WriteAllText(corruptPath, corruptContent, new UTF8Encoding(false));
                Throws<InvalidDataException>(() => TlsPinStore.GetPin(host, corruptPath));
                Throws<InvalidDataException>(() => TlsPinStore.SavePin(host, certA, corruptPath));
                var cBad = new SamsungClient(host) { PinStorePath = corruptPath };
                int badPrompts = 0;
                Assert(!cBad.ValidateServerCertificate(certA, true, false, _ => { badPrompts++; return true; }, out mm, out stErr) &&
                    badPrompts == 0 && stErr is InvalidDataException && string.IsNullOrEmpty(cBad.CertFingerprint),
                    "FIX-09 archivio pin corrotto fallisce chiuso senza fallback TOFU");
            }

            // 6) Verify .gitignore excludes certs/ so no TV pin or IP is ever published to GitHub
            string gitIgnore = File.ReadAllText(Path.Combine(Local.Root, ".gitignore"));
            Assert(gitIgnore.Contains("certs/"), "FIX-09 .gitignore esclude certs/ dalla pubblicazione Git");
        }

        static void HardwareDriverTests() {
            Near(Argyll.Parse(" Result is XYZ: 1.1 2.2e+1 3.3, Yxy: ...").Y, 22);
            Near(Argyll.Detect("  3 = 'usb: Datacolor Spyder5'"), 3);
            var multi = Argyll.DetectAll("  1 = 'hid:/bus0/dev1 (X-Rite i1 DisplayPro, ColorMunki Display)'\n  2 = 'usb: Datacolor Spyder5'\n");
            Assert(multi.Count == 2 && multi[0].Port == 1 && multi[1].IsSpyder5, "multi-meter detect");
            Throws<IOException>(() => Argyll.Detect("No device"));
            Throws<InvalidDataException>(() => Argyll.Parse("Saturated"));
            Throws<InvalidDataException>(() => Argyll.Parse("Instrument needs a calibration"));
            Throws<InvalidDataException>(() => Argyll.Parse("Result is XYZ: NaN 3 4"));
            Throws<TimeoutException>(() => Argyll.Deadline(4000, 3000, CancellationToken.None));

            Throws<ArgumentException>(() => new SamsungClient("8.8.8.8"));
            var identity = SamsungClient.ModelInfo(@"{""device"":{""modelName"":""QE65Q90TATXZT"",""PowerState"":""on"",""serial"":""private""}}");
            Assert(identity.Contains("QE65Q90TATXZT") && identity.Contains("acceso") && !identity.Contains("private"), "identità Samsung");
            Assert(SamsungClient.ModelInfo("[]").Contains("non riconosciuto"), "risposta modello inattesa");
            Assert(SamsungProtocol.IsValidWb20Interval("35%") && SamsungProtocol.IsValidWb20Interval("35") && !SamsungProtocol.IsValidWb20Interval("33%"), "WB20 interval regex");

            Throws<IOException>(() => Local.PathOf(@"..\outside"));
            var r = string.Join(",", Enumerable.Repeat("1.020000E-03", 401));
            string spec = Spectrum.ConvertCsv(string.Join("\n", Enumerable.Repeat(r, 4)));
            Near(Spectrum.Validate(spec).Length, 1604);
            Throws<FormatException>(() => Spectrum.Validate(spec.Replace("CCSS", "CCMX")));
            Throws<FormatException>(() => Spectrum.ConvertCsv("1,2\n3,4\n5,6"));
            Spectrum.ValidateAnyCcss("CCSS\nORIGINATOR \"Test\"\nSPECTRAL_BANDS 36\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 0.1 0.2\nEND_DATA\n");
            checks++;

            // Signal Integrity Audit tests (GPU LUT/VCGT linearity, RGB 4:4:4 vs 4:2:0, HDR 8-bpc HDMI 2.0 check, ICC)
            ushort[] idR = new ushort[256], idG = new ushort[256], idB = new ushort[256];
            ushort[] id256 = new ushort[256];
            for (int i = 0; i < 256; i++) { idR[i] = idG[i] = idB[i] = (ushort)(i * 257); id256[i] = (ushort)(i << 8); }
            int dev;
            Assert(SignalAudit.AnalyzeRamp(idR, idG, idB, out dev) && dev == 0, "Gamma ramp identità i*257 lineare");
            Assert(SignalAudit.AnalyzeRamp(id256, id256, id256, out dev) && dev == 0, "Gamma ramp identità i<<8 lineare");
            ushort[] nightB = (ushort[])idB.Clone();
            for (int i = 0; i < 256; i++) nightB[i] = (ushort)(idB[i] * 0.72);
            Assert(!SignalAudit.AnalyzeRamp(idR, idG, nightB, out dev) && dev > 10000, "Rilevamento Luce Notturna / VCGT non lineare");

            var cleanIccInfo = new IccInspection { FileReadable = true, ValidHeader = true };
            var cleanSdr = new SignalAuditResult { ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false, GammaRampReadable = true, GammaRampLinear = true, IccQuerySucceeded = true, IccProfile = "sRGB Color Space Profile.icm", IccInfo = cleanIccInfo, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(cleanSdr, false);
            Assert(cleanSdr.AllOk && cleanSdr.IsRgb444, "Audit SDR RGB 4:4:4 pulito = AllOk");

            var bad420 = new SignalAuditResult { ColorEncoding = 3, BitsPerChannel = 8, HdrEnabled = false, GammaRampReadable = true, GammaRampLinear = true, IccQuerySucceeded = true, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(bad420, false);
            Assert(bad420.HasFail && bad420.Items[0].Severity == "fail", "Audit YCbCr 4:2:0 segnalato fail");

            var hdr8bpc = new SignalAuditResult { ColorEncoding = 1, BitsPerChannel = 8, HdrSupported = true, HdrEnabled = true, GammaRampReadable = true, GammaRampLinear = true, IccQuerySucceeded = true, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(hdr8bpc, true);
            Assert(hdr8bpc.HasFail && hdr8bpc.Items[1].Detail.Contains("HDMI 2.0"), "Audit HDR attivo ma 8 bpc spiega limite HDMI 2.0");

            var hdr10ok = new SignalAuditResult { ColorEncoding = 0, BitsPerChannel = 10, HdrSupported = true, HdrEnabled = true, GammaRampReadable = true, GammaRampLinear = true, IccQuerySucceeded = true, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(hdr10ok, true);
            Assert(hdr10ok.AllOk, "Audit HDR10 RGB 4:4:4 10 bpc = AllOk");

            var customIcc = new SignalAuditResult { ColorEncoding = 0, BitsPerChannel = 8, GammaRampReadable = true, GammaRampLinear = false, GammaRampMaxDeviation = 2400, IccQuerySucceeded = true, IccProfile = @"C:\Windows\System32\spool\drivers\color\MyDisplayCAL.icm", IccInfo = cleanIccInfo, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(customIcc, false);
            Assert(customIcc.HasFail && customIcc.Items.Any(x => x.Check == "Profilo ICC" && x.Severity == "warn"), "Audit rileva VCGT fail + profilo ICC custom warn");

            var liveAudit = SignalAudit.Inspect("", false);
            Assert(liveAudit.Width > 0 && liveAudit.Items.Count >= 6, "Live Windows SignalAudit.Inspect eseguito (>=6 controlli)");
        }

        static void SamsungReadWriteTests() {
            const string tok = "session_secret_token_999";
            var wb20Store = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            for (int step = 5; step <= 100; step += 5) {
                wb20Store[step + "%"] = step == 5 ? new[] { 45, 0, -3 } : new[] { step / 10, -(step / 20), step % 7 };
            }
            var cmsStore = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) {
                { "Red", new[] { 52, 48, 50 } }, { "Green", new[] { 49, 51, 50 } }, { "Blue", new[] { 50, 50, 53 } },
                { "Cyan", new[] { 47, 50, 51 } }, { "Magenta", new[] { 51, 49, 50 } }, { "Yellow", new[] { 50, 52, 46 } }
            };
            var store = new Fields {
                { "inputSource", "HDMI1" }, { "pictureMode", "Movie" }, { "pictureSize", "16:9" },
                { "brightness", 0 }, { "contrast", 45 }, { "sharpness", 11 }, { "color", 25 }, { "tint", 0 },
                { "backlight", 13 }, { "localDimming", "Standard" }, { "contrastEnhancer", "Low" },
                { "colorTone", "Warm2" }, { "gammaMode", "BT.1886" }, { "gamma.BT1886", 0 },
                { "R-Gain", 10 }, { "G-Gain", 0 }, { "B-Gain", 0 },
                { "R-Offset", 11 }, { "G-Offset", 10 }, { "B-Offset", 10 },
                { "WB20PointMode", "On" }, { "WB20P.Interval", "5%" },
                { "RGBOnlyMode", "Off" }, { "colorSpace", "Custom" }, { "colorSpace.Color", "Red" },
                { "digitalCleanView", "Auto" }, { "filmMode", "Off" }, { "autoMotionPlus", "Off" }
            };

            int mockWrites = 0;
            Func<string, Fields, Fields> mock = (method, packet) => {
                var p = packet.ContainsKey("params") ? packet["params"] as Fields : new Fields();
                string curInt = Convert.ToString(store["WB20P.Interval"]);
                string curAx = Convert.ToString(store["colorSpace.Color"]);
                if (p != null && p.Count > 1) {
                    mockWrites++;
                    foreach (var kv in p) {
                        if (kv.Key == "AccessToken") continue;
                        if (kv.Key == "WB20P.Red") wb20Store[curInt][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Green") wb20Store[curInt][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Blue") wb20Store[curInt][2] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Red") cmsStore[curAx][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Green") cmsStore[curAx][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Blue") cmsStore[curAx][2] = Convert.ToInt32(kv.Value);
                        else store[kv.Key] = kv.Value;
                    }
                    return new Fields { { "status", "ok" } };
                }
                if (method == "getTVStates") return new Fields { { "inputSource", store["inputSource"] }, { "pictureMode", store["pictureMode"] }, { "pictureSize", store["pictureSize"] } };
                if (method == "getVideoStates") return new Fields { { "brightness", store["brightness"] }, { "contrast", store["contrast"] }, { "sharpness", store["sharpness"] }, { "color", store["color"] }, { "tint", store["tint"] } };
                if (method == "WB2PointControl") return new Fields { { "R-Gain", store["R-Gain"] }, { "G-Gain", store["G-Gain"] }, { "B-Gain", store["B-Gain"] }, { "R-Offset", store["R-Offset"] }, { "G-Offset", store["G-Offset"] }, { "B-Offset", store["B-Offset"] } };
                if (method == "WB20P.RedControl") return new Fields { { "WB20P.Red", wb20Store[curInt][0] } };
                if (method == "WB20P.GreenControl") return new Fields { { "WB20P.Green", wb20Store[curInt][1] } };
                if (method == "WB20P.BlueControl") return new Fields { { "WB20P.Blue", wb20Store[curInt][2] } };
                if (method == "colorSpace.RedControl") return new Fields { { "colorSpace.Red", cmsStore[curAx][0] } };
                if (method == "colorSpace.GreenControl") return new Fields { { "colorSpace.Green", cmsStore[curAx][1] } };
                if (method == "colorSpace.BlueControl") return new Fields { { "colorSpace.Blue", cmsStore[curAx][2] } };
                if (method == "gameModeControl") throw new UnsupportedRead(method, -32601);
                string key = method.EndsWith("Control") ? method.Substring(0, method.Length - 7) : method;
                return store.ContainsKey(key) ? new Fields { { key, store[key] } } : new Fields();
            };

            // Protocol guardrails
            Throws<InvalidOperationException>(() => SamsungProtocol.ReadPacket("factoryReset", 1, tok));
            Throws<InvalidOperationException>(() => SamsungProtocol.WritePacket("powerControl", 1, tok, new Fields { { "power", "Off" } }));
            Throws<ArgumentOutOfRangeException>(() => SamsungProtocol.WritePacket("backlightControl", 1, tok, new Fields { { "backlight", 99 } }));

            var client = new SamsungClient(mock, tok);
            var snap = client.CaptureStructured(true, CancellationToken.None, null);
            Assert(snap.ContextVerified && snap.Values["backlight"] == "13" && snap.Values["R-Gain"] == "10", "Samsung structured capture");
            Assert(snap.Audit.Any(a => a.Field == "contrastEnhancer" && a.Severity == "warn"), "Audit flags contrastEnhancer=Low");
            Assert(snap.Audit.Any(a => a.Field == "sharpness" && a.Severity == "warn"), "Audit flags sharpness=11");
            Assert(snap.Audit.Any(a => a.Field == "digitalCleanView" && a.Severity == "warn"), "Audit flags digitalCleanView=Auto");
            Assert(!snap.ReportText.Contains(tok), "Token mai esposto nel report");

            // 1-click Complete Backup works BEFORE unlocking calibration writes using the 4-key navigation whitelist,
            // leaving WriteUnlocked=false, while passive CaptureStructured & allowGridInspection=false stay strictly 0-write!
            string testDir = Local.Folder(@"verifiche\tv-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string roBkpPath = Path.Combine(testDir, "tv-backup-ro-0write.json");
            mockWrites = 0;
            var roBkp = client.SaveBackup(roBkpPath, CancellationToken.None, null, false);
            Assert(mockWrites == 0 && !roBkp.IsComplete && roBkp.Wb20Grid.Count == 1 && roBkp.CmsGrid.Count == 1,
                "Modalità 0 scritture (allowGridInspection=false) invia 0 RPC di scrittura anche con WB20=On e CMS=Custom");
            Throws<InvalidOperationException>(() => client.SelectGridCursor("WB20P.Interval", "10%", snap.Context, CancellationToken.None));
            Assert(mockWrites == 0, "SelectGridCursor bloccato fuori scope in Sola Lettura (0 scritture)");

            // Complete 20pt WB (60 values) + 6-axis CMS (18 values) backup in 1 click BEFORE unlocking calibration writes!
            string bkpPath = Path.Combine(testDir, "tv-backup-full.json");
            var bkp = client.SaveBackup(bkpPath, CancellationToken.None);
            Assert(bkp.IsComplete && !client.WriteUnlocked && !client.IsGridInspectionActive,
                "Backup Completo funziona in 1 clic da Sola Lettura e lascia WriteUnlocked=false al termine");
            Assert(bkp.Wb20Grid.Count == 20 && bkp.Wb20Grid["5%"][0] == 45 && bkp.Wb20Grid["5%"][2] == -3, "Backup integrale 20 punti WB (60 valori)");
            Assert(bkp.CmsGrid.Count == 6 && bkp.CmsGrid["Red"][0] == 52 && bkp.CmsGrid["Yellow"][2] == 46, "Backup integrale 6 assi CMS (18 valori)");
            Assert(Convert.ToString(store["WB20P.Interval"]) == "5%" && Convert.ToString(store["colorSpace.Color"]) == "Red", "Cursori originali WB20 e CMS ripristinati dopo backup");

            // Image/calibration writes STILL refused while locked
            Throws<InvalidOperationException>(() => client.WriteVerified("backlight", 20, snap.Context, CancellationToken.None));

            // Unlock -> Reversible Write Test -> Mutate -> Full Certified Restore!
            client.SetWriteUnlocked(true);

            var rev = client.TestReversibleWrite(CancellationToken.None);
            Assert((bool)rev["ok"] && Convert.ToInt32(store["backlight"]) == 13, "Test scrittura reversibile backlight");

            client.WriteVerified("backlight", 25, snap.Context, CancellationToken.None);
            client.WriteVerified("R-Gain", 4, snap.Context, CancellationToken.None);
            wb20Store["5%"][0] = 0; wb20Store["50%"][1] = 15; wb20Store["100%"][2] = -20;
            cmsStore["Red"][0] = 10; cmsStore["Yellow"][2] = 90;

            int restoredCount = client.RestoreBackup(bkpPath, CancellationToken.None, null);
            Assert(restoredCount == 7 && Convert.ToInt32(store["backlight"]) == 13 && Convert.ToInt32(store["R-Gain"]) == 10, "Ripristino base + WB2");
            Assert(wb20Store["5%"][0] == 45 && wb20Store["50%"][1] == -2 && wb20Store["100%"][2] == 2, "Ripristino integrale WB 20 punti");
            Assert(cmsStore["Red"][0] == 52 && cmsStore["Yellow"][2] == 46, "Ripristino integrale CMS 6 assi");
            Assert(Convert.ToString(store["WB20P.Interval"]) == "5%" && Convert.ToString(store["colorSpace.Color"]) == "Red", "Cursori ripristinati dopo Restore");
            Assert(client.LastRestoreVerification != null && client.LastRestoreVerification.Level == RestoreCertificationLevel.FullCertified && client.LastRestoreVerification.FullCertified,
                "Ripristino backup completo raggiunge FullCertified");

            // SamsungTvControls real-hardware adapter: blocks any write before verified backup, then loads all real WB2, Gamma, 18 CMS and 60 WB20 values
            var tvCtrl = new SamsungTvControls(client, new Setup { Multipoint = true }, CancellationToken.None);
            Throws<InvalidOperationException>(() => tvCtrl.Change(26, 42)); // Invariant: zero writes before verified pre-cal backup!
            tvCtrl.PrepareForCalibration(null, Path.Combine(Path.GetDirectoryName(bkpPath), "tvctrl-journal.json"), null);
            int[] tvSnap = tvCtrl.Snapshot();
            Assert(tvSnap.Length == 86, "SamsungTvControls 86 canali in modalità 20pt");
            Assert(tvSnap[0] == 10 && tvSnap[3] == 11 && tvSnap[6] == 0 && tvSnap[7] == 0, "SamsungTvControls init WB2/Gamma/Ombre");
            Assert(tvSnap[8] == 52 && tvSnap[9] == 48 && tvSnap[25] == 46, "SamsungTvControls init CMS 18 valori reali");
            Assert(tvSnap[26] == 45 && tvSnap[27] == 0 && tvSnap[28] == -3 && tvSnap[85] == 2, "SamsungTvControls init WB20 60 valori reali");
            Assert(Convert.ToString(store["WB20P.Interval"]) == "5%" && Convert.ToString(store["colorSpace.Color"]) == "Red", "Cursori invariati dopo SamsungTvControls init");
            tvCtrl.Change(26, 42);
            tvCtrl.Change(8, 55);
            Assert(wb20Store["5%"][0] == 42 && cmsStore["Red"][0] == 55, "SamsungTvControls scrittura verificata WB20 e CMS");
            tvCtrl.Change(26, 45);
            tvCtrl.Change(8, 52);
            Assert(wb20Store["5%"][0] == 45 && cmsStore["Red"][0] == 52, "SamsungTvControls ripristino WB20 e CMS");

            // Context drift protection
            store["inputSource"] = "HDMI2";
            Throws<IOException>(() => client.WriteVerified("backlight", 18, snap.Context, CancellationToken.None));
        }

        static void RunSim(bool hdr, string scenario) {
            var c = new Setup { Hdr = hdr, Ceiling = 500, Limit = 180, Meter = "SIM", Multipoint = scenario == "multi" };
            var tv = new VirtualTv(c);
            if (scenario == "flat") { tv.Flat = true; c.Limit = 12; }
            if (scenario == "noise") tv.Noise = 0.25;
            if (scenario == "clip") { c.Ceiling = 4; tv.SensorLimit = 5; }
            using (var report = new Report(c, "Test " + scenario)) {
                var ct = new CancellationTokenSource();
                var e = new Engine {
                    C = c,
                    Meter = tv,
                    Stop = ct.Token,
                    Log = report.Log,
                    Record = (t, r) => { report.Record(t, r); if (scenario == "cancel" && t == "Prova 1") ct.Cancel(); }
                };
                var orig = tv.Snapshot();
                var path = report.FileName("backup.json");
                Action run = () => e.Auto(tv, path, scenario == "dry");
                if (scenario == "cancel") Throws<OperationCanceledException>(run);
                else if (scenario == "noise" || scenario == "clip") Throws<InvalidDataException>(run);
                else run();

                Assert(Backup.Load(path).Values.SequenceEqual(orig), "backup " + scenario);
                Assert(e.Trials <= c.Limit, "limite " + scenario);
                if (scenario == "normal" || scenario == "multi") {
                    Console.WriteLine("  {0,-4} {1,-7} RMS {2:F4} -> {3:F4}  ({4} prove, {5} patch reads)",
                        hdr ? "HDR" : "SDR", scenario, e.Before, e.After, e.Trials, e.PatchReads);
                    Assert(e.After < e.Before * 0.65 && e.Accepted && !tv.Snapshot().SequenceEqual(orig), "miglioramento a stadi " + scenario);
                } else {
                    Assert(tv.Snapshot().SequenceEqual(orig), "rollback " + scenario);
                }
                report.Complete("Test " + scenario);
            }
        }

        static void GuardsAndExposureTests() {
            var c = new Setup { Hdr = true };
            var tv = new VirtualTv(c);
            var seq = Patterns.Series(c, 6);
            Assert(tv.Read(seq.First(), CancellationToken.None).Y > tv.Read(seq.Last(), CancellationToken.None).Y, "FALD");
            var pq = Patterns.Series(c, 1);
            Assert(tv.Read(pq.Last(), CancellationToken.None).Y < 1000, "roll-off");

            using (var r = new Report(c, "Protezioni")) {
                var tx = new Transaction(tv, c.Context, r.FileName("backup.json"), r.Log);
                tx.Set(0, 12);
                Throws<ArgumentOutOfRangeException>(() => tx.Set(0, 13));
                tx.Restore(tx.Original);
                tv.Context = "altro"; Throws<IOException>(() => tx.Set(0, 1)); tv.Context = c.Context;
                tv.Connected = false; Throws<IOException>(() => tx.Set(0, 2)); tv.Connected = true;
                tv.Change(2, 1); Throws<IOException>(() => tx.Set(0, 3));
                r.Complete("Test controlli");
            }

            int draws = 0, pauses = 0;
            c.Strategy = AcquisitionStrategy.StrictLab;
            var engine = new Engine { C = c, Meter = tv, Display = p => draws++, CoolDown = () => pauses++, Record = (t, rd) => { } };
            engine.Sample(Patterns.Series(c, 6)[0], "Test");
            Assert(draws == 3 && pauses == 2, "pausa tra repliche luminose HDR");
            engine.Sample(Patterns.Series(c, 9)[0], "Test");
            Assert(draws == 4 && pauses == 2, "nessuna pausa per grigio ordinario");
        }

        sealed class CountingFlakyMeter : IMeter {
            public int TotalReads;
            public int UnstableCallsRemaining;
            public V ConstantXyz = Science.D65 * 50.0;
            int flip;
            public V Read(Patch p, CancellationToken stop) {
                TotalReads++;
                if (UnstableCallsRemaining > 0) {
                    UnstableCallsRemaining--;
                    flip++;
                    // Alternate huge +/- 15% luminance swings so Sigma > 2% Y and Flag == "Instabile"
                    double mult = (flip % 2 == 0) ? 1.18 : 0.82;
                    return p.Target * mult;
                }
                return p.Target.Y > 0.0001 ? p.Target : (Science.D65 * 0.012);
            }
            public void Dispose() { }
        }

        static byte[] MakeSyntheticIcc(params string[] tags) {
            int n = tags.Length;
            byte[] b = new byte[132 + n * 12];
            b[36] = (byte)'a'; b[37] = (byte)'c'; b[38] = (byte)'s'; b[39] = (byte)'p';
            b[128] = (byte)((n >> 24) & 0xFF);
            b[129] = (byte)((n >> 16) & 0xFF);
            b[130] = (byte)((n >> 8) & 0xFF);
            b[131] = (byte)(n & 0xFF);
            for (int i = 0; i < n; i++) {
                int off = 132 + i * 12;
                for (int k = 0; k < 4; k++) b[off + k] = (byte)tags[i][k];
            }
            return b;
        }

        static void Hardening051Tests() {
            var sdr = new Setup { Hdr = false, White = 100.0, Black = 0.01, RelativeSdr = false, Repeat = 3, DarkRepeat = 5, DarkThreshold = 5.0 };

            // 1) Zero fallback on invalid-only readings
            var p80 = Patterns.Gray(sdr, 80);
            var badR = new Reading(sdr, p80, new[] { Science.D65 * 0.01, Science.D65 * 0.01 }, "Prima");
            Assert(!badR.IsStatisticValid, "reading sotto soglia non valido");
            var emptySummary = Metrics.Summarize(new[] { badR });
            Assert(!emptySummary.HasData && emptySummary.ValidCount == 0 && double.IsNaN(emptySummary.Avg), "zero fallback su letture invalide");

            // 2) Strict paired Pre/Post intersection prevents fake improvement when a bad patch is dropped in Post
            var p50 = Patterns.Gray(sdr, 50);
            var preA = new Reading(sdr, p80, new[] { p80.Target * 1.06, p80.Target * 1.06 }, "Prima");
            var preB = new Reading(sdr, p50, new[] { p50.Target * 1.25, p50.Target * 1.25 }, "Prima");
            var postA = new Reading(sdr, p80, new[] { p80.Target * 1.06, p80.Target * 1.06 }, "Dopo");
            var postBInvalid = new Reading(sdr, p50, new[] { Science.D65 * 0.02, Science.D65 * 0.02 }, "Dopo");
            Assert(preA.IsStatisticValid && preB.IsStatisticValid && postA.IsStatisticValid && !postBInvalid.IsStatisticValid, "setup intersezione Pre/Post");
            var cmp = Metrics.ComparePaired(new[] { preA, preB }, new[] { postA, postBInvalid });
            Assert(cmp.CommonValidCount == 1 && Math.Abs(cmp.PreAvg - cmp.PostAvg) < 1e-6 && Math.Abs(cmp.ImprovementPct) < 1e-6, "intersezione Pre/Post senza finto miglioramento");

            // 3) ColorChecker CC 18 Cyan gamut clipping disclosure in Rec.709 vs BT.2020
            var cc18Sdr = Patterns.ColorCheckerPatch(sdr, 17, 100.0);
            var cc01Sdr = Patterns.ColorCheckerPatch(sdr, 0, 100.0);
            var hdr = new Setup { Hdr = true, HdrDiffuseWhite = 203.0, Ceiling = 2000.0 };
            var cc18Hdr = Patterns.ColorCheckerPatch(hdr, 17, 203.0);
            Assert(cc18Sdr.OutOfGamutClipped && !cc01Sdr.OutOfGamutClipped && !cc18Hdr.OutOfGamutClipped, "flag GamutClipped su CC 18 Rec.709");

            // 4) Advisory HDR Roll-Off estimator
            var hdrRows = new List<Reading>();
            foreach (double nits in new[] { 100.0, 200.0, 350.0, 500.0, 750.0, 1000.0 }) {
                var gp = Patterns.Gray(hdr, nits);
                double meas = nits <= 400.0 ? nits : (400.0 + (nits - 400.0) * 0.45);
                hdrRows.Add(new Reading(hdr, gp, new[] { Science.D65 * meas, Science.D65 * meas }, "HDR"));
            }
            double estKnee = Metrics.EstimateHdrRollOff(hdrRows);
            Assert(!double.IsNaN(estKnee) && estKnee >= 350.0 && estKnee <= 600.0, "stima ginocchio Roll-Off HDR");

            // 5) Binary ICC tag parser (vcgt / MHC2 / cicp) & failure handling (never fake OK!)
            var iccMhc2 = SignalAudit.ParseIccBytes(MakeSyntheticIcc("desc", "MHC2", "cicp"));
            Assert(iccMhc2.ValidHeader && iccMhc2.HasMhc2 && iccMhc2.HasCicp && !iccMhc2.HasVcgt, "parser binario ICC MHC2/cicp");
            var iccVcgt = SignalAudit.ParseIccBytes(MakeSyntheticIcc("desc", "vcgt"));
            Assert(iccVcgt.ValidHeader && iccVcgt.HasVcgt && !iccVcgt.HasMhc2, "parser binario ICC vcgt");
            var iccClean = SignalAudit.ParseIccBytes(MakeSyntheticIcc("desc", "rXYZ", "gXYZ", "bXYZ"));
            Assert(iccClean.ValidHeader && !iccClean.HasVcgt && !iccClean.HasMhc2, "parser binario ICC pulito");

            var auditFailMhc2 = new SignalAuditResult { ColorEncoding = 0, BitsPerChannel = 10, HdrEnabled = true, IccQuerySucceeded = true, IccProfile = "win11_hdr.icm", IccInfo = iccMhc2, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(auditFailMhc2, true);
            Assert(auditFailMhc2.HasFail && auditFailMhc2.Items.Any(i => i.Check == "Profilo ICC" && i.Severity == "fail"), "ICC MHC2 marcato fail");

            var auditNoIccQuery = new SignalAuditResult { ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false, GammaRampReadable = true, GammaRampLinear = true, IccQuerySucceeded = false, NightLightKnown = true, NightLightEnabled = false };
            SignalAudit.Evaluate(auditNoIccQuery, false);
            Assert(auditNoIccQuery.Items.Any(i => i.Check == "Profilo ICC" && i.Severity == "warn"), "query ICC fallita non è mai OK");

            // 6) Windows Night Light CloudStore binary parser (real Win10/11 OFF & ON payloads) + drift detection
            byte[] nlOff = { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06, 0xA8, 0xEF, 0xD7, 0xD8, 0x06, 0x2A, 0x2B, 0x0E, 0x13, 0x43, 0x42, 0x01, 0x00, 0xD0, 0x0A, 0x02, 0xC6 };
            byte[] nlOn  = { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06, 0xA8, 0xEF, 0xD7, 0xD8, 0x06, 0x2A, 0x2B, 0x0E, 0x15, 0x43, 0x42, 0x01, 0x00, 0x10, 0x00, 0xD0, 0x0A };
            Assert(SignalAudit.ParseNightLightBytes(nlOff) == false, "parser Night Light OFF");
            Assert(SignalAudit.ParseNightLightBytes(nlOn) == true, "parser Night Light ON");
            Assert(SignalAudit.ParseNightLightBytes(new byte[] { 1, 2, 3 }) == null, "parser Night Light troncato");

            var baseAud = new SignalAuditResult { Width = 3840, Height = 2160, RefreshHz = 30, ColorEncoding = 0, BitsPerChannel = 10, HdrEnabled = true, NightLightKnown = true, NightLightEnabled = false };
            var drifted = new SignalAuditResult { Width = 3840, Height = 2160, RefreshHz = 30, ColorEncoding = 0, BitsPerChannel = 10, HdrEnabled = true, NightLightKnown = true, NightLightEnabled = true };
            Assert(!string.IsNullOrEmpty(SignalAudit.DetectDrift(baseAud, drifted)), "rilevamento drift Luce Notturna in corsa");

            // 7) Low Light Handler (3 bright / 5 dark), AnchorSdr multi-read (3W + 5B), and Instability Auto-Retry + Abort
            var cm = new CountingFlakyMeter();
            var strictSdr = sdr.Clone();
            strictSdr.Strategy = AcquisitionStrategy.StrictLab;
            var eng = new Engine { C = strictSdr, Meter = cm, Record = (ph, rd) => { } };
            eng.Sample(Patterns.Gray(eng.C, 80), "Bright");
            Assert(cm.TotalReads == 3, "LLH chiaro = 3 repliche");
            eng.Sample(Patterns.Gray(eng.C, 10), "Dark");
            Assert(cm.TotalReads == 3 + 5, "LLH scuro (<5 nit) = 5 repliche");

            cm.TotalReads = 0;
            eng.C.RelativeSdr = true;
            eng.AnchorSdr(true);
            Assert(cm.TotalReads == 3 + 5, "AnchorSdr media 3x Bianco + 5x Nero");

            // Auto-retry recovers a transient unstable burst
            cm.TotalReads = 0;
            cm.UnstableCallsRemaining = 3; // First attempt (3 reads) unstable, second attempt clean!
            var recovered = eng.Sample(Patterns.Gray(eng.C, 80), "RetryOK");
            Assert(recovered.Flag == "" && eng.InstabilityRetries == 1 && cm.TotalReads == 6, "retry automatico recupera instabilità transitoria");

            // Persistent instability aborts cleanly when AbortOnInstability = true
            cm.UnstableCallsRemaining = 50;
            eng.AbortOnInstability = true;
            Throws<InvalidOperationException>(() => eng.Sample(Patterns.Gray(eng.C, 80), "AbortBad"));
        }

        static void Hardening052Tests() {
            // 1) P0 Samsung Rollback under ALREADY-CANCELLED CancellationToken + restoration of colorSpace=Auto & WB20PointMode=Off + real hidden values
            const string tok = "rollback_test_token";
            var wb20Store = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            for (int step = 5; step <= 100; step += 5) {
                wb20Store[step + "%"] = step == 10 ? new[] { 2, -1, 3 } : new[] { 0, 0, 0 };
            }
            var cmsStore = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) {
                { "Red", new[] { 48, 51, 49 } }, { "Green", new[] { 50, 50, 50 } }, { "Blue", new[] { 50, 50, 50 } },
                { "Cyan", new[] { 50, 50, 50 } }, { "Magenta", new[] { 50, 50, 50 } }, { "Yellow", new[] { 50, 50, 50 } }
            };
            var store = new Fields {
                { "inputSource", "HDMI1" }, { "pictureMode", "Movie" }, { "pictureSize", "16:9" },
                { "brightness", 0 }, { "contrast", 45 }, { "sharpness", 0 }, { "color", 25 }, { "tint", 0 },
                { "backlight", 13 }, { "localDimming", "Standard" }, { "contrastEnhancer", "Off" },
                { "colorTone", "Warm2" }, { "gammaMode", "BT.1886" }, { "gamma.BT1886", 0 },
                { "R-Gain", 10 }, { "G-Gain", 0 }, { "B-Gain", -2 },
                { "R-Offset", 1 }, { "G-Offset", 0 }, { "B-Offset", -1 },
                { "WB20PointMode", "Off" }, { "WB20P.Interval", "5%" },
                { "RGBOnlyMode", "Off" }, { "colorSpace", "Auto" }, { "colorSpace.Color", "Red" },
                { "digitalCleanView", "Off" }, { "filmMode", "Off" }, { "autoMotionPlus", "Off" }
            };
            int mockWrites = 0;
            Func<string, Fields, Fields> mock = (method, packet) => {
                var p = packet.ContainsKey("params") ? packet["params"] as Fields : new Fields();
                string curInt = Convert.ToString(store["WB20P.Interval"]);
                string curAx = Convert.ToString(store["colorSpace.Color"]);
                if (p != null && p.Count > 1) {
                    mockWrites++;
                    foreach (var kv in p) {
                        if (kv.Key == "AccessToken") continue;
                        if (kv.Key == "WB20P.Red") wb20Store[curInt][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Green") wb20Store[curInt][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Blue") wb20Store[curInt][2] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Red") cmsStore[curAx][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Green") cmsStore[curAx][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Blue") cmsStore[curAx][2] = Convert.ToInt32(kv.Value);
                        else store[kv.Key] = kv.Value;
                    }
                    return new Fields { { "status", "ok" } };
                }
                if (method == "getTVStates") return new Fields { { "inputSource", store["inputSource"] }, { "pictureMode", store["pictureMode"] }, { "pictureSize", store["pictureSize"] } };
                if (method == "getVideoStates") return new Fields { { "brightness", store["brightness"] }, { "contrast", store["contrast"] }, { "sharpness", store["sharpness"] }, { "color", store["color"] }, { "tint", store["tint"] } };
                if (method == "WB2PointControl") return new Fields { { "R-Gain", store["R-Gain"] }, { "G-Gain", store["G-Gain"] }, { "B-Gain", store["B-Gain"] }, { "R-Offset", store["R-Offset"] }, { "G-Offset", store["G-Offset"] }, { "B-Offset", store["B-Offset"] } };
                if (method == "WB20P.RedControl") return new Fields { { "WB20P.Red", wb20Store[curInt][0] } };
                if (method == "WB20P.GreenControl") return new Fields { { "WB20P.Green", wb20Store[curInt][1] } };
                if (method == "WB20P.BlueControl") return new Fields { { "WB20P.Blue", wb20Store[curInt][2] } };
                if (method == "colorSpace.RedControl") return new Fields { { "colorSpace.Red", cmsStore[curAx][0] } };
                if (method == "colorSpace.GreenControl") return new Fields { { "colorSpace.Green", cmsStore[curAx][1] } };
                if (method == "colorSpace.BlueControl") return new Fields { { "colorSpace.Blue", cmsStore[curAx][2] } };
                string key = method.EndsWith("Control") ? method.Substring(0, method.Length - 7) : method;
                return store.ContainsKey(key) ? new Fields { { key, store[key] } } : new Fields();
            };

            var tv = new SamsungClient(mock, tok);
            tv.SetWriteUnlocked(true);
            var cfg = new Setup { Hdr = false, Multipoint = true };

            using (var runCts = new CancellationTokenSource()) {
                var ctrl = new SamsungTvControls(tv, cfg, runCts.Token);
                using (var rep = new Report(cfg, "Test P0 Rollback")) {
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 14);  // R-Gain 10 -> 14
                    tx.Set(8, 60);  // CMS Red (activates colorSpace=Custom, captures real 48 first, writes 60)
                    tx.Set(29, 9);  // WB20 10% Red (activates WB20PointMode=On, captures real 2 first, writes 9)
                    Assert(Convert.ToInt32(store["R-Gain"]) == 14, "P0 setup R-Gain modificato");
                    Assert(Convert.ToString(store["colorSpace"]) == "Custom" && cmsStore["Red"][0] == 60, "P0 setup CMS attivato");
                    Assert(Convert.ToString(store["WB20PointMode"]) == "On" && wb20Store["10%"][0] == 9, "P0 setup WB20 attivato");

                    // Simulate user slamming ESC (cancelling the run token BEFORE rollback!)
                    runCts.Cancel();
                    tx.TryRestoreSafe(tx.Original);

                    Assert(Convert.ToInt32(store["R-Gain"]) == 10, "P0 rollback R-Gain riuscito con token cancellato");
                    Assert(Convert.ToString(store["colorSpace"]) == "Auto", "P0 rollback colorSpace ripristinato ad Auto");
                    Assert(cmsStore["Red"][0] == 48, "P0 rollback CMS ripristinato al valore reale 48 (non 50 presunto)");
                    Assert(Convert.ToString(store["WB20PointMode"]) == "Off", "P0 rollback WB20PointMode ripristinato a Off");
                    Assert(Convert.ToString(store["WB20P.Interval"]) == "5%", "P0 rollback selettore WB20P.Interval ripristinato");
                    Assert(wb20Store["10%"][0] == 2, "P0 rollback WB20 10% ripristinato al valore reale 2 (non 0 presunto)");
                    rep.Complete("OK");
                }
            }

            // 2) P0 Live Snapshot() detects external remote edit on real TV
            using (var runCts2 = new CancellationTokenSource()) {
                var ctrl2 = new SamsungTvControls(tv, new Setup { Hdr = false, Multipoint = false }, runCts2.Token);
                using (var rep2 = new Report(cfg, "Test P0 Live Divergence")) {
                    var tx2 = new Transaction(ctrl2, ctrl2.InitialTvContext, rep2.FileName("backup.json"), rep2.Log);
                    store["R-Gain"] = 25; // External remote control change!
                    Throws<IOException>(() => tx2.Set(1, 2));
                    store["R-Gain"] = 10;
                    rep2.Complete("OK");
                }
            }

            // 3) P0 Missing mandatory base control throws instead of silently defaulting to 0
            var savedRGain = store["R-Gain"];
            store["R-Gain"] = null;
            Throws<IOException>(() => new SamsungTvControls(tv, new Setup { Hdr = false }, CancellationToken.None));
            store["R-Gain"] = savedRGain;

            // 4) P1 Physical patch key rejects mismatched Area / Full-vs-Limited patches sharing the same Name ("50%")
            var sdrFull = new Setup { Hdr = false, Limited = false, Area = 10, White = 100.0, Black = 0.01, RelativeSdr = false };
            var sdrLim  = new Setup { Hdr = false, Limited = true,  Area = 10, White = 100.0, Black = 0.01, RelativeSdr = false };
            var sdrA25  = new Setup { Hdr = false, Limited = false, Area = 25, White = 100.0, Black = 0.01, RelativeSdr = false };
            var rFull = new Reading(sdrFull, Patterns.Gray(sdrFull, 50), new[] { Patterns.Gray(sdrFull, 50).Target, Patterns.Gray(sdrFull, 50).Target }, "Prima");
            var rLim  = new Reading(sdrLim,  Patterns.Gray(sdrLim,  50), new[] { Patterns.Gray(sdrLim,  50).Target, Patterns.Gray(sdrLim,  50).Target }, "Dopo");
            var rA25  = new Reading(sdrA25,  Patterns.Gray(sdrA25,  50), new[] { Patterns.Gray(sdrA25,  50).Target, Patterns.Gray(sdrA25,  50).Target }, "Dopo");
            Assert(Metrics.ComparePaired(new[] { rFull }, new[] { rLim }).CommonValidCount == 0, "P1 ComparePaired non abbina Full vs Limited con stesso nome");
            Assert(Metrics.ComparePaired(new[] { rFull }, new[] { rA25 }).CommonValidCount == 0, "P1 ComparePaired non abbina Area 10% vs 25% con stesso nome");

            // 5) P1 AnchorSdr White 100% stability verification (recovers transient burst, throws on persistent instability)
            var cm = new CountingFlakyMeter { UnstableCallsRemaining = 3 };
            var engA = new Engine { C = new Setup { Hdr = false, RelativeSdr = true, Repeat = 3, DarkRepeat = 5, DarkThreshold = 5.0 }, Meter = cm };
            engA.AnchorSdr(true);
            Assert(engA.InstabilityRetries == 1 && engA.C.MeasuredWhite > 90.0, "P1 AnchorSdr recupera Bianco 100% instabile con retry");
            cm.UnstableCallsRemaining = 50;
            Throws<InvalidDataException>(() => engA.AnchorSdr(true));

            // 6) P2 HDR Roll-Off estimator ignores uniform -15% EOTF tracking offset (no false tone-mapping knee!)
            var hdr = new Setup { Hdr = true, HdrDiffuseWhite = 203.0, Ceiling = 2000.0 };
            var uniformLow = new List<Reading>();
            foreach (double nits in new[] { 60.0, 120.0, 200.0, 350.0, 500.0, 750.0, 1000.0 }) {
                var gp = Patterns.Gray(hdr, nits);
                double meas = nits * 0.85; // Constant -15% offset, slope = 0.85 (NO compression knee!)
                uniformLow.Add(new Reading(hdr, gp, new[] { Science.D65 * meas, Science.D65 * meas }, "HDR"));
            }
            Assert(double.IsNaN(Metrics.EstimateHdrRollOff(uniformLow)), "P2 EstimateHdrRollOff ignora offset uniforme -15%");

            // 7) Transparent CSV -> CCSS auto-conversion preserving model name (no overwrite!)
            string tmpCsvDir = Local.Folder(@"verifiche\csv-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string tmpCsv = Path.Combine(tmpCsvDir, "Test_OLED_Model.csv");
            string sampleRow = string.Join(",", Enumerable.Repeat("1.250000E-03", 401));
            File.WriteAllText(tmpCsv, string.Join("\n", Enumerable.Repeat(sampleRow, 4)));
            string converted = Spectrum.EnsureCcss(tmpCsv);
            Assert(converted.EndsWith("Test_OLED_Model.ccss", StringComparison.OrdinalIgnoreCase) && File.Exists(converted), "EnsureCcss converte CSV mantenendo nome modello");
            Assert(Spectrum.DescribeCcss(converted).Contains("401 bande"), "DescribeCcss riporta 401 bande");
            try { File.Delete(converted); } catch { }
        }

        sealed class FailingBlackOrHighWhiteMeter : IMeter {
            public double WhiteY = 100.0;
            public bool FailBlack = false;
            public V Read(Patch p, CancellationToken stop) {
                if (p.Codes.Max == 0) {
                    if (FailBlack) throw new IOException("Errore lettura nero");
                    return Science.D65 * 0.015;
                }
                return Science.D65 * WhiteY;
            }
            public void Dispose() { }
        }

        static void Hardening053Tests() {
            const string tok = "wal_drop_test_token";
            var wb20Store = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            for (int step = 5; step <= 100; step += 5) {
                wb20Store[step + "%"] = step == 10 ? new[] { 4, -2, 1 } : new[] { 0, 0, 0 };
            }
            var cmsStore = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) {
                { "Red", new[] { 35, 52, 47 } }, { "Green", new[] { 50, 50, 50 } }, { "Blue", new[] { 50, 50, 50 } },
                { "Cyan", new[] { 50, 50, 50 } }, { "Magenta", new[] { 50, 50, 50 } }, { "Yellow", new[] { 50, 50, 50 } }
            };
            var store = new Fields {
                { "inputSource", "HDMI1" }, { "pictureMode", "Movie" }, { "pictureSize", "16:9" },
                { "brightness", 0 }, { "contrast", 45 }, { "sharpness", 0 }, { "color", 25 }, { "tint", 0 },
                { "backlight", 13 }, { "localDimming", "Standard" }, { "contrastEnhancer", "Off" },
                { "colorTone", "Warm2" }, { "gammaMode", "BT.1886" }, { "gamma.BT1886", 0 },
                { "R-Gain", 10 }, { "G-Gain", 0 }, { "B-Gain", -2 },
                { "R-Offset", 1 }, { "G-Offset", 0 }, { "B-Offset", -1 },
                { "WB20PointMode", "Off" }, { "WB20P.Interval", "5%" },
                { "RGBOnlyMode", "Off" }, { "colorSpace", "Auto" }, { "colorSpace.Color", "Red" },
                { "digitalCleanView", "Off" }, { "filmMode", "Off" }, { "autoMotionPlus", "Off" }
            };

            bool dropNextReadbackAfterWrite = false;
            bool justWroteRGain = false;
            int mockWrites = 0;
            Func<string, Fields, Fields> mock = (method, packet) => {
                var p = packet.ContainsKey("params") ? packet["params"] as Fields : new Fields();
                string curInt = Convert.ToString(store["WB20P.Interval"]);
                string curAx = Convert.ToString(store["colorSpace.Color"]);
                if (p != null && p.Count > 1) {
                    mockWrites++;
                    foreach (var kv in p) {
                        if (kv.Key == "AccessToken") continue;
                        if (kv.Key == "WB20P.Red") wb20Store[curInt][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Green") wb20Store[curInt][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Blue") wb20Store[curInt][2] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Red") cmsStore[curAx][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Green") cmsStore[curAx][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Blue") cmsStore[curAx][2] = Convert.ToInt32(kv.Value);
                        else {
                            store[kv.Key] = kv.Value;
                            if (kv.Key == "R-Gain") justWroteRGain = true;
                        }
                    }
                    return new Fields { { "status", "ok" } };
                }
                if (method == "WB2PointControl" && dropNextReadbackAfterWrite && justWroteRGain) {
                    dropNextReadbackAfterWrite = false;
                    justWroteRGain = false;
                    throw new IOException("Connessione persa subito dopo applicazione TV prima della conferma!");
                }
                if (method == "getTVStates") return new Fields { { "inputSource", store["inputSource"] }, { "pictureMode", store["pictureMode"] }, { "pictureSize", store["pictureSize"] } };
                if (method == "getVideoStates") return new Fields { { "brightness", store["brightness"] }, { "contrast", store["contrast"] }, { "sharpness", store["sharpness"] }, { "color", store["color"] }, { "tint", store["tint"] } };
                if (method == "WB2PointControl") return new Fields { { "R-Gain", store["R-Gain"] }, { "G-Gain", store["G-Gain"] }, { "B-Gain", store["B-Gain"] }, { "R-Offset", store["R-Offset"] }, { "G-Offset", store["G-Offset"] }, { "B-Offset", store["B-Offset"] } };
                if (method == "WB20P.RedControl") return new Fields { { "WB20P.Red", wb20Store[curInt][0] } };
                if (method == "WB20P.GreenControl") return new Fields { { "WB20P.Green", wb20Store[curInt][1] } };
                if (method == "WB20P.BlueControl") return new Fields { { "WB20P.Blue", wb20Store[curInt][2] } };
                if (method == "colorSpace.RedControl") return new Fields { { "colorSpace.Red", cmsStore[curAx][0] } };
                if (method == "colorSpace.GreenControl") return new Fields { { "colorSpace.Green", cmsStore[curAx][1] } };
                if (method == "colorSpace.BlueControl") return new Fields { { "colorSpace.Blue", cmsStore[curAx][2] } };
                string key = method.EndsWith("Control") ? method.Substring(0, method.Length - 7) : method;
                return store.ContainsKey(key) ? new Fields { { key, store[key] } } : new Fields();
            };

            var tv = new SamsungClient(mock, tok);
            tv.SetWriteUnlocked(true);
            var cfg = new Setup { Hdr = false, Multipoint = true };

            // 1) P0 Drop-After-Write: TV applies R-Gain=19, connection drops BEFORE readback confirmation!
            //    Write-intent was recorded BEFORE sending, and RestoreState reads LIVE value (19 != 10) instead of trusting stale cache (10)!
            using (var rep = new Report(cfg, "Test P0 DropAfterWrite")) {
                var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                dropNextReadbackAfterWrite = true;
                Throws<IOException>(() => tx.Set(0, 19));
                Assert(Convert.ToInt32(store["R-Gain"]) == 19, "P0 TV ha applicato R-Gain=19 prima della caduta conferma");
                tx.TryRestoreSafe(tx.Original);
                Assert(Convert.ToInt32(store["R-Gain"]) == 10, "P0 Rollback live-read ripristina R-Gain=10 anche dopo caduta conferma!");
                rep.Complete("OK");
            }

            // 2) P0 Persistent SHA-256 WAL Journal + P1 PrepareStage real starting state (35, NOT placeholder 50!)
            using (var rep = new Report(cfg, "Test P0 WAL + P1 PrepareStage")) {
                var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                string journalPath = rep.FileName("tv-journal.json");
                Assert(File.Exists(journalPath), "P0 tv-journal.json creato all'avvio transazione");

                // PrepareStage activates CMS Custom and reads REAL Red=35 (NOT placeholder 50!) + persists to SHA-256 journal!
                tx.PrepareStage(false, true);
                int[] liveSnap = ctrl.Snapshot();
                Assert(liveSnap[8] == 35 && liveSnap[9] == 52 && liveSnap[10] == 47, "P1 PrepareStage aggiorna stato ottimizzatore ai valori reali CMS (35/52/47)");
                var journal = tv.LoadBackup(journalPath);
                Assert(journal.Values["colorSpace"] == "Auto" && journal.CmsGrid.ContainsKey("Red") && journal.CmsGrid["Red"][0] == 35,
                    "P0 tv-journal.json SHA-256 contiene colorSpace=Auto e CMS Red reale=35");

                // Mutate from real 35 -> 38, then rollback -> restores 35 AND colorSpace=Auto!
                tx.Set(8, 38);
                Assert(cmsStore["Red"][0] == 38, "P1 CMS Red scritto a 38 partendo da 35 reale");
                tx.TryRestoreSafe(tx.Original);
                Assert(cmsStore["Red"][0] == 35 && Convert.ToString(store["colorSpace"]) == "Auto", "P0+P1 Rollback ripristina Red=35 e colorSpace=Auto");
                rep.Complete("OK");
            }

            // 3) P1 AnchorSdr rejects White 100% exceeding Ceiling (Oltre soglia) AND clears stale MeasuredBlack if all black reads fail
            var mHigh = new FailingBlackOrHighWhiteMeter { WhiteY = 260.0 };
            var cfgAnchor = new Setup { Hdr = false, RelativeSdr = true, Ceiling = 200.0, Black = 0.01, MeasuredBlack = 0.044, Repeat = 3, DarkRepeat = 5 };
            var engHigh = new Engine { C = cfgAnchor.Clone(), Meter = mHigh };
            Throws<InvalidDataException>(() => engHigh.AnchorSdr(true));

            var mFailBlk = new FailingBlackOrHighWhiteMeter { WhiteY = 100.0, FailBlack = true };
            var engBlk = new Engine { C = cfgAnchor.Clone(), Meter = mFailBlk };
            Throws<InvalidDataException>(() => engBlk.AnchorSdr(true));
            Assert(double.IsNaN(engBlk.C.MeasuredBlack) && Math.Abs(engBlk.C.EffectiveBlack - 0.01) < 1e-9,
                "P1 AnchorSdr azzera vecchio MeasuredBlack se tutte le letture nero falliscono");

            // 4) P2 Extended physical PatchKey separates Gamma 2.2 vs 2.4 & HDR MaxCLL/MaxFALL, and ReferenceShifted flags >2% target shift
            var s22 = new Setup { Hdr = false, Gamma = 2.2, White = 100.0, Black = 0.01, RelativeSdr = false };
            var s24 = new Setup { Hdr = false, Gamma = 2.4, White = 100.0, Black = 0.01, RelativeSdr = false };
            var r22 = new Reading(s22, Patterns.Gray(s22, 50), new[] { Patterns.Gray(s22, 50).Target, Patterns.Gray(s22, 50).Target }, "Prima");
            var r24 = new Reading(s24, Patterns.Gray(s24, 50), new[] { Patterns.Gray(s24, 50).Target, Patterns.Gray(s24, 50).Target }, "Dopo");
            Assert(Metrics.ComparePaired(new[] { r22 }, new[] { r24 }).CommonValidCount == 0, "P2 PatchKey separa Gamma 2.2 vs 2.4");

            var sW100 = new Setup { Hdr = false, Gamma = 0.0, White = 100.0, Black = 0.01, RelativeSdr = false };
            var sW115 = new Setup { Hdr = false, Gamma = 0.0, White = 115.0, Black = 0.01, RelativeSdr = false };
            var p100 = Patterns.Gray(sW100, 50);
            var p115 = Patterns.Gray(sW115, 50);
            var r100 = new Reading(sW100, p100, new[] { p100.Target, p100.Target }, "Prima");
            var r115 = new Reading(sW115, p115, new[] { p115.Target, p115.Target }, "Dopo");
            var cmpShift = Metrics.ComparePaired(new[] { r100 }, new[] { r115 });
            Assert(cmpShift.CommonValidCount == 1 && cmpShift.ReferenceShifted, "P2 ComparePaired rileva ReferenceShifted quando target bianco varia >2%");
        }

        static void Hardening054Tests() {
            // 1) P0 Atomic VerifiedOverwrite via File.Replace keeps valid .prev copy
            string atomDir = Local.Folder(@"verifiche\atomic-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string atomFile = Path.Combine(atomDir, "journal.json");
            Local.VerifiedOverwrite(atomFile, "{\"v\":1}");
            Assert(File.ReadAllText(atomFile) == "{\"v\":1}", "Atomic write iniziale v1");
            Local.VerifiedOverwrite(atomFile, "{\"v\":2}");
            Assert(File.ReadAllText(atomFile) == "{\"v\":2}", "Atomic replace v2");
            Assert(File.Exists(atomFile + ".prev") && File.ReadAllText(atomFile + ".prev") == "{\"v\":1}", "Atomic replace conserva .prev=v1");

            // Strict mock Samsung TV: REFUSES any WB20P.* access when WB20PointMode != "On"
            // and REFUSES any colorSpace.Color/Red/Green/Blue access when colorSpace != "Custom"!
            const string tok = "crash_recovery_token";
            var wb20Store = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            for (int step = 5; step <= 100; step += 5) {
                wb20Store[step + "%"] = step == 10 ? new[] { 4, -2, 1 } : new[] { 0, 0, 0 };
            }
            var cmsStore = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) {
                { "Red", new[] { 35, 52, 47 } }, { "Green", new[] { 50, 50, 50 } }, { "Blue", new[] { 50, 50, 50 } },
                { "Cyan", new[] { 50, 50, 50 } }, { "Magenta", new[] { 50, 50, 50 } }, { "Yellow", new[] { 50, 50, 50 } }
            };
            var store = new Fields {
                { "inputSource", "HDMI1" }, { "pictureMode", "Movie" }, { "pictureSize", "16:9" },
                { "brightness", 0 }, { "contrast", 45 }, { "sharpness", 0 }, { "color", 25 }, { "tint", 0 },
                { "backlight", 13 }, { "localDimming", "Standard" }, { "contrastEnhancer", "Off" },
                { "colorTone", "Warm2" }, { "gammaMode", "BT.1886" }, { "gamma.BT1886", 0 },
                { "R-Gain", 10 }, { "G-Gain", 0 }, { "B-Gain", -2 },
                { "R-Offset", 1 }, { "G-Offset", 0 }, { "B-Offset", -1 },
                { "WB20PointMode", "Off" }, { "WB20P.Interval", "5%" },
                { "RGBOnlyMode", "Off" }, { "colorSpace", "Auto" }, { "colorSpace.Color", "Red" },
                { "digitalCleanView", "Off" }, { "filmMode", "Off" }, { "autoMotionPlus", "Off" }
            };

            Func<string, Fields, Fields> strictMock = (method, packet) => {
                bool wb20On = string.Equals(Convert.ToString(store["WB20PointMode"]), "On", StringComparison.OrdinalIgnoreCase);
                bool cmsCustom = string.Equals(Convert.ToString(store["colorSpace"]), "Custom", StringComparison.OrdinalIgnoreCase);
                if (method.StartsWith("WB20P.", StringComparison.OrdinalIgnoreCase) && !wb20On) {
                    throw new IOException("TV REALE: impossibile accedere a " + method + " con WB20PointMode=Off!");
                }
                if (method.StartsWith("colorSpace.", StringComparison.OrdinalIgnoreCase) && !cmsCustom) {
                    throw new IOException("TV REALE: impossibile accedere a " + method + " con colorSpace=" + store["colorSpace"] + "!");
                }
                var p = packet.ContainsKey("params") ? packet["params"] as Fields : new Fields();
                string curInt = Convert.ToString(store["WB20P.Interval"]);
                string curAx = Convert.ToString(store["colorSpace.Color"]);
                if (p != null && p.Count > 1) {
                    foreach (var kv in p) {
                        if (kv.Key == "AccessToken") continue;
                        if (kv.Key == "WB20P.Red") wb20Store[curInt][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Green") wb20Store[curInt][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Blue") wb20Store[curInt][2] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Red") cmsStore[curAx][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Green") cmsStore[curAx][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Blue") cmsStore[curAx][2] = Convert.ToInt32(kv.Value);
                        else store[kv.Key] = kv.Value;
                    }
                    return new Fields { { "status", "ok" } };
                }
                if (method == "getTVStates") return new Fields { { "inputSource", store["inputSource"] }, { "pictureMode", store["pictureMode"] }, { "pictureSize", store["pictureSize"] } };
                if (method == "getVideoStates") return new Fields { { "brightness", store["brightness"] }, { "contrast", store["contrast"] }, { "sharpness", store["sharpness"] }, { "color", store["color"] }, { "tint", store["tint"] } };
                if (method == "WB2PointControl") return new Fields { { "R-Gain", store["R-Gain"] }, { "G-Gain", store["G-Gain"] }, { "B-Gain", store["B-Gain"] }, { "R-Offset", store["R-Offset"] }, { "G-Offset", store["G-Offset"] }, { "B-Offset", store["B-Offset"] } };
                if (method == "WB20P.RedControl") return new Fields { { "WB20P.Red", wb20Store[curInt][0] } };
                if (method == "WB20P.GreenControl") return new Fields { { "WB20P.Green", wb20Store[curInt][1] } };
                if (method == "WB20P.BlueControl") return new Fields { { "WB20P.Blue", wb20Store[curInt][2] } };
                if (method == "colorSpace.RedControl") return new Fields { { "colorSpace.Red", cmsStore[curAx][0] } };
                if (method == "colorSpace.GreenControl") return new Fields { { "colorSpace.Green", cmsStore[curAx][1] } };
                if (method == "colorSpace.BlueControl") return new Fields { { "colorSpace.Blue", cmsStore[curAx][2] } };
                string key = method.EndsWith("Control") ? method.Substring(0, method.Length - 7) : method;
                return store.ContainsKey(key) ? new Fields { { key, store[key] } } : new Fields();
            };

            // 2) P0 Fail-Closed Journal: if tv-journal.json cannot be written (locked exclusively), calibration MUST abort BEFORE touching the TV!
            var tvLock = new SamsungClient(strictMock, tok);
            tvLock.SetWriteUnlocked(true);
            var cfg = new Setup { Hdr = false, Multipoint = true };
            string lockedDir = Local.Folder(@"verifiche\jlock-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string lockedJournal = Path.Combine(lockedDir, "tv-journal.json");
            using (var lockStream = new FileStream(lockedJournal, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
                var ctrlLock = new SamsungTvControls(tvLock, cfg, CancellationToken.None);
                Throws<IOException>(() => ctrlLock.SetJournalPath(lockedJournal));
                Assert(Convert.ToString(store["colorSpace"]) == "Auto" && Convert.ToString(store["WB20PointMode"]) == "Off",
                    "P0 Journal bloccato impedisce qualsiasi modifica al TV");
            }

            // 3) P0 Full Post-Crash Recovery strictly from disk (destroy crashed instance, restore with brand-new SamsungClient on strict TV!)
            string crashJournalPath;
            using (var rep = new Report(cfg, "Test P0 Crash Recovery")) {
                var crashedTv = new SamsungClient(strictMock, tok);
                crashedTv.SetWriteUnlocked(true);
                var crashedCtrl = new SamsungTvControls(crashedTv, cfg, CancellationToken.None);
                var crashedTx = new Transaction(crashedCtrl, crashedCtrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                crashJournalPath = rep.FileName("tv-journal.json");

                crashedTx.PrepareStage(true, true);
                crashedTx.Set(0, 17);   // R-Gain 10 -> 17
                crashedTx.Set(29, 12);  // WB20 10% Red 4 -> 12
                crashedTx.Set(8, 44);   // CMS Red 35 -> 44

                Assert(Convert.ToInt32(store["R-Gain"]) == 17, "Crash setup: R-Gain=17");
                Assert(Convert.ToString(store["WB20PointMode"]) == "On" && wb20Store["10%"][0] == 12, "Crash setup: WB20 On + 10%=12");
                Assert(Convert.ToString(store["colorSpace"]) == "Custom" && cmsStore["Red"][0] == 44, "Crash setup: CMS Custom + Red=44");

                // SIMULATE HARD CRASH: do NOT call TryRestoreSafe; drop references completely!
                crashedTx = null;
                crashedCtrl = null;
                crashedTv = null;
                rep.Complete("Crash simulato");
            }

            // Fresh process / brand-new SamsungClient with ZERO in-memory state from the crashed run!
            var freshTv = new SamsungClient(strictMock, tok);
            freshTv.SetWriteUnlocked(true);
            int restoredCnt = freshTv.RestoreBackup(crashJournalPath, CancellationToken.None, null);
            Assert(restoredCnt >= 5, "P0 RestoreBackup da tv-journal.json ha ripristinato tutti i controlli modificati");
            Assert(Convert.ToInt32(store["R-Gain"]) == 10, "P0 Crash-recovery R-Gain=10");
            Assert(Convert.ToString(store["WB20PointMode"]) == "Off", "P0 Crash-recovery WB20PointMode=Off");
            Assert(Convert.ToString(store["WB20P.Interval"]) == "5%", "P0 Crash-recovery WB20P.Interval=5%");
            Assert(wb20Store["10%"][0] == 4, "P0 Crash-recovery WB20 10% Red=4 (ripristinato PRIMA di spegnere WB20)");
            Assert(Convert.ToString(store["colorSpace"]) == "Auto", "P0 Crash-recovery colorSpace=Auto");
            Assert(Convert.ToString(store["colorSpace.Color"]) == "Red", "P0 Crash-recovery colorSpace.Color=Red");
            Assert(cmsStore["Red"][0] == 35, "P0 Crash-recovery CMS Red=35 (ripristinato PRIMA di tornare ad Auto)");
        }

        sealed class ScriptedMeter : IMeter {
            public int TotalReads;
            public Func<Patch, int, V> Next;
            public V Read(Patch p, CancellationToken stop) {
                stop.ThrowIfCancellationRequested();
                TotalReads++;
                return Next(p, TotalReads);
            }
            public void Dispose() { }
        }

        static void Hardening060Tests() {
            // 1) P0 Argyll ARGYLL_NOT_INTERACTIVE stream-chunk parsing helpers
            Assert(Argyll.HasReadyPrompt("Hit ESC or Q to exit, any other key to take a reading: "), "prompt senza newline riconosciuto");
            Assert(!Argyll.HasCompleteXyzLine("Result is XYZ: 74.379659 79.063556 81.5"), "XYZ troncato a fine chunk non accettato prematuramente");
            Assert(Argyll.HasCompleteXyzLine("Result is XYZ: 74.379659 79.063556 81.594011, D50 Lab: 91.2"), "XYZ completo con virgola riconosciuto");
            Assert(Argyll.HasCompleteXyzLine("Result is XYZ: 74.379659 79.063556 81.594011\r\n"), "XYZ completo con newline riconosciuto");

            // 2) P1 Quality states & separated Photometric vs Chromatic validity + 3-tier low-light thresholds
            var cfg = new Setup { Hdr = false, White = 100.0, Black = 0.01, RelativeSdr = false, Floor = 0.1, Ceiling = 200.0 };
            Patch p50 = Patterns.Gray(cfg, 50);
            var rSingle = new Reading(cfg, p50, new[] { p50.Target }, "Single");
            Assert(rSingle.Quality == ReadingQuality.SingleValid && rSingle.Flag == "" &&
                   rSingle.IsPhotometricValid && rSingle.IsChromaticValid && rSingle.IsStatisticValid && !rSingle.IsAutoCalValid,
                   "0.6.0 SingleValid valida in report/statistiche ma non in AutoCal");
            Assert(Metrics.Summarize(new[] { rSingle }).ValidCount == 1, "SingleValid inclusa in Metrics.Summarize");

            // Real Spyder5 Black 0% scenario: Y=0.1475 nit, σY=0.002 nit (< Max(0.01, 5%)), noisy chromaticity (> 2.0 ΔE00)
            Patch pBlk = Patterns.Gray(cfg, 0);
            var darkChromaNoisy = new[] {
                new V(0.04, 0.145, 0.34),
                new V(0.28, 0.148, 0.04),
                new V(0.06, 0.149, 0.32),
                new V(0.26, 0.146, 0.05),
                new V(0.05, 0.150, 0.30)
            };
            var rDark = new Reading(cfg, pBlk, darkChromaNoisy, "Black");
            Assert(rDark.Quality == ReadingQuality.DarkChromaUncertain && rDark.Flag == "" &&
                   rDark.IsPhotometricValid && !rDark.IsChromaticValid && !rDark.IsStatisticValid && !rDark.IsAutoCalValid,
                   "0.6.0 Nero <0.5 nit con Y stabile: DarkChromaUncertain (fotometrica OK, cromatica esclusa, nessun Flag Instabile)");

            // Verify Engine NEVER retries DarkChromaUncertain even with RetryOnInstability = true!
            int darkIdx = 0;
            var darkMeter = new ScriptedMeter { Next = (pt, n) => darkChromaNoisy[(darkIdx++) % darkChromaNoisy.Length] };
            var engDark = new Engine { C = cfg.Clone(), Meter = darkMeter, Record = (ph, rd) => { } };
            engDark.C.Strategy = AcquisitionStrategy.AdaptiveHcfr;
            engDark.C.RetryOnInstability = true;
            var resDark = engDark.Sample(pBlk, "Grayscale");
            Assert(resDark.Quality == ReadingQuality.DarkChromaUncertain && engDark.InstabilityRetries == 0 && darkMeter.TotalReads == 5,
                   "0.6.0 Nero <0.5 nit non attiva loop di retry (5 letture esatte, 0 retry)");

            // Low-light tier 0.5-5 nit: Y=1.5 nit with σY ~0.03 (< Max(0.01, 4%*1.5)=0.06) and mild chroma noise (~1.4 ΔE < 2.5) -> StableAverage!
            Patch p15 = Patterns.Gray(cfg, 15);
            var lowLightOk = new[] {
                new V(1.40, 1.48, 1.65),
                new V(1.46, 1.52, 1.58),
                new V(1.42, 1.50, 1.62)
            };
            var rLowOk = new Reading(cfg, p15, lowLightOk, "LowOK");
            Assert(rLowOk.Quality == ReadingQuality.StableAverage && rLowOk.IsChromaticValid && rLowOk.IsAutoCalValid,
                   "0.6.0 fascia 0.5-5 nit accetta rumore moderato entro soglie basse luci");

            var lowLightBad = new[] {
                new V(1.30, 1.35, 1.50),
                new V(1.60, 1.65, 1.80),
                new V(1.45, 1.50, 1.65)
            };
            var rLowBad = new Reading(cfg, p15, lowLightBad, "LowBad");
            Assert(rLowBad.Quality == ReadingQuality.Unstable && rLowBad.Flag == "Instabile" && !rLowBad.IsPhotometricValid,
                   "0.6.0 fascia 0.5-5 nit rifiuta oscillazione σY > 4%");

            // 3) P1 HCFR+ Adaptive averaging table + REAL measured Y driving sample count (not nominal target!)
            Assert(Setup.AdaptiveHcfrTargetCount(15.0) == 1, "HCFR >=10 nit -> 1 lettura");
            Assert(Setup.AdaptiveHcfrTargetCount(10.0) == 1, "HCFR 10 nit -> 1 lettura");
            Assert(Setup.AdaptiveHcfrTargetCount(7.5) == 2, "HCFR 5-10 nit -> 2 letture");
            Assert(Setup.AdaptiveHcfrTargetCount(3.2) == 3, "HCFR 2-5 nit -> 3 letture");
            Assert(Setup.AdaptiveHcfrTargetCount(1.4) == 4, "HCFR 1-2 nit -> 4 letture");
            Assert(Setup.AdaptiveHcfrTargetCount(0.3) == 5, "HCFR <1 nit -> 5 letture");

            var telemetryEvents = new List<ReplicaProgress>();
            double injectedY = 42.0;
            var realYMeter = new ScriptedMeter { Next = (pt, n) => Science.D65 * injectedY };
            var engAdapt = new Engine {
                C = cfg.Clone(),
                Meter = realYMeter,
                Record = (ph, rd) => { },
                OnReplicaProgress = prog => telemetryEvents.Add(prog)
            };
            engAdapt.C.Strategy = AcquisitionStrategy.AdaptiveHcfr;

            // Patch nominal target is low (10% gray ~0.4 nit), but REAL measured Y is 42 nit -> MUST take only 1 read!
            injectedY = 42.0;
            realYMeter.TotalReads = 0;
            engAdapt.Sample(Patterns.Gray(engAdapt.C, 10), "AdaptBright");
            Assert(realYMeter.TotalReads == 1, "Adattiva HCFR+ usa Y reale (42 nit -> 1 lettura anche su patch scuro nominale)");

            // Patch nominal target is bright (80% gray ~58 nit), but REAL measured Y is 3.0 nit -> MUST take 3 reads!
            injectedY = 3.0;
            realYMeter.TotalReads = 0;
            telemetryEvents.Clear();
            engAdapt.Sample(Patterns.Gray(engAdapt.C, 80), "AdaptMidDark");
            Assert(realYMeter.TotalReads == 3, "Adattiva HCFR+ usa Y reale (3 nit -> 3 letture)");
            Assert(telemetryEvents.Any(e => e.ReplicaIndex == 3 && e.ReplicaTarget == 3 && Math.Abs(e.ProvisionalY - 3.0) < 0.01),
                   "telemetria live per singola replica emessa correttamente");

            // Fast1x always takes 1 read even at 0.3 nit
            engAdapt.C.Strategy = AcquisitionStrategy.Fast1x;
            injectedY = 0.3;
            realYMeter.TotalReads = 0;
            engAdapt.Sample(Patterns.Gray(engAdapt.C, 5), "FastDark");
            Assert(realYMeter.TotalReads == 1, "Veloce 1:1 esegue sempre 1 lettura");

            // 4) P1 Safe SDR Anchor Reuse via physical PatchKey (hits on exact match, misses on area/fingerprint change)
            var anchorMeter = new ScriptedMeter {
                Next = (pt, n) => pt.Codes.Y >= 250 ? (Science.D65 * 86.73) : (Science.D65 * 0.1475)
            };
            var anchorCfg = new Setup { Hdr = false, RelativeSdr = true, Strategy = AcquisitionStrategy.AdaptiveHcfr, Floor = 0.1, Ceiling = 200.0 };
            var engCache = new Engine { C = anchorCfg, Meter = anchorMeter, Record = (ph, rd) => { }, SignalAuditFingerprint = "SIG-A" };
            engCache.AnchorSdr(true);
            int afterAnchorReads = anchorMeter.TotalReads;
            Assert(afterAnchorReads == 8 && Math.Abs(anchorCfg.MeasuredWhite - 86.73) < 0.01 && Math.Abs(anchorCfg.MeasuredBlack - 0.1475) < 0.001,
                   "AnchorSdr 3W+5B popola cache e ancora W/B reali");

            // Reusing 0% and 100% with post-anchor updated Targets -> ZERO extra meter reads!
            var rWReused = engCache.Sample(Patterns.Gray(anchorCfg, 100), "Grayscale", false, true);
            var rBReused = engCache.Sample(Patterns.Gray(anchorCfg, 0), "Grayscale", false, true);
            Assert(anchorMeter.TotalReads == afterAnchorReads && engCache.AnchorCacheHits == 2 &&
                   Math.Abs(rWReused.P.Target.Y - 86.73) < 0.05 && Math.Abs(rBReused.XYZ.Y - 0.1475) < 0.001,
                   "riutilizzo ancoraggio azzera riletture 0%/100% con target aggiornato");

            // Changing Area (10 -> 25) MUST miss cache!
            var pBigArea = new Patch(anchorCfg, "100%", V.Grey(255), true, -1, 25);
            engCache.Sample(pBigArea, "Grayscale", false, true);
            Assert(anchorMeter.TotalReads > afterAnchorReads, "cambio geometria Area invalida cache ancoraggio");

            // Changing SignalAuditFingerprint MUST miss cache!
            int beforeSigMiss = anchorMeter.TotalReads;
            engCache.SignalAuditFingerprint = "SIG-B";
            engCache.Sample(Patterns.Gray(anchorCfg, 100), "Grayscale", false, true);
            Assert(anchorMeter.TotalReads > beforeSigMiss, "cambio stato catena video invalida cache ancoraggio");

            // 5) Note #3: AutoCal ALWAYS stays strict even when user chose Fast1x!
            var autoCfg = new Setup { Hdr = false, Strategy = AcquisitionStrategy.Fast1x, RetryOnInstability = false, Repeat = 3, Limit = 180, Meter = "SIM" };
            var autoTv = new VirtualTv(autoCfg);
            int minAutoRaw = 999;
            int autoRecordCount = 0;
            using (var repAuto = new Report(autoCfg, "Test AutoCal Strict Override")) {
                var engAuto = new Engine {
                    C = autoCfg,
                    Meter = autoTv,
                    Log = repAuto.Log,
                    Record = (ph, rd) => {
                        autoRecordCount++;
                        if (rd.Raw != null && rd.Raw.Length < minAutoRaw) minAutoRaw = rd.Raw.Length;
                        repAuto.Record(ph, rd);
                    }
                };
                engAuto.Auto(autoTv, repAuto.FileName("backup.json"), false);
                Assert(engAuto.Accepted && engAuto.AnchorCacheHits == 0 && autoRecordCount > 10 && minAutoRaw >= 3 && engAuto.After < engAuto.Before * 0.75,
                       "AutoCal resta rigorosa (zero cache reuse, >=3 repliche per patch) anche con strategia utente Fast1x");
                repAuto.Complete("OK");
            }

            // 6) P2 Explicit "Nessuna CCSS" persistence sentinel ("NONE") vs fresh install ("")
            string prefTmp = Path.Combine(Local.Folder(".temp"), "prefs-test-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json");
            try {
                var disc = new List<string> { @"D:\Google-AI\projects\d65cal\Q90T.ccss" };
                Assert(LocalPrefs.ResolveInitialCorrectionIndex("", disc, true) == 1, "primo avvio vuoto auto-seleziona Q90T.ccss");
                LocalPrefs.SaveCorrection("", prefTmp);
                var loaded = LocalPrefs.Load(prefTmp);
                Assert(LocalPrefs.IsExplicitNoneCorrection(loaded.CorrectionPath), "scelta Nessuna CCSS salva sentinella NONE");
                Assert(LocalPrefs.ResolveInitialCorrectionIndex(loaded.CorrectionPath, disc, true) == 0, "riavvio con NONE mantiene Nessuna correzione");
            } finally {
                try { if (File.Exists(prefTmp)) File.Delete(prefTmp); } catch { }
                try { if (File.Exists(prefTmp + ".prev")) File.Delete(prefTmp + ".prev"); } catch { }
            }

            // 7) P2 Crash-Safe GpuLutGuard: refuses HDR + atomic recovery JSON round-trip
            Throws<InvalidOperationException>(() => new GpuLutGuard("", true));
            string lutTmp = Path.Combine(Local.Folder(".temp"), "lut-test-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json");
            try {
                var rec = new GpuLutRecoveryData {
                    DisplayName = @"\\.\DISPLAY1",
                    TimestampUtc = "2026-12-17T12:00:00Z",
                    Red = Enumerable.Range(0, 256).Select(i => i * 257).ToArray(),
                    Green = Enumerable.Range(0, 256).Select(i => i * 257).ToArray(),
                    Blue = Enumerable.Range(0, 256).Select(i => i * 257).ToArray()
                };
                Local.VerifiedOverwrite(lutTmp, GpuLutGuard.SerializeRecovery(rec));
                var loadedLut = GpuLutGuard.LoadPendingRecovery(lutTmp);
                Assert(loadedLut != null && loadedLut.IsValid && loadedLut.DisplayName == @"\\.\DISPLAY1" && loadedLut.Red[255] == 65535,
                       "GpuLutGuard recovery JSON round-trip valido");
                GpuLutGuard.DiscardPendingRecovery(lutTmp);
                Assert(GpuLutGuard.LoadPendingRecovery(lutTmp) == null, "GpuLutGuard Discard rimuove file ripristino");
            } finally {
                GpuLutGuard.DiscardPendingRecovery(lutTmp);
            }

            // 8) Embedded multi-resolution application icon resource
            Assert(StudioTheme.AppIcon != null && StudioTheme.AppIcon.Width >= 16, "icona embedded D65Cal.icon.ico caricata correttamente");
        }

        static byte[] MakeSyntheticIccWithTagPayload(string tag, byte[] payload) {
            int dataOffset = 144;
            byte[] b = new byte[dataOffset + payload.Length];
            b[36] = (byte)'a'; b[37] = (byte)'c'; b[38] = (byte)'s'; b[39] = (byte)'p';
            b[131] = 1; // 1 tag
            for (int k = 0; k < 4; k++) b[132 + k] = (byte)tag[k];
            b[136] = (byte)((dataOffset >> 24) & 0xFF);
            b[137] = (byte)((dataOffset >> 16) & 0xFF);
            b[138] = (byte)((dataOffset >> 8) & 0xFF);
            b[139] = (byte)(dataOffset & 0xFF);
            int len = payload.Length;
            b[140] = (byte)((len >> 24) & 0xFF);
            b[141] = (byte)((len >> 16) & 0xFF);
            b[142] = (byte)((len >> 8) & 0xFF);
            b[143] = (byte)(len & 0xFF);
            Buffer.BlockCopy(payload, 0, b, dataOffset, payload.Length);
            return b;
        }

        static void Hardening061Tests() {
            // 1) Microsoft WCS ICC MS00 tag parsing (calibration OneDimensionLut -> fail; generic MS00 -> warn)
            byte[] ms00CalPayload = Encoding.Unicode.GetBytes("<ColorDeviceModel><OneDimensionLut><Calibration/></OneDimensionLut></ColorDeviceModel>");
            var iccMs00Cal = SignalAudit.ParseIccBytes(MakeSyntheticIccWithTagPayload("MS00", ms00CalPayload));
            Assert(iccMs00Cal.ValidHeader && iccMs00Cal.HasMs00 && iccMs00Cal.Ms00HasCalibration,
                   "0.6.1 parser ICC MS00 rileva OneDimensionLut/Calibration UTF-16LE");
            var audMs00Cal = new SignalAuditResult {
                ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false,
                GammaRampReadable = true, GammaRampLinear = true,
                IccQuerySucceeded = true, IccProfile = "CalibratedDisplayProfile-5.icc", IccInfo = iccMs00Cal,
                NightLightKnown = true, NightLightEnabled = false
            };
            SignalAudit.Evaluate(audMs00Cal, false);
            Assert(audMs00Cal.HasFail && audMs00Cal.Items.Any(i => i.Check == "Profilo ICC" && i.Severity == "fail" && i.Value.Contains("MS00")),
                   "0.6.1 profilo ICC con MS00 calibration valutato fail");

            byte[] ms00PlainPayload = Encoding.Unicode.GetBytes("<ColorDeviceModel><GamutBoundary/></ColorDeviceModel>");
            var iccMs00Plain = SignalAudit.ParseIccBytes(MakeSyntheticIccWithTagPayload("MS00", ms00PlainPayload));
            Assert(iccMs00Plain.ValidHeader && iccMs00Plain.HasMs00 && !iccMs00Plain.Ms00HasCalibration,
                   "0.6.1 parser ICC MS00 senza LUT calibrazione");
            var audMs00Plain = new SignalAuditResult {
                ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false,
                GammaRampReadable = true, GammaRampLinear = true,
                IccQuerySucceeded = true, IccProfile = "CustomWcs.icc", IccInfo = iccMs00Plain,
                NightLightKnown = true, NightLightEnabled = false
            };
            SignalAudit.Evaluate(audMs00Plain, false);
            Assert(!audMs00Plain.HasFail && audMs00Plain.Items.Any(i => i.Check == "Profilo ICC" && i.Severity == "warn" && i.Value.Contains("MS00")),
                   "0.6.1 profilo ICC MS00 generico valutato warn");

            // 2) WCS Calibration Management state (warn when enabled, ok when disabled)
            var audWcsOn = new SignalAuditResult {
                ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false,
                GammaRampReadable = true, GammaRampLinear = true,
                IccQuerySucceeded = true, IccProfile = "sRGB Color Space Profile.icm", IccInfo = new IccInspection { FileReadable = true, ValidHeader = true },
                NightLightKnown = true, NightLightEnabled = false,
                WcsCalibrationKnown = true, WcsCalibrationEnabled = true
            };
            SignalAudit.Evaluate(audWcsOn, false);
            Assert(!audWcsOn.HasFail && audWcsOn.Items.Any(i => i.Check == "Calibrazione WCS" && i.Severity == "warn"),
                   "0.6.1 WCS Calibration Management attivo valutato warn");
            audWcsOn.WcsCalibrationEnabled = false;
            SignalAudit.Evaluate(audWcsOn, false);
            Assert(audWcsOn.AllOk && audWcsOn.Items.Any(i => i.Check == "Calibrazione WCS" && i.Severity == "ok"),
                   "0.6.1 WCS Calibration Management disattivo valutato ok");

            // 3) Suspect background LUT processes vs Confirmed interference (presence alone is warn, never fail!)
            var det = SignalAudit.DetectLutLockers(new[] { "explorer", "CPKeeper", "DisplayCAL-apply-profiles", "flux", "D65Cal" });
            Assert(det.Count == 3 && det.Any(x => x.Contains("CPKeeper")) && det.Any(x => x.Contains("DisplayCAL")) && det.Any(x => x.Contains("flux")),
                   "0.6.1 DetectLutLockers riconosce CPKeeper, DisplayCAL e flux");
            Assert(SignalAudit.DetectLutLockers(new[] { "explorer", "D65Cal", "svchost" }).Count == 0,
                   "0.6.1 DetectLutLockers pulito senza processi LUT");
            var audSuspect = new SignalAuditResult {
                ColorEncoding = 0, BitsPerChannel = 8, HdrEnabled = false,
                GammaRampReadable = true, GammaRampLinear = true,
                IccQuerySucceeded = true, IccProfile = "sRGB Color Space Profile.icm", IccInfo = new IccInspection { FileReadable = true, ValidHeader = true },
                NightLightKnown = true, NightLightEnabled = false,
                ActiveLutLockers = new List<string> { "CPKeeper (Color Profile Keeper)" }
            };
            SignalAudit.Evaluate(audSuspect, false);
            Assert(!audSuspect.HasFail && audSuspect.Items.Any(i => i.Check == "Software LUT (sospetti)" && i.Severity == "warn" && i.Detail.IndexOf("non prova di interferenza", StringComparison.OrdinalIgnoreCase) >= 0),
                   "0.6.1 presenza processo LUT segnalata come sospetto (warn) e mai come interferenza accertata (fail)");

            // 4) GpuLutGuard.CheckRampMatchesExpected: 1:1 enforced AND non-linear baseline stability + HDR handling
            ushort[] linR = new ushort[256], linG = new ushort[256], linB = new ushort[256];
            ushort[] nonLinR = new ushort[256], nonLinG = new ushort[256], nonLinB = new ushort[256];
            ushort[] driftedG = new ushort[256];
            for (int i = 0; i < 256; i++) {
                linR[i] = linG[i] = linB[i] = (ushort)(i * 257);
                nonLinR[i] = (ushort)(i * 250);
                nonLinG[i] = (ushort)(i * 240);
                nonLinB[i] = (ushort)(i * 255);
                driftedG[i] = (ushort)(i == 200 ? Math.Min(65535, nonLinG[i] + 900) : nonLinG[i]);
            }
            int d;
            Assert(GpuLutGuard.CheckRampMatchesExpected(true, nonLinR, nonLinG, nonLinB, linR, linG, linB, out d) && d == 0,
                   "0.6.1 CheckRampMatchesExpected(1:1) accetta ramp lineare");
            Assert(!GpuLutGuard.CheckRampMatchesExpected(true, nonLinR, nonLinG, nonLinB, nonLinR, nonLinG, nonLinB, out d) && d > 128,
                   "0.6.1 CheckRampMatchesExpected(1:1) rifiuta ramp non lineare");
            Assert(GpuLutGuard.CheckRampMatchesExpected(false, nonLinR, nonLinG, nonLinB, nonLinR, nonLinG, nonLinB, out d) && d == 0,
                   "0.6.1 CheckRampMatchesExpected(baseline) accetta LUT non lineare stabile");
            Assert(!GpuLutGuard.CheckRampMatchesExpected(false, nonLinR, nonLinG, nonLinB, nonLinR, driftedG, nonLinB, out d) && d >= 900,
                   "0.6.1 CheckRampMatchesExpected(baseline) rileva variazione rispetto a baseline non lineare");
            // HDR: enforceLinearMode=true throws, enforceLinearMode=false safely becomes no-op
            Throws<InvalidOperationException>(() => new GpuLutGuard("", true, null, null, true));
            using (var hdrNoOp = new GpuLutGuard("", true, null, null, false)) {
                Assert(!hdrNoOp.HasBaseline && !hdrNoOp.Active && hdrNoOp.VerifyStillLinear("test") == "",
                       "0.6.1 GpuLutGuard(HDR, enforceLinear=false) resta no-op sicuro");
            }
            Assert(GpuLutGuard.BuildAuditOnlySummary(null, true).Contains("HDR10"), "0.6.1 BuildAuditOnlySummary HDR10");
            Assert(GpuLutGuard.BuildAuditOnlySummary(audMs00Plain, false).Contains("lineare 1:1"), "0.6.1 BuildAuditOnlySummary SDR lineare");

            // 5) Per-replica LUT verification (before & after EVERY replica) + strict measurement invalidation
            var sdr = new Setup { Hdr = false, White = 100.0, Black = 0.01, RelativeSdr = false, Repeat = 3, DarkRepeat = 5, Strategy = AcquisitionStrategy.StrictLab };
            var cm = new CountingFlakyMeter();
            var stages = new List<string>();
            int recorded = 0;
            var engOk = new Engine {
                C = sdr,
                Meter = cm,
                Record = (ph, rd) => recorded++,
                CheckLutIntegrity = st => { stages.Add(st); return ""; }
            };
            engOk.Sample(Patterns.Gray(sdr, 80), "Test");
            Assert(cm.TotalReads == 3 && recorded == 1 && stages.Count == 6 &&
                   stages[0].Contains("prima di") && stages[1].Contains("dopo") &&
                   stages[4].Contains("replica 3/3") && stages[5].Contains("replica 3/3"),
                   "0.6.1 verifica LUT eseguita prima e dopo OGNI singola replica (6 check per 3 repliche)");

            // Interference BEFORE replica 2/3 -> throws immediately, stops before meter read #2, 0 records saved!
            cm.TotalReads = 0; recorded = 0; int callIdx = 0;
            var engFailPre = new Engine {
                C = sdr,
                Meter = cm,
                Record = (ph, rd) => recorded++,
                CheckLutIntegrity = st => (++callIdx == 3) ? "INTERFERENZA LUT ACCERTATA (" + st + "): simulata pre-replica 2" : ""
            };
            Throws<InvalidOperationException>(() => engFailPre.Sample(Patterns.Gray(sdr, 80), "Test"));
            Assert(cm.TotalReads == 1 && recorded == 0,
                   "0.6.1 interferenza prima della replica 2/3 interrompe subito senza leggere ne registrare il patch");

            // Interference AFTER replica 1/3 -> throws immediately after read #1, 0 records saved (invalidated!)
            cm.TotalReads = 0; recorded = 0; callIdx = 0;
            var engFailPost = new Engine {
                C = sdr,
                Meter = cm,
                Record = (ph, rd) => recorded++,
                CheckLutIntegrity = st => (++callIdx == 2) ? "INTERFERENZA LUT ACCERTATA (" + st + "): simulata post-replica 1" : ""
            };
            Throws<InvalidOperationException>(() => engFailPost.Sample(Patterns.Gray(sdr, 80), "Test"));
            Assert(cm.TotalReads == 1 && recorded == 0,
                   "0.6.1 interferenza dopo la replica 1/3 invalida la misura senza mai registrarla");

            // AnchorSdr black loop MUST NOT swallow InvalidOperationException from LUT interference!
            var sdrRel = sdr.Clone();
            sdrRel.RelativeSdr = true;
            cm.TotalReads = 0;
            var engAnchorFail = new Engine {
                C = sdrRel,
                Meter = cm,
                CheckLutIntegrity = st => st.Contains("Nero 0%") ? "INTERFERENZA LUT ACCERTATA (" + st + "): nero" : ""
            };
            Throws<InvalidOperationException>(() => engAnchorFail.AnchorSdr(true));

            // 6) AutoCal safe TV rollback on mid-calibration LUT interference!
            var autoCfg = new Setup { Hdr = false, RelativeSdr = false, Repeat = 2, DarkRepeat = 2, Limit = 40, Meter = "SIM" };
            var autoTv = new VirtualTv(autoCfg);
            int[] origSnap = (int[])autoTv.Snapshot().Clone();
            bool tvModifiedWhenFaultHit = false;
            string autoErr = "";
            string repHtmlPath, repLogPath, repAudPath;
            using (var repAuto = new Report(autoCfg, "Test 0.6.1 AutoCal Rollback su Interferenza LUT")) {
                var engAuto = new Engine {
                    C = autoCfg,
                    Meter = autoTv,
                    Log = repAuto.Log,
                    Record = repAuto.Record,
                    CheckLutIntegrity = st => {
                        if (!autoTv.Snapshot().SequenceEqual(origSnap)) {
                            tvModifiedWhenFaultHit = true;
                            return "INTERFERENZA LUT ACCERTATA (" + st + "): CPKeeper simulato mid-AutoCal";
                        }
                        return "";
                    }
                };
                try {
                    engAuto.Auto(autoTv, repAuto.FileName("backup.json"), false);
                } catch (InvalidOperationException ex) {
                    autoErr = ex.Message;
                }
                repAuto.LutSessionSummary = "LUT GPU: INTERFERENZA ACCERTATA — " + autoErr + " · ripristino originale VERIFICATO (diff 0)";
                repAuto.Complete("Errore · " + autoErr);
                repHtmlPath = repAuto.FileName("report.html");
                repLogPath = repAuto.FileName("registro.txt");
                repAudPath = repAuto.FileName("signal-audit.json");
            }

            Assert(tvModifiedWhenFaultHit && autoErr.Contains("INTERFERENZA LUT ACCERTATA"),
                   "0.6.1 AutoCal rileva interferenza LUT dopo modifica registri TV");
            Assert(autoTv.Snapshot().SequenceEqual(origSnap),
                   "0.6.1 AutoCal esegue rollback completo del TV su interferenza LUT");

            string html = File.ReadAllText(repHtmlPath);
            string logTxt = File.ReadAllText(repLogPath);
            string audJson = File.ReadAllText(repAudPath);
            Assert(html.Contains("INTERFERENZA ACCERTATA") && html.Contains("ripristino originale VERIFICATO (diff 0)") && html.Contains("class='bad'"),
                   "0.6.1 report.html riporta stato LUT effettivo e ripristino verificato con evidenziazione");
            Assert(logTxt.Contains("ripristino originale VERIFICATO (diff 0)") && logTxt.Contains("Rollback"),
                   "0.6.1 registro.txt documenta rollback TV e ripristino LUT verificato");
            Assert(audJson.Contains("\"lutSessionSummary\"") && audJson.Contains("ripristino originale VERIFICATO"),
                   "0.6.1 signal-audit.json include lutSessionSummary");

            // 7) Report finalization with clean 1:1 verified restore + MS00/WCS/lockers DTO fields
            using (var repOk = new Report(sdr, "Test 0.6.1 Report LUT 1:1 Verificata")) {
                audMs00Cal.WcsCalibrationKnown = true;
                audMs00Cal.WcsCalibrationEnabled = true;
                audMs00Cal.ActiveLutLockers = new List<string> { "CPKeeper (Color Profile Keeper)" };
                SignalAudit.Evaluate(audMs00Cal, false);
                repOk.SignalCheck = audMs00Cal;
                repOk.LutSessionSummary = "LUT GPU: 1:1 temporanea applicata e verificata prima e dopo ogni replica (dev 4326→0) · ripristino originale VERIFICATO (diff 0).";
                repOk.Complete("Completata");
                string htmlOk = File.ReadAllText(repOk.FileName("report.html"));
                string jsonOk = File.ReadAllText(repOk.FileName("signal-audit.json"));
                Assert(htmlOk.Contains("1:1 temporanea applicata e verificata") && htmlOk.Contains("ripristino originale VERIFICATO (diff 0)"),
                       "0.6.1 report.html finale documenta LUT 1:1 effettiva e ripristino verificato");
                Assert(jsonOk.Contains("\"iccMs00HasCalibration\":true") && jsonOk.Contains("\"wcsCalibrationEnabled\":true") &&
                       jsonOk.Contains("CPKeeper") && jsonOk.Contains("\"lutSessionSummary\""),
                       "0.6.1 signal-audit.json esporta iccMs00HasCalibration, wcsCalibrationEnabled, activeLutLockers e lutSessionSummary");
            }
        }

        static void CustomSdrGammaTests() {
            // 1) Presets, bounds (1.60..3.00), 0.01 precision, and distinct BT.1886 mode
            Assert(Setup.GammaPresets.Length == 5 &&
                   Math.Abs(Setup.GammaPresets[0] - 1.80) < 1e-9 &&
                   Math.Abs(Setup.GammaPresets[1] - 2.00) < 1e-9 &&
                   Math.Abs(Setup.GammaPresets[2] - 2.20) < 1e-9 &&
                   Math.Abs(Setup.GammaPresets[3] - 2.40) < 1e-9 &&
                   Math.Abs(Setup.GammaPresets[4] - 2.60) < 1e-9,
                   "Preset SDR gamma esatti: 1.8, 2.0, 2.2, 2.4, 2.6");
            Assert(Setup.MatchGammaPresetIndex(0.0) == -1 && Setup.MatchGammaPresetIndex(1.80) == 0 &&
                   Setup.MatchGammaPresetIndex(2.60) == 4 && Setup.MatchGammaPresetIndex(1.95) == -1 &&
                   Setup.MatchGammaPresetIndex(2.15) == -1,
                   "MatchGammaPresetIndex distingue BT.1886, preset e personalizzati (1.95/2.15)");
            Near(Setup.NormalizeGamma(0.0), 0.0, 1e-12);
            Near(Setup.NormalizeGamma(-2.0), 0.0, 1e-12);
            Near(Setup.NormalizeGamma(double.NaN), 0.0, 1e-12);
            Near(Setup.NormalizeGamma(1.20), 1.60, 1e-12);
            Near(Setup.NormalizeGamma(3.50), 3.00, 1e-12);
            Near(Setup.NormalizeGamma(1.954), 1.95, 1e-12);
            Near(Setup.NormalizeGamma(2.156), 2.16, 1e-12);
            Near(Setup.NormalizeGamma(1.95), 1.95, 1e-12);
            Near(Setup.NormalizeGamma(2.15), 2.15, 1e-12);

            double parsed;
            Assert(Setup.TryParseCustomGamma("1.95", out parsed) && Math.Abs(parsed - 1.95) < 1e-12, "TryParseCustomGamma 1.95");
            Assert(Setup.TryParseCustomGamma("2,15", out parsed) && Math.Abs(parsed - 2.15) < 1e-12, "TryParseCustomGamma virgola 2,15");
            Assert(Setup.TryParseCustomGamma("1.40", out parsed) && Math.Abs(parsed - 1.60) < 1e-12, "TryParseCustomGamma clamp inferiore 1.60");
            Assert(Setup.TryParseCustomGamma("3.80", out parsed) && Math.Abs(parsed - 3.00) < 1e-12, "TryParseCustomGamma clamp superiore 3.00");
            Assert(Setup.TryParseCustomGamma("2.146", out parsed) && Math.Abs(parsed - 2.15) < 1e-12, "TryParseCustomGamma arrotondamento 0.01");
            Assert(!Setup.TryParseCustomGamma("abc", out parsed) && !Setup.TryParseCustomGamma("-1.5", out parsed), "TryParseCustomGamma rifiuta input invalidi");

            // 2) EOTF forward + inverse & Grayscale target propagation across BT.1886, presets, bounds, and 1.95/2.15
            double[] testGammas = { 0.0, 1.60, 1.80, 1.95, 2.00, 2.15, 2.20, 2.40, 2.60, 3.00 };
            foreach (double g in testGammas) {
                var cfg = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.05, Gamma = g };
                Assert(cfg.IsBt1886 == (g == 0.0), "IsBt1886 coerente per g=" + g);
                foreach (double v in new[] { 0.1, 0.25, 0.5, 0.75, 0.9 }) {
                    double y = cfg.Decode(v);
                    double back = cfg.Encode(y);
                    Near(back, v, 1e-9);
                    if (g > 0.0) Near(y, 100.0 * Math.Pow(v, g), 1e-9);
                }
                var p50 = Patterns.Gray(cfg, 50);
                double s50 = cfg.Signal(p50.Codes.Y);
                double expectedY = g == 0.0 ? Science.BT1886(s50, 100.0, 0.05) : 100.0 * Math.Pow(s50, g);
                Near(p50.Linear.Y, expectedY, 1e-9);
                Near(p50.Target.Y, expectedY, 1e-7);
                var perfRead = new Reading(cfg, p50, new[] { p50.Target, p50.Target }, "Test");
                Near(perfRead.Delta, 0.0, 1e-6);
                if (g > 0.0) Near(perfRead.Gamma, g, 1e-7);
            }
            // Distinct BT.1886 vs Power 2.40 at low luminance with non-zero black lift
            var btCfg = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.10, Gamma = 0.0 };
            var g24Cfg = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.10, Gamma = 2.40 };
            Assert(Math.Abs(btCfg.Decode(0.10) - g24Cfg.Decode(0.10)) > 0.25, "BT.1886 resta distinta da Gamma potenza 2.40");
            Assert(btCfg.GammaShortLabel == "BT.1886" && new Setup { Gamma = 1.95 }.GammaShortLabel == "γ 1.95" &&
                   new Setup { Gamma = 2.15 }.GammaLabel == "Gamma 2.15",
                   "Etichette gamma a 2 decimali e BT.1886");

            // Constant APL background code adapts to gamma
            var apl195 = new Setup { Hdr = false, RelativeSdr = false, Constant = true, Apl = 20.0, Area = 10, Gamma = 1.95 };
            var apl260 = new Setup { Hdr = false, RelativeSdr = false, Constant = true, Apl = 20.0, Area = 10, Gamma = 2.60 };
            Assert(Patterns.Gray(apl195, 50).Back < Patterns.Gray(apl260, 50).Back,
                   "Sfondo APL costante ricalcolato con l'esponente gamma attivo");

            // 3) CMS 75% & ColorChecker 24 propagation for custom gammas 1.95 & 2.15
            var c195 = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.01, Gamma = 1.95 };
            var c215 = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.01, Gamma = 2.15 };
            var c260 = new Setup { Hdr = false, RelativeSdr = false, White = 100.0, Black = 0.01, Gamma = 2.60 };
            var cmsRed100_195 = Patterns.Colour75(c195, 0, 1.0);
            var cmsRed100_215 = Patterns.Colour75(c215, 0, 1.0);
            Assert(cmsRed100_195.Codes.X == 191 && cmsRed100_215.Codes.X == 191 && cmsRed100_195.Target.Y > cmsRed100_215.Target.Y,
                   "CMS 75% stimolo mantiene codice 191 Full con target Y coerente al gamma (1.95 > 2.15)");
            var cmsRed50_195 = Patterns.Colour75(c195, 0, 0.50);
            var cmsRed50_260 = Patterns.Colour75(c260, 0, 0.50);
            Assert(cmsRed50_195.Codes.Y < cmsRed50_260.Codes.Y, "CMS 50% sat adatta i codici secondari al gamma");
            var cc0_195 = Patterns.ColorCheckerPatch(c195, 0, 100.0);
            var cc0_215 = Patterns.ColorCheckerPatch(c215, 0, 100.0);
            var cc0_260 = Patterns.ColorCheckerPatch(c260, 0, 100.0);
            Assert(cc0_195.Codes.X < cc0_215.Codes.X && cc0_215.Codes.X < cc0_260.Codes.X,
                   "ColorChecker adatta i codici RGB al gamma (1.95 < 2.15 < 2.60)");
            Assert(c195.Delta(cc0_195.Target, cc0_215.Target) < 1.0 && c215.Delta(cc0_215.Target, cc0_260.Target) < 1.0,
                   "Target fisico ColorChecker preservato tra gamma 1.95, 2.15 e 2.60");

            // 4) AutoCal end-to-end with non-standard custom gammas 1.95 and 2.15 + Report export verification
            foreach (double customG in new[] { 1.95, 2.15 }) {
                var aCfg = new Setup { Hdr = false, RelativeSdr = false, Gamma = customG, Limit = 140, Meter = "SIM" };
                var aTv = new VirtualTv(aCfg);
                bool allPatchesCarryGamma = true;
                string htmlPath, logPath, cfgPath, csvPath;
                using (var rep = new Report(aCfg, "Test AutoCal Gamma " + customG.ToString("F2", CultureInfo.InvariantCulture))) {
                    var eng = new Engine {
                        C = aCfg,
                        Meter = aTv,
                        Log = rep.Log,
                        Record = (ph, rd) => {
                            if (Math.Abs(rd.P.GammaSetting - customG) > 1e-6) allPatchesCarryGamma = false;
                            rep.Record(ph, rd);
                        }
                    };
                    eng.Auto(aTv, rep.FileName("backup.json"), false);
                    Assert(eng.Accepted && eng.After < eng.Before * 0.70 && allPatchesCarryGamma,
                           "AutoCal converge con gamma personalizzato " + customG.ToString("F2", CultureInfo.InvariantCulture));
                    rep.Complete("Completata");
                    htmlPath = rep.FileName("report.html");
                    logPath = rep.FileName("registro.txt");
                    cfgPath = rep.FileName("condizioni.json");
                    csvPath = rep.FileName("risultati.csv");
                }
                string gStr = customG.ToString("F2", CultureInfo.InvariantCulture);
                Assert(File.ReadAllText(htmlPath).Contains("γ " + gStr), "report.html esporta gamma " + gStr);
                Assert(File.ReadAllText(logPath).Contains("γ " + gStr), "registro.txt logga gamma " + gStr);
                Assert(File.ReadAllText(cfgPath).Contains("\"Gamma\":" + gStr), "condizioni.json serializza Gamma=" + gStr);
                string csvText = File.ReadAllText(csvPath);
                Assert(csvText.Contains(",gamma_target") && csvText.Contains("\"" + gStr + "\""),
                       "risultati.csv contiene colonna gamma_target con esponente " + gStr);
            }
            // Verify CSV gamma_target for BT.1886 and HDR10 PQ too
            string btCsvPath, pqCsvPath;
            using (var rBt = new Report(btCfg, "Test CSV BT.1886")) {
                var p50 = Patterns.Gray(btCfg, 50);
                rBt.Record("Prima", new Reading(btCfg, p50, new[] { p50.Target, p50.Target }, "Prima"));
                rBt.Complete("OK");
                btCsvPath = rBt.FileName("risultati.csv");
            }
            var pqCfg = new Setup { Hdr = true, HdrDiffuseWhite = 100.0 };
            using (var rPq = new Report(pqCfg, "Test CSV PQ")) {
                var pPq = Patterns.Gray(pqCfg, 100);
                rPq.Record("Prima", new Reading(pqCfg, pPq, new[] { pPq.Target, pPq.Target }, "Prima"));
                rPq.Complete("OK");
                pqCsvPath = rPq.FileName("risultati.csv");
            }
            Assert(File.ReadAllText(btCsvPath).Contains("\"BT.1886\""), "risultati.csv esporta BT.1886 in gamma_target");
            Assert(File.ReadAllText(pqCsvPath).Contains("\"PQ\""), "risultati.csv esporta PQ in gamma_target in HDR10");

            // 5) GammaChart dynamic axis scaling across 1.60..3.00 AND extreme measured values (<1.2 / >3.4)
            double gMin, gMax, gStep;
            GammaChart.ComputeAxisBounds(0.0, new[] { 2.25, 2.38 }, out gMin, out gMax, out gStep);
            Near(gMin, 1.8, 1e-9); Near(gMax, 2.8, 1e-9);
            GammaChart.ComputeAxisBounds(1.60, new[] { 1.58, 1.62 }, out gMin, out gMax, out gStep);
            Assert(gMin <= 1.50 && gMax >= 2.8, "GammaChart espande asse inferiore per gamma 1.60");
            GammaChart.ComputeAxisBounds(3.00, new[] { 2.96, 3.04 }, out gMin, out gMax, out gStep);
            Assert(gMin <= 1.8 && gMax >= 3.2, "GammaChart espande asse superiore per gamma 3.00");
            GammaChart.ComputeAxisBounds(2.20, new[] { 0.95, 3.85 }, out gMin, out gMax, out gStep);
            Assert(gMin <= 0.90 && gMax >= 3.90 && gStep >= 0.4,
                   "GammaChart non clippa valori misurati estremi sotto 1.2 o sopra 3.4");

            // RightDrawer gamma controls explicitly lock/unlock during active measurement sessions
            var testTheme = StudioTheme.BuildStyles();
            var testDrawer = new RightDrawer(new Setup(), testTheme);
            testDrawer.SetSessionLocked(true);
            Assert(!testDrawer.CbGamma.IsEnabled && !testDrawer.SpCustomGamma.IsEnabled && !testDrawer.BtnApplyTargets.IsEnabled,
                   "RightDrawer blocca selettore gamma e controlli target durante una misurazione");
            testDrawer.SetSessionLocked(false);
            Assert(testDrawer.CbGamma.IsEnabled && testDrawer.SpCustomGamma.IsEnabled && testDrawer.BtnApplyTargets.IsEnabled,
                   "RightDrawer sblocca selettore gamma e controlli target al termine");

            // 6) Cache invalidation & PatchKey separation on gamma change
            Assert(Metrics.PatchKey(Patterns.Gray(c195, 50)) != Metrics.PatchKey(Patterns.Gray(c215, 50)) &&
                   Metrics.PatchKey(Patterns.Gray(c195, 50)) != Metrics.PatchKey(Patterns.Gray(btCfg, 50)),
                   "PatchKey distingue BT.1886, 1.95 e 2.15");
            var pre195 = new Reading(c195, Patterns.Gray(c195, 50), new[] { Patterns.Gray(c195, 50).Target, Patterns.Gray(c195, 50).Target }, "Prima");
            var post215 = new Reading(c215, Patterns.Gray(c215, 50), new[] { Patterns.Gray(c215, 50).Target, Patterns.Gray(c215, 50).Target }, "Dopo");
            Assert(Metrics.ComparePaired(new[] { pre195 }, new[] { post215 }).CommonValidCount == 0,
                   "ComparePaired non accoppia patch con riferimento gamma diverso");

            var cacheCfg = new Setup { Hdr = false, RelativeSdr = true, Strategy = AcquisitionStrategy.AdaptiveHcfr, Repeat = 2, DarkRepeat = 2, Gamma = 1.95 };
            var cacheMeter = new CountingFlakyMeter();
            var cacheEng = new Engine { C = cacheCfg, Meter = cacheMeter, Record = (ph, rd) => { } };
            cacheEng.AnchorSdr(false);
            int afterAnchor = cacheMeter.TotalReads;
            cacheEng.Sample(Patterns.Gray(cacheCfg, 100), "Prima", false, true);
            Assert(cacheEng.AnchorCacheHits == 1 && cacheMeter.TotalReads == afterAnchor,
                   "Cache ancoraggio valida con stesso gamma 1.95");
            cacheCfg.Gamma = 2.15;
            cacheEng.Sample(Patterns.Gray(cacheCfg, 100), "Prima", false, true);
            Assert(cacheEng.AnchorCacheHits == 1 && cacheMeter.TotalReads > afterAnchor,
                   "Cambio gamma 1.95 -> 2.15 invalida correttamente anchorRawCache");

            // 7) LocalPrefs & Setup JSON backward compatibility + persistence round-trip
            string prefTmp = Path.Combine(Local.Folder(".temp"), "gamma-prefs-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json");
            try {
                // Legacy config-local.json with NO gamma keys at all
                Local.VerifiedOverwrite(prefTmp, "{\"TvIp\":\"192.168.1.50\",\"CorrectionPath\":\"NONE\"}");
                var legacy = LocalPrefs.Load(prefTmp);
                Assert(legacy.TvIp == "192.168.1.50" && legacy.ResolveSdrGamma() == 0.0 && Math.Abs(legacy.ResolveCustomGammaValue() - 2.20) < 1e-9,
                       "Retrocompatibilità config-local.json legacy senza campi gamma -> BT.1886");

                // Out-of-range sanitization
                Local.VerifiedOverwrite(prefTmp, "{\"TvIp\":\"192.168.1.50\",\"SdrGammaMode\":\"Power\",\"SdrGammaValue\":9.99}");
                Near(LocalPrefs.Load(prefTmp).ResolveSdrGamma(), 3.00, 1e-9);
                Local.VerifiedOverwrite(prefTmp, "{\"TvIp\":\"192.168.1.50\",\"SdrGammaMode\":\"Power\",\"SdrGammaValue\":0.40}");
                Near(LocalPrefs.Load(prefTmp).ResolveSdrGamma(), 1.60, 1e-9);

                // Round-trip 2.15 -> BT.1886 (preserves last custom value 2.15!) -> 1.95
                LocalPrefs.SaveSdrGamma(2.15, 2.15, prefTmp);
                var p215 = LocalPrefs.Load(prefTmp);
                Near(p215.ResolveSdrGamma(), 2.15, 1e-9);
                LocalPrefs.SaveSdrGamma(0.0, 2.15, prefTmp);
                var pBt = LocalPrefs.Load(prefTmp);
                Assert(pBt.ResolveSdrGamma() == 0.0 && Math.Abs(pBt.ResolveCustomGammaValue() - 2.15) < 1e-9,
                       "Persistenza BT.1886 conserva ultimo esponente personalizzato 2.15");
                LocalPrefs.SaveSdrGamma(1.95, 1.95, prefTmp);
                Near(LocalPrefs.Load(prefTmp).ResolveSdrGamma(), 1.95, 1e-9);

                // Legacy Setup JSON (condizioni.json) backward compatibility
                var ser = new JavaScriptSerializer();
                var oldBt = ser.Deserialize<Setup>("{\"Hdr\":false,\"Gamma\":0,\"White\":100}");
                var old24 = ser.Deserialize<Setup>("{\"Hdr\":false,\"Gamma\":2.4,\"White\":100}");
                var cust195 = ser.Deserialize<Setup>("{\"Hdr\":false,\"Gamma\":1.95,\"White\":100}");
                Assert(oldBt.IsBt1886 && Math.Abs(old24.EffectiveGamma - 2.40) < 1e-9 && Math.Abs(cust195.EffectiveGamma - 1.95) < 1e-9,
                       "Retrocompatibilità deserializzazione Setup JSON (BT.1886, 2.4, 1.95)");
            } finally {
                try { if (File.Exists(prefTmp)) File.Delete(prefTmp); } catch { }
                try { if (File.Exists(prefTmp + ".prev")) File.Delete(prefTmp + ".prev"); } catch { }
            }
        }

        // Reusable stateful strict mock Samsung Q90T with fine-grained fault injection for pre-AutoCal safety testing.
        sealed class FaultableMockQ90T {
            public readonly Fields Store;
            public readonly Dictionary<string, int[]> Wb20 = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, int[]> Cms = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            public string DeviceId = "UUID-Q90T-001";
            public string DeviceModel = "QE65Q90TATXZT";
            public string FirmwareVersion = "T-NKMDEUC-2505.1";
            public int WriteCount;
            public int ReadCount;
            public Func<string, Fields, bool, Fields> OnBeforeCall;  // (method, params, isWrite) -> optional custom return or throw
            public Action<string, Fields, bool> OnAfterApply;        // (method, params, isWrite) -> optional post-apply throw or silent drift!

            public FaultableMockQ90T() {
                for (int step = 5; step <= 100; step += 5) {
                    Wb20[step + "%"] = step == 10 ? new[] { 4, -2, 1 } : new[] { 0, 0, 0 };
                }
                Cms["Red"] = new[] { 35, 52, 47 };
                Cms["Green"] = new[] { 50, 50, 50 };
                Cms["Blue"] = new[] { 50, 50, 50 };
                Cms["Cyan"] = new[] { 48, 51, 50 };
                Cms["Magenta"] = new[] { 52, 49, 50 };
                Cms["Yellow"] = new[] { 50, 51, 46 };
                Store = new Fields {
                    { "inputSource", "HDMI1" }, { "pictureMode", "Movie" }, { "pictureSize", "16:9" },
                    { "brightness", 0 }, { "contrast", 45 }, { "sharpness", 0 }, { "color", 25 }, { "tint", 0 },
                    { "backlight", 13 }, { "localDimming", "Standard" }, { "contrastEnhancer", "Off" },
                    { "colorTone", "Warm2" }, { "gammaMode", "BT.1886" }, { "gamma.BT1886", 0 },
                    { "R-Gain", 10 }, { "G-Gain", 0 }, { "B-Gain", -2 },
                    { "R-Offset", 1 }, { "G-Offset", 0 }, { "B-Offset", -1 },
                    { "WB20PointMode", "Off" }, { "WB20P.Interval", "5%" },
                    { "RGBOnlyMode", "Off" }, { "colorSpace", "Auto" }, { "colorSpace.Color", "Red" },
                    { "digitalCleanView", "Off" }, { "filmMode", "Off" }, { "autoMotionPlus", "Off" },
                    { "HDRToneMapping", "Static" }, { "peakBrightness", "High" }
                };
            }

            public Fields Handle(string method, Fields packet) {
                var p = packet.ContainsKey("params") ? packet["params"] as Fields : new Fields();
                bool isWrite = p != null && p.Count > 1;
                if (OnBeforeCall != null) {
                    var custom = OnBeforeCall(method, p, isWrite);
                    if (custom != null) return custom;
                }
                if (isWrite) WriteCount++; else ReadCount++;

                bool wb20On = Store.ContainsKey("WB20PointMode") && string.Equals(Convert.ToString(Store["WB20PointMode"]), "On", StringComparison.OrdinalIgnoreCase);
                bool cmsCustom = Store.ContainsKey("colorSpace") && string.Equals(Convert.ToString(Store["colorSpace"]), "Custom", StringComparison.OrdinalIgnoreCase);
                if (method.StartsWith("WB20P.", StringComparison.OrdinalIgnoreCase) && !wb20On) {
                    throw new UnsupportedRead(method, -32001);
                }
                if (method.StartsWith("colorSpace.", StringComparison.OrdinalIgnoreCase) && !cmsCustom) {
                    throw new UnsupportedRead(method, -32002);
                }

                string curInt = Store.ContainsKey("WB20P.Interval") ? Convert.ToString(Store["WB20P.Interval"]) : "5%";
                string curAx = Store.ContainsKey("colorSpace.Color") ? Convert.ToString(Store["colorSpace.Color"]) : "Red";
                if (isWrite) {
                    foreach (var kv in p) {
                        if (kv.Key == "AccessToken") continue;
                        if (kv.Key == "WB20P.Red") Wb20[curInt][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Green") Wb20[curInt][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "WB20P.Blue") Wb20[curInt][2] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Red") Cms[curAx][0] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Green") Cms[curAx][1] = Convert.ToInt32(kv.Value);
                        else if (kv.Key == "colorSpace.Blue") Cms[curAx][2] = Convert.ToInt32(kv.Value);
                        else Store[kv.Key] = kv.Value;
                    }
                    if (OnAfterApply != null) OnAfterApply(method, p, true);
                    return new Fields { { "status", "ok" } };
                }

                Fields res;
                if (method == "getDeviceInformation") {
                    res = new Fields { { "deviceId", DeviceId }, { "modelName", DeviceModel }, { "firmwareVersion", FirmwareVersion } };
                } else if (method == "getTVStates") {
                    res = new Fields { { "inputSource", Store["inputSource"] }, { "pictureMode", Store["pictureMode"] }, { "pictureSize", Store["pictureSize"] } };
                } else if (method == "getVideoStates") {
                    res = new Fields();
                    foreach (string k in new[] { "brightness", "contrast", "sharpness", "color", "tint" }) {
                        if (Store.ContainsKey(k)) res[k] = Store[k];
                    }
                } else if (method == "WB2PointControl") {
                    res = new Fields();
                    foreach (string k in new[] { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" }) {
                        if (Store.ContainsKey(k)) res[k] = Store[k];
                    }
                } else if (method == "WB20P.RedControl") res = new Fields { { "WB20P.Red", Wb20[curInt][0] } };
                else if (method == "WB20P.GreenControl") res = new Fields { { "WB20P.Green", Wb20[curInt][1] } };
                else if (method == "WB20P.BlueControl") res = new Fields { { "WB20P.Blue", Wb20[curInt][2] } };
                else if (method == "colorSpace.RedControl") res = new Fields { { "colorSpace.Red", Cms[curAx][0] } };
                else if (method == "colorSpace.GreenControl") res = new Fields { { "colorSpace.Green", Cms[curAx][1] } };
                else if (method == "colorSpace.BlueControl") res = new Fields { { "colorSpace.Blue", Cms[curAx][2] } };
                else {
                    string key = method.EndsWith("Control") ? method.Substring(0, method.Length - 7) : method;
                    if (!Store.ContainsKey(key)) throw new UnsupportedRead(method, -32601);
                    res = new Fields { { key, Store[key] } };
                }
                if (OnAfterApply != null) OnAfterApply(method, p, false);
                return res;
            }
        }

        static void Q90RegressionTests() {
            var ct = CancellationToken.None;
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "q90t_safety_token");
            tv.SetWriteUnlocked(true);
            var cfg = new Setup { Hdr = false, Multipoint = true };
            using (var report = new Report(cfg, "Backup e controlli obbligatori")) {
                m.Store.Remove("sharpness");
                var partial = tv.SaveBackup(report.FileName("incomplete.json"), ct);
                var cert = tv.VerifyRestoredState(partial, ct, null);
                Assert(!partial.IsComplete && partial.Unreadable.ContainsKey("sharpness") &&
                    cert.Level == RestoreCertificationLevel.PartialCertified && cert.MissingFromBackup.Contains("sharpness"),
                    "Nitidezza assente anche con entrambe le griglie complete");
                Throws<InvalidOperationException>(() => new Transaction(new SamsungTvControls(tv, cfg, ct),
                    partial.Context, report.FileName("blocked.json"), report.Log));
                m.Store["sharpness"] = 0;
                var full = tv.SaveBackup(report.FileName("full.json"), ct);
                Assert(full.IsComplete && SamsungClient.ComputeMissingExpectedControls(full).Count == 0, "Inventario completo");
                full.CmsGrid["Red"][0] = 101;
                Assert(SamsungClient.ComputeMissingExpectedControls(full).Any(x => x.Contains("Red")), "RGB invalido con numero assi corretto");
                var ctrl = new SamsungTvControls(tv, cfg, ct);
                int startWrites = m.WriteCount;
                foreach (string key in new[] { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset", "gamma.BT1886", "brightness" }) {
                    object before = m.Store[key];
                    m.Store.Remove(key);
                    Throws<IOException>(() => ctrl.Snapshot());
                    m.Store[key] = "errore";
                    Throws<IOException>(() => ctrl.Snapshot());
                    m.Store[key] = 999;
                    Throws<IOException>(() => ctrl.Snapshot());
                    m.Store[key] = before;
                }
                m.OnBeforeCall = (method, param, write) => method == "WB2PointControl" && !write ?
                    new Fields { { "WB2Point", new Fields { { "R-Gain", 7 }, { "G-Gain", 1 }, { "B-Gain", -3 },
                        { "R-Offset", 2 }, { "G-Offset", 0 }, { "B-Offset", 4 } } } } : null;
                Assert(ctrl.Snapshot().Take(6).SequenceEqual(new[] { 7, 1, -3, 2, 0, 4 }), "Snapshot WB2 annidato live");
                m.OnBeforeCall = null;
                Throws<IOException>(() => tv.SelectGridCursor("colorSpace.Color", "Blue", partial.Context, ct));
                Throws<IOException>(() => tv.SelectGridCursor("WB20P.Interval", "20%", partial.Context, ct));
                Throws<IOException>(() => tv.Ddc(partial.Context, "Green", null, 0, 0, ct));
                Assert(m.WriteCount == startWrites, "Nessuna attivazione implicita o scrittura a modalità inattiva");

                using (var cancel = new CancellationTokenSource()) {
                    var real = new SamsungTvControls(tv, cfg, cancel.Token);
                    var tx = new Transaction(real, real.InitialTvContext, report.FileName("backup.json"), report.Log);
                    tx.Set(0, 11);
                    cancel.Cancel();
                    Throws<OperationCanceledException>(() => real.Snapshot());
                    tx.Restore(tx.Original);
                    Assert(real.RestoredSnapshot[0] == 10 && tx.LastRestoreCertified, "Snapshot rollback con token indipendente");
                }
            }

            m.Store["colorSpace"] = "Custom";
            var snap = tv.CaptureStructured(false, ct, null);
            Assert(snap.CmsGrid["Red"][0] == 35, "CMS attivo letto dalla griglia reale");
            tv.Ddc(snap.Context, "Cyan", null, 0, 0, ct);
            Assert(snap.Values["colorSpace.Color"] == "Cyan" && snap.CmsGrid["Cyan"][0] == 48, "Cambio asse con rilettura RGB");
            tv.Ddc(snap.Context, "Cyan", "colorSpace.Red", 49, 48, ct);
            Assert(m.Cms["Cyan"][0] == 49 && m.Cms["Red"][0] == 35 && snap.CmsGrid["Cyan"][0] == 49, "Scrittura sull'asse selezionato");
            int count = m.WriteCount;
            m.Store["colorSpace.Color"] = "Blue";
            Throws<IOException>(() => tv.Ddc(snap.Context, "Cyan", "colorSpace.Red", 50, 49, ct));
            Throws<IOException>(() => tv.Ddc(snap.Context, null, "backlight", 15, 14, ct));
            Assert(m.WriteCount == count && !snap.CmsGrid.ContainsKey("Cyan"), "DDC rifiuta asse e valore obsoleti");
            m.OnBeforeCall = (method, param, write) => method == "colorSpace.GreenControl" && !write ? new Fields() : null;
            Throws<IOException>(() => tv.Ddc(snap.Context, "Blue", null, 0, 0, ct));
            Assert(!snap.CmsGrid.ContainsKey("Blue"), "Nessun fallback 50 per canale illeggibile");
            m.OnBeforeCall = null;
            tv.CaptureStructured(false, ct, null);
            var drawer = new RightDrawer(new Setup { Hardware = true }, StudioTheme.BuildStyles());
            drawer.GetTvClient = () => tv;
            drawer.ShowTab(DrawerTab.Ddc);
            Assert((string)drawer.CbDdcCmsAxis.SelectedItem == "Blue", "DDC visualizza il selettore reale");
            drawer.SetSessionLocked(true);
            Assert(!drawer.SpDdcBody.IsEnabled, "DDC disabilitato durante serie, backup, rollback e AutoCal");
            drawer.SetSessionLocked(true, true);
            Assert(drawer.SpDdcBody.IsEnabled && !drawer.BtnApplyTargets.IsEnabled, "Solo DDC attivo durante Continua");

            var queue = new DdcQueue();
            int commands = 0;
            Assert(queue.TryQueue(token => commands++) && !queue.TryQueue(token => commands++) && commands == 0,
                "DDC differito fino al confine tra due letture");
            Assert(queue.ApplyBetweenReadings(ct, 0) && commands == 1 && !queue.ApplyBetweenReadings(ct, 0), "DDC eseguito una sola volta");
            queue.TryQueue(token => commands++);
            Throws<OperationCanceledException>(() => queue.ApplyBetweenReadings(new CancellationToken(true), 0));
            Assert(commands == 1, "Nessuna scrittura dopo Stop");
            using (var cancel = new CancellationTokenSource()) {
                queue.TryQueue(token => cancel.Cancel());
                Throws<OperationCanceledException>(() => queue.ApplyBetweenReadings(cancel.Token, 1000));
            }

            var hdr = new Setup { Hdr = true, Delay = 1000, Repeat = 1 };
            var hot = Patterns.Gray(hdr, 600);
            int first = ExposureBudget.TimeoutMs(hdr, hot);
            hdr.Repeat = 2;
            Assert(first > 8000 && ExposureBudget.TimeoutMs(hdr, hot) > first, "Budget HDR adattivo");
            var budget = new ExposureBudget();
            Assert(budget.Arm(0, true, false, first) == first && budget.Arm(10000, true, false, first) == first,
                "Rinnovo lettura senza estensione del tetto");
            budget.Arm(20000, false, false, 120000);
            Assert(budget.Arm(44000, true, false, first) == 1000, "Cambiare patch non riarma l'esposizione");
            budget.Arm(44100, false, true, 120000);
            Assert(budget.Arm(45000, true, false, first) == 0, "Pausa nera troppo breve");
            budget.Arm(45100, false, true, 120000);
            Assert(budget.Arm(46300, true, false, first) == first, "Pausa nera completa ripristina il budget HDR");
        }

        static void BlackReferenceTests() {
            var cfg = new Setup { Hdr = false, RelativeSdr = true, Gamma = 0, Black = 0.01, Floor = 0.10, Ceiling = 200 };
            var meter = new ScriptedMeter { Next = (patch, i) => Science.D65 * (patch.Codes.Max == 0 ? 0.02 : 100.0) };
            var engine = new Engine { C = cfg, Meter = meter };
            engine.AnchorSdr(true);
            Near(cfg.EffectiveBlack, 0.02);
            Near(cfg.Decode(0), 0.02);
            int reads = meter.TotalReads;
            var black = engine.Sample(Patterns.Gray(cfg, 0), "Prima", false, true);
            Assert(meter.TotalReads == reads && black.Quality == ReadingQuality.BelowMeterFloor &&
                !black.IsAutoCalValid && !black.IsStatisticValid && double.IsNaN(black.Delta) &&
                double.IsNaN(black.Gamma) && black.Raw.Length > 0, "Nero sotto soglia riusato come dato grezzo");
            Near(black.XYZ.Y, 0.02);
            var p = Patterns.Gray(cfg, 5);
            Assert(new Reading(cfg, p, new[] { new V(-1, 0.01, 0) }).Quality == ReadingQuality.OutOfRange, "XYZ negativo");
            Assert(new Reading(cfg, p, new[] { new V(0, 0.10, 0) }).Quality == ReadingQuality.SingleValid, "Soglia inclusiva");
            Assert(new Reading(cfg, p, new[] { new V(0, 200, 0) }).Quality == ReadingQuality.OutOfRange, "Ceiling esclusivo");
            string blackCsv;
            using (var report = new Report(cfg, "Nero sotto soglia")) {
                report.Record("Prima", black);
                report.Complete("OK");
                string html = File.ReadAllText(report.FileName("report.html"));
                Assert(html.Contains("misurato sotto soglia") && html.Contains("Contrasto indicativo") && html.Contains("0.020"),
                    "Report con origine e avvertenza sul nero");
                blackCsv = report.FileName("risultati.csv");
            }
            Assert(File.ReadAllText(blackCsv).Contains("BelowMeterFloor"), "Qualità nel CSV");
            meter.Next = (patch, i) => Science.D65 * (patch.Codes.Max == 0 ? 0 : 100);
            engine.AnchorSdr(true);
            Near(cfg.EffectiveBlack, 0);
            Assert(!double.IsNaN(cfg.MeasuredBlack), "Zero reale distinto da errore");
            meter.Next = (patch, i) => {
                if (patch.Codes.Max == 0) throw new TimeoutException("Test timeout");
                return Science.D65 * 100;
            };
            engine.OnMissingBlack = message => BlackFailureAction.UseReference;
            engine.AnchorSdr(true);
            Near(cfg.EffectiveBlack, 0.012);
            Assert(cfg.BlackFallback && double.IsNaN(cfg.MeasuredBlack), "HCFR sostitutivo solo su conferma e mai come misura");
            using (var report = new Report(cfg, "Nero sostitutivo")) {
                report.Complete("OK");
                Assert(File.ReadAllText(report.FileName("report.html")).Contains("sostitutivo HCFR"), "Sostituzione dichiarata");
            }
            int prompts = 0;
            engine.OnMissingBlack = message => {
                prompts++;
                meter.Next = (patch, i) => Science.D65 * (patch.Codes.Max == 0 ? 0.031 : 100);
                return BlackFailureAction.Retry;
            };
            engine.AnchorSdr(true);
            Assert(prompts == 1 && !cfg.BlackFallback, "Nuovo tentativo sul nero");
            Near(cfg.EffectiveBlack, 0.031);
            cfg.OverrideSdrBlack = true;
            meter.Next = (patch, i) => { if (patch.Codes.Max == 0) throw new Exception("Nero manuale richiesto"); return Science.D65 * 100; };
            engine.AnchorSdr(true);
            Near(cfg.EffectiveBlack, 0.01);
            Assert(double.IsNaN(cfg.MeasuredBlack) && cfg.BlackReferenceLabel.Contains("utente"), "Origine nero manuale");
            cfg.Black = 0;
            Near(cfg.EffectiveBlack, 0);
            cfg.Black = 0.04;
            cfg.MeasuredBlack = 0.02;
            cfg.OverrideSdrBlack = false;
            cfg.RelativeSdr = false;
            Near(cfg.EffectiveBlack, 0.04);
            cfg.Hdr = true;
            double pq = cfg.Decode(0.5);
            cfg.OverrideSdrBlack = true;
            cfg.Black = 0;
            Near(cfg.Decode(0.5), pq);

            var setup = new Setup { Hdr = false, RelativeSdr = true };
            var drawer = new RightDrawer(setup, StudioTheme.BuildStyles());
            drawer.ShowTab(DrawerTab.Targets);
            Assert(!drawer.ChkManualBlack.IsChecked.Value, "Nero misurato predefinito");
            drawer.ChkManualBlack.IsChecked = true;
            drawer.TbBlack.Text = "0,015";
            drawer.BtnApplyTargets.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(setup.OverrideSdrBlack, "Override manuale da Targets");
            Near(setup.EffectiveBlack, 0.015);
        }

        static void AuditReadingTests() {
            var c = new Setup { Floor = 0.1, Ceiling = 200 };
            var p = Patterns.Gray(c, 50);
            var ok = Science.D65 * 10;
            foreach (var bad in new[] { new V(-1, 1, 1), new V(1, double.NaN, 1), new V(0, 0, double.PositiveInfinity), Science.D65 * 200 }) {
                var r = new Reading(c, p, new[] { ok, bad });
                Assert(r.Quality == ReadingQuality.OutOfRange && !r.IsPhotometricValid && double.IsNaN(r.Delta)
                    && double.IsNaN(r.Gamma) && r.Raw.Length == 2, "Replica non valida esclusa prima dei calcoli");
            }
            Assert(new Reading(c, p, new V[0]).Quality == ReadingQuality.OutOfRange, "Serie vuota");
            Assert(new Reading(c, p, new[] { ok, Science.D65 * 0.099 }).Quality == ReadingQuality.BelowMeterFloor, "Floor su ogni replica");
            c.Floor = double.NaN;
            Assert(!new Reading(c, p, new[] { ok, ok }).IsAutoCalValid, "Soglia invalida");
            c.Hdr = true; c.Floor = 0.1; c.CLL = 100; c.HdrLinearPeak = 300;
            var hdr = Patterns.Gray(c, 150);
            Assert(new Reading(c, hdr, new[] { ok, ok }).IsAutoCalValid, "MaxCLL non determina la saturazione della sonda");
        }

        static void PartialAnchorTests() {
            var cfg = new Setup { Floor = 0.1, Ceiling = 200, DarkRepeat = 4, RelativeSdr = true };
            int n = 0;
            var meter = new ScriptedMeter { Next = (p, i) => {
                if (p.Codes.Max > 0) return Science.D65 * 100;
                if (++n == 2) throw new TimeoutException();
                return Science.D65 * 0.01;
            } };
            var engine = new Engine { C = cfg, Meter = meter };
            Throws<InvalidDataException>(() => engine.AnchorSdr(true, true));
            Assert(!cfg.HasSdrAnchor && double.IsNaN(cfg.MeasuredBlack), "Anchor parziale rimosso");
            cfg.Hdr = true; cfg.CLL = 100; cfg.HdrLinearPeak = 120;
            var r = new Reading(cfg, Patterns.Gray(cfg, 150), new[] { Science.D65 * 130 });
            Assert(r.AboveMaxCLL && r.RollOff && r.IsPhotometricValid && !r.IsAutoCalValid && double.IsNaN(r.Delta), "Roll-off fotometrico distinto da MaxCLL");
        }

        static void AuditPairTests() {
            var c = new Setup { Limited = true, MeasuredWhite = 100, MeasuredBlack = 0.02 };
            Func<Reading> read = () => new Reading(c, Patterns.Gray(c, 50), new[] { Science.D65 * 25 });
            var r = read();
            Func<bool> paired = () => Metrics.ComparePaired(new[] { r }, new[] { read() }).Comparable;
            Assert(paired(), "Serie identica");
            c.MeasuredWhite += 0.01;
            Assert(!paired(), "Cambio riferimento sotto il 2%");
            c.MeasuredWhite = 100;
            c.Floor += 0.001;
            Assert(!paired(), "Soglie diverse");
            c.Floor = 0.1; c.Strategy = AcquisitionStrategy.Fast1x;
            Assert(!paired(), "Strategia diversa");
            c.LimitedPassthrough = false;
            Assert(Metrics.ComparePaired(new[] { r }, new[] { read() }).CommonValidCount == 0, "DXGI Studio e passthrough distinti");
            Assert(!Metrics.ComparePaired(new[] { r, r }, new[] { r }).Comparable, "Duplicati mancanti");
            c.Hdr = true;
            var pq = read();
            c.MeasuredWhite = 300; c.BlackFallback = true; c.RelativeSdr = false;
            Assert(Metrics.ComparePaired(new[] { pq }, new[] { read() }).Comparable, "PQ ignora riferimenti SDR");
            c.Hdr = false; c.RelativeSdr = true; c.Limited = false;
            var meter = new ScriptedMeter { Next = (p, i) => Science.D65 * (p.Codes.Max == 0 ? 0.01 : 100) };
            var eng = new Engine { C = c, Meter = meter };
            eng.AnchorSdr(true);
            c.Delay++;
            eng.Sample(Patterns.Gray(c, 100), "Prima", false, true);
            Assert(eng.AnchorCacheHits == 0, "Cache invalidata da variazione di assestamento");
        }

        static void AuditRpcTests() {
            Func<string, Fields> parse = body => SamsungClient.ParseReply("getTVStates", 17, body.Replace('~', (char)34));
            const string head = "{~jsonrpc~:~2.0~,~id~:17,";
            const string secret = "TOP_SECRET_TOKEN_98765";

            // Correlated integer ID and canonical numeric string ID (Samsung Q90T compatibility) for pairing and post-pairing RPCs
            Assert(parse(head + "~result~:{~ok~:1}}").Count == 1, "Risposta correlata (id int)");
            Assert(parse(head.Replace("17", "~17~") + "~result~:{~ok~:1}}").Count == 1, "Risposta correlata (id stringa numerica canonica)");
            var pairStrId = SamsungClient.ParseReply("createAccessToken", 1, "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"result\":{\"AccessToken\":\"" + secret + "\"}}");
            Assert(object.Equals(pairStrId["AccessToken"], secret), "Pairing createAccessToken accetta id stringa numerica \"1\"");
            var pairIntId = SamsungClient.ParseReply("createAccessToken", 1, "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"AccessToken\":\"" + secret + "\"}}");
            Assert(object.Equals(pairIntId["AccessToken"], secret), "Pairing createAccessToken accetta id intero 1");
            var postPairWb2 = SamsungClient.ParseReply("WB2PointControl", 42, "{\"jsonrpc\":\"2.0\",\"id\":\"42\",\"result\":{\"R-Gain\":0,\"G-Gain\":0,\"B-Gain\":0}}");
            Assert(postPairWb2.Count == 3, "RPC post-pairing WB2PointControl accetta id stringa numerica");

            // Invalid JSON / structure
            foreach (string body in new[] { "{", "null", head + "~result~:null}", head + "~result~:{},~error~:{}}",
                head + "~error~:{~code~:1}}", head + "~error~:{~code~:~abc~,~message~:~err~}}" })
                Throws<IOException>(() => parse(body));

            // Distinct, safe, secret-free diagnostics for version and ID failures
            Action<string, string, string> expectIoDiag = (body, mustContain, label) => {
                try {
                    SamsungClient.ParseReply("createAccessToken", 17, body.Replace('~', (char)34));
                    Assert(false, "IOException attesa: " + label);
                } catch (IOException ex) {
                    Assert(ex.Message.Contains(mustContain), label + " (atteso '" + mustContain + "', trovato '" + ex.Message + "')");
                    Assert(!ex.Message.Contains(secret), label + " non espone dati riservati");
                }
            };
            expectIoDiag("{~id~:17,~result~:{~AccessToken~:~" + secret + "~}}", "versione JSON-RPC mancante", "Versione mancante");
            expectIoDiag("{~jsonrpc~:2.0,~id~:17,~result~:{~AccessToken~:~" + secret + "~}}", "versione JSON-RPC tipo incompatibile", "Versione tipo non stringa");
            expectIoDiag("{~jsonrpc~:~1.0~,~id~:17,~result~:{~AccessToken~:~" + secret + "~}}", "versione JSON-RPC incompatibile", "Versione 1.0 incompatibile");
            expectIoDiag("{~jsonrpc~:~" + secret + "~,~id~:17,~result~:{}}", "versione JSON-RPC incompatibile", "Versione arbitraria non esposta");
            expectIoDiag("{~jsonrpc~:~2.0~,~result~:{~AccessToken~:~" + secret + "~}}", "ID mancante", "ID mancante");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:null,~result~:{~AccessToken~:~" + secret + "~}}", "ID nullo", "ID nullo");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:18,~result~:{~AccessToken~:~" + secret + "~}}", "ricevuto #18", "ID intero diverso");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~18~,~result~:{~AccessToken~:~" + secret + "~}}", "ricevuto #18", "ID stringa numerica diversa");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~017~,~result~:{}}", "string non numerico", "ID stringa con zero iniziale rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~ 17 ~,~result~:{}}", "string non numerico", "ID stringa con spazi rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~+17~,~result~:{}}", "string non numerico", "ID stringa con segno + rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~17.0~,~result~:{}}", "string non numerico", "ID stringa decimale rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:~" + secret + "~,~result~:{}}", "string non numerico", "ID stringa non numerica non esposta");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:true,~result~:{}}", "ID tipo incompatibile (bool)", "ID booleano rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:17.5,~result~:{}}", "ID tipo incompatibile (number)", "ID decimale rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:{},~result~:{}}", "ID tipo incompatibile (object)", "ID oggetto rifiutato");
            expectIoDiag("{~jsonrpc~:~2.0~,~id~:[17],~result~:{}}", "ID tipo incompatibile (array)", "ID array rifiutato");

            // Error classification for both integer and canonical numeric-string error codes, without leaking error.message
            Func<int, Fields> fail = code => parse(head + "~error~:{~code~:" + code + ",~message~:~privateGrant~}}");
            Throws<UnsupportedRead>(() => fail(-32601));
            Throws<UnauthorizedAccessException>(() => fail(-32010));
            Throws<UnsupportedRead>(() => parse(head.Replace("17", "~17~") + "~error~:{~code~:~-32601~,~message~:~privateGrant~}}"));
            Throws<UnauthorizedAccessException>(() => parse(head.Replace("17", "~17~") + "~error~:{~code~:~-32010~,~message~:~privateGrant~}}"));
            foreach (int code in new[] { -32700, -32602, -32000 }) {
                try { fail(code); Assert(false, "Errore RPC atteso"); }
                catch (IOException ex) {
                    Assert(!(ex is UnsupportedRead) && !ex.Message.Contains("privateGrant") && ex.Message.Contains("#17")
                        && ex.Message.Contains(code.ToString()), "Codice diagnostico senza dati del TV");
                }
            }
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "mock_secret");
            bool cancelled = false;
            using (var cts = new CancellationTokenSource()) {
                var other = new Thread(() => {
                    try { tv.ReadActiveContext(cts.Token); }
                    catch (OperationCanceledException) { cancelled = true; }
                });
                bool checkedGate = false;
                tv.CaptureStructured(false, CancellationToken.None, method => {
                    if (checkedGate) return;
                    checkedGate = true;
                    int before = m.ReadCount;
                    other.Start();
                    cts.CancelAfter(120);
                    Assert(other.Join(2000) && cancelled && m.ReadCount == before, "Cancellazione tra RPC senza interleaving");
                });
                Assert(checkedGate && m.ReadCount > 0, "Operazione composta rientrante");
            }
        }

        static void AuditBackupTests() {
            var ct = CancellationToken.None;
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "mock_secret");
            tv.SetWriteUnlocked(true);
            using (var rep = new Report(new Setup(), "Validazione ripristino")) {
                string path = rep.FileName("audit.json");
                var record = tv.SaveBackup(path, ct);
                string original = File.ReadAllText(path);
                Assert(record.IsComplete, "Backup completo iniziale");
                record.SignalMode = "HLG";
                Assert(SamsungClient.ComputeMissingExpectedControls(record).Any(x => x.Contains("contesto")), "Contesto gamma incoerente");
                record.SignalMode = "SDR";
                m.Store.Remove("sharpness");
                Throws<IOException>(() => tv.SaveBackup(path, ct));
                Assert(File.ReadAllText(path) == original, "Backup completo precedente preservato byte per byte");
                m.Store["sharpness"] = 0;
                Assert(tv.VerifyRestoredState(record, ct, null).FullCertified, "Controllo positivo certificazione");
                m.Store["inputSource"] = "HDMI2";
                Throws<IOException>(() => tv.VerifyRestoredState(record, ct, null));
                Assert(tv.LastRestoreVerification == null, "Nessuna certificazione residua dopo errore");
                m.Store["inputSource"] = "HDMI1";
                m.Store["WB20PointMode"] = "On";
                m.Store["WB20P.Interval"] = "15%";
                int writes = m.WriteCount;
                Throws<IOException>(() => tv.WriteVerified("WB20P.Red", 10, record.Context, ct, "10%"));
                Assert(m.WriteCount == writes, "Nodo WB20 esterno non sovrascritto");
                m.Store["WB20PointMode"] = "Off";
                m.OnBeforeCall = (method, param, write) => method == "WB20P.IntervalControl" && !write ? new Fields() : null;
                Throws<IOException>(() => tv.CaptureFullWithGrids(true, ct, null));
                Assert((string)m.Store["WB20PointMode"] == "Off" && (string)m.Store["WB20P.Interval"] == "15%", "Nessuna navigazione senza cursore iniziale");
            }
            Throws<InvalidOperationException>(() => SamsungClient.ValidateSignalForCalibration("", true));
            Throws<InvalidOperationException>(() => SamsungClient.ValidateSignalForCalibration("unknown", false));
        }

        static void AuditWatchdogTests() {
            var b = new ExposureBudget();
            b.Arm(1, true, false, 45000);
            Assert(b.Arm(44001, false, false, 120000) == 1000, "Patch tiepida non estende il budget");
            b.Arm(44002, false, true, 120000);
            b.InterruptBlack();
            Assert(b.Arm(46000, true, false, 40000) == 0, "Dialogo non conta come nero");
            b.Arm(46001, false, true, 120000);
            Assert(b.Arm(47001, true, false, 40000) == 40000, "Reset a 1000 ms esatti");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using (var fired = new ManualResetEvent(false))
            using (var guard = new ExposureGuard(() => clock.ElapsedMilliseconds, () => fired.Set())) {
                long t = clock.ElapsedMilliseconds + 100;
                Assert(guard.Schedule(t), "Deadline iniziale");
                // No UI event pumping during this wait.
                Assert(fired.WaitOne(2000) && clock.ElapsedMilliseconds >= t, "Scadenza indipendente dal thread UI");
                Assert(!guard.Schedule(clock.ElapsedMilliseconds + 60000), "Nessun riarmo dopo scadenza");
            }
            Assert(!SignalAudit.SupportsHdrV2(1) && SignalAudit.SupportsHdrV2(16), "WCG da solo non implica HDR");
            var cfg = new Setup { Hdr = true, Background = 100, Area = 100 };
            Assert(!Patterns.Gray(cfg, 0).Hot(cfg), "Sfondo non esposto a campo pieno");
        }

        static void AuditConsistencyTests() {
            Assert(!Engine.Improves(1, 0.1, 0.95, 0.01) && !Engine.Improves(1, 0.01, 0.95, 0.1)
                && Engine.Improves(1, 0.01, 0.95, 0.01), "Margine simmetrico tra base e prova");
            var cfg = new Setup { Correction = @"C:\PrivateFolder\file.ccss", CorrectionIdentity = "file.ccss abc" };
            var p = Patterns.Gray(cfg, 30);
            var r = new Reading(cfg, p, new[] { new V(double.NaN, 1, 0) }, "Iniziale");
            string csvPath, rawPath;
            using (var rep = new Report(cfg, "Coerenza CSV")) {
                rep.Record("Prima", r);
                cfg.MeasuredWhite = 121; cfg.BlackFallback = true;
                rep.Complete("OK");
                string json = File.ReadAllText(rep.FileName("condizioni.json"));
                Assert(!json.Contains("PrivateFolder") && json.Contains("file.ccss abc") && json.Contains("121")
                    && cfg.Correction.Contains("PrivateFolder"), "Percorso CCSS preservato, identità e riferimento aggiornati nel report");
                csvPath = rep.FileName("risultati.csv");
                rawPath = rep.FileName("campioni.csv");
            }
            Assert(!File.ReadAllText(csvPath).Contains("NaN")
                && File.ReadAllText(rawPath).Contains("NaN") && r.Phase == "Iniziale",
                "NaN solo nel grezzo e fase di origine preservata");
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "mock_secret");
            tv.SetWriteUnlocked(true);
            var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
            var engine = new Engine { C = cfg, Meter = new VirtualTv(cfg) };
            int n = m.WriteCount;
            Throws<InvalidOperationException>(() => engine.Auto(ctrl, "", new CalibrationOptions()));
            Assert(n == m.WriteCount, "Nessuna scrittura reale in SIM");
        }

        static void AuditGridTests() {
            var ct = CancellationToken.None;
            var m = new FaultableMockQ90T();
            var tv = new SamsungClient(m.Handle, "mock_secret");
            tv.SetWriteUnlocked(true);
            m.Store["WB20PointMode"] = "On";
            string ctx = tv.ReadActiveContext(ct);
            int writes = 0;
            m.OnAfterApply = (method, param, write) => {
                if (write && method == "WB20P.IntervalControl" && ++writes == 1)
                    throw new SocketException((int)SocketError.ConnectionReset);
            };
            tv.SelectGridCursor("WB20P.Interval", "15%", ctx, ct);
            Assert(writes == 1 && (string)m.Store["WB20P.Interval"] == "15%", "ACK perso sul selettore, rilettura senza doppia scrittura");
            m.OnAfterApply = null;
            using (var rep = new Report(new Setup(), "Validazione preventiva")) {
                string path = rep.FileName("grid.json");
                var record = tv.SaveBackup(path, ct);
                record.Wb20Grid["95%"][2] = 51;
                tv.PersistVerifiedBackup(record, rep.FileName("invalid.json"));
                m.Store["backlight"] = 1;
                int n = m.WriteCount;
                Throws<InvalidDataException>(() => tv.RestoreBackup(rep.FileName("invalid.json"), ct, null));
                Assert(m.WriteCount == n, "Backup con digest corretto e nodo invalido rifiutato prima della prima scrittura");
            }
        }

        static void RealTvSafetyHardeningTests() {
            const string tok = "q90t_safety_token";

            // 0A) Transient error classification (strict: never treats generic IOException as transient!)
            Assert(SamsungClient.IsTransientNetworkError(new SocketException((int)SocketError.ConnectionReset)), "SocketException ConnectionReset è transitorio");
            Assert(SamsungClient.IsTransientNetworkError(new SocketException((int)SocketError.TimedOut)), "SocketException TimedOut è transitorio");
            Assert(SamsungClient.IsTransientNetworkError(new TimeoutException("timeout")), "TimeoutException è transitorio");
            Assert(SamsungClient.IsTransientNetworkError(new IOException("wrapped", new SocketException((int)SocketError.NetworkReset))), "IOException con SocketException interna è transitorio");
            Assert(!SamsungClient.IsTransientNetworkError(new IOException("Contesto TV cambiato")), "IOException generica NON è transitoria");
            Assert(!SamsungClient.IsTransientNetworkError(new IOException("Spazio su disco esaurito")), "IOException disco NON è transitoria");
            Assert(!SamsungClient.IsTransientNetworkError(new InvalidOperationException("blocco")), "InvalidOperationException NON è transitoria");
            Assert(!SamsungClient.IsTransientNetworkError(new UnauthorizedAccessException("401")), "UnauthorizedAccessException NON è transitoria");
            Assert(!SamsungClient.IsTransientNetworkError(new UnsupportedRead("foo", -32601)), "UnsupportedRead NON è transitoria");

            // 0B) SDR / HDR10 / HLG distinction + HLG AutoCal explicit hard-block + context-separated folders
            Assert(SamsungClient.ClassifySignalMode("BT.1886") == "SDR" &&
                   SamsungClient.ClassifySignalMode("ST.2084") == "HDR10" &&
                   SamsungClient.ClassifySignalMode("HLG") == "HLG",
                   "Classificazione distinta SDR / HDR10 / HLG");
            var hlgMock = new FaultableMockQ90T();
            hlgMock.Store["gammaMode"] = "HLG";
            hlgMock.Store["gamma.HLG"] = 0;
            var hlgTv = new SamsungClient(hlgMock.Handle, tok);
            hlgTv.SetWriteUnlocked(true);
            Throws<InvalidOperationException>(() => new SamsungTvControls(hlgTv, new Setup { Hdr = true }, CancellationToken.None));
            Throws<InvalidOperationException>(() => new SamsungTvControls(hlgTv, new Setup { Hdr = false }, CancellationToken.None));
            // SDR vs HDR10 mismatch also hard-blocks!
            var hdrMock = new FaultableMockQ90T();
            hdrMock.Store["gammaMode"] = "ST.2084";
            hdrMock.Store["gamma.ST2084"] = 0;
            var hdrTv = new SamsungClient(hdrMock.Handle, tok);
            hdrTv.SetWriteUnlocked(true);
            Throws<InvalidOperationException>(() => new SamsungTvControls(hdrTv, new Setup { Hdr = false }, CancellationToken.None));
            // Context-separated archive folders for SDR / HDR10 / HLG / Input / PictureMode
            string fSdr = SamsungClient.BuildContextBackupFolder("SDR", "HDMI1", "Movie");
            string fHdr = SamsungClient.BuildContextBackupFolder("HDR10", "HDMI1", "Movie");
            string fHlg = SamsungClient.BuildContextBackupFolder("HLG", "HDMI1", "Movie");
            string fIn2 = SamsungClient.BuildContextBackupFolder("SDR", "HDMI2", "Filmmaker");
            Assert(fSdr != fHdr && fHdr != fHlg && fSdr != fIn2 && fHlg.Contains("HLG"),
                   "Cartelle backup separate per segnale (SDR/HDR10/HLG), ingresso e modalità");

            // 0C) SchemaVersion=2 SHA-256 tamper protection + V1 legacy backward compatibility + Unreadable/NonRestorable disclosure
            var mSchema = new FaultableMockQ90T();
            var tvRo = new SamsungClient(mSchema.Handle, tok); // Read-only (WriteUnlocked=false)
            string roPath = Path.Combine(Local.Folder(@"verifiche\schema-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "ro-backup.json");
            var roBkp = tvRo.SaveBackup(roPath, CancellationToken.None, null, false);
            Assert(mSchema.WriteCount == 0 && roBkp.SchemaVersion == TvBackupRecord.CurrentSchemaVersion && !roBkp.IsComplete &&
                   roBkp.DeviceId == "UUID-Q90T-001" && roBkp.DeviceModel == "QE65Q90TATXZT" &&
                   roBkp.FirmwareVersion == "T-NKMDEUC-2505.1" && roBkp.SignalMode == "SDR" &&
                   roBkp.Unreadable.ContainsKey("WB20Grid") && roBkp.Unreadable.ContainsKey("CmsGrid") &&
                   roBkp.NonRestorable.ContainsKey("HDRToneMapping") && roBkp.NonRestorable.ContainsKey("inputSource"),
                   "Backup v3 sola lettura: 0 scritture, identità TV, Unreadable e NonRestorable espliciti");
            // Tampering DeviceId in V2 JSON MUST break SHA-256!
            string tamperedPath = roPath + ".tampered.json";
            Local.VerifiedOverwrite(tamperedPath, File.ReadAllText(roPath).Replace("UUID-Q90T-001", "UUID-OTHER-TV"));
            Throws<InvalidDataException>(() => tvRo.LoadBackup(tamperedPath));
            // Legacy V1 backup (SchemaVersion=0) still loads cleanly!
            var v1Vals = new Dictionary<string, string>(StringComparer.Ordinal) { { "R-Gain", "10" }, { "backlight", "13" } };
            var v1Rec = new TvBackupRecord {
                SchemaVersion = 0,
                Timestamp = "2026-01-01T00:00:00Z",
                Ip = "192.168.1.100",
                Context = "HDMI1|Movie|BT.1886",
                Values = v1Vals,
                Wb20Grid = new Dictionary<string, int[]>(),
                CmsGrid = new Dictionary<string, int[]>(),
                Digest = TvBackupRecord.ComputeDigest("HDMI1|Movie|BT.1886", v1Vals)
            };
            string v1Path = roPath + ".v1.json";
            Local.VerifiedOverwrite(v1Path, new JavaScriptSerializer().Serialize(v1Rec));
            var loadedV1 = tvRo.LoadBackup(v1Path);
            Assert(loadedV1.SchemaVersion == 0 && loadedV1.Values["R-Gain"] == "10", "Retrocompatibilità caricamento backup legacy SchemaVersion V1");

            // 1) Network drop BEFORE TV applies write -> rollback + integral certification PASS
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = true };
                using (var rep = new Report(cfg, "S1 DropBeforeWrite")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    Assert(File.Exists(ctrl.ContextBackupPath) && ctrl.VerifiedPreCalBackup.IsComplete, "S1 Backup integrale di contesto creato e verificato");
                    bool armDrop = true;
                    m.OnBeforeCall = (meth, p, isW) => {
                        if (armDrop && isW && meth == "WB2PointControl") { armDrop = false; throw new SocketException((int)SocketError.ConnectionReset); }
                        return null;
                    };
                    Throws<SocketException>(() => tx.Set(0, 21));
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 10, "S1 TV non modificato su drop pre-scrittura");
                    tx.Restore(tx.Original);
                    Assert(tx.LastRestoreCertified && tv.LastRestoreVerification.Certified && tv.LastRestoreVerification.Mismatches.Count == 0,
                           "S1 Certificazione integrale ripristino OK dopo drop pre-write");
                    rep.Complete("OK");
                }
            }

            // 2) Network drop AFTER TV applied write, BEFORE HTTP response returns -> rollback restores + certifies
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S2 DropPostWritePreResponse")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    bool armDrop = true;
                    m.OnAfterApply = (meth, p, isW) => {
                        if (armDrop && isW && meth == "WB2PointControl") { armDrop = false; throw new SocketException((int)SocketError.ConnectionAborted); }
                    };
                    Throws<SocketException>(() => tx.Set(0, 22));
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 22, "S2 TV ha applicato R-Gain=22 prima del drop risposta");
                    tx.Restore(tx.Original);
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 10 && tx.LastRestoreCertified, "S2 Rollback live-read ripristina 22->10 e certifica");
                    rep.Complete("OK");
                }
            }

            // 3) Network drop DURING readback right after write -> rollback restores + certifies
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S3 DropDuringReadback")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    bool wroteRg = false; bool armDrop = true;
                    m.OnAfterApply = (meth, p, isW) => { if (isW && meth == "WB2PointControl") wroteRg = true; };
                    m.OnBeforeCall = (meth, p, isW) => {
                        if (armDrop && wroteRg && !isW && meth == "WB2PointControl") { armDrop = false; throw new TimeoutException("Readback timeout"); }
                        return null;
                    };
                    Throws<TimeoutException>(() => tx.Set(0, 25));
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 25, "S3 R-Gain=25 applicato prima del drop readback");
                    tx.Restore(tx.Original);
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 10 && tx.LastRestoreCertified, "S3 Rollback ripristina 25->10 e certifica");
                    rep.Complete("OK");
                }
            }

            // 4) Network drop MID-mode-switch (PrepareStage switched colorSpace=Custom then dropped) -> rollback restores colorSpace=Auto
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S4 DropMidModeSwitch")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    bool armDrop = true;
                    m.OnBeforeCall = (meth, p, isW) => {
                        if (armDrop && meth == "colorSpace.ColorControl" && isW && p.ContainsKey("colorSpace.Color") && Convert.ToString(p["colorSpace.Color"]) == "Green") {
                            armDrop = false;
                            throw new SocketException((int)SocketError.ConnectionReset);
                        }
                        return null;
                    };
                    Throws<SocketException>(() => tx.PrepareStage(false, true));
                    Assert(Convert.ToString(m.Store["colorSpace"]) == "Custom", "S4 colorSpace rimasto Custom dopo drop mid-stage");
                    tx.Restore(tx.Original);
                    Assert(Convert.ToString(m.Store["colorSpace"]) == "Auto" && tx.LastRestoreCertified, "S4 Rollback riporta colorSpace->Auto e certifica");
                    rep.Complete("OK");
                }
            }

            // 5) Transient network drop DURING rollback (post-write drop): retry re-reads FIRST and sends 0 duplicate writes!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S5 TransientDropDuringRollback")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 18);
                    int wbRestoreWrites = 0;
                    bool dropOnce = true;
                    m.OnAfterApply = (meth, p, isW) => {
                        if (isW && meth == "WB2PointControl") {
                            wbRestoreWrites++;
                            if (dropOnce) { dropOnce = false; throw new SocketException((int)SocketError.TimedOut); }
                        }
                    };
                    tx.Restore(tx.Original);
                    Assert(Convert.ToInt32(m.Store["R-Gain"]) == 10 && wbRestoreWrites == 1 && tx.LastRestoreCertified,
                           "S5 Retry rollback rilegge prima di riscrivere: 1 sola scrittura WB2 + certificato dopo drop transitorio");
                    rep.Complete("OK");
                }
            }

            // 6) Permanent network outage DURING rollback -> Restore throws (never fake OK!), journal intact, later recovery certified!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                string savedJournal;
                using (var rep = new Report(cfg, "S6 PermanentDropDuringRollback")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    savedJournal = rep.FileName("tv-journal.json");
                    tx.Set(0, 24);
                    m.OnBeforeCall = (meth, p, isW) => { throw new SocketException((int)SocketError.HostUnreachable); };
                    Throws<SocketException>(() => tx.Restore(tx.Original));
                    Assert(!tx.LastRestoreCertified, "S6 Rollback con rete assente NON dichiara mai ripristino certificato");
                    rep.Complete("Errore rete");
                }
                // Network returns -> fresh client recovers integrally from persistent SHA-256 journal!
                m.OnBeforeCall = null;
                var freshTv = new SamsungClient(m.Handle, tok); freshTv.SetWriteUnlocked(true);
                int recCnt = freshTv.RestoreBackup(savedJournal, CancellationToken.None, null);
                Assert(recCnt >= 1 && Convert.ToInt32(m.Store["R-Gain"]) == 10 && freshTv.LastRestoreVerification.Certified,
                       "S6 Ripristino da journal dopo ritorno rete certificato 100%");
            }

            // 7) Crash DURING inactive grid acquisition (Step 2-3): Step 1 pre-probe backup on disk recovers toggles cleanly!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                string crashPreProbe = Path.Combine(Local.Folder(@"verifiche\preprobe-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "pre-probe.json");
                bool crashOnce = true;
                m.OnBeforeCall = (meth, p, isW) => {
                    // Simulate total power/process crash mid-WB20 acquisition (blocks both read and finally-restore!)
                    if (meth == "WB20P.IntervalControl" && isW && p.ContainsKey("WB20P.Interval") && Convert.ToString(p["WB20P.Interval"]) == "35%") {
                        crashOnce = false;
                        m.OnBeforeCall = (m2, p2, w2) => { throw new SocketException((int)SocketError.ConnectionReset); };
                        throw new SocketException((int)SocketError.ConnectionReset);
                    }
                    return null;
                };
                Throws<SocketException>(() => tv.CaptureFullWithGrids(true, true, crashPreProbe, CancellationToken.None, null));
                Assert(!crashOnce && File.Exists(crashPreProbe) && Convert.ToString(m.Store["WB20PointMode"]) == "On",
                       "S7 Crash durante lettura griglia inattiva lascia pre-probe SHA-256 su disco con WB20 rimasto On");
                var loadedPre = tv.LoadBackup(crashPreProbe);
                Assert(loadedPre.SchemaVersion == TvBackupRecord.CurrentSchemaVersion && !loadedPre.IsComplete && loadedPre.BackupStage == "pre-grid-probe" && loadedPre.Values["WB20PointMode"] == "Off",
                       "S7 pre-probe contiene stato iniziale WB20PointMode=Off sigillato SHA-256");
                // Recover after crash with fresh client!
                m.OnBeforeCall = null;
                var recTv = new SamsungClient(m.Handle, tok); recTv.SetWriteUnlocked(true);
                recTv.RestoreBackup(crashPreProbe, CancellationToken.None, null);
                Assert(Convert.ToString(m.Store["WB20PointMode"]) == "Off" && recTv.LastRestoreVerification.Certified &&
                       recTv.LastRestoreVerification.Level == RestoreCertificationLevel.PartialCertified && !recTv.LastRestoreVerification.FullCertified &&
                       recTv.LastRestoreVerification.MissingFromBackup.Count > 0,
                       "S7 Ripristino post-crash da pre-probe riporta WB20PointMode=Off e classifica PartialCertified (non integrale)");
            }

            // 8) Disk full / I/O error during backup -> absolute block with ZERO write RPCs sent to TV!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = true };
                string lockDir = Local.Folder(@"verifiche\diskerr-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                string lockJournal = Path.Combine(lockDir, "tv-journal.json");
                using (var fs = new FileStream(lockJournal, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    m.WriteCount = 0;
                    Throws<IOException>(() => new Transaction(ctrl, ctrl.InitialTvContext, Path.Combine(lockDir, "backup.json"), null));
                    Assert(m.WriteCount == 0 && Convert.ToString(m.Store["WB20PointMode"]) == "Off" && Convert.ToString(m.Store["colorSpace"]) == "Auto",
                           "S8 Errore disco/backup blocca AutoCal con ZERO scritture inviate al TV");
                }
            }

            // 9) Missing OR out-of-range modifiable parameter -> absolute hard-block with ZERO write RPCs!
            {
                // 9a: brightness missing while RunEotf=true
                var mMiss = new FaultableMockQ90T();
                mMiss.Store.Remove("brightness");
                var tvMiss = new SamsungClient(mMiss.Handle, tok); tvMiss.SetWriteUnlocked(true);
                var cfgMiss = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfgMiss, "S9a MissingBrightness")) {
                    var ctrl = new SamsungTvControls(tvMiss, cfgMiss, CancellationToken.None);
                    var optsEotf = new CalibrationOptions { RunEotf = true, RunWb2 = true, RunWb20 = false, RunCms = false };
                    mMiss.WriteCount = 0;
                    Throws<InvalidOperationException>(() => new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log, optsEotf));
                    Assert(mMiss.WriteCount == 0, "S9a Parametro modificabile mancante (brightness) blocca AutoCal con 0 scritture");
                    rep.Complete("Bloccato");
                }
                // 9b: R-Gain out of range (99 > 50)
                var mOor = new FaultableMockQ90T();
                mOor.Store["R-Gain"] = 99;
                var tvOor = new SamsungClient(mOor.Handle, tok); tvOor.SetWriteUnlocked(true);
                using (var rep = new Report(cfgMiss, "S9b OutOfRangeRGain")) {
                    var ctrl = new SamsungTvControls(tvOor, cfgMiss, CancellationToken.None);
                    var optsWb = new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false };
                    mOor.WriteCount = 0;
                    Throws<InvalidOperationException>(() => new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log, optsWb));
                    Assert(mOor.WriteCount == 0, "S9b Parametro fuori intervallo (R-Gain=99) blocca AutoCal con 0 scritture");
                    rep.Complete("Bloccato");
                }
            }

            // 10) Remote-control HDMI input switch during AutoCal -> immediate abort, 0 writes on new input!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S10 RemoteInputSwitch")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    m.Store["inputSource"] = "HDMI2"; // User pressed Source on TV remote!
                    int beforeW = m.WriteCount;
                    Throws<IOException>(() => tx.Set(0, 15));
                    Assert(m.WriteCount == beforeW && Convert.ToInt32(m.Store["R-Gain"]) == 10,
                           "S10 Cambio ingresso da telecomando blocca immediatamente senza scrivere su HDMI2");
                    rep.Complete("Bloccato");
                }
            }

            // 11) External remote parameter edit during AutoCal -> detected by live Snapshot() in Transaction.Check()!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S11 ExternalEditMidCal")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    m.Store["brightness"] = 3; // External edit on Shadow Detail via TV remote!
                    int beforeW = m.WriteCount;
                    Throws<IOException>(() => tx.Set(0, 14));
                    Assert(m.WriteCount == beforeW && Convert.ToInt32(m.Store["R-Gain"]) == 10,
                           "S11 Modifica esterna parametro (brightness) rilevata da Snapshot live -> calibrazione bloccata");
                    rep.Complete("Bloccato");
                }
            }

            // 12) Formally valid (SHA-256 OK) but INCOMPLETE backup -> blocked for AutoCal authorization!
            {
                Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(
                    roBkp, new CalibrationOptions { RunEotf = true, RunWb2 = true, RunWb20 = true, RunCms = true }, false, true));
                // Even if IsComplete=true was forced in a valid SHA-256 backup missing one CMS axis -> still blocked!
                var partialCms = new FaultableMockQ90T();
                var tvP = new SamsungClient(partialCms.Handle, tok); tvP.SetWriteUnlocked(true);
                var fullSnap = tvP.CaptureFullWithGrids(true, true, null, CancellationToken.None, null);
                fullSnap.CmsGrid.Remove("Yellow");
                var partialRec = tvP.BuildBackupRecord(fullSnap, "complete", true);
                Throws<InvalidOperationException>(() => SamsungTvControls.ValidateBackupCompleteForCalibration(
                    partialRec, new CalibrationOptions { RunCms = true }, false, false));
            }

            // 13) Restore on DIFFERENT TV (DeviceId / Model / TLS Cert) OR DIFFERENT context (SDR vs HDR10/HLG, input, mode) -> BLOCKED!
            {
                var mOrig = new FaultableMockQ90T();
                var tvOrig = new SamsungClient(mOrig.Handle, tok, "CERT_TV_A"); tvOrig.SetWriteUnlocked(true);
                string bkpA = Path.Combine(Local.Folder(@"verifiche\devcheck-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "tvA.json");
                tvOrig.SaveBackup(bkpA, CancellationToken.None);

                // Different DeviceId
                var mOtherId = new FaultableMockQ90T { DeviceId = "UUID-OTHER-999" };
                var tvOtherId = new SamsungClient(mOtherId.Handle, tok, "CERT_TV_A"); tvOtherId.SetWriteUnlocked(true);
                mOtherId.WriteCount = 0;
                Throws<InvalidOperationException>(() => tvOtherId.RestoreBackup(bkpA, CancellationToken.None, null));
                Assert(mOtherId.WriteCount == 0, "S13a Ripristino bloccato su TV con DeviceId diverso (0 scritture)");

                // Different TLS Certificate fingerprint
                var mOtherCert = new FaultableMockQ90T();
                var tvOtherCert = new SamsungClient(mOtherCert.Handle, tok, "CERT_TV_B"); tvOtherCert.SetWriteUnlocked(true);
                mOtherCert.WriteCount = 0;
                Throws<InvalidOperationException>(() => tvOtherCert.RestoreBackup(bkpA, CancellationToken.None, null));
                Assert(mOtherCert.WriteCount == 0, "S13b Ripristino bloccato su TV con certificato TLS diverso");

                // Different context (HLG / HDR10 / HDMI2)
                var mDiffCtx = new FaultableMockQ90T();
                mDiffCtx.Store["gammaMode"] = "HLG";
                var tvDiffCtx = new SamsungClient(mDiffCtx.Handle, tok, "CERT_TV_A"); tvDiffCtx.SetWriteUnlocked(true);
                mDiffCtx.WriteCount = 0;
                Throws<IOException>(() => tvDiffCtx.RestoreBackup(bkpA, CancellationToken.None, null));
                Assert(mDiffCtx.WriteCount == 0, "S13c Ripristino bloccato su segnale diverso (HLG vs SDR)");
            }

            // 14) Apparently successful restore with silent divergence detected ONLY in final integral verification!
            {
                var m = new FaultableMockQ90T();
                var tv = new SamsungClient(m.Handle, tok); tv.SetWriteUnlocked(true);
                var cfg = new Setup { Hdr = false, Multipoint = false };
                using (var rep = new Report(cfg, "S14 SilentDriftCaughtByFinalCert")) {
                    var ctrl = new SamsungTvControls(tv, cfg, CancellationToken.None);
                    var tx = new Transaction(ctrl, ctrl.InitialTvContext, rep.FileName("backup.json"), rep.Log);
                    tx.Set(0, 16);
                    // Right after R-Gain=10 is restored cleanly, TV firmware silently corrupts untouched B-Offset (-1 -> -9)!
                    bool triggered = false;
                    m.OnAfterApply = (meth, p, isW) => {
                        if (!triggered && isW && meth == "WB2PointControl" && p.ContainsKey("R-Gain") && Convert.ToInt32(p["R-Gain"]) == 10) {
                            triggered = true;
                            m.Store["B-Offset"] = -9;
                        }
                    };
                    Throws<IOException>(() => tx.Restore(tx.Original));
                    Assert(!tx.LastRestoreCertified && tv.LastRestoreVerification != null && !tv.LastRestoreVerification.Certified &&
                           tv.LastRestoreVerification.Mismatches.Any(x => x.Contains("B-Offset")),
                           "S14 Verifica integrale finale intercetta divergenza silente su B-Offset e fallisce esplicitamente");
                    Assert(File.Exists(rep.FileName("restore-verification.json")), "S14 restore-verification.json salvato con dettagli divergenza");
                    rep.Complete("Divergenza rilevata");
                }
            }

            // 15) P0 Network drop right AFTER TV applied WB20PointMode=On / colorSpace=Custom BEFORE HTTP response -> finally STILL deactivates!
            {
                // 15a: WB20 activation drop-after-write in CaptureFullWithGrids
                var mWb = new FaultableMockQ90T();
                var tvWb = new SamsungClient(mWb.Handle, tok); tvWb.SetWriteUnlocked(true);
                string preWb = Path.Combine(Local.Folder(@"verifiche\s15a-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "pre.json");
                bool dropWbOnce = true;
                mWb.OnAfterApply = (meth, p, isW) => {
                    if (dropWbOnce && isW && meth == "WB20PointModeControl" && p.ContainsKey("WB20PointMode") && Convert.ToString(p["WB20PointMode"]) == "On") {
                        dropWbOnce = false;
                        throw new SocketException((int)SocketError.ConnectionReset);
                    }
                };
                Throws<SocketException>(() => tvWb.CaptureFullWithGrids(true, true, preWb, CancellationToken.None, null));
                Assert(!dropWbOnce && Convert.ToString(mWb.Store["WB20PointMode"]) == "Off",
                       "S15a Drop rete subito dopo attivazione WB20PointMode=On: finally disattiva automaticamente WB20 -> Off");

                // 15b: CMS activation drop-after-write in CaptureFullWithGrids
                var mCms = new FaultableMockQ90T();
                var tvCms = new SamsungClient(mCms.Handle, tok); tvCms.SetWriteUnlocked(true);
                string preCms = Path.Combine(Local.Folder(@"verifiche\s15b-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "pre.json");
                bool dropCmsOnce = true;
                mCms.OnAfterApply = (meth, p, isW) => {
                    if (dropCmsOnce && isW && meth == "colorSpaceControl" && p.ContainsKey("colorSpace") && Convert.ToString(p["colorSpace"]) == "Custom") {
                        dropCmsOnce = false;
                        throw new SocketException((int)SocketError.ConnectionReset);
                    }
                };
                Throws<SocketException>(() => tvCms.CaptureFullWithGrids(true, true, preCms, CancellationToken.None, null));
                Assert(!dropCmsOnce && Convert.ToString(mCms.Store["colorSpace"]) == "Auto",
                       "S15b Drop rete subito dopo attivazione colorSpace=Custom: finally riporta automaticamente colorSpace -> Auto");

                // 15c: WB20 activation drop-after-write inside VerifyRestoredState
                var mVer = new FaultableMockQ90T();
                var tvVer = new SamsungClient(mVer.Handle, tok); tvVer.SetWriteUnlocked(true);
                string bkpVerPath = Path.Combine(Local.Folder(@"verifiche\s15c-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "full.json");
                var fullBkp = tvVer.SaveBackup(bkpVerPath, CancellationToken.None);
                bool dropVerOnce = true;
                mVer.OnAfterApply = (meth, p, isW) => {
                    if (dropVerOnce && isW && meth == "WB20PointModeControl" && p.ContainsKey("WB20PointMode") && Convert.ToString(p["WB20PointMode"]) == "On") {
                        dropVerOnce = false;
                        // Throw non-transient IOException after TV applied On so WriteVerifiedIdempotentWithRetry aborts immediately into finally!
                        throw new IOException("Caduta conferma non ritentabile su attivazione WB20");
                    }
                };
                var verRep = tvVer.VerifyRestoredState(fullBkp, CancellationToken.None, null, null, true);
                Assert(!dropVerOnce && Convert.ToString(mVer.Store["WB20PointMode"]) == "Off" && verRep.Level == RestoreCertificationLevel.NotCertified,
                       "S15c Drop durante attivazione WB20 in VerifyRestoredState: finally ripristina Off e marca NotCertified");
            }

            // 16) P0 Context drift during grid scan / restore -> finally MUST refuse selector writes onto new HDMI input!
            {
                // 16a: Direct SelectGridCursor refuses null/empty expectedContext
                var mNull = new FaultableMockQ90T();
                mNull.Store["WB20PointMode"] = "On";
                var tvNull = new SamsungClient(mNull.Handle, tok); tvNull.SetWriteUnlocked(true);
                mNull.WriteCount = 0;
                Throws<InvalidOperationException>(() => tvNull.SelectGridCursor("WB20P.Interval", "10%", null, CancellationToken.None));
                Throws<InvalidOperationException>(() => tvNull.SelectGridCursor("WB20P.Interval", "10%", "", CancellationToken.None));
                Assert(mNull.WriteCount == 0, "S16a SelectGridCursor rifiuta contesto null/vuoto con 0 scritture");

                // 16b: Context changes (HDMI1 -> HDMI2) mid-WB20 grid scan -> finally sends 0 writes to HDMI2!
                var mCtx = new FaultableMockQ90T();
                mCtx.Store["WB20PointMode"] = "On";
                mCtx.Store["WB20P.Interval"] = "5%";
                var tvCtx = new SamsungClient(mCtx.Handle, tok); tvCtx.SetWriteUnlocked(true);
                bool switchedToHdmi2 = false;
                int writesOnHdmi2 = 0;
                mCtx.OnBeforeCall = (meth, p, isW) => {
                    if (switchedToHdmi2 && isW) writesOnHdmi2++;
                    return null;
                };
                mCtx.OnAfterApply = (meth, p, isW) => {
                    if (!switchedToHdmi2 && isW && meth == "WB20P.IntervalControl" && p.ContainsKey("WB20P.Interval") && Convert.ToString(p["WB20P.Interval"]) == "15%") {
                        switchedToHdmi2 = true;
                        mCtx.Store["inputSource"] = "HDMI2";
                        mCtx.Store["WB20P.Interval"] = "50%"; // Distinct selector state on HDMI2 profile!
                    }
                };
                Throws<IOException>(() => tvCtx.CaptureFullWithGrids(true, false, null, CancellationToken.None, null));
                Assert(switchedToHdmi2 && writesOnHdmi2 == 0 && Convert.ToString(mCtx.Store["WB20P.Interval"]) == "50%",
                       "S16b Cambio ingresso HDMI1->HDMI2 durante scansione griglia: finally invia 0 scritture su HDMI2");

                // 16c: Context changes mid-RestoreBackup WB20 loop -> finally sends 0 writes to HDMI2!
                var mRes = new FaultableMockQ90T();
                var tvRes = new SamsungClient(mRes.Handle, tok); tvRes.SetWriteUnlocked(true);
                string resBkpPath = Path.Combine(Local.Folder(@"verifiche\s16c-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "full.json");
                tvRes.SaveBackup(resBkpPath, CancellationToken.None);
                mRes.Wb20["15%"][0] = 33;
                bool switchedRes = false;
                int writesResHdmi2 = 0;
                mRes.OnBeforeCall = (meth, p, isW) => {
                    if (switchedRes && isW) writesResHdmi2++;
                    return null;
                };
                mRes.OnAfterApply = (meth, p, isW) => {
                    if (!switchedRes && isW && meth == "WB20P.IntervalControl" && p.ContainsKey("WB20P.Interval") && Convert.ToString(p["WB20P.Interval"]) == "15%") {
                        switchedRes = true;
                        mRes.Store["inputSource"] = "HDMI2";
                        mRes.Store["WB20P.Interval"] = "60%";
                    }
                };
                Throws<IOException>(() => tvRes.RestoreBackup(resBkpPath, CancellationToken.None, null));
                Assert(switchedRes && writesResHdmi2 == 0 && Convert.ToString(mRes.Store["WB20P.Interval"]) == "60%",
                       "S16c Cambio ingresso durante RestoreBackup: finally invia 0 scritture su HDMI2");
            }

            // 17) P1 Per-operation timeout + proportional overall rollback timeout scaling
            {
                Assert(SamsungClient.PerOperationTimeoutMs == 7000, "S17 Timeout per singola operazione RPC = 7000 ms");
                int tMin = SamsungClient.ComputeRestoreTimeoutMs(0, 0, 0, false);
                int tBase = SamsungClient.ComputeRestoreTimeoutMs(22, 0, 0, true);
                int tCms = SamsungClient.ComputeRestoreTimeoutMs(22, 0, 6, true);
                int tFull = SamsungClient.ComputeRestoreTimeoutMs(22, 20, 6, true);
                Assert(tMin == SamsungClient.MinRestoreTimeoutMs && tMin >= 45000, "S17 Timeout minimo >= 45s");
                Assert(tBase < tCms && tCms < tFull && tFull > 180000 && tFull <= SamsungClient.MaxRestoreTimeoutMs,
                       "S17 Timeout complessivo proporzionato al numero controlli/griglie (Q90T completo > 180s)");
            }

            // 18) P1 Explicit 3-level certification: FullCertified vs PartialCertified vs NotCertified
            {
                var mCert = new FaultableMockQ90T();
                var tvCert = new SamsungClient(mCert.Handle, tok); tvCert.SetWriteUnlocked(true);
                string certDir = Local.Folder(@"verifiche\s18-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                var fullRec = tvCert.SaveBackup(Path.Combine(certDir, "full.json"), CancellationToken.None);

                // 18a: FullCertified
                var repFull = tvCert.VerifyRestoredState(fullRec, CancellationToken.None, null, null, true);
                Assert(repFull.Level == RestoreCertificationLevel.FullCertified && repFull.LevelName == "FullCertified" &&
                       repFull.FullCertified && repFull.Certified && repFull.MissingFromBackup.Count == 0 &&
                       repFull.Summary.Contains("INTEGRALE CERTIFICATO"),
                       "S18a Backup completo verificato integralmente -> FullCertified");

                // 18b: PartialCertified (inactive grids skipped)
                var repSkip = tvCert.VerifyRestoredState(fullRec, CancellationToken.None, null, null, false);
                Assert(repSkip.Level == RestoreCertificationLevel.PartialCertified && repSkip.LevelName == "PartialCertified" &&
                       !repSkip.FullCertified && repSkip.Certified && repSkip.MissingFromBackup.Count >= 2 &&
                       repSkip.Summary.Contains("PARZIALE CERTIFICATO"),
                       "S18b Verifica che salta griglie inattive -> PartialCertified (mai FullCertified)");

                // 18c: PartialCertified (legacy V1 backup with subset of keys)
                var repV1 = tvCert.VerifyRestoredState(loadedV1, CancellationToken.None, null, null, true);
                Assert(repV1.Level == RestoreCertificationLevel.PartialCertified && !repV1.FullCertified && repV1.Certified &&
                       repV1.MissingFromBackup.Any(x => x.Contains("WB20Grid")) && repV1.MissingFromBackup.Any(x => x.Contains("CmsGrid")),
                       "S18c Backup V1 parziale senza griglie -> PartialCertified con MissingFromBackup esplicito");

                // 18d: NotCertified (live mismatch)
                mCert.Store["contrast"] = 41;
                var repFail = tvCert.VerifyRestoredState(fullRec, CancellationToken.None, null, null, true);
                Assert(repFail.Level == RestoreCertificationLevel.NotCertified && repFail.LevelName == "NotCertified" &&
                       !repFail.FullCertified && !repFail.Certified && repFail.Mismatches.Any(x => x.Contains("contrast")) &&
                       repFail.Summary.Contains("NON CERTIFICATO"),
                       "S18d Divergenza live su contrast -> NotCertified");
            }

            // 19) P1 Hardened TestReversibleWrite (±1 Backlight) rollback & transient retry guarantees
            {
                // 19a: Drop right AFTER TV applies probe (13 -> 14) before HTTP reply -> finally restores 14 -> 13!
                var m19a = new FaultableMockQ90T();
                var tv19a = new SamsungClient(m19a.Handle, tok); tv19a.SetWriteUnlocked(true);
                bool dropProbeOnce = true;
                m19a.OnAfterApply = (meth, p, isW) => {
                    if (dropProbeOnce && isW && meth == "backlightControl" && p.ContainsKey("backlight") && Convert.ToInt32(p["backlight"]) == 14) {
                        dropProbeOnce = false;
                        throw new SocketException((int)SocketError.ConnectionReset);
                    }
                };
                Throws<IOException>(() => tv19a.TestReversibleWrite(CancellationToken.None));
                Assert(!dropProbeOnce && Convert.ToInt32(m19a.Store["backlight"]) == 13,
                       "S19a Test ±1 Backlight: drop dopo scrittura probe (13->14) ripristina automaticamente backlight=13");

                // 19b: Drop BEFORE TV applies probe -> finally sees 13 already intact (0 restore writes)!
                var m19b = new FaultableMockQ90T();
                var tv19b = new SamsungClient(m19b.Handle, tok); tv19b.SetWriteUnlocked(true);
                bool dropPreOnce = true;
                m19b.OnBeforeCall = (meth, p, isW) => {
                    if (dropPreOnce && isW && meth == "backlightControl") {
                        dropPreOnce = false;
                        throw new SocketException((int)SocketError.TimedOut);
                    }
                    return null;
                };
                m19b.WriteCount = 0;
                Throws<IOException>(() => tv19b.TestReversibleWrite(CancellationToken.None));
                Assert(!dropPreOnce && m19b.WriteCount == 0 && Convert.ToInt32(m19b.Store["backlight"]) == 13,
                       "S19b Test ±1 Backlight: drop pre-scrittura invia 0 scritture di ripristino e conferma backlight=13");

                // 19c: Transient drop AFTER restore write (14 -> 13) before reply -> idempotent retry sends 0 duplicate writes and succeeds!
                var m19c = new FaultableMockQ90T();
                var tv19c = new SamsungClient(m19c.Handle, tok); tv19c.SetWriteUnlocked(true);
                bool dropRestoreOnce = true;
                int restoreWrites = 0;
                m19c.OnAfterApply = (meth, p, isW) => {
                    if (isW && meth == "backlightControl" && p.ContainsKey("backlight") && Convert.ToInt32(p["backlight"]) == 13) {
                        restoreWrites++;
                        if (dropRestoreOnce) {
                            dropRestoreOnce = false;
                            throw new SocketException((int)SocketError.ConnectionAborted);
                        }
                    }
                };
                var res19c = tv19c.TestReversibleWrite(CancellationToken.None);
                Assert((bool)res19c["ok"] && restoreWrites == 1 && Convert.ToInt32(m19c.Store["backlight"]) == 13,
                       "S19c Test ±1 Backlight: drop transitorio post-ripristino rilegge prima di riscrivere (1 sola scrittura) e conferma OK");

                // 19d: Context changes HDMI1 -> HDMI2 after probe write -> finally refuses to write onto HDMI2!
                var m19d = new FaultableMockQ90T();
                var tv19d = new SamsungClient(m19d.Handle, tok); tv19d.SetWriteUnlocked(true);
                bool switched19d = false;
                int writesAfterSwitch = 0;
                m19d.OnBeforeCall = (meth, p, isW) => {
                    if (switched19d && isW) writesAfterSwitch++;
                    return null;
                };
                m19d.OnAfterApply = (meth, p, isW) => {
                    if (!switched19d && !isW && meth == "backlightControl" && Convert.ToInt32(m19d.Store["backlight"]) == 14) {
                        switched19d = true;
                        m19d.Store["inputSource"] = "HDMI2";
                        m19d.Store["backlight"] = 40;
                    }
                };
                Throws<IOException>(() => tv19d.TestReversibleWrite(CancellationToken.None));
                Assert(switched19d && writesAfterSwitch == 0 && Convert.ToInt32(m19d.Store["backlight"]) == 40,
                       "S19d Test ±1 Backlight: cambio ingresso blocca scrittura di ripristino su HDMI2 (0 scritture)");
            }

            // 20) 1-click Complete Backup in Read-Only mode (4-key navigation whitelist) + strict 0-write guarantee when disabled
            {
                // 20a: 1-click Complete Backup from Read-Only with inactive WB20=Off & CMS=Auto -> captures ALL 60+18,
                // writes ONLY the 4 whitelisted navigation/toggle keys, rejects RGB/image writes mid-scope, restores Off/Auto, keeps WriteUnlocked=false!
                var mRoFull = new FaultableMockQ90T();
                var tvRoFull = new SamsungClient(mRoFull.Handle, tok); // WriteUnlocked == false!
                var nonWhitelistedWrites = new List<string>();
                bool checkedImageWriteBlockedMidScope = false;
                mRoFull.OnBeforeCall = (meth, p, isW) => {
                    if (isW && p != null) {
                        foreach (var kv in p) {
                            if (kv.Key == "AccessToken") continue;
                            if (!SamsungClient.IsGridInspectionKey(kv.Key)) nonWhitelistedWrites.Add(kv.Key);
                        }
                        if (!checkedImageWriteBlockedMidScope && tvRoFull.IsGridInspectionActive && meth == "WB20P.IntervalControl") {
                            checkedImageWriteBlockedMidScope = true;
                            Throws<InvalidOperationException>(() => tvRoFull.WriteVerified("backlight", 20, "HDMI1|Movie|BT.1886", CancellationToken.None));
                            Throws<InvalidOperationException>(() => tvRoFull.WriteVerified("R-Gain", 15, "HDMI1|Movie|BT.1886", CancellationToken.None));
                            Throws<InvalidOperationException>(() => tvRoFull.WriteVerified("WB20P.Red", 5, "HDMI1|Movie|BT.1886", CancellationToken.None));
                            Throws<InvalidOperationException>(() => tvRoFull.WriteVerified("colorSpace.Red", 55, "HDMI1|Movie|BT.1886", CancellationToken.None));
                        }
                    }
                    return null;
                };
                string fullRoPath = Path.Combine(Local.Folder(@"verifiche\s20a-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "full-from-ro.json");
                var fullRoBkp = tvRoFull.SaveBackup(fullRoPath, CancellationToken.None);
                Assert(fullRoBkp.IsComplete && fullRoBkp.Wb20Grid.Count == 20 && fullRoBkp.CmsGrid.Count == 6,
                       "S20a Backup Completo 1-clic da Sola Lettura acquisisce tutti i 20 nodi WB20 e 6 assi CMS anche da inattivi");
                Assert(Convert.ToString(mRoFull.Store["WB20PointMode"]) == "Off" && Convert.ToString(mRoFull.Store["colorSpace"]) == "Auto",
                       "S20a Toggle originali WB20=Off e colorSpace=Auto ripristinati al termine");
                Assert(!tvRoFull.WriteUnlocked && !tvRoFull.IsGridInspectionActive && nonWhitelistedWrites.Count == 0 && checkedImageWriteBlockedMidScope,
                       "S20a Whitelist 4 chiavi rispettata: 0 scritture immagine/RGB (bloccate anche mid-scope) e ritorno automatico a Sola Lettura");

                // 20b: Strict 0-write mode (CaptureStructured & allowGridInspection=false) sends 0 writes even when WB20=On & CMS=Custom!
                var mRoActive = new FaultableMockQ90T();
                mRoActive.Store["WB20PointMode"] = "On";
                mRoActive.Store["WB20P.Interval"] = "10%";
                mRoActive.Store["colorSpace"] = "Custom";
                mRoActive.Store["colorSpace.Color"] = "Red";
                var tvRoActive = new SamsungClient(mRoActive.Handle, tok); // WriteUnlocked == false!
                mRoActive.WriteCount = 0;

                var roBase = tvRoActive.CaptureStructured(true, CancellationToken.None, null);
                var roSnap = tvRoActive.CaptureFullWithGrids(true, false, null, CancellationToken.None, null, null, true, true, false);
                string roActPath = Path.Combine(Local.Folder(@"verifiche\s20b-" + Guid.NewGuid().ToString("N").Substring(0, 6)), "ro-0write.json");
                var roActBkp = tvRoActive.SaveBackup(roActPath, CancellationToken.None, null, false);

                Assert(mRoActive.WriteCount == 0 && roBase.ContextVerified, "S20b CaptureStructured e allowGridInspection=false inviano ESATTAMENTE 0 scritture al TV");
                Assert(!roSnap.FullGridsCaptured && roSnap.Wb20Grid.Count == 1 && roSnap.Wb20Grid.ContainsKey("10%") &&
                       roSnap.CmsGrid.Count == 1 && roSnap.CmsGrid.ContainsKey("Red"),
                       "S20b Modalità 0 scritture legge solo il singolo punto WB20 (10%) e asse CMS (Red) già attivi");
                Assert(!roActBkp.IsComplete && roActBkp.Unreadable.ContainsKey("WB20Grid") && roActBkp.Unreadable.ContainsKey("CmsGrid"),
                       "S20b Backup 0-scritture dichiara esplicitamente in Unreadable il blocco navigazione selettori");
                Throws<InvalidOperationException>(() => tvRoActive.SelectGridCursor("WB20P.Interval", "15%", roSnap.Context, CancellationToken.None));
                Assert(mRoActive.WriteCount == 0, "S20b SelectGridCursor diretto bloccato fuori scope con 0 scritture");
            }
        }

        static void RenderWpfPreviews() {
            var app = new System.Windows.Application();
            var win = new MainWindow();
            win.RenderPreviews(Local.Folder(".temp"));
            Console.WriteLine("Anteprime WPF salvate in .temp\\d65-*.png");
        }

        static void DataSet(string text) {
            int count = 0;
            foreach (string row in text.Split('\n').Where(s => s.Trim() != "")) {
                double[] v = System.Text.RegularExpressions.Regex.Split(row.Trim(), @"\s+")
                    .Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                Near(Science.DE00(new V(v[0], v[1], v[2]), new V(v[3], v[4], v[5])), v[6], 0.00006);
                count++;
            }
            Assert(count == 34, "34 coppie attese");
            Console.WriteLine("CIEDE2000 · 34 coppie OK");
        }

        static void OracleMode() {
            var inv = CultureInfo.InvariantCulture;
            var sdrFull = new Setup { Hdr = false, Limited = false, White = 100.0, Black = 0.01, RelativeSdr = false };
            var hdr100 = new Setup { Hdr = true, Limited = false, HdrDiffuseWhite = 100.0 };
            var hdr203 = new Setup { Hdr = true, Limited = false, HdrDiffuseWhite = 203.0 };
            string line;
            while ((line = Console.In.ReadLine()) != null) {
                line = line.Trim();
                if (line.Length == 0) continue;
                string[] t = line.Split('\t');
                string op = t[0];
                if (op == "RGB2LAB") {
                    Matrix m = t[1] == "P3" ? Science.P3 : (t[1] == "2020" ? Science.R2020 : Science.R709);
                    V rgb = new V(double.Parse(t[2], inv), double.Parse(t[3], inv), double.Parse(t[4], inv));
                    V xyz = m.Apply(rgb);
                    V lab = Science.Lab(xyz, 1.0);
                    Console.WriteLine(string.Format(inv, "{0:G17}\t{1:G17}\t{2:G17}\t{3:G17}\t{4:G17}\t{5:G17}", xyz.X, xyz.Y, xyz.Z, lab.X, lab.Y, lab.Z));
                } else if (op == "DE00") {
                    V a = new V(double.Parse(t[1], inv), double.Parse(t[2], inv), double.Parse(t[3], inv));
                    V b = new V(double.Parse(t[4], inv), double.Parse(t[5], inv), double.Parse(t[6], inv));
                    Console.WriteLine(Science.DE00(a, b).ToString("G17", inv));
                } else if (op == "ICTCP") {
                    V xyz = new V(double.Parse(t[1], inv), double.Parse(t[2], inv), double.Parse(t[3], inv));
                    V ic = Science.ICtCp(Science.From2020.Apply(xyz));
                    Console.WriteLine(string.Format(inv, "{0:G17}\t{1:G17}\t{2:G17}", ic.X, ic.Y, ic.Z));
                } else if (op == "ITP") {
                    V a = new V(double.Parse(t[1], inv), double.Parse(t[2], inv), double.Parse(t[3], inv));
                    V b = new V(double.Parse(t[4], inv), double.Parse(t[5], inv), double.Parse(t[6], inv));
                    Console.WriteLine(Science.ITP(a, b).ToString("G17", inv));
                } else if (op == "PQ") {
                    int code = int.Parse(t[1], inv);
                    double e = code / 1023.0;
                    double nits = Science.Nits(e);
                    double back = Science.PQ(nits);
                    Console.WriteLine(string.Format(inv, "{0:G17}\t{1:G17}", nits, back));
                } else if (op == "SDR") {
                    int code = int.Parse(t[1], inv);
                    double gamma = double.Parse(t[2], inv);
                    double white = double.Parse(t[3], inv);
                    double black = double.Parse(t[4], inv);
                    var sc = new Setup { Hdr = false, RelativeSdr = false, Gamma = gamma, White = white, Black = black };
                    double v = code / 255.0;
                    double nits = sc.Decode(v);
                    Console.WriteLine(nits.ToString("G17", inv));
                } else if (op == "SDREOTF") {
                    int code = int.Parse(t[1], inv);
                    double gamma = double.Parse(t[2], inv);
                    double white = double.Parse(t[3], inv);
                    double black = double.Parse(t[4], inv);
                    var sc = new Setup { Hdr = false, RelativeSdr = false, Gamma = gamma, White = white, Black = black };
                    double v = code / 255.0;
                    double nits = sc.Decode(v);
                    double back = sc.Encode(nits);
                    Console.WriteLine(string.Format(inv, "{0:G17}\t{1:G17}", nits, back));
                } else if (op == "CCT") {
                    double cct, duv;
                    Science.CctDuv(new V(double.Parse(t[1], inv), double.Parse(t[2], inv), 1.0), out cct, out duv);
                    Console.WriteLine(string.Format(inv, "{0:G17}\t{1:G17}", cct, duv));
                } else if (op == "SAT") {
                    bool hdr = t[1] == "1";
                    int ax = int.Parse(t[2], inv);
                    double sat = double.Parse(t[3], inv);
                    bool stim75 = t[4] == "1";
                    bool wide = t.Length > 5 && t[5] == "1";
                    Setup c = hdr ? hdr203 : (t.Length > 6 ? new Setup { Hdr = false, Limited = false, White = 100.0, Black = 0.01, RelativeSdr = false, Gamma = double.Parse(t[6], inv) } : sdrFull);
                    Patch p = stim75 ? Patterns.Colour75(c, ax, sat, wide) : Patterns.Colour(c, ax, sat, c.ColorReferenceLevel, wide);
                    V xyY = p.Target.XYy();
                    Console.WriteLine(string.Format(inv, "{0}\t{1}\t{2}\t{3:G17}\t{4:G17}\t{5:G17}",
                        p.Codes.X, p.Codes.Y, p.Codes.Z, xyY.X, xyY.Y, xyY.Z));
                } else if (op == "CC24") {
                    bool hdr = t[1] == "1";
                    int idx = int.Parse(t[2], inv);
                    Setup c = hdr ? hdr203 : (t.Length > 3 ? new Setup { Hdr = false, Limited = false, White = 100.0, Black = 0.01, RelativeSdr = false, Gamma = double.Parse(t[3], inv) } : sdrFull);
                    Patch p = Patterns.ColorCheckerPatch(c, idx, c.ColorReferenceLevel);
                    V xyY = p.Target.XYy();
                    Console.WriteLine(string.Format(inv, "{0}\t{1}\t{2}\t{3:G17}\t{4:G17}\t{5:G17}\t{6}",
                        p.Codes.X, p.Codes.Y, p.Codes.Z, xyY.X, xyY.Y, xyY.Z, p.Grey ? 1 : 0));
                }
            }
        }

        sealed class SpikingMeter : IMeter {
            readonly IMeter inner;
            readonly Func<Patch, int, V, V> tamper;
            int readIndex;
            public SpikingMeter(IMeter inner, Func<Patch, int, V, V> tamper) {
                this.inner = inner;
                this.tamper = tamper;
            }
            public V Read(Patch p, CancellationToken cancel) {
                readIndex++;
                V v = inner.Read(p, cancel);
                return tamper == null ? v : tamper(p, readIndex, v);
            }
            public void Dispose() { }
        }

        static void FaseA1Tests() {
            // 1. Single unstable candidate probe during WB2 AutoCal is discarded (rolled back) without aborting the session
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 60, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                int spikeWindowStart = -1;
                int probeReads = 0;
                int anchorUpdatedCalls = 0;
                double anchoredWhiteSeen = double.NaN;
                // Spike ONLY the first candidate probe on 80% IRE (during all 3 attempts: initial + 2 auto retries -> 9 reads)
                var meter = new SpikingMeter(tv, (p, idx, v) => {
                    if (p.Grey && Math.Abs(p.Ire - 80.0) < 0.1) {
                        probeReads++;
                        // First 3 reads are "Base" for WB2; reads 4..12 are the 1st candidate probe (3 reps x 3 attempts)
                        if (probeReads == 4) spikeWindowStart = probeReads;
                        if (spikeWindowStart > 0 && probeReads >= spikeWindowStart && probeReads < spikeWindowStart + 9) {
                            return (probeReads % 2 == 0) ? v * 1.45 : v * 0.65;
                        }
                    }
                    return v;
                });
                using (var rep = new Report(cfg, "Test A1 Single Unstable Candidate Drop")) {
                    var eng = new Engine {
                        C = cfg,
                        Meter = meter,
                        AbortOnInstability = true,
                        MaxInstabilityRetries = 2,
                        MaxConsecutiveCandidateDrops = 3,
                        Log = rep.Log,
                        Record = rep.Record,
                        OnAnchorUpdated = s => { anchorUpdatedCalls++; anchoredWhiteSeen = s.EffectiveWhite; }
                    };
                    var opts = new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false };
                    eng.Auto(tv, rep.FileName("backup.json"), opts);
                    Assert(anchorUpdatedCalls == 1 && anchoredWhiteSeen > 50.0, "A1 OnAnchorUpdated fired with real white");
                    Assert(eng.UnstableCandidateDrops == 1, "A1 single unstable candidate probe dropped cleanly (got " + eng.UnstableCandidateDrops + ")");
                    Assert(eng.Accepted && eng.After < eng.Before, "A1 session completed and accepted despite 1 unstable candidate");
                    rep.Complete("OK");
                }
            }

            // 2. Three consecutive unstable candidate probes abort safely and roll back to original TV state
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 60, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                int[] orig = tv.Snapshot();
                int probeReads = 0;
                var meter = new SpikingMeter(tv, (p, idx, v) => {
                    if (p.Grey && Math.Abs(p.Ire - 80.0) < 0.1) {
                        probeReads++;
                        if (probeReads >= 4) return (probeReads % 2 == 0) ? v * 1.50 : v * 0.60;
                    }
                    return v;
                });
                using (var rep = new Report(cfg, "Test A1 Consecutive Unstable Abort")) {
                    var eng = new Engine {
                        C = cfg,
                        Meter = meter,
                        AbortOnInstability = true,
                        MaxInstabilityRetries = 1,
                        MaxConsecutiveCandidateDrops = 3,
                        Log = rep.Log,
                        Record = rep.Record
                    };
                    var opts = new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false };
                    Throws<InvalidOperationException>(() => eng.Auto(tv, rep.FileName("backup.json"), opts));
                    Assert(eng.UnstableCandidateDrops == 3, "A1 aborted exactly on 3rd consecutive unstable candidate");
                    Assert(tv.Snapshot().SequenceEqual(orig), "A1 TV rolled back to original state after 3 consecutive drops");
                    rep.Complete("ABORTED");
                }
            }

            // 3. Strict critical verification phase invokes OnPersistentInstability (Retry recovers; Skip fails closed)
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                int calls = 0;
                int promptCount = 0;
                var meter = new SpikingMeter(tv, (p, idx, v) => {
                    calls++;
                    if (calls <= 6) return (calls % 2 == 0) ? v * 1.5 : v * 0.5;
                    return v;
                });
                var eng = new Engine {
                    C = cfg,
                    Meter = meter,
                    AbortOnInstability = true,
                    MaxInstabilityRetries = 1,
                    OnPersistentInstability = (p, r) => { promptCount++; return InstabilityAction.Retry; }
                };
                var ok = eng.SampleCore(Patterns.Gray(cfg, 80), "Prima", true, false, true, false);
                Assert(promptCount == 1 && ok.IsAutoCalValid, "A1 strict critical phase retries via operator callback and recovers");

                // Skip in strict critical phase MUST fail closed
                int calls2 = 0;
                var meter2 = new SpikingMeter(tv, (p, idx, v) => { calls2++; return (calls2 % 2 == 0) ? v * 1.5 : v * 0.5; });
                var eng2 = new Engine {
                    C = cfg,
                    Meter = meter2,
                    AbortOnInstability = true,
                    MaxInstabilityRetries = 0,
                    OnPersistentInstability = (p, r) => InstabilityAction.Skip
                };
                Throws<InvalidOperationException>(() => eng2.SampleCore(Patterns.Gray(cfg, 80), "Finale", true, false, true, false));
            }
        }

        static void FaseA2Tests() {
            var cfg = new Setup { Hdr = false, RelativeSdr = true, White = 123.0, MeasuredWhite = 123.0, Black = 0.012, MeasuredBlack = 0.012, Gamma = 0.0, Repeat = 3 };
            double[] ires = { 15, 27, 42, 58, 74, 89, 97 };
            var preAnchor = new PhotometricAnchor { White = 123.0, Black = 0.012, BlackMeasured = true };
            var postAnchorDrop = new PhotometricAnchor { White = 123.0 * 0.986, Black = 0.012, BlackMeasured = false }; // ΔW = -1.40% (passes δ_W = -2.0%)

            Func<double, double, V, Reading> mkGray = (ire, yScale, tint) => {
                var p = Patterns.Gray(cfg, ire);
                V xyz = new V(p.Target.X * tint.X * yScale, p.Target.Y * tint.Y * yScale, p.Target.Z * tint.Z * yScale);
                return new Reading(cfg, p, new[] { xyz, xyz, xyz }, "Test");
            };

            // 1. Absolute-value MAPE: +2% and -2% MUST yield 2.0%, never 0.0%
            {
                var pre = new List<Reading> { mkGray(42, 1.00, new V(1, 1, 1)), mkGray(74, 1.00, new V(1, 1, 1)) };
                var post = new List<Reading> { mkGray(42, 1.02, new V(1, 1, 1)), mkGray(74, 0.98, new V(1, 1, 1)) };
                var dec = Metrics.ComputePhotometricDecomposition(cfg, preAnchor, preAnchor, pre, post);
                Near(dec.PreTotalMeanAbsYPct, 0.0, 1e-6);
                Near(dec.PostTotalMeanAbsYPct, 2.0, 1e-6);
                Near(dec.DeltaTotalMeanAbsYPct, 2.0, 1e-6);
            }

            // 2. Historical 18/12 profile (0.65% -> 1.81% = +1.16 pp) MUST be rejected by δ_Y,tot = +0.5 pp even with ΔW = -1.4% and strong chroma gain!
            {
                double[] preErr = { -0.50, -0.80, -0.60, -0.70, -0.65, -0.65, -0.65 };   // mean abs = 0.65%
                double[] postErr = { -0.64, -3.87, -1.63, -1.91, -1.78, -1.46, -1.40 };  // mean abs = 1.8128%
                var pre = new List<Reading>();
                var post = new List<Reading>();
                for (int i = 0; i < ires.Length; i++) {
                    pre.Add(mkGray(ires[i], 1.0 + preErr[i] / 100.0, new V(1.06, 1.0, 0.92)));
                    post.Add(mkGray(ires[i], 1.0 + postErr[i] / 100.0, new V(1.00, 1.0, 1.00)));
                }
                var gate = Metrics.EvaluateDomainGate(cfg, preAnchor, postAnchorDrop, pre, post, DomainGateCriteria.AdioSdrV1PreRegistered());
                Assert(gate.PassDeltaWhite, "A2 ΔW=-1.4% passes δ_W=-2.0%");
                Near(gate.Photometry.PreTotalMeanAbsYPct, 0.65, 0.01);
                Near(gate.Photometry.PostTotalMeanAbsYPct, 1.8128, 0.02);
                Assert(!gate.PassTotalY && !gate.Passed, "A2 historical +1.16 pp Y regression REJECTED by δ_Y,tot=+0.5 pp");
                Assert(gate.PassGrayDomain, "A2 gray chromaticity improved cleanly");
                Assert(gate.RejectionReasons.Any(s => s.Contains("δ_Y,tot")), "A2 rejection reason cites δ_Y,tot");
            }

            // 3. Domain isolation: huge color improvement CANNOT mask a gray regression
            {
                var pre = new List<Reading> { mkGray(58, 1.0, new V(1.0, 1.0, 1.0)) };
                var post = new List<Reading> { mkGray(58, 1.0, new V(1.04, 1.0, 0.95)) };
                var colPatch = Patterns.Colour(cfg, 0, 0.56, cfg.EffectiveWhite * 0.45);
                V badCol = new V(colPatch.Target.X * 1.15, colPatch.Target.Y * 0.90, colPatch.Target.Z * 1.10);
                pre.Add(new Reading(cfg, colPatch, new[] { badCol, badCol, badCol }, "Prima"));
                post.Add(new Reading(cfg, colPatch, new[] { colPatch.Target, colPatch.Target, colPatch.Target }, "Finale"));
                var gate = Metrics.EvaluateDomainGate(cfg, preAnchor, preAnchor, pre, post, DomainGateCriteria.AdioSdrV1PreRegistered());
                Assert(gate.PostOverallRmsDe < gate.PreOverallRmsDe, "A2 overall mixed RMS improved");
                Assert(!gate.PassGrayDomain && !gate.Passed, "A2 color gain CANNOT mask gray regression");

                // Verify ReportBuilder persists domain-verification.json & HTML section
                using (var rep = new Report(cfg, "Test A2 Report DomainVerification")) {
                    rep.DomainVerification = gate;
                    rep.Complete("OK");
                    string jsonPath = rep.FileName("domain-verification.json");
                    string html = File.ReadAllText(rep.FileName("report.html"));
                    Assert(File.Exists(jsonPath), "A2 domain-verification.json persisted");
                    Assert(html.Contains("Decomposizione Fotometrica") && html.Contains("MAPE Y Fisico Totale"), "A2 HTML contains photometric decomposition");
                }
            }
        }

        static void FaseA3Tests() {
            // 1. Stage 5 Post-Anchor: W_post measured without mutating frozen W_0; MeasurePostBlack optional
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 60, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                using (var rep = new Report(cfg, "Test A3 PostAnchor Optional Black")) {
                    var eng = new Engine { C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record };
                    var opts = new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false, MeasurePostBlack = false };
                    eng.Auto(tv, rep.FileName("backup.json"), opts);
                    Assert(eng.PreAnchor != null && eng.PostAnchor != null, "A3 PreAnchor and PostAnchor populated");
                    Assert(!eng.PostAnchor.BlackMeasured, "A3 MeasurePostBlack=false marks BlackMeasured=false");
                    Near(cfg.EffectiveWhite, eng.PreAnchor.White, 1e-9);
                    Assert(eng.LastPhotometricDecomposition != null && eng.LastPhotometricDecomposition.HasData, "A3 decomposition populated");
                    Assert(eng.LastDomainVerification != null, "A3 domain verification populated");
                    rep.DomainVerification = eng.LastDomainVerification;
                    rep.Complete("OK");
                }

                var cfg2 = new Setup { Hdr = false, RelativeSdr = true, Limit = 40, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
                var tv2 = new VirtualTv(cfg2);
                using (var rep2 = new Report(cfg2, "Test A3 MeasurePostBlack True")) {
                    var eng2 = new Engine { C = cfg2, Meter = tv2, Log = rep2.Log, Record = rep2.Record };
                    var opts2 = new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false, MeasurePostBlack = true };
                    eng2.Auto(tv2, rep2.FileName("backup.json"), opts2);
                    Assert(eng2.PostAnchor != null && eng2.PostAnchor.BlackMeasured, "A3 MeasurePostBlack=true measures B_post");
                    rep2.Complete("OK");
                }
            }

            // 2. Stage 2 WB2 uses configurable Wb2LowIreSdr (default 30% IRE, configurable 25% IRE)
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 25, Repeat = 2, DarkRepeat = 2, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                var recordedNames = new List<string>();
                using (var rep = new Report(cfg, "Test A3 WB2 Low IRE 30")) {
                    var eng = new Engine { C = cfg, Meter = tv, Log = rep.Log, Record = (ph, r) => { rep.Record(ph, r); if (ph == "Base") recordedNames.Add(r.P.Name); } };
                    eng.Auto(tv, rep.FileName("backup.json"), new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false });
                    Assert(recordedNames.Any(n => n == "30%"), "A3 default SDR WB2 low anchor is 30% IRE");
                    Assert(!recordedNames.Any(n => n == "25%"), "A3 default SDR WB2 does not probe 25% IRE");
                    rep.Complete("OK");
                }
            }

            // 3. Stage 3 WB20 visits active nodes in monotonic ascending IRE order and refreshes baseline after mutation
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Multipoint = true, Limit = 80, Repeat = 2, DarkRepeat = 2, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                var visitedNodes = new List<int>();
                using (var rep = new Report(cfg, "Test A3 WB20 Monotonic")) {
                    var eng = new Engine {
                        C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record,
                        Progress = p => {
                            if (p.Stage == "Fase · WB 20 Punti" && p.Detail != null && p.Detail.StartsWith("Nodo ")) {
                                int pct = int.Parse(p.Detail.Substring(5).TrimEnd('%'), CultureInfo.InvariantCulture);
                                visitedNodes.Add(pct);
                            }
                        }
                    };
                    eng.Auto(tv, rep.FileName("backup.json"), new CalibrationOptions { RunEotf = false, RunWb2 = false, RunWb20 = true, RunCms = false });
                    Assert(visitedNodes.Count >= 3, "A3 WB20 visited multiple active nodes");
                    for (int i = 1; i < visitedNodes.Count; i++) {
                        Assert(visitedNodes[i] >= visitedNodes[i - 1], "A3 WB20 visits nodes in monotonic ascending order (" + visitedNodes[i - 1] + " -> " + visitedNodes[i] + ")");
                    }
                    rep.Complete("OK");
                }
            }

            // 4. Stage 1 EOTF optimizes luminance tracking cleanly on VirtualTv
            {
                var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 40, Repeat = 2, DarkRepeat = 2, Meter = "SIM" };
                var tv = new VirtualTv(cfg);
                using (var rep = new Report(cfg, "Test A3 Pure Photometric EOTF")) {
                    var eng = new Engine { C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record };
                    eng.Auto(tv, rep.FileName("backup.json"), new CalibrationOptions { RunEotf = true, RunWb2 = false, RunWb20 = false, RunCms = false });
                    Assert(eng.LastPhotometricDecomposition != null &&
                           eng.LastPhotometricDecomposition.PostPureEotfMeanAbsYPct < eng.LastPhotometricDecomposition.PrePureEotfMeanAbsYPct,
                        "A3 Stage 1 EOTF reduces pure EOTF MAPE (" +
                        eng.LastPhotometricDecomposition.PrePureEotfMeanAbsYPct.ToString("F2", CultureInfo.InvariantCulture) + "% -> " +
                        eng.LastPhotometricDecomposition.PostPureEotfMeanAbsYPct.ToString("F2", CultureInfo.InvariantCulture) + "%)");
                    rep.Complete("OK");
                }
            }
        }

        sealed class SyntheticLinearEvaluator : IAdioWb2Evaluator {
            public AdioWb2State Current;
            public double[,] J80; // 3x6: u'(milli), v'(milli), dY(%)
            public double[,] J30;
            public double[] BaseRes80; // [u, v, eYRef]
            public double[] BaseRes30;
            public Func<AdioWb2State, string, double> WhiteResponse;
            public int RecoveryGrays;
            public bool ReverseSlopeAfterOffset;
            public double BaseW100 = 123.0;
            public double TargetY80 = 71.0;
            public double TargetY30 = 6.85;
            public int DropCandidateAtCall = -1;
            public int CandidateCallCount;
            public Action<int> OnMeasureHook;

            public int ApplyState(AdioWb2State state) {
                int writes = 0;
                for (int i = 0; i < 6; i++) {
                    if (state[i] < state.MinBound(i) || state[i] > state.MaxBound(i))
                        throw new ArgumentOutOfRangeException("state");
                    if (Current == null || Current[i] != state[i]) writes++;
                }
                Current = state;
                return writes;
            }

            public AdioObservation MeasureGray(AdioWb2State curState, double ire, string phase, double baselineYPre, bool isCandidateProbe) {
                if (isCandidateProbe) {
                    CandidateCallCount++;
                    if (OnMeasureHook != null) OnMeasureHook(CandidateCallCount);
                    if (CandidateCallCount == DropCandidateAtCall) return null;
                }
                if (phase.StartsWith("ADIO Recovery")) RecoveryGrays++;
                bool hi = ire >= 50.0;
                var j = hi ? J80 : J30;
                var b = hi ? BaseRes80 : BaseRes30;
                double targetY = hi ? TargetY80 : TargetY30;
                double ru = b[0], rv = b[1], dyPct = b[2];
                for (int c = 0; c < 6; c++) {
                    ru += j[0, c] * curState[c];
                    rv += j[1, c] * curState[c];
                    dyPct += j[2, c] * curState[c];
                }
                V d65Uv = Science.UV(Science.D65);
                if (ReverseSlopeAfterOffset && hi && curState[3] != 0) ru -= 2 * (curState[0] - 2);
                double u = d65Uv.X + ru / 1000.0;
                double v = d65Uv.Y + rv / 1000.0;
                double y = targetY * (1.0 + dyPct / 100.0);
                double denom = 6.0 * u - 16.0 * v + 12.0;
                double x = 9.0 * u / denom;
                double yy = 4.0 * v / denom;
                V xyz = new V(x, yy, y).ToXYZ();
                V bal = Science.From709.Apply(xyz) * (100.0 / Math.Max(1e-6, xyz.Y));
                return AdioObservation.FromRawReplicas(curState, ire, 0, new[] { xyz, xyz, xyz }, targetY, d65Uv, 0.0, bal, baselineYPre);
            }

            public double MeasureWhite100(AdioWb2State curState, string phase) {
                if (WhiteResponse != null) return WhiteResponse(curState, phase);
                double dyPct = BaseRes80[2];
                for (int c = 0; c < 6; c++) dyPct += J80[2, c] * curState[c];
                return BaseW100 * (1.0 + dyPct / 100.0);
            }

            public void ReportProgress(string detail, double currentUvMilli, int physicalMoves, int patchReads) { }
            public void Log(string message) { }
        }

        static double MaxAbsDiffMat(double[,] a, double[,] b) {
            double max = 0.0;
            for (int i = 0; i < a.GetLength(0); i++)
                for (int j = 0; j < a.GetLength(1); j++)
                    max = Math.Max(max, Math.Abs(a[i, j] - b[i, j]));
            return max;
        }

        static double MaxOrthoErr(double[,] q) {
            int m = q.GetLength(0), n = q.GetLength(1);
            double max = 0.0;
            for (int i = 0; i < n; i++) {
                for (int j = 0; j < n; j++) {
                    double dot = 0.0;
                    for (int r = 0; r < m; r++) dot += q[r, i] * q[r, j];
                    max = Math.Max(max, Math.Abs(dot - (i == j ? 1.0 : 0.0)));
                }
            }
            return max;
        }

        static void AdioDiagnosticTests() {
            // Nonzero origin: compare displacements, not directions from the target.
            var before = new AdioObservation { ResU_Milli = 10, ResV_Milli = -4 };
            var move = new AdioMoveRecord { Kind = "AdioLattice", Phase = "Gain", Reason = "Accepted", Accepted = true };
            Action<double, double> observe = (u, v) => move.SetVectorDiagnostics(before, 13, 0,
                new AdioObservation { ResU_Milli = 10 + u, ResV_Milli = -4 + v });
            observe(3, 4);
            Near(move.VectorCoherenceError, 0);
            Near(move.CosineAlignment, 1);
            observe(6, 8);
            Near(move.VectorCoherenceError, 5);
            Near(move.CosineAlignment, 1);
            observe(-4, 3);
            Near(move.VectorCoherenceError, Math.Sqrt(50));
            Near(move.CosineAlignment, 0);
            observe(-3, -4);
            Near(move.VectorCoherenceError, 10);
            Near(move.CosineAlignment, -1);
            observe(0, 0);
            Near(move.VectorCoherenceError, 5);
            Assert(move.ToDto()["cosineAlignment"] == null, "Zero observed displacement has no direction");
            move.SetVectorDiagnostics(before, 10, -4, before);
            Near(move.VectorCoherenceError, 0);
            Assert(double.IsNaN(move.CosineAlignment), "Zero prediction has no direction");
            observe(double.NaN, 4);
            Assert(move.ToDto()["vectorCoherenceError"] == null && move.ToDto()["cosineAlignment"] == null,
                "Invalid vector is not a zero error");
            observe(3, 4);
            move.SetVectorDiagnostics(before, 13, 0, null);
            Assert(double.IsNaN(move.VectorCoherenceError) && double.IsNaN(move.CosineAlignment),
                "Discarded measurement has no model diagnostics");
            observe(-3, -4);
            var telemetry = new AdioTelemetry {
                InitialWhiteNit = 100, FinalWhiteNit = 99, White100Reads = 1, DeltaWhitePct = -1
            };
            telemetry.Moves.Add(move);
            using (var report = new Report(new Setup(), "ADIO diagnostics")) {
                report.AdioTelemetry = telemetry;
                report.Complete("OK");
                string html = File.ReadAllText(report.FileName("report.html"));
                string json = File.ReadAllText(report.FileName("adio-telemetry.json"));
                Assert(html.Contains("100.00 → 99.00 nit (-1.00%)") && !html.Contains("<th>ΔW100</th>"),
                    "W100 is a WB2 summary only");
                Assert(html.Contains("<td>10.000</td><td>-1.000</td>") && html.Contains("Allineamento"),
                    "HTML renders both diagnostics");
                Assert(json.Contains("\"vectorCoherenceError\":10") && json.Contains("\"cosineAlignment\":-1")
                    && json.Contains("\"deltaWhitePct\":-1") && !json.Contains("observedDeltaWhitePct"),
                    "JSON exports per-move vectors and one final white");
            }
            using (var report = new Report(new Setup(), "ADIO missing white")) {
                report.AdioTelemetry = new AdioTelemetry();
                report.Complete("OK");
                Assert(File.ReadAllText(report.FileName("report.html")).Contains("fine WB2</div><div class='val'>N/D"),
                    "Missing W100 is never reported as zero drift");
            }

            var guards = AdioGuards.PreRegisteredSdrV1();
            var recovery = guards.EvaluateLocalPhotometry(8.5, -2.18, 10.92, 3.5, false, true, 0);
            Assert(recovery.Mode == AdioLocalGuardMode.ProgressiveRecovery && recovery.StrictAcceptable,
                "Recovery can make progress from outside the target band");
            Assert(!guards.EvaluateLocalPhotometry(11.5, 0.53, 10.92, 3.5, false, true, 0).HardAcceptable,
                "Reject increasing target error during recovery");
            Assert(!guards.EvaluateLocalPhotometry(5, -5.34, 10.92, 3.5, false, true, 0).HardAcceptable,
                "Recovery still enforces local drift");
        }

        static void AdioIterationTests() {
            var init = new AdioWb2State(new int[6], Enumerable.Repeat(-10, 6).ToArray(), Enumerable.Repeat(10, 6).ToArray());
            const double w0 = 121.89915;
            // Deliberately different 80% and peak responses. At R=4, Y80 shifts
            // by -2.27% from a +1.95% target error, but W100 falls by 2.57%.
            Func<SyntheticLinearEvaluator> panel = () => new SyntheticLinearEvaluator {
                Current = init,
                BaseRes80 = new[] { -4.0, 2.0, 1.95 }, BaseRes30 = new double[3],
                J80 = new double[,] { { 1,0,0,0,0,0 }, { 0,0,-1,0,0,0 }, { -0.57857,0,0,0,0,0 } },
                J30 = new double[3,6],
                WhiteResponse = (state, phase) => w0 * (1 - 0.0257 * state[0] / 4)
            };
            var tv = panel();
            var result = new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None);
            var t = result.Telemetry;
            Assert(t.Moves.Any(m => m.Reason == "RejectedWhiteGuard" && m.StateCandidate[0] == 4
                && Math.Abs(m.ObservedDriftYPct + 2.27) < 0.01 && m.WhiteNit < 0.98 * w0),
                "Q90T-like W100 loss rejected despite compliant Y80");
            Assert(t.WhiteRejections > 0 && result.FinalState[0] > 0 && result.FinalState[0] < 4
                && t.DeltaWhitePct >= -2 && t.FinalUv80Milli < t.InitialUv80Milli && tv.Current.SameAs(result.FinalState),
                "Retain a measured improvement after peak rejection");
            Assert(t.Moves.Where(m => m.Accepted).All(m => m.WhiteNit >= 0.98 * w0),
                "Every promoted state is physically checked at W100");

            // Simulate drift after a previously successful peak check.
            tv = panel();
            tv.WhiteResponse = (state, phase) => phase == "ADIO Check W100" ? w0 * 0.97 : w0;
            result = new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None);
            t = result.Telemetry;
            Assert(t.Recoveries == 1 && tv.Current.SameAs(result.FinalState)
                && result.FinalState.ToArray().SequenceEqual(t.Moves.Where(m => m.Accepted).Reverse().Skip(1).First().StateCandidate),
                "On late drift restore all six registers of next best measured state");
            Assert(tv.RecoveryGrays == 2 && t.FinalWhiteNit == w0 && t.FinalUv80Milli < t.InitialUv80Milli
                && t.FinalUv80Milli > 1.2 && t.HighStopReason != AdioStopReason.TargetReached,
                "Recheck both anchors and peak and recompute stop status after recovery");

            tv = panel();
            tv.WhiteResponse = (state, phase) => double.NaN;
            Throws<InvalidOperationException>(() => new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None));
            tv = panel();
            tv.WhiteResponse = (state, phase) => phase == "ADIO Candidate W100" ? w0 : 0.96 * w0;
            Throws<InvalidOperationException>(() => new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None));

            // Offset reopens Gain, and that correction reopens Offset.
            Func<SyntheticLinearEvaluator> coupled = () => new SyntheticLinearEvaluator {
                Current = init, BaseRes80 = new[] { -2.0, 2.0, 0.0 }, BaseRes30 = new[] { -2.0, 0.0, 0.0 },
                J80 = new double[,] { { 1,0,0,-0.85,0,0 }, { 0,0,-1,0,0,0 }, { 0,0,0,0,0,0 } },
                J30 = new double[,] { { -0.7,0,0,1,0,0 }, { 0,0,0,0,0,-1 }, { 0,0,0,0,0,0 } },
                WhiteResponse = (state, phase) => w0
            };
            tv = coupled();
            result = new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None);
            t = result.Telemetry;
            Assert(t.Cycles >= 2 && t.WarmProbes > 0 && t.Moves.Any(m => m.Phase == "Gain-Refine"
                && m.Kind == "WarmRefine" && m.Accepted && m.TrustRatioRho > 0.9)
                && t.Moves.Any(m => m.Phase == "Offset-Refine" && m.Accepted),
                "A fresh cross-reading and transferred slope reopen both blocks");
            Assert(!t.Moves.Any(m => m.Phase == "Gain-Refine" && m.Kind == "Bootstrap")
                && t.FinalUv80Milli <= 1.2 && t.FinalUv30Milli <= 2,
                "Stable transferred model avoids a redundant bootstrap");
            tv = coupled();
            tv.ReverseSlopeAfterOffset = true;
            t = new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None).Telemetry;
            Assert(t.WarmFallbacks > 0 && t.Moves.Any(m => m.Kind == "WarmRefine" && !m.Accepted)
                && t.Moves.Any(m => m.Phase == "Gain-Refine" && m.Kind == "Bootstrap"),
                "Discard stale model after a change in response");

            // An improving Offset can temporarily spoil Gain. If the run ends
            // there, select the best joint score rather than the last state.
            var shortRun = AdioGuards.PreRegisteredSdrV1();
            shortRun.MaxPhysicalMoves = 5;
            tv = coupled();
            result = new AdioWb2Optimizer(tv, shortRun).Run(init, 80, 30, w0, CancellationToken.None);
            t = result.Telemetry;
            Assert(t.Recoveries == 1 && tv.RecoveryGrays == 2 && tv.Current.SameAs(result.FinalState)
                && !result.FinalState.ToArray().SequenceEqual(t.Moves.Last(m => m.Accepted).StateCandidate)
                && Math.Abs(t.FinalUv80Milli - 1.7) < 0.001 && Math.Abs(t.FinalUv30Milli - 1.4) < 0.001,
                "Restore the best measured pair, not the last move");
            tv = coupled();
            tv.J30[2,0] = 4;
            t = new AdioWb2Optimizer(tv).Run(init, 80, 30, w0, CancellationToken.None).Telemetry;
            Assert(t.Moves.Any(m => m.Reason == "RejectedCrossGuard") && Math.Abs(t.FinalDriftY30Pct) <= 3.5,
                "Reject a gain improvement that breaks the opposite anchor");

            var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 1, Repeat = 3, DarkRepeat = 3, Meter = "SIM" };
            var simulator = new VirtualTv(cfg);
            var original = simulator.Snapshot();
            using (var report = new Report(cfg, "ADIO tiny budget")) {
                var eng = new Engine { C = cfg, Meter = simulator, Record = report.Record, Log = report.Log };
                eng.Auto(simulator, report.FileName("backup.json"), new CalibrationOptions {
                    RunWb2 = true, UseAdioWb2 = true, RunCms = false, RunWb20 = false, RunEotf = false, DryRun = true
                });
                Assert(eng.Trials == 1 && eng.LastAdioTelemetry.PhysicalMoves == 1
                    && !eng.Accepted && simulator.Snapshot().SequenceEqual(original),
                    "ADIO respects one remaining trial and transaction dry-run rollback");
                report.Complete("OK");
            }

            // End-to-end failure during a new checkpoint read must take the
            // transaction rollback path even if the candidate is still applied.
            cfg.Limit = 24;
            using (var report = new Report(cfg, "ADIO interrupted checkpoint")) {
                bool interrupted = false;
                var eng = new Engine { C = cfg, Meter = simulator, Log = report.Log, Record = (phase, reading) => {
                    if (phase == "ADIO Candidate W100") {
                        interrupted = !simulator.Snapshot().SequenceEqual(original);
                        throw new IOException("Simulated checkpoint failure");
                    }
                    report.Record(phase, reading);
                } };
                Throws<IOException>(() => eng.Auto(simulator, report.FileName("backup.json"), new CalibrationOptions {
                    RunWb2 = true, UseAdioWb2 = true, RunCms = false, RunWb20 = false, RunEotf = false
                }));
                Assert(interrupted && !eng.Accepted && simulator.Snapshot().SequenceEqual(original),
                    "Failed W100 read after writes restores the entire initial configuration");
                report.Complete("OK");
            }

            foreach (int budget in new[] { 3, 8, 9, 12, 16, 24, 36 }) {
                var guards = AdioGuards.PreRegisteredSdrV1();
                guards.MaxPatchReads = budget;
                guards.MaxPhysicalMoves = budget == 36 ? 1 : 24;
                t = new AdioWb2Optimizer(coupled(), guards).Run(init, 80, 30, w0, CancellationToken.None).Telemetry;
                Assert(t.PatchReads <= budget && t.PhysicalMoves <= guards.MaxPhysicalMoves
                    && t.PatchReads == t.CandidateProbes + t.BaselineAndCrossReads + t.White100Reads
                    && t.White100Reads >= 1 && t.CandidateProbes == t.AcceptedMoves + t.RejectedMoves,
                    "Strict WB2 move and patch budgets including confirmations");
            }
        }

        static void AdioMathUnitTests() {
            AdioIterationTests();
            // 1. Exact analytical XYZ -> (u', v') covariance propagation verified against central finite differences
            {
                V mean = Science.D65 * 71.08 + new V(1.2, -0.4, -2.1);
                double[,] covXyz = {
                    { 0.040, 0.012, -0.005 },
                    { 0.012, 0.030,  0.008 },
                    { -0.005, 0.008, 0.055 }
                };
                var analytical = AdioObservation.PropagateXyzCovarianceToUv(mean, covXyz);
                double h = 1e-6;
                var gNum = new double[2, 3];
                V[] eps = { new V(h, 0, 0), new V(0, h, 0), new V(0, 0, h) };
                for (int k = 0; k < 3; k++) {
                    V uvP = Science.UV(mean + eps[k]);
                    V uvM = Science.UV(mean - eps[k]);
                    gNum[0, k] = (uvP.X - uvM.X) / (2.0 * h);
                    gNum[1, k] = (uvP.Y - uvM.Y) / (2.0 * h);
                }
                var numCov = new double[2, 2];
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                        for (int p = 0; p < 3; p++)
                            for (int q = 0; q < 3; q++)
                                numCov[i, j] += gNum[i, p] * covXyz[p, q] * gNum[j, q];
                Assert(MaxAbsDiffMat(analytical, numCov) < 1e-12, "C1 analytical XYZ->uv covariance matches finite differences (<1e-12)");
            }

            // 2. Pure-C# Jacobi SVD on 2x2, 3x3 (cond=100), 3x2 tall, 2x3 wide, and rank-1 collinear matrices
            {
                double[][,] mats = {
                    new double[,] { { 3.0, 0.0 }, { 0.0, 1.5 } },
                    new double[,] { { 0.495939, -0.044168 }, { -0.014747, -0.843516 } },
                    new double[,] { { 10.0, 2.0, -1.0 }, { 2.0, 1.0, 0.3 }, { -1.0, 0.3, 0.15 } },
                    new double[,] { { 1.0, 2.0 }, { 3.0, 4.0 }, { 5.0, 7.0 } },
                    new double[,] { { 0.50, -0.55, -0.04 }, { -0.01, 0.65, -0.84 } }
                };
                for (int mi = 0; mi < mats.Length; mi++) {
                    var svd = SmallLinearAlgebra.ComputeSvd(mats[mi]);
                    Assert(MaxAbsDiffMat(svd.Reconstruct(), mats[mi]) < 1e-12, "C1 SVD reconstruction matrix #" + mi);
                    Assert(MaxOrthoErr(svd.U) < 1e-12, "C1 SVD U orthonormal #" + mi);
                    Assert(MaxOrthoErr(svd.V) < 1e-12, "C1 SVD V orthonormal #" + mi);
                    Assert(svd.NumericalRank == svd.K, "C1 SVD full rank #" + mi);
                }
                // Exact cond=100 matrix via orthogonal rotation
                double th = 0.7;
                double c = Math.Cos(th), s = Math.Sin(th);
                double[,] cond100 = {
                    { c * c * 100.0 + s * s * 1.0, c * s * (100.0 - 1.0) },
                    { c * s * (100.0 - 1.0), s * s * 100.0 + c * c * 1.0 }
                };
                var svd100 = SmallLinearAlgebra.ComputeSvd(cond100);
                Near(svd100.ConditionNumber, 100.0, 1e-9);

                // Rank-1 collinear 3x2 matrix
                double[,] rank1 = { { 2.0, 4.0 }, { -1.0, -2.0 }, { 3.0, 6.0 } };
                var svdR1 = SmallLinearAlgebra.ComputeSvd(rank1);
                Assert(svdR1.NumericalRank == 1 && double.IsInfinity(svdR1.ConditionNumber), "C1 SVD detects rank-1 collinearity");
                Assert(MaxAbsDiffMat(svdR1.Reconstruct(), rank1) < 1e-12 && MaxOrthoErr(svdR1.U) < 1e-12, "C1 rank-1 SVD orthonormal");
            }

            // 3. AdioLocalModel: exact linear recovery, strict unobserved-column exclusion, collinear detection, local downweight
            {
                var minB = new[] { -50, -50, -50, -50, -50, -50 };
                var maxB = new[] { 50, 50, 50, 50, 50, 50 };
                var ev = new SyntheticLinearEvaluator {
                    J80 = new double[,] {
                        {  0.50, -0.55, -0.04, 0, 0, 0 },
                        { -0.02,  0.65, -0.84, 0, 0, 0 },
                        { -0.45,  0.75,  0.06, 0, 0, 0 }
                    },
                    J30 = new double[3, 6],
                    BaseRes80 = new[] { -3.0, 2.5, 0.0 },
                    BaseRes30 = new[] { 0.0, 0.0, 0.0 }
                };
                var model = new AdioLocalModel();
                var s0 = new AdioWb2State(new[] { 0, 0, 0, 0, 0, 0 }, minB, maxB);
                var o0 = ev.MeasureGray(s0, 80, "Base", double.NaN, false); o0.SequenceIndex = 1;
                double baseY = o0.MeanXyz.Y;
                model.AddObservation(o0);

                // Move ONLY R -> B MUST remain Observed=false (no hallucinated zeros!)
                var sR = s0.WithSingle(0, 2);
                var oR = ev.MeasureGray(sR, 80, "R", baseY, false); oR.SequenceIndex = 2;
                model.AddObservation(oR);
                var fitOnlyR = model.FitBlock(oR, new[] { 0, 2 });
                Assert(fitOnlyR.IsControlObserved(0) && !fitOnlyR.IsControlObserved(2), "C1 unobserved B control stays marked unobserved");
                Assert(!fitOnlyR.HasFullChromaticRank(new[] { 0, 2 }), "C1 partial subspace does not claim full rank");

                // Add orthogonal B probe -> exact Jacobian recovery
                var sRB = sR.WithSingle(2, -2);
                var oRB = ev.MeasureGray(sRB, 80, "B", baseY, false); oRB.SequenceIndex = 3;
                model.AddObservation(oRB);
                var fitRB = model.FitBlock(oRB, new[] { 0, 2 });
                Assert(fitRB.HasFullChromaticRank(new[] { 0, 2 }), "C1 R+B probes yield full rank 2");
                Near(fitRB.J[0, 0], 0.50, 0.01);
                Near(fitRB.J[1, 2], -0.84, 0.01);
                Near(fitRB.J[2, 0], -0.45, 0.01);

                // Collinear probes only: (dR, dB) = (2, 2) and (4, 4) -> DesignRank == 1!
                var colModel = new AdioLocalModel();
                colModel.AddObservation(o0);
                var sC1 = new AdioWb2State(new[] { 2, 0, 2, 0, 0, 0 }, minB, maxB);
                var oC1 = ev.MeasureGray(sC1, 80, "C1", baseY, false); oC1.SequenceIndex = 2;
                colModel.AddObservation(oC1);
                var sC2 = new AdioWb2State(new[] { 4, 0, 4, 0, 0, 0 }, minB, maxB);
                var oC2 = ev.MeasureGray(sC2, 80, "C2", baseY, false); oC2.SequenceIndex = 3;
                colModel.AddObservation(oC2);
                var fitCol = colModel.FitBlock(oC2, new[] { 0, 2 });
                Assert(fitCol.DesignRank == 1 && !fitCol.HasFullChromaticRank(new[] { 0, 2 }), "C1 collinear R/B design rejected as rank-1");
            }

            // 4. Determinism, asymmetric bounds, single unstable drop resilience, and conditional G triggers
            {
                var minB = new[] { -2, -10, -15, -10, -10, -10 };
                var maxB = new[] {  1,  10,   3,  10,  10,  10 }; // Asymmetric! R saturates at +1
                Func<int, SyntheticLinearEvaluator> mkSat = dropAt => new SyntheticLinearEvaluator {
                    J80 = new double[,] {
                        {  0.50, -0.50, -0.02, 0, 0, 0 },
                        { -0.01,  0.50, -0.80, 0, 0, 0 },
                        {  0.02,  0.10,  0.01, 0, 0, 0 } // Low Y coupling so bound saturation triggers G cleanly
                    },
                    J30 = new double[,] {
                        { 0, 0, 0,  0.50, -0.45, -0.02 },
                        { 0, 0, 0, -0.02,  0.45, -0.75 },
                        { 0, 0, 0,  0.05,  0.15,  0.02 }
                    },
                    BaseRes80 = new[] { -2.8, 1.6, 0.0 }, // Needs R ~ +5.6 -> blocked at R=+1 -> triggers G saturation!
                    BaseRes30 = new[] { -1.5, 1.8, 0.0 },
                    DropCandidateAtCall = dropAt
                };
                var init = new AdioWb2State(new[] { 0, 0, 0, 0, 0, 0 }, minB, maxB);
                var r1 = new AdioWb2Optimizer(mkSat(-1), AdioGuards.PreRegisteredSdrV1()).Run(init, 80, 30, 123.0, CancellationToken.None);
                var r2 = new AdioWb2Optimizer(mkSat(-1), AdioGuards.PreRegisteredSdrV1()).Run(init, 80, 30, 123.0, CancellationToken.None);
                Assert(r1.FinalState.SameAs(r2.FinalState) && r1.Telemetry.Moves.Count == r2.Telemetry.Moves.Count,
                    "C1 ADIO is bit-deterministic");
                Assert(r1.Telemetry.HighGreenActivated && r1.Telemetry.HighGreenTrigger == AdioGreenTrigger.RegisterBoundSaturation,
                    "C1 R bound saturation triggers conditional G (got " + r1.Telemetry.HighGreenTrigger + ")");
                Assert(r1.Telemetry.FinalUv80Milli < 1.2 && r1.Telemetry.FinalUv30Milli < 2.0,
                    "C1 ADIO converged with asymmetric bounds & G compensation");

                var telemetry = r1.Telemetry;
                Assert(telemetry.White100Reads == 1 + telemetry.Moves.Count(m => !double.IsNaN(m.WhiteNit)) + telemetry.Recoveries && telemetry.PatchReads ==
                    telemetry.BaselineAndCrossReads + telemetry.CandidateProbes + telemetry.White100Reads,
                    "White checkpoints and gray reads balance");
                Assert(telemetry.Moves.Any(m => m.Kind == "AdioLattice" && !double.IsNaN(m.VectorCoherenceError)
                    && !double.IsNaN(m.CosineAlignment)), "Real model predictions reach move records");
                Assert(telemetry.Moves.Where(m => m.Kind == "Bootstrap" || m.Kind == "GreenProbe")
                    .All(m => double.IsNaN(m.VectorCoherenceError) && double.IsNaN(m.CosineAlignment)),
                    "Exploratory moves never invent predictions");

                // Resilient single unstable candidate drop
                var rDrop = new AdioWb2Optimizer(mkSat(2), AdioGuards.PreRegisteredSdrV1()).Run(init, 80, 30, 123.0, CancellationToken.None);
                Assert(rDrop.Telemetry.UnstableDrops == 1 && rDrop.Telemetry.FinalUv80Milli < 1.2,
                    "C1 ADIO survives single unstable drop and still converges");
            }

            // 5. Explicit PhotometricGuardLimit stop on physically impossible panel + CancellationToken handling
            {
                var minB = new[] { -50, -50, -50, -50, -50, -50 };
                var maxB = new[] { 50, 50, 50, 50, 50, 50 };
                // Impossible panel: R reduces u' error but drops Y by -2.0%/step; G has zero effect on Y (cannot compensate!)
                var evImp = new SyntheticLinearEvaluator {
                    J80 = new double[,] {
                        {  0.50,  0.00,  0.00, 0, 0, 0 },
                        {  0.00,  0.05, -0.80, 0, 0, 0 },
                        { -2.00,  0.00,  0.00, 0, 0, 0 }
                    },
                    J30 = new double[,] {
                        { 0, 0, 0, 0.50, 0, 0 },
                        { 0, 0, 0, 0, 0, -0.80 },
                        { 0, 0, 0, 0, 0, 0 }
                    },
                    BaseRes80 = new[] { -4.0, 0.0, 0.0 },
                    BaseRes30 = new[] { 0.0, 0.0, 0.0 }
                };
                var init = new AdioWb2State(new[] { 0, 0, 0, 0, 0, 0 }, minB, maxB);
                var resImp = new AdioWb2Optimizer(evImp, AdioGuards.PreRegisteredSdrV1()).Run(init, 80, 30, 123.0, CancellationToken.None);
                Assert(resImp.Telemetry.HighStopReason == AdioStopReason.PhotometricGuardLimit
                    && resImp.Telemetry.OverallStopReason == AdioStopReason.PhotometricGuardLimit,
                    "C1 impossible panel terminates explicitly with PhotometricGuardLimit (got " + resImp.Telemetry.HighStopReason + ")");
                Assert(Math.Abs(resImp.Telemetry.FinalDriftY80Pct) <= 2.5, "C1 PhotometricGuardLimit never violates delta_Y,80");

                // CancellationToken test
                var cts = new CancellationTokenSource();
                var evCancel = new SyntheticLinearEvaluator {
                    J80 = evImp.J80, J30 = evImp.J30, BaseRes80 = new[] { -3.0, 2.0, 0.0 }, BaseRes30 = new[] { 0.0, 0.0, 0.0 },
                    OnMeasureHook = n => { if (n == 2) cts.Cancel(); }
                };
                Throws<OperationCanceledException>(() => new AdioWb2Optimizer(evCancel, AdioGuards.PreRegisteredSdrV1()).Run(init, 80, 30, 123.0, cts.Token));
            }
        }

        static void BenchHardeningQ90tLiveTests() {
            // 1. Adaptive verify phase budget scaled for real Q90T full-grid latency (189s observed)
            int vFormula = SamsungClient.ComputeVerifyPhaseTimeoutMs(34, 20, 6);
            int vAdapted = SamsungClient.ComputeVerifyPhaseTimeoutMs(34, 20, 6, 189000);
            int vCapped = SamsungClient.ComputeVerifyPhaseTimeoutMs(34, 20, 6, 500000);
            Assert(vFormula >= 260000, "Q90T verify budget baseline >= 260s (got " + vFormula + ")");
            Assert(vAdapted >= 330000 && vAdapted > vFormula, "Q90T adaptive verify budget >= 330s on 189s capture (got " + vAdapted + ")");
            Assert(vCapped == SamsungClient.MaxRestoreTimeoutMs, "Q90T adaptive verify budget respects MaxRestoreTimeoutMs");

            // 2. ExposureBudget + ExposureGuard standby pause prevents false watchdog expiry during TV I/O
            long fakeNow = 1000;
            var budget = new ExposureBudget();
            budget.Arm(fakeNow, false, false, 120000);
            Assert(budget.Due == 121000, "SDR watchdog armed at +120s");
            bool expiredFired = false;
            using (var guard = new ExposureGuard(() => fakeNow, () => { expiredFired = true; })) {
                Assert(guard.Schedule(budget.Due), "Guard accepts armed deadline");
                fakeNow = 50000;
                budget.EnterBlackStandby(fakeNow);
                Assert(budget.Due == 0, "EnterBlackStandby clears deadline");
                guard.Pause();
                fakeNow = 500000; // Simulate 450s of TV restore I/O — must NEVER fire watchdog!
                Thread.Sleep(40);
                Assert(!expiredFired, "Paused watchdog never expires during TV I/O standby");
                Assert(guard.Schedule(budget.Due), "CheckDeadline schedule(0) stays valid after long standby");
                budget.Arm(fakeNow, false, false, 120000);
                Assert(guard.Schedule(budget.Due), "Guard cleanly re-arms on next patch after standby");
            }

            // 3. Engine invokes OnEnterTvIoStandby before restore on DryRun
            var cfg = new Setup { Hdr = false, RelativeSdr = true, Limit = 20, Repeat = 2, DarkRepeat = 2, Meter = "SIM" };
            var tv = new VirtualTv(cfg);
            int standbyCalls = 0;
            using (var rep = new Report(cfg, "Test OnEnterTvIoStandby")) {
                var eng = new Engine {
                    C = cfg, Meter = tv, Log = rep.Log, Record = rep.Record,
                    OnEnterTvIoStandby = () => { standbyCalls++; }
                };
                eng.Auto(tv, rep.FileName("backup.json"), new CalibrationOptions { RunEotf = false, RunWb2 = true, RunWb20 = false, RunCms = false, DryRun = true });
                Assert(standbyCalls >= 1, "OnEnterTvIoStandby invoked before restore");
                rep.Complete("OK");
            }
        }

        [STAThread]
        public static int Main(string[] args) {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            try {
                if (args.Length == 1 && args[0] == "--oracle") { OracleMode(); return 0; }
                if (args.Length == 1 && args[0] == "--de00") { DataSet(Console.In.ReadToEnd()); return 0; }
                if (args.Length == 1 && args[0] == "--csv") {
                    string val = Spectrum.ConvertCsv(Console.In.ReadToEnd());
                    Console.WriteLine("CCSS · " + Spectrum.Validate(val).Length + " campioni identici al CSV");
                    return 0;
                }
                if (args.Length == 1 && args[0] == "--render") { RenderWpfPreviews(); return 0; }
                Report.Archive = "verifiche";
                ScienceTests();
                Fix01CctDuvTests();
                Fix02MatrixInvertTests();
                Fix03Bt1886Tests();
                Fix04ArgyllTests();
                Fix05DigestV3Tests();
                Fix06JournalTests();
                Fix07IdentityTests();
                Fix08RollbackTests();
                Fix09TlsPinTests();
                HardwareDriverTests();
                SamsungReadWriteTests();
                GuardsAndExposureTests();
                Hardening051Tests();
                Hardening052Tests();
                Hardening053Tests();
                Hardening054Tests();
                Hardening060Tests();
                Hardening061Tests();
                CustomSdrGammaTests();
                RealTvSafetyHardeningTests();
                AuditReadingTests();
            PartialAnchorTests();
            AuditPairTests();
            AuditRpcTests();
            AuditBackupTests();
            AuditWatchdogTests();
            AuditConsistencyTests();
            AuditGridTests();
            Q90RegressionTests();
                BlackReferenceTests();
                FaseA1Tests();
                FaseA2Tests();
                FaseA3Tests();
                AdioDiagnosticTests();
                AdioMathUnitTests();
                DisplayResponseTests();
                JointWb2Tests();
                AdioSessionTests();
                JointCmsTests();
                Cms22Tests();
                AdaptiveSearchTests();
                NitCycleTests();
                AutoCalPlanTests();
                BenchHardeningQ90tLiveTests();
                AdioBenchmark.RunAll(Assert);
                Console.WriteLine("Ottimizzazione a stadi (D65Cal):");
                foreach (bool hdr in new[] { false, true }) {
                    foreach (string s in new[] { "normal", "multi", "dry", "cancel", "flat", "clip", "noise" }) {
                        RunSim(hdr, s);
                    }
                }
                // Verify HDR10 BT.2408 (203 nit) staged calibration runs cleanly without >200 nit false block
                var hdrBt2408 = new Setup { Hdr = true, HdrDiffuseWhite = 203.0, Ceiling = 500, Limit = 120, Meter = "SIM" };
                var tv2408 = new VirtualTv(hdrBt2408);
                using (var rep2408 = new Report(hdrBt2408, "Test HDR BT.2408 203 nit")) {
                    var eng2408 = new Engine { C = hdrBt2408, Meter = tv2408, Log = rep2408.Log, Record = rep2408.Record };
                    eng2408.Auto(tv2408, rep2408.FileName("backup.json"), false);
                    Assert(eng2408.Accepted && eng2408.After < eng2408.Before * 0.65, "HDR10 BT.2408 203 nit staged calibration");
                    rep2408.Complete("OK");
                }
                Console.WriteLine("OK · " + checks + " controlli superati");
                return 0;
            } catch (Exception e) {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}
