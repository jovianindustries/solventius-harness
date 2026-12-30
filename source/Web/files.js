"use strict";

const viewer = { path: "", seq: 0 };

function isRelative(path) { return !/^([A-Za-z]:[\\/]|[\\/~]|file:)/i.test(path); }

function folderOf(path) { const i = Math.max(path.lastIndexOf("/"), path.lastIndexOf("\\")); return i >= 0 ? path.slice(0, i + 1) : ""; }

async function openFile(path) {
  const d = $("fileDialog");
  const body = $("fileBody");
  const seq = ++viewer.seq;
  $("fileName").textContent = path;
  $("filePath").textContent = "";
  body.className = "";
  body.replaceChildren(el("p", "file-note", "Loading…"));
  if (!d.open) d.showModal();
  let j;
  try {
    const r = await fetch("api/file?path=" + encodeURIComponent(path), { credentials: "same-origin" });
    if (r.status === 401) j = { error: "Not signed in. Open the address with the token (type /web in the terminal)." };
    else j = await r.json().catch(() => ({ error: "Could not read the server answer." }));
  } catch { j = { error: "solv did not answer. Is it still running?" }; }
  if (seq !== viewer.seq || !d.open) return;
  if (j.error) { body.replaceChildren(el("p", "pref-error", j.error)); return; }
  viewer.path = j.path;
  $("fileName").textContent = j.name;
  $("filePath").textContent = j.path + (j.truncated ? " · only the first 512 KB" : "");
  if (j.language === "md" || j.language === "markdown") {
    body.className = "reply";
    body.innerHTML = markdown(j.text);
  } else {
    body.innerHTML = code(j.language || "text", j.text);
  }
  body.scrollTop = 0;
}

function closeFile() { viewer.seq++; $("fileDialog").close(); }

function fileClick(ev, base) {
  const link = ev.target.closest("a.file");
  if (!link) return false;
  ev.preventDefault();
  const path = link.dataset.path;
  openFile(base && isRelative(path) ? folderOf(base) + path : path);
  return true;
}
