---
name: init
description: Use when the user wants an AGENTS.md written or updated for the workspace.
---
Write a short AGENTS.md for this workspace, so a coding agent can work here without exploring first.

Extra wishes from the user: $ARGUMENTS
If that line is empty, follow the steps below only.
If that line starts with `.solv`, the file is `.solv/AGENTS.md`, and the rest of the line holds the extra wishes. Otherwise the file is `AGENTS.md` in the workspace root. Below, "the file" means this path.

1. Explore before you write. Use list_dir on the workspace root, then glob and read_file on what matters:
   - build and package files (for example *.csproj, *.sln, package.json, pyproject.toml, Cargo.toml, go.mod, Makefile),
   - the README, CI files (.github/workflows), scripts folders,
   - the test folders and one test file, to see the test framework.
   Do not read every file. Stop when you know how to build, test and run the project.
2. Check if the file exists.
   - If it exists, read it. Tell the user what you would add or change, and ask with ask_user_question before you change it. Then use edit_file. Never replace the whole file without asking.
   - If it does not exist, create it with create_file.
3. Use these sections, and leave out a section that has nothing true to say:
   - What the project is: one or two sentences.
   - Build and test: the exact commands, including how to run one test.
   - Layout: the main folders, one line each.
   - Code rules: only rules you saw in the code or the docs (style, naming, patterns). Do not invent rules.
4. Write only facts you checked in the files. If you are not sure about a command, say so in the file.
5. Keep it short: under 60 lines. The file goes into every system prompt.
6. Leave out API keys, passwords, tokens and personal data.
7. When done, tell the user the file path. The next session in this workspace loads it automatically. When both files exist, both load and the root AGENTS.md wins.
