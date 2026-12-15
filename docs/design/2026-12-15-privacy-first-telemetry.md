# Privacy-first telemetry and public usage metrics

- Status: Design, accepted for implementation (see ADR-0011)
- Date: 2026-12-15
- Issue: #15
- Related: #2 (machine inventory boundary), #11 (security model), `docs/security/security-model.md`

## 1. Goals and non-goals

Goals:

- Prove real use publicly (downloads, installations, completed setups, apps installed) from
  aggregates only.
- Give the product team the few numbers that change decisions: which profiles and applications are
  picked, which installs fail and why, which machines AgenStart runs on.

Non-goals:

- No crash reporting, logs, provider output or diagnostics upload. Those stay local; a user may
  export them by hand (existing export flow).
- No per-user analytics, funnels per person, session replay or advertising use.
- No telemetry at all while the user has not opted in.

## 2. Data contract

### 2.1 Envelope

Every request carries one envelope and a small batch of events:

```json
{
  "schema": 1,
  "installationId": "3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44",
  "appVersion": "0.5.0",
  "platform": "windows",
  "osFamily": "windows-11",
  "architecture": "x64",
  "events": [
    { "name": "setup_completed", "day": "2026-12-15", "profileId": "developer" }
  ]
}
```

- `day` is a UTC date, never a timestamp. Event order inside a day is not kept.
- A batch holds at most 50 events. Unknown fields are rejected, not ignored.

### 2.2 Events

| Event | Fields besides the envelope | Sent when |
|---|---|---|
| `installation_registered` | `device` (2.3) | first send after opt-in |
| `setup_started` | `profileId` | user starts the installation step |
| `setup_completed` | `profileId`, `appsSucceeded`, `appsFailed` (counts) | installation session ends |
| `profile_selected` | `profileId` | profile confirmed |
| `package_install_succeeded` | `applicationId`, `provider` | one app installed |
| `package_install_failed` | `applicationId`, `provider`, `failureCategory` | one app failed |

### 2.3 Allowed dimensions (allow-list, closed)

| Field | Values | Source |
|---|---|---|
| `appVersion` | AgenStart semver | assembly |
| `platform` | `windows`, later `macos` | constant |
| `osFamily` | `windows-10`, `windows-11`, `windows-other` | build number bucket |
| `architecture` | `x64`, `arm64`, `x86` | inventory |
| `device.manufacturer` | normalized vendor from a fixed list (Lenovo, Dell, HP, Asus, Acer, Microsoft, Apple, MSI, Samsung, Huawei, Gigabyte, Razer, Toshiba/Dynabook, Fujitsu, Medion) else `other`; never free text | inventory, mapped |
| `device.formFactor` | `laptop`, `desktop`, `virtual`, `unknown` | inventory |
| `device.ramBucket` | `<8`, `8-15`, `16-31`, `32-63`, `64+` (GB) | inventory |
| `device.storageKind` | `ssd`, `hdd`, `unknown` (system drive) | inventory |
| `device.gpuClass` | `integrated`, `dedicated`, `unknown` | inventory |
| `profileId` | an id from `docs/product/profiles.json` | catalogue |
| `applicationId` | an id from the AgenStart catalogue | catalogue |
| `provider` | `PackageProviderIds` values | provider |
| `failureCategory` | the normalized `PackageOperationStatus` name | provider |
| counts | integers 0–500 | session |

Model names are **not** sent in v1. Manufacturer alone answers the product question; model strings
are high-cardinality and close to identifying. A later version may add a mapped model family only
with the same allow-list approach.

Any value not in the list is replaced by `other`/`unknown` on the client and rejected on the server.

### 2.4 Forbidden fields

Never collected, derived, hashed or sent: device, disk, BIOS or board serial numbers; MAC
addresses; Windows user name, SID, host or device name; e-mail or account identity; Wi-Fi SSIDs;
browser history; file names, paths or contents; process lists; environment variables; installed
software list beyond catalogue ids the user installed through AgenStart; provider stdout/stderr;
secrets, tokens, headers; IP address (see 6.3); exact RAM, CPU model, GPU model, screen
resolution or any combination meant to fingerprint a device.

## 3. Client boundary: inventory cannot reach the wire

- A new assembly `AgenStart.Telemetry` holds the DTOs, the mapper and the sender. It references
  `AgenStart.Core` and `AgenStart.PackageManagement` only, **not** `AgenStart.Platform.Windows`.
- The mapper is the only code that reads the machine model. It takes the normalized
  `MachineSnapshot` and returns `TelemetryDevice`, a record whose properties are all enums or
  allow-listed strings. There is no `object`, dictionary or free string property on any DTO.
- Serialization uses a source-generated `JsonSerializerContext` that lists the DTO types only, so
  serializing a `MachineSnapshot` (or anything else) through the telemetry path fails at build
  time.
- Tests that must exist before release:
  1. an architecture test asserting `AgenStart.Telemetry` does not reference
     `AgenStart.Platform.Windows`;
  2. a golden test serializing a fully populated envelope and comparing the JSON byte for byte, so
     any new field shows up in review;
  3. a test feeding a snapshot with serial numbers, host name and user name and asserting none of
     those strings appears in the output.

## 4. Anonymous installation identity

- A random UUID v4 from `Guid.NewGuid()`, created **when the user opts in**, stored in the local
  settings file next to the opt-in flag. Never derived from hardware.
- It exists only to count unique installations and drop duplicate batches.
- Opting out deletes it locally and the client sends one last `DELETE /v1/installations/{id}`
  (best effort). Opting in again creates a new UUID: the new installation is counted again, which
  is accepted.
- "Clear local data" (existing Settings action) also deletes it.
- It is never written to logs, history exports or diagnostics.

## 5. Consent and settings flow

- Default: off. No network call to the telemetry endpoint happens while off.
- Onboarding shows the choice once, on its own screen, both buttons equal weight:
  "Help improve AgenStart by sharing anonymous usage and hardware statistics. AgenStart never sends
  personal files, account information, serial numbers or browsing data." — `Share` / `Not now`.
- Settings: the existing telemetry check box (`TelemetryAvailable`, today `false`) becomes live,
  plus `View what AgenStart shares`, which opens the exact JSON of the next batch (pretty printed)
  and the list of 2.3. The privacy page on the site holds the same text.
- Turning off stops sending immediately and discards the unsent queue.
- Sending: queued locally, flushed at most once per hour and at app exit, 5 s timeout, no retry
  storm (one retry next flush, queue capped at 200 events, oldest dropped).

## 6. Server side

### 6.1 Hosting

Cloudflare Pages Functions on the existing `agenstart` Pages project, with a D1 database, on the
free plan. No new host, no VPS service. If the free limits are reached, sampling (send 1 in N
`package_install_*` events, with N in the envelope) is the answer, not a paid plan.

### 6.2 Ingestion API

- `POST /v1/events`: validates schema version, envelope and every value against the same allow-list
  (published as JSON next to the catalogue so client and server read one source). Any invalid
  field rejects the whole batch with 400; the client drops it.
- `DELETE /v1/installations/{id}`: deletes raw rows for that id.
- Duplicate protection: `(installationId, day, name, applicationId|profileId)` unique for one-shot
  events; batches are idempotent.
- Abuse: Cloudflare rate limiting per IP (transient, not stored) and per installation id; a new
  installation id only counts in public numbers after it sent a `setup_started`.

### 6.3 Network data

The function never stores the IP address, User-Agent or Cloudflare request headers. Country is
not collected in v1. Cloudflare's own edge logs are outside AgenStart storage and are not enabled
for the Functions (no Logpush).

### 6.4 Retention

| Tier | Content | Kept |
|---|---|---|
| Raw | events with installation id | 30 days, then deleted by a daily cron |
| Aggregates | daily counts per dimension, no id | indefinitely |
| Public | 6.5 output, cached | rebuilt daily |

Unique installations are counted into the aggregate (as a daily and cumulative count) before raw
rows expire, so no id has to live longer than 30 days.

### 6.5 Public metrics API

`GET /v1/metrics` (cached 1 h, CORS open, read-only):

```json
{
  "generatedAt": "2026-12-15",
  "downloads": 24861,
  "uniqueInstallations": 17842,
  "successfulSetups": 15317,
  "appsInstalled": 126408,
  "installSuccessRate": 0.962,
  "platforms": [{ "name": "windows", "share": 100.0 }],
  "topManufacturers": [{ "name": "Lenovo", "share": 31.4 }, { "name": "other", "share": 12.0 }],
  "ramBuckets": [{ "name": "8-15", "share": 41.2 }],
  "topProfiles": [{ "id": "developer", "share": 22.5 }],
  "topApplications": [{ "id": "vscode", "installs": 9120 }]
}
```

Suppression rule: a category is published only if at least **k = 20** distinct installations are
in it; smaller categories merge into `other`. Shares are rounded to 0.1. Combinations of two
device dimensions (for example manufacturer × RAM) are never public. Below 100 total
installations, device breakdowns are not published at all.

## 7. Download counting

Downloads are counted from GitHub Releases asset `download_count` (public API), fetched by the
same daily cron and summed over AgenStart installer assets. No device identity, no AgenStart
launch, no site tracking pixel is involved. The landing site keeps no analytics cookie.

## 8. Threat and privacy review

| Threat | Mitigation |
|---|---|
| Re-identification from rare device combos | closed allow-list, coarse buckets, no model, no combos public, k ≥ 20 |
| Tracking a person across reinstalls | random id, reset on opt-out or clear, never hardware-derived |
| Accidental leak of inventory or logs | separate assembly, typed DTOs, source-generated JSON, golden and leak tests |
| Inflated public numbers (fake events) | strict validation, rate limits, an id counts only after `setup_started`, numbers labelled as reported by opted-in installations |
| IP retention | not stored, no Logpush |
| Server breach | raw data holds no personal data and lives 30 days |
| Telemetry used to push commands | the endpoint returns no payload; security model rule 3 already forbids executing anything from telemetry |
| Consent dark pattern | off by default, equal buttons, inspectable payload, one-click off |

GDPR note: the random id plus the transient IP make raw events pseudonymous data. Consent (opt-in)
is the legal basis; deletion is honoured through `DELETE` and the 30-day limit. The privacy page
must say this in plain words.

## 9. Delivery plan

1. `AgenStart.Telemetry` assembly: DTOs, mapper, allow-list, the three tests of section 3.
2. Settings and onboarding consent, `View what AgenStart shares`, local queue and sender behind the
   opt-in (endpoint configurable, off in tests).
3. Pages Functions + D1: ingestion, deletion, daily cron (expiry, aggregates, downloads).
4. `GET /v1/metrics` and the landing section that reads it.

Each step ships on its own and keeps telemetry off until step 3 is live.
