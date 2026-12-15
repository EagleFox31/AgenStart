import { addDays, utcDay } from "./validate.js";

export const RETENTION_DAYS = 30;
const INSTALLER_ASSET = /^AgenStart-.*\.(exe|zip)$/i;

// metric name, raw column (null = whole event), events it applies to (null = all).
const DIMENSIONS = [
  ["installations", null, null],
  ["event", "name", null],
  ["appVersion", "app_version", null],
  ["platform", "platform", null],
  ["osFamily", "os_family", null],
  ["architecture", "architecture", null],
  ["device.manufacturer", "manufacturer", ["installation_registered"]],
  ["device.formFactor", "form_factor", ["installation_registered"]],
  ["device.ramBucket", "ram_bucket", ["installation_registered"]],
  ["device.storageKind", "storage_kind", ["installation_registered"]],
  ["device.gpuClass", "gpu_class", ["installation_registered"]],
  ["profile", "profile_id", ["setup_started", "setup_completed", "profile_selected"]],
  ["application.succeeded", "application_id", ["package_install_succeeded"]],
  ["application.failed", "application_id", ["package_install_failed"]],
  ["failureCategory", "failure_category", ["package_install_failed"]],
];

function aggregateStatement(db, [metric, column, names], from, to) {
  const value = column ? `COALESCE(${column}, '')` : "''";
  const filter = names ? ` AND name IN (${names.map(() => "?").join(", ")})` : "";
  return db
    .prepare(
      `INSERT INTO daily_aggregates (day, metric, value, events, installations)
       SELECT day, ?, ${value}, COUNT(*), COUNT(DISTINCT installation_id) FROM events
       WHERE day >= ? AND day < ?${filter} GROUP BY day, ${value}`,
    )
    .bind(metric, from, to, ...(names ?? []));
}

/**
 * Rebuilds the aggregates of every day still fully held in raw rows, then drops raw rows past
 * retention. Rerunning on the same day rewrites the same aggregates: idempotent.
 */
export async function rollUp(db, now = new Date()) {
  const today = utcDay(now);
  const cutoff = addDays(today, -RETENTION_DAYS);
  await db.batch([
    db.prepare("DELETE FROM daily_aggregates WHERE day >= ? AND day < ?").bind(cutoff, today),
    ...DIMENSIONS.map((dimension) => aggregateStatement(db, dimension, cutoff, today)),
    // An installation counts in public numbers only once it started a setup (ADR-0011, 6.2).
    db
      .prepare(
        `INSERT INTO daily_aggregates (day, metric, value, events, installations)
         SELECT day, 'activated', '', COUNT(*), COUNT(DISTINCT installation_id) FROM events AS r
         WHERE day >= ? AND day < ? AND name = 'installation_registered'
           AND EXISTS (SELECT 1 FROM events AS s WHERE s.installation_id = r.installation_id AND s.name = 'setup_started')
         GROUP BY day`,
      )
      .bind(cutoff, today),
    db.prepare("DELETE FROM events WHERE day < ?").bind(cutoff),
  ]);
}

export async function countDownloads(db, { repository, fetchImpl = fetch, now = new Date() }) {
  let total = 0;
  for (let page = 1; page <= 10; page++) {
    const response = await fetchImpl(`https://api.github.com/repos/${repository}/releases?per_page=100&page=${page}`, {
      headers: { accept: "application/vnd.github+json", "user-agent": "agenstart-telemetry-cron" },
    });
    if (!response.ok) throw new Error(`GitHub releases request failed with ${response.status}`);
    const releases = await response.json();
    for (const release of releases) {
      for (const asset of release.assets ?? []) {
        if (INSTALLER_ASSET.test(asset.name)) total += asset.download_count;
      }
    }
    if (releases.length < 100) break;
  }

  await db.prepare("INSERT OR REPLACE INTO daily_downloads (day, total) VALUES (?, ?)").bind(utcDay(now), total).run();
  return total;
}

export async function runDaily(env, options = {}) {
  await rollUp(env.TELEMETRY_DB, options.now);
  // Downloads are a separate source: a GitHub outage must not stop retention.
  if (env.GITHUB_REPOSITORY) await countDownloads(env.TELEMETRY_DB, { repository: env.GITHUB_REPOSITORY, ...options });
}
