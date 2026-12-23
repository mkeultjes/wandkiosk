(() => {
  const send = (cmd, value) => window.chrome.webview.postMessage(JSON.stringify({ cmd, value }));
  // Einstellungen: fünfmal schnell in die Ecke oben links tippen
  let taps = [], touched = 0;
  window.addEventListener("pointerdown", (e) => {
    if (Date.now() - touched > 5000) { touched = Date.now(); send("touch"); }
    if (e.clientX > 90 || e.clientY > 90) { taps = []; return; }
    const now = Date.now();
    taps = taps.filter((t) => now - t < 3000).concat(now);
    if (taps.length >= 5) { taps = []; send("menu"); }
  }, true);
  // Bildschirmfunktionen nur für die eingestellte Startseite
  if (window.top !== window || location.origin !== __ORIGIN__) return;
  let level = __LEVEL__;
  window.chrome.webview.addEventListener("message", (e) => {
    if (e.data && typeof e.data.brightness === "number") level = e.data.brightness;
  });
  window.fully = {
    getDeviceId: () => __ID__,
    getDeviceName: () => __NAME__,
    turnScreenOn: () => send("screenOn"),
    turnScreenOff: () => send("screenOff"),
    getScreenBrightness: () => level,
    setScreenBrightness: (v) => { level = Math.max(0, Math.min(255, Math.round(v))); send("brightness", level); },
  };
  // Seiten durchwischen: löst die Pfeile von Ambiframe aus (nach links = nächste Seite)
  const KEEP = ["pip", "mcard", "notice", "alarm", "chip", "qmenu", "pbox", "hcenter", "leaflet-container"];
  let from = null, swiped = 0;
  // sonst blättert der Browser beim Wischen nach rechts in seinem Verlauf zurück
  const still = () => document.documentElement && document.documentElement.style.setProperty("overscroll-behavior", "none", "important");
  still(); document.addEventListener("DOMContentLoaded", () => { still(); document.body.style.setProperty("overscroll-behavior", "none", "important"); });
  window.addEventListener("touchstart", (e) => {
    const path = e.composedPath(), t = e.touches[0];
    const own = path.some((el) => el.classList && KEEP.some((c) => el.classList.contains(c)) || el.tagName === "INPUT");
    from = e.touches.length > 1 || own ? null : { x: t.clientX, y: t.clientY, at: Date.now(), path };
  }, { capture: true, passive: true });
  // Waagerecht wischen gehört uns: sonst zieht der Browser die ganze Seite mit („Gummiband“) und lässt sie verschoben stehen
  window.addEventListener("touchmove", (e) => {
    if (!from || e.touches.length > 1) return;
    const dx = Math.abs(e.touches[0].clientX - from.x), dy = Math.abs(e.touches[0].clientY - from.y);
    if (from.side === undefined && dx + dy > 3) from.side = dx > dy;
    if (from.side && e.cancelable) e.preventDefault();
  }, { capture: true, passive: false });
  window.addEventListener("touchcancel", () => { from = null; }, true);
  window.addEventListener("touchend", (e) => {
    const f = from; from = null;
    if (!f || e.touches.length) return;
    const t = e.changedTouches[0], dx = t.clientX - f.x, dy = t.clientY - f.y;
    if (Math.abs(dx) < 80 || Math.abs(dx) < 2 * Math.abs(dy) || Date.now() - f.at > 1000) return;
    const root = f.path.find((n) => n.querySelector && n.querySelector("button.nav.next"));
    if (!root) return;
    swiped = Date.now();
    root.querySelector(dx < 0 ? "button.nav.next" : "button.nav.prev").click();
  }, true);
  // Der Finger auf einer Kachel soll beim Wischen nichts schalten
  window.addEventListener("click", (e) => {
    if (e.isTrusted && Date.now() - swiped < 400) { e.stopPropagation(); e.preventDefault(); }
  }, true);
  send("hello");
})();
