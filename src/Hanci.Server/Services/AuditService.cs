using System.Text.Json;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;

namespace Hanci.Server.Services;

/// <summary>İşlem kaydı. Kayıt, işlemin kendisiyle aynı SaveChanges içinde yazılır: işlem olduysa kaydı da vardır.</summary>
public sealed class AuditService(HanciDbContext db, CurrentUser user)
{
    public void Log(string action, string entityType, Guid? entityId, object? details = null, Guid? userId = null)
    {
        Guid? uid = userId;
        if (uid is null)
        {
            try { uid = user.Id; } catch (BusinessException) { uid = null; }
        }

        db.AuditLogs.Add(new AuditLog
        {
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            UserId = uid,
            TerminalId = user.TerminalId,
            DetailsJson = details is null ? null : JsonSerializer.Serialize(details),
        });
    }
}
