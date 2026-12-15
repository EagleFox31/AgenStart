import assert from "node:assert/strict";
import { after, before, beforeEach, test } from "node:test";
import { postEvents } from "../src/api.js";
import { rollUp } from "../src/cron.js";
import { resetIpLimits } from "../src/limits.js";
import { buildMetrics, getMetrics, suppress } from "../src/metrics.js";
import { envelope, localDb, post, registered } from "./helpers.js";

let local;
before(async () => {
  local = await localDb();
});
after(() => local.dispose());
beforeEach(async () => {
  resetIpLimits();
  for (const table of ["events", "daily_aggregates", "daily_downloads"]) await local.db.prepare(`DELETE FROM ${table}`).run();
});

const row = (day, metric, value, installations, events = installations) =>
  local.db
    .prepare("INSERT INTO daily_aggregates (day, metric, value, events, installations) VALUES (?, ?, ?, ?, ?)")
    .bind(day, metric, value, events, installations)
    .run();

test("suppress merges categories under k = 20 into other and drops a small other", () => {
  const rows = [
    { value: "Lenovo", weight: 60, reach: 60 },
    { value: "Dell", weight: 25, reach: 25 },
    { value: "Razer", weight: 10, reach: 10 },
    { value: "MSI", weight: 5, reach: 5 },
  ];
  assert.deepEqual(suppress(rows), [
    { name: "Lenovo", share: 60 },
    { name: "Dell", share: 25 },
  ]);
  rows.push({ value: "other", weight: 10, reach: 10 });
  assert.deepEqual(suppress(rows).at(-1), { name: "other", share: 22.7 });
  assert.deepEqual(suppress([]), []);
});

test("an empty database gives a valid empty response", async () => {
  const metrics = await buildMetrics(local.db);
  assert.equal(metrics.uniqueInstallations, 0);
  assert.equal(metrics.installSuccessRate, null);
  assert.deepEqual(metrics.platforms, []);
  assert.deepEqual(metrics.topManufacturers, []);
});

test("device breakdowns stay hidden below 100 installations and appear from 100", async () => {
  await row("2026-12-01", "activated", "", 99);
  await row("2026-12-01", "platform", "windows", 99);
  await row("2026-12-01", "device.manufacturer", "Lenovo", 70);
  await row("2026-12-01", "device.manufacturer", "Dell", 29);
  await row("2026-12-01", "device.ramBucket", "16-31", 99);
  let metrics = await buildMetrics(local.db);
  assert.deepEqual(metrics.platforms, [{ name: "windows", share: 100 }]);
  assert.deepEqual(metrics.topManufacturers, []);
  assert.deepEqual(metrics.ramBuckets, []);

  await row("2026-12-02", "activated", "", 1);
  metrics = await buildMetrics(local.db);
  assert.equal(metrics.uniqueInstallations, 100);
  assert.deepEqual(metrics.topManufacturers, [
    { name: "Lenovo", share: 70.7 },
    { name: "Dell", share: 29.3 },
  ]);
});

test("applications reached by fewer than 20 installations are not published", async () => {
  await row("2026-12-01", "application.succeeded", "git", 30, 31);
  await row("2026-12-01", "application.succeeded", "rare-tool", 3);
  await row("2026-12-01", "event", "package_install_succeeded", 33, 34);
  await row("2026-12-01", "event", "package_install_failed", 4, 6);
  const metrics = await buildMetrics(local.db);
  assert.deepEqual(metrics.topApplications, [{ id: "git", installs: 31 }]);
  assert.equal(metrics.appsInstalled, 34);
  assert.equal(metrics.installSuccessRate, 0.85);
});

test("the response never carries a cross-dimension combination", async () => {
  await row("2026-12-01", "profile", "developer", 25);
  const metrics = await buildMetrics(local.db);
  for (const list of [metrics.platforms, metrics.topManufacturers, metrics.ramBuckets, metrics.topProfiles]) {
    for (const item of list) assert.deepEqual(Object.keys(item).sort(), [Object.keys(item).includes("id") ? "id" : "name", "share"].sort());
  }
});

test("an installation counts only once it started a setup", async () => {
  const at = new Date("2026-12-01T12:00:00Z");
  const day = "2026-12-01";
  await postEvents(post(envelope([registered(day)], { installationId: "aaaaaaaa-0000-4000-8000-000000000001" })), { TELEMETRY_DB: local.db }, at);
  await postEvents(
    post(envelope([registered(day), { name: "setup_started", day, profileId: "developer" }], { installationId: "aaaaaaaa-0000-4000-8000-000000000002" })),
    { TELEMETRY_DB: local.db },
    at,
  );
  await rollUp(local.db, new Date("2026-12-02T01:00:00Z"));
  assert.equal((await buildMetrics(local.db)).uniqueInstallations, 1);
});

test("GET /v1/metrics is public, cached and reports unavailability", async () => {
  const request = new Request("https://agenstart.test/v1/metrics");
  const ok = await getMetrics(request, { TELEMETRY_DB: local.db });
  assert.equal(ok.status, 200);
  assert.equal(ok.headers.get("access-control-allow-origin"), "*");
  assert.equal(ok.headers.get("cache-control"), "public, max-age=3600");
  assert.equal((await ok.json()).uniqueInstallations, 0);
  const down = await getMetrics(request, {});
  assert.equal(down.status, 503);
});
