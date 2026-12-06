namespace Hanci.Contracts;

// Güvenlik kontrolü (1.4): Ana PC'nin ve Hancı ayarlarının sağlık taraması. Salt-okunur: hiçbir ayarı değiştirmez.

public enum SecurityLevelDto { Ok = 0, Info = 1, Warning = 2, Danger = 3 }

/// <summary>Advice: ne yapılmalı (sorun yoksa boş).</summary>
public sealed record SecurityCheckDto(string Title, SecurityLevelDto Level, string Detail, string? Advice = null);

public sealed record SecurityReportDto(DateTimeOffset At, string MachineName, IReadOnlyList<SecurityCheckDto> Checks);
