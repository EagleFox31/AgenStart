import { runDaily } from "./cron.js";

// Cron-only Worker: Pages Functions have no scheduled trigger. It serves no HTTP route.
export default {
  async scheduled(_controller, env, ctx) {
    ctx.waitUntil(runDaily(env));
  },
  fetch() {
    return new Response(null, { status: 404 });
  },
};
