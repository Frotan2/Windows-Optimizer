# System Guardian — Compatibility Matrix

| Capability | Windows 10 21H2+ | Windows 11 21H2+ | Windows Server 2019+ | Notes |
|---|---|---|---|---|
| Core engine / UI (WPF) | ✅ | ✅ | ⚠️ (no desktop shell) | Server: headless/Cli/Service only. |
| CIM/WMI monitoring | ✅ | ✅ | ✅ | MI CIM preferred over legacy `System.Management`. |
| Performance Counters | ✅ | ✅ | ✅ | Some counters absent on Server Core. |
| ETW tracing | ✅ | ✅ | ✅ | Decoding limited to safe, documented providers. |
| Task Scheduler integration | ✅ | ✅ | ✅ | Via `Microsoft.Win32.TaskScheduler`. |
| System Restore | ✅ (Pro/Home) | ✅ | ⚠️ | Server uses VSS/WBAdmin; restore points may be disabled. |
| Storage Sense | ✅ | ✅ | ❌ | Server: manual cleanup only. |
| Defender status | ✅ | ✅ | ✅ | `Get-MpComputerStatus` equivalent via CIM/AMSI. |
| GPU/thermal sensors | ⚠️ | ⚠️ | ⚠️ | Vendor SDKs license-restricted; surfaced only via compliant adapters. |
| Battery / power | ✅ (mobile) | ✅ (mobile) | ❌ | Desktops report `Unsupported`. |
| BitLocker status | ✅ | ✅ | ✅ | Read-only; never modified. |
| Privilege Broker (elevated) | ✅ | ✅ | ✅ | Requires admin install. |

## Editions
- **Home / Pro / Enterprise / Education**: full feature set.
- **Server (Desktop Experience)**: full minus the desktop shell (use Cli/Service).
- **Server Core / Nano**: Cli + Service only; UI excluded.

## Privilege model
| Component | Runs as |
|---|---|
| `SystemGuardian.Desktop` (UI) | Standard user (no elevation prompt on launch). |
| `SystemGuardian.Service` (agent) | `LocalService` / virtual account (standard). |
| `SystemGuardian.PrivilegeBroker` | Elevated, on-demand, code-signed, allow-listed. |

## .NET support
- Targets **.NET 8 LTS** (supported through Nov 2026+; LTS).
- Self-contained deployment option removes runtime dependency.
- Windows-specific assemblies target `net8.0-windows` (Windows Desktop SDK).
