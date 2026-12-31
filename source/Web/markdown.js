"use strict";
function escapeHtml(s) {
  return s.replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
}

function link(href, text) { return '<a href="' + href + '" target="_blank" rel="noopener noreferrer">' + text + "</a>"; }

function fileLink(path, html) { return '<a class="file" href="#" data-path="' + path + '" title="Show ' + path + '">' + html + "</a>"; }

const fileTypes = "md|markdown|txt|log|json|jsonc|yml|yaml|toml|ini|xml|csv|cs|csproj|sln|props|js|ts|tsx|jsx|py|go|rs|java|kt|c|h|cpp|hpp|html|css|ps1|sh|bat|sql|docx|xlsx|pdf|odt";

function looksLikePath(s) {
  if (/\s{2}|[|*?]|&lt;|&gt;|&quot;/.test(s) || /^[a-z][a-z0-9+.-]*:\/\//i.test(s) && !/^file:/i.test(s)) return false;
  if (!/\.[A-Za-z0-9]{1,10}$/.test(s)) return false;
  return /[\\/]/.test(s) || new RegExp("\\.(" + fileTypes + ")$", "i").test(s);
}

function formatEmphasis(s) {
  return s.replace(/\*\*\*([^*\n]+)\*\*\*/g, "<strong><em>$1</em></strong>")
          .replace(/\*\*([^*\n]+)\*\*/g, "<strong>$1</strong>")
          .replace(/(^|[^\w])__([^_\n]+)__(?!\w)/g, "$1<strong>$2</strong>")
          .replace(/(^|[^*\w])\*([^*\n]+)\*(?!\w)/g, "$1<em>$2</em>")
          .replace(/~~([^~\n]+)~~/g, "<del>$1</del>");
}

function splitBareUrl(raw) {
  let url = raw, tail = "";
  while (true) {
    const ent = url.match(/(?:&gt;|&lt;|&quot;|&#39;)$/);
    if (ent) { tail = ent[0] + tail; url = url.slice(0, -ent[0].length); continue; }
    const punct = url.match(/[.,;:!?)\]'"]$/);
    if (punct) { tail = punct[0] + tail; url = url.slice(0, -1); continue; }
    break;
  }
  return [url, tail];
}

function inline(s) {
  const keep = [];
  const plain = [];
  const stash = (html, plainHtml) => { keep.push(html); plain.push(plainHtml === undefined ? html : plainHtml); return "\u0000" + (keep.length - 1) + "\u0000"; };
  const stripNestedLinks = t => t.replace(/\u0000(\d+)\u0000/g, (_, i) => plain[+i]);
  s = s.replace(/`([^`\n]+)`/g, (_, c) => {
    const codeHtml = "<code>" + c + "</code>";
    return stash(looksLikePath(c) ? fileLink(c, codeHtml) : codeHtml, codeHtml);
  })
       .replace(/\[([^\]\n]+)\]\((https?:\/\/[^)\s\u0000]+)\)/g, (_, t, u) => stash(link(u, formatEmphasis(stripNestedLinks(t)))))
       .replace(/\[([^\]\n]+)\]\((file:[^)\s\u0000]+|[^)\s:\u0000]+\.[A-Za-z0-9]{1,10}(?:#[^)\s\u0000]*)?)\)/g, (_, t, u) => stash(fileLink(u, formatEmphasis(stripNestedLinks(t)))))
       .replace(/\bhttps?:\/\/[^\s<\u0000]+/g, raw => {
         const [u, tail] = splitBareUrl(raw);
         return u.length > 8 ? stash(link(u, u)) + tail : raw;
       })
       .replace(/\bfile:\/\/[^\s<\u0000]+/g, raw => {
         const [u, tail] = splitBareUrl(raw);
         return u.length > 7 ? stash(fileLink(u, u)) + tail : raw;
       });
  s = formatEmphasis(s);
  for (let pass = 0; pass < 4 && s.includes("\u0000"); pass++) s = s.replace(/\u0000(\d+)\u0000/g, (_, i) => keep[+i]);
  return s;
}

const listLine = /^(\s*)([-*+•]|\d+[.)])\s+(.*)$/;
const tableSep = /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/;

function cells(line) {
  let t = line.trim();
  if (t.startsWith("|")) t = t.slice(1);
  if (t.endsWith("|")) t = t.slice(0, -1);
  return t.split("|").map(c => c.trim());
}

function table(head, sep, rows) {
  const align = cells(sep).map(c => c.startsWith(":") && c.endsWith(":") ? "center" : c.endsWith(":") ? "right" : "");
  const row = (tag, values) => "<tr>" + head.map((_, i) => "<" + tag + (align[i] ? ' style="text-align:' + align[i] + '"' : "") + ">" + inline(values[i] || "") + "</" + tag + ">").join("") + "</tr>";
  return '<div class="table"><table><thead>' + row("th", head) + "</thead><tbody>" + rows.map(r => row("td", cells(r))).join("") + "</tbody></table></div>";
}

function list(items) {
  let html = "";
  const stack = [];
  const open = it => { const tag = it.ordered ? "ol" : "ul"; stack.push({ indent: it.indent, tag }); return "<" + tag + (it.ordered && it.num !== 1 ? ' start="' + it.num + '"' : "") + ">"; };
  const close = () => "</li></" + stack.pop().tag + ">";
  for (const it of items) {
    while (stack.length && it.indent < stack[stack.length - 1].indent) html += close();
    const top = stack[stack.length - 1];
    if (!top || it.indent >= top.indent + 2) html += open(it);
    else if (top.tag !== (it.ordered ? "ol" : "ul")) html += close() + open(it);
    else html += "</li>";
    const task = it.text.match(/^\[([ xX])\]\s+(.*)$/);
    html += task
      ? '<li class="task"><input type="checkbox" disabled' + (task[1] === " " ? "" : " checked") + "> " + inline(task[2])
      : "<li>" + inline(it.text);
  }
  while (stack.length) html += close();
  return html;
}

function unescapeHtml(s) {
  return s.replace(/&lt;|&gt;|&quot;|&#39;|&amp;/g, c => ({ "&lt;": "<", "&gt;": ">", "&quot;": '"', "&#39;": "'", "&amp;": "&" })[c]);
}

const words = s => "\\b(?:" + s.split(" ").join("|") + ")\\b";
const numberRule = String.raw`\b(?:0[xX][0-9a-fA-F_]+|\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?[fFdDmMuUlL]*)\b`;

function lexer(comment, str, keyword, type, flags) {
  const parts = ["(?<c>" + comment + ")", "(?<s>" + str + ")"];
  if (keyword) parts.push("(?<k>" + keyword + ")");
  parts.push("(?<n>" + numberRule + ")");
  if (type) parts.push("(?<t>" + type + ")");
  return new RegExp(parts.join("|"), "gm" + (flags || ""));
}

const lexers = {
  clike: lexer(String.raw`\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$)`,
    String.raw`@"(?:[^"]|"")*"|\$?"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|` + "`(?:\\\\.|[^`\\\\])*`",
    words("abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while yield get set value let function export import from extends implements undefined fn func package type impl mut pub use match loop def nil"),
    String.raw`\b[A-Z][A-Za-z0-9_]*\b`),
  python: lexer(String.raw`#[^\n]*`,
    String.raw`[rRbBfFuU]{0,2}(?:"""[\s\S]*?(?:"""|$)|'''[\s\S]*?(?:'''|$)|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*')`,
    words("and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self print len range"),
    String.raw`\b[A-Z][A-Za-z0-9_]*\b|@\w+`),
  shell: lexer(String.raw`(?<![\w$])#[^\n]*`, String.raw`"(?:\\.|[^"\\])*"|'[^']*'`,
    words("if then else elif fi for while do done case esac in function return export local echo cd exit set sudo"),
    String.raw`\$\{?\w+\}?|(?<=\s|^)--?[\w-]+`),
  powershell: lexer(String.raw`#[^\n]*|<#[\s\S]*?(?:#>|$)`, '"(?:`.|[^"`])*"|\'[^\']*\'',
    words("if else elseif foreach for while do switch function param return try catch finally throw begin process end in"),
    String.raw`\$[\w:]+|\b[A-Z][a-z]+-[A-Z]\w*\b|(?<=\s)-[A-Za-z]\w*`),
  json: lexer(String.raw`\/\/[^\n]*`, String.raw`"(?:\\.|[^"\\\n])*"`, words("true false null"), null),
  yaml: lexer(String.raw`(?<![\w"'])#[^\n]*`, String.raw`"(?:\\.|[^"\\\n])*"|'[^'\n]*'`, words("true false null yes no on off"),
    String.raw`^[ \t]*(?:-[ \t]+)?[\w][\w.-]*(?=\s*[:=])|^\s*\[[^\]\n]+\]`),
  xml: lexer(String.raw`<!--[\s\S]*?(?:-->|$)`, String.raw`"[^"\n]*"|'[^'\n]*'`, null, String.raw`<\/?[\w:.-]+|\/?>`),
  css: lexer(String.raw`\/\*[\s\S]*?(?:\*\/|$)`, String.raw`"[^"\n]*"|'[^'\n]*'`, null, String.raw`[\w-]+(?=\s*:)|#[0-9a-fA-F]{3,8}\b`),
  sql: lexer(String.raw`--[^\n]*|\/\*[\s\S]*?(?:\*\/|$)`, String.raw`'(?:''|[^'])*'`,
    words("SELECT FROM WHERE INSERT INTO VALUES UPDATE SET DELETE CREATE TABLE DROP ALTER JOIN LEFT RIGHT INNER OUTER ON AND OR NOT NULL AS ORDER BY GROUP HAVING LIMIT PRIMARY KEY INDEX DISTINCT UNION CASE WHEN THEN ELSE END IS IN LIKE"),
    null, "i"),
};

const families = {
  clike: "cs csharp c# csx js javascript mjs jsx ts typescript tsx java kt kotlin c h cpp c++ hpp go rs rust swift dart php glsl hlsl shader",
  python: "py python", shell: "sh bash shell zsh console", powershell: "ps1 powershell pwsh", json: "json jsonc",
  yaml: "yml yaml toml ini", xml: "xml csproj html htm svg xaml", css: "css scss", sql: "sql", diff: "diff patch",
};
const aliases = {};
for (const [family, names] of Object.entries(families)) for (const n of names.split(" ")) aliases[n] = family;

function family(lang) {
  if (!lang) return null;
  return aliases[lang.trim().split(/[ {,]/)[0].replace(/^\./, "").toLowerCase()] || null;
}

function looksLikeDiff(text) { return /^(diff --git |--- \S|\+\+\+ \S|@@ )/.test(text.trimStart()) && /^[+-]/m.test(text); }

function diffLine(line) {
  const cls = /^(\+\+\+|---|diff |index )/.test(line) ? "dh" : line.startsWith("@@") ? "dhunk" : line.startsWith("+") ? "dadd" : line.startsWith("-") ? "ddel" : "";
  return '<span class="dl plain ' + cls + '">' + escapeHtml(line) + "</span>";
}

function highlight(text, lang) {
  const fam = family(lang);
  if (fam === "diff") return text.split("\n").map(diffLine);
  const rx = lexers[fam];
  if (!rx) return text.split("\n").map(escapeHtml);
  const lines = [];
  let line = "", pos = 0;
  const emit = (part, cls) => part.split("\n").forEach((p, i) => {
    if (i > 0) { lines.push(line); line = ""; }
    if (p) line += cls ? '<span class="' + cls + '">' + escapeHtml(p) + "</span>" : escapeHtml(p);
  });
  for (const m of text.matchAll(rx)) {
    if (!m[0]) continue;
    if (m.index > pos) emit(text.slice(pos, m.index));
    const g = m.groups;
    emit(m[0], g.c !== undefined ? "hc" : g.s !== undefined ? "hs" : g.k !== undefined ? "hk" : g.n !== undefined ? "hn" : "ht");
    pos = m.index + m[0].length;
  }
  emit(text.slice(pos));
  lines.push(line);
  return lines;
}

function codeBox(label, body, extra) {
  return '<div class="code' + (extra ? " " + extra : "") + '"><div class="code-head"><span>' + label + '</span><button class="copy" type="button">Copy</button></div><pre><code>' + body + "</code></pre></div>";
}

function code(lang, text) {
  const diff = family(lang) === "diff" || (!lang && looksLikeDiff(text));
  return codeBox(escapeHtml(lang || (diff ? "diff" : "text")), highlight(text, diff ? "diff" : lang).join("\n"), diff ? "diff" : "");
}

function editView(path, language, diff) {
  let added = 0, removed = 0;
  const body = diff.split("\n").map(l => {
    const mark = l[0], text = l.slice(1);
    if (mark === "…") return '<span class="dl dgap">' + (text ? "  … " + escapeHtml(text) + " unchanged" : "  ···") + "</span>";
    const cls = mark === "+" ? (added++, "dadd") : mark === "-" ? (removed++, "ddel") : "";
    return '<span class="dl ' + cls + '"><span class="dm">' + (mark === " " ? " " : mark) + " </span>" + highlight(text, language)[0] + "</span>";
  }).join("\n");
  return codeBox(escapeHtml(path) + ' <span class="stat-add">+' + added + '</span> <span class="stat-del">-' + removed + "</span>", body, "diff");
}

function createView(path, language, content) {
  const normalized = content.replace(/\r\n/g, "\n");
  const lines = normalized.split("\n");
  const all = highlight(normalized, language);
  const body = all.length > 60
    ? all.slice(0, 60).join("\n") + '\n<button class="more" type="button" data-full="' + escapeHtml(all.join("\n")) + '">… ' + (all.length - 60) + " more lines</button>"
    : all.join("\n");
  return codeBox(escapeHtml(path) + " · " + lines.length + (lines.length === 1 ? " line" : " lines"), body);
}

function node(html) { const t = document.createElement("template"); t.innerHTML = html; return t.content.firstChild; }

function blocks(lines) {
  const out = [];
  let para = [];
  const flush = () => { if (para.length) { out.push("<p>" + para.map(inline).join("<br>") + "</p>"); para = []; } };
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    let m;
    if (!line.trim()) { flush(); continue; }
    if ((m = line.match(/^\s*(`{3,}|~{3,})\s*([^\s`]*)/))) {
      flush();
      const body = [];
      const fenceCh = m[1][0], fenceLen = m[1].length;
      const isClose = l => { const t = l.trim(); return t.length >= fenceLen && [...t].every(c => c === fenceCh); };
      for (i++; i < lines.length && !isClose(lines[i]); i++) body.push(lines[i]);
      out.push(code(unescapeHtml(m[2]), unescapeHtml(body.join("\n"))));
      continue;
    }
    if ((m = line.match(/^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$/))) { flush(); const n = Math.min(m[1].length, 4); out.push("<h" + n + ">" + inline(m[2]) + "</h" + n + ">"); continue; }
    if (/^\s{0,3}([-*_])(\s*\1){2,}\s*$/.test(line)) { flush(); out.push("<hr>"); continue; }
    if (line.includes("|") && i + 1 < lines.length && lines[i + 1].includes("-") && tableSep.test(lines[i + 1])) {
      flush();
      const head = cells(line), sep = lines[i + 1], rows = [];
      for (i += 2; i < lines.length && lines[i].includes("|") && lines[i].trim(); i++) rows.push(lines[i]);
      i--;
      out.push(table(head, sep, rows));
      continue;
    }
    if (/^\s*&gt;/.test(line)) {
      flush();
      const quote = [];
      for (; i < lines.length && /^\s*&gt;/.test(lines[i]); i++) quote.push(lines[i].replace(/^\s*&gt;\s?/, ""));
      i--;
      out.push("<blockquote>" + blocks(quote) + "</blockquote>");
      continue;
    }
    if (listLine.test(line)) {
      flush();
      const items = [];
      for (; i < lines.length; i++) {
        const l = lines[i];
        if ((m = l.match(listLine))) items.push({ indent: m[1].replace(/\t/g, "    ").length, ordered: /\d/.test(m[2]), num: parseInt(m[2], 10), text: m[3] });
        else if (/^\s{2,}\S/.test(l) && !/^\s*(```|~~~)/.test(l)) items[items.length - 1].text += " " + l.trim();
        else break;
      }
      i--;
      out.push(list(items));
      continue;
    }
    para.push(line);
  }
  flush();
  return out.join("");
}

function markdown(text) {
  return blocks(escapeHtml(text.replace(/\u0000/g, "").replace(/\r\n/g, "\n")).split("\n"));
}

function copyText(text, host) {
  if (navigator.clipboard && isSecureContext) return navigator.clipboard.writeText(text);
  const span = el("span", "copy-buffer", text);
  (host || document.body).appendChild(span);
  const selection = getSelection();
  const range = document.createRange();
  range.selectNodeContents(span);
  selection.removeAllRanges();
  selection.addRange(range);
  let ok = false;
  try { ok = selection.toString() !== "" && document.execCommand("copy"); } catch { ok = false; }
  selection.removeAllRanges();
  span.remove();
  return ok ? Promise.resolve() : Promise.reject(new Error("copy failed"));
}

function copyClick(ev) {
  const button = ev.target.closest(".copy");
  if (!button) return false;
  const block = button.closest(".code");
  const hidden = block.querySelector(".more");
  if (hidden) hidden.closest("code").innerHTML = hidden.dataset.full;
  const pre = block.querySelector("pre");
  copyText(pre.textContent, button.closest("dialog")).then(() => {
    button.textContent = "Copied";
    setTimeout(() => { button.textContent = "Copy"; }, 1500);
  }, () => {
    getSelection().selectAllChildren(pre);
    button.textContent = "Press Ctrl+C";
    setTimeout(() => { button.textContent = "Copy"; }, 3000);
  });
  return true;
}
