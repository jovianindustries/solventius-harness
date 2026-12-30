"use strict";
const previewLines = 12;
const attachments = [];
const sentImages = new Map();
let previewing = null;
let uploadingImages = 0;

function clearSentImages() {
  const activeUrls = new Set(attachments.filter(a => a.image && a.url).map(a => a.url));
  for (const img of sentImages.values()) {
    if (img.url && !activeUrls.has(img.url)) URL.revokeObjectURL(img.url);
  }
  sentImages.clear();
}

function fileBlock(file) {
  let fence = "```";
  while (file.text.includes(fence)) fence += "`";
  return file.name + ":\n" + fence + (extension(file.name) || "text") + "\n" + file.text + "\n" + fence;
}

function renderChips() {
  const box = $("chips");
  if (!attachments.includes(previewing)) previewing = null;
  box.replaceChildren(...attachments.map((file, i) => {
    const chip = el("span", "chip" + (file === previewing ? " on" : ""));
    const name = el("button", "name", file.image ? "🖼 " + file.name : "📄 " + file.name + " · " + file.lines + (file.lines === 1 ? " line" : " lines"));
    name.type = "button";
    if (file.image) {
      const thumb = document.createElement("img");
      thumb.src = file.url;
      thumb.className = "thumb";
      thumb.alt = file.name;
      name.prepend(thumb);
      name.title = "Image, sent with the message";
    } else {
      name.title = "Show the first lines";
      name.onclick = () => { previewing = previewing === file ? null : file; renderChips(); };
    }
    const remove = el("button", "remove", "✕");
    remove.type = "button";
    remove.title = "Remove";
    remove.onclick = () => {
      attachments.splice(i, 1);
      if (file.image && file.url && !sentImages.has(file.path)) URL.revokeObjectURL(file.url);
      renderChips();
    };
    chip.append(name, remove);
    return chip;
  }));
  if (previewing) box.appendChild(node(collapsedCode(previewing.text, extension(previewing.name), previewing.name, false)));
  box.classList.toggle("on", attachments.length > 0);
}

function collapsedCode(text, lang, label, expandable) {
  const lines = highlight(text, lang);
  const hidden = lines.length - previewLines;
  if (hidden <= 0) return codeBox(escapeHtml(label || lang || "text"), lines.join("\n"));
  const more = expandable
    ? '<button class="more" type="button" data-full="' + escapeHtml(lines.join("\n")) + '">… ' + hidden + " more lines</button>"
    : '<span class="hc">… ' + hidden + " more lines</span>";
  return codeBox(escapeHtml(label || lang || "text"), lines.slice(0, previewLines).join("\n") + "\n" + more);
}

function userMessage(text) {
  const box = el("div", "user");
  const lines = text.split("\n");
  let plain = [];
  const flush = () => { if (plain.length) { box.appendChild(el("span", "", plain.join("\n") + "\n")); plain = []; } };
  for (let i = 0; i < lines.length; i++) {
    const sent = sentImages.get(lines[i].replace(/^"|"$/g, ""));
    if (sent) {
      while (plain.length && !plain[plain.length - 1]) plain.pop();
      flush();
      const thumb = document.createElement("img");
      thumb.src = sent.url;
      thumb.className = "sent";
      thumb.alt = sent.name;
      thumb.title = sent.name;
      box.appendChild(thumb);
      continue;
    }
    const m = lines[i].match(/^(`{3,}|~{3,})\s*([^\s`]*)\s*$/);
    if (!m) { plain.push(lines[i]); continue; }
    const body = [];
    let j = i + 1;
    for (; j < lines.length && !(lines[j].trim().startsWith(m[1]) && lines[j].trim().replace(/[`~]/g, "") === ""); j++) body.push(lines[j]);
    if (j >= lines.length) { plain.push(lines[i]); continue; }
    flush();
    box.appendChild(node(collapsedCode(body.join("\n"), m[2], m[2], true)));
    i = j;
  }
  flush();
  if (box.lastChild && box.lastChild.nodeName === "SPAN") box.lastChild.textContent = box.lastChild.textContent.replace(/\n$/, "");
  return box;
}

const maxFileBytes = 256 * 1024;
const maxImageBytes = 5 * 1024 * 1024;
const maxImages = 5;
const imageTypes = ["image/png", "image/jpeg", "image/webp", "image/gif"];

async function uploadImage(file) {
  try {
    const r = await fetch("api/image", { method: "POST", headers: { "Content-Type": file.type }, body: file, credentials: "same-origin" });
    if (r.status === 401) showBanner("Not signed in. Open the address with the token (type /web in the terminal).");
    if (!r.ok) return null;
    return (await r.json()).path || null;
  } catch {
    showBanner("The harness does not answer.");
    return null;
  }
}

function extension(name) { const i = name.lastIndexOf("."); return i > 0 ? name.slice(i + 1).toLowerCase() : ""; }

function binaryType(file) { return /^(image|audio|video|font)\//.test(file.type) || /zip|pdf|msword|officedocument|x-msdownload|x-7z|x-rar|gzip|x-tar/.test(file.type); }

const utf8Strict = new TextDecoder("utf-8", { fatal: true });

async function readTextFile(file) {
  const bytes = new Uint8Array(await file.arrayBuffer());
  for (let i = 0; i < bytes.length; i++) if (bytes[i] === 0) return null;
  try {
    return utf8Strict.decode(bytes).replace(/^\uFEFF/, "").replace(/\r\n/g, "\n").replace(/\n$/, "");
  } catch {
    return null;
  }
}

async function attach(files) {
  const skipped = [];
  const overflow = [];
  for (const file of files) {
    if (imageTypes.includes(file.type)) {
      if (attachments.filter(a => a.image).length + uploadingImages >= maxImages) { overflow.push(file.name || "image"); continue; }
      if (file.size > maxImageBytes) { skipped.push(file.name + " (larger than 5 MB)"); continue; }
      uploadingImages++;
      let path = null;
      try {
        path = await uploadImage(file);
      } finally {
        uploadingImages--;
      }
      if (path) attachments.push({ name: file.name || "image", image: true, path, url: URL.createObjectURL(file) });
      else skipped.push(file.name + " (upload failed)");
      continue;
    }
    if (binaryType(file)) { skipped.push(file.name + " (not a text file)"); continue; }
    if (file.size > maxFileBytes) { skipped.push(file.name + " (larger than 256 KB)"); continue; }
    let text;
    try {
      text = await readTextFile(file);
    } catch {
      skipped.push(file.name + " (could not be read)");
      continue;
    }
    if (text === null) { skipped.push(file.name + " (not a text file)"); continue; }
    attachments.push({ name: file.name, text, lines: text.split("\n").length });
  }
  if (overflow.length) add(el("div", "sys error", "Only " + maxImages + " images can be attached to one message. Not added: " + overflow.join(", ")));
  if (skipped.length) add(el("div", "sys warning", "Not added: " + skipped.join(", ")));
  renderChips();
  input.focus();
}

function resize() { input.style.height = "auto"; input.style.height = Math.min(input.scrollHeight, innerHeight * 0.4) + "px"; }

async function complete() {
  const text = input.value.slice(0, input.selectionStart);
  const n = ++completeSeq;
  if (!text.startsWith("/") || text.includes("\n")) { hideMenu(); return; }
  try {
    const r = await fetch("api/complete?text=" + encodeURIComponent(text), { credentials: "same-origin" });
    const c = r.ok ? await r.json() : { start: 0, items: [] };
    if (n === completeSeq) showMenu(c);
  } catch {
    hideMenu();
  }
}

function showMenu(c) {
  menu = { items: c.items, start: c.start, sel: 0 };
  if (!menu.items.length) { hideMenu(); return; }
  const box = $("menu");
  box.replaceChildren(...menu.items.map((item, i) => {
    const row = el("div", "item");
    row.append(el("span", "value", item.value), el("span", "hint", item.hint));
    row.onmousedown = ev => { ev.preventDefault(); accept(i); };
    return row;
  }));
  box.classList.add("on");
  pick(0);
}

function hideMenu() { menu.items = []; $("menu").classList.remove("on"); }

function pick(i) {
  menu.sel = (i + menu.items.length) % menu.items.length;
  [...$("menu").children].forEach((row, j) => row.classList.toggle("sel", j === menu.sel));
  $("menu").children[menu.sel].scrollIntoView({ block: "nearest" });
}

function typedPart() { return input.selectionStart < menu.start ? "" : input.value.slice(menu.start, input.selectionStart); }

function accept(i) {
  if (input.selectionStart < menu.start) { hideMenu(); return; }
  const value = menu.items[i].value;
  const after = input.value.slice(input.selectionEnd);
  input.value = input.value.slice(0, menu.start) + value + after;
  const caret = menu.start + value.length;
  input.setSelectionRange(caret, caret);
  hideMenu();
  resize();
  complete();
}

const webKeys = [
  [touch ? "Ctrl+Enter, ⌘+Enter" : "Enter", "send the message"],
  [touch ? "Enter" : "Shift+Enter", "new line"],
  ["Esc", "close this list · twice: stop the answer"],
  ["Tab", "complete a command or its value"],
  ["↑ / ↓", "move in the command menu"],
  ["📎, drop, paste", "attach text, code or image files"],
  ["×", "close the /btw answer (it moves into the conversation)"],
  ["?", "this list (on an empty input)"]
];

function hideKeys() { $("keys").classList.remove("on"); }

function showKeys() {
  const box = $("keys");
  box.replaceChildren(...webKeys.flatMap(([k, d]) => [el("span", "k", k), el("span", "d", d)]));
  box.classList.add("on");
}
