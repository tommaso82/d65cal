// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace D65Cal {
    internal static class Spyder2024 {
        // ArgyllCMS 3.4+ spydX2 driver. Never pass arbitrary help text to spotread.
        internal const string Codes = "lebihom"; // l, e, b, i, h, o, m in driver order
        static readonly string[] Names = { "General", "Standard LED", "Wide Gamut LED",
            "GB LED", "High Brightness", "OLED", "Mini-LED" };

        internal static bool Matches(string name) {
            return Regex.IsMatch(name ?? "", @"\bSpyder\s*(?:Pro\s*)?\(?2024\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static string Available(string help) {
            var found = new HashSet<char>();
            foreach (Match m in Regex.Matches(help,
                @"(?im)^[ \t]*(?:-y[ \t]*)?([a-z])(?:\|[^ \t\r\n]+)?[ \t]+(?:Datacolor )?Spyder\s*2024:[ \t]*([^\r\n\[]+)")) {
                char code = m.Groups[1].Value[0];
                int index = Codes.IndexOf(code);
                if (index >= 0 && string.Equals(Names[index], m.Groups[2].Value.Trim(), StringComparison.OrdinalIgnoreCase))
                    found.Add(code);
            }
            // Some USB backends only print the instrument list during discovery.
            return found.Count == 0 ? Codes : new string(Codes.Where(found.Contains).ToArray());
        }

        internal static string Label(string code) {
            int index = code != null && code.Length == 1 ? Codes.IndexOf(code[0]) : -1;
            if (index < 0) throw new InvalidOperationException("Tecnologia display non valida per Spyder 2024.");
            return Names[index];
        }
    }

    internal static class MeterGuidance {
        internal static bool IsSpyder4Or5(string name) {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (Spyder2024.Matches(name)) return false;
            return Regex.IsMatch(name, @"\bSpyder\s*[45]\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static bool DefaultIncludeWb20Node5Pct(string meterName) {
            // Entry-level Spyder4/5 colorimeters take ~90-100s at 5% IRE (~0.2 nit) with high chromatic uncertainty;
            // faster/higher-sensitivity meters (Spyder 2024, i1Display/Calibrite, Klein, Spectros, Simulator) can opt in freely.
            return !IsSpyder4Or5(meterName);
        }

        internal static string Wb20Node5PctWarning(string meterName) {
            if (!IsSpyder4Or5(meterName)) return null;
            return "Avviso Spyder4/5 · al 5% IRE (~0.15–0.25 nit) la lettura richiede ~90–100 s con incertezza cromatica elevata; consigliato partire dal 10% IRE.";
        }
    }

    internal static class Ccmx {
        internal static bool IsMatrix(string path) {
            return path != null && path.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase);
        }

        // Validate the same bytes used for the report identity. Argyll applies the
        // matrix once, using the file's base calibration. It does not check INSTRUMENT.
        internal static void Validate(string text, string meter) {
            var lines = text.Split(new[] { '\r', '\n' }).Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("#")).ToArray();
            int fmt = Array.IndexOf(lines, "BEGIN_DATA_FORMAT");
            int data = Array.IndexOf(lines, "BEGIN_DATA");
            if (fmt < 1 || lines[0] != "CCMX" || data != fmt + 4 || data + 5 != lines.Length ||
                lines[fmt+2] != "END_DATA_FORMAT" || lines[data+4] != "END_DATA" ||
                !Regex.IsMatch(lines[fmt+1], @"^XYZ_X\s+XYZ_Y\s+XYZ_Z$") ||
                !Regex.IsMatch(lines[fmt-1], @"^NUMBER_OF_FIELDS\s+3$") ||
                !Regex.IsMatch(lines[data-1], @"^NUMBER_OF_SETS\s+3$"))
                throw new FormatException("CCMX non valida. Serve una matrice XYZ 3×3 in formato ArgyllCMS.");

            var keys = new[] { "COLOR_REP", "INSTRUMENT", "DISPLAY_TYPE_BASE_ID", "DISPLAY", "TECHNOLOGY" };
            var headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1).Take(fmt-2)) {
                var fields = line.Split(new[] {' ', '\t'}, 2, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 2 || !keys.Contains(fields[0],StringComparer.OrdinalIgnoreCase)) continue;
                if (headers.ContainsKey(fields[0])) throw new FormatException("Campo CCMX duplicato.");
                var value = fields[1].Trim().Trim('"').Trim();
                if (value.Length == 0) throw new FormatException("Campo CCMX vuoto.");
                headers.Add(fields[0],value);
            }
            string instrument, space, id;
            if (!headers.TryGetValue("INSTRUMENT",out instrument) || !headers.TryGetValue("COLOR_REP",out space) ||
                space != "XYZ" || !(headers.ContainsKey("DISPLAY") || headers.ContainsKey("TECHNOLOGY")))
                throw new FormatException("CCMX priva di sonda, display o spazio XYZ.");
            if (!string.IsNullOrEmpty(meter)) {
                if (Spyder2024.Matches(meter)) {
                    if (!Spyder2024.Matches(instrument) || !headers.TryGetValue("DISPLAY_TYPE_BASE_ID",out id) || id != "1")
                        throw new FormatException("Serve una CCMX per Spyder 2024 con base General (CB1).");
                } else if (Spyder2024.Matches(instrument) || !Regex.IsMatch(meter, @"(?<!\w)" +
                    Regex.Escape(instrument) + @"(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    throw new FormatException("La CCMX è per " + instrument + ". Controlla la sonda selezionata.");
            }
            var v = new double[9];
            for (int i = 0; i < 3; i++) {
                var row = Regex.Split(lines[data+1+i], @"\s+");
                if (row.Length != 3) throw new FormatException("Riga CCMX incompleta.");
                for (int j = 0; j < 3; j++) {
                    double x;
                    if (!double.TryParse(row[j],NumberStyles.Float,CultureInfo.InvariantCulture,out x) ||
                        double.IsInfinity(x) || double.IsNaN(x)) throw new FormatException("Valore CCMX non valido.");
                    v[3*i+j] = x;
                }
            }
            double det = v[0]*(v[4]*v[8]-v[5]*v[7]) - v[1]*(v[3]*v[8]-v[5]*v[6]) + v[2]*(v[3]*v[7]-v[4]*v[6]);
            if (!(Math.Abs(det) > 1e-12) || double.IsInfinity(det)) throw new FormatException("Matrice CCMX singolare.");
        }
    }
}
