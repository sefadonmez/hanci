using System.Security.Claims;
using Hanci.Contracts;

namespace Hanci.Server.Infrastructure;

/// <summary>İsteği yapan personel ve cihaz (JWT ve X-Hanci-Terminal başlığından).</summary>
public sealed class CurrentUser(IHttpContextAccessor accessor)
{
    public const string PermissionClaim = "perm";

    private ClaimsPrincipal Principal => accessor.HttpContext?.User ?? new ClaimsPrincipal();

    public Guid Id => Guid.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : throw new BusinessException("Oturum bulunamadı. Lütfen tekrar giriş yapın.", StatusCodes.Status401Unauthorized);

    public string Name => Principal.FindFirstValue(ClaimTypes.Name) ?? "?";

    public bool Has(string permission) => Principal.HasClaim(PermissionClaim, permission);

    public Guid? TerminalId =>
        Guid.TryParse(accessor.HttpContext?.Request.Headers[ApiConstants.TerminalHeader].ToString(), out var id) ? id : null;

    public Guid RequireTerminal() => TerminalId
        ?? throw new BusinessException("Cihaz kimliği gönderilmedi. Programı yeniden başlatın.");
}
