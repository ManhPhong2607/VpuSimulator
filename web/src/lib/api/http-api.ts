import { aiFlowName } from "./ai-flow-code";
import { ApiError, type ControlApi } from "./control-api";
import { http } from "./http-client";
import { makeUnitId, parseUnitId } from "./unit-id";
import type {
  ApplyResult,
  CorrelationStore,
  LastResponse,
  LoadedScenario,
  LogEntry,
  LogOutcome,
  OffReason,
  ProfileDef,
  ProfileInput,
  RuleCatalogItem,
  RuleConf,
  RuleStatus,
  RuntimeSettings,
  ScenarioFile,
  ScenarioValidation,
  StopAllResult,
  SystemConfig,
  Unit,
  UnitDetail,
  UnitResult,
  ValidationIssue,
  Vps,
  Vpu,
  VpuEps,
  VpuStatus,
} from "./types";
import { POLL } from "../polling";

const enc = encodeURIComponent;

// Hàm chuyển đổi dưới đây bám theo DTO trong VpuSimulator.Api/Endpoints/ControlApiModels.cs.
// http-client đã đổi snake_case sang camelCase (trừ rule_conf, payload và hai map eps theo identity).

/* ---------- kiểu phản hồi (sau camelize) ---------- */

type IdentityDto = {
  appId: string;
  connected: boolean;
  tasks: number;
  units: number;
  profile: string;
  eps: number;
  heartbeat: { enabled: boolean; interval: string; intervalSeconds: number; lastAt: string | null };
  enabled: boolean;
  status: VpuStatus;
  heartbeatFailures: number
};

/** GET /units/{appId}/{task}/{roi}/last-message (200). payload là envelope nguyên trạng, không bị cắt. */
type LastMessageDto = {
  emittedAt: string;
  routingKey: string;
  kind: string;
  sizeBytes: number;
  payload: unknown;
};

type TaskDto = {
  appId: string;
  task: string;
  uuid: string | null;
  taskType: string | null;
  rules: { roiId: number; name: string }[];
  sourceInfo: { name: string | null; address: string | null; location: string | null } | null;
  url: string | null;
  capability: { width: number | null; height: number | null; fps: number | null } | null;
  eps: number;
  enabled: boolean;
  status: "running" | "off";
  offReason?: OffReason;
};

type UnitDto = {
  appId: string;
  task: string;
  roi: number;
  rule: string;
  auto: boolean;
  nextDueAt: string | null;
  lastEmitAt: string | null;
  profile: string;
  ruleType: number | null;
  aiFlowCode: number | null;
  resetTimerSec: number | null;
  eps: number;
  lastResult: UnitResult | null;
  offReason?: OffReason;
  ruleConf?: RuleConf;
};

type StatusDto = {
  identities?: number;
  identitiesConnected?: number;
  epsActualByIdentity?: Record<string, number>;
  epsTargetByIdentity?: Record<string, number | null>;
};

type ProfileDto = Omit<ProfileDef, "mergeTimestamp"> & { coalesceTimestamps: boolean };

type LogLineDto = {
  id: string;
  at: string;
  outcome: LogOutcome;
  appId?: string;
  task?: string;
  rule?: string;
  detail: string;
  message?: LogEntry["message"];
};

type CorrelationDto = {
  total: number;
  ttl: string;
  limitPerIdentity: number;
  items: { appId: string; eventKey: string; label: string | null; writtenAt: string }[];
};

type ConfigDto = {
  log?: { level?: string; verbose?: boolean };
  simulation?: { aiBackend?: string };
  brokers?: Record<string, { host?: string; port?: number; exchange?: string }>;
};

/* ---------- chuyển đổi ---------- */

const mapVpu = (i: IdentityDto): Vpu => ({
  appId: i.appId,
  // BE không lưu tên hiển thị (contract 10.2 mục 5): tạm dùng app_id
  displayName: i.appId,
  enabled: i.enabled,
  status: i.enabled && !i.connected ? "disconnected" : i.status,
  profile: i.profile,
  vpsCount: i.tasks,
  unitCount: i.units,
  eps: i.eps,
  heartbeat: {
    enabled: i.heartbeat.enabled,
    intervalSec: i.heartbeat.intervalSeconds,
    lastAt: i.heartbeat.lastAt,
    failures: i.heartbeatFailures,
  },
});

/** BE không gắn profile cho task; lấy từ các unit của nó. */
function profileOf(units: UnitDto[], appId: string, task: string): string {
  const set = new Set(
    units.filter((u) => u.appId === appId && u.task === task).map((u) => u.profile),
  );
  if (set.size === 0) return "—";
  return set.size === 1 ? [...set][0] : "nhiều profile";
}

const mapVps = (t: TaskDto, profile: string): Vps => ({
  appId: t.appId,
  name: t.sourceInfo?.name || t.task,
  streamUuid: t.uuid ?? "",
  address: t.sourceInfo?.address || t.sourceInfo?.location || "",
  url: t.url ?? "",
  camera: {
    width: t.capability?.width ?? 0,
    height: t.capability?.height ?? 0,
    fps: t.capability?.fps ?? 0,
  },
  taskId: t.task,
  taskType: t.taskType ?? "",
  taskCount: 1,
  unitCount: t.rules.length,
  enabled: t.enabled,
  status: t.status,
  offReason: t.offReason,
  profile,
  eps: t.eps,
});

const mapUnit = (u: UnitDto, vpsName: string): Unit => ({
  id: makeUnitId(u.appId, u.task, u.roi, u.rule),
  appId: u.appId,
  taskId: u.task,
  roiId: u.roi,
  vpuName: u.appId,
  vpsName,
  name: u.rule,
  aiFlowCode: { name: aiFlowName(u.aiFlowCode), code: u.aiFlowCode },
  ruleType: u.ruleType,
  enabled: u.auto,
  offReason: u.offReason,
  // rule density (reset_timer > 0) bỏ qua profile: hiển thị theo reset_timer (FR-SIM-13)
  profile: u.resetTimerSec ? `reset_timer ${u.resetTimerSec}s` : u.profile,
  eps: u.eps,
  lastResult: u.lastResult ?? "none", // null = chưa phát lần nào
});

const taskNames = (tasks: TaskDto[]) =>
  new Map(tasks.map((t) => [`${t.appId}/${t.task}`, t.sourceInfo?.name || t.task]));

// SRS gọi là coalesce_timestamps, FE gọi là mergeTimestamp
const toProfile = ({ coalesceTimestamps, ...p }: ProfileDto): ProfileDef => ({
  ...p,
  mergeTimestamp: coalesceTimestamps,
});
const fromProfile = ({ mergeTimestamp, ...p }: ProfileInput) => ({
  ...p,
  coalesceTimestamps: mergeTimestamp,
});

const mapLog = (l: LogLineDto): LogEntry => ({
  id: l.id,
  at: l.at,
  outcome: l.outcome,
  identity: l.appId ?? "",
  taskId: l.task,
  rule: l.rule,
  detail: l.detail,
  message: l.message,
});

function unitRef(unitId: string) {
  const u = parseUnitId(unitId);
  return {
    path: `units/${enc(u.appId)}/${enc(u.taskId)}/${enc(u.roiId)}`,
    // khoá unit gồm tên rule (contract 10.1); thiếu thì BE trả 409 khi nhiều rule cùng roi
    query: { rule: u.rule },
  };
}

const patchIdentity = async (appId: string, body: unknown) =>
  mapVpu(await http.patch<IdentityDto>(`identities/${enc(appId)}`, body));

/** File scenario là chuỗi JSON; parse ở FE, gửi lên dạng đối tượng nguyên trạng. */
function parseScenario(file: ScenarioFile): { doc?: unknown; invalid?: ValidationIssue } {
  try {
    return { doc: JSON.parse(file.content) };
  } catch (e) {
    return {
      invalid: {
        severity: "error",
        title: "File không phải JSON hợp lệ",
        detail: (e as Error).message,
      },
    };
  }
}

// Log: BE không có event SSE `log`, nên FE hỏi lại GET /logs theo nhịp và chỉ phát dòng mới (id dạng l<số>)
let lastLogSeq = 0;
const seqOf = (id: string) => Number(id.replace(/^l/, "")) || 0;

export const httpApi: ControlApi = {
  /* ===== Hệ thống ===== */

  async getHealth() {
    // BE không báo object storage nên không có `storage`. Broker suy ra từ số identity đang kết nối.
    const online = await http.get("healthz").then(() => true, () => false);
    if (!online) return { online: false, broker: false };
    const st = await http.get<StatusDto>("status").catch(() => null);
    const broker = !st || !st.identities ? true : (st.identitiesConnected ?? 0) > 0;
    return { online: true, broker };
  },

  async getSystemConfig(): Promise<SystemConfig> {
    const [cfg, st] = await Promise.all([
      http.get<ConfigDto>("config"),
      http.get<StatusDto>("status"),
    ]);
    const b = Object.values(cfg.brokers ?? {})[0];
    return {
      broker: b
        ? {
            host: b.port ? `${b.host}:${b.port}` : (b.host ?? ""),
            outboundExchange: b.exchange,
            connected: st.identities ? (st.identitiesConnected ?? 0) > 0 : undefined,
          }
        : undefined,
      aiBackend: cfg.simulation?.aiBackend ? { mode: cfg.simulation.aiBackend } : undefined,
      // BE chưa trả cấu hình object storage và on-demand AI API: hai thẻ đó sẽ không hiện
    };
  },

  async getRuntimeSettings() {
    const cfg = await http.get<ConfigDto>("config");
    const level = cfg.log?.level;
    if (!level || !["info", "debug", "warn", "error"].includes(level) || typeof cfg.log?.verbose !== "boolean") {
      throw new ApiError(502, "GET /config không có log.level và log.verbose như dự kiến.");
    }
    return { logLevel: level as RuntimeSettings["logLevel"], verbose: cfg.log.verbose };
  },

  async updateRuntimeSettings(patch) {
    if (patch.logLevel !== undefined) await http.post("logs/level", { level: patch.logLevel });
    if (patch.verbose !== undefined) await http.post("logs/verbose", { enabled: patch.verbose });
    return httpApi.getRuntimeSettings();
  },

  /* ===== VPU (identity) ===== */

  async listVpus() {
    return (await http.get<IdentityDto[]>("identities")).map(mapVpu);
  },

  async createVpu(input) {
    // BE nhận app_id, profile, heartbeat (chuỗi như 30s); không có display_name (contract 10.2 mục 5)
    const created = mapVpu(
      await http.post<IdentityDto>("identities", {
        appId: input.appId,
        profile: input.profile,
        heartbeat: `${input.heartbeatIntervalSec}s`,
      }),
    );
    return input.heartbeatEnabled
      ? created
      : patchIdentity(created.appId, { heartbeat: { enabled: false } });
  },

  async updateVpu(appId, input) {
    // BE từ chối đổi profile (W-10) và display_name qua PATCH, nên chỉ gửi heartbeat
    return patchIdentity(appId, {
      heartbeat: {
        enabled: input.heartbeatEnabled,
        interval:
          input.heartbeatIntervalSec !== undefined ? `${input.heartbeatIntervalSec}s` : undefined,
      },
    });
  },

  async setVpuEnabled(appId, enabled) {
    await patchIdentity(appId, { enabled });
  },

  async setHeartbeatEnabled(appId, enabled) {
    await patchIdentity(appId, { heartbeat: { enabled } });
  },

  async setHeartbeatInterval(appId, intervalSec) {
    await patchIdentity(appId, { heartbeat: { interval: `${intervalSec}s` } });
  },

  async removeVpu(appId) {
    await http.delete(`identities/${enc(appId)}`, { confirm: true });
  },

  async listProfileNames() {
    return (await httpApi.listProfiles()).map((p) => p.name);
  },

  /* ===== VPS (= task) ===== */

  async listVps(appId) {
    const [tasks, units] = await Promise.all([
      http.get<TaskDto[]>("tasks", { app_id: appId }),
      http.get<UnitDto[]>("units", { app_id: appId }),
    ]);
    return tasks.map((t) => mapVps(t, profileOf(units, t.appId, t.task)));
  },

  async getVps(ref) {
    const [t, units] = await Promise.all([
      http.get<TaskDto>(`tasks/${enc(ref.appId)}/${enc(ref.taskId)}`),
      http.get<UnitDto[]>("units", { app_id: ref.appId }),
    ]);
    return mapVps(t, profileOf(units, t.appId, t.task));
  },

  async setVpsEnabled(ref, enabled) {
    await http.patch(`tasks/${enc(ref.appId)}/${enc(ref.taskId)}`, { enabled });
  },

  async removeVps(ref) {
    await http.delete(`tasks/${enc(ref.appId)}/${enc(ref.taskId)}`, { confirm: true });
  },

  /* ===== Bài toán (unit) ===== */

  async listUnits(filter) {
    const [list, tasks] = await Promise.all([
      http.get<UnitDto[]>("units", { app_id: filter?.appId }),
      http.get<TaskDto[]>("tasks", { app_id: filter?.appId }),
    ]);
    const names = taskNames(tasks);
    const units = list.map((u) => mapUnit(u, names.get(`${u.appId}/${u.task}`) ?? u.task));
    return filter?.taskId ? units.filter((u) => u.taskId === filter.taskId) : units;
  },

  async setUnitEnabled(unitId, enabled) {
    const { path, query } = unitRef(unitId);
    await http.post(`${path}/auto`, { auto: enabled }, query);
  },

  async getUnitDetail(unitId): Promise<UnitDetail> {
    const { path, query } = unitRef(unitId);
    const u = parseUnitId(unitId);
    const [d, task] = await Promise.all([
      http.get<UnitDto>(path, query),
      http.get<TaskDto>(`tasks/${enc(u.appId)}/${enc(u.taskId)}`),
    ]);
    const vpsName = task.sourceInfo?.name || task.task;
    return { unit: mapUnit(d, vpsName), vpuName: d.appId, vpsName, ruleConf: d.ruleConf ?? {} };
  },

  async updateRuleConf(unitId, conf) {
    // rule_conf gửi nguyên trạng; id và name trong body phải khớp đường dẫn, sai thì 400
    const { path, query } = unitRef(unitId);
    await http.put(`${path}/rule-conf`, conf, true, query);
  },

  async getUnitLive(unitId) {
    const { path, query } = unitRef(unitId);
    const d = await http.get<UnitDto>(path, query);
    return {
      nextInSec:
        d.auto && d.nextDueAt
          ? Math.max(0, Math.round((Date.parse(d.nextDueAt) - Date.now()) / 1000))
          : null,
      lastEmit: d.lastEmitAt ? { at: d.lastEmitAt, result: d.lastResult ?? "none" } : null,
      notice: null, // BE chưa có thông báo kiểu precondition cho từng unit
    };
  },

  async getLastResponse(unitId): Promise<LastResponse | null> {
    const { path, query } = unitRef(unitId);
    try {
      // 200: có bản tin · 204: unit có nhưng chưa phát lần nào (http-client trả undefined)
      // 404: unit không còn · 409: trùng rule (đã gửi ?rule nên hiếm gặp, để lỗi nổi lên)
      const dto = await http.get<LastMessageDto | undefined>(`${path}/last-message`, query);
      if (!dto) return null;
      return {
        emittedAt: dto.emittedAt,
        routingKey: dto.routingKey,
        kind: dto.kind,
        sizeBytes: dto.sizeBytes,
        payload: dto.payload,
        assumed: true, // ý nghĩa nút Response vẫn chờ mentor xác nhận
      };
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) return null;
      throw e;
    }
  },

  async forceEmit(unitId) {
    const { path, query } = unitRef(unitId);
    await http.post(`${path}/trigger`, undefined, query);
  },

  async stopAllTasks(opts) {
    return http.delete<StopAllResult>("tasks", { confirm: opts.confirm });
  },

  /* ===== Profile ===== */

  async listProfiles() {
    return (await http.get<ProfileDto[]>("profiles")).map(toProfile);
  },

  async createProfile(input) {
    return toProfile(await http.post<ProfileDto>("profiles", fromProfile(input)));
  },

  async updateProfile(name, input) {
    // gửi ĐỦ mọi trường (FR-CFG-9); name trong body phải khớp đường dẫn
    return toProfile(await http.put<ProfileDto>(`profiles/${enc(name)}`, fromProfile(input)));
  },

  async deleteProfile(name, opts) {
    await http.delete(`profiles/${enc(name)}`, { confirm: opts.confirm });
  },

  async resetProfileToDefault(name, opts) {
    return toProfile(
      await http.post<ProfileDto>(`profiles/${enc(name)}/reset`, undefined, {
        confirm: opts.confirm,
      }),
    );
  },

  async applyProfile(profile, scope) {
    return http.post<ApplyResult>("profiles/apply", {
      profile,
      ...(scope.kind !== "all" ? { appId: scope.appId } : {}),
      ...(scope.kind === "task" ? { task: scope.taskId } : {}),
    });
  },

  async getEpsByVpu() {
    const [status, vpus] = await Promise.all([
      http.get<StatusDto>("status"),
      httpApi.listVpus(),
    ]);
    return vpus.map(
      (v): VpuEps => ({
        appId: v.appId,
        name: v.displayName || v.appId,
        enabled: v.enabled,
        profile: v.profile,
        targetEps: status.epsTargetByIdentity?.[v.appId] ?? null,
        actualEps: status.epsActualByIdentity?.[v.appId] ?? 0,
      }),
    );
  },

  /* ===== Scenario ===== */

  async getLoadedScenario() {
    // 204 nếu chưa nạp. BE chỉ trả số lượng, seed, loaded_at (không có tên hay trạng thái chạy)
    return (await http.get<LoadedScenario | undefined>("scenario")) ?? null;
  },

  async validateScenario(file): Promise<ScenarioValidation> {
    const { doc, invalid } = parseScenario(file);
    if (invalid) return { issues: [invalid], okMessage: null };
    const r = await http.post<{ issues: ValidationIssue[]; okIdentities: number; okTasks: number }>(
      "scenario",
      doc,
      { validate_only: true },
      true,
    );
    return {
      issues: r.issues,
      okMessage:
        r.okIdentities + r.okTasks > 0
          ? `${r.okIdentities} identity, ${r.okTasks} task và mọi seed khác đều hợp lệ.`
          : null,
    };
  },

  async applyScenario(file) {
    const { doc, invalid } = parseScenario(file);
    if (invalid) throw new ApiError(400, invalid.detail);
    await http.post("scenario", doc, undefined, true);
    const info = await httpApi.getLoadedScenario();
    if (!info) throw new ApiError(502, "Đã nạp nhưng không đọc lại được thông tin scenario.");
    return info;
  },

  async removeScenario(opts) {
    await http.delete("scenario", { confirm: opts.confirm });
  },

  /* ===== Live log ===== */

  async listLog() {
    const list = (await http.get<LogLineDto[]>("logs", { n: 2000 })).map(mapLog);
    for (const e of list) lastLogSeq = Math.max(lastLogSeq, seqOf(e.id));
    return list;
  },

  subscribeLog(onEntry) {
    let stopped = false;
    const tick = async () => {
      try {
        const fresh = (await http.get<LogLineDto[]>("logs", { n: 200 }))
          .map(mapLog)
          .filter((e) => seqOf(e.id) > lastLogSeq)
          .reverse(); // BE trả mới nhất trước; phát dòng cũ nhất trước để giao diện chèn đúng thứ tự
        for (const e of fresh) {
          lastLogSeq = Math.max(lastLogSeq, seqOf(e.id));
          if (!stopped) onEntry(e);
        }
      } catch {
        /* bỏ qua một lần lỗi, thử lại ở nhịp sau */
      }
    };
    // BE không có sự kiện SSE cho log; nếu BE thêm event `log` thì thay đoạn hỏi lại này bằng lắng nghe sự kiện.
    const timer = setInterval(() => void tick(), POLL.log);
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  },

  /* ===== Correlation, rules ===== */

  async getCorrelation(): Promise<CorrelationStore> {
    const d = await http.get<CorrelationDto>("correlation", { n: 50 });
    return {
      total: d.total,
      ttl: d.ttl,
      limitPerIdentity: d.limitPerIdentity,
      items: d.items.map((i) => ({
        id: `${i.appId}/${i.eventKey}`, // khoá của mục là cặp (app_id, event_key)
        identity: i.appId,
        eventKey: i.eventKey,
        label: i.label ?? "",
        writtenAt: i.writtenAt,
      })),
    };
  },

  async deleteCorrelationEntry(id) {
    const cut = id.indexOf("/");
    if (cut < 1) throw new ApiError(400, `Id correlation không hợp lệ: ${id}`);
    await http.delete(`correlation/${enc(id.slice(0, cut))}/${enc(id.slice(cut + 1))}`, {
      confirm: true,
    });
  },

  async clearCorrelation(opts) {
    await http.delete("correlation", { confirm: opts.confirm });
  },

  async listRules() {
    const list = await http.get<
      { name: string; group: string | null; aiFlowCodes?: number[] | null; status: RuleStatus }[]
    >("rules");
    return list.map(
      (r): RuleCatalogItem => ({
        name: r.name,
        group: r.group,
        aiFlowCodes: r.aiFlowCodes ?? [],
        status: r.status,
      }),
    );
  },
};