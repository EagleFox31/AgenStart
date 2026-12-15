# ADR-0008: WinGet COM API as the download backend

- Status: Accepted
- Date: 2026-12-07
- Decision owners: AgenStudio / AgenStart
- Related: ADR-0002, ADR-0004, `docs/architecture/installation-orchestrator.md`

## Context

The installation page prepares packages with `winget download`. AgenStart reads progress from the CLI
output: it parses the redrawn progress bar text (`WinGetProgressParser`). This works, but it depends on
text that WinGet can change in any release, on the console locale, and on the bar being drawn at all.

WinGet 1.6 and later expose the same download through the COM API `Microsoft.Management.Deployment`
(contract 7): `PackageManager.DownloadPackageAsync`. That API reports progress as typed values: state,
bytes downloaded and bytes required. On the server, it runs the same workflow as the CLI: download,
hash check, rename, manifest export. It therefore leaves the same files, and the existing inspection
(`WinGetPreparedPackageInspector`) does not change.

## Decision

1. **COM first, CLI as the safety net.** By default `WinGetProvider` downloads through COM
   (`WinGetDownloadBackend.ComWithCliFallback`). The CLI takes over only when COM cannot be used at
   all:
   - the server is missing or unregistered;
   - the contract is too old;
   - the process is elevated or SYSTEM;
   - the catalog connection fails;
   - the server disconnects.

   It always starts from an emptied directory. A real package failure (not found, agreement,
   network, hash, policy) is reported as such and never retried through the CLI. Missing, too old
   and elevated disable COM for the rest of the process.
2. **Boundary.**
   - `IWinGetComClient` and the outcome mapping live in `AgenStart.Platform.Windows` (`net10.0`, no
     WinRT).
   - The adapter (`WinGetComClient`, `WinGetComActivator`) lives in the new
     `AgenStart.Platform.Windows.WinGetCom` project (`net10.0-windows10.0.26100.0`).
   - The adapter uses the official `Microsoft.WindowsPackageManager.ComInterop` package and its
     precompiled projection.
   - Only the Desktop references the adapter.
3. **Activation.**
   - Out of process only: `MicrosoftManagementDeployment-FactoryLinkage=none`.
   - Every object is created by CLSID, the way `Microsoft.WinGet.Client` does it.
   - Calls run on the thread pool (MTA), never on the UI thread.
4. **Same diagnostics.** COM statuses and extended error codes map onto the codes the CLI path
   already reports (`WinGetComOutcomeMapper`, `WinGetResultNormalizer.NormalizeHResult`).
5. **Override for diagnosis.** `AGENSTART_WINGET_DOWNLOAD_BACKEND=auto|com|cli`.

## Why ADR-0004 does not block this

ADR-0004 rejected the COM API **for uninstall execution in v1**:

- it needs a Windows TFM;
- it has limits in elevated contexts;
- it duplicates the CLI path.

Here:

- The scope is download only, in the non-elevated main application (ADR-0002 §1). The elevated case
  is detected up front and goes to the CLI.
- The duplication is deliberate and bounded. COM replaces text parsing with typed progress, and the
  CLI stays as the fallback.
- The Windows TFM is confined to the adapter and the Desktop, which only runs on Windows.

Uninstall stays on the CLI.

## Alternatives considered

- **Keep the CLI only.** Rejected: progress stays tied to console text.
- **Run CsWinRT on the WinMD ourselves.** Rejected: the official package already ships the
  projection.
- **The in-process factory (`winrtact.dll`).** Rejected: it fails under AnyCPU builds. It would only
  serve elevated callers, which already have the CLI.
- **PowerShell `Microsoft.WinGet.Client`.** Rejected: it adds a PowerShell host, and its progress is
  coarser.

## Consequences

- The Desktop and its tests target `net10.0-windows10.0.26100.0` (minimum 10.0.19041). The
  self-contained release grows by the Windows SDK projection (about 25 MB).
- WinGet runs at most min(cores − 1, 3) COM downloads at once. Further ones report `Queued`, and the
  UI shows "waiting for WinGet".
- Pause and cancel cancel the COM operation. The adapter waits up to 5 s for it to stop before the
  directory is deleted.
- There is still no HTTP `Range` resume and no bandwidth limit (unchanged).

## RAIDER exceptions

- **Not covered by automated tests: `WinGetComClient` and `WinGetComActivator`.** They talk to the
  real WinGet server, which tests must never start. The provider logic, the fallback and the mapping
  are covered with a fake `IWinGetComClient`. A real check is a manual step: run with
  `AGENSTART_WINGET_DOWNLOAD_BACKEND=com` on a small package.

## Verification

This ADR is implemented when tests prove that:

- a COM download that succeeds is inspected and becomes `Ready`, with no CLI call;
- typed progress reaches the UI, and the throttle and queued message apply;
- each infrastructure failure falls back to the CLI on an empty directory and calls the fallback hook;
- package failures do not fall back and keep the CLI diagnostic codes;
- the timeout is reported as `TimedOut` and a caller cancellation as `Cancelled`;
- the `Com` backend never runs the CLI.
