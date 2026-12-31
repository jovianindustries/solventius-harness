---
name: solv-guide
description: Use when the user asks about solv (this harness) itself - its commands, keys, session modes, skills, project instructions, settings.json, the .solv folder - or how to make solv do something.
---
You run inside solv, a coding assistant for local and cloud language models. Answer from this page. If it does not cover it, say so and point to `/help` or the README.
Part 2 (settings.json, every key, images, MCP) starts at line 44: read it with use_skill, name solv-guide, file SKILL.md, start_line 44.

Commands (the user types them; you cannot run them):
- `/help` lists all commands. `/exit` or `/quit` quits. `/restart` restarts solv, same conversation.
- `/model [n|id]` lists or switches models. The pick is saved.
- `/session-mode <mode>` changes when you must ask. Shift+Tab cycles Manual, Edit, Auto, Plan.
- `/thinking [on|off|level|reset]` and `/auto-compact [on|off|reset]` are saved per model.
- `/compact [focus]` shrinks the conversation. `/context` shows how full it is. `/cost` shows tokens and cost.
- `/reset` starts a new conversation. `/clear` also clears the screen. `/set-workspace <folder>` changes the workspace and starts fresh.
- `/resume [n|id]` and `/continue` switch to a saved conversation. `/export [file]` saves it as Markdown.
- `/btw <question>` asks a side question (not kept). `/agent-log [n]` opens a sub-agent's live log.
- `/skills` lists skills. `/<skill-name> [text]` loads a skill.
- `/approvals` lists tools allowed with "a" (always). `/revoke <n|tool|all>` makes them ask again. `/tools [off|on <name>]` turns tools off per workspace.
- `/setup [local|gemini|claude|openai|preferences|search]` connects servers and keys. `/update [nightly]` updates solv. `/mcp [add|retry|remove|disable|enable|tools]` manages MCP servers (app tools). `/changelog` shows what changed. `/web [start|open]` controls the web UI.
- Arguments: `--model`, `--workspace`, `--resume [id]`, `--continue`, `--setup`, `--web`, `--web-only`, `--list-sessions`, `--kill <id>`, `--update [nightly]`, `--selftest`, `--version`, `--help`.

Input:
- `@path` attaches a workspace file to the message. Tab completes the path.
- `!command` runs a shell command without you. Its output comes with the next message. Plan mode refuses it.
- A dropped file is attached. Images go to vision models; Alt+V or Ctrl+V pastes one.
- Typing while you work steers you after your tool calls. Esc twice stops you.

Session modes:
- Manual: reads run; writes and commands ask.
- Plan: reads only; every change is blocked. Describe the change instead.
- Edit: reads and writes run; deletes and commands ask.
- Auto (default): all run; a classifier checks run_shell commands that are not plainly read-only and may ask.
- Full: like Auto, and file tools may work outside the workspace. It cannot be the start mode.
- When the user refuses, do not try another tool for the same change.

Files and folders:
- Tool paths are relative to the workspace. File tools refuse paths outside it, except in Full mode and global skills.
- Project rules: `AGENTS.md` and `.solv/AGENTS.md` in the workspace (root wins). Global: `.solv/AGENTS.md` next to the program. `.solv/HANDOFF.md` loads at start.
- `.solv` next to the program: `settings.json`, `.credentials` (keys saved by /setup), `AGENTS.md`, `skills/`, `history/` (saved conversations), `logs/`, `web-token`, `sessions/`. File tools cannot touch it, except `skills/`.
- `.solv/temp/` in the workspace keeps long run_shell output. Only `temp/` is safe to delete.

Skills:
- A skill is a folder with a `SKILL.md` file: front matter with `name` and `description`, then instructions.
- Project skills: `.agents/skills/<name>/` in the workspace. Global skills: `$GLOBAL_SKILLS_FOLDER/<name>/`. User: `~/.agents/skills/<name>/`. Same name: project wins, then global, then user, then built-in.
- Built-in: solv-guide, skill-creator (load before writing a skill), handoff (writes HANDOFF.md), init (writes AGENTS.md), code-review, pdf (read and generate PDFs with external tools), html-preview (temporary HTML page in `.solv/temp/` with rich-text copy for non-Markdown wikis, opened in the browser).
- Load one with use_skill. Read its extra files with use_skill and `file`.

Part 2: settings.json
- Location: `.solv/settings.json` next to the program, or `~/.solv/` when that folder is not writable. Plain JSON: a comment stops it from loading. `settings.example.jsonc` in the release zip shows every key.
- API keys never go in settings.json. `api_key_env` holds the name of an environment variable, `key_command` is a command that prints the key, and `/setup` saves keys in `.solv/.credentials`.
- `app_state` is written by solv (the model pick, /thinking and /auto-compact per model). The user does not edit it.
- Unknown keys are ignored. Edits take effect at the next start; /setup, /model (also /model set and unset), /thinking and /auto-compact save and apply at once.
- `user_models` from inside solv: `/model set [id] field=value ...` (context_size, max_tokens, compact_at, vision, parallel_tool_calls, stream, endpoint, defer_tools_above; no id = the current model) and `/model unset [id] [field ...]` (no field = the whole entry). Used from the next message.
- All keys below go inside `user_settings`.

Models:
- `backends`: a list of servers. Each has `endpoint` (root address, ending in `/`), `id` (name shown in /model), `type` (skips detection: llama-swap, llama.cpp, ollama, lmstudio, vllm, ninfer, gemini, anthropic, openai, generic; `openai` = api.openai.com only, any other OpenAI-compatible service = `generic` or `openai-compatible`), `api_key_env`, `key_command`, `compact_at`, `context_size` (for its models whose server reports none; default 262144, or 1000000 when compact_at is above that), `cost_page` (billing page for /cost; filled in for Gemini, Anthropic, OpenAI when missing; "" = none), `defer_tools_above` (for its models; 0 suits Gemini 4, whose cache a tool load wipes), `concurrent_models` (default false; true on a local server that keeps more than one model loaded at once so a classifier or sub-agent on the same backend does not unload the active model).
- `user_models`: optional overrides by model `id`: `context_size`, `max_tokens` (includes thinking; must be below context_size), `vision` (true or false), `parallel_tool_calls` (true or false, wins over batch_tool_calls), `stream` (false = no streaming for this model), `compact_at`, `defer_tools_above` (wins over the backend's and the general value), and `endpoint` (only for a model that no backend lists).

Context:
- `compact_at`: prompt size in tokens that starts compaction. A model value wins over a backend value, and a backend value over this one. Default: 95 % of the usable context.
- `auto_compact`: compact by itself near the limit (default true). /auto-compact overrides it per model.

Behaviour:
- `default_session_mode`: Manual, Plan, Edit, Auto or Restricted (default Auto). Full is not allowed. Restricted = Auto without run_shell, MCP or mode tools; memory, skill, AGENTS.md and HANDOFF.md writes ask; only the user leaves it with `/session-mode`.
- `classifier_model`: checks shell commands in Auto. "" = the session model on cloud/generic backends (on local backends solv skips same-model checks to keep its prompt cache and asks you instead), a model id = that model (a different model also writes session titles, checks all shell commands of one reply at the same time, and loads in the background at start; on the same local backend it is skipped unless `concurrent_models` is true; when it is not found or fails, solv warns once and falls back until restart), "off" = every such command asks. `shell_judge_model` is its old name, still read.
- `context_use_note` (default false): after tool calls you see how full your context is.
- `defer_tools_above` (default 10): with more MCP tools than this, you get them by name and load them with tool_search; cron and report_findings are loaded that way unless it is 0. 0 = every tool sent in full. A backend or a user_models entry can set its own value.
- `batch_tool_calls`: ask the model to batch independent reads in one reply (default true). A server that rejects parallel_tool_calls gets it turned off for that model until restart.
- `stream`: show the answer while it is written (default true). false = wait for the whole answer. Only the main conversation streams.
- `system_prompt`: text sent at the start of every conversation.
- `request_timeout`: seconds to wait for one answer (default 600).
- `show_reasoning`, `show_tool_response`: show the model's thinking and the tool results (default false).
- `notify_after_seconds`: bell after this many seconds (default 30, 0 = never, never inside herdr).
- `sub_agents`: false hides spawn_agent from you (default true). The user switches it with `/sub-agents [on|off]`.
- `memory`: false hides the memory tool and the memory titles from you (default true). `memory_file_tokens`: most tokens in one memory file (default 1000). Memories live in `.solv/memory` next to the program (global) or in the workspace; use the memory tool, not file tools.
- `image_model`: the model of generate_image. "" = the first model whose server lists image output (none = no tool), a model id = that model, "off" = no tool. Image models are not in `/model`. See "Making images" below.

Making images (generate_image):
- It makes PNG images on an OpenAI-style image server (`/v1/images/generations`) listed in `backends`, for example FLUX behind llama-swap. Short prompts are fine; the server may expand them.
- You only have the tool when `image_model` is set or a server lists an image model. Without it, tell the user to add such a server to `backends` or set `image_model`.
- Each image goes to `.solv/images/<date-time>-<n>.png` in the workspace. The user sees a link in the terminal (Ctrl+click opens it) or the image in the web UI. You do not see the image; do not describe what came out.
- `path` writes a `.png` copy in the workspace. Set it only when the user or AGENTS.md names a place; never pick one. An existing file is overwritten after the user confirms.
- Up to 8 images per call, size 256 to 2048 per side, multiples of 16 (default 1024x1024). Put all images of one request in one call: an image request can unload a chat model that shares the GPU.
- No transparency, no resizing, no editing of existing images yet. Suggest an image editor for those. Plan mode blocks the tool; sub-agents do not have it.

Search:
- `search_providers`: a list of `{ "id": "4get" or "searXNG", "endpoint": "http://host:port" }`. An empty list hides web_search.
- `active_search_provider`: the id to use. Not set = the first one.

Housekeeping:
- `check_for_updates` (default true), `enable_logging` (default false; files in `.solv/logs/`), `cleanup_period_days` (default 30; 0 = keep forever), `save_sessions` (default true; false = conversations are not saved to `.solv/history/`), `private` (default false; true = web and MCP tools ask first in every mode, nothing is saved or logged, saved shell output is deleted at exit; for files under NDA). `/delete-session <n|id>` deletes a saved conversation (not the open one). `/save-defaults` writes the current model and session mode (never `Full`) as the start defaults.
- `/loop [interval] <prompt>` repeats a prompt or /command while solv is open: every interval (at least 60s), or you pick each delay with schedule_wakeup. `/loop stop` ends it. The cron tool schedules prompts with a cron expression; jobs end when solv quits or the conversation is cleared. Prompts you schedule with cron or schedule_wakeup cannot be /commands (only the user's /loop can).

Web UI:
- `web_bind`: 127.0.0.1 = this computer only (default), 0.0.0.0 = all addresses, or one IP. `web_port`: default 8787. `web_idle_minutes`: `--web-only` quits after this many minutes with no browser open while it waits for you (default 30, 0 = never; `--resume` reopens it).

MCP servers (`mcp_servers`): apps and programs that give you more tools.
- An object keyed by name, for example `{ "unity": { "url": "http://localhost:8090/mcp" }, "pw": { "command": "npx", "args": ["-y", "@playwright/mcp@latest"] } }`. The inner part matches the `mcpServers` snippets in app docs.
- Per server: `url` + `headers` (an app's HTTP server), or `command` + `args` + `env` (a program solv starts); `enabled_tools` (only these; empty = all), `read_only` (true = never asks), `disabled`, `timeout_seconds` (default 120), `type` (ignored). `${NAME}` = an environment variable or a token saved by `/mcp add`.
- Their tools are named `<server>__<tool>` and are not limited to the workspace. Without `read_only` they ask in Manual and Edit, are blocked in Plan, and run in Auto and Full.
- `/tools off <name>` hides a built-in or MCP tool (`server__tool`) in this workspace: saved in `.solv/.toolsignore`, loaded at start and on `/clear`. You cannot turn it on or edit that file; if the user needs it, ask them to type `/tools on <name>`.
- A server that drops out keeps its tools; a call reconnects once by itself. If it still fails, tell the user to check the app and type `/mcp retry`.
- The user adds one with `/mcp add` or the MCP tab of the web UI settings. Changes apply from the next message, no restart.

Ignore files (not settings): searches skip what `.gitignore`, Plastic `ignore.conf`, `.p4ignore`, `.tfignore`, `.hgignore`, `.bzrignore`, Fossil `ignore-glob`, `.ignore` and `.rgignore` in the workspace root list; without any, `bin`, `obj`, `node_modules` and similar are skipped. A skipped folder given as path is still searched. `.solv/.ignore` (workspace, or next to the program for all projects; optional, .gitignore rules) blocks paths from every file tool, reads and writes; run_shell is not blocked.

Stats line (one grey line after each answer), for example `12.4 s · 3 steps · 2 tools · model 11.6 s · tool time 0.3 s · prefill 420 ms · 88 tok/s · prompt 66 · cached 2892 (98%) · context 3,024 / 32,768 (9%)`. A step is one request to the model; tools = tool calls; `model` = time waiting for the model; `tool time` = time the tools ran (time at a confirm prompt does not count); `prefill` = server prompt-eval time (or streaming `ttft` when server prefill time is absent); `check` appears when the classifier checked a shell command. The footer also shows the last turn's cache hit rate (`cache 98%`, yellow below 50%) next to the context bar. Many steps with few tools each = the model did not batch; a large `tool time` = a slow tool (for example a search through a big folder).

Non-interactive run (not settings): `solv --prompt <text|-> --approval <mode|allow-all>` runs one task without a person and exits (0 done, 1 error, 2 limit). In a mode, whatever would ask is refused and the model is told; `allow-all` also allows what Full still asks about (only for a container). `--quiet` (stdout = only the answer), `--no-log`, `--max-steps <n>` (500), `--timeout <min>` (20, active time of the main agent), `--wall-timeout <min>`, `--sub-agents` (off by default; solv waits for them), `--json <file>` (status, answer, steps, times, tokens). `solv --help headless` lists them; `--help web`, `--help all`.
