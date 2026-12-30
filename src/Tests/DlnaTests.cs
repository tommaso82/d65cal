// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace D65Cal {
    static class DlnaTests {
        sealed class MockDlnaControl : IDlnaControlClient {
            public int DiscoverCount, SetUriCount, PlayCount, StopCount;
            public string State = "PLAYING";
            public string Status = "OK";
            public double RelTime = 0.0;
            public double RelTimeStep = 0.5;
            public bool AdvanceOnPoll = true;
            public string LastMediaUri;

            public string DiscoverAvTransportUrl(string tvIp, CancellationToken ct) {
                DiscoverCount++;
                return "http://" + tvIp + ":9197/upnp/control/AVTransport1";
            }

            public void SetAvTransportUri(string controlUrl, string mediaUri, string title, string mimeType, string protocolInfo, CancellationToken ct) {
                SetUriCount++;
                LastMediaUri = mediaUri;
            }

            public void Play(string controlUrl, CancellationToken ct) {
                PlayCount++;
            }

            public void Stop(string controlUrl, CancellationToken ct) {
                StopCount++;
                State = "STOPPED";
            }

            public void GetTransportInfo(string controlUrl, out string state, out string status, CancellationToken ct) {
                state = State;
                status = Status;
            }

            public bool TryGetPositionSeconds(string controlUrl, out double relTimeSeconds, CancellationToken ct) {
                if (AdvanceOnPoll) RelTime += RelTimeStep;
                relTimeSeconds = RelTime;
                return true;
            }
        }

        sealed class MockChunkProvider : IHevcChunkProvider {
            public int Calls;
            public byte[] GetOrEncodeChunk(Setup cfg, Patch p, CancellationToken ct) {
                Calls++;
                return BuildSyntheticChunk(0, 0, 0);
            }
        }

        static byte[] BuildSyntheticChunk(long basePcr, long basePts, long baseDts) {
            byte[] buf = new byte[4 * 188];
            // Packet 0: PAT (PID 0), payload only
            int o0 = 0;
            buf[o0] = 0x47;
            buf[o0 + 1] = 0x40; // PUSI=1, PID=0
            buf[o0 + 2] = 0x00;
            buf[o0 + 3] = 0x10; // payload only

            // Packet 1: PMT (PID 4096 = 0x1000), payload only
            int o1 = 188;
            buf[o1] = 0x47;
            buf[o1 + 1] = 0x50; // PUSI=1, PID hi=0x10
            buf[o1 + 2] = 0x00;
            buf[o1 + 3] = 0x10;

            // Packet 2: Video (PID 256 = 0x0100), adaptation (PCR) + payload (PES PTS/DTS)
            int o2 = 2 * 188;
            buf[o2] = 0x47;
            buf[o2 + 1] = 0x41; // PUSI=1, PID hi=0x01
            buf[o2 + 2] = 0x00;
            buf[o2 + 3] = 0x30; // adaptation + payload
            buf[o2 + 4] = 7;    // adaptation_field_length = 7 (1 flags + 6 PCR)
            buf[o2 + 5] = 0x10; // PCR_flag = 1
            MpegTsSplicer.WritePcrBase(buf, o2 + 6, basePcr);
            buf[o2 + 10] = (byte)(buf[o2 + 10] | 0x7E); // reserved bits
            buf[o2 + 11] = 0xAA; // PCR ext low bits preserved
            int pes = o2 + 12;
            buf[pes] = 0x00; buf[pes + 1] = 0x00; buf[pes + 2] = 0x01; buf[pes + 3] = 0xE0;
            buf[pes + 7] = 0xC0; // PTS + DTS flags = 3
            buf[pes + 8] = 10;   // PES header data length
            buf[pes + 9] = 0x31; // PTS prefix 0011 + marker
            MpegTsSplicer.WriteTs33(buf, pes + 9, basePts);
            buf[pes + 14] = 0x11; // DTS prefix 0001 + marker
            MpegTsSplicer.WriteTs33(buf, pes + 14, baseDts);

            // Packet 3: Video (PID 256 = 0x0100), payload only
            int o3 = 3 * 188;
            buf[o3] = 0x47;
            buf[o3 + 1] = 0x01; // PUSI=0, PID=0x0100
            buf[o3 + 2] = 0x00;
            buf[o3 + 3] = 0x10;
            return buf;
        }

        static byte[] ReadHttpResponse(TcpClient cli, out string header, int maxBodyBytes) {
            var stream = cli.GetStream();
            var raw = new MemoryStream();
            byte[] buf = new byte[4096];
            int hdrEnd = -1;
            while (true) {
                int n;
                try { n = stream.Read(buf, 0, buf.Length); }
                catch (IOException) { break; }
                if (n <= 0) break;
                raw.Write(buf, 0, n);
                byte[] cur = raw.ToArray();
                if (hdrEnd < 0) {
                    hdrEnd = FindHeaderEnd(cur);
                }
                if (hdrEnd >= 0 && cur.Length - hdrEnd >= maxBodyBytes && maxBodyBytes >= 0) {
                    break;
                }
            }
            byte[] all = raw.ToArray();
            if (hdrEnd < 0) {
                header = Encoding.ASCII.GetString(all);
                return new byte[0];
            }
            header = Encoding.ASCII.GetString(all, 0, hdrEnd);
            int bodyLen = all.Length - hdrEnd;
            byte[] body = new byte[bodyLen];
            Buffer.BlockCopy(all, hdrEnd, body, 0, bodyLen);
            return body;
        }

        static int FindHeaderEnd(byte[] data) {
            for (int i = 0; i <= data.Length - 4; i++) {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i + 4;
            }
            return -1;
        }

        public static void Run(Action<bool, string> assert) {
            TestBt2020Ycbcr(assert);
            TestMpegTsSplicer(assert);
            TestDlnaHttpServer(assert);
            TestDlnaPatternSourceEndToEnd(assert);
            TestConstantAplSignal(assert);
            TestAcquisitionKeyDlna(assert);
        }

        static void TestBt2020Ycbcr(Action<bool, string> assert) {
            bool graysOk = true;
            for (int k = 64; k <= 940; k++) {
                double s = (k - 64.0) / 876.0;
                ushort y, cb, cr;
                Bt2020Ycbcr.SignalToYcbcr10(V.Grey(s), out y, out cb, out cr);
                if (y != k || cb != 512 || cr != 512) { graysOk = false; break; }
            }
            assert(graysOk, "DLNA Bt2020Ycbcr 877 grigi exact 0-LSB (Cb=Cr=512)");

            double maxRt = 0.0;
            bool rangeOk = true;
            for (int i = 0; i < Patterns.Axes.Length; i++) {
                V ax = Patterns.Axes[i];
                ushort y, cb, cr;
                Bt2020Ycbcr.SignalToYcbcr10(ax, out y, out cb, out cr);
                if (y < 64 || y > 940 || cb < 64 || cb > 960 || cr < 64 || cr > 960) rangeOk = false;
                V back = Bt2020Ycbcr.Ycbcr10ToSignal(y, cb, cr);
                double err = Math.Max(Math.Abs(back.X - ax.X), Math.Max(Math.Abs(back.Y - ax.Y), Math.Abs(back.Z - ax.Z)));
                if (err > maxRt) maxRt = err;
            }
            assert(rangeOk && maxRt <= 0.002, "DLNA Bt2020Ycbcr round-trip primari/secondari (" + maxRt.ToString("F5") + ")");

            byte[] frame = Bt2020Ycbcr.BuildYuv420p10Frame(1920, 1080, 10.0, 573, 512, 512, 120, 512, 512, true);
            assert(frame.Length == 1920 * 1080 * 3, "DLNA frame yuv420p10le 1920x1080 size = 6220800");
            ushort centerY = BitConverter.ToUInt16(frame, (540 * 1920 + 960) * 2);
            ushort cornerY = BitConverter.ToUInt16(frame, 0);
            int ww = ((int)Math.Round(1920 * Math.Sqrt(0.10), MidpointRounding.AwayFromZero)) & ~1;
            int x0 = ((1920 - ww) / 2) & ~1;
            ushort guardY = BitConverter.ToUInt16(frame, (540 * 1920 + (x0 - 4)) * 2);
            assert(centerY == 573 && cornerY == 120 && guardY == 64, "DLNA frame center/corner/borderGuard esatti");
        }

        static void TestMpegTsSplicer(Action<bool, string> assert) {
            var splicer = new MpegTsSplicer();
            byte[] seed = BuildSyntheticChunk(1000L, 2000L, 1500L);
            long inj0 = splicer.SetActiveChunk(seed);
            assert(inj0 == 0, "DLNA MpegTsSplicer initial seq = 0");

            var prevCc = new Dictionary<int, int>();
            bool syncOk = true, ccOk = true, tsOk = true;
            for (int c = 0; c < 40; c++) {
                long emitted;
                byte[] outBuf = splicer.NextSplicedChunk(out emitted);
                if (emitted != c) tsOk = false;
                for (int off = 0; off < outBuf.Length; off += 188) {
                    if (outBuf[off] != 0x47) syncOk = false;
                    int pid = ((outBuf[off + 1] & 0x1F) << 8) | outBuf[off + 2];
                    int cc = outBuf[off + 3] & 0x0F;
                    int exp;
                    if (prevCc.TryGetValue(pid, out exp) && cc != ((exp + 1) & 0x0F)) ccOk = false;
                    prevCc[pid] = cc;
                }
                int o2 = 2 * 188;
                long pcr = MpegTsSplicer.ReadPcrBase(outBuf, o2 + 6);
                long pts = MpegTsSplicer.ReadTs33(outBuf, o2 + 12 + 9);
                long dts = MpegTsSplicer.ReadTs33(outBuf, o2 + 12 + 14);
                long delta = c * MpegTsSplicer.ChunkTicks;
                if (pcr != 1000L + delta || pts != 2000L + delta || dts != 1500L + delta) tsOk = false;
            }
            assert(syncOk && ccOk && tsOk, "DLNA MpegTsSplicer 40 chunk continuity mod16 + PCR/PTS/DTS");

            long injAfter = splicer.SetActiveChunk(BuildSyntheticChunk(500L, 500L, 500L));
            assert(injAfter == 40, "DLNA MpegTsSplicer SetActiveChunk ritorna seq esatto");

            // 33-bit wraparound near 0x1FFFFFFFF
            var wrapSplicer = new MpegTsSplicer();
            long nearMax = MpegTsSplicer.Mask33 - 10000L;
            wrapSplicer.SetActiveChunk(BuildSyntheticChunk(nearMax, nearMax, nearMax));
            long ws;
            wrapSplicer.NextSplicedChunk(out ws); // seq 0
            byte[] wrapped = wrapSplicer.NextSplicedChunk(out ws); // seq 1 (+45000 wraps!)
            long expectedWrap = (nearMax + MpegTsSplicer.ChunkTicks) & MpegTsSplicer.Mask33;
            long wpcr = MpegTsSplicer.ReadPcrBase(wrapped, 2 * 188 + 6);
            long wpts = MpegTsSplicer.ReadTs33(wrapped, 2 * 188 + 12 + 9);
            long wdts = MpegTsSplicer.ReadTs33(wrapped, 2 * 188 + 12 + 14);
            assert(wpcr == expectedWrap && wpts == expectedWrap && wdts == expectedWrap, "DLNA MpegTsSplicer rollover 33-bit PCR/PTS/DTS");
        }

        static void TestDlnaHttpServer(Action<bool, string> assert) {
            var splicer = new MpegTsSplicer();
            byte[] chunk = BuildSyntheticChunk(0, 0, 0);
            splicer.SetActiveChunk(chunk);
            using (var srv = new DlnaHttpServer(splicer, 0)) {
                srv.Start();
                int port = srv.BoundPort;
                assert(port > 0, "DLNA HttpServer bound su porta effimera " + port);

                // 1) HEAD /live.ts
                using (var cli = new TcpClient("127.0.0.1", port)) {
                    cli.ReceiveTimeout = 2000;
                    byte[] req = Encoding.ASCII.GetBytes("HEAD /live.ts HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                    cli.GetStream().Write(req, 0, req.Length);
                    string hdr;
                    ReadHttpResponse(cli, out hdr, 0);
                    assert(hdr.Contains("200 OK") && hdr.Contains("video/mpeg") && hdr.Contains("DLNA.ORG_FLAGS"),
                        "DLNA HTTP HEAD /live.ts 200 OK + headers DLNA");
                }

                // 2) Pre-probe GET (no transferMode.dlna.org) -> exactly 2 chunks, seq unchanged!
                using (var cli = new TcpClient("127.0.0.1", port)) {
                    cli.ReceiveTimeout = 2000;
                    byte[] req = Encoding.ASCII.GetBytes("GET /live.ts HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
                    cli.GetStream().Write(req, 0, req.Length);
                    string hdr;
                    byte[] body = ReadHttpResponse(cli, out hdr, 100000);
                    assert(hdr.Contains("200 OK") && body.Length == 2 * chunk.Length,
                        "DLNA HTTP pre-probe invia esattamente 2 chunk (" + body.Length + ")");
                }
                Thread.Sleep(50);
                assert(srv.ActiveStreamingClients == 0 && splicer.CurrentSeq == 0,
                    "DLNA HTTP pre-probe non sporca ActiveStreamingClients né CurrentSeq");

                // 3) Streaming GET #1 and replacement by Streaming GET #2 -> ActiveStreamingClients <= 1
                using (var c1 = new TcpClient("127.0.0.1", port)) {
                    c1.ReceiveTimeout = 2000;
                    byte[] req = Encoding.ASCII.GetBytes("GET /live.ts HTTP/1.1\r\nHost: 127.0.0.1\r\ntransferMode.dlna.org: Streaming\r\n\r\n");
                    c1.GetStream().Write(req, 0, req.Length);
                    byte[] tmp = new byte[4096];
                    int r1 = c1.GetStream().Read(tmp, 0, tmp.Length);
                    Thread.Sleep(80);
                    assert(r1 > 0 && srv.ActiveStreamingClients == 1, "DLNA HTTP streaming client #1 attivo");

                    using (var c2 = new TcpClient("127.0.0.1", port)) {
                        c2.ReceiveTimeout = 2000;
                        c2.GetStream().Write(req, 0, req.Length);
                        int r2 = c2.GetStream().Read(tmp, 0, tmp.Length);
                        Thread.Sleep(150);
                        assert(r2 > 0 && srv.ActiveStreamingClients == 1,
                            "DLNA HTTP lock singolo client (client #2 sostituisce #1, attivi=" + srv.ActiveStreamingClients + ")");
                    }
                }
                Thread.Sleep(250);
                assert(srv.ActiveStreamingClients == 0, "DLNA HTTP azzera ActiveStreamingClients alla disconnessione");
            }
        }

        static void TestDlnaPatternSourceEndToEnd(Action<bool, string> assert) {
            var cfg = new Setup {
                Hdr = true,
                Hardware = true,
                PatternSource = PatternSourceKind.Dlna,
                DlnaOsdSettleMs = 0,
                DlnaRelTimeMarginMs = 0,
                DlnaFallbackBufferMs = 400
            };
            var mockCtrl = new MockDlnaControl();
            var mockEnc = new MockChunkProvider();
            using (var cts = new CancellationTokenSource())
            using (var src = new DlnaPatternSource(cfg, "127.0.0.1", cts, mockCtrl, mockEnc, null, "127.0.0.1", 0)) {
                src.Open(cts.Token);
                assert(mockCtrl.DiscoverCount == 1 && mockCtrl.SetUriCount == 1 && mockCtrl.PlayCount == 1,
                    "DLNA Open esegue Discover + SetAVTransportURI + Play");

                // Simulate a live streaming client attached so CheckTransportHealth sees ActiveStreamingClients == 1
                using (var streamCli = new TcpClient("127.0.0.1", src.BoundPort)) {
                    streamCli.ReceiveTimeout = 2000;
                    byte[] req = Encoding.ASCII.GetBytes("GET /live.ts HTTP/1.1\r\nHost: 127.0.0.1\r\ntransferMode.dlna.org: Streaming\r\n\r\n");
                    streamCli.GetStream().Write(req, 0, req.Length);
                    byte[] drain = new byte[4096];
                    streamCli.GetStream().Read(drain, 0, drain.Length);
                    Thread.Sleep(80);

                    assert(src.CheckTransportHealth() == "", "DLNA CheckTransportHealth OK su stream PLAYING");

                    var p = Patterns.Gray(cfg, 100);
                    double seqBefore = src.Splicer.CurrentSeq;
                    src.PaintPatch(p, cts.Token);
                    assert(mockCtrl.RelTime >= seqBefore * 0.5 && mockCtrl.RelTime > 0.0,
                        "DLNA PaintPatch sincronizza via RelTime (rel=" + mockCtrl.RelTime.ToString("F2") + " >= " + (seqBefore * 0.5).ToString("F2") + ")");

                    int stopsBefore = mockCtrl.StopCount;
                    src.EnterTvIoStandby();
                    assert(mockCtrl.StopCount == stopsBefore && src.CheckTransportHealth() == "",
                        "DLNA EnterTvIoStandby mantiene stream vivo senza Stop");

                    mockCtrl.RelTime = 0;
                    src.CoolDown(cfg, 30, cts.Token);
                    assert(mockEnc.Calls >= 3, "DLNA CoolDown inietta nero e attende holdMs");

                    mockCtrl.Status = "ERROR_OCCURRED";
                    assert(!string.IsNullOrEmpty(src.CheckTransportHealth()), "DLNA rileva ERROR_OCCURRED");
                    mockCtrl.Status = "OK";
                    mockCtrl.State = "STOPPED";
                    assert(!string.IsNullOrEmpty(src.CheckTransportHealth()), "DLNA rileva STOPPED");
                }
                src.Finish();
                assert(mockCtrl.StopCount == 1, "DLNA Finish invia AVTransport.Stop");
            }
        }

        static void TestConstantAplSignal(Action<bool, string> assert) {
            var cfg = new Setup {
                Hdr = true,
                Constant = true,
                BackgroundMode = PatternBackgroundMode.ConstantAplSignal,
                Area = 10,
                Apl = 15
            };
            double prevBg = double.MaxValue;
            bool monoOk = true;
            foreach (double nits in new[] { 0.0, 1.0, 10.0, 100.0, 203.0, 1000.0, 4000.0, 10000.0 }) {
                var p = Patterns.Gray(cfg, nits);
                if (p.Back > prevBg + 1e-6) monoOk = false;
                prevBg = p.Back;
            }
            assert(monoOk, "ConstantAplSignal HDR10 realizzabile su 0..10000 nit con sfondo monotono decrescente");

            var bad = new Setup {
                Hdr = true,
                Constant = true,
                BackgroundMode = PatternBackgroundMode.ConstantAplSignal,
                Area = 18,
                Apl = 10
            };
            bool threw = false;
            try { Patterns.Gray(bad, 10000.0); }
            catch (ArgumentException) { threw = true; }
            assert(threw, "ConstantAplSignal Area=18 APL=10 solleva ArgumentException");

            var borderCfg = new Setup {
                Hdr = true,
                BackgroundMode = PatternBackgroundMode.FixedSurround,
                Background = 10.0,
                WindowBorderGuard = true
            };
            var bp = Patterns.Gray(borderCfg, 100.0);
            assert(bp.BorderGuard && bp.Back > borderCfg.Code(0), "FixedSurround + WindowBorderGuard attivi");
        }

        static void TestAcquisitionKeyDlna(Action<bool, string> assert) {
            var sdrDx = new Setup { Hdr = false };
            var sdrDlna = sdrDx.Clone();
            sdrDlna.PatternSource = PatternSourceKind.Dlna;
            assert(!sdrDx.AcquisitionKey().EndsWith("|DLNA") && sdrDlna.AcquisitionKey().EndsWith("|DLNA"),
                "AcquisitionKey DX11 invariata e DLNA distinta");
        }
    }
}
