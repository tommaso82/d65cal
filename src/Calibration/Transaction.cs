// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace D65Cal {
    public class Backup {
        public string Context;
        public int[] Values;
        public string Digest;

        public static string Fingerprint(string context, int[] v) {
            return Local.Hash(Encoding.UTF8.GetBytes(context + "|" + string.Join(",", v)));
        }

        public static Backup Load(string path) {
            var b = new JavaScriptSerializer().Deserialize<Backup>(File.ReadAllText(path));
            if (b == null || b.Values == null || b.Digest != Fingerprint(b.Context, b.Values)) {
                throw new InvalidDataException("Impronta SHA-256 del backup non valida");
            }
            return b;
        }
    }

    // Hardware adapters must certify the complete restore, even when the acquisition token was cancelled.
    public interface IVerifiedControlSession : IControls {
        IDisposable Operation();
        int[] RestoredSnapshot { get; }
        RestoreCertificationLevel Certification { get; }
        string BackupIdentity { get; }
    }

    internal interface ICmsMode { void RestoreColourMode(); }
    internal interface IWb20Mode { void RestoreWb20Mode(); }
    internal interface ILightState { int? InitialLight { get; } }
    internal interface IBatchControls {
        int ChangeWb20Node(int node, int? targetR, int? targetG, int? targetB);
        int ChangeWb2Batch(int?[] targets6);
    }

    public sealed class Transaction {
        readonly IControls tv;
        readonly string context;
        readonly Action<string> log;
        readonly bool allowPartialRestore;
        public readonly int[] Original;
        public bool LastRestoreCertified { get; private set; }
        public RestoreCertificationLevel LastRestoreLevel { get; private set; }
        int[] last;
        internal int[] Current { get { return (int[])last.Clone(); } }
        internal string Identity { get { return tv is IVerifiedControlSession ?
            ((IVerifiedControlSession)tv).BackupIdentity : Backup.Fingerprint(context,Original); } }
        internal int? InitialLight { get { var provider = tv as ILightState;
            return provider == null ? null : provider.InitialLight; } }
        internal int Epoch { get; private set; }

        public Transaction(IControls t, string expected, string file, Action<string> logger, CalibrationOptions opts = null) {
            tv = t;
            context = expected;
            log = logger;
            allowPartialRestore = opts != null && opts.SkipPreCalBackup;
            string journalPath = "";
            if (!string.IsNullOrEmpty(file)) {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) journalPath = Path.Combine(dir, "tv-journal.json");
            }
            // Execute full 6-step crash-safe pre-calibration capture, context backup, and fail-closed original validation BEFORE any write!
            tv.PrepareForCalibration(opts, journalPath, log);
            Check();
            var v = tv.Snapshot();
            var b = new Backup {
                Context = context,
                Values = v,
                Digest = Backup.Fingerprint(context, v)
            };
            Local.Verified(file, new JavaScriptSerializer().Serialize(b));
            Original = Backup.Load(file).Values;
            last = (int[])Original.Clone();
            Check();
        }

        void Check() {
            if (!string.Equals(tv.Context, context, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Sorgente, modo o segnale cambiato (" + context + " → " + tv.Context + ")");
            }
            if (last != null && !last.SequenceEqual(tv.Snapshot())) {
                throw new IOException("Stato TV divergente, verifica manuale necessaria");
            }
        }

        internal void VerifyCurrent() { Check(); }

        public void Set(int i, int v) {
            Check();
            if (v < tv.MinBound(i) || v > tv.MaxBound(i)) {
                throw new ArgumentOutOfRangeException("v", "Valore fuori limiti per " + VirtualTv.Label(i));
            }
            if (last[i] == v) return;
            if (log != null) {
                log((tv.IsRealHardware ? "TV · " : "SIM · ") + VirtualTv.Label(i) + " " + last[i] + " → " + v);
            }
            tv.Change(i, v);
            last[i] = v;
            Check();
        }

        // Batch-verified write for an entire WB20 node (R, G, B): runs Check() once before and after the node
        // instead of 2x per channel, delegating to IBatchControls when supported by the adapter.
        internal int SetWb20Node(int node, int? targetR, int? targetG, int? targetB) {
            if (node < 0 || node >= 20 || 26 + node * 3 + 2 >= last.Length)
                throw new ArgumentOutOfRangeException("node");
            Check();
            int?[] req = { targetR, targetG, targetB };
            var eff = new int?[3];
            int count = 0;
            for (int ch = 0; ch < 3; ch++) {
                if (!req[ch].HasValue) continue;
                int idx = 26 + node * 3 + ch;
                int v = req[ch].Value;
                if (v < tv.MinBound(idx) || v > tv.MaxBound(idx))
                    throw new ArgumentOutOfRangeException("v", "Valore fuori limiti per " + VirtualTv.Label(idx));
                if (last[idx] == v) continue;
                eff[ch] = v;
                count++;
            }
            if (count == 0) return 0;

            var batch = tv as IBatchControls;
            if (batch != null) {
                for (int ch = 0; ch < 3; ch++) {
                    if (!eff[ch].HasValue) continue;
                    int idx = 26 + node * 3 + ch;
                    if (log != null)
                        log((tv.IsRealHardware ? "TV · " : "SIM · ") + VirtualTv.Label(idx) + " " + last[idx] + " → " + eff[ch].Value);
                }
                int wrote = batch.ChangeWb20Node(node, eff[0], eff[1], eff[2]);
                for (int ch = 0; ch < 3; ch++) {
                    if (eff[ch].HasValue) last[26 + node * 3 + ch] = eff[ch].Value;
                }
                Check();
                return wrote;
            }
            for (int ch = 0; ch < 3; ch++) {
                if (eff[ch].HasValue) Set(26 + node * 3 + ch, eff[ch].Value);
            }
            return count;
        }

        // Batch-verified write for up to 6 WB2 channels in a single WB2PointControl RPC when supported.
        internal int SetWb2Batch(int?[] targets6) {
            if (targets6 == null || targets6.Length != 6)
                throw new ArgumentException("Attesi 6 canali WB2.");
            Check();
            var eff = new int?[6];
            int count = 0;
            for (int i = 0; i < 6; i++) {
                if (!targets6[i].HasValue) continue;
                int v = targets6[i].Value;
                if (v < tv.MinBound(i) || v > tv.MaxBound(i))
                    throw new ArgumentOutOfRangeException("v", "Valore fuori limiti per " + VirtualTv.Label(i));
                if (last[i] == v) continue;
                eff[i] = v;
                count++;
            }
            if (count == 0) return 0;

            var batch = tv as IBatchControls;
            if (batch != null) {
                for (int i = 0; i < 6; i++) {
                    if (!eff[i].HasValue) continue;
                    if (log != null)
                        log((tv.IsRealHardware ? "TV · " : "SIM · ") + VirtualTv.Label(i) + " " + last[i] + " → " + eff[i].Value);
                }
                int wrote = batch.ChangeWb2Batch(eff);
                for (int i = 0; i < 6; i++) {
                    if (eff[i].HasValue) last[i] = eff[i].Value;
                }
                Check();
                return wrote;
            }
            for (int i = 0; i < 6; i++) {
                if (eff[i].HasValue) Set(i, eff[i].Value);
            }
            return count;
        }

        // Activates CMS Custom or WB20 On BEFORE optimizing those stages, reads real stored TV values into
        // both the persistent journal and optimizer state, and realigns Transaction tracking without false divergence.
        public void PrepareStage(bool enableWb20, bool enableCms) {
            Check();
            tv.PrepareStage(enableWb20, enableCms, log);
            Epoch++;
            last = (int[])tv.Snapshot().Clone();
        }

        internal void EndCms() {
            Check();
            var adapter = tv as ICmsMode;
            if (adapter != null) adapter.RestoreColourMode();
            else if (tv.IsRealHardware) throw new IOException("Ripristino parziale CMS non supportato.");
            Epoch++;
            Check();
        }

        internal void EndWb20() {
            Check();
            var adapter = tv as IWb20Mode;
            if (adapter != null) adapter.RestoreWb20Mode();
            else if (tv.IsRealHardware) throw new IOException("Ripristino parziale WB20 non supportato.");
            Epoch++;
            Check();
        }

        public void Restore(int[] values) {
            LastRestoreCertified = false;
            LastRestoreLevel = RestoreCertificationLevel.NotCertified;
            if (values == null || values.Length != last.Length ||
                values.Where((v, i) => v < tv.MinBound(i) || v > tv.MaxBound(i)).Any()) {
                throw new InvalidDataException("Backup incompatibile con i controlli attivi");
            }
            if (!tv.IsRealHardware) {
                Check();
                for (int i = 0; i < values.Length; i++) Set(i, values[i]);
                var sim = tv as ISimulatedPanelLight;
                if (sim != null) sim.RestoreLight();
                Check();
                LastRestoreLevel = RestoreCertificationLevel.FullCertified;
                LastRestoreCertified = true;
                return;
            }
            // Real hardware: delegate to RestoreState which uses an independent proportional timeout token,
            // read-before-retry on transient network errors, and integral before/after certification!
            tv.RestoreState(values, log);
            var real = tv as IVerifiedControlSession;
            last = (int[])(real == null ? tv.Snapshot() : real.RestoredSnapshot).Clone();
            LastRestoreLevel = real != null ? real.Certification : RestoreCertificationLevel.NotCertified;
            LastRestoreCertified = LastRestoreLevel == RestoreCertificationLevel.FullCertified ||
                (allowPartialRestore && LastRestoreLevel == RestoreCertificationLevel.PartialCertified);
            if (!LastRestoreCertified) throw new IOException("Rollback hardware senza verifica integrale.");
        }

        // Safe restore for catch blocks: uses hardware-safe fresh token and logs errors without masking root exception.
        public void TryRestoreSafe(int[] values) {
            try {
                Restore(values);
                if (log != null) {
                    if (LastRestoreLevel == RestoreCertificationLevel.FullCertified) {
                        log("Ripristino automatico dello stato TV originale completato: INTEGRALE CERTIFICATO (0 divergenze).");
                    } else if (LastRestoreLevel == RestoreCertificationLevel.PartialCertified) {
                        log("Ripristino automatico dello stato TV originale completato: PARZIALE CERTIFICATO (solo valori disponibili nel backup).");
                    }
                }
            } catch (Exception ex) {
                LastRestoreCertified = false;
                LastRestoreLevel = RestoreCertificationLevel.NotCertified;
                if (log != null) log("ATTENZIONE · ripristino automatico NON certificato / fallito: " + ex.Message);
            }
        }
    }
}
