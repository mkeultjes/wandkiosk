using System;
using System.Drawing;
using System.Windows.Forms;

namespace WandKiosk {
  public class SettingsForm : Form {
    readonly TextBox url, name, pw; readonly CheckBox auto, motion, update, developer, face; readonly NumericUpDown off;
    public string Choice = "cancel";   // save | reload | update | exit | cancel
    public SettingsForm(Config c, string address, bool first) {
      Text = "WandKiosk – Einstellungen"; Font = new Font("Segoe UI", 11f);
      FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
      StartPosition = FormStartPosition.CenterScreen; BackColor = Color.White; TopMost = true;
      AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(18);
      var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill }; Controls.Add(t);
      url = Field(t, "Adresse aus Ambiframe (Tab „Gerät“)", c.Url);
      name = Field(t, "Name des Geräts", c.Name);
      pw = Field(t, "Passwort für Home Assistant (Fully-Integration)", c.Password);
      auto = new CheckBox { Text = "Mit Windows starten", Checked = c.Autostart, AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
      t.Controls.Add(auto);
      update = new CheckBox { Text = "Updates automatisch installieren (Version " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(2) + ")", Checked = c.AutoUpdate, AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
      t.Controls.Add(update);
      motion = new CheckBox { Text = "Kamera: Bewegung weckt den Bildschirm", Checked = c.Motion, AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
      t.Controls.Add(motion);
      var m = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(20, 0, 0, 0) };
      m.Controls.Add(new Label { Text = "Ohne Bewegung aus nach Minuten (0 = nie):", AutoSize = true, Margin = new Padding(3, 6, 6, 3) });
      off = new NumericUpDown { Minimum = 0, Maximum = 240, Value = Math.Max(0, Math.Min(240, c.OffMinutes)), Width = 80, Enabled = c.Motion };
      face = new CheckBox { Text = "Gesichtserkennung: Claude und ChatGPT hören nur zu, wenn jemand zu sehen ist", Checked = c.FaceMute, Enabled = c.Motion, AutoSize = true, Margin = new Padding(23, 6, 3, 3) };
      motion.CheckedChanged += (s, e) => off.Enabled = face.Enabled = motion.Checked;
      m.Controls.Add(off); t.Controls.Add(m); t.Controls.Add(face);
      developer = new CheckBox { Text = "Entwickleroptionen: Claude-Knopf in der Leiste anzeigen", Checked = c.Developer, AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
      t.Controls.Add(developer);
      t.Controls.Add(new Label { Text = "In Home Assistant als Host eintragen: " + address, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 12, 3, 12) });
      var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
      f.Controls.Add(Btn("Speichern", "save", true));
      if (!first) f.Controls.Add(Btn("Neu laden", "reload", false));
      if (!first) f.Controls.Add(Btn("Update suchen", "update", false));
      f.Controls.Add(Btn("Zu Windows", "exit", false));
      if (!first) f.Controls.Add(Btn("Abbrechen", "cancel", false));
      t.Controls.Add(f);
    }
    TextBox Field(TableLayoutPanel t, string label, string value) {
      t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 10, 3, 2) });
      var b = new TextBox { Text = value, Width = 760 }; t.Controls.Add(b); return b;
    }
    Button Btn(string text, string choice, bool main) {
      var b = new Button { Text = text, Width = 142, Height = 48, FlatStyle = FlatStyle.Flat, Margin = new Padding(3, 3, 10, 3),
        BackColor = main ? Color.FromArgb(20, 90, 160) : Color.WhiteSmoke, ForeColor = main ? Color.White : Color.Black };
      b.FlatAppearance.MouseDownBackColor = main ? Color.FromArgb(10, 55, 105) : Color.Silver;
      b.Click += (s, e) => {
        Uri u;
        if (choice == "save") {
          if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) {
            MessageBox.Show(this, "Bitte die vollständige Adresse eintragen, beginnend mit http:// oder https://", "Adresse fehlt"); return; }
          if (pw.Text.Trim().Length < 8) { MessageBox.Show(this, "Das Passwort braucht mindestens 8 Zeichen.", "Passwort zu kurz"); return; }
        }
        Choice = choice; Close();
      };
      return b;
    }
    public void Apply(Config c) { c.Url = url.Text.Trim(); c.Name = name.Text.Trim(); c.Password = pw.Text.Trim(); c.Autostart = auto.Checked; c.Motion = motion.Checked; c.AutoUpdate = update.Checked; c.Developer = developer.Checked; c.FaceMute = face.Checked; c.OffMinutes = (int)off.Value; }
  }
}
