# SolventiusHarness — development notes

For people working on the harness itself. Using it: see `README.md`. Goals, roadmap and decisions: `plan.md`.

## Architecture

- Tools: one `ITool` class per tool in `Tools/`, registered in the explicit list in `Program.cs` (no reflection — the build is trimmed).
  Arguments are read through `ToolArgs` (`String`, `OptionalString`, `Int`, `Bool`, then one `Error` check), never `args["x"]` directly.
  Each tool declares a `Risk` (`ReadOnly`, `Write`, `Destructive`); the loop decides allow / ask / block from the session mode (`SessionData.cs`).
  When it asks, the prompt text comes from the tool's optional `Describe(args, context)` (default interface method); `null` → `tool_name: {raw args}`.
- Loop: `AgenticLoop` — `ExecuteLoop` (input, Ctrl+C, whole-turn rollback) → `RunTurnAsync` (tool rounds, limit) → `SendAsync` (one HTTP request).
- System prompt (`AgenticLoop.BuildSystemPrompt`, rebuilt on every reset): `system_prompt` from settings + Environment (OS, shell, workspace)
  + the workspace's `AGENTS.md` (cut at 20k chars).
- UI and logging are separate interfaces: `IUserInterface` (`SpectreUi`, temporary until the TUI; `ConsoleUi` when output is redirected)
  for the user, `ILogger` for internal logs.
- Settings: `SettingsFile.LoadOrCreateAsync` — missing file → defaults written + warning; invalid or unreadable → error, exit code 1.
- Workspace root: normalised once in the `SessionData.WorkspaceRoot` setter (absolute, no trailing separator); everything else uses it as-is.
- Slash commands and CLI arguments: `CommandHandler` (two dictionaries, each entry = handler + help text).
- JSON uses source generation (`ProgramJsonContext`) — required by the trimmed publish.

## Response `timings` (llama-server)

`timings` is **not** part of the OpenAI API — llama-server adds it to every chat
completion. Other backends (e.g. NInfer behind `qwen3.8-27b-gwint`) may omit it, which is
why `ChatResponse.Timings` is nullable.

A request has two phases, and the fields split along them:

- **Prefill** — the server processes the prompt. All prompt tokens are computed in
  parallel, so it is fast per token.
- **Decode** — the model generates the reply one token at a time. Each token depends on
  the previous one, so it is slow per token.

### Prefill (prompt)

| Field | Meaning |
|---|---|
| `cache_n` | Prompt tokens reused from the KV cache — the start of this prompt matched the previous one, so they were not recomputed. |
| `prompt_n` | Prompt tokens actually processed this request (the part that did **not** hit the cache). Total prompt = `cache_n + prompt_n`. |
| `prompt_ms` | Time spent processing those `prompt_n` tokens, in milliseconds. |
| `prompt_per_token_ms` | `prompt_ms / prompt_n`. |
| `prompt_per_second` | Prefill speed: `prompt_n / (prompt_ms / 1000)`. |

### Decode (generation)

| Field | Meaning |
|---|---|
| `predicted_n` | Tokens generated, **including thinking** (`reasoning_content`). |
| `predicted_ms` | Time spent generating, in milliseconds. |
| `predicted_per_token_ms` | `predicted_ms / predicted_n`. |
| `predicted_per_second` | Decode speed: `predicted_n / (predicted_ms / 1000)`. |

### Speculative decoding (MTP)

Present only when the backend runs a draft model/head (`--spec-type draft-mtp`).

| Field | Meaning |
|---|---|
| `draft_n` | Tokens the MTP head proposed ahead of the main model (up to `--spec-draft-n-max` per step). |
| `draft_n_accepted` | Proposed tokens the main model verified and kept. Acceptance rate = `draft_n_accepted / draft_n`. |

Higher acceptance = faster decode, because each accepted draft is a token the main model
did not have to generate on its own.

## Reading the numbers

- **Cache is input-only.** It depends only on whether the new prompt starts with the same
  tokens as the last one. A different reply does not affect the next cache hit; changing
  anything early in the prompt (system prompt, tool definitions, old messages) does.
- **A few tokens are always recomputed.** Even on an identical prompt, `prompt_n` is ~4:
  the server re-evaluates the tail to get fresh logits for generation.
- **Short prompts can't measure prefill.** Fixed overhead dominates; use a prompt of
  thousands of tokens.
- **Acceptance is noisy.** At `temperature 1`, drafts are accepted probabilistically and
  the reply differs every run — treat a few percentage points of difference as noise.
  Predictable text (JSON, tool calls, code) drafts far better than prose.

### Measured on `qwen3.8-27b-living-room` (RTX 5080, 2026-09-29)

| Run | `cache_n` | `prompt_n` | `prompt_ms` | Decode | Acceptance |
|---|---:|---:|---:|---:|---:|
| 11k-token file, first time | 0 | 11,072 | 5,783 | 80 tok/s | 54.5% |
| Same prompt, repeated | 11,068 | 4 | 108 | ~80 tok/s | 59% |
| Short tool call | 277 | — | — | — | 89% (32/36) |

Prefill ≈ 1,914 tok/s vs decode ≈ 80 tok/s — about 24× faster per token. A cache hit cut
prefill from 5.8 s to 0.1 s.

## Related fields

- `usage.prompt_tokens` = `cache_n + prompt_n`; `usage.completion_tokens` = `predicted_n`.
- `usage.prompt_tokens_details.cached_tokens` = `cache_n` (the OpenAI-standard name for it).

## Build and run

`SolventiusHarness.slnx` holds both projects (harness + `tests/`), so VS Code / C# Dev Kit loads the tests too.

| What | Command (from the repo root) |
|---|---|
| Build everything | `dotnet build` |
| Run the harness | `dotnet run --project SolventiusHarness.csproj` |
| Run the tests | `dotnet test --project tests/SolventiusHarness.Tests` |

A running harness locks `bin/Debug/.../solv.exe`, so building fails with `MSB3027 … file is locked`. Close it, or
build somewhere else: `dotnet test --project tests/SolventiusHarness.Tests --artifacts-path <some temp folder>`.

## Tests

Three layers (see `plan.md` → How we work):

| Layer | What | When |
|---|---|---|
| Unit tests (`tests/`) | logic, on the dev machine | every change: `dotnet test --project tests/SolventiusHarness.Tests` |
| `--selftest` (`SelfTest.cs`, inside the exe) | the **published, trimmed** binary on the **tester's** machine: JSON under trimming, every tool once, safety rules, shell | after every publish, on each OS; ask testers for its output |
| `PROJECT-TESTING.md` | what needs a model or a person: tool use end to end, confirm prompts, UI | full pass at every iteration close; record it in its Runs table |

`--selftest`: handled first in `Program.Main` (before `settings.json` is loaded, so it still runs with a broken settings file);
each check gets its own temp workspace (`harness-selftest-<guid>`, deleted after); plain `Console` output; exit code 1 on any `FAIL`.
Add a check when something can break only in the published build or on a specific machine. `SelfTestTests` runs it inside `dotnet test`.

```
dotnet test --project tests/SolventiusHarness.Tests
```

- xUnit v3 on Microsoft.Testing.Platform (`global.json` opts `dotnet test` into it; .NET 10 SDK requires that).
- Separate project, never published: the main `.csproj` excludes `tests/**`, so test packages don't reach the exe.
- No model or network needed. `AgenticLoopTests` run the real loop against `FakeModelServer` (a local `HttpListener` that
  replays queued OpenAI-style responses and records every request) and `FakeUi` (scripted input, recorded output).
- Every test gets its own temp workspace (`TestWorkspace`, under `%TEMP%/harness-tests/`), deleted afterwards.
- `RunShellTests` run real PowerShell 5.1 / `/bin/sh` commands, so they cover the platform you run them on.
- `CommandHandlerTests` share `Environment.ExitCode`, so that class runs in a non-parallel collection.

| File | Covers |
|---|---|
| `PathRuleTests` | Write refusal inside `.git` (any segment, case, trailing dot; allowed in Full), Windows stream (`:`) and 8.3 short-name refusal, the app `.solv` closed except `skills/` and `temp/` |
| `OwnerOnlyTests` | `OwnerOnly.RestrictFolder`: a new or existing folder becomes owner-only (Windows ACL, Unix 700), idempotent |
| `UntrustedInputTests` | prompt-injection guard: result marker wrap / unwrap, web and MCP tools as sources, known URLs from text, the flag (first source kept, clear), a web result sets it and a declined one does not, sinks ask when flagged (non-read-only shell, new `web_fetch` URL, memory write in Edit), read-only shell does not, "always" from before the flag asks again, a new "always" counts until `/clear` or `/revoke`, Full warns, pre-approved sub-agent refused, resume sets it (saved flag or web calls) |
| `ConfigGuardTests` | the four watched files; without the flag a change is taken; with it the user is asked, "no" or no user puts the old text back (or removes a new file), "yes" keeps it once; solv's own saves (`/tools`, `SettingsFile.Saved`) are not asked; the note reaches the tool result; a resumed flagged session asks about the first change; Full keeps with a warning; an `app_state`-only change is not asked; a sub-agent's tool call does not check |
| `ShellAllowListTests` | read-only shell commands that run without asking in Auto (git status/diff/log/show, branch listing, ls/dir/pwd, version queries) and the ones that ask (chaining, pipes, redirects, `$(…)`, writes, builds) |
| `ClassifierTests` | Auto-mode shell classifier: old `shell_judge_model` key, second model (same as session, unknown → one warning), title request (first request + start of reply, cut), reply parsing (only `ALLOW` allows; empty, unclear, think-only replies ask), the request it sends (prompt, command in `<command>` tags, user request cut to length, no tools), `off` |
| `OutputRepeatGuardTests` | same `run_shell` output 4 times in a row → stuck (numbers ignored, short outputs and other tools skipped, other tools in between keep the count, a different output or `Reset` restarts it, next note after 4 more) |
| `ReviewFixesTests` | fixes from the code review that have no better home: non-object tool arguments, `HeadlessBudget.Stop` after dispose, Restricted pre-approval, `SessionUsage.Models` copy, global-skill targets (`\\?\`, deleting the folder that holds them) |
| `SessionDataTests` | the mode × risk table, mode-change event, workspace root normalisation |
| `ToolRiskTests` | each tool declares the risk from the design; schemas are well-formed |
| `WebSearchTests` | `web_search` with a stub HTTP server: URL per provider (4get, SearXNG), both JSON shapes, User-Agent sent on every request, 4get `answer` ignored, `max_results` clamped 1–10, no results, 4get status error, active provider / fallback to the first, unknown id, missing endpoint, no providers |
| `BackendProviderTests` | backend detection with a stub HTTP server: `/v1/models` `owned_by` → llama-swap / llama.cpp / NInfer (real response shapes), case ignored, request URL relative to the endpoint; unknown owner, missing fields, empty list, bad JSON, error status, unreachable server and timeout → generic; a user cancel is not swallowed; `type` from settings skips detection, unknown type warns; Ollama `/api/version`, vLLM; LM Studio `/api/v1/models` `models[].key`; model lists with capabilities (llama-swap, llama.cpp, Ollama, LM Studio llm-only); active model context size per backend, 0/missing = unknown |
| `McpClientTests` | MCP client with an in-memory transport: handshake order (`initialize` → `notifications/initialized`), protocol version check, `tools/list` paging, error replies, timeout (delivered error + `notifications/cancelled`), user cancel, server `ping` / unknown requests. |
| `McpToolTests` | `server__tool` names (unsafe characters, 64 characters), risk from `readOnlyHint` / `read_only`, schema pass-through without `$schema`, `Describe` text, signature, result formatting (text, image, resource, link, `isError`, `structuredContent`, cut, empty) |
| `McpManagerTests` | connect all servers, one unreachable, disabled, `enabled_tools`, stable tool list on reconnect / drop-out, changed tools change the version, automatic reconnect on a call, one retry only for an undelivered call, no retry after delivery, removed / turned-off servers, name clash, many-tools warning, slow server notice, `${NAME}` from the environment or `.credentials`, command-line split / join, name check, test without registering, dispose |
| `McpTransportTests` | `McpHttpTransportTests`: JSON reply + `Mcp-Session-Id` / `MCP-Protocol-Version` / custom headers, SSE reply with a notification and a server ping, forgotten session (404) = undelivered, 401 hint, closed port = undelivered, DELETE on dispose. `McpStdioTransportTests` (real PowerShell / `/bin/sh` fake server): connect, call, a non-JSON stdout line logged, crash during a call (not retried, exit code in the error, next call restarts it), missing program, `.cmd` lookup on Windows |
| `McpWizardTests` | `/mcp add` with a scripted UI: app address with defaults, program with a token (token only in `.credentials`), bearer header, failed test (stop / save anyway), Esc at every step, bad address and name asked again, replace an existing name, name suggestions; `/mcp remove` asks first; `/mcp disable` / `enable` keep the settings and drop / bring back the tools, twice or unknown name saves nothing; `/mcp add` saves and connects |
| `McpLoopTests` | the real loop with an MCP server: its tools come after the built-in ones and run after a confirm in Manual; Plan blocks a changing MCP tool and allows a read-only one |
| `WebMcpTests` | the web MCP tab's endpoint: state (status, tools, token variable, never a value), test without saving, save with a token, rename keeps the order, taken name, clearing the token, bad input, remove and retry, no manager |
| `CloudBackendTests` | Gemini (native model list: `models/` prefix stripped, only `generateContent` models, `x-goog-api-key`; context = `inputTokenLimit`; chat on `…/openai/chat/completions` with Bearer; `/thinking` → `reasoning_effort`, `off` → `none`) and Anthropic (model list + capabilities, `x-api-key` + `anthropic-version`; request: system moved out, tools → `input_schema`, tool calls → `tool_use`, consecutive tool results in one user turn, thinking blocks passed back unchanged, `tool_choice` none, caching, `/thinking` → `thinking` / `output_config.effort`; response: text, `tool_use`, thinking, usage incl. cache, refusal; HTTP and network errors), OpenAI Responses API (chat-model filter, levels and context size per model family, `instructions` + input items, `store: false` + encrypted reasoning, `strict: false` tools, `/thinking` → `reasoning.effort`, output items passed back in order and never to other servers, `incomplete` → `length`, refusal, errors); host detection; `api_key_env` missing / set, Bearer on local servers |
| `ModelSettingsCommandTests` | `/model set` / `unset`: current model when no id, values kept, bad input changes nothing (numbers, booleans, endpoint, unknown field), a model on no server needs `endpoint`, unset of one field or the whole entry; through `CommandHandler`: saved, `ModelSettingsChanged` raised, catalog uses the new `context_size`; completion (current model first, field values, typed fields skipped, unset lists only set fields) |
| `ModelSessionTests` | an owned HTTP client replaced while sub-agents run stays open, and is closed at the next model change without sub-agents |
| `ModelCatalogTests` | `Resolve` (exact, case, unique part, several matches, none, capped list, local first), context source (`server` / `settings` / `default`); model list from `backends` + `user_models`: server models first, user-only models after, overrides attached, first backend wins on a duplicate id; invalid endpoint, unreachable, slow (timeout) and generic backends; warnings passed on; detected context size from the owning backend; a user cancel is not swallowed |
| `WorkspaceJailTests` | `ResolveInWorkspace`: `..`, absolute paths, prefix siblings, drive root, case per OS, symlinked files/folders and dangling links, grep skipping linked files, Full mode; delete guard for the root and every folder above it |
| `LineEditorTests` | the line editor (`UI/LineEditor/`): `LineBuffer` editing (emoji, words, lines), `InputHistory` (draft, file, cap, search), `KeyMap` and `EscapeSequence` key mapping, `TextWidth`, `CommandCompleter` (commands, values, folders), `FooterView` layout (wrap, cursor, menu, help, confirm, status), erase math after a resize, `LineEditor` behaviour with a fake terminal (submit, queue, interrupt, quit, completion, history, confirm, image paste); Shift+Tab mode order |
| `InputAreaTests` | Spectre input area: rule above the `Manual >>` prompt (mode shown), closing rule after a typed message, none after an empty line |
| `ConfirmPromptTests` | both UIs show the description verbatim (no markup injection) and only `y` allows |
| `ConsoleUiTests` | plain UI (redirected output): `Mode >> ` prompt, one stats line per turn (none after slash commands), draft as %, confirm names the risk |
| `TurnStatsTests` | per-turn stats shared by both UIs: one line per turn, reset on begin, context used / size and percent, turn metrics replace the tool count |
| `IgnoreRulesTests` | ignore-file parser: gitignore rules (folder-only, anchoring, `*`, `**`, `?`, classes, negation, escapes), parent folders, `.tfignore` backslashes, Mercurial syntaxes and prefixes, Bazaar `RE:` / `./` / `!`, Fossil globs, bad regex skipped |
| `IgnoreFilesTests` | `WorkspaceIgnores` + tools: fallback list, every known ignore file, always-skipped VCS folders, reload after an edit, app + workspace block lists; grep/glob skip and name ignored folders, explicit path searches them, glob prefix walk, `../` stays inside; list_dir `(skipped)`, also from subfolder ignore files; a subfolder `!` undoes a parent rule; blocked paths refused for read/create/edit, hidden from search and listing; `.solv/.ignore` protected; completion |
| `TurnMeterTests` | `TurnMeter` / `TurnMetrics`: steps, tool calls per step, model / tool / check time, reset, stats line parts, log line |
| `ToolArgsTests` | `ToolArgs` parsing (lenient numbers/booleans, null = missing); every tool: missing or wrong-typed argument → named `error:`, never an exception (driven by each tool's schema) |
| `TerminalTextTests` | `TerminalText.Visible`: newlines, tabs and CRLF stay; ESC, a lone CR, C1 controls and DEL become visible symbols |
| `DescribeTests` | each tool's confirm text (`Describe`): line counts, shell timeout, delete size, null on bad arguments |
| `DocumentReadersTests` | `Documents/`: plain text (UTF-16 BOM, Latin-1, binary, lone CR), DOCX (paragraphs, tabs, breaks, tables, content controls), XLSX (shared/inline strings, booleans, dates incl. 1904 and custom formats, column gaps, row cap, two sheets), ODT/ODS (spaces, tables, repeated cells/rows, trailing empty cells), PDF (page markers, no text, broken file), wrong or broken files give errors |
| `FileToolTests` | `read_file` (also binary refused, UTF-16, a `.docx` by line range), `create_file`, `edit_file` (CRLF, BOM, uniqueness), `delete_file_or_folder` (recursive, root guard), `list_dir` |
| `GrepTests` | plain/regex/ignore-case, ignored folders, binary files, caps, bad arguments |
| `GenerateImageTests` | `generate_image`: size and answer parsing, image models kept out of the chat list, `image_model` (empty / id / off), saving to `.solv/images` and a copy, refused paths before any request, server errors, `Describe`; the open `.solv/images` folder; the web UI image route |
| `GrepModeTests` | `grep` with and without `rg`: same output, nested `.gitignore`, binary extensions, fallback when `rg` fails or is missing (not parallel: sets `Ripgrep.Path`) |
| `GlobTests` | `glob`: `*`, `**`, `?`, `{a,b}`, literal regex characters, ignored folders, newest first, cap, unbalanced braces, outside paths |
| `HtmlToTextTests` | HTML converter: headings, lists, skipped tags, comments, entities, links (relative, unfollowable), `pre`, broken HTML |
| `WebFetchTests` | `web_fetch` with a stub handler: text formats, charset, cut and save, HTTP errors, content types, size limit, timeout, stop; the real client refuses local addresses; `IsPublicAddress` ranges |
| `SchedulerTests` | `CronExpressionTests` (next fire time, bad fields), `SchedulerTests` (wake-up, loop, cron, clamp, intervals, wait), `ScheduleToolTests` (`schedule_wakeup`, `cron`), `SchedulerLoopTests` (`/loop` in the loop: scheduled message, model-paced loop, wake while waiting, slash prompt, clear) |
| `DisabledToolsTests` | `.solv/.toolsignore`: load (comments, blank lines, no file, no workspace), save and reload, the session filter, start lines (built-in / MCP per server, not connected, unknown), `/tools` list / off / on / unknown / `tool_search` / no workspace / completion, file tools, recursive delete and shell mentions refuse the file (loop side in `AgenticLoopTests`) |
| `ToolSearchTests` | `tool_search`: `select:` loads and returns parameters, keyword ranking, nothing found, no deferred tools, description list, clear (loop side in `McpLoopTests`) |
| `PlanModeToolTests` | `enter_plan_mode` / `exit_plan_mode`: yes / no / typed answers, already in Plan, no user, mode from before Plan first, saved plan, rejected plan |
| `ShellBlockedPathTests` | `RunShell.BlockedPathIn`: blocked paths found in plain, quoted, backslash, `cd`, wildcard-prefix, `--opt=` and redirect forms and the block file itself; ordinary commands pass; the check does not set `PathRefused` |
| `ReportFindingsTests` | `report_findings`: one table in the given order, severity column only when used, text copy in the result, empty list, bad findings, 50 limit, no UI |
| `RipgrepOfferTests` | rg offer after an update: no ask when installed, yes runs winget / brew and refreshes the rg path, other answers install nothing, failed install, Linux and no-winget tips |
| `AskUserQuestionTests` | `ask_user_question`: option list, number / label / typed answers, multi-select, no answer, option validation, no user present |
| `BuiltInSkillTests` | The embedded skills (`solv-guide`, `skill-creator`, `handoff`, `init`): the part before "Part 2" fits one page on the smallest context; `solv-guide` points to the right part-2 line and names every `user_settings` / `backends` key and every slash command; load, no extra files, override by name; the rescan after `create_file` / `edit_file` / `delete_file_or_folder` in a skill folder; the global `.solv/skills/` path rule and its link and `..` refusals |
| `SkillTests` | `SKILL.md` front matter, the two skill folders, `use_skill` (arguments, load once, cut body, extra files, refused paths and links), `/skills`, `/<skill-name>`, the list in the request, and the loaded list after compaction and a failed turn |
| `RunShellTests` | exit codes, working folder, UTF-8, timeout, numbered long-output files, readable PowerShell syntax errors, API key variables hidden from the shell, timeout cap; `ShellEnvironmentTests` (same file, runs alone): the hidden web-session flag is not passed to commands |
| `AppFolderTests` | app folder: writable exe folder chosen, read-only (or `.solv` is a file) falls back to home, no home keeps the exe folder, write test leaves no file, settings and credentials share the folder |
| `CredentialsTests` | `.solv/.credentials`: save and read back, id case ignored, replace and remove a key, broken file, Unix mode 600, no temp file left |
| `BackendKeyTests` | where a key comes from: env var wins, then `key_command` (failure → warning), then the credentials file; missing key points to `/setup`; loaded key is hidden |
| `FirstRunSetupTests` | the setup flow against a fake server: local port probe, typed address and its test, bad address, menu, model pick by number or name, rerun keeps other backends, cloud key masked + saved, rejected key keeps the old one, key from the env var, address normalizing; preferences (keep on Enter, re-ask on a bad answer), search server (test, default only with 2+ providers, failure re-asks), first-start order |
| `SecretsTests` | key values replaced with `[hidden]`: short values ignored, duplicates, a longer key that contains a shorter one |
| `CommandHandlerTests` | slash commands and CLI arguments |
| `UserPathTests` | PATH entry match (Windows: case, slashes, quotes, `%VAR%`; Unix: case-sensitive, trailing slash), Windows user PATH append / create / already on user or machine PATH / write failure is a warning, rc file per shell, `export` line added once |
| `ChangelogTests` | `.solv/last-version` (fresh install, update once, downgrade, dev build, broken file), `/changelog` text: versions since the previous one, `[Unreleased]` as the current release, dev builds, empty sections, CRLF, the embedded `CHANGELOG.md` |
| `UpdaterTests` | `--update` against a fake GitHub: `nightly` (newest pre-release, newer stable wins, drafts skipped, up to date, never asked by the normal update); up-to-date (same or newer dev build), replace with `.old` kept aside (Windows) or moved over (Unix), cache reused / damaged cache downloaded again / cache removed after success, hash mismatch, locked exe (Windows) keeps the download, missing asset or binary, GitHub 403/429/404/500, offline, dev build and unknown system or version refused; startup check: newer / same version, 20-a-day limit keeps the last answer, day change resets, offline and 403 silent, damaged state file, dev build skipped; PATH added only after a successful update; semver compare, RID → system name, `SHA256SUMS` lookup |
| `SettingsFileTests` | missing file created with defaults, keys left out keep their defaults, invalid file reported and left untouched, search providers load, save |
| `SelfTestTests` | every `--selftest` check passes; report format; no temp folders left behind |
| `AgenticLoopTests` | request shape, system prompt (environment, `AGENTS.md`), tool round trip, every mode's confirm/block, HTTP and JSON errors, rollback, `/reset`, turn limit, `/thinking` kwargs, backend models (context size: settings win with a warning, detected size checks `max_tokens`, settings never changed), switch to a user-only model, compaction in the loop (summary applied, last 2 turns kept, `/compact` with focus, `/context`, backend `compact_at`, context-exceeded retry once), |
| `RateLimitTests` | 429 wait: `Retry-After` header (seconds, date), `retryDelay` in the body, 2/4/8 s backoff. The retry itself runs in `AgenticLoopTests` and `ContextHandlerTests` |
| `RestartTests` | `/restart` arguments (drops `--resume`, `--model`, `--continue`, `--setup`, adds `--resume <id>`), the child runs in the same console |
| `ContextHandlerTests` | budget and trigger (`compact_at` order), cut index, tool-result stubs keep the pairing, one summary, chunked summary at turn boundaries, oversized turn and rejected request drop with a note, network failure keeps the history, "too long" error, auto trigger, `/context` text |
| `SpectreRenderingTests` | highlighter/markdown/tool views never produce invalid markup or lose text; diff ops; reply layout (width, indent, tables, lists); only user input is white |
| `ImageAttachmentTests` | `ImageAttachment.Parse`: image paths in text (quoted, `& '…'`, `file://`, escaped spaces, plain token, relative, `~`, outside the workspace), type from magic bytes, width and height (PNG, JPEG, GIF, WebP x3), 5 MB cap, 8 per message, duplicates, errors only for quoted or absolute paths |
| `FileAttachmentsTests` | `FileAttachmentsTests`: read a dropped file (BOM, line ends, binary, size, missing), the code block and its fence, paths in a paste (quoted, `& '…'`, `file://`, not relative, not images), tokens and `Expand`, `Shorten` for the chat echo. `FileDropTests`: a paste of a path in a real `LineEditor` becomes a token and is sent whole, also from the queue |
| `WebUiTests` | `WebUiTests`: events with numbers, input and commands, queued input, stats line, confirm by id, cancel, stop, context, backlog + live subscribe, log cap. `MirrorUiTests`: show calls reach both sides, browser input goes into the line editor, browser answers the terminal confirm, fallback to the browser without a line editor, linked stop, welcome hook; secrets: matching id, never in an event, browser answers the masked terminal prompt, browser-only when the terminal cannot type |
| `MemoryTests` | `MemoryStoreTests`: index + detail file format, files fill up to `memory_file_tokens` then a new one starts, a partly freed file is reused, too-long memory refused, same title updates in place, forget (empty file deleted), read by title / file and never outside the folder, index text titles only and cut, bad titles. `MemoryToolTests`: global vs workspace folder, save without scope tells the model to ask, read / forget need a scope, round trip, each mistake, file size from the setting, only read is read-only, `Describe` |
| `WebFilesTests` | `WebFilesTests`: `file:///` and plain links to a path, a workspace file with name and type, full-path link, outside / parent / `.solv/.ignore` refused without the content, missing / folder / empty name, binary refused, large file cut. `WebFilesServerTests`: `api/file` needs the token and passes the path and answer |
| `WebSettingsTests` | `WebSettingsTests`: every `UserSettings` property is in the window or file-only, field defaults match, `key_command` / `web_bind` / `web_port` never editable, apply valid values, one bad value changes nothing, each refusal message, options for the safety-check model and search, user models add / edit (keeps file-only fields) / remove and each mistake, remove a server, key status never shows the key, settings JSON without secrets, restart arguments. `WebSettingsServerTests`: token needed, each post route reaches the handler, bad JSON 400. `WebModuleRestartTests`: restart refused outside `--web-only` |
| `WebCommandsTests` | `WebCommandsTests`: every `Commands` constant is in the menu or excluded with a reason, unique commands and labels, every pick has values, prompts, only `/btw` while busy, catalog JSON. `WebChoiceTests`: `choice` event, answer → label in `choice_done`, multi-select, queued message not taken, cancel → skipped, mirror asks in the browser. `WebReasoningProgressTests`: live only (not in the backlog), throttled, long line keeps its end. `WebCommandsServerTests`: `api/commands` needs the token and returns the catalog |
| `WebAgentsTests` | `AgentLogFeedTests`: reads from an offset, a log still being written, missing file, offset past the end, never cuts a UTF-8 character, the list JSON (running + tool, no paths). `WebAgentsEventTests`: `agents` event fields, backlog keeps only the latest list, stop action, mirror sends to both sides. `WebAgentsServerTests`: token needed, list without paths, log by number from an offset, 404 / 400, stop only a running agent |
| `WebServerTests` | `WebServerTests` (real HTTP on a free port): 401 without the token, token → strict cookie + redirect, page, 404, cross-site post refused, input / confirm / stop / state, quit (token, callback once, `ended` event, 404 without a callback), SSE replay + live, second instance address, URLs, slug, bind mapping. `WebModuleTests`: `--web` on/off, `/web` and `/web open`, session file + id, session arguments in the help, token file, the selftest check; `api/image` upload (saved path, wrong type 415, over 5 MB 413, no token 401); `api/secret` answers, 409 for an unknown id, 400 for a bad body |
| `WebSessionsTests` | `SessionRegistryTests`: write / read back, missing folder, `.tmp` ignored, garbage and dead-pid files deleted, reused pid (other start time) counts as gone, order, delete, id characters. `WebSessionsTests`: `--list-sessions` text and link, kill with an unknown id, kill through the quit route, kill of a process that does not answer (a real `ping` / `sleep` child), child arguments and start info (hidden, detached variable, no herdr variables), log tail |
| `LoggerTests` | log and transcript files: levels, stack traces (also of a crashing tool), web tokens hidden, same-second names, a failed transcript leaves no log, a running old session keeps its files, flush per line, unwritable folder, cleanup by age (`cleanup_period_days`, `0` keeps all, opening removes nothing), threads, Unix file mode, a real session through `TranscriptUi` with the full tool result, confirms and questions, null timings, API key values hidden in the log, the transcript, the UI and the request |
| `ProgramTests` | runs a copy of `solv.dll` as a process: `--version` with broken settings, a session with logging on and off, failed starts make and remove no log files, broken tool calls (no `function`, null, no arguments, bad JSON) do not stop the session, a session resumes in the next run (`--resume` list and `--resume <id>`), `/exit` and the browser Quit end the process with code 0
| `HeadlessTests` | B48 non-interactive run: argument parsing (defaults, every value, stdin prompt, allow-all = Full, refused arguments), the pausable budget (paused time not counted, wall limit, stop), `HeadlessUi` (every question answered no with a warning, quiet = stderr only), tools that need a person removed, approvals (ask → refusal text, Full still refuses, allow-all allows, Plan blocks), the run (final answer, refused write, step limit, time limit, waits for sub-agents, sub-agents off by default), status / exit codes, JSON file and quiet stdout, allow-all warning |
| `HerdrUiTests` | herdr state reports: idle at the prompt, working after it, blocked during confirm; pane id, source, agent, rising `--seq`; release puts the pane id first; other calls pass through; resume command reported once per session id after a save, release when the session ends, no report (one note) without `solv` on PATH, PATH lookup (first match must be this exe, apostrophe refused) |
| `NotifyUiTests` | the bell (`notify_after_seconds`): no ring at the first prompt or after a short turn; ring at the next prompt after a long turn and at a confirm after a long wait (timer restarts after it); input passes through; `0` = no wrapper |
| `ExportTests` | `/export`: Markdown header, user / assistant headings, `[harness]` notes left out, tool calls on one line, long tool results cut, reasoning folded, summary kept; default file written in the workspace, a named file that exists is not overwritten, nothing before the first message |
| `FileMentionsTests` | `@` mentions in a message: path replaces the mention and the file is appended as a block, a file mentioned twice is attached once, unknown names / e-mail / folders stay plain text, outside the workspace and binary files are refused with a warning, long files cut at the `read_file` size |
| `SessionStoreTests` | session files: 8-hex ids, save / find by id and prefix, ambiguous prefix and non-id text find nothing (no path tricks), atomic write leaves no `.tmp`, list order and broken files skipped, `Saved` event, failed save, title set before / after the save, cleanup by age, tool calls and extra fields round-trip |
| `SessionResumeTests` | `AgenticLoop` with a store: saved after a turn without the system prompt, nothing before the first message or without a store, model-written title (appended to the conversation, `tool_choice: none`) and fallback, title asked once, title cleaning, resume sends the earlier messages and shows them (user lines without `[harness]` notes, skill as one line, summary as one note, tool names matched to results; `/resume` clears the screen first), workspace restored / missing, other model only warns, `/resume` in a running loop, `/reset` starts a new id, `/exit` ends the loop and raises `Ended`, image note, failed save warns once |
| `SpectreUiTests` | startup header + version, one stats line per turn with context used / size, compact tool groups, tool result summaries, collapsed reasoning, confirm panel by risk, streamed replies (finished blocks printed once, the rest at the end, "(stopped)" on Esc, a different final text printed whole) |
| `SseReaderTests` | `Backend/SseReader` (shared by MCP and the model streams): one event, several, comments and other fields, multi-line data, CRLF, no final blank line, a line split across reads, `event:` names kept and reset, `[DONE]` and keep-alive comments, a name without data dropped |
| `StreamingTests` | E8 streaming: OpenAI-style chunks (content, reasoning and `reasoning`, interleaved tool-call arguments, usage and timings in the last chunk, missing `[DONE]`, error inside the stream, no choices, tool-call extra fields kept), `stream` + `stream_options` only with a sink, JSON answer to a stream request, HTTP error before the stream, `stream_options` rejected → resent without and remembered, idle timeout; Anthropic events (thinking + signature rebuilt exactly, tool_use input, usage merged, error event); OpenAI Responses deltas and `response.completed`; Gemini; `ReplyStream` throttle, reasoning before the first text, stop, tool-call progress; `SpectreUi.FinishedReplyLength` (paragraphs, lists kept whole, code fences) |
| `SpectreUiFlowTests` | replay on resize (order, new width, `/clear` empties it, 200-block cap, resize after the settle time), one-rule user echo, context bar, workspace name in the footer |
| `ToolWindowTests` | live tool window: one-line call, run summary groups and failures, activity rows and cap, flush on reply / end of turn / main-window tool / confirm, Ctrl+O shows the last run, expanded results, replay keeps the summary |
| `PickerTests` | `ask_user_question` picker: box layout, keys (arrows, digits, Space, Enter, Esc, Type something…), cancel, record lines, no call line, forwarding through the wrappers |
| `FooterExtrasTests` | workspace name and git branch in the top rule of the input box (fit, cut, plain rule); word wrap of the input line (moved word, long word, cursor) |
| `GitBranchTests` | branch from `.git/HEAD`: normal repo, subfolder, worktree `.git` file, detached HEAD, no repo, cache refresh |
| `SubAgentTests` | B16 sub-agents (background): spawn returns at once, result as a later message (idle → automatic turn, during a turn → between steps, no wake support → with the next message), several at once, start prompt (no / yes / always, none for read-only tools), Esc keeps agents, `/clear` drops them, main prompt section, the per-request limit and its `user_asked` bypass, only the final answer reaches the parent, own system prompt + task, no `spawn_agent` / `use_skill` inside, changed files and shell use listed, Plan blocks, no tool lines in the conversation, agent panel, stop key, unknown / named model, same-machine prompt (yes, cancel, never again), simple task on the classifier model, shell judge on the session model meanwhile, usage, turn limit and context guard force a final answer, result cap, repeat guard (also with other whitespace), server failure, Esc; the shell check gets the user's request (not the agent prompt or a result), a refused path blocks pre-approved shell commands, a result survives a failed turn, Auto without a classifier refuses pre-approved commands, start prompt text per mode, `user_asked` does not count after a result, running cap, exit stops agents, user model without an endpoint, model switch after the agents finish, too-large tool result, cleanup (new files left are listed, created-then-deleted ones not, saved shell output deleted at the end, the main model's kept) |
| `BackgroundAgentsTests` | running sub-agents: exit waits until they stopped (and gives up after the wait), the classifier stays busy until a stopped classifier-model agent ends, the finish notice without wake support |
| `UiDecoratorTests` | `NotifyUi`, `TranscriptUi`, `HerdrUi`, `HeadlessUi` (and `MirrorUi` in `WebUiTests`) forward every `IUserInterface` member, also the default ones (`CanWake`, `StartTurn`) |
| `FileLocksTests` | one lock per file for the file tools: 40 parallel `edit_file` calls on one file all land, two parallel `create_file` → one ok and one error, another file is not blocked, release lets the next caller in, waiting can be cancelled |
| `LiveAgentLogTests` | live sub-agent log: the file (name, writes readable while open, secrets hidden, delete while open, old files removed), `BackgroundUi` writes and the result cut, the new-window command per OS (`LogViewer`), open / list / forget / delete in `BackgroundAgents`, the Alt+digit key (Windows and Unix form) and the editor handling |
| `AgentPanelTests` | sub-agent panel (prep for B16): rows below the status, cap, row text, Alt+Shift+digit stop key (Windows and Unix form), reasoning progress row, wrapper forwarding |

## Benchmark (Terminal-Bench)

The official benchmark runs through Harbor in WSL with the adapter in `bench/terminal-bench/`. Setup, run commands, adapter options and the rules for a public score: [`bench/README.md`](../bench/README.md).

## Publish

`scripts/build.ps1` does it all: `dotnet build`, the unit tests (stops before publishing if one fails), then a publish per runtime
into `<OutputRoot>/<system>/` (`windows-x64`, `linux-x64`, `linux-x64-musl`, `macos-arm64`, `macos-x64`; the script maps them to .NET runtime ids), with `TESTERS.md` copied next to each binary as `README.md`. Parameters: `-Runtimes` (`all` = the five systems; default: only this system, NativeAOT — see below), `-OutputRoot` (default `publish`), `-SkipTests`,
`-IncludeSettings` (default off: `.solv/settings.json` is removed from each output folder, and `.solv/` too when empty), `-Help`.
Exit code 1 on a failed build, test or publish.

`scripts/build.ps1` without `-Runtimes` publishes a **NativeAOT** binary for the system it runs on (WSL counts as Linux) — AOT can't cross-compile, so run it once per system
(Windows, Linux, Alpine, macOS); `-Aot` is the old name for this and refuses `-Runtimes`. With `-Runtimes` on Windows, `windows-x64` is NativeAOT and the rest single-file, so a release from Windows ships an AOT Windows binary; from Linux or macOS everything is single-file. It detects OS, architecture and musl, publishes into the same
`<OutputRoot>/<system>/` folder as the normal build (same version stamp, `README.md`, `settings.json` removal), prints the size and runs
the binary's `--selftest` (a FAIL fails the script). Needs a native toolchain (`-Help` lists it per system). On Windows it puts the Visual Studio
Installer folder on `PATH`: the AOT linker calls `vswhere.exe` and fails with `'vswhere.exe' is not recognized` without it.
Measured 2026-10-14, windows-x64: **8.1 MB** (single-file IL build 16 MB), `--selftest` passes, no AOT warnings. The AOT `solv.pdb` is
35 MB — never ship it (`scripts/release.ps1` and `scripts/deploy-gdrive.ps1` leave `.pdb` out; Linux `.dbg` / macOS `.dSYM` are not filtered yet).

`scripts/deploy-gdrive.ps1` hands the published binaries to testers: one `solventius-harness-<version>-<system>.zip` per system folder in `publish/` holding `solventius-harness-<version>-<system>/solv[.exe]`,
the current `TESTERS.md` as `README.md`, `LICENSE` and `THIRD-PARTY-NOTICES.md` from the public repo clone (`-PublicRepoPath`, default `..\solventius-harness-github`),
plus every other file in `publish/Testers/` (a `settings.json` there goes into the zip as `.solv/settings.json`; a `README.md` there is ignored), copied over the zips in `-Target` (default
`G:\GDrive\Random\SolventiusHarness`). It does not build; run `scripts/build.ps1` first. No `.pdb` in the zips.

`scripts/release.ps1` publishes a public release to GitHub (`jovianindustries/solventius-harness`, binaries only; source stays on Gitea). It needs
`gh` (logged in) and a clean working tree, runs `scripts/build.ps1` into a temp folder, zips each runtime as
`solventius-harness-<version>-<system>.zip` (one
top-level folder of the same name with the binary, `TESTERS.md` as `README.md`, `LICENSE` and `THIRD-PARTY-NOTICES.md`; no `.pdb` or `settings.json`), writes
`SHA256SUMS`, and creates the release `v<version>`. **`-Bump patch|minor|major`** counts up from the last local `v*` tag (or `-Version x.y.z`,
higher than the last); with no tag yet the first release is `VersionPrefix` from the csproj. It fails if the tag exists here or on GitHub,
and after the upload tags the released commit `v<version>` locally (push it with `git push origin v<version>`). Notes = everything under `## [Unreleased]` in the root `CHANGELOG.md` (Keep a Changelog) + a downloads table + the commit; it
fails if that section is empty. After the release `[Unreleased]` becomes `## [<version>] - <date>`, a new empty `[Unreleased]` goes
above it, and the file is copied to the public repo clone (`-PublicRepoPath`, default `..\solventius-harness-github`, which also
provides `LICENSE` and `THIRD-PARTY-NOTICES.md`). Commit both repos afterwards.

`scripts/nightly.ps1` publishes a nightly test build as a GitHub **pre-release**. It fetches, skips when `origin/<branch>` (`-Branch`, default `main`) was already built (`publish/nightly/last-commit.txt`) or sits on a release tag, checks the commit out in a temp git worktree (the working tree is never built), numbers it like `build.ps1` does (`<next patch>-dev.<commits since the last v* tag>`), runs `build.ps1 -Runtimes all` (tests included), zips with `scripts/package.ps1` (shared with `release.ps1`) and runs `gh release create v<version> --prerelease --latest=false`; notes = commit, date and the `[Unreleased]` section. Then it deletes older `v*-dev.*` pre-releases and their tags (`-Keep`, default 1). It never tags this repo: `build.ps1` reads the last `v*` tag for dev versions. The updater sees it only with `--update nightly` / `/update nightly` (`releases` list, newest non-draft version wins, a newer stable release included); `releases/latest` and the start-up check skip pre-releases. `-Register [-At HH:mm]` creates the daily task "Solventius nightly" (runs as you, only when logged on, a missed run starts later; needs `gh auth login` once). Log: `publish/nightly/nightly.log`.

**Versions.** `scripts/build.ps1` reads the last `v*` tag with `git describe`: on the tagged commit the version is the release (`0.2.0`);
after it, a dev build of the next patch: `0.2.1-dev.<commits since the tag>`; uncommitted changes add `.dirty` (`-dirty` on a release
version). The short commit hash goes after `+` (`0.2.1-dev.3+a1b2c3d`); the startup header shows it as `0.2.1-dev.3 (a1b2c3d)`. With no tag:
`<VersionPrefix>-dev.<total commits>`. `-Version x.y.z` (used by `scripts/release.ps1`) stamps an exact version. `-Draft`, `-DryRun` (build + zip, no
upload), `-SkipTests`, `-Runtimes`, `-Repo`, `-Help`.

Each command produces one self-contained, trimmed file (no .NET needed on the target) in `publish/<system>/`.
Ship only that file plus `.solv/settings.json` — **not** `bin/Release/net10.0/<rid>/`, whose `solv` is a 78 KB launcher
that needs 170+ DLLs next to it (`libhostpolicy.so … not found`).

Always name `SolventiusHarness.csproj`. Without it `dotnet publish` picks up the solution, publishes the test project into the
same `-o` folder and warns `NETSDK1194`. If that happened, delete `publish/<system>/` and publish again.
Any OS can build for any other.

Output: the exe, `solv.pdb` (debug symbols, ~100 KB) and a copy of the repo's `.solv/settings.json` (the build copies it when it exists; the repo-root `settings.json` is no longer used) — curate that before
handing a build to anyone. Optional: add `-p:DebugType=none` to any command below to skip the `.pdb` (stack traces then show
no file/line numbers).

#### Linux
`dotnet publish SolventiusHarness.csproj -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o publish/linux-x64`

Use this for Ubuntu, Debian, Fedora, WSL — almost every Linux.

Alpine/musl **only**:
`dotnet publish SolventiusHarness.csproj -c Release -r linux-musl-x64 --self-contained -p:PublishSingleFile=true -o publish/linux-x64-musl`

The musl build does **not** run on Ubuntu/WSL: `cannot execute: required file not found` means the musl loader is missing,
not the file. Use `linux-x64` there. (The first musl publish downloads its runtime pack, so it needs internet once.)

On the target: `chmod +x solv` (lost when copying from Windows/USB), then `./solv`.
Verified 2026-10-06 in WSL with no .NET installed.

Testing in WSL on this machine: the model server runs on Windows. With WSL's `networkingMode=mirrored`, WSL shares the
Windows LAN address, so `http://192.168.50.2:11434/` from WSL fails — use `http://localhost:11434/` in the WSL copy's
`settings.json` (or set `hostAddressLoopback=true` under `[experimental]` in `.wslconfig`). Check with
`curl http://localhost:11434/v1/models` before starting the harness.
#### Windows
`dotnet publish SolventiusHarness.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish/windows-x64`
#### Mac
`dotnet publish SolventiusHarness.csproj -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -o publish/macos-arm64` (Apple Silicon)

`dotnet publish SolventiusHarness.csproj -c Release -r osx-x64   --self-contained -p:PublishSingleFile=true -o publish/macos-x64` (Intel)

Built on Windows, the binary is unsigned. On the Mac, once:
`codesign --sign - solv`, `xattr -d com.apple.quarantine solv`, `chmod +x solv`.
Untested so far.
