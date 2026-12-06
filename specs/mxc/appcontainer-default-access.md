# What Windows opens to every AppContainer

Last updated: 2026-12-06

Goal: list what a sandbox can reach because of Windows' own ACLs, independent of anything sbx grants.

Method:
- Scan every file, folder and registry key for its own (not inherited) ACL entry naming `ALL APPLICATION PACKAGES` (S-1-15-2-1) — the SID every AppContainer carries. Also recorded: `ALL RESTRICTED APPLICATION PACKAGES` (S-1-15-2-2), which only less-privileged AppContainers carry.
- Collapse entries to roots: keep an entry only if it grants more than its nearest scanned ancestor passes down, or grants write, or denies.
- Find holes: folders under the open trees that block inheritance and name no AppContainer.
- Scripts: `poc/mxc-spikes/aap_scan.py`, `aap_summarize.py`, `aap_holes.py`. Raw output: `C:\Users\michael\code\experiments_output\mxc-spikes\aap-scan_{fs_rep2,reg_rep1,reg_rep2}\`.

| scan | objects | with own entry | unreadable by the host user | roots |
| --- | --- | --- | --- | --- |
| `C:\` | 739,761 | 187,509 | 403 | 3,854 (3,767 are files in `C:\Windows\WinSxS\FileMaps`) |
| `HKLM` | 423,258 | 148,927 | 1,111 | 117 |
| `HKCU` | 8,779 | 125 | 0 | 59 |

Notes:
- Machine: Windows 11 build 26300 (the experiment VM), with its installed software. Other builds and machines differ.
- ACL view only: not checked from inside a container. MXC's policy can narrow it; nothing widens it.
- An AppContainer needs both its own grant and the host user's, so objects the host user can't read are closed to it too.
- Not covered: named pipes, devices, COM activation permissions, other kernel objects, other drives, capability SIDs (they apply only to containers granted capabilities; sbx grants none).

## Filesystem

Read + execute, whole tree (inherited by everything below):
- `C:\Windows`
- `C:\Program Files`
- `C:\Program Files (x86)`

Holes in those trees (inheritance blocked, no AppContainer entry — closed with everything below):

| tree | holes |
| --- | --- |
| `C:\Windows` | `WinSxS\InstallTemp`, `tracing`, `Tasks`, `TAPI`, `Registration`, `Installer`, `AppReadiness`, `Logs\MeasuredBoot`, `Help\OEM`, `Help\Corporate`, `appcompat\{UA, Programs, Backup, appraiser}` |
| `C:\Windows\System32` | `winevt`, `wbem\{Repository, Logs, AutoRecover}`, `Tasks`, `Ipmi`, `GroupPolicy`, `GroupPolicyUsers`, `spp\store\2.0`, `ras\SSTPProxy`, `Microsoft\Protect\S-1-5-18`, `Microsoft\Crypto\RSA\MachineKeys` |
| `C:\Windows\SysWOW64` | `wbem\{Repository, Logs, AutoRecover}`, `Tasks`, `Ipmi`, `GroupPolicy`, `GroupPolicyUsers` |
| Program Files | `C:\Program Files\ModifiableWindowsApps`, `Windows Sidebar\Shared Gadgets` (both Program Files folders) |

Also closed: ~50 folders the host user can't read either (e.g. `System32\config`, `C:\Windows\Temp`, `Prefetch`, `C:\Program Files\WindowsApps`).

Denied explicitly: `C:\Windows\debug` (all access, all AppContainers).

Writable by every AppContainer:

| folder | access |
| --- | --- |
| `C:\ProgramData\Microsoft\Windows\WER\ReportArchive` | read, write, delete |
| `C:\ProgramData\Microsoft\Windows\WER\ReportQueue` | read, write, delete |
| `C:\ProgramData\Microsoft\Windows\WER\Temp` | read, write, delete |
| `C:\ProgramData\Microsoft\MapData` | read, write |

Readable outside the three trees:

| place | what |
| --- | --- |
| `C:\ProgramData\Microsoft` | `AppV\Setup`; `Device Stage\…` (4 folders); `Speech_OneCore`; `Storage Health`; `UEV\{InboxTemplates, Scripts, Templates}`; `Windows Defender` (top folder and `Payloads`, `Platform`, `Snapshots` themselves; the current platform version's folder); `Windows Defender Advanced Threat Protection`; `Windows Security Health\Health Advisor`; under `Windows\`: 3 cache `.db` files, `DeviceMetadataCache\dmrccache`, `DeviceMetadataStore`, `OneSettings`, `Parental Controls`, Start Menu `desktop.ini` files, the Windows PowerShell Start Menu folder |
| `C:\ProgramData` (other) | `regid.1991-06.com.microsoft`, `USOPrivate`, `USOShared\Logs\System` |
| `C:\Users\Default` | Start Menu, SendTo and WinX `desktop.ini` files and shortcuts; `AppData\Roaming\Microsoft\Spelling`; `AppData\Local\Microsoft\WindowsApps` (the folder itself) |
| `C:\Users`, `C:\Users\Public` | `desktop.ini` files, one `.library-ms` file |
| host user's profile | 4 shell cache files in `AppData\Local\Microsoft\Windows\Caches` |

## Registry

Readable:
- `HKLM` root, `HKLM\SOFTWARE`, `HKLM\SYSTEM` — passed down to subkeys: in effect all machine-wide configuration, except keys that block inheritance (`HKLM\SAM\SAM` and `HKLM\SECURITY` are closed to the host user too). The other 113 HKLM roots re-grant below protected keys, mostly COM registrations under `SOFTWARE\Classes`.
- `HKCU\AppEvents`, `HKCU\Control Panel`, `HKCU\Environment`, `HKCU\EUDC`, `HKCU\Keyboard Layout`, `HKCU\Printers`, `HKCU\Software\Classes`, `HKCU\Software\Policies`.
- 39 keys under `HKCU\Software\Microsoft`, among them `Windows\CurrentVersion\Internet Settings`, `Windows\CurrentVersion\Explorer`, `Windows\CurrentVersion\Themes`, `Windows NT`, `Internet Explorer`, `Speech`.
- Not readable: the rest of `HKCU\Software` (third-party applications' settings).

`HKCU\Environment` holds the host user's persistent environment variables — readable by every AppContainer, whatever environment its process was started with.

Writable by every AppContainer:

| key | access |
| --- | --- |
| `HKLM\SOFTWARE\Microsoft\MSLicensing\Store`, `HKLM\SOFTWARE\WOW6432Node\Microsoft\MSLicensing` | read, write |
| `HKLM\SOFTWARE\[WOW6432Node\]Microsoft\Windows Media Foundation\PlayReady\LSRD` | full |
| `HKLM\SOFTWARE\[WOW6432Node\]Microsoft\Windows\CurrentVersion\PlayReady\Troubleshooter` | full |
| `HKLM\SYSTEM\{ControlSet001, CurrentControlSet}\Control\USB\AutomaticSurpriseRemoval` | full |
| `HKLM\SYSTEM\{ControlSet001, CurrentControlSet}\Services\BTAGService\Parameters\Settings` | write only |
| `HKLM\SYSTEM\Software\Microsoft\TIP` (+ `AggregateResults`, `TestResults`) | full |
| `HKCU\PersistentPropertyBag` (+ `setup`, `vctip`, `vs_setup_bootstrapper`) | read, write |
| `HKCU\Software\Microsoft\input\TypingInsights` | read, write |
