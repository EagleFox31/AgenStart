# ADR-0011: Privacy-first opt-in telemetry and public aggregate metrics

- Status: Accepted
- Date: 2026-12-15
- Issue: #15
- Design: `docs/design/2026-12-15-privacy-first-telemetry.md`

## Context

AgenStart needs proof of use (installations, completed setups, apps installed) and a few product
signals (chosen profiles, install failures, machine classes). The app already holds a detailed
local `MachineSnapshot`; uploading it, or anything close to it, would break the trust promise of
the security model.

## Decision

- Telemetry is **opt-in**, off by default, reversible in Settings, with the next payload
  inspectable before and after opting in.
- Only a **closed allow-list** of coarse dimensions is sent (version, OS family, architecture,
  mapped manufacturer, form factor, RAM/storage/GPU buckets, catalogue profile and application ids,
  provider, normalized failure category). No model names, no free text, no IP stored.
- A dedicated `AgenStart.Telemetry` assembly with typed DTOs and source-generated JSON is the only
  path to the wire; it does not reference the Windows platform assembly. Golden and leak tests
  guard it.
- The installation id is a **random UUID** created at opt-in and deleted at opt-out or local data
  clear; never hardware-derived.
- Backend: Cloudflare Pages Functions + D1 on the existing Pages project, free plan. Raw events
  kept 30 days, aggregates kept, public metrics published only for categories with **k ≥ 20**
  installations and never as cross-dimension combinations.
- Downloads are counted from GitHub Releases asset counts, separate from device telemetry.

## Consequences

### Positive
- Public numbers can be shown without any personal or fingerprinting data.
- The leak boundary is enforced by the compiler and tests, not by review alone.
- No new paid service or server to run.

### Negative / trade-offs
- Opt-in numbers undercount real use; the site must label them as reported by opted-in
  installations.
- Opt-out then opt-in counts the machine twice.
- No model-level hardware insight in v1.
- Free-plan limits may require sampling of per-package events.

## Alternatives considered

### Opt-out telemetry
More data, but contradicts the trust promise and GDPR consent for pseudonymous data. Rejected.

### Third-party analytics SDK (App Insights, PostHog, Sentry)
Fast to add, but ships device and session data we do not control and adds a vendor dependency.
Rejected.

### Hardware-derived installation id
Stable across reinstalls, but it is a device fingerprint. Rejected.

### Self-hosted service on the shared VPS
Possible, but the VPS is memory-constrained and Pages Functions already host the site. Rejected
for v1.
