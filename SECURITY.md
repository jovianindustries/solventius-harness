# Security

## Report a problem

**Do not open a public issue.** Report it privately:
[GitHub › Security › Report a vulnerability](https://github.com/jovianindustries/solventius-harness/security/advisories/new).

Include the solv version (`solv --version`), your operating system, the session mode, and the steps to reproduce.
solv is a one-person project: you get an answer within 7 days. A confirmed problem is fixed in the next release and
credited in the changelog, unless you prefer not.

## Supported versions

Only the latest release. Update with `solv --update`.

## In scope

- A tool reads, lists or changes a path blocked by `.solv/.ignore`, other than through the shell (a documented limit).
- A tool call runs without asking in a session mode that should ask (Manual, Edit, Plan, Restricted), also when the
  model was tricked by text in a file or web page (prompt injection).
- File tools reach outside the workspace in a mode other than `Full`.
- An API key appears in a tool result, a log, a transcript or a saved session.
- The web UI accepts a request without the token, or leaks the token.
- `--update` installs a file whose SHA-256 does not match the release.
- `"private": true` still saves or logs a prompt.

## Not in scope

- What a session mode allows by design: `Auto` runs commands the classifier allows, `Full` runs everything.
- Shell commands that reach blocked files (see the wiki: [Working with NDA files](https://github.com/jovianindustries/solventius-harness/wiki/NDA-files)).
- The web UI over plain HTTP on an untrusted network (the wiki says to use a trusted network or Tailscale).
- Problems in a model server, an MCP server or a model itself.
