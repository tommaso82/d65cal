// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: GPL-3.0-or-later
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
                    string reason = cfg.Hdr
                        ? "Attivare HDR in Windows (almeno 10 bpc) sullo schermo selezionato."
                        : "Disattivare HDR in Windows sullo schermo selezionato per misure SDR.";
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
                var meta = Metadata.Make(patch.Master, patch.CLL, cfg.Fall);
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

        public void Dispose() {
            Release(ref swap4);
            Release(ref chain);
            Release(ref ctx);
            Release(ref device);
        }
    }

    public sealed class PatternWindow : Form {
        const int WM_DPICHANGED = 0x02E0;
        readonly Setup c;
        readonly Screen targetScreen;
        readonly CancellationTokenSource stop;
        readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();
        Dx dx;
        bool finished;
        bool cursorHidden;

        public bool Expired { get; private set; }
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
            FormClosing += (s, e) => { if (!finished) { e.Cancel = true; Abort(); } };
            watchdog.Tick += (s, e) => { Expired = true; Abort(); };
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

        public void PaintPatch(Patch p) {
            stop.Token.ThrowIfCancellationRequested();
            watchdog.Stop();
            dx.Draw(p);
            watchdog.Interval = p.Hot(c) ? 8000 : 120000;
            watchdog.Start();
        }

        public void Abort() {
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
            watchdog.Stop();
            Hide();
        }

        public void Finish() {
            finished = true;
            watchdog.Dispose();
            if (dx != null) { dx.Dispose(); dx = null; }
            if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
            if (!IsDisposed) { Close(); Dispose(); }
        }
    }
}
