import { deleteInstallation } from "../../../telemetry-server/src/api.js";

export const onRequestDelete = ({ request, env, params }) => deleteInstallation(request, env, params.id);
