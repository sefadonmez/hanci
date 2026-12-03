using Hanci.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hanci.Server.Infrastructure;

/// <summary>Kullanıcıya gösterilecek, beklenen iş kuralı hatası (örn. "Masa dolu").</summary>
public class BusinessException(string message, int statusCode = StatusCodes.Status400BadRequest) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class NotFoundException(string what) : BusinessException($"{what} bulunamadı.", StatusCodes.Status404NotFound);

/// <summary>Yetki yok ve geçerli yönetici onayı da verilmedi.</summary>
public sealed class ApprovalRequiredException(string permissionName)
    : BusinessException($"Bu işlem için yetkiniz yok: {permissionName}. Yetkili kişinin PIN'i gerekli.", StatusCodes.Status403Forbidden);

/// <summary>Tüm hataları istemcinin anlayacağı { message } biçimine çevirir.</summary>
public sealed class ErrorMiddleware(RequestDelegate next, ILogger<ErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (BusinessException ex)
        {
            await Write(context, ex.StatusCode, ex.Message);
        }
        catch (BadHttpRequestException ex)
        {
            logger.LogWarning("Geçersiz istek {Path}: {Message}", context.Request.Path, ex.Message);
            await Write(context, ex.StatusCode, "Geçersiz istek. Uygulama sürümü sunucuyla uyumlu olmayabilir.");
        }
        catch (DbUpdateConcurrencyException)
        {
            await Write(context, StatusCodes.Status409Conflict, "Bu kayıt başka bir cihazda değiştirildi. Ekran yenilendi, lütfen tekrar deneyin.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            var message = pg.ConstraintName switch
            {
                "ux_checks_one_open_per_table" => "Bu masada zaten açık bir adisyon var (başka bir cihazdan açılmış olabilir).",
                "ux_business_days_one_open" => "Zaten açık bir iş günü var.",
                "ux_cash_sessions_one_open_per_terminal" => "Bu kasada zaten açık bir kasa oturumu var.",
                _ => "Bu kayıt zaten mevcut (aynı ad veya numara kullanılıyor).",
            };
            await Write(context, StatusCodes.Status409Conflict, message);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            await Write(context, StatusCodes.Status409Conflict, "Bu kayıt başka kayıtlarda kullanıldığı için silinemez. Pasife alabilirsiniz.");
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            logger.LogError(ex, "Beklenmeyen hata: {Path}", context.Request.Path);
            await Write(context, StatusCodes.Status500InternalServerError, "Beklenmeyen bir hata oluştu. Ayrıntılar sunucu günlüğüne yazıldı.");
        }
    }

    private static Task Write(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new ApiError(message));
    }
}
