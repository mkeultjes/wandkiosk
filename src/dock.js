// Bedienung für Ambiframe: Leiste zum direkten Springen, „Hier bleiben“ und Listen bearbeiten.
// Arbeitet nur mit dem, was Ambiframe im Browser selbst anbietet (Seiten zeigen, nächste Seite, Home-Assistant-Verbindung).
(() => {
  if (window.top !== window || location.origin !== __ORIGIN__) return;
  const HOLD = 180e3; // so lange bleibt eine Seite nach der letzten Berührung stehen
  let d = null, root = null, dock = null, sheet = null, pinned = false, touched = 0, allow = false;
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
    if (sheet) return true;
    if (pinned && p && !open(p) && idle() > HOLD) { pinned = false; draw(); }
    return pinned || idle() < HOLD;
  }
  function attach(x) {
    d = x; root = d.shadowRoot; dock = null; sheet = null;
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
  const PIN = '<svg viewBox="0 0 24 24"><path fill="currentColor" d="M16 12V4h1V2H7v2h1v8l-2 2v2h5.2v6h1.6v-6H18v-2z"/></svg>';
  function tidy() {
    if (!d || !d.isConnected) { const x = find(document, "AF-DISPLAY"); if (!x || !x.shadowRoot || !x.display) return; attach(x); }
    const stage = root.querySelector(".stage"); if (!stage) return;
    if (!dock || dock.parentNode !== stage) { dock = el("div", "wk-dock"); dock.addEventListener("click", (e) => e.stopPropagation()); stage.appendChild(dock); }
    if (sheet && sheet.parentNode !== stage) stage.appendChild(sheet);
    for (const p of root.querySelectorAll("af-page")) if (p.shadowRoot) for (const t of p.shadowRoot.querySelectorAll("af-todo")) plus(t);
    if (sheet && idle() > HOLD) close();
    draw();
  }
  let drawn = "";
  function draw() {
    if (!dock || !root) return;
    const p = current(), list = pages(), free = !!root.querySelector("button.nav");
    dock.classList.toggle("off", !free || !!sheet || (p && night(p) && idle() > 10e3));
    const key = JSON.stringify([list.map((x) => [x.id, x.name]), p && p.id, pinned]);
    if (key === drawn && dock.childNodes.length) return;
    drawn = key; dock.textContent = "";
    const row = el("div", "wk-pages"); dock.appendChild(row);
    for (const x of list) {
      const b = el("button", p && p.id === x.id ? "on" : "", x.name);
      b.addEventListener("click", () => { d.showPage(x.id); setTimeout(draw, 60); }); row.appendChild(b);
    }
    const k = el("button", "wk-pin" + (pinned ? " on" : "")); k.innerHTML = PIN; k.appendChild(el("span", "", pinned ? "Bleibt hier" : "Hier bleiben"));
    k.addEventListener("click", () => { pinned = !pinned; if (!pinned) touched = 0; draw(); }); dock.appendChild(k);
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
  const nameOf = (id) => { const s = d.hass && d.hass.states[id]; return ((s && s.attributes.friendly_name) || id.split(".")[1]).trim().replace(/\bfrueh\b/, "früh"); };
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
.wk-dock{position:absolute;left:36px;right:44px;bottom:0;height:52px;z-index:24;display:flex;justify-content:space-between;align-items:stretch;font:500 20px/1 var(--af-sans);color:var(--af-ink);transition:opacity .4s}
.wk-dock.off{opacity:0;pointer-events:none}
.wk-pages{display:flex}
.wk-pages button{padding:0 20px;color:var(--af-ink-2);position:relative;transition:color .2s}
.wk-pages button.on{color:var(--af-ink)}
.wk-pages button.on::after{content:"";position:absolute;left:20px;right:20px;bottom:6px;height:4px;border-radius:2px;background:var(--af-accent)}
.wk-pages button:active{color:var(--af-accent)}
.wk-pin{display:flex;align-items:center;gap:8px;padding:0 16px!important;margin:4px 0 6px;border-radius:12px;color:var(--af-ink-2)!important}
.wk-pin svg{width:20px;height:20px}
.wk-pin.on{background:var(--af-accent)!important;color:#1c1604!important}
.wk-pin:active{opacity:.6}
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
})();
