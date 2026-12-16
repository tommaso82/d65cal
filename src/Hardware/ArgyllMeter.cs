// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
                throw new InvalidDataException("XYZ assente. Controllare driver USB, posizione sonda e compatibilità CCSS.");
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
                        IsSpyder5 = Regex.IsMatch(desc, @"spyder\s*5\b", RegexOptions.IgnoreCase)
                    });
                }
            }
            return list;
        }

        public static int Detect(string help) {
            var all = DetectAll(help);
            var spyder = all.Where(d => d.IsSpyder5).ToList();
            if (spyder.Count == 1) return spyder[0].Port;
            if (all.Count == 1) return all[0].Port;
            if (all.Count > 1) throw new IOException("Rilevate più sonde (" + all.Count + "): selezionare la porta desiderata.");
            throw new IOException("Nessuna sonda accessibile ad ArgyllCMS rilevata. Controllare cavo USB e driver.");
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

        public static void Deadline(long ms, int limit, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if (ms >= limit) throw new TimeoutException("Tempo di misura sonda scaduto (" + (limit / 1000) + " s)");
        }

        static ProcessStartInfo CreateStartInfo(string args) {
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
                if (!p.HasExited) p.Kill();
            } catch {
                // Never mask original exception if process already exited.
            }
        }

        public static List<MeterDevice> ProbeDevices(CancellationToken ct) {
            string help = RunSingleShot("-?", ct, true);
            return DetectAll(help);
        }

        static string RunSingleShot(string args, CancellationToken ct, bool detect) {
            var info = CreateStartInfo(args);
            using (var child = Process.Start(info)) {
                try {
                    try { child.StandardInput.Close(); } catch { }
                    var outTask = child.StandardOutput.ReadToEndAsync();
                    var errTask = child.StandardError.ReadToEndAsync();
                    var watch = Stopwatch.StartNew();
                    int limit = detect ? 10000 : 30000;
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

        // Persistent session state
        readonly string baseArgs;
        readonly bool persistent;
        readonly object sync = new object();
        Process proc;
        BlockingCollection<string> lines;
        bool ready;
        bool disposed;

        public Argyll(Setup c, CancellationToken ct) {
            var devices = ProbeDevices(ct);
            MeterDevice chosen = null;
            if (c.MeterPort > 0) {
                chosen = devices.FirstOrDefault(d => d.Port == c.MeterPort);
            }
            if (chosen == null) {
                if (devices.Count == 1) chosen = devices[0];
                else chosen = devices.FirstOrDefault(d => d.IsSpyder5);
            }
            if (chosen == null) {
                throw new IOException(devices.Count == 0
                    ? "Nessuna sonda accessibile ad ArgyllCMS rilevata. Verificare USB e driver."
                    : "Selezionare una delle " + devices.Count + " sonde rilevate.");
            }
            c.MeterPort = chosen.Port;
            c.Meter = chosen.Name + " · porta " + chosen.Port;
            persistent = c.PersistentMeter;

            string ccssArg = "";
            if (!string.IsNullOrEmpty(c.Correction)) {
                string file = Path.IsPathRooted(c.Correction)
                    ? c.Correction
                    : Local.PathOf(c.Correction.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase) ? c.Correction : "Q90T.ccss");
                if (!File.Exists(file)) throw new IOException("File correzione spettrale assente: " + Path.GetFileName(file));
                Spectrum.ValidateAnyCcss(File.ReadAllText(file));
                c.Correction = Path.GetFileName(file) + " · " + Local.Hash(File.ReadAllBytes(file)).Substring(0, 12);
                ccssArg = " -X \"" + file + "\"";
            }
            baseArgs = "-e -c " + chosen.Port + ccssArg;

            if (persistent) {
                StartPersistent(ct);
            }
        }

        void StartPersistent(CancellationToken ct) {
            var info = CreateStartInfo(baseArgs);
            lines = new BlockingCollection<string>();
            proc = Process.Start(info);
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) TryAddLine(e.Data); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) TryAddLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Wait for interactive prompt
            var watch = Stopwatch.StartNew();
            var bootLog = new List<string>();
            while (true) {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited) {
                    throw new IOException("spotread terminato all'avvio: " + string.Join(" | ", bootLog.Take(6)));
                }
                string line;
                if (lines.TryTake(out line, 80)) {
                    bootLog.Add(line);
                    if (Regex.IsMatch(line, @"take a reading|hit .*key|press .*key", RegexOptions.IgnoreCase)) {
                        ready = true;
                        return;
                    }
                    if (Regex.IsMatch(line, @"calibrat.*sensor|dark\s+calibrat|error|failed", RegexOptions.IgnoreCase) &&
                        !Regex.IsMatch(line, @"take a reading", RegexOptions.IgnoreCase)) {
                        // Wait slightly to see if spotread exits with full error
                        if (proc.WaitForExit(300)) {
                            throw new IOException("Inizializzazione sonda fallita: " + string.Join(" | ", bootLog));
                        }
                    }
                }
                Deadline(watch.ElapsedMilliseconds, 15000, ct);
            }
        }

        void TryAddLine(string line) {
            try {
                if (lines != null && !lines.IsAddingCompleted) lines.Add(line);
            } catch { }
        }

        public V Read(Patch p, CancellationToken ct) {
            if (!persistent) {
                return Parse(RunSingleShot("-O " + baseArgs, ct, false));
            }
            lock (sync) {
                if (disposed) throw new ObjectDisposedException("Argyll");
                if (proc == null || proc.HasExited || !ready) {
                    StopPersistent();
                    StartPersistent(ct);
                }
                // Drain stale lines
                string stale;
                while (lines.TryTake(out stale)) { }

                ct.ThrowIfCancellationRequested();
                proc.StandardInput.Write(" ");
                proc.StandardInput.Flush();

                var collected = new List<string>();
                var watch = Stopwatch.StartNew();
                int timeoutMs = (p != null && p.Target.Y < 2.0) ? 35000 : 25000;
                while (true) {
                    ct.ThrowIfCancellationRequested();
                    string line;
                    if (lines.TryTake(out line, 60)) {
                        collected.Add(line);
                        if (Regex.IsMatch(line, @"Result is XYZ", RegexOptions.IgnoreCase)) {
                            return Parse(line);
                        }
                        if (Regex.IsMatch(line, @"saturat|overload|too bright|over.range", RegexOptions.IgnoreCase)) {
                            throw new InvalidDataException("Possibile saturazione sonda: " + line);
                        }
                        if (Regex.IsMatch(line, @"error|failed|lost", RegexOptions.IgnoreCase) && proc.HasExited) {
                            throw new IOException("Errore spotread: " + string.Join(" | ", collected));
                        }
                    } else if (proc.HasExited) {
                        throw new IOException("spotread terminato inattesamente: " + string.Join(" | ", collected));
                    }
                    Deadline(watch.ElapsedMilliseconds, timeoutMs, ct);
                }
            }
        }

        void StopPersistent() {
            ready = false;
            if (proc != null) {
                try {
                    if (!proc.HasExited) {
                        proc.StandardInput.Write("q");
                        proc.StandardInput.Flush();
                        proc.WaitForExit(400);
                    }
                } catch { }
                SafeKill(proc);
                try { proc.Dispose(); } catch { }
                proc = null;
            }
            if (lines != null) {
                try { lines.CompleteAdding(); lines.Dispose(); } catch { }
                lines = null;
            }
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
