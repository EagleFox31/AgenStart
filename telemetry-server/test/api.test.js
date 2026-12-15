import assert from "node:assert/strict";
import { after, before, beforeEach, test } from "node:test";
import { deleteInstallation, postEvents } from "../src/api.js";
import { resetIpLimits } from "../src/limits.js";
import { envelope, ID, localDb, NOW, post, registered } from "./helpers.js";

let local;
let env;
before(async () => {
  local = await localDb();
  env = { TELEMETRY_DB: local.db };
});
after(() => local.dispose());
beforeEach(async () => {
  resetIpLimits();
  await local.db.prepare("DELETE FROM events").run();
});

const count = async () => (await local.db.prepare("SELECT COUNT(*) AS n FROM events").first("n"));

test("stores a valid batch and a resent batch adds nothing", async () => {
  const batch = envelope([registered(), { name: "setup_started", day: "2026-12-15", profileId: "developer" }]);
  assert.equal((await postEvents(post(batch), env, NOW)).status, 202);
  assert.equal((await postEvents(post(batch), env, NOW)).status, 202);
  assert.equal(await count(), 2);
});

test("an invalid batch is rejected with 400 and nothing is stored", async () => {
  const batch = envelope([registered(), { name: "setup_started", day: "2026-12-15", profileId: "developer", user: "me" }]);
  const response = await postEvents(post(batch), env, NOW);
  assert.equal(response.status, 400);
  assert.equal(await count(), 0);
  assert.equal((await postEvents(post("{not json"), env, NOW)).status, 400);
});

test("no column can hold the IP address, User-Agent or headers", async () => {
  await postEvents(post(envelope([registered()])), env, NOW);
  const row = await local.db.prepare("SELECT * FROM events").first();
  const stored = JSON.stringify(row);
  assert.ok(!stored.includes("203.0.113.7"));
  assert.ok(!stored.includes("AgenStart/0.5.0"));
  assert.ok(!Object.keys(row).some((column) => /ip|agent|header|country/i.test(column)));
});

test("DELETE removes every raw row of the installation and only that one", async () => {
  const other = "11111111-2222-4333-8444-555555555555";
  await postEvents(post(envelope([registered()])), env, NOW);
  await postEvents(post(envelope([registered()], { installationId: other })), env, NOW);
  const response = await deleteInstallation(new Request("https://agenstart.test", { method: "DELETE" }), env, ID);
  assert.equal(response.status, 204);
  assert.equal(await count(), 1);
  assert.equal((await deleteInstallation(new Request("https://agenstart.test"), env, "x' OR 1=1 --")).status, 400);
  assert.equal(await count(), 1);
});

test("rate limits per IP and per installation", async () => {
  for (let i = 0; i < 30; i++) await postEvents(post(envelope([registered()])), env, NOW);
  assert.equal((await postEvents(post(envelope([registered()])), env, NOW)).status, 429);
  assert.equal((await postEvents(post(envelope([registered()]), "198.51.100.1"), env, NOW)).status, 202);

  resetIpLimits();
  const many = (offset) =>
    envelope(Array.from({ length: 50 }, (_, i) => ({ name: "package_install_succeeded", day: "2026-12-15", applicationId: `app${offset + i}`, provider: "winget" })));
  for (let batch = 0; batch < 3; batch++) assert.equal((await postEvents(post(many(batch * 50), `192.0.2.${batch}`), env, NOW)).status, 202);
  assert.equal((await postEvents(post(many(1000), "192.0.2.99"), env, NOW)).status, 429);
});

test("answers 503 when no database is bound", async () => {
  assert.equal((await postEvents(post(envelope([registered()])), {}, NOW)).status, 503);
});
