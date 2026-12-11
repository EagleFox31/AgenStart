# ADR-0008: Windows tuning — declarative settings catalogue, snapshot-based reversal and privilege boundary

- Status: Proposed
- Date: 2026-12-11
- Decision owners: AgenStudio / AgenStart
- Related: ADR-0002, ADR-0003, ADR-0004, ADR-0006, ADR-0007, LL-009, `docs/design/2026-12-11-windows-tuning-module.md`

## Context

AgenStart is adding a module that recommends and applies Windows settings. The recommendations
depend on two inputs: the usage profile, and the machine tier taken from the inventory. Examples
include optional diagnostic data, suggestions, Game DVR, Developer Mode, WSL, long paths, visual
effects and startup apps.

Popular tools already do this: WinUtil, Win11Debloat, Sophia Script and O&O ShutUp10++. They share
four weaknesses that are unacceptable for AgenStart:

- **Undo writes a presumed default, not the machine's real prior state.** WinUtil stores a hard-coded
  `OriginalValue`. Win11Debloat's `Undo/*.reg` sets the "enabled" value, which leaves behind a policy
  that did not exist before. Sophia's "Default" means Windows' default.
- **Arbitrary scripts run.** Examples are WinUtil's `InvokeScript`, and Sophia, which is entirely
  PowerShell. This conflicts with ADR-0002 §3.
- **Destructive or security-weakening actions are included**: removing Edge or OneDrive, disabling
  BitLocker, disabling services in bulk, and bypassing the restore point frequency limit.
- **Undocumented keys are taken from community sources.**

## Decision

1. **Declarative catalogue.** Settings live in `docs/product/windows-tuning.json`, validated by a JSON
   schema and versioned with `schemaVersion` and `catalogueVersion`. It is security-sensitive policy,
   as in ADR-0002 §8, and is loaded fail-closed like the uninstall rules (ADR-0006).
2. **Closed set of typed mechanisms.** The mechanisms are `registry-value`, `policy-value`,
   `system-parameter` (`SystemParametersInfo`), `startup-approval` (the Task Manager mechanism,
   which never deletes entries), `optional-feature` (the DISM API) and `power-scheme`, plus a
   non-acting `guide`. There is no service, scheduled task, AppX, firewall, hosts or script
   mechanism. Adding a mechanism requires a new ADR.
3. **Required provenance.** Each target declares its source: `policy-documented`, `api-documented` or
   `settings-backing`. A `settings-backing` value is the one Windows writes when the user flips the
   Settings toggle, and the target records the builds it was verified on (`verifiedOn`). Targets with
   no source are rejected.
4. **Snapshot-based reversal.** Before the first write, the exact raw prior state of every target is
   persisted and read back. That state is a value and type, `absent`, or a feature or scheme state.
   Restore writes that state back, and **deletes** a value that was absent. If the current value
   differs from the value AgenStart wrote, restore does not overwrite it: it reports the drift and the
   user decides. The journal follows ADR-0007 (explicit persisted enum strings, resumable).
5. **Hard-coded safety floor.** Code, not configuration, rejects any target touching Defender,
   Windows Update, SmartScreen, the firewall, UAC, BitLocker or device encryption, VBS/HVCI, CPU
   mitigations, the page file, WinRE or the restore point frequency limit. Both the loader and the
   elevated helper enforce it.
6. **Foreign policies and managed machines are read-only.** A policy value that is not in
   AgenStart's own snapshot was set by someone else, so it is displayed and never changed. A machine
   that is domain-joined or MDM-enrolled puts the whole module in read-only mode.
7. **Privilege boundary.** Per-user targets (`HKCU`, `SystemParametersInfo`, the power scheme) are
   applied in the standard-user process. Machine targets (`HKLM`, DISM, the restore point, machine
   startup entries) go through a one-shot elevated helper. It follows ADR-0004 §5:
   - a typed request with a restricted ACL;
   - one UAC prompt per batch;
   - revalidation against the catalogue and the safety floor;
   - `HKCU` targets refused;
   - nothing persistent installed.

   The helper is implemented as a **second verb of the existing elevated helper** rather than a new
   executable, so there is a single audited elevation surface. This is confirmed or revised when the
   P3 slice is implemented.
8. **Restore point.** A restore point is requested through `SRSetRestorePoint` before a batch that
   contains machine targets. AgenStart never changes the frequency limit and never enables System
   Protection silently. If no point is created, the user is told so before continuing.
9. **Idempotence.** The flow is read → desired → diff. An already compliant setting produces no
   write, no snapshot entry and no elevation. A second apply on a converged machine performs zero
   writes.
10. **Gated rollout.** P1 is read-only, with no write port registered in DI. The apply path ships
    behind `ExperimentalWindowsTuning`, which is false by default. Per LL-009, an absent field in a
    settings file from the previous release loads as false.

## Consequences

### Positive

- Restore returns the machine to its real prior state, including removal of policies that AgenStart
  added.
- No script execution and no new elevation surface beyond one audited helper.
- The catalogue is reviewable data. Adding a setting is a JSON change checked by the schema, the
  provenance rule and the safety floor.

### Negative / trade-offs

- Fewer settings than community tools. Some popular tweaks have no documented or settings-backed
  mechanism and are out of scope.
- `settings-backing` values are not a contractual API. They need per-build re-verification
  (`verifiedOn`) and read-after-write checks.
- Policy-based settings make Windows Settings show "Managed by your organization" until they are
  restored.

## Alternatives considered

- **Adopt WinUtil or Win11Debloat data and scripts as is.** Rejected: presumed-default undo,
  PowerShell execution, and destructive items.
- **Embed Sophia Script.** Rejected: it is PowerShell (ADR-0002 §3), its undo is Windows' default,
  and its scope is too broad.
- **WinGet Configuration / DSC v3.** Rejected for the same reasons as ADR-0003. It describes a desired
  state without recommendation intent, it can carry script resources, and it has no snapshot restore.
- **Rely only on a System Restore point for reversal.** Rejected. The point is coarse and throttled to
  one per 24 h, it can be disabled, and it reverts unrelated changes. It stays a complementary safety
  net.
- **A separate elevated executable for tuning.** Deferred. It would double the audited elevation
  surface without a clear benefit, and it will be reconsidered at P3 if the request contracts diverge.
