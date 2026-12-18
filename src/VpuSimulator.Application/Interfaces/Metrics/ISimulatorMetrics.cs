using VpuSimulator.Application.Scheduling;
using VpuSimulator.Domain;

namespace VpuSimulator.Application.Interfaces.Metrics;

//
/// Nơi lớp Application báo "việc này vừa xảy ra" để đếm. Application chỉ biết interface này,
/// cài đặt thật (Prometheus) nằm ở lớp Api, giống cách IMessageBroker và IObjectStorage đang làm
/// Mọi phương thức phải nhanh, không ném exception, vì được gọi trong vòng phát sự kiện
/// </summary>
public interface ISimulatorMetrics
{
    //Một sự kiện đã được publish thành công (events_emitted_total). group: density, violation, recognition, abnormal
    void EventEmitted(UnitKey key, int? emittedGroup);

    //Kết quả một lần tạo payload (generation_outcomes_total, FR-GEN-8).
    void GenerationOutcome(UnitKey key, RuleOutcome outcome);

    //Tick bị bỏ hoặc bị lùi (ticks_skipped_total, FR-SIM-12). reason: TickSkipReason
    void TickSkipped(UnitKey key, string reason);

    //Một lệnh VMS đã được handler xử lý xong, không ném exception (commands_handled_total)
    void CommandHandled(string appId, string command);

    //Một lệnh hoặc phần tử lệnh bị từ chối (commands_rejected_total). reason: xem CommandStats.ReasonOf
    void CommandRejected(string appId, string reason);

    //Rule bị bỏ vì chưa hỗ trợ (rules_skipped_total)
    void RuleSkipped(string appId, string ruleName);

    //Lỗi nghiêm trọng đã được bắt để tiến trình không chết (panics_recovered_total). site: nơi bắt lỗi
    void PanicRecovered(string site);
    
    //Publish tới broker thất bại (publish_failures_total). kind: data | status | other
    void PublishFailed(string appId, string kind);

    //Kết quả một lần kết nối lại broker (broker_reconnects_total). result: success | failure
    void BrokerReconnect(string appId, string result);

    //Một mục correlation bị loại (correlation_evicted_total). store: tên kho. reason: CorrelationEvictReason
    void CorrelationEvicted(string appId, string store, string reason);

    //Kết quả một lần lấy frame (frame_outcomes_total, FR-FRM). provider: bypass | fixture | live. outcome: success | fallback | error
    void FrameAcquired(string provider, string outcome);

    void UploadOutcome(string outcome) { }

    // Task đã bị gỡ khỏi kho: cài đặt thật dọn các chuỗi metric mang nhãn task của nó. Mặc định không làm gì
    void TaskRemoved(string appId, string taskId) { }
}

public static class UploadOutcomeLabel
{
    public const string Success = "success";
    public const string Failed = "failed";
    public const string Dropped = "dropped";
}

//Giá trị nhãn <c>reason</c> của ticks_skipped_total (Phụ lục B). model_busy sẽ thêm khi làm chế độ model
public static class TickSkipReason
{
    public const string InFlight = "in_flight";   // tick đến khi lần phát trước chưa xong: bị bỏ
    public const string MinGap = "min_gap";       // tick đến sớm hơn min_gap: bị lùi tới last_emit + min_gap
}

//Giá trị nhãn reason của correlation_evicted_total
public static class CorrelationEvictReason
{
    public const string Ttl = "ttl";             // mục hết hạn bị gỡ
    public const string Capacity = "capacity";   // vượt MaxPerIdentity: gỡ mục cũ nhất
}

//Bản không làm gì: dùng khi không truyền metrics (test, dry-run)
public sealed class NullSimulatorMetrics : ISimulatorMetrics
{
    public static readonly NullSimulatorMetrics Instance = new();
    public void EventEmitted(UnitKey key, int? emittedGroup) { }
    public void GenerationOutcome(UnitKey key, RuleOutcome outcome) { }
    public void TickSkipped(UnitKey key, string reason) { }
    public void CommandHandled(string appId, string command) { }
    public void CommandRejected(string appId, string reason) { }
    public void RuleSkipped(string appId, string ruleName) { }
    public void PanicRecovered(string site) { }
    public void PublishFailed(string appId, string kind) { }
    public void BrokerReconnect(string appId, string result) { }
    public void CorrelationEvicted(string appId, string store, string reason) { }
    public void FrameAcquired(string provider, string outcome) { }
}