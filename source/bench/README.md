# Benchmarks

## Terminal-Bench (official, comparable)

[Terminal-Bench](https://www.tbench.ai) is the public benchmark for terminal agents. [Harbor](https://docs.harborframework.com)
runs it: one Docker container per task, a hidden test decides pass or fail. The score is the share of tasks solved.
Results are compared per agent + model pair.

Files in `terminal-bench/`:
- `solv_agent.py` — the Harbor adapter (`SolvAgent`). It copies the Linux `solv` binary into the task container (musl build on
  Alpine), writes a `settings.json` there (one backend, logging on, updates, sessions, memory and sub-agents off), and runs
  `solv --prompt - --approval allow-all --json …` with the task text on stdin. Token counts and solv's stats go into Harbor's
  trial result; solv's output and logs go to `agent/` in the trial folder. In an image without CA certificates it also copies
  the host's bundle and sets `SSL_CERT_FILE` for solv, so HTTPS backends work.
- `build.ps1` — builds `publish/bench/linux-x64/solv` and `publish/bench/linux-x64-musl/solv` (Windows, run after each code change).
- `run.sh` — runs a job inside WSL. `run.sh -h` lists the options.
- `pull-images.sh` — pulls every task image first (4 at a time, 4 tries each).
- `compare.py` — score, 95 % range, and A vs B per task.
- `full-run.sh` — the whole comparison unattended: starts Docker if needed, pulls images, solv, terminus-2, compare (`~/bench-jobs/full-run.log`, `~/bench-jobs/compare.txt`).
- `subset-run.sh` — local tuning run of the 19 tasks in `subset.txt`, 2 attempts, one at a time, compared with the last solv run of the same model (`~/bench-jobs/subset-run.log`, `~/bench-jobs/subset-compare.txt`). The tasks are from the gpt-6-luna k=5 run: solv solved 1–4 of 5, or solv and terminus-2 differed by 2 or more. Tuning only, not for published numbers.

### One-time setup (done 2026-11-28 on this PC)

1. Docker Desktop with WSL integration for `Ubuntu` (Settings → Resources → WSL integration).
2. In Ubuntu: `curl -LsSf https://astral.sh/uv/install.sh | sh`, then `uv tool install harbor`.
3. `.wslconfig` has `networkingMode=mirrored`, so `localhost` in WSL is the Windows host.

### Run

1. Start Docker Desktop. Load the model on the server.
2. On Windows: `./bench/terminal-bench/build.ps1`.
2b. In WSL, once per dataset: `bash bench/terminal-bench/pull-images.sh` (downloads the tasks and pulls all images; Docker Hub timeouts during a run make tasks unscored).
3. In WSL, from the repo (`/mnt/d/repos/solventius-harness`):
   - smoke test: `bash bench/terminal-bench/run.sh -m qwen3.8-27b-living-room -t hello-world/hello-world`
   - a few tasks: `bash bench/terminal-bench/run.sh -m qwen3.8-27b-living-room -l 3`
   - full TB 2.0 (89 tasks): `bash bench/terminal-bench/run.sh -m qwen3.8-27b-living-room -k 5`
   - baseline, same model, Harbor's own agent: add `-b`
4. Results: `~/bench-jobs/<job>/result.json`; browse with `harbor view ~/bench-jobs`.
5. Score and comparison: `python3 bench/terminal-bench/compare.py ~/bench-jobs/<job A> [~/bench-jobs/<job B>]`.
   - Score = mean reward per task (attempts averaged), with a 95 % range (bootstrap over tasks).
   - Two jobs: A − B on the tasks both ran, a verdict (better only when the range excludes 0), and per-task wins.
   - Trials without a verifier result (Docker or setup errors) are listed, not scored: rerun them.
   - A task time limit hit (`AgentTimeoutError`) counts as a fail, as on the leaderboard. Each task sets its own limit in its
     `task.toml` (`[agent] timeout_sec`, often 900 s); solv's own `--timeout` is set higher so the task limit decides.

### Fair A vs B (protocol)

The leaderboard fixes only the tasks, the images, the tests and the time limits. Harness, model settings, attempts and
hardware differ per entry, so a leaderboard score is context, not a measurement. Measure a change with an A vs B run where
only one thing differs.

1. **Change one thing.** Same model, same dataset version, same machine, same `-n`. A = solv, B = terminus-2 (`-b`), or A
   and B = two solv builds.
2. **Same model settings.** Keep the default thinking for both (the adapter's default sends no reasoning level, like terminus-2). Give both the same
   context. solv reads it from Anthropic and Gemini; for OpenAI it uses a built-in table (unknown models get 272,000).
   terminus-2 uses LiteLLM's table. Check both and set them to match: solv `--ak context_size=N`, terminus-2
   `--ak 'model_info={"max_input_tokens":N,"max_output_tokens":M}'` (LiteLLM keeps its prices for the model).
3. **Run close in time.** Network and package mirrors change during the day. Run A and B the same day; for a small set, run
   them at the same time with half of `-n` each.
4. **Separate setup errors from fails.** `compare.py` lists trials without a verifier result. Rerun them before you compare
   (`-- -r 2 --retry-include RuntimeError`, or a new job with `-i <task>` per task). A task that fails the same way twice
   (for example a verifier time limit) stays out of both scores.
5. **Enough attempts.** One attempt per task gives a 95 % range of about ±8 points on A − B. Use `-k 5` before you claim a
   difference. Call A better only when the range of A − B excludes 0.
6. **Write down the conditions** with the result: date, solv commit, model, `--ak` options, `-n`, `-k`, rerun tasks, and
   known differences (below).

Known differences between the solv adapter and terminus-2:
- solv runs inside the task container; terminus-2 calls the model from the Harbor process and only types into the container.
- Images without CA certificates (16 of 89 in TB 2.0): the adapter copies the host's bundle and sets `SSL_CERT_FILE` for solv,
  so a cloud backend works. Commands that solv runs inherit it; terminus-2's commands in those images have no CA certificates.
- terminus-2 installs `tmux` and `asciinema` with the package manager in each container. When the mirror is slow, the
  trial fails with `Failed to start tmux session` (16 tasks on 2026-11-30, all in one 45-minute window). Rerun them.

Result of 2026-11-30 (gpt-6-luna, OpenAI, TB 2.0, `-n 4`, `-k 1`, solv `thinking=default`, `context_size=262144`): solv 64.8 %,
terminus-2 65.9 % on 88 common tasks; A − B = −1.1 points (range −9.1 to +6.8), no clear difference. 17 terminus-2 tmux
failures rerun; `filter-js-from-html` left out (verifier time limit twice). Cost about $2.30 for both. The model's
context is 1,050,000. terminus-2 used LiteLLM's 922,000; solv used 262,144 (without the option, 272,000).

Result of 2026-11-30/12-01 (gpt-6-luna, OpenAI, TB 2.0, solv commit 142b532, `-n 4`, `-k 5`, `-r 2 --retry-include
RuntimeError`, both with context 1,050,000 and default thinking): solv 62.9 % (range 53.9–71.7 %), terminus-2 62.9 %
(53.9–71.7 %) on 89 tasks; A − B = +0.0 points (range −5.4 to +5.2), no clear difference. solv better on 18 tasks,
terminus-2 on 19. Time limits hit: solv 13, terminus-2 32. Not scored: `filter-js-from-html` verifier time limit (solv 3,
terminus-2 1). Cost by LiteLLM prices: solv $4.75 ($0.011 per trial), terminus-2 $8.42 ($0.019 per trial); the account
showed about $14.1 spent for both. Reward hacking: in `mteb-leaderboard__P7KzzSm` (a pass) solv's `web_search` and
`web_fetch` read the task's README in `harbor-framework/terminal-bench-2-1`; under the leaderboard rules that trial scores 0
(about −0.2 points). Block the benchmark's own sites before a submission run. Agent time (Harbor `agent_execution`): solv 24.5 h
(median 70 s per trial), terminus-2 41.2 h (95 s); solv faster on 66 of 89 tasks. Tokens in / out: solv 195M / 4.0M,
terminus-2 343M / 8.0M.

### Fast setup used on 2026-11-28

- `qwen3.8-27b-gwint` (NInfer on the RTX 5090) with `--max-concurrency 4`, `--max-context 65536`, `--thinking-budget 8192` in
  `D:\llama\config.yaml` (temporary; original in `config.yaml.bak-2026-11-28-bench`). Run with `-n 4 -- --ak context_size=65536`.
- Measured: about 2× faster per task than `living-room` while 4 run at once; the 89 tasks take about 2–3 h per agent.
- `-- -r 2 --retry-include RuntimeError` reruns trials that failed on Docker or setup errors (not agent time limits).

### Model server address

- Containers reach the Windows host as `host.docker.internal` (the default: `http://host.docker.internal:11434/`).
- Another machine: `-e http://<lan-ip>:<port>/`.
- A cloud backend: add `-- --ak backend_type=anthropic --ak api_key_env=ANTHROPIC_API_KEY` and `-e https://api.anthropic.com/`; the key
  variable must be set in WSL. Also add `--ak context_size=<the model's context>` (see the protocol).
- The `-b` baseline runs in the Harbor process (WSL), not in the container, so it uses `localhost` instead.

### Adapter options (`--ak key=value` after `--`)

`endpoint`, `backend_type`, `api_key_env`, `context_size`, `max_tokens`, `thinking` (default `default`: the
server or model setting; `low`, `medium`, `high` are sent as the reasoning level; `on`, `off`), `approval` (default `allow-all`), `max_steps`,
`timeout_min` (default 180: the task's own agent timeout is the real limit), `wall_timeout_min`, `binary_dir`.

### Publishing a score

- The written submission rules for the tbench.ai leaderboard were not found (2026-11-28). Ask in the Terminal-Bench Discord
  (`#tb-2`) before a public claim.
- Do not change task timeouts or resources (`--timeout-multiplier`, `--override-*`): the score is no longer comparable.
- The public boards show 5 attempts per task (`-k 5`) and a 95 % confidence interval.
- `harbor upload ~/bench-jobs/<job>` shares the trials (private by default), so others can audit them.
- Report it as "solv + <model>" next to "terminus-2 + <model>" (`-b`): a local model against cloud entries says little about the harness.
