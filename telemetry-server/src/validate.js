import allowlist from "../../docs/product/telemetry-allowlist.json" with { type: "json" };

// Server side of the shared allow-list (docs/product/telemetry-allowlist.json): anything outside it
// rejects the whole batch.
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const DAY = /^\d{4}-\d{2}-\d{2}$/;
const CATALOGUE_ID = new RegExp(allowlist.patterns.catalogueId);
const APP_VERSION = new RegExp(allowlist.patterns.appVersion);
const MAX_AGE_DAYS = 30;

export const isInstallationId = (value) => typeof value === "string" && UUID.test(value);

export function utcDay(date) {
  return date.toISOString().slice(0, 10);
}

export function addDays(day, days) {
  const date = new Date(`${day}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return utcDay(date);
}

class ValidationError extends Error {}

function fail(message) {
  throw new ValidationError(message);
}

function exactKeys(object, keys, where) {
  if (object === null || typeof object !== "object" || Array.isArray(object)) fail(`${where} must be an object`);
  const actual = Object.keys(object);
  for (const key of actual) if (!keys.includes(key)) fail(`${where}.${key} is not allowed`);
  for (const key of keys) if (!(key in object)) fail(`${where}.${key} is missing`);
}

function oneOf(value, list, where) {
  if (!list.includes(value)) fail(`${where} has a value outside the allow-list`);
}

function checkField(field, value, where, today) {
  switch (field) {
    case "day": {
      if (typeof value !== "string" || !DAY.test(value) || utcDay(new Date(`${value}T00:00:00Z`)) !== value) {
        fail(`${where} is not a date`);
      }
      if (value < addDays(today, -MAX_AGE_DAYS) || value > addDays(today, 1)) fail(`${where} is out of range`);
      return;
    }
    case "profileId":
    case "applicationId":
      if (typeof value !== "string" || !CATALOGUE_ID.test(value)) fail(`${where} is not a catalogue id`);
      return;
    case "provider":
    case "failureCategory":
      return oneOf(value, allowlist.values[field], where);
    case "appsSucceeded":
    case "appsFailed":
      if (!Number.isInteger(value) || value < 0 || value > allowlist.maxCount) fail(`${where} is not a count`);
      return;
    case "device":
      exactKeys(value, allowlist.device, where);
      for (const key of allowlist.device) oneOf(value[key], allowlist.values[key], `${where}.${key}`);
      return;
    default:
      fail(`${where} has no rule`);
  }
}

/** Returns { ok: true, batch } or { ok: false, error }; never a partial batch. */
export function validateBatch(body, now = new Date()) {
  try {
    const today = utcDay(now);
    exactKeys(body, allowlist.envelope, "envelope");
    if (body.schema !== allowlist.schema) fail("schema is not supported");
    if (!isInstallationId(body.installationId)) fail("installationId is not a lowercase UUID");
    if (typeof body.appVersion !== "string" || !APP_VERSION.test(body.appVersion)) fail("appVersion is invalid");
    for (const key of ["platform", "osFamily", "architecture"]) oneOf(body[key], allowlist.values[key], key);
    if (!Array.isArray(body.events) || body.events.length === 0 || body.events.length > allowlist.maxEventsPerBatch) {
      fail("events must hold 1 to 50 items");
    }

    body.events.forEach((event, index) => {
      const where = `events[${index}]`;
      const fields = allowlist.events[event?.name];
      if (!fields) fail(`${where}.name is not allowed`);
      exactKeys(event, ["name", ...fields], where);
      for (const field of fields) checkField(field, event[field], `${where}.${field}`, today);
    });

    return { ok: true, batch: body };
  } catch (error) {
    if (error instanceof ValidationError) return { ok: false, error: error.message };
    throw error;
  }
}
