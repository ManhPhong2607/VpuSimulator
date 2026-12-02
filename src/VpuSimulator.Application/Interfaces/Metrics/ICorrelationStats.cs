namespace VpuSimulator.Application.Interfaces.Metrics;

/// <summary>
/// Đọc số lượng mục correlation theo identity, phục vụ gauge correlation_entries.
/// Tách khỏi ICorrelationStore (Domain) để không đổi hợp đồng của rule.
/// </summary>
public interface ICorrelationStats
{
    /// <summary>Số mục còn hiệu lực của mỗi identity có bộ nhớ. Hàm này cũng gỡ các mục đã hết hạn.</summary>
    IReadOnlyDictionary<string, int> CountsByIdentity();
}

