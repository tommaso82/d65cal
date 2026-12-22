// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace D65Cal {
    public class ControlSpec {
        public string Key;
        public string Method;
        public string Label;
        public string Group;
        public bool IsEnum;
        public int Min;
        public int Max;
        public string[] AllowedValues;
        public bool Writable;
    }

    public static class SamsungProtocol {
        public static readonly HashSet<string> ReadAllowed = new HashSet<string>(StringComparer.Ordinal) {
            "getTVStates", "getVideoStates", "getDeviceInformation",
            "backlightControl", "brightnessControl", "contrastControl", "sharpnessControl", "colorControl", "tintControl",
            "applyPictureSettingsControl", "colorToneControl",
            "localDimmingControl", "filmModeControl", "contrastEnhancerControl", "digitalCleanViewControl",
            "autoMotionPlusControl", "AMP.blurReductionControl", "AMP.judderReductionControl", "AMP.LEDClearMotionControl",
            "WB2PointControl", "WB20PointModeControl", "WB20P.IntervalControl",
            "WB20P.RedControl", "WB20P.GreenControl", "WB20P.BlueControl",
            "gammaModeControl", "gamma.BT1886Control", "gamma.ST2084Control", "gamma.HLGControl",
            "RGBOnlyModeControl", "colorSpaceControl", "colorSpace.ColorControl",
            "colorSpace.RedControl", "colorSpace.GreenControl", "colorSpace.BlueControl",
            "colorSpaceGamutControl", "HDRToneMappingControl", "peakBrightnessControl", "gameModeControl",
            "brightnessOptimizationControl", "energySavingSolutionControl", "motionLightingControl",
            "autoPowerSavingControl", "autoHDRRemasteringControl", "colorBoosterControl"
        };

        // Strictly picture-calibration-only write whitelist.
        // Service menu, factory reset, power, input switching, network, apps are NEVER allowed.
        public static readonly HashSet<string> WriteAllowed = new HashSet<string>(StringComparer.Ordinal) {
            "backlightControl", "brightnessControl", "contrastControl", "sharpnessControl", "colorControl", "tintControl",
            "localDimmingControl", "contrastEnhancerControl", "colorToneControl",
            "digitalCleanViewControl", "autoMotionPlusControl", "filmModeControl",
            "gammaModeControl", "gamma.BT1886Control", "gamma.ST2084Control", "gamma.HLGControl",
            "WB2PointControl", "WB20PointModeControl", "WB20P.IntervalControl",
            "WB20P.RedControl", "WB20P.GreenControl", "WB20P.BlueControl",
            "RGBOnlyModeControl", "colorSpaceControl", "colorSpace.ColorControl",
            "colorSpace.RedControl", "colorSpace.GreenControl", "colorSpace.BlueControl"
        };

        public static readonly List<ControlSpec> Catalog = new List<ControlSpec> {
            Num("backlight", "backlightControl", "Luminosità pannello (Backlight)", "Immagine", 0, 50),
            Num("brightness", "brightnessControl", "Dettaglio ombre (Brightness)", "Immagine", -5, 5),
            Num("contrast", "contrastControl", "Contrasto", "Immagine", 0, 50),
            Num("sharpness", "sharpnessControl", "Nitidezza", "Immagine", 0, 20),
            Num("color", "colorControl", "Colore", "Immagine", 0, 50),
            Num("tint", "tintControl", "Tinta", "Immagine", -50, 50),
            EnumCtrl("localDimming", "localDimmingControl", "Attenuazione locale (Local Dimming)", "Immagine", "Low", "Standard", "High"),
            EnumCtrl("contrastEnhancer", "contrastEnhancerControl", "Ottimizzazione contrasto", "Immagine", "Off", "Low", "High"),
            EnumCtrl("colorTone", "colorToneControl", "Tono colore", "Immagine", "Cool", "Standard", "Warm1", "Warm2"),
            EnumCtrl("gammaMode", "gammaModeControl", "Modalità gamma", "Curva", "BT.1886", "2.2", "ST.2084", "HLG"),
            Num("gamma.BT1886", "gamma.BT1886Control", "Gamma BT.1886", "Curva", -3, 3),
            Num("gamma.ST2084", "gamma.ST2084Control", "Gamma ST.2084 (HDR10)", "Curva", -3, 3),
            Num("gamma.HLG", "gamma.HLGControl", "Gamma HLG", "Curva", -3, 3),
            Num("R-Gain", "WB2PointControl", "WB 2pt · R-Gain", "WB 2 Punti", -50, 50),
            Num("G-Gain", "WB2PointControl", "WB 2pt · G-Gain", "WB 2 Punti", -50, 50),
            Num("B-Gain", "WB2PointControl", "WB 2pt · B-Gain", "WB 2 Punti", -50, 50),
            Num("R-Offset", "WB2PointControl", "WB 2pt · R-Offset", "WB 2 Punti", -50, 50),
            Num("G-Offset", "WB2PointControl", "WB 2pt · G-Offset", "WB 2 Punti", -50, 50),
            Num("B-Offset", "WB2PointControl", "WB 2pt · B-Offset", "WB 2 Punti", -50, 50),
            EnumCtrl("WB20PointMode", "WB20PointModeControl", "WB 20 Punti", "WB 20 Punti", "Off", "On"),
            EnumCtrl("WB20P.Interval", "WB20P.IntervalControl", "WB 20pt · Intervallo", "WB 20 Punti",
                "5%","10%","15%","20%","25%","30%","35%","40%","45%","50%","55%","60%","65%","70%","75%","80%","85%","90%","95%","100%"),
            Num("WB20P.Red", "WB20P.RedControl", "WB 20pt · Rosso", "WB 20 Punti", -50, 50),
            Num("WB20P.Green", "WB20P.GreenControl", "WB 20pt · Verde", "WB 20 Punti", -50, 50),
            Num("WB20P.Blue", "WB20P.BlueControl", "WB 20pt · Blu", "WB 20 Punti", -50, 50),
            EnumCtrl("RGBOnlyMode", "RGBOnlyModeControl", "Modalità solo RGB", "Colore / CMS", "Off", "Red", "Green", "Blue"),
            EnumCtrl("colorSpace", "colorSpaceControl", "Spazio colore", "Colore / CMS", "Auto", "Native", "Custom"),
            EnumCtrl("colorSpace.Color", "colorSpace.ColorControl", "CMS · Asse attivo", "Colore / CMS", "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow"),
            Num("colorSpace.Red", "colorSpace.RedControl", "CMS · Rosso", "Colore / CMS", 0, 100),
            Num("colorSpace.Green", "colorSpace.GreenControl", "CMS · Verde", "Colore / CMS", 0, 100),
            Num("colorSpace.Blue", "colorSpace.BlueControl", "CMS · Blu", "Colore / CMS", 0, 100),
            EnumCtrl("digitalCleanView", "digitalCleanViewControl", "Riduzione rumore (Digital Clean View)", "Elaborazione", "Off", "Auto"),
            EnumCtrl("autoMotionPlus", "autoMotionPlusControl", "Nitidezza movimento (Auto Motion Plus)", "Elaborazione", "Off", "Auto", "Custom"),
            EnumCtrl("filmMode", "filmModeControl", "Modalità film (elaborazione)", "Elaborazione", "Off", "Auto")
        };

        static ControlSpec Num(string key, string method, string label, string group, int min, int max) {
            return new ControlSpec { Key = key, Method = method, Label = label, Group = group, IsEnum = false, Min = min, Max = max, Writable = true };
        }

        static ControlSpec EnumCtrl(string key, string method, string label, string group, params string[] allowed) {
            return new ControlSpec { Key = key, Method = method, Label = label, Group = group, IsEnum = true, AllowedValues = allowed, Writable = true };
        }

        public static ControlSpec FindSpec(string key) {
            return Catalog.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsValidWb20Interval(string value) {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return Regex.IsMatch(value.Trim(), @"^(5|[1-9][05]|100)%?$");
        }

        public static Fields ReadPacket(string method, int id, string grant) {
            bool pair = method == "createAccessToken";
            if (!pair && (!ReadAllowed.Contains(method) || string.IsNullOrEmpty(grant))) {
                throw new InvalidOperationException("Lettura non ammessa o TV non associato.");
            }
            var payload = new Fields {
                { "jsonrpc", "2.0" },
                { "method", method },
                { "id", id }
            };
            if (!pair) payload["params"] = new Fields { { "AccessToken", grant } };
            return payload;
        }

        public static Fields WritePacket(string method, int id, string grant, Fields parameters) {
            if (!WriteAllowed.Contains(method) || string.IsNullOrEmpty(grant)) {
                throw new InvalidOperationException("Scrittura non ammessa per il metodo " + method);
            }
            if (parameters == null || parameters.Count == 0) {
                throw new ArgumentException("Nessun parametro di scrittura fornito");
            }
            var p = new Fields { { "AccessToken", grant } };
            foreach (var kv in parameters) {
                if (string.Equals(kv.Key, "AccessToken", StringComparison.OrdinalIgnoreCase)) continue;
                var spec = FindSpec(kv.Key);
                if (spec == null || !spec.Writable || !string.Equals(spec.Method, method, StringComparison.Ordinal)) {
                    throw new InvalidOperationException("Parametro " + kv.Key + " non ammesso per " + method);
                }
                if (spec.IsEnum) {
                    string sv = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                    if (!spec.AllowedValues.Any(a => string.Equals(a, sv, StringComparison.OrdinalIgnoreCase))) {
                        throw new ArgumentOutOfRangeException(kv.Key, "Valore non ammesso: " + sv);
                    }
                    p[spec.Key] = spec.AllowedValues.First(a => string.Equals(a, sv, StringComparison.OrdinalIgnoreCase));
                } else {
                    int iv = Convert.ToInt32(kv.Value, CultureInfo.InvariantCulture);
                    if (iv < spec.Min || iv > spec.Max) {
                        throw new ArgumentOutOfRangeException(kv.Key, "Valore fuori limiti [" + spec.Min + ".." + spec.Max + "]: " + iv);
                    }
                    p[spec.Key] = iv;
                }
            }
            return new Fields {
                { "jsonrpc", "2.0" },
                { "method", method },
                { "id", id },
                { "params", p }
            };
        }

        // Automatic Q90T pre-calibration audit based on real read values
        public static List<TvAuditItem> Audit(Dictionary<string, string> values) {
            var list = new List<TvAuditItem>();
            string v;

            if (values.TryGetValue("pictureMode", out v)) {
                bool good = string.Equals(v, "Movie", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(v, "Filmmaker", StringComparison.OrdinalIgnoreCase);
                list.Add(new TvAuditItem {
                    Field = "pictureMode", Value = v, Severity = good ? "ok" : "warn",
                    Message = good
                        ? "Modalità adatta alla calibrazione di riferimento."
                        : "Consigliata modalità Film (Movie) o Filmmaker per disattivare elaborazioni nascoste."
                });
            }
            if (values.TryGetValue("contrastEnhancer", out v)) {
                bool off = string.Equals(v, "Off", StringComparison.OrdinalIgnoreCase);
                list.Add(new TvAuditItem {
                    Field = "contrastEnhancer", Value = v, Severity = off ? "ok" : "warn",
                    Message = off
                        ? "Ottimizzazione contrasto disattivata: EOTF/gamma non alterati dinamicamente."
                        : "Attivo (" + v + "): altera dinamicamente gamma e luminanza in base alla scena. Impostare su Off prima di calibrare."
                });
            }
            if (values.TryGetValue("colorTone", out v)) {
                bool warm2 = string.Equals(v, "Warm2", StringComparison.OrdinalIgnoreCase);
                list.Add(new TvAuditItem {
                    Field = "colorTone", Value = v, Severity = warm2 ? "ok" : "warn",
                    Message = warm2
                        ? "Warm2 è il punto di partenza più vicino al bianco D65 (6500 K) sul Q90T."
                        : "Consigliato Warm2 per partire vicino a D65 senza sacrificare margine sui Gain RGB."
                });
            }
            if (values.TryGetValue("digitalCleanView", out v)) {
                bool off = string.Equals(v, "Off", StringComparison.OrdinalIgnoreCase);
                list.Add(new TvAuditItem {
                    Field = "digitalCleanView", Value = v, Severity = off ? "ok" : "warn",
                    Message = off
                        ? "Riduzione rumore disattivata."
                        : "Attivo (" + v + "): disattivare su Off per preservare l'integrità del segnale di misura."
                });
            }
            if (values.TryGetValue("sharpness", out v)) {
                int sh;
                if (int.TryParse(v, out sh)) {
                    list.Add(new TvAuditItem {
                        Field = "sharpness", Value = v, Severity = sh == 0 ? "ok" : "warn",
                        Message = sh == 0
                            ? "Nitidezza a 0: nessuna enfatizzazione artificiale dei bordi."
                            : "Valore " + sh + ": per calibrazione riferimento impostare Nitidezza a 0."
                    });
                }
            }
            if (values.TryGetValue("autoMotionPlus", out v)) {
                bool off = string.Equals(v, "Off", StringComparison.OrdinalIgnoreCase);
                list.Add(new TvAuditItem {
                    Field = "autoMotionPlus", Value = v, Severity = off ? "ok" : "info",
                    Message = off
                        ? "Interpolazione movimento disattivata."
                        : "Attivo (" + v + "): assicurarsi che LED Clear Motion (BFI) sia Off durante le misure perché abbatte la luminanza e introduce flicker PWM."
                });
            }
            if (values.TryGetValue("localDimming", out v)) {
                list.Add(new TvAuditItem {
                    Field = "localDimming", Value = v, Severity = "info",
                    Message = "Local Dimming = " + v + ". Mantenerlo sul livello usato nella visione reale (es. Standard in SDR, Standard/Alto in HDR) e verificare l'area finestra (10% vs 100%)."
                });
            }
            return list;
        }
    }

    public sealed class UnsupportedRead : IOException {
        public readonly string MethodName;
        public readonly int RpcCode;
        public UnsupportedRead(string method, int code) : base(method + " · risposta RPC " + code) {
            MethodName = method;
            RpcCode = code;
        }
    }
}
