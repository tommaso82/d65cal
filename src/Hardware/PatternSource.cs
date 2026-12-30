// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.Threading;
using System.Windows.Forms;

namespace D65Cal {
    public interface IPatternSource : IDisposable {
        PatternSourceKind Kind { get; }
        string BackendName { get; }
        string Info { get; }
        bool Expired { get; }
        bool RequiresUiThread { get; }
        Action OnExpired { get; set; }

        void Open(CancellationToken ct);
        void WaitInitialSettle(CancellationToken ct);
        void PaintPatch(Patch p, CancellationToken ct);
        void PaintChroma444Test();
        void PaintClippingTest();
        void RearmAfterRead();
        void EnterTvIoStandby();
        void CoolDown(Setup cfg, int holdMs, CancellationToken ct);
        void SuspendForDialog();
        void ResumeAfterDialog();
        void Abort();
        void Finish();
        string CheckTransportHealth();
    }

    public sealed class Dx11PatternSource : IPatternSource {
        readonly Setup cfg;
        readonly PatternWindow win;
        bool disposed;

        public Dx11PatternSource(Setup cfg, Screen screen, CancellationTokenSource cts) {
            if (cfg == null) throw new ArgumentNullException("cfg");
            if (screen == null) throw new ArgumentNullException("screen");
            if (cts == null) throw new ArgumentNullException("cts");
            this.cfg = cfg;
            this.win = new PatternWindow(cfg, screen, cts);
        }

        public PatternSourceKind Kind { get { return PatternSourceKind.Dx11; } }
        public string BackendName { get { return "DXGI"; } }
        public string Info { get { return win.Info; } }
        public bool Expired { get { return win.Expired; } }
        public bool RequiresUiThread { get { return true; } }

        public Action OnExpired {
            get { return win.OnExpired; }
            set { win.OnExpired = value; }
        }

        public void Open(CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            win.Open();
            if (cfg.Hdr) {
                var black = cfg.Clone();
                black.Constant = false;
                black.BackgroundMode = PatternBackgroundMode.Black;
                black.Area = 100;
                black.Background = 0;
                win.PaintPatch(new Patch(black, "Pausa iniziale", V.Grey(black.Code(0))));
            }
        }

        public void WaitInitialSettle(CancellationToken ct) {
            if (cfg.Hdr && ct.WaitHandle.WaitOne(ExposureBudget.BlackDwellMs + 100)) {
                ct.ThrowIfCancellationRequested();
            }
        }

        public void PaintPatch(Patch p, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            win.PaintPatch(p);
        }

        public void PaintChroma444Test() { win.PaintChroma444Test(); }
        public void PaintClippingTest() { win.PaintClippingTest(); }
        public void RearmAfterRead() { win.RearmAfterRead(); }
        public void EnterTvIoStandby() { win.EnterTvIoStandby(); }

        public void CoolDown(Setup c, int holdMs, CancellationToken ct) {
            var black = c.Clone();
            black.Constant = false;
            black.BackgroundMode = PatternBackgroundMode.Black;
            black.Area = 100;
            black.Background = 0;
            win.PaintPatch(new Patch(black, "Pausa", V.Grey(c.Code(0))));
            if (holdMs > 0 && ct.WaitHandle.WaitOne(holdMs)) {
                ct.ThrowIfCancellationRequested();
            }
        }

        public void SuspendForDialog() { win.SuspendForDialog(); }
        public void ResumeAfterDialog() { win.ResumeAfterDialog(); }
        public void Abort() { win.Abort(); }

        public void Finish() {
            if (disposed) return;
            disposed = true;
            win.Finish();
        }

        public string CheckTransportHealth() {
            return win.Expired ? "Watchdog DXGI scaduto." : "";
        }

        public void Dispose() { Finish(); }
    }
}
