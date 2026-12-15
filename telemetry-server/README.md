# Telemetry server

Server side of opt-in telemetry (ADR-0011, `docs/design/2026-12-15-privacy-first-telemetry.md`, sections 6 and 7).
Free Cloudflare plan only.

| Part | Where | Role |
|---|---|---|
| `POST /v1/events` | `functions/v1/events.js` (Pages Functions of the `agenstart` project) | validates the whole batch against `docs/product/telemetry-allowlist.json`; any invalid field rejects it with 400 |
| `DELETE /v1/installations/{id}` | `functions/v1/installations/[id].js` | deletes every raw row of that installation |
| `GET /v1/metrics` | `functions/v1/metrics.js` | public numbers rebuilt from `daily_aggregates` only, cached 1 h, CORS open; categories under 20 installations merge into `other`, device breakdowns wait for 100 installations, no cross-dimension combinations; an installation counts only once it sent `setup_started` |
| Daily cron | `src/worker.js` (Worker `agenstart-telemetry-cron`, 00:15 UTC) | rebuilds daily aggregates, deletes raw rows older than 30 days, sums GitHub Releases installer downloads |
| Schema | `migrations/` | D1 database `agenstart-telemetry` |

Nothing stores the IP address, User-Agent or request headers; the per-IP limiter only keeps counters in
isolate memory. Observability and Logpush stay off.

## Limits

- Batch body at most 64 KiB, 1 to 50 events, `day` within the last 30 days (retention) or tomorrow.
- Per IP: 30 requests a minute per isolate (429). For a hard limit, add one free WAF rate-limiting rule on `/v1/*`.
- Per installation: 200 raw rows a day (429). A resent batch is idempotent: the key
  `(installation_id, day, name, applicationId|profileId)` ignores duplicates.

## Setup (one time, by the Cloudflare account owner)

```powershell
cd telemetry-server
npm ci
npx wrangler d1 create agenstart-telemetry      # copy the printed id into wrangler.toml (database_id)
npm run migrate:remote
npm run deploy:cron
```

Then, in the Cloudflare dashboard, Pages project `agenstart` → Settings → Bindings: add the D1 database
`agenstart-telemetry` as `TELEMETRY_DB` (production and preview). Until it is bound, the endpoints answer 503
and the desktop client keeps its local queue.

The desktop app only sends when `AGENSTART_TELEMETRY_ENDPOINT` points at the site (for example
`https://agenstart.trigenys.com/`).

## Tests

After editing the allow-list, run `npm run sync-allowlist` (a test fails until `src/allowlist.js` matches).

`npm test` runs validation, ingestion, deletion and the cron against a local D1 (wrangler/miniflare),
including the exact payload the desktop client serializes.
