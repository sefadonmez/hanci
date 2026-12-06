using System.Text.Json.Serialization;
using Hanci.Contracts;
using Hanci.Infrastructure.Data;
using Hanci.Server;
using Hanci.Server.Infrastructure;
using Hanci.Server.Printing;
using Hanci.Server.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

// Hancı sunucusu sadece Windows'ta çalışır (Windows servisi, güvenlik duvarı, PostgreSQL kurulumu).
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

// Kurulum programının çağırdığı komutlar: "kur" / "kaldir" (veritabanı, servisler, güvenlik duvarı)
if (ServerSetup.IsCommand(args))
{
    Environment.ExitCode = await ServerSetup.RunAsync(args);
    return;
}

// Hancı Sunucu: Ana PC'de Windows servisi olarak çalışır (geliştirmede konsol uygulaması).
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory, // servis olarak çalışırken System32'yi kök almasın
});
builder.Host.UseWindowsService(o => o.ServiceName = ServerSetup.ServerService);
// Kurulumun ürettiği ayarlar ve şifreler (güncellemede üzerine yazılmasın diye program klasörünün dışında)
if (!builder.Environment.IsDevelopment())
    builder.Configuration.AddJsonFile(ServerSetup.ConfigFile, optional: true, reloadOnChange: false);

var port = builder.Configuration.GetValue("Hanci:Port", ApiConstants.DefaultPort);
// Patron sayfası ayrı portta (ana port + 2). Güvenlik duvarı bu portu ancak patron sayfası açılınca ve yalnızca Tailscale'e açar.
var patronPort = PatronService.PortFor(builder.Configuration);
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(port);
    k.ListenAnyIP(patronPort);
});

var connectionString = builder.Configuration.GetConnectionString("Hanci")
    ?? throw new InvalidOperationException("appsettings.json içinde ConnectionStrings:Hanci tanımlı değil.");
builder.Services.AddDbContext<HanciDbContext>(o => HanciDbContextOptions.Configure(o, connectionString));

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ServerPaths>();
builder.Services.AddSingleton<JwtKeyProvider>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<KeyedLock>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<PrintQueue>();
builder.Services.AddSingleton<PrinterTransport>();
builder.Services.AddSingleton<QrMenuService>();
builder.Services.AddSingleton<PatronService>();
builder.Services.AddSingleton<DeviceGate>();
builder.Services.AddSingleton<TelegramService>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<OffsiteBackupService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<RestoreService>();
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<CashService>();
builder.Services.AddScoped<CheckService>();
builder.Services.AddScoped<FloorMenuService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<ReceiptPrinter>();
builder.Services.AddScoped<Seeder>();
builder.Services.AddScoped<MenuToolsService>();
builder.Services.AddScoped<CustomerAccountService>();
builder.Services.AddScoped<CallerIdService>();
builder.Services.AddScoped<KitchenService>();
builder.Services.AddScoped<ReservationService>();
builder.Services.AddScoped<ShiftService>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<SecurityCheckService>();
builder.Services.AddScoped<DeviceService>();
builder.Services.AddHostedService<PrintWorker>();
builder.Services.AddHostedService<BackupWorker>();
builder.Services.AddHostedService<DiscoveryWorker>();
builder.Services.AddHostedService<UpdateWorker>();
builder.Services.AddHostedService<QrMenuWorker>();
builder.Services.AddSignalR();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtKeyProvider>((o, keys) =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = "hanci",
            ValidAudience = "hanci",
            IssuerSigningKey = keys.Key,
            NameClaimType = System.Security.Claims.ClaimTypes.Name,
            RoleClaimType = System.Security.Claims.ClaimTypes.Role,
            ClockSkew = TimeSpan.FromMinutes(2),
        };
        // SignalR, WebSocket'te başlık gönderemez: anahtar sorgu dizesinden okunur.
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                if (ctx.HttpContext.Request.Path.StartsWithSegments(ApiConstants.HubPath))
                    ctx.Token = ctx.Request.Query["access_token"];
                return Task.CompletedTask;
            },
            // Personel kapatılır/silinir ya da cihaz kapatılır/silinirse oturum en geç 10 sn içinde düşer
            OnTokenValidated = async ctx =>
            {
                var p = ctx.Principal!;
                if (!Guid.TryParse(p.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId)
                    || !Guid.TryParse(p.FindFirst(DeviceGate.TerminalClaim)?.Value, out var terminalId)
                    || !await ctx.HttpContext.RequestServices.GetRequiredService<DeviceGate>().IsSessionValidAsync(userId, terminalId, ctx.HttpContext.RequestAborted))
                    ctx.Fail("Oturum artık geçerli değil.");
            },
        };
    });

builder.Services.AddAuthorization(o =>
{
    foreach (var permission in Permissions.TurkishNames.Keys)
        o.AddPolicy(permission, p => p.RequireAuthenticatedUser().RequireClaim(CurrentUser.PermissionClaim, permission));
});

var app = builder.Build();

// Veritabanını güncelle (yeni sürümde eklenen tablolar) ve ilk kayıtları oluştur.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<Seeder>().SeedBaseAsync(CancellationToken.None);
}
var patron = app.Services.GetRequiredService<PatronService>();
await patron.LoadAsync(CancellationToken.None);

app.UsePatronGate(patron);
app.UseMiddleware<ErrorMiddleware>();
// Güncelleme kurulurken (yedek alındıktan sonra) yeni kayıt yazılmasın: yazılırsa geri dönüşte kaybolurdu.
var updates = app.Services.GetRequiredService<UpdateService>();
var restores = app.Services.GetRequiredService<RestoreService>();
app.Use(async (ctx, next) =>
{
    if ((updates.IsInstalling || restores.IsRestoring) && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
        throw new BusinessException("Sistem güncelleniyor. Birkaç dakika sonra tekrar deneyin.", StatusCodes.Status503ServiceUnavailable);
    await next(ctx);
});
app.UseAuthentication();
app.UseAuthorization();
app.MapHanciApi();
app.MapPatron();
app.MapHub<PosHub>(ApiConstants.HubPath);

app.Logger.LogInformation("Hancı sunucusu {Port} portunda çalışıyor.", port);
await app.RunAsync();

public partial class Program;
