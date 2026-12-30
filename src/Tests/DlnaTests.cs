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
            public int DiscoverCount, SetUriCount, PlayCount, StopCount, PlayFail701Remaining;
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
                if (PlayFail701Remaining > 0) {
                    PlayFail701Remaining--;
                    throw new IOException("SOAP Play HTTP 500 · UPnP 701 (Transition not available)");
                }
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
            TestRec709SdrYcbcr(assert);
            TestMpegTsSplicer(assert);
            TestMpegTsSplicerAdaptationOnlyAndRealFfmpeg(assert);
            TestDlnaEndToEndFfmpegMetrology(assert);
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

        static void TestRec709SdrYcbcr(Action<bool, string> assert) {
            // Grays must be identical between Rec.709 and BT.2020 (Cb=Cr=512)
            bool graySame = true;
            for (int k = 64; k <= 940; k += 17) {
                double s = (k - 64.0) / 876.0;
                ushort y7, cb7, cr7, y2, cb2, cr2;
                Bt2020Ycbcr.SignalToYcbcr10(V.Grey(s), false, out y7, out cb7, out cr7);
                Bt2020Ycbcr.SignalToYcbcr10(V.Grey(s), true, out y2, out cb2, out cr2);
                if (y7 != y2 || cb7 != 512 || cr7 != 512 || cb2 != 512 || cr2 != 512) { graySame = false; break; }
            }
            assert(graySame, "DLNA Rec.709 vs BT.2020 identici sui grigi (Cb=Cr=512)");

            // Exact Rec.709 10-bit limited values on 100% and 75% primaries/secondaries
            double maxRt = 0.0;
            bool differsFrom2020 = true;
            bool rangeOk = true;
            foreach (double amp in new[] { 1.0, 0.75 }) {
                for (int i = 0; i < Patterns.Axes.Length; i++) {
                    V ax = Patterns.Axes[i] * amp;
                    ushort y7, cb7, cr7, y2, cb2, cr2;
                    Bt2020Ycbcr.SignalToYcbcr10(ax, false, out y7, out cb7, out cr7);
                    Bt2020Ycbcr.SignalToYcbcr10(ax, true, out y2, out cb2, out cr2);
                    if (y7 < 64 || y7 > 940 || cb7 < 64 || cb7 > 960 || cr7 < 64 || cr7 > 960) rangeOk = false;
                    if (y7 == y2 && cb7 == cb2 && cr7 == cr2) differsFrom2020 = false;
                    V back = Bt2020Ycbcr.Ycbcr10ToSignal(y7, cb7, cr7, false);
                    double err = Math.Max(Math.Abs(back.X - ax.X), Math.Max(Math.Abs(back.Y - ax.Y), Math.Abs(back.Z - ax.Z)));
                    if (err > maxRt) maxRt = err;
                }
            }
            // Rec.709 pure Red (1,0,0): Y'=64+876*0.2126=250, Cb=512+896*(-0.2126/1.8556)=409, Cr=512+896*(0.7874/1.5748)=960
            ushort ry, rcb, rcr;
            Bt2020Ycbcr.SignalToYcbcr10(new V(1, 0, 0), false, out ry, out rcb, out rcr);
            assert(ry == 250 && rcb == 409 && rcr == 960,
                "DLNA Rec.709 Rosso 100% esatto (250,409,960), ottenuto (" + ry + "," + rcb + "," + rcr + ")");
            assert(rangeOk && differsFrom2020 && maxRt <= 0.002,
                "DLNA Rec.709 primari/secondari 75%/100% distinti da BT.2020 e round-trip (" + maxRt.ToString("F5") + ")");
        }

        static byte[] DecodeFirstFrameYuv420p10(string ffmpegPath, string tsPath) {
            int expectedBytes = 1920 * 1080 * 3;
            var psi = new System.Diagnostics.ProcessStartInfo {
                FileName = ffmpegPath,
                Arguments = "-hide_banner -loglevel error -i \"" + tsPath + "\" -frames:v 1 -f rawvideo -pix_fmt yuv420p10le pipe:1",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var proc = System.Diagnostics.Process.Start(psi)) {
                var ms = new MemoryStream();
                byte[] buf = new byte[65536];
                while (true) {
                    int n = proc.StandardOutput.BaseStream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                }
                string err = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                if (proc.ExitCode != 0 || ms.Length != expectedBytes)
                    throw new InvalidOperationException("Decode FFmpeg fallita rc=" + proc.ExitCode + " len=" + ms.Length + " err=" + err);
                return ms.ToArray();
            }
        }

        static void TestDlnaEndToEndFfmpegMetrology(Action<bool, string> assert) {
            string ff = FfmpegHevcChunkProvider.ResolveFfmpegPath(null);
            if (string.IsNullOrEmpty(ff)) return;

            string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-dlna-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                var prov = new FfmpegHevcChunkProvider(tmpDir);
                int w = 1920;
                int h = 1080;
                int yOff = ((h / 2) * w + (w / 2)) * 2;
                int cw = w / 2, ch = h / 2;
                int cbOff = w * h * 2 + ((ch / 2) * cw + (cw / 2)) * 2;
                int crOff = cbOff + cw * ch * 2;

                var cases = new List<Tuple<string, Setup, List<Patch>>>();

                foreach (bool lim in new[] { false, true }) {
                    string rl = lim ? "Lim" : "Full";
                    var sdr = new Setup { Standard = SignalStandard.Sdr, PatternSource = PatternSourceKind.Dlna, Limited = lim, Area = 10, White = 100.0, Black = 0.01, RelativeSdr = false };
                    var sdrPatches = new List<Patch> {
                        Patterns.Gray(sdr, 0.0), Patterns.Gray(sdr, 50.0), Patterns.Gray(sdr, 100.0),
                        Patterns.Colour75(sdr, 0, 1.0)
                    };
                    for (int ax = 0; ax < 6; ax++) sdrPatches.Add(Patterns.Colour(sdr, ax, 1.0, sdr.ColorReferenceLevel));
                    foreach (var bp in Patterns.Wb2BlindSeries(sdr)) if (!bp.Grey) sdrPatches.Add(bp);
                    cases.Add(Tuple.Create("SDR-" + rl, sdr, sdrPatches));

                    var hdr = new Setup { Standard = SignalStandard.Hdr10, PatternSource = PatternSourceKind.Dlna, Limited = lim, Area = 10, HdrDiffuseWhite = 203.0, Master = 1000, CLL = 1000, Fall = 400 };
                    var hdrPatches = new List<Patch> {
                        Patterns.Gray(hdr, 0.0), Patterns.Gray(hdr, 5.0), Patterns.Gray(hdr, 203.0), Patterns.Gray(hdr, 1000.0),
                        Patterns.Colour(hdr, 0, 0.56, 203.0, false) // explicit Red P3 56%
                    };
                    for (int ax = 0; ax < 6; ax++) hdrPatches.Add(Patterns.Colour(hdr, ax, 1.0, 203.0, true));
                    foreach (var bp in Patterns.Wb2BlindSeries(hdr)) if (!bp.Grey) hdrPatches.Add(bp);
                    cases.Add(Tuple.Create("HDR10-" + rl, hdr, hdrPatches));

                    var hlg = new Setup { Standard = SignalStandard.Hlg, PatternSource = PatternSourceKind.Dlna, Limited = lim, Area = 10, HlgNominalPeak = 1000.0, HlgMeasuredWhite = 1000.0, HlgMeasuredBlack = 0.044, DlnaHlgSignaling = HlgSignalingMode.VuiAribStdB67 };
                    var hlgPatches = new List<Patch> {
                        Patterns.GrayHlg(hlg, 5.0), Patterns.GrayHlg(hlg, 50.0), Patterns.GrayHlg(hlg, 75.0), Patterns.GrayHlg(hlg, 100.0)
                    };
                    for (int ax = 0; ax < 6; ax++) hlgPatches.Add(Patterns.Colour(hlg, ax, 1.0, 203.15, true));
                    foreach (var bp in Patterns.Wb2BlindSeries(hlg)) if (!bp.Grey) hlgPatches.Add(bp);
                    cases.Add(Tuple.Create("HLG-VUI-" + rl, hlg, hlgPatches));
                }

                var hlgDvb = new Setup { Standard = SignalStandard.Hlg, PatternSource = PatternSourceKind.Dlna, Limited = true, Area = 10, HlgNominalPeak = 1000.0, HlgMeasuredWhite = 1000.0, HlgMeasuredBlack = 0.044, DlnaHlgSignaling = HlgSignalingMode.DvbCompatAtcSei };
                var dvbPatches = new List<Patch> {
                    Patterns.GrayHlg(hlgDvb, 75.0),
                    Patterns.Colour(hlgDvb, 0, 1.0, 203.15, true)
                };
                foreach (var bp in Patterns.Wb2BlindSeries(hlgDvb)) if (!bp.Grey) { dvbPatches.Add(bp); break; }
                cases.Add(Tuple.Create("HLG-DVB-Lim", hlgDvb, dvbPatches));

                int maxLsb = 0;
                double maxDeSdr = 0.0, maxDeHdr = 0.0;
                int totalPatches = 0;
                string tsPath = Path.Combine(tmpDir, "e2e-splice.ts");
                foreach (var entry in cases) {
                    string label = entry.Item1;
                    Setup cfg = entry.Item2;
                    foreach (var patch in entry.Item3) {
                        totalPatches++;
                        ushort yExp, cbExp, crExp;
                        Bt2020Ycbcr.SignalToYcbcr10(patch.Codes.Map(cfg.Signal), cfg.IsHdr, out yExp, out cbExp, out crExp);
                        byte[] raw = prov.GetOrEncodeChunk(cfg, patch, CancellationToken.None);

                        var sp = new MpegTsSplicer();
                        sp.SetActiveChunk(raw);
                        var spliced = new MemoryStream();
                        for (int ci = 0; ci < 2; ci++) {
                            long seq;
                            byte[] part = sp.NextSplicedChunk(out seq);
                            spliced.Write(part, 0, part.Length);
                        }
                        byte[] spBytes = spliced.ToArray();
                        int syncErr, ccErr, ptsCnt;
                        VerifySplicedStream(spBytes, out syncErr, out ccErr, out ptsCnt);
                        if (syncErr != 0 || ccErr != 0)
                            throw new Exception("DLNA E2E splice err on " + label + " / " + patch.Name + ": sync=" + syncErr + " cc=" + ccErr);

                        File.WriteAllBytes(tsPath, spBytes);
                        byte[] frame = DecodeFirstFrameYuv420p10(ff, tsPath);
                        ushort yDec = BitConverter.ToUInt16(frame, yOff);
                        ushort cbDec = BitConverter.ToUInt16(frame, cbOff);
                        ushort crDec = BitConverter.ToUInt16(frame, crOff);

                        int lsb = Math.Max(Math.Abs(yDec - yExp), Math.Max(Math.Abs(cbDec - cbExp), Math.Abs(crDec - crExp)));
                        if (lsb > maxLsb) maxLsb = lsb;
                        if (lsb != 0) {
                            throw new Exception("DLNA E2E pixel mismatch on " + label + " / " + patch.Name +
                                ": exp=(" + yExp + "," + cbExp + "," + crExp + ") dec=(" + yDec + "," + cbDec + "," + crDec + ")");
                        }

                        V decXyz = cfg.RGB.Apply(cfg.DecodeRgb(Bt2020Ycbcr.Ycbcr10ToSignal(yDec, cbDec, crDec, cfg.IsHdr)));
                        if (cfg.IsHdr) {
                            double de = Science.ITP(decXyz, patch.Target);
                            if (de > maxDeHdr) maxDeHdr = de;
                        } else {
                            double de = cfg.Delta(decXyz, patch.Target);
                            if (de > maxDeSdr) maxDeSdr = de;
                        }
                    }
                }
                assert(maxLsb == 0 && maxDeSdr < 1e-4 && maxDeHdr < 1e-4,
                    "DLNA E2E FFmpeg encode→splice→decode→XYZ su " + totalPatches + " patch (0-LSB, ΔE00 max=" +
                    maxDeSdr.ToString("E2") + ", ΔE_ITP max=" + maxDeHdr.ToString("E2") + ")");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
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

        static void VerifySplicedStream(byte[] data, out int syncErrors, out int ccErrors, out int vPtsCount) {
            syncErrors = 0;
            ccErrors = 0;
            vPtsCount = 0;
            var lastCc = new Dictionary<int, int>();
            for (int off = 0; off < data.Length; off += 188) {
                if (data[off] != 0x47) { syncErrors++; continue; }
                int pid = ((data[off + 1] & 0x1F) << 8) | data[off + 2];
                bool pusi = (data[off + 1] & 0x40) != 0;
                int afc = (data[off + 3] >> 4) & 3;
                int cc = data[off + 3] & 0x0F;
                if (pid != 0x1FFF) {
                    int prev;
                    if ((afc & 1) != 0) {
                        if (lastCc.TryGetValue(pid, out prev) && cc != ((prev + 1) & 0x0F)) ccErrors++;
                        lastCc[pid] = cc;
                    } else if (afc == 2) {
                        if (lastCc.TryGetValue(pid, out prev) && cc != prev) ccErrors++;
                    }
                }
                int pos = off + 4;
                if ((afc & 2) != 0 && pos < off + 188) pos += 1 + data[pos];
                if (pusi && (afc & 1) != 0 && pos + 14 <= off + 188 &&
                    data[pos] == 0x00 && data[pos + 1] == 0x00 && data[pos + 2] == 0x01) {
                    int sid = data[pos + 3];
                    if (sid >= 0xE0 && sid <= 0xEF && ((data[pos + 7] >> 6) & 3) >= 2) vPtsCount++;
                }
            }
        }

        static void TestMpegTsSplicerAdaptationOnlyAndRealFfmpeg(Action<bool, string> assert) {
            // 1) Synthetic chunk with adaptation-only PCR packets (afc=2) carrying stale CC=0x0F
            byte[] chunk = new byte[5 * 188];
            chunk[0] = 0x47; chunk[1] = 0x40; chunk[2] = 0x00; chunk[3] = 0x10; // PAT payload
            chunk[188] = 0x47; chunk[189] = 0x41; chunk[190] = 0x00; chunk[191] = 0x10; // PID 0x100 payload #1
            chunk[2 * 188] = 0x47; chunk[2 * 188 + 1] = 0x01; chunk[2 * 188 + 2] = 0x00; chunk[2 * 188 + 3] = 0x2F; // PID 0x100 afc=2, stale CC=15
            chunk[2 * 188 + 4] = 7; chunk[2 * 188 + 5] = 0x10;
            chunk[3 * 188] = 0x47; chunk[3 * 188 + 1] = 0x01; chunk[3 * 188 + 2] = 0x00; chunk[3 * 188 + 3] = 0x10; // PID 0x100 payload #2
            chunk[4 * 188] = 0x47; chunk[4 * 188 + 1] = 0x01; chunk[4 * 188 + 2] = 0x00; chunk[4 * 188 + 3] = 0x2F; // PID 0x100 afc=2, stale CC=15
            chunk[4 * 188 + 4] = 7; chunk[4 * 188 + 5] = 0x10;

            var splicer = new MpegTsSplicer();
            splicer.SetActiveChunk(chunk);
            var ms = new MemoryStream();
            for (int i = 0; i < 40; i++) {
                long seq;
                byte[] outBuf = splicer.NextSplicedChunk(out seq);
                ms.Write(outBuf, 0, outBuf.Length);
            }
            int syncErr, ccErr, ptsCnt;
            VerifySplicedStream(ms.ToArray(), out syncErr, out ccErr, out ptsCnt);
            assert(syncErr == 0 && ccErr == 0,
                "DLNA MpegTsSplicer afc=2 (adaptation-only) mantiene 0 errori CC su 40 chunk (ccErr=" + ccErr + ")");

            // 2) Real ffmpeg HDR10 12-frame chunk splice verification (if ffmpeg is installed)
            string ff = FfmpegHevcChunkProvider.ResolveFfmpegPath(null);
            if (!string.IsNullOrEmpty(ff)) {
                string tmpDir = Path.Combine(Path.GetTempPath(), "d65cal-dlna-fftest-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                try {
                    var cfg = new Setup { Standard = SignalStandard.Hdr10, Area = 10, Master = 1000, CLL = 1000, Fall = 400 };
                    var prov = new FfmpegHevcChunkProvider(tmpDir);
                    byte[] raw = prov.GetOrEncodeChunk(cfg, Patterns.Gray(cfg, 203.0), CancellationToken.None);
                    var realSplicer = new MpegTsSplicer();
                    realSplicer.SetActiveChunk(raw);
                    var realMs = new MemoryStream();
                    for (int i = 0; i < 4; i++) {
                        long seq;
                        byte[] part = realSplicer.NextSplicedChunk(out seq);
                        realMs.Write(part, 0, part.Length);
                    }
                    VerifySplicedStream(realMs.ToArray(), out syncErr, out ccErr, out ptsCnt);
                    assert(syncErr == 0 && ccErr == 0 && ptsCnt == 48,
                        "DLNA MpegTsSplicer su chunk ffmpeg HDR10 reale: 0 errori sync/CC e 48 video PTS (sync=" + syncErr + ", cc=" + ccErr + ", pts=" + ptsCnt + ")");
                } finally {
                    try { Directory.Delete(tmpDir, true); } catch { }
                }
            }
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
            var mockCtrl = new MockDlnaControl { PlayFail701Remaining = 2 };
            var mockEnc = new MockChunkProvider();
            using (var cts = new CancellationTokenSource())
            using (var src = new DlnaPatternSource(cfg, "127.0.0.1", cts, mockCtrl, mockEnc, null, "127.0.0.1", 0)) {
                src.Open(cts.Token);
                assert(mockCtrl.DiscoverCount == 1 && mockCtrl.SetUriCount == 1 && mockCtrl.PlayCount == 3,
                    "DLNA Open esegue Discover + SetAVTransportURI + Play con retry UPnP 701 (plays=" + mockCtrl.PlayCount + ")");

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
