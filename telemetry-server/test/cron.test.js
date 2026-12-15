import assert from "node:assert/strict";
import { after, before, beforeEach, test } from "node:test";
import { postEvents } from "../src/api.js";
import { countDownloads, rollUp, runDaily } from "../src/cron.js";
import { resetIpLimits } from "../src/limits.js";
import { envelope, localDb, post, registered } from "./helpers.js";

let local;
let env;
before(async () => {
  local = await localDb();
  env = { TELEMETRY_DB: local.db };
});
after(() => local.dispose());
beforeEach(async () => {
  resetIpLimits();
  for (const table of ["events", "daily_aggregates", "daily_downloads"]) await local.db.prepare(`DELETE FROM ${table}`).run();
});

const ids = ["aaaaaaaa-0000-4000-8000-000000000001", "aaaaaaaa-0000-4000-8000-000000000002"];
const aggregate = (day, metric, value = "") =>
  local.db.prepare("SELECT events, installations FROM daily_aggregates WHERE day = ? AND metric = ? AND value = ?").bind(day, metric, value).first();

async function seed(at, day = "2026-12-01") {
  for (const id of ids) {
    await postEvents(
      post(envelope([registered(day), { name: "setup_started", day, profileId: "developer" }], { installationId: id })),
      env,
      at,
    );
  }
}

test("aggregates unique installations and dimensions, and a rerun changes nothing", async () => {
  await seed(new Date("2026-12-01T10:00:00Z"));
  const day2 = new Date("2026-12-02T00:15:00Z");
  await rollUp(local.db, day2);
  const first = await local.db.prepare("SELECT * FROM daily_aggregates ORDER BY metric, value").all();
  assert.deepEqual(await aggregate("2026-12-01", "installations"), { events: 4, installations: 2 });
  assert.deepEqual(await aggregate("2026-12-01", "device.manufacturer", "lenovo"), { events: 2, installations: 2 });
  assert.deepEqual(await aggregate("2026-12-01", "profile", "developer"), { events: 2, installations: 2 });
  assert.equal(await aggregate("2026-12-01", "device.manufacturer", ""), null);

  await rollUp(local.db, day2);
  assert.deepEqual((await local.db.prepare("SELECT * FROM daily_aggregates ORDER BY metric, value").all()).results, first.results);
});

test("raw rows older than 30 days are deleted, their aggregates are kept", async () => {
  await seed(new Date("2026-12-01T10:00:00Z"));
  await rollUp(local.db, new Date("2026-12-30T00:15:00Z"));
  assert.equal(await local.db.prepare("SELECT COUNT(*) AS n FROM events").first("n"), 4);

  await rollUp(local.db, new Date("2026-12-31T00:15:00Z"));
  assert.equal(await local.db.prepare("SELECT COUNT(*) AS n FROM events").first("n"), 4);
  await rollUp(local.db, new Date("2027-01-01T00:15:00Z"));
  assert.equal(await local.db.prepare("SELECT COUNT(*) AS n FROM events").first("n"), 0);
  assert.deepEqual(await aggregate("2026-12-01", "installations"), { events: 4, installations: 2 });
  assert.equal(await local.db.prepare("SELECT COUNT(*) AS n FROM daily_aggregates WHERE installations IS NULL").first("n"), 0);
});

test("sums installer asset downloads across release pages", async () => {
  const pages = [
    Array.from({ length: 100 }, (_, i) => ({ assets: [{ name: `AgenStart-v0.${i}.0-win-x64.exe`, download_count: 1 }] })),
    [{ assets: [
      { name: "AgenStart-v0.4.1-win-x64.zip", download_count: 2 },
      { name: "AgenStart-v0.4.1-win-x64.exe.sha256.txt", download_count: 50 },
    ] }],
  ];
  const requested = [];
  const fetchImpl = async (url) => {
    requested.push(url);
    return new Response(JSON.stringify(pages[requested.length - 1]));
  };
  const now = new Date("2026-12-15T00:15:00Z");
  assert.equal(await countDownloads(local.db, { repository: "owner/repo", fetchImpl, now }), 102);
  assert.equal(requested.length, 2);
  assert.ok(requested[0].startsWith("https://api.github.com/repos/owner/repo/releases"));
  assert.equal(await local.db.prepare("SELECT total FROM daily_downloads WHERE day = '2026-12-15'").first("total"), 102);
});

test("runDaily keeps retention even when GitHub fails", async () => {
  await seed(new Date("2026-11-01T10:00:00Z"), "2026-11-01");
  const failing = async () => new Response("", { status: 503 });
  await assert.rejects(runDaily({ ...env, GITHUB_REPOSITORY: "owner/repo" }, { now: new Date("2026-12-15T00:15:00Z"), fetchImpl: failing }));
  assert.equal(await local.db.prepare("SELECT COUNT(*) AS n FROM events").first("n"), 0);
});
