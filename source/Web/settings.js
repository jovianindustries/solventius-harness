"use strict";
const prefs = { data: null, tab: "Models", changed: {}, errors: {}, editing: null, reload: false };
const prefTabs = ["Models", "Servers", "MCP", "Behaviour", "Safety", "Web search", "Help & updates"];

async function openSettings(tab) {
  if (tab) prefs.tab = tab;
  prefs.changed = {}; prefs.errors = {}; prefs.editing = null;
  if (!(await loadSettings())) return;
  renderSettings();
  if (!$("settingsDialog").open) $("settingsDialog").showModal();
}

async function loadSettings() {
  try {
    const r = await fetch("api/settings", { credentials: "same-origin" });
    if (!r.ok) { showBanner("Could not read the settings."); return false; }
    prefs.data = await r.json();
    return true;
  } catch { showBanner("The harness does not answer."); return false; }
}

function closeSettings() {
  if (Object.keys(prefs.changed).length && !confirm("Close without saving your changes?")) return;
  $("settingsDialog").close();
}

function prefValue(f) { return f.key in prefs.changed ? prefs.changed[f.key] : f.value; }

function setPref(f, value) {
  if (value === f.value) delete prefs.changed[f.key]; else prefs.changed[f.key] = value;
  delete prefs.errors[f.key];
  renderSettingsFooter();
}

function shown(f, value) {
  if (f.kind === "bool") return value ? "on" : "off";
  if (f.kind === "choice") { const o = (f.options || []).find(x => x.value === value); return o ? o.label : value; }
  if (f.kind === "text") return value ? "“" + (value.length > 40 ? value.slice(0, 40) + "…" : value) + "”" : "empty";
  return String(value);
}

function fieldRow(f) {
  const row = el("div", "pref");
  const value = prefValue(f);
  const head = el("div", "pref-head");
  const label = el("label", "pref-label", f.label);
  let control;
  if (f.kind === "bool") {
    control = document.createElement("input");
    control.type = "checkbox";
    control.checked = !!value;
    control.onchange = async () => {
      if (f.command) {
        const next = control.checked;
        control.disabled = true;
        const ok = await post("input", { text: "/" + f.command + " " + (next ? "on" : "off") });
        control.disabled = false;
        if (ok) { f.value = next; renderSettings(); } else { control.checked = !!f.value; showSettingsError("Could not change " + f.label + "."); }
        return;
      }
      setPref(f, control.checked);
    };
    label.prepend(control);
    head.appendChild(label);
  } else {
    head.appendChild(label);
    if (f.kind === "choice") {
      control = document.createElement("select");
      for (const o of f.options || []) { const opt = el("option", "", o.label); opt.value = o.value; control.appendChild(opt); }
      if (!(f.options || []).some(o => o.value === value)) { const opt = el("option", "", value + " (not in the list)"); opt.value = value; control.prepend(opt); }
      control.value = value;
      control.onchange = () => setPref(f, control.value);
    } else if (f.kind === "int") {
      control = document.createElement("input");
      control.type = "number"; control.min = f.min; control.max = f.max; control.step = 1;
      control.value = value;
      control.oninput = () => setPref(f, control.value === "" ? "" : Number(control.value));
    } else {
      control = document.createElement(f.multiline ? "textarea" : "input");
      if (!f.multiline) control.type = "text";
      control.value = value || "";
      control.oninput = () => setPref(f, control.value);
    }
    control.id = "pref-" + f.key;
    label.htmlFor = control.id;
  }
  row.appendChild(head);
  if (f.kind !== "bool") row.appendChild(control);
  const help = el("div", "pref-help", f.help);
  if (value !== f.default) {
    const reset = el("button", "link", "Reset to default (" + shown(f, f.default) + ")");
    reset.type = "button";
    reset.onclick = async () => {
      if (f.command) {
        reset.disabled = true;
        const ok = await post("input", { text: "/" + f.command + " " + (f.default ? "on" : "off") });
        reset.disabled = false;
        if (ok) { f.value = f.default; renderSettings(); } else showSettingsError("Could not reset " + f.label + ".");
        return;
      }
      setPref(f, f.default);
      renderSettings();
    };
    help.append(" ", reset);
  }
  row.appendChild(help);
  if (prefs.errors[f.key]) row.appendChild(el("div", "pref-error", prefs.errors[f.key]));
  return row;
}

function section(title, ...children) {
  const s = el("div", "pref-section");
  if (title) s.appendChild(el("h4", "", title));
  s.append(...children);
  return s;
}

function smallButton(text, cls, onclick, title) {
  const b = el("button", cls || "", text);
  b.type = "button";
  if (title) b.title = title;
  b.onclick = onclick;
  return b;
}

async function settingsPost(path, body) {
  try {
    const r = await fetch("api/" + path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), credentials: "same-origin" });
    const j = await r.json().catch(() => ({}));
    return { ok: r.ok, body: j };
  } catch { return { ok: false, body: { error: "The harness does not answer." } }; }
}

function showSettingsError(message) {
  prefs.errors[""] = message;
  renderSettingsFooter();
}

function runFromSettings(command, value) {
  if (Object.keys(prefs.changed).length && !confirm("Leave settings without saving your changes?")) return;
  prefs.changed = {};
  $("settingsDialog").close();
  run(command, value);
}

function modelsTab(d) {
  const parts = d.fields.filter(f => f.tab === "Models").map(fieldRow);
  const table = el("div", "pref-list");
  if (!d.models.length) table.appendChild(el("div", "pref-help", "No models found. Add a server or a model below."));
  for (const m of d.models) {
    const row = el("div", "pref-item" + (m.active ? " active" : ""));
    const name = el("div", "grow");
    name.append(el("div", "", m.id + (m.vision ? "  👁" : "")), el("div", "pref-help", m.from));
    row.appendChild(name);
    row.appendChild(m.active ? el("span", "tag", "✓ in use") : smallButton("Use", "", () => { prefs.reload = true; run("model", m.id); }, "Switch to this model now"));
    table.appendChild(row);
  }
  parts.push(section("Models you can use", table));

  const mine = el("div", "pref-list");
  d.user_models.forEach((m, i) => {
    if (prefs.editing && prefs.editing.index === i) { mine.appendChild(modelForm(d, m, i)); return; }
    const row = el("div", "pref-item");
    const name = el("div", "grow");
    name.append(el("div", "", m.id), el("div", "pref-help", m.endpoint + (m.context_size ? " · context " + m.context_size : "") + (m.vision === true ? " · sees images" : m.vision === false ? " · no images" : "")));
    const removeBtn = smallButton("Remove", "danger", async () => {
      if (!confirm("Remove " + m.id + " from your models?")) return;
      removeBtn.disabled = true;
      const r = await settingsPost("user-models", { action: "remove", index: i });
      if (!r.ok) { removeBtn.disabled = false; showSettingsError(r.body.error || "Could not remove the model."); return; }
      delete prefs.errors[""];
      await loadSettings(); renderSettings();
    });
    row.append(name,
      smallButton("Edit", "", () => { prefs.editing = { index: i }; renderSettings(); }),
      removeBtn);
    mine.appendChild(row);
  });
  if (prefs.editing && prefs.editing.index === -1) mine.appendChild(modelForm(d, {}, -1));
  const add = smallButton("Add a model", "primary", () => { prefs.editing = { index: -1 }; renderSettings(); }, "For a model your servers do not list, or one on its own server");
  parts.push(section("Your models (user_models)", el("div", "pref-help", "Models you added by hand. A server's own models show above without this."), mine, prefs.editing ? el("span") : add));
  return parts;
}

function modelForm(d, m, index) {
  const form = el("div", "pref-form");
  const id = document.createElement("input");
  id.type = "text"; id.value = m.id || ""; id.placeholder = "qwen3-coder-30b";
  const server = document.createElement("select");
  const endpoints = [...new Set(d.backends.map(b => b.endpoint).filter(Boolean))];
  for (const e of endpoints) { const o = el("option", "", e); o.value = e; server.appendChild(o); }
  const other = el("option", "", "Another address…"); other.value = "";
  server.appendChild(other);
  const address = document.createElement("input");
  address.type = "text"; address.placeholder = "http://localhost:8080/";
  if (!m.endpoint && endpoints.length) server.value = endpoints[0];
  else if (endpoints.includes(m.endpoint)) server.value = m.endpoint;
  else { server.value = ""; address.value = m.endpoint || ""; }
  const syncAddress = () => { address.style.display = server.value ? "none" : ""; };
  server.onchange = syncAddress;
  syncAddress();
  const context = document.createElement("input");
  context.type = "number"; context.min = 1024; context.step = 1024; context.placeholder = "empty = ask the server";
  if (m.context_size) context.value = m.context_size;
  const vision = document.createElement("select");
  for (const [v, t] of [["", "Ask the server"], ["true", "Yes"], ["false", "No"]]) { const o = el("option", "", t); o.value = v; vision.appendChild(o); }
  vision.value = m.vision === true ? "true" : m.vision === false ? "false" : "";
  const error = el("div", "pref-error");
  const labelled = (text, control, help) => { const l = el("label", "pref-field"); l.append(el("span", "pref-label", text), control); if (help) l.appendChild(el("span", "pref-help", help)); return l; };
  form.append(
    el("h4", "", index < 0 ? "Add a model" : "Edit " + m.id),
    labelled("Name (id)", id, "Exactly as the server calls it."),
    labelled("Server", server), address,
    labelled("Context size (tokens)", context, "How much text the model can keep in mind. Leave empty if the server tells it."),
    labelled("Sees images", vision),
    error);
  const save = smallButton(index < 0 ? "Add" : "Save model", "primary", async () => {
    const model = { id: id.value.trim(), endpoint: (server.value || address.value).trim(), context_size: context.value ? Number(context.value) : null };
    if (vision.value) model.vision = vision.value === "true";
    const body = { action: index < 0 ? "add" : "edit", model };
    if (index >= 0) body.index = index;
    save.disabled = true;
    const r = await settingsPost("user-models", body);
    if (!r.ok) { save.disabled = false; error.textContent = r.body.error || "Could not save the model."; return; }
    prefs.editing = null;
    await loadSettings();
    renderSettings();
  });
  const cancel = smallButton("Cancel", "", () => { prefs.editing = null; renderSettings(); });
  const row = el("div", "buttons");
  row.append(cancel, save);
  form.appendChild(row);
  setTimeout(() => id.focus());
  return form;
}

function serversTab(d) {
  const list = el("div", "pref-list");
  if (!d.backends.length) list.appendChild(el("div", "pref-help", "No server yet. Add one to get models."));
  d.backends.forEach((b, i) => {
    const row = el("div", "pref-item");
    const name = el("div", "grow");
    name.append(el("div", "", (b.id || b.type || "server") + (b.type && b.id ? " · " + b.type : "")), el("div", "pref-help", (b.endpoint || "") + " · key: " + b.key));
    row.appendChild(name);
    if (["gemini", "claude", "openai"].includes(b.id) && !b.key_command) row.appendChild(smallButton("Change key", "", () => runFromSettings("setup", b.id), "Type a new API key"));
    const removeBtn = smallButton("Remove", "danger", async () => {
      if (!confirm("Remove the server " + (b.id || b.endpoint) + "? Its models go away after a restart.")) return;
      removeBtn.disabled = true;
      const r = await settingsPost("backends", { index: i });
      if (!r.ok) { removeBtn.disabled = false; showSettingsError(r.body.error || "Could not remove the server."); return; }
      delete prefs.errors[""];
      await loadSettings(); renderSettings();
    });
    row.appendChild(removeBtn);
    list.appendChild(row);
  });
  const add = smallButton("Add a server", "primary", () => {
    if (Object.keys(prefs.changed).length && !confirm("Leave settings without saving your changes?")) return;
    prefs.changed = {};
    $("settingsDialog").close();
    const setup = (cmds.list || []).find(c => c.command === "setup");
    if (setup) openCommand(setup); else run("setup");
  }, "A model server on this computer or the network, or a cloud API");
  return [section("Model servers (backends)", list, add),
    el("div", "pref-help", "API keys never show here. A key from a command (key_command) can only be changed in settings.json.")];
}

function mcpTab(d) {
  const m = d.mcp || { servers: [], tool_count: 0, many_tools: 20 };
  const list = el("div", "pref-list");
  if (!m.servers.length) list.appendChild(el("div", "pref-help", "No MCP server yet. Add one to give the model the tools of an app (Unity, Figma, Blender…) or a program."));
  m.servers.forEach(s => {
    if (prefs.editing && prefs.editing.mcp === s.name) { list.appendChild(mcpForm(s)); return; }
    const row = el("div", "pref-item");
    const dot = el("span", "mcp-dot " + (s.disabled ? "off" : s.status), "●");
    dot.title = s.disabled ? "off" : s.status;
    const name = el("div", "grow");
    const state = s.disabled ? "off" : s.status === "connected" ? "connected · " + s.tools + (s.tools === s.tool_names.length ? "" : " of " + s.tool_names.length) + " tool(s)" + (s.read_only ? " · read-only" : "")
      : s.status === "connecting" ? "connecting…" : "not connected";
    name.append(el("div", "", s.name + (s.info ? " · " + s.info : "")), el("div", "pref-help", (s.kind === "url" ? s.url : s.command) + " · " + state));
    if (s.error && s.status === "failed") name.appendChild(el("div", "pref-error", s.error));
    const retryBtn = smallButton("Retry", "", async () => {
      retryBtn.disabled = true;
      await mcpPost({ action: "retry", name: s.name });
      await loadSettings();
      renderSettings();
    }, "Connect again");
    const removeBtn = smallButton("Remove", "danger", async () => {
      if (!confirm("Remove the MCP server " + s.name + "? Its tools go away.")) return;
      removeBtn.disabled = true;
      const r = await mcpPost({ action: "remove", name: s.name });
      if (!r.ok) { removeBtn.disabled = false; return; }
      await loadSettings();
      renderSettings();
    });
    row.append(dot, name,
      smallButton("Edit", "", () => { prefs.editing = { mcp: s.name }; renderSettings(); }),
      retryBtn,
      removeBtn);
    list.appendChild(row);
  });
  if (prefs.editing && prefs.editing.mcp === "") list.appendChild(mcpForm(null));
  const add = smallButton("Add an MCP server", "primary", () => { prefs.editing = { mcp: "" }; renderSettings(); }, "An app with a built-in MCP server, or a program solv starts");
  const parts = [section("MCP servers (mcp_servers)", list, prefs.editing ? el("span") : add)];
  if (m.tool_count > m.many_tools) parts.push(el("div", "pref-error", "The servers add " + m.tool_count + " tools. Small models choose badly from many tools: untick the ones you do not need."));
  parts.push(el("div", "pref-help", "Changes apply without a restart: the tools come with your next message. Tokens are saved in .solv/.credentials and never show here. MCP tools are not limited to the workspace."));
  return parts;
}

async function mcpPost(body) {
  const r = await settingsPost("mcp", body);
  if (!r.ok) showSettingsError(r.body.error || "The MCP action failed.");
  else delete prefs.errors[""];
  return r;
}

function mcpForm(s) {
  const editing = !!s;
  s = s || { name: "", kind: "url", url: "", command: "", tool_names: [], enabled_tools: null, read_only: false, disabled: false, token_var: "", token_header: "" };
  const form = el("div", "pref-form");
  const labelled = (text, control, help) => { const l = el("label", "pref-field"); l.append(el("span", "pref-label", text), control); if (help) l.appendChild(el("span", "pref-help", help)); return l; };
  const input = (value, placeholder, type) => { const i = document.createElement("input"); i.type = type || "text"; i.value = value || ""; i.placeholder = placeholder || ""; return i; };
  const check = (box, text, help) => { const l = el("label", "pref-field"); const t = el("span", "pref-label", text); t.prepend(box); l.appendChild(t); if (help) l.appendChild(el("span", "pref-help", help)); return l; };
  const name = input(s.name, "unity");
  const kind = document.createElement("select");
  for (const [v, t] of [["url", "An app on this computer (address)"], ["command", "A program solv starts (command)"]]) { const o = el("option", "", t); o.value = v; kind.appendChild(o); }
  kind.value = s.kind;
  const url = input(s.url, "http://localhost:3845/mcp");
  const command = input(s.command, "npx -y @playwright/mcp@latest");
  const urlField = labelled("Address", url, "In the app's MCP settings or docs.");
  const commandField = labelled("Command", command, "With its arguments. Most servers need Node (npx) or Python (uvx).");
  const tokenVar = input(s.token_var, "empty = no token");
  const tokenValue = input("", s.token_var ? "empty = keep the saved token or the environment variable" : "paste it here", "password");
  tokenValue.autocomplete = "off";
  const tokenHeader = input(s.token_header, "Authorization");
  const headerField = labelled("Token header", tokenHeader, "Empty = Authorization, sent as Bearer <token>.");
  const readOnly = document.createElement("input"); readOnly.type = "checkbox"; readOnly.checked = s.read_only;
  const off = document.createElement("input"); off.type = "checkbox"; off.checked = s.disabled;
  let toolNames = s.tool_names || [];
  let enabled = new Set(s.enabled_tools || toolNames);
  const toolsBox = el("div", "mcp-tools");
  const drawTools = () => {
    toolsBox.replaceChildren();
    if (!toolNames.length) { toolsBox.appendChild(el("div", "pref-help", "Press Test to see the tools.")); return; }
    const all = document.createElement("input"); all.type = "checkbox"; all.checked = toolNames.every(t => enabled.has(t));
    all.onchange = () => { enabled = new Set(all.checked ? toolNames : []); drawTools(); };
    toolsBox.appendChild(check(all, "All " + toolNames.length + " tools"));
    for (const t of toolNames) {
      const box = document.createElement("input"); box.type = "checkbox"; box.checked = enabled.has(t);
      box.onchange = () => { if (box.checked) enabled.add(t); else enabled.delete(t); all.checked = toolNames.every(x => enabled.has(x)); };
      toolsBox.appendChild(check(box, t));
    }
  };
  drawTools();
  const status = el("div", "pref-help");
  const sync = () => {
    const isUrl = kind.value === "url";
    urlField.style.display = isUrl ? "" : "none";
    commandField.style.display = isUrl ? "none" : "";
    headerField.style.display = isUrl && tokenVar.value.trim() ? "" : "none";
  };
  kind.onchange = sync; tokenVar.oninput = sync;
  sync();
  const body = action => {
    const b = { action, original: editing ? s.name : "", name: name.value.trim(), kind: kind.value, url: url.value.trim(), command: command.value.trim(),
      read_only: readOnly.checked, disabled: off.checked, token_var: tokenVar.value.trim(), token_value: tokenValue.value, token_header: tokenHeader.value.trim() };
    if (toolNames.length && !toolNames.every(t => enabled.has(t))) b.enabled_tools = toolNames.filter(t => enabled.has(t));
    else if (!toolNames.length && Array.isArray(s.enabled_tools) && s.enabled_tools.length) b.enabled_tools = s.enabled_tools;
    return b;
  };
  const test = smallButton("Test", "", async () => {
    test.disabled = save.disabled = true;
    status.className = "pref-help"; status.textContent = "Testing…";
    const r = await settingsPost("mcp", body("test"));
    test.disabled = save.disabled = false;
    if (!r.ok) { status.className = "pref-error"; status.textContent = r.body.error || "The test failed."; return; }
    status.className = r.body.ok ? "pref-ok" : "pref-error";
    status.textContent = r.body.message;
    if (r.body.ok) {
      const before = new Set(toolNames);
      const keepAllowlist = !before.size && Array.isArray(s.enabled_tools) && s.enabled_tools.length > 0;
      toolNames = r.body.tools;
      enabled = keepAllowlist
        ? new Set(toolNames.filter(t => enabled.has(t)))
        : new Set(toolNames.filter(t => !before.has(t) || enabled.has(t)));
      drawTools();
    }
  }, "Connect once and list the tools, without saving");
  const save = smallButton(editing ? "Save" : "Add", "primary", async () => {
    if (toolNames.length && !toolNames.some(t => enabled.has(t))) { status.className = "pref-error"; status.textContent = "Tick at least one tool, or turn the server off."; return; }
    test.disabled = save.disabled = true;
    status.className = "pref-help"; status.textContent = "Saving and connecting…";
    const r = await settingsPost("mcp", body("save"));
    if (!r.ok) { test.disabled = save.disabled = false; status.className = "pref-error"; status.textContent = r.body.error || "Could not save."; return; }
    prefs.editing = null;
    await loadSettings();
    renderSettings();
  });
  const cancel = smallButton("Cancel", "", () => { prefs.editing = null; renderSettings(); });
  form.append(
    el("h4", "", editing ? "Edit " + s.name : "Add an MCP server"),
    labelled("Name", name, "Letters, digits, - and _. The model sees it in the tool names."),
    labelled("Kind", kind), urlField, commandField,
    labelled("Token variable", tokenVar, "Only if the server needs a token or API key: the name of an environment variable, like FIGMA_TOKEN."),
    labelled("Token", tokenValue, "Saved in .solv/.credentials under the variable name, not in settings.json. Not needed when the environment variable is set."),
    headerField,
    check(readOnly, "Its tools only read", "Then solv never asks before a call. Leave it off for tools that change files, scenes or designs."),
    check(off, "Turned off", "Keeps the server in settings.json without connecting it."),
    el("div", "pref-label", "Tools the model may use"), toolsBox, status);
  const row = el("div", "buttons");
  row.append(cancel, test, save);
  form.appendChild(row);
  setTimeout(() => name.focus());
  return form;
}

function searchTab(d) {
  const parts = d.fields.filter(f => f.tab === "Web search").map(fieldRow);
  const list = el("div", "pref-list");
  if (!d.search_providers.length) list.appendChild(el("div", "pref-help", "No search server. The model's web_search tool is off until you add one."));
  for (const p of d.search_providers) { const row = el("div", "pref-item"); row.append(el("div", "grow", p.id + " · " + p.endpoint)); list.appendChild(row); }
  parts.push(section("Search servers", list, smallButton("Set up web search", "primary", () => runFromSettings("setup", "search"), "Add or change a 4get or SearXNG server")));
  return parts;
}

function renderSettings() {
  const d = prefs.data;
  const tabs = $("prefTabs");
  tabs.replaceChildren(...prefTabs.map(t => smallButton(t, t === prefs.tab ? "sel" : "", () => { prefs.tab = t; prefs.editing = null; renderSettings(); })));
  let parts;
  if (prefs.tab === "Models") parts = modelsTab(d);
  else if (prefs.tab === "Servers") parts = serversTab(d);
  else if (prefs.tab === "MCP") parts = mcpTab(d);
  else if (prefs.tab === "Web search") parts = searchTab(d);
  else parts = d.fields.filter(f => f.tab === prefs.tab).map(fieldRow);
  if (prefs.tab === "Help & updates") {
    parts.push(section("Only in settings.json", el("div", "pref-help", "Some settings are technical or could lock you out of this page, so they are changed only in the file: " + d.file_only.join(", ") + ". This page listens on " + d.web_bind + ":" + d.web_port + ".")));
  }
  $("prefBody").replaceChildren(...parts);
  renderSettingsFooter();
}

function renderSettingsFooter() {
  const d = prefs.data;
  const count = Object.keys(prefs.changed).length;
  $("prefSave").disabled = !count || !!prefs.saving;
  $("prefSave").textContent = prefs.saving ? "Saving…" : count ? "Save (" + count + ")" : "Save";
  $("prefRestart").disabled = !d.can_restart;
  $("prefRestart").title = d.can_restart ? "Quit and start solv again with the same conversation, so saved settings apply" : "Restart works for a session started with solv --web-only. Quit solv in the terminal and start it again.";
  const errorKeys = Object.keys(prefs.errors);
  let errorText = "";
  if (prefs.errors[""]) errorText = prefs.errors[""];
  else if (errorKeys.length) {
    const otherTabs = [...new Set(errorKeys.map(k => (d.fields.find(f => f.key === k) || {}).tab).filter(t => t && t !== prefs.tab))];
    errorText = otherTabs.length ? "Fix the marked settings (also in " + otherTabs.join(", ") + ")." : "Fix the marked settings.";
  }
  $("prefStatus").textContent = errorText || (d.restart_needed ? "Saved. Restart to apply." : count ? "Not saved yet." : "");
  $("prefStatus").className = errorText ? "pref-error" : d.restart_needed ? "pref-ok" : "pref-help";
}

async function saveSettings() {
  if (prefs.saving) return;
  const sent = { ...prefs.changed };
  prefs.saving = true;
  renderSettingsFooter();
  const r = await settingsPost("settings", { values: sent });
  prefs.saving = false;
  if (!r.ok) { prefs.errors = r.body.errors || { "": r.body.error || "Could not save." }; renderSettings(); return; }
  for (const [k, v] of Object.entries(sent)) if (prefs.changed[k] === v) delete prefs.changed[k];
  prefs.errors = {};
  await loadSettings();
  renderSettings();
}

async function reloadSettingsAfterCommand() {
  if (!prefs.reload) return;
  prefs.reload = false;
  if ($("settingsDialog").open && await loadSettings()) renderSettings();
}

let restarting = 0;

async function restartSolv() {
  if (Object.keys(prefs.changed).length && !confirm("Restart without saving your changes?")) return;
  const r = await settingsPost("restart", {});
  if (!r.ok) { $("prefStatus").textContent = r.body.error || "Could not restart."; $("prefStatus").className = "pref-error"; return; }
  prefs.changed = {};
  $("settingsDialog").close();
  showBanner("Restarting solv… the page reconnects by itself.");
  restarting = setTimeout(() => { restarting = 0; showBanner("solv did not come back. Start it again with: solv --web-only --resume"); }, 60000);
}
