// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace D65Cal {
    // Each binding represents an individually reversible control, in native display steps.
    // The host owns the transaction, including recovery after an ambiguous write.
    public sealed class ResponseAxis {
        public readonly string Id;
        public readonly int Center, Min, Max, Radius;
        public readonly Action<int> Set;
        public ResponseAxis(string id, int center, int min, int max, int radius, Action<int> set) {
            if (string.IsNullOrWhiteSpace(id) || set == null || center < min || center > max || radius < 1)
                throw new ArgumentException("Controllo di caratterizzazione non valido.");
            Id = id; Center = center; Min = min; Max = max; Set = set;
            Radius = (int)Math.Min(radius, Math.Min((long)center - min, (long)max - center));
        }
    }

    // Only adapters that can restore this control from their verified backup expose it.
    public interface IPanelLightProbe {
        ResponseAxis BindPanelLight();
    }

    public sealed class ResponsePoint {
        public int Level, Replicas, ReadingId;
        public double X, Y, Z, SigmaY, SigmaUvMilli;
        public V Vector() { return new V(X, Y, Z); }
        public static ResponsePoint From(int level, Reading r) {
            if (r == null || !r.IsAutoCalValid || r.Raw.Length < 2 || !Reading.ValidXYZ(r.XYZ) || r.XYZ.Y <= 0)
                throw new InvalidDataException("Misura instabile o incompleta al " + level + "%.");
            V uv = Science.UV(r.XYZ);
            double sy = 0, suv = 0;
            foreach (V v in r.Raw) {
                if (!Reading.ValidXYZ(v) || v.Y <= 0) throw new InvalidDataException("Replica XYZ non valida.");
                double d = (Science.UV(v) - uv).Norm * 1000;
                suv += d * d;
                sy += (v.Y - r.XYZ.Y) * (v.Y - r.XYZ.Y);
            }
            double den = (double)r.Raw.Length * (r.Raw.Length - 1);
            return new ResponsePoint { Level = level, ReadingId = r.Id, Replicas = r.Raw.Length,
                X = r.XYZ.X, Y = r.XYZ.Y, Z = r.XYZ.Z, SigmaY = Math.Sqrt(sy / den), SigmaUvMilli = Math.Sqrt(suv / den) };
        }
    }


    public sealed class ResponseSlope {
        public string Control;
        public int Level, Step, SignedStep;
        public bool Unresolved, Curved, HasDirectional, PositiveVerified, PositiveClipped;
        public double DX, DY, DZ, DYPercent, DuMilli, DvMilli, SigmaUvMilli, SigmaY, MidpointErrorUvMilli;
        public double MinusDX, MinusDY, MinusDZ, PlusDX, PlusDY, PlusDZ;

        internal V ForDelta(int delta) {
            if (Unresolved || delta == 0) return new V();
            if (!HasDirectional) return new V(DX, DY, DZ);
            return delta < 0 ? new V(MinusDX, MinusDY, MinusDZ) : new V(PlusDX, PlusDY, PlusDZ);
        }
    }

    public sealed class ResponseScan {
        public string Name;
        public Dictionary<string, int> State;
        public List<ResponsePoint> Points = new List<ResponsePoint>();
        public ResponsePoint At(int level) { return Points.Single(p => p.Level == level); }
    }

    public sealed class PredictionCheck {
        public int Level;
        public double X, Y, Z, ErrorUvMilli, ErrorYPct;
        public double ResidualX, ResidualY, ResidualZ;
    }

    public sealed class DisplayResponse {
        public int Schema = 1;
        public bool Complete, Restored, Hardware;
        public string Context, ConditionsHash, BackupHash;
        public List<string> Skipped = new List<string>();
        public List<ResponseScan> Scans = new List<ResponseScan>();
        public List<ResponseSlope> Jacobian = new List<ResponseSlope>();
        public List<PredictionCheck> Validation = new List<PredictionCheck>();
        public double MaxReturnUvMilli, MaxReturnYPct;

        // Local XYZ superposition only within observed support. No missing column is imputed.
        public V Predict(int level, IDictionary<string, int> delta) {
            V xyz = Scans[0].At(level).Vector();
            foreach (var kv in delta) {
                if (kv.Value == 0) continue;
                var col = Jacobian.SingleOrDefault(x => x.Level == level && x.Control == kv.Key);
                if (col == null || Math.Abs((long)kv.Value) > col.Step)
                    throw new ArgumentOutOfRangeException("delta", "Controllo o passo non caratterizzato.");
                xyz = xyz + col.ForDelta(kv.Value) * kv.Value;
            }
            if (!Reading.ValidXYZ(xyz) || xyz.Y <= 0) throw new InvalidDataException("Previsione XYZ non fisica.");
            return xyz;
        }

        void AddColumn(ResponseAxis axis, ResponseScan minus, ResponseScan plus) {
            foreach (var a in minus.Points) {
                var b = plus.At(a.Level);
                var center = Scans[0].At(a.Level);
                double k = 0.5 / axis.Radius;
                double invR = 1.0 / axis.Radius;
                V d = (b.Vector() - a.Vector()) * k;
                V dMinus = (center.Vector() - a.Vector()) * invR;
                V dPlus = (b.Vector() - center.Vector()) * invR;
                V uv = (Science.UV(b.Vector()) - Science.UV(a.Vector())) * (1000 * k);
                V mid = (a.Vector() + b.Vector()) * 0.5;
                bool unresolved = (b.Vector()-a.Vector()).Norm <= 2*Math.Sqrt(a.SigmaY*a.SigmaY+b.SigmaY*b.SigmaY) &&
                    1000*(Science.UV(b.Vector())-Science.UV(a.Vector())).Norm <= 2*Math.Sqrt(a.SigmaUvMilli*a.SigmaUvMilli+b.SigmaUvMilli*b.SigmaUvMilli);
                bool minusFlat = (center.Vector()-a.Vector()).Norm <= 2*Math.Sqrt(a.SigmaY*a.SigmaY+center.SigmaY*center.SigmaY) &&
                    1000*(Science.UV(center.Vector())-Science.UV(a.Vector())).Norm <= 2*Math.Sqrt(a.SigmaUvMilli*a.SigmaUvMilli+center.SigmaUvMilli*center.SigmaUvMilli);
                bool plusFlat = (b.Vector()-center.Vector()).Norm <= 2*Math.Sqrt(b.SigmaY*b.SigmaY+center.SigmaY*center.SigmaY) &&
                    1000*(Science.UV(b.Vector())-Science.UV(center.Vector())).Norm <= 2*Math.Sqrt(b.SigmaUvMilli*b.SigmaUvMilli+center.SigmaUvMilli*center.SigmaUvMilli);
                if (minusFlat && !plusFlat) dMinus = new V();
                if (plusFlat && !minusFlat) dPlus = new V();
                Jacobian.Add(new ResponseSlope { Control = axis.Id, Level = a.Level, Step = axis.Radius,
                    Unresolved = unresolved && minusFlat && plusFlat,
                    HasDirectional = !(unresolved && minusFlat && plusFlat),
                    Curved = Math.Abs(mid.Y-center.Y) > Math.Max(center.Y*0.015,3*center.SigmaY) ||
                        1000*(Science.UV(mid)-Science.UV(center.Vector())).Norm > Math.Max(1.5,3*center.SigmaUvMilli),
                    DX = d.X, DY = d.Y, DZ = d.Z,
                    MinusDX = dMinus.X, MinusDY = dMinus.Y, MinusDZ = dMinus.Z,
                    PlusDX = dPlus.X, PlusDY = dPlus.Y, PlusDZ = dPlus.Z,
                    DYPercent = 100 * d.Y / center.Y,
                    DuMilli = uv.X, DvMilli = uv.Y, SigmaY = k * Math.Sqrt(a.SigmaY*a.SigmaY + b.SigmaY*b.SigmaY),
                    SigmaUvMilli = k * Math.Sqrt(a.SigmaUvMilli*a.SigmaUvMilli + b.SigmaUvMilli*b.SigmaUvMilli),
                    MidpointErrorUvMilli = 1000 * (Science.UV(mid) - Science.UV(center.Vector())).Norm });
            }
        }

        static bool DetectPositiveHighlightClip(ResponseScan baseline, ResponseScan probe, int[] levels) {
            if (levels == null || levels.Length == 0) return false;
            int hiLvl = levels[levels.Length - 1];
            int midLvl = levels.Length >= 2 ? levels[levels.Length - 2] : -1;
            var p100 = probe.Points.FirstOrDefault(p => p.Level == hiLvl);
            if (p100 != null) {
                var c100 = baseline.At(hiLvl);
                if (100.0 * (p100.Y / c100.Y - 1.0) > 4.5) return true;
            }
            if (midLvl < 0) return false;
            var p80 = probe.Points.FirstOrDefault(p => p.Level == midLvl);
            if (p80 == null || p100 == null) return false;
            var c80 = baseline.At(midLvl);
            var c100b = baseline.At(hiLvl);
            double sigY80 = Math.Sqrt(p80.SigmaY * p80.SigmaY + c80.SigmaY * c80.SigmaY);
            double sigUv80 = Math.Sqrt(p80.SigmaUvMilli * p80.SigmaUvMilli + c80.SigmaUvMilli * c80.SigmaUvMilli);
            double sigY100 = Math.Sqrt(p100.SigmaY * p100.SigmaY + c100b.SigmaY * c100b.SigmaY);
            double sigUv100 = Math.Sqrt(p100.SigmaUvMilli * p100.SigmaUvMilli + c100b.SigmaUvMilli * c100b.SigmaUvMilli);

            V dUv80 = (Science.UV(p80.Vector()) - Science.UV(c80.Vector())) * 1000.0;
            V dUv100 = (Science.UV(p100.Vector()) - Science.UV(c100b.Vector())) * 1000.0;
            double norm80 = dUv80.Norm;
            double norm100 = dUv100.Norm;

            bool res80 = (p80.Vector() - c80.Vector()).Norm > Math.Max(0.002 * c80.Y, 3.0 * sigY80) ||
                norm80 > Math.Max(0.35, 3.0 * sigUv80);
            bool res100 = (p100.Vector() - c100b.Vector()).Norm > Math.Max(0.001 * c100b.Y, 2.0 * sigY100) ||
                norm100 > Math.Max(0.20, 2.0 * sigUv100);
            if (res80 && !res100) return true;

            if (norm80 > Math.Max(0.5, 3.0 * sigUv80)) {
                double proj100 = (dUv100.X * dUv80.X + dUv100.Y * dUv80.Y) / norm80;
                if (proj100 + 2.0 * sigUv100 < 0.55 * norm80) return true;
            }

            double relY80 = (p80.Y - c80.Y) / c80.Y;
            double relY100 = (p100.Y - c100b.Y) / c100b.Y;
            double sigRel80 = sigY80 / c80.Y;
            double sigRel100 = sigY100 / c100b.Y;
            double sigRelDiff = Math.Sqrt(sigRel80 * sigRel80 + sigRel100 * sigRel100);
            if (relY80 > Math.Max(0.003, 2.0 * sigRel80) &&
                relY80 - relY100 > Math.Max(0.008, 3.0 * sigRelDiff)) return true;

            return false;
        }

        // Fast one-sided directional characterization on bright anchor levels, with automatic
        // opposite-direction fallback when a probed direction is clipped or unresolved.
        internal void AcquireDirectional(IList<ResponseAxis> axes, Func<int, ResponseSlope[], int> chooseStep,
            int[] levels, ResponseScan existingBaseline, Func<string, int, ResponsePoint> read,
            Action<int, int, string> progress, CancellationToken stop) {
            if (Scans.Count != 0 || axes == null || axes.Count == 0 || chooseStep == null ||
                levels == null || levels.Length == 0)
                throw new ArgumentException("Piano direzionale non valido.");
            var state = axes.ToDictionary(a => a.Id, a => a.Center);
            Action<ResponseAxis, int> move = (axis, delta) => {
                stop.ThrowIfCancellationRequested();
                int target = checked(axis.Center + delta);
                axis.Set(target);
                state[axis.Id] = target;
            };
            int estimatedScans = (existingBaseline == null ? 1 : 0) + axes.Count + 1;
            int total = estimatedScans * levels.Length;
            int done = 0;
            Func<string, ResponseScan> scan = name => {
                var run = new ResponseScan { Name = name, State = new Dictionary<string, int>(state) };
                Scans.Add(run);
                foreach (int l in levels) {
                    stop.ThrowIfCancellationRequested();
                    if (progress != null) progress(Math.Min(++done, total), total, name + " · " + l + "%");
                    var p = read(name, l);
                    if (p == null || p.Level != l || p.Replicas < 2 || !Reading.ValidXYZ(p.Vector()) || p.Y <= 0)
                        throw new InvalidDataException("Campione direzionale non valido al " + l + "%.");
                    run.Points.Add(p);
                }
                return run;
            };

            ResponseScan baseline;
            if (existingBaseline != null) {
                baseline = new ResponseScan { Name = "Base", State = new Dictionary<string, int>(state) };
                foreach (int l in levels) baseline.Points.Add(existingBaseline.At(l));
                Scans.Add(baseline);
            } else {
                baseline = scan("Base");
            }

            int probedAxes = 0;
            for (int idx = 0; idx < axes.Count; idx++) {
                var a = axes[idx];
                int step = chooseStep(idx, Jacobian.ToArray());
                int minDelta = a.Min - a.Center, maxDelta = a.Max - a.Center;
                if (minDelta == 0 && maxDelta == 0) { Skipped.Add(a.Id); continue; }
                int d1 = step < 0 ? Math.Max(minDelta, step) : Math.Min(maxDelta, step);
                if (d1 == 0) d1 = step < 0 ? Math.Min(maxDelta, -step) : Math.Max(minDelta, -step);
                if (d1 == 0) { Skipped.Add(a.Id); continue; }

                probedAxes++;
                move(a, d1);
                var s1 = scan(a.Id + (d1 > 0 ? " +" : " ") + d1);
                move(a, 0);

                bool isGain = idx < 3 && a.Id.StartsWith("Gain", StringComparison.OrdinalIgnoreCase);
                bool resolved1 = levels.Any(l => {
                    var p = s1.At(l); var c0 = baseline.At(l);
                    return (p.Vector() - c0.Vector()).Norm > 2 * Math.Sqrt(p.SigmaY * p.SigmaY + c0.SigmaY * c0.SigmaY) ||
                        1000 * (Science.UV(p.Vector()) - Science.UV(c0.Vector())).Norm >
                            2 * Math.Sqrt(p.SigmaUvMilli * p.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                });
                bool clipped1 = isGain && d1 > 0 && (!resolved1 || DetectPositiveHighlightClip(baseline, s1, levels));

                ResponseScan s2 = null;
                int d2 = 0;
                bool resolved2 = false;
                bool clipped2 = false;
                if (!resolved1 || clipped1) {
                    int opp = -step;
                    d2 = opp < 0 ? Math.Max(minDelta, opp) : Math.Min(maxDelta, opp);
                    if (d2 != 0 && Math.Sign(d2) != Math.Sign(d1)) {
                        total += levels.Length;
                        move(a, d2);
                        s2 = scan(a.Id + (d2 > 0 ? " +" : " ") + d2);
                        move(a, 0);
                        resolved2 = levels.Any(l => {
                            var p = s2.At(l); var c0 = baseline.At(l);
                            return (p.Vector() - c0.Vector()).Norm > 2 * Math.Sqrt(p.SigmaY * p.SigmaY + c0.SigmaY * c0.SigmaY) ||
                                1000 * (Science.UV(p.Vector()) - Science.UV(c0.Vector())).Norm >
                                    2 * Math.Sqrt(p.SigmaUvMilli * p.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                        });
                        clipped2 = isGain && d2 > 0 && (!resolved2 || DetectPositiveHighlightClip(baseline, s2, levels));
                    }
                }

                bool posClipped = (d1 > 0 && clipped1) || (s2 != null && d2 > 0 && clipped2);
                bool posVerified = isGain && ((d1 > 0 && resolved1 && !clipped1) || (s2 != null && d2 > 0 && resolved2 && !clipped2));

                foreach (int l in levels) {
                    var c0 = baseline.At(l);
                    var p1 = s1.At(l);
                    V sl1 = resolved1 ? (p1.Vector() - c0.Vector()) * (1.0 / d1) : new V();
                    double k1 = 1.0 / Math.Abs(d1);
                    double sigY = k1 * Math.Sqrt(p1.SigmaY * p1.SigmaY + c0.SigmaY * c0.SigmaY);
                    double sigUv = k1 * Math.Sqrt(p1.SigmaUvMilli * p1.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                    V slMinus = sl1, slPlus = sl1;
                    bool unresolved = !resolved1;
                    int effStep = Math.Abs(d1);
                    int signedStep = d1;
                    V sym = sl1;

                    if (s2 != null) {
                        var p2 = s2.At(l);
                        bool res2 = (p2.Vector() - c0.Vector()).Norm > 2 * Math.Sqrt(p2.SigmaY * p2.SigmaY + c0.SigmaY * c0.SigmaY) ||
                            1000 * (Science.UV(p2.Vector()) - Science.UV(c0.Vector())).Norm >
                                2 * Math.Sqrt(p2.SigmaUvMilli * p2.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                        V sl2 = res2 ? (p2.Vector() - c0.Vector()) * (1.0 / d2) : new V();
                        if (d1 < 0) { slMinus = sl1; slPlus = sl2; }
                        else { slPlus = sl1; slMinus = sl2; }
                        bool useS2Clean = (!resolved1 || clipped1) && resolved2 && !clipped2;
                        unresolved = useS2Clean ? !res2 : (!resolved1 && !res2);
                        if (useS2Clean) {
                            sym = sl2;
                            effStep = Math.Abs(d2);
                            signedStep = d2;
                            double k2 = 1.0 / Math.Abs(d2);
                            sigY = k2 * Math.Sqrt(p2.SigmaY * p2.SigmaY + c0.SigmaY * c0.SigmaY);
                            sigUv = k2 * Math.Sqrt(p2.SigmaUvMilli * p2.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                        } else if (res2 && !clipped2) {
                            sym = sl2;
                            effStep = Math.Abs(d2);
                            signedStep = d2;
                            double k2 = 1.0 / Math.Abs(d2);
                            sigY = k2 * Math.Sqrt(p2.SigmaY * p2.SigmaY + c0.SigmaY * c0.SigmaY);
                            sigUv = k2 * Math.Sqrt(p2.SigmaUvMilli * p2.SigmaUvMilli + c0.SigmaUvMilli * c0.SigmaUvMilli);
                        } else {
                            sym = (slMinus + slPlus) * 0.5;
                        }
                    }

                    V uvShift = (Science.UV(c0.Vector() + sym) - Science.UV(c0.Vector())) * 1000.0;
                    Jacobian.Add(new ResponseSlope {
                        Control = a.Id, Level = l, Step = effStep, SignedStep = signedStep,
                        Unresolved = unresolved, HasDirectional = !unresolved, Curved = false,
                        PositiveVerified = posVerified, PositiveClipped = posClipped,
                        DX = sym.X, DY = sym.Y, DZ = sym.Z,
                        MinusDX = slMinus.X, MinusDY = slMinus.Y, MinusDZ = slMinus.Z,
                        PlusDX = slPlus.X, PlusDY = slPlus.Y, PlusDZ = slPlus.Z,
                        DYPercent = 100.0 * sym.Y / c0.Y,
                        DuMilli = uvShift.X, DvMilli = uvShift.Y,
                        SigmaY = sigY, SigmaUvMilli = sigUv, MidpointErrorUvMilli = 0.0
                    });
                }
            }
            if (probedAxes == 0) throw new InvalidOperationException("Nessuna perturbazione direzionale disponibile.");
            CompareCenter(baseline, scan("Ritorno"));
            stop.ThrowIfCancellationRequested();
            Complete = true;
        }

        // Every trial is relative to the same operating point. The caller must restore in finally.
        public void Acquire(IList<ResponseAxis> axes, int[] levels, IEnumerable<string> checkPair,
            Func<string, int, ResponsePoint> read, Action<int, int, string> progress, CancellationToken stop, bool monitor = false) {
            if (Scans.Count != 0 || axes.Count == 0 || axes.Select(a => a.Id).Distinct().Count() != axes.Count ||
                levels.Length == 0 || levels.Distinct().Count() != levels.Length || levels.Any(l => l <= 0 || l > 100))
                throw new ArgumentException("Piano di caratterizzazione non valido.");
            var usable = axes.Where(a => a.Radius > 0).ToArray();
            Skipped.AddRange(axes.Where(a => a.Radius == 0).Select(a => a.Id));
            if (usable.Length == 0) throw new InvalidOperationException("Nessuna perturbazione simmetrica disponibile.");
            var pair = usable.Where(a => checkPair != null && checkPair.Contains(a.Id)).ToArray();
            int total = (2 + (monitor ? 1 : 0) + 2 * usable.Length + (pair.Length == 2 ? 1 : 0)) * levels.Length;
            int done = 0;
            var state = axes.ToDictionary(a => a.Id, a => a.Center);
            Action<ResponseAxis, int> move = (axis, delta) => {
                stop.ThrowIfCancellationRequested();
                int target = checked(axis.Center + delta);
                axis.Set(target);
                state[axis.Id] = target;
            };
            Func<string, ResponseScan> scan = name => {
                var run = new ResponseScan { Name = name, State = new Dictionary<string, int>(state) };
                Scans.Add(run);
                foreach (int l in levels) {
                    stop.ThrowIfCancellationRequested();
                    if (progress != null) progress(++done, total, name + " · " + l + "%");
                    var p = read(name, l);
                    if (p == null || p.Level != l || p.Replicas < 2 || !Reading.ValidXYZ(p.Vector()) || p.Y <= 0)
                        throw new InvalidDataException("Campione non valido al " + l + "%.");
                    run.Points.Add(p);
                }
                return run;
            };
            var baseline = scan("Base");
            int completed = 0;
            foreach (var a in usable) {
                move(a, -a.Radius);
                var minus = scan(a.Id + " -" + a.Radius);
                move(a, a.Radius);
                var plus = scan(a.Id + " +" + a.Radius);
                move(a, 0);
                AddColumn(a, minus, plus);
                if (monitor && ++completed == usable.Length/2) CompareCenter(baseline,scan("Controllo deriva"));
            }
            if (pair.Length == 2) {
                var delta = new Dictionary<string, int> { { pair[0].Id, 1 }, { pair[1].Id, -1 } };
                foreach (var a in pair) move(a, delta[a.Id]);
                var test = scan("Verifica combinata");
                foreach (var a in pair) move(a, 0);
                foreach (var p in test.Points) {
                    V pred = Predict(p.Level, delta);
                    Validation.Add(new PredictionCheck { Level = p.Level, X = pred.X, Y = pred.Y, Z = pred.Z,
                        ResidualX = p.X-pred.X, ResidualY = p.Y-pred.Y, ResidualZ = p.Z-pred.Z,
                        ErrorUvMilli = 1000 * (Science.UV(pred) - Science.UV(p.Vector())).Norm,
                        ErrorYPct = 100 * (pred.Y / p.Y - 1) });
                }
            }
            CompareCenter(baseline,scan("Ritorno"));
            stop.ThrowIfCancellationRequested();
            Complete = true;
        }

        void CompareCenter(ResponseScan baseline, ResponseScan scan) {
            foreach (var p in scan.Points) {
                var start = baseline.At(p.Level);
                MaxReturnUvMilli = Math.Max(MaxReturnUvMilli, 1000 * (Science.UV(p.Vector()) - Science.UV(start.Vector())).Norm);
                MaxReturnYPct = Math.Max(MaxReturnYPct, Math.Abs(100 * (p.Y / start.Y - 1)));
            }
        }
    }
}
