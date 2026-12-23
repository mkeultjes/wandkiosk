using System;
using System.IO;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace WandKiosk {
  public class Config {
    public string Url = "";
    public string Name = "Lenovo D330";
    public string Password = "";
    public string DeviceId = "";
    public int Brightness = 180;      // 0–255 wie bei Fully
    public bool Autostart = true;
    public bool Motion = false;       // Kamera weckt den Bildschirm
    public bool FaceMute = true;      // Sprachchat: Mikrofon stumm, solange die Kamera kein Gesicht sieht
    public bool Developer = false;    // Entwickleroptionen: zeigt den Claude-Knopf in der Leiste
    public bool AutoUpdate = true;    // sobald das Gerät 1 Minute nicht benutzt wird, spätestens nachts
    public int OffMinutes = 5;        // ohne Bewegung aus; 0 = nie

    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WandKiosk");
    static string FilePath { get { return Path.Combine(Dir, "config.json"); } }

    public static Config Load() {
      Config c = null;
      try { if (File.Exists(FilePath)) c = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(FilePath)); }
      catch (Exception e) { Log("Konfiguration unlesbar: " + e.Message); }
      c = c ?? new Config();
      if (string.IsNullOrEmpty(c.DeviceId)) c.DeviceId = "wandkiosk-" + RandomText(12);
      if (string.IsNullOrEmpty(c.Password)) c.Password = RandomText(12);
      return c;
    }
    public void Save() {
      Directory.CreateDirectory(Dir);
      var tmp = FilePath + ".tmp";
      File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this));
      if (File.Exists(FilePath)) File.Delete(FilePath);
      File.Move(tmp, FilePath);
    }
    static string RandomText(int n) {
      const string a = "abcdefghjkmnpqrstuvwxyz23456789";
      var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
      var c = new char[n]; for (int i = 0; i < n; i++) c[i] = a[b[i] % a.Length];
      return new string(c);
    }
    static readonly object gate = new object();
    public static void Log(string m) {
      try { lock (gate) {
        Directory.CreateDirectory(Dir);
        var f = Path.Combine(Dir, "log.txt");
        if (File.Exists(f) && new FileInfo(f).Length > 500000) File.Delete(f);
        File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
      } } catch { }
    }
  }
}
