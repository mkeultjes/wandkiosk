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
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2", FrameworkDisplayName = ".NET Framework 4.7.2")]

namespace WandKiosk {
  static class Program {
    static Mutex mutex;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args) {
      bool restart = args.Contains("--restart");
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
    static string pending;
    public static Updater NewUpdater() { return new Updater(Updater.Source, Path.Combine(Config.Dir, "update"), Version); }
    public static void InstallUpdate(string fresh, string version) { NewUpdater().Swap(Exe, fresh); pending = version; Application.Exit(); }
    static void FinishUpdate() {
      var u = NewUpdater(); Process p = null;
      try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
      try {
        p = Process.Start(new ProcessStartInfo(Exe, "--restart") { UseShellExecute = false });
        if (u.WaitHealthy(pending, 120, () => !p.HasExited)) { Config.Log("Update auf " + pending + " erfolgreich"); return; }
      } catch (Exception e) { Config.Log("Update: " + e.Message); }
      Config.Log("Version " + pending + " startet nicht richtig, zurück auf " + Version);
      try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception e) { Config.Log("Update: " + e.Message); }
      try { u.Rollback(Exe, pending); } catch (Exception e) { Config.Log("Rückkehr: " + e); return; }
      Process.Start(new ProcessStartInfo(Exe, "--restart") { UseShellExecute = false });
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
    readonly System.Windows.Forms.Timer updates = new System.Windows.Forms.Timer { Interval = 30 * 60000 };
    bool updating; DateTime lastCheck = DateTime.MinValue;
    const string CamHost = "kamera.wandkiosk"; WebView2 cam; CoreWebView2Environment env; volatile bool camReady;
    DateTime lastActive = DateTime.Now, screenChanged = DateTime.MinValue;
    Panel reader; DateTime readAt;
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
      Controls.Add(black); Controls.Add(offline);
      retry.Tick += (s, e) => { retry.Stop(); Home(); };
      idle.Tick += (s, e) => { if (reader != null && (DateTime.Now - readAt).TotalMinutes >= 5) CloseArticle(); };
      idle.Tick += (s, e) => { if (cfg.Motion && camReady && cfg.OffMinutes > 0 && screenOn && !dialogOpen && (DateTime.Now - lastActive).TotalMinutes >= cfg.OffMinutes) SetScreen(false); };
      idle.Start();
      updates.Tick += (s, e) => { if (cfg.AutoUpdate && DateTime.Now.Hour >= 3 && DateTime.Now.Hour < 5 && (DateTime.Now - lastCheck).TotalHours > 12) { lastCheck = DateTime.Now; UpdateNow(false); } };
      updates.Start();
      SystemEvents.DisplaySettingsChanged += (s, e) => UI(() => Bounds = Screen.PrimaryScreen.Bounds);
      SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) UI(() => { KeepAwake(); SetScreen(true); Home(); }); };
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
      Backlight(cfg.Brightness);
      try { api = new ApiServer(this, Port, Config.Log); api.Start(); }
      catch (Exception x) { Config.Log("Schnittstelle startet nicht: " + x.Message); }
      try { await StartWeb(); Healthy(); }
      catch (WebView2RuntimeNotFoundException) { ShowOffline("Die Edge-WebView2-Laufzeit fehlt.\nBitte von Microsoft installieren und WandKiosk neu starten:\ngo.microsoft.com/fwlink/p/?LinkId=2124703", false); }
      catch (Exception x) { Config.Log("WebView2: " + x); ShowOffline("Die Anzeige konnte nicht starten:\n" + x.Message, false); }
    }

    async void Healthy() { await Task.Delay(15000); try { Program.NewUpdater().ReportHealthy(); } catch (Exception x) { Config.Log("Update: " + x.Message); } }
    async void UpdateNow(bool ask) {
      if (updating) return;
      updating = true;
      try {
        var u = Program.NewUpdater();
        var r = await Task.Run(() => u.Check());
        if (r == null) { if (ask) MessageBox.Show(this, "Du hast die neueste Version (" + Program.Version.ToString(2) + ").", "WandKiosk"); return; }
        var f = await Task.Run(() => u.Download(r));
        if (dialogOpen) return;
        Config.Log("Update auf " + r.version + " wird installiert");
        Program.InstallUpdate(f, r.version);
      } catch (Exception x) {
        Config.Log("Update: " + x.Message);
        if (ask) MessageBox.Show(this, "Das Update hat nicht geklappt:\n" + x.Message, "WandKiosk");
      } finally { updating = false; }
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
      await InstallBridge();
      Home();
      await Camera();
    }

    // ── Kamera ── eigene kleine Seite hinter der Anzeige, läuft nur, wenn eingeschaltet
    async Task Camera() {
      if (env == null) return;
      if (!cfg.Motion) { if (cam != null) { Controls.Remove(cam); cam.Dispose(); cam = null; } camReady = false; return; }
      if (cam != null) return;
      lastActive = DateTime.Now;
      try {
        var dir = Path.Combine(Config.Dir, "kamera"); Directory.CreateDirectory(dir);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("cam.html")) using (var o = File.Create(Path.Combine(dir, "cam.html"))) s.CopyTo(o);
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
          else if (cmd == "camReady") { camReady = true; lastActive = DateTime.Now; Config.Log("Kamera: " + m["value"]); }
          else if (cmd == "camError") { camReady = false; Config.Log("Kamera: " + m["value"]); SetScreen(true); }
        };
        c.ProcessFailed += (o, a) => { if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) UI(() => { camReady = false; c.Reload(); }); };
        c.Navigate("https://" + CamHost + "/cam.html");
      } catch (Exception e) { Config.Log("Kamera: " + e.Message); }
    }
    // Direkt nach dem Umschalten ändert der Bildschirm selbst das Licht, und wer ihn ausschaltet, geht gerade weg
    void Motion(bool force) {
      if (!force && (DateTime.Now - screenChanged).TotalSeconds < (screenOn ? 3 : 10)) return;
      SetScreen(true);
    }

    async Task InstallBridge() {
      var c = web.CoreWebView2; var j = new JavaScriptSerializer();
      if (scriptId != null) c.RemoveScriptToExecuteOnDocumentCreated(scriptId);
      string js; using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("bridge.js"))) js = r.ReadToEnd();
      js = js.Replace("__ORIGIN__", j.Serialize(Origin(cfg.Url))).Replace("__LEVEL__", cfg.Brightness.ToString())
             .Replace("__ID__", j.Serialize(cfg.DeviceId)).Replace("__NAME__", j.Serialize(cfg.Name));
      scriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(js);
    }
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
      else if (cmd == "article") {
        var v = m["value"] as Dictionary<string, object>;
        if (v != null && IsWeb(v["url"] as string)) UI(() => OpenArticle((string)v["url"], v["source"] as string));
      }
    }

    // ── Artikel lesen ── eigener Browser über der Anzeige, ohne Zugriff auf die Funktionen von WandKiosk
    async void OpenArticle(string url, string source) {
      if (reader != null || env == null || dialogOpen) return;
      lastActive = readAt = DateTime.Now;
      var box = reader = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(12, 32, 43) };
      var bar = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Color.FromArgb(12, 32, 43) };
      var info = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(244, 247, 248), Font = new Font("Segoe UI", 14f), TextAlign = ContentAlignment.MiddleCenter, Text = "Wird geladen …" };
      Func<string, DockStyle, Color, Color, Button> btn = (t, d, b, f) => {
        var x = new Button { Text = t, Dock = d, Width = 190, FlatStyle = FlatStyle.Flat, BackColor = b, ForeColor = f, Font = new Font("Segoe UI", 15f), TabStop = false };
        x.FlatAppearance.BorderSize = 0; x.FlatAppearance.MouseDownBackColor = Color.White; return x;
      };
      var close = btn("‹  Zurück", DockStyle.Left, Color.FromArgb(255, 194, 71), Color.FromArgb(28, 22, 4));
      var sound = btn("Ton an", DockStyle.Right, Color.FromArgb(33, 53, 64), Color.FromArgb(244, 247, 248));
      close.Click += (s, e) => CloseArticle();
      bar.Controls.Add(info); bar.Controls.Add(close); bar.Controls.Add(sound);
      var w = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
      box.Controls.Add(w); box.Controls.Add(bar); Controls.Add(box); box.BringToFront();
      if (black.Visible) black.BringToFront();
      try {
        await w.EnsureCoreWebView2Async(env);
        if (reader != box) return;
        var c = w.CoreWebView2; var o = c.Settings;
        o.AreDefaultContextMenusEnabled = false; o.AreDevToolsEnabled = false; o.IsStatusBarEnabled = false; o.AreHostObjectsAllowed = false;
        o.AreDefaultScriptDialogsEnabled = false; o.IsPasswordAutosaveEnabled = false; o.IsGeneralAutofillEnabled = false;
        o.IsPinchZoomEnabled = false; o.IsSwipeNavigationEnabled = false;
        c.IsMuted = true; w.ZoomFactor = 1.25;
        sound.Click += (s, e) => { c.IsMuted = !c.IsMuted; sound.Text = c.IsMuted ? "Ton an" : "Ton aus"; };
        c.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
        c.DownloadStarting += (s, e) => e.Cancel = true;
        c.NewWindowRequested += (s, e) => { e.Handled = true; if (e.IsUserInitiated && IsWeb(e.Uri)) c.Navigate(e.Uri); };
        // Nur Webseiten, und nie zurück in Home Assistant
        c.NavigationStarting += (s, e) => { if (!IsWeb(e.Uri) || Origin(e.Uri) == Origin(cfg.Url)) e.Cancel = true; };
        c.NavigationCompleted += (s, e) => { if (e.IsSuccess) info.Text = source; else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) info.Text = "Der Artikel lässt sich gerade nicht laden"; };
        c.ProcessFailed += (s, e) => UI(CloseArticle);
        // Einzige Nachricht aus dem Artikel: Es liest noch jemand
        c.WebMessageReceived += (s, e) => { lastActive = readAt = DateTime.Now; };
        await c.AddScriptToExecuteOnDocumentCreatedAsync("(()=>{let t=0;for(const k of ['pointerdown','touchmove','wheel'])window.addEventListener(k,()=>{if(Date.now()-t>5000){t=Date.now();window.chrome.webview.postMessage('lesen')}},{capture:true,passive:true})})()");
        if (reader == box) c.Navigate(url);
      } catch (Exception x) { Config.Log("Artikel: " + x.Message); if (reader == box) CloseArticle(); }
    }
    void CloseArticle() {
      if (reader == null) return;
      var box = reader; reader = null;
      Controls.Remove(box); box.Dispose();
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
      if (!screenOn) Backlight(cfg.Brightness);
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
        { "appVersionName", Program.Version.ToString(3) }, { "Mac", mac }, { "ip4", local.ToString() }, { "hostname4", local.ToString() },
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
