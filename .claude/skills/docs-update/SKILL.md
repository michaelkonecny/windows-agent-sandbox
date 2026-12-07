---
name: docs-update
description: Bring the user docs (README.md and docs/) in line with the spec and code. Use after a commit that changes user-visible behaviour, or when asked to update the docs. Optional argument - a commit or range to diff instead of "since the last docs commit".
---

# docs-update

Goal: make `README.md` and `docs/` describe what sbx does now, touching only pages a change affects.

## Steps

1. Find the base: the last commit touching the docs — `git log -1 --format=%H -- README.md docs/`. An argument (commit or `a..b` range) overrides it.
2. List what changed since: `git log --oneline <base>..HEAD` and `git diff <base>..HEAD --stat`. Include uncommitted changes only if the user asks.
3. Keep only user-visible changes — see What counts. Nothing left → say so and stop.
4. Map each change to its page — see Page map. Read the changed spec sections and code, then the page.
5. Edit the affected pages from the spec and code, never from memory. Write only what's implemented — a spec section with no code yet isn't documented.
6. New user task with no page → add a page to `docs/`, link it from `README.md` (Docs list) and from `specs/spec.md` (Documentation).
7. Commit: `docs: <what changed>`, one commit per logical change.
8. Report: pages changed, and any change you skipped or were unsure about.

## What counts

User-visible:
- CLI commands, options, output wording, error messages, exit codes.
- Config keys, values, defaults, path rules.
- What a session gets: env vars, `PATH`, prompt, working folder.
- Install, uninstall, platform requirements.
- What a sandbox can and can't reach; network presets.
- TUI screens, keys, dialogs.
- Known limitations.

Not user-visible — skip: refactors, tests, build scripts, internal logging, technical design that doesn't change behaviour.

## Page map

| change in | page |
| --- | --- |
| spec: Sandbox lifecycle, Platform requirements; `tools/package.py` (zip layout) | `README.md` |
| spec: Configuration and its subsections, Session environment; `src/Sbx.Engine/Config/` | `docs/configuration.md` |
| spec: Credentials; `environment` sources, `@profile` targets | `docs/credentials.md` |
| spec: CLI, Start checks, Terminal, Edge cases; `src/Sbx/Cli/` | `docs/cli.md` |
| `specs/tui/spec.md`; `src/Sbx/Tui/` | `docs/tui.md` |
| spec: Filesystem isolation, Network isolation, Known limitations, Non-goals | `docs/security.md` |

One change often hits several pages (e.g. a new network preset → `configuration.md` and `security.md`).

## Style

- Write for users, not contributors: no build steps, internals, spike or stage references.
- Keep the existing style: terse, task-oriented, define a term where it first appears.
- Describe each command or option with a plain sentence of what it does (`Ends every session of the sandbox.`) — no `Function:` / `Role:` / `Goal:` label — then short bullets.
- Don't list what a command prints; describe what it does.
- Quote CLI output and messages exactly as the code prints them.
- Never contradict the spec; leave out detail users don't need.
- Don't bold the lead-in of list items; cross-reference sections by name, not number.
