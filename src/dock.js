// Bedienung für Ambiframe: Leiste zum direkten Springen, „Hier bleiben“ und Listen bearbeiten.
// Arbeitet nur mit dem, was Ambiframe im Browser selbst anbietet (Seiten zeigen, nächste Seite, Home-Assistant-Verbindung).
(() => {
  if (window.top !== window || location.origin !== __ORIGIN__) return;
  const HOLD = 180e3; // so lange bleibt eine Seite nach der letzten Berührung stehen
  const send = (cmd, value) => window.chrome.webview.postMessage(JSON.stringify({ cmd, value }));
  let d = null, root = null, dock = null, sheet = null, modal = null, pinned = false, touched = 0, allow = false;
  const el = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; if (text !== undefined) n.textContent = text; return n; };
  const find = (n, tag) => { for (const c of n.children || []) { if (c.tagName === tag) return c; const f = (c.shadowRoot && find(c.shadowRoot, tag)) || find(c, tag); if (f) return f; } };
  const idle = () => Date.now() - touched;

  // ── Seiten ──
  const min = (t) => { const m = /^(\d+):(\d+)/.exec(t || ""); return m ? m[1] * 60 + +m[2] : null; };
  const flat = (list) => (list || []).filter((c) => c.condition === "time");
  const night = (p) => p.palette === "night" || (p.show_if || []).some((c) => c.condition === "not" && flat(c.conditions).length);
  function open(p) { // passt die Uhrzeit gerade?
    const n = new Date().getHours() * 60 + new Date().getMinutes();
    return flat(p.show_if).every((c) => { const a = min(c.after) ?? 0, b = min(c.before) ?? 1440; return a <= b ? n >= a && n < b : n >= a || n < b; });
  }
  const long = (p) => flat(p.show_if).every((c) => { const a = min(c.after) ?? 0, b = min(c.before) ?? 1440; return (b - a + 1440) % 1440 > 720 || b - a === 1440; });
  const pages = () => {
    const list = ((d.display || {}).playlist || []).map((x) => x.page), all = (d.config || {}).pages || [];
    return [...new Set(list)].map((id) => all.find((p) => p.id === id)).filter((p) => p && !night(p) && (open(p) || long(p)) && !((d.guest || d.kids) && p.private));
  };
  const current = () => { const l = [...root.querySelectorAll("af-page:not(.out)")].pop(); return l && l.page; };

  // ── Stehen bleiben ──
  function held() {
    const p = current();
    if (sheet || modal) return true;
    if (pinned && p && !open(p) && idle() > HOLD) { pinned = false; draw(); }
    return pinned || idle() < HOLD;
  }
  function attach(x) {
    d = x; root = d.shadowRoot; dock = null; sheet = null; modal = null;
    const next = d.next;
    d.next = function () {
      if (!held()) return next.call(d);
      clearTimeout(d.rotationTimer); d.rotationTimer = setTimeout(() => d.next(), 3000);
    };
    // Ein Tipp ins Leere soll nicht mehr zum Dashboard springen; über das Menü (lange drücken) geht es weiter
    const control = d.openControl;
    if (control) d.openControl = function () { if (allow) return control.apply(d, arguments); };
    d.addEventListener("af-page", () => setTimeout(tidy, 60));
    const s = el("style"); s.textContent = CSS; root.appendChild(s);
  }
  window.addEventListener("pointerdown", (e) => { if (d && e.composedPath().includes(d)) { touched = Date.now(); setTimeout(draw); } }, true);
  window.addEventListener("click", (e) => { allow = e.composedPath().some((n) => n.classList && (n.classList.contains("qmenu") || n.classList.contains("act"))); }, true);

  // ── Leiste ──
  const MIC = '<svg viewBox="0 0 24 24"><path fill="currentColor" d="M12 14.5a3.5 3.5 0 0 0 3.5-3.5V5.500a3.500 3.500 0 1 0-7 0V11a3.500 3.500 0 0 0 3.500 3.500zM18 11a6 6 0 0 1-12 0H4a8 8 0 0 0 7 7.940V22h2v-3.060A8 8 0 0 0 20 11z"/></svg>';
  const PIN = '<svg viewBox="0 0 24 24"><path fill="currentColor" d="M16 12V4h1V2H7v2h1v8l-2 2v2h5.2v6h1.6v-6H18v-2z"/></svg>';
  // Home Assistant kann „Update installieren“ drücken: input_button.wandkiosk_update
  let pressed;
  function remote() {
    const s = d.hass && d.hass.states["input_button.wandkiosk_update"];
    if (!s || s.state === "unavailable") return;
    const before = pressed; pressed = s.state;
    // Nur ein neuer, frischer Druck zählt – nicht der Stand von vor dem Laden der Seite
    if (before !== undefined && before !== pressed && Math.abs(Date.now() - Date.parse(pressed)) < 300e3) send("update", "install");
  }
  // iCloud-Listen holt Home Assistant nur alle 5 Minuten: solange „Listen“ zu sehen ist, jede Minute nachfragen
  let asked = 0;
  function freshen() {
    const p = current();
    if (!p || p.id !== "h_listen" || !d.hass || Date.now() - asked < 60e3) return;
    const ids = (p.widgets || []).filter((w) => w.type === "todo" && w.options && w.options.entity).map((w) => w.options.entity);
    if (!ids.length) return;
    asked = Date.now();
    d.hass.callService("homeassistant", "update_entity", { entity_id: ids }).catch(() => {});
  }
  function tidy() {
    if (!d || !d.isConnected) { const x = find(document, "AF-DISPLAY"); if (!x || !x.shadowRoot || !x.display) return; attach(x); }
    const stage = root.querySelector(".stage"); if (!stage) return;
    remote();
    freshen();
    if (!dock || dock.parentNode !== stage) { dock = el("div", "wk-dock"); dock.addEventListener("click", (e) => e.stopPropagation()); stage.appendChild(dock); }
    if (sheet && sheet.parentNode !== stage) stage.appendChild(sheet);
    for (const p of root.querySelectorAll("af-page")) if (p.shadowRoot) for (const t of p.shadowRoot.querySelectorAll("af-todo")) plus(t);
    for (const p of root.querySelectorAll("af-page")) if (p.shadowRoot && p.page && p.page.id === "h_woche") calendar(p);
    for (const p of root.querySelectorAll("af-page")) if (p.shadowRoot && p.page && p.page.id === "h_haus") home(p);
    for (const p of root.querySelectorAll("af-page")) if (p.shadowRoot && p.page && p.page.id === "h_listen") todos(p);
    if (sheet && idle() > HOLD) close();
    if (modal && modal.parentNode !== stage) stage.appendChild(modal);
    if (modal && idle() > HOLD && upd.state !== "loading") shut();
    draw();
  }
  let drawn = "";
  const left = () => (!pinned && idle() < HOLD ? Math.ceil((HOLD - idle()) / 60e3) : 0);
  function draw() {
    if (!dock || !root) return;
    const p = current(), list = pages(), free = !!root.querySelector("button.nav");
    dock.classList.toggle("off", !free || !!sheet || (p && night(p) && idle() > 10e3));
    const key = JSON.stringify([list.map((x) => [x.id, x.name]), p && p.id, pinned, news(), left()]);
    if (key === drawn && dock.childNodes.length) return;
    drawn = key; dock.textContent = "";
    const row = el("div", "wk-pages"); dock.appendChild(row);
    for (const x of list) {
      const b = el("button", p && p.id === x.id ? "on" : "", x.name);
      b.addEventListener("click", () => { d.showPage(x.id); setTimeout(draw, 60); }); row.appendChild(b);
    }
    const k = el("button", "wk-pin" + (pinned ? " on" : "")); k.innerHTML = PIN; k.appendChild(el("span", "", pinned ? "Bleibt hier" : "Hier bleiben")); if (left()) k.appendChild(el("i", "", "noch " + left() + " min"));
    k.addEventListener("click", () => { pinned = !pinned; if (!pinned) touched = 0; draw(); });
    const g = el("button", "wk-gear" + (news() ? " new" : "")); g.innerHTML = GEAR; g.setAttribute("aria-label", "WandKiosk");
    if (news()) g.insertBefore(el("span", "", "Update"), g.firstChild);
    g.addEventListener("click", menu);
    const side = el("div", "wk-side"); const c = el("button", "wk-claude"); c.innerHTML = MIC; c.appendChild(el("span", "", "Claude")); c.addEventListener("click", () => send("claude"));
    const v = el("button", "wk-claude"); v.innerHTML = MIC; v.appendChild(el("span", "", "ChatGPT")); v.addEventListener("click", () => send("chatgpt"));
    // „Hier bleiben“ ändert beim Antippen die Breite, deshalb links: so bleiben die Knöpfe rechts an ihrem Platz
    side.append(k, ...("__DEV__" === "false" ? [] : [c]), v, g); // Claude nur mit Entwickleroptionen
    dock.appendChild(side);
  }

  // ── Fenster „WandKiosk“ ── Updates und die paar Dinge, für die man sonst die Einstellungen bräuchte
  const GEAR = '<svg viewBox="0 0 24 24"><path fill="currentColor" d="M12 15.5A3.5 3.5 0 1 1 12 8.5a3.5 3.5 0 0 1 0 7M19.430 12.970a7.800 7.800 0 0 0 0-1.940l2.110-1.630a.5.5 0 0 0 .12-.64l-2-3.460a.5.5 0 0 0-.61-.22l-2.490 1a7.300 7.300 0 0 0-1.690-.98l-.37-2.650A.5.500 0 0 0 14 2h-4a.5.500 0 0 0-.5.450l-.37 2.650c-.61.250-1.170.580-1.690.980l-2.490-1a.5.500 0 0 0-.61.220l-2 3.460a.5.500 0 0 0 .12.640l2.110 1.630a7.800 7.800 0 0 0 0 1.940l-2.110 1.630a.5.500 0 0 0-.12.640l2 3.460c.12.220.39.300.61.220l2.490-1c.52.400 1.080.730 1.690.980l.37 2.650c.04.250.250.450.5.450h4c.250 0 .460-.2.500-.45l.37-2.650a7.300 7.300 0 0 0 1.690-.98l2.490 1c.22.080.490 0 .61-.22l2-3.460a.5.500 0 0 0-.12-.64z"/></svg>';
  let upd = { state: "idle", current: __VERSION__, version: "", notes: [], percent: 0 };
  const news = () => ["available", "loading"].includes(upd.state);
  window.chrome.webview.addEventListener("message", (e) => {
    if (!e.data || !e.data.update) return;
    upd = e.data.update;
    if (upd.state === "done") shut(); else if (modal) paintModal();
    draw();
  });
  function shut() { if (!modal) return; const m = modal; modal = null; m.classList.add("bye"); setTimeout(() => m.remove(), 200); draw(); }
  function menu() {
    if (modal) return;
    modal = el("div", "wk-modal"); modal.addEventListener("click", (e) => { e.stopPropagation(); if (e.target === modal) shut(); });
    root.querySelector(".stage").appendChild(modal); paintModal(); draw();
  }
  function paintModal() {
    const card = el("div", "wk-card"), head = el("div", "wk-title"), x = el("button", "wk-x", "×"), box = el("div", "wk-upd"), s = upd.state;
    x.setAttribute("aria-label", "Schließen"); x.addEventListener("click", shut); head.append(el("b", "", "WandKiosk " + upd.current), x);
    const go = (t, main, f) => { const b = el("button", main ? "wk-main" : "wk-soft", t); b.addEventListener("click", f); return b; };
    const ask = (v) => () => { upd = { ...upd, state: v === "install" ? "loading" : "checking", percent: 0 }; paintModal(); send("update", v); };
    if (s === "available") {
      box.append(el("h3", "", "Version " + upd.version + " ist da"));
      if ((upd.notes || []).length) { const l = el("ul"); for (const n of upd.notes.slice(0, 5)) l.appendChild(el("li", "", n)); box.appendChild(l); }
      const r = el("div", "wk-row2"); r.append(go("Jetzt aktualisieren", true, ask("install")), go("Später", false, shut)); box.appendChild(r);
    } else if (s === "loading" || s === "checking") {
      box.append(el("h3", "", s === "loading" ? "Version " + upd.version + " wird geladen" : "Suche nach Updates …"));
      const b = el("div", "wk-bar" + (upd.percent ? "" : " run")), i = el("i"); if (upd.percent) i.style.width = upd.percent + "%"; b.appendChild(i); box.appendChild(b);
    } else {
      box.append(el("h3", "", s === "latest" ? "Du hast die neueste Version" : s === "error" ? "Das Update hat nicht geklappt" : "Updates"));
      box.append(el("p", "", s === "error" ? "Prüfe das WLAN und versuche es noch einmal." : "WandKiosk sucht auch von selbst danach."));
      const r = el("div", "wk-row2"); r.append(go(s === "error" ? "Noch einmal versuchen" : "Nach Updates suchen", s === "error", ask("check"))); box.appendChild(r);
    }
    const more = el("div", "wk-more");
    more.append(
      go("Neu laden", false, () => { shut(); send("reload"); }),
      go("Bildschirm aus", false, () => { shut(); setTimeout(() => send("screenOff"), 250); }),
      go("Home Assistant", false, () => { shut(); allow = true; if (d.openControl) d.openControl(); allow = false; }),
      go("Einstellungen", false, () => { shut(); send("menu"); }));
    card.append(head, box, more); modal.textContent = ""; modal.appendChild(card);
  }

  // ── Listen ──
  function plus(t) {
    const r = t.shadowRoot, id = t.options && t.options.entity; if (!r || !id) return;
    let b = r.querySelector(".wk-add");
    if (!b) {
      const s = el("style"); s.textContent = ":host{position:relative}" + ADD; r.appendChild(s);
      b = el("button", "wk-add", "+"); b.setAttribute("aria-label", "Liste bearbeiten"); r.appendChild(b);
      b.addEventListener("click", (e) => { e.stopPropagation(); edit(t.options.entity); });
      r.addEventListener("click", (e) => { if (e.target.closest && e.target.closest(".more,.calm")) { e.stopPropagation(); edit(t.options.entity); } });
    }
    b.classList.toggle("in", t.options.label !== false);
  }
  const lists = () => {
    const ids = []; for (const p of (d.config || {}).pages || []) if (((d.display || {}).playlist || []).some((x) => x.page === p.id)) for (const w of p.widgets || []) if (w.type === "todo" && w.options && w.options.entity && !((d.guest || d.kids) && p.private)) ids.push(w.options.entity);
    return [...new Set(ids)];
  };
  const nameOf = (id) => { const s = d.hass && d.hass.states[id]; return ((s && s.attributes.friendly_name) || id.split(".")[1]).replace(/^\S+@\S+\s+/, "").trim().replace(/\bfrueh\b/, "früh"); };
  let st = null; // offene Liste: {id, items, wait, editing, unsub}
  function close() {
    if (!sheet) return;
    if (st && st.unsub) st.unsub.then((u) => u()).catch(() => {});
    sheet.remove(); sheet = null; st = null; draw();
  }
  function edit(id) {
    close();
    sheet = el("div", "wk-sheet"); sheet.addEventListener("click", (e) => e.stopPropagation());
    root.querySelector(".stage").appendChild(sheet);
    const head = el("div", "wk-head"), done = el("button", "wk-done", "Fertig"), tabs = el("div", "wk-tabs"), all = lists();
    if (!all.includes(id)) all.unshift(id);
    done.addEventListener("click", close); head.append(done, tabs);
    const left = el("div", "wk-list"), right = el("div", "wk-type"), line = el("div", "wk-line"), input = el("input"), add = el("button", "wk-go", "Hinzufügen"), note = el("div", "wk-note"), old = el("div", "wk-old");
    input.setAttribute("inputmode", "none"); input.placeholder = "Neuer Eintrag"; input.maxLength = 200; input.autocomplete = "off"; input.spellcheck = false;
    line.append(input, add); right.append(line, note, old, keys(input, () => save()));
    sheet.append(head, left, right);
    const call = (service, data) => d.hass.callService("todo", service, { entity_id: st.id, ...data }).then(() => say(""), (x) => { say("Hat nicht geklappt: " + ((x && x.message) || "Home Assistant antwortet nicht")); throw x; });
    const say = (t) => { note.textContent = t; };
    const put = (t) => { input.value = t; input.focus({ preventScroll: true }); input.dispatchEvent(new Event("input")); };
    function save() {
      const t = input.value.trim(); if (!t || !st) return;
      const s = st;
      if (s.editing) {
        const uid = s.editing; s.editing = null; put(""); show();
        call("update_item", { item: uid, rename: t }).catch(() => { if (st === s && !input.value) { s.editing = uid; put(t); show(); } });
        return;
      }
      const same = s.items.find((i) => i.summary.trim().toLowerCase() === t.toLowerCase());
      if (same && same.status === "needs_action") { say("„" + same.summary + "“ steht schon auf der Liste"); return; }
      put("");
      if (same) return again(same);
      s.wait.push(t); show();
      call("add_item", { item: t }).catch(() => { if (st === s && !input.value) put(t); }).then(() => setTimeout(() => { s.wait = s.wait.filter((x) => x !== t); if (st === s) show(); }, 1500));
    }
    const mark = (i, status) => { const was = i.status; i.status = status; show(); call("update_item", { item: i.uid, status }).catch(() => { i.status = was; if (st) show(); }); };
    const again = (i) => mark(i, "needs_action");
    function show() {
      const top = left.scrollTop, opened = st.items.filter((i) => i.status === "needs_action"), names = opened.map((i) => i.summary);
      left.textContent = "";
      for (const i of opened) {
        const r = el("div", "wk-row" + (st.editing === i.uid ? " ed" : "")), c = el("button", "wk-check"), t = el("button", "wk-text", i.summary), x = el("button", "wk-del", "×");
        c.setAttribute("aria-label", "Erledigt"); x.setAttribute("aria-label", "Löschen");
        c.addEventListener("click", () => { r.classList.add("gone"); setTimeout(() => st && mark(i, "completed"), 250); });
        t.addEventListener("click", () => { st.editing = st.editing === i.uid ? null : i.uid; put(st.editing ? i.summary : ""); show(); });
        x.addEventListener("click", () => {
          if (!x.classList.contains("sure")) { x.classList.add("sure"); x.textContent = "Löschen?"; setTimeout(() => { x.classList.remove("sure"); x.textContent = "×"; }, 3000); return; }
          r.classList.add("gone"); call("remove_item", { item: i.uid }).catch(() => { r.classList.remove("gone"); });
        });
        r.append(c, t, x); left.appendChild(r);
      }
      for (const t of st.wait.filter((t) => !names.includes(t))) { const r = el("div", "wk-row wait"); r.append(el("span", "wk-check"), el("span", "wk-text", t)); left.appendChild(r); }
      if (!left.childNodes.length) left.appendChild(el("div", "wk-empty", st.loaded ? "Die Liste ist leer" : "Wird geladen …"));
      left.scrollTop = top;
      old.textContent = "";
      const seen = new Set(names.map((n) => n.toLowerCase()));
      for (const i of st.items.filter((i) => i.status === "completed").reverse()) {
        const n = i.summary.trim().toLowerCase(); if (seen.has(n) || seen.size > names.length + 5) continue; seen.add(n);
        if (!old.childNodes.length) old.appendChild(el("span", "", "Wieder auf die Liste:"));
        const b = el("button", "", i.summary); b.addEventListener("click", () => again(i)); old.appendChild(b);
      }
      add.textContent = st.editing ? "Ändern" : "Hinzufügen";
    }
    function load(x) {
      if (st && st.unsub) st.unsub.then((u) => u()).catch(() => {});
      const s = (st = { id: x, items: [], wait: [], editing: null, loaded: false }); put(""); say(""); show();
      tabs.textContent = "";
      for (const y of all) { const b = el("button", y === x ? "on" : "", nameOf(y)); b.addEventListener("click", () => y !== st.id && load(y)); tabs.appendChild(b); }
      s.unsub = d.hass.connection.subscribeMessage((m) => {
        if (st !== s) return;
        s.items = (m.items || []).map((i) => ({ ...i, summary: i.summary || "" })); s.loaded = true;
        s.wait = s.wait.filter((t) => !s.items.some((i) => i.summary === t));
        if (s.editing && !s.items.some((i) => i.uid === s.editing)) s.editing = null;
        show();
      }, { type: "todo/item/subscribe", entity_id: x });
      s.unsub.catch(() => { if (st === s) say("Die Liste lässt sich gerade nicht laden"); });
    }
    add.addEventListener("click", save);
    input.addEventListener("keydown", (e) => { e.stopPropagation(); if (e.key === "Enter") save(); if (e.key === "Escape") close(); touched = Date.now(); });
    load(id); draw();
  }

  // ── Kalender: ersetzt auf der Seite „Woche“ die Terminliste durch Woche und Monat ──
  const WDAY = ["So", "Mo", "Di", "Mi", "Do", "Fr", "Sa"], MONTH = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];
  const PAL = ["#ffc247", "#5ec8f2", "#ff8fab", "#8fdc8a", "#c6a4ff", "#ff9f68", "#57d9c4", "#f4e26b", "#a9bbc4"];
  const SKY = { sunny: "☀", "clear-night": "☾", partlycloudy: "⛅", cloudy: "☁", rainy: "☂", pouring: "☂", snowy: "❄", "snowy-rainy": "❄", fog: "≋", windy: "≈", "windy-variant": "≈", lightning: "⚡", "lightning-rainy": "⚡", hail: "❄" };
  const day = (x, n = 0) => new Date(x.getFullYear(), x.getMonth(), x.getDate() + n);
  const same = (a, b) => a.getTime() === b.getTime();
  const monday = (x) => day(x, -((x.getDay() + 6) % 7));
  const when = (s) => (s.length === 10 ? new Date(+s.slice(0, 4), s.slice(5, 7) - 1, +s.slice(8)) : new Date(s));
  const hm = (x) => x.getHours() + ":" + String(x.getMinutes()).padStart(2, "0");
  const week = (x) => { const t = day(x, 3 - ((x.getDay() + 6) % 7)); return 1 + Math.round((t - monday(new Date(t.getFullYear(), 0, 4))) / 6048e5 - 0.45); };
  const calName = (id) => (/abfall/i.test(id) ? "Müll" : /ferien/i.test(id) ? "Ferien" : nameOf(id));

  function calendar(host) {
    const sr = host.shadowRoot, old = sr.querySelector(".wk-cal");
    if (old) { old.update(); return; }
    const ids = [...new Set((host.page.widgets || []).filter((w) => w.type === "agenda").flatMap((w) => (w.options && w.options.calendars) || []))];
    if (!ids.length) return;
    const names = [...new Set(ids.map(calName))], color = (n) => PAL[names.indexOf(n) % PAL.length];
    const box = el("div", "wk-cal"), style = el("style"); style.textContent = CAL;
    let mode = "week", shift = 0, pick = null, pop = null, events = [], sky = {}, key = "", loaded = false, failed = false, at = 0, hidden = [];
    try { hidden = JSON.parse(localStorage.getItem("wk-cal-off")) || []; } catch (e) {}

    const today = () => day(new Date());
    const span = () => {
      const t = today();
      if (mode === "week") { const a = day(monday(t), shift * 7); return [a, day(a, 7)]; }
      const a = monday(new Date(t.getFullYear(), t.getMonth() + shift, 1)); return [a, day(a, 42)];
    };
    const on = (x) => events.filter((e) => !hidden.includes(e.cal) && e.from <= x && e.to >= x);

    async function load() {
      const [a, b] = span(), want = a.getTime() + "-" + b.getTime();
      if (!d.hass || (want === key && Date.now() - at < 3e5)) return;
      if (want !== key) { events = []; loaded = false; }
      key = want; at = Date.now();
      try {
        const res = await d.hass.callWS({ type: "call_service", domain: "calendar", service: "get_events", target: { entity_id: ids.filter((id) => d.hass.states[id]) }, service_data: { start_date_time: a.toISOString(), end_date_time: b.toISOString() }, return_response: true });
        if (key !== want) return;
        const seen = new Set(), list = [];
        for (const [id, r] of Object.entries(res.response || {})) for (const x of r.events || []) {
          const s = when(x.start), f = when(x.end), all = x.start.length === 10, cal = calName(id);
          const e = { title: x.summary || "Ohne Titel", place: (x.location || "").split(",")[0], cal, all, s, f, from: day(s), to: day(new Date(Math.max(s.getTime(), f.getTime() - 1))) };
          const k = e.title + "|" + x.start + "|" + x.end; if (!seen.has(k)) { seen.add(k); list.push(e); }
        }
        events = list.sort((p, q) => q.all - p.all || p.s - q.s || p.title.localeCompare(q.title)); loaded = true; failed = false;
      } catch (e) { if (key !== want) return; failed = true; at = Date.now() - 27e4; }
      paint();
    }
    async function weather() {
      const id = "weather.home";
      try {
        const res = await d.hass.callWS({ type: "call_service", domain: "weather", service: "get_forecasts", target: { entity_id: id }, service_data: { type: "daily" }, return_response: true });
        sky = {}; for (const f of res.response[id].forecast) sky[day(new Date(f.datetime)).getTime()] = f;
        paint();
      } catch (e) {}
    }

    const btn = (cls, text, fn) => { const b = el("button", cls, text); b.addEventListener("click", (e) => { e.stopPropagation(); fn(); }); return b; };
    const time = (e, x) => (e.all ? "" : same(e.from, x) ? hm(e.s) : same(e.to, x) ? "bis " + hm(e.f) : "");
    const chip = (e, x) => { const c = el("span", "chip" + (e.all ? " all" : "")); c.style.setProperty("--c", color(e.cal)); const t = time(e, x); if (t) c.appendChild(el("b", "", t)); c.appendChild(el("span", "", e.title)); return c; };
    function details(x) {
      const list = el("div", "items"), all = on(x);
      for (const e of all) {
        const r = el("div", "item"); r.style.setProperty("--c", color(e.cal));
        const t = e.all ? (same(e.from, e.to) ? "ganztägig" : e.from.getDate() + "." + (e.from.getMonth() + 1) + ". bis " + e.to.getDate() + "." + (e.to.getMonth() + 1) + ".") : same(e.from, e.to) ? hm(e.s) + " – " + hm(e.f) : time(e, x) || "ganztägig";
        r.append(el("b", "", e.title), el("span", "", [t, e.cal, e.place].filter(Boolean).join(" · "))); list.appendChild(r);
      }
      if (!all.length) list.appendChild(el("div", "none", loaded ? "Nichts eingetragen" : "Wird geladen …"));
      return list;
    }
    const full = (x) => ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"][x.getDay()] + ", " + x.getDate() + ". " + MONTH[x.getMonth()];

    function paint() {
      const [a] = span(), t = today(); box.textContent = "";
      const head = el("header"), title = el("div", "title"), m = new Date(t.getFullYear(), t.getMonth() + shift, 1), z = day(a, 6);
      if (mode === "week") title.append(el("h1", "", shift === 0 ? "Diese Woche" : shift === 1 ? "Nächste Woche" : shift === -1 ? "Letzte Woche" : "Woche " + week(a)),
        el("p", "", a.getDate() + "." + (a.getMonth() === z.getMonth() ? "" : " " + MONTH[a.getMonth()]) + " bis " + z.getDate() + ". " + MONTH[z.getMonth()] + " · KW " + week(a)));
      else title.append(el("h1", "", MONTH[m.getMonth()]), el("p", "", String(m.getFullYear())));
      const move = (n) => { shift = n; pick = null; pop = null; paint(); load(); };
      const seg = el("div", "seg"); for (const [v, n] of [["week", "Woche"], ["month", "Monat"]]) seg.appendChild(btn(mode === v ? "on" : "", n, () => { mode = v; move(0); }));
      const nav = el("div", "move"); nav.append(btn("arrow", "‹", () => move(shift - 1)), btn(shift ? "now" : "", "Heute", () => move(0)), btn("arrow", "›", () => move(shift + 1)));
      head.append(title, seg, nav); box.appendChild(head);

      if (mode === "week") {
        const rows = el("div", "week");
        for (let i = 0; i < 7; i++) {
          const x = day(a, i), all = on(x), f = sky[x.getTime()];
          const r = btn("row" + (same(x, t) ? " today" : x < t ? " past" : "") + (i > 4 ? " end" : ""), undefined, () => { pop = x; paint(); });
          const date = el("span", "date"); date.append(el("b", "", String(x.getDate())), el("i", "", same(x, t) ? "Heute" : WDAY[x.getDay()]));
          const meteo = el("span", "meteo"); if (f) meteo.append(el("b", "", SKY[f.condition] || ""), el("i", "", Math.round(f.temperature) + "°" + (f.templow === undefined ? "" : " " + Math.round(f.templow) + "°")));
          const chips = el("span", "chips" + (all.length > 3 ? " busy" : ""));
          for (const e of all.slice(0, all.length > 6 ? 5 : 6)) chips.appendChild(chip(e, x));
          if (all.length > 6) chips.appendChild(el("em", "", "+" + (all.length - 5)));
          r.append(date, meteo, chips); rows.appendChild(r);
        }
        box.appendChild(rows);
      } else {
        const wrap = el("div", "month"), grid = el("div", "grid"), sel = pick || (shift ? m : t);
        for (let i = 1; i <= 7; i++) grid.appendChild(el("i", "", WDAY[i % 7]));
        for (let i = 0; i < 42; i++) {
          const x = day(a, i), c = btn("cell" + (same(x, t) ? " today" : "") + (same(x, sel) ? " sel" : "") + (x.getMonth() !== m.getMonth() ? " out" : ""), undefined, () => { pick = x; paint(); });
          const dots = el("span", "dots"); for (const n of [...new Set(on(x).map((e) => e.cal))].slice(0, 5)) { const p = el("i"); p.style.background = color(n); dots.appendChild(p); }
          c.append(el("b", "", String(x.getDate())), dots); grid.appendChild(c);
        }
        const side = el("aside"); side.append(el("h2", "", full(sel)), details(sel)); wrap.append(grid, side); box.appendChild(wrap);
      }

      const foot = el("footer");
      for (const n of names) { const b = btn(hidden.includes(n) ? "off" : "", n, () => { hidden = hidden.includes(n) ? hidden.filter((h) => h !== n) : [...hidden, n]; try { localStorage.setItem("wk-cal-off", JSON.stringify(hidden)); } catch (e) {} paint(); }); b.style.setProperty("--c", color(n)); foot.appendChild(b); }
      if (failed) foot.appendChild(el("span", "err", "Kalender gerade nicht erreichbar"));
      box.appendChild(foot);

      if (pop) {
        const veil = el("div", "veil"), card = el("div", "card"), top = el("div", "top");
        veil.addEventListener("click", (e) => { e.stopPropagation(); pop = null; paint(); });
        card.addEventListener("click", (e) => e.stopPropagation());
        top.append(el("h2", "", full(pop)), btn("x", "×", () => { pop = null; paint(); }));
        card.append(top, details(pop)); veil.appendChild(card); box.appendChild(veil);
      }
    }
    let stamp = today().getTime();
    box.update = () => {
      // Nach einer Weile ohne Berührung zurück auf heute
      const stale = idle() > HOLD && (shift || pick || pop || mode !== "week"), next = today().getTime() !== stamp;
      if (stale) { mode = "week"; shift = 0; pick = pop = null; }
      if (stale || next) { stamp = today().getTime(); paint(); }
      load();
    };
    box.addEventListener("click", (e) => e.stopPropagation());
    sr.append(style, box); paint(); load(); weather();
  }

  const CAL = `
.wk-cal{position:absolute;inset:0 0 52px;z-index:20;display:flex;flex-direction:column;box-sizing:border-box;padding:24px 44px 0;background:#0c202b;color:#f4f7f8;font:400 22px/1.2 var(--af-sans,sans-serif)}
.wk-cal button{border:0;background:none;color:inherit;font:inherit;cursor:pointer;-webkit-tap-highlight-color:transparent;touch-action:manipulation;transition:transform .12s,background .12s}
.wk-cal button:active{transform:scale(.97);background:rgba(255,194,71,.3)}
.wk-cal h1,.wk-cal h2,.wk-cal p{margin:0;font-weight:500}
.wk-cal header{display:flex;align-items:center;gap:20px;height:76px;flex:none}
.wk-cal .title{flex:1;display:flex;align-items:baseline;gap:18px;white-space:nowrap}
.wk-cal h1{font:500 48px/1 var(--af-display,var(--af-sans,sans-serif))}
.wk-cal .title p{color:#a9bbc4;font-weight:400}
.wk-cal .seg,.wk-cal .move{display:flex;gap:4px;padding:4px;border-radius:18px;background:rgba(255,255,255,.07)}
.wk-cal .seg button,.wk-cal .move button{height:52px;padding:0 22px;border-radius:14px}
.wk-cal .seg button.on{background:#ffc247;color:#1c1604;font-weight:500}
.wk-cal .move .arrow{width:60px;padding:0;font-size:36px}
.wk-cal .move .now{color:#ffc247}
.wk-cal .week{flex:1;min-height:0;display:grid;grid-template-rows:repeat(7,1fr);gap:6px;margin-top:12px}
.wk-cal .row{display:grid;grid-template-columns:104px 112px 1fr;align-items:center;min-height:0;padding:0 14px!important;border-radius:16px;background:rgba(255,255,255,.055)!important;text-align:left}
.wk-cal .row.end{background:rgba(255,255,255,.095)!important}
.wk-cal .row.today{background:rgba(255,194,71,.16)!important;box-shadow:inset 4px 0 #ffc247}
.wk-cal .row:active{background:rgba(255,194,71,.3)!important}
.wk-cal .past{opacity:.5}
.wk-cal i{font-style:normal}
.wk-cal .date{display:flex;align-items:baseline;gap:8px}
.wk-cal .date b{font-weight:500;font-size:34px;min-width:40px;font-variant-numeric:tabular-nums}
.wk-cal .date i{font-size:18px;color:#a9bbc4}
.wk-cal .today .date i{color:#ffc247}
.wk-cal .meteo{display:flex;align-items:center;gap:8px;font-size:18px;color:#a9bbc4;white-space:nowrap}
.wk-cal .meteo b{font-weight:400;font-size:26px}
.wk-cal .chips{display:flex;gap:8px;min-width:0;overflow:hidden;align-items:center}
.wk-cal .chip{display:flex;gap:8px;min-width:0;flex:0 1 auto;max-width:420px;padding:10px 14px;border-radius:10px;border-left:5px solid var(--c);background:rgba(255,255,255,.08);white-space:nowrap}
.wk-cal .chip.all{background:color-mix(in srgb,var(--c) 26%,transparent)}
.wk-cal .chip b{font-weight:500;color:var(--c);font-variant-numeric:tabular-nums}
.wk-cal .chip span{overflow:hidden;text-overflow:ellipsis}
.wk-cal .chips.busy{flex-wrap:wrap;gap:4px 8px;max-height:100%}
.wk-cal .busy .chip{font-size:18px;padding:4px 10px;max-width:290px}
.wk-cal em{flex:none;font-style:normal;color:#a9bbc4}
.wk-cal .month{flex:1;min-height:0;display:grid;grid-template-columns:1fr 390px;gap:28px;margin-top:12px}
.wk-cal .grid{display:grid;grid-template-columns:repeat(7,1fr);grid-template-rows:28px repeat(6,1fr);gap:5px;min-height:0}
.wk-cal .grid>i{text-align:center;font-size:18px;color:#a9bbc4}
.wk-cal .cell{display:flex;flex-direction:column;align-items:center;justify-content:center;gap:7px;padding:0;min-height:0;border-radius:14px;background:rgba(255,255,255,.055)}
.wk-cal .cell b{font-weight:400;font-size:26px}
.wk-cal .cell.out{opacity:.38}
.wk-cal .cell.today{background:#ffc247;color:#1c1604}
.wk-cal .cell.sel{box-shadow:inset 0 0 0 3px #f4f7f8}
.wk-cal .dots{display:flex;gap:5px;height:10px}
.wk-cal .dots i{width:10px;height:10px;border-radius:5px}
.wk-cal .cell.today .dots{background:#0c202b;border-radius:8px;padding:2px 4px}
.wk-cal .cell.today .dots:empty{display:none}
.wk-cal aside{display:flex;flex-direction:column;min-height:0;gap:14px}
.wk-cal h2{font-size:28px}
.wk-cal .items{display:flex;flex-direction:column;gap:8px;overflow-y:auto;min-height:0;touch-action:pan-y;scrollbar-width:none}
.wk-cal .item{flex:none;display:flex;flex-direction:column;gap:5px;padding:12px 16px;border-radius:12px;border-left:5px solid var(--c);background:rgba(255,255,255,.08);overflow-wrap:anywhere}
.wk-cal .item b{font-weight:500}
.wk-cal .item span,.wk-cal .none{font-size:18px;color:#a9bbc4}
.wk-cal footer{flex:none;display:flex;gap:6px;height:56px;align-items:center;overflow:hidden;font-size:18px}
.wk-cal footer button{display:flex;align-items:center;gap:8px;height:44px;padding:0 12px;border-radius:12px;white-space:nowrap;color:#d5dfe3}
.wk-cal footer button::before{content:"";width:12px;height:12px;border-radius:6px;background:var(--c)}
.wk-cal footer button.off{opacity:.4;text-decoration:line-through}
.wk-cal .err{color:#ff8a66}
.wk-cal .veil{position:absolute;inset:0;display:grid;place-items:center;background:rgba(4,14,20,.66);z-index:5}
.wk-cal .card{display:flex;flex-direction:column;gap:16px;width:720px;max-height:86%;box-sizing:border-box;padding:24px 30px 30px;border-radius:28px;background:#12303e}
.wk-cal .top{display:flex;justify-content:space-between;align-items:center}
.wk-cal .x{width:60px;height:60px;border-radius:14px;font-size:36px;color:#a9bbc4}
`;

  // ── Zuhause: zeigt die Seite „Haus“ im selben Stil wie den Kalender ──
  // Kacheln, Überschriften und Aktionen kommen aus der Seite selbst; was dort geändert wird, erscheint auch hier.
  const texts = new Map(); // Vorlage → Ergebnis; je Vorlage nur ein Abo
  function text(t) {
    if (!/\{[{%#]/.test(t)) return t;
    if (!texts.has(t)) {
      const c = { value: "…" }; texts.set(t, c);
      d.hass.connection.subscribeMessage((m) => { if (m.result !== undefined) c.value = String(m.result); }, { type: "ambiframe/template/subscribe", template: t }).catch(() => texts.delete(t));
    }
    return texts.get(t).value;
  }
  function home(host) {
    const sr = host.shadowRoot, old = sr.querySelector(".wk-home");
    if (old) { old.update(); return; }
    const all = host.page.widgets || [];
    // Nur wenn die Seite aus Texten und Uhr besteht, sonst würde etwas verdeckt
    if (all.some((w) => w.type !== "text" && w.type !== "clock")) return;
    const spots = new Set(), tiles = all.filter((w) => {
      const a = w.tap_action, k = w.x + "/" + w.y;
      if (w.type !== "text" || !a || !["toggle", "perform"].includes(a.action) || spots.has(k)) return false;
      return spots.add(k);
    });
    if (!tiles.length) return;
    const heads = all.filter((w) => w.type === "text" && !w.tap_action && w.h <= 0.5);
    const groups = heads.map((h) => ({ h, tiles: tiles.filter((t) => { const c = t.x + t.w / 2; return c >= h.x && c < h.x + h.w && heads.filter((o) => o.y <= t.y && c >= o.x && c < o.x + o.w).sort((a, b) => b.y - a.y)[0] === h; }).sort((a, b) => a.x - b.x) })).filter((g) => g.tiles.length);
    const rows = [...new Set(groups.map((g) => g.h.y))].sort((a, b) => a - b);
    const box = el("div", "wk-cal wk-home"), style = el("style"); style.textContent = CAL + HOME;
    const title = all.find((w) => w.type === "text" && !w.tap_action && w.h > 0.5);
    let drawn = "", ask = null, note = "";
    const on = (t) => { const a = t.tap_action, s = a.action === "toggle" && d.hass.states[a.entity]; return !!s && s.state === "on"; };
    const gone = (t) => { const id = t.tap_action.entity; return !!id && (!d.hass.states[id] || d.hass.states[id].state === "unavailable"); };
    async function run(t) {
      const a = t.tap_action;
      try {
        if (a.action === "toggle") await d.hass.callService("homeassistant", "toggle", { entity_id: a.entity });
        else { const [domain, service] = a.perform.split("."); await d.hass.callService(domain, service, { ...(a.data || {}), ...(a.entity ? { entity_id: a.entity } : {}) }); }
        note = "";
      } catch (e) { note = "Hat nicht geklappt: " + t.options.text.trim(); }
      paint();
    }
    const btn = (cls, label, fn) => { const b = el("button", cls, label); b.addEventListener("click", (e) => { e.stopPropagation(); fn(b); }); return b; };
    function paint() {
      if (!d.hass) return;
      const lit = tiles.filter(on).length, names = groups.map((g) => text(g.h.options.text));
      const now = new Date(), time = now.getHours() + ":" + String(now.getMinutes()).padStart(2, "0");
      const key = JSON.stringify([time, names, tiles.map((t) => [on(t), gone(t)]), ask && ask.id, note]);
      if (key === drawn) return;
      drawn = key; box.textContent = "";
      const head = el("header"), name = el("div", "title");
      name.append(el("h1", "", title ? text(title.options.text) : "Zuhause"), el("p", "", note || (lit ? lit + (lit === 1 ? " Licht ist an" : " Lichter sind an") : "Alles aus")));
      if (note) name.lastChild.className = "err";
      head.append(name, el("div", "now", time)); box.appendChild(head);
      const grid = el("div", "rooms");
      groups.forEach((g, i) => {
        const card = el("section");
        card.style.gridColumn = Math.round(g.h.x * 2) + 1 + " / span " + Math.round((Math.min(12, ...groups.filter((o) => o.h.y === g.h.y && o.h.x > g.h.x).map((o) => o.h.x)) - g.h.x) * 2);
        card.style.gridRow = String(rows.indexOf(g.h.y) + 1);
        const [label, ...rest] = names[i].split(": ");
        const h = el("div", "gh"); h.appendChild(el("h2", "", label)); if (rest.length) h.appendChild(el("p", "", rest.join(": ")));
        const line = el("div", "tiles");
        for (const t of g.tiles) {
          const b = btn("tile" + (on(t) ? " on" : "") + (gone(t) ? " gone" : ""), undefined, (b) => {
            if (t.tap_action.confirm) { ask = t; paint(); return; }
            b.classList.add("sent"); run(t);
          });
          if (t.options.icon) { const ic = el("ha-icon"); ic.icon = t.options.icon; ic.setAttribute("icon", t.options.icon); b.appendChild(ic); }
          b.appendChild(el("span", "", t.options.text.trim()));
          line.appendChild(b);
        }
        card.append(h, line); grid.appendChild(card);
      });
      box.appendChild(grid);
      if (ask) {
        const t = ask, veil = el("div", "veil"), card = el("div", "card"), line = el("div", "choice");
        const shut = () => { ask = null; paint(); };
        veil.addEventListener("click", (e) => { e.stopPropagation(); shut(); });
        card.addEventListener("click", (e) => e.stopPropagation());
        line.append(btn("", "Abbrechen", shut), btn("yes", "Ja", () => { ask = null; run(t); }));
        card.append(el("h2", "", t.tap_action.confirm), line); veil.appendChild(card); box.appendChild(veil);
      }
    }
    box.update = () => { if (ask && idle() > HOLD) ask = null; paint(); };
    box.addEventListener("click", (e) => e.stopPropagation());
    sr.append(style, box); paint();
  }

  const HOME = `
.wk-home{padding-bottom:14px}.wk-home .now{margin-left:auto;font:500 48px var(--af-display)}
.wk-home .rooms{flex:1;min-height:0;display:grid;grid-template-columns:repeat(24,1fr);grid-auto-rows:1fr;column-gap:8px;row-gap:14px;margin-top:12px}
.wk-home section{display:flex;flex-direction:column;gap:12px;min-width:0;min-height:0;padding:18px;border-radius:20px;background:rgba(255,255,255,.055)}
.wk-home .gh{display:flex;align-items:baseline;gap:14px;white-space:nowrap;overflow:hidden}
.wk-home .gh p{color:#a9bbc4;font-weight:400;overflow:hidden;text-overflow:ellipsis}
.wk-home .tiles{flex:1;min-height:0;display:flex;gap:8px}
.wk-home .tile{flex:1 1 0;min-width:0;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:12px;padding:8px;border-radius:14px;background:rgba(255,255,255,.08);--mdc-icon-size:44px}
.wk-home .tile span{max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.wk-home .tile.on{background:#ffc247;color:#1c1604;font-weight:500}
.wk-home .tile.sent{animation:wk-sent .6s}
.wk-home .tile.gone{opacity:.4}
@keyframes wk-sent{0%,60%{box-shadow:inset 0 0 0 3px #ffc247}100%{box-shadow:inset 0 0 0 3px transparent}}
.wk-home .choice{display:flex;justify-content:flex-end;gap:12px}
.wk-home .choice button{height:64px;padding:0 34px;border-radius:16px;background:rgba(255,255,255,.1)}
.wk-home .choice .yes{background:#ffc247;color:#1c1604;font-weight:500}
`;

  // ── To-do-Listen: die Seite „Listen“ im selben Stil ──
  // Welche Listen erscheinen und wie sie heißen, kommt aus der Seite selbst.
  const todoData = new Map(); // Liste → Einträge; je Liste nur ein Abo
  function todoList(id) {
    if (!todoData.has(id)) {
      const c = { items: null, failed: false, at: Date.now() }; todoData.set(id, c);
      const fail = () => { c.failed = true; c.at = Date.now(); };
      d.hass.connection.subscribeMessage((m) => { c.items = m.items || []; c.failed = false; }, { type: "todo/item/subscribe", entity_id: id }).catch(fail);
    }
    const c = todoData.get(id);
    if (c.failed && Date.now() - c.at > 3e4) todoData.delete(id);
    return c;
  }
  function todos(host) {
    const sr = host.shadowRoot, old = sr.querySelector(".wk-todo");
    if (old) { old.update(); return; }
    const all = host.page.widgets || [], cols = all.filter((w) => w.type === "todo" && w.options && w.options.entity).sort((a, b) => a.x - b.x);
    // Nur wenn sonst nichts auf der Seite liegt, das verdeckt würde
    if (!cols.length || all.some((w) => !["text", "clock", "todo"].includes(w.type))) return;
    const title = all.find((w) => w.type === "text" && w.h > 0.5);
    const label = (w) => { const h = all.find((t) => t.type === "text" && t.h <= 0.5 && t.x === w.x); return h ? text(h.options.text) : nameOf(w.options.entity); };
    const box = el("div", "wk-cal wk-todo"), style = el("style"); style.textContent = CAL + TODOS;
    let drawn = "", undo = null, note = "";
    const due = (i) => {
      if (!i.due) return null;
      const x = when(i.due), n = Math.round((day(x) - day(new Date())) / 864e5), date = x.getDate() + "." + (x.getMonth() + 1) + ".";
      return { late: n < 0, text: n < 0 ? "seit " + date : n === 0 ? "heute" : n === 1 ? "morgen" : WDAY[x.getDay()] + " " + date };
    };
    async function mark(id, item, status) {
      try { await d.hass.callService("todo", "update_item", { entity_id: id, item: item.uid, status }); note = ""; return true; }
      catch (e) { note = "Hat nicht geklappt: " + item.summary; paint(); return false; }
    }
    const btn = (cls, txt, fn) => { const b = el("button", cls, txt); b.addEventListener("click", (e) => { e.stopPropagation(); fn(b); }); return b; };
    function paint() {
      if (!d.hass) return;
      if (undo && Date.now() - undo.at > 8000) undo = null;
      const now = new Date(), data = cols.map((w) => todoList(w.options.entity)), names = cols.map(label);
      const open = data.map((c) => (c.items || []).filter((i) => i.status === "needs_action"));
      const key = JSON.stringify([hm(now), now.getDate(), names, open.map((l) => l.map((i) => [i.uid, i.summary, i.due])), data.map((c) => [!!c.items, c.failed]), undo && undo.item.uid, note]);
      if (key === drawn) return;
      const tops = [...box.querySelectorAll(".items")].map((e) => e.scrollTop);
      drawn = key; box.textContent = "";
      const sum = open.reduce((n, l) => n + l.length, 0), head = el("header"), name = el("div", "title");
      name.append(el("h1", "", title ? text(title.options.text) : "Zu tun"), el("p", note ? "err" : "", note || (data.every((c) => c.items) ? (sum ? sum + " offen" : "Alles erledigt") : "")));
      head.appendChild(name);
      if (undo) head.appendChild(btn("undo", "Rückgängig", () => { const u = undo; undo = null; mark(u.id, u.item, "needs_action"); paint(); }));
      head.appendChild(el("div", "now", hm(now))); box.appendChild(head);
      const grid = el("div", "lists"); grid.style.gridTemplateColumns = "repeat(" + cols.length + ",minmax(0,1fr))";
      cols.forEach((w, k) => {
        const id = w.options.entity, card = el("section"), top = el("div", "gh"), items = el("div", "items");
        top.append(el("h2", "", names[k]), el("p", "", data[k].items ? String(open[k].length) : ""));
        const add = btn("add", "+", () => edit(id)); add.setAttribute("aria-label", names[k] + " bearbeiten"); top.appendChild(add);
        for (const i of open[k]) {
          const row = btn("todo", undefined, async (b) => {
            if (b.classList.contains("done")) return;
            b.classList.add("done");
            await new Promise((r) => setTimeout(r, 300));
            undo = { id, item: i, at: Date.now() };
            if (!(await mark(id, i, "completed"))) { undo = null; b.classList.remove("done"); }
            paint();
          });
          const t = el("span", "t"), when2 = due(i); t.appendChild(el("span", "", i.summary));
          if (when2) t.appendChild(el("small", when2.late ? "late" : "", when2.text));
          row.append(el("i"), t); items.appendChild(row);
        }
        if (!open[k].length) items.appendChild(el("p", "empty", data[k].failed ? "Die Liste lässt sich gerade nicht laden" : data[k].items ? w.options.empty_text || "Alles erledigt" : "Wird geladen …"));
        card.append(top, items); grid.appendChild(card);
      });
      box.appendChild(grid);
      [...box.querySelectorAll(".items")].forEach((e, k) => { e.scrollTop = tops[k] || 0; });
    }
    box.update = paint;
    box.addEventListener("click", (e) => e.stopPropagation());
    sr.append(style, box); paint();
  }

  const TODOS = `
.wk-todo{padding-bottom:14px}.wk-todo .now{margin-left:auto;font:500 48px var(--af-display,var(--af-sans,sans-serif))}
.wk-todo .err{color:#ff8a66}
.wk-todo .undo{height:52px;padding:0 22px;border-radius:14px;background:rgba(255,255,255,.1)}
.wk-todo .lists{flex:1;min-height:0;display:grid;grid-template-rows:minmax(0,1fr);gap:12px;margin-top:12px}
.wk-todo section{display:flex;flex-direction:column;gap:12px;min-width:0;min-height:0;padding:16px;border-radius:20px;background:rgba(255,255,255,.055)}
.wk-todo .gh{display:flex;align-items:center;gap:10px;white-space:nowrap}
.wk-todo .gh h2{overflow:hidden;text-overflow:ellipsis;font-size:26px}
.wk-todo .gh p{color:#a9bbc4;font-weight:400}
.wk-todo .add{margin-left:auto;flex:none;width:52px;height:52px;border-radius:14px;background:#ffc247;color:#1c1604;font-size:32px;line-height:1}
.wk-todo .todos{flex:1;min-height:0;display:flex;flex-direction:column;gap:6px;overflow-y:auto;touch-action:pan-y;scrollbar-width:none}
.wk-todo .todo{flex:none;display:flex;align-items:center;gap:14px;min-height:60px;padding:8px 12px;border-radius:14px;background:rgba(255,255,255,.08);text-align:left;touch-action:pan-y}
.wk-todo .todo i{flex:none;width:26px;height:26px;border-radius:50%;border:2px solid #a9bbc4}
.wk-todo .todo .t{min-width:0;display:flex;flex-direction:column;gap:2px;overflow-wrap:anywhere}
.wk-todo .todo small{font-size:17px;color:#a9bbc4}.wk-todo .todo small.late{color:#ff8a66}
.wk-todo .todo.done{opacity:.45;text-decoration:line-through}.wk-todo .todo.done i{background:#ffc247;border-color:#ffc247}
.wk-todo .empty{color:#a9bbc4;font-weight:400;padding:8px 4px}
`;

  // ── Tastatur ──
  function keys(input, enter) {
    const box = el("div", "wk-keys"); let up = true, num = false, rep = 0;
    const A = ["qwertzuiopü", "asdfghjklöä", "⇧yxcvbnmß⌫"], N = ["1234567890", "-/:;()€&%", "⇧.,?!'\"+⌫"];
    const type = (t) => { const a = input.selectionStart ?? input.value.length, b = input.selectionEnd ?? a; if (input.value.length - (b - a) + t.length > 200) return; input.setRangeText(t, a, b, "end"); input.dispatchEvent(new Event("input")); };
    const back = () => { let a = input.selectionStart ?? input.value.length, b = input.selectionEnd ?? a; if (a === b) a = Math.max(0, a - 1); input.setRangeText("", a, b, "end"); input.dispatchEvent(new Event("input")); };
    const stop = () => { clearTimeout(rep); };
    const press = (k) => {
      touched = Date.now(); input.focus({ preventScroll: true });
      if (k === "⌫") { back(); const go = () => { back(); rep = setTimeout(go, 70); }; rep = setTimeout(go, 450); return; }
      if (k === "⇧") { up = !up; paint(); return; }
      if (k === "123" || k === "ABC") { num = !num; build(); return; }
      if (k === "⏎") return enter();
      type(up && !num ? (k === "ß" ? "ß" : k.toUpperCase()) : k);
    };
    const paint = () => { for (const b of box.querySelectorAll("button")) { const k = b.dataset.k; if (k.length === 1 && /[a-zäöü]/.test(k)) b.textContent = up ? k.toUpperCase() : k; if (k === "⇧") b.classList.toggle("on", up); } };
    function build() {
      box.textContent = "";
      const row = (list) => {
        const r = el("div");
        for (const k of list) { const b = el("button", k.length > 1 || "⇧⌫⏎ ".includes(k) ? "f" : "", k === " " ? "Leertaste" : k); b.dataset.k = k; if (k === " ") b.classList.add("space"); b.addEventListener("pointerdown", (e) => { e.preventDefault(); press(k); }); for (const x of ["pointerup", "pointerleave", "pointercancel"]) b.addEventListener(x, stop); r.appendChild(b); }
        box.appendChild(r);
      };
      for (const l of num ? N : A) row([...l].filter((k) => !(num && k === "⇧"))); row([num ? "ABC" : "123", ",", " ", ".", "⏎"]); paint();
    }
    // Satzanfang groß, sonst klein – wie auf dem Handy
    input.addEventListener("input", () => { const want = !input.value || /[.!?] $/.test(input.value); if (want !== up) { up = want; paint(); } });
    build(); return box;
  }

  const ADD = `.wk-add{position:absolute;right:0;top:-50px;width:48px;height:48px;border:0;border-radius:14px;background:rgba(255,255,255,.1);color:var(--af-accent,#ffc247);font:500 32px/1 var(--af-sans,sans-serif);cursor:pointer;-webkit-tap-highlight-color:transparent;z-index:2}.wk-add.in{top:-8px}.wk-add:active{background:var(--af-accent,#ffc247);color:#1c1604}.more{cursor:pointer;padding:8px 0}.calm{cursor:pointer}`;
  const CSS = `
.nav{opacity:0!important;pointer-events:none!important}
.wk-dock button,.wk-sheet button{border:0;background:none;color:inherit;font:inherit;cursor:pointer;-webkit-tap-highlight-color:transparent;touch-action:manipulation}
.wk-dock{position:absolute;left:14px;right:14px;bottom:0;height:52px;z-index:24;display:flex;justify-content:space-between;align-items:stretch;gap:8px;white-space:nowrap;font:500 18px/1 var(--af-sans);color:var(--af-ink);transition:opacity .4s}
.wk-dock.off{opacity:0;pointer-events:none}
.wk-pages{display:flex;min-width:0;overflow-x:auto;scrollbar-width:none}
.wk-pages button{padding:0 11px;color:var(--af-ink-2);position:relative;transition:color .2s}
.wk-pages button.on{color:var(--af-ink)}
.wk-pages button.on::after{content:"";position:absolute;left:11px;right:11px;bottom:6px;height:4px;border-radius:2px;background:var(--af-accent)}
.wk-pages button:active{color:var(--af-accent)}
.wk-pin{display:flex;align-items:center;gap:6px;padding:0 10px!important;margin:4px 0 6px;border-radius:12px;color:var(--af-ink-2)!important}
.wk-pin i{font-style:normal;font-size:17px;opacity:.7;font-variant-numeric:tabular-nums}
.wk-pin svg{width:20px;height:20px}
.wk-pin.on{background:var(--af-accent)!important;color:#1c1604!important}
.wk-pin:active,.wk-gear:active{opacity:.6}
.wk-claude{display:flex;align-items:center;gap:5px;padding:0 9px!important;margin:4px 0 6px;border-radius:12px}
.wk-claude svg{width:20px;height:20px}
.wk-claude:active{background:var(--af-accent)!important;color:#1c1604}
.wk-side{display:flex;flex:none;align-items:stretch;gap:2px}
.wk-gear{display:flex;align-items:center;gap:8px;padding:0 12px!important;margin:4px 0 6px;border-radius:12px;color:var(--af-ink-2)!important}
.wk-gear svg{width:24px;height:24px}
.wk-gear.new{color:var(--af-accent)!important}
.wk-modal{position:absolute;inset:0;z-index:52;display:grid;place-items:center;background:rgba(4,14,20,.62);font:400 24px/1.35 var(--af-sans);color:#f4f7f8;animation:wk-fade .2s}
.wk-modal.bye{opacity:0;transition:opacity .2s}
@keyframes wk-fade{from{opacity:0}}
.wk-modal button{border:0;font:inherit;cursor:pointer;-webkit-tap-highlight-color:transparent;touch-action:manipulation;height:64px;border-radius:16px;padding:0 26px;color:#f4f7f8;background:rgba(255,255,255,.1)}
.wk-card{width:760px;box-sizing:border-box;background:#12303e;border-radius:28px;padding:28px 36px 36px}
.wk-title{display:flex;justify-content:space-between;align-items:center;margin-right:-14px}
.wk-title b{font-weight:400;color:#a9bbc4}
.wk-modal .wk-x{background:none;font-size:36px;width:64px;padding:0;color:#a9bbc4}
.wk-upd h3{font:500 38px/1.2 var(--af-sans);margin:10px 0 12px}
.wk-upd p{margin:0;color:#a9bbc4}
.wk-upd ul{margin:0;padding:0 0 0 24px;color:#d5dfe3}
.wk-upd li{margin:6px 0}
.wk-row2{display:flex;gap:12px;margin-top:24px}
.wk-modal .wk-main{background:#ffc247;color:#1c1604;font-weight:500}
.wk-modal button:active{background:#fff;color:#0c202b}
.wk-bar{height:8px;border-radius:4px;background:rgba(255,255,255,.14);margin:28px 0 30px;overflow:hidden}
.wk-bar i{display:block;height:100%;border-radius:4px;background:#ffc247;transition:width .2s}
.wk-bar.run i{width:28%;animation:wk-run 1.4s ease-in-out infinite alternate}
@keyframes wk-run{to{transform:translateX(257%)}}
.wk-more{display:grid;grid-template-columns:1fr 1fr;gap:12px;margin-top:32px;padding-top:28px;border-top:1px solid rgba(255,255,255,.14)}
.wk-sheet{position:absolute;inset:0;z-index:50;background:#0c202b;color:#f4f7f8;font:400 26px/1.2 var(--af-sans);display:grid;grid-template:88px 1fr/500px 1fr;column-gap:36px;padding:24px 44px 24px;box-sizing:border-box;animation:wk-in .25s ease-out}
@keyframes wk-in{from{opacity:0;transform:translateY(24px)}}
.wk-head{grid-column:1/3;display:flex;gap:28px;align-items:flex-start}
.wk-done{background:#ffc247!important;color:#1c1604!important;height:60px;padding:0 30px;border-radius:16px;font-weight:500!important}
.wk-done:active,.wk-go:active{background:#fff!important}
.wk-tabs{display:flex;gap:4px;height:60px}
.wk-tabs button{padding:0 18px;color:#a9bbc4;position:relative}
.wk-tabs button.on{color:#f4f7f8;font-weight:500}
.wk-tabs button.on::after{content:"";position:absolute;left:18px;right:18px;bottom:4px;height:4px;border-radius:2px;background:#ffc247}
.wk-tabs button:active{color:#ffc247}
.wk-list{overflow-y:auto;overscroll-behavior:contain;touch-action:pan-y;scrollbar-width:none}
.wk-row{display:flex;align-items:center;border-top:1px solid rgba(255,255,255,.14);min-height:62px;transition:opacity .25s}
.wk-row.gone,.wk-row.wait{opacity:.35}
.wk-row.ed{background:rgba(255,194,71,.14)}
.wk-check{flex:none;width:56px;height:62px;position:relative}
.wk-check::before{content:"";position:absolute;left:8px;top:17px;width:24px;height:24px;border:2px solid #8fa5b0;border-radius:7px}
.wk-check:active::before,.gone .wk-check::before{background:#ffc247;border-color:#ffc247}
.wk-text{flex:1;text-align:left;padding:10px 0!important;overflow-wrap:anywhere}
.wk-del{flex:none;min-width:56px;height:62px;color:#8fa5b0!important;font-size:32px!important}
.wk-del.sure{color:#ff8a66!important;font-size:22px!important;padding:0 8px}
.wk-empty{color:#a9bbc4;padding:20px 0}
.wk-type{display:flex;flex-direction:column;min-width:0}
.wk-line{display:flex;gap:12px;height:68px}
.wk-line input{flex:1;min-width:0;box-sizing:border-box;border:2px solid #4a6573;border-radius:16px;background:#14303d;color:#f4f7f8;font:inherit;padding:0 20px;outline:none}
.wk-line input:focus{border-color:#ffc247}
.wk-line input::placeholder{color:#8fa5b0}
.wk-go{background:#ffc247!important;color:#1c1604!important;border-radius:16px;padding:0 24px;font-weight:500!important}
.wk-note{min-height:28px;padding:8px 4px 0;font-size:20px;color:#ff8a66}
.wk-old{flex:1;display:flex;flex-wrap:wrap;gap:10px;align-content:flex-start;overflow:hidden;font-size:21px;min-height:0;margin-bottom:14px}
.wk-old span{width:100%;color:#a9bbc4}
.wk-old button{height:48px;padding:0 18px;border-radius:14px;background:rgba(255,255,255,.09);max-width:320px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.wk-old button:active{background:#ffc247;color:#1c1604}
.wk-keys{user-select:none}
.wk-keys div{display:flex;gap:7px;margin-top:7px}
.wk-keys button{flex:1 1 0;height:66px;border-radius:12px;background:#21404e!important;font-size:28px;touch-action:none!important;padding:0}
.wk-keys button.f{flex:1.5 1 0;background:#17323f!important;font-size:22px}
.wk-keys button.space{flex:6 1 0;color:#a9bbc4}
.wk-keys button.on{background:#f4f7f8!important;color:#0c202b}
.wk-keys button:active{background:#ffc247!important;color:#1c1604}`;
  setInterval(tidy, 1000);
  send("update", "state");
})();
