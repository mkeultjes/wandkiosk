(() => {
  // Meldet, dass noch jemand liest
  let t = 0;
  for (const k of ["pointerdown", "touchmove", "wheel"]) window.addEventListener(k, () => {
    if (Date.now() - t > 5000) { t = Date.now(); window.chrome.webview.postMessage("lesen"); }
  }, { capture: true, passive: true });
  // Videos, die ohne Antippen starten, bleiben stumm. Das erste Antippen schaltet ihren Ton ein.
  const quiet = new Set(), touched = () => navigator.userActivation && navigator.userActivation.hasBeenActive;
  const talk = __TALK__; // bei Claude soll die Stimme immer zu hören sein
  const hush = (v) => { if (!talk && !touched() && !v.muted) { v.muted = true; quiet.add(v); } };
  const play = HTMLMediaElement.prototype.play;
  HTMLMediaElement.prototype.play = function () { hush(this); return play.apply(this, arguments); };
  window.addEventListener("play", (e) => { if (e.target instanceof HTMLMediaElement) hush(e.target); }, true);
  window.addEventListener("click", (e) => { if (e.isTrusted) { for (const v of quiet) v.muted = false; quiet.clear(); } }, true);
})();
