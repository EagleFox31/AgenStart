# ADR-0010: Install from the winget catalogue when the WinGet client is missing

- Status: Accepted
- Date: 2026-12-15
- Decision owners: AgenStudio / AgenStart
- Related: ADR-0008 (COM download backend), issue #178

## Context

Older or stripped Windows machines (LTSC, Windows 10 before App Installer, offline images) have no
`winget.exe`. AgenStart then reported the WinGet provider as not installed and could install nothing.
The winget catalogue itself is open data: the `source2.msix` index on the Microsoft CDN and the
manifests in `microsoft/winget-pkgs`.

## Decision

1. When no WinGet client is found and a catalogue source is configured, the existing `WinGetProvider`
   switches to a catalogue mode. It is not a second provider: provider ids must stay unique.
2. Resolve: look the package id up in `Public/index.db` from `source2.msix` (downloaded once per run).
3. Prepare: read the installer manifest, pick an installer by architecture, minimum OS version and
   scope, download it over https only, and verify its SHA256 against the manifest before anything runs.
   A mismatch deletes the download and fails with `winget-catalogue.hash-mismatch`.
4. Only installers with a known silent invocation are used: msi, wix, inno, nullsoft, burn, and exe
   with a manifest silent switch. msix, zip, portable and exe without switches are refused with
   `winget-catalogue.no-silent-installer`.
5. Install reuses the prepared-installer path (hash re-check, msiexec or switches, reboot codes).
6. When the client is present, nothing changes: the catalogue is never queried.

## Consequences

- AgenStart installs most catalogue applications on machines without winget.
- Dependencies, agreements and `ExpectedReturnCodes` from manifests are not handled in this mode.
- The fallback triggers only when the client is missing, not when it is present but unhealthy.
