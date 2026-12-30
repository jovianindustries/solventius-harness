"use strict";
if (Math.min(screen.width, screen.height) <= 600) document.querySelector("meta[name=viewport]").content = "width=device-width, initial-scale=0.85, viewport-fit=cover, interactive-widget=resizes-content";

const $ = id => document.getElementById(id);
const log = $("log"), input = $("input");
const pendingTools = [];
const confirms = new Map();
const secrets = new Map();
let busySince = 0, busyLabel = "", busyTimer = 0, lastSeq = 0, instance = "", loadingState = false, stateQueued = false, quitting = false, ended = false;
let menu = { items: [], start: 0, sel: 0 }, completeSeq = 0;
const touch = matchMedia("(pointer: coarse)").matches;

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  return e;
}

function nearBottom() { return log.scrollHeight - log.scrollTop - log.clientHeight < 80; }

let stuckToBottom = true;
log.addEventListener("scroll", () => { stuckToBottom = nearBottom(); });
new ResizeObserver(() => { if (stuckToBottom) log.scrollTop = log.scrollHeight; }).observe(log);

function add(node) {
  const stick = nearBottom();
  node.classList.add("msg");
  log.appendChild(node);
  if (stick) log.scrollTop = log.scrollHeight;
  return node;
}

function setBusy(label) {
  $("busyThought").textContent = "";
  if (!label) {
    $("busy").classList.remove("on");
    document.body.classList.remove("busy");
    clearInterval(busyTimer); busyTimer = 0; busySince = 0;
    if (typeof clearEscapeStop === "function") clearEscapeStop();
    updateMenuBusy();
    return;
  }
  if (!busySince) setTimeout(updateMenuBusy);
  if (!busySince) busySince = Date.now();
  busyLabel = label;
  $("busy").classList.add("on");
  document.body.classList.add("busy");
  const tick = () => {
    const s = Math.floor((Date.now() - busySince) / 1000);
    $("busyText").textContent = busyLabel + "…" + (s > 0 ? " " + s + " s" : "");
  };
  tick();
  if (!busyTimer) busyTimer = setInterval(tick, 1000);
}

function pretty(args) {
  try { return JSON.stringify(JSON.parse(args), null, 2); } catch { return args || ""; }
}

async function post(path, body) {
  try {
    const r = await fetch("api/" + path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}), credentials: "same-origin" });
    if (r.status === 401) showBanner("Not signed in. Open the address with the token (type /web in the terminal).");
    return r.ok;
  } catch {
    showBanner("The harness does not answer.");
    return false;
  }
}

function answer(id, allowed, always = false) { post("confirm", { id, allowed, always }); }

function showEnded() {
  ended = true;
  document.querySelectorAll("dialog[open]").forEach(d => d.close());
  showBanner("");
  $("dot").classList.remove("on");
  document.body.classList.add("ended");
  document.title = "solv · ended";
}

async function quit() {
  $("quitDialog").close();
  quitting = true;
  if (!(await post("quit"))) { quitting = false; return; }
  setTimeout(showEnded, 1500);
}

function showBanner(text) { const b = $("banner"); b.textContent = text; b.classList.toggle("on", !!text); }

function fillSelect(select, items, value, label, emptyLabel) {
  select.replaceChildren();
  let group = null, parent = select;
  for (const item of items) {
    if (item.group !== undefined && item.group !== group) {
      group = item.group;
      parent = el("optgroup"); parent.label = group;
      select.appendChild(parent);
    }
    const o = el("option", "", label(item));
    o.value = item.value;
    parent.appendChild(o);
  }
  if (value === null || value === undefined || !items.some(i => i.value === value)) {
    const o = el("option", "", emptyLabel || "none selected");
    o.value = ""; o.disabled = true;
    select.insertBefore(o, select.firstChild);
    select.value = "";
  } else {
    select.value = value;
  }
}

async function loadState() {
  if (loadingState) { stateQueued = true; return; }
  loadingState = true;
  try {
    const r = await fetch("api/state", { credentials: "same-origin" });
    if (r.status === 401) { showBanner("Not signed in. Open the address with the token (type /web in the terminal)."); return; }
    const s = await r.json();
    $("ws").textContent = s.workspace || "";
    $("ws").title = s.workspace || "";
    const wsName = (s.workspace || "").split(/[\\/]/).filter(Boolean).pop();
    document.title = wsName ? "solv · " + wsName : "solv";
    if (typeof questionMark === "function") questionMark();
    fillSelect($("model"), s.models.map(m => ({ value: m.id, group: m.group })), s.active_model, i => i.value, "no model selected");
    fillSelect($("mode"), s.modes.map(m => ({ value: m.name, description: m.description })), s.mode, i => i.value, "no mode selected");
    $("think").textContent = s.thinking || "";
    [...$("mode").options].forEach(o => { const m = s.modes.find(x => x.name === o.value); if (m) o.title = m.description; });
  } catch {
  } finally {
    loadingState = false;
    if (stateQueued) { stateQueued = false; loadState(); }
  }
}

function connect() {
  const source = new EventSource("api/events" + (lastSeq ? "?after=" + encodeURIComponent(instance + "." + lastSeq) : ""));
  source.onopen = () => { $("dot").classList.add("on"); showBanner(""); };
  source.onmessage = m => {
    const e = JSON.parse(m.data);
    const from = (m.lastEventId || "").split(".")[0];
    if (from !== instance) {
      if (instance) { resetChatState(); setBusy(null); loadState(); refreshAgentLogs(); }
      if (restarting) { clearTimeout(restarting); restarting = 0; showBanner(""); }
      instance = from;
      lastSeq = 0;
    }
    if (e.type === "reasoning_progress") { if (busySince) $("busyThought").textContent = e.text ? "✻ " + e.text : ""; return; }
    if (e.type === "reply_progress") { showLiveReply(e.text); return; }
    if (e.type === "reply_stopped") { stopLiveReply(e.text); return; }
    if (e.seq <= lastSeq) return;
    lastSeq = e.seq;
    try { render(e); } catch (err) { console.error(err); add(el("div", "sys error", "Could not show a " + e.type + " event: " + err.message)); }
  };
  source.onerror = async () => {
    if (ended || quitting) { source.close(); showEnded(); return; }
    $("dot").classList.remove("on");
    if (source.readyState === EventSource.CLOSED) {
      try {
        const probe = await fetch("api/state", { credentials: "same-origin" });
        if (probe.status === 401) {
          showBanner("Not signed in. Open the address with the token (type /web in the terminal).");
          return;
        }
      } catch { }
      setTimeout(connect, 2000);
    }
  };
}

async function send() {
  const text = input.value;
  const command = text.trimStart().startsWith("/");
  const files = command ? [] : attachments.splice(0);
  if (!text.trim() && !files.length) return;
  const message = [text.trim() ? text : "", ...files.filter(f => !f.image).map(fileBlock), ...files.filter(f => f.image).map(f => '"' + f.path + '"')].filter(Boolean).join("\n\n");
  files.filter(f => f.image).forEach(f => sentImages.set(f.path, f));
  input.value = "";
  hideMenu();
  resize();
  renderChips();
  if (!(await post("input", { text: message }))) {
    files.filter(f => f.image).forEach(f => sentImages.delete(f.path));
    if (files.length) { attachments.unshift(...files); renderChips(); }
    if (!input.value) { input.value = text; resize(); }
    add(el("div", "sys warning", "The message was not sent (the limit is about 1 MB)."));
  }
}
