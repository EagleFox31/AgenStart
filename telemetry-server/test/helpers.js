import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { getPlatformProxy } from "wrangler";

const root = new URL("..", import.meta.url);

/** A fresh local D1 (wrangler/miniflare) with the migrations applied. */
export async function localDb() {
  const dir = mkdtempSync(join(tmpdir(), "agenstart-d1-"));
  const proxy = await getPlatformProxy({ configPath: new URL("wrangler.toml", root).pathname.replace(/^\/(\w:)/, "$1"), persist: { path: dir } });
  const db = proxy.env.TELEMETRY_DB;
  const sql = readFileSync(new URL("migrations/0001_init.sql", root), "utf8")
    .split("\n")
    .filter((line) => !line.trim().startsWith("--"))
    .join("\n");
  for (const statement of sql.split(";").map((s) => s.trim()).filter(Boolean)) await db.prepare(statement).run();
  return {
    db,
    async dispose() {
      await proxy.dispose();
      rmSync(dir, { recursive: true, force: true });
    },
  };
}

export const NOW = new Date("2026-12-15T12:00:00Z");
export const ID = "3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44";

export function envelope(events, overrides = {}) {
  return {
    schema: 1,
    installationId: ID,
    appVersion: "0.5.0",
    platform: "windows",
    osFamily: "windows-11",
    architecture: "x64",
    events,
    ...overrides,
  };
}

export const registered = (day = "2026-12-15") => ({
  name: "installation_registered",
  day,
  device: { manufacturer: "lenovo", formFactor: "laptop", ramBucket: "16-31", storageKind: "ssd", gpuClass: "integrated" },
});

export function post(body, ip = "203.0.113.7") {
  return new Request("https://agenstart.test/v1/events", {
    method: "POST",
    headers: { "content-type": "application/json", "cf-connecting-ip": ip, "user-agent": "AgenStart/0.5.0" },
    body: typeof body === "string" ? body : JSON.stringify(body),
  });
}
