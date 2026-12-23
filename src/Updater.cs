// Automatische Updates: version.json aus dem GitHub-Repository lesen, neue Version laden, Prüfsumme vergleichen,
// Programmdatei tauschen. Meldet sich die neue Version nicht als gesund, kommt die alte zurück.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace WandKiosk {
  /// <summary>ui = nur die Oberfläche (Leiste, Listen, Wischen …); sie lässt sich im Betrieb austauschen. min = dafür nötige Programmversion.</summary>
  public class UiRelease { public string version = ""; public string file = ""; public string sha256 = ""; public string min = ""; public string[] notes = new string[0]; }
  public class Release { public string version = ""; public string file = ""; public string sha256 = ""; public string[] notes = new string[0]; public UiRelease ui = null; }

  public class Updater {
    public const string Source = "https://raw.githubusercontent.com/mkeultjes/wandkiosk/main/";
    const int MaxBytes = 20000000;
    readonly string source, dir; readonly Version current;
    public Updater(string source, string dir, Version current) { this.source = source; this.dir = dir; this.current = current; }

    string BlockedFile { get { return Path.Combine(dir, "blocked.txt"); } }
    public string ReadyFile { get { return Path.Combine(dir, "bereit.txt"); } }
    public string HealthyFile { get { return Path.Combine(dir, "healthy.txt"); } }

    /// <summary>Neuere Version oder null. Eine Version, die hier schon gescheitert ist, wird übersprungen.</summary>
    public Release Check() { return Check(Fetch()); }
    public Release Check(Release r) { return IsNewer(r) ? r : null; }
    // Unter ".../main/" hält GitHub alte Dateien bis zu fünf Minuten vor. Deshalb erst den neuesten Commit erfragen
    // (diese Liste wird nicht zwischengespeichert) und dann genau dessen Dateien laden.
    const string Refs = "https://github.com/mkeultjes/wandkiosk.git/info/refs?service=git-upload-pack";
    static volatile string pinned;
    void Pin() {
      if (source != Source) return;
      try {
        var m = Regex.Match(System.Text.Encoding.UTF8.GetString(Load(Refs, 1000000, null)), @"([0-9a-f]{40}) refs/heads/main\n");
        pinned = m.Success ? Source.Replace("/main/", "/" + m.Groups[1].Value + "/") : null;
      } catch (Exception) { pinned = null; }
    }
    public Release Fetch() {
      Pin();
      var r = new JavaScriptSerializer().Deserialize<Release>(System.Text.Encoding.UTF8.GetString(Get("version.json?t=" + DateTime.UtcNow.Ticks, 10000)));
      Version v;
      if (r == null || !Version.TryParse(r.version, out v)) throw new InvalidDataException("version.json ist ungültig");
      return r;
    }
    static bool Complete(string file, string sha, string ext) { return Regex.IsMatch(file ?? "", @"^[A-Za-z0-9][A-Za-z0-9._-]*\." + ext + "$") && Regex.IsMatch(sha ?? "", "^[0-9a-fA-F]{64}$"); }
    static bool Blocked(string f, string version) { return File.Exists(f) && File.ReadAllText(f).Trim() == version; }
    bool IsNewer(Release r) {
      if (new Version(r.version) <= current) return false;
      if (!Complete(r.file, r.sha256, "exe")) throw new InvalidDataException("version.json ist unvollständig");
      return !Blocked(BlockedFile, r.version);
    }

    // ── Oberfläche ── gleiche Prüfungen wie beim Programm, liegt als ui.json neben den Updates
    public static readonly string[] UiParts = { "bridge.js", "dock.js", "article.js" };
    string UiFile { get { return Path.Combine(dir, "ui.json"); } }
    string UiBlockedFile { get { return Path.Combine(dir, "ui-blocked.txt"); } }
    public UiRelease CheckUi(Release r, Version installed) {
      Version v, min;
      if (r == null || r.ui == null || !Version.TryParse(r.ui.version, out v) || !Version.TryParse(r.ui.min, out min)) return null;
      if (v <= installed || v <= current || current < min || Blocked(UiBlockedFile, r.ui.version)) return null;
      if (!Complete(r.ui.file, r.ui.sha256, "json")) throw new InvalidDataException("version.json ist unvollständig");
      return r.ui;
    }
    public void InstallUi(UiRelease u) {
      var data = Get(u.file, 1000000);
      if (!Hash(data).Equals(u.sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Prüfsumme stimmt nicht");
      Version v; var d = Parse(System.Text.Encoding.UTF8.GetString(data), out v);
      if (d == null || v != new Version(u.version)) throw new InvalidDataException("Oberfläche ist unvollständig");
      Directory.CreateDirectory(dir); File.WriteAllBytes(UiFile, data);
    }
    /// <summary>Installierte Oberfläche, falls neuer als die im Programm eingebaute, sonst null.</summary>
    public Dictionary<string, string> LoadUi(out Version version) {
      version = null;
      try { if (!File.Exists(UiFile)) return null; var d = Parse(File.ReadAllText(UiFile), out version); if (d != null && version > current) return d; } catch (Exception) { }
      version = null; return null;
    }
    public void DropUi(string version) { Directory.CreateDirectory(dir); File.WriteAllText(UiBlockedFile, version); if (File.Exists(UiFile)) File.Delete(UiFile); }
    static Dictionary<string, string> Parse(string json, out Version v) {
      v = null; var d = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(json);
      if (d == null || !d.ContainsKey("version") || !Version.TryParse(d["version"], out v)) return null;
      foreach (var p in UiParts) if (!d.ContainsKey(p) || string.IsNullOrEmpty(d[p])) return null;
      return d;
    }
    static string Hash(byte[] data) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(data)).Replace("-", ""); }

    public string Download(Release r, Action<int> progress = null) {
      var data = Get(r.file, MaxBytes, progress);
      if (!Hash(data).Equals(r.sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Prüfsumme stimmt nicht");
      Directory.CreateDirectory(dir);
      var f = Path.Combine(dir, "neu.exe"); File.WriteAllBytes(f, data); return f;
    }

    byte[] Get(string file, int max, Action<int> progress = null) {
      return Load((source == Source && pinned != null ? pinned : source) + file, max, progress);
    }
    byte[] Load(string url, int max, Action<int> progress) {
      var q = (HttpWebRequest)WebRequest.Create(url); q.Timeout = 20000; q.ReadWriteTimeout = 20000; q.UserAgent = "WandKiosk/" + current;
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
