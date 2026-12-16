// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace D65Cal {
    public class LocalPrefs {
        public string TvIp = "192.168.1.100";

        public static LocalPrefs Load() {
            try {
                string path = Local.PathOf("config-local.json");
                if (File.Exists(path)) {
                    var p = new JavaScriptSerializer().Deserialize<LocalPrefs>(File.ReadAllText(path));
                    if (p != null && !string.IsNullOrWhiteSpace(p.TvIp)) return p;
                }
            } catch { }
            return new LocalPrefs();
        }

        public void Save() {
            try {
                string path = Local.PathOf("config-local.json");
                Local.VerifiedOverwrite(path, new JavaScriptSerializer().Serialize(this));
            } catch { }
        }
    }
    public static class Local {
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;

        public static string PathOf(string name) {
            if (string.IsNullOrEmpty(name) || name.Contains("..") || name.Contains(":") || Path.IsPathRooted(name)) {
                throw new IOException("Percorso non locale");
            }
            string path = Root;
            foreach (string part in name.Split('\\', '/')) {
                if (part.Length == 0) continue;
                path = Path.Combine(path, part);
                if ((File.Exists(path) || Directory.Exists(path)) &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                    throw new IOException("Collegamento simbolico non ammesso");
                }
            }
            return path;
        }

        public static string Folder(string name) {
            string path = PathOf(name);
            Directory.CreateDirectory(path);
            return path;
        }

        public static string Hash(byte[] bytes) {
            using (var h = SHA256.Create()) {
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "");
            }
        }

        public static void Verified(string path, string content) {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (!bytes.SequenceEqual(File.ReadAllBytes(path))) {
                throw new IOException("Verifica su disco non riuscita");
            }
        }

        public static void VerifiedOverwrite(string path, string content) {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                f.Write(bytes, 0, bytes.Length);
                f.Flush(true);
            }
            if (!bytes.SequenceEqual(File.ReadAllBytes(tmp))) {
                File.Delete(tmp);
                throw new IOException("Verifica temporaneo su disco non riuscita");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    public static class Spectrum {
        static void CheckRow(IEnumerable<string> row) {
            var a = row.ToArray();
            if (a.Length != 401) throw new FormatException("Servono 401 bande 380–780 nm.");
            bool hasLight = false;
            foreach (string s in a) {
                double x;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out x) || !(x >= 0.0) || double.IsInfinity(x)) {
                    throw new FormatException("Campione spettrale non valido");
                }
                if (x > 0.0) hasLight = true;
            }
            if (!hasLight) throw new FormatException("Spettro nullo");
        }

        static string Fields {
            get { return "SAMPLE_ID " + string.Join(" ", Enumerable.Range(380, 401).Select(n => "SPEC_" + n)); }
        }

        public static string ConvertCsv(string input) {
            var rows = input.Trim()
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(',').Select(s => s.Trim()).ToArray())
                .ToArray();
            if (rows.Length < 3) throw new FormatException("Servono almeno 3 spettri");
            var b = new StringBuilder();
            b.AppendLine("CCSS");
            b.AppendLine("DESCRIPTOR \"Q90T - CSV locale 380-780\"");
            b.AppendLine("ORIGINATOR \"D65Cal\"");
            b.AppendLine("DISPLAY \"Samsung Q90T\"");
            b.AppendLine("TECHNOLOGY \"LCD\"");
            b.AppendLine("SPECTRAL_BANDS 401");
            b.AppendLine("SPECTRAL_START_NM 380");
            b.AppendLine("SPECTRAL_END_NM 780");
            b.AppendLine("SPECTRAL_NORM 1.0");
            b.AppendLine("NUMBER_OF_FIELDS 402");
            b.AppendLine("BEGIN_DATA_FORMAT");
            b.AppendLine(Fields);
            b.AppendLine("END_DATA_FORMAT");
            b.AppendLine("NUMBER_OF_SETS " + rows.Length);
            b.AppendLine("BEGIN_DATA");
            int id = 0;
            foreach (var r in rows) {
                CheckRow(r);
                b.Append(++id).Append(' ').AppendLine(string.Join(" ", r));
            }
            string result = b.AppendLine("END_DATA").ToString();
            if (!Validate(result).SequenceEqual(rows.SelectMany(r => r))) {
                throw new FormatException("Conversione non fedele");
            }
            return result;
        }

        public static string[] Validate(string text) {
            var lines = text.Split('\n').Select(x => x.Trim()).Where(x => x != "" && !x.StartsWith("#")).ToArray();
            if (lines.Length < 10 || lines[0] != "CCSS" ||
                !lines.Contains("SPECTRAL_BANDS 401") ||
                !lines.Contains("SPECTRAL_START_NM 380") ||
                !lines.Contains("SPECTRAL_END_NM 780") ||
                !lines.Contains("NUMBER_OF_FIELDS 402") ||
                !lines.Contains(Fields)) {
                throw new FormatException("Previsto CCSS nel formato locale a 401 bande.");
            }
            int begin = Array.IndexOf(lines, "BEGIN_DATA");
            int end = Array.IndexOf(lines, "END_DATA");
            if (begin < 1 || end - begin < 4 || !lines.Contains("NUMBER_OF_SETS " + (end - begin - 1))) {
                throw new FormatException("Tabella CCSS incompleta");
            }
            var data = new List<string>();
            for (int i = begin + 1; i < end; i++) {
                var row = Regex.Split(lines[i], @"\s+").Skip(1).ToArray();
                CheckRow(row);
                data.AddRange(row);
            }
            return data.ToArray();
        }

        // Accepts both the strict 401-band Q90T.ccss format and any valid standard ArgyllCMS / DisplayCAL CGATS CCSS file.
        public static void ValidateAnyCcss(string text) {
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("File CCSS vuoto");
            var lines = text.Split('\n').Select(x => x.Trim()).Where(x => x != "" && !x.StartsWith("#")).ToArray();
            if (lines.Length < 6 || !string.Equals(lines[0], "CCSS", StringComparison.OrdinalIgnoreCase)) {
                throw new FormatException("Intestazione CCSS mancante");
            }
            int begin = Array.IndexOf(lines, "BEGIN_DATA");
            int end = Array.IndexOf(lines, "END_DATA");
            if (begin < 1 || end - begin < 2) throw new FormatException("Sezione BEGIN_DATA / END_DATA incompleta");
        }

        public static List<string> DiscoverCcssFiles() {
            var found = new List<string>();
            var dirs = new List<string> { Local.Root, Path.Combine(Local.Root, @"argyll\data") };
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData)) {
                dirs.Add(Path.Combine(appData, "ArgyllCMS"));
                dirs.Add(Path.Combine(appData, @"DisplayCAL\storage"));
            }
            foreach (string d in dirs) {
                try {
                    if (!Directory.Exists(d)) continue;
                    foreach (string f in Directory.GetFiles(d, "*.ccss", SearchOption.AllDirectories)) {
                        if (!found.Contains(f, StringComparer.OrdinalIgnoreCase)) found.Add(f);
                    }
                } catch { }
            }
            return found;
        }
    }
}
