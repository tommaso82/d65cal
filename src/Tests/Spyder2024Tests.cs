// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Web.Script.Serialization;

namespace D65Cal {
    public partial class Tests {
        static void Spyder2024Tests() {
            const string usb = "  2 = 'usb:/bus0/dev2 (Datacolor Spyder 2024)'\r\n";
            const string help = "  1 = 'usb: Datacolor Spyder5'\r\n" + usb +
                " -y l                Spyder 2024: General [Default,CB1]\r\n" +
                "    b                Spyder 2024: Wide Gamut LED\r\n" +
                "    h                Spyder 2024: High Brightness\r\n" +
                "    e                SpyderX2: Standard LED\r\n" +
                "    m                Spyder 2024: CCMX user profile\r\n";
            var meters = Argyll.DetectAll(help);
            Assert(meters.Count == 2 && meters[0].IsSpyder5 && !meters[0].IsSpyder2024 &&
                meters[1].IsSpyder2024 && !meters[1].IsSpyder5 && meters[1].TechnologyCodes == "lbh",
                "Spyder 2024 · solo tecnologie interne della sonda selezionata");
            Assert(!Spyder2024.Matches("Datacolor SpyderX2") && !Spyder2024.Matches("Datacolor Spyder 5") &&
                Spyder2024.Matches("Datacolor SpyderPro (2024)"), "Identificazione Spyder");
            Throws<IOException>(() => Argyll.Detect(help));
            var cfg = new Setup { MeterPort = 2, Hardware = true, Hdr = true, SelectedMeterName = meters[1].Name };
            Assert(Argyll.SelectDevice(meters,cfg) == meters[1], "Porta esplicita");
            Throws<IOException>(() => Argyll.SelectDevice(Argyll.DetectAll(usb.Replace("2024","5")),cfg));

            var dev = Argyll.DetectAll(usb).Single();
            Argyll.ResolvedCorrection corr;
            Assert(Argyll.MeasurementArgs(cfg,dev,out corr) == "-e -c 2 -y l" && cfg.Ceiling == 3000,
                "General e soglia HDR");
            cfg.Hdr = false;
            Assert(cfg.Ceiling == 200, "Soglia SDR invariata");
            cfg.Hdr = true;
            cfg.Ceiling = 1800;
            var before = cfg.AcquisitionKey();
            foreach (var code in new[] {"l","e","b","i","h","o","m"}) {
                cfg.DisplayTechnology = code;
                Assert(Argyll.MeasurementArgs(cfg,dev,out corr) == "-e -c 2 -y " + code &&
                    cfg.Ceiling == 1800 && !string.IsNullOrEmpty(cfg.DisplayTechnologyLabel),
                    "Selettore e soglia manuale " + code);
            }
            Assert(cfg.AcquisitionKey() != before && cfg.Clone().Ceiling == 1800, "Invalidazione delle misure");
            Throws<IOException>(() => Argyll.MeasurementArgs(cfg,meters[1],out corr));
            cfg.DisplayTechnology = "l -X altra";
            Throws<InvalidOperationException>(() => Argyll.MeasurementArgs(cfg,dev,out corr));
            cfg.DisplayTechnology = "b";
            Throws<IOException>(() => Argyll.MeasurementArgs(cfg.Clone(),meters[0],out corr));
            var old = new Setup { Hardware = true, Hdr = true };
            Assert(Argyll.MeasurementArgs(old,meters[0],out corr) == "-e -c 1" && old.Ceiling == 200,
                "Spyder5 invariata");
            VerifyTechnologyReport(cfg,"Wide Gamut LED");

            const string matrix = "CCMX\nDESCRIPTOR \"Test\"\nINSTRUMENT \"Datacolor Spyder 2024\"\n" +
                "DISPLAY \"Test LCD\"\nDISPLAY_TYPE_BASE_ID \"1\"\nCOLOR_REP \"XYZ\"\n" +
                "NUMBER_OF_FIELDS 3\nBEGIN_DATA_FORMAT\nXYZ_X XYZ_Y XYZ_Z\nEND_DATA_FORMAT\n" +
                "NUMBER_OF_SETS 3\nBEGIN_DATA\n1.0 0 0\n0 1.0 0\n0 0 1.0\nEND_DATA\n";
            foreach (string bad in new[] { matrix.Replace("2024","5"), matrix.Replace("\"1\"","\"2\""),
                matrix.Replace("XYZ_Y","XYZ_X"), matrix.Replace("0 1.0 0","0 NaN 0"),
                matrix.Replace("0 0 1.0","0 0 0"), matrix.Replace("0 0 1.0\n",""),
                matrix.Replace("NUMBER_OF_SETS 3","NUMBER_OF_SETS 2") })
                Throws<FormatException>(() => Ccmx.Validate(bad,dev.Name));
            Throws<FormatException>(() => Ccmx.Validate(matrix,meters[0].Name));

            string dir = Local.Folder("verifiche/Spyder 2024 " + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir,"Q90T test.ccmx");
            File.WriteAllText(file,matrix);
            cfg.Correction = file;
            string args = Argyll.MeasurementArgs(cfg,dev,out corr);
            Assert(args == "-e -c 2 -X \"" + file + "\"" && cfg.DisplayTechnology == "l" &&
                cfg.CorrectionIdentity.Contains(corr.Hash) && cfg.Correction == file, "CCMX · base unica, file e hash");
            VerifyTechnologyReport(cfg,"General (CB1) + CCMX");
            string key = cfg.AcquisitionKey();
            File.WriteAllText(file,matrix.Replace("1.0 0 0","1.1 0 0"));
            Argyll.MeasurementArgs(cfg,dev,out corr);
            Assert(cfg.AcquisitionKey() != key, "CCMX modificata · invalidazione");
            string prefs = Path.Combine(dir,"preferences.json");
            LocalPrefs.SaveCorrection("Q90T.ccss",prefs);
            LocalPrefs.SaveSpyder2024("b",file,prefs);
            var saved = LocalPrefs.Load(prefs);
            Assert(saved.CorrectionPath == "Q90T.ccss" && saved.Spyder2024CorrectionPath == file &&
                saved.Spyder2024Technology == "b" && LocalPrefs.ResolveInitialCorrectionIndex("",new[]{file},true) == 0,
                "Preferenze separate e nessuna CCMX implicita");
            File.Delete(file);
            Throws<IOException>(() => Argyll.MeasurementArgs(cfg,dev,out corr));
            cfg.Correction = Path.ChangeExtension(file,"ccss");
            File.WriteAllText(cfg.Correction,"CCSS\nSPECTRAL_BANDS 3\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 1 1 1\nEND_DATA\n");
            Throws<IOException>(() => Argyll.MeasurementArgs(cfg,dev,out corr));
        }

        static void VerifyTechnologyReport(Setup cfg, string label) {
            using (var rep = new Report(cfg,"Spyder 2024")) {
                rep.Complete("OK");
                string json = File.ReadAllText(rep.FileName("condizioni.json"));
                var data = new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(json);
                string html = WebUtility.HtmlDecode(File.ReadAllText(rep.FileName("report.html")));
                Assert((string)data["DisplayTechnologyLabel"] == label && html.Contains(label) &&
                    (string.IsNullOrEmpty(cfg.Correction) || (html.Contains(cfg.CorrectionIdentity) &&
                    !json.Contains(Path.GetFileName(Path.GetDirectoryName(cfg.Correction))))), "Rapporto · " + label);
            }
        }
    }
}
