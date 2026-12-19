using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpuSimulator.Application.Commands;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Frames;
using VpuSimulator.Application.Interfaces.Messaging;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Interfaces.Simulation;
using VpuSimulator.Application.Messaging;
using VpuSimulator.Domain;
using VpuSimulator.Domain.Entities;
using VpuSimulator.Domain.Enums;
using VpuSimulator.Domain.Events;
using VpuSimulator.Domain.FollowUp;
using VpuSimulator.Domain.RuleContracts;

namespace VpuSimulator.Application.Scheduling;

/// <summary>
/// Hàm phát sự kiện thật sự của Emission Unit
/// Thực thi đúng 11 bước theo đặc tả Contract v4 §4.5:
/// 1. Đọc config.Current (ParsedTask, ParsedRule)
/// 2. Ánh xạ sang UnitInfo và RuleContext
/// 3. Dựng TickContext (Rng, Now, CorrelationStore, FixedValues, Mode)
/// 4. Kiểm tra ActiveFollowUpState (nếu cùng RunToken)
/// 5. Tra cứu RuleDefinition qua IRuleHandlerRegistry
/// 6. def.Handler.ExecuteAsync -> RuleDecision
/// 7. def.Builder.Build -> BuildResult (Event + Proposals)
/// 8. Ánh xạ EnvelopeMapper -> DataEventEnvelope
/// 9. Publish lên RabbitMQ (inbound.data.vpu.<task_id>)
/// 10. Commit proposals qua UnitRunner.TryCommit
/// 11. Trả về RuleOutcome.Emitted
/// </summary>
public static class UnitEmitter
{
    public static UnitEmitterFactory CreateFactory(
        IRuleHandlerRegistry registry,
        Func<string, IMessageBroker?> brokerResolver,
        ICorrelationStore correlationStore,
        ILogger? logger = null,
        FixedValues? fixedValues = null,
        SimulationMode mode = SimulationMode.Simulated,
        Action<UnitKey>? onEmitted = null,
        ISimulatorMetrics? metrics = null,
        IFrameProvider? frames = null,
        string fallbackImageKey = "p2.jpg",
        IUploadQueue? uploads = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(brokerResolver);
        ArgumentNullException.ThrowIfNull(correlationStore);
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackImageKey);
        metrics ??= NullSimulatorMetrics.Instance;

        return (UnitKey key, IUnitConfigSource config) =>
        {
            // Trạng thái follow-up được lưu riêng cho từng emission unit
            long savedRunToken = 0;
            ActiveFollowUpState? activeFollowUp = null;

            // Dữ liệu dẫn xuất từ cấu hình: chỉ dựng lại khi task/rule đổi (update-task), không dựng mỗi tick
            ParsedTask? cachedTask = null;
            ParsedRule? cachedParsedRule = null;
            UnitInfo? cachedUnit = null;
            RuleContext? cachedRule = null;

            // Chống ngập log: chỉ cảnh báo 1 lần cho mỗi đợt sự cố
            string? unresolvedLoggedFor = null;
            bool brokerDownLogged = false;
            bool sourceFallbackLogged = false;
            bool urlMissingLogged = false;

            return async (UnitEmitContext context, CancellationToken cancellationToken) =>
            {
                var cfg = config.Current;
                if (cfg.Rule.Enable == false)
                {
                    return RuleOutcome.NoMessage;
                }

                if (!ReferenceEquals(cfg.Task, cachedTask) || !ReferenceEquals(cfg.Rule, cachedParsedRule))
                {
                    var (frameWidth, frameHeight) = FrameSize.Resolve(
                        cfg.Task.Capability?.Width, cfg.Task.Capability?.Height);

                    cachedUnit = new UnitInfo(
                        AppId: key.AppId,
                        TaskId: cfg.Task.TaskId,
                        SourceId: cfg.Task.StreamUuid ?? string.Empty,
                        SourceName: cfg.Task.SourceInfo?.Name ?? string.Empty,
                        RoiId: cfg.Rule.RoiId,
                        FrameWidth: frameWidth,
                        FrameHeight: frameHeight
                    );
                    cachedRule = MapRuleContext(cfg.Rule);
                    cachedTask = cfg.Task;
                    cachedParsedRule = cfg.Rule;
                }

                var unit = cachedUnit!;
                var rule = cachedRule!;

                var tick = new TickContext(
                    Rng: context.PayloadRandom,
                    Now: context.Now,
                    Correlation: correlationStore,
                    FixedValues: fixedValues ?? FixedValues.Off,
                    Mode: mode
                );

                var active = (savedRunToken == context.RunToken) ? activeFollowUp : null;

                var def = registry.Resolve(rule.Name, rule.AiFlowCode);
                if (def is null)
                {
                    var warnKey = $"{rule.Name}|{rule.AiFlowCode}";
                    if (unresolvedLoggedFor != warnKey)
                    {
                        logger?.LogWarning(
                            "Unit {Unit}: không tìm thấy rule definition cho {RuleName} (aiFlowCode: {AiFlowCode})",
                            key, rule.Name, rule.AiFlowCode);
                        unresolvedLoggedFor = warnKey;
                    }

                    return RuleOutcome.Precondition;
                }

                unresolvedLoggedFor = null;

                // FR-GEN-7: thiếu URL nguồn thì không phát gì. Kiểm tra TRƯỚC handler nên không rút số ngẫu nhiên
                // (giữ nguyên chuỗi số ngẫu nhiên theo seed). Precondition đã được UnitRunner đếm.
                if (string.IsNullOrWhiteSpace(cfg.Task.Url))
                {
                    if (!urlMissingLogged)
                    {
                        logger?.LogWarning("Unit {Unit}: task không có url nguồn, không phát sự kiện (FR-GEN-7)", key);
                        urlMissingLogged = true;
                    }

                    return RuleOutcome.Precondition;
                }

                urlMissingLogged = false;
                
                // Resolve broker TRƯỚC khi chạy handler/builder (Build có thể TryDelete correlation)
                var broker = brokerResolver(unit.AppId);
                if (broker is null || !broker.IsConnected)
                {
                    // FR-ID-10: sự kiện bị bỏ (không lưu đệm) và được đếm là publish failure.
                    // Chỉ đếm khi identity còn tồn tại nhưng mất kết nối. broker == null nghĩa là identity đang bị gỡ:
                    // đếm lúc đó sẽ tạo thêm dòng metric cho app_id không còn tồn tại.
                    if (broker is not null)
                        metrics.PublishFailed(unit.AppId, RoutingKeys.DataKind);

                    if (!brokerDownLogged)
                    {
                        logger?.LogWarning("Unit {Unit}: broker của identity '{AppId}' chưa sẵn sàng, tạm dừng phát",
                            key, unit.AppId);
                        brokerDownLogged = true;
                    }

                    return RuleOutcome.Error;
                }

                brokerDownLogged = false;
                // Bước 1 rút số ngẫu nhiên: Handler ExecuteAsync
                var decision = await def.Handler.ExecuteAsync(unit, rule, tick, active, cancellationToken)
                    .ConfigureAwait(false);
                if (decision.Outcome != RuleOutcome.Emitted)
                {
                    return decision.Outcome;
                }

                // Bước 2 rút số ngẫu nhiên: Builder Build (dùng chung tick.Rng)
                var build = def.Builder.Build(unit, rule, tick, decision, active);

                // FR-FRM-7: chỉ sự kiện có ảnh và không phải tick follow-up mới cần frame và object key.
                FrameResult? frame = null;
                string? imageKey = null;
                if (frames is not null && decision.FollowUp is null
                    && build.Event is RecognitionEvent or ViolationEvent or AbnormalEvent)
                {
                    frame = await AcquireFrameAsync(frames, metrics, logger, key, unit, cfg.Task.Url, context.BypassFrames,
                        cancellationToken).ConfigureAwait(false);

                    // FR-FRM-9: key được chốt SAU khi sự kiện đã dựng xong (cần event_key, nhãn, vio_type_str).
                    // Có frame thật thì key theo IF-S3-3; ngược lại sự kiện tham chiếu ảnh fallback (IF-S3-4).
                    if (frame is { Outcome: FrameOutcome.Success, FilePath: not null })
                    {
                        if (string.IsNullOrWhiteSpace(unit.SourceId) && !sourceFallbackLogged)
                        {
                            logger?.LogWarning(
                                "Unit {Unit}: task không có uuid, dùng task id làm tiền tố object key", key);
                            sourceFallbackLogged = true;
                        }

                        imageKey = ObjectKeyBuilder.ForEvent(
                            build.Event, ObjectKeyBuilder.SourceSegment(unit.SourceId, unit.TaskId), Random.Shared);
                    }
                    else
                    {
                        imageKey = fallbackImageKey;
                    }
                }

                UnitLastMessage? lastMessage = null;
                var handedOver = false;
                try
                {
                    var stamp = context.CoalesceTimestamps ? TimestampCoalescer.FloorToSecond(context.Now) : context.Now;
                    var envelope = EnvelopeMapper.Map(unit.AppId, unit.TaskId, stamp, build.Event, imageKey);

                    var routingKey = RoutingKeys.Data(unit.TaskId);
                    await broker.PublishAsync(routingKey, envelope, cancellationToken).ConfigureAwait(false);
                    metrics.EventEmitted(key, def.EmittedGroup);

                    lastMessage = new UnitLastMessage(context.Now, routingKey, envelope);

                    // FR-OBJ-2/5: chỉ bàn giao ảnh cho hàng đợi upload SAU khi sự kiện đã publish thành công.
                    // Đặt handedOver = true trước EnqueueAsync vì từ thời điểm này hàng đợi chịu trách nhiệm xoá file tạm
                    // (kể cả khi bị drop, bị huỷ, hay upload xong/thất bại), tránh finally xoá mất ảnh đang chờ gửi.
                    if (uploads is not null && imageKey is not null
                        && frame is { Outcome: FrameOutcome.Success, FilePath: not null })
                    {
                        handedOver = true;
                        await uploads.EnqueueAsync(new UploadJob(imageKey, frame.FilePath, frame.IsTemporary),
                            cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (!handedOver) FrameFiles.DeleteIfTemporary(frame, logger);
                }

                // Sau khi publish thành công -> áp dụng state proposals qua TryCommit
                void ApplyProposals()
                {
                    if (build.Proposals is null) return;
                    foreach (var proposal in build.Proposals)
                    {
                        switch (proposal)
                        {
                            case SetActiveFollowUp setActive:
                                activeFollowUp = setActive.State;
                                savedRunToken = context.RunToken;
                                break;
                            case ClearActiveFollowUp:
                                activeFollowUp = null;
                                break;
                            case WriteCorrelation write:
                                correlationStore.Write(unit.AppId, write.Key, write.Value);
                                break;
                            default:
                                logger?.LogWarning(
                                    "Unit {Unit}: bỏ qua loại state proposal chưa được hỗ trợ {Proposal}",
                                    key, proposal.GetType().Name);
                                break;
                        }
                    }
                }

                if (context.TryCommit is null)
                {
                    logger?.LogWarning("Unit {Unit}: thiếu TryCommit, bỏ qua {Count} state proposal", key,
                        build.Proposals?.Count ?? 0);
                }
                else
                {
                    context.TryCommit(() =>
                    {
                        ApplyProposals();
                        // Cùng chỗ commit theo RunToken: lần phát của phiên cũ không ghi đè phiên mới.
                        if (lastMessage is not null) context.RecordLastMessage?.Invoke(lastMessage);
                    });
                }

                onEmitted?.Invoke(key);
                return RuleOutcome.Emitted;
            };
        };
    }

    public static RuleContext MapRuleContext(ParsedRule rule)
    {
        var raw = rule.Raw;
        var affectObjects = ParseAffectObjects(raw);

        AiFlowCode? aiFlowCode = null;
        if (rule.AiFlowCode.HasValue && Enum.IsDefined(typeof(AiFlowCode), rule.AiFlowCode.Value))
        {
            aiFlowCode = (AiFlowCode)rule.AiFlowCode.Value;
        }

        return new RuleContext
        {
            RoiId = rule.RoiId,
            Name = rule.Name,
            ZoneType = rule.Type ?? 0,
            AiFlowCode = aiFlowCode,
            Enable = rule.Enable ?? true,
            AffectObject = affectObjects,
            RawParams = raw
        };
    }

    public static IReadOnlyList<AffectObjectConfig>? ParseAffectObjects(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("affect_object", out var prop) ||
            prop.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<AffectObjectConfig>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var str = item.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    list.Add(new AffectObjectConfig(str, 0.0, Array.Empty<double>(), 0, Array.Empty<string>(), 0));
                }

                continue;
            }

            if (item.ValueKind != JsonValueKind.Object) continue;

            var label = item.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String
                ? l.GetString() ?? ""
                : "";
            var overlapRatio = ReadDouble(item, "overlap_ratio");
            var minArea = ReadInt(item, "min_area");
            var direction = ReadInt(item, "direction");

            var dimRatio = new List<double>();
            if (item.TryGetProperty("dim_ratio", out var dr) && dr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in dr.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v)) dimRatio.Add(v);
                }
            }

            var movement = new List<string>();
            if (item.TryGetProperty("movement", out var mov) && mov.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in mov.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.String) continue;
                    var s = el.GetString();
                    if (s != null) movement.Add(s);
                }
            }

            list.Add(new AffectObjectConfig(label, overlapRatio, dimRatio, minArea, movement, direction));
        }

        return list.Count > 0 ? list : null;
    }

    private static double ReadDouble(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d)
            ? d
            : 0.0;

    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : 0;

    // Lấy frame cho một sự kiện. KHÔNG bao giờ làm hỏng việc phát sự kiện (FR-FRM-3): lỗi chỉ được đếm và ghi log
    // Trả null khi không có file nào cần dọn (bypass profile hoặc lỗi).
    private static async Task<FrameResult?> AcquireFrameAsync(
        IFrameProvider frames, ISimulatorMetrics metrics, ILogger? logger,
        UnitKey key, UnitInfo unit, string? rtspUrl, bool bypassFrames, CancellationToken cancellationToken)
    {
        if (bypassFrames)
        {
            // Profile bypass_frames (FR-FRM-7): không chụp, dùng ảnh fallback
            metrics.FrameAcquired(FrameProviderNames.Bypass, FrameOutcomeLabel.Fallback);
            return null;
        }

        var providerName = frames.Name;
        try
        {
            var result = await frames.AcquireAsync(
                new FrameRequest(unit.AppId, unit.TaskId, unit.SourceId, rtspUrl), cancellationToken).ConfigureAwait(false);
            metrics.FrameAcquired(providerName, FrameOutcomeLabel.Of(result.Outcome));
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;   // gỡ unit hoặc tắt tiến trình, không phải lỗi chụp
        }
        catch (Exception ex)
        {
            metrics.FrameAcquired(providerName, FrameOutcomeLabel.Error);
            logger?.LogWarning(ex, "Unit {Unit}: lấy frame lỗi, sự kiện vẫn được phát", key);
            return null;
        }
    }
}