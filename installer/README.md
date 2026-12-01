# Installer & Distribution

System Guardian ships one path: an **Inno Setup** `.exe` installer built by
`installer/build.ps1`. It packages self-contained builds of the WPF desktop,
CLI and windowless audit worker — the end user needs no .NET SDK, Git,
Terminal or GitHub account.

## Build (developer machine)

- Requirements: .NET 8 SDK, Inno Setup 6 (auto-installed via choco if missing).
- Build + package:

  ```powershell
  powershell -ExecutionPolicy Bypass -File installer/build.ps1
  ```

  Outputs `installer/dist/SystemGuardian-Setup-x64.exe` plus
  `installer/dist/SHA256SUMS.txt` (SHA-256 of the setup binary).

## Verify a download

```powershell
Get-FileHash .\SystemGuardian-Setup-x64.exe -Algorithm SHA256
```

Compare with `SHA256SUMS.txt` from the same GitHub Release. Checksums prove
integrity of the download, not publisher identity: builds are unsigned unless
the owner runs `sign.ps1` with their own Authenticode certificate. CI never
signs and never labels a build "verified".

## Upgrade & uninstall

- **In-place upgrade**: run a newer Setup over an existing install; settings,
  recovery records and reports under `%LOCALAPPDATA%\SystemGuardian` are kept.
  `upgrade-test.ps1` exercises install → upgrade → uninstall on CI.
- **Uninstall**: registered clean uninstall removes app, CLI, worker and the
  owned scheduled audit task. Local reports are kept unless removed manually.

## Signing

Unsigned builds are **never** labeled as verified. Run `installer/sign.ps1`
with an owner-provided Authenticode certificate to produce signed binaries.
CI does not sign automatically because the certificate/secret must not live
in the repository.
