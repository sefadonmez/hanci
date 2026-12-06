using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

public class Role : Entity, ISoftDeletable
{
    public required string Name { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<RolePermission> Permissions { get; set; } = [];
}

public class RolePermission
{
    public Guid RoleId { get; set; }
    public Permission Permission { get; set; }
}

public class User : Entity, IDeactivatable
{
    public required string FullName { get; set; }
    public required string Username { get; set; }
    /// <summary>Yönetici paneli girişi için (PBKDF2 hash).</summary>
    public string? PasswordHash { get; set; }
    /// <summary>Kasada/garson ekranında hızlı giriş için 4-6 haneli PIN (hash).</summary>
    public required string PinHash { get; set; }
    public Guid RoleId { get; set; }
    public Role? Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Sisteme bağlı cihaz: Ana PC, garson PC, mutfak ekranı.</summary>
public class Terminal : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public TerminalType Type { get; set; }
    /// <summary>Bu cihazdan istenen adisyon/hesap fişinin basılacağı yazıcı.</summary>
    public Guid? ReceiptPrinterId { get; set; }
    public Printer? ReceiptPrinter { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    /// <summary>Cihaz anahtarının SHA-256 özeti (hex). Anahtarın kendisi sadece cihazda durur. null: 1.4 öncesinden kalan, henüz anahtar almamış cihaz.</summary>
    public string? KeyHash { get; set; }
    /// <summary>Yönetici onayı (1.4). null: onay bekliyor; bu cihazdan giriş yapılamaz.</summary>
    public DateTimeOffset? ApprovedAt { get; set; }
}

/// <summary>Personel mesaisi: giriş ve çıkış saati (PIN ile).</summary>
public class StaffShift : Entity
{
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? TerminalId { get; set; }
}