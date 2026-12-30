// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace D65Cal {
    public static class Bt2020Ycbcr {
        public const double KR = 0.2627;
        public const double KG = 0.6780;
        public const double KB = 0.0593;
        const double CbDiv = 2.0 * (1.0 - KB); // 1.8814
        const double CrDiv = 2.0 * (1.0 - KR); // 1.4746

        public const double KR709 = 0.2126;
        public const double KG709 = 0.7152;
        public const double KB709 = 0.0722;
        const double CbDiv709 = 2.0 * (1.0 - KB709); // 1.8556
        const double CrDiv709 = 2.0 * (1.0 - KR709); // 1.5748

        public static void SignalToYcbcr10(V sig01, out ushort y10, out ushort cb10, out ushort cr10) {
            SignalToYcbcr10(sig01, true, out y10, out cb10, out cr10);
        }

        public static void SignalToYcbcr10(V sig01, bool bt2020, out ushort y10, out ushort cb10, out ushort cr10) {
            double r = Science.Clamp(sig01.X, 0.0, 1.0);
            double g = Science.Clamp(sig01.Y, 0.0, 1.0);
            double b = Science.Clamp(sig01.Z, 0.0, 1.0);
            if (Math.Abs(r - g) < 1e-12 && Math.Abs(g - b) < 1e-12) {
                y10 = ClampCode(64.0 + 876.0 * r, 64, 940);
                cb10 = 512;
                cr10 = 512;
                return;
            }
            double kr = bt2020 ? KR : KR709;
            double kg = bt2020 ? KG : KG709;
            double kb = bt2020 ? KB : KB709;
            double cbDiv = bt2020 ? CbDiv : CbDiv709;
            double crDiv = bt2020 ? CrDiv : CrDiv709;
            double y = kr * r + kg * g + kb * b;
            double cb = (b - y) / cbDiv;
            double cr = (r - y) / crDiv;
            y10 = ClampCode(64.0 + 876.0 * y, 64, 940);
            cb10 = ClampCode(512.0 + 896.0 * cb, 64, 960);
            cr10 = ClampCode(512.0 + 896.0 * cr, 64, 960);
        }

        public static V Ycbcr10ToSignal(ushort y10, ushort cb10, ushort cr10) {
            return Ycbcr10ToSignal(y10, cb10, cr10, true);
        }

        public static V Ycbcr10ToSignal(ushort y10, ushort cb10, ushort cr10, bool bt2020) {
            double kr = bt2020 ? KR : KR709;
            double kg = bt2020 ? KG : KG709;
            double kb = bt2020 ? KB : KB709;
            double cbDiv = bt2020 ? CbDiv : CbDiv709;
            double crDiv = bt2020 ? CrDiv : CrDiv709;
            double y = (y10 - 64.0) / 876.0;
            double cb = (cb10 - 512.0) / 896.0;
            double cr = (cr10 - 512.0) / 896.0;
            double r = y + crDiv * cr;
            double b = y + cbDiv * cb;
            double g = (y - kr * r - kb * b) / kg;
            return new V(Science.Clamp(r, 0.0, 1.0), Science.Clamp(g, 0.0, 1.0), Science.Clamp(b, 0.0, 1.0));
        }

        static ushort ClampCode(double v, int min, int max) {
            int k = (int)Math.Round(v, MidpointRounding.AwayFromZero);
            if (k < min) k = min;
            if (k > max) k = max;
            return (ushort)k;
        }

        public static byte[] BuildYuv420p10Frame(int width, int height, double areaPct,
            ushort fgY, ushort fgCb, ushort fgCr, ushort bgY, ushort bgCb, ushort bgCr, bool borderGuard) {
            if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
                throw new ArgumentException("Dimensioni frame non pari.");
            int ySamples = width * height;
            int cw = width / 2;
            int ch = height / 2;
            int cSamples = cw * ch;
            byte[] buf = new byte[(ySamples + cSamples * 2) * 2];

            int cbBase = ySamples * 2;
            int crBase = cbBase + cSamples * 2;

            FillPlane(buf, 0, width, 0, 0, width, height, bgY);
            FillPlane(buf, cbBase, cw, 0, 0, cw, ch, bgCb);
            FillPlane(buf, crBase, cw, 0, 0, cw, ch, bgCr);

            if (areaPct >= 99.9) {
                FillPlane(buf, 0, width, 0, 0, width, height, fgY);
                FillPlane(buf, cbBase, cw, 0, 0, cw, ch, fgCb);
                FillPlane(buf, crBase, cw, 0, 0, cw, ch, fgCr);
                return buf;
            }

            double scale = Math.Sqrt(Science.Clamp(areaPct, 0.5, 100.0) / 100.0);
            int ww = ((int)Math.Round(width * scale, MidpointRounding.AwayFromZero)) & ~1;
            int wh = ((int)Math.Round(height * scale, MidpointRounding.AwayFromZero)) & ~1;
            if (ww < 2) ww = 2;
            if (wh < 2) wh = 2;
            int x0 = ((width - ww) / 2) & ~1;
            int y0 = ((height - wh) / 2) & ~1;

            if (borderGuard && bgY > 64) {
                const int guard = 16;
                int bx0 = Math.Max(0, (x0 - guard) & ~1);
                int by0 = Math.Max(0, (y0 - guard) & ~1);
                int bx1 = Math.Min(width, (x0 + ww + guard) & ~1);
                int by1 = Math.Min(height, (y0 + wh + guard) & ~1);
                int bw = bx1 - bx0;
                int bh = by1 - by0;
                FillPlane(buf, 0, width, bx0, by0, bw, bh, 64);
                FillPlane(buf, cbBase, cw, bx0 / 2, by0 / 2, bw / 2, bh / 2, 512);
                FillPlane(buf, crBase, cw, bx0 / 2, by0 / 2, bw / 2, bh / 2, 512);
            }

            FillPlane(buf, 0, width, x0, y0, ww, wh, fgY);
            FillPlane(buf, cbBase, cw, x0 / 2, y0 / 2, ww / 2, wh / 2, fgCb);
            FillPlane(buf, crBase, cw, x0 / 2, y0 / 2, ww / 2, wh / 2, fgCr);
            return buf;
        }

        static void FillPlane(byte[] buf, int baseOffset, int stride, int x0, int y0, int w, int h, ushort val) {
            byte lo = (byte)(val & 0xFF);
            byte hi = (byte)((val >> 8) & 0xFF);
            int yEnd = y0 + h;
            int xEnd = x0 + w;
            for (int y = y0; y < yEnd; y++) {
                int rowOff = baseOffset + y * stride * 2;
                for (int x = x0; x < xEnd; x++) {
                    int off = rowOff + x * 2;
                    buf[off] = lo;
                    buf[off + 1] = hi;
                }
            }
        }
    }

    public sealed class MpegTsSplicer {
        public const int PacketSize = 188;
        public const long ChunkTicks = 45000L; // 0.5 s @ 90 kHz
        public const long Mask33 = 0x1FFFFFFFFL;

        readonly object gate = new object();
        readonly Dictionary<int, int> ccByPid = new Dictionary<int, int>();
        byte[] activeChunk;
        long seq;

        public long CurrentSeq {
            get { lock (gate) { return seq; } }
        }

        public double ChunkDurationSec { get { return 0.5; } }

        public byte[] ActiveChunk {
            get { lock (gate) { return activeChunk; } }
        }

        public static void ValidateChunk(byte[] chunk) {
            if (chunk == null || chunk.Length == 0 || (chunk.Length % PacketSize) != 0 || chunk[0] != 0x47)
                throw new InvalidDataException("Chunk MPEG-TS non valido (multiplo di 188 byte e sync 0x47 richiesti).");
        }

        public long SetActiveChunk(byte[] chunk) {
            ValidateChunk(chunk);
            lock (gate) {
                activeChunk = chunk;
                return seq;
            }
        }

        public void Reset() {
            lock (gate) {
                seq = 0;
                ccByPid.Clear();
            }
        }

        public void SetSeqForTest(long value) {
            lock (gate) { seq = value; }
        }

        public byte[] NextSplicedChunk(out long emittedSeq) {
            lock (gate) {
                if (activeChunk == null) throw new InvalidOperationException("Nessun chunk attivo nello splicer MPEG-TS.");
                byte[] buf = new byte[activeChunk.Length];
                Buffer.BlockCopy(activeChunk, 0, buf, 0, activeChunk.Length);
                emittedSeq = seq++;
                long deltaTicks = unchecked(emittedSeq * ChunkTicks);

                for (int off = 0; off < buf.Length; off += PacketSize) {
                    if (buf[off] != 0x47) continue;
                    int pid = ((buf[off + 1] & 0x1F) << 8) | buf[off + 2];
                    if (pid == 0x1FFF) continue;
                    bool pusi = (buf[off + 1] & 0x40) != 0;
                    int afc = (buf[off + 3] >> 4) & 3;
                    bool hasAdaptation = (afc & 2) != 0;
                    bool hasPayload = (afc & 1) != 0;

                    if (hasPayload) {
                        int prevCc;
                        int newCc = ccByPid.TryGetValue(pid, out prevCc) ? ((prevCc + 1) & 0x0F) : 0;
                        ccByPid[pid] = newCc;
                        buf[off + 3] = (byte)((buf[off + 3] & 0xF0) | newCc);
                    } else if (afc == 2) {
                        int prevCc;
                        int newCc = ccByPid.TryGetValue(pid, out prevCc) ? prevCc : 0;
                        buf[off + 3] = (byte)((buf[off + 3] & 0xF0) | newCc);
                    }

                    int pos = off + 4;
                    if (hasAdaptation && pos < off + PacketSize) {
                        int adLen = buf[pos];
                        if (adLen >= 7 && pos + 6 < off + PacketSize && (buf[pos + 1] & 0x10) != 0) {
                            long pcrBase = ReadPcrBase(buf, pos + 2);
                            long newBase = (pcrBase + deltaTicks) & Mask33;
                            WritePcrBase(buf, pos + 2, newBase);
                        }
                        pos += 1 + adLen;
                    }

                    if (hasPayload && pusi && pos + 14 <= off + PacketSize) {
                        if (buf[pos] == 0x00 && buf[pos + 1] == 0x00 && buf[pos + 2] == 0x01) {
                            int sid = buf[pos + 3];
                            if ((sid >= 0xE0 && sid <= 0xEF) || (sid >= 0xC0 && sid <= 0xDF)) {
                                int ptsDtsFlags = (buf[pos + 7] >> 6) & 3;
                                int pesHdrLen = buf[pos + 8];
                                if (ptsDtsFlags >= 2 && pesHdrLen >= 5) {
                                    long pts = ReadTs33(buf, pos + 9);
                                    WriteTs33(buf, pos + 9, (pts + deltaTicks) & Mask33);
                                }
                                if (ptsDtsFlags == 3 && pesHdrLen >= 10 && pos + 19 <= off + PacketSize) {
                                    long dts = ReadTs33(buf, pos + 14);
                                    WriteTs33(buf, pos + 14, (dts + deltaTicks) & Mask33);
                                }
                            }
                        }
                    }
                }
                return buf;
            }
        }

        public static long ReadPcrBase(byte[] buf, int off) {
            return ((long)buf[off] << 25)
                | ((long)buf[off + 1] << 17)
                | ((long)buf[off + 2] << 9)
                | ((long)buf[off + 3] << 1)
                | ((long)(buf[off + 4] >> 7) & 1L);
        }

        public static void WritePcrBase(byte[] buf, int off, long base33) {
            base33 &= Mask33;
            buf[off] = (byte)((base33 >> 25) & 0xFF);
            buf[off + 1] = (byte)((base33 >> 17) & 0xFF);
            buf[off + 2] = (byte)((base33 >> 9) & 0xFF);
            buf[off + 3] = (byte)((base33 >> 1) & 0xFF);
            buf[off + 4] = (byte)((buf[off + 4] & 0x7F) | ((int)(base33 & 1L) << 7));
        }

        public static long ReadTs33(byte[] buf, int off) {
            long p0 = ((long)(buf[off] >> 1) & 0x07L) << 30;
            long p1 = (long)buf[off + 1] << 22;
            long p2 = ((long)(buf[off + 2] >> 1) & 0x7FL) << 15;
            long p3 = (long)buf[off + 3] << 7;
            long p4 = (long)(buf[off + 4] >> 1) & 0x7FL;
            return (p0 | p1 | p2 | p3 | p4) & Mask33;
        }

        public static void WriteTs33(byte[] buf, int off, long ts33) {
            ts33 &= Mask33;
            buf[off] = (byte)((buf[off] & 0xF0) | (int)(((ts33 >> 30) & 0x07L) << 1) | 0x01);
            buf[off + 1] = (byte)((ts33 >> 22) & 0xFF);
            buf[off + 2] = (byte)((int)(((ts33 >> 15) & 0x7FL) << 1) | 0x01);
            buf[off + 3] = (byte)((ts33 >> 7) & 0xFF);
            buf[off + 4] = (byte)((int)((ts33 & 0x7FL) << 1) | 0x01);
        }
    }

    public interface IDlnaControlClient {
        string DiscoverAvTransportUrl(string tvIp, CancellationToken ct);
        void SetAvTransportUri(string controlUrl, string mediaUri, string title, string mimeType, string protocolInfo, CancellationToken ct);
        void Play(string controlUrl, CancellationToken ct);
        void Stop(string controlUrl, CancellationToken ct);
        void GetTransportInfo(string controlUrl, out string state, out string status, CancellationToken ct);
        bool TryGetPositionSeconds(string controlUrl, out double relTimeSeconds, CancellationToken ct);
    }

    public interface IHevcChunkProvider {
        byte[] GetOrEncodeChunk(Setup cfg, Patch p, CancellationToken ct);
    }

    public sealed class UpnpAvTransportClient : IDlnaControlClient {
        public const string DefaultProtocolInfo = "http-get:*:video/mpeg:DLNA.ORG_OP=00;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";
        const string AvtService = "urn:schemas-upnp-org:service:AVTransport:1";

        public static string ResolveLocalIpForTv(string tvIp) {
            using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) {
                sock.Connect(tvIp, 9197);
                var ep = (IPEndPoint)sock.LocalEndPoint;
                return ep.Address.ToString();
            }
        }

        public string DiscoverAvTransportUrl(string tvIp, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            string fallback = "http://" + tvIp + ":9197/upnp/control/AVTransport1";
            try {
                var req = (HttpWebRequest)WebRequest.Create("http://" + tvIp + ":9197/dmr");
                req.Method = "GET";
                req.UserAgent = "DLNADOC/1.50 UPnP/1.0";
                req.KeepAlive = false;
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                    string xml = sr.ReadToEnd();
                    var matches = Regex.Matches(xml, @"<service\b[^>]*>(.*?)</service>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                    foreach (Match m in matches) {
                        string blk = m.Groups[1].Value;
                        if (blk.IndexOf("AVTransport", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var cm = Regex.Match(blk, @"<controlURL\b[^>]*>(.*?)</controlURL>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                        if (!cm.Success) continue;
                        string rawUrl = cm.Groups[1].Value.Trim();
                        if (rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return rawUrl;
                        if (!rawUrl.StartsWith("/", StringComparison.Ordinal)) rawUrl = "/" + rawUrl;
                        return "http://" + tvIp + ":9197" + rawUrl;
                    }
                }
            } catch { }
            return fallback;
        }

        public void SetAvTransportUri(string controlUrl, string mediaUri, string title, string mimeType, string protocolInfo, CancellationToken ct) {
            string didl = "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" " +
                "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" " +
                "xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" " +
                "xmlns:dlna=\"urn:schemas-dlna-org:metadata-1-0/\">" +
                "<item id=\"1\" parentID=\"0\" restricted=\"1\">" +
                "<dc:title>" + EscapeXml(title) + "</dc:title>" +
                "<upnp:class>object.item.videoItem</upnp:class>" +
                "<res protocolInfo=\"" + EscapeXml(protocolInfo) + "\">" + EscapeXml(mediaUri) + "</res>" +
                "</item></DIDL-Lite>";
            string body = "<InstanceID>0</InstanceID>" +
                "<CurrentURI>" + EscapeXml(mediaUri) + "</CurrentURI>" +
                "<CurrentURIMetaData>" + EscapeXml(didl) + "</CurrentURIMetaData>";
            SoapCall(controlUrl, "SetAVTransportURI", body, 15000, ct);
        }

        public void Play(string controlUrl, CancellationToken ct) {
            SoapCall(controlUrl, "Play", "<InstanceID>0</InstanceID><Speed>1</Speed>", 8000, ct);
        }

        public void Stop(string controlUrl, CancellationToken ct) {
            SoapCall(controlUrl, "Stop", "<InstanceID>0</InstanceID>", 4000, ct);
        }

        public void GetTransportInfo(string controlUrl, out string state, out string status, CancellationToken ct) {
            string xml = SoapCall(controlUrl, "GetTransportInfo", "<InstanceID>0</InstanceID>", 2500, ct);
            state = ExtractTag(xml, "CurrentTransportState");
            status = ExtractTag(xml, "CurrentTransportStatus");
        }

        public bool TryGetPositionSeconds(string controlUrl, out double relTimeSeconds, CancellationToken ct) {
            relTimeSeconds = 0.0;
            try {
                string xml = SoapCall(controlUrl, "GetPositionInfo", "<InstanceID>0</InstanceID>", 1500, ct);
                string rel = ExtractTag(xml, "RelTime");
                return TryParseRelTime(rel, out relTimeSeconds);
            } catch {
                return false;
            }
        }

        public static bool TryParseRelTime(string raw, out double seconds) {
            seconds = 0.0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var m = Regex.Match(raw.Trim(), @"^(\d+):(\d{1,2}):(\d{1,2})(?:\.(\d+))?$");
            if (!m.Success) return false;
            int hh = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int mm = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int ss = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            double frac = 0.0;
            if (m.Groups[4].Success && m.Groups[4].Value.Length > 0) {
                frac = double.Parse("0." + m.Groups[4].Value, CultureInfo.InvariantCulture);
            }
            seconds = hh * 3600.0 + mm * 60.0 + ss + frac;
            return true;
        }

        static string EscapeXml(string s) {
            return SecurityElement.Escape(s ?? "") ?? "";
        }

        static string ExtractTag(string xml, string tag) {
            if (string.IsNullOrEmpty(xml)) return "";
            var m = Regex.Match(xml, @"<" + Regex.Escape(tag) + @"\b[^>]*>(.*?)</" + Regex.Escape(tag) + @">",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        static string SoapCall(string controlUrl, string action, string innerBody, int timeoutMs, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            string envelope = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                "<s:Body><u:" + action + " xmlns:u=\"" + AvtService + "\">" +
                innerBody +
                "</u:" + action + "></s:Body></s:Envelope>";
            byte[] payload = Encoding.UTF8.GetBytes(envelope);
            var req = (HttpWebRequest)WebRequest.Create(controlUrl);
            req.Method = "POST";
            req.ContentType = "text/xml; charset=\"utf-8\"";
            req.UserAgent = "DLNADOC/1.50 UPnP/1.0";
            req.Headers.Add("SOAPACTION", "\"" + AvtService + "#" + action + "\"");
            req.ServicePoint.Expect100Continue = false;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.ContentLength = payload.Length;
            using (var rs = req.GetRequestStream()) {
                rs.Write(payload, 0, payload.Length);
            }
            try {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) {
                    return sr.ReadToEnd();
                }
            } catch (WebException ex) {
                string errText = "";
                int httpCode = 0;
                var httpResp = ex.Response as HttpWebResponse;
                if (httpResp != null) httpCode = (int)httpResp.StatusCode;
                if (ex.Response != null) {
                    try {
                        using (var sr = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8)) {
                            errText = sr.ReadToEnd();
                        }
                    } catch { }
                }
                string upnpCode = ExtractTag(errText, "errorCode");
                string upnpDesc = ExtractTag(errText, "errorDescription");
                if (!string.IsNullOrEmpty(upnpCode) || !string.IsNullOrEmpty(upnpDesc)) {
                    throw new IOException(string.Format(CultureInfo.InvariantCulture,
                        "SOAP {0} HTTP {1} · UPnP {2} ({3})",
                        action, httpCode, string.IsNullOrEmpty(upnpCode) ? "?" : upnpCode, string.IsNullOrEmpty(upnpDesc) ? "?" : upnpDesc), ex);
                }
                throw new IOException("SOAP " + action + " fallita: " + ex.Message +
                    (string.IsNullOrEmpty(errText) ? "" : " | " + errText.Substring(0, Math.Min(240, errText.Length))), ex);
            }
        }
    }

    public sealed class FfmpegHevcChunkProvider : IHevcChunkProvider {
        const int FrameWidth = 1920;
        const int FrameHeight = 1080;
        const int FramesPerChunk = 12; // 0.5 s @ 24 fps
        const int MaxRamEntries = 64;

        readonly object gate = new object();
        readonly Dictionary<string, byte[]> ramCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        readonly Queue<string> ramOrder = new Queue<string>();
        readonly string cacheDir;

        public FfmpegHevcChunkProvider(string cacheDir = null) {
            this.cacheDir = string.IsNullOrEmpty(cacheDir)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".temp", "dlna-cache")
                : cacheDir;
        }

        public static string ResolveFfmpegPath(string configured) {
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured.Trim())) return configured.Trim();
            string[] probes = {
                @"D:\Google-AI\tools\ffmpeg\ffmpeg.exe",
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ffmpeg.exe")
            };
            foreach (string p in probes) {
                if (File.Exists(p)) return p;
            }
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(Path.PathSeparator)) {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                } catch { }
            }
            return null;
        }

        public byte[] GetOrEncodeChunk(Setup cfg, Patch p, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            V fgSig = p.Codes.Map(cfg.Signal);
            double bgSig = cfg.Signal(p.Back);
            ushort fgY, fgCb, fgCr, bgY, bgCb, bgCr;
            Bt2020Ycbcr.SignalToYcbcr10(fgSig, cfg.IsHdr, out fgY, out fgCb, out fgCr);
            Bt2020Ycbcr.SignalToYcbcr10(V.Grey(bgSig), cfg.IsHdr, out bgY, out bgCb, out bgCr);

            string x265 = BuildX265Params(cfg, p);
            string sigTag = cfg.IsHlg ? ("HLG-" + cfg.DlnaHlgSignaling) : (cfg.IsHdr10 ? "HDR10" : "SDR");
            string keyRaw = string.Format(CultureInfo.InvariantCulture,
                "v3|{0}|{1:F2}|{2}|{3}|{4}|{5}|{6}|{7}|{8}|{9}",
                sigTag, p.Area, p.BorderGuard ? 1 : 0,
                fgY, fgCb, fgCr, bgY, bgCb, bgCr, x265);
            string keyHash = Sha256Hex(keyRaw);

            lock (gate) {
                byte[] mem;
                if (ramCache.TryGetValue(keyHash, out mem)) return mem;
            }

            string diskPath = Path.Combine(cacheDir, keyHash + ".ts");
            if (File.Exists(diskPath)) {
                try {
                    byte[] fromDisk = File.ReadAllBytes(diskPath);
                    MpegTsSplicer.ValidateChunk(fromDisk);
                    PutRam(keyHash, fromDisk);
                    return fromDisk;
                } catch { }
            }

            string ffmpeg = ResolveFfmpegPath(cfg.FfmpegPath);
            if (string.IsNullOrEmpty(ffmpeg))
                throw new FileNotFoundException("ffmpeg.exe non trovato. Specificare il percorso nelle impostazioni DLNA o installarlo nel PATH.");

            Directory.CreateDirectory(cacheDir);
            string tmpOut = diskPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] frame = Bt2020Ycbcr.BuildYuv420p10Frame(FrameWidth, FrameHeight, p.Area,
                fgY, fgCb, fgCr, bgY, bgCb, bgCr, p.BorderGuard);

            string prim, trc, mat;
            if (cfg.IsHlg) {
                prim = "bt2020";
                trc = cfg.DlnaHlgSignaling == HlgSignalingMode.DvbCompatAtcSei ? "bt2020-10" : "arib-std-b67";
                mat = "bt2020nc";
            } else if (cfg.IsHdr10) {
                prim = "bt2020";
                trc = "smpte2084";
                mat = "bt2020nc";
            } else {
                prim = "bt709";
                trc = "bt709";
                mat = "bt709";
            }
            string colorFlags = string.Format(CultureInfo.InvariantCulture,
                "-color_primaries {0} -color_trc {1} -colorspace {2} -color_range tv", prim, trc, mat);
            string setParamsFilter = string.Format(CultureInfo.InvariantCulture,
                "-vf setparams=color_primaries={0}:color_trc={1}:colorspace={2}:range=limited", prim, trc, mat);
            string args = string.Format(CultureInfo.InvariantCulture,
                "-hide_banner -y -loglevel error -f rawvideo -pix_fmt yuv420p10le -s {0}x{1} -r 24 {3} -i pipe:0 " +
                "-frames:v {2} -an {6} -c:v libx265 -preset ultrafast -profile:v main10 -pix_fmt yuv420p10le " +
                "-qp 4 -g 12 {3} -x265-params \"{4}\" -f mpegts -mpegts_flags +resend_headers " +
                "-mpegts_copyts 0 -output_ts_offset 0 -pcr_period 40 -mpegts_start_pid 256 -streamid 0:256 " +
                "-muxrate 4000000 \"{5}\"",
                FrameWidth, FrameHeight, FramesPerChunk, colorFlags, x265, tmpOut, setParamsFilter);

            var psi = new ProcessStartInfo {
                FileName = ffmpeg,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true
            };

            string stderr = "";
            try {
                using (var proc = Process.Start(psi)) {
                    if (proc == null) throw new IOException("Impossibile avviare ffmpeg.exe.");
                    var errTask = proc.StandardError.ReadToEndAsync();
                    try {
                        var stdin = proc.StandardInput.BaseStream;
                        for (int i = 0; i < FramesPerChunk; i++) {
                            ct.ThrowIfCancellationRequested();
                            stdin.Write(frame, 0, frame.Length);
                        }
                        stdin.Flush();
                        stdin.Close();
                    } catch (IOException) { }
                    while (!proc.WaitForExit(100)) {
                        if (ct.IsCancellationRequested) {
                            try { proc.Kill(); } catch { }
                            ct.ThrowIfCancellationRequested();
                        }
                    }
                    stderr = errTask.Result ?? "";
                    if (proc.ExitCode != 0)
                        throw new IOException("ffmpeg libx265 terminato con codice " + proc.ExitCode +
                            (string.IsNullOrWhiteSpace(stderr) ? "" : ": " + stderr.Trim()));
                }
                byte[] chunk = File.ReadAllBytes(tmpOut);
                MpegTsSplicer.ValidateChunk(chunk);
                try {
                    if (File.Exists(diskPath)) File.Delete(diskPath);
                    File.Move(tmpOut, diskPath);
                } catch { }
                PutRam(keyHash, chunk);
                return chunk;
            } finally {
                if (File.Exists(tmpOut)) {
                    try { File.Delete(tmpOut); } catch { }
                }
            }
        }

        public static string BuildX265Params(Setup cfg, Patch p) {
            string common = "keyint=12:min-keyint=12:qp=4:bframes=0:scenecut=0:open-gop=0:repeat-headers=1:aud=1:range=limited";
            if (cfg.IsHlg) {
                if (cfg.DlnaHlgSignaling == HlgSignalingMode.DvbCompatAtcSei) {
                    return common + ":colorprim=bt2020:colormatrix=bt2020nc:transfer=bt2020-10:atc-sei=18";
                }
                return common + ":colorprim=bt2020:colormatrix=bt2020nc:transfer=arib-std-b67";
            }
            if (cfg.IsHdr10) {
                int masterNits = Math.Max(1, p.Master);
                int cll = Math.Max(1, p.CLL);
                int fall = Math.Max(1, Math.Min(cll, p.Fall));
                return common + string.Format(CultureInfo.InvariantCulture,
                    ":colorprim=bt2020:colormatrix=bt2020nc:transfer=smpte2084:hdr10=1:hdr10-opt=1" +
                    ":master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L({0},1)" +
                    ":max-cll={1},{2}",
                    masterNits * 10000L, cll, fall);
            }
            return common + ":colorprim=bt709:transfer=bt709:colormatrix=bt709";
        }

        void PutRam(string key, byte[] chunk) {
            lock (gate) {
                if (ramCache.ContainsKey(key)) return;
                while (ramOrder.Count >= MaxRamEntries) {
                    string old = ramOrder.Dequeue();
                    ramCache.Remove(old);
                }
                ramCache[key] = chunk;
                ramOrder.Enqueue(key);
            }
        }

        static string Sha256Hex(string text) {
            using (var sha = SHA256.Create()) {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }

    public sealed class DlnaHttpServer : IDisposable {
        const string DlnaFeatures = "DLNA.ORG_OP=00;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";

        readonly MpegTsSplicer splicer;
        readonly int requestedPort;
        readonly Action<string> log;
        readonly object clientGate = new object();
        TcpListener listener;
        Thread acceptThread;
        volatile bool stopped;
        long streamingGeneration;
        int activeStreamingClients;
        TcpClient currentStreamClient;
        int boundPort;

        public int BoundPort { get { return boundPort; } }
        public int ActiveStreamingClients { get { return Interlocked.CompareExchange(ref activeStreamingClients, 0, 0); } }

        public DlnaHttpServer(MpegTsSplicer splicer, int port, Action<string> log = null) {
            if (splicer == null) throw new ArgumentNullException("splicer");
            this.splicer = splicer;
            this.requestedPort = port;
            this.log = log;
        }

        public void Start() {
            if (listener != null) return;
            listener = new TcpListener(IPAddress.Any, requestedPort);
            listener.Start(8);
            boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "D65Cal DLNA HTTP" };
            acceptThread.Start();
        }

        void AcceptLoop() {
            while (!stopped) {
                TcpClient client = null;
                try {
                    client = listener.AcceptTcpClient();
                } catch {
                    if (stopped) break;
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
            }
        }

        void HandleClient(TcpClient client) {
            bool isStream = false;
            try {
                client.NoDelay = true;
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                var stream = client.GetStream();
                string reqText = ReadHttpHeaders(stream);
                if (string.IsNullOrEmpty(reqText)) return;

                string[] lines = reqText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return;
                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2) return;
                string method = reqParts[0].ToUpperInvariant();
                string path = reqParts[1].Split('?')[0].ToLowerInvariant();
                if (path != "/live.ts" && path != "/live.mpg") {
                    WriteSimpleResponse(stream, "404 Not Found");
                    return;
                }

                bool hasTransferMode = false;
                for (int i = 1; i < lines.Length; i++) {
                    if (lines[i].StartsWith("transferMode.dlna.org:", StringComparison.OrdinalIgnoreCase)) {
                        hasTransferMode = true;
                        break;
                    }
                }

                if (log != null) {
                    log("DLNA HTTP " + method + " " + path + (hasTransferMode ? " [Streaming]" : " [pre-probe]"));
                }

                string hdr = "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: video/mpeg\r\n" +
                    "transferMode.dlna.org: Streaming\r\n" +
                    "contentFeatures.dlna.org: " + DlnaFeatures + "\r\n" +
                    "Access-Control-Allow-Origin: *\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);

                if (method == "HEAD") {
                    stream.Write(hdrBytes, 0, hdrBytes.Length);
                    stream.Flush();
                    return;
                }
                if (method != "GET") {
                    WriteSimpleResponse(stream, "405 Method Not Allowed");
                    return;
                }

                stream.Write(hdrBytes, 0, hdrBytes.Length);
                stream.Flush();

                if (!hasTransferMode) {
                    // Tizen pre-probe GET: emit exactly 2 chunks using an ephemeral splicer so main stream seq stays at 0.
                    byte[] probeSeed = splicer.ActiveChunk;
                    if (probeSeed != null) {
                        var probeSplicer = new MpegTsSplicer();
                        probeSplicer.SetActiveChunk(probeSeed);
                        for (int i = 0; i < 2 && !stopped; i++) {
                            long dummySeq;
                            byte[] chunk = probeSplicer.NextSplicedChunk(out dummySeq);
                            stream.Write(chunk, 0, chunk.Length);
                        }
                        stream.Flush();
                    }
                    return;
                }

                // Real streaming GET: single-client generational lock ensures ActiveStreamingClients <= 1.
                isStream = true;
                long myGen;
                TcpClient previous;
                lock (clientGate) {
                    myGen = ++streamingGeneration;
                    previous = currentStreamClient;
                    currentStreamClient = client;
                    Interlocked.Increment(ref activeStreamingClients);
                    splicer.Reset();
                }
                if (previous != null) {
                    try { previous.Close(); } catch { }
                }

                int chunkIdx = 0;
                var sw = Stopwatch.StartNew();
                while (!stopped && Interlocked.Read(ref streamingGeneration) == myGen) {
                    long emittedSeq;
                    byte[] chunk = splicer.NextSplicedChunk(out emittedSeq);
                    stream.Write(chunk, 0, chunk.Length);
                    stream.Flush();
                    chunkIdx++;
                    if (chunkIdx <= 2) continue; // 1 s prime burst
                    long targetMs = (chunkIdx - 2) * 500L;
                    while (!stopped && Interlocked.Read(ref streamingGeneration) == myGen) {
                        if (client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0) {
                            goto ClientDone;
                        }
                        long waitMs = targetMs - sw.ElapsedMilliseconds;
                        if (waitMs <= 0) break;
                        Thread.Sleep((int)Math.Min(50L, waitMs));
                    }
                }
            ClientDone: ;
            } catch {
                // Client disconnect / socket abort is expected on Stop or client replacement.
            } finally {
                if (isStream) {
                    lock (clientGate) {
                        if (ReferenceEquals(currentStreamClient, client)) currentStreamClient = null;
                        Interlocked.Decrement(ref activeStreamingClients);
                    }
                    if (log != null) log("DLNA HTTP client streaming disconnesso.");
                }
                try { client.Close(); } catch { }
            }
        }

        static string ReadHttpHeaders(NetworkStream stream) {
            var ms = new MemoryStream();
            byte[] one = new byte[1];
            int match = 0;
            while (ms.Length < 8192) {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) break;
                byte b = one[0];
                ms.WriteByte(b);
                if ((match == 0 || match == 2) && b == (byte)'\r') match++;
                else if ((match == 1 || match == 3) && b == (byte)'\n') {
                    match++;
                    if (match == 4) break;
                } else match = (b == (byte)'\r') ? 1 : 0;
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        static void WriteSimpleResponse(NetworkStream stream, string status) {
            byte[] data = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { stream.Write(data, 0, data.Length); stream.Flush(); } catch { }
        }

        public void WaitClientsDrained(int timeoutMs, int settleMs) {
            var sw = Stopwatch.StartNew();
            while (ActiveStreamingClients > 0 && sw.ElapsedMilliseconds < timeoutMs) {
                Thread.Sleep(40);
            }
            if (settleMs > 0) Thread.Sleep(settleMs);
        }

        public void Dispose() {
            if (stopped) return;
            stopped = true;
            TcpClient prev;
            lock (clientGate) {
                streamingGeneration++;
                prev = currentStreamClient;
                currentStreamClient = null;
            }
            if (prev != null) try { prev.Close(); } catch { }
            if (listener != null) {
                try { listener.Stop(); } catch { }
                listener = null;
            }
            if (log != null && ActiveStreamingClients > 0) {
                log("DLNA HTTP: chiusura con client ancora attivo.");
            }
        }
    }

    public sealed class DlnaPatternSource : IPatternSource {
        readonly Setup cfg;
        readonly string tvIp;
        readonly CancellationTokenSource stop;
        readonly IDlnaControlClient control;
        readonly IHevcChunkProvider encoder;
        readonly Action<string> log;
        readonly string overrideBindHost;
        readonly int overridePort;
        readonly MpegTsSplicer splicer = new MpegTsSplicer();
        readonly ExposureBudget exposure = new ExposureBudget();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly ExposureGuard watchdog;
        readonly bool isMockTransport;

        DlnaHttpServer server;
        string controlUrl;
        byte[] blackChunk;
        Patch blackPatch;
        Patch displayed;
        volatile bool expired;
        volatile bool finished;

        public Action OnExpired { get; set; }
        public PatternSourceKind Kind { get { return PatternSourceKind.Dlna; } }
        public string BackendName { get { return "DLNA"; } }
        public bool Expired { get { return expired; } }
        public bool RequiresUiThread { get { return false; } }
        public string Info {
            get {
                return server != null
                    ? string.Format(CultureInfo.InvariantCulture, "DLNA MPEG-TS · {0}:{1}", tvIp, server.BoundPort)
                    : "DLNA MPEG-TS · non avviato";
            }
        }
        internal int BoundPort { get { return server != null ? server.BoundPort : 0; } }
        internal MpegTsSplicer Splicer { get { return splicer; } }

        public DlnaPatternSource(Setup cfg, string tvIp, CancellationTokenSource cts, Action<string> log)
            : this(cfg, tvIp, cts, new UpnpAvTransportClient(), new FfmpegHevcChunkProvider(), log, null, -1, false) { }

        public DlnaPatternSource(Setup cfg, string tvIp, CancellationTokenSource cts,
            IDlnaControlClient control, IHevcChunkProvider encoder, Action<string> log,
            string overrideBindHost = null, int overridePort = -1)
            : this(cfg, tvIp, cts, control, encoder, log, overrideBindHost, overridePort, true) { }

        DlnaPatternSource(Setup cfg, string tvIp, CancellationTokenSource cts,
            IDlnaControlClient control, IHevcChunkProvider encoder, Action<string> log,
            string overrideBindHost, int overridePort, bool isMockTransport) {
            if (cfg == null) throw new ArgumentNullException("cfg");
            if (string.IsNullOrWhiteSpace(tvIp)) throw new ArgumentException("Indicare l'IP del TV per DLNA.", "tvIp");
            if (cts == null) throw new ArgumentNullException("cts");
            if (control == null) throw new ArgumentNullException("control");
            if (encoder == null) throw new ArgumentNullException("encoder");
            this.cfg = cfg;
            this.tvIp = tvIp.Trim();
            this.stop = cts;
            this.control = control;
            this.encoder = encoder;
            this.log = log;
            this.overrideBindHost = overrideBindHost;
            this.overridePort = overridePort;
            this.isMockTransport = isMockTransport;
            this.watchdog = new ExposureGuard(() => clock.ElapsedMilliseconds, Expire);
        }

        Patch MakeBlackPatch(string name) {
            var black = cfg.Clone();
            black.Constant = false;
            black.BackgroundMode = PatternBackgroundMode.Black;
            black.Area = 100;
            black.Background = 0;
            black.WindowBorderGuard = false;
            return new Patch(black, name, V.Grey(black.Code(0)));
        }

        void Expire() {
            if (finished) return;
            expired = true;
            try {
                if (blackChunk != null) splicer.SetActiveChunk(blackChunk);
            } catch { }
            ThreadPool.QueueUserWorkItem(_ => {
                try { stop.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { }
            });
            var cb = OnExpired;
            if (cb != null) {
                try { cb(); } catch { }
            }
        }

        void CheckDeadline() {
            stop.Token.ThrowIfCancellationRequested();
            if (finished || expired || !watchdog.Schedule(exposure.Due)) {
                Abort();
                expired = true;
                var cb = OnExpired;
                if (cb != null) { try { cb(); } catch { } }
                throw new OperationCanceledException("Watchdog pattern DLNA scaduto.");
            }
        }

        void ArmPatch(Patch p) {
            bool black = p.Area >= 100 && p.Codes.Max <= cfg.Code(0);
            exposure.Arm(clock.ElapsedMilliseconds, p.Hot(cfg), black, ExposureBudget.TimeoutMs(cfg, p));
            CheckDeadline();
        }

        public void Open(CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            blackPatch = MakeBlackPatch("Standby DLNA");
            blackChunk = encoder.GetOrEncodeChunk(cfg, blackPatch, ct);
            MpegTsSplicer.ValidateChunk(blackChunk);
            splicer.Reset();
            splicer.SetActiveChunk(blackChunk);

            int listenPort = overridePort >= 0 ? overridePort : Math.Max(0, cfg.DlnaPort);
            server = new DlnaHttpServer(splicer, listenPort, log);
            server.Start();

            string localIp = !string.IsNullOrEmpty(overrideBindHost)
                ? overrideBindHost
                : UpnpAvTransportClient.ResolveLocalIpForTv(tvIp);
            string mediaUri = string.Format(CultureInfo.InvariantCulture, "http://{0}:{1}/live.ts", localIp, server.BoundPort);

            controlUrl = control.DiscoverAvTransportUrl(tvIp, ct);
            if (log != null) log("DLNA avvio: " + mediaUri + " -> " + controlUrl);

            if (!isMockTransport) {
                try { control.Stop(controlUrl, ct); } catch { }
                var stopSw = Stopwatch.StartNew();
                while (stopSw.ElapsedMilliseconds < 2500) {
                    ct.ThrowIfCancellationRequested();
                    try {
                        string st0, status0;
                        control.GetTransportInfo(controlUrl, out st0, out status0, ct);
                        if (string.Equals(st0, "STOPPED", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st0, "NO_MEDIA_PRESENT", StringComparison.OrdinalIgnoreCase)) break;
                    } catch { break; }
                    if (ct.WaitHandle.WaitOne(200)) ct.ThrowIfCancellationRequested();
                }
                if (ct.WaitHandle.WaitOne(500)) ct.ThrowIfCancellationRequested();
            }

            control.SetAvTransportUri(controlUrl, mediaUri, "D65Cal Live Pattern", "video/mpeg",
                UpnpAvTransportClient.DefaultProtocolInfo, ct);

            int retryDelay = isMockTransport ? 20 : 600;
            for (int attempt = 0; ; attempt++) {
                try {
                    control.Play(controlUrl, ct);
                    break;
                } catch (IOException ex) {
                    bool is701 = ex.Message != null && (ex.Message.IndexOf("UPnP 701", StringComparison.OrdinalIgnoreCase) >= 0
                        || ex.Message.IndexOf(">701<", StringComparison.Ordinal) >= 0);
                    if (!is701 || attempt >= 4) throw;
                    if (log != null) log("DLNA Play UPnP 701 · retry " + (attempt + 1) + "/4");
                    if (ct.WaitHandle.WaitOne(retryDelay)) ct.ThrowIfCancellationRequested();
                }
            }

            string lastState = "";
            string lastStatus = "";
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 12000) {
                ct.ThrowIfCancellationRequested();
                string state, status;
                control.GetTransportInfo(controlUrl, out state, out status, ct);
                if (!string.Equals(state, lastState, StringComparison.Ordinal) ||
                    !string.Equals(status, lastStatus, StringComparison.Ordinal)) {
                    lastState = state ?? "";
                    lastStatus = status ?? "";
                    if (log != null) log("DLNA stato TV: " + lastState + " / " + lastStatus + " (client=" + server.ActiveStreamingClients + ")");
                }
                if (string.Equals(status, "ERROR_OCCURRED", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Errore trasporto DLNA sul TV (" + state + " / " + status + ").");
                if (string.Equals(state, "PLAYING", StringComparison.OrdinalIgnoreCase)) {
                    exposure.EnterBlackStandby(clock.ElapsedMilliseconds);
                    watchdog.Pause();
                    if (log != null) log("DLNA attivo: " + mediaUri + " → " + tvIp);
                    return;
                }
                if (ct.WaitHandle.WaitOne(150)) ct.ThrowIfCancellationRequested();
            }
            throw new TimeoutException(string.Format(CultureInfo.InvariantCulture,
                "Timeout avvio riproduzione DLNA sul TV ({0}) · state={1}, status={2}, clients={3}, uri={4}",
                tvIp, lastState, lastStatus, server.ActiveStreamingClients, mediaUri));
        }

        public void WaitInitialSettle(CancellationToken ct) {
            int ms = Math.Max(0, cfg.DlnaOsdSettleMs);
            if (ms > 0 && ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested();
        }

        public void PaintPatch(Patch p, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if (expired) throw new OperationCanceledException("Watchdog pattern DLNA scaduto.");
            if (server == null) throw new InvalidOperationException("Sorgente DLNA non avviata.");

            byte[] chunk = encoder.GetOrEncodeChunk(cfg, p, ct);
            bool black = p.Area >= 100 && p.Codes.Max <= cfg.Code(0);
            if (!black) ArmPatch(p);

            long injectedSeq = splicer.SetActiveChunk(chunk);
            double targetSec = injectedSeq * splicer.ChunkDurationSec + Math.Max(0, cfg.DlnaRelTimeMarginMs) / 1000.0;
            int fallbackMs = Math.Max(500, cfg.DlnaFallbackBufferMs);
            var sw = Stopwatch.StartNew();
            bool sawRelTimeAdvance = false;
            double firstRelTime = double.NaN;

            while (sw.ElapsedMilliseconds < fallbackMs + 10000) {
                ct.ThrowIfCancellationRequested();
                if (expired) throw new OperationCanceledException("Watchdog pattern DLNA scaduto.");

                double relSec;
                if (control.TryGetPositionSeconds(controlUrl, out relSec, ct)) {
                    if (double.IsNaN(firstRelTime)) firstRelTime = relSec;
                    else if (relSec > firstRelTime + 0.01) sawRelTimeAdvance = true;
                    if (relSec >= targetSec) break;
                }

                if (!sawRelTimeAdvance && sw.ElapsedMilliseconds >= fallbackMs) {
                    string err = CheckTransportHealth();
                    if (!string.IsNullOrEmpty(err)) throw new IOException(err);
                    break;
                }

                if (ct.WaitHandle.WaitOne(100)) ct.ThrowIfCancellationRequested();
            }

            displayed = p;
            if (black) ArmPatch(p);
            CheckDeadline();
        }

        public void PaintChroma444Test() {
            throw new NotSupportedException("Pattern diagnostico disponibile solo su sorgente HDMI/DirectX 11.");
        }

        public void PaintClippingTest() {
            throw new NotSupportedException("Pattern diagnostico disponibile solo su sorgente HDMI/DirectX 11.");
        }

        public void RearmAfterRead() {
            CheckDeadline();
            if (displayed == null) return;
            ArmPatch(displayed);
        }

        public void EnterTvIoStandby() {
            if (finished || expired) return;
            try {
                if (blackChunk != null) splicer.SetActiveChunk(blackChunk);
            } catch { }
            displayed = null;
            exposure.EnterBlackStandby(clock.ElapsedMilliseconds);
            watchdog.Pause();
        }

        public void CoolDown(Setup c, int holdMs, CancellationToken ct) {
            var p = MakeBlackPatch("Pausa ABL DLNA");
            PaintPatch(p, ct);
            if (holdMs > 0 && ct.WaitHandle.WaitOne(holdMs)) {
                ct.ThrowIfCancellationRequested();
            }
        }

        public void SuspendForDialog() {
            EnterTvIoStandby();
        }

        public void ResumeAfterDialog() {
            if (finished || expired || stop.IsCancellationRequested) return;
            CheckDeadline();
        }

        public string CheckTransportHealth() {
            if (expired) return "Watchdog DLNA scaduto.";
            if (server == null) return "Server DLNA non avviato.";
            if (server.ActiveStreamingClients < 1) return "Nessun client DLNA connesso allo stream live.";
            try {
                string state, status;
                control.GetTransportInfo(controlUrl, out state, out status, CancellationToken.None);
                if (string.Equals(status, "ERROR_OCCURRED", StringComparison.OrdinalIgnoreCase))
                    return "Errore trasporto DLNA sul TV (" + state + " / " + status + ").";
                if (string.Equals(state, "STOPPED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state, "NO_MEDIA_PRESENT", StringComparison.OrdinalIgnoreCase))
                    return "Riproduzione DLNA interrotta sul TV (" + state + ").";
            } catch (Exception ex) {
                return "Errore controllo stato DLNA: " + ex.Message;
            }
            return "";
        }

        public void Abort() {
            expired = true;
            try {
                if (blackChunk != null) splicer.SetActiveChunk(blackChunk);
            } catch { }
            watchdog.Dispose();
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Finish() {
            if (finished) return;
            finished = true;
            watchdog.Dispose();
            try {
                if (!string.IsNullOrEmpty(controlUrl)) {
                    control.Stop(controlUrl, CancellationToken.None);
                }
            } catch { }
            if (server != null) {
                int drainMs = isMockTransport ? 400 : 2500;
                int settleMs = isMockTransport ? 20 : 500;
                if (server.ActiveStreamingClients > 0 || !isMockTransport) {
                    server.WaitClientsDrained(drainMs, settleMs);
                }
                server.Dispose();
                server = null;
            }
        }

        public void Dispose() { Finish(); }
    }
}
