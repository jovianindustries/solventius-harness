"use strict";
const agents = { running: [], logs: [], sel: 0, text: "", next: 0, timer: 0, loading: false, logsSeq: 0 };
const maxAgentLogChars = 512 * 1024;

function showAgents(list) {
  agents.running = list || [];
  refreshAgentLogs();
}

async function refreshAgentLogs() {
  const seq = ++agents.logsSeq;
  try {
    const r = await fetch("api/agent-logs", { credentials: "same-origin" });
    if (!r.ok || seq !== agents.logsSeq) return;
    agents.logs = (await r.json()).logs;
    if (seq !== agents.logsSeq) return;
  } catch { return; }
  if (agents.sel && !agents.logs.some(l => l.number === agents.sel)) { agents.sel = 0; agents.text = ""; agents.next = 0; }
  const running = agents.logs.filter(l => l.running).length;
  const button = $("agentsBtn");
  button.classList.toggle("on", agents.logs.length > 0);
  button.replaceChildren(document.createTextNode("Agents "), el("span", "count", running ? "● " + running : ""), document.createTextNode(running ? "" : "(" + agents.logs.length + ")"));
  renderAgentTabs();
}

function renderAgentTabs() {
  const tabs = $("agentTabs");
  tabs.replaceChildren(...agents.logs.map(l => {
    const b = el("button", (l.running ? "running" : "done") + (l.number === agents.sel ? " sel" : ""));
    b.type = "button";
    b.title = l.task;
    b.append(el("span", "st", l.running ? "●" : "✓"), el("span", "t", "#" + l.number + " " + l.task));
    if (!l.running) {
      const x = el("span", "x", "×");
      x.title = "Close this log";
      b.appendChild(x);
    }
    b.onclick = ev => ev.target.closest(".x") ? dismissAgent(l.number) : selectAgent(l.number);
    return b;
  }));
  renderAgentInfo();
}

function renderAgentInfo() {
  const info = $("agentInfo");
  const l = agents.logs.find(x => x.number === agents.sel);
  if (!l) {
    info.replaceChildren(el("span", "empty", agents.logs.length ? "Pick a sub-agent to see its live log." : "No sub-agent has run in this conversation."));
    $("agentLog").textContent = "";
    return;
  }
  const status = agents.running.find(a => a.number === l.number);
  const state = !l.running ? "finished" : status && status.tool ? "running " + status.tool : "running";
  const parts = [el("span", "task", l.task), el("span", "", state)];
  if (l.running) {
    const stop = el("button", "danger", "Stop");
    stop.type = "button";
    stop.title = "Stop this sub-agent (Alt+Shift+" + l.number + " in the terminal)";
    stop.onclick = () => { stop.disabled = true; post("agent-stop", { number: l.number }); };
    parts.push(stop);
  }
  info.replaceChildren(...parts);
}

function selectAgent(number) {
  if (agents.sel !== number) { agents.sel = number; agents.text = ""; agents.next = 0; $("agentLog").textContent = ""; }
  renderAgentTabs();
  pollAgentLog();
}

async function pollAgentLog() {
  clearTimeout(agents.timer);
  if (!$("agents").classList.contains("on") || !agents.sel || agents.loading) return;
  agents.loading = true;
  const number = agents.sel;
  let running = true;
  try {
    const r = await fetch("api/agent-log?n=" + number + "&from=" + agents.next, { credentials: "same-origin" });
    if (r.ok && number === agents.sel) {
      const c = await r.json();
      running = c.running;
      if (c.text) {
        const box = $("agentLog");
        const atBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 40;
        box.append(c.text);
        if (box.textContent.length > maxAgentLogChars) box.textContent = box.textContent.slice(-maxAgentLogChars);
        if (atBottom) box.scrollTop = box.scrollHeight;
      }
      agents.next = c.next;
      if (c.text.length > 0) running = true;
    }
  } catch {
  } finally {
    agents.loading = false;
  }
  if ($("agents").classList.contains("on") && agents.sel && number !== agents.sel) { pollAgentLog(); return; }
  agents.timer = setTimeout(pollAgentLog, running ? 1000 : 5000);
}

async function dismissAgent(number) {
  await post("agent-dismiss", { number });
  await refreshAgentLogs();
  if (!agents.logs.length) $("agents").classList.remove("on");
}

const agentsMinWidth = 320;

function setAgentsWidth(width) {
  if (!width) return;
  $("agents").style.width = Math.min(innerWidth, Math.max(agentsMinWidth, width)) + "px";
}

function resizeAgents(ev) {
  const grip = ev.currentTarget;
  grip.setPointerCapture(ev.pointerId);
  ev.preventDefault();
  const move = e => setAgentsWidth(innerWidth - e.clientX);
  const done = () => {
    grip.removeEventListener("pointermove", move);
    try { localStorage.setItem("agentsWidth", parseInt($("agents").style.width)); } catch { }
  };
  grip.addEventListener("pointermove", move);
  grip.addEventListener("lostpointercapture", done, { once: true });
}

function openAgents() {
  try { setAgentsWidth(parseInt(localStorage.getItem("agentsWidth"))); } catch { }
  $("agents").classList.add("on");
  if (!agents.sel && agents.logs.length) agents.sel = (agents.logs.find(l => l.running) || agents.logs[agents.logs.length - 1]).number;
  selectAgent(agents.sel);
}
