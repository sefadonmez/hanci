using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim → Güvenlik: Ana PC ve Hancı ayarlarının sağlık taraması (salt-okunur).</summary>
public sealed partial class AdminViewModel
{
    public const int TabSecurity = 12;

    public ObservableCollection<SecurityCheckDto> SecurityChecks { get; } = [];
    [ObservableProperty] public partial string? SecuritySummary { get; set; }
    [ObservableProperty] public partial SecurityLevelDto SecurityWorst { get; set; }

    /// <summary>Yeni cihazı onayla (1.4): onaylanana kadar o cihazdan giriş yapılamaz.</summary>
    [RelayCommand]
    private Task ApproveTerminalAsync(TerminalRow row) => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("Cihazı Onayla", $"\"{row.Name}\" cihazı onaylansın mı?\n\nSadece restoranınızdaki, tanıdığınız bir bilgisayarsa onaylayın. " +
                                      "Tanımıyorsanız Vazgeç deyip satırı silin.")) return;
        await Api.PostAsync($"/api/admin/terminals/{row.Id}/approve");
        row.Approved = true;
        Fill(Terminals, await Api.GetAsync<List<AdminTerminal>>("/api/admin/terminals"), TerminalRow.From);
        Shell.Toast($"{row.Name} onaylandı. O cihaz birkaç saniye içinde giriş ekranına geçer.");
    });

    [RelayCommand]
    private Task RunSecurityCheckAsync() => Shell.RunAsync(async () =>
    {
        var r = await Api.GetAsync<SecurityReportDto>("/api/admin/security-check");
        SecurityChecks.Clear();
        foreach (var c in r.Checks) SecurityChecks.Add(c);
        var danger = r.Checks.Count(c => c.Level == SecurityLevelDto.Danger);
        var warn = r.Checks.Count(c => c.Level == SecurityLevelDto.Warning);
        SecurityWorst = r.Checks.Count == 0 ? SecurityLevelDto.Ok : r.Checks.Max(c => c.Level);
        SecuritySummary = (danger, warn) switch
        {
            (0, 0) => $"Sorun bulunmadı. ({r.MachineName}, {r.At.ToLocalTime():dd.MM.yyyy HH:mm})",
            _ => $"{danger} önemli sorun, {warn} uyarı. Önce kırmızıları giderin. ({r.MachineName}, {r.At.ToLocalTime():dd.MM.yyyy HH:mm})",
        };
    });
}
