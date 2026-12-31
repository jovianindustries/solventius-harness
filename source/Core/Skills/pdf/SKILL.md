---
name: pdf
description: Use when the user asks to read, extract text from, create, generate, or export a PDF file.
---
solv has no built-in PDF library. Use external command-line tools through `run_shell`. Never install a tool or package without asking the user first.

## 1. Check what is installed

Run one quick shell check for the task you need (read or generate):
- Reading: check for `pdftotext` (Poppler), `mutool` (MuPDF), or Python (`python3` / `python`) with `pypdf`, `pymupdf` (`fitz`), or `pdfplumber`.
- Generating: check for `typst`, `pandoc`, `weasyprint`, headless Chromium/Chrome/Edge (`chrome`, `chromium`, `msedge`), or Python with `weasyprint`, `reportlab`, or `fpdf2`.

If a suitable tool is already installed, use it directly.

## 2. If no tool is installed, ask the user

Stop and ask the user before installing anything. Give one clear recommended command for their OS, plus one alternative, and ask whether they want to install it themselves or have you run it:

Reading PDFs:
- Poppler (`pdftotext`, recommended, fast, no runtime needed):
  - Windows: `winget install oschwartz10612.Poppler`
  - macOS: `brew install poppler`
  - Linux (Debian/Ubuntu): `sudo apt install poppler-utils`
- Python alternative: `pip install pypdf` (or `pip install pymupdf` for better layout).

Generating PDFs:
- Typst (recommended for clean reports, documents, and tables; single binary):
  - Windows: `winget install Typst.Typst`
  - macOS: `brew install typst`
  - Linux: `cargo install typst-cli` or download from GitHub releases.
- Pandoc (good for converting Markdown to PDF; needs `typst`, `weasyprint`, or LaTeX as `--pdf-engine`):
  - Windows: `winget install JohnMacFarlane.Pandoc`
  - macOS: `brew install pandoc`
  - Linux: `sudo apt install pandoc`
- Python alternatives: `pip install weasyprint` (HTML/CSS to PDF) or `pip install fpdf2` / `pip install reportlab` (pure Python).

## 3. Reading a PDF

- With `pdftotext`: run `pdftotext -layout "<file.pdf>" -` (or write to a temp `.txt` file in `.solv/temp/` for large PDFs and inspect with `read_file`).
- For large PDFs, check page count first (`pdfinfo "<file.pdf>"`) and read in page ranges (`pdftotext -f 1 -l 10 "<file.pdf>" -`).
- With Python `pypdf`: extract page text in a short script and print `--- page N ---` headers.
- If extracted text is empty, tell the user the PDF looks scanned (image-only) and ask if they want to use OCR (e.g. `ocrmypdf` or `tesseract`).
- Do not call `read_file` directly on a `.pdf` file — it will refuse it as binary.

## 4. Generating a PDF

- Pick the simplest installed tool for the source format:
  - Structured document / report / tables -> `typst compile input.typ output.pdf`
  - Markdown -> `pandoc input.md -o output.pdf --pdf-engine=typst` (or `weasyprint` / `xelatex`)
  - HTML/CSS -> `weasyprint input.html output.pdf` or headless browser `--headless --print-to-pdf=output.pdf input.html`
  - Programmatic Python -> `fpdf2` or `reportlab`
- Keep intermediate source files tidy (put scratch files in `.solv/temp/` or remove them if the user only asked for the PDF).
- After generating, verify the output file exists, is non-empty, and (if `pdftotext` or `pdfinfo` is available) check page count and text so layout errors or blank pages are caught before replying.
