"use client";

import { useEffect } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { USE_HTTP_API } from "@/lib/polling";

// Luồng SSE của BE: GET /api/v1/stream (qua proxy /api/control/stream).
// Sự kiện: identity_added, identity_removed, task_added, task_removed, emitted,
// kèm khung heartbeat 5 giây (không có tên event, bỏ qua).
const STREAM_URL = "/api/control/stream";
const EMITTED_THROTTLE_MS = 3_000;
const STRUCTURE_DEBOUNCE_MS = 300;

type Key = readonly string[];
const STRUCTURE_KEYS: Key[] = [
  ["vpus"], ["vps"], ["units"], ["unit-live"], ["eps-by-vpu"],
  ["health"], ["scenario"], ["correlation"],
];
const EMITTED_KEYS: Key[] = [
  ["vpus"], ["vps"], ["units"], ["unit-live"], ["eps-by-vpu"], ["correlation"],
];
const STRUCTURE_EVENTS = ["identity_added", "identity_removed", "task_added", "task_removed"];

/** Một kết nối SSE cho cả console: nhận sự kiện của BE rồi làm mới đúng dữ liệu liên quan. */
export function ServerEvents() {
  const qc = useQueryClient();

  useEffect(() => {
    if (!USE_HTTP_API) return undefined; // dữ liệu giả không có SSE

    let es: EventSource | null = null;
    let stopped = false;
    let needSync = false;
    let retryDelay = 2_000;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let structureTimer: ReturnType<typeof setTimeout> | undefined;
    let emittedTimer: ReturnType<typeof setTimeout> | undefined;
    let settleTimer: ReturnType<typeof setTimeout> | undefined;

    const refresh = (keys: Key[]) =>
      keys.forEach((queryKey) => void qc.invalidateQueries({ queryKey }));

    // Thay đổi cấu trúc (thêm/gỡ identity, task): gom các sự kiện dồn dập thành một lần làm mới
    const onStructure = () => {
      clearTimeout(structureTimer);
      structureTimer = setTimeout(() => refresh(STRUCTURE_KEYS), STRUCTURE_DEBOUNCE_MS);
    };

    // Unit phát (rất dày): tối đa một lần làm mới mỗi EMITTED_THROTTLE_MS
    const onEmitted = () => {
      clearTimeout(settleTimer);
      if (emittedTimer) return; // đã hẹn làm mới
      emittedTimer = setTimeout(() => {
        emittedTimer = undefined;
        refresh(EMITTED_KEYS);
        // Làm mới thêm một lần sau khi sự kiện dừng, để eps về 0 đúng lúc
        settleTimer = setTimeout(() => refresh(EMITTED_KEYS), EMITTED_THROTTLE_MS);
      }, EMITTED_THROTTLE_MS);
    };

    const connect = () => {
      if (stopped) return;
      const source = new EventSource(STREAM_URL);
      es = source;

      source.onopen = () => {
        retryDelay = 2_000;
        if (needSync) {
          needSync = false;
          refresh(STRUCTURE_KEYS); // bù các sự kiện bị lỡ trong lúc mất kết nối
        }
      };

      source.onerror = () => {
        needSync = true;
        // BE tắt hoặc trả phản hồi không phải SSE: trình duyệt đóng hẳn và không tự nối lại,
        // nên tự nối lại sau một khoảng giãn cách tăng dần.
        if (source.readyState === EventSource.CLOSED && !stopped) {
          source.close();
          retryTimer = setTimeout(connect, retryDelay);
          retryDelay = Math.min(retryDelay * 2, 30_000);
        }
      };

      for (const name of STRUCTURE_EVENTS) source.addEventListener(name, onStructure);
      source.addEventListener("emitted", onEmitted);
    };

    connect();

    return () => {
      stopped = true;
      es?.close();
      for (const t of [retryTimer, structureTimer, emittedTimer, settleTimer]) clearTimeout(t);
    };
  }, [qc]);

  return null;
}