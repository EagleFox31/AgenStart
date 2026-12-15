import { allowIp, MAX_EVENTS_PER_INSTALLATION_DAY } from "./limits.js";
import { isInstallationId, utcDay, validateBatch } from "./validate.js";

const MAX_BODY_BYTES = 64 * 1024;

const json = (status, body) =>
  new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: body === undefined ? {} : { "content-type": "application/json" },
  });

function guard(request, env) {
  if (!env.TELEMETRY_DB) return json(503, { error: "telemetry storage is not configured" });
  if (!allowIp(request.headers.get("cf-connecting-ip"))) return json(429, { error: "too many requests" });
  return null;
}

function subject(event) {
  return event.applicationId ?? event.profileId ?? "";
}

export async function postEvents(request, env, now = new Date()) {
  const blocked = guard(request, env);
  if (blocked) return blocked;

  const text = await request.text();
  if (text.length > MAX_BODY_BYTES) return json(413, { error: "batch too large" });

  let body;
  try {
    body = JSON.parse(text);
  } catch {
    return json(400, { error: "body is not JSON" });
  }

  const result = validateBatch(body, now);
  if (!result.ok) return json(400, { error: result.error });

  const db = env.TELEMETRY_DB;
  const batch = result.batch;
  const today = utcDay(now);
  const stored = await db
    .prepare("SELECT COUNT(*) AS n FROM events WHERE installation_id = ? AND day = ?")
    .bind(batch.installationId, today)
    .first("n");
  if (stored + batch.events.length > MAX_EVENTS_PER_INSTALLATION_DAY) return json(429, { error: "too many events today" });

  const insert = db.prepare(
    `INSERT OR IGNORE INTO events (installation_id, day, name, subject, app_version, platform, os_family, architecture,
       profile_id, application_id, provider, failure_category, apps_succeeded, apps_failed,
       manufacturer, form_factor, ram_bucket, storage_kind, gpu_class)
     VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`,
  );
  await db.batch(
    batch.events.map((event) =>
      insert.bind(
        batch.installationId, event.day, event.name, subject(event), batch.appVersion, batch.platform,
        batch.osFamily, batch.architecture, event.profileId ?? null, event.applicationId ?? null,
        event.provider ?? null, event.failureCategory ?? null, event.appsSucceeded ?? null, event.appsFailed ?? null,
        event.device?.manufacturer ?? null, event.device?.formFactor ?? null, event.device?.ramBucket ?? null,
        event.device?.storageKind ?? null, event.device?.gpuClass ?? null,
      ),
    ),
  );

  return json(202, { accepted: batch.events.length });
}

export async function deleteInstallation(request, env, id) {
  const blocked = guard(request, env);
  if (blocked) return blocked;
  if (!isInstallationId(id)) return json(400, { error: "id is not a lowercase UUID" });

  await env.TELEMETRY_DB.prepare("DELETE FROM events WHERE installation_id = ?").bind(id).run();
  return json(204);
}
