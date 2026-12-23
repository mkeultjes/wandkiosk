// Fernsteuerung im Format der Fully-Kiosk-REST-Schnittstelle (Port 2323),
// damit die eingebaute Fully-Integration von Home Assistant das Gerät steuern kann.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace WandKiosk {
  public interface IKiosk {
    string Password { get; }
    Dictionary<string, object> DeviceInfo(IPAddress local);
    Dictionary<string, object> Settings();
    byte[] Screenshot();
    byte[] Camshot();
    /// <summary>false = Befehl wird nicht unterstützt</summary>
    bool Command(string cmd, IDictionary<string, string> args);
  }

  public class ApiServer {
    readonly IKiosk kiosk; readonly int port; readonly Action<string> log;
    TcpListener listener;
    public ApiServer(IKiosk kiosk, int port, Action<string> log) { this.kiosk = kiosk; this.port = port; this.log = log; }

    public void Start() {
      listener = new TcpListener(IPAddress.Any, port);
      listener.Start();
      new Thread(Loop) { IsBackground = true, Name = "api" }.Start();
    }
    public void Stop() { try { if (listener != null) listener.Stop(); } catch { } }

    void Loop() {
      while (true) {
        TcpClient c;
        try { c = listener.AcceptTcpClient(); }
        catch (Exception) { return; }
        ThreadPool.QueueUserWorkItem(_ => { try { using (c) Serve(c); } catch (Exception e) { log("API: " + e.Message); } });
      }
    }

    void Serve(TcpClient c) {
      c.ReceiveTimeout = 5000; c.SendTimeout = 10000;
      var s = c.GetStream();
      var head = ReadHead(s);
      if (head == null) return;
      var parts = head.Split('\n')[0].Trim().Split(' ');
      if (parts.Length < 2 || parts[0] != "GET") { Send(s, 405, "text/plain", Encoding.UTF8.GetBytes("GET only")); return; }
      var args = Query(parts[1]);
      string cmd, pw;
      args.TryGetValue("cmd", out cmd); args.TryGetValue("password", out pw);
      if (!Same(pw ?? "", kiosk.Password)) { Thread.Sleep(500); Json(s, Status(false, "Please login")); return; }
      try {
        switch (cmd) {
          case null: case "": Json(s, Status(false, "No command")); break;
          case "deviceInfo": Json(s, kiosk.DeviceInfo(((IPEndPoint)c.Client.LocalEndPoint).Address)); break;
          case "listSettings": Json(s, kiosk.Settings()); break;
          case "getScreenshot": Send(s, 200, "image/png", kiosk.Screenshot()); break;
          case "getCamshot": Send(s, 200, "image/jpeg", kiosk.Camshot()); break;
          default: Json(s, kiosk.Command(cmd, args) ? Status(true, "OK") : Status(false, "Not supported: " + cmd)); break;
        }
      } catch (IOException) { throw; }
      catch (Exception e) { log("API " + cmd + ": " + e.Message); Json(s, Status(false, e.Message)); }
    }

    static string ReadHead(Stream s) {
      var sb = new StringBuilder(); var b = new byte[2048];
      while (sb.Length < 16384) {
        int n = s.Read(b, 0, b.Length);
        if (n <= 0) return null;
        sb.Append(Encoding.ASCII.GetString(b, 0, n));
        if (sb.ToString().Contains("\r\n\r\n")) return sb.ToString();
      }
      return null;
    }
    static Dictionary<string, string> Query(string target) {
      var d = new Dictionary<string, string>(); int q = target.IndexOf('?');
      if (q < 0) return d;
      foreach (var p in target.Substring(q + 1).Split('&')) {
        int e = p.IndexOf('='); if (e < 1) continue;
        d[Dec(p.Substring(0, e))] = Dec(p.Substring(e + 1));
      }
      return d;
    }
    static string Dec(string v) { return Uri.UnescapeDataString(v.Replace('+', ' ')); }
    static bool Same(string a, string b) {
      if (string.IsNullOrEmpty(b)) return false;
      int d = a.Length ^ b.Length;
      for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i % b.Length];
      return d == 0;
    }
    static Dictionary<string, object> Status(bool ok, string text) {
      return new Dictionary<string, object> { { "status", ok ? "OK" : "Error" }, { "statustext", text } };
    }
    static void Json(Stream s, object o) { Send(s, 200, "application/json", Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(o))); }
    static void Send(Stream s, int code, string type, byte[] body) {
      var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Error") + "\r\nContent-Type: " + type +
        "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
      s.Write(h, 0, h.Length); s.Write(body, 0, body.Length); s.Flush();
    }
  }
}
