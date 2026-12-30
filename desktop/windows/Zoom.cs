using System;
using System.Drawing;
using System.Windows.Forms;

partial class Studio {
    Panel zoomViewport;
    Button zoomReadout;
    double zoomFactor = 1;
    bool panning;
    Point panStart, panOrigin;

    // PictureBox is not selectable. Route wheel events only over this canvas,
    // even on Windows machines that send the wheel to the focused slider.
    sealed class CanvasWheel : IMessageFilter {
        readonly Studio owner;
        public CanvasWheel(Studio owner) { this.owner = owner; }
        public bool PreFilterMessage(ref Message m) {
            if (m.Msg != 0x020A || Form.ActiveForm != owner || !owner.Enabled ||
                !owner.zoomViewport.Visible) return false;
            Point point = owner.zoomViewport.PointToClient(Control.MousePosition);
            if (!owner.zoomViewport.ClientRectangle.Contains(point)) return false;
            int delta = (short)(m.WParam.ToInt64() >> 16);
            owner.ZoomAt(point, Math.Pow(1.2, delta / 120.0));
            return true;
        }
    }

    void SetupZoom(Panel frame) {
        frame.SuspendLayout();
        var toolbar = new Panel { Dock = DockStyle.Bottom, Height = 46 };
        zoomViewport = new Panel { Dock = DockStyle.Fill };
        frame.Controls.Remove(view);
        frame.Controls.Add(toolbar);
        frame.Controls.Add(zoomViewport);
        zoomViewport.BringToFront();
        view.Dock = DockStyle.None;
        view.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        zoomViewport.Controls.Add(view);
        Btn(toolbar, "−", 0, 5, 42, () => ZoomAt(CanvasCenter(), 1 / 1.2));
        zoomReadout = Btn(toolbar, "适应 100%", 48, 5, 115, ResetZoom);
        Btn(toolbar, "+", 169, 5, 42, () => ZoomAt(CanvasCenter(), 1.2));
        Txt(toolbar, "滚轮缩放 · 拖动平移 · 双击复位", 222, 5, 225, 38);
        zoomViewport.Resize += (s,e) => ResetZoom();
        view.MouseDown += (s,e) => {
            if (e.Button != MouseButtons.Left || selecting || busy || zoomFactor <= 1) return;
            panning = true;
            panStart = Control.MousePosition;
            panOrigin = view.Location;
            view.Capture = true;
            view.Cursor = Cursors.SizeAll;
        };
        view.MouseMove += (s,e) => {
            if (!panning || selecting) return;
            Point now = Control.MousePosition;
            PlaceCanvas(panOrigin.X + now.X - panStart.X, panOrigin.Y + now.Y - panStart.Y);
        };
        view.MouseUp += (s,e) => StopPan();
        view.MouseCaptureChanged += (s,e) => { if (!view.Capture) StopPan(); };
        view.MouseDoubleClick += (s,e) => {
            if (e.Button == MouseButtons.Left && !selecting) ResetZoom();
        };
        zoomViewport.DoubleClick += (s,e) => { if (!selecting) ResetZoom(); };
        var wheel = new CanvasWheel(this);
        Application.AddMessageFilter(wheel);
        Disposed += (s,e) => Application.RemoveMessageFilter(wheel);
        frame.ResumeLayout(true);
        ResetZoom();
    }

    void StopPan() {
        if (!panning) return;
        panning = false;
        view.Capture = false;
        view.Cursor = selecting ? Cursors.Cross : Cursors.Default;
    }
    Point CanvasCenter() {
        return new Point(zoomViewport.ClientSize.Width / 2, zoomViewport.ClientSize.Height / 2);
    }
    void ResetZoom() {
        if (zoomViewport == null || zoomViewport.IsDisposed || zoomReadout == null) return;
        StopPan();
        zoomFactor = 1;
        PlaceCanvas(0, 0);
    }
    void ZoomAt(Point pivot, double factor) {
        if (busy || selecting || panning || preview == null) return;
        double next = Math.Max(.5, Math.Min(8, zoomFactor * factor));
        double ratio = next / zoomFactor;
        zoomFactor = next;
        PlaceCanvas((int)Math.Round(pivot.X - (pivot.X - view.Left) * ratio),
                    (int)Math.Round(pivot.Y - (pivot.Y - view.Top) * ratio));
    }
    static int ClampPan(int pos, int viewport, int size) {
        return size <= viewport ? (viewport - size) / 2 : Math.Max(viewport-size, Math.Min(0,pos));
    }
    void PlaceCanvas(int x, int y) {
        Size frame = zoomViewport.ClientSize;
        int w = Math.Max(1, (int)Math.Round(frame.Width * zoomFactor));
        int h = Math.Max(1, (int)Math.Round(frame.Height * zoomFactor));
        // Resize the actual Zoom-mode PictureBox. DisplayRect() and Map() keep
        // receiving picture-local coordinates, independent of the viewport offset.
        view.SetBounds(ClampPan(x,frame.Width,w),ClampPan(y,frame.Height,h),w,h);
        zoomReadout.Text = "适应 " + Math.Round(zoomFactor * 100) + "%";
    }
}
