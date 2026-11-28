# System Guardian v0.1
Windows 10/11 maintenance prototype. Run Start.cmd from a local folder. Basic audit does not need administrator rights. Respect PowerShell execution policy; do not bypass it.
- Scan system: CPU snapshot, RAM, disk, processes, startup, installed applications, running services and Defender.
- Preview / clean temp: permanent deletion only with confirmation, limited to top-level user .tmp/.temp files older than 14 days.
- Weekly audit ON: limited current-user task, Sunday 10 AM while signed in; audit only. OFF removes it.
- Reports stay in %LOCALAPPDATA%\SystemGuardian; review before sharing.
- Native Settings shortcuts for startup, apps, storage and power.
- Uninstall: disable weekly audit, close application, delete extracted folder and optionally local reports.
## Limitations
Not Windows-runtime tested, not a signed installer. No automatic app removal, service changes, GPU/thermal monitoring, recovery or AI decision engine yet. No guarantee of speedup. Cleanup is irreversible. Do not run against production workloads before validation.
