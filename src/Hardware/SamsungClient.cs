// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace D65Cal {
    public enum IdentitySource {
        Unknown = 0,
        None = 1,
        Tls = 2,
        Http8001 = 3
    }

    public class TvDeviceIdentity {
        public string DeviceId = "";
        public string DeviceModel = "";
        public string FirmwareVersion = "";
        public string CertFingerprint = "";
        public IdentitySource DeviceIdSource = IdentitySource.None;
        public IdentitySource ModelSource = IdentitySource.None;
        public IdentitySource FirmwareSource = IdentitySource.None;

        public bool HasTlsCert { get { return !string.IsNullOrEmpty(CertFingerprint); } }
        public bool HasAnyTlsIdentity {
            get {
                return HasTlsCert
                    || (DeviceIdSource == IdentitySource.Tls && !string.IsNullOrEmpty(DeviceId))
                    || (ModelSource == IdentitySource.Tls && !string.IsNullOrEmpty(DeviceModel))
                    || (FirmwareSource == IdentitySource.Tls && !string.IsNullOrEmpty(FirmwareVersion));
            }
        }
        public bool FullyTlsVerified {
            get {
                return HasTlsCert
                    && DeviceIdSource == IdentitySource.Tls && !string.IsNullOrEmpty(DeviceId)
                    && ModelSource == IdentitySource.Tls && !string.IsNullOrEmpty(DeviceModel)
                    && FirmwareSource == IdentitySource.Tls && !string.IsNullOrEmpty(FirmwareVersion);
            }
        }

        static string SourceLabel(IdentitySource src) {
            if (src == IdentitySource.Tls) return "TLS";
            if (src == IdentitySource.Http8001) return "HTTP:8001 unverified";
            if (src == IdentitySource.Unknown) return "sconosciuta";
            return "assente";
        }

        public string Summary {
            get {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(DeviceModel)) {
                    parts.Add(DeviceModel + (ModelSource == IdentitySource.Http8001 ? " [8001 unverified]" : ""));
                }
                if (!string.IsNullOrEmpty(FirmwareVersion)) {
                    parts.Add("FW:" + FirmwareVersion + (FirmwareSource == IdentitySource.Http8001 ? " [8001 unverified]" : ""));
                }
                return parts.Count > 0 ? string.Join(" · ", parts) : "TV Samsung";
            }
        }

        public string ProvenanceSummary {
            get {
                return "Cert:" + (HasTlsCert ? "TLS" : "assente")
                    + " · DeviceId:" + SourceLabel(DeviceIdSource)
                    + " · Model:" + SourceLabel(ModelSource)
                    + " · FW:" + SourceLabel(FirmwareSource);
            }
        }
    }

    public enum JournalStage {
        PreGridProbe = 0,
        BackupComplete = 1,
        Wb20Activating = 2,
        Wb20Active = 3,
        CmsActivating = 4,
        CmsActive = 5,
        Restoring = 6,
        BackupSkipped = 7
    }

    public enum RestoreCertificationLevel {
        NotCertified = 0,
        PartialCertified = 1,
        FullCertified = 2
    }

    public class RestoreVerificationReport {
        public string Timestamp = "";
        public string Context = "";
        public string SignalMode = "";
        public string DeviceId = "";
        public string DeviceModel = "";
        public RestoreCertificationLevel Level = RestoreCertificationLevel.NotCertified;
        public string LevelName = "NotCertified";
        public bool Certified;
        public bool FullCertified;
        public bool Cancelled;
        public int CheckedCount;
        public int MatchedCount;
        public List<string> Mismatches = new List<string>();
        public List<string> Unverified = new List<string>();
        public List<string> NotAttempted = new List<string>();
        public List<string> Interrupted = new List<string>();
        public List<string> MissingFromBackup = new List<string>();
        public List<string> NonRestorable = new List<string>();
        public string RecoveryGuidance = "";
        public string Summary = "";
    }

    public class SamsungSnapshot {
        public string InputSource;
        public string PictureMode;
        public string PictureSize;
        public string GammaMode;
        public string SignalMode = "";
        public string Context;
        public TvDeviceIdentity Device = new TvDeviceIdentity();
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Missing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> NonRestorable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Full 20-point WB grid ("5%".."100%" -> [R, G, B]) and 6-axis CMS grid ("Red".."Yellow" -> [R, G, B])
        public Dictionary<string, int[]> Wb20Grid = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int[]> CmsGrid = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        public List<TvAuditItem> Audit = new List<TvAuditItem>();
        public string ReportText;
        public bool ContextVerified;
        public bool FullGridsCaptured;
        public bool InactiveGridsCaptured;
    }

    public class TvBackupRecord {
        public const int CurrentSchemaVersion = 3;
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public int SchemaVersion;
        public string Timestamp;
        public string Ip;
        public string DeviceId;
        public string DeviceIdSource;
        public string DeviceModel;
        public string DeviceModelSource;
        public string FirmwareVersion;
        public string FirmwareSource;
        public string CertFingerprint;
        public string SignalMode;
        public string InputSource;
        public string PictureMode;
        public string GammaMode;
        public string Context;
        public string BackupStage;
        public string JournalState;
        public bool IsComplete;
        public bool BackupSkippedByUser;
        public Dictionary<string, string> Values;
        public Dictionary<string, int[]> Wb20Grid;
        public Dictionary<string, int[]> CmsGrid;
        public Dictionary<string, string> Unreadable;
        public Dictionary<string, string> NonRestorable;
        public string Digest;

        public static bool IsSupportedSchemaVersion(int version) {
            return version >= 0 && version <= CurrentSchemaVersion;
        }

        public static string FormatIdentitySource(IdentitySource src) {
            switch (src) {
                case IdentitySource.Tls: return "Tls";
                case IdentitySource.Http8001: return "Http8001";
                case IdentitySource.None: return "None";
                default: return "Unknown";
            }
        }

        public static IdentitySource ParseIdentitySource(string raw, int schemaVersion) {
            // Legacy V1/V2 backups do not record field provenance; never classify missing legacy provenance as TLS-verified.
            if (string.IsNullOrWhiteSpace(raw)) return IdentitySource.Unknown;
            string s = raw.Trim();
            if (string.Equals(s, "Tls", StringComparison.OrdinalIgnoreCase)) return IdentitySource.Tls;
            if (string.Equals(s, "Http8001", StringComparison.OrdinalIgnoreCase)) return IdentitySource.Http8001;
            if (string.Equals(s, "None", StringComparison.OrdinalIgnoreCase)) return IdentitySource.None;
            return IdentitySource.Unknown;
        }

        // Legacy V1 SHA-256 digest (SchemaVersion 0/1) kept intact for 100% backward compatibility.
        public static string ComputeDigest(string context, Dictionary<string, string> values,
            Dictionary<string, int[]> wb20 = null, Dictionary<string, int[]> cms = null) {
            var parts = new List<string>();
            if (values != null) {
                parts.AddRange(values.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
            }
            if (wb20 != null && wb20.Count > 0) {
                parts.AddRange(wb20.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => "WB20." + kv.Key + "=" + string.Join(",", kv.Value)));
            }
            if (cms != null && cms.Count > 0) {
                parts.AddRange(cms.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => "CMS." + kv.Key + "=" + string.Join(",", kv.Value)));
            }
            return Local.Hash(Encoding.UTF8.GetBytes((context ?? "") + "|" + string.Join(";", parts)));
        }

        // SchemaVersion 2 SHA-256 digest covering device identity, signal/context, completeness, values, grids, unreadable & non-restorable maps.
        public static string ComputeDigestV2(TvBackupRecord b) {
            if (b == null) return "";
            var parts = new List<string> {
                "v=" + b.SchemaVersion.ToString(CultureInfo.InvariantCulture),
                "devId=" + (b.DeviceId ?? ""),
                "model=" + (b.DeviceModel ?? ""),
                "fw=" + (b.FirmwareVersion ?? ""),
                "cert=" + (b.CertFingerprint ?? ""),
                "sig=" + (b.SignalMode ?? ""),
                "in=" + (b.InputSource ?? ""),
                "mode=" + (b.PictureMode ?? ""),
                "gm=" + (b.GammaMode ?? ""),
                "ctx=" + (b.Context ?? ""),
                "stage=" + (b.BackupStage ?? ""),
                "complete=" + (b.IsComplete ? "1" : "0")
            };
            if (b.Values != null) {
                parts.AddRange(b.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => "V." + kv.Key + "=" + kv.Value));
            }
            if (b.Wb20Grid != null && b.Wb20Grid.Count > 0) {
                parts.AddRange(b.Wb20Grid.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => "WB20." + kv.Key + "=" + (kv.Value == null ? "" : string.Join(",", kv.Value))));
            }
            if (b.CmsGrid != null && b.CmsGrid.Count > 0) {
                parts.AddRange(b.CmsGrid.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => "CMS." + kv.Key + "=" + (kv.Value == null ? "" : string.Join(",", kv.Value))));
            }
            if (b.Unreadable != null && b.Unreadable.Count > 0) {
                parts.AddRange(b.Unreadable.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => "U." + kv.Key + "=" + kv.Value));
            }
            if (b.NonRestorable != null && b.NonRestorable.Count > 0) {
                parts.AddRange(b.NonRestorable.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => "NR." + kv.Key + "=" + kv.Value));
            }
            return Local.Hash(Encoding.UTF8.GetBytes("SCHEMA2|" + string.Join(";", parts)));
        }

        // SchemaVersion 3 injective byte-length-prefixed canonical serialization.
        // Note: SHA-256 digest detects accidental corruption/truncation only; it is NOT a cryptographic
        // authentication / anti-tamper mechanism (no secret key / HMAC).
        static void WriteAscii(MemoryStream ms, string ascii) {
            byte[] bytes = Encoding.ASCII.GetBytes(ascii);
            ms.Write(bytes, 0, bytes.Length);
        }

        static void WriteNullableUtf8(MemoryStream ms, string value) {
            if (value == null) {
                WriteAscii(ms, "N\n");
                return;
            }
            byte[] utf8 = StrictUtf8.GetBytes(value);
            WriteAscii(ms, "S" + utf8.Length.ToString(CultureInfo.InvariantCulture) + ":");
            ms.Write(utf8, 0, utf8.Length);
            ms.WriteByte((byte)'\n');
        }

        static void WriteMetaField(MemoryStream ms, string name, string value) {
            WriteAscii(ms, "M|" + name + "|");
            WriteNullableUtf8(ms, value);
        }

        static void WriteStringMap(MemoryStream ms, string section, Dictionary<string, string> map) {
            if (map == null) {
                WriteAscii(ms, section + "|NULL\n");
                return;
            }
            WriteAscii(ms, section + "|COUNT:" + map.Count.ToString(CultureInfo.InvariantCulture) + "\n");
            foreach (var kv in map.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                WriteNullableUtf8(ms, kv.Key);
                WriteNullableUtf8(ms, kv.Value);
            }
        }

        static void WriteGridMap(MemoryStream ms, string section, Dictionary<string, int[]> map) {
            if (map == null) {
                WriteAscii(ms, section + "|NULL\n");
                return;
            }
            WriteAscii(ms, section + "|COUNT:" + map.Count.ToString(CultureInfo.InvariantCulture) + "\n");
            foreach (var kv in map.OrderBy(k => k.Key, StringComparer.Ordinal)) {
                WriteNullableUtf8(ms, kv.Key);
                if (kv.Value == null) {
                    WriteAscii(ms, "ARR|NULL\n");
                } else {
                    WriteAscii(ms, "ARR|" + kv.Value.Length.ToString(CultureInfo.InvariantCulture) + ":");
                    for (int i = 0; i < kv.Value.Length; i++) {
                        if (i > 0) ms.WriteByte((byte)',');
                        WriteAscii(ms, kv.Value[i].ToString(CultureInfo.InvariantCulture));
                    }
                    ms.WriteByte((byte)'\n');
                }
            }
        }

        // Prefix-free byte-level canonical representation for SchemaVersion 3.
        // Every string is framed by its exact UTF-8 byte length (strict UTF-8 rejecting unpaired surrogates),
        // and null vs empty string vs null map vs empty map vs null array vs empty array use disjoint tags.
        internal static byte[] CanonicalPayloadV3(TvBackupRecord b) {
            if (b == null) throw new ArgumentNullException("b");
            using (var ms = new MemoryStream(2048)) {
                WriteAscii(ms, "D65CAL-BACKUP-V3\n");
                WriteMetaField(ms, "schema", b.SchemaVersion.ToString(CultureInfo.InvariantCulture));
                WriteMetaField(ms, "devId", b.DeviceId);
                WriteMetaField(ms, "devIdSrc", b.DeviceIdSource);
                WriteMetaField(ms, "model", b.DeviceModel);
                WriteMetaField(ms, "modelSrc", b.DeviceModelSource);
                WriteMetaField(ms, "fw", b.FirmwareVersion);
                WriteMetaField(ms, "fwSrc", b.FirmwareSource);
                WriteMetaField(ms, "cert", b.CertFingerprint);
                WriteMetaField(ms, "sig", b.SignalMode);
                WriteMetaField(ms, "in", b.InputSource);
                WriteMetaField(ms, "mode", b.PictureMode);
                WriteMetaField(ms, "gm", b.GammaMode);
                WriteMetaField(ms, "ctx", b.Context);
                WriteMetaField(ms, "stage", b.BackupStage);
                WriteMetaField(ms, "jstate", b.JournalState);
                WriteMetaField(ms, "complete", b.IsComplete ? "1" : "0");
                if (b.BackupSkippedByUser) WriteMetaField(ms, "backupSkipped", "1");

                WriteStringMap(ms, "VALUES", b.Values);
                WriteGridMap(ms, "WB20", b.Wb20Grid);
                WriteGridMap(ms, "CMS", b.CmsGrid);
                WriteStringMap(ms, "UNREADABLE", b.Unreadable);
                WriteStringMap(ms, "NONRESTORABLE", b.NonRestorable);
                WriteAscii(ms, "END-V3\n");
                return ms.ToArray();
            }
        }

        public static string ComputeDigestV3(TvBackupRecord b) {
            if (b == null) return "";
            return Local.Hash(CanonicalPayloadV3(b));
        }

        public static string ComputeDigest(TvBackupRecord b) {
            if (b == null) return "";
            if (b.SchemaVersion == 0 || b.SchemaVersion == 1) {
                return ComputeDigest(b.Context, b.Values, b.Wb20Grid, b.CmsGrid);
            }
            if (b.SchemaVersion == 2) {
                return ComputeDigestV2(b);
            }
            if (b.SchemaVersion == 3) {
                return ComputeDigestV3(b);
            }
            throw new InvalidDataException("Versione schema backup non supportata: v" + b.SchemaVersion +
                " (supportate: v0–v" + CurrentSchemaVersion + ").");
        }
    }

    public sealed class TlsCertificateMismatchException : IOException {
        public readonly string Host;
        public readonly string ExpectedFingerprint;
        public readonly string ObservedFingerprint;

        public TlsCertificateMismatchException(string host, string expectedFingerprint, string observedFingerprint)
            : base("Certificato TLS diverso da quello registrato per " + host +
                " (atteso: " + expectedFingerprint + ", ricevuto: " + observedFingerprint + "). " +
                "Connessione rifiutata: eseguire riassociazione esplicita solo se la rotazione del certificato TV è prevista.") {
            Host = host ?? "";
            ExpectedFingerprint = expectedFingerprint ?? "";
            ObservedFingerprint = observedFingerprint ?? "";
        }
    }

    // Persistent local TLS SHA-256 certificate pin store (atomic INI file, fail-closed on corruption).
    // Trust model note: SHA-256 certificate fingerprints are public metadata, not secrets.
    // This store prevents repeated TOFU prompts across restarts and blocks LAN MITM certificate substitution,
    // with restrictive current-user NTFS ACLs (best-effort on non-NTFS volumes); it does not protect against
    // a compromised local process already running with the same Windows user privileges.
    public static class TlsPinStore {
        const string DefaultRelativePath = @"certs\tv-pins.ini";
        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static readonly Regex Hex64 = new Regex(@"\A[0-9A-Fa-f]{64}\z", RegexOptions.Compiled);
        static readonly object StoreLock = new object();

        public static string DefaultPath { get { return Local.PathOf(DefaultRelativePath); } }

        static string ResolvePath(string customPath) {
            return string.IsNullOrWhiteSpace(customPath) ? DefaultPath : customPath;
        }

        static string NormalizeHost(string host) {
            IPAddress ip;
            if (string.IsNullOrWhiteSpace(host) || !IPAddress.TryParse(host.Trim(), out ip) ||
                ip.AddressFamily != AddressFamily.InterNetwork || host.Trim() != ip.ToString()) {
                throw new ArgumentException("Host IPv4 non valido per archivio pin TLS: '" + (host ?? "") + "'.");
            }
            return ip.ToString();
        }

        static string NormalizeFingerprint(string fingerprint) {
            if (string.IsNullOrWhiteSpace(fingerprint) || !Hex64.IsMatch(fingerprint.Trim())) {
                throw new InvalidDataException("Impronta SHA-256 certificato TLS non valida (attesi 64 caratteri esadecimali).");
            }
            return fingerprint.Trim().ToUpperInvariant();
        }

        static void RejectReparsePoint(string path) {
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                throw new InvalidDataException("Archivio pin TLS non ammesso (collegamento simbolico rilevato).");
            }
        }

        static void TryApplyRestrictiveAcl(string path, bool isDirectory) {
            try {
                var current = WindowsIdentity.GetCurrent();
                if (current == null || current.User == null) return;
                var userSid = current.User;
                var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                if (isDirectory) {
                    var ds = new DirectorySecurity();
                    ds.SetAccessRuleProtection(true, false);
                    var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                    ds.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                    ds.AddAccessRule(new FileSystemAccessRule(sysSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                    ds.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                    Directory.SetAccessControl(path, ds);
                } else {
                    var fs = new FileSecurity();
                    fs.SetAccessRuleProtection(true, false);
                    fs.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
                    fs.AddAccessRule(new FileSystemAccessRule(sysSid, FileSystemRights.FullControl, AccessControlType.Allow));
                    fs.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, AccessControlType.Allow));
                    File.SetAccessControl(path, fs);
                }
            } catch {
                // Best-effort on non-NTFS / restricted portable filesystems; never breaks portability.
            }
        }

        internal static Dictionary<string, string> LoadAll(string customPath = null) {
            lock (StoreLock) {
                string path = ResolvePath(customPath);
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!File.Exists(path)) return map;
                RejectReparsePoint(path);

                string raw;
                try {
                    byte[] bytes = File.ReadAllBytes(path);
                    if (bytes.Length == 0) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (file vuoto).");
                    }
                    raw = StrictUtf8.GetString(bytes);
                } catch (InvalidDataException) {
                    throw;
                } catch (Exception ex) {
                    throw new InvalidDataException("Archivio pin TLS illeggibile o corrotto: " + ex.Message, ex);
                }

                bool inPinsSection = false;
                string[] lines = raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
                for (int idx = 0; idx < lines.Length; idx++) {
                    string line = lines[idx].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) {
                        if (string.Equals(line, "[pins]", StringComparison.Ordinal)) {
                            inPinsSection = true;
                            continue;
                        }
                        throw new InvalidDataException("Archivio pin TLS corrotto (sezione non riconosciuta alla riga " + (idx + 1) + ").");
                    }
                    if (!inPinsSection) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (voce fuori dalla sezione [pins] alla riga " + (idx + 1) + ").");
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.IndexOf('=', eq + 1) >= 0) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (sintassi non valida alla riga " + (idx + 1) + ").");
                    }
                    string host = line.Substring(0, eq).Trim();
                    string fp = line.Substring(eq + 1).Trim();
                    IPAddress ip;
                    if (!IPAddress.TryParse(host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork || host != ip.ToString()) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (IPv4 non valido alla riga " + (idx + 1) + ").");
                    }
                    if (!Hex64.IsMatch(fp)) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (impronta SHA-256 non valida alla riga " + (idx + 1) + ").");
                    }
                    if (map.ContainsKey(host)) {
                        throw new InvalidDataException("Archivio pin TLS corrotto (voce duplicata per " + host + ").");
                    }
                    map[host] = fp.ToUpperInvariant();
                }
                if (!inPinsSection) {
                    throw new InvalidDataException("Archivio pin TLS corrotto (intestazione [pins] assente).");
                }
                return map;
            }
        }

        public static string GetPin(string host, string customPath = null) {
            string normHost = NormalizeHost(host);
            var map = LoadAll(customPath);
            string fp;
            return map.TryGetValue(normHost, out fp) ? fp : null;
        }

        static void WriteAll(string path, Dictionary<string, string> map) {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) {
                RejectReparsePoint(dir);
                Directory.CreateDirectory(dir);
                TryApplyRestrictiveAcl(dir, true);
            }
            RejectReparsePoint(path);
            var sb = new StringBuilder();
            sb.AppendLine("# D65Cal TLS Certificate Pin Store (SHA-256 raw X.509)");
            sb.AppendLine("# Public certificate fingerprints only (not secrets). Protects against repeated TOFU and LAN MITM.");
            sb.AppendLine("[pins]");
            foreach (var kv in map.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                sb.Append(kv.Key).Append('=').AppendLine(kv.Value);
            }
            Local.VerifiedOverwrite(path, sb.ToString());
            TryApplyRestrictiveAcl(path, false);
        }

        public static void SavePin(string host, string sha256Hex, string customPath = null) {
            lock (StoreLock) {
                string normHost = NormalizeHost(host);
                string normFp = NormalizeFingerprint(sha256Hex);
                string path = ResolvePath(customPath);
                var map = LoadAll(path); // Fail-closed: never silently overwrite a corrupt store!
                map[normHost] = normFp;
                WriteAll(path, map);
                string verify = GetPin(normHost, path);
                if (!string.Equals(verify, normFp, StringComparison.Ordinal)) {
                    throw new IOException("Verifica lettura pin TLS salvato fallita.");
                }
            }
        }

        public static void RemovePin(string host, string customPath = null) {
            lock (StoreLock) {
                string normHost = NormalizeHost(host);
                string path = ResolvePath(customPath);
                if (!File.Exists(path)) return;
                var map = LoadAll(path);
                if (map.Remove(normHost)) {
                    WriteAll(path, map);
                }
            }
        }
    }

    public sealed class SamsungClient {
        readonly Uri address;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 131072, RecursionLimit = 16 };
        readonly Func<string, Fields, Fields> customTransport; // For unit tests
        internal Func<CancellationToken, string> CustomHttp8001Provider { get; set; } // For unit tests simulating HTTP :8001 responses
        internal string PinStorePath { get; set; } // Optional override for unit tests (defaults to certs\tv-pins.ini)
        string pin;
        string grant;
        int serial;
        readonly object transportLock = new object();

        static readonly HashSet<string> GridInspectionWhitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "WB20PointMode", "WB20P.Interval", "colorSpace", "colorSpace.Color"
        };
        int gridInspectionDepth;

        public const int PerOperationTimeoutMs = 7000;
        public const int PairOperationTimeoutMs = 45000;
        public const int GridFinallyTimeoutMs = 30000;
        public const int MinRestoreTimeoutMs = 45000;
        public const int MinRestorePhaseTimeoutMs = 25000;
        public const int MinVerifyPhaseTimeoutMs = 20000;
        public const int MaxRestoreTimeoutMs = 600000;

        public string Ip { get { return address != null ? address.Host : "mock"; } }
        public string CertFingerprint { get { return pin ?? ""; } }
        public bool IsPaired { get { return !string.IsNullOrEmpty(grant); } }
        public bool WriteUnlocked { get; private set; }
        public bool IsGridInspectionActive { get { return gridInspectionDepth > 0; } }
        public SamsungSnapshot LastSnapshot { get; private set; }
        public RestoreVerificationReport LastRestoreVerification { get; private set; }
        internal void InvalidateRestore() { LastRestoreVerification = null; }
        internal bool IsMockTransport { get { return customTransport != null; } }

        public static bool IsGridInspectionKey(string key) {
            return !string.IsNullOrEmpty(key) && GridInspectionWhitelist.Contains(key);
        }

        bool CanWriteKey(string key) {
            return WriteUnlocked || (gridInspectionDepth > 0 && IsGridInspectionKey(key));
        }

        // Operation-sized independent phase budgets (restore writes vs integral readback verification).
        // Timers are started sequentially — verify budget begins ONLY when verification actually starts.
        public static int ComputeRestorePhaseTimeoutMs(int baseControlCount, int wb20NodeCount, int cmsAxisCount) {
            int b = Math.Max(0, baseControlCount);
            int w = Math.Max(0, wb20NodeCount);
            int c = Math.Max(0, cmsAxisCount);
            // Budget for verified reads/writes, not just one RPC per grid node.
            // One axis may need a mode check, a selector and all three RGB writes.
            long estimate = 25000L + b * 8000L + w * 25000L + c * 35000L;
            int restoreMs = (int)Math.Min(MaxRestoreTimeoutMs, estimate);
            if (restoreMs < MinRestorePhaseTimeoutMs) restoreMs = MinRestorePhaseTimeoutMs;
            if (restoreMs > MaxRestoreTimeoutMs) restoreMs = MaxRestoreTimeoutMs;
            return restoreMs;
        }

        public static int ComputeVerifyPhaseTimeoutMs(int baseControlCount, int wb20NodeCount, int cmsAxisCount, int observedFullCaptureMs = 0) {
            int b = Math.Max(0, baseControlCount);
            int w = Math.Max(0, wb20NodeCount);
            int c = Math.Max(0, cmsAxisCount);
            // Calibrated against real QE65Q90T LAN HTTPS latency (~6-7s per WB20/CMS node with context+cursor+RGB verification).
            int verifyMs = 15000 + b * 1000 + w * 8500 + c * 8500;
            if (observedFullCaptureMs > 0) {
                long adaptive = (long)Math.Ceiling(observedFullCaptureMs * 1.6) + 30000L;
                if (adaptive > verifyMs) verifyMs = (int)Math.Min(MaxRestoreTimeoutMs, adaptive);
            }
            if (verifyMs < MinVerifyPhaseTimeoutMs) verifyMs = MinVerifyPhaseTimeoutMs;
            if (verifyMs > MaxRestoreTimeoutMs) verifyMs = MaxRestoreTimeoutMs;
            return verifyMs;
        }

        // Computes an overall rollback/restore + certification timeout proportional to the actual number of
        // base controls, WB20 nodes, and CMS axes (while each individual HTTP RPC enforces PerOperationTimeoutMs = 7s).
        public static int ComputeRestoreTimeoutMs(int baseControlCount, int wb20NodeCount, int cmsAxisCount, bool includeVerification = true) {
            int restoreMs = ComputeRestorePhaseTimeoutMs(baseControlCount, wb20NodeCount, cmsAxisCount);
            int verifyMs = includeVerification ? ComputeVerifyPhaseTimeoutMs(baseControlCount, wb20NodeCount, cmsAxisCount) : 0;
            int total = restoreMs + verifyMs;
            if (total < MinRestoreTimeoutMs) total = MinRestoreTimeoutMs;
            if (total > MaxRestoreTimeoutMs) total = MaxRestoreTimeoutMs;
            return total;
        }

        public static bool IsTransientNetworkError(Exception ex) {
            for (var cur = ex; cur != null; cur = cur.InnerException) {
                if (cur is OperationCanceledException || cur is UnauthorizedAccessException ||
                    cur is InvalidOperationException || cur is InvalidDataException ||
                    cur is ArgumentException || cur is UnsupportedRead) {
                    return false;
                }
                if (cur is TimeoutException) return true;
                var se = cur as SocketException;
                if (se != null) {
                    switch (se.SocketErrorCode) {
                        case SocketError.TimedOut:
                        case SocketError.ConnectionReset:
                        case SocketError.ConnectionAborted:
                        case SocketError.NetworkReset:
                        case SocketError.Interrupted:
                        case SocketError.TryAgain:
                        case SocketError.HostUnreachable:
                        case SocketError.NetworkUnreachable:
                        case SocketError.Shutdown:
                        case SocketError.NotConnected:
                        case SocketError.WouldBlock:
                            return true;
                        default:
                            return false;
                    }
                }
                var we = cur as WebException;
                if (we != null) {
                    switch (we.Status) {
                        case WebExceptionStatus.Timeout:
                        case WebExceptionStatus.ConnectFailure:
                        case WebExceptionStatus.ReceiveFailure:
                        case WebExceptionStatus.SendFailure:
                        case WebExceptionStatus.ConnectionClosed:
                        case WebExceptionStatus.KeepAliveFailure:
                        case WebExceptionStatus.PipelineFailure:
                        case WebExceptionStatus.NameResolutionFailure:
                        case WebExceptionStatus.ProxyNameResolutionFailure:
                            return true;
                        default:
                            return false;
                    }
                }
            }
            return false;
        }

        public static string ClassifySignalMode(string gammaMode, bool? fallbackHdr = null) {
            string gm = (gammaMode ?? "").Trim();
            if (IsEq(gm, "HLG")) return "HLG";
            if (IsEq(gm, "ST.2084") || IsEq(gm, "ST2084") || IsEq(gm, "PQ")) return "HDR10";
            if (!string.IsNullOrEmpty(gm)) return "SDR";
            if (fallbackHdr.HasValue) return fallbackHdr.Value ? "HDR10" : "SDR";
            return "SDR";
        }

        public static string GammaKeyForSignal(SignalStandard sig) {
            if (sig == SignalStandard.Hlg) return "gamma.HLG";
            if (sig == SignalStandard.Hdr10) return "gamma.ST2084";
            return "gamma.BT1886";
        }

        public static void ValidateSignalForCalibration(string gammaMode, SignalStandard expected) {
            if (string.IsNullOrWhiteSpace(gammaMode))
                throw new InvalidOperationException("Curva TV non identificata o priva di slider supportato. AutoCal bloccata.");
            string sig = ClassifySignalMode(gammaMode);
            if (sig == "SDR" && !IsEq(gammaMode, "BT.1886"))
                throw new InvalidOperationException("Curva TV non identificata o priva di slider supportato. AutoCal bloccata.");
            string expStr = expected == SignalStandard.Hlg ? "HLG" : (expected == SignalStandard.Hdr10 ? "HDR10" : "SDR");
            if (!IsEq(sig, expStr)) {
                throw new InvalidOperationException("Incoerenza segnale: sessione impostata su " + expStr + " ma il TV riporta " + gammaMode.Trim() + " (" + sig + "). Calibrazione bloccata.");
            }
        }

        public static void ValidateSignalForCalibration(string gammaMode, bool setupHdr) {
            ValidateSignalForCalibration(gammaMode, setupHdr ? SignalStandard.Hdr10 : SignalStandard.Sdr);
        }

        static string SanitizePathSegment(string raw, string fallback) {
            string s = Regex.Replace((raw ?? "").Trim(), @"[^A-Za-z0-9._-]+", "_").Trim('_');
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        public static string BuildContextBackupFolder(string signalMode, string inputSource, string pictureMode, string archiveRoot = null) {
            string root = string.IsNullOrEmpty(archiveRoot) ? Report.Archive : archiveRoot;
            string sig = SanitizePathSegment(signalMode, "SDR");
            string inp = SanitizePathSegment(inputSource, "UnknownInput");
            string mode = SanitizePathSegment(pictureMode, "UnknownMode");
            return Local.Folder(Path.Combine(root, Path.Combine("tv-backups", Path.Combine(sig, Path.Combine(inp, mode)))));
        }

        public SamsungClient(string ip) {
            IPAddress host;
            if (!IPAddress.TryParse(ip, out host) || host.GetAddressBytes().Length != 4 || ip != host.ToString()) {
                throw new ArgumentException("Indicare l'IPv4 locale del TV");
            }
            var a = host.GetAddressBytes();
            if (!(a[0] == 10 || (a[0] == 192 && a[1] == 168) || (a[0] == 172 && a[1] >= 16 && a[1] <= 31))) {
                throw new ArgumentException("Solo indirizzi IPv4 privati (LAN)");
            }
            address = new Uri("https://" + ip + ":1516/");
        }

        // Constructor for unit testing with mock transport
        internal SamsungClient(Func<string, Fields, Fields> transport, string testToken, string testCertPin = "TEST_CERT_PIN") {
            customTransport = transport;
            grant = testToken;
            pin = testCertPin;
        }

        public void SetWriteUnlocked(bool unlocked) {
            using (Operation(CancellationToken.None)) SetWriteUnlockedCore(unlocked);
        }

        void SetWriteUnlockedCore(bool unlocked) {
            if (unlocked && !IsPaired) throw new InvalidOperationException("Associare il TV prima di sbloccare la scrittura.");
            WriteUnlocked = unlocked;
        }

        internal const string MenuHelp =
            "Sul TV acceso controlla Impostazioni → Generali → Rete → Impostazioni avanzate (o esperto).\n" +
            "Verifica Telecomando IP (IP Remote) e Accensione con dispositivo mobile, poi riprova.";

        public static string ConnectionError(Exception error) {
            if (error.Data.Contains("Recovery")) return error.Message + " · " + error.Data["Recovery"];
            var socket = error.GetBaseException() as SocketException;
            if (socket != null && socket.SocketErrorCode == SocketError.ConnectionRefused) {
                return "IP Remote (1516) ha rifiutato la connessione TCP.\n" + MenuHelp;
            }
            var web = error as WebException;
            if (error is TimeoutException || (socket != null && socket.SocketErrorCode == SocketError.TimedOut) ||
                (web != null && web.Status == WebExceptionStatus.Timeout)) {
                return "Tempo scaduto su IP Remote (1516). Verificare IP, rete locale ed eventuali popup sul TV.";
            }
            if (web != null && (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure)) {
                return "Connessione sicura TLS non stabilita. Verificare certificato e identità del TV.";
            }
            return error.GetBaseException().Message;
        }

        public static string ModelInfo(string text) {
            try {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 };
                var response = serializer.Deserialize<Fields>(text);
                object device, model, power;
                var fields = response != null && response.TryGetValue("device", out device) ? device as Fields : null;
                if (fields != null && fields.TryGetValue("modelName", out model) && model is string &&
                    Regex.IsMatch((string)model, @"\A[A-Za-z0-9._ -]{2,48}\z")) {
                    string state = fields.TryGetValue("PowerState", out power) ? Convert.ToString(power).ToLowerInvariant() : "";
                    return "Modello · " + model + (state == "on" ? " · acceso" : state == "off" ? " · spento" : "");
                }
            } catch (ArgumentException) { } catch (InvalidOperationException) { }
            return "Modello non riconosciuto nella risposta.";
        }

        string ReadModel(CancellationToken cancel) {
            var request = (HttpWebRequest)WebRequest.Create("http://" + address.Host + ":8001/api/v2/");
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Timeout = request.ReadWriteTimeout = 3500;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.BypassCache);
            using (cancel.Register(request.Abort)) {
                try {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = new StreamReader(response.GetResponseStream())) {
                        if (response.StatusCode != HttpStatusCode.OK) return "Modello non disponibile (HTTP " + (int)response.StatusCode + ").";
                        var buf = new char[65537];
                        int n = input.ReadBlock(buf, 0, buf.Length);
                        return n == buf.Length ? "Modello non disponibile." : ModelInfo(new string(buf, 0, n));
                    }
                } catch (WebException e) {
                    if (e.Response != null) e.Response.Dispose();
                    return "Modello non disponibile (8001).";
                } catch (IOException) {
                    return "Lettura modello interrotta (8001).";
                }
            }
        }

        public Dictionary<string, object> Verify(CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            string model = ReadModel(cancel);
            cancel.ThrowIfCancellationRequested();
            bool tcpOk = false;
            string detail;
            try {
                using (var client = new TcpClient()) {
                    var pending = client.BeginConnect(IPAddress.Parse(address.Host), address.Port, null, null);
                    using (var done = pending.AsyncWaitHandle) {
                        int outcome = WaitHandle.WaitAny(new[] { done, cancel.WaitHandle }, 3500);
                        cancel.ThrowIfCancellationRequested();
                        if (outcome == WaitHandle.WaitTimeout) throw new TimeoutException();
                        client.EndConnect(pending);
                    }
                }
                tcpOk = true;
                detail = "IP Remote (1516) accetta la connessione TCP. Pronto per l'associazione.";
            } catch (SocketException e) {
                detail = ConnectionError(e);
            } catch (TimeoutException e) {
                detail = ConnectionError(e);
            }
            return new Dictionary<string, object> {
                { "ip", address.Host },
                { "model", model },
                { "tcpOk", tcpOk },
                { "message", address.Host + " · " + model + "\n" + detail }
            };
        }

        // Hold one reentrant lock for the entire logical operation, including cleanup.
        // Synchronous scopes must be released by the same worker that acquired them.
        internal IDisposable Operation(CancellationToken token) {
            return new OperationScope(transportLock, token);
        }

        sealed class OperationScope : IDisposable {
            readonly object gate;
            public OperationScope(object gate, CancellationToken token) {
                this.gate = gate;
                do { token.ThrowIfCancellationRequested(); } while (!Monitor.TryEnter(gate, 40));
                if (token.IsCancellationRequested) {
                    Monitor.Exit(gate);
                    token.ThrowIfCancellationRequested();
                }
            }
            public void Dispose() { Monitor.Exit(gate); }
        }

        static string SafeJsonTypeName(object v) {
            if (v == null) return "null";
            if (v is string) return "string";
            if (v is int || v is long) return "integer";
            if (v is bool) return "bool";
            if (v is double || v is float || v is decimal) return "number";
            if (v is Fields) return "object";
            if (v is Array || v is System.Collections.IList) return "array";
            return v.GetType().Name;
        }

        // Accepts integer JSON values (int/long in Int32 range) OR canonical base-10 integer strings
        // (e.g. "1", "17", or "-32601" when allowNegative=true), restoring Samsung Q90T compatibility
        // without accepting non-canonical formats ("017", " 17 ", "+17", "17.0") or non-numeric types.
        static bool TryParseCanonicalRpcInt(object raw, bool allowNegative, out int parsed, out bool isNonCanonicalString) {
            parsed = 0;
            isNonCanonicalString = false;
            if (raw is int) {
                int iv = (int)raw;
                if (!allowNegative && iv < 0) return false;
                parsed = iv;
                return true;
            }
            if (raw is long) {
                long lv = (long)raw;
                if (lv < int.MinValue || lv > int.MaxValue) return false;
                if (!allowNegative && lv < 0) return false;
                parsed = (int)lv;
                return true;
            }
            var s = raw as string;
            if (s != null) {
                isNonCanonicalString = true;
                if (s.Length == 0 || s.Length > 11) return false;
                var styles = allowNegative ? NumberStyles.AllowLeadingSign : NumberStyles.None;
                int sv;
                if (!int.TryParse(s, styles, CultureInfo.InvariantCulture, out sv)) return false;
                if (!allowNegative && sv < 0) return false;
                if (!string.Equals(sv.ToString(CultureInfo.InvariantCulture), s, StringComparison.Ordinal)) return false;
                parsed = sv;
                isNonCanonicalString = false;
                return true;
            }
            return false;
        }

        internal static Fields ParseReply(string method, int id, string body) {
            string tag = method + " · RPC #" + id + " · ";
            Fields data;
            try {
                data = new JavaScriptSerializer { MaxJsonLength = 131072, RecursionLimit = 16 }.Deserialize<Fields>(body);
            } catch (Exception) { throw new IOException(tag + "JSON non valido"); }
            if (data == null)
                throw new IOException(tag + "risposta JSON vuota o non oggetto");

            // Never include AccessToken, result, error.message, or arbitrary raw TV strings in diagnostics.
            object verValue;
            if (!data.TryGetValue("jsonrpc", out verValue))
                throw new IOException(tag + "versione JSON-RPC mancante");
            var verStr = verValue as string;
            if (verStr == null)
                throw new IOException(tag + "versione JSON-RPC tipo incompatibile (" + SafeJsonTypeName(verValue) + ")");
            if (!string.Equals(verStr, "2.0", StringComparison.Ordinal))
                throw new IOException(tag + "versione JSON-RPC incompatibile (attesa 2.0)");

            object idValue;
            if (!data.TryGetValue("id", out idValue))
                throw new IOException(tag + "ID mancante");
            if (idValue == null)
                throw new IOException(tag + "ID nullo");
            int receivedId;
            bool badIdString;
            if (!TryParseCanonicalRpcInt(idValue, false, out receivedId, out badIdString)) {
                throw new IOException(tag + (badIdString
                    ? "ID tipo o formato incompatibile (string non numerico)"
                    : "ID tipo incompatibile (" + SafeJsonTypeName(idValue) + ")"));
            }
            if (receivedId != id) {
                throw new IOException(tag + "ID non corrispondente (atteso #" + id + ", ricevuto #" + receivedId + ", tipo " + SafeJsonTypeName(idValue) + ")");
            }

            if (data.ContainsKey("result") == data.ContainsKey("error"))
                throw new IOException(tag + "risultato ambiguo o mancante");
            object value;
            if (data.TryGetValue("error", out value)) {
                var err = value as Fields;
                object codeValue, message;
                int code;
                bool badCodeStr;
                if (err == null || !err.TryGetValue("code", out codeValue)
                    || !TryParseCanonicalRpcInt(codeValue, true, out code, out badCodeStr)
                    || !err.TryGetValue("message", out message) || !(message is string))
                    throw new IOException(tag + "errore malformato");
                // Never include message, data, params or the actual response in diagnostics.
                if (code == -32601) throw new UnsupportedRead(method + " #" + id, code);
                if (code == -32010) throw new UnauthorizedAccessException(tag + "autorizzazione TV rifiutata (-32010)");
                throw new IOException(tag + code + (code == -32700 ? " · errore parsing richiesta" :
                    code == -32602 ? " · parametri non validi" : " · errore TV, supporto non determinato"));
            }
            var result = data["result"] as Fields;
            if (result == null) throw new IOException(tag + "risultato non strutturato");
            return result;
        }

        Fields SendPacket(string method, Fields payload, CancellationToken cancel, Func<string, bool> confirmCert) {
            using (Operation(cancel)) {
                var id = (int)payload["id"];
                try {
                    var reply = SendPacketCore(method, payload, cancel, confirmCert);
                    cancel.ThrowIfCancellationRequested();
                    if (reply == null) throw new IOException(method + " · RPC #" + id + " · risposta assente");
                    return reply;
                } catch (WebException ex) {
                    cancel.ThrowIfCancellationRequested();
                    var response = ex.Response as HttpWebResponse;
                    string status = response == null ? ex.Status.ToString() : "HTTP " + (int)response.StatusCode;
                    if (response != null) response.Dispose();
                    throw new WebException(method + " · RPC #" + id + " · " + status, null, ex.Status, null);
                } catch (IOException) {
                    cancel.ThrowIfCancellationRequested();
                    throw;
                }
            }
        }

        public string StoredPinFingerprint {
            get { return address != null ? (TlsPinStore.GetPin(address.Host, PinStorePath) ?? "") : (pin ?? ""); }
        }

        // Explicit certificate rotation procedure: requires caller to confirm BOTH expected old and approved new fingerprints.
        // Never performs silent re-TOFU; invalidates any previous session grant and atomically updates persistent store + memory pin.
        public void RotatePinnedCertificate(string expectedOldFingerprint, string approvedNewFingerprint) {
            using (Operation(CancellationToken.None)) {
                if (address == null) throw new InvalidOperationException("Rotazione certificato non applicabile a trasporto mock.");
                string current = TlsPinStore.GetPin(address.Host, PinStorePath);
                if (string.IsNullOrEmpty(current) || !IsEq(current, expectedOldFingerprint)) {
                    throw new InvalidOperationException("Impronta TLS salvata cambiata prima della rotazione esplicita. Operazione annullata.");
                }
                if (IsEq(current, approvedNewFingerprint)) {
                    throw new ArgumentException("La nuova impronta TLS coincide con quella già registrata.");
                }
                TlsPinStore.SavePin(address.Host, approvedNewFingerprint, PinStorePath);
                pin = approvedNewFingerprint.Trim().ToUpperInvariant();
                grant = null;
                WriteUnlocked = false;
            }
        }

        // Core TLS pin verification state machine (shared between live ServerCertificateValidationCallback and unit tests).
        // Fail-closed rules:
        //   - Corrupt pin store -> explicit error (NEVER falls back to TOFU).
        //   - Known pin exists -> requires exact match and initializes in-memory `pin` on match (NO re-TOFU prompt);
        //                         mismatch -> hard fail with TlsCertificateMismatchException (NO automatic re-pin).
        //   - No pin exists yet -> TOFU allowed ONLY during explicit pairing with user confirmation, persisted atomically.
        internal bool ValidateServerCertificate(string rawCertHash, bool isPair, bool cancelRequested,
            Func<string, bool> confirmCert, out TlsCertificateMismatchException mismatch, out Exception storeError) {
            mismatch = null;
            storeError = null;
            if (string.IsNullOrWhiteSpace(rawCertHash) || cancelRequested) return false;
            string observed = rawCertHash.Trim().ToUpperInvariant();
            string host = address != null ? address.Host : "mock";

            string storedPin = null;
            if (address != null) {
                try {
                    storedPin = TlsPinStore.GetPin(address.Host, PinStorePath);
                } catch (Exception ex) {
                    storeError = ex;
                    return false;
                }
            }

            // Detect unexpected divergence between in-memory pin and persistent store
            if (!string.IsNullOrEmpty(pin) && !string.IsNullOrEmpty(storedPin) && !IsEq(pin, storedPin)) {
                mismatch = new TlsCertificateMismatchException(host, storedPin, observed);
                return false;
            }

            string expectedPin = !string.IsNullOrEmpty(pin) ? pin : storedPin;
            if (!string.IsNullOrEmpty(expectedPin)) {
                if (!IsEq(observed, expectedPin)) {
                    mismatch = new TlsCertificateMismatchException(host, expectedPin, observed);
                    return false;
                }
                // Correctly initialize in-memory pin when verified against persistent storage!
                pin = expectedPin.ToUpperInvariant();
                return true;
            }

            // First-time TOFU: strictly allowed ONLY during pairing with explicit operator confirmation
            if (!isPair || confirmCert == null) return false;
            if (!confirmCert(observed)) return false;

            if (address != null) {
                try {
                    TlsPinStore.SavePin(address.Host, observed, PinStorePath);
                } catch (Exception ex) {
                    storeError = ex;
                    return false;
                }
            }
            pin = observed;
            return true;
        }

        Fields SendPacketCore(string method, Fields payload, CancellationToken cancel, Func<string, bool> confirmCert) {
            if (customTransport != null) {
                return customTransport(method, payload);
            }
            bool pair = method == "createAccessToken";
            byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(payload));
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.Method = "POST";
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Proxy = null;
            request.ServicePoint.Expect100Continue = false;
            request.Timeout = request.ReadWriteTimeout = pair ? PairOperationTimeoutMs : PerOperationTimeoutMs;
            request.Accept = request.ContentType = "application/json";
            request.ContentLength = bytes.Length;
            TlsCertificateMismatchException certMismatch = null;
            Exception pinStoreError = null;
            request.ServerCertificateValidationCallback = (sender, cert, chain, errors) => {
                if (cert == null) return false;
                string hash = Local.Hash(cert.GetRawCertData());
                return ValidateServerCertificate(hash, pair, cancel.IsCancellationRequested, confirmCert, out certMismatch, out pinStoreError);
            };

            cancel.ThrowIfCancellationRequested();
            int expectedId = Convert.ToInt32(payload["id"], CultureInfo.InvariantCulture);
            try {
                using (cancel.Register(request.Abort)) {
                    using (var output = request.GetRequestStream()) output.Write(bytes, 0, bytes.Length);
                    using (var response = request.GetResponse())
                    using (var input = new StreamReader(response.GetResponseStream())) {
                        var buf = new char[131073];
                        int n = input.ReadBlock(buf, 0, buf.Length);
                        if (n == buf.Length) throw new IOException("Risposta TV eccessiva");
                        return ParseReply(method, expectedId, new string(buf, 0, n));
                    }
                }
            } catch (WebException) {
                if (pinStoreError != null) {
                    throw new InvalidDataException("Archivio pin TLS corrotto o non accessibile: " + pinStoreError.Message, pinStoreError);
                }
                if (certMismatch != null) {
                    throw certMismatch;
                }
                throw;
            }
        }

        // Direct TLS pairing flow identical to 0.1.3: verifies certificate SHA-256 right inside the
        // createAccessToken HTTPS 1516 handshake (no fragile separate pre-probe request).
        public void Pair(Func<string, bool> confirmCert, CancellationToken cancel) {
            using (Operation(cancel)) PairCore(confirmCert, cancel);
        }

        void PairCore(Func<string, bool> confirmCert, CancellationToken cancel) {
            int id = Interlocked.Increment(ref serial);
            var packet = SamsungProtocol.ReadPacket("createAccessToken", id, null);
            var r = SendPacket("createAccessToken", packet, cancel, confirmCert);
            object v;
            if (!r.TryGetValue("AccessToken", out v) || !(v is string) || string.IsNullOrWhiteSpace((string)v)) {
                throw new IOException("Associazione non autorizzata sul TV.");
            }
            grant = (string)v;
        }

        public Fields ReadMethod(string method, CancellationToken cancel) {
            using (Operation(cancel)) return ReadMethodCore(method, cancel);
        }

        Fields ReadMethodCore(string method, CancellationToken cancel) {
            int id = Interlocked.Increment(ref serial);
            var packet = SamsungProtocol.ReadPacket(method, id, grant);
            return SendPacket(method, packet, cancel, null);
        }

        static object FindKey(Fields fields, string key) {
            if (fields == null) return null;
            object v;
            if (fields.TryGetValue(key, out v)) return v;
            var item = fields.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            return item.Value;
        }

        static Fields Unpack(object raw) {
            if (raw is Fields) return (Fields)raw;
            string s = raw as string;
            if (s == null || s.Length > 4096 || !s.TrimStart().StartsWith("{")) return null;
            try {
                return new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 6 }.Deserialize<Fields>(s);
            } catch {
                return null;
            }
        }

        string ExtractValue(Fields fields, string key) {
            object raw = FindKey(fields, key);
            int dot = key.IndexOf('.');
            if (raw == null && dot > 0) {
                var nested = Unpack(FindKey(fields, key.Substring(0, dot)));
                if (nested != null) raw = FindKey(nested, key.Substring(dot + 1));
            }
            if (!(raw is string || raw is ValueType)) return null;
            string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(s) || s.Length > 96 || s.Any(char.IsControl) ||
                (!string.IsNullOrEmpty(grant) && s.IndexOf(grant, StringComparison.OrdinalIgnoreCase) >= 0) ||
                Regex.IsMatch(s, @"[{}\[\]]|token|password|secret|credential|serial|auth|grant|bearer|accesskey", RegexOptions.IgnoreCase)) {
                return null;
            }
            return s;
        }

        public string ReadSingleValue(string key, CancellationToken cancel) {
            var spec = SamsungProtocol.FindSpec(key);
            if (spec == null) throw new ArgumentException("Controllo sconosciuto: " + key);
            var res = ReadMethod(spec.Method, cancel);
            if (spec.Method == "WB2PointControl") {
                var nested = Unpack(FindKey(res, "WB2Point"));
                return ExtractValue(nested ?? res, spec.Key);
            }
            return ExtractValue(res, spec.Key);
        }

        public Dictionary<string, string> ReadWb2Point(CancellationToken cancel) {
            var wb = ReadMethod("WB2PointControl", cancel);
            var nested = Unpack(FindKey(wb, "WB2Point"));
            var src = nested ?? wb;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string k in new[] { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" }) {
                string v = ExtractValue(src, k);
                if (v != null) result[k] = v;
            }
            return result;
        }

        public string ReadActiveContext(CancellationToken cancel) {
            using (Operation(cancel)) return ReadActiveContextCore(cancel);
        }

        string ReadActiveContextCore(CancellationToken cancel) {
            var states = ReadMethod("getTVStates", cancel);
            string inp = ExtractValue(states, "inputSource") ?? "?";
            string mode = ExtractValue(states, "pictureMode") ?? "?";
            string gamma = "";
            try {
                gamma = ExtractValue(ReadMethod("gammaModeControl", cancel), "gammaMode") ?? "";
            } catch (UnsupportedRead) { }
            return inp + "|" + mode + "|" + gamma;
        }

        string ExtractIdentityValue(Fields fields, params string[] candidateKeys) {
            if (fields == null || candidateKeys == null) return "";
            foreach (string key in candidateKeys) {
                object raw = FindKey(fields, key);
                if (raw == null) continue;
                if (!(raw is string || raw is ValueType)) continue;
                string s = Convert.ToString(raw, CultureInfo.InvariantCulture).Trim();
                if (string.IsNullOrWhiteSpace(s) || s.Length > 96 || s.Any(char.IsControl)) continue;
                if (!string.IsNullOrEmpty(grant) && s.IndexOf(grant, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (Regex.IsMatch(s, @"[{}\[\]]|token|password|secret|credential|auth|grant|bearer", RegexOptions.IgnoreCase)) continue;
                return s;
            }
            return "";
        }

        void ApplyHttp8001Fallback(TvDeviceIdentity id, string body) {
            if (string.IsNullOrWhiteSpace(body)) return;
            var root = json.Deserialize<Fields>(body);
            object devObj;
            var dev = root != null && root.TryGetValue("device", out devObj) ? devObj as Fields : null;
            if (dev == null) return;
            if (string.IsNullOrEmpty(id.DeviceId)) {
                string v = ExtractIdentityValue(dev, "id", "duid", "udn");
                if (!string.IsNullOrEmpty(v)) { id.DeviceId = v; id.DeviceIdSource = IdentitySource.Http8001; }
            }
            if (string.IsNullOrEmpty(id.DeviceModel)) {
                string v = ExtractIdentityValue(dev, "modelName", "model");
                if (!string.IsNullOrEmpty(v)) { id.DeviceModel = v; id.ModelSource = IdentitySource.Http8001; }
            }
            if (string.IsNullOrEmpty(id.FirmwareVersion)) {
                string v = ExtractIdentityValue(dev, "OS", "version", "firmwareVersion");
                if (!string.IsNullOrEmpty(v)) { id.FirmwareVersion = v; id.FirmwareSource = IdentitySource.Http8001; }
            }
        }

        public TvDeviceIdentity ReadDeviceIdentity(CancellationToken cancel) {
            var id = new TvDeviceIdentity { CertFingerprint = pin ?? "" };
            if (IsPaired) {
                try {
                    var info = ReadMethod("getDeviceInformation", cancel);
                    string devId = ExtractIdentityValue(info, "deviceId", "DUID", "duid", "id", "udn", "deviceID");
                    if (!string.IsNullOrEmpty(devId)) { id.DeviceId = devId; id.DeviceIdSource = IdentitySource.Tls; }
                    string model = ExtractIdentityValue(info, "modelName", "ModelName", "model", "Model");
                    if (!string.IsNullOrEmpty(model)) { id.DeviceModel = model; id.ModelSource = IdentitySource.Tls; }
                    string fw = ExtractIdentityValue(info, "firmwareVersion", "FirmwareVersion", "swVersion", "version", "Version", "OS", "os");
                    if (!string.IsNullOrEmpty(fw)) { id.FirmwareVersion = fw; id.FirmwareSource = IdentitySource.Tls; }
                } catch (UnsupportedRead) {
                } catch (Exception ex) {
                    if (IsTransientNetworkError(ex) || ex is OperationCanceledException || ex is UnauthorizedAccessException) throw;
                }
            }
            bool missingAny = string.IsNullOrEmpty(id.DeviceId) || string.IsNullOrEmpty(id.DeviceModel) || string.IsNullOrEmpty(id.FirmwareVersion);
            if (missingAny && CustomHttp8001Provider != null) {
                try { ApplyHttp8001Fallback(id, CustomHttp8001Provider(cancel)); } catch { }
            } else if (missingAny && customTransport == null && address != null) {
                try {
                    var request = (HttpWebRequest)WebRequest.Create("http://" + address.Host + ":8001/api/v2/");
                    request.Proxy = null;
                    request.AllowAutoRedirect = false;
                    request.KeepAlive = false;
                    request.Timeout = request.ReadWriteTimeout = 2500;
                    using (cancel.Register(request.Abort))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = new StreamReader(response.GetResponseStream())) {
                        if (response.StatusCode == HttpStatusCode.OK) {
                            var buf = new char[65537];
                            int n = input.ReadBlock(buf, 0, buf.Length);
                            if (n > 0 && n < buf.Length) {
                                ApplyHttp8001Fallback(id, new string(buf, 0, n));
                            }
                        }
                    }
                } catch { }
            }
            return id;
        }

        // Safe idempotent write for rollback/restore: ALWAYS re-reads the live TV value before writing/retrying
        // so a write that succeeded right before a network drop is NEVER sent twice, and ONLY retries verified transient network errors.
        internal string WriteVerifiedIdempotentWithRetry(string key, object targetValue, string expectedContext, CancellationToken cancel, Action<string> log, out bool wrote, string selector = null) {
            using (Operation(cancel)) return WriteVerifiedIdempotentWithRetryCore(key, targetValue, expectedContext, cancel, log, out wrote, selector);
        }

        string WriteVerifiedIdempotentWithRetryCore(string key, object targetValue, string expectedContext, CancellationToken cancel, Action<string> log, out bool wrote, string selector = null) {
            wrote = false;
            string expectedStr = Convert.ToString(targetValue, CultureInfo.InvariantCulture);
            int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++) {
                cancel.ThrowIfCancellationRequested();
                try {
                    if (!IsEq(ReadActiveContext(cancel), expectedContext))
                        throw new IOException("Contesto cambiato prima della rilettura.");
                    RequireActiveGrid(key, cancel);
                    if (selector != null) CheckSelector(key, selector, cancel);
                    string live = ReadSingleValue(key, cancel);
                    if (IsEq(live, expectedStr)) {
                        return live;
                    }
                    WriteVerified(key, targetValue, expectedContext, cancel, selector);
                    wrote = true;
                    return expectedStr;
                } catch (Exception ex) {
                    if (!IsTransientNetworkError(ex) || attempt >= maxAttempts || cancel.IsCancellationRequested) {
                        throw;
                    }
                    if (log != null) {
                        log("Rete transitoria su " + key + " (tentativo " + attempt + "/" + maxAttempts + "): " + ex.GetBaseException().Message + " — rilettura e nuovo tentativo…");
                    }
                    int delayMs = customTransport != null ? 10 : (250 * attempt);
                    if (cancel.WaitHandle.WaitOne(delayMs)) cancel.ThrowIfCancellationRequested();
                }
            }
            throw new IOException("Impossibile completare il ripristino su " + key);
        }

        void CheckSelector(string key, string axis, CancellationToken token) {
            if (key.StartsWith("WB20P.", StringComparison.Ordinal)) {
                RequireActiveGrid(key, token);
                if (!IsEq(ReadSingleValue("WB20P.Interval", token), axis))
                    throw new IOException("Intervallo WB20 cambiato.");
            } else CheckDdcAxis(axis, token);
        }

        void CheckDdcAxis(string axis, CancellationToken token) {
            RequireActiveGrid("colorSpace.Color", token);
            if (!IsEq(ReadSingleValue("colorSpace.Color", token), axis))
                throw new IOException("Asse CMS cambiato. Rileggere i controlli TV.");
        }

        // Axis changes never implicitly enable Custom or write RGB values.
        internal void Ddc(string context, string axis, string key, int value, int expected, CancellationToken token) {
            using (Operation(token)) DdcCore(context, axis, key, value, expected, token);
        }

        void DdcCore(string context, string axis, string key, int value, int expected, CancellationToken token) {
            var snap = LastSnapshot;
            if (!WriteUnlocked || snap == null || !snap.ContextVerified || string.IsNullOrEmpty(context) ||
                !IsEq(snap.Context, context) || !IsEq(ReadActiveContext(token), context))
                throw new IOException("DDC bloccato. Verificare sblocco e contesto TV.");
            if (axis == null) {
                if (key == null || key.StartsWith("colorSpace") || key.StartsWith("WB20"))
                    throw new InvalidOperationException("Controllo DDC non ammesso.");
                try { WriteVerified(key, value, context, token, null, expected); }
                catch { snap.Values.Remove(key); throw; }
                return;
            }
            if (!SamsungProtocol.FindSpec("colorSpace.Color").AllowedValues.Contains(axis))
                throw new ArgumentException("Asse CMS sconosciuto.");
            string[] keys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
            try {
                if (key == null) {
                    SelectGridCursor("colorSpace.Color", axis, context, token);
                } else {
                    if (!keys.Contains(key)) throw new ArgumentException("Canale CMS sconosciuto.");
                    CheckDdcAxis(axis, token);
                    WriteVerified(key, value, context, token, axis, expected);
                }
                CheckDdcAxis(axis, token);
                var rgb = new int[3];
                for (int i = 0; i < 3; i++) {
                    if (!int.TryParse(ReadSingleValue(keys[i], token), out rgb[i]) || rgb[i] < 0 || rgb[i] > 100)
                        throw new IOException("Lettura CMS assente o fuori scala. Rileggere il TV.");
                }
                CheckDdcAxis(axis, token);
                if (!IsEq(ReadActiveContext(token), context)) throw new IOException("Contesto TV cambiato.");
                snap.Values["colorSpace.Color"] = axis;
                snap.CmsGrid[axis] = rgb;
                for (int i = 0; i < 3; i++) snap.Values[keys[i]] = rgb[i].ToString(CultureInfo.InvariantCulture);
            } catch {
                snap.Values.Remove("colorSpace.Color");
                foreach (var k in keys) snap.Values.Remove(k);
                snap.CmsGrid.Remove(axis);
                throw;
            }
        }

        // Write a single verified control with context check and readback confirmation!
        public Dictionary<string, object> WriteVerified(string key, object newValue, string expectedContext, CancellationToken cancel,
            string expectedAxis = null, int? expectedBefore = null) {
            using (Operation(cancel)) return WriteVerifiedCore(key, newValue, expectedContext, cancel, expectedAxis, expectedBefore);
        }

        Dictionary<string, object> WriteVerifiedCore(string key, object newValue, string expectedContext, CancellationToken cancel,
            string expectedAxis = null, int? expectedBefore = null) {
            if (!CanWriteKey(key)) {
                throw new InvalidOperationException(gridInspectionDepth > 0
                    ? ("Ispezione griglie: scrittura bloccata sul controllo immagine '" + key + "' (consentiti solo i 4 selettori/toggle WB20 e CMS).")
                    : "Modalità scrittura TV bloccata. Sbloccare esplicitamente prima di modificare il TV.");
            }
            var spec = SamsungProtocol.FindSpec(key);
            if (spec == null || !spec.Writable) {
                throw new InvalidOperationException("Controllo non scrivibile: " + key);
            }
            if (string.IsNullOrWhiteSpace(expectedContext) || expectedContext.Split('|').Length != 3 ||
                expectedContext.Split('|').Any(part => string.IsNullOrWhiteSpace(part) || part == "?"))
                throw new IOException("Contesto incompleto. Scrittura bloccata.");
            if (!string.IsNullOrEmpty(expectedContext)) {
                string liveCtx = ReadActiveContext(cancel);
                if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato (" + expectedContext + " → " + liveCtx + "). Scrittura bloccata per sicurezza.");
                }
            }

            RequireActiveGrid(spec.Key, cancel);
            string before = null;
            before = ReadSingleValue(spec.Key, cancel);
            if (string.IsNullOrWhiteSpace(before)) throw new IOException("Valore iniziale assente per " + spec.Key);

            if (expectedBefore.HasValue && !IsEq(before, expectedBefore.Value.ToString(CultureInfo.InvariantCulture)))
                throw new IOException("Valore TV cambiato (" + key + "). Rileggere il TV prima di riprovare.");
            var paramDict = new Fields();
            if (spec.Method == "WB2PointControl") {
                // Read all 6 channels first so partial updates preserve sibling WB2 channels if firmware expects full object
                var currentWb = ReadWb2Point(cancel);
                foreach (var kv in currentWb) {
                    int iv;
                    if (int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) {
                        paramDict[kv.Key] = iv;
                    }
                }
                if (paramDict.Count != 6) throw new IOException("WB2 incompleto. Scrittura annullata.");
                if (expectedBefore.HasValue && (int)paramDict[spec.Key] != expectedBefore.Value)
                    throw new IOException("Valore WB2 cambiato. Rileggere il TV.");
                paramDict[spec.Key] = Convert.ToInt32(newValue, CultureInfo.InvariantCulture);
            } else {
                paramDict[spec.Key] = newValue;
            }

            int id = Interlocked.Increment(ref serial);
            var packet = SamsungProtocol.WritePacket(spec.Method, id, grant, paramDict);
            if (!string.IsNullOrEmpty(expectedContext) && !IsEq(ReadActiveContext(cancel), expectedContext))
                throw new IOException("Contesto TV cambiato prima della scrittura DDC.");
            if (expectedAxis != null) CheckSelector(key, expectedAxis, cancel);
            SendPacket(spec.Method, packet, cancel, null);

            // Mandatory readback verification
            string confirmed = ReadSingleValue(spec.Key, cancel);
            string expectedStr = Convert.ToString(newValue, CultureInfo.InvariantCulture);
            if (!string.Equals(confirmed, expectedStr, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Verifica rilettura fallita per " + spec.Key + ".");
            }
            if (expectedAxis != null) CheckSelector(key, expectedAxis, cancel);
            if (!string.IsNullOrEmpty(expectedContext) && !IsEq(ReadActiveContext(cancel), expectedContext))
                throw new IOException("Contesto cambiato dopo la scrittura.");
            if (LastSnapshot != null) LastSnapshot.Values[spec.Key] = confirmed;

            return new Dictionary<string, object> {
                { "key", spec.Key },
                { "before", before },
                { "after", confirmed },
                { "verified", true }
            };
        }

        // Batch-verified WB20 node write: verifies context + WB20PointMode == On once at entry,
        // switches WB20P.Interval only when needed (with mandatory readback), writes only changed
        // channels with pre-read + expectedBefore check + mandatory readback, and re-verifies
        // WB20PointMode + WB20P.Interval + active context once at exit (~4x fewer RPCs per node).
        public int WriteWb20NodeVerified(string interval, int? targetR, int? targetG, int? targetB,
            int?[] expectedBefore, string expectedContext, CancellationToken cancel) {
            using (Operation(cancel)) return WriteWb20NodeVerifiedCore(interval, targetR, targetG, targetB, expectedBefore, expectedContext, cancel);
        }

        int WriteWb20NodeVerifiedCore(string interval, int? targetR, int? targetG, int? targetB,
            int?[] expectedBefore, string expectedContext, CancellationToken cancel) {
            if (!WriteUnlocked) {
                throw new InvalidOperationException("Modalità scrittura TV bloccata. Sbloccare esplicitamente prima di modificare il TV.");
            }
            if (string.IsNullOrWhiteSpace(expectedContext) || expectedContext.Split('|').Length != 3 ||
                expectedContext.Split('|').Any(part => string.IsNullOrWhiteSpace(part) || part == "?")) {
                throw new IOException("Contesto incompleto. Scrittura bloccata.");
            }
            var intSpec = SamsungProtocol.FindSpec("WB20P.Interval");
            if (string.IsNullOrWhiteSpace(interval) || intSpec == null ||
                !intSpec.AllowedValues.Any(v => IsEq(v, interval))) {
                throw new ArgumentException("Intervallo WB20 non valido: " + (interval ?? "null"));
            }
            int?[] targets = { targetR, targetG, targetB };
            string[] chKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };
            var chSpecs = new ControlSpec[3];
            bool anyTarget = false;
            for (int ch = 0; ch < 3; ch++) {
                if (!targets[ch].HasValue) continue;
                anyTarget = true;
                var spec = SamsungProtocol.FindSpec(chKeys[ch]);
                if (spec == null || !spec.Writable || !CanWriteKey(spec.Key)) {
                    throw new InvalidOperationException("Controllo non scrivibile: " + chKeys[ch]);
                }
                int tvVal = targets[ch].Value;
                if (tvVal < spec.Min || tvVal > spec.Max) {
                    throw new ArgumentOutOfRangeException(chKeys[ch], "Valore fuori limiti [" + spec.Min + ".." + spec.Max + "]: " + tvVal);
                }
                chSpecs[ch] = spec;
            }
            if (!anyTarget) return 0;

            cancel.ThrowIfCancellationRequested();
            // 1) Entry check: active context + WB20PointMode == On (1x per node)
            string liveCtx = ReadActiveContext(cancel);
            if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV cambiato (" + expectedContext + " → " + liveCtx + "). Scrittura bloccata per sicurezza.");
            }
            if (!IsEq(ReadSingleValue("WB20PointMode", cancel), "On")) {
                throw new IOException("Selettore WB20 bloccato. Modalità 20 punti non attiva.");
            }

            // 2) Select WB20P.Interval ONLY if different from active interval, with mandatory readback
            string liveInt = ReadSingleValue("WB20P.Interval", cancel);
            if (!IsEq(liveInt, interval)) {
                int intId = Interlocked.Increment(ref serial);
                var intPacket = SamsungProtocol.WritePacket("WB20P.IntervalControl", intId, grant, new Fields { { "WB20P.Interval", interval } });
                SendPacket("WB20P.IntervalControl", intPacket, cancel, null);
                string confirmedInt = ReadSingleValue("WB20P.Interval", cancel);
                if (!IsEq(confirmedInt, interval)) {
                    throw new IOException("Verifica rilettura fallita per WB20P.Interval.");
                }
                if (LastSnapshot != null) LastSnapshot.Values["WB20P.Interval"] = confirmedInt;
            }

            // 3) Per-changed-channel pre-read + expected check + write + mandatory readback
            int wroteCount = 0;
            for (int ch = 0; ch < 3; ch++) {
                if (!targets[ch].HasValue) continue;
                cancel.ThrowIfCancellationRequested();
                var spec = chSpecs[ch];
                string before = ReadSingleValue(spec.Key, cancel);
                if (string.IsNullOrWhiteSpace(before)) {
                    throw new IOException("Valore iniziale assente per " + spec.Key);
                }
                if (expectedBefore != null && ch < expectedBefore.Length && expectedBefore[ch].HasValue &&
                    !IsEq(before, expectedBefore[ch].Value.ToString(CultureInfo.InvariantCulture))) {
                    throw new IOException("Valore TV cambiato (" + spec.Key + "). Rileggere il TV prima di riprovare.");
                }
                string expectedStr = targets[ch].Value.ToString(CultureInfo.InvariantCulture);
                if (!IsEq(before, expectedStr)) {
                    int id = Interlocked.Increment(ref serial);
                    var packet = SamsungProtocol.WritePacket(spec.Method, id, grant, new Fields { { spec.Key, targets[ch].Value } });
                    SendPacket(spec.Method, packet, cancel, null);
                    string confirmed = ReadSingleValue(spec.Key, cancel);
                    if (!IsEq(confirmed, expectedStr)) {
                        throw new IOException("Verifica rilettura fallita per " + spec.Key + ".");
                    }
                    wroteCount++;
                    if (LastSnapshot != null) LastSnapshot.Values[spec.Key] = confirmed;
                } else if (LastSnapshot != null) {
                    LastSnapshot.Values[spec.Key] = before;
                }
            }

            // 4) Exit check: WB20PointMode == On + WB20P.Interval == interval + active context (1x per node)
            if (!IsEq(ReadSingleValue("WB20PointMode", cancel), "On")) {
                throw new IOException("Modalità WB20 cambiata durante la scrittura del nodo " + interval + ".");
            }
            if (!IsEq(ReadSingleValue("WB20P.Interval", cancel), interval)) {
                throw new IOException("Intervallo WB20 cambiato durante la scrittura del nodo " + interval + ".");
            }
            if (!IsEq(ReadActiveContext(cancel), expectedContext)) {
                throw new IOException("Contesto cambiato dopo la scrittura del nodo WB20 " + interval + ".");
            }
            return wroteCount;
        }

        // Idempotent transient-network-retry wrapper for WB20 node rollback:
        // always re-reads live channel values before writing so an already-applied write is never resent.
        internal void WriteWb20NodeIdempotentWithRetry(string interval, int? targetR, int? targetG, int? targetB,
            string expectedContext, CancellationToken cancel, Action<string> log, out int wroteCount) {
            using (Operation(cancel)) WriteWb20NodeIdempotentWithRetryCore(interval, targetR, targetG, targetB, expectedContext, cancel, log, out wroteCount);
        }

        void WriteWb20NodeIdempotentWithRetryCore(string interval, int? targetR, int? targetG, int? targetB,
            string expectedContext, CancellationToken cancel, Action<string> log, out int wroteCount) {
            wroteCount = 0;
            int?[] desired = { targetR, targetG, targetB };
            string[] chKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };
            int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++) {
                cancel.ThrowIfCancellationRequested();
                try {
                    if (!IsEq(ReadActiveContext(cancel), expectedContext)) {
                        throw new IOException("Contesto cambiato prima del ripristino nodo WB20 " + interval + ".");
                    }
                    if (!IsEq(ReadSingleValue("WB20PointMode", cancel), "On")) {
                        WriteVerified("WB20PointMode", "On", expectedContext, cancel);
                    }
                    if (!IsEq(ReadSingleValue("WB20P.Interval", cancel), interval)) {
                        SelectWb20IntervalFast(interval, expectedContext, cancel);
                    }
                    var diffTargets = new int?[3];
                    var liveBefore = new int?[3];
                    bool anyDiff = false;
                    for (int ch = 0; ch < 3; ch++) {
                        if (!desired[ch].HasValue) continue;
                        string liveStr = ReadSingleValue(chKeys[ch], cancel);
                        int liveIv;
                        if (!int.TryParse(liveStr ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out liveIv)) {
                            throw new IOException("Lettura WB20 non valida per " + chKeys[ch] + " su " + interval + ".");
                        }
                        if (liveIv != desired[ch].Value) {
                            diffTargets[ch] = desired[ch].Value;
                            liveBefore[ch] = liveIv;
                            anyDiff = true;
                        }
                    }
                    if (!anyDiff) return;
                    wroteCount += WriteWb20NodeVerifiedCore(interval, diffTargets[0], diffTargets[1], diffTargets[2], liveBefore, expectedContext, cancel);
                    return;
                } catch (Exception ex) {
                    if (!IsTransientNetworkError(ex) || attempt >= maxAttempts || cancel.IsCancellationRequested) {
                        throw;
                    }
                    if (log != null) {
                        log("Rete transitoria su WB20 " + interval + " (tentativo " + attempt + "/" + maxAttempts + "): " + ex.GetBaseException().Message + " — rilettura e nuovo tentativo…");
                    }
                    int delayMs = customTransport != null ? 10 : (250 * attempt);
                    if (cancel.WaitHandle.WaitOne(delayMs)) cancel.ThrowIfCancellationRequested();
                }
            }
            throw new IOException("Impossibile completare il ripristino sul nodo WB20 " + interval);
        }

        // Fast verified interval selection assuming WB20PointMode == On: skips write if already at interval.
        internal void SelectWb20IntervalFast(string interval, string expectedContext, CancellationToken cancel) {
            if (!CanWriteKey("WB20P.Interval")) {
                throw new InvalidOperationException("Scrittura selettore WB20P.Interval bloccata.");
            }
            var intSpec = SamsungProtocol.FindSpec("WB20P.Interval");
            if (string.IsNullOrWhiteSpace(interval) || intSpec == null || !intSpec.AllowedValues.Any(v => IsEq(v, interval))) {
                throw new ArgumentException("Intervallo WB20 non valido: " + (interval ?? "null"));
            }
            if (!IsEq(ReadSingleValue("WB20P.Interval", cancel), interval)) {
                int intId = Interlocked.Increment(ref serial);
                var intPacket = SamsungProtocol.WritePacket("WB20P.IntervalControl", intId, grant, new Fields { { "WB20P.Interval", interval } });
                SendPacket("WB20P.IntervalControl", intPacket, cancel, null);
                string confirmed = ReadSingleValue("WB20P.Interval", cancel);
                if (!IsEq(confirmed, interval)) {
                    throw new IOException("Verifica rilettura fallita per WB20P.Interval.");
                }
                if (LastSnapshot != null) LastSnapshot.Values["WB20P.Interval"] = confirmed;
            }
        }

        // Atomic 6-channel verified WB2 write: sends all 6 channels in a single WB2PointControl RPC
        // with pre-read expected check, mandatory full 6-channel readback, and entry/exit context verification.
        public int WriteWb2BatchVerified(int?[] targets6, int?[] expectedBefore6, string expectedContext, CancellationToken cancel) {
            using (Operation(cancel)) return WriteWb2BatchVerifiedCore(targets6, expectedBefore6, expectedContext, cancel);
        }

        int WriteWb2BatchVerifiedCore(int?[] targets6, int?[] expectedBefore6, string expectedContext, CancellationToken cancel) {
            if (!WriteUnlocked) {
                throw new InvalidOperationException("Modalità scrittura TV bloccata. Sbloccare esplicitamente prima di modificare il TV.");
            }
            if (targets6 == null || targets6.Length != 6) {
                throw new ArgumentException("Attesi 6 canali WB2.");
            }
            if (string.IsNullOrWhiteSpace(expectedContext) || expectedContext.Split('|').Length != 3 ||
                expectedContext.Split('|').Any(part => string.IsNullOrWhiteSpace(part) || part == "?")) {
                throw new IOException("Contesto incompleto. Scrittura bloccata.");
            }
            string[] wb2Keys = { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" };
            bool anyTarget = false;
            for (int k = 0; k < 6; k++) {
                if (!targets6[k].HasValue) continue;
                anyTarget = true;
                var spec = SamsungProtocol.FindSpec(wb2Keys[k]);
                if (spec == null || !spec.Writable || !CanWriteKey(spec.Key)) {
                    throw new InvalidOperationException("Controllo non scrivibile: " + wb2Keys[k]);
                }
                if (targets6[k].Value < spec.Min || targets6[k].Value > spec.Max) {
                    throw new ArgumentOutOfRangeException(wb2Keys[k], "Valore WB2 fuori limiti.");
                }
            }
            if (!anyTarget) return 0;

            cancel.ThrowIfCancellationRequested();
            string liveCtx = ReadActiveContext(cancel);
            if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV cambiato (" + expectedContext + " → " + liveCtx + "). Scrittura bloccata per sicurezza.");
            }

            var currentWb = ReadWb2Point(cancel);
            var paramDict = new Fields();
            var expectedAfter = new int[6];
            int changedCount = 0;
            for (int k = 0; k < 6; k++) {
                string raw;
                int iv;
                if (!currentWb.TryGetValue(wb2Keys[k], out raw) ||
                    !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) {
                    throw new IOException("WB2 incompleto. Scrittura annullata.");
                }
                if (targets6[k].HasValue) {
                    if (expectedBefore6 != null && k < expectedBefore6.Length && expectedBefore6[k].HasValue && iv != expectedBefore6[k].Value) {
                        throw new IOException("Valore WB2 cambiato (" + wb2Keys[k] + "). Rileggere il TV.");
                    }
                    if (iv != targets6[k].Value) changedCount++;
                    iv = targets6[k].Value;
                }
                paramDict[wb2Keys[k]] = iv;
                expectedAfter[k] = iv;
            }
            if (changedCount == 0) return 0;

            int id = Interlocked.Increment(ref serial);
            var packet = SamsungProtocol.WritePacket("WB2PointControl", id, grant, paramDict);
            SendPacket("WB2PointControl", packet, cancel, null);

            var confirmedWb = ReadWb2Point(cancel);
            for (int k = 0; k < 6; k++) {
                string raw;
                if (!confirmedWb.TryGetValue(wb2Keys[k], out raw) ||
                    !IsEq(raw, expectedAfter[k].ToString(CultureInfo.InvariantCulture))) {
                    throw new IOException("Verifica rilettura fallita per " + wb2Keys[k] + ".");
                }
                if (LastSnapshot != null) LastSnapshot.Values[wb2Keys[k]] = raw;
            }
            if (!IsEq(ReadActiveContext(cancel), expectedContext)) {
                throw new IOException("Contesto cambiato dopo la scrittura WB2.");
            }
            return changedCount;
        }

        // Safe 1-step reversible test: backlight +1 (or -1 if 50), verify readback, restore, verify readback.
        // Uses write-intent BEFORE sending the probe RPC, fresh independent rollback timeout token,
        // context-verified read-before-retry on transient network errors, and final live readback confirmation.
        public Dictionary<string, object> TestReversibleWrite(CancellationToken cancel, Action<string> log = null) {
            using (Operation(cancel)) return TestReversibleWriteCore(cancel, log);
        }

        Dictionary<string, object> TestReversibleWriteCore(CancellationToken cancel, Action<string> log = null) {
            if (!WriteUnlocked) throw new InvalidOperationException("Sbloccare prima la modalità scrittura TV.");
            string ctx = ReadActiveContext(cancel);
            string origStr = ReadSingleValue("backlight", cancel);
            int orig;
            if (!int.TryParse(origStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out orig) || orig < 0 || orig > 50) {
                throw new IOException("Impossibile leggere un valore backlight iniziale valido [0..50] per il test (letto: '" + (origStr ?? "null") + "').");
            }
            int probe = orig < 50 ? orig + 1 : orig - 1;
            bool probeAttempted = false;
            bool probeConfirmed = false;
            Exception probeError = null;
            Exception restoreError = null;
            bool restoredVerified = false;
            try {
                // Record write-intent BEFORE sending the RPC so a network drop after TV applies probe STILL triggers rollback!
                probeAttempted = true;
                WriteVerified("backlight", probe, ctx, cancel, null, orig);
                probeConfirmed = true;
            } catch (Exception ex) {
                probeError = ex;
            } finally {
                if (probeAttempted) {
                    using (var rCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                        var rct = rCts.Token;
                        try {
                            bool wrote;
                            WriteVerifiedIdempotentWithRetry("backlight", orig, ctx, rct, log, out wrote);
                            string finalVal = ReadSingleValue("backlight", rct);
                            if (!IsEq(finalVal, orig.ToString(CultureInfo.InvariantCulture))) {
                                throw new IOException("Rilettura finale backlight non confermata (atteso " + orig + ", letto '" + (finalVal ?? "null") + "').");
                            }
                            restoredVerified = true;
                            if (log != null) log("Test ±1 · backlight verificato al valore originale " + orig + (wrote ? " (ripristinato)" : " (già invariato)") + ".");
                        } catch (Exception rex) {
                            restoreError = rex;
                            if (log != null) log("ATTENZIONE · ripristino backlight nel test ±1 fallito: " + rex.Message);
                        }
                    }
                }
            }

            if (restoreError != null) {
                string prefix = probeError != null
                    ? ("Test scrittura interrotto (" + probeError.GetBaseException().Message + ") E ripristino backlight → " + orig + " fallito")
                    : ("Test scrittura applicato (" + orig + "→" + probe + ") ma ripristino backlight → " + orig + " fallito");
                throw new IOException(prefix + " (verificare manualmente che backlight sia " + orig + ", non " + probe + "): " + restoreError.Message, restoreError);
            }
            if (probeError != null) {
                throw new IOException("Test scrittura interrotto (" + probeError.GetBaseException().Message + "), ma il ripristino automatico ha confermato backlight = " + orig + ".", probeError);
            }
            if (!probeConfirmed || !restoredVerified) {
                throw new IOException("Test scrittura reversibile non confermato.");
            }
            return new Dictionary<string, object> {
                { "ok", true },
                { "control", "backlight" },
                { "original", orig },
                { "tested", probe },
                { "restored", orig },
                { "verified", true },
                { "message", "Scrittura verificata e ripristinata con successo: backlight " + orig + " → " + probe + " → " + orig }
            };
        }

        public SamsungSnapshot CaptureStructured(bool includeExtra, CancellationToken cancel, Action<string> progress) {
            using (Operation(cancel)) return CaptureStructuredCore(includeExtra, cancel, progress);
        }

        SamsungSnapshot CaptureStructuredCore(bool includeExtra, CancellationToken cancel, Action<string> progress) {
            if (!IsPaired) throw new InvalidOperationException("Prima associare il TV.");
            LastSnapshot = null;
            var snap = new SamsungSnapshot();
            var sb = new StringBuilder();
            sb.AppendLine("Samsung IP Remote · acquisizione strutturata");

            Func<string, Fields> ask = method => {
                cancel.ThrowIfCancellationRequested();
                if (progress != null) progress(method);
                try {
                    return ReadMethod(method, cancel);
                } catch (UnsupportedRead ex) {
                    snap.Missing[method] = "RPC " + ex.RpcCode;
                    sb.AppendLine("  " + ex.Message);
                    return new Fields();
                }
            };

            Action<Fields, string, string> rec = (fields, key, label) => {
                string v = ExtractValue(fields, key);
                if (v != null) {
                    snap.Values[key] = v;
                    sb.AppendLine("  " + label + " [" + key + "] = " + v);
                } else {
                    if (!snap.Missing.ContainsKey(key)) snap.Missing[key] = "non restituito";
                    sb.AppendLine("  " + label + " [" + key + "] = non restituito");
                }
            };

            snap.Device = ReadDeviceIdentity(cancel);
            sb.AppendLine("\n— Identità TV —");
            sb.AppendLine("  " + snap.Device.Summary + (string.IsNullOrEmpty(snap.Device.CertFingerprint) ? "" : " · TLS:" + snap.Device.CertFingerprint.Substring(0, Math.Min(12, snap.Device.CertFingerprint.Length))));
            sb.AppendLine("  Provenienza: " + snap.Device.ProvenanceSummary);

            sb.AppendLine("\n— Contesto —");
            var before = ask("getTVStates");
            rec(before, "inputSource", "Ingresso");
            rec(before, "pictureMode", "Modalità immagine");
            rec(before, "pictureSize", "Formato");
            snap.Values.TryGetValue("inputSource", out snap.InputSource);
            snap.Values.TryGetValue("pictureMode", out snap.PictureMode);
            snap.Values.TryGetValue("pictureSize", out snap.PictureSize);
            if (string.IsNullOrEmpty(snap.InputSource) || string.IsNullOrEmpty(snap.PictureMode)) {
                snap.ReportText = sb.AppendLine("Lettura interrotta: contesto non identificato.").ToString();
                return snap;
            }

            sb.AppendLine("\n— Immagine —");
            var video = ask("getVideoStates");
            rec(video, "brightness", "Dettaglio ombre");
            rec(video, "contrast", "Contrasto");
            rec(video, "sharpness", "Nitidezza");
            rec(video, "color", "Colore");
            rec(video, "tint", "Tinta");
            rec(ask("backlightControl"), "backlight", "Luminosità pannello");
            rec(ask("localDimmingControl"), "localDimming", "Local dimming");
            rec(ask("contrastEnhancerControl"), "contrastEnhancer", "Ottimizzazione contrasto");
            rec(ask("colorToneControl"), "colorTone", "Tono colore");

            sb.AppendLine("\n— Curva EOTF / Gamma —");
            var gmRes = ask("gammaModeControl");
            rec(gmRes, "gammaMode", "Modalità gamma");
            snap.Values.TryGetValue("gammaMode", out snap.GammaMode);
            snap.SignalMode = ClassifySignalMode(snap.GammaMode);
            sb.AppendLine("  Segnale rilevato = " + snap.SignalMode);
            // Read active gamma slider AND probe inactive gamma sliders in read-only mode (never toggling gammaMode!)
            string activeGammaKey = snap.SignalMode == "HDR10" ? "gamma.ST2084"
                : (IsEq(snap.GammaMode, "HLG") ? "gamma.HLG" : "gamma.BT1886");
            foreach (var gPair in new[] {
                Tuple.Create("gamma.BT1886", "gamma.BT1886Control", "Correzione BT.1886"),
                Tuple.Create("gamma.ST2084", "gamma.ST2084Control", "Correzione ST.2084"),
                Tuple.Create("gamma.HLG", "gamma.HLGControl", "Correzione HLG")
            }) {
                if (IsEq(gPair.Item1, activeGammaKey)) {
                    rec(ask(gPair.Item2), gPair.Item1, gPair.Item3);
                } else {
                    try {
                        string v = ExtractValue(ReadMethod(gPair.Item2, cancel), gPair.Item1);
                        if (v != null) {
                            snap.Values[gPair.Item1] = v;
                            sb.AppendLine("  " + gPair.Item3 + " (inattivo) [" + gPair.Item1 + "] = " + v);
                        } else {
                            snap.Missing[gPair.Item1] = "inattivo / non restituito (" + (snap.GammaMode ?? "?") + ")";
                        }
                    } catch (UnsupportedRead ex) {
                        snap.Missing[gPair.Item1] = "inattivo · RPC " + ex.RpcCode;
                    } catch (Exception ex) {
                        if (ex is OperationCanceledException || ex is UnauthorizedAccessException) throw;
                        snap.Missing[gPair.Item1] = "inattivo · non accessibile";
                    }
                }
            }

            sb.AppendLine("\n— Bilanciamento del Bianco 2 Punti —");
            var wb = ask("WB2PointControl");
            var wbNested = Unpack(FindKey(wb, "WB2Point"));
            foreach (string k in new[] { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" }) {
                rec(wbNested ?? wb, k, k);
            }

            sb.AppendLine("\n— Bilanciamento del Bianco 20 Punti —");
            rec(ask("WB20PointModeControl"), "WB20PointMode", "Modo 20 punti");
            string wb20Mode;
            if (snap.Values.TryGetValue("WB20PointMode", out wb20Mode) && IsEq(wb20Mode, "On")) {
                rec(ask("WB20P.IntervalControl"), "WB20P.Interval", "Intervallo attivo");
                string activeInt;
                if (snap.Values.TryGetValue("WB20P.Interval", out activeInt) && SamsungProtocol.IsValidWb20Interval(activeInt)) {
                    string r = ExtractValue(ask("WB20P.RedControl"), "WB20P.Red");
                    string g = ExtractValue(ask("WB20P.GreenControl"), "WB20P.Green");
                    string b = ExtractValue(ask("WB20P.BlueControl"), "WB20P.Blue");
                    string recheck = ExtractValue(ask("WB20P.IntervalControl"), "WB20P.Interval");
                    if (IsEq(activeInt, recheck)) {
                        if (r != null) snap.Values["WB20P.Red"] = r;
                        if (g != null) snap.Values["WB20P.Green"] = g;
                        if (b != null) snap.Values["WB20P.Blue"] = b;
                        sb.AppendLine("  " + activeInt + " RGB = " + (r ?? "?") + " / " + (g ?? "?") + " / " + (b ?? "?"));
                    } else {
                        sb.AppendLine("  RGB 20p scartato: intervallo cambiato durante la lettura.");
                    }
                }
            }

            sb.AppendLine("\n— Gestione Colore (CMS) —");
            rec(ask("RGBOnlyModeControl"), "RGBOnlyMode", "Solo RGB");
            rec(ask("colorSpaceControl"), "colorSpace", "Spazio colore");
            string cs;
            if (snap.Values.TryGetValue("colorSpace", out cs) && IsEq(cs, "Custom")) {
                rec(ask("colorSpace.ColorControl"), "colorSpace.Color", "Asse CMS attivo");
                string axis;
                if (snap.Values.TryGetValue("colorSpace.Color", out axis) &&
                    new[] { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" }.Any(x => IsEq(x, axis))) {
                    string r = ExtractValue(ask("colorSpace.RedControl"), "colorSpace.Red");
                    string g = ExtractValue(ask("colorSpace.GreenControl"), "colorSpace.Green");
                    string b = ExtractValue(ask("colorSpace.BlueControl"), "colorSpace.Blue");
                    string recheck = ExtractValue(ask("colorSpace.ColorControl"), "colorSpace.Color");
                    if (IsEq(axis, recheck)) {
                        int rv, gv, bv;
                        if (int.TryParse(r, out rv) && int.TryParse(g, out gv) && int.TryParse(b, out bv) &&
                            new[] { rv, gv, bv }.All(v => v >= 0 && v <= 100)) snap.CmsGrid[axis] = new[] { rv, gv, bv };
                        if (r != null) snap.Values["colorSpace.Red"] = r;
                        if (g != null) snap.Values["colorSpace.Green"] = g;
                        if (b != null) snap.Values["colorSpace.Blue"] = b;
                        sb.AppendLine("  " + axis + " RGB = " + (r ?? "?") + " / " + (g ?? "?") + " / " + (b ?? "?"));
                    }
                }
            }

            sb.AppendLine("\n— Elaborazione Immagine —");
            rec(ask("digitalCleanViewControl"), "digitalCleanView", "Riduzione rumore");
            rec(ask("filmModeControl"), "filmMode", "Modalità film");
            rec(ask("autoMotionPlusControl"), "autoMotionPlus", "Nitidezza movimento");
            string amp;
            bool ampCustom = snap.Values.TryGetValue("autoMotionPlus", out amp) && IsEq(amp, "Custom");
            foreach (var aPair in new[] {
                Tuple.Create("AMP.blurReduction", "AMP.blurReductionControl", "Riduzione distorsioni"),
                Tuple.Create("AMP.judderReduction", "AMP.judderReductionControl", "Riduzione vibrazioni"),
                Tuple.Create("AMP.LEDClearMotion", "AMP.LEDClearMotionControl", "Movimento nitido LED")
            }) {
                if (ampCustom) {
                    rec(ask(aPair.Item2), aPair.Item1, aPair.Item3);
                } else {
                    try {
                        string v = ExtractValue(ReadMethod(aPair.Item2, cancel), aPair.Item1);
                        if (v != null) {
                            snap.Values[aPair.Item1] = v;
                            sb.AppendLine("  " + aPair.Item3 + " (inattivo) [" + aPair.Item1 + "] = " + v);
                        } else {
                            snap.Missing[aPair.Item1] = "inattivo (autoMotionPlus=" + (amp ?? "?") + ")";
                        }
                    } catch (UnsupportedRead ex) {
                        snap.Missing[aPair.Item1] = "inattivo · RPC " + ex.RpcCode;
                    } catch (Exception ex) {
                        if (ex is OperationCanceledException || ex is UnauthorizedAccessException) throw;
                        snap.Missing[aPair.Item1] = "inattivo · non accessibile";
                    }
                }
            }

            if (includeExtra) {
                sb.AppendLine("\n— Estensioni Firmware —");
                foreach (string k in new[] {
                    "applyPictureSettings", "colorSpaceGamut", "gameMode", "HDRToneMapping", "peakBrightness",
                    "autoHDRRemastering", "colorBooster", "brightnessOptimization", "energySavingSolution",
                    "motionLighting", "autoPowerSaving"
                }) {
                    rec(ask(k + "Control"), k, k);
                }
            }

            // Explicitly classify every read parameter that cannot be written/restored via IP Remote
            foreach (var kv in snap.Values) {
                var spec = SamsungProtocol.FindSpec(kv.Key);
                if (spec == null || !spec.Writable) {
                    snap.NonRestorable[kv.Key] = "sola lettura (non scrivibile nel protocollo IP Remote)";
                }
            }

            // Final consistency check
            string afterGamma = ExtractValue(ask("gammaModeControl"), "gammaMode");
            var afterStates = ask("getTVStates");
            string afterInput = ExtractValue(afterStates, "inputSource");
            string afterMode = ExtractValue(afterStates, "pictureMode");
            snap.ContextVerified = !string.IsNullOrWhiteSpace(snap.InputSource) && !string.IsNullOrWhiteSpace(snap.PictureMode)
                && !string.IsNullOrWhiteSpace(snap.GammaMode) && IsEq(snap.InputSource, afterInput) && IsEq(snap.PictureMode, afterMode) && IsEq(snap.GammaMode, afterGamma);
            snap.Context = snap.InputSource + "|" + snap.PictureMode + "|" + (snap.GammaMode ?? "");
            snap.Audit = SamsungProtocol.Audit(snap.Values);
            if (snap.Missing.Count > 0) {
                sb.AppendLine("\n— Parametri Non Leggibili (" + snap.Missing.Count + ") —");
                foreach (var kv in snap.Missing.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                    sb.AppendLine("  " + kv.Key + " · " + kv.Value);
                }
            }
            if (snap.NonRestorable.Count > 0) {
                sb.AppendLine("\n— Parametri Sola Lettura / Non Ripristinabili (" + snap.NonRestorable.Count + ") —");
                foreach (var kv in snap.NonRestorable.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                    sb.AppendLine("  " + kv.Key + " · " + kv.Value);
                }
            }
            sb.AppendLine("\n— Verifica Finale —");
            sb.AppendLine(snap.ContextVerified
                ? "  Contesto stabile (" + snap.SignalMode + " · " + snap.Context + ") · Valori letti: " + snap.Values.Count + " · Non leggibili: " + snap.Missing.Count + " · Non ripristinabili: " + snap.NonRestorable.Count
                : "  ATTENZIONE: contesto cambiato durante la lettura!");
            snap.ReportText = sb.ToString();
            LastSnapshot = snap;
            return snap;
        }

        // Moves ONLY a navigation selector (WB20P.Interval or colorSpace.Color) to read all grid points
        // without touching any calibration slider value. Strictly forbidden outside WriteUnlocked or an active
        // scoped grid-inspection pass, and always requires an explicit non-empty TV context check + readback verification.
        void RequireActiveGrid(string key, CancellationToken cancel) {
            if (key.StartsWith("colorSpace.", StringComparison.OrdinalIgnoreCase) && !IsEq(ReadSingleValue("colorSpace", cancel), "Custom"))
                throw new IOException("Selettore CMS bloccato. Spazio colore Custom non attivo.");
            if (key.StartsWith("WB20P.", StringComparison.OrdinalIgnoreCase) && !IsEq(ReadSingleValue("WB20PointMode", cancel), "On"))
                throw new IOException("Selettore WB20 bloccato. Modalità 20 punti non attiva.");
        }

        public void SelectGridCursor(string selectorKey, string targetValue, string expectedContext, CancellationToken cancel) {
            using (Operation(cancel)) SelectGridCursorCore(selectorKey, targetValue, expectedContext, cancel);
        }

        void SelectGridCursorCore(string selectorKey, string targetValue, string expectedContext, CancellationToken cancel) {
            if (!CanWriteKey(selectorKey)) {
                throw new InvalidOperationException("Modalità sola lettura (0 scritture): impossibile spostare il selettore " + selectorKey + ".");
            }
            if (selectorKey != "WB20P.Interval" && selectorKey != "colorSpace.Color") {
                throw new InvalidOperationException("Selettore non ammesso: " + selectorKey);
            }
            if (string.IsNullOrEmpty(expectedContext)) {
                throw new InvalidOperationException("Contesto TV obbligatorio per posizionare il selettore " + selectorKey + ".");
            }
            string liveCtx = ReadActiveContext(cancel);
            if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV cambiato durante la lettura griglia (" + expectedContext + " → " + liveCtx + ").");
            }
            if (!SamsungProtocol.FindSpec(selectorKey).AllowedValues.Contains(targetValue))
                throw new ArgumentException("Selettore fuori intervallo.");
            bool wrote;
            WriteVerifiedIdempotentWithRetry(selectorKey, targetValue, expectedContext, cancel, null, out wrote);
            if (!IsEq(ReadActiveContext(cancel), expectedContext))
                throw new IOException("Contesto cambiato durante selezione griglia.");
        }

        public TvBackupRecord BuildBackupRecord(SamsungSnapshot snap, string stage, bool isComplete) {
            var dev = snap.Device ?? new TvDeviceIdentity();
            string normalizedStage = stage;
            if (isComplete) {
                normalizedStage = "complete";
            } else if (string.IsNullOrWhiteSpace(normalizedStage) || string.Equals(normalizedStage, "complete", StringComparison.OrdinalIgnoreCase)) {
                normalizedStage = "incomplete";
            }
            var rec = new TvBackupRecord {
                SchemaVersion = TvBackupRecord.CurrentSchemaVersion,
                Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Ip = Ip,
                DeviceId = dev.DeviceId ?? "",
                DeviceIdSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(dev.DeviceId) ? IdentitySource.None : dev.DeviceIdSource),
                DeviceModel = dev.DeviceModel ?? "",
                DeviceModelSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(dev.DeviceModel) ? IdentitySource.None : dev.ModelSource),
                FirmwareVersion = dev.FirmwareVersion ?? "",
                FirmwareSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(dev.FirmwareVersion) ? IdentitySource.None : dev.FirmwareSource),
                CertFingerprint = !string.IsNullOrEmpty(dev.CertFingerprint) ? dev.CertFingerprint : (pin ?? ""),
                SignalMode = !string.IsNullOrEmpty(snap.SignalMode) ? snap.SignalMode : ClassifySignalMode(snap.GammaMode),
                InputSource = snap.InputSource ?? "",
                PictureMode = snap.PictureMode ?? "",
                GammaMode = snap.GammaMode ?? "",
                Context = snap.Context ?? "",
                BackupStage = normalizedStage,
                JournalState = isComplete ? "backup-complete" : normalizedStage,
                IsComplete = isComplete,
                Values = new Dictionary<string, string>(snap.Values, StringComparer.Ordinal),
                Wb20Grid = snap.Wb20Grid.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                CmsGrid = snap.CmsGrid.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                Unreadable = new Dictionary<string, string>(snap.Missing, StringComparer.Ordinal),
                NonRestorable = new Dictionary<string, string>(snap.NonRestorable, StringComparer.Ordinal)
            };
            CheckCompleteness(rec);
            rec.Digest = TvBackupRecord.ComputeDigest(rec);
            return rec;
        }

        public TvBackupRecord PersistVerifiedBackup(TvBackupRecord rec, string filePath) {
            using (Operation(CancellationToken.None)) return PersistVerifiedBackupCore(rec, filePath);
        }

        TvBackupRecord PersistVerifiedBackupCore(TvBackupRecord rec, string filePath) {
            if (rec == null) throw new ArgumentNullException("rec");
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("Percorso backup non valido");
            CheckCompleteness(rec);
            if (rec.SchemaVersion >= 2) {
                bool stageComplete = string.Equals(rec.BackupStage, "complete", StringComparison.OrdinalIgnoreCase);
                if (rec.IsComplete != stageComplete) {
                    throw new InvalidOperationException("Journal/backup incoerente: BackupStage='" + (rec.BackupStage ?? "") +
                        "', IsComplete=" + rec.IsComplete + ".");
                }
                if (rec.IsComplete && ComputeMissingExpectedControls(rec).Count > 0) {
                    throw new InvalidOperationException("Journal/backup incoerente: IsComplete=true con controlli obbligatori mancanti.");
                }
            }
            if (!rec.IsComplete && File.Exists(filePath) && LoadBackup(filePath).IsComplete)
                throw new IOException("Backup completo conservato. Scegliere un altro file per il backup parziale.");
            rec.Digest = TvBackupRecord.ComputeDigest(rec);
            Local.VerifiedOverwrite(filePath, json.Serialize(rec));
            var check = LoadBackup(filePath);
            if (check.Digest != rec.Digest) {
                throw new IOException("Verifica SHA-256 backup fallita su " + filePath);
            }
            return check;
        }

        // Reads ALL 20 WB intervals (60 values) and ALL 6 CMS axes (18 values).
        // When allowGridInspection == true (default for 1-click Backup Completo / Leggi 20pt), opens an ephemeral
        // 4-key navigation/toggle whitelist scope (WB20PointMode, WB20P.Interval, colorSpace, colorSpace.Color ONLY —
        // NEVER any picture/RGB calibration slider!), persists a SHA-256 pre-probe state BEFORE touching the TV,
        // restores selectors and toggles in finally, and immediately returns to Read-Only if WriteUnlocked was false.
        public SamsungSnapshot CaptureFullWithGrids(bool includeExtra, CancellationToken cancel, Action<string> progress) {
            return CaptureFullWithGrids(includeExtra, true, null, cancel, progress, null, true, true, true);
        }

        public SamsungSnapshot CaptureFullWithGrids(bool includeExtra, bool probeInactiveGrids, string preProbePath,
            CancellationToken cancel, Action<string> progress, Action<string> log = null,
            bool readWb20 = true, bool readCms = true, bool allowGridInspection = true) {
            using (Operation(cancel)) return CaptureFullWithGridsCore(includeExtra, probeInactiveGrids, preProbePath, cancel, progress, log, readWb20, readCms, allowGridInspection);
        }

        SamsungSnapshot CaptureFullWithGridsCore(bool includeExtra, bool probeInactiveGrids, string preProbePath,
            CancellationToken cancel, Action<string> progress, Action<string> log = null,
            bool readWb20 = true, bool readCms = true, bool allowGridInspection = true) {
            // STEP 1: Pure read-only capture of base + extended + toggles + device identity
            var snap = CaptureStructured(includeExtra, cancel, progress);
            // Do not let WriteVerified publish temporary toggle/cursor values into the pre-probe record.
            LastSnapshot = null;
            if (!snap.ContextVerified) {
                throw new IOException("Contesto TV instabile: impossibile leggere le griglie complete.");
            }
            string ctx = snap.Context;
            var extraReport = new StringBuilder(snap.ReportText);

            string wb20Mode;
            snap.Values.TryGetValue("WB20PointMode", out wb20Mode);
            string csMode;
            snap.Values.TryGetValue("colorSpace", out csMode);

            bool wb20AlreadyOn = IsEq(wb20Mode, "On");
            bool cmsAlreadyCustom = IsEq(csMode, "Custom");
            bool canStepSelectors = WriteUnlocked || allowGridInspection;
            bool needTempWb20 = readWb20 && !wb20AlreadyOn && probeInactiveGrids && canStepSelectors;
            bool needTempCms = readCms && !cmsAlreadyCustom && probeInactiveGrids && canStepSelectors;

            // STEP 1B: Fail-closed disk persistence of pre-probe state BEFORE any temporary toggle on TV!
            if ((needTempWb20 || needTempCms) && string.IsNullOrEmpty(preProbePath)) {
                string ctxDir = BuildContextBackupFolder(snap.SignalMode, snap.InputSource, snap.PictureMode);
                preProbePath = Path.Combine(ctxDir, "pre-probe-recovery.json");
            }
            if (!string.IsNullOrEmpty(preProbePath)) {
                var preRec = BuildBackupRecord(snap, "pre-grid-probe", false);
                PersistVerifiedBackup(preRec, preProbePath);
                if (log != null) log("Backup iniziale pre-ispezione salvato e verificato (SHA-256) su " + preProbePath);
            }

            // Ephemeral Level-1 scope: authorizes ONLY the 4 navigation/toggle keys while reading/restoring grids,
            // leaving WriteUnlocked unchanged (false in Read-Only mode) and blocking all picture/RGB writes!
            bool enteredInspection = !WriteUnlocked && canStepSelectors;
            if (enteredInspection) gridInspectionDepth++;
            try {
                // STEP 2-4 (WB20): strictly ZERO writes when !canStepSelectors; otherwise read active OR temporarily activate -> read 60 values -> restore & verify in finally!
                if (readWb20 && !canStepSelectors) {
                    if (wb20AlreadyOn) {
                        string activeInt, rs, gs, bs;
                        int r, g, b;
                        if (snap.Values.TryGetValue("WB20P.Interval", out activeInt) && SamsungProtocol.IsValidWb20Interval(activeInt) &&
                            snap.Values.TryGetValue("WB20P.Red", out rs) && snap.Values.TryGetValue("WB20P.Green", out gs) && snap.Values.TryGetValue("WB20P.Blue", out bs) &&
                            int.TryParse(rs, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) &&
                            int.TryParse(gs, NumberStyles.Integer, CultureInfo.InvariantCulture, out g) &&
                            int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
                            r >= -50 && r <= 50 && g >= -50 && g <= 50 && b >= -50 && b <= 50) {
                            snap.Wb20Grid[activeInt] = new[] { r, g, b };
                            snap.Missing["WB20Grid"] = "modalità 0 scritture: letto solo l'intervallo attivo " + activeInt + " (1/20)";
                        } else {
                            snap.Missing["WB20Grid"] = "modalità 0 scritture: navigazione 20 intervalli disabilitata";
                        }
                    } else {
                        snap.Missing["WB20Grid"] = "WB20PointMode=" + (string.IsNullOrEmpty(wb20Mode) ? "sconosciuto" : wb20Mode) +
                            " (griglia 20pt inattiva non letta in modalità 0 scritture)";
                    }
                } else if (readWb20 && (wb20AlreadyOn || needTempWb20)) {
                    string origInterval;
                    snap.Values.TryGetValue("WB20P.Interval", out origInterval);
                    bool tempActivated = false;
                    Exception restoreErr = null;
                    extraReport.AppendLine("\n— Griglia Completa WB 20 Punti (60 valori" + (needTempWb20 ? " · acquisita da inattiva" : "") + ") —");
                    try {
                        if (needTempWb20) {
                            if (string.IsNullOrEmpty(wb20Mode)) {
                                throw new InvalidOperationException("Impossibile attivare WB20 temporaneamente: valore originale di WB20PointMode sconosciuto.");
                            }
                            if (progress != null) progress("Attivazione temporanea WB 20pt (stato iniziale salvato)…");
                            // Record activation write-intent BEFORE sending RPC so drop-after-write STILL restores wb20Mode!
                            tempActivated = true;
                            WriteVerified("WB20PointMode", "On", ctx, cancel);
                            if (string.IsNullOrEmpty(origInterval)) {
                                origInterval = ReadSingleValue("WB20P.Interval", cancel) ?? "";
                                if (!string.IsNullOrEmpty(origInterval)) snap.Values["WB20P.Interval"] = origInterval;
                            }
                            snap.InactiveGridsCaptured = true;
                        }
                        if (string.IsNullOrEmpty(origInterval) || !SamsungProtocol.FindSpec("WB20P.Interval").AllowedValues.Any(v => IsEq(v, origInterval)))
                            throw new IOException("Selettore iniziale WB20 non verificabile. Scansione annullata.");
                        if (!IsEq(ReadSingleValue("WB20P.Interval", cancel), origInterval))
                            throw new IOException("Selettore WB20 cambiato prima della scansione.");
                        if (tempActivated && !string.IsNullOrEmpty(preProbePath))
                            PersistVerifiedBackup(BuildBackupRecord(snap, "pre-grid-probe", false), preProbePath);
                        for (int step = 5; step <= 100; step += 5) {
                            cancel.ThrowIfCancellationRequested();
                            string interval = step.ToString(CultureInfo.InvariantCulture) + "%";
                            if (progress != null) progress("Lettura WB 20pt · " + interval);
                            if (!IsEq(ReadSingleValue("WB20P.Interval", cancel), interval)) {
                                SelectGridCursor("WB20P.Interval", interval, ctx, cancel);
                            }
                            string rs = ReadSingleValue("WB20P.Red", cancel);
                            string gs = ReadSingleValue("WB20P.Green", cancel);
                            string bs = ReadSingleValue("WB20P.Blue", cancel);
                            string verifyInt = ReadSingleValue("WB20P.Interval", cancel);
                            int r, g, b;
                            if (IsEq(verifyInt, interval) &&
                                int.TryParse(rs, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) &&
                                int.TryParse(gs, NumberStyles.Integer, CultureInfo.InvariantCulture, out g) &&
                                int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
                                r >= -50 && r <= 50 && g >= -50 && g <= 50 && b >= -50 && b <= 50) {
                                snap.Wb20Grid[interval] = new[] { r, g, b };
                                extraReport.AppendFormat(CultureInfo.InvariantCulture, "  {0,4} · R {1,3}  G {2,3}  B {3,3}\n", interval, r, g, b);
                            } else {
                                throw new IOException("Lettura incoerente o fuori intervallo [-50..50] WB 20 punti su " + interval +
                                    " (letto: " + (rs ?? "?") + "/" + (gs ?? "?") + "/" + (bs ?? "?") + ")");
                            }
                        }
                    } finally {
                        using (var rCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var rct = rCts.Token;
                            Exception cursorErr = null;
                            if (!string.IsNullOrEmpty(origInterval) && SamsungProtocol.IsValidWb20Interval(origInterval)) {
                                try {
                                    string curMode = ReadSingleValue("WB20PointMode", rct);
                                    if (!IsEq(curMode, "On")) throw new IOException("Modalità WB20 cambiata durante ispezione.");
                                    if (IsEq(curMode, "On")) {
                                        if (progress != null) progress("Ripristino cursore WB 20pt su " + origInterval);
                                        bool wInt;
                                        WriteVerifiedIdempotentWithRetry("WB20P.Interval", origInterval, ctx, rct, log, out wInt);
                                    }
                                } catch (Exception ex) {
                                    cursorErr = ex;
                                    if (log != null) log("ATTENZIONE · errore ripristino cursore WB20P.Interval: " + ex.Message);
                                }
                            }
                            if (tempActivated) {
                                try {
                                    if (progress != null) progress("Ripristino WB20PointMode → " + wb20Mode);
                                    bool w;
                                    WriteVerifiedIdempotentWithRetry("WB20PointMode", wb20Mode, ctx, rct, log, out w);
                                    string checkMode = ReadSingleValue("WB20PointMode", rct);
                                    if (!IsEq(checkMode, wb20Mode)) {
                                        throw new IOException("Ripristino WB20PointMode non confermato (atteso " + wb20Mode + ", letto " + (checkMode ?? "null") + ").");
                                    }
                                } catch (Exception ex) {
                                    restoreErr = ex;
                                    if (log != null) log("ATTENZIONE · errore ripristino stato iniziale WB20 dopo ispezione: " + ex.Message);
                                }
                            }
                            if (restoreErr != null || cursorErr != null) {
                                var socket = (restoreErr ?? cursorErr) as SocketException;
                                if (socket != null) {
                                    socket.Data["Recovery"] = "Ripristino griglia non verificato. Conservare il backup pre-ispezione.";
                                    throw socket;
                                }
                                throw new IOException("Ripristino stato iniziale WB20 fallito dopo acquisizione griglia (backup pre-ispezione conservato): " + (restoreErr ?? cursorErr).Message, restoreErr ?? cursorErr);
                            }
                        }
                    }
                } else if (readWb20 && !wb20AlreadyOn) {
                    snap.Missing["WB20Grid"] = "WB20PointMode=" + (string.IsNullOrEmpty(wb20Mode) ? "sconosciuto" : wb20Mode) +
                        " (griglia 20pt inattiva non letta; attivare l'ispezione delle griglie inattive per backup integrale o pre-AutoCal)";
                }

                // STEP 2-4 (CMS): strictly ZERO writes when !canStepSelectors; otherwise read active OR temporarily activate -> read 18 values -> restore & verify in finally!
                if (readCms && !canStepSelectors) {
                    if (cmsAlreadyCustom) {
                        string activeAx, rs, gs, bs;
                        int r, g, b;
                        if (snap.Values.TryGetValue("colorSpace.Color", out activeAx) && !string.IsNullOrEmpty(activeAx) &&
                            snap.Values.TryGetValue("colorSpace.Red", out rs) && snap.Values.TryGetValue("colorSpace.Green", out gs) && snap.Values.TryGetValue("colorSpace.Blue", out bs) &&
                            int.TryParse(rs, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) &&
                            int.TryParse(gs, NumberStyles.Integer, CultureInfo.InvariantCulture, out g) &&
                            int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
                            r >= 0 && r <= 100 && g >= 0 && g <= 100 && b >= 0 && b <= 100) {
                            snap.CmsGrid[activeAx] = new[] { r, g, b };
                            snap.Missing["CmsGrid"] = "modalità 0 scritture: letto solo l'asse attivo " + activeAx + " (1/6)";
                        } else {
                            snap.Missing["CmsGrid"] = "modalità 0 scritture: navigazione 6 assi CMS disabilitata";
                        }
                    } else {
                        snap.Missing["CmsGrid"] = "colorSpace=" + (string.IsNullOrEmpty(csMode) ? "sconosciuto" : csMode) +
                            " (griglia CMS inattiva non letta in modalità 0 scritture)";
                    }
                } else if (readCms && (cmsAlreadyCustom || needTempCms)) {
                    string origAxis;
                    snap.Values.TryGetValue("colorSpace.Color", out origAxis);
                    bool tempActivated = false;
                    Exception restoreErr = null;
                    extraReport.AppendLine("\n— Griglia Completa CMS 6 Assi (18 valori" + (needTempCms ? " · acquisita da inattiva" : "") + ") —");
                    try {
                        if (needTempCms) {
                            if (string.IsNullOrEmpty(csMode)) {
                                throw new InvalidOperationException("Impossibile attivare CMS temporaneamente: valore originale di colorSpace sconosciuto.");
                            }
                            if (progress != null) progress("Attivazione temporanea CMS Custom (stato iniziale salvato)…");
                            // Record activation write-intent BEFORE sending RPC so drop-after-write STILL restores csMode!
                            tempActivated = true;
                            WriteVerified("colorSpace", "Custom", ctx, cancel);
                            if (string.IsNullOrEmpty(origAxis)) {
                                origAxis = ReadSingleValue("colorSpace.Color", cancel) ?? "";
                                if (!string.IsNullOrEmpty(origAxis)) snap.Values["colorSpace.Color"] = origAxis;
                            }
                            snap.InactiveGridsCaptured = true;
                        }
                        if (string.IsNullOrEmpty(origAxis) || !SamsungProtocol.FindSpec("colorSpace.Color").AllowedValues.Any(v => IsEq(v, origAxis)))
                            throw new IOException("Selettore iniziale CMS non verificabile. Scansione annullata.");
                        if (!IsEq(ReadSingleValue("colorSpace.Color", cancel), origAxis))
                            throw new IOException("Selettore CMS cambiato prima della scansione.");
                        if (tempActivated && !string.IsNullOrEmpty(preProbePath))
                            PersistVerifiedBackup(BuildBackupRecord(snap, "pre-grid-probe", false), preProbePath);
                        foreach (string axis in new[] { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" }) {
                            cancel.ThrowIfCancellationRequested();
                            if (progress != null) progress("Lettura CMS · " + axis);
                            if (!IsEq(ReadSingleValue("colorSpace.Color", cancel), axis)) {
                                SelectGridCursor("colorSpace.Color", axis, ctx, cancel);
                            }
                            string rs = ReadSingleValue("colorSpace.Red", cancel);
                            string gs = ReadSingleValue("colorSpace.Green", cancel);
                            string bs = ReadSingleValue("colorSpace.Blue", cancel);
                            string verifyAx = ReadSingleValue("colorSpace.Color", cancel);
                            int r, g, b;
                            if (IsEq(verifyAx, axis) &&
                                int.TryParse(rs, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) &&
                                int.TryParse(gs, NumberStyles.Integer, CultureInfo.InvariantCulture, out g) &&
                                int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
                                r >= 0 && r <= 100 && g >= 0 && g <= 100 && b >= 0 && b <= 100) {
                                snap.CmsGrid[axis] = new[] { r, g, b };
                                extraReport.AppendFormat(CultureInfo.InvariantCulture, "  {0,-8} · R {1,3}  G {2,3}  B {3,3}\n", axis, r, g, b);
                            } else {
                                throw new IOException("Lettura incoerente o fuori intervallo [0..100] CMS su " + axis +
                                    " (letto: " + (rs ?? "?") + "/" + (gs ?? "?") + "/" + (bs ?? "?") + ")");
                            }
                        }
                    } finally {
                        using (var rCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var rct = rCts.Token;
                            Exception cursorErr = null;
                            if (!string.IsNullOrEmpty(origAxis)) {
                                try {
                                    string curMode = ReadSingleValue("colorSpace", rct);
                                    if (!IsEq(curMode, "Custom")) throw new IOException("Modalità CMS cambiata durante ispezione.");
                                    if (IsEq(curMode, "Custom")) {
                                        if (progress != null) progress("Ripristino cursore CMS su " + origAxis);
                                        bool wAx;
                                        WriteVerifiedIdempotentWithRetry("colorSpace.Color", origAxis, ctx, rct, log, out wAx);
                                    }
                                } catch (Exception ex) {
                                    cursorErr = ex;
                                    if (log != null) log("ATTENZIONE · errore ripristino cursore colorSpace.Color: " + ex.Message);
                                }
                            }
                            if (tempActivated) {
                                try {
                                    if (progress != null) progress("Ripristino colorSpace → " + csMode);
                                    bool w;
                                    WriteVerifiedIdempotentWithRetry("colorSpace", csMode, ctx, rct, log, out w);
                                    string checkMode = ReadSingleValue("colorSpace", rct);
                                    if (!IsEq(checkMode, csMode)) {
                                        throw new IOException("Ripristino colorSpace non confermato (atteso " + csMode + ", letto " + (checkMode ?? "null") + ").");
                                    }
                                } catch (Exception ex) {
                                    restoreErr = ex;
                                    if (log != null) log("ATTENZIONE · errore ripristino stato iniziale CMS dopo ispezione: " + ex.Message);
                                }
                            }
                            if (restoreErr != null || cursorErr != null) {
                                var socket = (restoreErr ?? cursorErr) as SocketException;
                                if (socket != null) {
                                    socket.Data["Recovery"] = "Ripristino griglia non verificato. Conservare il backup pre-ispezione.";
                                    throw socket;
                                }
                                throw new IOException("Ripristino stato iniziale CMS fallito dopo acquisizione griglia (backup pre-ispezione conservato): " + (restoreErr ?? cursorErr).Message, restoreErr ?? cursorErr);
                            }
                        }
                    }
                } else if (readCms && !cmsAlreadyCustom) {
                    snap.Missing["CmsGrid"] = "colorSpace=" + (string.IsNullOrEmpty(csMode) ? "sconosciuto" : csMode) +
                        " (griglia CMS inattiva non letta; attivare l'ispezione delle griglie inattive per backup integrale o pre-AutoCal)";
                }
            } finally {
                if (enteredInspection) gridInspectionDepth--;
            }

            if (!IsEq(ReadActiveContext(cancel), ctx)) throw new IOException("Contesto cambiato durante ispezione griglie.");
            snap.FullGridsCaptured = canStepSelectors && (!readWb20 || snap.Wb20Grid.Count == 20) && (!readCms || snap.CmsGrid.Count == 6);
            snap.ReportText = extraReport.ToString();
            LastSnapshot = snap;
            return snap;
        }

        public TvBackupRecord SaveBackup(string filePath, CancellationToken cancel, Action<string> progress = null, bool allowGridInspection = true) {
            using (Operation(cancel)) return SaveBackupCore(filePath, cancel, progress, allowGridInspection);
        }

        TvBackupRecord SaveBackupCore(string filePath, CancellationToken cancel, Action<string> progress = null, bool allowGridInspection = true) {
            string preProbePath = string.IsNullOrEmpty(filePath) ? null : (filePath + ".pre-probe.json");
            var snap = CaptureFullWithGrids(true, allowGridInspection, preProbePath, cancel, progress, null, true, true, allowGridInspection);
            if (!snap.ContextVerified) throw new IOException("Impossibile creare backup: contesto TV instabile.");
            bool complete = snap.ContextVerified &&
                (!snap.Missing.ContainsKey("WB20Grid") && !snap.Missing.ContainsKey("CmsGrid")) &&
                snap.Wb20Grid.Count == 20 && snap.CmsGrid.Count == 6;
            var backup = BuildBackupRecord(snap, complete ? "complete" : "readonly-partial", complete);
            var verified = PersistVerifiedBackup(backup, filePath);
            // Clean up pre-probe file only AFTER final backup is verified on disk
            if (!string.IsNullOrEmpty(preProbePath)) {
                try { if (File.Exists(preProbePath)) File.Delete(preProbePath); } catch { }
                try { if (File.Exists(preProbePath + ".prev")) File.Delete(preProbePath + ".prev"); } catch { }
            }
            return verified;
        }

        public TvBackupRecord LoadBackup(string filePath) {
            using (Operation(CancellationToken.None)) return LoadBackupCore(filePath);
        }

        TvBackupRecord LoadBackupCore(string filePath) {
            // Strictly read-only: never mutates or migrates backup files on disk during load.
            var b = json.Deserialize<TvBackupRecord>(File.ReadAllText(filePath));
            if (b == null || b.Values == null) throw new InvalidDataException("Backup TV vuoto o corrotto.");
            if (!TvBackupRecord.IsSupportedSchemaVersion(b.SchemaVersion)) {
                throw new InvalidDataException("Versione schema backup non supportata: v" + b.SchemaVersion +
                    " (supportate: v0–v" + TvBackupRecord.CurrentSchemaVersion + ").");
            }
            string expected = TvBackupRecord.ComputeDigest(b);
            if (b.Digest != expected) {
                throw new InvalidDataException("Impronta SHA-256 del backup TV non valida.");
            }
            return b;
        }

        public void ValidateBackupIdentityAndContext(TvBackupRecord b, CancellationToken cancel) {
            using (Operation(cancel)) ValidateBackupIdentityAndContextCore(b, cancel);
        }

        void ValidateBackupIdentityAndContextCore(TvBackupRecord b, CancellationToken cancel) {
            if (b == null) throw new ArgumentNullException("b");
            var liveId = ReadDeviceIdentity(cancel);
            var bIdSrc = TvBackupRecord.ParseIdentitySource(b.DeviceIdSource, b.SchemaVersion);
            var bModelSrc = TvBackupRecord.ParseIdentitySource(b.DeviceModelSource, b.SchemaVersion);

            // 1) Authenticated TLS certificate fingerprint is always blocking when recorded in backup.
            if (!string.IsNullOrEmpty(b.CertFingerprint) && !IsEq(b.CertFingerprint, liveId.CertFingerprint)) {
                throw new InvalidOperationException("Backup appartenente a un TV con certificato TLS diverso o assente. Ripristino bloccato.");
            }

            // 2) No silent downgrade for SchemaVersion >= 2 when valid TLS identity is absent (HTTP :8001 is informational only).
            if (b.SchemaVersion >= 2) {
                if (!liveId.HasAnyTlsIdentity) {
                    throw new InvalidOperationException("Identità TLS del TV non disponibile (certificato TLS e dati 1516 assenti). Nessun downgrade silenzioso consentito.");
                }
                bool backupHasTlsAnchor = !string.IsNullOrEmpty(b.CertFingerprint)
                    || (bIdSrc == IdentitySource.Tls && !string.IsNullOrEmpty(b.DeviceId))
                    || (bModelSrc == IdentitySource.Tls && !string.IsNullOrEmpty(b.DeviceModel));
                if (b.SchemaVersion >= 3 && !backupHasTlsAnchor) {
                    throw new InvalidOperationException("Backup privo di identità verificata tramite TLS (solo dati informativi HTTP :8001 o assenti). Ripristino bloccato.");
                }
            }

            // 3) DeviceId gate: strictly TLS-provenance aware on both backup and live TV; HTTP :8001 is informational only.
            if (!string.IsNullOrEmpty(b.DeviceId)) {
                if (bIdSrc == IdentitySource.Tls) {
                    if (liveId.DeviceIdSource != IdentitySource.Tls || !IsEq(b.DeviceId, liveId.DeviceId)) {
                        throw new InvalidOperationException("Identità TLS (DeviceId) del TV assente, non autenticata o diversa dal backup. Ripristino bloccato.");
                    }
                } else if (bIdSrc == IdentitySource.Unknown) {
                    // Legacy V2 backup with unknown historical provenance: never auto-classify as TLS,
                    // ignore unverified :8001, but still block if live TLS reports a contradicting DeviceId.
                    if (liveId.DeviceIdSource == IdentitySource.Tls && !string.IsNullOrEmpty(liveId.DeviceId) && !IsEq(b.DeviceId, liveId.DeviceId)) {
                        throw new InvalidOperationException("Identità TLS (DeviceId) del TV diversa dal backup legacy. Ripristino bloccato.");
                    }
                }
            }

            // 4) DeviceModel gate: strictly TLS-provenance aware; HTTP :8001 is informational only.
            if (!string.IsNullOrEmpty(b.DeviceModel)) {
                if (bModelSrc == IdentitySource.Tls) {
                    if (liveId.ModelSource != IdentitySource.Tls || !IsEq(b.DeviceModel, liveId.DeviceModel)) {
                        throw new InvalidOperationException("Modello TLS del TV assente, non autenticato o diverso dal backup ('" + b.DeviceModel + "' vs '" + liveId.DeviceModel + "'). Ripristino bloccato.");
                    }
                } else if (bModelSrc == IdentitySource.Unknown) {
                    if (liveId.ModelSource == IdentitySource.Tls && !string.IsNullOrEmpty(liveId.DeviceModel) && !IsEq(b.DeviceModel, liveId.DeviceModel)) {
                        throw new InvalidOperationException("Modello TLS del TV diverso dal backup legacy ('" + b.DeviceModel + "' vs '" + liveId.DeviceModel + "'). Ripristino bloccato.");
                    }
                }
            }

            // 5) Active context and signal mode are always blocking.
            string liveCtx = ReadActiveContext(cancel);
            if (!string.Equals(liveCtx, b.Context, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV diverso dal backup (" + liveCtx + " vs " + b.Context + "). Selezionare ingresso, segnale e modo originali.");
            }
            if (!string.IsNullOrEmpty(b.SignalMode)) {
                string[] parts = (liveCtx ?? "").Split('|');
                string liveGamma = parts.Length >= 3 ? parts[2] : "";
                string liveSig = ClassifySignalMode(liveGamma);
                if (!IsEq(b.SignalMode, liveSig)) {
                    throw new IOException("Segnale TV diverso dal backup (" + liveSig + " vs " + b.SignalMode + "). Ripristino bloccato.");
                }
            }
        }

        static readonly string[] BaseRestoreOrder = {
            "backlight", "brightness", "contrast", "sharpness", "color", "tint",
            "localDimming", "contrastEnhancer", "colorTone", "gamma.BT1886", "gamma.ST2084", "gamma.HLG",
            "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset",
            "digitalCleanView", "autoMotionPlus", "filmMode", "RGBOnlyMode"
        };

        // Shared inventory for creation, AutoCal authorization and restore certification.
        internal static List<string> ComputeMissingExpectedControls(TvBackupRecord backup) {
            var missing = new List<string>();
            string signal = string.IsNullOrEmpty(backup.SignalMode) ? ClassifySignalMode(backup.GammaMode) : backup.SignalMode;
            if (backup.SchemaVersion >= 2 && (string.IsNullOrWhiteSpace(backup.GammaMode)
                || !IsEq(signal, ClassifySignalMode(backup.GammaMode))
                || (signal == "SDR" && !IsEq(backup.GammaMode, "BT.1886"))
                || string.IsNullOrWhiteSpace(backup.InputSource) || string.IsNullOrWhiteSpace(backup.PictureMode)
                || !IsEq(backup.Context, backup.InputSource + "|" + backup.PictureMode + "|" + backup.GammaMode)))
                missing.Add("contesto gamma non verificabile");
            string gamma = signal == "HDR10" ? "gamma.ST2084" : signal == "HLG" ? "gamma.HLG" : "gamma.BT1886";
            foreach (string key in BaseRestoreOrder.Concat(new[] { "WB20PointMode", "colorSpace", "WB20P.Interval", "colorSpace.Color" })) {
                if (key.StartsWith("gamma.") && key != gamma) continue;
                string raw;
                if (backup.Values == null || !backup.Values.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) {
                    missing.Add(key);
                    continue;
                }
                var spec = SamsungProtocol.FindSpec(key);
                int number;
                if (spec.IsEnum ? !spec.AllowedValues.Any(x => IsEq(x, raw)) :
                    (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) || number < spec.Min || number > spec.Max)) {
                    missing.Add(key + " (non valido)");
                }
            }
            CheckGrid(backup.Wb20Grid, "WB20P.Interval", "WB20P.Red", missing);
            CheckGrid(backup.CmsGrid, "colorSpace.Color", "colorSpace.Red", missing);
            return missing;
        }

        static void CheckGrid(Dictionary<string, int[]> grid, string selector, string channel, List<string> missing) {
            var spec = SamsungProtocol.FindSpec(channel);
            var expected = SamsungProtocol.FindSpec(selector).AllowedValues;
            int count = grid == null ? 0 : grid.Count;
            if (count != expected.Length) missing.Add((selector == "WB20P.Interval" ? "WB20Grid" : "CmsGrid") +
                " (" + count + "/" + expected.Length + ")");
            if (count == 0) return;
            foreach (string key in expected) {
                int[] rgb;
                if (grid == null || !grid.TryGetValue(key, out rgb) || rgb == null || rgb.Length != 3 ||
                    rgb.Any(v => v < spec.Min || v > spec.Max)) missing.Add(selector + " " + key);
            }
        }

        static void CheckCompleteness(TvBackupRecord b) {
            if (b.SchemaVersion < 2 || !b.IsComplete) return;
            var missing = ComputeMissingExpectedControls(b);
            if (missing.Count == 0) return;
            b.IsComplete = false;
            b.BackupStage = "incomplete";
            if (string.Equals(b.JournalState, "backup-complete", StringComparison.OrdinalIgnoreCase)) {
                b.JournalState = "incomplete";
            }
            if (b.Unreadable == null) b.Unreadable = new Dictionary<string, string>();
            foreach (var key in missing) if (!b.Unreadable.ContainsKey(key)) b.Unreadable[key] = "assente o non valido";
        }

        // Integral before/after live comparison distinguishing 3 explicit outcomes:
        //   - FullCertified    ("Ripristino integrale certificato"): complete V2 backup with all base controls + 20 WB20 + 6 CMS verified and 0 mismatches/unverified.
        //   - PartialCertified ("Ripristino parziale certificato"): 0 mismatches/unverified across all available backup values, but some controls/grids were absent from backup or not verified.
        //   - NotCertified     ("Ripristino non certificato"): any mismatch, any unverified control, or 0 checks performed.
        public RestoreVerificationReport VerifyRestoredState(TvBackupRecord expected, CancellationToken cancel, Action<string> log,
            string reportOutputPath = null, bool verifyInactiveGrids = true) {
            using (Operation(cancel)) return VerifyRestoredStateCore(expected, cancel, log, reportOutputPath, verifyInactiveGrids);
        }

        internal RestoreVerificationReport VerifyRestoredStateCore(TvBackupRecord expected, CancellationToken cancel, Action<string> log,
            string reportOutputPath = null, bool verifyInactiveGrids = true, bool publish = true) {
            InvalidateRestore();
            string expectedSig = !string.IsNullOrEmpty(expected.SignalMode) ? expected.SignalMode : ClassifySignalMode(expected.GammaMode);
            var report = new RestoreVerificationReport {
                Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Context = expected.Context ?? "",
                SignalMode = expectedSig,
                DeviceId = expected.DeviceId ?? "",
                DeviceModel = expected.DeviceModel ?? ""
            };
            if (expected.NonRestorable != null) {
                foreach (var kv in expected.NonRestorable.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                    report.NonRestorable.Add(kv.Key + " (" + kv.Value + ")");
                }
            }
            if (expected.SchemaVersion < 2) {
                report.MissingFromBackup.Add("Schema V1 (metadati identità/completezza assenti)");
            } else if (!expected.IsComplete) {
                report.MissingFromBackup.Add("Backup incompleto (" + (expected.BackupStage ?? "parziale") + ")");
            }

            // 1) Context & identity
            ValidateBackupIdentityAndContext(expected, cancel);

            // 2) All writable base controls + resting mode toggles (signal-appropriate gamma key)
            report.MissingFromBackup.AddRange(ComputeMissingExpectedControls(expected));
            var checkKeys = BaseRestoreOrder.Concat(new[] { "WB20PointMode", "colorSpace" });
            foreach (string key in checkKeys) {
                string expVal;
                if (expected.Values == null || !expected.Values.TryGetValue(key, out expVal) || string.IsNullOrEmpty(expVal)) continue;
                var spec = SamsungProtocol.FindSpec(key);
                if (spec == null || !spec.Writable) continue;
                report.CheckedCount++;
                try {
                    string live = ReadSingleValue(key, cancel);
                    if (IsEq(live, expVal)) report.MatchedCount++;
                    else report.Mismatches.Add(key + ": atteso '" + expVal + "', letto '" + (live ?? "null") + "'");
                } catch (Exception ex) {
                    if (ex is OperationCanceledException) throw;
                    report.Unverified.Add(key + ": " + ex.GetBaseException().Message);
                }
            }

            // 3) Full WB20 grid verification (if present in backup)
            int wb20Count = expected.Wb20Grid != null ? expected.Wb20Grid.Count : 0;
            if (wb20Count > 0) {
                string origWb20Mode = null;
                if (expected.Values != null) expected.Values.TryGetValue("WB20PointMode", out origWb20Mode);
                string origInt = null;
                if (expected.Values != null) expected.Values.TryGetValue("WB20P.Interval", out origInt);
                bool shouldCheckWb20 = verifyInactiveGrids || IsEq(origWb20Mode, "On");
                if (!shouldCheckWb20) {
                    report.MissingFromBackup.Add("WB20Grid (inattiva, non verificata)");
                } else {
                    bool tempOn = false;
                    string[] chKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };
                    try {
                        string liveMode = ReadSingleValue("WB20PointMode", cancel);
                        if (!IsEq(liveMode, "On")) {
                            bool w;
                            // Write-intent BEFORE RPC: if TV activates On and drops before reply, finally restores origWb20Mode!
                            tempOn = true;
                            WriteVerifiedIdempotentWithRetry("WB20PointMode", "On", expected.Context, cancel, log, out w);
                        }
                        if (string.IsNullOrEmpty(origInt) || !SamsungProtocol.FindSpec("WB20P.Interval").AllowedValues.Any(x => IsEq(x, origInt)))
                            throw new IOException("Selettore originale non disponibile.");
                        foreach (var kv in expected.Wb20Grid.OrderBy(x => Array.IndexOf(SamsungProtocol.FindSpec("WB20P.Interval").AllowedValues, x.Key))) {
                            if (kv.Value == null || kv.Value.Length != 3) throw new InvalidDataException("Terna RGB incompleta.");
                            SelectGridCursor("WB20P.Interval", kv.Key, expected.Context, cancel);
                            for (int ch = 0; ch < 3; ch++) {
                                report.CheckedCount++;
                                string live = ReadSingleValue(chKeys[ch], cancel);
                                string exp = kv.Value[ch].ToString(CultureInfo.InvariantCulture);
                                if (IsEq(live, exp)) report.MatchedCount++;
                                else report.Mismatches.Add("WB20." + kv.Key + "." + chKeys[ch] + ": atteso '" + exp + "', letto '" + (live ?? "null") + "'");
                            }
                            CheckSelector(chKeys[0], kv.Key, cancel);
                        }
                    } catch (Exception ex) {
                        if (ex is OperationCanceledException) throw;
                        report.Unverified.Add("WB20Grid: " + ex.GetBaseException().Message);
                    } finally {
                        using (var rCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var rct = rCts.Token;
                            if (!string.IsNullOrEmpty(origInt) && SamsungProtocol.IsValidWb20Interval(origInt)) {
                                try {
                                    string curMode = ReadSingleValue("WB20PointMode", rct);
                                    if (!IsEq(curMode, "On")) throw new IOException("Modalità WB20 cambiata in verifica.");
                                    if (IsEq(curMode, "On")) {
                                        bool wInt;
                                        WriteVerifiedIdempotentWithRetry("WB20P.Interval", origInt, expected.Context, rct, log, out wInt);
                                    }
                                } catch (Exception ex) {
                                    report.Unverified.Add("WB20.Cursor: " + ex.GetBaseException().Message);
                                }
                            }
                            if (tempOn && !string.IsNullOrEmpty(origWb20Mode)) {
                                try {
                                    bool w;
                                    WriteVerifiedIdempotentWithRetry("WB20PointMode", origWb20Mode, expected.Context, rct, log, out w);
                                } catch (Exception ex) {
                                    report.Unverified.Add("WB20.FinalState: " + ex.GetBaseException().Message);
                                }
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(origWb20Mode)) {
                        report.CheckedCount++;
                        string restMode = ReadSingleValue("WB20PointMode", cancel);
                        if (IsEq(restMode, origWb20Mode)) report.MatchedCount++;
                        else report.Mismatches.Add("WB20PointMode (finale): atteso '" + origWb20Mode + "', letto '" + (restMode ?? "null") + "'");
                    }
                }
            }

            // 4) Full CMS grid verification (if present in backup)
            int cmsCount = expected.CmsGrid != null ? expected.CmsGrid.Count : 0;
            if (cmsCount > 0) {
                string origCsMode = null;
                if (expected.Values != null) expected.Values.TryGetValue("colorSpace", out origCsMode);
                string origAx = null;
                if (expected.Values != null) expected.Values.TryGetValue("colorSpace.Color", out origAx);
                bool shouldCheckCms = verifyInactiveGrids || IsEq(origCsMode, "Custom");
                if (!shouldCheckCms) {
                    report.MissingFromBackup.Add("CmsGrid (inattiva, non verificata)");
                } else {
                    bool tempCustom = false;
                    string[] chKeys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
                    try {
                        string liveMode = ReadSingleValue("colorSpace", cancel);
                        if (!IsEq(liveMode, "Custom")) {
                            bool w;
                            // Write-intent BEFORE RPC: if TV activates Custom and drops before reply, finally restores origCsMode!
                            tempCustom = true;
                            WriteVerifiedIdempotentWithRetry("colorSpace", "Custom", expected.Context, cancel, log, out w);
                        }
                        if (string.IsNullOrEmpty(origAx) || !SamsungProtocol.FindSpec("colorSpace.Color").AllowedValues.Any(x => IsEq(x, origAx)))
                            throw new IOException("Selettore originale non disponibile.");
                        foreach (var kv in expected.CmsGrid.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                            if (kv.Value == null || kv.Value.Length != 3) throw new InvalidDataException("Terna RGB incompleta.");
                            SelectGridCursor("colorSpace.Color", kv.Key, expected.Context, cancel);
                            for (int ch = 0; ch < 3; ch++) {
                                report.CheckedCount++;
                                string live = ReadSingleValue(chKeys[ch], cancel);
                                string exp = kv.Value[ch].ToString(CultureInfo.InvariantCulture);
                                if (IsEq(live, exp)) report.MatchedCount++;
                                else report.Mismatches.Add("CMS." + kv.Key + "." + chKeys[ch] + ": atteso '" + exp + "', letto '" + (live ?? "null") + "'");
                            }
                            CheckSelector(chKeys[0], kv.Key, cancel);
                        }
                    } catch (Exception ex) {
                        if (ex is OperationCanceledException) throw;
                        report.Unverified.Add("CmsGrid: " + ex.GetBaseException().Message);
                    } finally {
                        using (var rCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var rct = rCts.Token;
                            if (!string.IsNullOrEmpty(origAx)) {
                                try {
                                    string curMode = ReadSingleValue("colorSpace", rct);
                                    if (!IsEq(curMode, "Custom")) throw new IOException("Modalità CMS cambiata in verifica.");
                                    if (IsEq(curMode, "Custom")) {
                                        bool wAx;
                                        WriteVerifiedIdempotentWithRetry("colorSpace.Color", origAx, expected.Context, rct, log, out wAx);
                                    }
                                } catch (Exception ex) {
                                    report.Unverified.Add("CMS.Cursor: " + ex.GetBaseException().Message);
                                }
                            }
                            if (tempCustom && !string.IsNullOrEmpty(origCsMode)) {
                                try {
                                    bool w;
                                    WriteVerifiedIdempotentWithRetry("colorSpace", origCsMode, expected.Context, rct, log, out w);
                                } catch (Exception ex) {
                                    report.Unverified.Add("CMS.FinalState: " + ex.GetBaseException().Message);
                                }
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(origCsMode)) {
                        report.CheckedCount++;
                        string restMode = ReadSingleValue("colorSpace", cancel);
                        if (IsEq(restMode, origCsMode)) report.MatchedCount++;
                        else report.Mismatches.Add("colorSpace (finale): atteso '" + origCsMode + "', letto '" + (restMode ?? "null") + "'");
                    }
                }
            }

            cancel.ThrowIfCancellationRequested();
            if (!IsEq(ReadActiveContext(cancel), expected.Context)) report.Unverified.Add("Contesto cambiato a fine verifica");
            if (report.CheckedCount == 0 || report.CheckedCount != report.MatchedCount || report.Mismatches.Count > 0 || report.Unverified.Count > 0) {
                report.Level = RestoreCertificationLevel.NotCertified;
                report.LevelName = "NotCertified";
                report.Certified = false;
                report.FullCertified = false;
                report.Summary = string.Format(CultureInfo.InvariantCulture,
                    "RIPRISTINO NON CERTIFICATO · {0}/{1} identici · {2} divergenze · {3} non verificati.",
                    report.MatchedCount, report.CheckedCount, report.Mismatches.Count, report.Unverified.Count);
            } else if (report.MissingFromBackup.Count == 0) {
                report.Level = RestoreCertificationLevel.FullCertified;
                report.LevelName = "FullCertified";
                report.Certified = true;
                report.FullCertified = true;
                report.Summary = string.Format(CultureInfo.InvariantCulture,
                    "RIPRISTINO INTEGRALE CERTIFICATO · {0}/{1} controlli identici al backup originale ({2} · {3}).",
                    report.MatchedCount, report.CheckedCount, report.SignalMode, report.Context);
            } else {
                report.Level = RestoreCertificationLevel.PartialCertified;
                report.LevelName = "PartialCertified";
                report.Certified = true;
                report.FullCertified = false;
                report.Summary = string.Format(CultureInfo.InvariantCulture,
                    "RIPRISTINO PARZIALE CERTIFICATO (solo valori disponibili nel backup) · {0}/{1} controlli disponibili identici · Assenti/non verificati ({2}): {3}.",
                    report.MatchedCount, report.CheckedCount, report.MissingFromBackup.Count, string.Join(", ", report.MissingFromBackup));
            }
            if (publish) PublishVerification(report, reportOutputPath, log);
            return report;
        }

        internal void PublishVerification(RestoreVerificationReport report, string reportOutputPath, Action<string> log) {
            LastRestoreVerification = report;
            if (!string.IsNullOrEmpty(reportOutputPath)) {
                try { Local.VerifiedOverwrite(reportOutputPath, json.Serialize(report)); } catch (Exception ex) { if (log != null) log("Rapporto verifica non salvato. " + ex.Message); }
            }
            if (log != null) {
                log(report.Summary);
                if (report.Cancelled) log("  STATO · Operazione interrotta per cancellazione/scadenza budget.");
                foreach (string it in report.Interrupted) log("  INTERROTTO (possibile scrittura inviata) · " + it);
                foreach (string na in report.NotAttempted) log("  NON TENTATO · " + na);
                foreach (string m in report.Mismatches) log("  DIVERGENZA · " + m);
                foreach (string u in report.Unverified) log("  NON VERIFICATO · " + u);
                foreach (string miss in report.MissingFromBackup) log("  ASSENTE NEL BACKUP · " + miss);
                if (!string.IsNullOrEmpty(report.RecoveryGuidance)) log("  RECUPERO · " + report.RecoveryGuidance);
            }
        }

        // A digest detects corruption, not an unsafe but internally consistent backup.
        static void ValidateRestorableValues(TvBackupRecord backup) {
            foreach (var item in backup.Values) {
                var spec = SamsungProtocol.FindSpec(item.Key);
                if (spec == null || !spec.Writable) continue;
                int value;
                if (spec.IsEnum ? !spec.AllowedValues.Any(x => IsEq(x, item.Value)) :
                    (!int.TryParse(item.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                     || value < spec.Min || value > spec.Max))
                    throw new InvalidDataException("Valore non ripristinabile per " + spec.Key);
            }
            ValidateGridValues(backup, backup.Wb20Grid, "WB20PointMode", "WB20P.Interval", "WB20P.Red");
            ValidateGridValues(backup, backup.CmsGrid, "colorSpace", "colorSpace.Color", "colorSpace.Red");
        }

        static void ValidateGridValues(TvBackupRecord backup, Dictionary<string, int[]> grid,
            string mode, string selector, string channel) {
            if (grid == null || grid.Count == 0) return;
            if (!backup.Values.ContainsKey(mode) || !backup.Values.ContainsKey(selector))
                throw new InvalidDataException("Stato di riposo mancante per " + selector);
            var allowed = SamsungProtocol.FindSpec(selector).AllowedValues;
            var spec = SamsungProtocol.FindSpec(channel);
            if (grid.Any(kv => !allowed.Contains(kv.Key) || kv.Value == null || kv.Value.Length != 3 ||
                kv.Value.Any(v => v < spec.Min || v > spec.Max)))
                throw new InvalidDataException("Griglia non valida per " + selector);
        }

        public int RestoreBackup(string filePath, CancellationToken cancel, Action<string> log, Action<string> progress = null) {
            using (Operation(cancel)) return RestoreBackupCore(filePath, cancel, log, progress);
        }

        int RestoreBackupCore(string filePath, CancellationToken cancel, Action<string> log, Action<string> progress = null) {
            if (!WriteUnlocked) throw new InvalidOperationException("Sbloccare la modalità scrittura TV per ripristinare il backup.");
            InvalidateRestore();
            var b = LoadBackup(filePath);
            ValidateRestorableValues(b);
            int baseCnt = b.Values != null ? b.Values.Count : BaseRestoreOrder.Length;
            int wb20Cnt = b.Wb20Grid != null ? b.Wb20Grid.Count : 0;
            int cmsCnt = b.CmsGrid != null ? b.CmsGrid.Count : 0;
            int restoreBudgetMs = ComputeRestorePhaseTimeoutMs(baseCnt, wb20Cnt, cmsCnt);
            int verifyBudgetMs = ComputeVerifyPhaseTimeoutMs(baseCnt, wb20Cnt, cmsCnt);
            int restored = 0;
            using (var timeoutCts = new CancellationTokenSource(restoreBudgetMs))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeoutCts.Token)) {
                CancellationToken opCancel = linkedCts.Token;
                ValidateBackupIdentityAndContext(b, opCancel);
                if (b.SchemaVersion >= 2 && !b.IsComplete && log != null) {
                    log("AVVISO · ripristino da backup parziale (" + (b.BackupStage ?? "incompleto") + "): verranno ripristinati tutti i parametri e toggle presenti.");
                }
                if (b.NonRestorable != null && b.NonRestorable.Count > 0 && log != null) {
                    log("Parametri sola lettura nel backup (non ripristinabili via IP Remote): " + string.Join(", ", b.NonRestorable.Keys.OrderBy(k => k)));
                }
                foreach (string key in BaseRestoreOrder) {
                    string targetVal;
                    if (!b.Values.TryGetValue(key, out targetVal)) continue;
                    var spec = SamsungProtocol.FindSpec(key);
                    if (spec == null || !spec.Writable) continue;
                    object typed;
                    if (spec.IsEnum) {
                        typed = targetVal;
                    } else {
                        int iv;
                        if (!int.TryParse(targetVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv) || iv < spec.Min || iv > spec.Max) {
                            throw new InvalidDataException("Valore fuori intervallo nel backup per " + key + ": '" + targetVal + "'");
                        }
                        typed = iv;
                    }
                    try {
                        if (progress != null) progress("Ripristino " + key + " → " + targetVal);
                        bool wrote;
                        WriteVerifiedIdempotentWithRetry(key, typed, b.Context, opCancel, log, out wrote);
                        if (wrote) {
                            restored++;
                            if (log != null) log("Ripristinato " + key + " → " + targetVal);
                        }
                    } catch (UnsupportedRead ex) {
                        if (log != null) log("NON RIPRISTINABILE · " + key + " (RPC " + ex.RpcCode + ")");
                    }
                }

                // Restore full 20-point WB grid (all 60 values!) BEFORE restoring WB20PointMode (so Off never blocks grid access!)
                string targetWb20Mode = null;
                b.Values.TryGetValue("WB20PointMode", out targetWb20Mode);
                if (b.Wb20Grid != null && b.Wb20Grid.Count > 0) {
                    string origInt;
                    b.Values.TryGetValue("WB20P.Interval", out origInt);
                    string[] chKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };
                    bool tempWb20On = false;
                    try {
                        bool wOn;
                        tempWb20On = true; // Write-intent BEFORE RPC!
                        WriteVerifiedIdempotentWithRetry("WB20PointMode", "On", b.Context, opCancel, log, out wOn);
                        foreach (var kv in b.Wb20Grid.OrderBy(x => Array.IndexOf(SamsungProtocol.FindSpec("WB20P.Interval").AllowedValues, x.Key))) {
                            opCancel.ThrowIfCancellationRequested();
                            if (kv.Value == null || kv.Value.Length != 3) throw new InvalidDataException("Terna RGB incompleta.");
                            if (progress != null) progress("Ripristino WB 20pt · " + kv.Key);
                            SelectGridCursor("WB20P.Interval", kv.Key, b.Context, opCancel);
                            for (int ch = 0; ch < 3; ch++) {
                                bool wrote;
                                WriteVerifiedIdempotentWithRetry(chKeys[ch], kv.Value[ch], b.Context, opCancel, log, out wrote, kv.Key);
                                if (wrote) {
                                    restored++;
                                    if (log != null) log("Ripristinato WB20 " + kv.Key + " " + chKeys[ch] + " → " + kv.Value[ch]);
                                }
                            }
                        }
                    } finally {
                        using (var fCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var fct = fCts.Token;
                            if (!string.IsNullOrEmpty(origInt) && SamsungProtocol.IsValidWb20Interval(origInt)) {
                                try {
                                    string curMode = ReadSingleValue("WB20PointMode", fct);
                                    if (IsEq(curMode, "On")) {
                                        bool wInt;
                                        WriteVerifiedIdempotentWithRetry("WB20P.Interval", origInt, b.Context, fct, log, out wInt);
                                    }
                                } catch (Exception ex) {
                                    if (log != null) log("ATTENZIONE · ripristino selettore WB20P.Interval fallito: " + ex.Message);
                                }
                            }
                            if (tempWb20On && !string.IsNullOrEmpty(targetWb20Mode)) {
                                try {
                                    bool wMode;
                                    WriteVerifiedIdempotentWithRetry("WB20PointMode", targetWb20Mode, b.Context, fct, log, out wMode);
                                if (wMode) restored++;
                                } catch (Exception ex) {
                                    if (log != null) log("ATTENZIONE · ripristino WB20PointMode dopo interruzione fallito: " + ex.Message);
                                }
                            }
                        }
                    }
                }
                if (!string.IsNullOrEmpty(targetWb20Mode)) {
                    bool wrote;
                    WriteVerifiedIdempotentWithRetry("WB20PointMode", targetWb20Mode, b.Context, opCancel, log, out wrote);
                    if (wrote) {
                        restored++;
                        if (log != null) log("Ripristinato WB20PointMode → " + targetWb20Mode);
                    }
                }

                // Restore full 6-axis CMS grid (all 18 values!) BEFORE restoring colorSpace (so Auto/Native never blocks CMS access!)
                string targetCsMode = null;
                b.Values.TryGetValue("colorSpace", out targetCsMode);
                if (b.CmsGrid != null && b.CmsGrid.Count > 0) {
                    string origAx;
                    b.Values.TryGetValue("colorSpace.Color", out origAx);
                    string[] chKeys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
                    bool tempCsCustom = false;
                    try {
                        bool wCs;
                        tempCsCustom = true; // Write-intent BEFORE RPC!
                        WriteVerifiedIdempotentWithRetry("colorSpace", "Custom", b.Context, opCancel, log, out wCs);
                        foreach (var kv in b.CmsGrid) {
                            opCancel.ThrowIfCancellationRequested();
                            if (kv.Value == null || kv.Value.Length != 3) throw new InvalidDataException("Terna RGB incompleta.");
                            if (progress != null) progress("Ripristino CMS · " + kv.Key);
                            SelectGridCursor("colorSpace.Color", kv.Key, b.Context, opCancel);
                            for (int ch = 0; ch < 3; ch++) {
                                bool wrote;
                                WriteVerifiedIdempotentWithRetry(chKeys[ch], kv.Value[ch], b.Context, opCancel, log, out wrote, kv.Key);
                                if (wrote) {
                                    restored++;
                                    if (log != null) log("Ripristinato CMS " + kv.Key + " " + chKeys[ch] + " → " + kv.Value[ch]);
                                }
                            }
                        }
                    } finally {
                        using (var fCts = new CancellationTokenSource(GridFinallyTimeoutMs)) {
                            var fct = fCts.Token;
                            if (!string.IsNullOrEmpty(origAx)) {
                                try {
                                    string curMode = ReadSingleValue("colorSpace", fct);
                                    if (IsEq(curMode, "Custom")) {
                                        bool wAx;
                                        WriteVerifiedIdempotentWithRetry("colorSpace.Color", origAx, b.Context, fct, log, out wAx);
                                    }
                                } catch (Exception ex) {
                                    if (log != null) log("ATTENZIONE · ripristino selettore colorSpace.Color fallito: " + ex.Message);
                                }
                            }
                            if (tempCsCustom && !string.IsNullOrEmpty(targetCsMode)) {
                                try {
                                    bool wMode;
                                    WriteVerifiedIdempotentWithRetry("colorSpace", targetCsMode, b.Context, fct, log, out wMode);
                                if (wMode) restored++;
                                } catch (Exception ex) {
                                    if (log != null) log("ATTENZIONE · ripristino colorSpace dopo interruzione fallito: " + ex.Message);
                                }
                            }
                        }
                    }
                }
                if (!string.IsNullOrEmpty(targetCsMode)) {
                    bool wrote;
                    WriteVerifiedIdempotentWithRetry("colorSpace", targetCsMode, b.Context, opCancel, log, out wrote);
                    if (wrote) {
                        restored++;
                        if (log != null) log("Ripristinato colorSpace → " + targetCsMode);
                    }
                }
            }

            // Mandatory integral before/after certification pass with its own sequential verify timer (starts only now!).
            using (var verifyTimeoutCts = new CancellationTokenSource(verifyBudgetMs))
            using (var verifyLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancel, verifyTimeoutCts.Token)) {
                string dir = Path.GetDirectoryName(filePath);
                string verPath = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "restore-verification.json");
                var cert = VerifyRestoredState(b, verifyLinkedCts.Token, log, verPath, true);
                if (cert.Level == RestoreCertificationLevel.NotCertified) {
                    throw new IOException("Certificazione ripristino fallita: " + cert.Summary +
                        (cert.Mismatches.Count > 0 ? " [" + string.Join("; ", cert.Mismatches) + "]" : "") +
                        (cert.Unverified.Count > 0 ? " [Non verificati: " + string.Join("; ", cert.Unverified) + "]" : ""));
                }
                return restored;
            }
        }

        static bool IsEq(string a, string b) {
            return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    // Adapter exposing a real paired & unlocked Samsung TV to the Staged Calibration Engine (IControls).
    // Enforces the core invariant: NO modifiable parameter can EVER be written unless its real original value
    // has been acquired from the TV, validated in-range, persisted to disk (SchemaVersion=2 SHA-256), and reloaded/verified.
    public sealed partial class SamsungTvControls : ICalibrationContinuity, ILightState, IVerifiedControlSession, IPanelLightProbe, ITargetPanelLight, IBatchControls {
        static readonly string[] Wb2Keys = { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" };
        static readonly string[] CmsAxes = { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" };
        static readonly string[] CmsChKeys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
        static readonly string[] Wb20ChKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };

        readonly SamsungClient tv;
        readonly Setup cfg;
        readonly CancellationToken ct;
        readonly string tvContext;
        readonly string tvSignalMode;
        readonly string gammaKey;
        readonly bool multipoint;
        readonly int[] cache;
        readonly int[] initialOnActivate;
        readonly bool[] known;
        readonly bool[] verifiedInBackup;
        readonly bool[] touched;
        readonly Dictionary<string, string> journalValues = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, int[]> journalWb20 = new Dictionary<string, int[]>(StringComparer.Ordinal);
        readonly Dictionary<string, int[]> journalCms = new Dictionary<string, int[]>(StringComparer.Ordinal);
        readonly Dictionary<string, string> journalUnreadable = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> journalNonRestorable = new Dictionary<string, string>(StringComparer.Ordinal);
        TvDeviceIdentity deviceIdentity = new TvDeviceIdentity();
        string inputSource = "";
        string pictureMode = "";
        string gammaMode = "";
        string journalPath = "";
        string contextBackupPath = "";
        string lastJournalDigest = "";
        TvBackupRecord verifiedPreCalBackup;
        bool backupIsComplete;
        bool skipPreCalBackupMode;
        int observedFullCaptureMs;
        bool panelLightTouched, panelLightBound, allowPanelLight, allowTargetLight;
        int panelLightOriginal, panelLightCurrent;

        int? ILightState.InitialLight { get {
            string raw; int v;
            return verifiedPreCalBackup != null && verifiedPreCalBackup.Values.TryGetValue("backlight", out raw) &&
                TryParseInt(raw, out v) ? (int?)v : null;
        } }
        public ResponseAxis BindPanelLight() { return BindLight(false); }
        public ResponseAxis BindTargetLight() { return BindLight(true); }

        ResponseAxis BindLight(bool targeting) {
            if (targeting != allowTargetLight) throw new InvalidOperationException("Profilo luce non autorizzato.");
            if (!allowPanelLight || cfg.Hdr || !backupIsComplete || verifiedPreCalBackup == null || panelLightBound)
                throw new InvalidOperationException("Retroilluminazione non disponibile per questa sessione.");
            int value;
            string raw;
            var spec = SamsungProtocol.FindSpec("backlight");
            if (spec == null || !verifiedPreCalBackup.Values.TryGetValue("backlight", out raw) ||
                !TryParseInt(raw, out value) || value < spec.Min || value > spec.Max ||
                verifiedPreCalBackup.NonRestorable.ContainsKey("backlight")) return null;
            panelLightBound = true;
            panelLightOriginal = panelLightCurrent = value;
            var source = verifiedPreCalBackup;
            int range = targeting ? NitGoal.Travel : 1;
            return new ResponseAxis("Backlight", value, spec.Min, spec.Max, range, target => {
                ct.ThrowIfCancellationRequested();
                if (!panelLightBound || verifiedPreCalBackup != source || !backupIsComplete || Math.Abs((long)target - value) > range ||
                    target < spec.Min || target > spec.Max || (targeting && Math.Abs((long)target - panelLightCurrent) != 1))
                    throw new InvalidOperationException("Sonda retroilluminazione fuori sessione o fuori intervallo.");
                panelLightTouched = true; // Include an RPC that reached the device but lost its reply.
                tv.WriteVerified("backlight", target, tvContext, ct, null, panelLightCurrent);
                panelLightCurrent = target;
            });
        }

        string initialColorSpace = "";
        string initialCmsAxis = "";
        string initialWb20Mode = "";
        string initialWb20Interval = "";
        bool cmsModeActivated;
        bool wb20ModeActivated;
        string activeWbInterval = "";
        string activeCmsAxis = "";

        public string Context { get { return tv.ReadActiveContext(ct); } }
        public string InitialTvContext { get { return tvContext; } }
        public string SignalMode { get { return tvSignalMode; } }
        public string ContextBackupPath { get { return contextBackupPath; } }
        public TvBackupRecord VerifiedPreCalBackup { get { return verifiedPreCalBackup; } }
        public RestoreVerificationReport LastRestoreVerification { get { return tv.LastRestoreVerification; } }
        public IDisposable Operation() { return tv.Operation(ct); }
        public RestoreCertificationLevel Certification {
            get { return LastRestoreVerification == null ? RestoreCertificationLevel.NotCertified : LastRestoreVerification.Level; }
        }
        public string BackupIdentity { get { return verifiedPreCalBackup != null ? verifiedPreCalBackup.Digest : (lastJournalDigest ?? ""); } }
        public bool IsRealHardware { get { return true; } }

        // Control index layout matches VirtualTv:
        // 0..2: R/G/B-Gain, 3..5: R/G/B-Offset, 6: EOTF (BT.1886/ST.2084), 7: Shadow Detail (brightness),
        // 8..25: 6 CMS axes (R,G,B,C,M,Y) × R,G,B, 26..85: 20pt WB (5%..100%) × R,G,B
        public SamsungTvControls(SamsungClient client, Setup setup, CancellationToken cancel) {
            if (!client.IsPaired || !client.WriteUnlocked) {
                throw new InvalidOperationException("TV Samsung non associato o scrittura non sbloccata.");
            }
            tv = client;
            cfg = setup;
            ct = cancel;
            multipoint = setup.Multipoint;
            tvContext = tv.ReadActiveContext(ct);
            string[] ctxParts = (tvContext ?? "").Split('|');
            inputSource = ctxParts.Length >= 1 ? ctxParts[0] : "";
            pictureMode = ctxParts.Length >= 2 ? ctxParts[1] : "";
            gammaMode = ctxParts.Length >= 3 ? ctxParts[2] : "";
            SamsungClient.ValidateSignalForCalibration(gammaMode, cfg.Standard);
            tvSignalMode = SamsungClient.ClassifySignalMode(gammaMode, cfg.Hdr);
            gammaKey = SamsungClient.GammaKeyForSignal(cfg.Standard);
            int len = multipoint ? 86 : 26;
            cache = new int[len];
            initialOnActivate = new int[len];
            known = new bool[len];
            verifiedInBackup = new bool[len];
            touched = new bool[len];
            CaptureInitialReadOnly();
        }

        static bool TryParseInt(string s, out int v) {
            return int.TryParse(s ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
        }

        // Pure read-only Step 1 capture: acquires TV identity + all accessible base/extended parameters + toggles WITHOUT touching TV!
        void CaptureInitialReadOnly() {
            var snap = tv.CaptureStructured(true, ct, null);
            if (!snap.ContextVerified) {
                throw new IOException("Contesto TV instabile durante lo snapshot iniziale.");
            }
            SamsungClient.ValidateSignalForCalibration(snap.GammaMode, cfg.Standard);
            for (int i = 0; i < 6; i++) {
                string v; int iv;
                if (!snap.Values.TryGetValue(Wb2Keys[i], out v) || !TryParseInt(v, out iv)) {
                    throw new IOException("Lettura incompleta dal TV: parametro obbligatorio mancante (" + Wb2Keys[i] + ").");
                }
            }
            string gv; int giv;
            if (!snap.Values.TryGetValue(gammaKey, out gv) || !TryParseInt(gv, out giv)) {
                throw new IOException("Lettura incompleta dal TV: parametro gamma mancante (" + gammaKey + ").");
            }
            ApplySnapshotIntoMemory(snap, false);
        }

        void ApplySnapshotIntoMemory(SamsungSnapshot snap, bool markVerifiedInBackup) {
            deviceIdentity = snap.Device ?? deviceIdentity;
            if (!string.IsNullOrEmpty(snap.InputSource)) inputSource = snap.InputSource;
            if (!string.IsNullOrEmpty(snap.PictureMode)) pictureMode = snap.PictureMode;
            if (!string.IsNullOrEmpty(snap.GammaMode)) gammaMode = snap.GammaMode;

            journalValues.Clear();
            foreach (var kv in snap.Values) journalValues[kv.Key] = kv.Value;
            journalWb20.Clear();
            foreach (var kv in snap.Wb20Grid) journalWb20[kv.Key] = (int[])kv.Value.Clone();
            journalCms.Clear();
            foreach (var kv in snap.CmsGrid) journalCms[kv.Key] = (int[])kv.Value.Clone();
            journalUnreadable.Clear();
            foreach (var kv in snap.Missing) journalUnreadable[kv.Key] = kv.Value;
            journalNonRestorable.Clear();
            foreach (var kv in snap.NonRestorable) journalNonRestorable[kv.Key] = kv.Value;

            snap.Values.TryGetValue("colorSpace", out initialColorSpace);
            snap.Values.TryGetValue("colorSpace.Color", out initialCmsAxis);
            snap.Values.TryGetValue("WB20PointMode", out initialWb20Mode);
            snap.Values.TryGetValue("WB20P.Interval", out initialWb20Interval);
            initialColorSpace = initialColorSpace ?? "";
            initialCmsAxis = initialCmsAxis ?? "";
            initialWb20Mode = initialWb20Mode ?? "";
            initialWb20Interval = initialWb20Interval ?? "";

            for (int i = 0; i < 6; i++) {
                string v; int iv;
                if (snap.Values.TryGetValue(Wb2Keys[i], out v) && TryParseInt(v, out iv) && iv >= MinBound(i) && iv <= MaxBound(i)) {
                    cache[i] = iv;
                    initialOnActivate[i] = iv;
                    known[i] = true;
                    if (markVerifiedInBackup) verifiedInBackup[i] = true;
                } else {
                    known[i] = false;
                    verifiedInBackup[i] = false;
                }
            }
            string gv; int giv;
            if (snap.Values.TryGetValue(gammaKey, out gv) && TryParseInt(gv, out giv) && giv >= MinBound(6) && giv <= MaxBound(6)) {
                cache[6] = giv;
                initialOnActivate[6] = giv;
                known[6] = true;
                if (markVerifiedInBackup) verifiedInBackup[6] = true;
            } else {
                known[6] = false;
                verifiedInBackup[6] = false;
            }
            string shv; int shiv;
            if (snap.Values.TryGetValue("brightness", out shv) && TryParseInt(shv, out shiv) && shiv >= MinBound(7) && shiv <= MaxBound(7)) {
                cache[7] = shiv;
                initialOnActivate[7] = shiv;
                known[7] = true;
                if (markVerifiedInBackup) verifiedInBackup[7] = true;
            } else {
                known[7] = false;
                verifiedInBackup[7] = false;
            }

            for (int ax = 0; ax < 6; ax++) {
                int[] rgb;
                if (snap.CmsGrid.TryGetValue(CmsAxes[ax], out rgb) && rgb != null && rgb.Length == 3 &&
                    rgb[0] >= 0 && rgb[0] <= 100 && rgb[1] >= 0 && rgb[1] <= 100 && rgb[2] >= 0 && rgb[2] <= 100) {
                    for (int ch = 0; ch < 3; ch++) {
                        int idx = 8 + ax * 3 + ch;
                        cache[idx] = rgb[ch];
                        initialOnActivate[idx] = rgb[ch];
                        known[idx] = true;
                        if (markVerifiedInBackup) verifiedInBackup[idx] = true;
                    }
                } else {
                    for (int ch = 0; ch < 3; ch++) {
                        int idx = 8 + ax * 3 + ch;
                        cache[idx] = 50;
                        initialOnActivate[idx] = 50;
                        known[idx] = false;
                        verifiedInBackup[idx] = false;
                    }
                }
            }

            if (cache.Length > 26) {
                for (int node = 0; node < 20; node++) {
                    string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                    int[] rgb;
                    if (snap.Wb20Grid.TryGetValue(interval, out rgb) && rgb != null && rgb.Length == 3 &&
                        rgb[0] >= -50 && rgb[0] <= 50 && rgb[1] >= -50 && rgb[1] <= 50 && rgb[2] >= -50 && rgb[2] <= 50) {
                        for (int ch = 0; ch < 3; ch++) {
                            int idx = 26 + node * 3 + ch;
                            cache[idx] = rgb[ch];
                            initialOnActivate[idx] = rgb[ch];
                            known[idx] = true;
                            if (markVerifiedInBackup) verifiedInBackup[idx] = true;
                        }
                    } else {
                        for (int ch = 0; ch < 3; ch++) {
                            int idx = 26 + node * 3 + ch;
                            known[idx] = false;
                            verifiedInBackup[idx] = false;
                        }
                    }
                }
            }
        }

        // Strict fail-closed validator: verifies a reloaded SHA-256 backup contains valid in-range originals
        // for EVERY modifiable parameter of every enabled calibration stage (plus completeness & signal match).
        public static void ValidateBackupCompleteForCalibration(TvBackupRecord b, CalibrationOptions opts, bool isHdr, bool multipoint) {
            ValidateBackupCompleteForCalibration(b, opts, isHdr ? SignalStandard.Hdr10 : SignalStandard.Sdr, multipoint);
        }

        public static void ValidateBackupCompleteForCalibration(TvBackupRecord b, CalibrationOptions opts, SignalStandard signal, bool multipoint) {
            if (b == null || b.Values == null) {
                throw new InvalidOperationException("AutoCal BLOCCATA · backup originale assente o vuoto.");
            }
            if (!TvBackupRecord.IsSupportedSchemaVersion(b.SchemaVersion)) {
                throw new InvalidDataException("AutoCal BLOCCATA · versione schema backup non supportata: v" + b.SchemaVersion + ".");
            }
            if (b.SchemaVersion < 2 || !b.IsComplete || SamsungClient.ComputeMissingExpectedControls(b).Count > 0) {
                throw new InvalidOperationException("AutoCal BLOCCATA · backup formalmente integro (SHA-256 valido) ma INCOMPLETO (fase '" + (b.BackupStage ?? "?") + "').");
            }
            if (b.SchemaVersion >= 3) {
                var idSrc = TvBackupRecord.ParseIdentitySource(b.DeviceIdSource, b.SchemaVersion);
                var modSrc = TvBackupRecord.ParseIdentitySource(b.DeviceModelSource, b.SchemaVersion);
                bool hasTlsAnchor = !string.IsNullOrEmpty(b.CertFingerprint)
                    || (idSrc == IdentitySource.Tls && !string.IsNullOrEmpty(b.DeviceId))
                    || (modSrc == IdentitySource.Tls && !string.IsNullOrEmpty(b.DeviceModel));
                if (!hasTlsAnchor) {
                    throw new InvalidOperationException("AutoCal BLOCCATA · backup privo di identità verificata tramite TLS (solo dati HTTP :8001 non autenticati o assenti).");
                }
            }
            string gm = !string.IsNullOrEmpty(b.GammaMode) ? b.GammaMode : (b.Values.ContainsKey("gammaMode") ? b.Values["gammaMode"] : "");
            SamsungClient.ValidateSignalForCalibration(gm, signal);

            bool needEotf = opts == null || opts.RunEotf;
            bool needWb2 = opts == null || opts.RunWb2;
            bool needWb20 = (opts == null || opts.RunWb20) && multipoint;
            bool needCms = opts == null || opts.RunCms;

            var issues = new List<string>();
            Action<string> checkIntSpec = key => {
                var spec = SamsungProtocol.FindSpec(key);
                string raw;
                if (!b.Values.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) {
                    issues.Add(key + " (mancante)");
                    return;
                }
                int iv;
                if (!TryParseInt(raw, out iv)) {
                    issues.Add(key + " (non numerico: '" + raw + "')");
                    return;
                }
                if (spec != null && (iv < spec.Min || iv > spec.Max)) {
                    issues.Add(key + " (fuori intervallo [" + spec.Min + ".." + spec.Max + "]: " + iv + ")");
                }
            };
            Action<string> checkEnumSpec = key => {
                var spec = SamsungProtocol.FindSpec(key);
                string raw;
                if (!b.Values.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) {
                    issues.Add(key + " (mancante)");
                    return;
                }
                if (spec != null && spec.AllowedValues != null &&
                    !spec.AllowedValues.Any(a => string.Equals(a, raw, StringComparison.OrdinalIgnoreCase))) {
                    issues.Add(key + " (valore non ammesso: '" + raw + "')");
                }
            };

            if (needEotf) {
                checkIntSpec(SamsungClient.GammaKeyForSignal(signal));
                checkIntSpec("brightness");
            }
            if (needWb2) {
                foreach (string k in Wb2Keys) checkIntSpec(k);
            }
            if (needWb20) {
                checkEnumSpec("WB20PointMode");
                checkEnumSpec("WB20P.Interval");
                for (int step = 5; step <= 100; step += 5) {
                    string interval = step.ToString(CultureInfo.InvariantCulture) + "%";
                    int[] rgb;
                    if (b.Wb20Grid == null || !b.Wb20Grid.TryGetValue(interval, out rgb) || rgb == null || rgb.Length != 3) {
                        issues.Add("WB20." + interval + " (mancante)");
                    } else if (rgb[0] < -50 || rgb[0] > 50 || rgb[1] < -50 || rgb[1] > 50 || rgb[2] < -50 || rgb[2] > 50) {
                        issues.Add("WB20." + interval + " (fuori intervallo [-50..50])");
                    }
                }
            }
            if (needCms) {
                checkEnumSpec("colorSpace");
                checkEnumSpec("colorSpace.Color");
                foreach (string ax in CmsAxes) {
                    int[] rgb;
                    if (b.CmsGrid == null || !b.CmsGrid.TryGetValue(ax, out rgb) || rgb == null || rgb.Length != 3) {
                        issues.Add("CMS." + ax + " (mancante)");
                    } else if (rgb[0] < 0 || rgb[0] > 100 || rgb[1] < 0 || rgb[1] > 100 || rgb[2] < 0 || rgb[2] > 100) {
                        issues.Add("CMS." + ax + " (fuori intervallo [0..100])");
                    }
                }
            }

            if (issues.Count > 0) {
                throw new InvalidOperationException("AutoCal BLOCCATA · parametri modificabili senza valore originale valido nel backup verificato: " + string.Join("; ", issues));
            }
        }

        public int MinBound(int index) {
            if (index == 6) return -3;
            if (index == 7) return -5;
            if (index >= 8 && index < 26) return 0;
            return -50;
        }

        public int MaxBound(int index) {
            if (index == 6) return 3;
            if (index == 7) return 5;
            if (index >= 8 && index < 26) return 100;
            return 50;
        }

        public int Bound(int index) { return MaxBound(index); }

        public void SetJournalPath(string path) {
            journalPath = path ?? "";
            PersistJournal(backupIsComplete ? JournalStage.BackupComplete : JournalStage.PreGridProbe);
        }

        // Executes the full crash-safe 6-step pre-calibration sequence BEFORE authorizing any AutoCal write:
        // 1) Persist & verify initial read-only state (incl. initial toggles) on disk;
        // 2) Temporarily activate needed inactive grids (WB20 / CMS);
        // 3) Acquire all real original values;
        // 4) Restore & readback-verify initial toggles/selectors in finally;
        // 5) Persist & SHA-256 verify final complete backup (session journal + context-separated archive);
        // 6) Validate EVERY modifiable control of enabled stages from the reloaded verified on-disk backup.
        public void PrepareForCalibration(CalibrationOptions opts, string journalFilePath, Action<string> log) {
            using (tv.Operation(ct)) PrepareForCalibrationCore(opts, journalFilePath, log);
        }

        void PrepareForCalibrationCore(CalibrationOptions opts, string journalFilePath, Action<string> log) {
            journalPath = journalFilePath ?? journalPath ?? "";
            bool needEotf = opts == null || opts.RunEotf;
            bool needWb2 = opts == null || opts.RunWb2;
            bool needWb20 = (opts == null || opts.RunWb20) && multipoint;
            bool needCms = opts == null || opts.RunCms;

            // Step 0: Pure read-only pre-validation of required base modifiable controls BEFORE touching the TV (0 writes on failure!)
            var preIssues = new List<string>();
            Action<string> preCheckInt = key => {
                var spec = SamsungProtocol.FindSpec(key);
                string raw;
                if (!journalValues.TryGetValue(key, out raw) || string.IsNullOrWhiteSpace(raw)) {
                    preIssues.Add(key + " (mancante)");
                    return;
                }
                int iv;
                if (!TryParseInt(raw, out iv)) {
                    preIssues.Add(key + " (non numerico: '" + raw + "')");
                    return;
                }
                if (spec != null && (iv < spec.Min || iv > spec.Max)) {
                    preIssues.Add(key + " (fuori intervallo [" + spec.Min + ".." + spec.Max + "]: " + iv + ")");
                }
            };
            if (needEotf) {
                preCheckInt(SamsungClient.GammaKeyForSignal(cfg.Standard));
                preCheckInt("brightness");
            }
            if (needWb2) {
                foreach (string k in Wb2Keys) preCheckInt(k);
            }
            if (preIssues.Count > 0) {
                throw new InvalidOperationException("AutoCal BLOCCATA (0 scritture inviate al TV) · parametri base mancanti o fuori intervallo: " + string.Join("; ", preIssues));
            }

            // Explicit opt-in fast path: skips the ~3 min 60-cell WB20 + 18-cell CMS pre-scan while keeping
            // live context check, SHA-256 session journal (BackupSkippedByUser = true), and touched-control rollback.
            if (opts != null && opts.SkipPreCalBackup) {
                if (opts.LightOnly || opts.MapPanelLight || opts.Nits != null) {
                    throw new InvalidOperationException("Salta backup integrale non consentito con regolazione della retroilluminazione.");
                }
                string liveCtx = tv.ReadActiveContext(ct);
                if (!string.Equals(liveCtx, tvContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato prima dell'avvio veloce (" + tvContext + " → " + liveCtx + ").");
                }
                SamsungClient.ValidateSignalForCalibration(gammaMode, cfg.Standard);

                string ctxDirFast = SamsungClient.BuildContextBackupFolder(tvSignalMode, inputSource, pictureMode);
                string reusedPath;
                var reusedRef = TryFindRecentVerifiedContextBackup(ctxDirFast, ct, out reusedPath);
                if (reusedRef != null) {
                    contextBackupPath = reusedPath;
                }

                skipPreCalBackupMode = true;
                backupIsComplete = false;
                verifiedPreCalBackup = null;
                panelLightTouched = panelLightBound = allowPanelLight = allowTargetLight = false;
                for (int i = 0; i < 8; i++) {
                    verifiedInBackup[i] = known[i];
                }
                PersistJournal(JournalStage.BackupSkipped);

                if (log != null) {
                    if (reusedRef != null) {
                        log("AVVISO · Backup integrale pre-AutoCal SALTATO su richiesta utente (modalità veloce, nessuna scansione griglie 60+18) · backup SHA-256 di riferimento disponibile per questo contesto (" +
                            (reusedRef.Timestamp ?? "?") + ") → " + reusedPath);
                    } else {
                        log("AVVISO · Backup integrale pre-AutoCal SALTATO su richiesta utente (modalità veloce, nessun backup integrale in archivio per " +
                            tvContext + "): rollback locale attivo e verificato sui soli controlli modificati.");
                    }
                }
                return;
            }

            skipPreCalBackupMode = false;
            // Capture ALL accessible grids (both WB20 and CMS when exposed by the TV) so the pre-AutoCal backup is truly integral!
            bool readWb20 = needWb20 || journalValues.ContainsKey("WB20PointMode");
            bool readCms = needCms || journalValues.ContainsKey("colorSpace");

            // Step 1-4: CaptureFullWithGrids saves & verifies pre-probe to journalPath FIRST (before any TV toggle!),
            // then acquires active + inactive grids, then restores & verifies original toggles/selectors in finally!
            string preProbeTarget = !string.IsNullOrEmpty(journalPath) ? journalPath : null;
            var captureWatch = System.Diagnostics.Stopwatch.StartNew();
            var fullSnap = tv.CaptureFullWithGrids(true, true, preProbeTarget, ct, null, log, readWb20, readCms);
            captureWatch.Stop();
            observedFullCaptureMs = (int)Math.Min(SamsungClient.MaxRestoreTimeoutMs, captureWatch.ElapsedMilliseconds);
            if (!fullSnap.ContextVerified || !string.Equals(fullSnap.Context, tvContext, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV instabile durante il backup integrale pre-AutoCal.");
            }
            SamsungClient.ValidateSignalForCalibration(fullSnap.GammaMode, cfg.Standard);

            // Step 5: Save & SHA-256 verify final definitive integral backup to BOTH session journal AND context-separated archive
            bool complete = fullSnap.ContextVerified &&
                (!readWb20 || fullSnap.Wb20Grid.Count == 20) &&
                (!readCms || fullSnap.CmsGrid.Count == 6);
            var finalRec = tv.BuildBackupRecord(fullSnap, complete ? "complete" : "incomplete", complete);

            TvBackupRecord verifiedRec = finalRec;
            if (!string.IsNullOrEmpty(journalPath)) {
                verifiedRec = tv.PersistVerifiedBackup(finalRec, journalPath);
            }
            // Context-separated archive: sessioni/verifiche\tv-backups\{SDR|HDR10|HLG}\{Input}\{PictureMode}\
            string ctxDir = SamsungClient.BuildContextBackupFolder(finalRec.SignalMode, finalRec.InputSource, finalRec.PictureMode);
            string tsName = "tv-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".json";
            string ctxFile = Path.Combine(ctxDir, tsName);
            verifiedRec = tv.PersistVerifiedBackup(finalRec, ctxFile);
            contextBackupPath = ctxFile;

            // Step 6: Fail-closed authorization strictly from the RELOADED verified on-disk backup!
            if (!verifiedRec.IsComplete) {
                throw new InvalidOperationException("AutoCal bloccata. Backup incompleto. Verificare " +
                    string.Join(", ", SamsungClient.ComputeMissingExpectedControls(verifiedRec)));
            }
            ValidateBackupCompleteForCalibration(verifiedRec, opts, cfg.Standard, multipoint);
            if (opts != null && opts.ConfirmBaseline != null)
                BeginContinuity(ctxDir, verifiedRec, opts.ConfirmBaseline, log);
            tv.PersistVerifiedBackup(finalRec, Path.Combine(ctxDir, "latest-pre-autocal.json"));

            backupIsComplete = true;
            verifiedPreCalBackup = verifiedRec;
            panelLightTouched = panelLightBound = false;
            allowTargetLight = opts != null && opts.Nits != null && opts.LightOnly && !opts.MapResponse;
            allowPanelLight = allowTargetLight || (opts != null && opts.MapPanelLight && opts.MapResponse && opts.DryRun);
            ApplySnapshotIntoMemory(fullSnap, true);

            if (log != null) {
                log("Backup integrale pre-AutoCal VERIFICATO (Schema v" + verifiedRec.SchemaVersion + " · " + verifiedRec.SignalMode + " · " +
                    verifiedRec.Context + " · " + deviceIdentity.Summary + ") → " + contextBackupPath);
                if (verifiedRec.Unreadable != null && verifiedRec.Unreadable.Count > 0) {
                    log("Parametri non leggibili sul TV (" + verifiedRec.Unreadable.Count + "): " +
                        string.Join(", ", verifiedRec.Unreadable.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)));
                }
                if (verifiedRec.NonRestorable != null && verifiedRec.NonRestorable.Count > 0) {
                    log("Parametri sola lettura / non ripristinabili (" + verifiedRec.NonRestorable.Count + "): " +
                        string.Join(", ", verifiedRec.NonRestorable.Keys.OrderBy(k => k, StringComparer.Ordinal)));
                }
            }
        }

        TvBackupRecord TryFindRecentVerifiedContextBackup(string ctxDir, CancellationToken token, out string foundPath) {
            foundPath = null;
            if (string.IsNullOrEmpty(ctxDir) || !Directory.Exists(ctxDir)) return null;
            var candidates = new List<string>();
            string latest = Path.Combine(ctxDir, "latest-pre-autocal.json");
            if (File.Exists(latest)) candidates.Add(latest);
            try {
                foreach (var f in Directory.GetFiles(ctxDir, "tv-backup-*.json").OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).Take(5)) {
                    candidates.Add(f);
                }
            } catch { }
            foreach (var file in candidates) {
                try {
                    var rec = tv.LoadBackup(file);
                    if (rec == null || !rec.IsComplete || rec.BackupSkippedByUser) continue;
                    tv.ValidateBackupIdentityAndContext(rec, token);
                    foundPath = file;
                    return rec;
                } catch { }
            }
            return null;
        }

        static string FormatJournalStage(JournalStage stage, string detail) {
            string name;
            switch (stage) {
                case JournalStage.PreGridProbe: name = "pre-grid-probe"; break;
                case JournalStage.BackupComplete: name = "backup-complete"; break;
                case JournalStage.Wb20Activating: name = "wb20-activating"; break;
                case JournalStage.Wb20Active: name = "wb20-active"; break;
                case JournalStage.CmsActivating: name = "cms-activating"; break;
                case JournalStage.CmsActive: name = "cms-active"; break;
                case JournalStage.Restoring: name = "restoring"; break;
                case JournalStage.BackupSkipped: name = "backup-skipped-by-user"; break;
                default: name = "incomplete"; break;
            }
            return string.IsNullOrEmpty(detail) ? name : (name + ":" + detail);
        }

        TvBackupRecord BuildSessionBackupRecord(JournalStage opStage, string detail) {
            if (!string.IsNullOrEmpty(initialColorSpace)) journalValues["colorSpace"] = initialColorSpace;
            if (!string.IsNullOrEmpty(initialCmsAxis)) journalValues["colorSpace.Color"] = initialCmsAxis;
            if (!string.IsNullOrEmpty(initialWb20Mode)) journalValues["WB20PointMode"] = initialWb20Mode;
            if (!string.IsNullOrEmpty(initialWb20Interval)) journalValues["WB20P.Interval"] = initialWb20Interval;

            var rec = new TvBackupRecord {
                SchemaVersion = TvBackupRecord.CurrentSchemaVersion,
                Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Ip = tv.Ip,
                DeviceId = deviceIdentity.DeviceId ?? "",
                DeviceIdSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(deviceIdentity.DeviceId) ? IdentitySource.None : deviceIdentity.DeviceIdSource),
                DeviceModel = deviceIdentity.DeviceModel ?? "",
                DeviceModelSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(deviceIdentity.DeviceModel) ? IdentitySource.None : deviceIdentity.ModelSource),
                FirmwareVersion = deviceIdentity.FirmwareVersion ?? "",
                FirmwareSource = TvBackupRecord.FormatIdentitySource(string.IsNullOrEmpty(deviceIdentity.FirmwareVersion) ? IdentitySource.None : deviceIdentity.FirmwareSource),
                CertFingerprint = !string.IsNullOrEmpty(deviceIdentity.CertFingerprint) ? deviceIdentity.CertFingerprint : tv.CertFingerprint,
                SignalMode = tvSignalMode,
                InputSource = inputSource,
                PictureMode = pictureMode,
                GammaMode = gammaMode,
                Context = tvContext,
                JournalState = FormatJournalStage(opStage, detail),
                BackupSkippedByUser = skipPreCalBackupMode,
                Values = new Dictionary<string, string>(journalValues, StringComparer.Ordinal),
                Wb20Grid = journalWb20.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                CmsGrid = journalCms.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                Unreadable = new Dictionary<string, string>(journalUnreadable, StringComparer.Ordinal),
                NonRestorable = new Dictionary<string, string>(journalNonRestorable, StringComparer.Ordinal)
            };
            // Completeness is NEVER deduced from the stage name alone: always validate full control/grid inventory.
            bool inventoryComplete = opStage != JournalStage.PreGridProbe
                && !skipPreCalBackupMode
                && backupIsComplete
                && verifiedPreCalBackup != null
                && SamsungClient.ComputeMissingExpectedControls(rec).Count == 0;
            rec.IsComplete = inventoryComplete;
            rec.BackupStage = inventoryComplete
                ? "complete"
                : (opStage == JournalStage.PreGridProbe ? "pre-grid-probe" : "incomplete");
            rec.Digest = TvBackupRecord.ComputeDigest(rec);
            return rec;
        }

        // Fail-closed write-ahead persistent SHA-256 journal (SchemaVersion=3, backward compatible with SamsungClient.LoadBackup / RestoreBackup).
        // Operational journal state (JournalState) is tracked distinctly from backup inventory completeness (IsComplete / BackupStage).
        void PersistJournal(JournalStage opStage, string detail = null) {
            var rec = BuildSessionBackupRecord(opStage, detail);
            lastJournalDigest = rec.Digest ?? "";
            if (string.IsNullOrEmpty(journalPath)) return;
            var saved = tv.PersistVerifiedBackup(rec, journalPath);
            lastJournalDigest = saved.Digest ?? lastJournalDigest;
        }

        // Activates WB20 or CMS mode BEFORE optimizing those stages. Original values were ALREADY captured and verified
        // in Step 1-6; verifies all channels remain valid and in-range on activation.
        public void PrepareStage(bool enableWb20, bool enableCms, Action<string> log) {
            using (tv.Operation(ct)) PrepareStageCore(enableWb20, enableCms, log);
        }

        void PrepareStageCore(bool enableWb20, bool enableCms, Action<string> log) {
            if (enableWb20 && cache.Length > 26 && !wb20ModeActivated && !string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                if (string.IsNullOrEmpty(initialWb20Mode) || (verifiedPreCalBackup == null && !skipPreCalBackupMode)) {
                    throw new InvalidOperationException("Attivazione WB20 bloccata: stato originale non verificato nel backup.");
                }
                wb20ModeActivated = true; // Write-intent BEFORE mode mutation!
                PersistJournal(JournalStage.Wb20Activating);
                if (!string.Equals(tv.ReadSingleValue("WB20PointMode", ct), "On", StringComparison.OrdinalIgnoreCase)) {
                    tv.WriteVerified("WB20PointMode", "On", tvContext, ct);
                }
                if (string.IsNullOrEmpty(initialWb20Interval)) {
                    initialWb20Interval = tv.ReadSingleValue("WB20P.Interval", ct) ?? "";
                }
                for (int node = 0; node < 20; node++) {
                    string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                    tv.SelectWb20IntervalFast(interval, tvContext, ct);
                    activeWbInterval = interval;
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (!TryParseInt(tv.ReadSingleValue(Wb20ChKeys[ch], ct), out iv) || iv < -50 || iv > 50) {
                            throw new IOException("Lettura WB20 fallita o fuori intervallo su " + interval + " " + Wb20ChKeys[ch]);
                        }
                        int idx = 26 + node * 3 + ch;
                        if (!known[idx]) initialOnActivate[idx] = iv;
                        cache[idx] = iv;
                        known[idx] = true;
                        if (skipPreCalBackupMode) verifiedInBackup[idx] = true;
                        rgb[ch] = initialOnActivate[idx];
                    }
                    if (!journalWb20.ContainsKey(interval)) journalWb20[interval] = rgb;
                }
                if (!string.Equals(tv.ReadActiveContext(ct), tvContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato durante attivazione WB20.");
                }
                PersistJournal(JournalStage.Wb20Active);
                if (log != null) log(skipPreCalBackupMode
                    ? "TV · WB20 attivato per lo stadio (valori originali dei 20 nodi letti e registrati nel journal di sessione)."
                    : "TV · WB20 attivato per lo stadio (valori originali già sigillati nel backup SHA-256).");
            } else if (enableWb20 && cache.Length > 26 && skipPreCalBackupMode && string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                // WB20 was already On when fast mode started: capture all 20 nodes once before solver computes u0Flat.
                if (string.IsNullOrEmpty(initialWb20Interval)) {
                    initialWb20Interval = tv.ReadSingleValue("WB20P.Interval", ct) ?? "";
                }
                for (int node = 0; node < 20; node++) {
                    string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                    if (known[26 + node * 3] && known[26 + node * 3 + 1] && known[26 + node * 3 + 2] &&
                        verifiedInBackup[26 + node * 3] && verifiedInBackup[26 + node * 3 + 1] && verifiedInBackup[26 + node * 3 + 2]) continue;
                    tv.SelectWb20IntervalFast(interval, tvContext, ct);
                    activeWbInterval = interval;
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (!TryParseInt(tv.ReadSingleValue(Wb20ChKeys[ch], ct), out iv) || iv < -50 || iv > 50) {
                            throw new IOException("Lettura WB20 fallita o fuori intervallo su " + interval + " " + Wb20ChKeys[ch]);
                        }
                        int idx = 26 + node * 3 + ch;
                        if (!known[idx]) initialOnActivate[idx] = iv;
                        cache[idx] = iv;
                        known[idx] = true;
                        verifiedInBackup[idx] = true;
                        rgb[ch] = initialOnActivate[idx];
                    }
                    if (!journalWb20.ContainsKey(interval)) journalWb20[interval] = rgb;
                }
                PersistJournal(JournalStage.Wb20Active);
            }
            if (enableCms && !cmsModeActivated && !string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                if (string.IsNullOrEmpty(initialColorSpace) || (verifiedPreCalBackup == null && !skipPreCalBackupMode)) {
                    throw new InvalidOperationException("Attivazione CMS bloccata: stato originale non verificato nel backup.");
                }
                cmsModeActivated = true; // Write-intent BEFORE mode mutation!
                PersistJournal(JournalStage.CmsActivating);
                if (!string.Equals(tv.ReadSingleValue("colorSpace", ct), "Custom", StringComparison.OrdinalIgnoreCase)) {
                    tv.WriteVerified("colorSpace", "Custom", tvContext, ct);
                }
                if (string.IsNullOrEmpty(initialCmsAxis)) {
                    initialCmsAxis = tv.ReadSingleValue("colorSpace.Color", ct) ?? "";
                }
                for (int ax = 0; ax < 6; ax++) {
                    if (!string.Equals(tv.ReadSingleValue("colorSpace.Color", ct), CmsAxes[ax], StringComparison.OrdinalIgnoreCase)) {
                        tv.WriteVerified("colorSpace.Color", CmsAxes[ax], tvContext, ct);
                    }
                    activeCmsAxis = CmsAxes[ax];
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (!TryParseInt(tv.ReadSingleValue(CmsChKeys[ch], ct), out iv) || iv < 0 || iv > 100) {
                            throw new IOException("Lettura CMS fallita o fuori intervallo su " + CmsAxes[ax] + " " + CmsChKeys[ch]);
                        }
                        int idx = 8 + ax * 3 + ch;
                        if (!known[idx]) initialOnActivate[idx] = iv;
                        cache[idx] = iv;
                        known[idx] = true;
                        if (skipPreCalBackupMode) verifiedInBackup[idx] = true;
                        rgb[ch] = initialOnActivate[idx];
                    }
                    if (!journalCms.ContainsKey(CmsAxes[ax])) journalCms[CmsAxes[ax]] = rgb;
                }
                PersistJournal(JournalStage.CmsActive);
                if (log != null) log(skipPreCalBackupMode
                    ? "TV · CMS Custom attivato per lo stadio (valori originali dei 6 assi letti e registrati nel journal di sessione)."
                    : "TV · CMS Custom attivato per lo stadio (valori originali già sigillati nel backup SHA-256).");
            } else if (enableCms && skipPreCalBackupMode && string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                if (string.IsNullOrEmpty(initialCmsAxis)) {
                    initialCmsAxis = tv.ReadSingleValue("colorSpace.Color", ct) ?? "";
                }
                for (int ax = 0; ax < 6; ax++) {
                    if (known[8 + ax * 3] && known[8 + ax * 3 + 1] && known[8 + ax * 3 + 2] &&
                        verifiedInBackup[8 + ax * 3] && verifiedInBackup[8 + ax * 3 + 1] && verifiedInBackup[8 + ax * 3 + 2]) continue;
                    if (!string.Equals(tv.ReadSingleValue("colorSpace.Color", ct), CmsAxes[ax], StringComparison.OrdinalIgnoreCase)) {
                        tv.WriteVerified("colorSpace.Color", CmsAxes[ax], tvContext, ct);
                    }
                    activeCmsAxis = CmsAxes[ax];
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (!TryParseInt(tv.ReadSingleValue(CmsChKeys[ch], ct), out iv) || iv < 0 || iv > 100) {
                            throw new IOException("Lettura CMS fallita o fuori intervallo su " + CmsAxes[ax] + " " + CmsChKeys[ch]);
                        }
                        int idx = 8 + ax * 3 + ch;
                        if (!known[idx]) initialOnActivate[idx] = iv;
                        cache[idx] = iv;
                        known[idx] = true;
                        verifiedInBackup[idx] = true;
                        rgb[ch] = initialOnActivate[idx];
                    }
                    if (!journalCms.ContainsKey(CmsAxes[ax])) journalCms[CmsAxes[ax]] = rgb;
                }
                PersistJournal(JournalStage.CmsActive);
            }
        }

        // Fast live read of WB2pt, active gamma, and shadow detail directly from TV so Transaction.Check() detects
        // external remote-control edits on real hardware instead of trusting in-memory cache!
        public int[] RestoredSnapshot { get; private set; }
        internal int? OverrideRestoreBudgetMs { get; set; }
        internal int? OverrideVerifyBudgetMs { get; set; }
        internal DateTimeOffset? LastVerifyPhaseStartedUtc { get; private set; }
        internal DateTimeOffset? LastRestorePhaseEndedUtc { get; private set; }

        public string AuthoritativeBackupPath {
            get {
                if (!string.IsNullOrEmpty(contextBackupPath) && File.Exists(contextBackupPath)) return contextBackupPath;
                if (!string.IsNullOrEmpty(journalPath) && File.Exists(journalPath)) return journalPath;
                return !string.IsNullOrEmpty(contextBackupPath) ? contextBackupPath : (journalPath ?? "");
            }
        }

        // Direct safe recovery path from the verified on-disk pre-calibration backup (bypasses any divergent in-memory targets).
        public int RecoverFromVerifiedBackup(Action<string> log, Action<string> progress = null) {
            string path = AuthoritativeBackupPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
                throw new InvalidOperationException("Nessun file di backup verificato trovato su disco per il recupero.");
            }
            return tv.RestoreBackup(path, CancellationToken.None, log, progress);
        }

        int OriginalFromVerifiedBackup(TvBackupRecord backup, int index) {
            if (backup == null) throw new ArgumentNullException("backup");
            if (index < 6) {
                string raw;
                int iv;
                if (backup.Values == null || !backup.Values.TryGetValue(Wb2Keys[index], out raw) ||
                    !TryParseInt(raw, out iv) || iv < MinBound(index) || iv > MaxBound(index)) {
                    throw new InvalidDataException("Backup verificato privo di valore valido per " + Wb2Keys[index] + ".");
                }
                return iv;
            }
            if (index == 6) {
                string raw;
                int iv;
                if (backup.Values == null || !backup.Values.TryGetValue(gammaKey, out raw) ||
                    !TryParseInt(raw, out iv) || iv < MinBound(6) || iv > MaxBound(6)) {
                    throw new InvalidDataException("Backup verificato privo di valore valido per " + gammaKey + ".");
                }
                return iv;
            }
            if (index == 7) {
                string raw;
                int iv;
                if (backup.Values == null || !backup.Values.TryGetValue("brightness", out raw) ||
                    !TryParseInt(raw, out iv) || iv < MinBound(7) || iv > MaxBound(7)) {
                    throw new InvalidDataException("Backup verificato privo di valore valido per brightness.");
                }
                return iv;
            }
            if (index < 26) {
                int ax = (index - 8) / 3;
                int ch = (index - 8) % 3;
                int[] rgb;
                if (backup.CmsGrid == null || !backup.CmsGrid.TryGetValue(CmsAxes[ax], out rgb) || rgb == null || rgb.Length != 3 ||
                    rgb[ch] < MinBound(index) || rgb[ch] > MaxBound(index)) {
                    throw new InvalidDataException("Backup verificato privo di valore valido per CMS " + CmsAxes[ax] + " " + CmsChKeys[ch] + ".");
                }
                return rgb[ch];
            }
            int node = (index - 26) / 3;
            int wch = (index - 26) % 3;
            string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
            int[] wrgb;
            if (backup.Wb20Grid == null || !backup.Wb20Grid.TryGetValue(interval, out wrgb) || wrgb == null || wrgb.Length != 3 ||
                wrgb[wch] < MinBound(index) || wrgb[wch] > MaxBound(index)) {
                throw new InvalidDataException("Backup verificato privo di valore valido per WB20 " + interval + " " + Wb20ChKeys[wch] + ".");
            }
            return wrgb[wch];
        }

        public int[] Snapshot() { using (tv.Operation(ct)) return ReadSnapshot(ct); }

        int[] ReadSnapshot(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            // The grids retain their per-node journal. Never substitute cached base controls.
            var snap = (int[])cache.Clone();
            var wb = tv.ReadWb2Point(token);
            for (int i = 0; i < 6; i++) {
                string raw;
                wb.TryGetValue(Wb2Keys[i], out raw);
                snap[i] = RequireValue(Wb2Keys[i], raw);
            }
            snap[6] = RequireValue(gammaKey, tv.ReadSingleValue(gammaKey, token));
            snap[7] = RequireValue("brightness", tv.ReadSingleValue("brightness", token));
            if (panelLightBound && RequireValue("backlight", tv.ReadSingleValue("backlight", token)) != panelLightCurrent)
                throw new IOException("Retroilluminazione variata durante la mappa.");
            token.ThrowIfCancellationRequested();
            return snap;
        }

        static int RequireValue(string key, string raw) {
            var spec = SamsungProtocol.FindSpec(key);
            int value;
            if (spec == null || !TryParseInt(raw, out value) || value < spec.Min || value > spec.Max)
                throw new IOException("Lettura TV mancante o fuori scala (" + key + "). Operazione interrotta.");
            return value;
        }

        void EnsureCmsAxisKnown(int ax, CancellationToken token) {
            string axis = CmsAxes[ax];
            string liveMode = tv.ReadSingleValue("colorSpace", token);
            bool modeWasCustom = string.Equals(liveMode, "Custom", StringComparison.OrdinalIgnoreCase);
            if (!modeWasCustom || activeCmsAxis != axis || !string.Equals(tv.ReadSingleValue("colorSpace.Color", token), axis, StringComparison.OrdinalIgnoreCase)) {
                if (!modeWasCustom) {
                    if (!string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                        cmsModeActivated = true; // Write-intent BEFORE mode write!
                        PersistJournal(JournalStage.CmsActivating, axis);
                    }
                    tv.WriteVerified("colorSpace", "Custom", tvContext, token);
                }
                if (string.IsNullOrEmpty(initialCmsAxis)) {
                    initialCmsAxis = tv.ReadSingleValue("colorSpace.Color", token) ?? "";
                }
                if (!string.Equals(tv.ReadSingleValue("colorSpace.Color", token), axis, StringComparison.OrdinalIgnoreCase)) {
                    tv.WriteVerified("colorSpace.Color", axis, tvContext, token);
                }
                activeCmsAxis = axis;
            }
            bool needLazyRead = skipPreCalBackupMode && (!known[8 + ax * 3] || !verifiedInBackup[8 + ax * 3] ||
                !known[8 + ax * 3 + 1] || !verifiedInBackup[8 + ax * 3 + 1] || !known[8 + ax * 3 + 2] || !verifiedInBackup[8 + ax * 3 + 2]);
            if (needLazyRead) {
                int[] rgb = new int[3];
                for (int ch = 0; ch < 3; ch++) {
                    int iv;
                    if (!TryParseInt(tv.ReadSingleValue(CmsChKeys[ch], token), out iv) || iv < 0 || iv > 100) {
                        throw new IOException("Lettura CMS fallita o fuori intervallo su " + axis + " " + CmsChKeys[ch]);
                    }
                    int idx = 8 + ax * 3 + ch;
                    if (!known[idx]) initialOnActivate[idx] = iv;
                    cache[idx] = iv;
                    known[idx] = true;
                    verifiedInBackup[idx] = true;
                    rgb[ch] = initialOnActivate[idx];
                }
                if (!journalCms.ContainsKey(axis)) journalCms[axis] = rgb;
                PersistJournal(JournalStage.CmsActive, axis);
            }
            for (int ch = 0; ch < 3; ch++) {
                int idx = 8 + ax * 3 + ch;
                if (!known[idx] || !verifiedInBackup[idx]) {
                    throw new InvalidOperationException("Scrittura CMS bloccata: valore originale non salvato/verificato per " + axis + " " + CmsChKeys[ch]);
                }
            }
        }

        void EnsureWb20NodeKnown(int node, CancellationToken token) {
            string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
            string liveMode = tv.ReadSingleValue("WB20PointMode", token);
            bool modeWasOn = string.Equals(liveMode, "On", StringComparison.OrdinalIgnoreCase);
            if (!modeWasOn || activeWbInterval != interval || !string.Equals(tv.ReadSingleValue("WB20P.Interval", token), interval, StringComparison.OrdinalIgnoreCase)) {
                if (!modeWasOn) {
                    if (!string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                        wb20ModeActivated = true; // Write-intent BEFORE mode write!
                        PersistJournal(JournalStage.Wb20Activating, interval);
                    }
                    tv.WriteVerified("WB20PointMode", "On", tvContext, token);
                }
                if (string.IsNullOrEmpty(initialWb20Interval)) {
                    initialWb20Interval = tv.ReadSingleValue("WB20P.Interval", token) ?? "";
                }
                if (!string.Equals(tv.ReadSingleValue("WB20P.Interval", token), interval, StringComparison.OrdinalIgnoreCase)) {
                    tv.SelectWb20IntervalFast(interval, tvContext, token);
                }
                activeWbInterval = interval;
            }
            bool needLazyRead = skipPreCalBackupMode && (!known[26 + node * 3] || !verifiedInBackup[26 + node * 3] ||
                !known[26 + node * 3 + 1] || !verifiedInBackup[26 + node * 3 + 1] || !known[26 + node * 3 + 2] || !verifiedInBackup[26 + node * 3 + 2]);
            if (needLazyRead) {
                int[] rgb = new int[3];
                for (int ch = 0; ch < 3; ch++) {
                    int iv;
                    if (!TryParseInt(tv.ReadSingleValue(Wb20ChKeys[ch], token), out iv) || iv < -50 || iv > 50) {
                        throw new IOException("Lettura WB20 fallita o fuori intervallo su " + interval + " " + Wb20ChKeys[ch]);
                    }
                    int idx = 26 + node * 3 + ch;
                    if (!known[idx]) initialOnActivate[idx] = iv;
                    cache[idx] = iv;
                    known[idx] = true;
                    verifiedInBackup[idx] = true;
                    rgb[ch] = initialOnActivate[idx];
                }
                if (!journalWb20.ContainsKey(interval)) journalWb20[interval] = rgb;
                PersistJournal(JournalStage.Wb20Active, interval);
            }
            for (int ch = 0; ch < 3; ch++) {
                int idx = 26 + node * 3 + ch;
                if (!known[idx] || !verifiedInBackup[idx]) {
                    throw new InvalidOperationException("Scrittura WB20 bloccata: valore originale non salvato/verificato per " + interval + " " + Wb20ChKeys[ch]);
                }
            }
        }

        public void Change(int index, int value) {
            using (tv.Operation(ct)) ChangeCore(index, value);
        }

        void ChangeCore(int index, int value) {
            if (value < MinBound(index) || value > MaxBound(index)) throw new ArgumentOutOfRangeException("value");
            if (verifiedPreCalBackup == null && !skipPreCalBackupMode) {
                throw new InvalidOperationException("Scrittura TV BLOCCATA · valore originale non acquisito, salvato e verificato per " + VirtualTv.Label(index) + ".");
            }
            if (index < 8 && (!known[index] || !verifiedInBackup[index])) {
                throw new InvalidOperationException("Scrittura TV BLOCCATA · valore originale non acquisito, salvato e verificato per " + VirtualTv.Label(index) + ".");
            }
            ct.ThrowIfCancellationRequested();

            if (index < 6) {
                if (cache[index] == value) return;
                touched[index] = true; // Record write-intent BEFORE sending RPC (covers drop-after-write!)
                tv.WriteVerified(Wb2Keys[index], value, tvContext, ct, null, cache[index]);
            } else if (index == 6) {
                if (cache[index] == value) return;
                touched[index] = true;
                tv.WriteVerified(gammaKey, value, tvContext, ct, null, cache[index]);
            } else if (index == 7) {
                if (cache[index] == value) return;
                touched[index] = true;
                tv.WriteVerified("brightness", value, tvContext, ct, null, cache[index]);
            } else if (index < 26) {
                int ax = (index - 8) / 3;
                EnsureCmsAxisKnown(ax, ct);
                int liveCur = touched[index] ? cache[index] : initialOnActivate[index];
                touched[index] = true;
                if (liveCur != value) tv.WriteVerified(CmsChKeys[(index - 8) % 3], value, tvContext, ct, CmsAxes[ax], liveCur);
            } else {
                int node = (index - 26) / 3; // 0..19 => 5%..100%
                EnsureWb20NodeKnown(node, ct);
                int liveCur = touched[index] ? cache[index] : initialOnActivate[index];
                touched[index] = true;
                if (liveCur != value) tv.WriteVerified(Wb20ChKeys[(index - 26) % 3], value, tvContext, ct, activeWbInterval, liveCur);
            }
            cache[index] = value;
        }

        int IBatchControls.ChangeWb20Node(int node, int? targetR, int? targetG, int? targetB) {
            using (tv.Operation(ct)) return ChangeWb20NodeCore(node, targetR, targetG, targetB);
        }

        int ChangeWb20NodeCore(int node, int? targetR, int? targetG, int? targetB) {
            if (node < 0 || node >= 20 || 26 + node * 3 + 2 >= cache.Length)
                throw new ArgumentOutOfRangeException("node");
            if (verifiedPreCalBackup == null && !skipPreCalBackupMode)
                throw new InvalidOperationException("Scrittura WB20 BLOCCATA · backup originale non verificato.");
            ct.ThrowIfCancellationRequested();

            int?[] req = { targetR, targetG, targetB };
            for (int ch = 0; ch < 3; ch++) {
                if (!req[ch].HasValue) continue;
                int idx = 26 + node * 3 + ch;
                if (req[ch].Value < MinBound(idx) || req[ch].Value > MaxBound(idx))
                    throw new ArgumentOutOfRangeException("value");
            }
            string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";

            // Ensure WB20PointMode is On without rewriting when already verified On, and lazily read node if SkipPreCalBackup.
            bool needLazy = skipPreCalBackupMode && (!known[26 + node * 3] || !verifiedInBackup[26 + node * 3] ||
                !known[26 + node * 3 + 1] || !verifiedInBackup[26 + node * 3 + 1] ||
                !known[26 + node * 3 + 2] || !verifiedInBackup[26 + node * 3 + 2]);
            if (needLazy || (!wb20ModeActivated && !string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase))) {
                EnsureWb20NodeKnown(node, ct);
            } else {
                for (int ch = 0; ch < 3; ch++) {
                    int idx = 26 + node * 3 + ch;
                    if (!known[idx] || !verifiedInBackup[idx]) {
                        throw new InvalidOperationException("Scrittura WB20 bloccata: valore originale non salvato/verificato per " + interval + " " + Wb20ChKeys[ch]);
                    }
                }
            }

            var eff = new int?[3];
            var expectedBefore = new int?[3];
            bool anyChange = false;
            for (int ch = 0; ch < 3; ch++) {
                if (!req[ch].HasValue) continue;
                int idx = 26 + node * 3 + ch;
                int liveCur = touched[idx] ? cache[idx] : initialOnActivate[idx];
                if (liveCur == req[ch].Value) continue;
                eff[ch] = req[ch].Value;
                expectedBefore[ch] = liveCur;
                anyChange = true;
            }
            if (!anyChange) return 0;

            // Record write-intent on ALL modified channels BEFORE sending any RPC!
            for (int ch = 0; ch < 3; ch++) {
                if (eff[ch].HasValue) touched[26 + node * 3 + ch] = true;
            }
            int wrote;
            try {
                wrote = tv.WriteWb20NodeVerified(interval, eff[0], eff[1], eff[2], expectedBefore, tvContext, ct);
            } catch {
                activeWbInterval = "";
                throw;
            }
            activeWbInterval = interval;
            for (int ch = 0; ch < 3; ch++) {
                if (eff[ch].HasValue) cache[26 + node * 3 + ch] = eff[ch].Value;
            }
            return wrote;
        }

        int IBatchControls.ChangeWb2Batch(int?[] targets6) {
            using (tv.Operation(ct)) return ChangeWb2BatchCore(targets6);
        }

        int ChangeWb2BatchCore(int?[] targets6) {
            if (targets6 == null || targets6.Length != 6) throw new ArgumentException("Attesi 6 canali WB2.");
            if (verifiedPreCalBackup == null && !skipPreCalBackupMode)
                throw new InvalidOperationException("Scrittura WB2 BLOCCATA · backup originale non verificato.");
            ct.ThrowIfCancellationRequested();

            var eff = new int?[6];
            var expectedBefore = new int?[6];
            bool anyChange = false;
            for (int k = 0; k < 6; k++) {
                if (!targets6[k].HasValue) continue;
                int v = targets6[k].Value;
                if (v < MinBound(k) || v > MaxBound(k)) throw new ArgumentOutOfRangeException("value");
                if (!known[k] || !verifiedInBackup[k])
                    throw new InvalidOperationException("Scrittura WB2 BLOCCATA · valore originale non verificato per " + Wb2Keys[k]);
                if (cache[k] == v) continue;
                eff[k] = v;
                expectedBefore[k] = cache[k];
                anyChange = true;
            }
            if (!anyChange) return 0;

            // Record write-intent on ALL modified WB2 channels BEFORE sending the single batch RPC!
            for (int k = 0; k < 6; k++) {
                if (eff[k].HasValue) touched[k] = true;
            }
            int wrote = tv.WriteWb2BatchVerified(eff, expectedBefore, tvContext, ct);
            for (int k = 0; k < 6; k++) {
                if (eff[k].HasValue) cache[k] = eff[k].Value;
            }
            return wrote;
        }

        // Hardware-safe atomic rollback using FRESH independent SEQUENTIAL operation-sized CancellationTokens
        // (restore budget first, then verify budget starting ONLY when verification begins),
        // single authoritative source of truth (verifiedPreCalBackup), honest NotAttempted vs Interrupted reporting,
        // preserved selector/toggle cleanup, and mandatory integral before/after certification!
        public void RestoreState(int[] targetValues, Action<string> log) {
            panelLightBound = allowPanelLight = false;
            RestoredSnapshot = null;
            LastRestorePhaseEndedUtc = null;
            LastVerifyPhaseStartedUtc = null;
            if (targetValues == null || targetValues.Length < 8) {
                throw new InvalidDataException("Array valori originali incompleto per il ripristino.");
            }

            string verPath = string.IsNullOrEmpty(journalPath) ? null : Path.Combine(Path.GetDirectoryName(journalPath), "restore-verification.json");
            string recoveryFile = AuthoritativeBackupPath;
            string recoveryAdvice = string.IsNullOrEmpty(recoveryFile)
                ? "Ripristinare dal backup verificato pre-AutoCal (pulsante 'Ripristina Backup')."
                : ("Utilizzare 'Ripristina Backup' (o RecoverFromVerifiedBackup) dal file verificato su disco: " + recoveryFile);

            // 0) Single source of truth & pre-write consistency check BEFORE sending a single RPC!
            int[] authoritative = new int[cache.Length];
            if (verifiedPreCalBackup != null) {
                var divergences = new List<string>();
                for (int i = 0; i < 8; i++) {
                    int fromBackup = OriginalFromVerifiedBackup(verifiedPreCalBackup, i);
                    authoritative[i] = fromBackup;
                    if (targetValues[i] != fromBackup) {
                        divergences.Add(VirtualTv.Label(i) + ": targetValues=" + targetValues[i] + " vs backup verificato=" + fromBackup);
                    }
                }
                for (int i = 8; i < cache.Length; i++) {
                    if (known[i] || touched[i]) {
                        int fromBackup = OriginalFromVerifiedBackup(verifiedPreCalBackup, i);
                        authoritative[i] = fromBackup;
                        if (known[i] && initialOnActivate[i] != fromBackup) {
                            divergences.Add(VirtualTv.Label(i) + ": initialOnActivate=" + initialOnActivate[i] + " vs backup verificato=" + fromBackup);
                        }
                        if (targetValues.Length > i && known[i] && targetValues[i] != fromBackup) {
                            divergences.Add(VirtualTv.Label(i) + ": targetValues=" + targetValues[i] + " vs backup verificato=" + fromBackup);
                        }
                    }
                }
                if (divergences.Count > 0) {
                    tv.InvalidateRestore();
                    var divRep = new RestoreVerificationReport {
                        Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                        Context = tvContext,
                        SignalMode = tvSignalMode,
                        DeviceId = verifiedPreCalBackup.DeviceId ?? "",
                        DeviceModel = verifiedPreCalBackup.DeviceModel ?? "",
                        Level = RestoreCertificationLevel.NotCertified,
                        LevelName = "NotCertified",
                        Certified = false,
                        FullCertified = false,
                        Mismatches = divergences,
                        RecoveryGuidance = "Nessuna scrittura inviata al TV. " + recoveryAdvice,
                        Summary = "ROLLBACK BLOCCATO PRIMA DELLE SCRITTURE · discordanza tra stato in memoria e backup verificato (" + divergences.Count + " divergenze)."
                    };
                    tv.PublishVerification(divRep, verPath, log);
                    throw new InvalidOperationException("Rollback incoerente tra stato in memoria e backup verificato (" +
                        string.Join("; ", divergences) + "). Nessuna scrittura inviata al TV. " + recoveryAdvice);
                }
            } else if (skipPreCalBackupMode) {
                var divergences = new List<string>();
                for (int i = 0; i < 8; i++) {
                    authoritative[i] = initialOnActivate[i];
                    if (known[i] && targetValues[i] != initialOnActivate[i]) {
                        divergences.Add(VirtualTv.Label(i) + ": targetValues=" + targetValues[i] + " vs stato iniziale sessione=" + initialOnActivate[i]);
                    }
                }
                if (divergences.Count > 0) {
                    tv.InvalidateRestore();
                    throw new InvalidOperationException("Rollback incoerente in modalità veloce (" + string.Join("; ", divergences) + "). Nessuna scrittura inviata al TV.");
                }
                for (int i = 8; i < cache.Length; i++) authoritative[i] = initialOnActivate[i];
            } else {
                for (int i = 0; i < 8; i++) authoritative[i] = targetValues[i];
                for (int i = 8; i < cache.Length; i++) authoritative[i] = initialOnActivate[i];
            }

            int touchedBase = panelLightTouched ? 1 : 0;
            for (int i = 0; i < 8 && i < touched.Length; i++) if (touched[i]) touchedBase++;
            int touchedCmsAxes = 0;
            for (int ax = 0; ax < 6; ax++) {
                if ((8 + ax * 3 + 2 < touched.Length) && (touched[8 + ax * 3] || touched[8 + ax * 3 + 1] || touched[8 + ax * 3 + 2])) touchedCmsAxes++;
            }
            int touchedWb20Nodes = 0;
            for (int node = 0; node < 20 && 26 + node * 3 + 2 < touched.Length; node++) {
                if (touched[26 + node * 3] || touched[26 + node * 3 + 1] || touched[26 + node * 3 + 2]) touchedWb20Nodes++;
            }
            int verifyBase = (verifiedPreCalBackup != null && verifiedPreCalBackup.Values != null) ? verifiedPreCalBackup.Values.Count : Math.Max(22, journalValues.Count);
            int verifyWb20 = (verifiedPreCalBackup != null && verifiedPreCalBackup.Wb20Grid != null) ? verifiedPreCalBackup.Wb20Grid.Count : journalWb20.Count;
            int verifyCms = (verifiedPreCalBackup != null && verifiedPreCalBackup.CmsGrid != null) ? verifiedPreCalBackup.CmsGrid.Count : journalCms.Count;

            // Operation-sized independent budgets: restore writes sized on touched items, verify sized on full backup inventory
            // and auto-adapted to the actual CaptureFullWithGrids duration measured on this TV/LAN.
            int restoreBudgetMs = OverrideRestoreBudgetMs ?? SamsungClient.ComputeRestorePhaseTimeoutMs(touchedBase, touchedWb20Nodes, touchedCmsAxes);
            int verifyBudgetMs = OverrideVerifyBudgetMs ?? SamsungClient.ComputeVerifyPhaseTimeoutMs(verifyBase, verifyWb20, verifyCms, observedFullCaptureMs);

            var errors = new List<string>();
            var notAttempted = new List<string>();
            var interrupted = new List<string>();
            bool cancelled = false;

            using (var restoreCts = new CancellationTokenSource(restoreBudgetMs))
            using (tv.Operation(restoreCts.Token)) {
                CancellationToken rct = restoreCts.Token;
                tv.InvalidateRestore();
                if (verifiedPreCalBackup != null) {
                    tv.ValidateBackupIdentityAndContext(verifiedPreCalBackup, rct);
                } else {
                    string liveCtx = tv.ReadActiveContext(rct);
                    if (!string.Equals(liveCtx, tvContext, StringComparison.OrdinalIgnoreCase)) {
                        throw new IOException("Contesto TV cambiato prima del ripristino (" + tvContext + " → " + liveCtx + "). Ripristino interrotto per sicurezza.");
                    }
                }

                Action<string, Action> safeStep = (label, op) => {
                    if (rct.IsCancellationRequested) {
                        notAttempted.Add(label);
                        cancelled = true;
                        return;
                    }
                    try {
                        op();
                    } catch (OperationCanceledException) {
                        // Operation was already in-flight: an RPC/write may already have reached the TV.
                        interrupted.Add(label);
                        cancelled = true;
                        if (log != null) log("Ripristino interrotto durante " + label + " (possibile scrittura già inviata al TV).");
                    } catch (Exception ex) {
                        string msg = label + ": " + ex.Message;
                        errors.Add(msg);
                        if (log != null) log("Ripristino avviso · " + msg);
                    }
                };

                // Helper for selector/toggle cleanup: NEVER sacrificed when restoreBudgetMs expires; falls back to bounded GridFinallyTimeoutMs.
                Action<string, Action<CancellationToken>> cleanupStep = (label, op) => {
                    if (!rct.IsCancellationRequested) {
                        try {
                            op(rct);
                            return;
                        } catch (OperationCanceledException) {
                            cancelled = true;
                            // Fall through to dedicated bounded cleanup token so toggles/selectors are not abandoned!
                        } catch (Exception ex) {
                            string msg = label + ": " + ex.Message;
                            errors.Add(msg);
                            if (log != null) log("Ripristino avviso · " + msg);
                            return;
                        }
                    }
                    using (var cleanCts = new CancellationTokenSource(SamsungClient.GridFinallyTimeoutMs)) {
                        try {
                            op(cleanCts.Token);
                        } catch (OperationCanceledException) {
                            interrupted.Add(label);
                            cancelled = true;
                            if (log != null) log("Ripristino selettore/toggle interrotto su " + label + ".");
                        } catch (Exception ex) {
                            string msg = label + ": " + ex.Message;
                            errors.Add(msg);
                            if (log != null) log("Ripristino avviso · " + msg);
                        }
                    }
                };

                if (panelLightTouched) {
                    safeStep("backlight", () => {
                        bool wrote;
                        tv.WriteVerifiedIdempotentWithRetry("backlight", panelLightOriginal, tvContext, rct, log, out wrote);
                        panelLightCurrent = panelLightOriginal;
                        if (wrote && log != null) log("TV · ripristino Backlight → " + panelLightOriginal);
                    });
                }

                // 1) Base WB 2pt, EOTF & Shadow Detail — authoritative values from verified backup, honest cancellation accounting
                for (int i = 0; i < 6; i++) {
                    if (!touched[i] || !known[i]) continue;
                    if (rct.IsCancellationRequested) {
                        notAttempted.Add(Wb2Keys[i]);
                        cancelled = true;
                        continue;
                    }
                    int tgt = authoritative[i];
                    int idx = i;
                    safeStep(Wb2Keys[idx], () => {
                        bool wrote;
                        tv.WriteVerifiedIdempotentWithRetry(Wb2Keys[idx], tgt, tvContext, rct, log, out wrote);
                        if (wrote && log != null) log("TV · ripristino " + Wb2Keys[idx] + " → " + tgt);
                        cache[idx] = tgt;
                    });
                }
                if (touched[6] && known[6]) {
                    if (rct.IsCancellationRequested) {
                        notAttempted.Add(gammaKey);
                        cancelled = true;
                    } else {
                        int tgt = authoritative[6];
                        safeStep(gammaKey, () => {
                            bool wrote;
                            tv.WriteVerifiedIdempotentWithRetry(gammaKey, tgt, tvContext, rct, log, out wrote);
                            if (wrote && log != null) log("TV · ripristino " + gammaKey + " → " + tgt);
                            cache[6] = tgt;
                        });
                    }
                }
                if (touched[7] && known[7]) {
                    if (rct.IsCancellationRequested) {
                        notAttempted.Add("brightness");
                        cancelled = true;
                    } else {
                        int tgt = authoritative[7];
                        safeStep("brightness", () => {
                            bool wrote;
                            tv.WriteVerifiedIdempotentWithRetry("brightness", tgt, tvContext, rct, log, out wrote);
                            if (wrote && log != null) log("TV · ripristino brightness → " + tgt);
                            cache[7] = tgt;
                        });
                    }
                }

                // 2) CMS 6-Axis touched channels + preserved colorSpace.Color & original colorSpace toggle restoration
                bool anyCmsTouched = cmsModeActivated;
                for (int i = 8; i < 26; i++) if (touched[i]) anyCmsTouched = true;
                if (anyCmsTouched) {
                    for (int ax = 0; ax < 6; ax++) {
                        bool axTouched = false;
                        for (int ch = 0; ch < 3; ch++) if (touched[8 + ax * 3 + ch]) axTouched = true;
                        if (!axTouched) continue;
                        if (rct.IsCancellationRequested) {
                            notAttempted.Add("CMS " + CmsAxes[ax]);
                            cancelled = true;
                            continue;
                        }
                        int axisIdx = ax;
                        safeStep("CMS " + CmsAxes[axisIdx], () => {
                            bool wMode, wAx;
                            tv.WriteVerifiedIdempotentWithRetry("colorSpace", "Custom", tvContext, rct, log, out wMode);
                            tv.WriteVerifiedIdempotentWithRetry("colorSpace.Color", CmsAxes[axisIdx], tvContext, rct, log, out wAx);
                            activeCmsAxis = CmsAxes[axisIdx];
                            for (int ch = 0; ch < 3; ch++) {
                                rct.ThrowIfCancellationRequested();
                                int idx = 8 + axisIdx * 3 + ch;
                                if (!touched[idx] || !known[idx]) continue;
                                int tgt = authoritative[idx];
                                bool wrote;
                                tv.WriteVerifiedIdempotentWithRetry(CmsChKeys[ch], tgt, tvContext, rct, log, out wrote, CmsAxes[axisIdx]);
                                if (wrote && log != null) log("TV · ripristino CMS " + CmsAxes[axisIdx] + " " + CmsChKeys[ch] + " → " + tgt);
                                cache[idx] = tgt;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialCmsAxis) && CmsAxes.Any(a => string.Equals(a, initialCmsAxis, StringComparison.OrdinalIgnoreCase))) {
                        cleanupStep("colorSpace.Color", tok => {
                            string liveMode = tv.ReadSingleValue("colorSpace", tok);
                            if (string.Equals(liveMode, "Custom", StringComparison.OrdinalIgnoreCase)) {
                                bool w;
                                tv.WriteVerifiedIdempotentWithRetry("colorSpace.Color", initialCmsAxis, tvContext, tok, log, out w);
                                activeCmsAxis = initialCmsAxis;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialColorSpace) && !string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                        cleanupStep("colorSpace", tok => {
                            bool w;
                            tv.WriteVerifiedIdempotentWithRetry("colorSpace", initialColorSpace, tvContext, tok, log, out w);
                            if (w && log != null) log("TV · ripristino colorSpace → " + initialColorSpace);
                            cmsModeActivated = false;
                        });
                    }
                }

                // 3) WB 20-Point touched nodes + preserved WB20P.Interval & original WB20PointMode toggle restoration
                bool anyWb20Touched = wb20ModeActivated;
                for (int i = 26; i < cache.Length; i++) if (touched[i]) anyWb20Touched = true;
                if (anyWb20Touched) {
                    for (int node = 0; node < 20 && 26 + node * 3 + 2 < cache.Length; node++) {
                        bool nTouched = false;
                        for (int ch = 0; ch < 3; ch++) if (touched[26 + node * 3 + ch]) nTouched = true;
                        if (!nTouched) continue;
                        string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                        if (rct.IsCancellationRequested) {
                            notAttempted.Add("WB20 " + interval);
                            cancelled = true;
                            continue;
                        }
                        int nodeIdx = node;
                        safeStep("WB20 " + interval, () => {
                            int bOff = 26 + nodeIdx * 3;
                            int? tR = (touched[bOff] && known[bOff]) ? (int?)authoritative[bOff] : null;
                            int? tG = (touched[bOff + 1] && known[bOff + 1]) ? (int?)authoritative[bOff + 1] : null;
                            int? tB = (touched[bOff + 2] && known[bOff + 2]) ? (int?)authoritative[bOff + 2] : null;
                            if (!tR.HasValue && !tG.HasValue && !tB.HasValue) return;
                            int wroteNode;
                            tv.WriteWb20NodeIdempotentWithRetry(interval, tR, tG, tB, tvContext, rct, log, out wroteNode);
                            activeWbInterval = interval;
                            if (tR.HasValue) {
                                if (wroteNode > 0 && log != null) log("TV · ripristino WB20 " + interval + " " + Wb20ChKeys[0] + " → " + tR.Value);
                                cache[bOff] = tR.Value;
                            }
                            if (tG.HasValue) {
                                if (wroteNode > 0 && log != null) log("TV · ripristino WB20 " + interval + " " + Wb20ChKeys[1] + " → " + tG.Value);
                                cache[bOff + 1] = tG.Value;
                            }
                            if (tB.HasValue) {
                                if (wroteNode > 0 && log != null) log("TV · ripristino WB20 " + interval + " " + Wb20ChKeys[2] + " → " + tB.Value);
                                cache[bOff + 2] = tB.Value;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialWb20Interval) && SamsungProtocol.IsValidWb20Interval(initialWb20Interval)) {
                        cleanupStep("WB20P.Interval", tok => {
                            string liveMode = tv.ReadSingleValue("WB20PointMode", tok);
                            if (string.Equals(liveMode, "On", StringComparison.OrdinalIgnoreCase)) {
                                bool w;
                                tv.WriteVerifiedIdempotentWithRetry("WB20P.Interval", initialWb20Interval, tvContext, tok, log, out w);
                                activeWbInterval = initialWb20Interval;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialWb20Mode) && !string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                        cleanupStep("WB20PointMode", tok => {
                            bool w;
                            tv.WriteVerifiedIdempotentWithRetry("WB20PointMode", initialWb20Mode, tvContext, tok, log, out w);
                            if (w && log != null) log("TV · ripristino WB20PointMode → " + initialWb20Mode);
                            wb20ModeActivated = false;
                        });
                    }
                }

                LastRestorePhaseEndedUtc = DateTimeOffset.UtcNow;

                // 4) SEQUENTIAL verification phase: timer starts ONLY NOW so a long/cancelled restore never starves certification!
                RestoreVerificationReport cert = null;
                LastVerifyPhaseStartedUtc = DateTimeOffset.UtcNow;
                TvBackupRecord verifyRecord = verifiedPreCalBackup ?? (skipPreCalBackupMode ? BuildSessionBackupRecord(JournalStage.Restoring, "verify") : null);
                using (var verifyCts = new CancellationTokenSource(verifyBudgetMs)) {
                    CancellationToken vct = verifyCts.Token;
                    if (verifyRecord != null) {
                        try {
                            cert = tv.VerifyRestoredStateCore(verifyRecord, vct, null, null, true, false);
                        } catch (OperationCanceledException) {
                            cancelled = true;
                            interrupted.Add("Verifica finale");
                            errors.Add("Verifica finale interrotta per scadenza budget (" + (verifyBudgetMs / 1000) + " s).");
                        } catch (Exception ex) {
                            errors.Add("Verifica finale: " + ex.Message);
                        }
                    }

                    bool hasIncompleteOutcome = cancelled || notAttempted.Count > 0 || interrupted.Count > 0 || errors.Count > 0;
                    if (cert == null) {
                        cert = new RestoreVerificationReport {
                            Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                            Context = tvContext,
                            SignalMode = tvSignalMode,
                            DeviceId = verifyRecord != null ? (verifyRecord.DeviceId ?? "") : "",
                            DeviceModel = verifyRecord != null ? (verifyRecord.DeviceModel ?? "") : "",
                            Level = RestoreCertificationLevel.NotCertified,
                            LevelName = "NotCertified",
                            Certified = false,
                            FullCertified = false
                        };
                    }
                    cert.Cancelled = cancelled;
                    cert.NotAttempted = new List<string>(notAttempted);
                    cert.Interrupted = new List<string>(interrupted);

                    bool certAccepted = skipPreCalBackupMode
                        ? (cert.Certified && cert.Mismatches.Count == 0 && cert.Unverified.Count == 0)
                        : cert.FullCertified;
                    if (hasIncompleteOutcome || !certAccepted) {
                        // Never declare certified in the presence of cancellation, skipped/interrupted controls, or errors!
                        cert.Level = RestoreCertificationLevel.NotCertified;
                        cert.LevelName = "NotCertified";
                        cert.Certified = false;
                        cert.FullCertified = false;
                        cert.RecoveryGuidance = recoveryAdvice;
                        if (cancelled) {
                            cert.Summary = string.Format(CultureInfo.InvariantCulture,
                                "RIPRISTINO INTERROTTO (NON CERTIFICATO) · interrotti: {0} · non tentati: {1} · verifica {2}/{3} · divergenze: {4}.",
                                cert.Interrupted.Count, cert.NotAttempted.Count, cert.MatchedCount, cert.CheckedCount, cert.Mismatches.Count);
                        } else if (string.IsNullOrEmpty(cert.Summary) || cert.Summary.Contains("INTEGRALE CERTIFICATO")) {
                            cert.Summary = "RIPRISTINO NON CERTIFICATO · errori durante il ripristino o verifica mancante.";
                        }
                        tv.PublishVerification(cert, verPath, log);

                        var details = new List<string>();
                        if (cancelled) {
                            if (interrupted.Count > 0) details.Add("Interrotti (possibile scrittura inviata): " + string.Join(", ", interrupted));
                            if (notAttempted.Count > 0) details.Add("Mai tentati: " + string.Join(", ", notAttempted));
                        }
                        if (errors.Count > 0) details.AddRange(errors);
                        if (cert.Mismatches.Count > 0) details.Add("Divergenze rilevate: " + string.Join("; ", cert.Mismatches));
                        if (cert.Unverified.Count > 0) details.Add("Non verificati: " + string.Join("; ", cert.Unverified));
                        details.Add("Recupero: " + recoveryAdvice);
                        string prefix = cancelled
                            ? "Rollback interrotto per scadenza budget/cancellazione (TV potenzialmente parzialmente ripristinato): "
                            : "Ripristino NON certificato: ";
                        throw new IOException(prefix + string.Join(" | ", details));
                    }

                    int[] verified;
                    try {
                        verified = ReadSnapshot(vct);
                        if (!string.Equals(tv.ReadActiveContext(vct), tvContext, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Contesto cambiato al termine del ripristino.");
                        if (!verified.Take(8).SequenceEqual(authoritative.Take(8)))
                            throw new IOException("Stato TV cambiato dopo la verifica del ripristino.");
                    } catch {
                        tv.InvalidateRestore();
                        throw;
                    }
                    RestoredSnapshot = verified;
                    tv.PublishVerification(cert, verPath, log);
                }
            }
        }
    }
}
