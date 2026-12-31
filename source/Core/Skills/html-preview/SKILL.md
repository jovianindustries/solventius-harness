---
name: html-preview
description: Use when the user asks for a temporary HTML preview page in the browser, or asks for documentation, guides, or tables to copy-paste into wikis or rich-text editors that do not support Markdown (such as Confluence, SharePoint, Word, or Google Docs).
---
Create a single self-contained temporary HTML page and open it in the user's default browser.

## 1. Where to write the file

- Put the file in `.solv/temp/` inside the workspace (for example `.solv/temp/preview-<short-slug>.html`) so the repository stays clean.
- Create `.solv/temp/` if it does not exist. Do not commit or leave preview files in the workspace root unless the user asked for a permanent file.

## 2. Page structure for rich-text wiki copy-paste

- Use clean, standard semantic HTML inside `<article id="doc">`: `<h1>`–`<h3>`, `<p>`, `<ul>`/`<ol>`, `<table>` (`<thead>`/`<tbody>`), `<blockquote>`, `<code>`, and `<pre><code>`.
- Avoid custom div-soup or CSS-only tables inside `<article id="doc">`: Confluence, SharePoint, Word, and Google Docs preserve formatting best from plain semantic tags.
- Use simple inline-friendly styles (light background inside `#doc` or clean neutral colors that paste well into light wiki pages, with readable font, spacing, and table borders).
- Keep the page 100% self-contained and offline: never reference external `<script>`, `<link>`, or `<img>` URLs, and HTML-escape any untrusted text or code snippets before inserting them into HTML.
- Keep the toolbar outside `<article id="doc">` so copying `#doc` never copies the buttons.

## 3. One-click copy buttons

Include a small top bar with:
1. **Copy formatted** — copies `<article id="doc">` as rich text (`text/html` + `text/plain`) so headings, bold, lists, code blocks, and tables paste formatted into non-Markdown wikis.
   - Try `navigator.clipboard.write([new ClipboardItem({ 'text/html': new Blob([doc.innerHTML], { type: 'text/html' }), 'text/plain': new Blob([doc.innerText], { type: 'text/plain' }) })])`.
   - Always fall back to selecting `#doc` with `document.createRange()` + `window.getSelection()` + `document.execCommand('copy')` because some browsers block `navigator.clipboard.write` on `file://` pages.
2. **Copy HTML** — copies `doc.innerHTML` as plain text (for editors with an HTML source view).
3. Optional per-`<pre>` **Copy** buttons (must be excluded or stripped whenever copying `#doc` so literal `"Copy"` labels are never pasted into the wiki).

## 4. Open in the default browser

After creating the file, open it with `run_shell`:
- Windows (PowerShell 5.1): `Start-Process (Resolve-Path '.solv/temp/<file>.html')`
- macOS: `open ".solv/temp/<file>.html"`
- Linux: `xdg-open ".solv/temp/<file>.html"`

## 5. Reply to the user

State the file path, confirm it opened in the default browser, and mention that the **Copy formatted** button copies rich text ready to paste into wikis without Markdown.
