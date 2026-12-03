namespace Hanci.Domain.Common;

/// <summary>
/// Tüm tabloların temeli. Kimlikler Guid v7: zamana göre sıralı (indeks dostu),
/// istemcide üretilebilir (çevrimdışı çalışma) ve şubeler arası çakışmaz.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>Silinmek yerine pasife alınan kayıtlar (geçmiş satışlar bozulmasın diye).</summary>
public interface IDeactivatable : ISoftDeletable
{
    bool IsActive { get; set; }
}

/// <summary>Silinen ama geçmiş kayıtlarda adı geçtiği için tablodan kaldırılamayan kayıtlar. Ekranlarda görünmez.</summary>
public interface ISoftDeletable
{
    DateTimeOffset? DeletedAt { get; set; }
}
