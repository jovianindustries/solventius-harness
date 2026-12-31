"use strict";
let pinnedBtw = null;

function btwView(question, answer) {
  const d = el("div", "btw");
  d.appendChild(el("div", "q", "btw › " + question));
  const r = el("div", "reply");
  r.innerHTML = markdown(answer);
  d.appendChild(r);
  return d;
}

function closeBtw(keep) {
  if (!pinnedBtw) return;
  if (keep) add(btwView(pinnedBtw.question, pinnedBtw.answer));
  pinnedBtw = null;
  $("btw").classList.remove("on");
  $("btw").replaceChildren();
}

function showBtw(question, answer) {
  closeBtw(true);
  pinnedBtw = { question, answer };
  const box = $("btw");
  const close = el("button", "close", "×");
  close.type = "button";
  close.title = "Close (the answer moves into the conversation view)";
  close.onclick = () => closeBtw(true);
  box.replaceChildren(close, btwView(question, answer));
  box.classList.add("on");
}

function reportTable(b) {
  const wrap = el("div", "rtable");
  if (b.title) wrap.appendChild(el("div", "rtitle", b.title));
  const t = el("table");
  const right = new Set(b.right || []);
  const head = el("tr");
  b.headers.forEach((h, i) => head.appendChild(el("th", right.has(i) ? "num" : "", h)));
  t.appendChild(el("thead")).appendChild(head);
  const body = t.appendChild(el("tbody"));
  for (const row of b.rows) {
    const tr = body.appendChild(el("tr"));
    row.forEach((cell, i) => {
      const td = tr.appendChild(el("td", right.has(i) ? "num" : ""));
      if (i === 0 && b.code) td.appendChild(el("code", "", cell));
      else td.textContent = cell;
    });
  }
  wrap.appendChild(t);
  return wrap;
}

function reportItems(b) {
  const wrap = el("div", "ritems");
  if (b.title) wrap.appendChild(el("div", "rtitle", b.title));
  for (const item of b.items) {
    const d = el("details", "ritem");
    const s = el("summary");
    s.appendChild(el("code", "", item.name));
    if (item.badge) s.appendChild(el("span", "badge", item.badge));
    s.appendChild(el("span", "first", item.text));
    d.append(s, el("div", "full", item.text));
    wrap.appendChild(d);
  }
  return wrap;
}

function reportView(blocks) {
  const r = el("div", "report");
  for (const b of blocks) {
    if (b.kind === "table") r.appendChild(reportTable(b));
    else if (b.kind === "items") r.appendChild(reportItems(b));
    else r.appendChild(el("div", "rnote", b.text));
  }
  return r;
}

let liveReply = null;

function splitLivePrefix(text) {
  const lines = text.replace(/\r\n/g, "\n").split("\n");
  let fence = null, safeLine = -1;
  for (let i = 0; i < lines.length; i++) {
    const trimmed = lines[i].trim();
    if (!fence) {
      const m = trimmed.match(/^(`{3,}|~{3,})/);
      if (m) { fence = { ch: m[1][0], len: m[1].length }; continue; }
      if (trimmed === "" && i + 1 < lines.length && !/^\s{2,}\S/.test(lines[i + 1])) safeLine = i;
    } else if (trimmed.length >= fence.len && [...trimmed].every(c => c === fence.ch)) {
      fence = null;
    }
  }
  if (safeLine < 0) return ["", text];
  return [lines.slice(0, safeLine).join("\n"), lines.slice(safeLine + 1).join("\n")];
}

function showLiveReply(text) {
  const value = text || "";
  const stick = nearBottom();
  if (!liveReply || !liveReply.isConnected) {
    liveReply = el("div", "reply live");
    liveReply._text = null;
    liveReply._frozen = "";
    liveReply._frozenBox = el("div");
    liveReply._tailBox = el("div");
    liveReply.append(liveReply._frozenBox, liveReply._tailBox);
    add(liveReply);
  }
  if (value === liveReply._text) return;
  liveReply._text = value;
  const [prefix, tail] = splitLivePrefix(value);
  if (prefix && prefix.startsWith(liveReply._frozen)) {
    const added = prefix.slice(liveReply._frozen.length).replace(/^\n+/, "");
    if (added) {
      const chunk = el("div");
      chunk.innerHTML = markdown(added);
      liveReply._frozenBox.appendChild(chunk);
    }
    liveReply._frozen = prefix;
    liveReply._tailBox.innerHTML = tail ? markdown(tail) : "";
  } else {
    liveReply._frozen = "";
    liveReply._frozenBox.replaceChildren();
    liveReply._tailBox.innerHTML = markdown(value);
  }
  if (stick) log.scrollTop = log.scrollHeight;
}

function dropLiveReply() {
  if (liveReply) { liveReply.remove(); liveReply = null; }
}

function stopLiveReply(text) {
  if (!liveReply && !text) return;
  showLiveReply(text);
  liveReply.classList.remove("live");
  liveReply.appendChild(el("div", "sys", "(stopped)"));
  liveReply = null;
}

const endsLiveReply = new Set(["reply", "tool_call", "error", "stats", "context_cleared", "user", "idle", "ended"]);

function resetChatState() {
  closeBtw(false);
  dropLiveReply();
  log.replaceChildren();
  pendingTools.length = 0;
  confirms.clear();
  secrets.clear();
  choices.clear();
  if (typeof clearSentImages === "function") clearSentImages();
  $("ctx").textContent = "";
  $("ctx").className = "";
  $("cache").textContent = "";
  $("cache").className = "";
  $("lastStats").textContent = "";
  questionMark();
}

function render(e) {
  if (endsLiveReply.has(e.type)) dropLiveReply();
  switch (e.type) {
    case "welcome": {
      const w = el("div", "welcome");
      if (e.logo) w.appendChild(el("pre", "", e.logo));
      w.appendChild(el("span", "", "Solventius Harness " + e.version + " · model " + (e.model || "none, pick one") + " · mode " + e.mode + " · " + (e.workspace || "")));
      add(w);
      break;
    }
    case "user": closeBtw(true); add(userMessage(e.text)); break;
    case "btw": showBtw(e.question, e.answer); break;
    case "reply": { const r = el("div", "reply"); r.innerHTML = markdown(e.text); add(r); break; }
    case "reasoning": {
      const d = el("details");
      d.open = !!e.expanded;
      d.appendChild(el("summary", "", "✻ thought · " + e.text.length + " chars"));
      d.appendChild(el("pre", "", e.text));
      add(d);
      break;
    }
    case "tool_call": {
      const d = el("details", "tool running");
      const s = el("summary");
      s.append(el("span", "dot", "●"), el("span", "line", e.line || e.name));
      d.appendChild(s);
      const res = el("span", "res", "running…");
      s.appendChild(res);
      let args = null;
      try { args = JSON.parse(e.arguments); } catch { }
      if (e.diff && args && typeof args.path === "string") { d.appendChild(node(editView(args.path, e.language, e.diff))); d.open = true; }
      else if (e.name === "create_file" && args && typeof args.path === "string" && typeof args.content === "string") { d.appendChild(node(createView(args.path, e.language, args.content))); d.open = true; }
      else if (e.name === "run_shell" && args && typeof args.command === "string") d.appendChild(node(codeBox("shell", highlight(args.command, "sh").join("\n"))));
      else d.appendChild(node(codeBox("arguments", highlight(pretty(e.arguments), args ? "json" : null).join("\n"))));
      d._name = e.name; d._res = res;
      pendingTools.push(d);
      add(d);
      break;
    }
    case "tool_result": {
      const stick = nearBottom();
      const i = pendingTools.findIndex(d => d._name === e.name);
      const d = i >= 0 ? pendingTools.splice(i, 1)[0] : add(el("details", "tool"));
      if (!d._res) { const s = el("summary"); s.append(el("span", "dot", "●"), el("span", "line", e.name)); d.appendChild(s); d._res = el("span", "res"); s.appendChild(d._res); }
      d._res.textContent = "└ " + e.summary;
      const failed = /^(error|blocked|cancelled):/.test(e.summary);
      d.classList.remove("running");
      d.classList.add(failed ? "failed" : "done");
      if (failed) d._res.classList.add("err");
      d.appendChild(el("pre", "", e.result));
      if (e.expanded) d.open = true;
      if (stick) log.scrollTop = log.scrollHeight;
      break;
    }
    case "ended": showEnded(); break;
    case "context_cleared": resetChatState(); refreshAgentLogs(); break;
    case "info": add(el("div", "sys", e.text)); break;
    case "image": add(imageView(e.path)); break;
    case "report": add(reportView(e.blocks || [])); break;
    case "warning": add(el("div", "sys warning", "Warning: " + e.text)); break;
    case "error": add(el("div", "sys error", "Error: " + e.text)); break;
    case "stats": add(el("div", "stats", e.text)); $("lastStats").textContent = e.text; break;
    case "busy": setBusy(e.label); break;
    case "agents": showAgents(e.agents); break;
    case "choice": {
      const atBottom = nearBottom();
      const box = add(choiceBox(e));
      box.classList.add("fresh");
      if (!atBottom) box.scrollIntoView({ block: "nearest", behavior: "smooth" });
      questionMark();
      break;
    }
    case "choice_done": {
      const box = choices.get(e.id);
      if (box) { box._options.replaceChildren(el("div", "answer yes", "└ " + e.answer)); box._tip.remove(); box.classList.remove("waiting", "fresh"); choices.delete(e.id); questionMark(); }
      break;
    }
    case "idle":
      setBusy(null);
      for (const d of pendingTools) {
        d.classList.remove("running");
        if (!d.classList.contains("failed")) d.classList.add("done");
        if (d._res && d._res.textContent === "running…") d._res.textContent = "";
      }
      pendingTools.length = 0;
      loadState();
      reloadSettingsAfterCommand();
      break;
    case "context": {
      const c = $("ctx");
      c.textContent = e.text;
      c.className = e.percent >= 90 ? "full" : e.percent >= 70 ? "warn" : "";
      const cache = $("cache");
      if (e.cachePercent != null) {
        cache.textContent = "cache " + e.cachePercent + "%";
        cache.className = e.cachePercent < 50 ? "warn" : "";
      } else {
        cache.textContent = "";
        cache.className = "";
      }
      break;
    }
    case "confirm": {
      const box = el("div", "confirm" + (e.risk === "destructive" ? " destructive" : ""));
      box.appendChild(el("div", "kind", "confirm · " + e.risk));
      box.appendChild(el("pre", "", e.description));
      const buttons = el("div", "buttons");
      const yes = el("button", "primary", "Allow"), always = el("button", "", "Always this session"), no = el("button", "danger", "Deny");
      yes.type = always.type = no.type = "button";
      yes.onclick = () => answer(e.id, true);
      always.onclick = () => answer(e.id, true, true);
      no.onclick = () => answer(e.id, false);
      buttons.append(yes, always, no);
      box.appendChild(buttons);
      box._buttons = buttons;
      confirms.set(e.id, box);
      add(box);
      break;
    }
    case "confirm_done": {
      const box = confirms.get(e.id);
      if (box) {
        box._buttons.replaceWith(el("div", "answer " + (e.allowed ? "yes" : "no"), e.always ? "allowed for this session" : e.allowed ? "allowed" : "denied"));
        confirms.delete(e.id);
      }
      break;
    }
    case "secret": {
      const box = el("div", "confirm secret");
      box.appendChild(el("div", "kind", "secret · not shown, not saved in the page"));
      box.appendChild(el("pre", "", e.question));
      const row = el("div", "buttons");
      const field = document.createElement("input");
      field.type = "password";
      field.autocomplete = "off";
      field.spellcheck = false;
      const send = el("button", "primary", "Send"), skip = el("button", "", "Skip");
      send.type = skip.type = "button";
      const submit = async text => {
        field.value = "";
        field.disabled = send.disabled = skip.disabled = true;
        if (!(await post("secret", { id: e.id, text }))) {
          field.disabled = send.disabled = skip.disabled = false;
          field.focus();
        }
      };
      send.onclick = () => submit(field.value);
      skip.onclick = () => submit("");
      field.onkeydown = k => { if (k.key === "Enter") { k.preventDefault(); submit(field.value); } };
      row.append(field, send, skip);
      box.appendChild(row);
      box._row = row;
      secrets.set(e.id, box);
      add(box);
      field.focus();
      break;
    }
    case "secret_done": {
      const box = secrets.get(e.id);
      if (box) {
        box._row.replaceWith(el("div", "answer " + (e.entered ? "yes" : "no"), e.entered ? "entered" : "skipped"));
        secrets.delete(e.id);
      }
      break;
    }
  }
}

const choices = new Map();

function choiceBox(e) {
  const box = el("div", "confirm choice waiting");
  box.appendChild(el("div", "kind", "❓ Question for you"));
  box.appendChild(el("div", "q", e.question));
  const options = el("div", "options");
  const setDisabled = on => options.querySelectorAll("button, input").forEach(x => { x.disabled = on; });
  const reply = async text => {
    setDisabled(true);
    if (!(await post("input", { text }))) setDisabled(false);
  };
  if (e.multi) {
    const boxes = e.options.map((o, i) => {
      const label = el("label");
      const check = document.createElement("input");
      check.type = "checkbox"; check.value = String(i + 1);
      label.append(check, el("span", "n", String(i + 1)), optionText(o));
      options.appendChild(label);
      return check;
    });
    const row = el("div", "buttons");
    const send = el("button", "primary", "Send"), skip = el("button", "", "Skip");
    send.type = skip.type = "button";
    send.onclick = () => { const picked = boxes.filter(b => b.checked).map(b => b.value); if (picked.length) reply(picked.join(",")); };
    skip.onclick = () => reply(e.skip);
    row.append(send, skip);
    options.appendChild(row);
  } else {
    e.options.forEach((o, i) => {
      const b = el("button");
      b.type = "button";
      b.append(el("span", "n", String(i + 1)), optionText(o));
      b.onclick = () => reply(String(i + 1));
      options.appendChild(b);
    });
    const skip = el("button", "skip", "Skip");
    skip.type = "button";
    skip.onclick = () => reply(e.skip);
    options.appendChild(skip);
  }
  box.appendChild(options);
  const tip = el("div", "tip", "Or type your own answer in the box below.");
  box.appendChild(tip);
  box._options = options; box._tip = tip;
  choices.set(e.id, box);
  return box;
}

function optionText(o) {
  const t = el("span", "t", o.label);
  if (o.description) t.appendChild(el("span", "d", o.description));
  return t;
}

function questionMark() {
  const title = document.title.replace(/^❓ /, "");
  document.title = (choices.size ? "❓ " : "") + title;
}

function imageView(path) {
  const box = el("div", "gen-image");
  const src = "api/image?path=" + encodeURIComponent(path);
  const link = el("a");
  link.href = src; link.target = "_blank"; link.rel = "noopener";
  const img = el("img");
  img.src = src; img.alt = path; img.loading = "lazy";
  link.appendChild(img);
  box.append(link, el("div", "sys", path));
  return box;
}
