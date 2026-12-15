# ADR-0009: Windows tuning — service start type and scheduled task mechanisms

- Status: Proposed
- Date: 2026-12-15
- Decision owners: AgenStudio / AgenStart
- Related: ADR-0008, `docs/design/2026-12-15-windows-tuning-candidates.md`, issues #138 and #139

## Context

ADR-0008 §2 lists the mechanisms the tuning catalogue may use. It rules out services and
scheduled tasks, and any new mechanism needs its own ADR. Issue #138 asks for one narrow case:
on a modest machine whose system drive is a hard disk, SysMain and Windows Search keep the disk
busy. Setting these two services to `disabled` is a well-known and reversible remedy.

## Decision

1. Add a `service-start-type` mechanism. A target names one service (`service`, ASCII letters,
   digits and `-_.` only) and one desired start type: `automatic`, `delayed-automatic`,
   `manual` or `disabled`. Boot and system start types are never read or written.
2. **Read**: the start type comes from `HKLM\SYSTEM\CurrentControlSet\Services\<name>`, values
   `Start` and `DelayedAutostart`. Reading needs no elevation. A service that is absent shows as
   "not available". A start type outside the four values shows as "unknown".
3. **Write**: only the elevated machine-scope writer may write, and it calls `sc.exe config <name> start= <type>`
   (documented by Microsoft). It never edits the registry key directly, so the Service Control
   Manager stays consistent. The user-scope writer refuses the mechanism.
4. **Reversal**: the same journal as ADR-0008. Before the first write, the original start type is
   recorded. Restore writes that type back and reads it again. A start type that has drifted
   since the change is left as is. A second apply writes nothing. A service that cannot be read
   is never written, so the journal never holds an empty original.
5. **Safety floor**: the floor fragments also protect service targets. Defender (`WinDefend`,
   `Sense`, `WdNisSvc`, `SecurityHealthService`, `wscsvc`), Windows Update (`wuauserv`, `UsoSvc`,
   `WaaSMedicSvc`), the firewall (`SharedAccess`, `mpssvc`, `BFE`) and BitLocker (`BDESVC`) can
   never be the target of a catalogue entry.
6. **Applicability**: `applicability.requiresHardDisk` hides an entry unless the inventory says
   the system drive is a hard disk. SysMain and WSearch use this flag, together with the
   `modest` tier. They are never offered by profile.
7. Only those two services ship. Every other candidate must be reviewed on its own before it is
   added to the catalogue, as `docs/design/2026-12-15-windows-tuning-candidates.md` §C requires.
   These candidates are DiagTrack, dmwappushservice, MapsBroker, RetailDemo, WMPNetworkSvc, wisvc,
   WpcMonSvc, SEMgrSvc, TrkWks and PcaSvc. The `manual` candidates are DPS, WdiServiceHost,
   WdiSystemHost, iphlpsvc, CscService and PhoneSvc.

## Consequences

- A second irreversible-looking change type now exists, but it can still be reversed: the journal
  and the read-back after each write keep the guarantee of ADR-0008.
- The change only takes full effect after a reboot (`restartRequired: reboot`). A running service
  keeps running until then.
- `sc config start= auto` may leave a `DelayedAutostart` flag behind. The read after the write
  detects this: the write is reported as failed rather than silently accepted.

## Amendment (issue #139): scheduled task mechanism

1. Add a `scheduled-task` mechanism. A target names one task by its full path (`task`, such as
   `\Microsoft\Windows\Feedback\Siuf\DmClient`: segments of ASCII letters, digits, spaces and
   `-_.`, no `..`, at most 260 characters) and a desired state, `enabled` or `disabled`.
2. **Read**: CIM `MSFT_ScheduledTask` in `root\Microsoft\Windows\TaskScheduler`, by `TaskPath`
   and `TaskName`, with no elevation. A task that is absent reads as `disabled`: it never runs,
   so there is nothing to write and nothing is journaled.
3. **Write**: only the elevated machine-scope writer, through
   `%SystemRoot%\System32\schtasks.exe /Change /TN <path> /ENABLE|/DISABLE` (documented by
   Microsoft). The path is passed as one argument and is checked again before the call.
4. **Reversal**: the journal records each task that was enabled before the first write, and only
   those. Restore turns exactly those tasks back on. A task has two states, so it cannot drift:
   one already back on needs no write. A task removed after the change makes the restore fail
   at `schtasks`, and its journal entry is kept.
5. **Safety floor**: task paths go through the same fragments as registry paths
   (`\Windows Defender`, `WindowsUpdate`, `\UpdateOrchestrator`, `\WaaSMedic`, `\SystemRestore`,
   `BitLocker`, `\DeviceGuard`…), so no catalogue entry may target those task folders.
6. One setting ships, `privacy.telemetry-tasks`, optional for every profile. It covers the
   Customer Experience Improvement Program (`Consolidator`, `UsbCeip`), Application Experience
   (`Microsoft Compatibility Appraiser`, `Microsoft Compatibility Appraiser Exp`,
   `ProgramDataUpdater`) and `Feedback\Siuf` (`DmClient`, `DmClientOnScenarioDownload`).

## Amendment (issue #140): power plan and hibernation file

1. **Applicability**: `requiresNoBattery`. The setting is offered only when
   `GetSystemPowerStatus` reports no system battery (`BatteryFlag` 128). A battery, or a flag
   Windows cannot read (255), hides it: a laptop never gets these settings, plugged in or not.
2. **Power plan** (`power-scheme`, already accepted by the loader): the desired value is a
   scheme GUID. Read with `PowerGetActiveScheme`; write with `PowerSetActiveScheme` in the
   **user** scope, with no elevation, as Settings does. The journal records the original GUID;
   restore puts it back only if the High performance scheme is still active, otherwise the
   entry is reported as drifted. A scheme missing from
   `HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes` (hidden on Modern Standby
   machines) makes the setting not available.
3. **Hibernation file** (new `hibernation-file-type` mechanism): desired `reduced` or `full`.
   Read from `HKLM\SYSTEM\CurrentControlSet\Control\Power`: `HibernateEnabled` 0 means off;
   `HiberFileType` 1 is reduced and 2 full (`HIBERFILE_TYPE_*` in `winnt.h`); an absent
   `HiberFileType` is the default full file. Off makes the setting not available and blocks any
   write. Write only in the elevated machine scope, through
   `%SystemRoot%\System32\powercfg.exe /hibernate /type reduced|full`; the type is checked
   against those two values before the call. The journal records the previous type.
4. Two settings ship: `power.high-performance` (recommended for Gaming) and
   `power.hibernation-file-reduced` (modest machines only, recommended for no profile).
