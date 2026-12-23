// Ruhige Oberfläche für Updates: kleine Meldung unten in der Mitte und ein „Vorhang“, der während des
// Versionswechsels das letzte Bild stehen lässt und danach weich in die neue Version überblendet.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace WandKiosk {
  public class Pill : Control {
    static readonly Color Back = Color.FromArgb(12, 32, 43), Line = Color.FromArgb(46, 66, 77), Ink = Color.FromArgb(244, 247, 248), Sun = Color.FromArgb(255, 194, 71);
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 33 };
    float run; int percent = -1; bool busy;
    public Pill() {
      SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
      Size = new Size(520, 76); BackColor = Back; Visible = false; Font = new Font("Segoe UI", 15f);
      tick.Tick += (s, e) => { run = (run + 0.012f) % 1f; Invalidate(new Rectangle(0, Height - 20, Width, 20)); };
    }
    /// <summary>percent: 0–100 = Fortschritt, -1 = läuft, -2 = nur Text</summary>
    public void Say(string text, int percent) {
      Text = text; this.percent = percent; busy = percent == -1;
      if (busy) tick.Start(); else tick.Stop();
      Place(); Visible = true; BringToFront(); Invalidate();
    }
    public void Hush() { tick.Stop(); Visible = false; }
    public void Place() {
      if (Parent == null) return;
      Location = new Point((Parent.ClientSize.Width - Width) / 2, Parent.ClientSize.Height - Height - 40);
      using (var p = Round(new RectangleF(0, 0, Width, Height), 22)) { var old = Region; Region = new Region(p); if (old != null) old.Dispose(); }
    }
    static GraphicsPath Round(RectangleF r, float c) {
      var p = new GraphicsPath(); float d = Math.Min(c * 2, Math.Min(r.Width, r.Height));
      p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
      p.CloseFigure(); return p;
    }
    protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Back); Draw(e.Graphics, ClientRectangle, Text, Font, percent, run); }
    /// <summary>Zeichnet Text und Fortschritt; der Vorhang malt sie direkt auf sein Bild.</summary>
    public static void Draw(Graphics g, Rectangle r, string text, Font font, int percent, float run) {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using (var b = new SolidBrush(Back)) using (var p = Round(r, 22)) g.FillPath(b, p);
      bool busy = percent == -1, bar = busy || percent >= 0;
      TextRenderer.DrawText(g, text, font, new Rectangle(r.X + 24, r.Y, r.Width - 48, bar ? r.Height - 12 : r.Height), Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
      if (!bar) return;
      var t = new RectangleF(r.X + 32, r.Bottom - 15, r.Width - 64, 4);
      using (var b = new SolidBrush(Line)) using (var p = Round(t, 2)) g.FillPath(b, p);
      float w = busy ? t.Width * 0.28f : Math.Max(4, t.Width * percent / 100f);
      var f = new RectangleF(busy ? t.X + (t.Width - w) * (0.5f - 0.5f * (float)Math.Cos(run * 2 * Math.PI)) : t.X, t.Y, w, t.Height);
      using (var b = new SolidBrush(Sun)) using (var p = Round(f, 2)) g.FillPath(b, p);
    }
    protected override void Dispose(bool d) { if (d) tick.Dispose(); base.Dispose(d); }
  }

  /// <summary>Eigenes Fenster in eigenem Thread, damit es stehen bleibt, während sich die Anzeige darunter schließt.</summary>
  public class Curtain {
    CurtainForm form; readonly ManualResetEvent shown = new ManualResetEvent(false);
    class CurtainForm : Form {
      public string Say; public Image Last; float run; int first; readonly Font font = new Font("Segoe UI", 15f);
      readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 33 };
      Rectangle Box { get { return new Rectangle((ClientSize.Width - 520) / 2, ClientSize.Height - 116, 520, 76); } }
      public CurtainForm() {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        tick.Tick += (s, e) => { if (first < 3) { first++; Invalidate(); } if (Say == null) return; run = (run + 0.012f) % 1f; Invalidate(Box); }; tick.Start();
      }
      // Die Meldung entsteht erst in einem kleinen Bild, so flackert nichts und das große Bild wird nur einmal gemalt
      protected override void OnPaint(PaintEventArgs e) {
        if (Last == null) { e.Graphics.Clear(Color.Black); return; }
        var box = Box;
        if (Say == null || !box.Contains(e.ClipRectangle)) e.Graphics.DrawImage(Last, ClientRectangle);
        if (Say == null) return;
        using (var b = new Bitmap(box.Width, box.Height)) {
          using (var g = Graphics.FromImage(b)) {
            g.DrawImage(Last, new Rectangle(-box.X, -box.Y, ClientSize.Width, ClientSize.Height));
            Pill.Draw(g, new Rectangle(0, 0, box.Width, box.Height), Say, font, -1, run);
          }
          e.Graphics.DrawImageUnscaled(b, box.Location);
        }
      }
      protected override void Dispose(bool d) { if (d) { tick.Dispose(); font.Dispose(); } base.Dispose(d); }
      protected override bool ShowWithoutActivation { get { return true; } }
      protected override void OnFormClosing(FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing && Opacity > 0.05) e.Cancel = true; base.OnFormClosing(e); }
    }
    /// <summary>image: letztes Bild der Anzeige; null = schwarz ohne Meldung (Bildschirm war aus)</summary>
    public static Curtain Show(Rectangle bounds, Image image, string text) {
      var c = new Curtain();
      var t = new Thread(() => {
        try {
          var f = c.form = new CurtainForm { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = bounds, BackColor = Color.Black, ShowInTaskbar = false, TopMost = true, Text = "WandKiosk Update",
            Last = image, Say = text };
          f.Shown += (s, e) => { f.Invalidate(); f.Update(); c.shown.Set(); };
          Application.Run(f);
        } catch (Exception) { } finally { c.shown.Set(); }
      }) { IsBackground = true };
      t.SetApartmentState(ApartmentState.STA); t.Start();
      c.shown.WaitOne(5000); return c;
    }
    void Do(Action<CurtainForm> a) { try { if (form != null && form.IsHandleCreated && !form.IsDisposed) form.BeginInvoke((Action)(() => a(form))); } catch (InvalidOperationException) { } }
    public void Say(string text) { Do(f => { f.Say = text; f.Invalidate(); }); }
    public void Lift() {
      Do(f => {
        f.Say = null; f.Invalidate();
        var t = new System.Windows.Forms.Timer { Interval = 16 }; var from = DateTime.Now;
        t.Tick += (s, e) => { var p = (DateTime.Now - from).TotalMilliseconds / 700; if (p >= 1) { t.Stop(); f.Opacity = 0; f.Close(); } else f.Opacity = 1 - p * p * (3 - 2 * p); };
        t.Start();
      });
    }
  }
}
