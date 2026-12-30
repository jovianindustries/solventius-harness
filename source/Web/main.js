"use strict";
$("form").onsubmit = ev => { ev.preventDefault(); send(); };
input.addEventListener("input", () => { resize(); complete(); });
input.addEventListener("click", () => { if (menu.items.length && input.selectionStart < menu.start) hideMenu(); });
input.addEventListener("keyup", ev => { if (menu.items.length && ["ArrowLeft", "ArrowRight", "Home", "End"].includes(ev.key) && input.selectionStart < menu.start) hideMenu(); });
input.addEventListener("blur", () => { hideMenu(); hideKeys(); });
input.addEventListener("keydown", ev => {
  if ($("keys").classList.contains("on")) {
    hideKeys();
    if (ev.key === "Escape" || ev.key === "?") { ev.preventDefault(); return; }
  }
  if (ev.key === "?" && input.value === "" && !menu.items.length) { ev.preventDefault(); showKeys(); return; }
  if (menu.items.length) {
    if (ev.key === "ArrowDown" || ev.key === "ArrowUp") { ev.preventDefault(); pick(menu.sel + (ev.key === "ArrowDown" ? 1 : -1)); return; }
    if (ev.key === "Escape") { ev.preventDefault(); hideMenu(); return; }
    const chosen = menu.items[menu.sel].value;
    if (ev.key === "Tab" || (ev.key === "Enter" && !ev.ctrlKey && !ev.metaKey && chosen.toLowerCase() !== typedPart().toLowerCase())) {
      ev.preventDefault(); accept(menu.sel); return;
    }
  }
  if (ev.key === "Enter" && (ev.ctrlKey || ev.metaKey || (!ev.shiftKey && !touch))) { ev.preventDefault(); send(); }
  if (ev.key === "Escape" && busySince) { ev.preventDefault(); escapeStop(); }
});
let escTimer = 0;
function clearEscapeStop() {
  if (escTimer) { clearTimeout(escTimer); escTimer = 0; }
  $("escTip").classList.remove("on");
}
function escapeStop() {
  if (escTimer) { clearEscapeStop(); post("stop"); return; }
  $("escTip").classList.add("on");
  escTimer = setTimeout(() => { escTimer = 0; $("escTip").classList.remove("on"); }, 2500);
}
$("stop").onclick = () => post("stop");
$("agentsBtn").onclick = () => $("agents").classList.contains("on") ? $("agents").classList.remove("on") : openAgents();
$("agentsClose").onclick = () => $("agents").classList.remove("on");
$("agentsGrip").onpointerdown = resizeAgents;
function setWide(on) {
  document.body.classList.toggle("wide", on);
  $("wideBtn").textContent = on ? "⇥⇤" : "⇔";
  $("wideBtn").title = on ? "Compact: narrow, centered column" : "Expand: use the full window width";
  try { localStorage.setItem("wide", on ? "1" : "0"); } catch { }
}
$("wideBtn").onclick = () => setWide(!document.body.classList.contains("wide"));
try { setWide(localStorage.getItem("wide") === "1"); } catch { setWide(false); }
$("menuBtn").onclick =() => $("cmds").classList.contains("on") ? closeMenu() : openMenu();
$("cmdsClose").onclick = closeMenu;
$("prefClose").onclick = closeSettings;
$("prefSave").onclick = saveSettings;
$("prefRestart").onclick = restartSolv;
for (const id of ["settingsDialog", "cmdDialog", "fileDialog", "quitDialog"]) $(id).addEventListener("cancel", ev => ev.preventDefault());
$("cmdCancel").onclick = closeDialog;
$("cmdOk").onclick = () => { if (dialog.ok) dialog.ok(); };
$("fileClose").onclick = closeFile;
$("fileDialog").addEventListener("click", ev => {
  if (fileClick(ev, viewer.path)) return;
  copyClick(ev);
});
$("btw").addEventListener("click", copyClick);
$("quitCancel").onclick = () => $("quitDialog").close();
$("quitYes").onclick = quit;
input.addEventListener("paste", ev => {
  const images = [...(ev.clipboardData ? ev.clipboardData.files : [])].filter(f => imageTypes.includes(f.type));
  if (!images.length) return;
  ev.preventDefault();
  attach(images);
});
$("attach").onclick = () => $("files").click();
$("files").onchange = ev => { attach([...ev.target.files]); ev.target.value = ""; };
let dragDepth = 0;
const dragging = ev => ev.dataTransfer && [...ev.dataTransfer.types].includes("Files");
addEventListener("dragenter", ev => { if (!dragging(ev)) return; ev.preventDefault(); dragDepth++; document.body.classList.add("dropping"); });
addEventListener("dragover", ev => { if (dragging(ev)) ev.preventDefault(); });
addEventListener("dragleave", ev => { if (dragging(ev) && --dragDepth <= 0) { dragDepth = 0; document.body.classList.remove("dropping"); } });
addEventListener("drop", ev => {
  if (!dragging(ev)) return;
  ev.preventDefault();
  dragDepth = 0;
  document.body.classList.remove("dropping");
  attach([...ev.dataTransfer.files]);
});
log.addEventListener("click", ev => {
  if (fileClick(ev)) return;
  const more = ev.target.closest(".more");
  if (more) { more.closest("code").innerHTML = more.dataset.full; return; }
  copyClick(ev);
});
$("model").onchange = async ev => { if (ev.target.value && !(await post("input", { text: "/model " + ev.target.value }))) loadState(); };
$("mode").onchange = async ev => { if (!(await post("input", { text: "/session-mode " + ev.target.value }))) loadState(); };

loadState();
connect();
refreshAgentLogs();
