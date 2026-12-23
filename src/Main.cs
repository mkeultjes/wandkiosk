using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WandKiosk")]
[assembly: AssemblyVersion("1.27.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2", FrameworkDisplayName = ".NET Framework 4.7.2")]

namespace WandKiosk {
  static class Program {
    static Mutex mutex;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args) {
      bool restart = args.Contains("--restart"); Dark = args.Contains("--dark"); Updated = args.Contains("--updated");
      mutex = new Mutex(false, "WandKiosk-Single");
      try { if (!mutex.WaitOne(restart ? 20000 : 0)) return; } catch (AbandonedMutexException) { }
      SetProcessDPIAware();
      Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
      Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
      Application.ThreadException += (s, e) => Config.Log("Fehler: " + e.Exception);
      AppDomain.CurrentDomain.UnhandledException += (s, e) => Config.Log("Absturz: " + e.ExceptionObject);
      try { Unpack(); } catch (Exception e) { Config.Log("Entpacken: " + e); }
      AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        var f = Path.Combine(LibDir, new AssemblyName(e.Name).Name + ".dll");
        return File.Exists(f) ? Assembly.LoadFrom(f) : null;
      };
      Run();
      if (pending != null) FinishUpdate();
    }

    // ── Update ── die alte Version wartet, bis sich die neue als gesund meldet, und kehrt sonst zurück
    public static readonly Version Version = Assembly.GetExecutingAssembly().GetName().Version;
    static readonly string Exe = Application.ExecutablePath;
    static string pending; static Curtain curtain; static bool wasDark;
    public static bool Dark, Updated;
    public static Updater NewUpdater() { return new Updater(Updater.Source, Path.Combine(Config.Dir, "update"), Version); }
    // Der Vorhang zeigt das letzte Bild weiter, während sich die alte Anzeige schließt und die neue startet
    public static void InstallUpdate(Form kiosk, string fresh, string version, Image last, bool dark) {
      wasDark = dark;
      try { curtain = Curtain.Show(kiosk.Bounds, last, "Version " + version + " wird eingerichtet …"); } catch (Exception e) { Config.Log("Vorhang: " + e.Message); }
      try { NewUpdater().Swap(Exe, fresh); } catch { if (curtain != null) curtain.Lift(); curtain = null; throw; }
      pending = version; kiosk.Close();
    }
    static Process Launch(string extra) { NewUpdater().ClearReady(); return Process.Start(new ProcessStartInfo(Exe, "--restart" + (wasDark ? " --dark" : "") + extra) { UseShellExecute = false }); }
    static void Open(Process p, int seconds) { if (curtain == null) return; NewUpdater().WaitReady(seconds, () => !p.HasExited); if (p.HasExited) return; curtain.Lift(); curtain = null; }
    static void FinishUpdate() {
      var u = NewUpdater(); Process p = null;
      try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
      try {
        p = Launch(" --updated");
        Open(p, 45);
        if (u.WaitHealthy(pending, 120, () => !p.HasExited)) { Config.Log("Update auf " + pending + " erfolgreich"); return; }
      } catch (Exception e) { Config.Log("Update: " + e.Message); }
      Config.Log("Version " + pending + " startet nicht richtig, zurück auf " + Version);
      if (curtain != null) curtain.Say("Zurück zur vorigen Version …");
      try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception e) { Config.Log("Update: " + e.Message); }
      try { u.Rollback(Exe, pending); } catch (Exception e) { Config.Log("Rückkehr: " + e); return; }
      Open(Launch(""), 45); Thread.Sleep(1500);
    }
    static string LibDir { get { return Path.Combine(Config.Dir, "lib-1"); } }
    static void Unpack() {
      Directory.CreateDirectory(LibDir);
      var asm = Assembly.GetExecutingAssembly();
      foreach (var n in asm.GetManifestResourceNames().Where(x => x.EndsWith(".dll"))) {
        var target = Path.Combine(LibDir, n);
        using (var s = asm.GetManifestResourceStream(n)) {
          if (File.Exists(target) && new FileInfo(target).Length == s.Length) continue;
          using (var o = File.Create(target)) s.CopyTo(o);
        }
      }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run() { CoreWebView2Environment.SetLoaderDllFolderPath(LibDir); Application.Run(new KioskForm()); }

    public static void Restart() {
      Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--restart") { UseShellExecute = false });
      Application.Exit();
    }
  }

  class KioskForm : Form, IKiosk {
    const int Port = 2323;
    readonly Config cfg = Config.Load();
    readonly DateTime started = DateTime.Now;
    readonly Panel black = new Panel { BackColor = Color.Black, Dock = DockStyle.Fill, Visible = false };
    readonly Panel offline = new Panel { BackColor = Color.FromArgb(24, 26, 30), Dock = DockStyle.Fill, Visible = false };
    readonly Label offlineText = new Label { ForeColor = Color.White, Font = new Font("Segoe UI", 18f), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 10000 };
    readonly System.Windows.Forms.Timer idle = new System.Windows.Forms.Timer { Interval = 5000 };
    readonly System.Windows.Forms.Timer updates = new System.Windows.Forms.Timer { Interval = 60000 };
    readonly Pill pill = new Pill(); int pillSeq; bool leaving;
    bool updating; DateTime lastCheck = DateTime.MinValue, lastTry = DateTime.MinValue; string tried = "";
    const string CamHost = "kamera.wandkiosk"; WebView2 cam; CoreWebView2Environment env; volatile bool camReady;
    bool here = true; // sieht die Kamera jemanden? Sonst bleibt das Mikrofon bei Claude stumm
    DateTime lastActive = DateTime.Now, screenChanged = DateTime.MinValue;
    Panel reader; WebView2 page; DateTime readAt; int readMinutes = 5;
    WebView2 web; ApiServer api; string scriptId; int volume = 70;
    volatile bool screenOn = true; bool dialogOpen;

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] class MemStatus { public uint len = 64, load; public ulong total, avail, tp, ap, tv, av, ax; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemStatus m);

    public KioskForm() {
      Text = "WandKiosk"; BackColor = Color.Black; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
      Bounds = Screen.PrimaryScreen.Bounds;
      var set = new Button { Text = "Einstellungen", Dock = DockStyle.Bottom, Height = 70, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Font = new Font("Segoe UI", 14f) };
      set.FlatAppearance.MouseDownBackColor = Color.DimGray; set.Click += (s, e) => ShowSettings(false);
      offline.Controls.Add(offlineText); offline.Controls.Add(set);
      black.MouseDown += (s, e) => SetScreen(true);
      Controls.Add(black); Controls.Add(offline); Controls.Add(pill);
      retry.Tick += (s, e) => { retry.Stop(); Home(); };
      idle.Tick += (s, e) => { 
        if (reader == null) return;
        // Wer mit Claude spricht oder ein Video schaut, tippt nicht: Ton zählt auch als Benutzung
        if (page != null && page.CoreWebView2 != null && page.CoreWebView2.IsDocumentPlayingAudio && !page.CoreWebView2.IsMuted) lastActive = readAt = DateTime.Now;
        if ((DateTime.Now - readAt).TotalMinutes >= readMinutes) CloseArticle();
      };
      idle.Tick += (s, e) => { if (cfg.Motion && camReady && cfg.OffMinutes > 0 && screenOn && !dialogOpen && (DateTime.Now - lastActive).TotalMinutes >= cfg.OffMinutes) SetScreen(false); };
      idle.Tick += (s, e) => Prepare();
      idle.Start();
      updates.Tick += (s, e) => { if (cfg.AutoUpdate && DateTime.Now.Hour >= 3 && DateTime.Now.Hour < 5 && (DateTime.Now - lastCheck).TotalHours > 12) { lastCheck = DateTime.Now; lastLook = DateTime.MinValue.AddDays(1); offer = null; offerUi = null; UpdateNow(false); } else if ((DateTime.Now - lastLook).TotalSeconds >= 55) LookQuietly();
        // Tagsüber: Gefundenes installieren, sobald niemand das Gerät benutzt; nach einem Fehlschlag erst in einer Stunde wieder
        else if (cfg.AutoUpdate && ready && !updating && NewVersion != "" && reader == null && !dialogOpen && (!screenOn || (DateTime.Now - lastActive).TotalMinutes >= 1) && (NewVersion != tried || (DateTime.Now - lastTry).TotalHours >= 1)) { lastTry = DateTime.Now; tried = NewVersion; UpdateNow(false); } };
      updates.Start();
      SystemEvents.DisplaySettingsChanged += (s, e) => UI(() => Bounds = Screen.PrimaryScreen.Bounds);
      SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) UI(() => { DropSpare(); KeepAwake(); SetScreen(true); Home(); }); };
    }

    void UI(Action a) { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }
    T OnUI<T>(Func<T> f) { return (T)Invoke(f); }
    // Bildschirm und System wach halten; „Bildschirm aus“ ist schwarz + Helligkeit 0, damit das Gerät erreichbar bleibt
    static void KeepAwake() { SetThreadExecutionState(0x80000000u | 0x1u | 0x2u); }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RegisterHotKey(Handle, 1, 0x1 | 0x2, 0x4B); } // Strg+Alt+K
    protected override void WndProc(ref Message m) { if (m.Msg == 0x312) ShowSettings(false); base.WndProc(ref m); }

    protected override async void OnShown(EventArgs e) {
      base.OnShown(e);
      KeepAwake();
      Cursor.Position = new Point(Bounds.Right - 1, Bounds.Bottom - 1);
      if (cfg.Url == "" && !ShowSettings(true)) return;
      try { cfg.Save(); } catch (Exception x) { Config.Log("Speichern: " + x.Message); }
      Autostart(cfg.Autostart);
      if (Program.Dark) SetScreen(false); else Backlight(cfg.Brightness);
      try { api = new ApiServer(this, Port, Config.Log); api.Start(); }
      catch (Exception x) { Config.Log("Schnittstelle startet nicht: " + x.Message); }
      try { await StartWeb(); Healthy(); }
      catch (WebView2RuntimeNotFoundException) { ShowOffline("Die Edge-WebView2-Laufzeit fehlt.\nBitte von Microsoft installieren und WandKiosk neu starten:\ngo.microsoft.com/fwlink/p/?LinkId=2124703", false); }
      catch (Exception x) { Config.Log("WebView2: " + x); ShowOffline("Die Anzeige konnte nicht starten:\n" + x.Message, false); }
    }

    // Meldung unten in der Mitte, verschwindet nach ein paar Sekunden von selbst
    async void Tell(string text, int percent, int seconds) {
      if (!screenOn) return;
      int n = ++pillSeq; pill.Say(text, percent);
      if (seconds > 0) { await Task.Delay(seconds * 1000); if (n == pillSeq) pill.Hush(); }
    }
    bool ready;
    void Ready() {
      if (ready) return; ready = true;
      if (lastLook == DateTime.MinValue) { lastLook = DateTime.Now; Later(async () => { await Task.Delay(20000); LookQuietly(); }); }
      try { Program.NewUpdater().ReportReady(); } catch (Exception x) { Config.Log("Update: " + x.Message); }
      if (Program.Updated) { Program.Updated = false; Later(() => Tell("Auf Version " + Program.Version.ToString(2) + " aktualisiert", -2, 5)); }
    }
    async void Healthy() { await Task.Delay(15000); Ready(); try { Program.NewUpdater().ReportHealthy(); } catch (Exception x) { Config.Log("Update: " + x.Message); } }
    // ── Update ── offer = neues Programm, offerUi = nur neue Oberfläche; das Fenster in Ambiframe zeigt den Stand
    Release offer; UiRelease offerUi; string state = "idle"; int percent; DateTime lastLook = DateTime.MinValue;
    Dictionary<string, string> ui; Version uiVersion = Program.Version;
    static string Short(Version v) { return v.Build > 0 ? v.ToString(3) : v.ToString(2); }
    string NewVersion { get { return offer != null ? offer.version : offerUi != null ? offerUi.version : ""; } }
    void LoadUi() { Version v; ui = Program.NewUpdater().LoadUi(out v); uiVersion = ui == null ? Program.Version : v; }
    void Post(object o) { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(o)); }
    void SetState(string x, int p = 0) {
      state = x; percent = p;
      Post(new { update = new { state, percent, current = Short(uiVersion), version = NewVersion, notes = (offer != null ? offer.notes : offerUi != null ? offerUi.notes : null) ?? new string[0] } });
    }
    async Task Look() {
      lastLook = DateTime.Now;
      var u = Program.NewUpdater(); Release r = null; UiRelease x = null; var have = uiVersion;
      var all = await Task.Run(() => { var a = u.Fetch(); r = u.Check(a); if (r == null) x = u.CheckUi(a, have); return a; });
      offer = r; offerUi = x;
    }
    async void LookQuietly() {
      if (updating) return;
      updating = true;
      try { await Look(); SetState(NewVersion != "" ? "available" : "idle"); } catch (Exception x) { Config.Log("Update: " + x.Message); } finally { updating = false; }
    }
    async void LookNow() {
      if (updating) return;
      updating = true; SetState("checking");
      try { await Task.WhenAll(Look(), Task.Delay(700)); SetState(NewVersion != "" ? "available" : "latest"); }
      catch (Exception x) { Config.Log("Update: " + x.Message); SetState("error"); } finally { updating = false; }
    }
    async Task<Image> LastImage() {
      if (!screenOn) return null;
      Image last = new Bitmap(Width, Height); // schlimmstenfalls schwarz mit Meldung
      try {
        var ms = new MemoryStream(); var shot = web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        if (await Task.WhenAny(shot, Task.Delay(4000)) == shot) { await shot; last = Image.FromStream(ms); }
      } catch (Exception x) { Config.Log("Vorhang: " + x.Message); }
      return last;
    }
    // pills: Meldungen unten zeigen, wenn der Anstoß nicht aus dem Fenster in Ambiframe kam
    async void UpdateNow(bool pills) {
      if (updating) return;
      updating = true;
      try {
        if (pills) Tell("Suche nach Updates …", -1, 0);
        if (pills || NewVersion == "") await Look();
        if (NewVersion == "") { SetState("latest"); if (pills) Tell("Version " + Short(uiVersion) + " ist aktuell", -2, 4); return; }
        var v = NewVersion; SetState("loading");
        if (offer == null) { await ChangeUi(offerUi); return; }
        var r = offer; int shown = -1;
        var f = await Task.Run(() => Program.NewUpdater().Download(r, p => { if (p == shown) return; shown = p; UI(() => { if (!updating || leaving) return; SetState("loading", p); if (pills) Tell("Version " + v + " wird geladen", p, 0); }); }));
        if (dialogOpen) { pill.Hush(); SetState("available"); return; }
        CloseArticle(); DropSpare(); pillSeq++; pill.Hush(); leaving = true; SetState("done");
        await Task.Delay(400);
        var last = await LastImage();
        Config.Log("Update auf " + v + " wird installiert");
        Program.InstallUpdate(this, f, v, last, !screenOn);
      } catch (Exception x) {
        leaving = false;
        Config.Log("Update: " + x.Message); SetState("error");
        if (pills) Tell("Update hat nicht geklappt, bitte später noch einmal", -2, 6);
      } finally { updating = false; }
    }
    // Neue Oberfläche: WandKiosk läuft weiter, nur Ambiframe lädt hinter dem stehenden Bild neu
    async Task ChangeUi(UiRelease u) {
      var up = Program.NewUpdater(); bool worked = ready;
      await Task.Run(() => up.InstallUi(u));
      CloseArticle(); DropSpare(); pillSeq++; pill.Hush(); SetState("done");
      await Task.Delay(400);
      var last = await LastImage(); Curtain cover = null;
      if (last != null) cover = Curtain.Show(Bounds, last, "Version " + u.version + " wird eingerichtet …");
      try {
        LoadUi(); bool ok = await Reload();
        if (!ok && worked) {
          Config.Log("Oberfläche " + u.version + " startet nicht richtig, zurück");
          if (cover != null) cover.Say("Zurück zur vorigen Version …");
          up.DropUi(u.version); LoadUi(); await Reload();
        } else ok = true;
        offerUi = null; SetState(ok ? "idle" : "error");
        Later(() => Tell(ok ? "Auf Version " + u.version + " aktualisiert" : "Update hat nicht geklappt, alles bleibt wie vorher", -2, 5));
      } finally { if (cover != null) cover.Lift(); }
    }
    async Task<bool> Reload() {
      await InstallBridge(); ready = false; Home();
      for (int i = 0; i < 300 && !ready; i++) await Task.Delay(100);
      return ready;
    }

    async Task StartWeb() {
      var opt = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --overscroll-history-navigation=0 --disable-pinch --disable-features=ElasticOverscroll");
      env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Config.Dir, "browser"), opt);
      web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
      Controls.Add(web); web.SendToBack();
      await web.EnsureCoreWebView2Async(env);
      var c = web.CoreWebView2; var s = c.Settings;
      s.AreDefaultContextMenusEnabled = false; s.AreDevToolsEnabled = false; s.IsStatusBarEnabled = false;
      s.IsPinchZoomEnabled = false; s.IsSwipeNavigationEnabled = false; s.IsZoomControlEnabled = false;
      c.NewWindowRequested += (o, a) => a.Handled = true;
      c.WebMessageReceived += OnMessage;
      c.NavigationCompleted += (o, a) => {
        if (a.IsSuccess) { offline.Visible = false; retry.Stop(); }
        else if (a.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) {
          Config.Log("Laden fehlgeschlagen: " + a.WebErrorStatus + " " + a.HttpStatusCode);
          ShowOffline("Home Assistant ist gerade nicht erreichbar.\nNeuer Versuch alle 10 Sekunden …", true);
        }
      };
      c.ProcessFailed += (o, a) => {
        Config.Log("Browserprozess: " + a.ProcessFailedKind);
        if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) UI(Restart);
        else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited || a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) UI(() => retry.Start());
      };
      LoadUi();
      await InstallBridge();
      Home();
      await Camera();
    }

    // ── Kamera ── eigene kleine Seite hinter der Anzeige, läuft nur, wenn eingeschaltet
    async Task Camera() {
      if (env == null) return;
      if (!cfg.Motion) { if (cam != null) { Controls.Remove(cam); cam.Dispose(); cam = null; } camReady = false; Present(true); return; }
      if (cam != null) return;
      lastActive = DateTime.Now;
      try {
        var dir = Path.Combine(Config.Dir, "kamera"); Directory.CreateDirectory(dir);
        foreach (var f in new[] { "cam.html", "face.js" }) using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(f)) using (var o = File.Create(Path.Combine(dir, f))) s.CopyTo(o);
        var w = cam = new WebView2 { Bounds = new Rectangle(0, 0, 40, 30) };
        Controls.Add(w); w.SendToBack();
        await w.EnsureCoreWebView2Async(env);
        if (cam != w) return;
        var c = w.CoreWebView2;
        c.SetVirtualHostNameToFolderMapping(CamHost, dir, CoreWebView2HostResourceAccessKind.Deny);
        c.PermissionRequested += (o, a) => a.State = a.PermissionKind == CoreWebView2PermissionKind.Camera && Origin(a.Uri) == "https://" + CamHost ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        c.WebMessageReceived += (o, a) => {
          var m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(a.TryGetWebMessageAsString());
          var cmd = m["cmd"] as string;
          if (cmd == "motion") Motion(false);
          else if (cmd == "face") Present((bool)m["value"]);
          else if (cmd == "faceFirst") Config.Log("Gesichtserkennung: Gesicht gefunden");
          else if (cmd == "faceError") Config.Log("Gesichtserkennung: " + m["value"]);
          else if (cmd == "camReady") { camReady = true; lastActive = DateTime.Now; Config.Log("Kamera: " + m["value"]); }
          else if (cmd == "camError") { camReady = false; Present(true); Config.Log("Kamera: " + m["value"]); SetScreen(true); }
        };
        c.ProcessFailed += (o, a) => { if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) UI(() => { camReady = false; Present(true); c.Reload(); }); };
        c.Navigate("https://" + CamHost + "/cam.html");
      } catch (Exception e) { Config.Log("Kamera: " + e.Message); }
    }
    // Nur das Mikrofon dieses Geräts: Das Gespräch mit Claude läuft weiter, es kommt bloß Stille an
    void Present(bool now) {
      if (now != here) Config.Log(now ? "Mikrofon an" : "Mikrofon stumm, niemand zu sehen");
      here = now; TellPresent();
    }
    void TellPresent() {
      if (page != null && page.CoreWebView2 != null) page.CoreWebView2.PostWebMessageAsJson("{\"anwesend\":" + (here || !cfg.FaceMute ? "true" : "false") + "}");
    }
    // Direkt nach dem Umschalten ändert der Bildschirm selbst das Licht, und wer ihn ausschaltet, geht gerade weg
    void Motion(bool force) {
      if (!force && (DateTime.Now - screenChanged).TotalSeconds < (screenOn ? 3 : 10)) return;
      SetScreen(true);
    }

    async Task InstallBridge() {
      var c = web.CoreWebView2; var j = new JavaScriptSerializer();
      if (scriptId != null) c.RemoveScriptToExecuteOnDocumentCreated(scriptId);
      var js = Resource("bridge.js") + "\n" + Resource("dock.js");
      js = js.Replace("__ORIGIN__", j.Serialize(Origin(cfg.Url))).Replace("__LEVEL__", cfg.Brightness.ToString())
             .Replace("__ID__", j.Serialize(cfg.DeviceId)).Replace("__NAME__", j.Serialize(cfg.Name)).Replace("__DEV__", cfg.Developer ? "true" : "false");
      js = js.Replace("__VERSION__", j.Serialize(Short(uiVersion)));
      scriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(js);
    }
    string Resource(string n) { if (ui != null && ui.ContainsKey(n)) return ui[n]; using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(n))) return r.ReadToEnd(); }
    static string Origin(string url) { Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) ? u.GetLeftPart(UriPartial.Authority) : ""; }
    static bool IsWeb(string url) { Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https"); }

    void Home() { CloseArticle(); if (web != null && web.CoreWebView2 != null) web.CoreWebView2.Navigate(cfg.Url); }
    void ShowOffline(string text, bool again) {
      offlineText.Text = text; offline.Visible = true; offline.BringToFront(); if (black.Visible) black.BringToFront();
      if (again) { retry.Stop(); retry.Start(); }
    }
    // Startet die App laufend neu, würde sie das Gerät blockieren – dann erst kurz warten
    async void Restart() {
      if ((DateTime.Now - started).TotalSeconds < 60) await Task.Delay(30000);
      Program.Restart();
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs a) {
      Dictionary<string, object> m;
      try { m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(a.TryGetWebMessageAsString()); } catch { return; }
      if (m == null || !m.ContainsKey("cmd")) return;
      var cmd = m["cmd"] as string;
      if (cmd == "menu") { UI(() => ShowSettings(false)); return; }
      if (Origin(a.Source) != Origin(cfg.Url)) return;
      if (cmd == "screenOn") SetScreen(true);
      else if (cmd == "screenOff") SetScreen(false);
      else if (cmd == "brightness") SetBrightness(Convert.ToInt32(m["value"]));
      else if (cmd == "touch") lastActive = DateTime.Now;
      else if (cmd == "hello") TellBrightness();
      else if (cmd == "ready") Ready();
      else if (cmd == "update") { var x = m["value"] as string; if (x == "check") LookNow(); else if (x == "install") UpdateNow(false); else if (x == "state") SetState(state, percent); }
      else if (cmd == "reload") UI(Home);
      else if (cmd == "article") {
        var v = m["value"] as Dictionary<string, object>;
        if (v != null && IsWeb(v["url"] as string)) UI(() => OpenArticle((string)v["url"], v["source"] as string, false));
      }
      else if (cmd == "claude") UI(() => OpenArticle(Claude + "/new", "Claude", true));
      else if (cmd == "chatgpt") UI(() => OpenArticle(Gpt + "/", "ChatGPT", true));
    }

    // ── Artikel lesen ── eigener Browser über der Anzeige, ohne Zugriff auf die Funktionen von WandKiosk
    const string Claude = "https://claude.ai", Gpt = "https://chatgpt.com";
    // ── Vorladen ── Ein Sprachchat braucht Sekunden zum Laden. Deshalb steht er unsichtbar hinter der Anzeige bereit,
    // ohne Mikrofon, und beginnt erst beim Antippen zu sprechen. Nur Dienste, bei denen schon jemand war.
    class Spare { public Panel Box; public WebView2 View; public Action Paint; public bool Loaded; public DateTime At = DateTime.Now; }
    readonly Dictionary<string, Spare> spare = new Dictionary<string, Spare>();
    DateTime spareNext = DateTime.MinValue; string lastTalk = "ChatGPT"; bool preparing, tight;
    static ulong FreeMb() { var m = new MemStatus(); return GlobalMemoryStatusEx(m) ? m.avail >> 20 : 0; }
    void DropSpare(string source) {
      Spare x; if (!spare.TryGetValue(source, out x)) return;
      spare.Remove(source); Controls.Remove(x.Box); x.Box.Dispose();
    }
    void DropSpare() { foreach (var k in new List<string>(spare.Keys)) DropSpare(k); spareNext = DateTime.Now.AddSeconds(10); }
    async void Prepare() {
      if (preparing || env == null || web == null || web.CoreWebView2 == null || !ready || updating || leaving || dialogOpen || reader != null || !screenOn || DateTime.Now < spareNext) return;
      preparing = true;
      try {
        foreach (var k in new List<string>(spare.Keys)) {
          var age = (DateTime.Now - spare[k].At).TotalMinutes;
          // Veraltet, hängengeblieben oder nicht mehr gewünscht
          if (age > 180 || (!spare[k].Loaded && age > 2) || (k == "Claude" && !cfg.Developer)) DropSpare(k);
          else if (!spare[k].Loaded) return; // eins nach dem anderen
        }
        var free = FreeMb();
        if (free < 300 && spare.Count > 0) { Config.Log("Vorladen: Speicher knapp"); DropSpare(); spareNext = DateTime.Now.AddMinutes(10); return; }
        foreach (var k in lastTalk == "Claude" ? new[] { "Claude", "ChatGPT" } : new[] { "ChatGPT", "Claude" }) {
          if (spare.ContainsKey(k) || (k == "Claude" && !cfg.Developer)) continue;
          if (free < 700) { if (!tight) Config.Log("Vorladen: nur " + free + " MB Speicher frei"); tight = true; break; }
          var url = k == "Claude" ? Claude + "/new" : Gpt + "/";
          if ((await web.CoreWebView2.CookieManager.GetCookiesAsync(url)).Count == 0) continue;
          if (reader != null || updating || leaving || dialogOpen) return;
          Config.Log("Vorladen: " + k + ", " + free + " MB Speicher frei"); tight = false; OpenArticle(url, k, true, true); return;
        }
        spareNext = DateTime.Now.AddMinutes(1);
      } catch (Exception x) { Config.Log("Vorladen: " + x.Message); spareNext = DateTime.Now.AddMinutes(5); }
      finally { preparing = false; }
    }
    static void Wake(WebView2 w) { if (w.CoreWebView2 != null) w.CoreWebView2.PostWebMessageAsJson("{\"offen\":true}"); }
    async void OpenArticle(string url, string source, bool talk, bool ahead = false) {
      if (reader != null || env == null || dialogOpen) return;
      if (!ahead) { lastActive = readAt = DateTime.Now; readMinutes = talk ? 10 : 5; }
      Spare had;
      if (talk && !ahead) {
        lastTalk = source;
        if (spare.TryGetValue(source, out had)) {
          spare.Remove(source); reader = had.Box; had.Paint(); had.View.Visible = true; had.Box.BringToFront();
          if (black.Visible) black.BringToFront();
          Config.Log(source + ": vorgeladen geöffnet");
          if (had.View.CoreWebView2 != null) { page = had.View; page.CoreWebView2.IsMuted = false; TellPresent(); Wake(page); }
          return;
        }
      }
      var home = Origin(url); // bei einem Sprachchat: nur diese Seite bekommt das Mikrofon
      var box = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(12, 32, 43) };
      var bar = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Color.FromArgb(12, 32, 43) };
      var info = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(244, 247, 248), Font = new Font("Segoe UI", 14f), TextAlign = ContentAlignment.MiddleCenter, Text = "Wird geladen …" };
      Func<string, DockStyle, Color, Color, Button> btn = (t, d, b, f) => {
        var x = new Button { Text = t, Dock = d, Width = 190, FlatStyle = FlatStyle.Flat, BackColor = b, ForeColor = f, Font = new Font("Segoe UI", 15f), TabStop = false };
        x.FlatAppearance.BorderSize = 0; x.FlatAppearance.MouseDownBackColor = Color.White; return x;
      };
      var close = btn("\uE72B", DockStyle.Left, Color.FromArgb(255, 194, 71), Color.FromArgb(28, 22, 4));
      close.Width = 96; close.Font = new Font("Segoe MDL2 Assets", 20f); close.AccessibleName = "Zurück";
      // Lautsprecher-Symbol aus der Windows-Symbolschrift: E767 = Ton an, E74F = stumm
      var sound = btn("\uE767", DockStyle.Right, Color.FromArgb(33, 53, 64), Color.FromArgb(244, 247, 248));
      sound.Width = 96; sound.Font = new Font("Segoe MDL2 Assets", 20f); sound.AccessibleName = "Ton aus";
      // Anmeldefenster (z. B. "Mit Google anmelden"): liegt über der Seite, "Zurück" schließt zuerst nur dieses
      WebView2 popup = null;
      Action closePopup = () => { if (popup == null) return; var p = popup; popup = null; box.Controls.Remove(p); p.Dispose(); };
      close.Click += (s, e) => { if (popup != null) closePopup(); else CloseArticle(); };
      bar.Controls.Add(info); bar.Controls.Add(close); bar.Controls.Add(sound);
      Button again = null; Action paint = () => { };
      if (talk) {
        // Gesichtserkennung an/aus, gilt für Claude und ChatGPT und bleibt gespeichert
        var face = btn("", DockStyle.Right, Color.FromArgb(33, 53, 64), Color.FromArgb(244, 247, 248));
        face.Width = 270;
        paint = () => { face.Visible = cfg.Motion; face.Text = "Gesichtserkennung " + (cfg.FaceMute ? "an" : "aus"); face.ForeColor = cfg.FaceMute ? Color.FromArgb(255, 194, 71) : Color.FromArgb(244, 247, 248); };
        face.Click += (s, e) => {
          cfg.FaceMute = !cfg.FaceMute; paint(); TellPresent(); lastActive = readAt = DateTime.Now;
          Config.Log("Gesichtserkennung im Sprachchat " + (cfg.FaceMute ? "an" : "aus"));
          try { cfg.Save(); } catch (Exception x) { Config.Log("Speichern: " + x.Message); }
        };
        paint(); bar.Controls.Add(face);
        // E72C = Neu laden
        again = btn("\uE72C", DockStyle.Right, Color.FromArgb(33, 53, 64), Color.FromArgb(244, 247, 248));
        again.Width = 96; again.Font = new Font("Segoe MDL2 Assets", 20f); again.AccessibleName = "Neu laden"; bar.Controls.Add(again);
      }
      var w = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
      box.Controls.Add(w); box.Controls.Add(bar); Controls.Add(box);
      Spare mine = null;
      if (ahead) { spare[source] = mine = new Spare { Box = box, View = w, Paint = paint }; box.SendToBack(); }
      else { reader = box; box.BringToFront(); if (black.Visible) black.BringToFront(); }
      Func<bool> waiting = () => { Spare x; return mine != null && spare.TryGetValue(source, out x) && x == mine; };
      Func<bool> open = () => reader == box;
      try {
        await w.EnsureCoreWebView2Async(env);
        if (!open() && !waiting()) return;
        if (open()) page = w;
        var c = w.CoreWebView2; var o = c.Settings;
        o.AreDefaultContextMenusEnabled = false; o.AreDevToolsEnabled = false; o.IsStatusBarEnabled = false; o.AreHostObjectsAllowed = false;
        o.AreDefaultScriptDialogsEnabled = false; o.IsPasswordAutosaveEnabled = false; o.IsGeneralAutofillEnabled = false;
        o.IsPinchZoomEnabled = false; o.IsSwipeNavigationEnabled = false;
        w.ZoomFactor = talk ? 1.1 : 1.25;
        sound.Click += (s, e) => { c.IsMuted = !c.IsMuted; sound.Text = c.IsMuted ? "\uE74F" : "\uE767"; sound.AccessibleName = c.IsMuted ? "Ton an" : "Ton aus"; };
        // Mikrofon nur für Claude, und nur solange dieses Fenster offen ist
        c.PermissionRequested += (s, e) => { if (!open()) e.SavesInProfile = false; e.State = open() && talk && e.PermissionKind == CoreWebView2PermissionKind.Microphone && Origin(e.Uri) == home ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny; };
        c.DownloadStarting += (s, e) => e.Cancel = true;
        // Ein Anmeldefenster braucht die Verbindung zur Seite, die es geöffnet hat. Im selben Fenster bliebe es weiß.
        c.NewWindowRequested += async (s, e) => {
          e.Handled = true;
          if (!e.IsUserInitiated || !open()) return;
          if (!talk) { if (IsWeb(e.Uri)) c.Navigate(e.Uri); return; }
          var wait = e.GetDeferral();
          try {
            closePopup();
            var p = popup = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
            box.Controls.Add(p); p.BringToFront();
            await p.EnsureCoreWebView2Async(env);
            if (popup != p || reader != box) return;
            var pc = p.CoreWebView2; var po = pc.Settings;
            po.AreDefaultContextMenusEnabled = false; po.AreDevToolsEnabled = false; po.AreHostObjectsAllowed = false;
            po.IsPasswordAutosaveEnabled = false; po.IsGeneralAutofillEnabled = false;
            p.ZoomFactor = 1.1;
            pc.PermissionRequested += (s2, e2) => e2.State = CoreWebView2PermissionState.Deny;
            pc.DownloadStarting += (s2, e2) => e2.Cancel = true;
            pc.NavigationStarting += (s2, e2) => { if (Origin(e2.Uri) == Origin(cfg.Url) || !(IsWeb(e2.Uri) || e2.Uri.StartsWith("about:"))) e2.Cancel = true; else { lastActive = readAt = DateTime.Now; Config.Log(source + ", Anmeldefenster: " + Origin(e2.Uri)); } };
            pc.WindowCloseRequested += (s2, e2) => UI(closePopup);
            e.NewWindow = pc;
          } catch (Exception x) { Config.Log("Anmeldefenster: " + x.Message); closePopup(); }
          finally { wait.Complete(); }
        };
        if (again != null) again.Click += (s, e) => { closePopup(); c.Navigate(url); };
        // Nur Webseiten, und nie zurück in Home Assistant
        c.NavigationStarting += (s, e) => { if (!IsWeb(e.Uri) || Origin(e.Uri) == Origin(cfg.Url)) e.Cancel = true; };
        c.DOMContentLoaded += (s, e) => { if (ahead && open()) Wake(w); };
        c.NavigationCompleted += (s, e) => {
          if (talk && open()) { TellPresent(); if (ahead) Wake(w); }
          if (waiting()) {
            if (!e.IsSuccess) { UI(() => { if (waiting()) { DropSpare(source); spareNext = DateTime.Now.AddMinutes(2); } }); return; }
            // Erst fertig aufbauen lassen, dann ausblenden: spart Rechenzeit, bis jemand tippt
            Later(async () => { await Task.Delay(8000); if (waiting()) { mine.Loaded = true; w.Visible = false; } });
          }
          if (talk) Config.Log(source + ": " + Origin(c.Source) + (e.IsSuccess ? " geladen" : " Fehler " + e.WebErrorStatus));
          if (e.IsSuccess) info.Text = talk && Origin(c.Source) != home ? Origin(c.Source) : source; else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) info.Text = talk ? source + " ist gerade nicht erreichbar" : "Der Artikel lässt sich gerade nicht laden"; };
        c.ProcessFailed += (s, e) => UI(() => { if (open()) CloseArticle(); else if (waiting()) { DropSpare(source); spareNext = DateTime.Now.AddMinutes(5); } });
        // Nachrichten aus der Seite: Es liest noch jemand, oder der Sprachchat soll jetzt zuhören
        c.WebMessageReceived += async (s, e) => {
          if (!open()) return; // eine wartende Seite zählt nicht als Benutzung
          lastActive = readAt = DateTime.Now;
          if (!talk || Origin(c.Source) != home) return;
          var msg = e.TryGetWebMessageAsString() ?? "";
          if ((msg.StartsWith("mikro ") || msg.StartsWith("stand ")) && msg.Length < 250) Config.Log(source + ", " + msg);
          if (msg != "sprechen") return;
          Config.Log(source + ": starte Aufnahme");
          // Ein echter Tastendruck auf das Symbol (es hat den Fokus): gilt für die Seite wie ein Antippen
          try {
            w.Focus();
            const string key = "\"key\":\"Enter\",\"code\":\"Enter\",\"windowsVirtualKeyCode\":13,\"nativeVirtualKeyCode\":13";
            await c.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\",\"text\":\"\\r\"," + key + "}");
            await c.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\"," + key + "}");
          }
          catch (Exception x) { Config.Log("Zuhören: " + x.Message); }
        };
        await c.AddScriptToExecuteOnDocumentCreatedAsync(Resource("article.js").Replace("__TALK__", talk ? "true" : "false").Replace("__WARM__", ahead ? "true" : "false"));
        if (open() || waiting()) c.Navigate(url);
      } catch (Exception x) { Config.Log("Artikel: " + x.Message); if (open()) CloseArticle(); else if (waiting()) { DropSpare(source); spareNext = DateTime.Now.AddMinutes(5); } }
    }
    void CloseArticle() {
      if (reader == null) return;
      var box = reader; reader = null; page = null;
      Controls.Remove(box); box.Dispose(); spareNext = DateTime.Now.AddSeconds(2);
      lastActive = DateTime.Now;
      if (web != null && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson("{\"articleClosed\":true}");
    }

    // ── Bildschirm ──
    void SetScreen(bool on) {
      if (on) lastActive = DateTime.Now;
      if (on == screenOn) return;
      screenOn = on; screenChanged = DateTime.Now; black.Visible = !on;
      if (!on) { CloseArticle(); black.BringToFront(); }
      Backlight(on ? cfg.Brightness : 0);
    }
    void SetBrightness(int v) {
      cfg.Brightness = Math.Max(0, Math.Min(255, v));
      try { cfg.Save(); } catch (Exception x) { Config.Log("Speichern: " + x.Message); }
      if (screenOn) Backlight(cfg.Brightness);
      TellBrightness();
    }
    void TellBrightness() { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsJson("{\"brightness\":" + cfg.Brightness + "}"); }
    static readonly object light = new object(); static int wanted;
    static void Backlight(int v) {
      wanted = v;
      Task.Run(() => { lock (light) {
        try {
          using (var q = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
            foreach (ManagementObject o in q.Get()) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)Math.Round(wanted / 2.55) });
        } catch (Exception e) { Config.Log("Helligkeit: " + e.Message); }
      } });
    }

    // ── Einstellungen ──
    bool ShowSettings(bool first) {
      if (dialogOpen) return false;
      dialogOpen = true;
      try {
        SetScreen(true);
        using (var f = new SettingsForm(cfg, LanAddress(), first)) {
          f.ShowDialog(this);
          if (f.Choice == "exit" || (first && f.Choice != "save")) { Close(); return false; }
          if (f.Choice == "reload") Home();
          if (f.Choice == "update") UI(() => UpdateNow(true));
          if (f.Choice == "save") {
            f.Apply(cfg); cfg.Save(); Autostart(cfg.Autostart);
            if (web != null && web.CoreWebView2 != null) ApplyAndLoad();
          }
          return true;
        }
      } finally { dialogOpen = false; lastActive = DateTime.Now; }
    }
    async void ApplyAndLoad() { await InstallBridge(); Home(); await Camera(); }
    static void Autostart(bool on) {
      try { using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) {
        if (on) k.SetValue("WandKiosk", "\"" + Application.ExecutablePath + "\""); else k.DeleteValue("WandKiosk", false);
      } } catch (Exception e) { Config.Log("Autostart: " + e.Message); }
    }
    static string LanAddress() {
      foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up && x.GetIPProperties().GatewayAddresses.Count > 0))
        foreach (var a in n.GetIPProperties().UnicastAddresses) if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
      return "(kein Netzwerk)";
    }
    protected override void OnFormClosed(FormClosedEventArgs e) {
      if (api != null) api.Stop();
      if (!screenOn && !leaving) Backlight(cfg.Brightness);
      SetThreadExecutionState(0x80000000u); base.OnFormClosed(e);
    }

    // ── Schnittstelle für Home Assistant ──
    string IKiosk.Password { get { return cfg.Password; } }
    Dictionary<string, object> IKiosk.DeviceInfo(IPAddress local) {
      var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)));
      var mac = nic == null ? "" : string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("x2")));
      var p = SystemInformation.PowerStatus; var mem = new MemStatus(); GlobalMemoryStatusEx(mem);
      var disk = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
      var d = new Dictionary<string, object> {
        { "deviceID", cfg.DeviceId }, { "deviceName", cfg.Name }, { "deviceManufacturer", "Lenovo" }, { "deviceModel", "WandKiosk (Windows)" },
        { "appVersionName", Short(uiVersion) }, { "Mac", mac }, { "ip4", local.ToString() }, { "hostname4", local.ToString() },
        { "plugged", p.PowerLineStatus == PowerLineStatus.Online }, { "screenOn", screenOn },
        { "kioskMode", true }, { "kioskLocked", false }, { "maintenanceMode", false }, { "isInScreensaver", false }, { "isDeviceAdmin", false },
        { "currentPage", OnUI(() => web != null && web.CoreWebView2 != null ? web.CoreWebView2.Source : "") },
        { "startUrl", cfg.Url },
        { "ramFreeMemory", (long)mem.avail }, { "ramTotalMemory", (long)mem.total },
        { "internalStorageFreeSpace", disk.AvailableFreeSpace }, { "internalStorageTotalSpace", disk.TotalSize },
      };
      if (p.BatteryLifePercent <= 1f) d["batteryLevel"] = (int)Math.Round(p.BatteryLifePercent * 100);
      return d;
    }
    Dictionary<string, object> IKiosk.Settings() {
      return new Dictionary<string, object> { { "screenBrightness", cfg.Brightness.ToString() }, { "startURL", cfg.Url }, { "mqttEnabled", false }, { "motionDetection", cfg.Motion } };
    }
    byte[] IKiosk.Screenshot() {
      var ms = new MemoryStream();
      var t = OnUI(() => { if (web == null || web.CoreWebView2 == null) throw new InvalidOperationException("Anzeige noch nicht bereit"); return web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms); });
      if (!t.Wait(8000)) throw new TimeoutException("Screenshot dauert zu lange");
      return ms.ToArray();
    }
    byte[] IKiosk.Camshot() {
      var t = OnUI(() => { if (cam == null || !camReady) throw new InvalidOperationException("Kamera ist aus"); return cam.CoreWebView2.ExecuteScriptAsync("shot()"); });
      if (!t.Wait(8000)) throw new TimeoutException("Kamerabild dauert zu lange");
      return Convert.FromBase64String(new JavaScriptSerializer { MaxJsonLength = 20000000 }.Deserialize<string>(t.Result));
    }
    bool IKiosk.Command(string cmd, IDictionary<string, string> a) {
      Func<string, string> arg = k => a.ContainsKey(k) ? a[k] : "";
      int n;
      switch (cmd) {
        case "screenOn": OnUI(() => { SetScreen(true); return 0; }); return true;
        case "screenOff": OnUI(() => { SetScreen(false); return 0; }); return true;
        case "setStringSetting":
          if (arg("key") != "screenBrightness" || !int.TryParse(arg("value"), out n)) return false;
          OnUI(() => { SetBrightness(n); return 0; }); return true;
        case "setBooleanSetting":
          bool on; if (arg("key") != "motionDetection" || !bool.TryParse(arg("value"), out on)) return false;
          OnUI(() => { cfg.Motion = on; cfg.Save(); var _ = Camera(); return 0; }); return true;
        case "triggerMotion": UI(() => Motion(true)); return true;
        case "loadStartUrl": UI(Home); return true;
        case "refreshTab": UI(() => { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.Reload(); }); return true;
        case "loadUrl": if (!IsWeb(arg("url"))) return false; UI(() => { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.Navigate(arg("url")); }); return true;
        case "clearCache": UI(() => { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.clearBrowserCache", "{}"); }); return true;
        case "toForeground": UI(() => { WindowState = FormWindowState.Normal; Bounds = Screen.PrimaryScreen.Bounds; Activate(); SetForegroundWindow(Handle); }); return true;
        case "toBackground": UI(() => WindowState = FormWindowState.Minimized); return true;
        case "restartApp": Later(Program.Restart); return true;
        case "rebootDevice": Later(() => Process.Start("shutdown", "/r /t 3")); return true;
        case "setAudioVolume": if (!int.TryParse(arg("level"), out n)) return false; volume = Math.Max(0, Math.Min(100, n)); Script("if(window.__snd)window.__snd.volume=" + Vol()); return true;
        case "playSound": if (!IsWeb(arg("url"))) return false; Script("window.__snd&&window.__snd.pause();window.__snd=new Audio(" + Js(arg("url")) + ");window.__snd.volume=" + Vol() + ";window.__snd.play()"); return true;
        case "stopSound": Script("window.__snd&&window.__snd.pause()"); return true;
        case "textToSpeech": Script("(()=>{const u=new SpeechSynthesisUtterance(" + Js(arg("text")) + ");u.lang='de-DE';u.volume=" + Vol() + ";speechSynthesis.speak(u)})()"); return true;
        case "stopTextToSpeech": Script("speechSynthesis.cancel()"); return true;
      }
      return false;
    }
    void Later(Action a) { UI(async () => { await Task.Delay(500); a(); }); }
    string Vol() { return (volume / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture); }
    static string Js(string s) { return new JavaScriptSerializer().Serialize(s); }
    void Script(string js) { UI(() => { if (web != null && web.CoreWebView2 != null) web.CoreWebView2.ExecuteScriptAsync(js); }); }
  }
}
