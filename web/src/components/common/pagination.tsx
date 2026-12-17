"use client";

import { useState } from "react";
import { Button } from "@/components/ui/button";
import { cn } from "@/lib/utils";

export interface PageState<T> {
  pageItems: T[];
  page: number; // 0-based, đã kẹp trong [0, pageCount - 1]
  pageCount: number;
  total: number;
  from: number; // 1-based, 0 khi rỗng
  to: number;
  setPage: (p: number) => void;
}

/**
 * Phân trang phía FE trên mảng đã có (BE hiện trả cả danh sách).
 * - resetKey đổi (vd. đổi bộ lọc) thì về trang đầu.
 * - initialIndex: mở sẵn trang chứa phần tử đó (dùng cho VPU đang bung theo ?vpu=…).
 * - Danh sách co lại (xoá bớt) thì tự kẹp về trang cuối còn tồn tại.
 */
export function usePagination<T>(
  items: T[],
  pageSize: number,
  opts: { resetKey?: string; initialIndex?: number } = {},
): PageState<T> {
  const { resetKey = "", initialIndex = -1 } = opts;
  const [page, setPageRaw] = useState(() =>
    initialIndex >= 0 ? Math.floor(initialIndex / pageSize) : 0,
  );
  const [prevKey, setPrevKey] = useState(resetKey);
  if (prevKey !== resetKey) {
    setPrevKey(resetKey);
    setPageRaw(0);
  }

  const pageCount = Math.max(1, Math.ceil(items.length / pageSize));
  const current = Math.min(page, pageCount - 1);
  const start = current * pageSize;

  return {
    pageItems: items.slice(start, start + pageSize),
    page: current,
    pageCount,
    total: items.length,
    from: items.length === 0 ? 0 : start + 1,
    to: Math.min(start + pageSize, items.length),
    setPage: (p) => setPageRaw(Math.min(Math.max(p, 0), pageCount - 1)),
  };
}

/** Chỉ hiện khi có từ 2 trang trở lên, nên màn ít dữ liệu vẫn giống thiết kế. */
export function Pagination<T>({
  p,
  unit = "dòng",
  dark = false,
  className,
}: {
  p: PageState<T>;
  unit?: string;
  dark?: boolean;
  className?: string;
}) {
  if (p.pageCount <= 1) return null;

  const btn = cn(
    "h-7 px-2.5 text-xs",
    dark &&
      "border-[#2a3040] bg-transparent text-[#c7c9d1] hover:bg-[#1c2540] hover:text-white",
  );

  return (
    <nav
      aria-label="Phân trang"
      className={cn(
        "flex items-center justify-between gap-3 border-t px-4 py-2 text-[11.5px]",
        dark ? "border-[#1f2430] text-[#8b8f9a]" : "text-[#8b8f9a]",
        className,
      )}
    >
      <span>
        Hiện {p.from}–{p.to} / {p.total} {unit}
      </span>
      <span className="flex items-center gap-1.5">
        <Button size="sm" variant="outline" className={btn} disabled={p.page === 0} onClick={() => p.setPage(0)} aria-label="Trang đầu">«</Button>
        <Button size="sm" variant="outline" className={btn} disabled={p.page === 0} onClick={() => p.setPage(p.page - 1)}>‹ Trước</Button>
        <span className="px-1.5 tabular-nums">Trang {p.page + 1}/{p.pageCount}</span>
        <Button size="sm" variant="outline" className={btn} disabled={p.page >= p.pageCount - 1} onClick={() => p.setPage(p.page + 1)}>Sau ›</Button>
        <Button size="sm" variant="outline" className={btn} disabled={p.page >= p.pageCount - 1} onClick={() => p.setPage(p.pageCount - 1)} aria-label="Trang cuối">»</Button>
      </span>
    </nav>
  );
}