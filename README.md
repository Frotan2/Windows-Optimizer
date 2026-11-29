# System Guardian — Windows maintenance preview

**Unsigned experimental preview, not a stable release.** Supported target: x64 Windows; exact OS, hardware, and interactive UI compatibility remain to be verified on the owner's machine. Install only after the exact commit has passing CI, initially in an isolated Windows environment. Do not bypass Windows security warnings.

## Available features
- Memory diagnosis: native physical availability, commit, cache and kernel pools, grouped process private allocation and non-additive working sets.
- Bounded read-only disk and project metadata scanner; folder/file logical sizes, project markers and observed dates. No project removal or automatic app termination. Partial coverage and unknown values explicitly labeled.
- One-step Smart review, measured resource and bounded maintenance findings, recovery reminders, searchable observed application inventory and local audit history table. No irreversible action without individual approval or the separately authorized narrow recurring Temp policy.
The canonical desktop now uses native WPF; previous WinUI source is retained for investigation and not packaged.
- Local CPU/RAM/disk/battery readings, on-demand process CPU delta and optional NVIDIA GPU/VRAM/temperature query with unavailable values distinguished; inventory of observed startup entries and large process working sets.
- Read-only recommendations for measured RAM/disk pressure, review-only startup inventory, and possible duplicate entries; supported Windows Settings links for startup, software, storage, power, updates and security.
- Explicit opt-in current-user scheduled audit, idle and AC power only; bounded local CPU/RAM/system-drive history and advisory recommendations stay local; a windowless worker is used on new task registrations. Disable it at any time. Uninstall removes the owned task and retains reports.
- Manual temporary-file cleanup: preview and select old top-level .tmp/.temp files in the current user's local fixed NTFS Temp directory. No recursive or elevated deletion. Optional one-shot deferred execution is limited to 1–20 individually selected, explicitly approved exact identities; expires in 24 hours. It requires a later enabled idle audit, verified AC, measured low CPU/RAM and no detected protected workload. Revalidate each file and conditions; no replay or blanket cleanup of user folders. Cancellation and audit disable/uninstall discard pending approvals. Same-user local state is not a security boundary against malicious code running as that user. Explicit confirmation, exact file identity and path verification, hard-link/reparse/lock guards, one-use preview, verified readback. Permanent deletion is not reversible. Approval and outcome records stay in LocalAppData/SystemGuardian/cleanup-history.

- Optional explicit power-plan changes with previous-plan recovery and readback; High Performance requires verified AC at activation. No automatic changes. Restore before uninstall; Windows Power Options remains available.

- Current-user Run inventory with narrowly allowlisted, individually confirmed removal and saved-value restore for known standard Spotify/Steam commands. No other app or service is changed; external conflicts block restore. Windows registry does not provide atomic compare-and-delete; close the relevant app/settings before changing its registration. Restore before uninstall.

## Not available
Automated changes to third-party apps, startup or services, privileged broker, system-wide service, general app/service rollback, automatic workload-driven power profiles, verified physical GPU compatibility, CPU temperature and SMART integration, external AI control, automatic updates. The owner accepts unsigned personal builds, but Windows security controls must remain enabled. Architecture documents describe intended design, not shipped capabilities.

## Build and test
The canonical Windows build is `installer/build.ps1` (requires .NET SDK and Inno Setup on build machine). The generated installer packages self-contained WPF, CLI and windowless worker; the end user does not need an SDK. The CI workflow runs Core tests, Windows safety integration tests, Pester, compilation and actual installer/WPF launch/CLI/task lifecycle smoke tests. The personal release workflow publishes the exact tested unsigned EXE from main after successful CI (including upgrade) and CodeQL on that same push commit. Download the EXE and SHA256SUMS.txt from GitHub Releases. Manual Release preview remains an optional fallback. Stable publication remains disabled. Build artifacts include a SHA-256 manifest. The canonical CI validates installation and launch; CodeQL includes the shipped desktop and worker.

- `dotnet test tests/SystemGuardian.Core.Tests -c Release`
- `dotnet test tests/SystemGuardian.Windows.Tests -c Release` (Windows NTFS only; isolated fixtures)
- `Invoke-Pester tests/SystemGuardian.Tests` (Windows)

See [implementation status](IMPLEMENTATION_STATUS.md), [architecture](docs/ARCHITECTURE.md), [threat model](docs/THREAT_MODEL.md) and [roadmap](docs/ROADMAP.md). License: MIT.

Active monitoring: choose Enable active monitoring in Automation to collect approximate 15-minute snapshots while signed in on AC. The latest high-memory diagnosis stays local; no resident service or automatic process termination. Existing idle audit can be restored by disabling then enabling idle audit (disable also cancels pending deferred cleanup).

0.6.1: optional deep metadata scan, fair sibling scan budgets, generated dependencies excluded from project detection, bounded 16-snapshot pressure history, and direct switching between active and idle task modes. Use Windows Storage Sense for supported automatic storage maintenance; projects and unfamiliar files remain review-only.

0.6.2 optional recurring Temp policy: disabled by default, separate explicit category consent expires after 14 days. At most one attempt per 24 hours, ten eligible top-level local NTFS .tmp/.temp files created and last written over 60 days ago, 128 MiB logical total. Require low system-drive space on same Temp volume, AC, idle and live workload checks; exact handle identity verified per file. No projects, personal folders, apps or services targeted. Old age alone does not establish disuse. An interrupted/unverified batch stops future runs until reviewed. Disable policy or audit to revoke, uninstall cancels authorization. Windows Storage Sense remains the preferred general automatic storage maintenance option. Same-user records are not a security boundary. Physical idle and disk behavior remain unverified.
