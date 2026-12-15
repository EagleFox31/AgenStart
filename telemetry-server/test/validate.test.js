import assert from "node:assert/strict";
import { test } from "node:test";
import { validateBatch } from "../src/validate.js";
import { envelope, NOW, registered } from "./helpers.js";

const ok = (body) => validateBatch(body, NOW).ok;

test("accepts every event of the contract", () => {
  const events = [
    registered(),
    { name: "setup_started", day: "2026-12-15", profileId: "developer" },
    { name: "setup_completed", day: "2026-12-15", profileId: "developer", appsSucceeded: 12, appsFailed: 0 },
    { name: "profile_selected", day: "2026-12-14", profileId: "student" },
    { name: "package_install_succeeded", day: "2026-12-15", applicationId: "vscode", provider: "winget" },
    { name: "package_install_failed", day: "2026-12-15", applicationId: "git", provider: "winget", failureCategory: "NetworkFailure" },
  ];
  assert.equal(ok(envelope(events)), true);
});

test("rejects the whole batch for any field outside the allow-list", () => {
  const cases = [
    envelope([registered()], { hostName: "DESKTOP-1" }),
    envelope([registered()], { schema: 2 }),
    envelope([registered()], { installationId: "not-a-guid" }),
    envelope([registered()], { installationId: "3F0C1F9E-8A51-4A0C-9A1E-0C2B7D1E6A44" }),
    envelope([registered()], { appVersion: "latest" }),
    envelope([registered()], { platform: "linux" }),
    envelope([registered()], { osFamily: "windows-12" }),
    envelope([registered()], { architecture: "riscv" }),
    envelope([]),
    envelope(Array.from({ length: 51 }, () => registered())),
    envelope([{ ...registered(), device: { ...registered().device, manufacturer: "Lenovo ThinkPad X1" } }]),
    envelope([{ ...registered(), device: { ...registered().device, serialNumber: "PF1234" } }]),
    envelope([{ ...registered(), day: "2026-12-15T10:00:00Z" }]),
    envelope([{ ...registered(), day: "2026-02-30" }]),
    envelope([{ ...registered(), day: "2026-11-14" }]),
    envelope([{ ...registered(), day: "2026-12-17" }]),
    envelope([{ name: "app_opened", day: "2026-12-15" }]),
    envelope([{ name: "setup_started", day: "2026-12-15", profileId: "C:\\Users\\me" }]),
    envelope([{ name: "setup_started", day: "2026-12-15" }]),
    envelope([{ name: "setup_completed", day: "2026-12-15", profileId: "dev", appsSucceeded: 501, appsFailed: 0 }]),
    envelope([{ name: "setup_completed", day: "2026-12-15", profileId: "dev", appsSucceeded: 1.5, appsFailed: 0 }]),
    envelope([{ name: "package_install_failed", day: "2026-12-15", applicationId: "git", provider: "winget", failureCategory: "exit 1603" }]),
    envelope([{ name: "package_install_succeeded", day: "2026-12-15", applicationId: "git", provider: "choco" }]),
    envelope([registered(), { name: "setup_started", day: "2026-12-15", profileId: "dev", ip: "1.2.3.4" }]),
    null,
    [],
  ];
  for (const body of cases) assert.equal(ok(body), false, JSON.stringify(body)?.slice(0, 160));
});

test("accepts the oldest day still inside retention", () => {
  assert.equal(ok(envelope([registered("2026-11-15")])), true);
});

// Same bytes as the C# client contract test (TelemetryContractTests, golden envelope).
const CLIENT_PAYLOAD = '{"schema":1,"installationId":"3f0c1f9e-8a51-4a0c-9a1e-0c2b7d1e6a44","platform":"windows","osFamily":"windows-11","architecture":"x64","events":[{"name":"installation_registered","day":"2026-12-15","device":{"manufacturer":"lenovo","formFactor":"laptop","ramBucket":"16-31","storageKind":"ssd","gpuClass":"integrated"}},{"name":"profile_selected","day":"2026-12-15","profileId":"development"},{"name":"setup_started","day":"2026-12-15","profileId":"development"},{"name":"package_install_succeeded","day":"2026-12-15","provider":"winget","applicationId":"7zip"},{"name":"package_install_failed","day":"2026-12-15","provider":"winget","failureCategory":"NetworkFailure","applicationId":"firefox"},{"name":"setup_completed","day":"2026-12-15","profileId":"development","appsSucceeded":1,"appsFailed":1}],"appVersion":"0.5.0"}';

test("accepts the payload the desktop client serializes", () => {
  assert.equal(ok(JSON.parse(CLIENT_PAYLOAD)), true);
});

test("src/allowlist.js is in sync with docs/product/telemetry-allowlist.json", async () => {
  const { readFileSync } = await import("node:fs");
  const { render } = await import("../scripts/sync-allowlist.mjs");
  const json = JSON.parse(readFileSync(new URL("../../docs/product/telemetry-allowlist.json", import.meta.url), "utf8"));
  const lf = (text) => text.replace(/\r\n/g, "\n"); // git may check out either line ending
  assert.equal(lf(readFileSync(new URL("../src/allowlist.js", import.meta.url), "utf8")), lf(render(json)), "run npm run sync-allowlist");
});
