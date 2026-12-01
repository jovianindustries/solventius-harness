---
name: skill-creator
description: Use when the user wants to create a new skill, improve or fix an existing skill, or turn a repeated task into a skill.
---
Follow these steps to create or improve a skill.

1. Understand the task.
   - Ask what the skill must do and when it must be used. Ask for one or two example requests.
   - If the conversation already shows the task, use it. Do not ask again.
   - To improve a skill, read its SKILL.md first with use_skill (name, file "SKILL.md") or read_file.

2. Choose where it goes. Ask the user with ask_user_question:
   - This project: `.agents/skills/<name>/SKILL.md` (path relative to the workspace).
   - All projects: `$GLOBAL_SKILLS_FOLDER/<name>/SKILL.md` (use this full path). The user must approve every change there.
   - A skill with the name of a built-in skill replaces it.

3. Write SKILL.md with create_file. Use this shape:

   ---
   name: <name>
   description: Use when <situation>. <what it does, in one short sentence>.
   ---
   <instructions>

Rules for the name:
- Letters, digits, `-` and `_` only. Short and specific, for example `release-notes`.
- The folder name and the `name` field must be the same.

Rules for the description (the model sees only this until it loads the skill):
- Start with "Use when". Say the situation and the words a user would type.
- One or two sentences. At most 1024 characters. It goes into every request, so keep it short.
- Do not describe how the skill works. Say when to use it.

Rules for the instructions:
- Write numbered steps. One action per step. Use the imperative: "Read the log", "Ask the user".
- Name the exact tools, files and commands. Small models do not guess well.
- Say what the result looks like and when the task is done.
- Keep SKILL.md under 4000 characters. Put long reference text in extra files in the same folder.
- For an extra file, say which file to read and when: "For the API list, read api.md with use_skill and file".
- `$ARGUMENTS` is replaced with the text the user passes after `/<name>`.
- Never put API keys, passwords or personal data in a skill.

4. Check the result.
   - The tool result says "skill <name> is ready" or shows a warning. Fix every warning with edit_file.
   - Call use_skill with the name to check that the text loads.
   - Tell the user the skill name, the path, and that `/<name>` loads it. The Skills list in your instructions updates after `/reset`.

5. To improve a skill, change one thing at a time with edit_file. Keep what works.
