// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace D65Cal {
    public class SamsungSnapshot {
        public string InputSource;
        public string PictureMode;
        public string PictureSize;
        public string GammaMode;
        public string Context;
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Missing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Full 20-point WB grid ("5%".."100%" -> [R, G, B]) and 6-axis CMS grid ("Red".."Yellow" -> [R, G, B])
        public Dictionary<string, int[]> Wb20Grid = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int[]> CmsGrid = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        public List<TvAuditItem> Audit = new List<TvAuditItem>();
        public string ReportText;
        public bool ContextVerified;
        public bool FullGridsCaptured;
    }

    public class TvBackupRecord {
        public string Timestamp;
        public string Ip;
        public string Context;
        public Dictionary<string, string> Values;
        public Dictionary<string, int[]> Wb20Grid;
        public Dictionary<string, int[]> CmsGrid;
        public string Digest;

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
    }

    public sealed class SamsungClient {
        readonly Uri address;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 131072, RecursionLimit = 16 };
        readonly Func<string, Fields, Fields> customTransport; // For unit tests
        string pin;
        string grant;
        int serial;

        public string Ip { get { return address != null ? address.Host : "mock"; } }
        public string CertFingerprint { get { return pin ?? ""; } }
        public bool IsPaired { get { return !string.IsNullOrEmpty(grant); } }
        public bool WriteUnlocked { get; private set; }
        public SamsungSnapshot LastSnapshot { get; private set; }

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
        internal SamsungClient(Func<string, Fields, Fields> transport, string testToken) {
            customTransport = transport;
            grant = testToken;
            pin = "TEST_CERT_PIN";
        }

        public void SetWriteUnlocked(bool unlocked) {
            if (unlocked && !IsPaired) throw new InvalidOperationException("Associare il TV prima di sbloccare la scrittura.");
            WriteUnlocked = unlocked;
        }

        internal const string MenuHelp =
            "Sul TV acceso controlla Impostazioni → Generali → Rete → Impostazioni avanzate (o esperto).\n" +
            "Verifica Telecomando IP (IP Remote) e Accensione con dispositivo mobile, poi riprova.";

        public static string ConnectionError(Exception error) {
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

        Fields SendPacket(string method, Fields payload, CancellationToken cancel, Func<string, bool> confirmCert) {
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
            request.Timeout = request.ReadWriteTimeout = pair ? 45000 : 7000;
            request.Accept = request.ContentType = "application/json";
            request.ContentLength = bytes.Length;
            request.ServerCertificateValidationCallback = (sender, cert, chain, errors) => {
                if (cert == null) return false;
                string hash = Local.Hash(cert.GetRawCertData());
                if (pin == null && pair && confirmCert != null && confirmCert(hash)) pin = hash;
                return hash == pin && !cancel.IsCancellationRequested;
            };

            cancel.ThrowIfCancellationRequested();
            int expectedId = Convert.ToInt32(payload["id"], CultureInfo.InvariantCulture);
            using (cancel.Register(request.Abort)) {
                using (var output = request.GetRequestStream()) output.Write(bytes, 0, bytes.Length);
                using (var response = request.GetResponse())
                using (var input = new StreamReader(response.GetResponseStream())) {
                    var buf = new char[131073];
                    int n = input.ReadBlock(buf, 0, buf.Length);
                    if (n == buf.Length) throw new IOException("Risposta TV eccessiva");
                    Fields data;
                    try {
                        data = json.Deserialize<Fields>(new string(buf, 0, n));
                    } catch {
                        throw new IOException("Risposta JSON TV non valida");
                    }
                    if (data == null || !data.ContainsKey("id") || Convert.ToString(data["id"]) != expectedId.ToString(CultureInfo.InvariantCulture) ||
                        !data.ContainsKey("jsonrpc") || !object.Equals(data["jsonrpc"], "2.0")) {
                        throw new IOException("TV · risposta non corrispondente a " + method);
                    }
                    object fault;
                    if (data.TryGetValue("error", out fault)) {
                        var err = fault as Fields;
                        object rawCode;
                        int code;
                        if (!pair && err != null && err.TryGetValue("code", out rawCode) && int.TryParse(Convert.ToString(rawCode), out code)) {
                            if (code == -32010 || code == -32700) {
                                throw new UnauthorizedAccessException("IP Remote · autorizzazione rifiutata (RPC " + code + "). Riassociare il TV.");
                            }
                            throw new UnsupportedRead(method, code);
                        }
                        throw new IOException("TV · " + method + " rifiutato");
                    }
                    if (!data.ContainsKey("result") || !(data["result"] is Fields)) {
                        throw new IOException("TV · " + method + " non disponibile o senza risultato");
                    }
                    return (Fields)data["result"];
                }
            }
        }

        // Direct TLS pairing flow identical to 0.1.3: verifies certificate SHA-256 right inside the
        // createAccessToken HTTPS 1516 handshake (no fragile separate pre-probe request).
        public void Pair(Func<string, bool> confirmCert, CancellationToken cancel) {
            int id = ++serial;
            var packet = SamsungProtocol.ReadPacket("createAccessToken", id, null);
            var r = SendPacket("createAccessToken", packet, cancel, confirmCert);
            object v;
            if (!r.TryGetValue("AccessToken", out v) || !(v is string) || string.IsNullOrWhiteSpace((string)v)) {
                throw new IOException("Associazione non autorizzata sul TV.");
            }
            grant = (string)v;
        }

        public Fields ReadMethod(string method, CancellationToken cancel) {
            int id = ++serial;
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
                (!string.IsNullOrEmpty(grant) && s.Contains(grant)) ||
                Regex.IsMatch(s, @"[{}\[\]]|token|password|secret|credential|serial|auth", RegexOptions.IgnoreCase)) {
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
            var states = ReadMethod("getTVStates", cancel);
            string inp = ExtractValue(states, "inputSource") ?? "?";
            string mode = ExtractValue(states, "pictureMode") ?? "?";
            string gamma = "";
            try {
                gamma = ExtractValue(ReadMethod("gammaModeControl", cancel), "gammaMode") ?? "";
            } catch (UnsupportedRead) { }
            return inp + "|" + mode + "|" + gamma;
        }

        // Write a single verified control with context check and readback confirmation!
        public Dictionary<string, object> WriteVerified(string key, object newValue, string expectedContext, CancellationToken cancel) {
            if (!WriteUnlocked) {
                throw new InvalidOperationException("Modalità scrittura TV bloccata. Sbloccare esplicitamente prima di modificare il TV.");
            }
            var spec = SamsungProtocol.FindSpec(key);
            if (spec == null || !spec.Writable) {
                throw new InvalidOperationException("Controllo non scrivibile: " + key);
            }
            if (!string.IsNullOrEmpty(expectedContext)) {
                string liveCtx = ReadActiveContext(cancel);
                if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato (" + expectedContext + " → " + liveCtx + "). Scrittura bloccata per sicurezza.");
                }
            }

            string before = null;
            try { before = ReadSingleValue(spec.Key, cancel); } catch (UnsupportedRead) { }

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
                paramDict[spec.Key] = Convert.ToInt32(newValue, CultureInfo.InvariantCulture);
            } else {
                paramDict[spec.Key] = newValue;
            }

            int id = ++serial;
            var packet = SamsungProtocol.WritePacket(spec.Method, id, grant, paramDict);
            SendPacket(spec.Method, packet, cancel, null);

            // Mandatory readback verification
            string confirmed = ReadSingleValue(spec.Key, cancel);
            string expectedStr = Convert.ToString(newValue, CultureInfo.InvariantCulture);
            if (!string.Equals(confirmed, expectedStr, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Verifica rilettura fallita per " + spec.Key + ": inviato '" + expectedStr + "', letto '" + (confirmed ?? "null") + "'.");
            }
            if (LastSnapshot != null) LastSnapshot.Values[spec.Key] = confirmed;

            return new Dictionary<string, object> {
                { "key", spec.Key },
                { "before", before },
                { "after", confirmed },
                { "verified", true }
            };
        }

        // Safe 1-step reversible test: backlight +1 (or -1 if 50), verify readback, restore, verify readback.
        public Dictionary<string, object> TestReversibleWrite(CancellationToken cancel) {
            if (!WriteUnlocked) throw new InvalidOperationException("Sbloccare prima la modalità scrittura TV.");
            string ctx = ReadActiveContext(cancel);
            string origStr = ReadSingleValue("backlight", cancel);
            int orig;
            if (!int.TryParse(origStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out orig)) {
                throw new IOException("Impossibile leggere backlight iniziale per il test.");
            }
            int probe = orig < 50 ? orig + 1 : orig - 1;
            WriteVerified("backlight", probe, ctx, cancel);
            try {
                WriteVerified("backlight", orig, ctx, cancel);
            } catch (Exception ex) {
                throw new IOException("Test scrittura applicato (" + orig + "→" + probe + ") ma ripristino fallito: " + ex.Message, ex);
            }
            return new Dictionary<string, object> {
                { "ok", true },
                { "control", "backlight" },
                { "original", orig },
                { "tested", probe },
                { "restored", orig },
                { "message", "Scrittura verificata e ripristinata con successo: backlight " + orig + " → " + probe + " → " + orig }
            };
        }

        public SamsungSnapshot CaptureStructured(bool includeExtra, CancellationToken cancel, Action<string> progress) {
            if (!IsPaired) throw new InvalidOperationException("Prima associare il TV.");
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
            if (IsEq(snap.GammaMode, "BT.1886") || IsEq(snap.GammaMode, "BT1886")) {
                rec(ask("gamma.BT1886Control"), "gamma.BT1886", "Correzione BT.1886");
            } else if (IsEq(snap.GammaMode, "ST.2084") || IsEq(snap.GammaMode, "ST2084")) {
                rec(ask("gamma.ST2084Control"), "gamma.ST2084", "Correzione ST.2084");
            } else if (IsEq(snap.GammaMode, "HLG")) {
                rec(ask("gamma.HLGControl"), "gamma.HLG", "Correzione HLG");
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
            if (snap.Values.TryGetValue("autoMotionPlus", out amp) && IsEq(amp, "Custom")) {
                rec(ask("AMP.blurReductionControl"), "AMP.blurReduction", "Riduzione distorsioni");
                rec(ask("AMP.judderReductionControl"), "AMP.judderReduction", "Riduzione vibrazioni");
                rec(ask("AMP.LEDClearMotionControl"), "AMP.LEDClearMotion", "Movimento nitido LED");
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

            // Final consistency check
            string afterGamma = ExtractValue(ask("gammaModeControl"), "gammaMode");
            var afterStates = ask("getTVStates");
            string afterInput = ExtractValue(afterStates, "inputSource");
            string afterMode = ExtractValue(afterStates, "pictureMode");
            snap.ContextVerified = IsEq(snap.InputSource, afterInput) && IsEq(snap.PictureMode, afterMode) && IsEq(snap.GammaMode, afterGamma);
            snap.Context = snap.InputSource + "|" + snap.PictureMode + "|" + (snap.GammaMode ?? "");
            snap.Audit = SamsungProtocol.Audit(snap.Values);
            sb.AppendLine("\n— Verifica Finale —");
            sb.AppendLine(snap.ContextVerified
                ? "  Contesto stabile (" + snap.Context + ") · Valori letti: " + snap.Values.Count
                : "  ATTENZIONE: contesto cambiato durante la lettura!");
            snap.ReportText = sb.ToString();
            LastSnapshot = snap;
            return snap;
        }

        // Moves ONLY a navigation selector (WB20P.Interval or colorSpace.Color) to read all grid points
        // without touching any calibration slider value. Always verified via readback.
        void SelectGridCursor(string selectorKey, string targetValue, string expectedContext, CancellationToken cancel) {
            if (selectorKey != "WB20P.Interval" && selectorKey != "colorSpace.Color") {
                throw new InvalidOperationException("Selettore non ammesso: " + selectorKey);
            }
            if (!string.IsNullOrEmpty(expectedContext)) {
                string liveCtx = ReadActiveContext(cancel);
                if (!string.Equals(liveCtx, expectedContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato durante la lettura griglia (" + expectedContext + " → " + liveCtx + ").");
                }
            }
            var spec = SamsungProtocol.FindSpec(selectorKey);
            int id = ++serial;
            var packet = SamsungProtocol.WritePacket(spec.Method, id, grant, new Fields { { spec.Key, targetValue } });
            SendPacket(spec.Method, packet, cancel, null);
            string confirmed = ReadSingleValue(spec.Key, cancel);
            if (!IsEq(confirmed, targetValue)) {
                throw new IOException("Impossibile posizionare il selettore " + selectorKey + " su " + targetValue + " (letto: " + (confirmed ?? "null") + ").");
            }
        }

        // Reads ALL 20 WB intervals (60 values) when WB20PointMode == On and ALL 6 CMS axes (18 values)
        // when colorSpace == Custom, then restores the original menu selectors in finally.
        // Never modifies any calibration value!
        public SamsungSnapshot CaptureFullWithGrids(bool includeExtra, CancellationToken cancel, Action<string> progress) {
            var snap = CaptureStructured(includeExtra, cancel, progress);
            if (!snap.ContextVerified) {
                throw new IOException("Contesto TV instabile: impossibile leggere le griglie complete.");
            }
            string ctx = snap.Context;
            var extraReport = new StringBuilder(snap.ReportText);

            string wb20Mode;
            if (snap.Values.TryGetValue("WB20PointMode", out wb20Mode) && IsEq(wb20Mode, "On")) {
                string origInterval;
                snap.Values.TryGetValue("WB20P.Interval", out origInterval);
                extraReport.AppendLine("\n— Griglia Completa WB 20 Punti (60 valori) —");
                try {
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
                            int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b)) {
                            snap.Wb20Grid[interval] = new[] { r, g, b };
                            extraReport.AppendFormat(CultureInfo.InvariantCulture, "  {0,4} · R {1,3}  G {2,3}  B {3,3}\n", interval, r, g, b);
                        } else {
                            throw new IOException("Lettura incoerente WB 20 punti su " + interval);
                        }
                    }
                } finally {
                    if (!string.IsNullOrEmpty(origInterval) && SamsungProtocol.IsValidWb20Interval(origInterval)) {
                        try {
                            if (progress != null) progress("Ripristino cursore WB 20pt su " + origInterval);
                            SelectGridCursor("WB20P.Interval", origInterval, null, CancellationToken.None);
                        } catch { }
                    }
                }
            }

            string csMode;
            if (snap.Values.TryGetValue("colorSpace", out csMode) && IsEq(csMode, "Custom")) {
                string origAxis;
                snap.Values.TryGetValue("colorSpace.Color", out origAxis);
                extraReport.AppendLine("\n— Griglia Completa CMS 6 Assi (18 valori) —");
                try {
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
                            int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out b)) {
                            snap.CmsGrid[axis] = new[] { r, g, b };
                            extraReport.AppendFormat(CultureInfo.InvariantCulture, "  {0,-8} · R {1,3}  G {2,3}  B {3,3}\n", axis, r, g, b);
                        } else {
                            throw new IOException("Lettura incoerente CMS su " + axis);
                        }
                    }
                } finally {
                    if (!string.IsNullOrEmpty(origAxis)) {
                        try {
                            if (progress != null) progress("Ripristino cursore CMS su " + origAxis);
                            SelectGridCursor("colorSpace.Color", origAxis, null, CancellationToken.None);
                        } catch { }
                    }
                }
            }

            snap.FullGridsCaptured = true;
            snap.ReportText = extraReport.ToString();
            LastSnapshot = snap;
            return snap;
        }

        public TvBackupRecord SaveBackup(string filePath, CancellationToken cancel, Action<string> progress = null) {
            var snap = CaptureFullWithGrids(false, cancel, progress);
            if (!snap.ContextVerified) throw new IOException("Impossibile creare backup: contesto TV instabile.");
            var backup = new TvBackupRecord {
                Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Ip = Ip,
                Context = snap.Context,
                Values = new Dictionary<string, string>(snap.Values, StringComparer.Ordinal),
                Wb20Grid = new Dictionary<string, int[]>(snap.Wb20Grid, StringComparer.Ordinal),
                CmsGrid = new Dictionary<string, int[]>(snap.CmsGrid, StringComparer.Ordinal),
                Digest = TvBackupRecord.ComputeDigest(snap.Context, snap.Values, snap.Wb20Grid, snap.CmsGrid)
            };
            Local.Verified(filePath, json.Serialize(backup));
            var check = LoadBackup(filePath);
            if (check.Digest != backup.Digest) throw new IOException("Verifica SHA-256 backup fallita.");
            return backup;
        }

        public TvBackupRecord LoadBackup(string filePath) {
            var b = json.Deserialize<TvBackupRecord>(File.ReadAllText(filePath));
            if (b == null || b.Values == null) throw new InvalidDataException("Backup TV vuoto o corrotto.");
            string expected = TvBackupRecord.ComputeDigest(b.Context, b.Values, b.Wb20Grid, b.CmsGrid);
            if (b.Digest != expected) {
                throw new InvalidDataException("Impronta SHA-256 del backup TV non valida.");
            }
            return b;
        }

        public int RestoreBackup(string filePath, CancellationToken cancel, Action<string> log, Action<string> progress = null) {
            if (!WriteUnlocked) throw new InvalidOperationException("Sbloccare la modalità scrittura TV per ripristinare il backup.");
            var b = LoadBackup(filePath);
            string liveCtx = ReadActiveContext(cancel);
            if (!string.Equals(liveCtx, b.Context, StringComparison.OrdinalIgnoreCase)) {
                throw new IOException("Contesto TV diverso dal backup (" + liveCtx + " vs " + b.Context + "). Selezionare ingresso e modo originali.");
            }
            int restored = 0;
            string[] order = {
                "backlight", "brightness", "contrast", "sharpness", "color", "tint",
                "localDimming", "contrastEnhancer", "colorTone", "gamma.BT1886", "gamma.ST2084", "gamma.HLG",
                "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset",
                "digitalCleanView", "autoMotionPlus"
            };
            foreach (string key in order) {
                string targetVal;
                if (!b.Values.TryGetValue(key, out targetVal)) continue;
                var spec = SamsungProtocol.FindSpec(key);
                if (spec == null || !spec.Writable) continue;
                string currentVal = null;
                try { currentVal = ReadSingleValue(key, cancel); } catch (UnsupportedRead) { continue; }
                if (IsEq(currentVal, targetVal)) continue;
                if (progress != null) progress("Ripristino " + key + " → " + targetVal);
                object typed = spec.IsEnum ? (object)targetVal : (object)int.Parse(targetVal, CultureInfo.InvariantCulture);
                WriteVerified(key, typed, b.Context, cancel);
                restored++;
                if (log != null) log("Ripristinato " + key + ": " + currentVal + " → " + targetVal);
            }

            // Restore full 20-point WB grid (all 60 values!) BEFORE restoring WB20PointMode (so Off never blocks grid access!)
            if (b.Wb20Grid != null && b.Wb20Grid.Count > 0) {
                string curWb20Mode = ReadSingleValue("WB20PointMode", cancel);
                if (!IsEq(curWb20Mode, "On")) {
                    WriteVerified("WB20PointMode", "On", b.Context, cancel);
                }
                string origInt;
                b.Values.TryGetValue("WB20P.Interval", out origInt);
                string[] chKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };
                try {
                    foreach (var kv in b.Wb20Grid.OrderBy(x => int.Parse(x.Key.TrimEnd('%'), CultureInfo.InvariantCulture))) {
                        cancel.ThrowIfCancellationRequested();
                        if (kv.Value == null || kv.Value.Length != 3) continue;
                        if (progress != null) progress("Ripristino WB 20pt · " + kv.Key);
                        SelectGridCursor("WB20P.Interval", kv.Key, b.Context, cancel);
                        for (int ch = 0; ch < 3; ch++) {
                            string cur = ReadSingleValue(chKeys[ch], cancel);
                            string tgt = kv.Value[ch].ToString(CultureInfo.InvariantCulture);
                            if (!IsEq(cur, tgt)) {
                                WriteVerified(chKeys[ch], kv.Value[ch], b.Context, cancel);
                                restored++;
                                if (log != null) log("Ripristinato WB20 " + kv.Key + " " + chKeys[ch] + ": " + cur + " → " + tgt);
                            }
                        }
                    }
                } finally {
                    if (!string.IsNullOrEmpty(origInt) && SamsungProtocol.IsValidWb20Interval(origInt)) {
                        try { SelectGridCursor("WB20P.Interval", origInt, null, CancellationToken.None); } catch { }
                    }
                }
            }
            string targetWb20Mode;
            if (b.Values.TryGetValue("WB20PointMode", out targetWb20Mode) && !string.IsNullOrEmpty(targetWb20Mode)) {
                string curWb20 = ReadSingleValue("WB20PointMode", cancel);
                if (!IsEq(curWb20, targetWb20Mode)) {
                    WriteVerified("WB20PointMode", targetWb20Mode, b.Context, cancel);
                    restored++;
                    if (log != null) log("Ripristinato WB20PointMode: " + curWb20 + " → " + targetWb20Mode);
                }
            }

            // Restore full 6-axis CMS grid (all 18 values!) BEFORE restoring colorSpace (so Auto/Native never blocks CMS access!)
            if (b.CmsGrid != null && b.CmsGrid.Count > 0) {
                string curCsMode = ReadSingleValue("colorSpace", cancel);
                if (!IsEq(curCsMode, "Custom")) {
                    WriteVerified("colorSpace", "Custom", b.Context, cancel);
                }
                string origAx;
                b.Values.TryGetValue("colorSpace.Color", out origAx);
                string[] chKeys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
                try {
                    foreach (var kv in b.CmsGrid) {
                        cancel.ThrowIfCancellationRequested();
                        if (kv.Value == null || kv.Value.Length != 3) continue;
                        if (progress != null) progress("Ripristino CMS · " + kv.Key);
                        SelectGridCursor("colorSpace.Color", kv.Key, b.Context, cancel);
                        for (int ch = 0; ch < 3; ch++) {
                            string cur = ReadSingleValue(chKeys[ch], cancel);
                            string tgt = kv.Value[ch].ToString(CultureInfo.InvariantCulture);
                            if (!IsEq(cur, tgt)) {
                                WriteVerified(chKeys[ch], kv.Value[ch], b.Context, cancel);
                                restored++;
                                if (log != null) log("Ripristinato CMS " + kv.Key + " " + chKeys[ch] + ": " + cur + " → " + tgt);
                            }
                        }
                    }
                } finally {
                    if (!string.IsNullOrEmpty(origAx)) {
                        try { SelectGridCursor("colorSpace.Color", origAx, null, CancellationToken.None); } catch { }
                    }
                }
            }
            string targetCsMode;
            if (b.Values.TryGetValue("colorSpace", out targetCsMode) && !string.IsNullOrEmpty(targetCsMode)) {
                string curCs = ReadSingleValue("colorSpace", cancel);
                if (!IsEq(curCs, targetCsMode)) {
                    WriteVerified("colorSpace", targetCsMode, b.Context, cancel);
                    restored++;
                    if (log != null) log("Ripristinato colorSpace: " + curCs + " → " + targetCsMode);
                }
            }
            return restored;
        }

        static bool IsEq(string a, string b) {
            return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    // Adapter exposing a real paired & unlocked Samsung TV to the Staged Calibration Engine (IControls).
    // Hardened rollback: uses an independent fresh timeout token during RestoreState (never the cancelled run token!),
    // tracks exact pre-calibration mode toggles (colorSpace, WB20PointMode, selectors), never fabricates missing base values,
    // and reads real CMS/WB20 values before first activation so rollback leaves the TV in its exact original state.
    public sealed class SamsungTvControls : IControls {
        static readonly string[] Wb2Keys = { "R-Gain", "G-Gain", "B-Gain", "R-Offset", "G-Offset", "B-Offset" };
        static readonly string[] CmsAxes = { "Red", "Green", "Blue", "Cyan", "Magenta", "Yellow" };
        static readonly string[] CmsChKeys = { "colorSpace.Red", "colorSpace.Green", "colorSpace.Blue" };
        static readonly string[] Wb20ChKeys = { "WB20P.Red", "WB20P.Green", "WB20P.Blue" };

        readonly SamsungClient tv;
        readonly Setup cfg;
        readonly CancellationToken ct;
        readonly string tvContext;
        readonly string gammaKey;
        readonly bool multipoint;
        readonly int[] cache;
        readonly int[] initialOnActivate;
        readonly bool[] known;
        readonly bool[] touched;
        readonly Dictionary<string, string> journalValues = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, int[]> journalWb20 = new Dictionary<string, int[]>(StringComparer.Ordinal);
        readonly Dictionary<string, int[]> journalCms = new Dictionary<string, int[]>(StringComparer.Ordinal);
        string journalPath = "";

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
            gammaKey = cfg.Hdr ? "gamma.ST2084" : "gamma.BT1886";
            int len = multipoint ? 86 : 26;
            cache = new int[len];
            initialOnActivate = new int[len];
            known = new bool[len];
            touched = new bool[len];
            RefreshFromTv();
        }

        static bool TryParseInt(string s, out int v) {
            return int.TryParse(s ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
        }

        void RefreshFromTv() {
            var snap = tv.CaptureFullWithGrids(false, ct, null);
            if (!snap.ContextVerified) {
                throw new IOException("Contesto TV instabile durante lo snapshot iniziale.");
            }

            // Capture exact pre-calibration mode flags & menu selectors so rollback restores them faithfully
            foreach (var kv in snap.Values) journalValues[kv.Key] = kv.Value;
            foreach (var kv in snap.Wb20Grid) journalWb20[kv.Key] = (int[])kv.Value.Clone();
            foreach (var kv in snap.CmsGrid) journalCms[kv.Key] = (int[])kv.Value.Clone();

            snap.Values.TryGetValue("colorSpace", out initialColorSpace);
            snap.Values.TryGetValue("colorSpace.Color", out initialCmsAxis);
            snap.Values.TryGetValue("WB20PointMode", out initialWb20Mode);
            snap.Values.TryGetValue("WB20P.Interval", out initialWb20Interval);
            initialColorSpace = initialColorSpace ?? "";
            initialCmsAxis = initialCmsAxis ?? "";
            initialWb20Mode = initialWb20Mode ?? "";
            initialWb20Interval = initialWb20Interval ?? "";

            // Base WB 2pt controls MUST be genuinely read from TV (never defaulted to 0!)
            for (int i = 0; i < 6; i++) {
                string v; int iv;
                if (!snap.Values.TryGetValue(Wb2Keys[i], out v) || !TryParseInt(v, out iv)) {
                    throw new IOException("Lettura incompleta dal TV: parametro obbligatorio mancante (" + Wb2Keys[i] + ").");
                }
                cache[i] = iv;
                initialOnActivate[i] = iv;
                known[i] = true;
            }
            string gv; int giv;
            if (!snap.Values.TryGetValue(gammaKey, out gv) || !TryParseInt(gv, out giv)) {
                throw new IOException("Lettura incompleta dal TV: parametro gamma mancante (" + gammaKey + ").");
            }
            cache[6] = giv;
            initialOnActivate[6] = giv;
            known[6] = true;

            string shv; int shiv;
            if (snap.Values.TryGetValue("brightness", out shv) && TryParseInt(shv, out shiv)) {
                cache[7] = shiv;
                initialOnActivate[7] = shiv;
                known[7] = true;
            }

            // Populate real CMS values ONLY if actually read (colorSpace == Custom); otherwise keep known=false until activated!
            for (int ax = 0; ax < 6; ax++) {
                int[] rgb;
                if (snap.CmsGrid.TryGetValue(CmsAxes[ax], out rgb) && rgb != null && rgb.Length == 3) {
                    for (int ch = 0; ch < 3; ch++) {
                        int idx = 8 + ax * 3 + ch;
                        cache[idx] = rgb[ch];
                        initialOnActivate[idx] = rgb[ch];
                        known[idx] = true;
                    }
                } else {
                    for (int ch = 0; ch < 3; ch++) {
                        int idx = 8 + ax * 3 + ch;
                        cache[idx] = 50; // placeholder only for Transaction range validation; known[idx] stays false!
                        initialOnActivate[idx] = 50;
                        known[idx] = false;
                    }
                }
            }

            // Populate real 20-point WB values ONLY if actually read (WB20PointMode == On)
            if (cache.Length > 26) {
                for (int node = 0; node < 20; node++) {
                    string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                    int[] rgb;
                    if (snap.Wb20Grid.TryGetValue(interval, out rgb) && rgb != null && rgb.Length == 3) {
                        for (int ch = 0; ch < 3; ch++) {
                            int idx = 26 + node * 3 + ch;
                            cache[idx] = rgb[ch];
                            initialOnActivate[idx] = rgb[ch];
                            known[idx] = true;
                        }
                    }
                }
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
            PersistJournal();
        }

        // Fail-closed write-ahead persistent SHA-256 journal (100% compatible with SamsungClient.LoadBackup / RestoreBackup).
        // Never swallows I/O exceptions: if the original TV state cannot be safely persisted and verified on disk,
        // calibration MUST abort before modifying the TV.
        void PersistJournal() {
            if (string.IsNullOrEmpty(journalPath)) return;
            if (!string.IsNullOrEmpty(initialColorSpace)) journalValues["colorSpace"] = initialColorSpace;
            if (!string.IsNullOrEmpty(initialCmsAxis)) journalValues["colorSpace.Color"] = initialCmsAxis;
            if (!string.IsNullOrEmpty(initialWb20Mode)) journalValues["WB20PointMode"] = initialWb20Mode;
            if (!string.IsNullOrEmpty(initialWb20Interval)) journalValues["WB20P.Interval"] = initialWb20Interval;

            var rec = new TvBackupRecord {
                Timestamp = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Ip = tv.Ip,
                Context = tvContext,
                Values = new Dictionary<string, string>(journalValues, StringComparer.Ordinal),
                Wb20Grid = journalWb20.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                CmsGrid = journalCms.ToDictionary(kv => kv.Key, kv => (int[])kv.Value.Clone(), StringComparer.Ordinal),
                Digest = TvBackupRecord.ComputeDigest(tvContext, journalValues, journalWb20, journalCms)
            };
            Local.VerifiedOverwrite(journalPath, new JavaScriptSerializer().Serialize(rec));
            var verify = tv.LoadBackup(journalPath);
            if (verify.Digest != rec.Digest) {
                throw new IOException("Verifica SHA-256 del journal TV fallita: modifica TV bloccata per sicurezza.");
            }
        }

        // Activates WB20 or CMS mode BEFORE optimizing those stages, reads all real stored TV values into
        // initialOnActivate + cache + persistent journal so the optimizer starts from real TV values (never 50/0 placeholders!).
        public void PrepareStage(bool enableWb20, bool enableCms, Action<string> log) {
            if (enableWb20 && cache.Length > 26 && !wb20ModeActivated && !string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                wb20ModeActivated = true; // Write-intent BEFORE mode mutation!
                PersistJournal();
                tv.WriteVerified("WB20PointMode", "On", tvContext, ct);
                if (string.IsNullOrEmpty(initialWb20Interval)) {
                    initialWb20Interval = tv.ReadSingleValue("WB20P.Interval", ct) ?? "";
                }
                for (int node = 0; node < 20; node++) {
                    string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                    tv.WriteVerified("WB20P.Interval", interval, tvContext, ct);
                    activeWbInterval = interval;
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (TryParseInt(tv.ReadSingleValue(Wb20ChKeys[ch], ct), out iv)) {
                            int idx = 26 + node * 3 + ch;
                            initialOnActivate[idx] = iv;
                            cache[idx] = iv;
                            known[idx] = true;
                            rgb[ch] = iv;
                        }
                    }
                    journalWb20[interval] = rgb;
                }
                PersistJournal();
                if (log != null) log("TV · WB20 attivato e letto prima dello stadio (valori reali salvati nel journal).");
            }
            if (enableCms && !cmsModeActivated && !string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                cmsModeActivated = true; // Write-intent BEFORE mode mutation!
                PersistJournal();
                tv.WriteVerified("colorSpace", "Custom", tvContext, ct);
                if (string.IsNullOrEmpty(initialCmsAxis)) {
                    initialCmsAxis = tv.ReadSingleValue("colorSpace.Color", ct) ?? "";
                }
                for (int ax = 0; ax < 6; ax++) {
                    tv.WriteVerified("colorSpace.Color", CmsAxes[ax], tvContext, ct);
                    activeCmsAxis = CmsAxes[ax];
                    int[] rgb = new int[3];
                    for (int ch = 0; ch < 3; ch++) {
                        int iv;
                        if (TryParseInt(tv.ReadSingleValue(CmsChKeys[ch], ct), out iv)) {
                            int idx = 8 + ax * 3 + ch;
                            initialOnActivate[idx] = iv;
                            cache[idx] = iv;
                            known[idx] = true;
                            rgb[ch] = iv;
                        }
                    }
                    journalCms[CmsAxes[ax]] = rgb;
                }
                PersistJournal();
                if (log != null) log("TV · CMS Custom attivato e letto prima dello stadio (valori reali salvati nel journal).");
            }
        }

        // Performs a fast live read of WB2pt directly from the TV (1 single RPC) so Transaction.Check() detects
        // external remote-control edits on real hardware instead of blindly trusting the in-memory cache.
        public int[] Snapshot() {
            var snap = (int[])cache.Clone();
            if (!ct.IsCancellationRequested) {
                var wb = tv.ReadMethod("WB2PointControl", ct);
                for (int i = 0; i < 6; i++) {
                    object val; int iv;
                    if (wb != null && wb.TryGetValue(Wb2Keys[i], out val) && TryParseInt(Convert.ToString(val, CultureInfo.InvariantCulture), out iv)) {
                        snap[i] = iv;
                    }
                }
            }
            return snap;
        }

        void EnsureCmsAxisKnown(int ax, CancellationToken token) {
            string axis = CmsAxes[ax];
            if (activeCmsAxis != axis) {
                if (!string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                    cmsModeActivated = true; // Write-intent BEFORE mode write!
                    PersistJournal();
                }
                tv.WriteVerified("colorSpace", "Custom", tvContext, token);
                if (string.IsNullOrEmpty(initialCmsAxis)) {
                    initialCmsAxis = tv.ReadSingleValue("colorSpace.Color", token) ?? "";
                }
                tv.WriteVerified("colorSpace.Color", axis, tvContext, token);
                activeCmsAxis = axis;
            }
            bool discovered = false;
            int[] rgb = new int[3];
            for (int ch = 0; ch < 3; ch++) {
                int idx = 8 + ax * 3 + ch;
                if (!known[idx]) {
                    int iv;
                    if (TryParseInt(tv.ReadSingleValue(CmsChKeys[ch], token), out iv)) {
                        initialOnActivate[idx] = iv;
                        known[idx] = true;
                        discovered = true;
                    }
                }
                rgb[ch] = initialOnActivate[idx];
            }
            if (discovered) {
                journalCms[axis] = rgb;
                PersistJournal();
            }
        }

        void EnsureWb20NodeKnown(int node, CancellationToken token) {
            string interval = ((node + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
            if (activeWbInterval != interval) {
                if (!string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                    wb20ModeActivated = true; // Write-intent BEFORE mode write!
                    PersistJournal();
                }
                tv.WriteVerified("WB20PointMode", "On", tvContext, token);
                if (string.IsNullOrEmpty(initialWb20Interval)) {
                    initialWb20Interval = tv.ReadSingleValue("WB20P.Interval", token) ?? "";
                }
                tv.WriteVerified("WB20P.Interval", interval, tvContext, token);
                activeWbInterval = interval;
            }
            bool discovered = false;
            int[] rgb = new int[3];
            for (int ch = 0; ch < 3; ch++) {
                int idx = 26 + node * 3 + ch;
                if (!known[idx]) {
                    int iv;
                    if (TryParseInt(tv.ReadSingleValue(Wb20ChKeys[ch], token), out iv)) {
                        initialOnActivate[idx] = iv;
                        known[idx] = true;
                        discovered = true;
                    }
                }
                rgb[ch] = initialOnActivate[idx];
            }
            if (discovered) {
                journalWb20[interval] = rgb;
                PersistJournal();
            }
        }

        public void Change(int index, int value) {
            if (value < MinBound(index) || value > MaxBound(index)) throw new ArgumentOutOfRangeException("value");
            if (index == 7 && !known[7]) throw new IOException("Controllo Dettaglio ombre (brightness) non esposto dal TV.");
            if (touched[index] && cache[index] == value) return;

            if (index < 6) {
                if (cache[index] == value) return;
                touched[index] = true; // Record write-intent BEFORE sending RPC (covers drop-after-write!)
                tv.WriteVerified(Wb2Keys[index], value, tvContext, ct);
            } else if (index == 6) {
                if (cache[index] == value) return;
                touched[index] = true;
                tv.WriteVerified(gammaKey, value, tvContext, ct);
            } else if (index == 7) {
                if (cache[index] == value) return;
                touched[index] = true;
                tv.WriteVerified("brightness", value, tvContext, ct);
            } else if (index < 26) {
                int ax = (index - 8) / 3;
                EnsureCmsAxisKnown(ax, ct);
                int liveCur = touched[index] ? cache[index] : initialOnActivate[index];
                touched[index] = true;
                if (liveCur != value) tv.WriteVerified(CmsChKeys[(index - 8) % 3], value, tvContext, ct);
            } else {
                int node = (index - 26) / 3; // 0..19 => 5%..100%
                EnsureWb20NodeKnown(node, ct);
                int liveCur = touched[index] ? cache[index] : initialOnActivate[index];
                touched[index] = true;
                if (liveCur != value) tv.WriteVerified(Wb20ChKeys[(index - 26) % 3], value, tvContext, ct);
            }
            cache[index] = value;
            known[index] = true;
        }

        // Hardware-safe atomic rollback using a FRESH independent timeout CancellationToken (never `this.ct`!).
        // Verifies live TV values via ReadSingleValue (never trusts cache alone!) so even a dropped confirmation
        // after an applied TV write is detected and cleanly restored. Also restores colorSpace, WB20PointMode, and selectors.
        public void RestoreState(int[] targetValues, Action<string> log) {
            using (var restoreCts = new CancellationTokenSource(25000)) {
                CancellationToken rct = restoreCts.Token;
                string liveCtx = tv.ReadActiveContext(rct);
                if (!string.Equals(liveCtx, tvContext, StringComparison.OrdinalIgnoreCase)) {
                    throw new IOException("Contesto TV cambiato prima del ripristino (" + tvContext + " → " + liveCtx + "). Ripristino interrotto per sicurezza.");
                }

                var errors = new List<string>();
                Action<string, Action> safeStep = (label, op) => {
                    try { op(); }
                    catch (Exception ex) {
                        string msg = label + ": " + ex.Message;
                        errors.Add(msg);
                        if (log != null) log("Ripristino avviso · " + msg);
                    }
                };

                // 1) Base WB 2pt, EOTF & Shadow Detail — verify LIVE on TV for every write-intent control (never trust cache!)
                for (int i = 0; i < 6; i++) {
                    if (!touched[i] || !known[i]) continue;
                    int tgt = targetValues[i];
                    int idx = i;
                    safeStep(Wb2Keys[idx], () => {
                        string live = tv.ReadSingleValue(Wb2Keys[idx], rct);
                        string tgtStr = tgt.ToString(CultureInfo.InvariantCulture);
                        if (!string.Equals(live, tgtStr, StringComparison.OrdinalIgnoreCase)) {
                            tv.WriteVerified(Wb2Keys[idx], tgt, tvContext, rct);
                            if (log != null) log("TV · ripristino " + Wb2Keys[idx] + " (" + (live ?? "?") + " → " + tgt + ")");
                        }
                        cache[idx] = tgt;
                    });
                }
                if (touched[6] && known[6]) {
                    int tgt = targetValues[6];
                    safeStep(gammaKey, () => {
                        string live = tv.ReadSingleValue(gammaKey, rct);
                        string tgtStr = tgt.ToString(CultureInfo.InvariantCulture);
                        if (!string.Equals(live, tgtStr, StringComparison.OrdinalIgnoreCase)) {
                            tv.WriteVerified(gammaKey, tgt, tvContext, rct);
                            if (log != null) log("TV · ripristino " + gammaKey + " (" + (live ?? "?") + " → " + tgt + ")");
                        }
                        cache[6] = tgt;
                    });
                }
                if (touched[7] && known[7]) {
                    int tgt = targetValues[7];
                    safeStep("brightness", () => {
                        string live = tv.ReadSingleValue("brightness", rct);
                        string tgtStr = tgt.ToString(CultureInfo.InvariantCulture);
                        if (!string.Equals(live, tgtStr, StringComparison.OrdinalIgnoreCase)) {
                            tv.WriteVerified("brightness", tgt, tvContext, rct);
                            if (log != null) log("TV · ripristino brightness (" + (live ?? "?") + " → " + tgt + ")");
                        }
                        cache[7] = tgt;
                    });
                }

                // 2) CMS 6-Axis touched channels (verified LIVE on TV) + restore colorSpace.Color & original colorSpace mode
                bool anyCmsTouched = cmsModeActivated;
                for (int i = 8; i < 26; i++) if (touched[i]) anyCmsTouched = true;
                if (anyCmsTouched) {
                    for (int ax = 0; ax < 6; ax++) {
                        bool axTouched = false;
                        for (int ch = 0; ch < 3; ch++) if (touched[8 + ax * 3 + ch]) axTouched = true;
                        if (!axTouched) continue;
                        int axisIdx = ax;
                        safeStep("CMS " + CmsAxes[axisIdx], () => {
                            tv.WriteVerified("colorSpace", "Custom", tvContext, rct);
                            tv.WriteVerified("colorSpace.Color", CmsAxes[axisIdx], tvContext, rct);
                            activeCmsAxis = CmsAxes[axisIdx];
                            for (int ch = 0; ch < 3; ch++) {
                                int idx = 8 + axisIdx * 3 + ch;
                                if (!touched[idx] || !known[idx]) continue;
                                int tgt = string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase) ? targetValues[idx] : initialOnActivate[idx];
                                string live = tv.ReadSingleValue(CmsChKeys[ch], rct);
                                string tgtStr = tgt.ToString(CultureInfo.InvariantCulture);
                                if (!string.Equals(live, tgtStr, StringComparison.OrdinalIgnoreCase)) {
                                    tv.WriteVerified(CmsChKeys[ch], tgt, tvContext, rct);
                                    if (log != null) log("TV · ripristino CMS " + CmsAxes[axisIdx] + " " + CmsChKeys[ch] + " (" + (live ?? "?") + " → " + tgt + ")");
                                }
                                cache[idx] = tgt;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialCmsAxis) && CmsAxes.Any(a => string.Equals(a, initialCmsAxis, StringComparison.OrdinalIgnoreCase))) {
                        safeStep("colorSpace.Color", () => {
                            string liveAx = tv.ReadSingleValue("colorSpace.Color", rct);
                            if (!string.Equals(liveAx, initialCmsAxis, StringComparison.OrdinalIgnoreCase)) {
                                tv.WriteVerified("colorSpace.Color", initialCmsAxis, tvContext, rct);
                            }
                            activeCmsAxis = initialCmsAxis;
                        });
                    }
                    if (!string.IsNullOrEmpty(initialColorSpace) && !string.Equals(initialColorSpace, "Custom", StringComparison.OrdinalIgnoreCase)) {
                        safeStep("colorSpace", () => {
                            string liveMode = tv.ReadSingleValue("colorSpace", rct);
                            if (!string.Equals(liveMode, initialColorSpace, StringComparison.OrdinalIgnoreCase)) {
                                tv.WriteVerified("colorSpace", initialColorSpace, tvContext, rct);
                                if (log != null) log("TV · ripristino colorSpace → " + initialColorSpace);
                            }
                            cmsModeActivated = false;
                        });
                    }
                }

                // 3) WB 20-Point touched nodes (verified LIVE on TV) + restore WB20P.Interval & original WB20PointMode
                bool anyWb20Touched = wb20ModeActivated;
                for (int i = 26; i < cache.Length; i++) if (touched[i]) anyWb20Touched = true;
                if (anyWb20Touched) {
                    for (int node = 0; node < 20 && 26 + node * 3 + 2 < cache.Length; node++) {
                        bool nTouched = false;
                        for (int ch = 0; ch < 3; ch++) if (touched[26 + node * 3 + ch]) nTouched = true;
                        if (!nTouched) continue;
                        int nodeIdx = node;
                        string interval = ((nodeIdx + 1) * 5).ToString(CultureInfo.InvariantCulture) + "%";
                        safeStep("WB20 " + interval, () => {
                            tv.WriteVerified("WB20PointMode", "On", tvContext, rct);
                            tv.WriteVerified("WB20P.Interval", interval, tvContext, rct);
                            activeWbInterval = interval;
                            for (int ch = 0; ch < 3; ch++) {
                                int idx = 26 + nodeIdx * 3 + ch;
                                if (!touched[idx] || !known[idx]) continue;
                                int tgt = string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase) ? targetValues[idx] : initialOnActivate[idx];
                                string live = tv.ReadSingleValue(Wb20ChKeys[ch], rct);
                                string tgtStr = tgt.ToString(CultureInfo.InvariantCulture);
                                if (!string.Equals(live, tgtStr, StringComparison.OrdinalIgnoreCase)) {
                                    tv.WriteVerified(Wb20ChKeys[ch], tgt, tvContext, rct);
                                    if (log != null) log("TV · ripristino WB20 " + interval + " " + Wb20ChKeys[ch] + " (" + (live ?? "?") + " → " + tgt + ")");
                                }
                                cache[idx] = tgt;
                            }
                        });
                    }
                    if (!string.IsNullOrEmpty(initialWb20Interval) && SamsungProtocol.IsValidWb20Interval(initialWb20Interval)) {
                        safeStep("WB20P.Interval", () => {
                            string liveInt = tv.ReadSingleValue("WB20P.Interval", rct);
                            if (!string.Equals(liveInt, initialWb20Interval, StringComparison.OrdinalIgnoreCase)) {
                                tv.WriteVerified("WB20P.Interval", initialWb20Interval, tvContext, rct);
                            }
                            activeWbInterval = initialWb20Interval;
                        });
                    }
                    if (!string.IsNullOrEmpty(initialWb20Mode) && !string.Equals(initialWb20Mode, "On", StringComparison.OrdinalIgnoreCase)) {
                        safeStep("WB20PointMode", () => {
                            string liveMode = tv.ReadSingleValue("WB20PointMode", rct);
                            if (!string.Equals(liveMode, initialWb20Mode, StringComparison.OrdinalIgnoreCase)) {
                                tv.WriteVerified("WB20PointMode", initialWb20Mode, tvContext, rct);
                                if (log != null) log("TV · ripristino WB20PointMode → " + initialWb20Mode);
                            }
                            wb20ModeActivated = false;
                        });
                    }
                }

                if (errors.Count > 0) {
                    throw new IOException("Ripristino completato con " + errors.Count + " avvisi: " + string.Join(" | ", errors));
                }
            }
        }
    }
}
