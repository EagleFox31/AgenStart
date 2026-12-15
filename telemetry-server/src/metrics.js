// Public metrics (ADR-0011, 6.5): read from daily aggregates only, never from raw events.
export const K_MIN = 20;
export const DEVICE_MIN_INSTALLATIONS = 100;
const TOP = 10;
const HEADERS = {
  "content-type": "application/json; charset=utf-8",
  "access-control-allow-origin": "*",
  "cache-control": "public, max-age=3600",
};

const round = (value, digits) => Math.round(value * 10 ** digits) / 10 ** digits;

/**
 * Turns per-category totals into published shares. A category is kept only when `reach` (a lower
 * bound of its distinct installations) is at least K_MIN; the rest merge into `other`, which is
 * itself dropped when it is under K_MIN. Weights give the shares.
 */
export function suppress(rows, key = "name") {
  const total = rows.reduce((sum, row) => sum + row.weight, 0);
  if (total === 0) return [];
  const kept = rows.filter((row) => row.value !== "other" && row.reach >= K_MIN).sort((a, b) => b.weight - a.weight);
  const top = kept.slice(0, TOP);
  const rest = rows.filter((row) => !top.includes(row));
  const other = { weight: rest.reduce((sum, row) => sum + row.weight, 0), reach: rest.reduce((sum, row) => sum + row.reach, 0) };
  const share = (weight) => round((weight / total) * 100, 1);
  const published = top.map((row) => ({ [key]: row.value, share: share(row.weight) }));
  if (other.weight > 0 && other.reach >= K_MIN) published.push({ [key]: "other", share: share(other.weight) });
  return published;
}

async function categories(db, metric, reach) {
  // Device events are sent once per installation, so the sum of daily distinct counts is exact.
  // Other metrics repeat across days: the largest daily distinct count is a safe lower bound.
  const { results } = await db
    .prepare(
      `SELECT value, SUM(installations) AS weight, ${reach}(installations) AS reach, SUM(events) AS events
       FROM daily_aggregates WHERE metric = ? GROUP BY value`,
    )
    .bind(metric)
    .all();
  return results;
}

async function eventTotal(db, name) {
  const row = await db
    .prepare("SELECT COALESCE(SUM(events), 0) AS total FROM daily_aggregates WHERE metric = 'event' AND value = ?")
    .bind(name)
    .first();
  return row.total;
}

export async function buildMetrics(db) {
  const activated = await db
    .prepare("SELECT COALESCE(SUM(installations), 0) AS total, MAX(day) AS day FROM daily_aggregates WHERE metric = 'activated'")
    .first();
  const latest = await db.prepare("SELECT MAX(day) AS day FROM daily_aggregates").first();
  const downloads = await db.prepare("SELECT total FROM daily_downloads ORDER BY day DESC LIMIT 1").first();
  const succeeded = await eventTotal(db, "package_install_succeeded");
  const failed = await eventTotal(db, "package_install_failed");
  const devices = activated.total >= DEVICE_MIN_INSTALLATIONS;

  const applications = (await categories(db, "application.succeeded", "MAX"))
    .filter((row) => row.reach >= K_MIN)
    .sort((a, b) => b.events - a.events)
    .slice(0, TOP)
    .map((row) => ({ id: row.value, installs: row.events }));

  return {
    generatedAt: latest.day,
    downloads: downloads?.total ?? null,
    uniqueInstallations: activated.total,
    successfulSetups: await eventTotal(db, "setup_completed"),
    appsInstalled: succeeded,
    installSuccessRate: succeeded + failed > 0 ? round(succeeded / (succeeded + failed), 3) : null,
    platforms: suppress(await categories(db, "platform", "MAX")),
    topManufacturers: devices ? suppress(await categories(db, "device.manufacturer", "SUM")) : [],
    ramBuckets: devices ? suppress(await categories(db, "device.ramBucket", "SUM")) : [],
    topProfiles: suppress(await categories(db, "profile", "MAX"), "id"),
    topApplications: applications,
  };
}

export async function getMetrics(request, env, context) {
  if (!env.TELEMETRY_DB) return new Response('{"error":"unavailable"}', { status: 503, headers: { ...HEADERS, "cache-control": "no-store" } });
  const cache = globalThis.caches?.default;
  const hit = await cache?.match(request);
  if (hit) return hit;
  const response = new Response(JSON.stringify(await buildMetrics(env.TELEMETRY_DB)), { headers: HEADERS });
  context?.waitUntil?.(cache?.put(request, response.clone()));
  return response;
}
