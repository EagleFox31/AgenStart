import { getMetrics } from "../../telemetry-server/src/metrics.js";

export const onRequestGet = (context) => getMetrics(context.request, context.env, context);
