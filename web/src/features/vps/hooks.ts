"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, type Vps, type VpsRef } from "@/lib/api";
import { useOptimisticList } from "@/lib/optimistic";
import { POLL } from "@/lib/polling";

export const vpsKeys = {
  byVpu: (appId: string) => ["vps", "by-vpu", appId] as const,
  detail: (appId: string, taskId: string) => ["vps", "detail", appId, taskId] as const,
};

export function useVpsList(appId: string) {
  return useQuery({
    queryKey: vpsKeys.byVpu(appId),
    queryFn: () => api.listVps(appId),
    enabled: !!appId,
    refetchInterval: POLL.vps,
  });
}

export function useVps(appId: string, taskId: string) {
  return useQuery({
    queryKey: vpsKeys.detail(appId, taskId),
    queryFn: () => api.getVps({ appId, taskId }),
    // API thật: làm mới theo sự kiện SSE của BE (components/server-events.tsx). Polling chỉ còn ở chế độ dữ liệu giả
    refetchInterval: POLL.vps,
  });
}

/** Bật/tắt trong bảng VPS của một VPU (trong một VPU thì taskId là duy nhất). */
export function useSetVpsEnabled(appId: string) {
  const qc = useQueryClient();
  const list = useOptimisticList<Vps>(vpsKeys.byVpu(appId), (v) => v.taskId);
  return useMutation({
    mutationFn: (v: { taskId: string; enabled: boolean }) =>
      api.setVpsEnabled({ appId, taskId: v.taskId }, v.enabled),
    onMutate: (v) => list.patch(v.taskId, (x) => ({ ...x, enabled: v.enabled })),
    onError: (_e, _v, ctx) => list.rollback(ctx?.prev),
    onSettled: () => qc.invalidateQueries(),
  });
}

/** Bật/tắt ở trang chi tiết VPS. */
export function useToggleVps() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: VpsRef & { enabled: boolean }) =>
      api.setVpsEnabled({ appId: v.appId, taskId: v.taskId }, v.enabled),
    onSettled: () => qc.invalidateQueries(),
  });
}

export function useRemoveVps() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (ref: VpsRef) => api.removeVps(ref),
    onSettled: () => qc.invalidateQueries(),
  });
}