import { postEvents } from "../../telemetry-server/src/api.js";

export const onRequestPost = ({ request, env }) => postEvents(request, env);
