# Security

What a sandbox can and can't reach, and the gaps.

## What sbx protects against

sbx stops an agent from accidentally damaging your machine or leaking your code and secrets: it can't read what you didn't give it, write outside its folders, or send data where its network preset doesn't allow.

It isn't hardened against a skilled attacker trying to escape, and isn't meant for running untrusted code from unknown sources.

## How

Each session runs in an AppContainer — Windows' own low-privilege sandbox for apps — created through Microsoft Execution Containers (MXC). Each session gets its own container identity. sbx changes no file permissions on your machine and needs no admin rights.

## Files

A session can:
- read and write its `rw` mounts, and read its `ro` mounts — at their real paths.
- read and write its sandbox profile (its home folder).
- read `<project>\.sbx\` only — even inside a `rw` project mount, so it can't change its own config.
- read `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)` and sbx's install folder.
- list the names of folders next to the path of each mount (e.g. other folders in `C:\Users\<you>`), but not their contents.

Everything else is denied: the rest of your profile, other projects, other sandboxes, and writing anywhere outside its mounts and profile (`C:\`, `C:\Windows`, `C:\ProgramData`, `C:\Users\Public` included).

## Network

Two layers, both defaulting to no network:

1. Windows' kernel network filter blocks the container's traffic per preset. Under `none`, everything. Under `claude-api-only`, everything except the session's own proxy.
2. Under `claude-api-only`, a proxy per session allows only HTTPS to the listed Anthropic domains and plain-HTTP certificate checks. It refuses IP addresses and checks that the TLS handshake names the same domain. It doesn't decrypt traffic.

If the proxy dies, or a tool ignores the proxy, traffic is blocked — never sent direct.

## Between sandboxes

Sandboxes can't read or write each other's files or profiles, or touch each other's processes. Two sessions of one sandbox share files, not processes.

## Known limitations

Accepted trade-offs, not bugs:

- Folder names next to the path to each mount are visible (e.g. every project next to the current one, top-level entries of your profile). Contents aren't. Folders created after a session starts stay visible until the next start.
- Under `claude-api-only`, the allowed plain-HTTP certificate checks can carry data in their URL — a slow leak route, accepted so certificate checks work.
- Name lookups (DNS) may leave the sandbox under every preset, since Windows resolves names outside the container; data hidden in a looked-up name could reach that domain's DNS server. Not verified.
- Your persistent user and system env vars are visible in every sandbox. Keep tokens out of them (see [credentials](credentials.md)).
- Windows lets every AppContainer write a few shared places (Windows Error Reporting folders, a few registry keys), so sandboxes can leave data there that other sandboxes can read.
- MXC sends four telemetry events per container to Microsoft; no setting turns them off.
- Any process in a sandbox can record from your default microphone; no setting blocks it. The network preset still limits where a recording can be sent.
- Claude Code's voice dictation (`/voice`) crashes Claude Code in a sandbox, unless workaround `claude-voice` is on (see [configuration](configuration.md), `workarounds`).
- Processes in one sandbox can't reach each other over loopback under `claude-api-only`.
- `ping` (ICMP) never works.
- Windows PowerShell 5.1's `Invoke-WebRequest` / `Invoke-RestMethod` need `-Proxy $env:HTTPS_PROXY` under `claude-api-only`. pwsh, curl and git need nothing.
- PowerShell 7 from the Microsoft Store can't run in a sandbox; install it from the MSI.
- Claude Code's status line lacks the `[sbx:<name>]` tag when `claude` isn't typed by name in the session's shell (full path, a cmd batch file, cmd's launch command, another program). A project's own status line (`.claude/settings.json`, `.claude/settings.local.json`) doesn't show in a sandbox. Until you trust the folder in Claude Code, the status line is blank, tag included.
- git-bash: a `PROMPT_COMMAND` set in your bash startup files replaces sbx's — no prompt tag and no launch command then.
- Closing the terminal ends the session; sessions don't survive a reboot.
- Linked login files (`target: "@profile/..."`) split from the host copy when a tool saves by replacing the file.
