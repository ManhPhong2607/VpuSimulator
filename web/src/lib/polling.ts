// Chế độ API thật (NEXT_PUBLIC_USE_MOCK=false): dữ liệu làm mới theo SỰ KIỆN SSE của BE
// (components/server-events.tsx), nên hầu hết không còn polling.
// Chế độ dữ liệu giả: không có SSE nên giữ polling (chạy trong bộ nhớ, không tạo request mạng).
export const USE_HTTP_API = process.env.NEXT_PUBLIC_USE_MOCK === "false";

const pick = (mockMs: number, httpMs: number | false): number | false =>
  USE_HTTP_API ? httpMs : mockMs;

export const POLL = {
  // Kết nối broker và heartbeat không có sự kiện SSE: giữ polling thưa làm dự phòng
  vpus: pick(5_000, 30_000),
  health: pick(15_000, 30_000),
  // Đã có sự kiện SSE (identity_*, task_*, emitted): không polling
  vps: pick(5_000, false),
  units: pick(5_000, false),
  unitsAll: pick(4_000, false),
  unitLive: pick(3_000, false),
  eps: pick(3_000, false),
  correlation: pick(10_000, false),
  // BE không có sự kiện cho log: Live log vẫn hỏi lại, chỉ chạy khi đang mở màn đó
  log: 3_000,
} as const;