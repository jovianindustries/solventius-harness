---
name: code-review
description: Use when the user asks for a code review, a review of their changes, a diff, a branch or a commit, or to look for bugs in what they changed.
---
Review the user's code changes for real bugs. Do not change any file.

What to review: $ARGUMENTS
If that line is empty, review the uncommitted changes (staged and unstaged).

1. Get the change with run_shell. Pick one:
   - nothing named: `git status --short`, then `git diff HEAD` (also lists staged changes). New untracked files: read them with read_file.
   - a branch: `git diff <default branch>...<branch>` (find the default branch with `git branch --show-current` and `git remote show origin` or use main / master).
   - a commit: `git show <commit>`.
   - a path: `git diff HEAD -- <path>`.
   No git, or an empty diff: say so and stop.
2. For each changed file, read the changed parts and enough context around them with read_file (the whole function, its callers with grep when the change alters behaviour). Read only what you need.
3. List candidate findings. Look for, in this order:
   - correctness: wrong logic, off-by-one, null or empty input, wrong condition, missing case, broken error handling, race conditions, resource leaks;
   - security: injection, paths outside an allowed folder, secrets in code or logs;
   - performance only when it is clearly worse than before (a loop that now reads a file each time).
   Skip style, naming and formatting unless a project rule in AGENTS.md says otherwise.
4. Verify each candidate before you report it. Try to prove it wrong: read the code that would prevent it, check the callers, check the tests. Drop it when you cannot write a concrete input that fails.
   - When there are 3 or more candidates and spawn_agent is available, start one sub-agent per candidate with a self-contained prompt: the file, the line, the claim, and "Try to prove this claim wrong. Answer CONFIRMED or WRONG with the reason." Keep only the confirmed ones.
5. Report, most severe first. For each finding: `path:line`, one sentence that states the bug, and the input or state that makes it fail. Use report_findings for this: load it with tool_search "select:report_findings" when it is not in your tool list, then call it once with all verified findings (severity important for a bug the change adds, pre_existing for one that was there before, nit for a minor one). Do not repeat the findings as text. Without report_findings, write the same list as text. Then a short list of nice-to-have points, if any, separated from the bugs.
6. If nothing survived the check, call report_findings with an empty list, or say "No bugs found in <what you reviewed>", and name what you read. Do not invent findings to fill the report.
