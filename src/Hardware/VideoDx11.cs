// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Ptr = System.IntPtr;

namespace D65Cal {
    // Native x64 ABI for DXGI 1.5 / 1.6 and D3D11.
    [StructLayout(LayoutKind.Sequential)]
    public struct Metadata {
        public ushort Rx, Ry, Gx, Gy, Bx, By, Wx, Wy;
        public uint Maximum, Minimum;
        public ushort CLL, FALL;

        public static Metadata Make(int peak, int cll, int fall) {
            if (peak < 1 || peak > 10000 || cll < 1 || cll > 10000 || fall < 1 || fall > cll) {
                throw new ArgumentException("Metadati HDR non validi");
            }
            // BT.2020 primaries + D65 in 0.00002 units; Maximum in whole nits; Minimum in 0.0001 nit (50 = 0.005 nit)
            return new Metadata {
                Rx = 35400, Ry = 14600,
                Gx = 8500, Gy = 39850,
                Bx = 6550, By = 2300,
                Wx = 15635, Wy = 16450,
                Maximum = (uint)peak,
                Minimum = 50,
                CLL = (ushort)cll,
                FALL = (ushort)fall
            };
        }
    }

    public class DisplayInfo {
        public string DeviceName;
        public string Label;
        public int Width;
        public int Height;
        public int X;
        public int Y;
        public bool Primary;

        public static List<DisplayInfo> Enumerate() {
            var list = new List<DisplayInfo>();
            int idx = 0;
            foreach (var s in Screen.AllScreens) {
                idx++;
                string shortName = s.DeviceName.Replace(@"\\.\DISPLAY", "Display ");
                list.Add(new DisplayInfo {
                    DeviceName = s.DeviceName,
                    Label = shortName + " · " + s.Bounds.Width + "×" + s.Bounds.Height + (s.Primary ? " (Principale)" : " (Esterno/TV)"),
                    Width = s.Bounds.Width,
                    Height = s.Bounds.Height,
                    X = s.Bounds.X,
                    Y = s.Bounds.Y,
                    Primary = s.Primary
                });
            }
            return list;
        }

        public static Screen FindScreen(string deviceName) {
            var screens = Screen.AllScreens;
            if (!string.IsNullOrEmpty(deviceName)) {
                foreach (var s in screens) {
                    if (string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) return s;
                }
            }
            foreach (var s in screens) {
                if (!s.Primary) return s;
            }
            return Screen.PrimaryScreen;
        }
    }

    public sealed class Dx : IDisposable {
        // Named DXGI / D3D11 constants (Windows x64 SDK)
        const int DXGI_FORMAT_R10G10B10A2_UNORM = 24;
        const int DXGI_FORMAT_R8G8B8A8_UNORM = 28;
        const int DXGI_USAGE_RENDER_TARGET_OUTPUT = 32;
        const int DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;
        const int D3D_DRIVER_TYPE_HARDWARE = 1;
        const uint D3D11_SDK_VERSION = 7;

        const int DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 = 0;
        const int DXGI_COLOR_SPACE_RGB_STUDIO_G22_NONE_P709 = 2;
        const int DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 = 12;
        const int DXGI_COLOR_SPACE_RGB_STUDIO_G2084_NONE_P2020 = 14;
        const int DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT = 1;
        const int DXGI_HDR_METADATA_TYPE_HDR10 = 1;

        // Vtable slot indices (IUnknown + inherited interfaces)
        const int SLOT_SWAPCHAIN_PRESENT = 8;
        const int SLOT_SWAPCHAIN_GETBUFFER = 9;
        const int SLOT_SWAPCHAIN_GETCONTAININGOUTPUT = 15;
        const int SLOT_SWAPCHAIN3_CHECKCOLORSPACESUPPORT = 37;
        const int SLOT_SWAPCHAIN3_SETCOLORSPACE1 = 38;
        const int SLOT_SWAPCHAIN4_SETHDRMETADATA = 40;
        const int SLOT_OUTPUT6_GETDESC1 = 27;
        const int SLOT_CONTEXT_UPDATESUBRESOURCE = 48;

        const string IID_IDXGISwapChain4 = "3D585D5A-BD4A-489E-B1F4-3DBCB6452FFB";
        const string IID_IDXGIOutput6 = "068346E8-AAEC-4B84-ADD7-137F513F77A1";
        const string IID_ID3D11Texture2D = "6f15aaf2-d208-4e89-9ab4-489535d34f9c";

        [StructLayout(LayoutKind.Sequential)]
        struct SwapChainDesc {
            public int Width, Height, HzNum, HzDen, Format, Scan, Scaling, Count, Quality, Usage, Buffers;
            public Ptr Window;
            public int Windowed, Effect, Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutputDesc1 {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Name;
            public int X, Y, Right, Bottom, Attached, Rotation;
            public Ptr Monitor;
            public int Bits, Space;
            public float Rx, Ry, Gx, Gy, Bx, By, Wx, Wy, Min, Max, Full;
        }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDeviceAndSwapChain(
            Ptr adapter, int driver, Ptr module, int flags, Ptr levels, int count, uint sdk,
            ref SwapChainDesc desc, out Ptr chain, out Ptr device, out int feature, out Ptr context);

        delegate int GetOutputDel(Ptr self, out Ptr output);
        delegate int GetDesc1Del(Ptr self, out OutputDesc1 output);
        delegate int GetBufferDel(Ptr self, uint index, ref Guid iid, out Ptr texture);
        delegate int CheckSpaceDel(Ptr self, int space, out int flags);
        delegate int SetSpaceDel(Ptr self, int space);
        delegate int SetMetaDel(Ptr self, int type, int size, ref Metadata data);
        delegate int PresentDel(Ptr self, int sync, int flags);
        delegate void UpdateSubresourceDel(Ptr ctx, Ptr texture, uint sub, Ptr box, Ptr data, uint pitch, uint depth);

        static T Method<T>(Ptr obj, int index) where T : class {
            Ptr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * Ptr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(f, typeof(T));
        }

        static void Check(int hr) {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        static Ptr QueryInterface(Ptr obj, string iid) {
            Guid id = new Guid(iid);
            Ptr target;
            Check(Marshal.QueryInterface(obj, ref id, out target));
            return target;
        }

        static void Release(ref Ptr p) {
            if (p != Ptr.Zero) Marshal.Release(p);
            p = Ptr.Zero;
        }

        Ptr chain, device, ctx, swap4;
        int w, h;
        uint[] pixels;
        uint[] rowBg;
        uint[] rowPatch;
        Setup cfg;
        public string Info;

        public Dx(Setup c, Form form) {
            cfg = c;
            w = form.ClientSize.Width;
            h = form.ClientSize.Height;
            var d = new SwapChainDesc {
                Width = w,
                Height = h,
                Format = c.Hdr ? DXGI_FORMAT_R10G10B10A2_UNORM : DXGI_FORMAT_R8G8B8A8_UNORM,
                Count = 1,
                Usage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                Buffers = 2,
                Window = form.Handle,
                Windowed = 1,
                Effect = DXGI_SWAP_EFFECT_FLIP_DISCARD
            };
            int feature;
            try {
                Check(D3D11CreateDeviceAndSwapChain(
                    Ptr.Zero, D3D_DRIVER_TYPE_HARDWARE, Ptr.Zero, 0, Ptr.Zero, 0, D3D11_SDK_VERSION,
                    ref d, out chain, out device, out feature, out ctx));
                swap4 = QueryInterface(chain, IID_IDXGISwapChain4);
                ValidateOutput();

                // When LimitedPassthrough is active, keep swapchain in Full so DWM does not reject Studio or rescale codes.
                bool useStudioSpace = c.Limited && !c.LimitedPassthrough;
                int space = c.Hdr
                    ? (useStudioSpace ? DXGI_COLOR_SPACE_RGB_STUDIO_G2084_NONE_P2020 : DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020)
                    : (useStudioSpace ? DXGI_COLOR_SPACE_RGB_STUDIO_G22_NONE_P709 : DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);

                int flags;
                Check(Method<CheckSpaceDel>(swap4, SLOT_SWAPCHAIN3_CHECKCOLORSPACESUPPORT)(swap4, space, out flags));
                if ((flags & DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT) == 0) {
                    throw new InvalidOperationException("Spazio colore DXGI " + space + " non presentabile su questa uscita.");
                }
                Check(Method<SetSpaceDel>(swap4, SLOT_SWAPCHAIN3_SETCOLORSPACE1)(swap4, space));
                pixels = new uint[checked(w * h)];
                rowBg = new uint[w];
                rowPatch = new uint[w];
            } catch {
                Dispose();
                throw;
            }
        }

        void ValidateOutput() {
            Ptr output = Ptr.Zero;
            Ptr six = Ptr.Zero;
            try {
                Check(Method<GetOutputDel>(chain, SLOT_SWAPCHAIN_GETCONTAININGOUTPUT)(chain, out output));
                six = QueryInterface(output, IID_IDXGIOutput6);
                OutputDesc1 d;
                Check(Method<GetDesc1Del>(six, SLOT_OUTPUT6_GETDESC1)(six, out d));
                Info = string.Format("{0} · {1}×{2} · {3} bpc · DXGI {4} · picco EDID {5:F0} nit",
                    d.Name, w, h, d.Bits, d.Space, d.Max);

                bool outputMatches =
                    (string.IsNullOrEmpty(cfg.Panel) || string.Equals(d.Name, cfg.Panel, StringComparison.OrdinalIgnoreCase)) &&
                    d.Attached != 0 &&
                    (d.Right - d.X) == w &&
                    (d.Bottom - d.Y) == h &&
                    (cfg.Hdr
                        ? (d.Space == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 && d.Bits >= 10)
                        : (d.Space == DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 || d.Space == DXGI_COLOR_SPACE_RGB_STUDIO_G22_NONE_P709));

                if (!outputMatches) {
                    string reason;
                    if (cfg.Hdr && d.Space == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 && d.Bits < 10) {
                        reason = "HDR Windows è attivo (DXGI 12), ma l'uscita HDMI è a " + d.Bits +
                            " bpc con dithering (banda HDMI 2.0 satura a 4K 60 Hz 4:4:4). Impostare 30/24 Hz (RGB 10 bpc) oppure YCbCr 4:2:2 10 bpc.";
                    } else if (cfg.Hdr) {
                        reason = "Attivare HDR in Windows (almeno 10 bpc) sullo schermo selezionato (verificare 'Segnale di ingresso Plus' / HDMI UHD Color sul TV).";
                    } else {
                        reason = "Disattiva HDR in Windows sullo schermo selezionato per misure SDR.";
                    }
                    throw new InvalidOperationException(Info + " · uscita incompatibile con la sessione. " + reason);
                }
            } finally {
                Release(ref six);
                Release(ref output);
            }
        }

        public static uint Pack(V v, bool hdr) {
            return hdr
                ? 0xc0000000U | (uint)v.X | ((uint)v.Y << 10) | ((uint)v.Z << 20)
                : 0xff000000U | (uint)v.X | ((uint)v.Y << 8) | ((uint)v.Z << 16);
        }

        public void Draw(Patch patch) {
            ValidateOutput();
            if (cfg.Hdr) {
                var meta = Metadata.Make(patch.Master, patch.CLL, patch.Fall);
                Check(Method<SetMetaDel>(swap4, SLOT_SWAPCHAIN4_SETHDRMETADATA)(
                    swap4, DXGI_HDR_METADATA_TYPE_HDR10, Marshal.SizeOf(typeof(Metadata)), ref meta));
            }
            uint fg = Pack(patch.Codes, cfg.Hdr);
            uint bg = Pack(V.Grey(patch.Back), cfg.Hdr);
            double scale = Math.Sqrt(patch.Area / 100.0);
            int dx = (int)Math.Round(w * (1.0 - scale) * 0.5);
            int dy = (int)Math.Round(h * (1.0 - scale) * 0.5);

            // Fast row-based fill (much faster than per-pixel branching at 4K)
            for (int x = 0; x < w; x++) {
                rowBg[x] = bg;
                rowPatch[x] = (x >= dx && x < w - dx) ? fg : bg;
            }
            int rowBytes = w * sizeof(uint);
            for (int y = 0; y < h; y++) {
                uint[] src = (y >= dy && y < h - dy) ? rowPatch : rowBg;
                Buffer.BlockCopy(src, 0, pixels, y * rowBytes, rowBytes);
            }

            PresentPixels();
        }

        void PresentPixels() {
            Ptr tex = Ptr.Zero;
            Guid id = new Guid(IID_ID3D11Texture2D);
            Check(Method<GetBufferDel>(chain, SLOT_SWAPCHAIN_GETBUFFER)(chain, 0, ref id, out tex));
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try {
                Method<UpdateSubresourceDel>(ctx, SLOT_CONTEXT_UPDATESUBRESOURCE)(
                    ctx, tex, 0, Ptr.Zero, pin.AddrOfPinnedObject(), (uint)(4 * w), 0);
            } finally {
                pin.Free();
                Release(ref tex);
            }
            int result = Method<PresentDel>(chain, SLOT_SWAPCHAIN_PRESENT)(chain, 1, 0);
            Check(result);
            if (result != 0) throw new InvalidOperationException("Pattern non visibile · DXGI " + result);
        }

        // Minimal 5x7 1-pixel bitmap font (zero ClearType/smoothing — exact physical pixels for 4:4:4 & 1:1 tests!)
        static readonly Dictionary<char, byte[]> Font5x7 = new Dictionary<char, byte[]> {
            { '0', new byte[] { 0x0E,0x11,0x13,0x15,0x19,0x11,0x0E } },
            { '1', new byte[] { 0x04,0x0C,0x04,0x04,0x04,0x04,0x0E } },
            { '2', new byte[] { 0x0E,0x11,0x01,0x06,0x08,0x10,0x1F } },
            { '3', new byte[] { 0x1E,0x01,0x01,0x0E,0x01,0x01,0x1E } },
            { '4', new byte[] { 0x02,0x06,0x0A,0x12,0x1F,0x02,0x02 } },
            { '5', new byte[] { 0x1F,0x10,0x1E,0x01,0x01,0x11,0x0E } },
            { '6', new byte[] { 0x0E,0x10,0x1E,0x11,0x11,0x11,0x0E } },
            { '7', new byte[] { 0x1F,0x01,0x02,0x04,0x08,0x08,0x08 } },
            { '8', new byte[] { 0x0E,0x11,0x11,0x0E,0x11,0x11,0x0E } },
            { '9', new byte[] { 0x0E,0x11,0x11,0x0F,0x01,0x02,0x0C } },
            { 'A', new byte[] { 0x0E,0x11,0x11,0x1F,0x11,0x11,0x11 } },
            { 'B', new byte[] { 0x1E,0x11,0x11,0x1E,0x11,0x11,0x1E } },
            { 'C', new byte[] { 0x0E,0x11,0x10,0x10,0x10,0x11,0x0E } },
            { 'D', new byte[] { 0x1C,0x12,0x11,0x11,0x11,0x12,0x1C } },
            { 'E', new byte[] { 0x1F,0x10,0x10,0x1E,0x10,0x10,0x1F } },
            { 'F', new byte[] { 0x1F,0x10,0x10,0x1E,0x10,0x10,0x10 } },
            { 'G', new byte[] { 0x0E,0x11,0x10,0x17,0x11,0x11,0x0F } },
            { 'H', new byte[] { 0x11,0x11,0x11,0x1F,0x11,0x11,0x11 } },
            { 'I', new byte[] { 0x0E,0x04,0x04,0x04,0x04,0x04,0x0E } },
            { 'K', new byte[] { 0x11,0x12,0x14,0x18,0x14,0x12,0x11 } },
            { 'L', new byte[] { 0x10,0x10,0x10,0x10,0x10,0x10,0x1F } },
            { 'M', new byte[] { 0x11,0x1B,0x15,0x15,0x11,0x11,0x11 } },
            { 'N', new byte[] { 0x11,0x19,0x15,0x13,0x11,0x11,0x11 } },
            { 'O', new byte[] { 0x0E,0x11,0x11,0x11,0x11,0x11,0x0E } },
            { 'P', new byte[] { 0x1E,0x11,0x11,0x1E,0x10,0x10,0x10 } },
            { 'R', new byte[] { 0x1E,0x11,0x11,0x1E,0x14,0x12,0x11 } },
            { 'S', new byte[] { 0x0F,0x10,0x10,0x0E,0x01,0x01,0x1E } },
            { 'T', new byte[] { 0x1F,0x04,0x04,0x04,0x04,0x04,0x04 } },
            { 'U', new byte[] { 0x11,0x11,0x11,0x11,0x11,0x11,0x0E } },
            { 'V', new byte[] { 0x11,0x11,0x11,0x11,0x11,0x0A,0x04 } },
            { 'W', new byte[] { 0x11,0x11,0x11,0x15,0x15,0x1B,0x11 } },
            { 'X', new byte[] { 0x11,0x11,0x0A,0x04,0x0A,0x11,0x11 } },
            { 'Y', new byte[] { 0x11,0x11,0x0A,0x04,0x04,0x04,0x04 } },
            { ':', new byte[] { 0x00,0x04,0x04,0x00,0x04,0x04,0x00 } },
            { '.', new byte[] { 0x00,0x00,0x00,0x00,0x00,0x0C,0x0C } },
            { '-', new byte[] { 0x00,0x00,0x00,0x1F,0x00,0x00,0x00 } },
            { '=', new byte[] { 0x00,0x00,0x1F,0x00,0x1F,0x00,0x00 } },
            { '/', new byte[] { 0x01,0x02,0x02,0x04,0x08,0x08,0x10 } },
            { '(', new byte[] { 0x02,0x04,0x08,0x08,0x08,0x04,0x02 } },
            { ')', new byte[] { 0x08,0x04,0x02,0x02,0x02,0x04,0x08 } },
            { ' ', new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00 } }
        };

        void FillRect(int x0, int y0, int rw, int rh, uint color) {
            int xs = Math.Max(0, x0), ys = Math.Max(0, y0);
            int xe = Math.Min(w, x0 + rw), ye = Math.Min(h, y0 + rh);
            for (int y = ys; y < ye; y++) {
                int off = y * w;
                for (int x = xs; x < xe; x++) pixels[off + x] = color;
            }
        }

        void DrawPixelText(string text, int x0, int y0, int scale, uint fg, uint bg) {
            if (string.IsNullOrEmpty(text)) return;
            int cx = x0;
            foreach (char ch in text.ToUpperInvariant()) {
                byte[] rows;
                if (!Font5x7.TryGetValue(ch, out rows)) rows = Font5x7[' '];
                for (int r = 0; r < 7; r++) {
                    byte bits = rows[r];
                    for (int c = 0; c < 5; c++) {
                        uint col = ((bits & (1 << (4 - c))) != 0) ? fg : bg;
                        if (scale == 1) {
                            int px = cx + c, py = y0 + r;
                            if (px >= 0 && px < w && py >= 0 && py < h) pixels[py * w + px] = col;
                        } else {
                            FillRect(cx + c * scale, y0 + r * scale, scale, scale, col);
                        }
                    }
                    // 1px column spacing
                    FillRect(cx + 5 * scale, y0 + r * scale, scale, scale, bg);
                }
                cx += 6 * scale;
            }
        }

        // Native DX11 bit-exact 1-pixel Chroma 4:4:4 & 1:1 Pixel Mapping test pattern
        public void DrawChroma444Test() {
            ValidateOutput();
            if (cfg.Hdr) {
                var meta = Metadata.Make(cfg.Master, cfg.CLL, cfg.Fall);
                Check(Method<SetMetaDel>(swap4, SLOT_SWAPCHAIN4_SETHDRMETADATA)(
                    swap4, DXGI_HDR_METADATA_TYPE_HDR10, Marshal.SizeOf(typeof(Metadata)), ref meta));
            }
            double lo = cfg.Code(0.0);
            double hi = cfg.Hdr ? cfg.Code(Science.PQ(100.0)) : cfg.Code(1.0);
            double mid = Math.Round(lo + (hi - lo) * 0.12);
            uint cBg = Pack(V.Grey(mid), cfg.Hdr);
            uint cBlk = Pack(V.Grey(lo), cfg.Hdr);
            uint cWht = Pack(V.Grey(hi), cfg.Hdr);
            uint cRed = Pack(new V(hi, lo, lo), cfg.Hdr);
            uint cGrn = Pack(new V(lo, hi, lo), cfg.Hdr);
            uint cBlu = Pack(new V(lo, lo, hi), cfg.Hdr);
            uint cMag = Pack(new V(hi, lo, hi), cfg.Hdr);
            uint cCyn = Pack(new V(lo, hi, hi), cfg.Hdr);

            FillRect(0, 0, w, h, cBg);
            int pad = Math.Max(20, w / 48);
            int topH = Math.Max(44, h / 16);
            int cw = (w - pad * 4) / 3;
            int ch = (h - topH - pad * 3) / 2;

            DrawPixelText("D65CAL · TEST CHROMA RGB 4:4:4 E PIXEL 1:1 · PREMI ESC O CLICK PER CHIUDERE", pad, pad / 2, Math.Max(2, w / 960), cWht, cBg);

            // Tile (0,0): 1px vertical Red/Blue stripes (detects 4:2:2 & 4:2:0)
            int tx0 = pad, ty0 = topH;
            for (int y = ty0; y < ty0 + ch; y++) {
                int off = y * w;
                for (int x = tx0; x < tx0 + cw; x++) pixels[off + x] = ((x & 1) == 0) ? cRed : cBlu;
            }
            DrawPixelText("1PX VERT R/B", tx0 + 10, ty0 + 10, 2, cWht, cBlk);

            // Tile (1,0): 1px horizontal Red/Blue stripes (isolates 4:2:0)
            int tx1 = pad * 2 + cw;
            for (int y = ty0; y < ty0 + ch; y++) {
                uint col = ((y & 1) == 0) ? cRed : cBlu;
                int off = y * w;
                for (int x = tx1; x < tx1 + cw; x++) pixels[off + x] = col;
            }
            DrawPixelText("1PX HORIZ R/B", tx1 + 10, ty0 + 10, 2, cWht, cBlk);

            // Tile (2,0): 1px vertical Magenta/Green stripes (extreme chroma test)
            int tx2 = pad * 3 + cw * 2;
            for (int y = ty0; y < ty0 + ch; y++) {
                int off = y * w;
                for (int x = tx2; x < tx2 + cw; x++) pixels[off + x] = ((x & 1) == 0) ? cMag : cGrn;
            }
            DrawPixelText("1PX MAG/GRN", tx2 + 10, ty0 + 10, 2, cWht, cBlk);

            // Tile (0,1): 1px Black/White Checkerboard (1:1 mapping & Sharpness=0)
            int ty1 = topH + ch + pad;
            for (int y = ty1; y < ty1 + ch; y++) {
                int off = y * w;
                for (int x = tx0; x < tx0 + cw; x++) pixels[off + x] = (((x ^ y) & 1) == 0) ? cWht : cBlk;
            }
            DrawPixelText("1PX CHECKER 1:1", tx0 + 10, ty1 + 10, 2, cWht, cBlk);

            // Tile (1,1): True 1px-stroke & 2px-stroke Red-on-Blue & Magenta-on-Green text
            FillRect(tx1, ty1, cw, ch / 2, cBlu);
            FillRect(tx1, ty1 + ch / 2, cw, ch - ch / 2, cGrn);
            DrawPixelText("RGB 4:4:4  1PX STROKES", tx1 + 16, ty1 + 24, 1, cRed, cBlu);
            DrawPixelText("RGB 4:4:4  2PX", tx1 + 16, ty1 + 52, 2, cRed, cBlu);
            DrawPixelText("RGB 4:4:4  3PX", tx1 + 16, ty1 + 92, 3, cRed, cBlu);
            DrawPixelText("CHROMA 4:4:4  1PX STROKES", tx1 + 16, ty1 + ch / 2 + 24, 1, cMag, cGrn);
            DrawPixelText("CHROMA 4:4:4  2PX", tx1 + 16, ty1 + ch / 2 + 52, 2, cMag, cGrn);
            DrawPixelText("CHROMA 4:4:4  3PX", tx1 + 16, ty1 + ch / 2 + 92, 3, cMag, cGrn);

            // Tile (2,1): Cyan-on-Red 1px text + 1px white/black lines
            FillRect(tx2, ty1, cw, ch / 2, cRed);
            DrawPixelText("4:4:4 CYAN ON RED 1PX", tx2 + 16, ty1 + 24, 1, cCyn, cRed);
            DrawPixelText("4:4:4 CYAN 2PX", tx2 + 16, ty1 + 52, 2, cCyn, cRed);
            DrawPixelText("4:4:4 CYAN 3PX", tx2 + 16, ty1 + 92, 3, cCyn, cRed);
            FillRect(tx2, ty1 + ch / 2, cw, ch - ch / 2, cBlk);
            DrawPixelText("NITIDEZZA = 0  SCALING OFF", tx2 + 16, ty1 + ch / 2 + 24, 2, cWht, cBlk);
            DrawPixelText("SE 1PX E NITIDO = 4:4:4 OK", tx2 + 16, ty1 + ch / 2 + 64, 2, cWht, cBlk);

            PresentPixels();
        }

        // Native DX11 bit-exact Near-Black (0..32) & Near-White (224..255) Full/Limited Clipping chart
        public void DrawClippingTest() {
            ValidateOutput();
            if (cfg.Hdr) {
                var meta = Metadata.Make(cfg.Master, cfg.CLL, cfg.Fall);
                Check(Method<SetMetaDel>(swap4, SLOT_SWAPCHAIN4_SETHDRMETADATA)(
                    swap4, DXGI_HDR_METADATA_TYPE_HDR10, Marshal.SizeOf(typeof(Metadata)), ref meta));
            }
            int mult = cfg.Hdr ? 4 : 1;
            int maxCode = cfg.Hdr ? 1023 : 255;
            uint cBlk = Pack(V.Grey(0), cfg.Hdr);
            uint cWht = Pack(V.Grey(cfg.Hdr ? cfg.Code(Science.PQ(120.0)) : 255), cfg.Hdr);
            uint cFullW = Pack(V.Grey(maxCode), cfg.Hdr);
            uint cMark = Pack(new V(cfg.Hdr ? cfg.Code(Science.PQ(80.0)) : 220, cfg.Hdr ? cfg.Code(Science.PQ(40.0)) : 180, 0), cfg.Hdr);
            uint cDim = Pack(V.Grey(cfg.Hdr ? cfg.Code(Science.PQ(10.0)) : 90), cfg.Hdr);

            int halfH = h / 2;
            // Top half: Near-Black (0..32 in 8-bit, 0..128 step 4 in 10-bit) on code 0 background
            FillRect(0, 0, w, halfH, cBlk);
            int padX = Math.Max(32, w / 24);
            int bars = 33;
            int barW = Math.Max(4, (w - padX * 2) / bars);
            int barY0 = halfH / 5;
            int barH = (halfH * 3) / 5;
            int lblScale = Math.Max(2, w / 960);

            DrawPixelText(cfg.Hdr ? "BLACK CLIP 10-BIT (0..128 · 64=LIMITED) · ESC" : "BLACK CLIP 8-BIT (0..32 · 16=LIMITED · 0=FULL) · ESC",
                padX, Math.Max(10, barY0 / 3), lblScale, cWht, cBlk);

            for (int i = 0; i < bars; i++) {
                int code = Math.Min(maxCode, i * mult);
                int bx = padX + i * barW;
                FillRect(bx, barY0, Math.Max(2, barW - 2), barH, Pack(V.Grey(code), cfg.Hdr));
                if (i == 0 || i == 1 || i == 4 || i == 8 || i == 12 || i == 16 || i == 17 || i == 20 || i == 24 || i == 32) {
                    uint mc = (i == 16 || i == 1) ? cMark : cDim;
                    FillRect(bx + barW / 2 - 1, barY0 + barH + 6, 2, 12, mc);
                    DrawPixelText(code.ToString(), bx, barY0 + barH + 24, Math.Max(1, lblScale - 1), mc, cBlk);
                }
            }

            // Bottom half: Near-White (224..255 in 8-bit, 896..1023 step 4 in 10-bit) on peak white background
            FillRect(0, halfH, w, h - halfH, cFullW);
            int wBarY0 = halfH + halfH / 5;
            DrawPixelText(cfg.Hdr ? "WHITE CLIP 10-BIT (896..1023 · 940=LIMITED) · ESC" : "WHITE CLIP 8-BIT (224..255 · 235=LIMITED · 255=FULL) · ESC",
                padX, halfH + Math.Max(10, barY0 / 3), lblScale, cBlk, cFullW);

            for (int i = 0; i < 32; i++) {
                int step8 = 224 + i;
                int code = cfg.Hdr ? Math.Min(1023, step8 * 4 + (step8 == 255 ? 3 : 0)) : step8;
                int bx = padX + i * barW;
                FillRect(bx, wBarY0, Math.Max(2, barW - 2), barH, Pack(V.Grey(code), cfg.Hdr));
                if (step8 == 224 || step8 == 230 || step8 == 234 || step8 == 235 || step8 == 236 || step8 == 240 || step8 == 248 || step8 == 254 || step8 == 255) {
                    uint mc = (step8 == 235 || step8 == 254) ? Pack(new V(cfg.Hdr ? 500 : 180, 0, 0), cfg.Hdr) : cBlk;
                    FillRect(bx + barW / 2 - 1, wBarY0 + barH + 6, 2, 12, mc);
                    DrawPixelText(code.ToString(), bx, wBarY0 + barH + 24, Math.Max(1, lblScale - 1), mc, cFullW);
                }
            }

            PresentPixels();
        }

        public void Dispose() {
            Release(ref swap4);
            Release(ref chain);
            Release(ref ctx);
            Release(ref device);
        }
    }

    // Monotonic time, in milliseconds. Neither a repaint nor a successful probe read
    // renews the HDR exposure limit. Require a real full-screen black dwell first.
    internal sealed class ExposureBudget {
        internal const int MaximumHotMs = 45000;
        internal const int BlackDwellMs = 1000;
        long hotSince = -1, blackSince = -1;
        internal long Due { get; private set; }

        internal int Arm(long now, bool hot, bool fullBlack, int timeout) {
            if (blackSince >= 0 && now - blackSince >= BlackDwellMs) hotSince = -1;
            if (!fullBlack) blackSince = -1;
            else if (blackSince < 0) blackSince = now;
            if (hot && hotSince < 0) hotSince = now;
            Due = now + timeout;
            if (!fullBlack && hotSince >= 0) Due = Math.Min(Due, hotSince + MaximumHotMs);
            return (int)Math.Max(0, Due - now);
        }

        internal void InterruptBlack() { blackSince = -1; }

        internal void EnterBlackStandby(long now) {
            hotSince = -1;
            blackSince = now;
            Due = 0;
        }

        internal static int TimeoutMs(Setup cfg, Patch p) {
            if (!p.Hot(cfg)) return Math.Max(120000, (Math.Max(30, cfg.PatchTimeoutSec) + 30) * 1000);
            // Allow 12 s per requested integration, plus the display delay and 4 s of overhead.
            long budget = Math.Max(0, cfg.Delay) + 4000L + 12000L * cfg.RepeatsFor(p.Target.Y);
            return (int)Math.Min(MaximumHotMs, budget);
        }
    }

    // Dedicated STA: the deadline and emergency window must not need the main message pump.
    internal sealed class ExposureGuard : IDisposable {
        readonly object gate = new object();
        readonly Func<long> now;
        readonly Action expire;
        long due;
        bool closed, fired;

        internal ExposureGuard(Func<long> clock, Action onExpired) {
            now = clock;
            expire = onExpired;
            var thread = new Thread(Watch) { IsBackground = true, Name = "D65Cal HDR" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal bool Schedule(long deadline) {
            lock (gate) {
                if (closed || fired) return false;
                long t = now();
                if (due == 0 || due > t) due = deadline;
                Monitor.Pulse(gate);
                return due == 0 || due > t;
            }
        }

        internal void Pause() {
            lock (gate) {
                if (closed || fired) return;
                due = 0;
                Monitor.Pulse(gate);
            }
        }

        void Watch() {
            lock (gate) {
                while (!closed) {
                    if (due == 0) Monitor.Wait(gate);
                    else {
                        long left = due - now();
                        if (left <= 0) { fired = true; break; }
                        Monitor.Wait(gate, (int)Math.Min(int.MaxValue, left));
                    }
                }
                if (closed) return;
            }
            expire();
        }

        public void Dispose() {
            lock (gate) { closed = true; Monitor.Pulse(gate); }
        }
    }

    sealed class EmergencyBlack : Form {
        protected override bool ShowWithoutActivation { get { return true; } }
        public EmergencyBlack(Rectangle bounds) {
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            TopMost = true;
            Bounds = bounds;
        }
    }

    public sealed class PatternWindow : Form {
        const int WM_DPICHANGED = 0x02E0;
        readonly Setup c;
        readonly Screen targetScreen;
        readonly CancellationTokenSource stop;
        readonly ExposureGuard watchdog;
        readonly Rectangle emergencyBounds;
        volatile bool hidden, expired;
        Dx dx;
        volatile bool finished;
        bool cursorHidden;
        bool suspendedForDialog;
        readonly ExposureBudget exposure = new ExposureBudget();
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Patch displayed;
        public Action OnExpired;

        public bool Expired { get { return expired; } }
        public string Info { get { return dx != null ? dx.Info : ""; } }

        public PatternWindow(Setup cfg, Screen panel, CancellationTokenSource cancel) {
            c = cfg;
            targetScreen = panel;
            stop = cancel;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = panel.Bounds;
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Abort(); };
            MouseDown += (s, e) => Abort();
            FormClosing += (s, e) => { if (!finished) { e.Cancel = true; Abort(); } };
            emergencyBounds = panel.Bounds;
            watchdog = new ExposureGuard(() => clock.ElapsedMilliseconds, Expire);
        }

        protected override void WndProc(ref Message m) {
            // Keep exact physical pixel bounds of targetScreen even across mixed-DPI monitors.
            if (m.Msg == WM_DPICHANGED) {
                Bounds = targetScreen.Bounds;
                m.Result = Ptr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        public void Open() {
            Bounds = targetScreen.Bounds;
            Show();
            Bounds = targetScreen.Bounds;
            Activate();
            Cursor.Hide();
            cursorHidden = true;
            dx = new Dx(c, this);
        }

        // Safely lowers TopMost fullscreen surface and restores cursor before showing any modal MessageBox on single-screen setups.
        public void SuspendForDialog() {
            if (finished || IsDisposed) return;
            exposure.InterruptBlack();
            TopMost = false;
            Hide();
            hidden = true;
            if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
            suspendedForDialog = true;
        }

        public void ResumeAfterDialog() {
            if (!suspendedForDialog || finished || IsDisposed) return;
            if (stop.IsCancellationRequested) return;
            CheckDeadline();
            hidden = false;
            suspendedForDialog = false;
            Bounds = targetScreen.Bounds;
            Show();
            TopMost = true;
            Bounds = targetScreen.Bounds;
            Activate();
            if (!cursorHidden) { Cursor.Hide(); cursorHidden = true; }
        }

        void Expire() {
            if (finished) return;
            expired = true;
            // Do not wait for Dispatcher, HTTP abort callbacks or a stalled DXGI Present.
            ThreadPool.QueueUserWorkItem(_ => {
                try { stop.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { }
            });
            try {
                BeginInvoke(new Action(() => {
                    if (!finished) { Abort(); if (OnExpired != null) OnExpired(); }
                }));
            } catch (InvalidOperationException) { }
            if (finished || hidden) return;
            try {
                using (var shield = new EmergencyBlack(emergencyBounds))
                using (var check = new System.Windows.Forms.Timer { Interval = 50 }) {
                    check.Tick += (s, e) => {
                        if (finished || hidden) shield.Close();
                        else shield.BringToFront();
                    };
                    check.Start();
                    if (!finished && !hidden) Application.Run(shield);
                }
            } catch (Exception ex) {
                System.Diagnostics.Trace.TraceError("Oscuramento HDR non disponibile: " + ex.GetType().Name);
            }
        }

        void CheckDeadline() {
            stop.Token.ThrowIfCancellationRequested();
            if (finished || expired || !watchdog.Schedule(exposure.Due)) {
                Abort();
                expired = true;
                if (OnExpired != null) OnExpired();
                throw new OperationCanceledException("Watchdog pattern scaduto.");
            }
        }

        public void RearmAfterRead() {
            CheckDeadline();
            if (displayed == null || suspendedForDialog) return;
            ArmPatch(displayed);
        }

        // Safely blanks screen to 100% black and pauses the pattern watchdog during long TV RPC I/O
        // (e.g. integral rollback & verification), re-arming automatically on the next PaintPatch().
        public void EnterTvIoStandby() {
            if (finished || expired || IsDisposed) return;
            try {
                if (dx != null) {
                    var black = c.Clone();
                    black.Constant = false;
                    black.Area = 100;
                    black.Background = 0;
                    dx.Draw(new Patch(black, "Standby TV I/O", V.Grey(black.Code(0))));
                }
            } catch { }
            displayed = null;
            exposure.EnterBlackStandby(clock.ElapsedMilliseconds);
            watchdog.Pause();
        }

        void ArmPatch(Patch p) {
            bool black = p.Area >= 100 && p.Codes.Max <= c.Code(0);
            exposure.Arm(clock.ElapsedMilliseconds, p.Hot(c), black, ExposureBudget.TimeoutMs(c, p));
            CheckDeadline();
        }

        public void PaintPatch(Patch p) {
            CheckDeadline();
            if (suspendedForDialog) ResumeAfterDialog();
            stop.Token.ThrowIfCancellationRequested();
            bool black = p.Area >= 100 && p.Codes.Max <= c.Code(0);
            if (!black) ArmPatch(p); // Also covers a blocked first Present.
            try {
                dx.Draw(p);
                displayed = p;
                if (black) ArmPatch(p); // Count black only after Present returned.
                CheckDeadline();
            } catch { Abort(); throw; }
        }

        public void PaintChroma444Test() {
            PaintTest(dx.DrawChroma444Test);
        }

        public void PaintClippingTest() {
            PaintTest(dx.DrawClippingTest);
        }

        void PaintTest(Action draw) {
            CheckDeadline();
            if (suspendedForDialog) ResumeAfterDialog();
            displayed = null;
            exposure.Arm(clock.ElapsedMilliseconds, c.Hdr, false, 300000);
            CheckDeadline();
            try { draw(); CheckDeadline(); } catch { Abort(); throw; }
        }

        public void Abort() {
            watchdog.Dispose();
            TopMost = false;
            Hide();
            hidden = true;
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
            if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
        }

        public void Finish() {
            if (!IsDisposed) Hide();
            hidden = finished = true;
            watchdog.Dispose();
            if (dx != null) { dx.Dispose(); dx = null; }
            if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
            if (!IsDisposed) { Close(); Dispose(); }
        }
    }
}
