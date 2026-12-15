# ADR-0009: Windows tuning — service start type mechanism

- Status: Proposed
- Date: 2026-12-15
- Decision owners: AgenStudio / AgenStart
- Related: ADR-0008, `docs/design/2026-12-15-windows-tuning-candidates.md`, issue #138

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
