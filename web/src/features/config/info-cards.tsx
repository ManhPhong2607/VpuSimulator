"use client";

import { Button } from "@/components/ui/button";
import { cn } from "@/lib/utils";
import { card } from "./styles";
import { useSystemConfig } from "./hooks";

type Style = "mono" | "ok" | "err" | "warn" | "muted";
interface Row { label: string; value?: string | null; style?: Style }

const VALUE: Record<Style, string> = {
  mono: "font-mono",
  ok: "text-success",
  err: "text-danger",
  warn: "text-warning",
  muted: "text-[#8b8f9a]",
};

function InfoCard({ title, rows }: { title: string; rows: Row[] }) {
  const shown = rows.filter((r) => r.value !== undefined && r.value !== null);
  if (shown.length === 0) return null;
  return (
    <div className={cn(card, "gap-3.5")}>
      <div className="text-[13px] font-semibold">{title}</div>
      {shown.map((r) => (
        <div key={r.label} className="flex justify-between gap-4 text-[12.5px]">
          <span className="text-muted-foreground">{r.label}</span>
          <span className={cn("text-right", VALUE[r.style ?? "mono"])}>{r.value}</span>
        </div>
      ))}
    </div>
  );
}

export function InfoCards() {
  const { data: c, isLoading, isError, refetch } = useSystemConfig();

  if (isLoading) return <p className="col-span-2 text-muted-foreground">Đang tải cấu hình…</p>;
  if (isError || !c) {
    return (
      <div role="alert" className="col-span-2 flex items-center gap-3 text-danger">
        Không tải được cấu hình.
        <Button size="sm" variant="outline" onClick={() => refetch()}>Thử lại</Button>
      </div>
    );
  }

  const { broker: b, storage: s, onDemandApi: o, aiBackend: a } = c;
  return (
    <>
      {b && (
        <InfoCard
          title="Broker"
          rows={[
            { label: "Host", value: b.host },
            { label: "Outbound exchange", value: b.outboundExchange },
            { label: "Inbound routing", value: b.inboundRouting },
            {
              label: "Status",
              value: b.connected === undefined ? undefined : b.connected ? "connected" : "disconnected",
              style: b.connected ? "ok" : "err",
            },
          ]}
        />
      )}
      {s && (
        <InfoCard
          title="Object storage"
          rows={[
            { label: "Backend", value: s.backend },
            { label: "Access", value: s.access },
            { label: "Upload delay", value: s.uploadDelay },
            { label: "Retry", value: s.retry },
          ]}
        />
      )}
      {o && (
        <InfoCard
          title="On-demand AI API"
          rows={[
            { label: "Listener", value: o.listener },
            { label: "Auth", value: o.auth, style: o.unauthenticated ? "warn" : "mono" },
          ]}
        />
      )}
      {a && (
        <InfoCard
          title="AI backend"
          rows={[
            { label: "Mode", value: a.mode },
            {
              label: "Model service (RPC)",
              value: a.modelService === undefined ? undefined : (a.modelService ?? "not implemented yet"),
              style: a.modelService ? "mono" : "muted",
            },
            { label: "Frame mode", value: a.frameMode },
          ]}
        />
      )}
    </>
  );
}