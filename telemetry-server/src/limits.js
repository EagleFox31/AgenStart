// Per-IP limiter held in isolate memory only: the address is never written anywhere.
// shortcut: per isolate, so a client spread over isolates gets more; add a Cloudflare WAF rate-limiting rule if abused.
const WINDOW_MS = 60_000;
const MAX_PER_WINDOW = 30;
const hits = new Map();

export function allowIp(ip, now = Date.now()) {
  if (!ip) return true;
  if (hits.size > 10_000) hits.clear();
  const entry = hits.get(ip);
  if (!entry || now - entry.start >= WINDOW_MS) {
    hits.set(ip, { start: now, count: 1 });
    return true;
  }

  entry.count += 1;
  return entry.count <= MAX_PER_WINDOW;
}

export function resetIpLimits() {
  hits.clear();
}

/** Raw rows one installation may hold for one day. */
export const MAX_EVENTS_PER_INSTALLATION_DAY = 200;
