# Windows tuning: candidate settings from an external optimiser script

Date: 2026-12-15. Status: proposal. Scope: `docs/product/windows-tuning.json` and the tuning mechanisms.

An external Windows 10 optimiser script was reviewed (read only, never run) for its list of settings.
Its code is not reused. Each candidate below is sorted into: added now, needs a new mechanism, or
refused. Every entry that ships goes through the catalogue loader, the safety floor
(`TuningSafetyFloor`), the machine tier (`MachineTierCalculator`), the journal (restorable) and is shown
before it is applied.

## A. Added in catalogue `2026.12.15-p1` (HKCU, restorable, no elevation)

| Setting id | Values (all DWORD, desired 0) | Tier / profiles |
|---|---|---|
| `visual.shell-animations` | `Explorer\Advanced` `TaskbarAnimations`, `ListviewAlphaSelect`, `ListviewShadow`; `DWM` `EnableAeroPeek` | modest; sign-out |
| `visual.transparency` | `Themes\Personalize` `EnableTransparency` | modest |
| `gaming.background-recording` | `System\GameConfigStore` `GameDVR_Enabled` | modest; gaming optional |
| `suggestions.windows-tips` | `ContentDeliveryManager` `SilentInstalledAppsEnabled`, `SystemPaneSuggestionsEnabled`, `SoftLandingEnabled`, `SubscribedContent-338389Enabled` | personal and business optional |

`verifiedOn` is `26300` only: every value was read (never written) on that build and found as a DWORD.
Before a value is claimed on 19045 or 26100, it must be read on such a machine.

Overlap with `visual.performance-effects`: none. That setting drives `SPI_SETCLIENTAREAANIMATION` and
`SPI_SETDROPSHADOW` (window animations and window shadows); the new one covers the shell (taskbar,
icon labels, selection box, Peek). They stay separate so that a journal written by catalogue
`2026.12.11-p1` keeps restoring exactly what it wrote. `FontSmoothing` is not touched.

### Candidates from A left out, with what unblocks them

| Candidate | Why not now | Trigger to revisit |
|---|---|---|
| `VisualFXSetting=3` | Only the radio-button marker of the Performance Options dialog; changes nothing by itself. | Never alone. |
| `MenuShowDelay`, `WindowMetrics\MinAnimate` | `REG_SZ` values; the catalogue and the writer accept `dword` only. | A `string` value type in the loader and `ITuningWriter`. |
| `Explorer\Serialize StartupDelayInMSec=0` | Undocumented, absent on 26300, no Settings page writes it: no source kind fits. Startup cost is already handled by `startup.review`. | A documented source. |
| `BackgroundAccessApplications GlobalUserDisabled`, `Search BackgroundAppGlobalToggle` | Windows 10 global toggle; Windows 11 only has the per-app choice. Absent on 26300. | A `maxBuild` in `applicability` and a read on 19045. |
| `Search BingSearchEnabled`, `CortanaConsent` | Absent on 26300; recent builds are reported to ignore them in favour of policies. | A read on 19045 with the Settings toggle, or the policy mechanism below. |
| `Feeds ShellFeedsTaskbarViewMode=2` | Windows 10 only (News and interests). The Windows 11 widget value is protected by Windows on recent builds. | `maxBuild` support. |

## B. Policies (HKLM `Software\Policies`): not added

The loader already accepts `policy-value`, but the applier refuses to write it (`IsWritable` and
`IsMachineWritable` only take `registry-value`), and the evaluator reports any present policy as
"managed by your organization". Adding these entries today would only show rows that can never be
applied. A policy also makes Windows show "Some settings are managed by your organization" on the
related Settings pages: the user must see that before applying.

Needed first (#137, policy writes with ownership):

1. The machine helper writes a policy value and records it in the machine journal.
2. The evaluator reads the journal: a policy AgenStart wrote is "applied", only a foreign one is "managed".
3. The confirmation dialog states the "managed by your organization" side effect.

Candidates once that exists, keeping only those without a user-scope equivalent:

| Policy | Decision |
|---|---|
| `Windows Search AllowCortana=0`, `DisableWebSearch=1`, `ConnectedSearchUseWeb=0` | Take, as the reliable route for the Bing/Cortana rows above. |
| `Windows Feeds EnableFeeds=0` | Take (Windows 10 and 11). |
| `System EnableActivityFeed=0`, `PublishUserActivities=0` | Take. |
| `GameDVR AllowGameDVR=0` | Skip: `gaming.background-recording` covers it per user. |
| `DeliveryOptimization DODownloadMode=0` | Take, low risk; the Settings toggle is per machine but stored under the Network Service profile. |
| `Edge StartupBoostEnabled=0`, `BackgroundModeEnabled=0` | Take; Edge exposes them only as policies. |
| `DataCollection AllowTelemetry=0` | Refuse. Home and Pro treat 0 as 1 (Required); showing it would promise an effect that does not happen. |
| `CloudContent DisableWindowsConsumerFeatures=1` | Refuse. Enterprise and Education only; `suggestions.windows-tips` gives the per-user effect on Home and Pro. |

## C. New mechanisms (#138 services, #139 scheduled tasks, #140 power plan and hibernation; no code here)

Each mechanism keeps the original state in the journal, applies only what differs and restores
exactly; a second apply writes nothing.

- **Services (start type).** Prefer `manual` over `disabled`.
  - `SysMain` and `WSearch`: disable only when the system drive is an HDD (`StorageMediaKind.HardDisk`) on a modest machine.
  - Review one by one before any entry: `DiagTrack`, `dmwappushservice`, `MapsBroker`, `RetailDemo`, `WMPNetworkSvc`, `wisvc`, `WpcMonSvc`, `SEMgrSvc`, `TrkWks`, `PcaSvc`.
  - Candidates for `manual`: `DPS`, `WdiServiceHost`, `WdiSystemHost`, `iphlpsvc`, `CscService`, `PhoneSvc`.
  - `SharedAccess` is excluded: the safety floor ties it to the firewall area and the catalogue cannot lift it.
- **Scheduled tasks.** Disable, recording the enabled state: `Customer Experience Improvement Program\*`, `Application Experience\*`, `Feedback\Siuf\*`.
- **Power plan.** Shipped in #140 as `power.high-performance` (see ADR 0009, amendment #140): `PowerSetActiveScheme` in user scope, the original scheme GUID journaled, never on a machine with a battery.
- **Hibernation file.** Shipped in #140 as `power.hibernation-file-reduced`: `powercfg /hibernate /type reduced`, the previous type journaled, not available when hibernation is off.

## D. Refused for good

`Clear-RecycleBin -Force`, removing Appx or provisioned apps, `Set-MpPreference` on Defender (also on
the safety floor), stopping `wuauserv` to empty `SoftwareDistribution\Download` (safety floor),
`Restart-Computer -Force`. None of them can be shown, confirmed and undone the way the tuning page
requires.

## E. Restore point and hardware advice

- `WindowsRestorePoint` already reports failure (protection off, or SRSetRestorePointW refused): the
  elevated batch stops, nothing is changed, and the page shows `Tuning.Machine.NoRestorePoint` with an
  explicit "continue without restore point" choice. The script's silent failure does not apply here.
- The script's hardware advice (SSD when the system disk is an HDD, 8 GB when RAM is under 6 GB)
  overlaps the modest-machine banner (`Tuning.Tier.Modest`). Folding it into that banner is a copy
  change tracked with the services issue, since both depend on `StorageMediaKind`.
