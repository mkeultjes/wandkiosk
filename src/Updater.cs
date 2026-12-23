// Automatische Updates: version.json aus dem GitHub-Repository lesen, neue Version laden, Prüfsumme vergleichen,
// Programmdatei tauschen. Meldet sich die neue Version nicht als gesund, kommt die alte zurück.
using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace WandKiosk {
  public class Release { public string version = ""; public string file = ""; public string sha256 = ""; }

  public class Updater {
    public const string Source = "https://raw.githubusercontent.com/mkeultjes/wandkiosk/main/";
    const int MaxBytes = 20000000;
    readonly string source, dir; readonly Version current;
    public Updater(string source, string dir, Version current) { this.source = source; this.dir = dir; this.current = current; }

    string BlockedFile { get { return Path.Combine(dir, "blocked.txt"); } }
    public string ReadyFile { get { return Path.Combine(dir, "bereit.txt"); } }
    public string HealthyFile { get { return Path.Combine(dir, "healthy.txt"); } }

    /// <summary>Neuere Version oder null. Eine Version, die hier schon gescheitert ist, wird übersprungen.</summary>
    public Release Check() {
      var r = new JavaScriptSerializer().Deserialize<Release>(System.Text.Encoding.UTF8.GetString(Get("version.json?t=" + DateTime.UtcNow.Ticks, 10000)));
      Version v;
      if (r == null || !Version.TryParse(r.version, out v)) throw new InvalidDataException("version.json ist ungültig");
      if (v <= current) return null;
      if (!Regex.IsMatch(r.file ?? "", @"^[A-Za-z0-9][A-Za-z0-9._-]*\.exe$") || !Regex.IsMatch(r.sha256 ?? "", "^[0-9a-fA-F]{64}$")) throw new InvalidDataException("version.json ist unvollständig");
      if (File.Exists(BlockedFile) && File.ReadAllText(BlockedFile).Trim() == r.version) return null;
      return r;
    }

    public string Download(Release r, Action<int> progress = null) {
      var data = Get(r.file, MaxBytes, progress);
      string hash; using (var h = SHA256.Create()) hash = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
      if (!hash.Equals(r.sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Prüfsumme stimmt nicht");
      Directory.CreateDirectory(dir);
      var f = Path.Combine(dir, "neu.exe"); File.WriteAllBytes(f, data); return f;
    }

    byte[] Get(string file, int max, Action<int> progress = null) {
      var q = (HttpWebRequest)WebRequest.Create(source + file); q.Timeout = 20000; q.ReadWriteTimeout = 20000; q.UserAgent = "WandKiosk/" + current;
      using (var a = q.GetResponse()) using (var s = a.GetResponseStream()) using (var m = new MemoryStream()) {
        var b = new byte[65536]; int n;
        while ((n = s.Read(b, 0, b.Length)) > 0) { m.Write(b, 0, n); if (m.Length > max) throw new InvalidDataException("Datei zu groß"); if (progress != null && a.ContentLength > 0) progress((int)Math.Min(100, m.Length * 100 / a.ContentLength)); }
        return m.ToArray();
      }
    }

    static string Old(string exe) { return exe + ".alt"; }
    /// <summary>Eine laufende Programmdatei lässt sich unter Windows umbenennen, aber nicht überschreiben.</summary>
    public void Swap(string exe, string fresh) {
      if (File.Exists(Old(exe))) File.Delete(Old(exe));
      if (File.Exists(HealthyFile)) File.Delete(HealthyFile);
      File.Move(exe, Old(exe));
      try { File.Copy(fresh, exe); } catch { if (File.Exists(exe)) File.Delete(exe); File.Move(Old(exe), exe); throw; }
      File.Delete(fresh);
    }
    public void Rollback(string exe, string version) {
      Directory.CreateDirectory(dir); File.WriteAllText(BlockedFile, version);
      for (int i = 0; ; i++) { try { if (File.Exists(exe)) File.Delete(exe); break; } catch (Exception) { if (i > 20) throw; Thread.Sleep(500); } }
      File.Move(Old(exe), exe);
    }
    // „Bereit“ = die Anzeige ist zu sehen, der Vorhang darf aufgehen. „Gesund“ = sie läuft auch nach einer Weile noch.
    public void ClearReady() { if (File.Exists(ReadyFile)) File.Delete(ReadyFile); }
    public void ReportReady() { Directory.CreateDirectory(dir); File.WriteAllText(ReadyFile, current.ToString()); }
    public bool WaitReady(int seconds, Func<bool> alive) {
      for (int i = 0; i < seconds * 10; i++) { if (File.Exists(ReadyFile)) return true; if (!alive()) return false; Thread.Sleep(100); }
      return false;
    }
    public void ReportHealthy() { Directory.CreateDirectory(dir); File.WriteAllText(HealthyFile, current.ToString()); }
    public bool WaitHealthy(string version, int seconds, Func<bool> alive) {
      Version want = new Version(version), got;
      for (int i = 0; i < seconds * 2; i++) {
        try { if (File.Exists(HealthyFile) && Version.TryParse(File.ReadAllText(HealthyFile), out got) && got.Major == want.Major && got.Minor == want.Minor) return true; } catch (IOException) { }
        if (!alive()) return false;
        Thread.Sleep(500);
      }
      return false;
    }
  }
}
