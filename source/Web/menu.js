"use strict";
const cmds = { list: [], skills: [], open: new Set() };

async function openMenu() {
  try {
    const r = await fetch("api/commands", { credentials: "same-origin" });
    if (r.ok) { const j = await r.json(); cmds.list = j.commands; cmds.skills = j.skills; }
  } catch { }
  renderMenu();
  $("cmds").classList.add("on");
}

function closeMenu() { $("cmds").classList.remove("on"); }

function renderMenu() {
  const list = $("cmdList");
  list.replaceChildren();
  let group = null, box = list;
  const section = name => {
    const d = el("details");
    d.open = cmds.open.has(name);
    d.ontoggle = () => { if (d.open) cmds.open.add(name); else cmds.open.delete(name); };
    d.appendChild(el("summary", "", name));
    list.appendChild(d);
    box = d;
  };
  const item = (label, hint, title, busyOk, onclick) => {
    const b = el("button");
    b.type = "button";
    b.title = title;
    b.dataset.title = title;
    b.append(el("span", "label", label), el("span", "hint", hint));
    b._busyOk = busyOk;
    b.onclick = onclick;
    box.appendChild(b);
  };
  for (const c of cmds.list) {
    if (c.group !== group) {
      group = c.group;
      section(group);
      if (group === "Settings") item("All settings…", "Models, servers, behaviour, safety, web search, restart", "settings window", false, () => openSettings());
    }
    item(c.label + (c.input !== "none" ? "…" : ""), c.hint, "/" + c.command, c.busy, () => openCommand(c));
  }
  if (cmds.skills.length) {
    section("Skills");
    for (const s of cmds.skills) {
      item(s.name + "…", s.description, "/" + s.name, false,
        () => askText(s.name, "Load this skill and send it to the model. What should the model do with it? Leave empty to only load it.", true, false, text => run(s.name, text)));
    }
  }
  box = list;
  item("Quit solv…", "Stop this session; the conversation stays saved", "quit", true, () => $("quitDialog").showModal());
  list.lastChild.classList.add("quit");
  updateMenuBusy();
}

function updateMenuBusy() {
  for (const b of $("cmdList").querySelectorAll("button")) {
    b.disabled = !!busySince && !b._busyOk;
    b.title = b.disabled ? "Wait until solv finishes, or press Stop" : b.dataset.title;
  }
}

function run(command, value) {
  post("input", { text: ("/" + command + " " + (value || "")).trim() });
}

const dialog = { ok: null };

function showDialog(title, prompt, body, okLabel, onOk) {
  $("cmdTitle").textContent = title;
  $("cmdPrompt").textContent = prompt || "";
  $("cmdPrompt").style.display = prompt ? "" : "none";
  $("cmdBody").replaceChildren(...(body ? [body] : []));
  $("cmdOk").textContent = okLabel || "OK";
  $("cmdOk").style.display = onOk ? "" : "none";
  $("cmdOk").disabled = false;
  dialog.ok = onOk;
  if (!$("cmdDialog").open) $("cmdDialog").showModal();
}

function closeDialog() { $("cmdDialog").close(); dialog.ok = null; }

function confirmThen(c, action) {
  if (!c.confirm) { closeDialog(); action(); return; }
  showDialog(c.label, c.confirm, null, "Yes", () => { closeDialog(); action(); });
}

function askText(title, prompt, optional, multiline, onOk) {
  const field = document.createElement(multiline ? "textarea" : "input");
  if (!multiline) field.type = "text";
  showDialog(title, prompt, field, "OK", () => { if (!optional && !field.value.trim()) return; closeDialog(); onOk(field.value.trim()); });
  const sync = () => { $("cmdOk").disabled = !optional && !field.value.trim(); };
  field.addEventListener("input", sync);
  field.addEventListener("keydown", ev => {
    if (ev.key === "Enter" && (!multiline || ev.ctrlKey || ev.metaKey) && !ev.shiftKey) { ev.preventDefault(); if (dialog.ok) dialog.ok(); }
  });
  sync();
  setTimeout(() => field.focus());
}

function openCommand(c) {
  if (c.command === "mcp") { closeMenu(); openSettings("MCP"); return; }
  if (c.input === "text") { askText(c.label, c.prompt, c.optional, c.command === "btw", text => run(c.command, text)); return; }
  if (c.input === "pick") { pickValue(c); return; }
  if (c.confirm) confirmThen(c, () => run(c.command));
  else run(c.command);
}

async function completions(c, typed) {
  if (c.choices) return c.choices;
  try {
    const r = await fetch("api/complete?text=" + encodeURIComponent("/" + c.command + " " + typed), { credentials: "same-origin" });
    return r.ok ? (await r.json()).items : [];
  } catch { return []; }
}

function pickValue(c) {
  const wrap = el("div");
  const filter = document.createElement("input");
  filter.type = "text";
  filter.placeholder = c.free ? "Folder path" : "Filter";
  const picks = el("div", "picks");
  wrap.append(filter, picks);
  let token = 0, cached = null;
  const choose = value => confirmThen(c, () => run(c.command, value));
  const refresh = async () => {
    const mine = ++token;
    const typed = filter.value;
    let items = !c.free && cached ? cached : await completions(c, c.free ? typed : "");
    if (mine !== token) return;
    if (!c.free && !cached) cached = items;
    if (!c.free && typed) {
      const t = typed.toLowerCase();
      items = items.filter(i => (i.value + " " + (i.hint || "")).toLowerCase().includes(t));
    }
    picks.replaceChildren(...(items.length ? items.map(i => {
      const b = el("button");
      b.type = "button";
      b.append(el("span", "v", i.value || i.hint), el("span", "h", i.value ? i.hint || "" : ""));
      b.onclick = () => { if (c.free) { filter.value = i.value; refresh(); filter.focus(); } else choose(i.value); };
      return b;
    }) : [el("div", "none", c.free ? "No folders match." : "Nothing to pick.")]));
  };
  showDialog(c.label, c.prompt, wrap, c.free ? "Use this folder" : null, c.free ? () => { if (filter.value.trim()) choose(filter.value.trim()); } : null);
  filter.addEventListener("input", refresh);
  filter.addEventListener("keydown", ev => { if (ev.key === "Enter" && c.free && dialog.ok) { ev.preventDefault(); dialog.ok(); } });
  refresh();
  setTimeout(() => filter.focus());
}
