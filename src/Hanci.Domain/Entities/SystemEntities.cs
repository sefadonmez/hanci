using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

/// <summary>
/// İşlem kaydı: kim, ne zaman, hangi cihazdan, ne yaptı. Silinmez, değiştirilmez.
/// Detaylar JSON olarak saklanır (örn. iptal edilen ürün, eski/yeni masa).
/// </summary>
public class AuditLog : Entity
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UserId { get; set; }
    public Guid? TerminalId { get; set; }
    /// <summary>Örn. "Check.ItemCancelled", "Check.TableMoved", "User.LoginFailed".</summary>
    public required string Action { get; set; }
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public string? DetailsJson { get; set; }
}

/// <summary>Anahtar-değer ayarları: restoran adı, servis ücreti %, kuver, fiş başlığı, yedek klasörü...</summary>
public class Setting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
