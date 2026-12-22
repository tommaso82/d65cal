// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace D65Cal {
    public interface IMeter : IDisposable {
        V Read(Patch p, CancellationToken cancel);
    }

    public class MeterDevice {
        public int Port;
        public string Name;
        public bool IsSpyder5;
        public bool IsSpyder2024 { get { return Spyder2024.Matches(Name); } }
        internal string TechnologyCodes = "";
    }

    public class OemDataStatus {
        public bool Found;
        public string Location;
        public string Note;
    }

    public sealed class Argyll : IMeter {
        const string Num = @"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[Ee][+-]?\d+)?";

        public static V Parse(string log) {
            if (Regex.IsMatch(log, @"saturat|overload|too bright|over.range", RegexOptions.IgnoreCase)) {
                throw new InvalidDataException("Possibile saturazione sonda");
            }
            if (Regex.IsMatch(log, @"needs?\s+(a\s+)?calibrat|dark\s+calibrat|place.*calibrat", RegexOptions.IgnoreCase)) {
                throw new InvalidDataException("La sonda richiede calibrazione di zero (dark calibration). Coprire il sensore o usare spotread.");
            }
            var m = Regex.Match(log, @"Result is XYZ\s*[:=]?\s*(" + Num + @")\s+(" + Num + @")\s+(" + Num + @")(?=[,\s]|$)", RegexOptions.IgnoreCase);
            if (!m.Success) {
                throw new InvalidDataException("XYZ assente. Controllare driver USB, posizione sonda e correzione selezionata.");
            }
            var v = new V(
                double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)
            );
            if (v.Y < 0.0 || v.Max > 30000.0) throw new InvalidDataException("Lettura fuori scala");
            return v;
        }

        public static List<MeterDevice> DetectAll(string help) {
            var list = new List<MeterDevice>();
            var matches = Regex.Matches(help, @"(?im)^\s*(\d+)\s*=\s*'?([^'\r\n]+)'?\s*$");
            foreach (Match m in matches) {
                string desc = m.Groups[2].Value.Trim();
                // Ignore generic help lines like "0 = ..." if not an instrument descriptor
                if (desc.Length < 3 || desc.IndexOf("none", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                int port;
                if (!int.TryParse(m.Groups[1].Value, out port) || port < 1) continue;
                if (Regex.IsMatch(desc, @"usb|com|hid|spyder|i1|color|colormunki|jeti|klein|spectro|huey|dtp|smcube|calibrite", RegexOptions.IgnoreCase)) {
                    list.Add(new MeterDevice {
                        Port = port,
                        Name = desc,
                        TechnologyCodes = Spyder2024.Matches(desc) ? Spyder2024.Available(help) : "",
                        IsSpyder5 = Regex.IsMatch(desc, @"spyder\s*5\b", RegexOptions.IgnoreCase)
                    });
                }
            }
            return list;
        }

        public static int Detect(string help) {
            return SelectDevice(DetectAll(help), new Setup()).Port;
        }

        public static OemDataStatus CheckOemData() {
            // 1) Local portable folder inside project: argyll\data\ArgyllCMS\spyd4cal.bin
            string portableDir = Path.Combine(Local.Root, @"argyll\data\ArgyllCMS");
            string portableBin = Path.Combine(portableDir, "spyd4cal.bin");
            if (File.Exists(portableBin)) {
                return new OemDataStatus {
                    Found = true,
                    Location = @"argyll\data\ArgyllCMS\spyd4cal.bin",
                    Note = "Dati OEM Spyder4/5 trovati in cartella portabile locale."
                };
            }
            // 2) Standard Windows AppData folder (DisplayCAL / oeminst)
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData)) {
                string stdBin = Path.Combine(appData, @"ArgyllCMS\spyd4cal.bin");
                if (File.Exists(stdBin)) {
                    return new OemDataStatus {
                        Found = true,
                        Location = stdBin,
                        Note = "Dati OEM Spyder4/5 trovati in %APPDATA%\\ArgyllCMS (compatibile con DisplayCAL/oeminst)."
                    };
                }
            }
            return new OemDataStatus {
                Found = false,
                Location = "",
                Note = "spyd4cal.bin non rilevato. Per Spyder4/5 con CCSS eseguire oeminst sull'installer Datacolor o copiare spyd4cal.bin in argyll\\data\\ArgyllCMS\\."
            };
        }

        public static bool HasReadyPrompt(string text) {
            if (string.IsNullOrEmpty(text)) return false;
            return Regex.IsMatch(text, @"take a reading\s*:|hit .*key|press .*key|ESC or Q to exit", RegexOptions.IgnoreCase);
        }

        public static bool HasCompleteXyzLine(string text) {
            if (string.IsNullOrEmpty(text)) return false;
            // Require explicit delimiter (comma or newline) after the 3rd number so chunked reads never parse a truncated Z value.
            return Regex.IsMatch(text, @"Result is XYZ\s*[:=]?\s*" + Num + @"\s+" + Num + @"\s+" + Num + @"\s*(?:,|[\r\n])", RegexOptions.IgnoreCase);
        }

        public static void Deadline(long ms, int limit, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if (ms >= limit) throw new TimeoutException("Tempo di misura sonda scaduto (" + (limit / 1000) + " s)");
        }

        static ProcessStartInfo CreateStartInfo(string args, bool nonInteractive) {
            string exe = Local.PathOf(@"argyll\bin\spotread.exe");
            if (!File.Exists(exe)) {
                throw new IOException(@"Manca argyll\bin\spotread.exe nella cartella del programma.");
            }
            var info = new ProcessStartInfo(exe, args) {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Local.Root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            // Keep TEMP confined locally, but preserve APPDATA unless a portable argyll\data\ArgyllCMS exists!
            string tempDir = Local.Folder(".temp");
            info.EnvironmentVariables["TEMP"] = tempDir;
            info.EnvironmentVariables["TMP"] = tempDir;
            if (nonInteractive) {
                // Official ArgyllCMS programmatic mode: reads single-write "<char>\r\n" from stdin without requiring a Windows console/ConPTY.
                info.EnvironmentVariables["ARGYLL_NOT_INTERACTIVE"] = "1";
            }
            string portableData = Path.Combine(Local.Root, @"argyll\data");
            if (File.Exists(Path.Combine(portableData, @"ArgyllCMS\spyd4cal.bin"))) {
                info.EnvironmentVariables["APPDATA"] = portableData;
                info.EnvironmentVariables["XDG_DATA_HOME"] = portableData;
            }
            return info;
        }

        static void SafeKill(Process p) {
            if (p == null) return;
            try {
                if (!p.HasExited) {
                    p.Kill();
                    p.WaitForExit(1500);
                }
            } catch {
                // Never mask original exception if process already exited.
            }
        }

        public static List<MeterDevice> ProbeDevices(CancellationToken ct) {
            string help = RunSingleShot("-?", ct, true);
            return DetectAll(help);
        }

        static string RunSingleShot(string args, CancellationToken ct, bool detect) {
            var info = CreateStartInfo(args, false);
            using (var child = Process.Start(info)) {
                try {
                    try { child.StandardInput.Close(); } catch { }
                    var outTask = child.StandardOutput.ReadToEndAsync();
                    var errTask = child.StandardError.ReadToEndAsync();
                    var watch = Stopwatch.StartNew();
                    int limit = detect ? 10000 : 35000;
                    while (!child.WaitForExit(40)) {
                        Deadline(watch.ElapsedMilliseconds, limit, ct);
                    }
                    ct.ThrowIfCancellationRequested();
                    string log = outTask.Result + "\n" + errTask.Result;
                    if (!detect && child.ExitCode != 0) {
                        string tail = log.Length > 320 ? log.Substring(log.Length - 320) : log;
                        throw new IOException("spotread exit " + child.ExitCode + " · " + tail.Trim());
                    }
                    return log;
                } finally {
                    SafeKill(child);
                }
            }
        }

        // Persistent session state (ARGYLL_NOT_INTERACTIVE=1 raw byte-stream IPC)
        readonly string baseArgs;
        bool persistent;
        readonly object sync = new object();
        readonly object ioLock = new object();
        readonly StringBuilder ioBuf = new StringBuilder();
        Process proc;
        bool ready;
        bool fallbackUsed;
        bool disposed;

        public sealed class ResolvedCorrection {
            public string Path = "";
            public string Hash = "";
            public string Label = "";
            public string CliArg = "";
        }

        public string CorrectionPath  { get; private set; }
        public string CorrectionHash  { get; private set; }
        public string CorrectionLabel { get; private set; }

        public bool IsPersistentActive { get { return persistent && ready && proc != null && !proc.HasExited; } }
        public string BackendLabel {
            get {
                if (persistent) return "ArgyllCMS persistente";
                return fallbackUsed ? "ArgyllCMS single-shot (-O fallback)" : "ArgyllCMS single-shot (-O)";
            }
        }

        internal static string ResolveCorrectionPath(string configured) {
            if (string.IsNullOrWhiteSpace(configured)) return null;
            string trimmed = configured.Trim();
            if (!trimmed.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase) && !Ccmx.IsMatrix(trimmed)) {
                throw new IOException("Correzione non valida: '" + trimmed + "'. Atteso un file .ccss o .ccmx (nessun fallback implicito).");
            }
            return Path.IsPathRooted(trimmed) ? trimmed : Local.PathOf(trimmed);
        }

        internal static ResolvedCorrection PrepareCorrection(Setup c) {
            string configured = c != null ? c.Correction : null;
            string file = ResolveCorrectionPath(configured);
            if (file == null) {
                if (c != null) c.CorrectionIdentity = "";
                return new ResolvedCorrection();
            }
            if (!File.Exists(file)) {
                throw new IOException("File di correzione assente: " + Path.GetFileName(file));
            }
            // Validate and identify the same bytes. spotread opens the file by path.
            byte[] raw = File.ReadAllBytes(file);
            string text;
            using (var ms = new MemoryStream(raw, false))
            using (var sr = new StreamReader(ms, Encoding.UTF8, true)) {
                text = sr.ReadToEnd();
            }
            if (Ccmx.IsMatrix(file)) Ccmx.Validate(text, c.Meter);
            else {
                if (Spyder2024.Matches(c.Meter) || !string.IsNullOrEmpty(c.DisplayTechnology))
                    throw new IOException("Spyder 2024 non supporta CCSS. In Meter usa Find Meter e scegli la tecnologia interna o una CCMX.");
                Spectrum.ValidateAnyCcss(text);
            }

            string fullPath = Path.GetFullPath(file);
            string hash = Local.Hash(raw).Substring(0, 12);
            string label = Path.GetFileName(fullPath) + " · " + hash;
            if (c != null) {
                // Preserve c.Correction path untouched; update only the derived identity label.
                c.CorrectionIdentity = label;
            }
            return new ResolvedCorrection {
                Path = fullPath,
                Hash = hash,
                Label = label,
                CliArg = " -X \"" + fullPath + "\""
            };
        }

        internal static MeterDevice SelectDevice(List<MeterDevice> devices, Setup c) {
            if (c.MeterPort > 0) {
                var selected = devices.FirstOrDefault(d => d.Port == c.MeterPort);
                if (selected == null || (!string.IsNullOrEmpty(c.SelectedMeterName) && c.SelectedMeterName != selected.Name))
                    throw new IOException("Sonda assente o cambiata sulla porta selezionata. Ripeti Find Meter.");
                return selected;
            }
            if (devices.Count == 1) return devices[0];
            throw new IOException(devices.Count == 0
                ? "Nessuna sonda accessibile. Controlla USB e driver. Per Spyder 2024 serve ArgyllCMS 3.4.0 o successivo."
                : "Più sonde rilevate. Seleziona la porta in Meter.");
        }

        internal static string MeasurementArgs(Setup c, MeterDevice chosen, out ResolvedCorrection corr) {
            c.MeterPort = chosen.Port;
            c.Meter = chosen.Name + " · porta " + chosen.Port;
            string args = "-e -c " + chosen.Port;
            if (chosen.IsSpyder2024) {
                if (string.IsNullOrEmpty(c.DisplayTechnology) || Ccmx.IsMatrix(c.Correction))
                    c.DisplayTechnology = "l";
                Spyder2024.Label(c.DisplayTechnology);
                if (!string.IsNullOrEmpty(chosen.TechnologyCodes) && !chosen.TechnologyCodes.Contains(c.DisplayTechnology))
                    throw new IOException("Tecnologia non disponibile. Ripeti Find Meter.");
                if (!Ccmx.IsMatrix(c.Correction)) args += " -y " + c.DisplayTechnology;
            } else if (!string.IsNullOrEmpty(c.DisplayTechnology)) {
                throw new IOException("Tecnologia Spyder 2024 selezionata con un’altra sonda. Ripeti Find Meter.");
            }
            corr = PrepareCorrection(c);
            return args + corr.CliArg;
        }

        public Argyll(Setup c, CancellationToken ct) {
            CorrectionPath = "";
            CorrectionHash = "";
            CorrectionLabel = "";
            var chosen = SelectDevice(ProbeDevices(ct), c);
            ResolvedCorrection corr;
            baseArgs = MeasurementArgs(c, chosen, out corr);
            persistent = c.PersistentMeter;
            CorrectionPath = corr.Path;
            CorrectionHash = corr.Hash;
            CorrectionLabel = corr.Label;

            if (persistent) {
                try {
                    StartPersistent(ct);
                } catch (OperationCanceledException) {
                    StopPersistent();
                    throw;
                } catch (TimeoutException) {
                    // Kill persistent child completely BEFORE falling back to single-shot -O so USB is released cleanly.
                    StopPersistent();
                    persistent = false;
                    fallbackUsed = true;
                    c.PersistentMeter = false;
                }
            }
        }

        void StartReaderThread(Stream stream, Process owner) {
            var t = new Thread(() => {
                var buf = new byte[1024];
                try {
                    while (true) {
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        string chunk = Encoding.UTF8.GetString(buf, 0, n);
                        lock (ioLock) {
                            if (proc == owner) {
                                ioBuf.Append(chunk);
                                Monitor.PulseAll(ioLock);
                            }
                        }
                    }
                } catch {
                    // Stream closed on process exit/kill.
                } finally {
                    lock (ioLock) { Monitor.PulseAll(ioLock); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        static void SendAtomicKey(Process p, byte asciiKey) {
            // ArgyllCMS on Windows in ARGYLL_NOT_INTERACTIVE=1 mode expects key + CRLF in ONE write call.
            byte[] cmd = new byte[] { asciiKey, 13, 10 };
            p.StandardInput.BaseStream.Write(cmd, 0, cmd.Length);
            p.StandardInput.BaseStream.Flush();
        }

        string ReadBufferSnapshot() {
            lock (ioLock) return ioBuf.ToString();
        }

        void ClearBuffer() {
            lock (ioLock) ioBuf.Clear();
        }

        bool WaitForCondition(Process p, Func<string, bool> condition, int timeoutMs, CancellationToken ct, out string snapshot) {
            var watch = Stopwatch.StartNew();
            lock (ioLock) {
                while (true) {
                    snapshot = ioBuf.ToString();
                    if (condition(snapshot)) return true;
                    ct.ThrowIfCancellationRequested();
                    if (p.HasExited) return false;
                    if (watch.ElapsedMilliseconds >= timeoutMs) return false;
                    Monitor.Wait(ioLock, 40);
                }
            }
        }

        void StartPersistent(CancellationToken ct) {
            StopPersistent();
            var info = CreateStartInfo(baseArgs, true);
            ClearBuffer();
            proc = Process.Start(info);
            StartReaderThread(proc.StandardOutput.BaseStream, proc);
            StartReaderThread(proc.StandardError.BaseStream, proc);

            try {
                string boot;
                bool ok = WaitForCondition(proc, s => HasReadyPrompt(s) ||
                    (Regex.IsMatch(s, @"needs?\s+(a\s+)?calibrat|dark\s+calibrat|place.*calibrat", RegexOptions.IgnoreCase) && !HasReadyPrompt(s)),
                    15000, ct, out boot);
                if (!ok) {
                    if (proc.HasExited) {
                        throw new IOException("spotread terminato all'avvio: " + TrimLog(boot));
                    }
                    throw new TimeoutException("Timeout inizializzazione spotread persistente (15 s)");
                }
                if (Regex.IsMatch(boot, @"needs?\s+(a\s+)?calibrat|dark\s+calibrat|place.*calibrat", RegexOptions.IgnoreCase) && !HasReadyPrompt(boot)) {
                    throw new InvalidDataException("La sonda richiede calibrazione di zero (dark calibration). Coprire il sensore o usare spotread.");
                }
                ready = true;
            } catch {
                StopPersistent();
                throw;
            }
        }

        static string TrimLog(string s) {
            if (string.IsNullOrEmpty(s)) return "";
            string clean = Regex.Replace(s, @"\s+", " ").Trim();
            return clean.Length > 260 ? clean.Substring(clean.Length - 260) : clean;
        }

        public V Read(Patch p, CancellationToken ct) {
            lock (sync) {
                if (disposed) throw new ObjectDisposedException("Argyll");
                if (!persistent) {
                    return Parse(RunSingleShot("-O " + baseArgs, ct, false));
                }

                if (proc == null || proc.HasExited || !ready) {
                    StopPersistent();
                    StartPersistent(ct);
                }

                try {
                    // Clear buffer completely BEFORE triggering so no previous XYZ can ever be attributed to this request.
                    ClearBuffer();
                    ct.ThrowIfCancellationRequested();
                    SendAtomicKey(proc, 32); // Space + CRLF in one atomic write

                    int timeoutMs = (p != null && p.Target.Y < 2.0) ? 40000 : 25000;
                    string snap;
                    bool matched = WaitForCondition(proc, s =>
                        HasCompleteXyzLine(s) ||
                        Regex.IsMatch(s, @"saturat|overload|too bright|over.range|needs?\s+(a\s+)?calibrat|dark\s+calibrat", RegexOptions.IgnoreCase),
                        timeoutMs, ct, out snap);

                    if (!matched) {
                        if (proc.HasExited) {
                            throw new IOException("spotread terminato inattesamente: " + TrimLog(snap));
                        }
                        throw new TimeoutException("Tempo di misura sonda scaduto (" + (timeoutMs / 1000) + " s)");
                    }

                    V result = Parse(snap);

                    // Synchronize cleanly on the trailing ready prompt before returning, so the next trigger starts in a known state.
                    int xyzPos = snap.LastIndexOf("Result is XYZ", StringComparison.OrdinalIgnoreCase);
                    string afterXyz;
                    bool promptBack = WaitForCondition(proc, s => {
                        int idx = xyzPos >= 0 && xyzPos < s.Length ? xyzPos : 0;
                        return HasReadyPrompt(s.Substring(idx));
                    }, 2500, ct, out afterXyz);
                    if (!promptBack) {
                        ready = false; // Force clean session restart before next reading
                    }
                    return result;
                } catch {
                    // Guarantee complete shutdown & USB release on ANY timeout, cancel, or read error before rethrowing!
                    // A late XYZ response can NEVER bleed into the next patch.
                    StopPersistent();
                    throw;
                }
            }
        }

        void StopPersistent() {
            ready = false;
            var p = proc;
            proc = null;
            if (p != null) {
                try {
                    if (!p.HasExited) {
                        // ArgyllCMS 3.5.0 asks "Hit Esc or Q to give up" after first 'Q'; send 'Q\r\n' twice for clean USB release.
                        SendAtomicKey(p, 81); // 'Q' + CRLF
                        if (!p.WaitForExit(300)) {
                            SendAtomicKey(p, 81); // Confirm give up -> clean ExitCode 0
                            p.WaitForExit(1000);
                        }
                    }
                } catch { }
                SafeKill(p);
                try { p.Dispose(); } catch { }
            }
            ClearBuffer();
            lock (ioLock) { Monitor.PulseAll(ioLock); }
        }

        public void Dispose() {
            lock (sync) {
                if (disposed) return;
                disposed = true;
                StopPersistent();
            }
        }
    }
}
