"use client";

import { useQuery } from "@tanstack/react-query";
import { api } from "@/lib/api";
import { POLL } from "@/lib/polling";

export function useSimulatorHealth() {
  return useQuery({
    queryKey: ["health"],
    queryFn: () => api.getHealth(),
    refetchInterval: POLL.health,
  });
}

export function useRuntimeSettings() {
  return useQuery({
    queryKey: ["runtime-settings"],
    queryFn: () => api.getRuntimeSettings(),
  });
}