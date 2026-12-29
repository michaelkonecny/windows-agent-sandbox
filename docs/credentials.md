# Credentials

A sandbox doesn't see your host logins. Give it the ones it needs, per sandbox, in its [config](configuration.md). Whatever you give is usable by the agent; the `network` setting still limits where it can be sent.

Three ways, best first:

| way | use for | config |
| --- | --- | --- |
| env var from a host file or host env var | tokens: Claude Code, `GH_TOKEN`, `AZURE_DEVOPS_EXT_PAT` | `environment` with `file` or `env` |
| linked login | files tools only read, e.g. SSH keys | `mounts` with `target: "@profile/..."` |
| log in inside the sandbox | anything else | nothing — the login stays in the sandbox profile |

## Claude Code

1. On the host, create a long-lived token: `claude setup-token`.
2. Save it to a file outside any folder you mount, e.g. `~/.sbx/claude-token`.
3. In the config:

   ```json
   "network": "claude-api-only",
   "environment": {
     "CLAUDE_CODE_OAUTH_TOKEN": { "file": "~/.sbx/claude-token" }
   }
   ```

4. `sbx start`, then run `claude`.

sbx points Claude Code's config folder into the sandbox profile, so its settings, history and sessions stay per sandbox. For a config folder per session, set `"CLAUDE_CONFIG_DIR": "@session/claude"` in `environment` (see [configuration](configuration.md), Sandbox folders). It starts empty every session — no history, `claude --resume` or onboarding state carried over. A `settings.json` for it can come in as a mount with `"target": "@session/claude/settings.json"`.

Claude Code's status line ends with `[sbx:<sandbox name>]`. Each shell's `claude` passes a settings file sbx writes at each start (`claude --settings`), so sbx never changes your Claude Code settings. The status line you set in Claude Code's user settings (`settings.json` in the session's `CLAUDE_CONFIG_DIR`) keeps running; the tag goes at the end of its last line. A project's own status line (in its `.claude/settings.json` or `.claude/settings.local.json`) doesn't show in a sandbox. Starting Claude Code by full path, from a cmd batch file or from another program skips sbx's `claude`, so the tag is missing.

Don't mount your host `~/.claude` — hooks and settings there run commands outside the sandbox.

## GitHub CLI and other tokens

Read the token from a host env var:

```json
"environment": {
  "GH_TOKEN": { "env": "GH_TOKEN" }
}
```

`GH_TOKEN` must be set in the terminal you run `sbx start` from. Use `network: "all"` — `claude-api-only` doesn't allow GitHub.

## SSH keys

Link your `~/.ssh` folder into the sandbox profile, read-only:

```json
"mounts": [
  { "source": ".", "mode": "rw" },
  { "source": "~/.ssh", "target": "@profile/.ssh", "mode": "ro" }
]
```

SSH needs `network: "all"`.

## Logging in inside the sandbox

Any login you make inside a session is saved in the sandbox profile and kept across sessions. It's never visible on the host or in other sandboxes. `sbx rm` deletes it.

## Keep tokens out of

- the config file as a plain string — it's readable inside the sandbox and often committed.
- your persistent Windows env vars (System → Environment Variables) — every sandbox can read them.
