// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace D65Cal {
    internal interface ICalibrationContinuity { void FinishSession(); }

    public sealed partial class SamsungTvControls : ICmsMode, IWb20Mode {
        void ICmsMode.RestoreColourMode() {
            if ((verifiedPreCalBackup == null && !skipPreCalBackupMode) || string.IsNullOrEmpty(initialColorSpace))
                throw new IOException("Modalità CMS iniziale sconosciuta.");
            if (!string.IsNullOrEmpty(initialCmsAxis) && activeCmsAxis != initialCmsAxis) {
                tv.WriteVerified("colorSpace.Color",initialCmsAxis,tvContext,ct);
                activeCmsAxis = initialCmsAxis;
            }
            if (cmsModeActivated) {
                tv.WriteVerified("colorSpace",initialColorSpace,tvContext,ct);
                cmsModeActivated = false;
            }
            if (tv.ReadSingleValue("colorSpace",ct) != initialColorSpace)
                throw new IOException("Modalità CMS non ripristinata.");
        }

        void IWb20Mode.RestoreWb20Mode() {
            if ((verifiedPreCalBackup == null && !skipPreCalBackupMode) || string.IsNullOrEmpty(initialWb20Mode))
                throw new IOException("Modalità WB20 iniziale sconosciuta.");
            if (!string.IsNullOrEmpty(initialWb20Interval) && SamsungProtocol.IsValidWb20Interval(initialWb20Interval) &&
                activeWbInterval != initialWb20Interval) {
                string liveMode = tv.ReadSingleValue("WB20PointMode", ct);
                if (string.Equals(liveMode, "On", StringComparison.OrdinalIgnoreCase)) {
                    tv.WriteVerified("WB20P.Interval", initialWb20Interval, tvContext, ct);
                    activeWbInterval = initialWb20Interval;
                }
            }
            if (wb20ModeActivated) {
                tv.WriteVerified("WB20PointMode", initialWb20Mode, tvContext, ct);
                wb20ModeActivated = false;
            }
            if (!string.Equals(tv.ReadSingleValue("WB20PointMode", ct), initialWb20Mode, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Modalità WB20 non ripristinata.");
        }

        string pendingSession;

        internal static List<string> Differences(TvBackupRecord previous, TvBackupRecord current) {
            var diff = new List<string>();
            foreach (var kv in previous.Values) {
                string v;
                if (!current.Values.TryGetValue(kv.Key,out v) || v != kv.Value)
                    diff.Add(kv.Key + " · " + kv.Value + " → " + (v ?? "?"));
            }
            Action<string,Dictionary<string,int[]>,Dictionary<string,int[]>> grid = (label,before,after) => {
                if (before == null) return;
                foreach (var kv in before) {
                    int[] rgb;
                    if (after == null || !after.TryGetValue(kv.Key, out rgb)) diff.Add(label + " " + kv.Key + " · non leggibile");
                    else if (!rgb.SequenceEqual(kv.Value)) diff.Add(label + " " + kv.Key + " · " +
                        string.Join("/",kv.Value) + " → " + string.Join("/",rgb));
                }
            };
            grid("CMS",previous.CmsGrid,current.CmsGrid);
            grid("WB20",previous.Wb20Grid,current.Wb20Grid);
            return diff;
        }

        // Import a pre-2.1 interruption only from the last matching local session.
        // Never follow a recovery path embedded in report text.
        string LegacyInterruption(TvBackupRecord now) {
            if (string.IsNullOrEmpty(journalPath) || string.IsNullOrEmpty(now.DeviceId)) return null;
            var here = Path.GetDirectoryName(journalPath);
            var parent = Path.GetDirectoryName(here);
            if (string.IsNullOrEmpty(parent)) return null;
            foreach (var path in Directory.GetDirectories(parent,"MISURA-*").OrderByDescending(x => x)) {
                if (string.Equals(here,path,StringComparison.OrdinalIgnoreCase)) continue;
                string file = Path.Combine(path,"tv-journal.json");
                if (!File.Exists(file)) continue;
                TvBackupRecord rec;
                try { rec = tv.LoadBackup(file); }
                catch (InvalidDataException) { continue; }
                if (rec.DeviceId != now.DeviceId || rec.Context != now.Context) continue;
                var result = Path.Combine(path,"restore-verification.json");
                if (!File.Exists(result)) return null;
                var last = new JavaScriptSerializer().Deserialize<RestoreVerificationReport>(File.ReadAllText(result));
                return last != null && last.FullCertified ? null : file;
            }
            return null;
        }

        void BeginContinuity(string dir, TvBackupRecord now, Func<string,bool> confirm, Action<string> log) {
            string key = Local.Hash(Encoding.UTF8.GetBytes((string.IsNullOrEmpty(now.DeviceId) ? now.CertFingerprint : now.DeviceId) + "|" + now.Context));
            string marker = Path.Combine(dir,"pending-" + key + ".json");
            string previous = File.Exists(marker) ? marker : File.Exists(marker+".closed") ? null : LegacyInterruption(now);
            if (previous != null) {
                var old = tv.LoadBackup(previous);
                if (old.Context != now.Context || old.DeviceId != now.DeviceId || !old.IsComplete)
                    throw new InvalidDataException("Verificare il backup della sessione interrotta · " + previous);
                // Keep the unresolved baseline across a refusal and a new journal.
                if (previous != marker) tv.PersistVerifiedBackup(old, marker);
                var diff = Differences(old,now);
                if (diff.Count != 0) {
                    string message = "Sessione interrotta o ripristino non certificato. Differenze rispetto al backup (" +
                        diff.Count + ")\n" + string.Join("\n",diff.Take(12)) +
                        "\n\nSì = usa lo stato attuale come nuova base. No = interrompi e usa Ripristina Backup con\n" + previous;
                    if (log != null) log(message);
                    if (!confirm(message)) throw new InvalidOperationException("Avvio annullato. Backup precedente · " + previous);
                    if (log != null) log("Operatore · accettata la nuova base.");
                }
            }
            ct.ThrowIfCancellationRequested();
            tv.PersistVerifiedBackup(now, marker);
            pendingSession = marker;
        }

        void ICalibrationContinuity.FinishSession() {
            if (pendingSession == null) return;
            Local.VerifiedOverwrite(pendingSession+".closed","OK");
            File.Delete(pendingSession);
            pendingSession = null;
        }
    }
}
