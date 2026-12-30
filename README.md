<p align="center"><img src="docs/logo.svg" alt="Solventius Harness logo" width="160"></p>

# Solventius Harness

### 📊 Terminal-Bench 2.0: same score, faster, cheaper

solv against Harbor's reference agent **terminus-2**, same model (`gpt-6-luna`), 89 tasks, 5 attempts each:

| | solv | terminus-2 | |
|---|---|---|---|
| Score | **62.9 %** | 62.9 % | equal |
| Agent time, all 445 trials | **24.5 h** | 41.2 h | **41 % less** |
| Median time per trial | **70 s** | 95 s | faster on 66 of 89 tasks |
| Trials that hit the time limit | **13** | 32 | |
| Tokens in / out | **195M / 4.0M** | 343M / 8.0M | **43 % / 51 % less** |
| Model cost | **$4.75** | $8.42 | **44 % less** |

All 890 trials are public: [solv](https://hub.harborframework.com/jobs/1df9e296-2ea8-4949-b030-90b059958e38) ·
[terminus-2](https://hub.harborframework.com/jobs/e6be61a8-2681-4e2b-afb7-957aaf21f9e1). Conditions and caveats:
[Benchmarks](https://github.com/jovianindustries/solventius-harness/wiki/Benchmarks).

> **Open source, [Apache 2.0](LICENSE).** Free to use, change and share, at home or at work.
> Source code: [`source/`](source/) (updated with each release; branch `nightly` for the nightly build). Issues welcome, pull requests are off. Security problems: [SECURITY.md](SECURITY.md).
> Full documentation: the **[wiki](https://github.com/jovianindustries/solventius-harness/wiki)**.

A self-contained .NET terminal (no need for a .NET install) coding assistant for **local language models** and the **Claude**, **Gemini** and **OpenAI** APIs. It runs preinstalled from any location, USB stick included, and it is tested on low-end machines.  
Pack it on a stick with llama.cpp and a small <=9B model configured to run on CPU/GPU and you have a small debugging assistant on the go.

**Why this one**

- **Built for local models:** shorter tool results on small contexts (32k or less), file reads sized to the context, automatic smart compaction, and KV-cache-friendly prompt stability (system prompt and tool prefix stay frozen mid-session, local titles and `/btw` preserve the cached prefix, and Auto mode avoids evicting single-slot caches or thrashing models on the same local server).
- **Light:** one file, a low CPU and memory footprint. The machine stays free for the model.
- **Little setup:** the first start finds your local server or takes an API key, detects the server type, lists the models and reads their context size.
- **No cloud account needed.** It does not include a model.

**Features:** file tools, shell commands, session modes, plan mode, sub-agents, MCP servers, saved sessions, memory,
`/code-review`, `/loop`, image input and generation, PDF / Office documents, skills, web search and fetch, a web UI
(also from your phone), project rules (`AGENTS.md`), [herdr](https://herdr.dev) support, and settings for NDA work.

## Contents

- [Quick install](#quick-install) · [Requirements](#requirements) · [Configure](#configure) · [Run](#run) · [Session modes](#session-modes)
- [Tools](#tools) · [Skills](#skills) · [MCP servers](#mcp-servers) · [Web UI](#web-ui) · [Working with NDA files](#working-with-nda-files)
- [Troubleshooting](#troubleshooting) · [Built with](#built-with) · [Licence](#licence)

## Quick install

**Windows** (PowerShell):

```powershell
irm https://raw.githubusercontent.com/jovianindustries/solventius-harness/main/install.ps1 | iex
```

**Linux / macOS:**

```sh
curl -fsSL https://raw.githubusercontent.com/jovianindustries/solventius-harness/main/install.sh | sh
```

Open a new terminal, then see [Configure](#configure). Or **[download the latest release](https://github.com/jovianindustries/solventius-harness/releases/latest)**
as a zip. Update: `solv --update`; nightly builds: `solv --update nightly`. Changes: [changelog](CHANGELOG.md).
More: [Install](https://github.com/jovianindustries/solventius-harness/wiki/Install) (other folders, manual install, macOS).

## Requirements

- Windows x64, Linux x64, or macOS (arm64 / x64, untested). No .NET install needed.
- A model with **tool calling** on llama.cpp, llama-swap, Ollama, LM Studio, vLLM or any OpenAI-compatible server; or an
  API key for [Claude](https://platform.claude.com), [Gemini](https://aistudio.google.com/apikey) or [OpenAI](https://platform.openai.com).

More: [Install › Requirements](https://github.com/jovianindustries/solventius-harness/wiki/Install#requirements) (server addresses).

## Configure

The first start runs a short setup: it finds a local server or takes an API key (tested, then saved), lets you pick a
model, and asks a few yes/no questions. Run it again with `/setup`. Settings live in `.solv/settings.json` next to the
program; keys never go in that file.

> **Tip:** solv has a built-in guide to itself. Ask the model to change a setting for you.

More: [Configure](https://github.com/jovianindustries/solventius-harness/wiki/Configure) ·
[Model servers](https://github.com/jovianindustries/solventius-harness/wiki/Model-servers) ·
[API keys](https://github.com/jovianindustries/solventius-harness/wiki/API-keys) ·
[Web search](https://github.com/jovianindustries/solventius-harness/wiki/Web-search) ·
[All settings](https://github.com/jovianindustries/solventius-harness/wiki/Settings)

## Run

Run `solv` **in your project folder**; that folder is the workspace. `/help` lists the commands, `?` the keys.

- `/model` switches model, `/session-mode` changes when it asks, `/compact` frees context, `/resume` continues a saved conversation.
- **Esc** stops an answer. **Shift+Tab** cycles the session mode. Type while it works to steer it.
- `@path` attaches a file, `!command` runs a command yourself, `/btw` asks a side question.
- Scripts and CI: `solv --prompt "<task>" --approval <mode>` runs one task and exits (`solv --help headless`).

More: [Using solv](https://github.com/jovianindustries/solventius-harness/wiki/Using-solv) (all commands, arguments, keys) ·
[Images](https://github.com/jovianindustries/solventius-harness/wiki/Images) ·
[Project rules](https://github.com/jovianindustries/solventius-harness/wiki/Project-rules) ·
[herdr](https://github.com/jovianindustries/solventius-harness/wiki/herdr)

## Session modes

| Mode | Reads | Writes | Deletes, commands |
|---|---|---|---|
| `Manual` | run | ask | ask |
| `Plan` | run | blocked | blocked |
| `Edit` | run | run | ask |
| `Auto` (default) | run | run | run; the classifier asks you about risky commands |
| `Full` | run | run | run, also outside the workspace |
| `Restricted` | run | run; memory, skills, `AGENTS.md` ask | run; no shell, no MCP tools |

More: [Session modes](https://github.com/jovianindustries/solventius-harness/wiki/Session-modes)

## Tools

Read, list, search, find, create, edit and delete files in the workspace; run shell commands; search the web and read
pages; ask you questions; schedule prompts; plan mode; sub-agents; memory; image generation; skills; and the tools of your
MCP servers. Searches skip what your ignore files list; `.solv/.ignore` blocks paths from every file tool.

More: [Tools](https://github.com/jovianindustries/solventius-harness/wiki/Tools)

## Skills

A skill is a `SKILL.md` with instructions the model loads when your request matches its description. Put them in
`.agents/skills/` (this project) or `.solv/skills/` (every project); `/<skill-name>` loads one by hand. Built in:
`solv-guide`, `skill-creator`, `handoff`, `init`, `code-review`.

More: [Skills](https://github.com/jovianindustries/solventius-harness/wiki/Skills)

## MCP servers

Tools from apps with an MCP server (Unity, Figma desktop, Blender, …) or `npx` / `uvx` programs. `/mcp add` sets one up
and tests it; the web UI has the same under ☰ → **App tools (MCP)**.

More: [MCP servers](https://github.com/jovianindustries/solventius-harness/wiki/MCP-servers)

## Web UI

The same session in a browser, locally, on the LAN or on your phone over Tailscale. `solv --web` or `/web start` prints
the address. The token in the address is the only lock: use trusted networks.

More: [Web UI](https://github.com/jovianindustries/solventius-harness/wiki/Web-UI)

## Working with NDA files

List private folders in `.solv/.ignore`: every file tool refuses them, so they are never read or sent. `"private": true`
saves and logs nothing. Use **Manual** mode so every shell command asks: the shell can still reach blocked files.

More: [Working with NDA files](https://github.com/jovianindustries/solventius-harness/wiki/NDA-files) (examples, limits, how to test)

## Troubleshooting

- `Connection refused` / `HTTP 404`: the server is not running, or the `endpoint` or model id is wrong (the endpoint ends with `/`).
- Only chats, never uses files: the model lacks tool calling.
- Bug report: set `"enable_logging": true`, repeat, then attach `.solv/logs/` and the `solv --selftest` output to an [issue](https://github.com/jovianindustries/solventius-harness/issues).

More: [Troubleshooting](https://github.com/jovianindustries/solventius-harness/wiki/Troubleshooting)

## Built with

- **One self-contained file:** no .NET install. About 18 MB on Windows, 24–26 MB elsewhere.
- **C# / .NET 10:** a native (NativeAOT) binary on Windows, a trimmed single file on Linux and macOS.
- **[Spectre.Console](https://spectreconsole.net)** (MIT) and **[PdfPig](https://github.com/UglyToad/PdfPig)** (Apache-2.0), the only dependencies.
  Third-party licences: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

More: [About](https://github.com/jovianindustries/solventius-harness/wiki/About) (how it's made)

## Licence

Copyright 2026 Jovian Industries. Licensed under the [Apache License, Version 2.0](LICENSE): you may use, change and
share it, also commercially, if you keep the copyright and [NOTICE](NOTICE) files. Versions up to 0.20.1 were freeware
under their own licence.
