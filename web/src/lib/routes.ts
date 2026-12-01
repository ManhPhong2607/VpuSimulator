export const vpuHref = (appId: string) => `/vpu?vpu=${encodeURIComponent(appId)}`;
export const vpsHref = (appId: string, taskId: string) =>
  `/vps/${encodeURIComponent(appId)}/${encodeURIComponent(taskId)}`;