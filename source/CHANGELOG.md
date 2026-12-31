# Changelog

All notable changes to Solventius Harness. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versions follow [Semantic Versioning](https://semver.org/); before 1.0 any release may change behaviour.

## [Unreleased]

### Added

- Turn stats now show prompt prefill time (`prefill`) from local server timings or streaming time-to-first-token (`ttft`) when server prefill time is absent, plus cache hit percentage next to cached prompt tokens (`cached N (X%)`).
- Footer and Web UI header now show the last turn's prompt cache hit rate (`cache X%`, highlighted in yellow when below 50%) next to the context indicator, clearing on reset or context estimate.
- `edit_file` now accepts an optional `edits` array of `{old_string, new_string}` pairs to apply several non-overlapping changes to one file atomically in a single call, with multi-hunk diff previews in both terminal and Web UI.
- Terminal `edit_file` diff previews now highlight the exact changed substring inside paired removed/added lines and show real file line numbers in the gutter.
- Built-in skill `html-preview`: creates a temporary self-contained HTML page in `.solv/temp/` with a one-click **Copy formatted** button and opens it in your default browser; triggers automatically when asking for browser previews or documentation to copy-paste into non-Markdown wikis.

### Changed

- Startup now runs old log and session history cleanup in the background alongside MCP server connection and terminal setup, and handles headless budget cancellation cleanly during MCP startup.

### Fixed

- Prompt-injection URL trust (`KnownUrls`) now records URLs only from user messages and successful `web_fetch`/`web_search` results (both live and on `--resume`), so error messages or model-written files can no longer whitelist made-up exfiltration URLs.
- `use_skill` now enforces `.solv/.ignore` on workspace skill files (`SKILL.md` and extra files).
- Auto mode shell allow-list now rejects wildcards (`*`, `?`, `[`) on listing commands, rejects `git` auto-allow when `.git/config` contains non-allowlisted/executable settings (such as `core.fsmonitor`, `diff.external`, or `[include]`) or `.git` file indirection, and requires confirmation for `git status`/`diff`/`log`/`show` when `.solv/.ignore` has block rules.
- `grep` with `rg` now passes the fallback ignore folders (`node_modules`, `bin`, `obj`, …) when the workspace has no ignore files, preventing ignored matches from exhausting the 20,000-match cap or 10 s timeout.
- `edit_file` now preserves existing per-line LF/CRLF endings on untouched lines instead of converting mixed-ending files to all CRLF.
- Unreadable `.solv/.toolsignore` files now keep previously disabled tools instead of clearing them, and turning `memory` off (at start or mid-conversation) now rejects `memory` calls without prompting and notifies the model.
- Complete replies after a cut-off tool-call step now clear the cut-off flag, preventing false cut-off notes and extra headless continuations.
- Cron jobs firing during a dynamic `/loop` no longer receive the `/loop` continuation instruction, while reworded dynamic loop wakeups keep it.
- Rolling back a failed first turn after a mid-turn save now removes the empty saved session file instead of leaving rolled-back steps on disk.
- A classifier timeout during a slow model load now asks for that command instead of disabling the classifier until restart.
- Auto-compaction now runs normally on the next turn after `/compact`, combined sub-agent results are capped to fit the context, and model-scheduled prompts no longer reset the per-turn sub-agent limit.

## [0.22.1] - 2026-12-31

### Added

- Built-in skill `pdf`: guides the model to read and generate PDF files using external tools (`pdftotext`, `typst`, `pandoc`, or Python packages), asking you before installing anything missing.

### Removed

- Built-in PDF text reading (`PdfPig` dependency removed from `read_file` and drag-and-drop to reduce binary size); use the built-in `pdf` skill instead.

## [0.22.0] - 2026-12-30

### Added

- Backend setting `concurrent_models` (default `false`): set `true` on a local server that keeps multiple models loaded at once (such as Ollama with `OLLAMA_MAX_LOADED_MODELS > 1`, LM Studio with spare VRAM, or `llama-swap` persistent groups) so a `classifier_model` or sub-agent on the same backend can run alongside the active model without a prompt or skip.
- Cache-rebuild notices when older images are pruned, when earlier images are stripped because `vision` is turned off, or when tools are added mid-session.

### Changed

- Prompt-cache stability for local models: once a conversation has started, solv no longer rewrites the system prompt or removes tools from the request on `/sub-agents`, `/tools off`, switching into `Restricted` mode, `/model set|unset`, `/setup`, or stopping a `/loop`. Disabled tools are still blocked at call time and the model gets a `[harness]` note in the next message; `tool_search` keeps a fixed description, returns loaded tool names only (instead of duplicating full descriptions and parameter schemas into the conversation history), and appends newly loaded tools at the end so the prefix up to `tool_search` stays unchanged; compaction sends unmutated messages with matching `parallel_tool_calls` for its summary call, skips replacing history on manual `/compact` when the summary is not shorter, reports accurate before/after token counts and `compact_at` triggers, and cleans up frozen tools and refreshes the system prompt while the cache is already being rebuilt.
- Attached images include a short harness note naming them so the model does not try to call `read_file` on paths that are already attached.
- On local backends, Auto mode no longer runs the shell classifier on the same session model (which evicted single-slot KV caches) or on another model sharing the same local backend unless `concurrent_models: true`. It warns once and asks you instead; switching to a model on another backend re-enables the classifier automatically.

### Fixed

- Background session title generation and `/btw` side questions no longer send `tool_choice: "none"` to local backends, which previously caused `llama.cpp` templates to drop the tools block and miss the prompt cache from token 0.
- Hardened web/document tools, MCP transports/lifecycle, and CLI/slash commands: `/revoke` now clears untrusted-session approvals too, MCP server `readOnlyHint` annotations no longer bypass the prompt-injection guard unless `read_only: true` is configured, MCP HTTP clients disable auto-redirects and clean up child processes on dispose/removal races, `/cost` only opens `http://` or `https://` URLs, `/set-workspace` accepts quoted paths, numeric session ID prefixes resolve cleanly, `/model set defer_tools_above=...` applies on the next message, and document readers cap extracted size and handle malformed Excel/ODS/PDF inputs without crashing.
- Hardened terminal UI, line editor, logging, and Herdr reporting: escaped brackets in `report_findings` table titles and terminal/BiDi control characters across Spectre output, capped `edit_file` diff previews, fixed Markdown links after `[...]` and `~~~` fences, moved clipboard paste files into `.solv/clipboard` with safe PowerShell/AppleScript passing, fixed `@` file completion `.solv/.ignore` parent-directory and symlink checks, fixed secret prompt cancellation/undo/inject leaks, fixed bracketed-paste reader hangs on `/restart`, moved dropped-file parsing off the editor lock, made `history.txt` compaction atomic, and fixed Herdr timeouts/ordering and scheduled-turn stats.
- Hardened the Web UI server and browser client: fixed settings and MCP saves in terminal + `--web` mode, fixed `--web-only` wakeups for sub-agents and `/loop`/`cron`, fixed a `WebUi`/`LineEditor` confirm deadlock, prevented `--kill` from killing unverified PIDs, made Web MCP saves/tests async with rollback and preserved custom headers and `enabled_tools`, excluded `Full` from `default_session_mode`, fixed Markdown attribute/nested-link injection and quoted autolinks, added streaming auto-scroll and clean reconnect/reset, and guarded double-clicks, stale file/agent fetches, and folder drops.

## [0.21.5] - 2026-12-20

### Added

- Prompt-injection guard. After a web page, a search result or an MCP result enters the conversation, the footer shows `untrusted input`. From then on, shell commands that are not read-only, `web_fetch` of a new address, MCP tools that can change things, and writes to memory, skills, `AGENTS.md` or `HANDOFF.md` ask first in every mode. An "always" from before does not cover them; a new "always" for the exact command does. Full mode warns instead, and sub-agents are refused these actions. Reading and editing workspace files works as before. If `settings.json`, a `.solv/.ignore` or `.solv/.toolsignore` changes during that time, solv asks whether to keep the change, and "no" puts the earlier version back (Full mode and `--prompt` runs keep it with a warning). `/clear` removes the marker; `--resume` and compaction keep it.
- solv also reads skills from `~/.agents/skills` in your user folder, the folder that other coding CLIs and skill installers use. Same name: a workspace skill wins, then `.solv/skills`, then `~/.agents/skills`, then a built-in skill.
- solv warns at start when two skills in one skills folder have the same name, and names the one it uses.

## [0.21.4] - 2026-12-17

### Added

- `/tools` turns tools off or on for the workspace, for example `/tools off run_shell web_fetch`. It works for built-in and MCP tools (`server__tool`). The list is saved in `.solv/.toolsignore` and loads at start and on `/clear`; the start screen shows what is off. The model never sees a tool that is off and cannot turn it on again. `/tools` alone lists the tools. In the web UI: ☰ → Tools on or off.

### Changed

- The context bar in the footer also shows the tokens used and the context size, for example `(45k / 262k) 17%`.

### Fixed

- In one long turn, compaction kept far more than `compact_at` when the model has a large context (for example Gemini 4 Neon with 1M and `compact_at: 150000`). It then ran again at almost every step, and each run wiped the cache, which made requests expensive. It now keeps a quarter of `compact_at`. If compaction still runs on two steps in a row, a warning shows and automatic compaction pauses until your next message.

## [0.21.3] - 2026-12-10

### Added
- `defer_tools_above` can now be set per backend and per model (`/model set defer_tools_above=0`). A model's value wins over its backend's, which wins over the general one. Set `0` on a Gemini backend: Gemini caches the start of each request, and loading a deferred tool changed the tool list and lost that cache.

### Fixed
- `/compact`, `/thinking off` and a sub-agent's final answer no longer fail on local models whose template wants both thinking settings to agree (for example Qwen 4: `Conflicting thinking settings: enable_thinking=false with reasoning_effort=high`). Thinking off now also sends `reasoning_effort: off`.
- The classifier no longer turns thinking off. Shell checks and session titles now use each model's own thinking default. Before, some models (for example Qwen 4) rejected the request with an error, so every shell command in Auto mode asked first.

## [0.21.2] - 2026-12-06

### Added
- Backend setting `context_size`: the context size for its models whose server reports none, for example Amazon Bedrock. A model's own `context_size` and the server's value still win.
- Backend setting `cost_page`: the billing page that `/cost` shows and opens, for example your AWS billing page for Bedrock. Gemini, Claude and OpenAI backends get their provider's page in `settings.json` when it is missing; a page you set yourself is kept, and `""` shows none.

### Changed
- When no context size is known, it is now 262144 (was 16384), or 1000000 when `compact_at` is above 262144. A local server with a smaller window that does not report it now fills up before compaction; set `context_size` for such models.

### Fixed
- A backend without a model list (HTTP 404) no longer warns at start when a model in `user_models` uses its endpoint, for example Amazon Bedrock's `bedrock-runtime` with `global.amazon.ergo-1.0`. Other errors, such as a bad key, still warn.

## [0.21.1] - 2026-12-03

### Changed
- New logo: a pixel S with a terminal cursor. The web UI tab icon uses it too.

### Added
- A model in `user_models` whose `endpoint` is the endpoint of a backend now uses that backend's API key and type. This lets you use models on servers without a model list, for example Amazon Bedrock's `bedrock-runtime` endpoint (`global.amazon.ergo-1.0`).

### Fixed
- Generic backends whose model list gives `status` as text (for example Amazon Bedrock's OpenAI-compatible `bedrock-mantle` endpoint) now show their models. Before, the list stayed empty without a warning.
- A backend with `"type": "generic"` whose model list fails now shows a warning that says why (for example `HTTP 401: … Invalid bearer token`). Before, it showed no models and no warning.

## [0.21.0] - 2026-12-01

### Changed
- Solventius Harness is now open source under the Apache License 2.0 (it was freeware: no selling, no modifying).
- When an OpenAI, Anthropic or Gemini backend lists no models, the warning now says why: the HTTP status and the start of the server's answer (for example `HTTP 429: … rate_limit_exceeded`), or the network error.
- OpenAI `gpt-6-luna` now gets its full 1,050,000-token context (it was 272,000).

## [0.20.1] - 2026-11-30

### Added
- When 4 shell commands in a row give the same output (numbers ignored), solv tells the model it looks stuck and shows a warning. The commands still run; this helps break loops where the model keeps trying small variations of a failing fix.

### Changed
- `create_file` now replaces an existing file instead of refusing, so the model no longer deletes and recreates a file to rewrite it. The approval line says `replace <file>` when the file exists.
- Non-interactive runs (`--prompt`) tell the model that nobody can answer questions, so it decides on its own instead of stopping to ask (this beats "ask first" rules in AGENTS.md).

### Fixed
- The input line and the info rows below it no longer flicker while you type.
- Compaction with thinking models: the summary no longer comes back empty (it is written with thinking off), the model's reasoning is now counted in the context estimate, and the reasoning of older steps is dropped first, so a long task frees real space instead of compacting again every few steps.
- A server that refuses a reply because the thinking budget no longer fits (`thinking_budget_capacity_insufficient`) now makes solv compact and retry, as for a full context.
- Non-interactive runs (`--prompt`) send a task that starts with `/` or `!` to the model as written (for example `/app/main.py crashes, fix it`). Before, it ran as a slash command or a shell command and the model never saw the task. `/skill-name …` still loads the skill.
- A non-interactive run that ends cut off at the token limit now keeps its last partial answer and saves the session.
- Non-interactive runs (`--prompt`) no longer change `settings.json`: `--model` no longer saves the default model, and `sub_agents` is no longer turned off for later sessions.
- A non-interactive run without `settings.json` no longer creates one, so the first-run setup still starts the next time you open solv.
- `null` for a section in `settings.json` (for example `"app_state": null`) no longer crashes solv at start.
- Stopping `/setup` partway through (Ctrl+C) no longer leaves the half-done changes to be saved later. A disk error during setup now shows a message instead of closing solv.
- Ctrl+C while a non-interactive run starts up now stops it at once.
- `"stream": false` on a model in `user_models` now works; before, only the global setting was used.
- `/compact` after `/model` now compacts with the new model.
- In Restricted mode, deleting the whole `.agents` or `.solv` folder now asks first, as deleting a skill or memory inside it does.
- Saved sessions (`.solv/history`) no longer contain known API keys; they are saved as `[hidden]`.
- Compaction during a turn where you sent extra messages no longer loses the task message. Compaction of a very long task message no longer sends a request that strict servers refuse.
- Without usage numbers from the server, auto-compaction no longer counts new messages twice and starts too early.
- The Auto-mode shell check can no longer be fooled by a command that contains `</think>`.
- Running sub-agents no longer crash when you change model settings (`/model set …`, `/setup`) while they work.
- `/loop` with a very long interval (for example `/loop 99999d …`) no longer crashes; intervals are capped at 365 days.
- A cron expression with a very large step (for example `0/2147483647 * * * *`) no longer crashes.
- `--timeout NaN` and `--wall-timeout NaN` are refused with a message instead of crashing.
- Scheduled jobs (`/loop`, `schedule_wakeup`, `cron`) no longer crash in rare cases when a job comes due during the wait.
- `.solv/.ignore`: if solv cannot read the file (for example while another program holds it), it now blocks everything until it can, instead of blocking nothing. A block file that is a link is now read too.
- `.solv/.ignore` now also applies through links, `\\?\` paths, admin shares like `\\localhost\C$\`, and in a workspace at a drive root.
- An image named in a message is not attached when `.solv/.ignore` blocks it.
- solv no longer follows links in the memory folder, or for `AGENTS.md` and `HANDOFF.md` in the workspace. Those files are also skipped when `.solv/.ignore` blocks them, and a file solv cannot read gives a warning instead of a crash.
- In Full mode, writing a global skill through a link or a `\\?\` path, or deleting the folder that holds the global skills, now asks first.
- Saving a key no longer wipes the other saved keys when the credentials file cannot be read. Two solv windows saving keys at once no longer clash.
- Approval prompts show hidden text-direction characters (like U+202E) as `[U+202E]`, so a command cannot look different from what runs.
- The Auto-mode shell check now asks when the classifier's reply says ALLOW on the first line but ASK on a later one.
- A memory update that makes its file larger than `memory_file_tokens` now moves the memory to another file.
- Resuming a compacted session shows the message you sent right after the summary again.
- `/export` to a folder or a drive root gives a message instead of crashing.
- A cron weekday step like `1/3` no longer also matches Sunday.
- HTTP 529 (overloaded) now says "Server busy (HTTP 529)" instead of "Rate limit reached (HTTP 429)".
- Rare crashes: a shell call without arguments in Auto mode, tool arguments that are `null` instead of an object, `/cost` while a sub-agent works, and Ctrl+C right at the start of a non-interactive run.

## [0.20.0] - 2026-11-28

### Added
- Non-interactive runs for scripts, CI and benchmarks: `solv --prompt "<task>" --approval <mode|allow-all>` runs one task without a person and exits (0 done, 1 error, 2 limit). Also `--quiet`, `--no-log`, `--max-steps`, `--timeout`, `--wall-timeout`, `--sub-agents` and `--json <file>` for the result with steps, times and tokens. An answer cut off at the token limit makes solv ask the model to continue (up to 3 times in a row); after that the run ends with status `cut_off` (exit 2) instead of counting as done. See `solv --help headless`.

### Changed
- `solv --help` shows the general arguments and lists the categories; `solv --help headless`, `--help web` or `--help all` shows more.

## [0.19.1] - 2026-11-28

### Added
- Project instructions can live in the workspace's `.solv/AGENTS.md`, so one `.solv/` line in `.gitignore` hides them. Both files load; the root `AGENTS.md` wins.
- `/init .solv` writes `.solv/AGENTS.md` instead of the root file. Tab completes `.solv`.
- The sub-agent rows above the input line show how full the agent's context is (the same bar as the footer) and the tokens it has used so far.

### Changed
- `/handoff` writes `.solv/HANDOFF.md` instead of `HANDOFF.md` in the workspace root. An old root `HANDOFF.md` still loads.

## [0.19.0] - 2026-11-27

### Added
- Answers stream: you see the model's answer while it is written. The terminal prints each finished paragraph, list or code block at once and shows the unfinished part above the input; the web UI shows a live reply. The busy line shows "Writing · N tok/s", or "Writing edit_file · 3.2k chars" while the model writes a tool call. Esc keeps the text so far, marked "(stopped)". Works with every local server, Gemini, Anthropic and OpenAI. Turn it off with `"stream": false` (also per model in `user_models`).
- `/model set [id] field=value` changes a model's settings (`context_size`, `max_tokens`, `compact_at`, `vision`, ...) from inside solv, and `/model unset` removes them. No id = the current model; Tab completes the model and the fields with their current values. Used from your next message, no restart.

- Session mode **Restricted**, for workspaces with private files: like Auto, but the model has no `run_shell`, no MCP tools and cannot ask to change the mode, so nothing can read what `.solv/.ignore` blocks. Writes to memory, skills, `AGENTS.md` and `HANDOFF.md` ask first, `!command` asks first, and leaving the mode stops its `/loop` and `cron` jobs. Switch with `/session-mode restricted` or set `"default_session_mode": "Restricted"`; Shift+Tab does not leave it.

### Changed
- With `show_reasoning: true` the model's thinking streams: each finished paragraph prints at once (grey, marked ✻) and the unfinished part shows above the input. Before, the whole reasoning box appeared only when the answer started. With `false` you still see one live line and `✻ thought · N chars`. The web UI keeps its one live line.
- Backend `type` accepts `openai-compatible` as another name for `generic`. `openai` stays for api.openai.com only; the docs and the unknown-type warning now say so.

### Fixed
- Ask to see a file ("show me the content of a.cs") and the whole file shows in the terminal; before, only the first 12 lines showed and the model did not repeat the rest. The model marks these reads with `read_file`'s new `show` argument.
- `!command` output shows in full; before, only the first 12 lines showed.
- Ctrl+O shows every tool result in full; before, it also stopped after 12 lines.
- OpenAI-compatible cloud services that solv does not recognise (for example Berget.ai) now list their models. Before, solv showed "could not be detected" and no models. An endpoint that ends in `/v1` (as most providers document it) now works too; before, solv asked for `/v1/v1/...`.
- Embedding, rerank and speech-to-text models no longer appear in `/model` when the server marks them with `model_type` (Berget.ai does).

## [0.18.0] - 2026-11-26

### Added
- In herdr, the agent name shows the workspace folder (`solv · testbed`) and follows `/set-workspace`. After a workspace change, a herdr restart opens solv in the new workspace (also in Private mode).
- `/delete-session <number|id>` deletes a saved conversation (also in the web menu).
- `/save-defaults` keeps the current model and session mode for the next start (`Full` is never saved).
- `/loop [interval] <prompt>` repeats a prompt or a `/command` while solv is open, every interval or at a delay the model picks. A new `cron` tool lets the model schedule prompts with a cron expression in the session.
- With more than 10 MCP tools, solv sends their names only; the model loads the tools it needs with `tool_search`. This keeps requests small for local models.
- The model can ask to switch to Plan mode before a big change (`enter_plan_mode`), and shows you its plan for approval when it is ready (`exit_plan_mode`): approve with Edit, Auto or Manual mode, or type what to change. Approved plans are saved to `.solv/plans/` in the workspace.
- Built-in skill `code-review`: `/code-review [branch|commit|path]` reviews your changes for bugs, checks each finding before it reports it, and changes no file.
- Setting `context_use_note` (default `false`): an experiment for small local models; after tool calls the model sees how full its context is.
- Setting `private` (default `false`), for files under NDA: web and MCP tools ask you first in every mode, conversations are not saved, no logs are written, and saved shell output is deleted at exit. Also in the web Settings (Safety tab).
- Setting `save_sessions` (default `true`): set it to `false` and conversations are not saved to disk.
- Setting `defer_tools_above` (default `10`): how many MCP tools solv sends in full before it switches to names only and `tool_search`. `0` = always send every tool in full.
- New `report_findings` tool: code reviews (and other checks) show their findings as a table instead of plain text.
- After an update, if `rg` (ripgrep) is missing, solv offers to install it (winget on Windows, Homebrew on macOS) or tells you how.
- The web UI shows the solv logo as its browser tab icon.

### Changed
- The `cron` tool is no longer sent in every request; the model loads it with `tool_search` when it needs it. This saves about 150 tokens per request.
- A shell command that names a path from `.solv/.ignore` (for example `cat secrets/a.txt`) now asks you first in every mode, and the prompt names the path. It is a check of the command text, not a lock: wildcards or scripts can get past it.
- `/restart` with `save_sessions` off now says that the new solv starts with an empty conversation.
- Sub-agents can take up to 500 steps, the same as the main conversation (it was 30 or 60), so long reviews and searches finish their work.
- The `cron` and `schedule_wakeup` tools no longer accept a /command; only you can schedule commands with `/loop`. A prompt the model schedules is not treated as your message: it attaches no images and does not change what the shell classifier treats as your request.
- When a request to the model fails in the middle of a turn, the steps so far are kept (as with Esc) and the model is told; before, the whole turn was removed while its file changes stayed.
- With `private` on, the prompts you type are no longer saved to `.solv/history.txt` (Up still recalls them in the running session).
- A recursive `delete_file_or_folder` refuses a folder that holds a blocked path, the block list `.solv/.ignore` itself, or a `.git` folder.
- A workspace `.solv/.ignore` can no longer un-block (`!pattern`) what the global block list blocks; a path is blocked when either list blocks it.
- A path you paste or drop into the input line is not attached when `.solv/.ignore` blocks it.
- A line in `.solv/.ignore` that is not a valid pattern is now reported at start; a pattern that takes too long to check now blocks the path instead of letting it through.
- With `private` on, an "always" answer is no longer remembered for tools that send data out (web, MCP); they ask every time.
- An "always" answer to the sub-agent start prompt now holds only in the session mode where you gave it.
- A workspace skill with the same name as a built-in or global skill now shows a warning at start.
- Command names ignore case: `/Help` works like `/help`.
- A `run_shell` timeout above 600 seconds is capped at 600 instead of failing.
- The web settings window saves only while solv waits for your message; during a turn it asks you to wait or press Stop.

### Fixed
- `/restart` (also from the web UI) keeps the workspace set with `/set-workspace`, also in Private mode. Before, solv came back in the old folder.
- `/mcp disable` and `/mcp retry` no longer freeze solv for up to two minutes while the server is still connecting (for example Unity's relay with the editor closed). `/mcp enable` waits at most 10 seconds, then says the server is still connecting and reports the result later.
- `grep`, `glob`, `list_dir` and `@` completion now follow `.gitignore` files in subfolders (for example each repo inside a folder of repos), so Unity `Library/` folders and similar are skipped. A `!` rule in a subfolder brings back a file a higher folder skipped. `grep` over a big folder of repos no longer stops at its 10-second limit.
- `grep` is faster: it reads files in parallel, skips images, archives and other binary types without opening them, and uses `rg` (ripgrep) when it is installed.
- When `grep` stops at its time limit, the result now says plainly that it is incomplete, so "no matches" is not read as final.
- Two backends that serve a model with the same id now show a warning that names both; before, the second one was hidden silently.
- A turn that fails and is rolled back no longer forgets the skills loaded in earlier turns.
- Long sub-agent runs often ended with no result: at the step or context limit the model wrote what it would check next, or spent the whole answer on thinking. Sub-agents now get a "write your answer soon" note near the limit, and their last answer is written without thinking.
- Sub-agents now follow a model's `max_tokens` from `user_models` (it was ignored, so they always got the server's default).
- Compaction no longer deletes older turns when the summary request fails for a reason other than "too long" (for example an expired key, no credit, or an unloaded model). The history stays as it was and the error is shown.
- `edit_file` no longer damages files that are not UTF-8: a file with a byte order mark (UTF-16, UTF-32) is edited and written back in its own encoding, and a file that is not UTF-8 (for example Windows-1252) is refused unchanged. Before, every non-ASCII character in it was replaced.
- Scheduled jobs (`/loop`, `cron`, wake-ups) never ran in a `--web-only` session or with redirected output. Now the first `/loop` run starts at once, and a job that comes due later runs right after your next message there; `/loop` and the tools say so.
- A `--web-only` session no longer writes the conversation and the web token to `.solv/temp/web-<pid>.log`; the log keeps only the start-up and is deleted once the web UI runs.
- Control characters and escape sequences in tool arguments are shown as visible symbols in approval prompts and the tool line, so a command cannot hide part of itself.
- The web file viewer no longer looks up a raw link path (for example a network share) before checking that it is in the workspace.
- An unexpected error during a turn no longer closes solv: it is shown, the turn so far is kept and saved, and you can continue.
- A shell command such as `git show main:secrets/key.pem` now asks first when the path after the colon is blocked by `.solv/.ignore`.
- `/resume <number>` and `/delete-session <number>` use the list you last saw, so a session saved in between no longer shifts the numbers.
- When the key test in `/setup` fails or you cancel it, the previous key is kept. After `/setup`, the active model uses the new key at once.
- Two open solv windows no longer overwrite each other's changes to `settings.json` (for example `/model` in one and `/thinking` in the other).
- The conversation is saved after every tool round, so a crash or power loss keeps the work of the current turn.
- A reply that still asks for tools at the tool limit no longer breaks the next request.
- Stop now works when an MCP server stops reading its input.
- A memory whose text has a line starting with `## ` no longer splits into two memories.
- Very large `.ods` sheets (for example many repeated empty cells) no longer use all memory; the text is cut with a note.
- Esc now stops `read_file` on a large document at once.
- A `!command` that cannot start shows an error instead of an unexpected-error message.
- `web_search` shows a clear error when the search server answers with an HTTP error or with a page that is not JSON.
- Web UI: a link whose text is inline code now shows the text; an image larger than 32 MB is refused instead of loading; a tool call with unexpected arguments still shows its box; Stop in the browser now ends a confirm prompt that waits in the terminal.
- `!solv --list-sessions` inside a `--web-only` session now prints the list instead of starting a hidden session.

## [0.17.0] - 2026-11-24

### Added
- MCP servers: connect apps with a built-in MCP server (Unity, Figma, Blender…) or programs like `npx` packages, and the model can use their tools. `/mcp add` sets one up in a few questions and tests it; `/mcp` shows the status; `/mcp retry` and `/mcp remove`. Settings: `mcp_servers`.
- `/mcp disable <name>` turns an MCP server off and keeps its settings; `/mcp enable <name>` turns it on again.
- Web UI: an **MCP** tab in the settings to add, edit, test, retry and remove MCP servers and pick their tools. ☰ → **App tools (MCP)** opens it.
- Images from MCP tools (for example a Unity or Figma screenshot) go to the model when it can see images; other models get a short text note instead.
- When an MCP server dropped out (the app was closed or restarted), the next tool call reconnects by itself and repeats the call if it never reached the server.

### Known issues
- Windows: an MCP server started through a `.cmd` or `.bat` file (for example `npx`, `uvx`) cannot get arguments that contain `%` or `"`; solv refuses them with a message. Start the program directly instead.

### Fixed
- Terminal: the thinking indicator now shows while a skill you start with a slash (for example `/handoff`) runs, also between its steps.
- Terminal: file edit previews (diffs) have no side borders anymore, only a line above and below, so you can copy the changed lines.
- Terminal: code blocks in answers are no longer drawn inside a box, so you can select and copy them without border characters; long lines are not cut.
- Web UI: the Copy button now works in the file viewer and in the `/btw` panel when the page is opened over plain HTTP (LAN, Tailscale). If the browser still refuses, the code is selected and the button says "Press Ctrl+C".
- Gemini 3: tool calls keep their thought signature, so a turn with several tool steps no longer fails with an error from Gemini.

## [0.16.6] - 2026-11-24

### Added
- Web UI: an **⇔** button in the header switches between the centered column and the full window width; the page remembers it.

### Changed
- Terminal: Esc must be pressed twice to stop a running answer, like in the web UI. The first Esc shows "Press Esc again to stop"; after 2.5 s it resets. Ctrl+C still stops at once.
- Web UI: questions from the model stand out more. The box has a glow and a large question, the options are numbered, the whole row is clickable, and the tab title shows ❓ until you answer.

## [0.16.4] - 2026-11-23

### Added
- Web UI: a finished sub-agent's tab in the Agents panel has a × that closes its log. Closing the last tab hides the Agents button.
- Web UI: drag the Agents panel's left edge to resize it. The page remembers the width.

### Changed
- Sub-agents do only their task: no charts, reports or files unless the task asks for them. They return the full findings (numbers, sources) instead of a short summary, and the main model writes the answer from them.

### Fixed
- Typing `/web ` now suggests `start` and `open`, like `/update ` suggests `nightly`.

## [0.16.3] - 2026-11-23

### Changed
- Web UI: the menu, Settings, dialogs and the Agents panel stay open until you click ✕, OK, Done, Save or Cancel. A click outside or Esc no longer closes them, and picking a menu item keeps the menu open.
- Web UI: press Esc twice to stop an answer, so one stray Esc does not stop it. After the first Esc the page shows "Press Esc again to stop" for 2.5 seconds.

### Fixed
- `/restart` keeps the web UI on when you started it with `/web start`, with the same address and token.
- A tool call that asked for permission no longer leaves its "○ running" line stuck above the input.
- With the web page open next to the terminal, a number typed in the browser now answers the model's question at once, without pressing Esc first.

## [0.16.2] - 2026-11-23

### Added
- `/restart` restarts solv and continues the conversation in the same terminal, for example after `/update`. After an update, solv now tells you to type `/restart`.
- Image generation: the model can make images with `generate_image`, for example placeholder sprites and icons. It uses an OpenAI-style image server (`/v1/images/generations`, for example FLUX behind llama-swap). Images are saved in `.solv/images/` in the workspace, shown as a clickable link in the terminal and inline in the web UI. Say where a copy should go ("put it in Assets/Placeholders") or name the folder in AGENTS.md. New setting `image_model`: empty = found by itself, a model id, or `off`. Image models no longer show up in `/model`.

### Fixed
- Windows: `/update` no longer fails with "remove write protection" after a `/restart`. Old copies of solv left by updates are removed at the next start.

## [0.16.1] - 2026-11-19

### Changed
- `/help`, `/context`, `/cost` and `/skills` show real tables in the web UI and the terminal. `/skills` shows each skill in its own box with the full description: an expandable box in the web UI, a bordered box in the terminal.

## [0.16.0] - 2026-11-19

### Added
- The start box shows the context size and where it came from: `(server)`, `(settings)` or `(default)`. Switching the model shows it once.
- Sub-agents: the model can hand a self-contained task to a sub-agent (`spawn_agent`). Sub-agents run in the background, several at once: you keep working with the main model, and each summary (with the files it changed) comes back as a message when it is done. If you are idle then, the main model reads it and answers by itself. Its reads and searches stay out of your conversation. It runs under the same session mode. Edits to one file by several agents (or an agent and the main model) never overwrite each other: they take turns, and an edit whose text another one changed fails so the agent reads the file again. You can ask for a specific model for the task; simple tasks go to your `classifier_model` when one is set. The model starts at most 5 on its own per request; when you ask for sub-agents, there is no limit, but at most 16 run at once. In a turn that a sub-agent result started, the model cannot lift the limit of 5 by itself.
- Esc stops the main turn but not the sub-agents. `/clear`, resume and exit stop them; exit waits up to 5 seconds so their shell commands end.
- Sub-agents clean up after themselves: they are told to delete their scratch files, their saved shell output in `.solv/temp` is deleted when they finish, and new files they leave behind are listed in the result so the main model can ask you about them.
- In the plain console and `--web-only`, solv tells you when a sub-agent finishes; its result goes to the model with your next message.
- A sub-agent on a model on the same machine as the active one asks first, because the machine may not run both. Answer **Yes, and never ask again this session** if yours can.
- Alt+Shift+1…9 stops a running sub-agent; the panel below the input shows it.
- `solv --web-only` quits by itself after 30 minutes with no browser open while it waits for you (setting `web_idle_minutes`, 0 = never). It never quits during a turn or while a sub-agent runs or has a result waiting. The conversation stays saved: `solv --resume` opens it again.
- Web UI: a **Settings** window (☰ → All settings…) with tabs for models, servers, behaviour, safety, web search, and help & updates. Add, edit and remove your own models; remove servers; add a server or change a key through the setup steps. API keys never show. **Restart solv** (for `--web-only`) quits and starts again with the same conversation so saved settings apply. A few technical settings stay in `settings.json` only.
- **Memory.** Ask solv to remember something, globally (every workspace, next to `solv.exe`) or for this workspace (`<workspace>/.solv/memory`); when you don't say which, it asks. `MEMORY.md` is the index; memories are in small files (`memory_file_tokens`, default 1000), and the model reads one only when its title fits the task. Same title = update; "forget" deletes. Settings `memory` and `memory_file_tokens`, also in the web Settings window.
- Web UI: file links and file paths in answers open the file in a viewer in the page (formatted Markdown, coloured code). Only workspace files; `.solv/.ignore` applies.
- Web UI: a long message no longer reaches past the chat column; scrollbars are dark.
- Web UI: **Quit** moved from the top bar to the bottom of the ☰ menu.
- Web UI: a **☰** menu has every command as a button, in plain words, with small windows to type or pick values (saved conversations, thinking level, setup, folders). The model's questions with options (`ask_user_question`) show as buttons, and the model's latest thought line shows next to the busy timer.
- Completion for `/sub-agents` (on, off), `/update` (nightly) and `/revoke` (the numbered allowed actions, with what each one is).
- Web UI: an **Agents** button opens a side panel with one tab per sub-agent: its task, the tool it runs, a **Stop** button and its live log. It works from a phone or another computer too.
- `/sub-agents on|off` (setting `sub_agents`) turns sub-agents off and on. Off, the model does not see the `spawn_agent` tool at all.
- Live sub-agent logs: Alt+1…9 (or `/agent-log <number>`) opens a sub-agent's tool calls, results and answer in a new console window that follows them as they happen. `/agent-log` lists the logs. solv deletes them at exit unless `enable_logging` is on.
- `/model` (or a model picked in `/setup`) while sub-agents run waits until they finish, then switches; solv tells you both times.
- When a sub-agent starts, solv asks once whether it may do things that need your approval (edits, risky commands); **a** allows it for every sub-agent this session. This never covers writing a global skill, a shell command the classifier refused, or a shell command after a refused path. In Auto mode without a `classifier_model`, a sub-agent's shell commands that need a check are refused. A running sub-agent never asks you anything: what you did not allow, and questions, come back as proposals that the main model asks you about.

### Removed
- The `role` field of a model in `user_models`. Nothing used it; old settings files that have it still load.

### Fixed
- A finished sub-agent could stay in the terminal's agent line and the web Agents panel: when its clean-up failed (it also gave no result), or when two status updates arrived in the wrong order.
- The web page's Quit window said the conversation is not saved. It is saved after every answer; the window now says so.
- Two shell commands that run at the same time no longer save their long output to the same `.solv/temp` file.

## [0.15.0] - 2026-11-18

### Added
- `solv --update nightly` and `/update nightly` install the newest test build. The normal update and the start-up check still offer only releases.
- Searches (`grep`, `glob`, `list_dir`, `@` completion) skip what your project's ignore files list: `.gitignore`, Plastic SCM / Unity Version Control `ignore.conf`, `.p4ignore`, `.tfignore`, `.hgignore`, `.bzrignore`, Fossil `ignore-glob`, `.ignore`, `.rgignore`. In a Unity project, searches no longer walk `Library`; a glob that took about 3 s now takes about 0.3 s. Search results name the folders they skipped, and the model can still search one by giving it as the path.
- Optional `.solv/.ignore` (in the workspace, or next to the program for all projects) blocks folders or files from the model: hidden from searches and refused by every file tool, for reading and writing. `run_shell` is not blocked.

### Changed
- `shell_judge_model` is now `classifier_model`. The old name still works when the new one is empty, with a warning at start. Texts say "classifier" instead of "judge".
- `classifier_model` set to a different model (for example a small one on another server) now also writes session titles, checks all shell commands of one reply at the same time, and is loaded in the background at start. If it is not found or fails, solv warns once and uses the session model.
- The model is asked to request independent reads and searches in one reply, and OpenAI-style servers get `parallel_tool_calls`, so answers take fewer steps. Turn it off with `batch_tool_calls`, or per model with `parallel_tool_calls` in `user_models`. A server that rejects the field gets it turned off for that model until restart.
- `glob` with a fixed folder at the start of the pattern (`Assets/**/*.cs`) only walks that folder.
- With an ignore file in the workspace, the built-in skip list (`bin`, `obj`, `node_modules`, …) no longer applies; only `.git`, `.hg`, `.svn`, `.plastic` and `.solv` are always skipped.
- Tool calls now show live in a small window above the input. When the run ends, the conversation keeps one line, such as `● read 3 files · searched 2 patterns · 1 failed`. Edit and create diffs and delete calls still show in full. Ctrl+O prints the last tool run in full.
- `ask_user_question` shows a picker above the input: ↑/↓ or a number to choose, Space to tick in multi-select, "Type something…" for your own answer, Esc to skip. The raw tool-call line is gone, and the conversation keeps the question and your answer.
- The output re-flows when you resize the terminal window. The last 200 blocks are drawn again at the new width.
- The input box shows the workspace folder and the git branch at the right end of its top line.
- The footer shows context use as a bar (`▰▰▰▱▱▱▱▱▱▱ 31%`). The stats line after an answer still has the full numbers.
- Your message in the conversation has one rule above it, not one above and one below.
- The input line wraps at word boundaries: a word that does not fit moves to the next line instead of being cut. A word longer than the line is still split.
- In test builds (nightly, dev), the stats line after an answer shows the model steps and where the time went: `4 steps · 7 tools · model 10.1 s · tool time 0.8 s`, plus `check …` when the shell judge ran. With `enable_logging`, the log gets the same numbers per turn, including tool calls per step and the time per tool.

### Fixed

- The shell judge now shows its reason when the model writes it on the line after ALLOW or ASK, instead of "judge is not sure".

## [0.14.3] - 2026-11-16

### Changed
- Inside herdr, solv no longer rings its own bell. herdr already notifies you, so you got two.
- The built-in `solv-guide` skill knows every command, input feature (`@` mentions, `!command`) and setting. Ask the model "how do I…" about solv, or what a setting does and what may not go in `settings.json` (API keys).

## [0.14.2] - 2026-11-16

### Added
- `/auto-compact on|off|reset` turns auto-compaction on or off for the current model. The choice is saved per model and overrides the `auto_compact` setting. `reset` goes back to that setting.
- `@` mentions: type `@` and a workspace path (Tab completes it), and the file goes to the model with your message.
- `!command` runs a shell command yourself, without the model and without asking. The output goes to the model with your next message. Plan mode refuses it.
- `/export [file]` saves the conversation as Markdown in the workspace.
- The terminal bell rings when a turn ends or a prompt waits, if 30 seconds passed since your last input. Change or turn it off with the new setting `notify_after_seconds`.
- Built-in skill `init`: `/init` makes the model explore the workspace and write a short `AGENTS.md`. An existing file is not replaced without asking.

### Fixed
- The "Compacted X -> Y tokens" line now ends at the same size the footer shows. Before, Y was far too high (for example 45k when the context held 16k).

## [0.14.1] - 2026-11-16

### Added
- The footer under the input shows the thinking setting for the current model, next to the mode (`think: default`, `think: off`, `think: high`, …). The browser shows it in the header. `default` means the harness sends no setting and the server decides.

### Changed
- One message now allows at most 200 model replies, down from 1000. A model stuck in a loop stops sooner. At the limit, the model gives a final answer with what it found. Type "continue" to go on.
- Auto mode asks less often for ordinary commands inside the workspace. The shell judge now rates only the command itself. It no longer counts other steps of your request against the command, or the order in which the model works.

### Fixed
- Pressing Esc during a long task no longer makes the model forget the task. Before, Esc removed the whole turn from the conversation, your request included, while the files it changed stayed changed. Now the work so far stays, and the model is told that you stopped it. Type "continue" to go on.
- Switching models with `/model` no longer sends the earlier model's reasoning to the new model. Small models (for example LFM2.5) read it as their own and started writing plans as JSON instead of calling tools. The conversation itself is kept.
- The shell judge no longer gives "judge reply was cut off" so often with models that always think (for example LFM2.5). Its reply limit is now 2048 tokens instead of 512.
- A tool call with broken arguments (for example a raw line break inside a file's content) no longer breaks the rest of the session with "HTTP 500: Failed to parse tool call arguments as JSON" on llama.cpp. The model still gets the error and can retry.

### Known issues
- Some small models (for example LFM2.5-8B-A1B) cannot sustain long agentic loops. After many tool calls they write plans as JSON instead of calling tools, and keep doing it. Keep sessions short, and start a new one when this happens. See Exceptions in the README.

## [0.14.0] - 2026-11-14

### Added
- Steering: a message you send while the model works now reaches it after the current tool calls finish, so you can correct it mid-task. If the model answers without calling tools, the message is sent after the answer, as before. Commands (`/…`) still wait for the turn to end. Works in the terminal and the browser.
- `/btw <question>`: ask a side question without adding it to the conversation. It works while the model works too, after its current tool calls. The answer stays above the input (16 rows; Ctrl+O shows all of a longer one) until you press Ctrl+X or send your next message, then it moves into the scrollback. In the browser it has a × button.
- Web UI: `?` in the empty text box lists the page's keys, like `?` in the terminal.

## [0.13.0] - 2026-11-14

### Added
- Auto mode: a judge model checks shell commands that are not plainly read-only. Commands it allows run without a prompt; risky or unclear ones still ask, and the prompt shows the judge's reason. The new setting `shell_judge_model` picks the judge (empty = the session model, `off` = ask every time).
- Setting `default_session_mode`: the session mode solv starts in (`Manual`, `Plan`, `Edit` or `Auto`, the default). `Full` cannot be saved; it starts in Auto with a warning.
- After an update, solv says "Updated to x.y.z" once at start. The new `/changelog` command shows what changed since the version you had.

### Changed
- A large `max_tokens` (for example the 28672 that Qwen recommends) no longer halves the usable context. solv keeps at most 1/8 of the context free for the answer and lowers `max_tokens` on a request when the conversation leaves less room. A 65k model with `max_tokens` 28672 now compacts at about 51k, not 32k.
- `compact_at` above the usable context now applies, up to the context minus 5 % and 1/16 for the answer. Before, it was ignored.
- Skill descriptions are sent whole when the model's context has room. On a small context with many skills, long descriptions are shortened to their first sentence and their "Use when…" sentence, so the model still knows when to use them. If that is not enough, the longest skills are left out of the list; `/skills` names them, and `/<skill-name>` still loads them.
- A skill description over 1024 characters no longer gives a warning at start; `/skills` lists it instead.

## [0.12.0] - 2026-11-13

### Added
- Sessions are saved after every answer to `.solv/history/`. Continue one later with `solv --resume <id>` (or `--continue` for the most recent); `solv --resume` lists them. In a session, `/resume` and `/continue` switch. A resumed session shows the earlier conversation on screen and in the browser. The model writes a short title for each session.
- Inside herdr, solv tells herdr how to resume the session. When the herdr server restarts, the pane reopens in the same session (needs `solv` on your PATH).
- A new built-in skill, `handoff`: the model writes a handoff document of the conversation to the workspace, so a fresh session can continue the work. Type `/handoff`, optionally followed by what the next session is for. It replaces an existing `HANDOFF.md`. When solv starts in a workspace with a `HANDOFF.md`, it adds the file to the context and tells you the file is now safe to delete. A resumed session does not load it again.
- Setting `cleanup_period_days` (default 30): saved sessions and log files older than this are deleted at start. `0` keeps them forever.

### Changed
- Log files are now kept for `cleanup_period_days` (30 days by default) instead of the last 20 sessions.
- `/reset`, `/clear` and `/set-workspace` start a new session id; the old conversation stays saved.
- The release zips now hold the main README instead of the testers' guide.
- Quitting (`/exit`, Ctrl+D, the browser's Quit button) now ends the session cleanly and shows the command to resume it. Inside herdr, the agent is released only when you quit, not when the pane is killed.

## [0.11.1] - 2026-11-09

### Added
- Two built-in skills ship with solv: `solv-guide` (the model can answer questions about solv itself) and `skill-creator` (the model can write and improve skills for you). A skill of yours with the same name replaces them.
- A skill the model creates, edits or deletes is available at once, without `/reset`. If the new skill file is broken, the model sees the warning and can fix it.
- The model may write skills in `.solv/skills/` next to the program (global skills). It always asks first, in every session mode, and "always" does not cover it. The prompt shows the full skill text.

### Changed
- `read_file` now opens PDF, Word, Excel and OpenDocument files up to 200 MB (was 50 MB). Text files stay at 50 MB.
- In Auto mode, `ls`, `dir`, `gci` and read-only `git` commands run without asking only when their paths stay inside the workspace. Paths outside it, drives, `env:`, network paths and `git diff --no-index` now ask first.
- The file tools no longer change anything inside `.git` (except in Full mode). Use git commands instead.
- `web_fetch` asks first in Manual and Plan mode.
- The `.solv` folder next to the program is limited to your user account at every start (Windows: only you and SYSTEM).
- The file tools never touch the program's `.solv` folder except `skills/` and `temp/`, even when the workspace contains it.
- An HTTP redirect from a model server is no longer followed, so an API key is never sent to another address.

### Fixed
- Security: a crafted file or web page could make the model run commands or read files outside the workspace in Auto mode without asking. Update if you use Auto mode.
- A malformed or very large `.docx`, `.odt` or `.xlsx` could crash solv or use gigabytes of memory. Such files now give an error.
- `run_shell` now stops at its timeout even when the command leaves a background process running.
- A request that times out now says so and suggests raising `request_timeout`, instead of "Action canceled". An unexpected server reply no longer crashes solv.
- Anthropic "overloaded" answers (529) are retried like rate limits.
- After a failed or cancelled turn, the context usage no longer counts the removed messages.
- `read_file` past the end of a file now says so instead of returning nothing.
- `--kill` only sends the web token to this computer and only stops a process that is solv.
- The web UI cannot be shown inside a frame of another page.
- The PATH line added to your shell profile on Linux and macOS is quoted.

## [0.11.0] - 2026-11-09

### Added
- `read_file` and drag and drop now read the text of PDF, Word (`.docx`), Excel (`.xlsx`) and OpenDocument (`.odt`, `.ods`) files. Scanned PDFs (images only) and old `.doc`/`.xls` files are not supported.

### Changed
- `read_file` refuses binary files with an error instead of returning unreadable text.
- Text files that are not UTF-8 (for example Windows-1252) are now read instead of refused; characters that cannot be decoded show as `�`. UTF-16 files with a byte order mark also work when dropped.
- The program file is larger (about 18 MB instead of 12 MB on Windows) because of the PDF reader.

## [0.10.1] - 2026-11-08

### Fixed

- `--update` and `/update` download through the GitHub API, so they work when the github.com website fails (0.10.0 stopped with "504 Gateway Time-out"). If the update still fails, the message now names the file and the reason instead of "cannot reach GitHub".

## [0.10.0] - 2026-11-08

### Added

- New `--update` argument: it checks GitHub for a newer release, downloads it, checks its SHA-256 and replaces the `solv` binary you ran. It says "Solv is up-to-date" when there is nothing newer. On Windows the old exe is kept as `solv.exe.old` and deleted on the next start.
- At start, solv tells you when a newer release is available; install it with the new `/update` command. Turn the check off with `check_for_updates: false`.
- `--update` and `/update` add the solv folder to your PATH when it is not there yet (for example after a manual unzip).

## [0.9.0] - 2026-11-08

### Added

- First-start setup: with no `settings.json`, the harness finds a local model server (or tests the address you type), or takes a Gemini, Claude or OpenAI API key, then lets you pick a model. Run it again with `/setup` or `--setup`; `/setup local|gemini|claude|openai` goes straight to one. The first start also asks about session logs, full tool results, reasoning and a web search server; later, `/setup preferences` and `/setup search` ask only those.
- API keys typed in the setup (terminal or browser) are hidden while you type and saved in `.solv/.credentials`, readable only by you. A key can also come from a password manager with the new `key_command` setting. The environment variable still wins.
- One-command install and update: `install.ps1` (Windows) and `install.sh` (Linux, macOS) in the public repo. See the README.
- New `--version` argument: it shows the version and exits, even when `settings.json` is broken.
- With `enable_logging` on, each session writes a log file with stack traces and a transcript of prompts, tool calls, results and errors to `.solv/logs/` next to the exe. The last 20 sessions are kept.
- Confirm prompts accept `a` (always): the tool runs without asking for the rest of the session. For `run_shell`, `a` covers
  only that exact command. `/approvals` lists them, `/revoke` asks again, `/reset` clears them. The browser has an
  **Always this session** button.
- The model now knows the session mode from the start, and gets a short note with your next message when you change it.
- A warning when an answer is cut off at the token limit (`max_tokens`); the model is told with your next message.
- If the model calls the same tool with the same arguments 3 times in a row, the third call is skipped and the model is
  told to change approach.

### Fixed

- Starting `solv` from a folder you cannot write to (such as `C:\Program Files`) no longer stops with "cannot create
  settings.json". The harness then keeps its settings, keys, logs and history in `.solv` in your home folder.
- A model reply with a tool call that has no name or no arguments no longer crashes the harness. A call with no name shows a `Bad response` error, and the session continues.
- API keys are hidden from the model. Shell commands no longer see the key variables, and a loaded key that shows up in a tool result or the log becomes `[hidden]`. A command can still read a key from the file where you stored it.
- `read_file` on a file with one very long line (minified code, one-line JSON) no longer returns the whole line. The line is cut at the read limit, with a note.

### Changed

- `/skills` shows a tidier list: one line per skill, grouped under its skills folder, `*` marks a loaded skill, and long descriptions are cut to fit the terminal width.
- **Auto mode asks before shell commands**, except plainly read-only ones (`git status`, `git diff`, `git log`, `ls`, `dir`,
  `pwd`, …). Builds and tests ask too, because they run code from the workspace.
- `web_search` is no longer offered to the model when no search server is set (empty `search_providers`, or no endpoint).
- The model gets short file-tool guidance: read before editing, prefer `edit_file`, find files with `glob` / `list_dir`.
- The Windows download is now a native binary: smaller (about 11 MB instead of 17 MB).
- `enable_logging` no longer prints log messages to the console.
- The first start now creates an empty `.solv/skills` folder next to the exe, so you can see where global skills go.
- New `settings.json` files include a `Local` backend at `http://localhost:11434/`.
- Defaults: `web_search` uses 4get at `http://localhost:8888` when `search_providers` is left out, and `system_prompt` is no longer empty.

## [0.8.1] - 2026-11-05

### Changed

- Skill descriptions are now cut at 1024 characters instead of 200, so long descriptions keep their trigger phrases. Long descriptions use more of the context on every request.

## [0.8.0] - 2026-11-05

### Added

- New `glob` tool: the model finds files by name pattern, such as `**/*.cs`, newest first.
- New `web_fetch` tool: the model reads one public web page as text. It refuses local and private addresses, and it does not use a system proxy.
- New `ask_user_question` tool: the model asks you one question with 2 to 4 options and continues the same turn with your answer. Type `skip` to skip it, also in the browser.
- Skills: add a folder with a `SKILL.md` file, and the model loads its instructions when they fit your request. Type `/<skill-name>` to load one yourself, and `/skills` to list them.

### Changed

- **The program is now `solv` (`solv.exe` on Windows), and the harness folder is now `.solv` instead of `.slvh`.** Rename your `.slvh` folder next to the program to keep your settings. You can delete `.slvh` folders in your workspaces.
- After a file tool refuses a path outside the workspace, `run_shell` asks for confirmation until your next message, even in Auto mode.
- The model is now told not to work around a refused path with `run_shell`.
- Plan mode no longer saves long `run_shell` or `web_fetch` output to `.solv/temp/`.
- Long output is no longer saved when `.solv` or `.solv/temp` in the workspace is a link, because the file would land outside the workspace.

## [0.7.1] - 2026-11-04

### Fixed

- Local models that are not loaded yet no longer run with the wrong context size. Your first message now loads the model with a tiny request, then reads its context size and details. `/model` alone does not load anything, and cloud models are not affected.
- The context numbers stay hidden until the model details are known, so the footer and `/context` no longer show a wrong size or the previous model's size.

## [0.7.0] - 2026-11-04

### Added
- Image input. Put the path of a png, jpg, webp or gif in your message (absolute paths with spaces work without quotes; also quoted, with `~`, relative to the workspace, or a `file://` link), paste an image with Ctrl+V / Alt+V, or drop a file on the terminal. The model sees the image when it has vision. Works with local servers, Gemini, Claude and OpenAI.
- Web UI: 📎, drag and drop and Ctrl+V on the page attach images (and text files). Images show as chips with a thumbnail, and as a thumbnail in the sent message.
- `vision` setting per model in `user_models` to turn image input on or off. Without it the harness uses what the server reports, and sends the image when that is unknown.
- Limits: 5 images per message, 5 MB each, 14 MB per request, and the last 5 images stay in the conversation. Older images become a text note ("[image removed: …]"). Compaction also removes old images.
- The release zip includes `settings.example.jsonc`: every setting with made-up values and a comment on what it does and why. It is a reference to copy from, not a file the harness reads.
- Rate limits and busy servers: when a server answers HTTP 429 or 503, the harness waits and tries again up to 3 times. The busy line shows "Rate limited, waiting…" or "Server busy, waiting…", and Esc stops the wait. A daily quota or a wait over 60 seconds gives a plain message at once ("Free-tier limit reached" on a free tier).

## [0.6.3] - 2026-11-01

### Changed
- `/model` with more than one backend first lists the backends; pick one to see its models. Before, a long model list hid the last backends (for example OpenAI).

### Fixed
- Gemini and Gemma models no longer fail with `HTTP 400: Value is not a string: null` on the second message.

## [0.6.2] - 2026-10-31

### Changed
- `/clear` now also clears the screen, in the terminal and on the web page, and shows the session info again at the top. `/reset` only forgets the conversation; the screen stays.

## [0.6.1] - 2026-10-31

### Fixed
- `slvh --help` shows the help at once; before, it waited for all model servers to answer.

## [0.6.0] - 2026-10-31

### Added
- **Web UI.** `slvh --web` shows the same session as a web page: on this computer, a laptop on the LAN, or the phone over Tailscale. Type, allow or deny tools, and stop a turn from the terminal or the browser. The page has a model and a mode list. `/web` shows the address with its token; `/web open` opens it. New settings `web_bind` (default `127.0.0.1`, this computer only) and `web_port` (default `8787`). Several harnesses can run at once, one address each. See the README section "Web UI" for the one-time Windows setup for LAN access.
- **Background web sessions.** `slvh --web-only` starts a session hidden in the background and opens it in the browser. `slvh --list-sessions` lists the running web sessions with their addresses; `slvh --kill <id>` stops one. The page has a **Quit** button (with a confirmation) that stops the session.
- **Attach text and code files.** Drop a file on the terminal (or on the web page, or use 📎 there): it shows as a short `[name · n lines]` token or chip, and the model gets the whole file as a code block. Your message in the chat shows only the first 12 lines of each file. Text files up to 256 KB.
- **Start the web UI later.** `/web start` starts the web UI in a session that started without `--web`; the page shows the session from its start. `/web open` starts it too when it is off.
- **Logo.** The welcome box shows a small cat logo next to the model, endpoint, workspace and mode, in the terminal and on the web page.

### Changed
- **Web UI sign-in.** The browser cookie now holds a value made for one address (port and path), not the token, and lasts 30 days. Other servers on `localhost` no longer receive it. Open the address with `?t=` once more after the update.
- **Web UI with redirected output.** `slvh --web > out.txt` takes messages and `y`/`n` approvals from the terminal too, not only from the browser.

### Fixed
- An old browser tab now shows a new session on the same address from its start; before, it missed the first messages.
- Long sessions use less memory: the web history keeps at most 8 MB, and a browser that stops reading is disconnected (it reconnects and catches up).
- `--list-sessions` no longer removes a running session when its file is locked for a moment (for example by antivirus). On Linux, a clock change no longer removes a running session.
- Messages with attached files sent from the browser no longer go into `history.txt`.
- `--kill` no longer reports "Stopped" for a session it could not check.
- The web token file and the hidden-session log are readable only by you (Linux, macOS).
- A hidden session on Linux and macOS ignores the hang-up signal when its terminal closes.
- Opening the address without the last `/` and with `?t=` now signs in; before, it answered "Not signed in".
- The web address on `localhost` refuses requests from other computers.
- A browser answer to an old, cancelled approval can no longer answer the next one.
- `/workspace <path>` + Enter now sets the path you typed. Before, Enter took the first subfolder from the list. To pick a subfolder, choose it with ↑/↓ (or Tab).

### Known issues
- The web UI uses plain HTTP. On the LAN, someone on the same network could read the token. Use it on networks you trust, or over Tailscale.

## [0.5.1] - 2026-10-30

### Changed
- Automatic compaction starts later: at 95 % of the usable context (was 80 %). A 65k model now compacts at about 59k, not 49k.

### Fixed
- The "Compacted X -> Y tokens" line now starts from the real context size reported by the server. Before, it showed a low estimate (for example 19k when the context held 49k).

## [0.5.0] - 2026-10-29

### Added
- **Context compaction.** When the conversation reaches 80 % of the usable context (or `compact_at`, if lower), the harness shrinks old tool results to one-line notes and, if that is not enough, summarizes the older turns into one message. The last 2 turns stay as they are. A part too large for one summary request is summarized in chunks; if a request fails, the oldest turns are dropped with a note. "Conversation too long — use /reset" appears when even that does not help. Inside one long turn (many tool calls after a single message), the older steps are summarized into that message and the last rounds stay.
- `/compact [focus]` compacts now; the optional focus text tells the summary what to keep. Esc cancels it and keeps the history. `/context` shows used, budget, trigger and tokens by part.
- When the server answers "context too long" (OpenAI, Claude, Gemini, llama.cpp, vLLM), the harness compacts and retries once. If that fails after tool work, the turn is kept (no rollback) and the error points to `/compact` or `/reset`.
- New settings `compact_at` (global, per backend, per model) and `auto_compact`. Use `compact_at` to cap the prompt size and cost on cloud models.
- A newly created `settings.json` lists the Gemini, Claude and OpenAI backends with `compact_at: 150000`. A key that is not set gives a warning at start; delete the backends you do not use. Existing files stay as they are.
- When one step's tool results are too large to keep or summarize, compaction turns all tool results (also the current turn's) into one-line notes, so the session does not get stuck on the same "context full" error. A single tool result that does not fit the free context (or is over half of it per step) is replaced by an error that asks the model for a smaller part. The "Context N % full" line now counts the new messages too.
- The busy line shows "Compacting" during the summary; an info line shows the size before and after. The summary request counts in `/cost`.

### Changed
- `web_search` now sends a User-Agent (`SolventiusHarness`) with its requests. Search backends that reject or filter requests without one (e.g. a self-hosted 4get with bot protection enabled) now work.

### Fixed
- The context size in the footer now updates after `/clear`, `/reset` and a compaction. It shows an estimate until the next model response.

## [0.4.0] - 2026-10-20

### Added
- **New input line**: arrows, Backspace and editing now work on macOS and Linux too, also on wrapped and multi-line messages. The input stays at the bottom with a status line (mode, model, server, context used); type the next message while the model works (it is queued).
- **Command completion**: `/` opens a menu of commands, then their values (models, modes, thinking levels, folders); Tab completes.
- **Keyboard shortcuts** like Claude Code: Shift+Tab switches the mode, Esc stops an answer, ↑/↓ and Ctrl+R for history (saved between runs), Ctrl+A/E, Ctrl+W/U/K, Ctrl+_ to undo, Alt+arrows, `\` + Enter for a new line, `?` lists them.
- **Safe paste**: pasted text with line breaks or tabs stays in the input until you press Enter, also when the terminal pastes very fast.
- **Paste an image** with Ctrl+V or Alt+V: a screenshot or copied image file is saved and its path is typed into the message (ready for image support).

### Changed
- The prompt is now `>>` in the colour of the session mode; mode, model and server moved to the status line under the input. Sent messages still show `Mode · model >>` above the answer.

### Fixed
- Shell commands run by the assistant no longer read from your keyboard (a command waiting for input gets end-of-input instead of hanging).
- `git` commands run by the assistant fail at once instead of waiting for a password or passphrase nobody can type.
- File tools no longer follow symbolic links out of the workspace (except in Full mode), and `grep` skips linked files. Paths typed with different upper/lower case still work on Windows and macOS.
- In Full mode, `delete` now refuses any folder that contains the workspace (e.g. `..`), not just the workspace itself.
- The cursor and the input line no longer flicker while the assistant's reply streams in.
- The cursor no longer blinks on and off while the "working" spinner turns.

### Known issues
- Making the window narrower while the input is shown can leave a few stray lines on terminals that don't re-wrap text on resize (most do: Terminal, iTerm2, Windows Terminal, VS Code).
- On macOS and Linux, a command that asks for a password straight from the terminal (`sudo`, `ssh`) competes with the input line for your keys. Don't type a password while the assistant runs such a command; press Esc to stop it.

## [0.3.1] - 2026-10-19

### Added
- **OpenAI models** (GPT-5, o-series, GPT-4.1): add `https://api.openai.com/v1/` as a backend with `api_key_env`. Only chat models show in `/model`, `/thinking` sets the reasoning effort, and the model's reasoning is kept between tool calls. Uses OpenAI's Responses API; nothing is stored on OpenAI's side (`store: false`).
- **LM Studio backend** (0.4.8 or newer): detected automatically, or set `type: "lmstudio"`. `/model` lists its chat models with tool, vision and thinking support. The context size comes from the loaded model. `/thinking low|medium|high` sets the reasoning effort.

### Known issues
- LM Studio: `/thinking off` does not turn thinking off on models that think by default; the model's own setting applies.

### Changed
- The input prompt shows the active model instead of the backend, e.g. `Auto · qwen3-8b >>`. `/model` still shows the backend.
- The default session mode is now **Auto** (was **Edit**): the assistant creates, edits and deletes files and runs commands without asking — file tools still stay inside the workspace. Start more careful with `/session-mode Edit` or `/session-mode Manual`.

## [0.3.0] - 2026-10-19

### Added
- **Gemini and Claude (Anthropic) models:** add them as `backends` with an `api_key_env`; their models show up in `/model` with the right context size, and `/thinking` sets their thinking effort. Claude uses its own API (prompt caching on), Gemini its OpenAI-compatible one. Not yet: retry when a free-tier limit is hit.
- `/cost` command: tokens used this session per model, and the provider's cost page (Claude Console, Google AI Studio) opened in your browser.
- Global instructions: an `AGENTS.md` in the `.slvh` folder next to the harness applies to every project. The project `AGENTS.md` still wins when they disagree.
- **Backends:** list your model servers under `backends` in `settings.json`; the harness detects the server type (llama-swap, llama.cpp, Ollama, vLLM, NInfer) and lists its models in `/model`, with the context size read from the server. `user_models` is now optional and only overrides values or adds models no server lists.
- `/thinking` command: turn a model's thinking on or off, or set its thinking level (for example `low` or `xhigh`). The choice is saved per model.

### Changed
- The input prompt shows where your message goes, e.g. `Edit · home (LlamaSwap) >>`; `/model` shows the current model below the list.
- `/thinking` knows the valid levels of Claude (from the API) and Gemini models, lists them, and refuses a level the model does not have. `/thinking off` on a Claude model that always thinks no longer fails every message: one warning, then the model's default.
- `read_file` returns at most about an eighth of the model's context (4,000–60,000 characters) and says where to read on (`start_line`), so one big file no longer fills a small context.
- On models with 32k context or less, `grep` shows 40 matches instead of 80 and `run_shell` 4,000 characters instead of 8,000.
- The `AGENTS.md` budget is now about 10% of the context, at most 40,000 characters (it was about half the context, which on 1M-token cloud models meant up to 2M characters in every request).
- `/model` now remembers your pick: the next start uses the last model you picked. If that model is not available at start (server down), you get a warning and the saved choice is kept.
- **`settings.json` moved into the `.slvh` folder next to the harness program** (`<folder>/.slvh/settings.json`). A `settings.json` next to the program is no longer read: move your file into `.slvh` by hand, otherwise a new default file is created there.
- **The harness folder is now `.slvh` instead of `.harness`.** Long shell output is saved in `.slvh/temp/` in the workspace. You can delete the old `.harness` folder.
- `settings.json` has a new layout: your settings go under `user_settings`, and the model list is now `user_models`. An old-style file is renamed to `settings.json.old` and a new default file is created; copy your models and options from the old file into the new one.

### Fixed
- Windows: an API key variable set after the terminal (or herdr) was started is now found — the harness also reads it from your user and system environment settings. A missing key now gives one warning instead of two.
- An API key set for a local model server was also sent to the web search server; tools now use their own connection without it.
- A backend or model address without `http://` (e.g. `localhost:8080`) crashed the start; it is now skipped with a warning.
- Warnings found at start (missing API key variable, server not answering, …) were wiped by the screen clear; they now show after it.
- The stats line after an answer now shows prompt, cached and context use for cloud models (Claude, Gemini) and for local servers that send no llama.cpp timings (vLLM, Ollama); it is read from the token counts the server returns.
- herdr: a harness restarted in the same pane shows up in the agents list again (its state reports were ignored after the first run).
- The app starts even when `settings.json` has no models; it shows an error instead of closing.
- A default model that isn't in the model list, or a model with a broken endpoint, shows an error instead of crashing on the first message.

## [0.2.1] - 2026-10-13

### Changed

- Licence is now freeware: free to use at home or at work, share the unchanged zip for free. No selling, no modifying. The new `LICENSE` is in every zip.

## [0.2.0] - 2026-10-12

First public demo build.

### Added

- Terminal chat with any OpenAI-compatible model server (llama.cpp, llama-swap, Ollama, LM Studio, ...).
- Tools: `read_file`, `list_dir`, `grep`, `create_file`, `edit_file`, `delete_file_or_folder`, `run_shell`, `web_search`.
- File tools limited to one workspace folder.
- Session modes `Manual`, `Plan`, `Edit` (default), `Auto`, `Full`, which decide when it asks before acting.
- Confirmation box that shows exactly what a delete or command will do.
- `AGENTS.md` in the workspace is added to the model's instructions.
- Web search through 4get or SearXNG (optional).
- Stats line per turn: time, tools, tokens per second, context use.
- `--selftest` checks that the binary works on your system.
- State reporting to [herdr](https://herdr.dev) when running in a herdr pane.
- Self-contained builds for Windows x64, Linux x64 (glibc and musl), macOS arm64 and x64. No .NET install needed.

### Known issues

- Local or self-hosted models only. Cloud APIs with keys are not supported yet.
- No automatic context management. Use `/reset` before the context line turns red.
- Large files are read in full. Ask for a line range on big files.
- `web_search` fails with an error when no search provider is configured.
- Models without tool calling can only chat.
- macOS builds are untested.

[0.2.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.2.0
[0.2.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.2.1
[0.3.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.3.0
[0.3.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.3.1
[0.4.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.4.0
[0.5.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.5.0
[0.5.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.5.1
[0.6.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.6.0
[0.6.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.6.1
[0.6.2]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.6.2
[0.6.3]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.6.3
[0.7.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.7.0
[0.7.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.7.1
[0.8.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.8.0
[0.8.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.8.1
[0.9.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.9.0
[0.10.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.10.0
[0.10.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.10.1
[0.11.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.11.0
[0.11.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.11.1
[0.12.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.12.0
[0.13.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.13.0
[0.14.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.14.0
[0.14.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.14.1
[0.14.2]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.14.2
[0.14.3]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.14.3
[0.15.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.15.0
[0.16.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.0
[0.16.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.1
[0.16.2]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.2
[0.16.3]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.3
[0.16.4]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.4
[0.16.6]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.16.6
[0.17.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.17.0
[0.18.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.18.0
[0.19.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.19.0
[0.19.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.19.1
[0.20.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.20.0
[0.20.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.20.1
[0.21.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.0
[0.21.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.1
[0.21.2]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.2
[0.21.3]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.3
[0.21.4]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.4
[0.21.5]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.21.5
[0.22.0]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.22.0
[0.22.1]: https://github.com/jovianindustries/solventius-harness/releases/tag/v0.22.1
