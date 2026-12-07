# Installation queue, package preparation and execution orchestrator

## Purpose

The application-layer installation boundary turns a user-approved software selection into a controlled installation session.

The orchestrator does not construct shell commands and does not know WinGet command-line arguments. It consumes typed package-provider contracts and normalized installed-software state.

```text
User-approved selection
        |
        v
InstallationOrchestrator
        |
        +--> IInstallationVerifier --> normalized software inventory
        |
        `--> IPackageProvider
                |
                +--> Resolve exact trusted package
                +--> optional bounded preparation
                `--> sequential installer execution
```

## Approval boundary

Only selections with `Approved = true` enter the executable queue. Non-approved selections remain in the final report as `Skipped`.

AgenStart never installs a recommendation merely because it was suggested.

## Two-layer state model

Terminal queue state remains intentionally small:

```text
Queued
Running
Succeeded
Failed
Skipped
Cancelled
```

A separate activity state explains what an item is doing while it is still in the queue:

```text
Waiting
Resolving
Downloading
Ready
Installing
Verifying
Completed
Failed
Skipped
Cancelled
```

This separation lets the UI expose `Downloading`, `Ready` and `Installing` without weakening the deterministic queue/report model.

## Bounded preparation pipeline

AgenStart v0.2 can prepare trusted packages ahead of installation when a provider implements `IPreparablePackageProvider`.

The default preparation concurrency is **3** and is constrained to **1–3**. Installer execution concurrency remains **exactly 1**.

```text
approved items
     |
     v
pre-verification
     |
     v
exact resolve
     |
     +---- preparation worker 1 ---- Downloading -> Ready
     +---- preparation worker 2 ---- Downloading -> Ready
     `---- preparation worker 3 ---- Downloading -> Ready
                                      |
                                      v
                           deterministic sequence
                                      |
                                      v
                             Installing (one only)
                                      |
                                      v
                                  Verifying
```

Preparation failures are item-local. A failed download does not corrupt or reorder other queue items.

Providers that cannot safely prepare a package return `Unsupported`; the item remains eligible for the provider's normal trusted sequential installation path.

## Windows / WinGet preparation

For the public `winget` source, `WinGetProvider` may use `winget download` with:

- exact package ID;
- exact configured trusted source;
- AgenStart-owned absolute download directory;
- explicit package/source agreement flags only when the user approved them;
- no force, override or hash-bypass flags.

The Microsoft Store source is deliberately excluded from direct preparation in this version because its account/licensing flow remains owned by WinGet.

**Download backend (ADR-0008).** The Desktop downloads through the WinGet COM API (`DownloadPackageAsync`, typed progress) with the same constraints: exact ID, trusted source, AgenStart-owned directory, approved agreements only, no hash bypass. The CLI above is the fallback when COM is unusable (missing, too old, elevated, catalog connection failed, server gone); package failures are never retried through the CLI. `AGENSTART_WINGET_DOWNLOAD_BACKEND=auto|com|cli` overrides the choice. Both backends leave the same files, so the steps below are shared.

After WinGet downloads a package, AgenStart:

1. reads the WinGet-emitted merged manifest;
2. matches the expected exact package identifier;
3. requires the manifest installer SHA-256;
4. independently re-hashes the downloaded installer;
5. allows prepared execution only for a conservative set of installer types (`exe`, Inno, Nullsoft, Burn, MSI/Wix);
6. falls back to normal WinGet installation when dependencies or safe silent invocation cannot be preserved;
7. re-checks the installer SHA-256 immediately before execution.

The public preparation result contains an opaque preparation ID, not an arbitrary executable path supplied by UI/user input.

## Sequential installation guarantee

Even while later packages are downloading, the orchestrator consumes ready items only in the original approved sequence.

At most one call to `InstallAsync` or `InstallPreparedAsync` is active at a time. This avoids MSI/UAC/PATH/reboot-sensitive installer contention.

## Execution sequence

For each approved item:

1. increment attempt count;
2. refresh installed-state verification;
3. skip provider execution if already installed;
4. check the registered exact provider;
5. resolve the exact trusted package reference;
6. optionally prepare/download it using the bounded preparation pool;
7. mark it `Ready`;
8. execute it only when every earlier executable queue position has been consumed;
9. mark `Verifying` and refresh installed state;
10. derive the terminal queue state and publish progress.

No fuzzy package lookup, automatic source fallback or arbitrary provider argument injection is introduced by the orchestrator.

## Post-install verification

Provider exit status alone is not enough to claim success.

`SoftwareInventoryInstallationVerifier` refreshes `IInstalledSoftwareInventoryProvider` and resolves the application through `SoftwareStateResolver`.

```text
Installed -> Verified
Missing   -> NotInstalled
Unknown   -> Unknown
```

A provider result becomes final `Succeeded` only after installed state is verified.

## Retry policy

Installer execution is never retried implicitly.

Package **downloads** may be retried automatically through `DownloadRetryPolicy`, injected into the orchestrator:

- `DownloadRetryPolicy.None` (orchestrator default) keeps the historical behaviour: a transient failure is reported at once;
- the desktop app uses `DownloadRetryPolicy.Default`: 3 retries after 5 s, 15 s and 45 s;
- only `NetworkFailure`, `TimedOut` and `SourceUnavailable` are retried; every other status fails at once;
- a policy holds at most 10 retries, each delay between 0 and 10 minutes;
- during the backoff the item releases its preparation slot and reports `DownloadRetryCount`, `DownloadRetryLimit` and `NextDownloadRetryAtUtc`; the event `item.download-retry-scheduled` is emitted;
- an explicit user retry starts with a fresh retry budget.

Once the automatic budget is spent, transient failures stay marked retryable and the retry remains explicit.

A prepared package may be retained for an explicit retry when the installer failed after preparation. Before any retry, installed-state verification runs again to prevent duplicate side effects.

Integrity failures, policy blocks, ambiguous packages and agreement/elevation requirements are never silently bypassed.

## Cancellation semantics

Cancellation is propagated through the linked session token to active preparation and provider operations.

When cancellation is requested:

- active downloads/preparation receive cancellation;
- active installer execution receives cancellation;
- not-yet-consumed queued items become `Cancelled`;
- completed terminal items remain unchanged;
- the session ends as `Cancelled`.

Prepared files that have already completed can be retained only while the active orchestrator needs them safely; successful verified installations release their preparation cache best-effort.

## Progress and UI contract

`InstallationSession.ProgressChanged` emits structured snapshots with activity, downloaded/required bytes when known, terminal state, retry eligibility and timestamps.

The desktop UI can therefore distinguish:

```text
Resolving
Downloading
Ready
Installing
Verifying
Verified / Failed / Cancelled
```

No fake percentage is required when a provider cannot expose trustworthy byte totals.

## Download manager

The download phase behaves like a small download manager:

- **Queue**: downloads run in parallel within the 1–3 preparation slots; installs stay sequential in queue order.
- **Pause / resume**: `InstallationSession.PauseDownload`, `ResumeDownload`, `PauseAllDownloads` and `ResumeAllDownloads`. Only items in the download phase (`Waiting`, `Resolving`, `Downloading`, retry backoff) can be paused. A pause cancels the in-flight provider attempt through a linked token, gives the preparation slot back, and sets activity `Paused`; a paused item blocks the installs queued after it. Cancelling the session while paused cancels the item. Events: `item.download-paused`, `item.download-resumed`.
- **Recovery after a connection drop**: automatic retry with backoff (see Retry policy).
- **Speed and time left**: the desktop computes them from successive byte counts (`DownloadRateEstimator`, 6 s sliding window, nothing shown under 1 s of data or beyond one day). A byte count that goes backwards (restart) resets the estimate.

Known limits of the WinGet transport, stated in the UI and here:

- no HTTP `Range` resume: a resume or a retry restarts the file from zero;
- no bandwidth limit;
- no download cache across runs.

Follow-ups, not implemented:

- a cross-run cache of verified prepared installers (keyed by package identity, version and SHA-256);
- an AgenStart-owned HTTP downloader with `Range` resume and a bandwidth limit, which requires an ADR because it touches the "no arbitrary installer URLs" rule (URLs would have to come from the WinGet manifest and the SHA-256 check stays mandatory).

## Security properties

The pipeline preserves the existing trust boundary:

- approved applications only;
- exact typed provider/package/source identity;
- trusted WinGet sources only;
- no arbitrary installer URLs;
- no `cmd.exe` or PowerShell command construction;
- no `--override`, `--force` or security-hash bypass;
- independent SHA-256 verification of prepared installers;
- SHA-256 checked again immediately before prepared execution;
- unsupported or unsafe preparation falls back to the normal WinGet path;
- installer execution remains sequential;
- no automatic elevation broker;
- no success claim without post-install verification.

## Verification gate

Installation and Windows provider tests cover:

- approved-only execution;
- bounded concurrent preparation with at least two overlapping preparations;
- sequential deterministic installation despite concurrent downloads;
- isolated preparation failure;
- cancellation before installer execution;
- exact WinGet download command construction;
- no security-bypass arguments;
- prepared installer SHA-256 verification and tamper rejection;
- Store preparation fallback;
- existing retry, cancellation and post-install verification behavior;
- automatic download retry and its limits, pause/resume, slot release while paused (`DownloadManagerTests`);
- speed, time-left and paused wording (`DownloadProgressDisplayTests`).
