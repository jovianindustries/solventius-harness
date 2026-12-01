---
name: handoff
description: Use when the user wants to hand off the current conversation to a new session or another agent, or asks for a handoff document or summary to continue the work later.
---
Write a handoff document so a fresh agent can continue this work.

What the next session is for: $ARGUMENTS
If that line is empty, cover the work in general. Otherwise, focus the document on that goal.

1. Write the document with create_file as `.solv/HANDOFF.md` in the workspace. Never write it to the workspace root. If the file exists, replace it without asking: delete it with delete_file_or_folder, then create it.
2. Use these sections:
   - Goal: what the user wants, in one or two sentences.
   - State: what is done, what is in progress, what is not started.
   - Decisions: choices made and why, so the next agent does not repeat the discussion.
   - Open questions: what still needs the user's answer.
   - Next steps: a short numbered list, first step first.
   - Files: the files that matter, with one line each on why.
   - Suggested skills: the skills the next agent should load with use_skill, and when.
3. Refer to specs, plans, issues, commits and diffs by path or URL. Do not copy their content.
4. Leave out API keys, passwords, tokens and personal data.
5. Keep it short. The next agent reads it in a fresh context.
6. When done, tell the user the file path. The next session in this workspace loads it automatically.
